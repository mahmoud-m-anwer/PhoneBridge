using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Core.Services;
using NexLink.Data;
using NexLink.Transport.Adb;
using NexLink.Transport.Bluetooth;
using NexLink.Transport.Discovery;
using NexLink.Transport.Tls;
using NexLink.Transport.Transfers;
using NexLink.Windows.Themes;

namespace NexLink.Windows.Services;

/// <summary>
/// Central orchestrator coordinating SQLite persistence, Mutual TLS 1.3 sessions, UDP LAN discovery,
/// Bluetooth audio/RFCOMM, ADB/scrcpy mirroring, clipboard sync, notifications, calls, SMS, and automation.
/// </summary>
public sealed class NexLinkApplicationHost : IAsyncDisposable
{
    public string AppDataDirectory { get; }
    public LocalDeviceIdentity Identity { get; }
    public INexLinkRepository Repository { get; }
    public NexLinkThemeEngine ThemeEngine { get; }
    public AutomationAndFocusEngine AutomationEngine { get; }
    public UniversalSearchService SearchService { get; }
    public DeviceMeshCoordinator Mesh { get; }
    public UdpLanDiscoveryService Discovery { get; }
    public ChunkedBinaryTransferService Transfers { get; }
    public WindowsBluetoothService Bluetooth { get; }
    public AdbAndScrcpyService Mirroring { get; }
    public WindowsClipboardService Clipboard { get; }

    private readonly ConcurrentDictionary<string, LiveDeviceTelemetry> _telemetryByDevice = new();
    private readonly ConcurrentDictionary<string, byte> _inFlightReverseConnects = new(StringComparer.OrdinalIgnoreCase);
    private ActiveCallSession? _activeCall;
    private ActiveMediaSession _activeMedia = new();

    public event EventHandler? StateChanged;
    public event EventHandler<PhoneNotification>? NotificationBannerRequested;
    public event EventHandler<ActiveCallSession?>? ActiveCallChanged;
    public event EventHandler<FsListResponsePayload>? RemoteDirectoryLoaded;
    public event EventHandler<IReadOnlyList<MediaGalleryItem>>? GalleryItemsReceived;
    public event EventHandler<(string MediaId, string? JpegBase64)>? GalleryThumbnailReceived;
    public event EventHandler<string>? SmsThreadMessagesUpdated;
    public event EventHandler<string>? ToastAlertRequested;
    public event EventHandler<string>? NavigationRequested;

    public NexLinkApplicationHost(string? customDataDir = null)
    {
        AppDataDirectory = customDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NEXLINK");
        Directory.CreateDirectory(AppDataDirectory);

        Identity = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(
            Path.Combine(AppDataDirectory, "security"));

        Repository = new SqliteNexLinkRepository(Path.Combine(AppDataDirectory, "nexlink.db"));
        ThemeEngine = new NexLinkThemeEngine(Repository);
        AutomationEngine = new AutomationAndFocusEngine(Repository);
        SearchService = new UniversalSearchService(Repository);

        Mesh = new DeviceMeshCoordinator(Identity, Repository);
        Discovery = new UdpLanDiscoveryService(Identity);
        Transfers = new ChunkedBinaryTransferService(Identity, Repository);
        Bluetooth = new WindowsBluetoothService();
        Mirroring = new AdbAndScrcpyService();
        Clipboard = new WindowsClipboardService();

        WireSubsystemEvents();
    }

    public LiveDeviceTelemetry? GetActiveTelemetry()
    {
        string? id = Mesh.ActiveSession?.DeviceId;
        if (id is null) return null;
        return _telemetryByDevice.TryGetValue(id, out var t) ? t : null;
    }

    public ActiveCallSession? CurrentCall => _activeCall;
    public ActiveMediaSession CurrentMedia => _activeMedia;

    private bool _coreThemeInitialized;

