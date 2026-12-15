using NexLink.Core.Models;
using NexLink.Core.Protocol;

namespace NexLink.Core.Services;

public sealed class PairingChallengePrompt
{
    public required string SessionTempId { get; init; }
    public required string PeerDeviceId { get; init; }
    public required string PeerDeviceName { get; init; }
    public required string PeerModel { get; init; }
    public required string PeerCertFingerprint { get; init; }
    public required string SixDigitSas { get; init; }
    public required bool VerifiedViaQrToken { get; init; }
    public TaskCompletionSource<bool> UserDecision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public interface INexLinkRepository : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken ct = default);

    // Trusted Devices
    Task<IReadOnlyList<TrustedDevice>> GetTrustedDevicesAsync(CancellationToken ct = default);
    Task<TrustedDevice?> GetTrustedDeviceAsync(string deviceId, CancellationToken ct = default);
    Task UpsertTrustedDeviceAsync(TrustedDevice device, CancellationToken ct = default);
    Task RemoveTrustedDeviceAsync(string deviceId, bool purgeDeviceData = false, CancellationToken ct = default);

    // Notifications & App Rules
    Task UpsertNotificationAsync(PhoneNotification notification, CancellationToken ct = default);
    Task MarkNotificationDismissedAsync(string deviceId, string notificationKey, CancellationToken ct = default);
    Task ClearNotificationsAsync(string deviceId, CancellationToken ct = default);
    Task<IReadOnlyList<PhoneNotification>> GetNotificationsAsync(string? deviceId = null, string? searchQuery = null, bool includeDismissed = false, int limit = 250, CancellationToken ct = default);
    Task<IReadOnlyList<AppNotificationRule>> GetAppNotificationRulesAsync(CancellationToken ct = default);
    Task UpsertAppNotificationRuleAsync(AppNotificationRule rule, CancellationToken ct = default);

    // Contacts & SMS
    Task UpsertContactsBatchAsync(string deviceId, IEnumerable<ContactItem> contacts, CancellationToken ct = default);
    Task<IReadOnlyList<ContactItem>> GetContactsAsync(string? deviceId = null, string? searchQuery = null, CancellationToken ct = default);
    Task UpsertSmsConversationsAsync(string deviceId, IEnumerable<SmsConversation> threads, CancellationToken ct = default);
    Task<IReadOnlyList<SmsConversation>> GetSmsConversationsAsync(string? deviceId = null, string? searchQuery = null, CancellationToken ct = default);
    Task UpsertSmsMessagesAsync(string deviceId, IEnumerable<SmsMessageItem> messages, CancellationToken ct = default);
    Task<IReadOnlyList<SmsMessageItem>> GetSmsMessagesAsync(string deviceId, string threadId, int limit = 200, CancellationToken ct = default);
    Task<IReadOnlyList<SmsMessageItem>> SearchSmsMessagesAsync(string query, int limit = 50, CancellationToken ct = default);

    // Call History
    Task UpsertCallHistoryBatchAsync(string deviceId, IEnumerable<CallHistoryEntry> entries, CancellationToken ct = default);
    Task<IReadOnlyList<CallHistoryEntry>> GetCallHistoryAsync(string? deviceId = null, int limit = 100, CancellationToken ct = default);

    // File Transfers
    Task UpsertFileTransferAsync(FileTransferJob job, CancellationToken ct = default);
    Task<IReadOnlyList<FileTransferJob>> GetFileTransfersAsync(string? deviceId = null, int limit = 100, CancellationToken ct = default);

    // Clipboard
    Task AddClipboardEntryAsync(ClipboardEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<ClipboardEntry>> GetClipboardHistoryAsync(int limit = 50, CancellationToken ct = default);
    Task DeleteClipboardEntryAsync(string id, CancellationToken ct = default);
    Task ClearClipboardHistoryAsync(bool keepPinned = true, CancellationToken ct = default);

    // Profiles, Automation & Settings
    Task<IReadOnlyList<DeviceProfile>> GetDeviceProfilesAsync(CancellationToken ct = default);
    Task UpsertDeviceProfileAsync(DeviceProfile profile, CancellationToken ct = default);
    Task<IReadOnlyList<AutomationRule>> GetAutomationRulesAsync(CancellationToken ct = default);
    Task UpsertAutomationRuleAsync(AutomationRule rule, CancellationToken ct = default);
    Task DeleteAutomationRuleAsync(string ruleId, CancellationToken ct = default);

    Task SaveSettingAsync<T>(string key, T value, CancellationToken ct = default);
    Task<T?> GetSettingAsync<T>(string key, T? defaultValue = default, CancellationToken ct = default);
}

public interface IDeviceSession : IAsyncDisposable
{
    string DeviceId { get; }
    string DeviceName { get; }
    string PeerCertificateFingerprint { get; }
    string RemoteIpAddress { get; }
    int RemoteTransferPort { get; }
    TransportKind Transport { get; }
    int LastRttMs { get; }
    bool IsConnected { get; }
    DeviceCapabilities Capabilities { get; }

    event EventHandler<ProtocolEnvelope>? EnvelopeReceived;
    event EventHandler? Disconnected;

    Task SendEnvelopeAsync(ProtocolEnvelope envelope, CancellationToken ct = default);
}
