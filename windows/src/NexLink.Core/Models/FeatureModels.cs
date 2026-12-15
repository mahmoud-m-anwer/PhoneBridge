namespace NexLink.Core.Models;

public sealed record NotificationActionItem(string Id, string Label, bool IsDestructive = false);

public sealed class PhoneNotification
{
    public required string NotificationKey { get; init; }
    public required string DeviceId { get; init; }
    public required string PackageName { get; init; }
    public required string AppName { get; set; }
    public string? AppIconBase64 { get; set; }
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string? BigText { get; set; }
    public string Category { get; set; } = "general";
    public string GroupKey { get; set; } = "";
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsClearable { get; set; } = true;
    public bool IsSensitive { get; set; }
    public bool SupportsReply { get; set; }
    public string ReplyLabel { get; set; } = "Reply";
    public List<NotificationActionItem> Actions { get; set; } = [];
    public bool IsRead { get; set; }
    public bool IsDismissed { get; set; }
}

public sealed class AppNotificationRule
{
    public required string PackageName { get; init; }
    public required string AppName { get; set; }
    public string? AppIconBase64 { get; set; }
    public bool IsMuted { get; set; }
    public bool HideSensitiveContent { get; set; }
    public bool ShowBanner { get; set; } = true;
    public bool PlaySound { get; set; } = true;
}

public enum CallStateKind
{
    Idle = 0,
    IncomingRinging = 1,
    OutgoingDialing = 2,
    Active = 3,
    Holding = 4,
    Ended = 5
}

public enum CallDirection
{
    Incoming = 0,
    Outgoing = 1,
    Missed = 2
}

