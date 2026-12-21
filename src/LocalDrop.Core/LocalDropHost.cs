using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LocalDrop.Core;

public sealed partial class LocalDropHost : IAsyncDisposable
{
    public const string Version = "1.2.3";
    public const string AppName = "EasyLocalDrop";
    public const int DiscoveryPort = 17655;
    public const string SessionCookieName = "ld_session";

    private readonly LocalStore _store;
    private readonly string _dataDir;
    private string _partsDir => Path.Combine(_store.Settings.StorageFolder, ".parts");
    private string _textsDir => Path.Combine(_store.Settings.StorageFolder, "Texts");
    private readonly string _runtimePath;
    private readonly TimeSpan _pairingLifetime;

    private readonly object _transferLock = new();
    private readonly Dictionary<string, ActiveTransfer> _active = new();
    private readonly ConcurrentDictionary<Guid, SseClient> _sseClients = new();

    private readonly object _inviteLock = new();
    private readonly object _handoffLock = new();
    private readonly object _pairLock = new();
    private readonly Dictionary<string, HandoffInvite> _handoffs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingPairRequest> _pairRequests = new(StringComparer.Ordinal);
    private PairingInvite? _invite;
    private Timer? _transferWatchdog;
    private WebApplication? _app;
    private int _port;
    private bool _running;
    private long _lastNotifyTick;
    private string _lastRuntimeSignature = "";

    public event Action? Changed;
    public event Action<string>? Notice;
    public event Action<string, string>? IncomingText;

    public string DataDirectory => _dataDir;
    public string StorageFolder => _store.Settings.StorageFolder;
    public bool IsRunning => _running;
    public int Port => _port;
    public string InstanceId => _store.Settings.InstanceId;
    public string PcName => Environment.MachineName;

    public LocalDropHost(string dataDir, string? storageOverride = null, int? preferredPort = null, int? pairingTtlSeconds = null)
    {
        _dataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(_dataDir);
        AppLog.Initialize(Path.Combine(_dataDir, "localdrop.log"));
        _runtimePath = Path.Combine(_dataDir, "runtime.json");
        _pairingLifetime = TimeSpan.FromSeconds(Math.Max(15, pairingTtlSeconds ?? 180));
        _store = new LocalStore(_dataDir, storageOverride, preferredPort);

        try
        {
            EnsureStorageDirs();
        }
        catch (Exception ex)
        {
            AppLog.Error("Configured storage folder is unavailable; falling back to default", ex);
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LocalDrop");
            if (string.IsNullOrWhiteSpace(fallback) || fallback == _store.Settings.StorageFolder)
            {
                fallback = Path.Combine(_dataDir, "Storage");
            }
            _store.Settings.StorageFolder = Path.GetFullPath(fallback);
            EnsureStorageDirs();
            _store.SaveSettings();
        }

        CleanPartsDirectory();
        CleanFolderArchiveDirectory();
    }

    public void SaveStateQuietly()
    {
        try { _store.SaveState(); }
        catch (Exception ex) { AppLog.Error("State save failed", ex); }
    }

    private void EnsureStorageDirs()
    {
        var root = _store.Settings.StorageFolder;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Texts"));
        Directory.CreateDirectory(Path.Combine(root, ".parts"));
    }

