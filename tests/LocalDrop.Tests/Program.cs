using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalDrop.Core;

namespace LocalDrop.Tests;

internal static class Program
{
    private const int MiB = 1024 * 1024;
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Vivo V2241A) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Mobile Safari/537.36";
    private const string IPhoneUa = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1";

    private static int _checks;
    private static int _fails;
    private static readonly List<string> Failures = new();
    private static string _tempRoot = "";

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        _tempRoot = Path.Combine(Path.GetTempPath(), "LocalDropTests", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var dataDir = Path.Combine(_tempRoot, "data");
        var storage = Path.Combine(_tempRoot, "storage");
        var srcDir = Path.Combine(_tempRoot, "src");
        Directory.CreateDirectory(srcDir);

        LocalDropHost? host = null;
        var started = Stopwatch.StartNew();
        try
        {
            host = new LocalDropHost(dataDir, storage, preferredPort: 0, pairingTtlSeconds: 180);
            await host.StartAsync(0, persistPort: false);
            Section("Запуск, страницы и защита");
            await TestStartupAndSecurity(host);
            Check(host.ConfirmPairing, "Подтверждение нового подключения включено по умолчанию");
            host.SetConfirmPairing(false);

            Section("Подключение двух устройств по QR-ссылке");
            var phoneA = await PairDeviceAsync(host, AndroidUa, "Vivo V2241A");
            var phoneB = await PairDeviceAsync(host, IPhoneUa, "iPhone");
            Check(phoneA.Name == "Vivo V2241A", $"UA разобран как имя устройства: {phoneA.Name}");
            Check(phoneB.Name == "iPhone", $"UA iPhone разобран: {phoneB.Name}");
            var snap = host.GetSnapshot();
            Check(snap.Devices.Count == 2, "В списке два подключённых устройства");
            Check(snap.Devices.All(d => d.Online), "Оба устройства отмечены онлайн после запросов");
            await TestAuthBoundaries(host, phoneA, phoneB);

            Section("Переход из VivoBrowser в Chrome по handoff-ссылке");
            await TestBrowserHandoffAsync(host, phoneA);

            Section("Текст телефон → ПК: 1, 10, 50 МБ");
            var textFiles = new Dictionary<int, (string Path, string Sha, long Size)>();
            foreach (var sizeMb in new[] { 1, 10, 50 })
            {
                var path = Path.Combine(srcDir, $"text-{sizeMb}MB.txt");
                var (sha, size) = CreateTextFile(path, (long)sizeMb * MiB);
                textFiles[sizeMb] = (path, sha, size);
            }

            var uploadedTextIds = new List<(string Id, int SizeMb)>();
            foreach (var sizeMb in new[] { 1, 10, 50 })
            {
                var src = textFiles[sizeMb];
                var id = Guid.NewGuid().ToString("N");
                var sw = Stopwatch.StartNew();
                var response = await UploadTextFileAsync(phoneA.Client, id, src.Path, $"Лог {sizeMb} МБ");
                Check(response.Status == 200, $"Текст {sizeMb} МБ принят (HTTP {response.Status})");
                var item = FindPcItem(host, id);
                Check(item is not null && item!.Kind == "text" && item.Direction == "in", $"Текст {sizeMb} МБ есть в истории ПК (входящий)");
                Check(item?.Size == src.Size, $"Размер текста {sizeMb} МБ совпал: {item?.Size}");
                Check(item?.Name == $"Лог {sizeMb} МБ", "Заголовок текста сохранился");
                var storedPath = Path.Combine(storage, "Texts", id + ".txt");
                Check(File.Exists(storedPath) && HashFile(storedPath) == src.Sha, $"Файл текста {sizeMb} МБ побайтно совпал с исходником");
                Check(item?.Snippet?.Contains("LocalDrop") == true, "Сниппет текста построен");
                uploadedTextIds.Add((id, sizeMb));
                Info($"{sizeMb} МБ: {sw.ElapsedMilliseconds} мс, {item?.Size} байт");
            }

            var phoneState = await GetJsonAsync(phoneA.Client, "/api/state");
            foreach (var (id, sizeMb) in uploadedTextIds)
            {
                var phoneItem = FindPhoneItem(phoneState, id);
                Check(phoneItem is not null && phoneItem.Value.GetProperty("fromPc").GetBoolean() == false, $"Телефон видит свой текст {sizeMb} МБ как отправленный");
            }

            var firstId = uploadedTextIds[0].Id;
            var firstBytes = await phoneA.Client.GetByteArrayAsync($"/api/items/{firstId}/download");
            Check(firstBytes.Length == MiB && Convert.ToHexString(SHA256.HashData(firstBytes)).ToLowerInvariant() == textFiles[1].Sha,
                "Повторное скачивание текста 1 МБ с ПК даёт исходные байты");
            var previewResp = await GetJsonAsync(phoneA.Client, $"/api/items/{firstId}/text");
            Check(previewResp.GetProperty("truncated").GetBoolean(), "Превью большого текста помечено как обрезанное");
            Check(previewResp.GetProperty("preview").GetString()!.Length == 48000, "Превью ограничено 48 000 символов");
            Check(previewResp.GetProperty("preview").GetString()!.Contains("Кириллица"), "Кириллица в превью не побилась");
            var smallId = Guid.NewGuid().ToString("N");
            var smallText = "  Первая строка\n\nВторая строка\n\tОтступ и <xml>\n";
            var smallResp = await UploadTextBytesAsync(phoneA.Client, smallId, Encoding.UTF8.GetBytes(smallText), null);
            Check(smallResp.Status == 200, "Маленький текст без заголовка принят");
            var smallItem = FindPcItem(host, smallId);
            Check(smallItem?.Name == "Первая строка", $"Заголовок выведен из первой строки: {smallItem?.Name}");
            var smallStored = await File.ReadAllTextAsync(Path.Combine(storage, "Texts", smallId + ".txt"));
            Check(smallStored == smallText, "Пробелы, отступы и переводы строк сохранены");
            var smallPreview = await GetJsonAsync(phoneA.Client, $"/api/items/{smallId}/text");
            Check(!smallPreview.GetProperty("truncated").GetBoolean() && smallPreview.GetProperty("preview").GetString() == smallText,
                "Маленький текст в превью не обрезан");
            var emptyId = Guid.NewGuid().ToString("N");
            var emptyResp = await UploadTextBytesAsync(phoneA.Client, emptyId, Array.Empty<byte>(), null);
            Check(emptyResp.Status == 400, "Пустой текст отклонён с понятной ошибкой");

            Section("Файлы телефон → ПК: 50 МБ, имена, коллизии, отмена, параллельность");
            var bigFile = Path.Combine(srcDir, "big-50MB.bin");
            var (bigSha, bigSize) = CreateRandomFile(bigFile, 50L * MiB, 42);
            var bigId = Guid.NewGuid().ToString("N");
            var swBig = Stopwatch.StartNew();
            var bigName = "../../выгрузка \"тест\".bin";
            var bigResp = await UploadFileAsync(phoneA.Client, bigId, bigFile, bigName);
            Check(bigResp.Status == 200, $"Файл 50 МБ принят по потоку (HTTP {bigResp.Status})");
            var bigItem = FindPcItem(host, bigId);
            Check(bigItem is not null && bigItem!.Kind == "file" && bigItem.Direction == "in", "Файл 50 МБ в истории как входящий");
            Check(bigItem?.Size == bigSize, "Размер файла 50 МБ совпал");
            Check(bigItem is not null && !bigItem.Name.Contains('/') && !bigItem.Name.Contains('\\') && !bigItem.Name.Contains("..") && bigItem.Name.StartsWith("выгрузка"),
                $"Опасное имя очищено: {bigItem?.Name}");
            var bigStored = bigItem is null ? "" : Path.Combine(storage, bigItem.Name);
            Check(File.Exists(bigStored) && HashFile(bigStored) == bigSha, "Сохранённый файл 50 МБ побайтно совпал");
            Check(Directory.GetFiles(Path.Combine(storage, ".parts")).Length == 0, "После загрузки не осталось .part-файлов");
            Info($"Файл 50 МБ: {swBig.ElapsedMilliseconds} мс");

            var dupeId1 = Guid.NewGuid().ToString("N");
            var dupeId2 = Guid.NewGuid().ToString("N");
            var dupeBytes = Encoding.UTF8.GetBytes("duplicate payload");
            var dupeResp1 = await UploadFileBytesAsync(phoneA.Client, dupeId1, dupeBytes, "дубль.txt");
            var dupeResp2 = await UploadFileBytesAsync(phoneA.Client, dupeId2, dupeBytes, "дубль.txt");
            Check(dupeResp1.Status == 200 && dupeResp2.Status == 200, "Два файла с одинаковым именем приняты");
            var n1 = FindPcItem(host, dupeId1)?.Name;
            var n2 = FindPcItem(host, dupeId2)?.Name;
            Check(n1 == "дубль.txt" && n2 == "дубль (1).txt", $"Коллизия имён разрешена: {n1} / {n2}");
            Check(File.Exists(Path.Combine(storage, "дубль.txt")) && File.Exists(Path.Combine(storage, "дубль (1).txt")), "Оба файла лежат в папке хранения");

            var zeroId = Guid.NewGuid().ToString("N");
            var zeroResp = await UploadFileBytesAsync(phoneA.Client, zeroId, Array.Empty<byte>(), "пустой.bin");
            Check(zeroResp.Status == 200 && FindPcItem(host, zeroId)?.Size == 0, "Пустой файл принят");

            // Three uploads at once: one slow is cancelled from the phone, two others complete.
            var slowA = new SlowContent(4L * MiB, 64 * 1024, 18);
            var slowB = new SlowContent(5L * MiB, 64 * 1024, 18);
            var idA = Guid.NewGuid().ToString("N");
            var idB = Guid.NewGuid().ToString("N");
            var idC = Guid.NewGuid().ToString("N");
            var taskA = UploadFileWithContentAsync(phoneA.Client, idA, slowA, "отменяемый.bin");
            var taskB = UploadFileWithContentAsync(phoneA.Client, idB, slowB, "второй.bin");
            var taskC = UploadFileAsync(phoneA.Client, idC, bigFile, "третий-50MB.bin");
            var sawTwo = await WaitUntilAsync(() =>
            {
                var s = host.GetSnapshot();
                return Task.FromResult(s.Transfers.Count(t => t.Direction == "upload") >= 2);
            }, 5000);
            Check(sawTwo, "Несколько файлов идут одновременно (≥2 активных загрузки)");
            var maxActive = 0;
            var transferSeen = false;
            var progressOk = false;
            var speedOk = false;
            for (var i = 0; i < 50; i++)
            {
                var s = host.GetSnapshot();
                maxActive = Math.Max(maxActive, s.Transfers.Count(t => t.Direction == "upload"));
                var ta = s.Transfers.FirstOrDefault(t => t.Id == idA);
                if (ta is not null)
                {
                    transferSeen = true;
                    if (ta.Bytes > 0) progressOk = true;
                    if (ta.BytesPerSecond > 0) speedOk = true;
                }
                if (transferSeen && progressOk && speedOk) break;
                await Task.Delay(30);
            }
            Check(maxActive >= 2, $"Максимум одновременных загрузок: {maxActive}");
            Check(transferSeen && progressOk, "Прогресс активной загрузки виден на ПК до завершения");
            Check(speedOk, "Скорость активной загрузки считается");
            var cancelResp = await PostWithClientHeaderAsync(phoneA.Client, $"/api/transfers/{idA}/cancel", null);
            Check(cancelResp.Status == 200, "Отмена загрузки с телефона принята");
            var aFinished = await taskA;
            Check(aFinished.Status != 200, $"Отменённая загрузка не завершилась успехом (HTTP {aFinished.Status})");
            var bFinished = await taskB;
            var cFinished = await taskC;
            Check(bFinished.Status == 200 && cFinished.Status == 200, "Остальные параллельные загрузки завершились успешно");
            Check(FindPcItem(host, idA) is null, "Отменённый файл не попал в историю");
            Check(!File.Exists(Path.Combine(storage, ".parts", idA + ".part")), "Временный файл отменённой загрузки удалён");
            Check(FindPcItem(host, idB)?.Size == 5L * MiB && FindPcItem(host, idC)?.Size == 50L * MiB, "Размеры двух оставшихся файлов верны");
            Check(HashFile(Path.Combine(storage, FindPcItem(host, idC)!.Name)) == bigSha, "Файл, загруженный параллельно, не побился");
            Check((await GetJsonAsync(phoneA.Client, "/api/state")).GetProperty("transfers").GetArrayLength() == 0, "Список активных передач на телефоне очищен");

            // The Android app cancels by closing the upload socket (without /cancel sometimes).
            // Kestrel reports that as BadHttpRequestException — the PC must treat it as a
            // normal cancel and must NOT show the diagnostics dialog.
            var notices = new List<string>();
            void NoticeHandler(string message) { lock (notices) notices.Add(message); }
            host.Notice += NoticeHandler;
            var abortId = Guid.NewGuid().ToString("N");
            var abortResult = await UploadFileWithContentAsync(phoneA.Client, abortId,
                new AbortContent(4L * MiB, 256 * 1024), "обрыв-отмены.bin");
            await Task.Delay(500);
            bool uploadNotice;
            lock (notices) uploadNotice = notices.Any(n => n.Contains("Не удалось принять"));
            Check(abortResult.Status != 200, $"Оборванная с телефона загрузка не завершилась успехом (HTTP {abortResult.Status})");
            Check(!File.Exists(Path.Combine(storage, ".parts", abortId + ".part")), "После обрыва загрузки .part удалён");
            Check(FindPcItem(host, abortId) is null, "Оборванная загрузка не попала в историю");
            Check(!uploadNotice, "Отмена с телефона (обрыв сокета) не поднимает диагностику на ПК");
            host.Notice -= NoticeHandler;

            Section("Файлы ПК → телефон: 50 МБ, Range, прогресс, отмена, повтор");
            var sendResp = host.SendFiles(new[] { bigFile }, phoneA.DeviceId);
            Check(sendResp.Ok, $"ПК поставил файл в очередь: {sendResp.Message}");
            var outgoing = host.GetSnapshot().Items.FirstOrDefault(i => i.Direction == "out" && i.Kind == "file" && i.Name == "big-50MB.bin" && i.DeviceId == phoneA.DeviceId);
            Check(outgoing is not null && outgoing!.Size == bigSize && outgoing.Available, "Исходящий файл виден в истории ПК и доступен");
            var stateA = await GetJsonAsync(phoneA.Client, "/api/state");
            var outgoingPhone = FindPhoneItem(stateA, outgoing!.Id);
            Check(outgoingPhone is not null && outgoingPhone.Value.GetProperty("fromPc").GetBoolean(), "Телефон сразу видит файл с ПК");
            var stateB = await GetJsonAsync(phoneB.Client, "/api/state");
            Check(FindPhoneItem(stateB, outgoing.Id) is null, "Чужое устройство не видит файл, адресованный телефону A");
            var forbidden = await phoneB.Client.GetAsync($"/api/items/{outgoing.Id}/download");
            Check(forbidden.StatusCode == HttpStatusCode.NotFound, "Чужое устройство не может скачать файл (404)");
            var unauth = await new HttpClient().GetAsync($"http://127.0.0.1:{host.Port}/api/items/{outgoing.Id}/download");
            Check(unauth.StatusCode == HttpStatusCode.Unauthorized, "Без сессии скачивание запрещено (401)");

            using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/items/{outgoing.Id}/download"))
            {
                rangeReq.Headers.TryAddWithoutValidation("Range", "bytes=10-19");
                using var rangeResp = await phoneA.Client.SendAsync(rangeReq, HttpCompletionOption.ResponseHeadersRead);
                var rangeBytes = await rangeResp.Content.ReadAsByteArrayAsync();
                Check(rangeResp.StatusCode == HttpStatusCode.PartialContent && rangeBytes.Length == 10, "Range-запрос возвращает 206 и 10 байт");
                Check(rangeResp.Content.Headers.ContentRange?.ToString() == $"bytes 10-19/{bigSize}", "Content-Range корректный");
                await using var fs = File.OpenRead(bigFile);
                var expected = new byte[10];
                fs.Seek(10, SeekOrigin.Begin);
                _ = await fs.ReadAsync(expected);
                Check(rangeBytes.SequenceEqual(expected), "Range-байты совпали с исходным файлом");
            }

            // Start a download, read slowly, then cancel from the PC side.
            using (var cancelDlResp = await phoneA.Client.GetAsync($"/api/items/{outgoing.Id}/download", HttpCompletionOption.ResponseHeadersRead))
            {
                Check(cancelDlResp.StatusCode == HttpStatusCode.OK, "Скачивание началось");
                await using var dlStream = await cancelDlResp.Content.ReadAsStreamAsync();
                var buf = new byte[256 * 1024];
                for (var i = 0; i < 3; i++) _ = await dlStream.ReadAsync(buf);
                await Task.Delay(200);
                var active = host.GetSnapshot().Transfers.FirstOrDefault(t => t.ItemId == outgoing.Id);
                Check(active is not null && active!.Direction == "download" && active.TotalBytes == bigSize, "ПК видит активное скачивание с полным размером");
                var cancelled = active is not null && host.CancelTransfer(active!.Id);
                Check(cancelled, "Отмена скачивания на ПК принята");
                try { while (await dlStream.ReadAsync(buf) > 0) { /* drain until it breaks */ } } catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException) { }
                await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.All(t => t.ItemId != outgoing.Id)), 3000);
                Check(host.GetSnapshot().Items.First(i => i.Id == outgoing.Id).DownloadedAt is null, "После отмены файл не помечен доставленным");
            }

            // Full download, read slowly enough to observe live progress.
            var downloadedId = outgoing.Id;
            string downloadedSha;
            var observedProgress = false;
            var observedSpeed = false;
            using (var fullResp = await phoneA.Client.GetAsync($"/api/items/{downloadedId}/download", HttpCompletionOption.ResponseHeadersRead))
            {
                Check(fullResp.StatusCode == HttpStatusCode.OK && fullResp.Content.Headers.ContentLength == bigSize, "Полное скачивание: 200 и верный Content-Length");
                Check(fullResp.Content.Headers.ContentDisposition?.FileName?.Trim('"') == "big-50MB.bin", "Content-Disposition содержит имя файла");
                await using var stream = await fullResp.Content.ReadAsStreamAsync();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[256 * 1024];
                var first = true;
                while (true)
                {
                    var read = await stream.ReadAsync(buf);
                    if (read == 0) break;
                    sha.AppendData(buf, 0, read);
                    if (first)
                    {
                        first = false;
                        // Read slowly for a while so the server-side transfer stays active long
                        // enough for progress and sliding-window speed to be observable.
                        for (var step = 0; step < 14; step++)
                        {
                            await Task.Delay(60);
                            var tr = host.GetSnapshot().Transfers.FirstOrDefault(t => t.ItemId == downloadedId);
                            observedProgress |= tr is not null && tr.Bytes > 0;
                            observedSpeed |= tr is not null && tr.BytesPerSecond > 0;
                            if (observedProgress && observedSpeed) break;
                            var next = await stream.ReadAsync(buf);
                            if (next == 0) break;
                            sha.AppendData(buf, 0, next);
                        }
                    }
                }
                downloadedSha = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }
            Check(downloadedSha == bigSha, "Полностью скачанный файл 50 МБ побайтно совпал");
            Check(observedProgress, "Прогресс скачивания виден на ПК во время передачи");
            Check(observedSpeed, "Скорость скачивания считается");
            var afterDl = host.GetSnapshot().Items.First(i => i.Id == downloadedId);
            Check(afterDl.DownloadedAt is not null, "Файл помечен доставленным после полного скачивания");
            var afterState = await GetJsonAsync(phoneA.Client, "/api/state");
            Check(FindPhoneItem(afterState, downloadedId)?.GetProperty("downloadedAt").ValueKind == JsonValueKind.String, "Телефон видит статус «скачано»");

            using (var againResp = await phoneA.Client.GetAsync($"/api/items/{downloadedId}/download", HttpCompletionOption.ResponseHeadersRead))
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var stream = await againResp.Content.ReadAsStreamAsync();
                var buf = new byte[1024 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buf)) > 0) sha.AppendData(buf, 0, read);
                Check(Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() == bigSha, "Повторное скачивание того же файла работает и совпадает");
            }

            // Unicode filename in Content-Disposition.
            var unicodePath = Path.Combine(srcDir, "отчёт за март.txt");
            await File.WriteAllTextAsync(unicodePath, "отчёт", new UTF8Encoding(false));
            host.SendFiles(new[] { unicodePath }, phoneA.DeviceId);
            var unicodeItem = host.GetSnapshot().Items.First(i => i.Name == "отчёт за март.txt");
            using (var uResp = await phoneA.Client.GetAsync($"/api/items/{unicodeItem.Id}/download"))
            {
                var cd = uResp.Content.Headers.ContentDisposition!.ToString();
                Check(cd.Contains("filename*=utf-8''", StringComparison.OrdinalIgnoreCase) && cd.Contains("%D0%BE"), "Кириллическое имя передаётся в Content-Disposition (RFC 5987)");
                await uResp.Content.ReadAsByteArrayAsync();
            }

            Section("Текст ПК → телефон: 1, 10, 50 МБ");
            // 1 MiB as a direct string send.
            var oneMiBText = await File.ReadAllTextAsync(textFiles[1].Path);
            var directResp = await host.SendTextAsync(oneMiBText, "Промпт 1 МБ", phoneA.DeviceId);
            Check(directResp.Ok, $"ПК отправил текст 1 МБ: {directResp.Message}");
            var directItem = host.GetSnapshot().Items.First(i => i.Name == "Промпт 1 МБ" && i.Direction == "out");
            Check(directItem.Size == MiB, $"Размер отправленного текста 1 МБ верный: {directItem.Size}");
            await CheckOutgoingTextAsync(phoneA.Client, host, directItem.Id, textFiles[1], "Промпт 1 МБ", 1);
            foreach (var sizeMb in new[] { 10, 50 })
            {
                var src = textFiles[sizeMb];
                var sw = Stopwatch.StartNew();
                var resp = await host.SendTextFromFileAsync(src.Path, phoneA.DeviceId);
                Check(resp.Ok, $"ПК отправил текст из файла {sizeMb} МБ: {resp.Message}");
                var item = host.GetSnapshot().Items.FirstOrDefault(i => i.Kind == "text" && i.Direction == "out" && i.Name == $"text-{sizeMb}MB");
                Check(item is not null && item!.Size == src.Size, $"Исходящий текст {sizeMb} МБ в истории, размер {item?.Size}");
                if (item is null) continue;
                await CheckOutgoingTextAsync(phoneA.Client, host, item.Id, src, $"text-{sizeMb}MB", sizeMb);
                Info($"{sizeMb} МБ: {sw.ElapsedMilliseconds} мс");
            }
            var stateAfterText = await GetJsonAsync(phoneA.Client, "/api/state");
            Check(stateAfterText.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("kind").GetString() == "text" && i.GetProperty("fromPc").GetBoolean()), "Телефон видит входящие тексты с ПК");

            Section("Папки ПК → телефон: ZIP со структурой, пустая папка, удаление архива");
            var folderRoot = Path.Combine(srcDir, "Отчёт_папка");
            Directory.CreateDirectory(Path.Combine(folderRoot, "sub", "deep"));
            Directory.CreateDirectory(Path.Combine(folderRoot, "empty"));
            await File.WriteAllTextAsync(Path.Combine(folderRoot, "root.txt"), "корень");
            await File.WriteAllTextAsync(Path.Combine(folderRoot, "sub", "deep", "note.txt"), "глубоко");
            var subBytes = new byte[128 * 1024];
            new Random(5).NextBytes(subBytes);
            await File.WriteAllBytesAsync(Path.Combine(folderRoot, "sub", "data.bin"), subBytes);

            var folderResp = await host.SendFolderAsync(folderRoot, phoneA.DeviceId);
            Check(folderResp.Ok, $"Папка упакована и поставлена в очередь: {folderResp.Message}");
            var folderItem = host.GetSnapshot().Items.FirstOrDefault(i => i.FolderArchive && i.Direction == "out");
            Check(folderItem is not null && folderItem!.Name == "Отчёт_папка.zip",
                $"Папка стала ZIP-файлом в истории: {folderItem?.Name ?? ""}");
            Check(folderItem is not null && folderItem.Available && File.Exists(folderItem.StoredPath), "ZIP-архив существует на диске");
            if (folderItem is not null)
            {
                using (var zipResp = await phoneA.Client.GetAsync($"/api/items/{folderItem.Id}/download"))
                {
                    Check(zipResp.StatusCode == HttpStatusCode.OK, "Телефон скачивает ZIP папки");
                    var zipBytes = await zipResp.Content.ReadAsByteArrayAsync();
                    Check(zipBytes.Length == folderItem.Size, "Размер скачанного ZIP совпал с размером записи");
                    using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
                    var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
                    Check(names.Contains("root.txt") && names.Contains("sub/data.bin") && names.Contains("sub/deep/note.txt"),
                        "ZIP сохранил структуру папки: " + string.Join(", ", names));
                    Check(names.Contains("empty/"), "Пустая подпапка тоже попала в ZIP");
                    using (var sr = new StreamReader(zip.GetEntry("sub/deep/note.txt")!.Open()))
                    {
                        Check(await sr.ReadToEndAsync() == "глубоко", "Текст вложенного файла в ZIP верный");
                    }
                    using (var bin = zip.GetEntry("sub/data.bin")!.Open())
                    using (var ms = new MemoryStream())
                    {
                        await bin.CopyToAsync(ms);
                        Check(ms.ToArray().SequenceEqual(subBytes), "Бинарный вложенный файл в ZIP побайтно совпал");
                    }
                }
                var zipPath = folderItem.StoredPath;
                var delFolder = host.DeleteItem(folderItem.Id);
                Check(delFolder.Ok && !File.Exists(zipPath), "Удаление записи удаляет временный ZIP");
                var delText = delFolder.Message;
                Check(delText.Contains("исходная папка"), "Сообщение объясняет, что исходная папка осталась: " + delText);
                Check(File.Exists(Path.Combine(folderRoot, "root.txt")) && File.Exists(Path.Combine(folderRoot, "sub", "deep", "note.txt")),
                    "Исходная папка и файлы на месте после удаления архива");
            }
            var emptyFolder = Path.Combine(srcDir, "Пустая_папка");
            Directory.CreateDirectory(emptyFolder);
            var emptyFolderResp = await host.SendFolderAsync(emptyFolder, phoneA.DeviceId);
            Check(!emptyFolderResp.Ok && emptyFolderResp.Message.Contains("нет файлов"),
                "Пустая папка не отправляется: " + emptyFolderResp.Message);
            Check(!host.GetSnapshot().Items.Any(i => i.FolderArchive), "После удаления в истории не осталось архивов папок");

            Section("Устройства, история, папка хранения, перезапуск");
            var textForB = await host.SendTextAsync("Привет второму устройству", "Для iPhone", phoneB.DeviceId);
            Check(textForB.Ok, "ПК может отправить текст второму устройству");
            var itemForB = host.GetSnapshot().Items.First(i => i.Name == "Для iPhone");
            var bState = await GetJsonAsync(phoneB.Client, "/api/state");
            Check(FindPhoneItem(bState, itemForB.Id) is not null, "Второе устройство получило свой текст");
            var aState = await GetJsonAsync(phoneA.Client, "/api/state");
            Check(FindPhoneItem(aState, itemForB.Id) is null, "Первый телефон не видит чужой текст");

            // Delete an incoming managed file and check the disk and the phone state.
            var incomingId = dupeId1;
            var del = host.DeleteItem(incomingId);
            Check(del.Ok, $"Удаление входящего файла: {del.Message}");
            Check(!File.Exists(Path.Combine(storage, "дубль.txt")), "Удалённый входящий файл убран с диска");
            Check(FindPcItem(host, incomingId) is null, "Удалённая запись исчезла из истории ПК");
            var deletedDl = await phoneA.Client.GetAsync($"/api/items/{incomingId}/download");
            Check(deletedDl.StatusCode == HttpStatusCode.NotFound, "Удалённый файл больше не скачивается (404)");

            // Deleting an outgoing PC file must never delete the original.
            var beforeDel = host.GetSnapshot().Items.First(i => i.Id == downloadedId);
            var delOut = host.DeleteItem(downloadedId);
            Check(delOut.Ok && File.Exists(bigFile), "Удаление исходящего из истории не трогает оригинал на ПК");
            Check(FindPcItem(host, downloadedId) is null, "Исходящая запись удалена");

            // Clear history must be blocked during an active transfer.
            var activeContent = new SlowContent(3L * MiB, 64 * 1024, 25);
            var activeId = Guid.NewGuid().ToString("N");
            var activeTask = UploadFileWithContentAsync(phoneA.Client, activeId, activeContent, "мешает-очистке.bin");
            await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.Any(t => t.Id == activeId)), 4000);
            var blocked = host.ClearHistory();
            Check(!blocked.Ok, $"Очистка истории заблокирована во время передачи: {blocked.Message}");
            host.CancelTransfer(activeId);
            await activeTask;
            await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.Count == 0), 4000);

            // Change storage folder and upload a file there.
            var newStorage = Path.Combine(_tempRoot, "storage-new");
            var change = host.SetStorageFolder(newStorage);
            Check(change.Ok && Directory.Exists(Path.Combine(newStorage, "Texts")) && Directory.Exists(Path.Combine(newStorage, ".parts")), $"Папка хранения изменена: {change.Message}");
            var badStorage = Path.Combine(_tempRoot, "not-a-folder.txt");
            await File.WriteAllTextAsync(badStorage, "x");
            var badChange = host.SetStorageFolder(badStorage);
            Check(!badChange.Ok, "Нельзя выбрать файл вместо папки");
            var newId = Guid.NewGuid().ToString("N");
            var newResp = await UploadFileBytesAsync(phoneA.Client, newId, Encoding.UTF8.GetBytes("new storage"), "новая-папка.txt");
            Check(newResp.Status == 200 && File.Exists(Path.Combine(newStorage, "новая-папка.txt")), "Новый файл сохранён в новую папку хранения");

            // Phone B disconnects itself — same request the Android "Отключиться от ПК" button sends.
            using (var noHeaderDisconnect = await phoneB.Client.PostAsync("/api/disconnect", null))
            {
                Check(noHeaderDisconnect.StatusCode == HttpStatusCode.Forbidden,
                    "Самостоятельное отключение без X-LocalDrop-Client запрещено");
            }
            var selfDisconnect = await PostWithClientHeaderAsync(phoneB.Client, "/api/disconnect", null);
            Check(selfDisconnect.Status == 200, "Телефон B отключился от ПК через /api/disconnect");
            Check(host.GetSnapshot().Devices.All(d => d.Id != phoneB.DeviceId),
                "Устройство B исчезло из списка ПК после самостоятельного отключения");
            var revokedResp = await phoneB.Client.GetAsync("/api/state");
            Check(revokedResp.StatusCode == HttpStatusCode.Unauthorized, "Отключённое устройство получает 401");
            Check(host.GetSnapshot().Devices.Count == 1, "В списке осталось одно устройство");
            var aStill = await phoneA.Client.GetAsync("/api/state");
            Check(aStill.StatusCode == HttpStatusCode.OK, "Устройство A продолжает работать");

            // SSE must deliver a changed event.
            var sseTask = ReadSseChangeAsync(phoneA.Client, host);
            var sseOk = await Task.WhenAny(sseTask, Task.Delay(5000)) == sseTask && await sseTask;
            Check(sseOk, "SSE-событие об изменении доходит до телефона");
            Check(host.GetSnapshot().Devices.First(d => d.Id == phoneA.DeviceId).Online, "SSE-соединение отмечает устройство онлайн");

            // Persist and restart.
            var itemsBeforeRestart = host.GetSnapshot().Items.Count;
            await host.StopAsync();
            var restarted = new LocalDropHost(dataDir, null, preferredPort: 0, pairingTtlSeconds: 180);
            await restarted.StartAsync(0, persistPort: false);
            host = restarted;
            phoneA.Client.Dispose();
            var restartHandler = new HttpClientHandler
            {
                CookieContainer = phoneA.Cookies,
                UseCookies = true,
                AllowAutoRedirect = false
            };
            var restartClient = new HttpClient(restartHandler, disposeHandler: true)
            {
                BaseAddress = new Uri($"http://127.0.0.1:{host.Port}"),
                Timeout = TimeSpan.FromMinutes(10)
            };
            restartClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AndroidUa);
            phoneA = new PairedClient(restartClient, phoneA.Cookies, phoneA.DeviceId, phoneA.Name);
            var stateAfterRestart = await GetJsonAsync(phoneA.Client, "/api/state");
            Check(stateAfterRestart.GetProperty("items").GetArrayLength() > 0, "После перезапуска история и сессия телефона сохранились");
            Check(host.GetSnapshot().Items.Count == itemsBeforeRestart, "После перезапуска число записей истории совпало");
            Check(host.StorageFolder == newStorage, "Выбранная папка хранения сохранилась после перезапуска");
            var persistedNew = await phoneA.Client.GetByteArrayAsync($"/api/items/{newId}/download");
            Check(Encoding.UTF8.GetString(persistedNew) == "new storage", "Файл из новой папки доступен после перезапуска");

            // Clear history after restart. Wait for the tiny download's finally block to unregister it.
            await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.Count == 0), 2000);
            var clear = host.ClearHistory();
            Check(clear.Ok, $"Очистка истории: {clear.Message}");
            var snapAfterClear = host.GetSnapshot();
            Check(snapAfterClear.Items.Count == 0, "История пуста после очистки");
            Check(!File.Exists(Path.Combine(newStorage, "новая-папка.txt")), "Принятый файл удалён из папки хранения при очистке");
            Check(File.Exists(bigFile) && File.Exists(unicodePath), "Исходные файлы, отправленные с ПК, остались на месте");
            Check(Directory.GetFiles(Path.Combine(newStorage, "Texts")).Length == 0, "Сохранённые копии текстов удалены");
            Check((await GetJsonAsync(phoneA.Client, "/api/state")).GetProperty("items").GetArrayLength() == 0, "Телефон видит пустую историю");

            // After clearing, the phone can still send.
            var afterClearId = Guid.NewGuid().ToString("N");
            var afterClearResp = await UploadTextBytesAsync(phoneA.Client, afterClearId, Encoding.UTF8.GetBytes("после очистки"), null);
            Check(afterClearResp.Status == 200 && FindPcItem(host, afterClearId) is not null, "После очистки отправка с телефона продолжает работать");

            Section("EasyLocalDrop 1.2: подтверждение, IP, буфер, отмена получателем");
            using var anonNoRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{host.Port}"),
                Timeout = TimeSpan.FromSeconds(20)
            };
            var healthText2 = await anonNoRedirect.GetStringAsync("/health");
            Check(healthText2.Contains("EasyLocalDrop") && healthText2.Contains(LocalDropHost.Version),
                $"Сервер представляется EasyLocalDrop {LocalDropHost.Version}");

            host.SetConfirmPairing(true);
            var invite1 = host.GetPairingInfo(forceNew: true);
            var code1 = new Uri(invite1.Url).Segments.Last();
            string reqId;
            string reqSecret;
            using (var pendingReq = new HttpRequestMessage(HttpMethod.Post, "/api/pair/request"))
            {
                pendingReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { code = code1, deviceName = "Vivo Confirm" }),
                    Encoding.UTF8, "application/json");
                using var pendingResp = await anonNoRedirect.SendAsync(pendingReq);
                var pendingBody = await pendingResp.Content.ReadAsStringAsync();
                using var pendingDoc = JsonDocument.Parse(pendingBody);
                var root = pendingDoc.RootElement;
                Check(pendingResp.StatusCode == HttpStatusCode.OK && root.GetProperty("status").GetString() == "pending",
                    "Подтверждение включено: QR-запрос ждёт решения на ПК");
                reqId = root.GetProperty("requestId").GetString() ?? "";
                reqSecret = root.GetProperty("secret").GetString() ?? "";
            }
            Check(host.GetSnapshot().PendingPairRequests?.Any(r => r.Id == reqId && r.DeviceName == "Vivo Confirm") == true,
                "Запрос на подтверждение виден в снимке для ПК");
            var pendingStatus = await GetJsonAsync(anonNoRedirect, $"/api/pair/status?id={reqId}&secret={reqSecret}");
            Check(pendingStatus.GetProperty("status").GetString() == "pending", "До решения ПК телефон получает статус pending");
            Check(host.ApprovePairingRequest(reqId), "Подтверждение запроса на ПК принято");
            var approvedStatus = await GetJsonAsync(anonNoRedirect, $"/api/pair/status?id={reqId}&secret={reqSecret}");
            var approvedToken = approvedStatus.GetProperty("token").GetString() ?? "";
            Check(approvedStatus.GetProperty("status").GetString() == "approved" && approvedToken.Length > 20,
                "После подтверждения телефон получает токен");
            using (var confirmedClient = new HttpClient { BaseAddress = anonNoRedirect.BaseAddress, Timeout = TimeSpan.FromSeconds(10) })
            {
                confirmedClient.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", "ld_session=" + approvedToken);
                var confirmedState = await GetJsonAsync(confirmedClient, "/api/state");
                Check(confirmedState.GetProperty("deviceName").GetString() == "Vivo Confirm",
                    "Подтверждённое устройство получает доступ к состоянию");
            }

            var invite2 = host.GetPairingInfo(forceNew: true);
            var code2 = new Uri(invite2.Url).Segments.Last();
            using (var waitingPage = await anonNoRedirect.GetAsync($"/p/{code2}"))
            {
                var html = await waitingPage.Content.ReadAsStringAsync();
                Check(waitingPage.StatusCode == HttpStatusCode.OK && html.Contains("Подтверди на компьютере") &&
                      html.Contains("pair-pending.js"), "Браузер после QR показывает страницу ожидания подтверждения");
                var waitRequest = host.GetSnapshot().PendingPairRequests?.FirstOrDefault();
                var secretMatch = System.Text.RegularExpressions.Regex.Match(html, "data-secret=\"([^\"]+)\"");
                var waitSecret = secretMatch.Success ? WebUtility.HtmlDecode(secretMatch.Groups[1].Value) : "";
                Check(waitRequest is not null && waitSecret.Length > 10, "Страница ожидания содержит идентификатор запроса");
                Check(host.RejectPairingRequest(waitRequest!.Id), "Отклонение запроса на ПК принято");
                var rejectedStatus = await GetJsonAsync(anonNoRedirect,
                    $"/api/pair/status?id={waitRequest.Id}&secret={Uri.EscapeDataString(waitSecret)}");
                Check(rejectedStatus.GetProperty("status").GetString() == "rejected", "После отказа телефон получает статус rejected");
            }

            using (var manualReq = new HttpRequestMessage(HttpMethod.Post, "/api/pair/request"))
            {
                manualReq.Content = new StringContent("{\"deviceName\":\"Manual Phone\"}", Encoding.UTF8, "application/json");
                using var manualResp = await anonNoRedirect.SendAsync(manualReq);
                using var manualDoc = JsonDocument.Parse(await manualResp.Content.ReadAsStringAsync());
                var manualRoot = manualDoc.RootElement;
                var manualId = manualRoot.GetProperty("requestId").GetString() ?? "";
                var manualSecret = manualRoot.GetProperty("secret").GetString() ?? "";
                Check(manualResp.StatusCode == HttpStatusCode.OK && manualRoot.GetProperty("status").GetString() == "pending",
                    "Ручной ввод IP без QR создаёт запрос подтверждения");
                Check(host.ApprovePairingRequest(manualId), "Ручной запрос подтверждён на ПК");
                var manualStatus = await GetJsonAsync(anonNoRedirect, $"/api/pair/status?id={manualId}&secret={manualSecret}");
                Check(manualStatus.GetProperty("status").GetString() == "approved", "Ручное подключение получает токен после подтверждения");
            }

            host.SetConfirmPairing(false);
            var invite3 = host.GetPairingInfo(forceNew: true);
            var code3 = new Uri(invite3.Url).Segments.Last();
            using (var autoResp = await anonNoRedirect.PostAsync("/api/pair/request",
                       new StringContent(JsonSerializer.Serialize(new { code = code3, deviceName = "Auto Phone" }),
                           Encoding.UTF8, "application/json")))
            {
                using var autoDoc = JsonDocument.Parse(await autoResp.Content.ReadAsStringAsync());
                Check(autoResp.StatusCode == HttpStatusCode.OK && autoDoc.RootElement.GetProperty("status").GetString() == "approved",
                    "При выключенном подтверждении подключение одобряется сразу");
            }
            host.SetConfirmPairing(true);

            host.SetCopyIncomingText(true);
            var clipboardTcs = new TaskCompletionSource<(string Name, string Text)>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClipboard(string name, string text) { clipboardTcs.TrySetResult((name, text)); }
            host.IncomingText += OnClipboard;
            try
            {
                var clipId = Guid.NewGuid().ToString("N");
                var clipText = "Буфер: строка 1\nстрока 2";
                await UploadTextBytesAsync(phoneA.Client, clipId, Encoding.UTF8.GetBytes(clipText), "Clip Test");
                var gotClip = await Task.WhenAny(clipboardTcs.Task, Task.Delay(2500)) == clipboardTcs.Task;
                var clipResult = gotClip ? await clipboardTcs.Task : (Name: "", Text: "");
                Check(gotClip && clipResult.Text == clipText, "Входящий текст сразу уходит в хук буфера обмена ПК");
            }
            finally
            {
                host.IncomingText -= OnClipboard;
            }
            host.SetCopyIncomingText(false);
            var clipboardOffTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClipboardOff(string name, string text) { clipboardOffTcs.TrySetResult(text); }
            host.IncomingText += OnClipboardOff;
            try
            {
                await UploadTextBytesAsync(phoneA.Client, Guid.NewGuid().ToString("N"),
                    Encoding.UTF8.GetBytes("не должно попасть в буфер"), null);
                await Task.Delay(250);
                Check(!clipboardOffTcs.Task.IsCompleted, "При выключенной настройке буфера событие копирования не вызывается");
            }
            finally
            {
                host.IncomingText -= OnClipboardOff;
                host.SetCopyIncomingText(true);
            }

            // Receiver (PC) cancels an incoming upload: the socket must break and .part must disappear.
            var receiverCancelId = Guid.NewGuid().ToString("N");
            var receiverSlow = UploadFileWithContentAsync(phoneA.Client, receiverCancelId,
                new SlowContent(4L * MiB, 64 * 1024, 18), "получатель-отменяет.bin");
            var sawReceiverUpload = await WaitUntilAsync(() => Task.FromResult(
                host.GetSnapshot().Transfers.Any(t => t.Id == receiverCancelId && t.Bytes > 0)), 5000);
            Check(sawReceiverUpload, "Входящая загрузка дошла до получателя");
            Check(host.CancelTransfer(receiverCancelId), "Получатель (ПК) отменил входящую загрузку");
            var receiverResult = await receiverSlow;
            await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.All(t => t.Id != receiverCancelId)), 3000);
            Check(receiverResult.Status != 200, "После отмены получателем поток загрузки оборван");
            Check(!File.Exists(Path.Combine(newStorage, ".parts", receiverCancelId + ".part")),
                "После отмены получателем временный .part удалён");
            Check(FindPcItem(host, receiverCancelId) is null, "Отменённая получателем загрузка не появилась в истории");

            // Receiver (phone) cancels an outgoing PC download.
            var cancelSend = host.SendFiles(new[] { bigFile }, phoneA.DeviceId);
            var cancelOutgoing = host.GetSnapshot().Items.FirstOrDefault(i =>
                i.DeviceId == phoneA.DeviceId && i.Direction == "out" && i.Name == "big-50MB.bin");
            Check(cancelSend.Ok && cancelOutgoing is not null, "ПК поставил файл для отмены получателем");
            if (cancelOutgoing is not null)
            {
                using var dlResp = await phoneA.Client.GetAsync($"/api/items/{cancelOutgoing.Id}/download",
                    HttpCompletionOption.ResponseHeadersRead);
                await using var dlStream = await dlResp.Content.ReadAsStreamAsync();
                var dlBuf = new byte[256 * 1024];
                for (var i = 0; i < 3; i++) _ = await dlStream.ReadAsync(dlBuf);
                await Task.Delay(150);
                var activeDownload = host.GetSnapshot().Transfers.FirstOrDefault(t => t.ItemId == cancelOutgoing.Id);
                Check(activeDownload is not null && activeDownload.Direction == "download",
                    "Получатель видит активное скачивание с ПК");
                var phoneCancel = await PostWithClientHeaderAsync(phoneA.Client,
                    $"/api/transfers/{activeDownload!.Id}/cancel", null);
                Check(phoneCancel.Status == 200, "Получатель (телефон) отменил скачивание с ПК");
                try { while (await dlStream.ReadAsync(dlBuf) > 0) { /* drain until abort */ } }
                catch (Exception ex) when (ex is IOException or HttpRequestException or ObjectDisposedException) { }
                await WaitUntilAsync(() => Task.FromResult(host.GetSnapshot().Transfers.All(t => t.ItemId != cancelOutgoing.Id)), 3000);
                Check(host.GetSnapshot().Transfers.All(t => t.ItemId != cancelOutgoing.Id), "После отмены получателем поток скачивания закрыт");
                Check(host.GetSnapshot().Items.First(i => i.Id == cancelOutgoing.Id).DownloadedAt is null,
                    "Отменённое получателем скачивание не помечено доставленным");
            }
        }
        catch (Exception ex)
        {
            _fails++;
            Failures.Add("Необработанное исключение: " + ex.GetType().Name);
            Console.WriteLine("UNHANDLED " + ex);
        }
        finally
        {
            if (host is not null)
            {
                try { await host.DisposeAsync(); } catch { /* ignore */ }
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Итог: {_checks - _fails} из {_checks} проверок пройдено, ошибок: {_fails}, время: {started.Elapsed.TotalSeconds:F1} с");
        if (_fails > 0)
        {
            Console.WriteLine("Провалы:");
            foreach (var f in Failures) Console.WriteLine(" - " + f);
            Console.WriteLine("Временные файлы сохранены: " + _tempRoot);
            return 1;
        }
        TryDeleteDirectory(_tempRoot);
        return 0;
    }

    // ---------------------------------------------------------------------
    // Scenario groups
    // ---------------------------------------------------------------------

    private static async Task TestStartupAndSecurity(LocalDropHost host)
    {
        using var anonHandler = new HttpClientHandler { AllowAutoRedirect = false };
        using var anon = new HttpClient(anonHandler) { BaseAddress = new Uri($"http://127.0.0.1:{host.Port}"), Timeout = TimeSpan.FromMinutes(2) };
        var health = await anon.GetAsync("/health");
        var healthText = await health.Content.ReadAsStringAsync();
        Check(health.StatusCode == HttpStatusCode.OK && healthText.Contains("\"ok\":true"), "Локальный сервер отвечает на /health");
        var root = await anon.GetAsync("/");
        Check(root.StatusCode == HttpStatusCode.Redirect || root.StatusCode == HttpStatusCode.Found, "Без сессии главная перенаправляет на приветствие");
        var welcome = await anon.GetAsync("/welcome");
        Check(welcome.StatusCode == HttpStatusCode.OK && (welcome.Content.Headers.ContentType?.MediaType ?? "").Contains("html"), "Страница приветствия отдаётся");
        var state = await anon.GetAsync("/api/state");
        Check(state.StatusCode == HttpStatusCode.Unauthorized, "Состояние без сессии закрыто (401)");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/upload?id=" + Guid.NewGuid().ToString("N") + "&name=x");
        upload.Content = new ByteArrayContent(new byte[] { 1, 2, 3 });
        var uploadResp = await anon.SendAsync(upload);
        Check(uploadResp.StatusCode == HttpStatusCode.Unauthorized, "Загрузка без сессии закрыта (401)");
        var wrongCode = await anon.GetAsync("/p/not-a-real-code");
        Check(wrongCode.StatusCode == HttpStatusCode.Gone, "Неверный код приглашения отклонён (410)");
        var wrongCodeText = await wrongCode.Content.ReadAsStringAsync();
        Check(wrongCodeText.Contains("QR") || wrongCodeText.Contains("код", StringComparison.OrdinalIgnoreCase), "Страница отклонённого кода объясняет, что делать");

        using var badHost = new HttpRequestMessage(HttpMethod.Get, "/health");
        badHost.Headers.Host = "evil.example";
        var badHostResp = await anon.SendAsync(badHost);
        Check(badHostResp.StatusCode == HttpStatusCode.BadRequest, "Чужой Host-заголовок отклонён (защита от DNS rebinding)");

        var info = host.GetPairingInfo(forceNew: true);
        Check(info.Url.Contains("://") && info.Url.Contains("/p/") && info.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2), "QR-ссылка содержит одноразовый код и срок действия");
        Check(!info.Url.Contains("localhost") && !info.Url.Contains("127.0.0.1"), $"QR-ссылка использует LAN-адрес: {new Uri(info.Url).Host}");
    }

    private static async Task<PairedClient> PairDeviceAsync(LocalDropHost host, string userAgent, string expectedName)
    {
        var pairing = host.GetPairingInfo(forceNew: true);
        var pairUri = new Uri(pairing.Url);
        var cookieContainer = new CookieContainer();
        var handler = new HttpClientHandler
        {
            CookieContainer = cookieContainer,
            UseCookies = true,
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{host.Port}"),
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);

        using var response = await client.GetAsync(pairUri.PathAndQuery);
        Check(response.StatusCode == HttpStatusCode.SeeOther, $"Переход по QR-ссылке {expectedName} даёт 303");
        var setCookie = response.Headers.TryGetValues("Set-Cookie", out var values) ? string.Join(";", values) : "";
        Check(setCookie.Contains("ld_session=") && setCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) && setCookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase),
            $"Сессия {expectedName} выставлена HttpOnly + SameSite=Strict");
        var state = await GetJsonAsync(client, "/api/state");
        var deviceId = state.GetProperty("deviceId").GetString() ?? "";
        var name = state.GetProperty("deviceName").GetString() ?? "";
        Check(deviceId.Length == 32, "Телефон получил идентификатор устройства");
        Check(name == expectedName, $"Имя устройства: {name}");

        // The used invitation is dead even before the next refresh.
        using var replay = new HttpClient { BaseAddress = client.BaseAddress, Timeout = TimeSpan.FromSeconds(10) };
        var replayResp = await replay.GetAsync(pairUri.PathAndQuery);
        Check(replayResp.StatusCode == HttpStatusCode.Gone, $"Одноразовый код {expectedName} нельзя использовать повторно");

        var index = await client.GetAsync("/");
        Check(index.StatusCode == HttpStatusCode.OK, $"Страница приложения открывается для {expectedName}");
        return new PairedClient(client, cookieContainer, deviceId, name);
    }

    private static async Task TestAuthBoundaries(LocalDropHost host, PairedClient a, PairedClient b)
    {
        using var noHeader = new HttpRequestMessage(HttpMethod.Post, $"/api/text?id={Guid.NewGuid():N}");
        noHeader.Content = new StringContent("x", Encoding.UTF8, "text/plain");
        var noHeaderResp = await a.Client.SendAsync(noHeader);
        Check(noHeaderResp.StatusCode == HttpStatusCode.Forbidden, "POST без клиентского заголовка отклонён (CSRF-защита)");

        var wrongDeviceCancel = await PostWithClientHeaderAsync(b.Client, $"/api/transfers/{Guid.NewGuid():N}/cancel", null);
        Check(wrongDeviceCancel.Status == 404, "Отмена чужой/несуществующей передачи даёт 404");

        var aState = await GetJsonAsync(a.Client, "/api/state");
        var bState = await GetJsonAsync(b.Client, "/api/state");
        Check(aState.GetProperty("deviceId").GetString() == a.DeviceId && bState.GetProperty("deviceId").GetString() == b.DeviceId, "Устройства видят только свою сессию");
    }

    private static async Task TestBrowserHandoffAsync(LocalDropHost host, PairedClient phone)
    {
        using (var anonymous = new HttpClient { BaseAddress = phone.Client.BaseAddress, Timeout = TimeSpan.FromSeconds(10) })
        {
            using var anonResp = await anonymous.PostAsync("/api/handoff", null);
            Check(anonResp.StatusCode == HttpStatusCode.Unauthorized, "POST /api/handoff без сессии отклонён (401)");
        }

        using (var noHeader = new HttpRequestMessage(HttpMethod.Post, "/api/handoff"))
        {
            using var noHeaderResp = await phone.Client.SendAsync(noHeader);
            Check(noHeaderResp.StatusCode == HttpStatusCode.Forbidden, "POST /api/handoff без клиентского заголовка отклонён (403)");
        }

        var created = await PostWithClientHeaderAsync(phone.Client, "/api/handoff", null);
        Check(created.Status == 200, "POST /api/handoff возвращает 200");
        var handoffPath = "";
        try
        {
            using var doc = JsonDocument.Parse(created.Body);
            handoffPath = doc.RootElement.GetProperty("path").GetString() ?? "";
        }
        catch
        {
            // The checks below report the failure.
        }
        Check(handoffPath.StartsWith("/handoff/") && handoffPath.Length > 30, "API выдаёт одноразовую handoff-ссылку");

        var chromeCookies = new CookieContainer();
        using var chromeHandler = new HttpClientHandler
        {
            CookieContainer = chromeCookies,
            UseCookies = true,
            AllowAutoRedirect = false
        };
        using var chrome = new HttpClient(chromeHandler) { BaseAddress = phone.Client.BaseAddress, Timeout = TimeSpan.FromSeconds(10) };
        chrome.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 16; V2241A) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/146.0.0.0 Mobile Safari/537.36");
        using var handoffResp = await chrome.GetAsync(handoffPath);
        Check(handoffResp.StatusCode == HttpStatusCode.SeeOther && handoffResp.Headers.Location?.ToString() == "/",
            "GET /handoff/... перенаправляет в приложение (303 → /)");
        var setCookie = handoffResp.Headers.TryGetValues("Set-Cookie", out var cookieValues) ? string.Join(";", cookieValues) : "";
        Check(setCookie.Contains("ld_session=") && setCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) &&
              setCookie.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase),
            "Handoff выставляет HttpOnly + SameSite=Lax сессию (нужна для перехода из внешнего intent)");
        var chromeState = await GetJsonAsync(chrome, "/api/state");
        Check(chromeState.GetProperty("deviceId").GetString() == phone.DeviceId, "Chrome получает сессию того же устройства");
        using var oldSession = await phone.Client.GetAsync("/api/state");
        Check(oldSession.StatusCode == HttpStatusCode.OK, "Старая сессия VivoBrowser продолжает работать после handoff");

        using var replay = new HttpClient { BaseAddress = phone.Client.BaseAddress, Timeout = TimeSpan.FromSeconds(10) };
        using var replayResp = await replay.GetAsync(handoffPath);
        Check(replayResp.StatusCode == HttpStatusCode.Gone, "Handoff-ссылка одноразовая (повтор → 410)");
        using var badResp = await replay.GetAsync("/handoff/not-a-real-handoff-token");
        Check(badResp.StatusCode == HttpStatusCode.Gone, "Неверный handoff-токен отклонён (410)");

        using var page = await phone.Client.GetAsync("/");
        var html = await page.Content.ReadAsStringAsync();
        Check(html.Contains("id=\"browserHint\"") && html.Contains("id=\"openChromeBtn\""),
            "В мобильной странице есть блок «Открыть в Chrome»");
        using var jsResp = await phone.Client.GetAsync("/assets/app.js");
        var js = await jsResp.Content.ReadAsStringAsync();
        Check(js.Contains("VivoBrowser") && js.Contains("com.android.chrome") && js.Contains("/api/handoff"),
            "Скрипт показывает блок только в VivoBrowser и ведёт в Chrome через handoff");
    }

    private static async Task CheckOutgoingTextAsync(HttpClient client, LocalDropHost host, string id, (string Path, string Sha, long Size) src, string title, int sizeMb)
    {
        var state = await GetJsonAsync(client, "/api/state");
        var item = FindPhoneItem(state, id);
        Check(item is not null && item.Value.GetProperty("fromPc").GetBoolean(), $"Телефон видит входящий текст {sizeMb} МБ");
        var preview = await GetJsonAsync(client, $"/api/items/{id}/text");
        Check(preview.GetProperty("truncated").GetBoolean(), $"Превью текста {sizeMb} МБ обрезано для телефона");
        Check(preview.GetProperty("preview").GetString()!.StartsWith("# LocalDrop test", StringComparison.Ordinal), "Начало текста отображается корректно");
        var pstate = host.GetSnapshot().Items.First(i => i.Id == id);
        Check(pstate.DownloadedAt is not null, "Открытие текста на телефоне помечает его доставленным");
        using var resp = await client.GetAsync($"/api/items/{id}/download", HttpCompletionOption.ResponseHeadersRead);
        Check(resp.StatusCode == HttpStatusCode.OK && resp.Content.Headers.ContentType?.MediaType == "text/plain", $"Скачивание TXT {sizeMb} МБ: text/plain");
        var disposition = resp.Content.Headers.ContentDisposition?.ToString() ?? "";
        Check(disposition.Contains("attachment") && disposition.Contains(".txt"), "TXT отдаётся как вложение .txt");
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = await resp.Content.ReadAsStreamAsync();
        var buf = new byte[512 * 1024];
        int read;
        long total = 0;
        while ((read = await stream.ReadAsync(buf)) > 0)
        {
            sha.AppendData(buf, 0, read);
            total += read;
        }
        Check(total == src.Size && Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() == src.Sha, $"Скачанный TXT {sizeMb} МБ побайтно совпал с исходным текстом");
    }

    private static async Task<bool> ReadSseChangeAsync(HttpClient client, LocalDropHost host)
    {
        using var cts = new CancellationTokenSource(5000);
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/events");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (resp.StatusCode != HttpStatusCode.OK) return false;
        await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var first = await reader.ReadLineAsync(cts.Token);
        if (first is null || !first.StartsWith("retry:", StringComparison.Ordinal)) return false;
        _ = host.SendTextAsync("событие для SSE", "SSE", FindFirstDeviceId(host));
        while (!cts.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (line is null) break;
            if (line.StartsWith("event: changed", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string FindFirstDeviceId(LocalDropHost host) => host.GetSnapshot().Devices.First().Id;

    // ---------------------------------------------------------------------
    // HTTP helpers
    // ---------------------------------------------------------------------

    private sealed record PairedClient(HttpClient Client, CookieContainer Cookies, string DeviceId, string Name);
    private sealed record UploadResult(int Status, string Body);

    private static async Task<UploadResult> UploadTextFileAsync(HttpClient client, string id, string path, string? title)
    {
        await using var fs = File.OpenRead(path);
        using var content = new StreamContent(fs);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        var url = $"/api/text?id={id}" + (title is null ? "" : $"&title={Uri.EscapeDataString(title)}");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        req.Headers.Add("X-LocalDrop-Client", "web");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        return new UploadResult((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private static async Task<UploadResult> UploadTextBytesAsync(HttpClient client, string id, byte[] bytes, string? title)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        var url = $"/api/text?id={id}" + (title is null ? "" : $"&title={Uri.EscapeDataString(title)}");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        req.Headers.Add("X-LocalDrop-Client", "web");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        return new UploadResult((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private static async Task<UploadResult> UploadFileAsync(HttpClient client, string id, string path, string name)
    {
        await using var fs = File.OpenRead(path);
        using var content = new StreamContent(fs);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await UploadFileWithContentAsync(client, id, content, name);
    }

    private static async Task<UploadResult> UploadFileBytesAsync(HttpClient client, string id, byte[] bytes, string name)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await UploadFileWithContentAsync(client, id, content, name);
    }

    private static async Task<UploadResult> UploadFileWithContentAsync(HttpClient client, string id, HttpContent content, string name)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/upload?id={id}&name={Uri.EscapeDataString(name)}")
        {
            Content = content
        };
        req.Headers.Add("X-LocalDrop-Client", "web");
        try
        {
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            return new UploadResult((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return new UploadResult(-1, ex.Message);
        }
    }

    private static async Task<(int Status, string Body)> PostWithClientHeaderAsync(HttpClient client, string url, HttpContent? content)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        req.Headers.Add("X-LocalDrop-Client", "web");
        using var resp = await client.SendAsync(req);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var resp = await client.GetAsync(path);
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"GET {path} -> {(int)resp.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    // ---------------------------------------------------------------------
    // Assertions and misc helpers
    // ---------------------------------------------------------------------

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine("  ok   " + name);
        }
        else
        {
            _fails++;
            Failures.Add(name);
            Console.WriteLine("  FAIL " + name);
        }
    }

    private static void Section(string name) => Console.WriteLine("\n== " + name + " ==");
    private static void Info(string text) => Console.WriteLine("       " + text);

    private static ItemInfo? FindPcItem(LocalDropHost host, string id)
        => host.GetSnapshot().Items.FirstOrDefault(i => i.Id == id);

    private static JsonElement? FindPhoneItem(JsonElement state, string id)
    {
        foreach (var item in state.GetProperty("items").EnumerateArray())
        {
            if (item.GetProperty("id").GetString() == id) return item;
        }
        return null;
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (await condition()) return true;
            await Task.Delay(25);
        }
        return await condition();
    }

    private static string HashFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static (string Sha, long Size) CreateRandomFile(string path, long size, int seed)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var random = new Random(seed);
        var buffer = new byte[1024 * 1024];
        var remaining = size;
        while (remaining > 0)
        {
            random.NextBytes(buffer);
            var n = (int)Math.Min(buffer.Length, remaining);
            fs.Write(buffer, 0, n);
            hash.AppendData(buffer, 0, n);
            remaining -= n;
        }
        fs.Flush(true);
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), size);
    }

    private static (string Sha, long Size) CreateTextFile(string path, long size)
    {
        var pattern = Encoding.UTF8.GetBytes("# LocalDrop test\nКириллица и emoji 🚀\n```csharp\nConsole.WriteLine(\"ok\");\n```\n— переводы строк и форматирование сохраняются.\n");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        long written = 0;
        while (written + pattern.Length <= size)
        {
            var fill = (int)Math.Min(buffer.Length, size - written);
            fill -= fill % pattern.Length;
            for (var i = 0; i < fill; i += pattern.Length) Buffer.BlockCopy(pattern, 0, buffer, i, pattern.Length);
            fs.Write(buffer, 0, fill);
            hash.AppendData(buffer, 0, fill);
            written += fill;
        }
        var tailLength = (int)(size - written);
        if (tailLength > 0)
        {
            var tail = new byte[tailLength];
            for (var i = 0; i < tailLength; i++) tail[i] = i % 97 == 96 ? (byte)'\n' : (byte)' ';
            fs.Write(tail, 0, tailLength);
            hash.AppendData(tail, 0, tailLength);
        }
        fs.Flush(true);
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), size);
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(150);
            }
        }
    }

    private sealed class SlowContent : HttpContent
    {
        private readonly long _length;
        private readonly int _chunkSize;
        private readonly int _delayMs;

        public SlowContent(long length, int chunkSize, int delayMs)
        {
            _length = length;
            _chunkSize = chunkSize;
            _delayMs = delayMs;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var random = new Random(777);
            var buffer = new byte[_chunkSize];
            random.NextBytes(buffer);
            long sent = 0;
            while (sent < _length)
            {
                var n = (int)Math.Min(_chunkSize, _length - sent);
                await stream.WriteAsync(buffer.AsMemory(0, n));
                await stream.FlushAsync();
                sent += n;
                await Task.Delay(_delayMs);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }

    private sealed class AbortContent : HttpContent
    {
        private readonly long _length;
        private readonly int _bytesBeforeAbort;

        public AbortContent(long length, int bytesBeforeAbort)
        {
            _length = length;
            _bytesBeforeAbort = bytesBeforeAbort;
            Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[32 * 1024];
            new Random(123).NextBytes(buffer);
            var sent = 0;
            while (sent < _bytesBeforeAbort)
            {
                var n = Math.Min(buffer.Length, _bytesBeforeAbort - sent);
                await stream.WriteAsync(buffer.AsMemory(0, n));
                await stream.FlushAsync();
                sent += n;
            }
            await Task.Delay(80);
            // Like OkHttp's Call.cancel(): drop the socket in the middle of the body.
            throw new IOException("Simulated client cancel");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
