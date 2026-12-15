using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Transport.Bluetooth;
using NexLink.Windows.Services;

namespace NexLink.Windows.ViewModels;

public sealed partial class NotificationItemViewModel : ObservableObject
{
    public PhoneNotification Model { get; }

    [ObservableProperty] private string _quickReplyDraft = "";
    [ObservableProperty] private bool _isMasked;

    public NotificationItemViewModel(PhoneNotification model, bool isMasked)
    {
        Model = model;
        _isMasked = isMasked;
    }

    public string NotificationKey => Model.NotificationKey;
    public string AppName => Model.AppName;
    public string PackageName => Model.PackageName;
    public string? AppIconBase64 => Model.AppIconBase64;
    public string DisplayTitle => IsMasked ? Model.AppName : (string.IsNullOrWhiteSpace(Model.Title) ? Model.AppName : Model.Title);
    public string DisplayBody => IsMasked ? "Notification content hidden by NEXLINK Privacy Mode" : (Model.BigText ?? Model.Content);
    public string FormattedTime => Model.TimestampUtc.ToLocalTime().ToString("HH:mm");
    public bool SupportsReply => Model.SupportsReply && !IsMasked;
    public string ReplyPlaceholder => $"{Model.ReplyLabel}...";
    public bool IsClearable => Model.IsClearable;
}

public sealed partial class NotificationsViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private string _selectedAppFilter = "All Apps";
    [ObservableProperty] private bool _showAppRulesPanel;
    [ObservableProperty] private bool _privacyModeActive;

    public ObservableCollection<NotificationItemViewModel> Notifications { get; } = [];
    public ObservableCollection<string> AppFilterOptions { get; } = ["All Apps"];
    public ObservableCollection<AppNotificationRule> AppRules { get; } = [];

    public NotificationsViewModel(NexLinkApplicationHost host)
    {
        _host = host;
    }

    partial void OnSearchQueryChanged(string value) => _ = RefreshAsync();
    partial void OnSelectedAppFilterChanged(string value) => _ = RefreshAsync();

    public async Task RefreshAsync()
    {
        var rules = await _host.Repository.GetAppNotificationRulesAsync();
        var ruleMap = rules.ToDictionary(r => r.PackageName, StringComparer.OrdinalIgnoreCase);
        PrivacyModeActive = _host.ThemeEngine.Current.GlobalNotificationPrivacy;

        string? activeDeviceId = _host.Mesh.ActiveSession?.DeviceId;
        var items = await _host.Repository.GetNotificationsAsync(
            deviceId: activeDeviceId,
            searchQuery: SearchQuery,
            includeDismissed: false,
            limit: 200);

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            AppRules.Clear();
            foreach (var r in rules) AppRules.Add(r);

            var appNames = items.Select(i => i.AppName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            string prevFilter = SelectedAppFilter;
            AppFilterOptions.Clear();
            AppFilterOptions.Add("All Apps");
            foreach (var name in appNames) AppFilterOptions.Add(name);
            string currentFilter = AppFilterOptions.Contains( prevFilter ) ? prevFilter : "All Apps";
            Notifications.Clear();
            foreach (var n in items)
            {
                if (currentFilter != "All Apps" && !string.Equals(n.AppName, currentFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                ruleMap.TryGetValue(n.PackageName, out var appRule);
                if (appRule is { IsMuted: true }) continue;

                bool masked = _host.AutomationEngine.ShouldMaskNotificationContent(n, appRule, PrivacyModeActive);
                Notifications.Add(new NotificationItemViewModel(n, masked));
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [RelayCommand]
    private async Task SendQuickReplyAsync(NotificationItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.QuickReplyDraft)) return;
        var session = _host.Mesh.ActiveSession;
        if (session is null || !session.IsConnected) return;

        string text = item.QuickReplyDraft.Trim();
        item.QuickReplyDraft = "";

        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.NotificationReply,
            _host.Identity.DeviceId,
            new NotificationReplyPayload(item.NotificationKey, text),
            targetDeviceId: session.DeviceId));
    }

    [RelayCommand]
    private async Task DismissNotificationAsync(NotificationItemViewModel? item)
    {
        if (item is null) return;
        await _host.Repository.MarkNotificationDismissedAsync(item.Model.DeviceId, item.NotificationKey);
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.NotificationDismiss,
                _host.Identity.DeviceId,
                new NotificationDismissPayload(item.NotificationKey, DismissAll: false),
                targetDeviceId: session.DeviceId));
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ClearAllNotificationsAsync()
    {
        string? devId = _host.Mesh.ActiveSession?.DeviceId;
        if (devId is not null)
            await _host.Repository.ClearNotificationsAsync(devId);
        else
        {
            foreach (var n in Notifications.ToList())
                await _host.Repository.MarkNotificationDismissedAsync(n.Model.DeviceId, n.NotificationKey);
        }

        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.NotificationDismiss,
                _host.Identity.DeviceId,
                new NotificationDismissPayload(null, DismissAll: true),
                targetDeviceId: session.DeviceId));
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task TogglePrivacyModeAsync()
    {
        var updated = _host.ThemeEngine.Current;
        updated.GlobalNotificationPrivacy = !updated.GlobalNotificationPrivacy;
        await _host.ThemeEngine.UpdateAndPersistThemeAsync(updated);
        await RefreshAsync();
    }

    [RelayCommand]
    private void ToggleAppRulesDrawer() => ShowAppRulesPanel = !ShowAppRulesPanel;

    [RelayCommand]
    private async Task SaveAppRuleChangeAsync(AppNotificationRule? rule)
    {
        if (rule is null) return;
        await _host.Repository.UpsertAppNotificationRuleAsync(rule);
        await RefreshAsync();
    }
}

