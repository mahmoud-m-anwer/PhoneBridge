using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NexLink.Core.Models;
using NexLink.Core.Services;
using NexLink.Windows.Services;

namespace NexLink.Windows.ViewModels;

public sealed partial class MainShellViewModel : ObservableObject
{
    public NexLinkApplicationHost Host { get; }

    public NotificationsViewModel NotificationsVm { get; }
    public CallsViewModel CallsVm { get; }
    public MessagesAndContactsViewModel MessagesVm { get; }
    public FilesAndClipboardViewModel FilesVm { get; }
    public PhotosAndMediaViewModel PhotosVm { get; }
    public MirroringDeviceAndSettingsViewModel SettingsAndDevicesVm { get; }

    [ObservableProperty] private string _currentRoute = "Overview";
    [ObservableProperty] private bool _isSidebarCollapsed;
    [ObservableProperty] private bool _showOnboarding;
    [ObservableProperty] private int _onboardingStep = 1;
    [ObservableProperty] private string _activeArchetype = nameof(ThemeLayoutArchetype.FloatingIslands);
    [ObservableProperty] private bool _isRgbLineTheme;

    // Header & Dashboard Telemetry
    [ObservableProperty] private bool _isDeviceConnected;
    [ObservableProperty] private string _connectionStatusLabel = "NOT CONNECTED";
    [ObservableProperty] private string _connectedDeviceTitle = "No Phone Connected";
    [ObservableProperty] private string _connectedDeviceSubtitle = "Scan QR or discover on local Wi-Fi to link your Android smartphone";
    [ObservableProperty] private string _transportBadgeText = "STANDBY";
    [ObservableProperty] private string _qualityBadgeText = "Offline";
    [ObservableProperty] private int _batteryPercent = 0;
    [ObservableProperty] private string _batteryStatusText = "--%";
    [ObservableProperty] private string _storageSummaryText = "Storage --";
    [ObservableProperty] private string _networkSummaryText = "Wi-Fi / Cellular --";
    [ObservableProperty] private string _lastSyncText = "Waiting for session";
    [ObservableProperty] private TrustedDevice? _selectedSwitcherDevice;

    // Universal Search
    [ObservableProperty] private string _universalSearchQuery = "";
    [ObservableProperty] private bool _isSearchPopupOpen;

    // Profiles, Focus & Alerts
    [ObservableProperty] private DeviceProfile? _selectedProfile;
    [ObservableProperty] private bool _isFocusModeActive;
    [ObservableProperty] private string _focusBadgeText = "Focus Off";
    [ObservableProperty] private PairingChallengePrompt? _pendingPairingChallenge;
    [ObservableProperty] private string? _toastMessage;

    public ObservableCollection<TrustedDevice> PairedDevices { get; } = [];
    public ObservableCollection<DeviceProfile> Profiles { get; } = [];
    public ObservableCollection<UniversalSearchResult> SearchResults { get; } = [];

    // Dashboard Snapshot Collections
    public ObservableCollection<NotificationItemViewModel> RecentNotifications { get; } = [];
    public ObservableCollection<SmsConversation> RecentMessages { get; } = [];
    public ObservableCollection<CallHistoryEntry> RecentCalls { get; } = [];
    public ObservableCollection<FileTransferJob> RecentTransfers { get; } = [];

