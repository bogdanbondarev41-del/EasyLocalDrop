using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalDrop.Core;

internal sealed class LocalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _dataDir;
    private readonly string _settingsPath;
    private readonly string _statePath;

    public readonly object Gate = new();
    public AppSettings Settings { get; private set; }
    public List<StoredDevice> Devices { get; private set; }
    public List<StoredItem> Items { get; private set; }

    public LocalStore(string dataDir, string? storageOverride = null, int? portOverride = null)
    {
        _dataDir = dataDir;
        Directory.CreateDirectory(dataDir);
        _settingsPath = Path.Combine(dataDir, "settings.json");
        _statePath = Path.Combine(dataDir, "state.json");

        Settings = ReadJson<AppSettings>(_settingsPath) ?? new AppSettings();
        if (string.IsNullOrWhiteSpace(Settings.StorageFolder))
        {
            Settings.StorageFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LocalDrop");
        }
        if (!string.IsNullOrWhiteSpace(storageOverride))
        {
            Settings.StorageFolder = Path.GetFullPath(storageOverride);
        }
        if (portOverride is not null && portOverride.Value > 0)
        {
            Settings.Port = portOverride.Value;
        }
        if (Settings.Port is < 1024 or > 65535)
        {
            Settings.Port = 17654;
        }
        if (Settings.ThemeMode is not ("dark" or "light" or "system")) Settings.ThemeMode = "dark";
        if (Settings.CompressionMode is not ("none" or "compress" or "auto")) Settings.CompressionMode = "none";
        if (Settings.AutoCompressThresholdMb is < 1 or > 500) Settings.AutoCompressThresholdMb = 5;

        var state = ReadJson<PersistedState>(_statePath) ?? new PersistedState();
        Devices = state.Devices ?? new();
        Items = state.Items ?? new();
        Devices.RemoveAll(d => string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.TokenHash));
        Items.RemoveAll(i => string.IsNullOrWhiteSpace(i.Id) || string.IsNullOrWhiteSpace(i.StoredPath));

        if (string.IsNullOrWhiteSpace(Settings.StorageFolder))
        {
            Settings.StorageFolder = Path.Combine(dataDir, "Files");
        }
        Settings.StorageFolder = Path.GetFullPath(Settings.StorageFolder);
        if (string.IsNullOrWhiteSpace(Settings.InstanceId))
        {
            Settings.InstanceId = Guid.NewGuid().ToString("N");
            SaveSettings();
        }
    }

    public void SaveSettings()
    {
        lock (Gate)
        {
            WriteJsonAtomic(_settingsPath, Settings);
        }
    }

    public void SaveState()
    {
        lock (Gate)
        {
            WriteJsonAtomic(_statePath, new PersistedState
            {
                Version = 1,
                Devices = Devices,
                Items = Items
            });
        }
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<T>(text, JsonOptions);
        }
        catch
        {
            try
            {
                var backup = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(path, backup, overwrite: true);
            }
            catch
            {
                // ignore
            }
            return null;
        }
    }

    private static void WriteJsonAtomic<T>(string path, T value)
    {
        var temp = path + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