public sealed partial class CallsViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;

    [ObservableProperty] private string _dialNumber = "";
    [ObservableProperty] private string _contactFilter = "";
    [ObservableProperty] private ActiveCallSession? _activeCall;
    [ObservableProperty] private string _audioTierTitle = "Tier 2: Call Control Ready";
    [ObservableProperty] private string _audioDiagnostic = "Inspecting Windows Bluetooth Hands-Free Profile...";
    [ObservableProperty] private AudioEndpointItem? _selectedAudioEndpoint;
    [ObservableProperty] private int _callVolume = 80;

    public ObservableCollection<CallHistoryEntry> CallHistory { get; } = [];
    public ObservableCollection<ContactItem> QuickContacts { get; } = [];
    public ObservableCollection<AudioEndpointItem> AudioEndpoints { get; } = [];

    private DateTimeOffset _lastAudioHardwareProbeUtc = DateTimeOffset.MinValue;

    public CallsViewModel(NexLinkApplicationHost host)
    {
        _host = host;
        _host.ActiveCallChanged += (_, call) =>
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => ActiveCall = call);
        };
    }

    partial void OnContactFilterChanged(string value) => _ = RefreshContactsAsync();

    public async Task RefreshAsync(bool refreshHardware = false)
    {
        ActiveCall = _host.CurrentCall;

        IReadOnlyList<AudioEndpointItem>? endpoints = null;
        bool shouldProbeAudio = refreshHardware || (DateTimeOffset.UtcNow - _lastAudioHardwareProbeUtc).TotalSeconds >= 30;
        if (shouldProbeAudio)
        {
            _lastAudioHardwareProbeUtc = DateTimeOffset.UtcNow;
            var (tier, diag) = await _host.Bluetooth.InspectCallAudioCapabilityAsync(_host.Mesh.ActiveSession?.DeviceName);
            AudioTierTitle = tier switch
            {
                CallAudioTier.FullTwoWayBluetoothHfp => "Tier 3: Two-Way PC Call Audio Active (Bluetooth HFP)",
                CallAudioTier.CallControlOnly => "Tier 2: Call Control + Caller ID (Bluetooth HFP Standby)",
                _ => "Tier 1: Incoming Call Notification & Caller ID"
            };
            AudioDiagnostic = diag;
            endpoints = await _host.Bluetooth.GetAvailablePcAudioEndpointsAsync();
        }

        var history = await _host.Repository.GetCallHistoryAsync(_host.Mesh.ActiveSession?.DeviceId, 60);
        await RefreshContactsAsync();

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            if (endpoints is not null)
            {
                AudioEndpoints.Clear();
                foreach (var ep in endpoints) AudioEndpoints.Add(ep);
                SelectedAudioEndpoint ??= AudioEndpoints.FirstOrDefault();
            }

            CallHistory.Clear();
            foreach (var h in history) CallHistory.Add(h);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task RefreshContactsAsync()
    {
        var contacts = await _host.Repository.GetContactsAsync(_host.Mesh.ActiveSession?.DeviceId, ContactFilter);
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            QuickContacts.Clear();
            foreach (var c in contacts.Take(30)) QuickContacts.Add(c);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [RelayCommand]
    private void AppendDialDigit(string? digit)
    {
        if (!string.IsNullOrEmpty(digit))
            DialNumber += digit;
    }

    [RelayCommand]
    private void BackspaceDial()
    {
        if (DialNumber.Length > 0)
            DialNumber = DialNumber[..^1];
    }

    [RelayCommand]
    private async Task PlaceOutgoingCallAsync(string? explicitNumber = null)
    {
        string target = string.IsNullOrWhiteSpace(explicitNumber) ? DialNumber.Trim() : explicitNumber.Trim();
        if (string.IsNullOrWhiteSpace(target)) return;

        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.CallCommand,
                _host.Identity.DeviceId,
                new CallCommandPayload("dial", PhoneNumber: target),
                targetDeviceId: session.DeviceId));

            string savedName = await _host.ResolveSavedContactNameAsync(session.DeviceId, target);
            await _host.BeginOutgoingCallSessionAsync(session.DeviceId, target);

            await _host.Repository.UpsertCallHistoryBatchAsync(session.DeviceId,
            [
                new CallHistoryEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    DeviceId = session.DeviceId,
                    PhoneNumber = target,
                    ContactName = savedName,
                    Direction = CallDirection.Outgoing,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    DurationSeconds = 0
                }
            ]);
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task AnswerIncomingCallAsync()
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.CallCommand,
                _host.Identity.DeviceId,
                new CallCommandPayload("answer", CallId: ActiveCall?.CallId),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    private async Task RejectOrEndCallAsync()
    {
        await _host.EndOrRejectActiveCallAsync();
    }

    [RelayCommand]
    private async Task SyncContactsAndCallsAsync()
    {
        await _host.RequestFullDeviceSyncAsync();
        await Task.Delay(600);
        await RefreshAsync();
        if (QuickContacts.Count == 0)
        {
            _host.RequestToast("On your phone: open 'Access' tab -> tap 'Calls, SMS, Contacts, Bluetooth & Gallery' -> Allow!");
        }
        else
        {
            _host.RequestToast($"Synced {QuickContacts.Count} quick contacts & {CallHistory.Count} recent calls.");
        }
    }

    [RelayCommand]
    private async Task TogglePhoneSpeakerphoneAsync()
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("speaker_toggle"),
                targetDeviceId: session.DeviceId));
            _host.RequestToast("Toggled Phone Speakerphone for active call.");
        }
    }

    [RelayCommand]
    private async Task ActivateBluetoothAudioBridgeAsync()
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("bluetooth_enable"),
                targetDeviceId: session.DeviceId));
        }
        string phoneName = _host.Mesh.ActiveSession?.DeviceName ?? "";
        var (_, msg) = await _host.Bluetooth.EnablePcBluetoothSpeakerSinkAsync(phoneName);
        await RefreshAsync(refreshHardware: true);
        AudioDiagnostic = msg;
    }
}