public sealed class ActiveCallSession
{
    public required string CallId { get; init; }
    public required string DeviceId { get; init; }
    public CallStateKind State { get; set; } = CallStateKind.IncomingRinging;
    public CallDirection Direction { get; set; } = CallDirection.Incoming;
    public string PhoneNumber { get; set; } = "";
    public string ContactName { get; set; } = "";
    public string? ContactPhotoBase64 { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConnectedAtUtc { get; set; }
    public bool IsMuted { get; set; }
    public bool SpeakerphoneOn { get; set; }
    public int VolumeLevel { get; set; } = 80;
    public bool CanAnswer { get; set; }
    public bool CanReject { get; set; }
    public bool CanEnd { get; set; }
    public bool CanMute { get; set; }
    public CallAudioTier AudioTier { get; set; } = CallAudioTier.NotificationOnly;
    public string SelectedAudioDeviceId { get; set; } = "";
    public string TroubleshootingHint { get; set; } = "";
}

public sealed class CallHistoryEntry
{
    public required string Id { get; init; }
    public required string DeviceId { get; init; }
    public required string PhoneNumber { get; set; }
    public string ContactName { get; set; } = "";
    public string? ContactPhotoBase64 { get; set; }
    public CallDirection Direction { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public int DurationSeconds { get; set; }
}

public sealed class ContactItem
{
    public required string ContactId { get; init; }
    public required string DeviceId { get; init; }
    public required string DisplayName { get; set; }
    public List<string> PhoneNumbers { get; set; } = [];
    public List<string> Emails { get; set; } = [];
    public string? PhotoBase64 { get; set; }
    public bool IsFavorite { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SmsConversation
{
    public required string ThreadId { get; init; }
    public required string DeviceId { get; init; }
    public required string Address { get; set; }
    public string ContactName { get; set; } = "";
    public string? ContactPhotoBase64 { get; set; }
    public string Snippet { get; set; } = "";
    public int UnreadCount { get; set; }
    public DateTimeOffset LastMessageUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SmsMessageItem
{
    public required string MessageId { get; init; }
    public required string ThreadId { get; init; }
    public required string DeviceId { get; init; }
    public required string Address { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsOutgoing { get; set; }
    public string DeliveryStatus { get; set; } = "Delivered";
    public bool IsRead { get; set; } = true;
    public string? AttachmentMimeType { get; set; }
    public string? AttachmentLocalPath { get; set; }
}

public sealed class RemoteStorageEntry
{
    public required string Name { get; init; }
    public required string RelativePath { get; init; }
    public string RootCategory { get; init; } = "InternalShared";
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset LastModifiedUtc { get; init; }
    public string MimeType { get; init; } = "application/octet-stream";
}

public enum TransferDirection
{
    AndroidToWindows = 0,
    WindowsToAndroid = 1
}

public enum TransferState
{
    Queued = 0,
    Connecting = 1,
    Transferring = 2,
    Paused = 3,
    Verifying = 4,
    Completed = 5,
    Failed = 6,
    Cancelled = 7
}

public sealed class FileTransferJob
{
    public required string TransferId { get; init; }
    public string BatchId { get; init; } = Guid.NewGuid().ToString("N");
    public required string DeviceId { get; init; }
    public string DeviceName { get; set; } = "";
    public TransferDirection Direction { get; init; }
    public required string FileName { get; init; }
    public required string SourcePath { get; init; }
    public required string DestinationPath { get; set; }
    public long TotalBytes { get; set; }
    public long TransferredBytes { get; set; }
    public long ResumeOffsetBytes { get; set; }
    public double SpeedBytesPerSec { get; set; }
    public string Sha256Expected { get; set; } = "";
    public string Sha256Actual { get; set; } = "";
    public TransferState State { get; set; } = TransferState.Queued;
    public bool DuplicateDetected { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset StartedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public double ProgressPercent => TotalBytes <= 0 ? 0 : Math.Clamp((double)TransferredBytes / TotalBytes * 100.0, 0, 100);
}

public sealed class MediaGalleryItem
{
    public required string MediaId { get; init; }
    public required string DeviceId { get; init; }
    public required string FileName { get; init; }
    public string RelativePath { get; init; } = "";
    public string MimeType { get; init; } = "image/jpeg";
    public bool IsVideo { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public long DurationMs { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset DateTakenUtc { get; init; }
    public string CameraModel { get; init; } = "";
    public string? ThumbnailBase64 { get; set; }
    public string? LocalCachedPath { get; set; }
}

public sealed class ActiveMediaSession
{
    public string PackageName { get; set; } = "";
    public string AppName { get; set; } = "";
    public string Title { get; set; } = "Nothing Playing";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string? AlbumArtBase64 { get; set; }
    public bool IsPlaying { get; set; }
    public long PositionMs { get; set; }
    public long DurationMs { get; set; }
    public int Volume { get; set; } = 50;
    public int MaxVolume { get; set; } = 100;
}

public sealed class ClipboardEntry
{
    public required string Id { get; init; }
    public required string DeviceId { get; init; }
    public string OriginDeviceName { get; init; } = "";
    public required string ContentType { get; init; }
    public string? TextContent { get; init; }
    public byte[]? ImagePngBytes { get; init; }
    public required string Sha256Hash { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool IsPinned { get; set; }
}

public sealed class RemoteAndroidApp
{
    public required string PackageName { get; init; }
    public required string AppName { get; init; }
    public string? IconBase64 { get; set; }
    public string Category { get; init; } = "App";
}

public enum MirrorConnectionMode
{
    UsbDebugging = 0,
    WirelessDebugging = 1
}

public sealed class MirroringConfig
{
    public int MaxResolution { get; set; } = 1440;
    public int BitrateMbps { get; set; } = 8;
    public int MaxFps { get; set; } = 60;
    public bool StartFullscreen { get; set; }
    public bool StayAwake { get; set; } = true;
    public bool TurnPhoneScreenOff { get; set; }
    public bool EnableAudio { get; set; } = true;
    public MirrorConnectionMode Mode { get; set; } = MirrorConnectionMode.UsbDebugging;
    public string WirelessEndpoint { get; set; } = "";
    public string? CustomScrcpyDirectory { get; set; }
}

public sealed class MirroringSessionStatus
{
    public bool IsRunning { get; set; }
    public bool AdbAvailable { get; set; }
    public bool ScrcpyAvailable { get; set; }
    public string? AdbExecutablePath { get; set; }
    public string? ScrcpyExecutablePath { get; set; }
    public List<string> AuthorizedDevices { get; set; } = [];
    public List<string> UnauthorizedDevices { get; set; } = [];
    public bool IsRecording { get; set; }
    public string? ActiveRecordingPath { get; set; }
    public string StatusMessage { get; set; } = "Idle";
    public string DiagnosticMessage { get; set; } = "";
}

public enum NexLinkThemeId
{
    NexLinkDark = 0,
    Gaming = 1,
    Business = 2,
    Minimal = 3,
    Light = 4,
    Amoled = 5,
    Aurora = 6,
    Sunset = 7,
    Nord = 8
}

public enum ThemeLayoutArchetype
{
    ClassicSidebar = 0,
    FloatingIslands = 1,
    TacticalHud = 2,
    EnterpriseRibbon = 3,
    ZenFloatingDock = 4
}

public enum UiDensity
{
    Comfortable = 0,
    Compact = 1
}

public enum AnimationIntensity
{
    Off = 0,
    Subtle = 1,
    Standard = 2,
    Fluid = 3
}

public enum SidebarAppearance
{
    Expanded = 0,
    CompactIcons = 1,
    ElevatedFloating = 2
}

public sealed class ThemeCustomization
{
    public NexLinkThemeId Theme { get; set; } = NexLinkThemeId.NexLinkDark;
    public string? CustomAccentHex { get; set; }
    public string? CustomBackgroundHex { get; set; }
    public double CornerRadiusBase { get; set; } = 10.0;
    public UiDensity Density { get; set; } = UiDensity.Comfortable;
    public AnimationIntensity Animation { get; set; } = AnimationIntensity.Standard;
    public SidebarAppearance Sidebar { get; set; } = SidebarAppearance.Expanded;
    public bool CompactNotificationCards { get; set; }
    public bool GlobalNotificationPrivacy { get; set; }
    public string NotificationSoundStyle { get; set; } = "SubtleChime";
}

public sealed class DeviceProfile
{
    public required string ProfileId { get; init; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public bool MuteNotifications { get; set; }
    public bool HideNotificationContent { get; set; }
    public bool EnableNotificationSound { get; set; } = true;
    public List<string> WhitelistedPackages { get; set; } = [];
    public NexLinkThemeId? LinkedTheme { get; set; }

    public override string ToString() => Name;
}

public sealed class FocusSessionState
{
    public bool IsActive { get; set; }
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? EndsAtUtc { get; set; }
    public int PlannedMinutes { get; set; } = 45;
    public bool AllowCalls { get; set; } = true;
    public List<string> WhitelistedPackages { get; set; } = [];
}

public enum AutomationTriggerKind
{
    PhoneConnected = 0,
    PhoneDisconnected = 1,
    BatteryBelowThreshold = 2,
    ProfileActivated = 3,
    FileReceived = 4,
    IncomingCallRinging = 5
}

public enum AutomationActionKind
{
    NavigateToOverview = 0,
    ShowSystemAlert = 1,
    ActivateProfile = 2,
    SaveIncomingFilesToFolder = 3,
    StartFocusSession = 4,
    MuteDesktopNotificationSound = 5
}

public sealed class AutomationRule
{
    public required string RuleId { get; init; }
    public required string Name { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool UserConfirmedPermission { get; set; } = true;
    public AutomationTriggerKind Trigger { get; set; }
    public string TriggerParameter { get; set; } = "";
    public AutomationActionKind Action { get; set; }
    public string ActionParameter { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastExecutedUtc { get; set; }
}

public sealed record UniversalSearchResult(
    string Category,
    string Title,
    string Subtitle,
    string Snippet,
    string TargetRoute,
    string TargetId,
    DateTimeOffset? TimestampUtc);
