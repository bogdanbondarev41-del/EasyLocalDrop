using System.Text;

namespace LocalDrop.Core;

public static class AppLog
{
    private static readonly object Sync = new();
    private static string? _path;

    public static void Initialize(string path)
    {
        lock (Sync)
        {
            _path = path;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 2 * 1024 * 1024)
                {
                    var old = path + ".old";
                    File.Delete(old);
                    File.Move(path, old);
                }
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        try
        {
            lock (Sync)
            {
                if (_path is null) return;
                var line = new StringBuilder()
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                    .Append(' ').Append(level).Append(' ').Append(message);
                if (exception is not null)
                {
                    line.AppendLine().Append(exception);
                }
                File.AppendAllText(_path, line.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // ignore
        }
    }
}
