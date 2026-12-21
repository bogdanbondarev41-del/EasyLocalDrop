using System.Text;
using LocalDrop.Core;

// A tiny host-only harness for the PC -> phone browser scenario. It is not part of the shipped app.
// Usage: LocalDrop.TestServer <data-dir> <storage-dir> <fixtures-dir> <port> <ready-file> <stop-file>

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 6)
{
    Console.Error.WriteLine("usage: <data-dir> <storage-dir> <fixtures-dir> <port> <ready-file> <stop-file>");
    return 2;
}

var dataDir = args[0];
var storage = args[1];
var fixtures = args[2];
var port = int.Parse(args[3]);
var readyFile = args[4];
var stopFile = args[5];

Directory.CreateDirectory(dataDir);
Directory.CreateDirectory(storage);
var host = new LocalDropHost(dataDir, storage, preferredPort: port, pairingTtlSeconds: 180);
await host.StartAsync(port, persistPort: false);
Console.WriteLine("READY " + host.Port);
Console.Out.Flush();

var sent = false;
var sw = System.Diagnostics.Stopwatch.StartNew();
while (sw.Elapsed < TimeSpan.FromMinutes(5))
{
    if (File.Exists(stopFile)) break;
    var device = host.GetSnapshot().Devices.FirstOrDefault();
    if (!sent && device is not null)
    {
        // Give the phone's SSE connection a moment to attach.
        await Task.Delay(700);
        var id = device.Id;
        var results = new List<string>();

        var note = "Короткое сообщение с ПК\n\nВторая строка\n\tТабуляция и <xml>\n";
        var r = await host.SendTextAsync(note, null, id);
        results.Add("smallText=" + r.Ok);

        foreach (var sizeMb in new[] { 1, 10, 50 })
        {
            var path = Path.Combine(fixtures, $"text-{sizeMb}MB.txt");
            if (File.Exists(path))
            {
                var rr = await host.SendTextFromFileAsync(path, id);
                results.Add($"text{sizeMb}={rr.Ok}");
            }
        }

        var fileNames = new[] { "big-8MB.bin", "cancel-3MB.bin", "маленький файл.txt" };
        var paths = fileNames.Select(n => Path.Combine(fixtures, n)).Where(File.Exists).ToArray();
        if (paths.Length > 0)
        {
            var rr = host.SendFiles(paths, id);
            results.Add("files=" + rr.Ok + ":" + paths.Length);
        }

        File.WriteAllText(readyFile, string.Join("; ", results));
        Console.WriteLine("SENT " + string.Join("; ", results));
        Console.Out.Flush();
        sent = true;
    }
    await Task.Delay(150);
}

await host.StopAsync();
return 0;