    private void CleanPartsDirectory()
    {
        try
        {
            if (!Directory.Exists(_partsDir)) return;
            foreach (var file in Directory.EnumerateFiles(_partsDir))
            {
                try { File.Delete(file); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not clean parts directory", ex);
        }
    }

    // ---------------------------------------------------------------------
    // Change notifications
    // ---------------------------------------------------------------------

    private void Notify(bool throttle = false)
    {
        if (throttle)
        {
            var now = Environment.TickCount64;
            var last = Volatile.Read(ref _lastNotifyTick);
            if (now - last < 140) return;
            if (Interlocked.CompareExchange(ref _lastNotifyTick, now, last) != last) return;
        }
        else
        {
            Interlocked.Exchange(ref _lastNotifyTick, Environment.TickCount64);
        }

        foreach (var client in _sseClients.Values)
        {
            try { client.Channel.Writer.TryWrite(true); } catch { /* ignore */ }
        }

        try { Changed?.Invoke(); }
        catch (Exception ex) { AppLog.Error("Changed handler failed", ex); }
    }

    private void RaiseNotice(string message)
    {
        try { Notice?.Invoke(message); }
        catch (Exception ex) { AppLog.Error("Notice handler failed", ex); }
    }

    // ---------------------------------------------------------------------
    // Addresses and pairing
    // ---------------------------------------------------------------------

    private (IReadOnlyList<AddressInfo> Addresses, string? Selected) ResolveAddresses()
    {
        var addresses = LanAddresses.GetCandidates();
        var preferred = _store.Settings.PreferredAddress;
        string? selected = null;
        if (!string.IsNullOrWhiteSpace(preferred) && addresses.Any(a => a.Address == preferred))
        {
            selected = preferred;
        }
        else if (addresses.Count > 0)
        {
            selected = addresses[0].Address;
        }
        return (addresses, selected);
    }

    public void SetPreferredAddress(string? address)
    {
        var addresses = LanAddresses.GetCandidates();
        if (address is not null && addresses.All(a => a.Address != address)) return;
        lock (_store.Gate)
        {
            _store.Settings.PreferredAddress = address;
            _store.SaveSettings();
        }
        GetPairingInfo(forceNew: false);
        Notify();
    }

    public void CycleAddress()
    {
        var (addresses, selected) = ResolveAddresses();
        if (addresses.Count == 0) return;
        var index = addresses.ToList().FindIndex(a => a.Address == selected);
        var next = addresses[(index + 1 + addresses.Count) % addresses.Count];
        SetPreferredAddress(next.Address);
    }

    private sealed record PairingInvite(string Code, DateTimeOffset ExpiresAt);
    private sealed record HandoffInvite(string DeviceId, DateTimeOffset ExpiresAt);

    public PairingInfo GetPairingInfo(bool forceNew = false)
    {
        var (addresses, selected) = ResolveAddresses();
        PairingInfo info;
        lock (_inviteLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (forceNew || _invite is null || _invite.ExpiresAt <= now)
            {
                _invite = new PairingInvite(RandomToken(18), now.Add(_pairingLifetime));
            }
            var host = selected ?? "127.0.0.1";
            var url = $"http://{host}:{_port}/p/{_invite.Code}";
            info = new PairingInfo(url, _invite.Code, _invite.ExpiresAt, selected is not null);
        }
        WriteRuntimeInfo(info);
        return info;
    }

    private void WriteRuntimeInfo(PairingInfo info)
    {
        try
        {
            var signature = $"{info.Code}|{info.Url}|{_port}";
            if (signature == _lastRuntimeSignature) return;
            _lastRuntimeSignature = signature;
            var json = JsonSerializer.Serialize(new
            {
                port = _port,
                url = info.Url,
                expiresAt = info.ExpiresAt,
                hasLan = info.HasLan
            });
            var temp = _runtimePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _runtimePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Runtime info write failed", ex);
        }
    }

    private static string RandomToken(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Sha256Hex(string value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    private sealed record PairResult(string RawToken, StoredDevice Device);

    public bool ConfirmPairing
    {
        get { lock (_store.Gate) return _store.Settings.ConfirmPairing; }
    }

    public bool CopyIncomingTextEnabled
    {
        get { lock (_store.Gate) return _store.Settings.CopyIncomingText; }
    }

    public void SetConfirmPairing(bool enabled)
    {
        lock (_store.Gate)
        {
            _store.Settings.ConfirmPairing = enabled;
            _store.SaveSettings();
        }
        Notify();
    }

    public void SetCopyIncomingText(bool enabled)
    {
        lock (_store.Gate)
        {
            _store.Settings.CopyIncomingText = enabled;
            _store.SaveSettings();
        }
        Notify();
    }

    public void SetThemeMode(string mode)
    {
        if (mode is not ("dark" or "light" or "system")) return;
        lock (_store.Gate)
        {
            _store.Settings.ThemeMode = mode;
            _store.SaveSettings();
        }
        Notify();
    }

    public void SetCompressionMode(string mode)
    {
        if (mode is not ("none" or "compress" or "auto")) return;
        lock (_store.Gate)
        {
            _store.Settings.CompressionMode = mode;
            _store.SaveSettings();
        }
        Notify();
    }

    public void SetAutoCompressThresholdMb(int megabytes)
    {
        lock (_store.Gate)
        {
            _store.Settings.AutoCompressThresholdMb = Math.Clamp(megabytes, 1, 500);
            _store.SaveSettings();
        }
        Notify();
    }

    private static string? NormalizeRequestedDeviceName(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var clean = requested.Trim();
        if (clean.Length == 0 || clean.Length > 40) return null;
        if (clean.Any(ch => !(char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '.'))) return null;
        return clean;
    }

    private PendingPairRequest? CreatePairingRequest(string? code, string? userAgent, string? remoteIp, string? requestedName, string kind)
    {
        if (kind == "qr")
        {
            if (string.IsNullOrWhiteSpace(code) || code.Length > 128) return null;
            lock (_inviteLock)
            {
                var now = DateTimeOffset.UtcNow;
                if (_invite is null || _invite.ExpiresAt <= now) return null;
                var expected = Encoding.UTF8.GetBytes(_invite.Code);
                var actual = Encoding.UTF8.GetBytes(code);
                if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
                {
                    return null;
                }
                _invite = null; // one-time code
            }
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var request = new PendingPairRequest
        {
            Id = Guid.NewGuid().ToString("N"),
            Secret = RandomToken(24),
            DeviceName = NormalizeRequestedDeviceName(requestedName) ?? DeviceNameFromUserAgent(userAgent),
            IpAddress = string.IsNullOrWhiteSpace(remoteIp) ? "неизвестен" : remoteIp,
            UserAgent = userAgent ?? "",
            Kind = kind,
            CreatedAt = nowUtc,
            ExpiresAt = nowUtc.Add(_pairingLifetime)
        };
        lock (_pairLock)
        {
            PrunePairRequestsLocked(nowUtc);
            _pairRequests[request.Id] = request;
        }

        if (!ConfirmPairing)
        {
            ApprovePairingRequest(request.Id);
        }
        else
        {
            Notify();
        }

        if (kind == "qr") GetPairingInfo(forceNew: true);
        return request;
    }

    private void PrunePairRequestsLocked(DateTimeOffset now)
    {
        foreach (var item in _pairRequests.Values)
        {
            if (item.State == "pending" && now >= item.ExpiresAt) item.State = "expired";
        }
        foreach (var expired in _pairRequests
                     .Where(kv => kv.Value.State != "pending" && now >= kv.Value.ExpiresAt.AddMinutes(5))
                     .Select(kv => kv.Key)
                     .ToList())
        {
            _pairRequests.Remove(expired);
        }
    }

    public IReadOnlyList<PendingPairRequestInfo> GetPendingPairingRequests()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_pairLock)
        {
            PrunePairRequestsLocked(now);
            return _pairRequests.Values
                .Where(r => r.State == "pending")
                .OrderBy(r => r.CreatedAt)
                .Select(r => new PendingPairRequestInfo(r.Id, r.DeviceName, r.IpAddress, r.CreatedAt, r.ExpiresAt, r.Kind))
                .ToArray();
        }
    }

    public PairingRequestStatusInfo? GetPairingRequestStatus(string? id, string? secret)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret)) return null;
        var now = DateTimeOffset.UtcNow;
        lock (_pairLock)
        {
            if (!_pairRequests.TryGetValue(id, out var request)) return null;
            var expected = Encoding.UTF8.GetBytes(request.Secret);
            var actual = Encoding.UTF8.GetBytes(secret);
            if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual)) return null;
            if (request.State == "pending" && now >= request.ExpiresAt) request.State = "expired";
            return new PairingRequestStatusInfo(request.State, request.RawToken, request.DeviceId, request.ExpiresAt);
        }
    }

    public bool ApprovePairingRequest(string id)
    {
        PendingPairRequest? request;
        var now = DateTimeOffset.UtcNow;
        lock (_pairLock)
        {
            PrunePairRequestsLocked(now);
            if (!_pairRequests.TryGetValue(id, out request) || request.State != "pending") return false;
        }

        var rawToken = RandomToken(32);
        StoredDevice device;
        lock (_store.Gate)
        {
            device = new StoredDevice
            {
                Id = Guid.NewGuid().ToString("N"),
                TokenHash = Sha256Hex(rawToken),
                PairedAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
                UserAgent = request.UserAgent
            };
            device.Name = MakeUniqueDeviceName(request.DeviceName);
            _store.Devices.Add(device);
            _store.SaveState();
        }
        lock (_pairLock)
        {
            if (request.State != "pending")
            {
                // Another caller approved it first; undo the extra device.
                lock (_store.Gate)
                {
                    _store.Devices.RemoveAll(d => d.Id == device.Id);
                    _store.SaveState();
                }
                return false;
            }
            request.State = "approved";
            request.RawToken = rawToken;
            request.DeviceId = device.Id;
            request.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        }
        AppLog.Info($"Paired device after confirmation: {device.Name} ({device.Id})");
        Notify();
        return true;
    }

    public bool RejectPairingRequest(string id)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_pairLock)
        {
            PrunePairRequestsLocked(now);
            if (!_pairRequests.TryGetValue(id, out var request) || request.State != "pending") return false;
            request.State = "rejected";
            request.ExpiresAt = now.AddMinutes(5);
        }
        AppLog.Info($"Pairing request rejected: {id}");
        Notify();
        return true;
    }

    // A short-lived, one-time handoff lets a freshly opened browser (for example Chrome after
    // VivoBrowser) receive a session for the same device without another QR scan.
    public (string Token, DateTimeOffset ExpiresAt) CreateHandoff(string deviceId)
    {
        var now = DateTimeOffset.UtcNow;
        var token = RandomToken(24);
        var expiresAt = now.AddSeconds(120);
        lock (_handoffLock)
        {
            if (_handoffs.Count > 0)
            {
                foreach (var expired in _handoffs.Where(p => p.Value.ExpiresAt <= now).Select(p => p.Key).ToList())
                {
                    _handoffs.Remove(expired);
                }
            }
            _handoffs[token] = new HandoffInvite(deviceId, expiresAt);
        }
        return (token, expiresAt);
    }

    private PairResult? RedeemHandoff(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
        string deviceId;
        lock (_handoffLock)
        {
            if (!_handoffs.Remove(token, out var invite)) return null;
            if (invite.ExpiresAt <= DateTimeOffset.UtcNow) return null;
            deviceId = invite.DeviceId;
        }

        var rawToken = RandomToken(32);
        var hash = Sha256Hex(rawToken);
        lock (_store.Gate)
        {
            var device = _store.Devices.FirstOrDefault(d => d.Id == deviceId);
            if (device is null) return null;
            device.ExtraTokenHashes ??= new List<string>();
            device.ExtraTokenHashes.Remove(hash);
            device.ExtraTokenHashes.Add(hash);
            if (device.ExtraTokenHashes.Count > 6)
            {
                device.ExtraTokenHashes.RemoveRange(0, device.ExtraTokenHashes.Count - 6);
            }
            device.LastSeenAt = DateTimeOffset.UtcNow;
            _store.SaveState();
            return new PairResult(rawToken, device);
        }
    }

    private string MakeUniqueDeviceName(string baseName)
    {
        var existing = _store.Devices.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(baseName)) return baseName;
        for (var n = 2; n < 1000; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return baseName + " " + Guid.NewGuid().ToString("N")[..4];
    }

    private static string DeviceNameFromUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return "Устройство";
        var ua = userAgent;

        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";

        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
        {
            var match = Regex.Match(ua, @"Android[\s/]+[^;)]+;\s*([^;)]+?)(?:\s+Build|\)|;)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                var model = match.Groups[1].Value.Trim();
                if (model.Length > 0 && model is not ("K" or "wv" or "Mobile") &&
                    model.All(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '.'))
                {
                    return model.Length > 40 ? model[..40].Trim() : model;
                }
            }
            return "Android-телефон";
        }

        if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "Компьютер Windows";
        if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)) return "Mac";
        if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase)) return "Компьютер Linux";
        return "Устройство";
    }

    private StoredDevice? Authenticate(HttpContext ctx)
    {
        if (!ctx.Request.Cookies.TryGetValue(SessionCookieName, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var hash = Sha256Hex(raw);
        lock (_store.Gate)
        {
            var device = _store.Devices.FirstOrDefault(d =>
                TokenHashMatches(d.TokenHash, hash) ||
                (d.ExtraTokenHashes is not null && d.ExtraTokenHashes.Any(h => TokenHashMatches(h, hash))));
            if (device is not null)
            {
                device.LastSeenAt = DateTimeOffset.UtcNow;
            }
            return device;
        }
    }

    private static bool TokenHashMatches(string storedHash, string candidateHash)
    {
        return storedHash.Length == candidateHash.Length &&
               CryptographicOperations.FixedTimeEquals(
                   Encoding.ASCII.GetBytes(storedHash),
                   Encoding.ASCII.GetBytes(candidateHash));
    }

    private StoredDevice? FindDevice(string id)
    {
        lock (_store.Gate)
        {
            return _store.Devices.FirstOrDefault(d => d.Id == id);
        }
    }

    public bool RevokeDevice(string deviceId)
    {
        bool removed;
        lock (_store.Gate)
        {
            removed = _store.Devices.RemoveAll(d => d.Id == deviceId) > 0;
            if (removed) _store.SaveState();
        }
        if (!removed) return false;

        List<string> activeIds;
        lock (_transferLock)
        {
            activeIds = _active.Values.Where(t => t.DeviceId == deviceId).Select(t => t.Id).ToList();
        }
        foreach (var id in activeIds) CancelTransfer(id);

        foreach (var pair in _sseClients)
        {
            if (pair.Value.DeviceId == deviceId)
            {
                pair.Value.Channel.Writer.TryComplete();
            }
        }

        AppLog.Info($"Revoked device {deviceId}");
        Notify();
        return true;
    }

    // ---------------------------------------------------------------------
    // Snapshots for the PC window and for phones
    // ---------------------------------------------------------------------

    private static string KindString(ItemKind kind) => kind == ItemKind.Text ? "text" : "file";
    private static string ItemDirectionString(ItemDirection direction) => direction == ItemDirection.Outgoing ? "out" : "in";
    private static string TransferDirectionString(ItemDirection direction) => direction == ItemDirection.Outgoing ? "download" : "upload";

    public AppSnapshot GetSnapshot()
    {
        var (addresses, selected) = ResolveAddresses();
        var now = DateTimeOffset.UtcNow;
        PairingInfo? pairing = null;
        if (_running)
        {
            pairing = GetPairingInfo(forceNew: false);
        }

        var onlineFromSse = new HashSet<string>(_sseClients.Values.Select(c => c.DeviceId));
        DeviceInfo[] devices;
        lock (_store.Gate)
        {
            devices = _store.Devices
                .Select(d => new DeviceInfo(
                    d.Id,
                    d.Name,
                    onlineFromSse.Contains(d.Id) || (now - d.LastSeenAt).TotalSeconds < 10,
                    d.LastSeenAt,
                    d.PairedAt))
                .OrderByDescending(d => d.Online)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        var activeItemIds = new HashSet<string>();
        TransferInfo[] transfers;
        lock (_transferLock)
        {
            transfers = _active.Values
                .OrderBy(t => t.StartedAt)
                .Select(ToTransferInfoLocked)
                .ToArray();
            foreach (var t in _active.Values) activeItemIds.Add(t.ItemId);
        }

        ItemInfo[] items;
        lock (_store.Gate)
        {
            items = _store.Items
                .OrderByDescending(i => i.CreatedAt)
                .Select(i => new ItemInfo(
                    i.Id,
                    KindString(i.Kind),
                    ItemDirectionString(i.Direction),
                    i.DeviceId,
                    i.DeviceName,
                    i.Name,
                    i.Snippet,
                    i.Size,
                    i.CreatedAt,
                    i.DownloadedAt,
                    File.Exists(i.StoredPath),
                    activeItemIds.Contains(i.Id),
                    i.Managed,
                    i.StoredPath,
                    i.IsFolderArchive))
                .ToArray();
        }

        return new AppSnapshot(
            Version,
            _store.Settings.StorageFolder,
            _running,
            _port,
            selected,
            addresses,
            devices,
            items,
            transfers,
            pairing,
            GetPendingPairingRequests(),
            _store.Settings.ThemeMode,
            _store.Settings.ConfirmPairing,
            _store.Settings.CopyIncomingText,
            PcName,
            _store.Settings.CompressionMode,
            _store.Settings.AutoCompressThresholdMb);
    }

    private TransferInfo ToTransferInfoLocked(ActiveTransfer t)
    {
        return new TransferInfo(
            t.Id,
            t.ItemId,
            t.Name,
            t.DeviceId,
            t.DeviceName,
            TransferDirectionString(t.Direction),
            KindString(t.Kind),
            t.Bytes,
            t.TotalBytes,
            Math.Max(0, t.BytesPerSecond),
            t.StartedAt,
            true);
    }

    public PhoneStateInfo GetPhoneState(StoredDevice device)
    {
        var activeItemIds = new HashSet<string>();
        PhoneTransferInfo[] transfers;
        lock (_transferLock)
        {
            transfers = _active.Values
                .Where(t => t.DeviceId == device.Id)
                .OrderBy(t => t.StartedAt)
                .Select(t => new PhoneTransferInfo(
                    t.Id,
                    t.ItemId,
                    t.Name,
                    TransferDirectionString(t.Direction),
                    KindString(t.Kind),
                    t.Bytes,
                    t.TotalBytes,
                    Math.Max(0, t.BytesPerSecond),
                    t.StartedAt))
                .ToArray();
            foreach (var t in _active.Values) activeItemIds.Add(t.ItemId);
        }

        PhoneItemInfo[] items;
        lock (_store.Gate)
        {
            items = _store.Items
                .Where(i => i.DeviceId == device.Id)
                .OrderByDescending(i => i.CreatedAt)
                .Select(i => new PhoneItemInfo(
                    i.Id,
                    KindString(i.Kind),
                    i.Direction == ItemDirection.Outgoing,
                    i.Name,
                    i.Size,
                    i.Snippet,
                    i.CreatedAt,
                    i.DownloadedAt,
                    File.Exists(i.StoredPath),
                    activeItemIds.Contains(i.Id)))
                .ToArray();
        }

        return new PhoneStateInfo(
            device.Id,
            device.Name,
            Environment.MachineName,
            items,
            transfers,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    // ---------------------------------------------------------------------
    // History management and settings
    // ---------------------------------------------------------------------

    public (bool Ok, string Message) DeleteItem(string itemId)
    {
        StoredItem? item;
        lock (_store.Gate) item = _store.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return (false, "Запись уже удалена");

        lock (_transferLock)
        {
            if (_active.Values.Any(t => t.ItemId == itemId))
            {
                return (false, "Материал ещё передаётся — сначала отмените передачу");
            }
        }

        if ((item.Managed || item.IsFolderArchive) && File.Exists(item.StoredPath))
        {
            try { File.Delete(item.StoredPath); }
            catch (Exception ex)
            {
                AppLog.Error("Could not delete stored file", ex);
                return (false, "Не удалось удалить файл: возможно, он открыт в другой программе");
            }
        }

        lock (_store.Gate)
        {
            _store.Items.RemoveAll(i => i.Id == itemId);
            _store.SaveState();
        }
        Notify();
        return (true, item.IsFolderArchive
            ? "Архив папки убран из истории, исходная папка осталась на месте"
            : item.Direction == ItemDirection.Outgoing && item.Kind == ItemKind.File && !item.Managed
                ? "Убрано из истории. Исходный файл остался на месте"
                : "Удалено");
    }

    public (bool Ok, string Message) ClearHistory()
    {
        lock (_transferLock)
        {
            if (_active.Count > 0)
            {
                return (false, "Есть активные передачи. Сначала отмените их");
            }
        }

        var failed = 0;
        var removed = 0;
        lock (_store.Gate)
        {
            var toRemove = new List<string>();
            foreach (var item in _store.Items)
            {
                if ((item.Managed || item.IsFolderArchive) && File.Exists(item.StoredPath))
                {
                    try { File.Delete(item.StoredPath); }
                    catch { failed++; continue; }
                }
                toRemove.Add(item.Id);
                removed++;
            }
            _store.Items.RemoveAll(i => toRemove.Contains(i.Id));
            _store.SaveState();
        }

        Notify();
        return failed > 0
            ? (true, $"Очищено записей: {removed}. Не удалось удалить файлов: {failed} — они открыты в других программах")
            : (true, "История очищена");
    }

    public (bool Ok, string Message) SetStorageFolder(string path)
    {
        try
        {
            var normalized = Path.GetFullPath(path.Trim().Trim('"'));
            if (File.Exists(normalized)) return (false, "Это файл, а не папка");
            Directory.CreateDirectory(normalized);
            Directory.CreateDirectory(Path.Combine(normalized, "Texts"));
            Directory.CreateDirectory(Path.Combine(normalized, ".parts"));
            var probe = Path.Combine(normalized, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            normalized = normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            lock (_store.Gate)
            {
                _store.Settings.StorageFolder = normalized;
                _store.SaveSettings();
            }
            Notify();
            return (true, "Папка хранения изменена. Новые материалы будут сохраняться сюда");
        }
        catch (Exception ex)
        {
            AppLog.Error("Storage folder change failed", ex);
            return (false, "Не получилось использовать эту папку. Проверьте путь и права доступа");
        }
    }

    public void Shutdown()
    {
        StopDiscoveryBroadcast();
        try { _transferWatchdog?.Dispose(); } catch { /* ignore */ }
        _transferWatchdog = null;
        List<ActiveTransfer> active;
        lock (_transferLock)
        {
            active = _active.Values.ToList();
        }
        foreach (var t in active)
        {
            try { t.Cts.Cancel(); } catch { /* ignore */ }
        }
        foreach (var pair in _sseClients)
        {
            pair.Value.Channel.Writer.TryComplete();
        }
        SaveStateQuietly();
    }
}