    public async Task InitializeCoreThemeAsync(CancellationToken ct = default)
    {
        if (_coreThemeInitialized) return;
        await Repository.InitializeAsync(ct);
        await ThemeEngine.LoadAndApplySavedThemeAsync(ct: ct);
        _coreThemeInitialized = true;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        await InitializeCoreThemeAsync(ct);
        await AutomationEngine.InitializeDefaultsAsync(ct);

        string? savedDownloads = await Repository.GetSettingAsync<string>("default_incoming_folder", null, ct);
        if (!string.IsNullOrWhiteSpace(savedDownloads))
            Transfers.DefaultIncomingDirectory = savedDownloads;

        bool autoClipboard = await Repository.GetSettingAsync("clipboard_autosync", true, ct);
        Clipboard.AutoSyncOutboundEnabled = autoClipboard;

        string? scrcpyDir = await Repository.GetSettingAsync<string>("custom_scrcpy_dir", null, ct);
        if (!string.IsNullOrWhiteSpace(scrcpyDir))
            Mirroring.SetCustomToolsDirectory(scrcpyDir);

        Transfers.Start(ProtocolConstants.TransferTlsPort);
        Mesh.ListeningTransferPort = Transfers.ListeningPort;
        Mesh.Start(ProtocolConstants.ControlTlsPort);
        Discovery.Start();

        _ = Bluetooth.StartRfcommControlProviderAsync();
        _ = Discovery.BroadcastPresenceBeaconAsync(ct: ct);
    }

    private void WireSubsystemEvents()
    {
        Mesh.DeviceConnected += async (_, session) =>
        {
            _telemetryByDevice[session.DeviceId] = new LiveDeviceTelemetry
            {
                DeviceId = session.DeviceId,
                ActiveTransport = session.Transport,
                RttMilliseconds = session.LastRttMs,
                Quality = LiveDeviceTelemetry.ComputeQuality(session.Transport, session.LastRttMs)
            };

            // Request initial telemetry, contacts, and SMS threads
            await RequestFullDeviceSyncAsync(session);

            // Automatically connect PC Bluetooth Speaker Sink ('M') in background so phone media audio routes to PC headset!
            _ = Task.Run(async () =>
            {
                try { await Bluetooth.EnablePcBluetoothSpeakerSinkAsync(session.DeviceName); }
                catch { }
            });

            var fired = await AutomationEngine.EvaluateTriggerAsync(AutomationTriggerKind.PhoneConnected, session.DeviceName);
            ExecuteAutomationActions(fired);
            StateChanged?.Invoke(this, EventArgs.Empty);
        };

        Mesh.DeviceDisconnected += async (_, deviceId) =>
        {
            if (_telemetryByDevice.TryGetValue(deviceId, out var t))
            {
                t.ActiveTransport = TransportKind.None;
                t.Quality = ConnectionQuality.Disconnected;
            }
            var fired = await AutomationEngine.EvaluateTriggerAsync(AutomationTriggerKind.PhoneDisconnected, deviceId);
            ExecuteAutomationActions(fired);
            StateChanged?.Invoke(this, EventArgs.Empty);
        };

        Mesh.SessionRttUpdated += (_, info) =>
        {
            if (_telemetryByDevice.TryGetValue(info.DeviceId, out var t))
            {
                var session = Mesh.GetSession(info.DeviceId);
                var tr = session?.Transport ?? TransportKind.LanTls;
                t.ActiveTransport = tr;
                t.RttMilliseconds = info.RttMs;
                t.Quality = LiveDeviceTelemetry.ComputeQuality(tr, info.RttMs);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        };

        Mesh.DeviceEnvelopeReceived += async (_, args) =>
        {
            await HandleIncomingEnvelopeAsync(args.DeviceId, args.Envelope);
        };

        Discovery.ShouldSkipSubnetProbe = () => Mesh.ConnectedSessions.Count > 0;

        Discovery.ReverseConnectRequested += async (_, dev) =>
        {
            if (Mesh.GetSession(dev.DeviceId) is { IsConnected: true })
                return;

            // Prevent duplicate UDP burst packets from opening multiple concurrent SAS pairing handshakes!
            if (!_inFlightReverseConnects.TryAdd(dev.IpAddress, 1))
                return;

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                await Mesh.InitiateOutboundPairingOrConnectAsync(
                    dev.IpAddress,
                    dev.ControlPort,
                    dev.CertificateFingerprint,
                    ct: cts.Token);
            }
            catch
            {
                // User declined or remote already connected
            }
            finally
            {
                _inFlightReverseConnects.TryRemove(dev.IpAddress, out byte _);
            }
        };

        Clipboard.LocalClipboardCaptured += async (_, entry) =>
        {
            await Repository.AddClipboardEntryAsync(entry);
            if (Mesh.ActiveSession is { IsConnected: true } session)
            {
                await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                    MessageTypes.ClipboardPush,
                    Identity.DeviceId,
                    entry,
                    targetDeviceId: session.DeviceId));
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        };

