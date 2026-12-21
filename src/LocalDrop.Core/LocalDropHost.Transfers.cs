using System.Buffers;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace LocalDrop.Core;

public sealed partial class LocalDropHost
{
    private const int CopyBufferSize = 256 * 1024;
    private const int PreviewMaxChars = 48_000;

    // ---------------------------------------------------------------------
    // PC -> phone: queue outgoing items
    // ---------------------------------------------------------------------

    public (bool Ok, string Message) SendFiles(IEnumerable<string> paths, string deviceId)
    {
        var device = FindDevice(deviceId);
        if (device is null) return (false, "Сначала подключите устройство");

        var created = new List<StoredItem>();
        var skipped = new List<string>();
        foreach (var rawPath in paths)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                var fullPath = Path.GetFullPath(rawPath);
                if (!File.Exists(fullPath))
                {
                    skipped.Add(Path.GetFileName(fullPath));
                    continue;
                }
                var info = new FileInfo(fullPath);
                created.Add(new StoredItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = ItemKind.File,
                    Direction = ItemDirection.Outgoing,
                    DeviceId = device.Id,
                    DeviceName = device.Name,
                    Name = info.Name,
                    Size = info.Length,
                    StoredPath = fullPath,
                    Managed = false,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not queue outgoing file", ex);
                skipped.Add(Path.GetFileName(rawPath));
            }
        }

        if (created.Count == 0)
        {
            return (false, skipped.Count > 0 ? "Файлы не найдены или недоступны" : "Нет файлов для отправки");
        }

        lock (_store.Gate)
        {
            _store.Items.AddRange(created);
            _store.SaveState();
        }