    public MainShellViewModel(NexLinkApplicationHost host)
    {
        Host = host;
        NotificationsVm = new NotificationsViewModel(host);
        CallsVm = new CallsViewModel(host);
        MessagesVm = new MessagesAndContactsViewModel(host);
        FilesVm = new FilesAndClipboardViewModel(host);
        PhotosVm = new PhotosAndMediaViewModel(host);
        SettingsAndDevicesVm = new MirroringDeviceAndSettingsViewModel(host);
        SyncArchetypeFromThemeEngine();

        Host.ThemeEngine.ThemeChanged += (_, _) =>
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(SyncArchetypeFromThemeEngine);

        Host.StateChanged += (_, _) => ScheduleCoalescedRefresh();
        Host.NavigationRequested += (_, route) =>
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Navigate(route));
        Host.ToastAlertRequested += (_, msg) => ShowEphemeralToast(msg);
        Host.Mesh.PairingVerificationRequested += (_, prompt) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                PendingPairingChallenge = prompt;
                var win = System.Windows.Application.Current.MainWindow;
                if (win is not null)
                {
                    if (win.WindowState == System.Windows.WindowState.Minimized)
                        win.WindowState = System.Windows.WindowState.Normal;
                    win.Activate();
                }
            });
        Host.Mesh.PairingVerificationCompleted += (_, tempId) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                if (PendingPairingChallenge?.SessionTempId == tempId)
                    PendingPairingChallenge = null;
            });
        Host.AutomationEngine.FocusStateChanged += (_, st) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                IsFocusModeActive = st.IsActive;
                FocusBadgeText = st.IsActive && st.EndsAtUtc.HasValue
                    ? $"Focus until {st.EndsAtUtc.Value.ToLocalTime():HH:mm}"
                    : "Focus Off";
            });
    }

    partial void OnUniversalSearchQueryChanged(string value) => _ = RunUniversalSearchAsync(value);

    partial void OnSelectedSwitcherDeviceChanged(TrustedDevice? value)
    {
        if (value is not null && Host.Mesh.ActiveSession?.DeviceId != value.DeviceId)
        {
            Host.Mesh.SetActiveDevice(value.DeviceId);
            _ = RefreshDashboardAndSubViewsAsync();
        }
    }

    partial void OnSelectedProfileChanged(DeviceProfile? value)
    {
        if (value is not null && Host.AutomationEngine.ActiveProfile.ProfileId != value.ProfileId)
        {
            _ = ActivateProfileWithOptionalThemeAsync(value);
        }
    }

    private async Task ActivateProfileWithOptionalThemeAsync(DeviceProfile profile)
    {
        await Host.AutomationEngine.ActivateProfileAsync(profile.ProfileId);
        if (profile.LinkedTheme.HasValue)
        {
            await SettingsAndDevicesVm.SelectThemePresetAsync(profile.LinkedTheme.Value);
        }
    }

    public async Task InitializeUiStateAsync()
    {
        SyncArchetypeFromThemeEngine();
        bool onboarded = await Host.Repository.GetSettingAsync("onboarding_completed", false);
        ShowOnboarding = !onboarded;

        var profiles = await Host.Repository.GetDeviceProfilesAsync();
        Profiles.Clear();
        foreach (var p in profiles) Profiles.Add(p);
        SelectedProfile = Profiles.FirstOrDefault(p => p.ProfileId == Host.AutomationEngine.ActiveProfile.ProfileId)
                          ?? Profiles.FirstOrDefault();

        await RefreshDashboardAndSubViewsAsync();
    }

    private int _refreshRunning;
    private int _refreshRequested;

    private void ScheduleCoalescedRefresh()
    {
        System.Threading.Interlocked.Exchange(ref _refreshRequested, 1);
        if (System.Threading.Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                while (System.Threading.Interlocked.Exchange(ref _refreshRequested, 0) == 1)
                {
                    await Task.Delay(90);
                    await RefreshDashboardAndSubViewsAsync();
                }
            }
            catch
            {
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _refreshRunning, 0);
            }
        });
    }

    public async Task RefreshDashboardAndSubViewsAsync()
    {
        var trusted = await Host.Repository.GetTrustedDevicesAsync();
        var activeSession = Host.Mesh.ActiveSession;
        var telemetry = Host.GetActiveTelemetry();
        string route = CurrentRoute;

        // Only refresh active route's heavy ViewModel instead of all 6 tabs on every packet!
        switch (route)
        {
            case "Overview":
            case "Notifications":
                await NotificationsVm.RefreshAsync();
                break;
            case "Calls":
                await CallsVm.RefreshAsync(refreshHardware: false);
                break;
            case "Messages":
                await MessagesVm.RefreshConversationsAsync();
                break;
            case "Contacts":
                await MessagesVm.RefreshContactsAsync();
                break;
            case "Files":
                await FilesVm.RefreshAllAsync(requestRemoteDir: false);
                break;
            case "Photos":
            case "MediaControl":
                PhotosVm.RefreshMediaState();
                break;
            case "DeviceManagement":
            case "Mirroring":
            case "Settings":
                await SettingsAndDevicesVm.RefreshAllAsync(probeHardware: false);
                break;
        }

        IReadOnlyList<SmsConversation>? dashThreads = null;
        IReadOnlyList<CallHistoryEntry>? dashCalls = null;
        if (route == "Overview")
        {
            dashThreads = await Host.Repository.GetSmsConversationsAsync(activeSession?.DeviceId);
            dashCalls = await Host.Repository.GetCallHistoryAsync(activeSession?.DeviceId, 6);
            FilesVm.RefreshTransfers();
        }

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is null) return;

        await disp.InvokeAsync(() =>
        {
            PairedDevices.Clear();
            foreach (var d in trusted) PairedDevices.Add(d);

            if (activeSession is { IsConnected: true })
            {
                bool wasDisconnected = !IsDeviceConnected;
                IsDeviceConnected = true;
                ConnectionStatusLabel = "CONNECTED";
                if (ShowOnboarding)
                {
                    ShowOnboarding = false;
                    _ = Host.Repository.SaveSettingAsync("onboarding_completed", true);
                }
                if (wasDisconnected)
                {
                    ShowEphemeralToast($"CONNECTED to {activeSession.DeviceName}");
                }
                var matchedMeta = trusted.FirstOrDefault(x => x.DeviceId == activeSession.DeviceId);
                ConnectedDeviceTitle = activeSession.DeviceName;
                ConnectedDeviceSubtitle = matchedMeta is not null
                    ? $"{matchedMeta.Manufacturer} {matchedMeta.Model} • Android {matchedMeta.OsVersion} • {activeSession.RemoteIpAddress}"
                    : $"Encrypted Session • {activeSession.RemoteIpAddress}";

                TransportBadgeText = activeSession.Transport switch
                {
                    TransportKind.UsbAdbTls => "USB TLS 1.3",
                    TransportKind.BluetoothRfcomm => "BLUETOOTH",
                    _ => "WI-FI TLS 1.3"
                };

                int rtt = telemetry?.RttMilliseconds ?? activeSession.LastRttMs;
                var q = telemetry?.Quality ?? LiveDeviceTelemetry.ComputeQuality(activeSession.Transport, rtt);
                QualityBadgeText = $"{q} ({rtt} ms)";

                if (telemetry is not null)
                {
                    BatteryPercent = Math.Max(0, telemetry.BatteryPercent);
                    BatteryStatusText = telemetry.BatteryPercent >= 0
                        ? $"{telemetry.BatteryPercent}% ({telemetry.ChargingSource})"
                        : "Synced";
                    StorageSummaryText = telemetry.StorageTotalBytes > 0
                        ? $"{Converters.ByteSizeFormatterConverter.FormatBytes(telemetry.StorageUsedBytes)} / {Converters.ByteSizeFormatterConverter.FormatBytes(telemetry.StorageTotalBytes)}"
                        : "Storage Ready";
                    NetworkSummaryText = $"{(telemetry.WifiConnected ? "Wi-Fi" : "Cellular")} • {telemetry.CellularOperator}".Trim(' ', '•');
                    LastSyncText = $"Last sync {telemetry.LastSyncedUtc.ToLocalTime():HH:mm:ss}";
                }
            }
            else
            {
                IsDeviceConnected = false;
                ConnectionStatusLabel = "NOT CONNECTED";
                ConnectedDeviceTitle = trusted.Count > 0 ? $"{trusted[0].DeviceName} (Offline)" : "No Phone Connected";
                ConnectedDeviceSubtitle = trusted.Count > 0
                    ? "Auto-reconnect active — open PhoneBridge on your phone on the same Wi-Fi / USB"
                    : "Open PhoneBridge on Android and scan the QR code or click Pair in Device Management";
                TransportBadgeText = "NOT CONNECTED";
                QualityBadgeText = "Disconnected";
                BatteryPercent = 0;
                BatteryStatusText = "--%";
                StorageSummaryText = "No active link";
                NetworkSummaryText = "Local Mesh Listening (:45991)";
                LastSyncText = "Idle (0% background polling)";
            }

            if (route == "Overview")
            {
                RecentNotifications.Clear();
                foreach (var n in NotificationsVm.Notifications.Take(5)) RecentNotifications.Add(n);

                if (dashThreads is not null)
                {
                    RecentMessages.Clear();
                    foreach (var m in dashThreads.Take(4)) RecentMessages.Add(m);
                }

                if (dashCalls is not null)
                {
                    RecentCalls.Clear();
                    foreach (var c in dashCalls.Take(4)) RecentCalls.Add(c);
                }

                RecentTransfers.Clear();
                foreach (var t in FilesVm.TransferJobs.Take(4)) RecentTransfers.Add(t);
            }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task RunUniversalSearchAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            IsSearchPopupOpen = false;
            SearchResults.Clear();
            return;
        }

        var hits = await Host.SearchService.SearchAsync(query);
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            SearchResults.Clear();
            foreach (var h in hits) SearchResults.Add(h);
            IsSearchPopupOpen = SearchResults.Count > 0;
        });
    }

    [RelayCommand]
    public void Navigate(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return;
        CurrentRoute = route;
        IsSearchPopupOpen = false;

        _ = Task.Run(async () =>
        {
            switch (route)
            {
                case "Overview":
                    await RefreshDashboardAndSubViewsAsync();
                    break;
                case "Notifications":
                    await NotificationsVm.RefreshAsync();
                    break;
                case "Calls":
                    await CallsVm.RefreshAsync(refreshHardware: true);
                    break;
                case "Messages":
                    await MessagesVm.RefreshConversationsAsync();
                    break;
                case "Contacts":
                    await MessagesVm.RefreshContactsAsync();
                    break;
                case "Photos":
                    await PhotosVm.RequestPhoneGalleryAsync();
                    break;
                case "Files":
                    await FilesVm.RefreshAllAsync(requestRemoteDir: true);
                    break;
                case "MediaControl":
                    PhotosVm.RefreshMediaState();
                    break;
                case "DeviceManagement":
                case "Mirroring":
                case "Settings":
                    await SettingsAndDevicesVm.RefreshAllAsync(probeHardware: true);
                    break;
            }
        });
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void ToggleFocusMode()
    {
        if (Host.AutomationEngine.CurrentFocus.IsActive)
            Host.AutomationEngine.StopFocusSession();
        else
            Host.AutomationEngine.StartFocusSession(45);
    }

    [RelayCommand]
    private void SelectSearchResult(UniversalSearchResult? result)
    {
        if (result is null) return;
        UniversalSearchQuery = "";
        IsSearchPopupOpen = false;
        Navigate(result.TargetRoute);
    }

    [RelayCommand]
    private void NextOnboardingStep()
    {
        if (OnboardingStep < 3) OnboardingStep++;
    }

    [RelayCommand]
    private void PreviousOnboardingStep()
    {
        if (OnboardingStep > 1) OnboardingStep--;
    }

    [RelayCommand]
    private async Task CompleteOnboardingAsync()
    {
        ShowOnboarding = false;
        await Host.Repository.SaveSettingAsync("onboarding_completed", true);
    }

    [RelayCommand]
    private void ReopenOnboarding()
    {
        OnboardingStep = 1;
        ShowOnboarding = true;
    }

    [RelayCommand]
    private void ApprovePairingChallenge()
    {
        PendingPairingChallenge?.UserDecision.TrySetResult(true);
        PendingPairingChallenge = null;
    }

    [RelayCommand]
    private void RejectPairingChallenge()
    {
        PendingPairingChallenge?.UserDecision.TrySetResult(false);
        PendingPairingChallenge = null;
    }

    private void SyncArchetypeFromThemeEngine()
    {
        var palette = Host.ThemeEngine.ActivePalette;
        ActiveArchetype = palette.Archetype.ToString();
        IsRgbLineTheme = palette.HasRgbLightLines;
    }

    public void ShowEphemeralToast(string message)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(async () =>
        {
            ToastMessage = message;
            await Task.Delay(4500);
            if (ToastMessage == message)
                ToastMessage = null;
        });
    }
}
