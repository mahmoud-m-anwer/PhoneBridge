namespace NexLink.Core.Models;

public enum DevicePlatform
{
    Windows = 0,
    Android = 1
}

public enum TransportKind
{
    None = 0,
    LanTls = 1,
    UsbAdbTls = 2,
    BluetoothRfcomm = 3
}

public enum ConnectionQuality
{
    Disconnected = 0,
    Poor = 1,
    Fair = 2,
    Good = 3,
    Excellent = 4
}

public enum CallAudioTier
{
    None = 0,
    NotificationOnly = 1,
    CallControlOnly = 2,
    FullTwoWayBluetoothHfp = 3
}

public sealed record DeviceCapabilities
{
    public bool SupportsNotifications { get; init; } = true;
    public bool SupportsNotificationReply { get; init; } = true;
    public bool SupportsNotificationDismiss { get; init; } = true;
    public bool SupportsSmsRead { get; init; }
    public bool SupportsSmsSend { get; init; }
    public bool SupportsContacts { get; init; }
    public bool SupportsCallDetection { get; init; }
    public bool SupportsCallAnswer { get; init; }
    public bool SupportsCallReject { get; init; }
    public bool SupportsCallDial { get; init; }
    public bool SupportsBluetoothHfpAudio { get; init; }
    public bool SupportsFileTransfer { get; init; } = true;
    public bool SupportsPhotoGallery { get; init; }
    public bool SupportsClipboardWrite { get; init; } = true;
    public bool SupportsClipboardBackgroundRead { get; init; }
    public bool SupportsMediaControl { get; init; }
    public bool SupportsDndControl { get; init; }
    public bool SupportsRingPhone { get; init; } = true;
    public bool SupportsAppLaunch { get; init; } = true;
    public bool SupportsUsbMirroring { get; init; }
    public bool SupportsWirelessMirroring { get; init; }
}

public sealed class TrustedDevice
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; set; }
    public string Manufacturer { get; set; } = "Android";
    public string Model { get; set; } = "Smartphone";
    public string OsVersion { get; set; } = "14";
    public int ApiLevel { get; set; } = 34;
    public required string CertificateFingerprint { get; set; }
    public string? LastEndpoint { get; set; }
    public string? BluetoothAddress { get; set; }
    public DateTimeOffset PairedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastConnectedAtUtc { get; set; }
    public bool IsAutoConnectEnabled { get; set; } = true;
    public bool IsTrusted { get; set; } = true;
    public string ActiveProfileId { get; set; } = "personal";
    public DeviceCapabilities Capabilities { get; set; } = new();
}

public sealed class DiscoveredDevice
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; set; }
    public DevicePlatform Platform { get; set; } = DevicePlatform.Android;
    public string Manufacturer { get; set; } = "Unknown";
    public string Model { get; set; } = "Android Device";
    public string OsVersion { get; set; } = "";
    public int ApiLevel { get; set; }
    public required string IpAddress { get; set; }
    public int ControlPort { get; set; } = 45991;
    public int TransferPort { get; set; } = 45992;
    public required string CertificateFingerprint { get; set; }
    public TransportKind DiscoveredVia { get; set; } = TransportKind.LanTls;
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsAlreadyTrusted { get; set; }
    public string Endpoint => $"{IpAddress}:{ControlPort}";
}

public sealed class LiveDeviceTelemetry
{
    public required string DeviceId { get; init; }
    public int BatteryPercent { get; set; } = -1;
    public bool IsCharging { get; set; }
    public string ChargingSource { get; set; } = "Discharging";
    public string BatteryHealth { get; set; } = "Good";
    public double BatteryTemperatureC { get; set; }
    public bool WifiConnected { get; set; }
    public string WifiSsid { get; set; } = "";
    public int WifiRssiDbm { get; set; }
    public bool BluetoothEnabled { get; set; }
    public bool BluetoothHfpConnected { get; set; }
    public string CellularOperator { get; set; } = "";
    public string NetworkType { get; set; } = "";
    public int CellularSignalBars { get; set; }
    public long StorageUsedBytes { get; set; }
    public long StorageTotalBytes { get; set; }
    public bool IsDndEnabled { get; set; }
    public string RingerMode { get; set; } = "Normal";
    public TransportKind ActiveTransport { get; set; } = TransportKind.None;
    public int RttMilliseconds { get; set; }
    public ConnectionQuality Quality { get; set; } = ConnectionQuality.Disconnected;
    public DateTimeOffset LastSyncedUtc { get; set; } = DateTimeOffset.UtcNow;

    public static ConnectionQuality ComputeQuality(TransportKind transport, int rttMs)
    {
        if (transport == TransportKind.None) return ConnectionQuality.Disconnected;
        if (transport == TransportKind.UsbAdbTls) return ConnectionQuality.Excellent;
        return rttMs switch
        {
            <= 25 => ConnectionQuality.Excellent,
            <= 75 => ConnectionQuality.Good,
            <= 180 => ConnectionQuality.Fair,
            _ => ConnectionQuality.Poor
        };
    }
}