        Notify();
        var message = created.Count == 1
            ? $"Файл ждёт телефон: {created[0].Name}"
            : $"Файлов ждут телефон: {created.Count}";
        if (skipped.Count > 0) message += $" · пропущено: {skipped.Count}";
        return (true, message);
    }

    private string FolderArchivesDirectory => Path.Combine(_dataDir, "folder-archives");

    /// <summary>
    /// Packs a folder into a temporary ZIP in the app data directory and queues it like a normal
    /// outgoing file. The original folder is never modified; the archive is deleted when the
    /// history entry is removed or the history is cleared.
    /// </summary>
    public async Task<(bool Ok, string Message)> SendFolderAsync(string folderPath, string deviceId)
    {
        var device = FindDevice(deviceId);
        if (device is null) return (false, "Сначала подключите устройство");
        if (string.IsNullOrWhiteSpace(folderPath)) return (false, "Папка не найдена");
        var fullPath = Path.GetFullPath(folderPath);
        if (!Directory.Exists(fullPath)) return (false, "Папка не найдена");

        var folderName = new DirectoryInfo(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Name;
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "Папка";
        var id = Guid.NewGuid().ToString("N");
        var archiveDir = FolderArchivesDirectory;
        var zipPath = Path.Combine(archiveDir, id + ".zip");
        try
        {
            Directory.CreateDirectory(archiveDir);
            var (files, skipped) = await Task.Run(() => ZipFolder(fullPath, zipPath));
            if (files == 0)
            {
                TryDelete(zipPath);
                return (false, skipped > 0
                    ? "Не удалось прочитать файлы в папке — нет доступа или файлы заняты"
                    : "В папке нет файлов для отправки");
            }
            var info = new FileInfo(zipPath);
            var item = new StoredItem
            {
                Id = id,
                Kind = ItemKind.File,
                Direction = ItemDirection.Outgoing,
                DeviceId = device.Id,
                DeviceName = device.Name,
                Name = SanitizeFileName(folderName) + ".zip",
                Size = info.Length,
                StoredPath = zipPath,
                Managed = false,
                IsFolderArchive = true,
                CreatedAt = DateTimeOffset.UtcNow
            };
            lock (_store.Gate)
            {
                _store.Items.Add(item);
                _store.SaveState();
            }
            Notify();
            var message = $"Папка упакована в ZIP и ждёт телефон: {item.Name}";
            if (skipped > 0) message += $" · не прочитано файлов: {skipped}";
            return (true, message);
        }
        catch (Exception ex)
        {
            AppLog.Error("Folder packing failed", ex);
            TryDelete(zipPath);
            return (false, "Не удалось упаковать папку — возможно, часть файлов занята или нет доступа");
        }
    }

    private static (int Files, int Skipped) ZipFolder(string root, string zipPath)
    {
        var files = 0;
        var skipped = 0;
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            List<FileSystemInfo> entries;
            try
            {
                entries = dir.EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex)
            {
                AppLog.Info($"Folder archive: cannot list {dir.FullName}: {ex.GetType().Name}");
                skipped++;
                continue;
            }
            foreach (var entry in entries)
            {
                // Do not follow junctions/symlinks: they can point outside the folder or loop.
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var relative = Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
                if (entry is DirectoryInfo sub)
                {
                    try { archive.CreateEntry(relative.TrimEnd('/') + "/"); }
                    catch { /* a directory entry is cosmetic; files still get packed */ }
                    pending.Push(sub);
                }
                else if (entry is FileInfo file)
                {
                    try
                    {
                        archive.CreateEntryFromFile(file.FullName, relative, CompressionLevel.Optimal);
                        files++;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Info($"Folder archive: skipped {file.FullName}: {ex.GetType().Name}");
                        skipped++;
                    }
                }
            }
        }
        return (files, skipped);
    }

    private void CleanFolderArchiveDirectory()
    {
        try
        {
            if (!Directory.Exists(FolderArchivesDirectory)) return;
            HashSet<string> used;
            lock (_store.Gate)
            {
                used = _store.Items.Where(i => i.IsFolderArchive && !string.IsNullOrEmpty(i.StoredPath))
                    .Select(i => Path.GetFullPath(i.StoredPath))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            foreach (var file in Directory.EnumerateFiles(FolderArchivesDirectory))
            {
                if (!used.Contains(Path.GetFullPath(file))) TryDelete(file);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not clean folder archive directory", ex);
        }
    }

    public async Task<(bool Ok, string Message)> SendTextAsync(string text, string? title, string deviceId)
    {
        var device = FindDevice(deviceId);
        if (device is null) return (false, "Сначала подключите устройство");
        if (string.IsNullOrEmpty(text)) return (false, "Пустой текст отправлять нечего");

        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(_textsDir, id + ".txt");
        try
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            var item = await BuildTextItemAsync(id, path, device, ItemDirection.Outgoing, title, text);
            return (true, "Текст отправлен");
        }
        catch (Exception ex)
        {
            AppLog.Error("Send text failed", ex);
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
            return (false, "Не удалось сохранить текст для отправки");
        }
    }

    public async Task<(bool Ok, string Message)> SendTextFromFileAsync(string sourcePath, string deviceId)
    {
        var device = FindDevice(deviceId);
        if (device is null) return (false, "Сначала подключите устройство");
        if (!File.Exists(sourcePath)) return (false, "Текстовый файл не найден");

        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(_textsDir, id + ".txt");
        try
        {
            await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                             CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                             bufferSize: 64 * 1024, leaveOpen: false))
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024))
            {
                var chars = ArrayPool<char>.Shared.Rent(64 * 1024);
                try
                {
                    int read;
                    while ((read = await reader.ReadAsync(chars.AsMemory(0, 64 * 1024))) > 0)
                    {
                        await writer.WriteAsync(chars.AsMemory(0, read));
                    }
                }
                finally
                {
                    ArrayPool<char>.Shared.Return(chars);
                }
                await writer.FlushAsync();
            }

            var length = new FileInfo(path).Length;
            if (length == 0)
            {
                try { File.Delete(path); } catch { /* ignore */ }
                return (false, "Текстовый файл пустой");
            }

            var title = Path.GetFileNameWithoutExtension(sourcePath);
            var item = await BuildTextItemAsync(id, path, device, ItemDirection.Outgoing, title, null);
            return (true, "Текст из файла отправлен");
        }
        catch (Exception ex)
        {
            AppLog.Error("Send text from file failed", ex);
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
            return (false, "Не удалось прочитать текстовый файл");
        }
    }

    private async Task<StoredItem> BuildTextItemAsync(
        string id, string path, StoredDevice device, ItemDirection direction, string? title, string? textForMeta)
    {
        string head;
        if (textForMeta is not null)
        {
            head = textForMeta.Length > 8192 ? textForMeta[..8192] : textForMeta;
        }
        else
        {
            (head, _) = await ReadTextHeadAsync(path, 8192);
        }

        var item = new StoredItem
        {
            Id = id,
            Kind = ItemKind.Text,
            Direction = direction,
            DeviceId = device.Id,
            DeviceName = device.Name,
            Name = NormalizeTitle(title) ?? DeriveTitle(head),
            Snippet = MakeSnippet(head),
            Size = new FileInfo(path).Length,
            StoredPath = path,
            Managed = true,
            CreatedAt = DateTimeOffset.UtcNow
        };

        lock (_store.Gate)
        {
            _store.Items.Add(item);
            _store.SaveState();
        }
        Notify();
        return item;
    }

    // ---------------------------------------------------------------------
    // Phone -> PC: streaming uploads
    // ---------------------------------------------------------------------

    private async Task UploadFileAsync(HttpContext ctx, StoredDevice device, string? rawId, string? rawName)
    {
        if (!Guid.TryParse(rawId, out var parsedId))
        {
            await WriteJsonErrorAsync(ctx, 400, "Некорректный идентификатор передачи");
            return;
        }
        var id = parsedId.ToString("N");
        var safeName = SanitizeFileName(rawName);
        var length = ctx.Request.ContentLength;
        if (length is null or < 0)
        {
            await WriteJsonErrorAsync(ctx, 411, "Нужен размер файла (Content-Length)");
            return;
        }

        var partPath = Path.Combine(_partsDir, id + ".part");
        var transfer = new ActiveTransfer
        {
            Id = id,
            ItemId = id,
            Name = safeName,
            DeviceId = device.Id,
            DeviceName = device.Name,
            Direction = ItemDirection.Incoming,
            Kind = ItemKind.File,
            TotalBytes = length.Value,
            PartPath = partPath,
            Abort = () => { try { ctx.Abort(); } catch { /* ignore */ } }
        };

        if (!TryRegisterTransfer(transfer, out var conflict))
        {
            await WriteJsonErrorAsync(ctx, 409, conflict);
            return;
        }

        var succeeded = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, transfer.Cts.Token);
            var token = linked.Token;
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                long total = 0;
                await using (var output = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    while (true)
                    {
                        var read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, CopyBufferSize), token);
                        if (read == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        total += read;
                        UpdateProgress(transfer, total);
                    }
                    await output.FlushAsync(token);
                }

                if (total != length.Value)
                {
                    throw new IOException($"Upload ended early: {total} of {length.Value} bytes");
                }

                var (finalName, finalPath) = MovePartToUniqueName(partPath, safeName);
                var item = new StoredItem
                {
                    Id = id,
                    Kind = ItemKind.File,
                    Direction = ItemDirection.Incoming,
                    DeviceId = device.Id,
                    DeviceName = device.Name,
                    Name = finalName,
                    Size = total,
                    StoredPath = finalPath,
                    Managed = true,
                    CreatedAt = DateTimeOffset.UtcNow
                };

                lock (_store.Gate)
                {
                    _store.Items.Add(item);
                    _store.SaveState();
                }
                succeeded = true;
                RemoveTransfer(id);
                Notify();
                await WriteJsonAsync(ctx, 200, new { ok = true, id, name = finalName, size = total, kind = "file" });
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (transfer.CancelRequested || ctx.RequestAborted.IsCancellationRequested)
        {
            CleanupFailedUpload(partPath, id);
            if (!ctx.RequestAborted.IsCancellationRequested)
            {
                await WriteJsonErrorAsync(ctx, 409, "Передача отменена");
            }
        }
        catch (BadHttpRequestException ex)
        {
            // Phone app closes the socket when the user presses Cancel mid-upload; Kestrel
            // reports the truncated Content-Length as BadHttpRequestException. This is a
            // normal cancellation, not a failure to show the "diagnostics" dialog on the PC.
            AppLog.Info($"Upload cancelled by client: {safeName}: {ex.Message}");
            CleanupFailedUpload(partPath, id);
        }
        catch (IOException ex) when (transfer.CancelRequested || ctx.RequestAborted.IsCancellationRequested)
        {
            AppLog.Info($"Upload interrupted by client: {safeName}: {ex.GetType().Name}");
            CleanupFailedUpload(partPath, id);
        }
        catch (Exception ex)
        {
            AppLog.Error("File upload failed", ex);
            CleanupFailedUpload(partPath, id);
            RaiseNotice("Не удалось принять файл с телефона");
            if (!ctx.RequestAborted.IsCancellationRequested)
            {
                await WriteJsonErrorAsync(ctx, 500, "Не удалось сохранить файл");
            }
        }
        finally
        {
            if (!succeeded)
            {
                RemoveTransfer(id);
                Notify();
            }
        }
    }

    private async Task UploadTextAsync(HttpContext ctx, StoredDevice device, string? rawId, string? rawTitle)
    {
        if (!Guid.TryParse(rawId, out var parsedId))
        {
            await WriteJsonErrorAsync(ctx, 400, "Некорректный идентификатор передачи");
            return;
        }
        var id = parsedId.ToString("N");
        var partPath = Path.Combine(_partsDir, id + ".txt.part");
        var expected = ctx.Request.ContentLength;
        var transfer = new ActiveTransfer
        {
            Id = id,
            ItemId = id,
            Name = NormalizeTitle(rawTitle) ?? "Текст",
            DeviceId = device.Id,
            DeviceName = device.Name,
            Direction = ItemDirection.Incoming,
            Kind = ItemKind.Text,
            TotalBytes = expected ?? 0,
            PartPath = partPath,
            Abort = () => { try { ctx.Abort(); } catch { /* ignore */ } }
        };

        if (!TryRegisterTransfer(transfer, out var conflict))
        {
            await WriteJsonErrorAsync(ctx, 409, conflict);
            return;
        }

        var succeeded = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, transfer.Cts.Token);
            var token = linked.Token;
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
            try
            {
                long total = 0;
                await using (var output = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                 CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    while (true)
                    {
                        var read = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, CopyBufferSize), token);
                        if (read == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        total += read;
                        if (expected is null) transfer.TotalBytes = Math.Max(total, 1);
                        UpdateProgress(transfer, total);
                    }
                    await output.FlushAsync(token);
                }

                if (expected is not null && total != expected.Value)
                {
                    throw new IOException($"Text upload ended early: {total} of {expected.Value} bytes");
                }
                if (total == 0)
                {
                    TryDelete(partPath);
                    await WriteJsonErrorAsync(ctx, 400, "Пустой текст");
                    return;
                }

                var finalPath = Path.Combine(_textsDir, id + ".txt");
                File.Move(partPath, finalPath, overwrite: false);
                var item = await BuildTextItemAsync(id, finalPath, device, ItemDirection.Incoming, rawTitle, null);
                succeeded = true;
                RemoveTransfer(id);
                Notify();
                var textHandler = IncomingText;
                if (textHandler is not null && CopyIncomingTextEnabled)
                {
                    try
                    {
                        var fullText = await File.ReadAllTextAsync(finalPath, Encoding.UTF8);
                        textHandler.Invoke(item.Name, fullText);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Incoming text clipboard hook failed", ex);
                    }
                }
                await WriteJsonAsync(ctx, 200, new { ok = true, id, name = item.Name, size = item.Size, kind = "text" });
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (OperationCanceledException) when (transfer.CancelRequested || ctx.RequestAborted.IsCancellationRequested)
        {
            CleanupFailedUpload(partPath, id);
            if (!ctx.RequestAborted.IsCancellationRequested)
            {
                await WriteJsonErrorAsync(ctx, 409, "Передача отменена");
            }
        }
        catch (BadHttpRequestException ex)
        {
            AppLog.Info($"Text upload cancelled by client: {ex.Message}");
            CleanupFailedUpload(partPath, id);
        }
        catch (IOException ex) when (transfer.CancelRequested || ctx.RequestAborted.IsCancellationRequested)
        {
            AppLog.Info($"Text upload interrupted by client: {ex.GetType().Name}");
            CleanupFailedUpload(partPath, id);
        }
        catch (Exception ex)
        {
            AppLog.Error("Text upload failed", ex);
            CleanupFailedUpload(partPath, id);
            RaiseNotice("Не удалось принять текст с телефона");
            if (!ctx.RequestAborted.IsCancellationRequested)
            {
                await WriteJsonErrorAsync(ctx, 500, "Не удалось сохранить текст");
            }
        }
        finally
        {
            if (!succeeded)
            {
                RemoveTransfer(id);
                Notify();
            }
        }
    }

    // ---------------------------------------------------------------------
    // PC -> phone: streaming download
    // ---------------------------------------------------------------------

    private async Task DownloadItemAsync(HttpContext ctx, StoredDevice device, string? rawId, bool inline)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            await WriteJsonErrorAsync(ctx, 404, "Не найдено");
            return;
        }

        StoredItem? item;
        lock (_store.Gate)
        {
            item = _store.Items.FirstOrDefault(i => i.Id == rawId && i.DeviceId == device.Id);
        }
        if (item is null || !File.Exists(item.StoredPath))
        {
            await WriteJsonErrorAsync(ctx, 404, "Файл не найден");
            return;
        }

        long length;
        try { length = new FileInfo(item.StoredPath).Length; }
        catch (Exception ex)
        {
            AppLog.Error("Could not stat item for download", ex);
            await WriteJsonErrorAsync(ctx, 404, "Файл недоступен");
            return;
        }

        var start = 0L;
        var end = length - 1;
        var partial = false;
        var rangeHeader = ctx.Request.Headers.Range.ToString();
        if (!string.IsNullOrWhiteSpace(rangeHeader) && length > 0)
        {
            if (!TryParseSingleRange(rangeHeader, length, out start, out end))
            {
                ctx.Response.StatusCode = 416;
                ctx.Response.Headers.ContentRange = $"bytes */{length}";
                await WriteJsonErrorAsync(ctx, 416, "Некорректный диапазон");
                return;
            }
            partial = true;
        }

        var contentLength = length == 0 ? 0 : end - start + 1;
        var downloadName = item.Kind == ItemKind.Text
            ? SanitizeFileName(EnsureTxtExtension(item.Name))
            : SanitizeFileName(item.Name);
        var dispositionType = inline ? "inline" : "attachment";
        var disposition = new ContentDispositionHeaderValue(dispositionType);
        disposition.SetHttpFileName(downloadName);

        ctx.Response.StatusCode = partial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        ctx.Response.ContentType = item.Kind == ItemKind.Text ? "text/plain; charset=utf-8" : "application/octet-stream";
        ctx.Response.ContentLength = contentLength;
        ctx.Response.Headers.ContentDisposition = disposition.ToString();
        ctx.Response.Headers.AcceptRanges = "bytes";
        if (partial) ctx.Response.Headers.ContentRange = $"bytes {start}-{end}/{length}";

        var transfer = new ActiveTransfer
        {
            Id = Guid.NewGuid().ToString("N"),
            ItemId = item.Id,
            Name = item.Name,
            DeviceId = device.Id,
            DeviceName = device.Name,
            Direction = ItemDirection.Outgoing,
            Kind = item.Kind,
            TotalBytes = length,
            Bytes = start,
            LastSampleBytes = start,
            Abort = () => { try { ctx.Abort(); } catch { /* ignore */ } }
        };
        RegisterOutgoingTransfer(transfer);
        Notify();

        var completed = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, transfer.Cts.Token);
            var token = linked.Token;
            if (contentLength > 0)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
                try
                {
                    await using var input = new FileStream(item.StoredPath, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, CopyBufferSize,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    input.Seek(start, SeekOrigin.Begin);
                    var remaining = contentLength;
                    var position = start;
                    while (remaining > 0)
                    {
                        var toRead = (int)Math.Min(CopyBufferSize, remaining);
                        var read = await input.ReadAsync(buffer.AsMemory(0, toRead), token);
                        if (read == 0) break;
                        await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, read), token);
                        remaining -= read;
                        position += read;
                        UpdateProgress(transfer, position);
                    }
                    if (remaining != 0)
                    {
                        throw new IOException($"File changed while sending: {remaining} bytes missing");
                    }
                    await ctx.Response.Body.FlushAsync(token);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            else
            {
                await ctx.Response.Body.FlushAsync(token);
            }

            completed = true;
            if (end == length - 1)
            {
                MarkDownloaded(item.Id);
            }
        }
        catch (OperationCanceledException)
        {
            // Client went away, or the PC cancelled the transfer. Nothing is marked as delivered.
            if (transfer.CancelRequested) ctx.Abort();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Browser cancelled the download or the connection was closed.
            AppLog.Info($"Download interrupted: {item.Name}: {ex.GetType().Name}");
        }
        catch (Exception ex)
        {
            AppLog.Error("Download failed", ex);
            RaiseNotice($"Не удалось отправить файл: {item.Name}");
            try { ctx.Abort(); } catch { /* ignore */ }
        }
        finally
        {
            RemoveTransfer(transfer.Id);
            transfer.Cts.Dispose();
            Notify();
            if (!completed) { /* item stays available for retry */ }
        }
    }

    private async Task SendTextPreviewAsync(HttpContext ctx, StoredDevice device, string? rawId)
    {
        StoredItem? item;
        lock (_store.Gate)
        {
            item = _store.Items.FirstOrDefault(i =>
                i.Id == rawId && i.DeviceId == device.Id && i.Kind == ItemKind.Text);
        }
        if (item is null || !File.Exists(item.StoredPath))
        {
            await WriteJsonErrorAsync(ctx, 404, "Текст не найден");
            return;
        }

        try
        {
            var (head, truncated) = await ReadTextHeadAsync(item.StoredPath, PreviewMaxChars);
            MarkDownloaded(item.Id);
            await WriteJsonAsync(ctx, 200, new TextPreviewInfo(
                item.Id, item.Name, item.Size, head, truncated, head.Length));
        }
        catch (Exception ex)
        {
            AppLog.Error("Text preview failed", ex);
            await WriteJsonErrorAsync(ctx, 500, "Не удалось прочитать текст");
        }
    }

    private void MarkDownloaded(string itemId)
    {
        var changed = false;
        lock (_store.Gate)
        {
            var item = _store.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is not null && item.DownloadedAt is null)
            {
                item.DownloadedAt = DateTimeOffset.UtcNow;
                _store.SaveState();
                changed = true;
            }
        }
        if (changed) Notify();
    }

    private static bool TryParseSingleRange(string header, long length, out long start, out long end)
    {
        start = 0;
        end = length - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
        var spec = header["bytes=".Length..].Trim();
        if (spec.Contains(',')) return false;
        var dash = spec.IndexOf('-');
        if (dash < 0) return false;
        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();
        if (left.Length == 0)
        {
            if (!long.TryParse(right, out var suffix) || suffix <= 0) return false;
            start = Math.Max(0, length - suffix);
            end = length - 1;
            return true;
        }
        if (!long.TryParse(left, out start) || start < 0 || start >= length) return false;
        if (right.Length == 0)
        {
            end = length - 1;
            return true;
        }
        if (!long.TryParse(right, out end) || end < start) return false;
        end = Math.Min(end, length - 1);
        return true;
    }

    // ---------------------------------------------------------------------
    // Transfer registry
    // ---------------------------------------------------------------------

    private bool TryRegisterTransfer(ActiveTransfer transfer, out string conflict)
    {
        conflict = "";
        lock (_store.Gate)
        {
            if (_store.Items.Any(i => i.Id == transfer.Id))
            {
                conflict = "Передача с таким идентификатором уже существует";
                return false;
            }
        }
        lock (_transferLock)
        {
            if (_active.ContainsKey(transfer.Id))
            {
                conflict = "Передача уже идёт";
                return false;
            }
            _active[transfer.Id] = transfer;
        }
        Notify();
        return true;
    }

    private void RegisterOutgoingTransfer(ActiveTransfer transfer)
    {
        lock (_transferLock) _active[transfer.Id] = transfer;
    }

    private void RemoveTransfer(string id)
    {
        lock (_transferLock) _active.Remove(id);
    }

    private void UpdateProgress(ActiveTransfer transfer, long bytes)
    {
        lock (_transferLock)
        {
            if (!_active.ContainsKey(transfer.Id)) return;
            var now = Environment.TickCount64;
            transfer.Bytes = bytes;
            transfer.LastProgressAtUtc = DateTimeOffset.UtcNow;
            if (transfer.LastSampleTicks == 0)
            {
                transfer.LastSampleTicks = now;
                transfer.LastSampleBytes = bytes;
            }
            var elapsed = (now - transfer.LastSampleTicks) / 1000.0;
            if (elapsed >= 0.22)
            {
                var instant = (bytes - transfer.LastSampleBytes) / elapsed;
                transfer.BytesPerSecond = transfer.BytesPerSecond <= 0
                    ? instant
                    : transfer.BytesPerSecond * 0.55 + instant * 0.45;
                transfer.LastSampleTicks = now;
                transfer.LastSampleBytes = bytes;
            }
            if (transfer.BytesPerSecond <= 0 && bytes > 0)
            {
                // Show a useful initial speed even if the first socket buffer fills before
                // the sliding-window sampler gets its second measurement.
                var totalElapsed = (DateTimeOffset.UtcNow - transfer.StartedAt).TotalSeconds;
                transfer.BytesPerSecond = bytes / Math.Max(0.001, totalElapsed);
            }
        }
        Notify(throttle: true);
    }

    public bool CancelTransfer(string id, string? deviceId = null)
    {
        ActiveTransfer? transfer;
        lock (_transferLock)
        {
            if (!_active.TryGetValue(id, out transfer)) return false;
            if (deviceId is not null && transfer.DeviceId != deviceId) return false;
            if (transfer.CancelRequested) return true;
            transfer.CancelRequested = true;
        }
        try { transfer.Cts.Cancel(); } catch { /* ignore */ }
        try { transfer.Abort?.Invoke(); } catch { /* ignore */ }
        Notify();
        return true;
    }

    private void StartTransferWatchdog()
    {
        _transferWatchdog?.Dispose();
        _transferWatchdog = new Timer(_ => CancelStalledTransfers(), null,
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private void CancelStalledTransfers()
    {
        if (!_running) return;
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-45);
        List<(string Id, string Name)> stalled;
        lock (_transferLock)
        {
            stalled = _active.Values
                .Where(t => !t.CancelRequested && t.LastProgressAtUtc < cutoff)
                .Select(t => (t.Id, t.Name))
                .ToList();
        }
        foreach (var (id, name) in stalled)
        {
            if (CancelTransfer(id))
            {
                AppLog.Info($"Stalled transfer cancelled: {name}");
                RaiseNotice($"Передача зависла и отменена: {name}");
            }
        }
    }

    private void CleanupFailedUpload(string partPath, string transferId)
    {
        TryDelete(partPath);
        RemoveTransfer(transferId);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    private (string Name, string Path) MovePartToUniqueName(string partPath, string safeName)
    {
        for (var n = 0; n < 10_000; n++)
        {
            var candidate = n == 0 ? safeName : AddNumberSuffix(safeName, n);
            var candidatePath = Path.Combine(_store.Settings.StorageFolder, candidate);
            try
            {
                File.Move(partPath, candidatePath, overwrite: false);
                return (candidate, candidatePath);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                // Name taken; try the next one.
            }
        }
        throw new IOException("Could not find a free file name");
    }

    // ---------------------------------------------------------------------
    // Text helpers and naming
    // ---------------------------------------------------------------------

    private static async Task<(string Text, bool Truncated)> ReadTextHeadAsync(string path, int maxChars)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024);
        var buffer = new char[maxChars + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(total, buffer.Length - total));
            if (read == 0) break;
            total += read;
        }
        return (new string(buffer, 0, Math.Min(total, maxChars)), total > maxChars);
    }

    private static string? NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var cleaned = Regex.Replace(title, @"[\p{C}]+", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length > 70 ? cleaned[..69].TrimEnd() + "…" : cleaned;
    }

    private static string DeriveTitle(string text)
    {
        if (string.IsNullOrEmpty(text)) return "Текст";
        foreach (var rawLine in text.Split('\n'))
        {
            var line = Regex.Replace(rawLine, @"[\p{C}]+", " ").Trim();
            if (line.Length == 0) continue;
            line = Regex.Replace(line, @"\s+", " ");
            return line.Length > 70 ? line[..69].TrimEnd() + "…" : line;
        }
        return "Текст";
    }

    private static string MakeSnippet(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var normalized = Regex.Replace(text, @"\s+", " ").Trim();
        if (normalized.Length == 0) return "";
        return normalized.Length > 280 ? normalized[..279].TrimEnd() + "…" : normalized;
    }

    public static string SanitizeFileName(string? rawName)
    {
        var name = rawName ?? "";
        name = name.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(char.IsControl(ch) || Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }
        name = builder.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0) name = "file";

        var reserved = new[]
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };
        var dot = name.IndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        if (reserved.Contains(stem, StringComparer.OrdinalIgnoreCase)) name = "_" + name;

        if (name.Length > 120)
        {
            var lastDot = name.LastIndexOf('.');
            var ext = lastDot > 0 && name.Length - lastDot <= 24 ? name[lastDot..] : "";
            var stemLength = 120 - ext.Length;
            name = name[..Math.Min(stemLength, name.Length - ext.Length)].TrimEnd(' ', '.') + ext;
        }
        return name.Length == 0 ? "file" : name;
    }

    private static string AddNumberSuffix(string fileName, int number)
    {
        var lastDot = fileName.LastIndexOf('.');
        if (lastDot > 0)
        {
            var stem = fileName[..lastDot];
            var ext = fileName[lastDot..];
            if (stem.Length + ext.Length + 8 > 120) stem = stem[..Math.Max(1, 120 - ext.Length - 8)];
            return $"{stem} ({number}){ext}";
        }
        if (fileName.Length + 8 > 120) fileName = fileName[..112];
        return $"{fileName} ({number})";
    }

    private static string EnsureTxtExtension(string name)
    {
        return name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? name : name + ".txt";
    }
}