public sealed partial class MessagesAndContactsViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;
    private bool _suppressSelectionFetch;
    private string _lastContactsSignature = "";

    [ObservableProperty] private string _threadSearchQuery = "";
    [ObservableProperty] private SmsConversation? _selectedConversation;
    [ObservableProperty] private string _composerBody = "";
    [ObservableProperty] private string _newRecipientAddress = "";
    [ObservableProperty] private bool _isCreatingNewThread;
    [ObservableProperty] private string _contactsSearchQuery = "";
    [ObservableProperty] private ContactItem? _selectedContact;

    public ObservableCollection<SmsConversation> Conversations { get; } = [];
    public ObservableCollection<SmsMessageItem> ActiveMessages { get; } = [];
    public ObservableCollection<ContactItem> Contacts { get; } = [];

    public MessagesAndContactsViewModel(NexLinkApplicationHost host)
    {
        _host = host;
        _host.SmsThreadMessagesUpdated += (_, tid) =>
        {
            var sel = SelectedConversation;
            if (sel is not null && (string.IsNullOrEmpty(tid) || sel.ThreadId == tid))
            {
                _ = ReloadLocalThreadMessagesAsync(sel);
            }
        };
    }

    partial void OnThreadSearchQueryChanged(string value) => _ = RefreshConversationsAsync();
    partial void OnContactsSearchQueryChanged(string value) => _ = RefreshContactsAsync();

    partial void OnSelectedConversationChanged(SmsConversation? value)
    {
        if (_suppressSelectionFetch) return;
        if (value is not null)
        {
            IsCreatingNewThread = false;
            _ = LoadConversationMessagesAsync(value);
        }
    }

    public async Task RefreshAllAsync()
    {
        await RefreshConversationsAsync();
        await RefreshContactsAsync();
    }

    public async Task RefreshConversationsAsync()
    {
        var threads = await _host.Repository.GetSmsConversationsAsync(_host.Mesh.ActiveSession?.DeviceId, ThreadSearchQuery);
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;

        string? newlySelectedThreadToFetch = null;
        SmsConversation? targetConv = null;

        await disp.InvokeAsync(() =>
        {
            string? prevId = SelectedConversation?.ThreadId;
            _suppressSelectionFetch = true;
            try
            {
                Conversations.Clear();
                foreach (var t in threads) Conversations.Add(t);
                SelectedConversation = Conversations.FirstOrDefault(c => c.ThreadId == prevId) ?? Conversations.FirstOrDefault();
            }
            finally
            {
                _suppressSelectionFetch = false;
            }

            if (SelectedConversation is not null && SelectedConversation.ThreadId != prevId)
            {
                newlySelectedThreadToFetch = SelectedConversation.ThreadId;
                targetConv = SelectedConversation;
            }
        }, System.Windows.Threading.DispatcherPriority.Background);

        if (newlySelectedThreadToFetch is not null && targetConv is not null)
        {
            await LoadConversationMessagesAsync(targetConv);
        }
    }

    private async Task ReloadLocalThreadMessagesAsync(SmsConversation conv)
    {
        var localMsgs = await _host.Repository.GetSmsMessagesAsync(conv.DeviceId, conv.ThreadId, 150);
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            ActiveMessages.Clear();
            foreach (var m in localMsgs) ActiveMessages.Add(m);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task LoadConversationMessagesAsync(SmsConversation conv)
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.SmsMessagesRequest,
                _host.Identity.DeviceId,
                new SmsMessagesRequestPayload(conv.ThreadId, 120),
                targetDeviceId: session.DeviceId));
        }

        await ReloadLocalThreadMessagesAsync(conv);
    }

    public async Task RefreshContactsAsync()
    {
        var items = await _host.Repository.GetContactsAsync(_host.Mesh.ActiveSession?.DeviceId, ContactsSearchQuery);
        string sig = $"{ContactsSearchQuery}|{items.Count}|{items.FirstOrDefault()?.ContactId}|{items.LastOrDefault()?.ContactId}";
        if (sig == _lastContactsSignature && Contacts.Count == items.Count)
            return;

        _lastContactsSignature = sig;
        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;
        await disp.InvokeAsync(() =>
        {
            Contacts.Clear();
            foreach (var c in items) Contacts.Add(c);
            SelectedContact ??= Contacts.FirstOrDefault();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    [RelayCommand]
    private void StartNewConversation(string? prefillNumber = null)
    {
        IsCreatingNewThread = true;
        SelectedConversation = null;
        ActiveMessages.Clear();
        NewRecipientAddress = prefillNumber ?? "";
    }

    [RelayCommand]
    private async Task SendSmsAsync()
    {
        string body = ComposerBody.Trim();
        if (string.IsNullOrWhiteSpace(body)) return;

        string recipient = IsCreatingNewThread
            ? NewRecipientAddress.Trim()
            : (SelectedConversation?.Address ?? "");

        if (string.IsNullOrWhiteSpace(recipient)) return;

        var session = _host.Mesh.ActiveSession;
        string devId = session?.DeviceId ?? "offline-draft";
        string threadId = SelectedConversation?.ThreadId ?? recipient;

        var outgoingMsg = new SmsMessageItem
        {
            MessageId = "out-" + Guid.NewGuid().ToString("N"),
            ThreadId = threadId,
            DeviceId = devId,
            Address = recipient,
            Body = body,
            TimestampUtc = DateTimeOffset.UtcNow,
            IsOutgoing = true,
            DeliveryStatus = session is { IsConnected: true } ? "Sending..." : "Queued (Phone Offline)"
        };

        await _host.Repository.UpsertSmsMessagesAsync(devId, [outgoingMsg]);
        await _host.Repository.UpsertSmsConversationsAsync(devId,
        [
            new SmsConversation
            {
                ThreadId = threadId,
                DeviceId = devId,
                Address = recipient,
                ContactName = SelectedConversation?.ContactName ?? recipient,
                Snippet = body,
                UnreadCount = 0,
                LastMessageUtc = DateTimeOffset.UtcNow
            }
        ]);

        ComposerBody = "";
        IsCreatingNewThread = false;

        if (session is { IsConnected: true })
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.SmsSend,
                _host.Identity.DeviceId,
                new SmsSendPayload(recipient, body, threadId),
                targetDeviceId: session.DeviceId));
        }

        await RefreshConversationsAsync();
    }

    [RelayCommand]
    private async Task SyncFromPhoneAsync() => await _host.RequestFullDeviceSyncAsync();
}
