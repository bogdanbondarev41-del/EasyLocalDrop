using System.Text.Json.Serialization;

namespace LocalDrop.Core;

public enum ItemKind
{
    File,
    Text
}

public enum ItemDirection
{
    Incoming,
    Outgoing
}

public sealed class StoredDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public List<string> ExtraTokenHashes { get; set; } = new();
    public DateTimeOffset PairedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public string UserAgent { get; set; } = "";
}

public sealed class StoredItem
{
    public string Id { get; set; } = "";
    public ItemKind Kind { get; set; }
    public ItemDirection Direction { get; set; }
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string StoredPath { get; set; } = "";
    public bool Managed { get; set; }
    public string? Snippet { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DownloadedAt { get; set; }
    /// <summary>Temporary ZIP created by EasyLocalDrop from a folder the user sent.</summary>
    public bool IsFolderArchive { get; set; }
}

public sealed class AppSettings
{
    public string StorageFolder { get; set; } = "";
    public int Port { get; set; } = 17654;
    public string? PreferredAddress { get; set; }
    public bool ConfirmPairing { get; set; } = true;
    public bool CopyIncomingText { get; set; } = true;
    public string ThemeMode { get; set; } = "dark";
    public string CompressionMode { get; set; } = "none";
    public int AutoCompressThresholdMb { get; set; } = 5;
    public string InstanceId { get; set; } = "";
}

internal sealed class PersistedState
{
    public int Version { get; set; } = 1;
    public List<StoredDevice> Devices { get; set; } = new();
    public List<StoredItem> Items { get; set; } = new();
}

public sealed record AddressInfo(string Address, string InterfaceName, string Label);

public sealed record DeviceInfo(
    string Id,
    string Name,
    bool Online,
    DateTimeOffset LastSeenAt,
    DateTimeOffset PairedAt);

public sealed record TransferInfo(
    string Id,
    string ItemId,
    string Name,
    string DeviceId,
    string DeviceName,
    string Direction,
    string Kind,
    long Bytes,
    long TotalBytes,
    double BytesPerSecond,
    DateTimeOffset StartedAt,
    bool Cancelable);

public sealed record ItemInfo(
    string Id,
    string Kind,
    string Direction,
    string DeviceId,
    string DeviceName,
    string Name,
    string? Snippet,
    long Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DownloadedAt,
    bool Available,
    bool Active,
    bool Managed,
    string StoredPath,
    bool FolderArchive = false);

public sealed record PairingInfo(string Url, string Code, DateTimeOffset ExpiresAt, bool HasLan);

public sealed record PendingPairRequestInfo(
    string Id,
    string DeviceName,
    string IpAddress,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string Kind);

public sealed record PairingRequestStatusInfo(
    string Status,
    string? Token,
    string? DeviceId,
    DateTimeOffset ExpiresAt);

public sealed record AppSnapshot(
    string Version,
    string StorageFolder,
    bool ServerRunning,
    int Port,
    string? SelectedAddress,
    IReadOnlyList<AddressInfo> Addresses,
    IReadOnlyList<DeviceInfo> Devices,
    IReadOnlyList<ItemInfo> Items,
    IReadOnlyList<TransferInfo> Transfers,
    PairingInfo? Pairing,
    IReadOnlyList<PendingPairRequestInfo>? PendingPairRequests = null,
    string? ThemeMode = null,
    bool ConfirmPairing = true,
    bool CopyIncomingText = true,
    string? PcName = null,
    string? CompressionMode = null,
    int AutoCompressThresholdMb = 5);

public sealed record PhoneItemInfo(
    string Id,
    string Kind,
    bool FromPc,
    string Name,
    long Size,
    string? Snippet,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DownloadedAt,
    bool Available,
    bool Active);

public sealed record PhoneTransferInfo(
    string Id,
    string ItemId,
    string Name,
    string Direction,
    string Kind,
    long Bytes,
    long TotalBytes,
    double BytesPerSecond,
    DateTimeOffset StartedAt);

public sealed record PhoneStateInfo(
    string DeviceId,
    string DeviceName,
    string PcName,
    IReadOnlyList<PhoneItemInfo> Items,
    IReadOnlyList<PhoneTransferInfo> Transfers,
    long Now);

public sealed record TextPreviewInfo(
    string Id,
    string Name,
    long Size,
    string Preview,
    bool Truncated,
    int PreviewChars);

internal sealed class ActiveTransfer
{
    public string Id { get; init; } = "";
    public string ItemId { get; set; } = "";
    public string Name { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public ItemDirection Direction { get; init; }
    public ItemKind Kind { get; set; } = ItemKind.File;
    public long TotalBytes { get; set; }
    public long Bytes { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public double BytesPerSecond { get; set; }
    public CancellationTokenSource Cts { get; init; } = new();
    public string? PartPath { get; set; }
    public bool CancelRequested { get; set; }
    public DateTimeOffset LastProgressAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Action? Abort { get; set; }
    public long LastSampleTicks { get; set; }
    public long LastSampleBytes { get; set; }
}

internal sealed class PendingPairRequest
{
    public string Id { get; init; } = "";
    public string Secret { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string IpAddress { get; init; } = "";
    public string UserAgent { get; init; } = "";
    public string Kind { get; init; } = "qr";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddMinutes(3);
    public string State { get; set; } = "pending";
    public string? RawToken { get; set; }
    public string? DeviceId { get; set; }
}