        Transfers.TransferCompleted += async (_, job) =>
        {
            if (job.Direction == TransferDirection.AndroidToWindows)
            {
                var fired = await AutomationEngine.EvaluateTriggerAsync(AutomationTriggerKind.FileReceived, job.FileName);
                ExecuteAutomationActions(fired, job);
                ToastAlertRequested?.Invoke(this, $"File received & SHA-256 verified: {job.FileName}");
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public void RequestToast(string message) => ToastAlertRequested?.Invoke(this, message);

    public async Task<string> ResolveSavedContactNameAsync(string? deviceId, string phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber)) return "Cellular Call";
        string digits = new(phoneNumber.Where(char.IsAsciiDigit).ToArray());
        string tail = digits.Length >= 9 ? digits[^9..] : digits;
        if (tail.Length < 4) return phoneNumber;

        var contacts = await Repository.GetContactsAsync(deviceId, tail);
        var match = contacts.FirstOrDefault(c => c.DisplayName.Any(char.IsLetter));
        return match?.DisplayName ?? phoneNumber;
    }

    public async Task BeginOutgoingCallSessionAsync(string deviceId, string phoneNumber)
    {
        string contactName = await ResolveSavedContactNameAsync(deviceId, phoneNumber);
        var session = Mesh.GetSession(deviceId);
        var (tier, hint) = await Bluetooth.InspectCallAudioCapabilityAsync(session?.DeviceName);

        var outgoing = new ActiveCallSession
        {
            CallId = "out-" + Guid.NewGuid().ToString("N")[..8],
            DeviceId = deviceId,
            State = CallStateKind.OutgoingDialing,
            Direction = CallDirection.Outgoing,
            PhoneNumber = phoneNumber,
            ContactName = contactName,
            StartedAtUtc = DateTimeOffset.UtcNow,
            ConnectedAtUtc = DateTimeOffset.UtcNow,
            CanAnswer = false,
            CanReject = true,
            CanEnd = true,
            CanMute = true,
            AudioTier = tier,
            TroubleshootingHint = hint
        };
        _activeCall = outgoing;
        ActiveCallChanged?.Invoke(this, outgoing);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task EndOrRejectActiveCallAsync()
    {
        var current = _activeCall;
        if (Mesh.ActiveSession is { IsConnected: true } session)
        {
            string action = current?.State == CallStateKind.IncomingRinging ? "reject" : "end";
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.CallCommand,
                Identity.DeviceId,
                new CallCommandPayload(action, CallId: current?.CallId),
                targetDeviceId: session.DeviceId));
        }
        _activeCall = null;
        ActiveCallChanged?.Invoke(this, null);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RequestFullDeviceSyncAsync(IDeviceSession? session = null)
    {
        session ??= Mesh.ActiveSession;
        if (session is null || !session.IsConnected) return;

        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.DeviceCommand, Identity.DeviceId, new DeviceCommandPayload("sync_request"), session.DeviceId));
        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.ContactsSyncRequest, Identity.DeviceId, new { }, session.DeviceId));
        await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.SmsThreadsRequest, Identity.DeviceId, new { }, session.DeviceId));
    }

    private async Task HandleIncomingEnvelopeAsync(string deviceId, ProtocolEnvelope env)
    {
        switch (env.Type)
        {
            case MessageTypes.DeviceStatus:
            {
                var status = env.ReadPayload<LiveDeviceTelemetry>();
                if (status is not null)
                {
                    var session = Mesh.GetSession(deviceId);
                    status.ActiveTransport = session?.Transport ?? TransportKind.LanTls;
                    status.RttMilliseconds = session?.LastRttMs ?? 12;
                    status.Quality = LiveDeviceTelemetry.ComputeQuality(status.ActiveTransport, status.RttMilliseconds);
                    status.LastSyncedUtc = DateTimeOffset.UtcNow;
                    _telemetryByDevice[deviceId] = status;

                    if (status.BatteryPercent > 0 && !status.IsCharging)
                    {
                        var fired = await AutomationEngine.EvaluateTriggerAsync(
                            AutomationTriggerKind.BatteryBelowThreshold,
                            status.BatteryPercent.ToString());
                        ExecuteAutomationActions(fired);
                    }
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.NotificationPosted:
            {
                var notif = env.ReadPayload<PhoneNotification>();
                if (notif is not null)
                {
                    var rules = await Repository.GetAppNotificationRulesAsync();
                    var appRule = rules.FirstOrDefault(r => r.PackageName.Equals(notif.PackageName, StringComparison.OrdinalIgnoreCase));

                    await Repository.UpsertNotificationAsync(notif);

                    // Fallback Call Detection from Android InCallUI / Dialer notification (works even on older APKs!)
                    bool isCallNotification = string.Equals(notif.Category, "call", StringComparison.OrdinalIgnoreCase) ||
                                              notif.PackageName.Contains("incallui", StringComparison.OrdinalIgnoreCase) ||
                                              notif.PackageName.Contains("telecom", StringComparison.OrdinalIgnoreCase);
                    if (isCallNotification)
                    {
                        bool hasAnswerAction = notif.Actions.Any(a =>
                            a.Label.Contains("answer", StringComparison.OrdinalIgnoreCase) ||
                            a.Label.Contains("accept", StringComparison.OrdinalIgnoreCase) ||
                            a.Label.Contains("رد") || a.Label.Contains("قبول"));
                        if (_activeCall is null || _activeCall.CallId.StartsWith("notif:", StringComparison.Ordinal))
                        {
                            var callFromNotif = new ActiveCallSession
                            {
                                CallId = "notif:" + notif.NotificationKey,
                                DeviceId = deviceId,
                                State = hasAnswerAction ? CallStateKind.IncomingRinging : CallStateKind.Active,
                                Direction = hasAnswerAction ? CallDirection.Incoming : CallDirection.Outgoing,
                                PhoneNumber = notif.Content,
                                ContactName = string.IsNullOrWhiteSpace(notif.Title) ? notif.Content : notif.Title,
                                ConnectedAtUtc = DateTimeOffset.UtcNow,
                                CanAnswer = hasAnswerAction,
                                CanReject = true,
                                CanEnd = true,
                                CanMute = true,
                                TroubleshootingHint = "Use Answer / End Call or Speaker below to control your phone call."
                            };
                            _activeCall = callFromNotif;
                            if (hasAnswerAction)
                                SynthesizedSoundService.PlayNotificationChime(ThemeEngine.Current.NotificationSoundStyle);
                            ActiveCallChanged?.Invoke(this, callFromNotif);
                        }
                        StateChanged?.Invoke(this, EventArgs.Empty);
                        break;
                    }

                    bool suppress = AutomationEngine.ShouldSuppressNotificationBanner(notif.PackageName, appRule);
                    if (!suppress)
                    {
                        bool playSound = (appRule?.PlaySound ?? true) && AutomationEngine.ActiveProfile.EnableNotificationSound;
                        if (playSound)
                            SynthesizedSoundService.PlayNotificationChime(ThemeEngine.Current.NotificationSoundStyle);

                        NotificationBannerRequested?.Invoke(this, notif);
                    }
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.NotificationRemoved:
            {
                if (env.Payload is { } p && p.TryGetProperty("notificationKey", out var kProp))
                {
                    string? key = kProp.GetString();
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        await Repository.MarkNotificationDismissedAsync(deviceId, key);
                        if (_activeCall?.CallId == "notif:" + key)
                        {
                            _activeCall = null;
                            ActiveCallChanged?.Invoke(this, null);
                        }
                        StateChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
                break;
            }

            case MessageTypes.CallState:
            {
                var call = env.ReadPayload<ActiveCallSession>();
                if (call is not null)
                {
                    if (call.State is CallStateKind.Idle or CallStateKind.Ended)
                    {
                        _activeCall = null;
                        ActiveCallChanged?.Invoke(this, null);
                    }
                    else
                    {
                        bool wasRinging = _activeCall?.State == CallStateKind.IncomingRinging;
                        if (string.IsNullOrWhiteSpace(call.PhoneNumber) && !string.IsNullOrWhiteSpace(_activeCall?.PhoneNumber))
                        {
                            call.PhoneNumber = _activeCall.PhoneNumber;
                        }
                        if (string.IsNullOrWhiteSpace(call.ContactName) ||
                            call.ContactName == "Cellular Call" ||
                            call.ContactName == call.PhoneNumber)
                        {
                            call.ContactName = !string.IsNullOrWhiteSpace(_activeCall?.ContactName) && _activeCall.ContactName != "Cellular Call"
                                ? _activeCall.ContactName
                                : await ResolveSavedContactNameAsync(deviceId, call.PhoneNumber);
                        }

                        call.ConnectedAtUtc = _activeCall?.ConnectedAtUtc ?? DateTimeOffset.UtcNow;
                        var session = Mesh.GetSession(deviceId);
                        var (tier, hint) = await Bluetooth.InspectCallAudioCapabilityAsync(session?.DeviceName);
                        call.AudioTier = tier;
                        call.TroubleshootingHint = hint;

                        if (call.State == CallStateKind.IncomingRinging && !wasRinging)
                        {
                            SynthesizedSoundService.PlayNotificationChime(ThemeEngine.Current.NotificationSoundStyle);
                        }

                        _activeCall = call;
                        ActiveCallChanged?.Invoke(this, call);
                    }
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.ContactsSyncBatch:
            {
                if (env.Payload is { } p && p.TryGetProperty("items", out var itemsEl))
                {
                    var items = itemsEl.Deserialize<List<ContactItem>>(NexLinkJson.Options) ?? [];
                    await Repository.UpsertContactsBatchAsync(deviceId, items);
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.CallHistorySync:
            {
                if (env.Payload is { } p && p.TryGetProperty("items", out var itemsEl))
                {
                    var calls = itemsEl.Deserialize<List<CallHistoryEntry>>(NexLinkJson.Options) ?? [];
                    await Repository.UpsertCallHistoryBatchAsync(deviceId, calls);
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.SmsThreadsBatch:
            {
                if (env.Payload is { } p && p.TryGetProperty("items", out var itemsEl))
                {
                    var threads = itemsEl.Deserialize<List<SmsConversation>>(NexLinkJson.Options) ?? [];
                    await Repository.UpsertSmsConversationsAsync(deviceId, threads);
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.SmsMessagesBatch:
            {
                if (env.Payload is { } p && p.TryGetProperty("items", out var itemsEl))
                {
                    var msgs = itemsEl.Deserialize<List<SmsMessageItem>>(NexLinkJson.Options) ?? [];
                    await Repository.UpsertSmsMessagesAsync(deviceId, msgs);
                    string tid = p.TryGetProperty("threadId", out var tidProp) ? (tidProp.GetString() ?? "") : "";
                    SmsThreadMessagesUpdated?.Invoke(this, tid);
                }
                break;
            }

            case MessageTypes.SmsReceived:
            {
                var msg = env.ReadPayload<SmsMessageItem>();
                if (msg is not null)
                {
                    await Repository.UpsertSmsMessagesAsync(deviceId, [msg]);
                    await Repository.UpsertSmsConversationsAsync(deviceId,
                    [
                        new SmsConversation
                        {
                            ThreadId = msg.ThreadId,
                            DeviceId = deviceId,
                            Address = msg.Address,
                            ContactName = msg.Address,
                            Snippet = msg.Body,
                            UnreadCount = 1,
                            LastMessageUtc = msg.TimestampUtc
                        }
                    ]);
                    SynthesizedSoundService.PlayNotificationChime(ThemeEngine.Current.NotificationSoundStyle);
                    ToastAlertRequested?.Invoke(this, $"New SMS from {msg.Address}: {msg.Body}");
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.ClipboardPush:
            {
                var clip = env.ReadPayload<ClipboardEntry>();
                if (clip is not null)
                {
                    await Repository.AddClipboardEntryAsync(clip);
                    Clipboard.ApplyIncomingClipboardEntry(clip);
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.MediaSessionState:
            {
                var media = env.ReadPayload<ActiveMediaSession>();
                if (media is not null)
                {
                    _activeMedia = media;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
                break;
            }

            case MessageTypes.FsListResponse:
            {
                var listing = env.ReadPayload<FsListResponsePayload>();
                if (listing is not null)
                    RemoteDirectoryLoaded?.Invoke(this, listing);
                break;
            }

            case MessageTypes.TransferOffer:
            {
                var offer = env.ReadPayload<TransferOfferPayload>();
                var session = Mesh.GetSession(deviceId);
                if (offer is not null && session is not null)
                {
                    var decision = await Transfers.RegisterIncomingOfferAsync(deviceId, session.DeviceName, offer);
                    await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                        MessageTypes.TransferAccept, Identity.DeviceId, decision, deviceId));
                    _ = Transfers.ExecuteOutboundStreamDownloadFallbackAsync(session, decision.TransferId);
                }
                break;
            }

            case MessageTypes.TransferAccept:
            {
                var decision = env.ReadPayload<TransferDecisionPayload>();
                var session = Mesh.GetSession(deviceId);
                if (decision is { Accepted: true } && session is not null)
                {
                    _ = Transfers.ExecuteOutboundStreamUploadAsync(session, decision.TransferId, decision.ResumeOffsetBytes);
                }
                break;
            }

            case MessageTypes.GalleryListResponse:
            {
                if (env.Payload is { } p && p.TryGetProperty("items", out var itemsEl))
                {
                    var items = itemsEl.Deserialize<List<MediaGalleryItem>>(NexLinkJson.Options) ?? [];
                    GalleryItemsReceived?.Invoke(this, items);
                }
                break;
            }

            case MessageTypes.GalleryThumbnailResponse:
            {
                var thumb = env.ReadPayload<GalleryThumbnailResponsePayload>();
                if (thumb is not null)
                    GalleryThumbnailReceived?.Invoke(this, (thumb.MediaId, thumb.JpegBase64));
                break;
            }

            case MessageTypes.DeviceCommandResult:
            case MessageTypes.NotificationReplyResult:
            case MessageTypes.CallCommandResult:
            case MessageTypes.SmsSendResult:
            {
                var res = env.ReadPayload<CommandResultPayload>();
                if (res is not null)
                    ToastAlertRequested?.Invoke(this, res.Message);
                break;
            }
        }
    }

    private void ExecuteAutomationActions(IReadOnlyList<AutomationRule> rules, FileTransferJob? relatedFile = null)
    {
        foreach (var rule in rules)
        {
            switch (rule.Action)
            {
                case AutomationActionKind.NavigateToOverview:
                    NavigationRequested?.Invoke(this, "Overview");
                    break;
                case AutomationActionKind.ShowSystemAlert:
                    ToastAlertRequested?.Invoke(this, rule.ActionParameter);
                    break;
                case AutomationActionKind.ActivateProfile:
                    _ = AutomationEngine.ActivateProfileAsync(rule.ActionParameter);
                    break;
                case AutomationActionKind.StartFocusSession:
                    if (int.TryParse(rule.ActionParameter, out int mins))
                        AutomationEngine.StartFocusSession(mins);
                    break;
                case AutomationActionKind.MuteDesktopNotificationSound:
                    ThemeEngine.Current.NotificationSoundStyle = "Silent";
                    break;
                case AutomationActionKind.SaveIncomingFilesToFolder:
                    if (relatedFile is not null && !string.IsNullOrWhiteSpace(rule.ActionParameter) && File.Exists(relatedFile.DestinationPath))
                    {
                        try
                        {
                            string dest = SafeFileValidator.ResolveSafeDestinationPath(rule.ActionParameter, relatedFile.FileName, out _);
                            if (!string.Equals(Path.GetFullPath(dest), Path.GetFullPath(relatedFile.DestinationPath), StringComparison.OrdinalIgnoreCase)
                                && !File.Exists(dest))
                            {
                                File.Move(relatedFile.DestinationPath, dest);
                                relatedFile.DestinationPath = dest;
                            }
                        }
                        catch
                        {
                        }
                    }
                    break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Clipboard.Dispose();
        await Mirroring.DisposeAsync();
        await Bluetooth.DisposeAsync();
        await Transfers.DisposeAsync();
        await Discovery.DisposeAsync();
        await Mesh.DisposeAsync();
        await Repository.DisposeAsync();
    }
}
