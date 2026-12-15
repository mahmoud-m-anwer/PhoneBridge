using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Transport.Bluetooth;
using NexLink.Transport.Discovery;
using NexLink.Windows.Services;
using NexLink.Windows.Themes;

namespace NexLink.Windows.ViewModels;

public sealed partial class MirroringDeviceAndSettingsViewModel : ObservableObject
{
    private readonly NexLinkApplicationHost _host;

    // Pairing & Discovery
    [ObservableProperty] private byte[]? _qrCodePngBytes;
    [ObservableProperty] private string _manualSixDigitPin = "------";
    [ObservableProperty] private string _localEndpointsSummary = "";
    [ObservableProperty] private string _localCertFingerprint = "";
    [ObservableProperty] private string _manualTargetIpPort = "";
    [ObservableProperty] private string _pairingStatusText = "Scan QR with NEXLINK Android Companion or select a discovered phone.";

    // Remote Device Control
    [ObservableProperty] private string _urlToOpen = "https://";
    [ObservableProperty] private string _textToPush = "";
    [ObservableProperty] private string _launchPackageName = "";

    // Screen Mirroring (scrcpy + adb)
    [ObservableProperty] private int _mirrorResolution = 1440;
    [ObservableProperty] private int _mirrorBitrateMbps = 8;
    [ObservableProperty] private int _mirrorMaxFps = 60;
    [ObservableProperty] private bool _mirrorFullscreen;
    [ObservableProperty] private bool _mirrorStayAwake = true;
    [ObservableProperty] private bool _mirrorTurnPhoneScreenOff;
    [ObservableProperty] private bool _mirrorEnableAudio = true;
    [ObservableProperty] private string _wirelessPairEndpoint = "";
    [ObservableProperty] private string _wirelessPairSixDigitCode = "";
    [ObservableProperty] private string _wirelessConnectEndpoint = "";
    [ObservableProperty] private MirroringSessionStatus _mirrorStatus = new();
    [ObservableProperty] private string _mirrorActionFeedback = "";

    // Theme & Customization
    [ObservableProperty] private NexLinkThemeId _selectedThemeId;
    [ObservableProperty] private string _customAccentHex = "";
    [ObservableProperty] private string _customBackgroundHex = "";
    [ObservableProperty] private double _cornerRadiusValue = 10.0;
    [ObservableProperty] private bool _isCompactDensity;
    [ObservableProperty] private SidebarAppearance _selectedSidebarAppearance;
    [ObservableProperty] private AnimationIntensity _selectedAnimationIntensity;
    [ObservableProperty] private string _selectedSoundStyle = "SubtleChime";
    [ObservableProperty] private bool _autoSyncClipboard = true;
    [ObservableProperty] private string _defaultIncomingFolder = "";
    [ObservableProperty] private string _activeThemeName = "NEXLINK";

    // Automation Studio
    [ObservableProperty] private string _newRuleName = "";
    [ObservableProperty] private AutomationTriggerKind _newRuleTrigger = AutomationTriggerKind.BatteryBelowThreshold;
    [ObservableProperty] private string _newRuleTriggerParam = "20";
    [ObservableProperty] private AutomationActionKind _newRuleAction = AutomationActionKind.ShowSystemAlert;
    [ObservableProperty] private string _newRuleActionParam = "Phone battery below 20%";

    public IReadOnlyList<ThemePaletteDefinition> AvailableThemes => NexLinkThemeEngine.BuiltInThemes;
    public ObservableCollection<ThemeOptionViewModel> ThemeOptions { get; } = [];
    public IReadOnlyList<string> CuratedAccentSwatches { get; } =
        ["#38BDF8", "#3B82F6", "#6366F1", "#10B981", "#F59E0B", "#F43F5E", "#A855F7", "#14B8A6"];
    public IReadOnlyList<int> ResolutionPresets { get; } = [720, 1080, 1440, 1920, 2560];
    public IReadOnlyList<int> FpsPresets { get; } = [30, 60, 90, 120];
    public IReadOnlyList<string> SoundStyles => SynthesizedSoundService.AvailableSoundStyles;
    public Array SidebarStyles => Enum.GetValues<SidebarAppearance>();
    public Array AnimationLevels => Enum.GetValues<AnimationIntensity>();
    public Array TriggerKinds => Enum.GetValues<AutomationTriggerKind>();
    public Array ActionKinds => Enum.GetValues<AutomationActionKind>();

    public ObservableCollection<DiscoveredDevice> DiscoveredPhones { get; } = [];
    public ObservableCollection<TrustedDevice> TrustedDevices { get; } = [];
    public ObservableCollection<BluetoothPairedPhoneInfo> BluetoothPhones { get; } = [];
    public ObservableCollection<AutomationRule> AutomationRules { get; } = [];

    public MirroringDeviceAndSettingsViewModel(NexLinkApplicationHost host)
    {
        _host = host;
        _localCertFingerprint = _host.Identity.CertificateFingerprint;
        _defaultIncomingFolder = _host.Transfers.DefaultIncomingDirectory;

        foreach (var palette in NexLinkThemeEngine.BuiltInThemes)
            ThemeOptions.Add(new ThemeOptionViewModel(palette));

        SyncThemePropertiesFromEngine();

        _host.ThemeEngine.ThemeChanged += (_, _) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(SyncThemePropertiesFromEngine);

        _host.Discovery.DeviceDiscovered += (_, _) => RefreshDiscoveredList();
        _host.Mirroring.StatusChanged += (_, st) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(() => MirrorStatus = st);
    }

    partial void OnSelectedThemeIdChanged(NexLinkThemeId value)
    {
        foreach (var option in ThemeOptions)
            option.IsActive = option.Id == value;
    }

    private void SyncThemePropertiesFromEngine()
    {
        var cur = _host.ThemeEngine.Current;
        SelectedThemeId = cur.Theme;
        CustomAccentHex = cur.CustomAccentHex ?? "";
        CustomBackgroundHex = cur.CustomBackgroundHex ?? "";
        CornerRadiusValue = cur.CornerRadiusBase;
        IsCompactDensity = cur.Density == UiDensity.Compact;
        SelectedSidebarAppearance = cur.Sidebar;
        SelectedAnimationIntensity = cur.Animation;
        SelectedSoundStyle = cur.NotificationSoundStyle;
        AutoSyncClipboard = _host.Clipboard.AutoSyncOutboundEnabled;
        ActiveThemeName = NexLinkThemeEngine.BuiltInThemes
            .FirstOrDefault(t => t.Id == cur.Theme)?.DisplayName ?? "NEXLINK";

        foreach (var option in ThemeOptions)
            option.IsActive = option.Id == cur.Theme;
    }

    private DateTimeOffset _credentialsRefreshAfterUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHardwareProbeUtc = DateTimeOffset.MinValue;

    public async Task RefreshAllAsync(bool probeHardware = false)
    {
        if (QrCodePngBytes is null || DateTimeOffset.UtcNow >= _credentialsRefreshAfterUtc)
        {
            RefreshPairingCredentials();
        }
        RefreshDiscoveredList();

        var trusted = await _host.Repository.GetTrustedDevicesAsync();
        var rules = await _host.Repository.GetAutomationRulesAsync();

        bool shouldProbeHw = probeHardware || (DateTimeOffset.UtcNow - _lastHardwareProbeUtc).TotalSeconds >= 60;
        IReadOnlyList<BluetoothPairedPhoneInfo>? btPhones = null;
        MirroringSessionStatus? adbSt = null;
        if (shouldProbeHw)
        {
            _lastHardwareProbeUtc = DateTimeOffset.UtcNow;
            btPhones = await _host.Bluetooth.GetPairedBluetoothPhonesAsync();
            adbSt = await _host.Mirroring.ProbeAdbDevicesAsync();
        }

        var disp = System.Windows.Application.Current?.Dispatcher;
        if (disp is not null)
        {
            await disp.InvokeAsync(() =>
            {
                TrustedDevices.Clear();
                foreach (var d in trusted) TrustedDevices.Add(d);

                AutomationRules.Clear();
                foreach (var r in rules) AutomationRules.Add(r);

                if (btPhones is not null)
                {
                    BluetoothPhones.Clear();
                    foreach (var b in btPhones) BluetoothPhones.Add(b);
                }

                if (adbSt is not null)
                {
                    MirrorStatus = adbSt;
                }
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    [RelayCommand]
    public void RefreshPairingCredentials()
    {
        var (payload, pngBytes, pin) = _host.Mesh.GenerateFreshPairingCredentials();
        QrCodePngBytes = pngBytes;
        ManualSixDigitPin = pin;
        LocalEndpointsSummary = string.Join("  |  ", payload.Endpoints);
        _credentialsRefreshAfterUtc = DateTimeOffset.UtcNow.AddMinutes(2);
    }

    private void RefreshDiscoveredList()
    {
        var list = _host.Discovery.DiscoveredDevices.OrderByDescending(d => d.LastSeenUtc).ToList();
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            DiscoveredPhones.Clear();
            foreach (var d in list) DiscoveredPhones.Add(d);
        });
    }

    [RelayCommand]
    private async Task RescanNetworkAsync()
    {
        PairingStatusText = "Scanning local Wi-Fi subnet & Bluetooth for Android phones...";
        await _host.Discovery.BroadcastPresenceBeaconAsync(probeSubnets: false);
        await _host.Discovery.ProbeLocalSubnetsForPeersAsync();
        RefreshDiscoveredList();
        var btPhones = await _host.Bluetooth.GetPairedBluetoothPhonesAsync();
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            BluetoothPhones.Clear();
            foreach (var b in btPhones) BluetoothPhones.Add(b);
        });
        PairingStatusText = DiscoveredPhones.Count > 0
            ? $"Found {DiscoveredPhones.Count} Android phone(s) on local Wi-Fi! Click 'Pair / Connect' below."
            : "Scan finished. Make sure PhoneBridge is open on your phone on the same Wi-Fi.";
    }

    [RelayCommand]
    private void AllowWindowsFirewall()
    {
        try
        {
            string cmd =
                "netsh advfirewall firewall delete rule name=\"PhoneBridge LAN\" >nul 2>&1 & " +
                "netsh advfirewall firewall add rule name=\"PhoneBridge LAN\" dir=in action=allow protocol=TCP localport=45991-45992 profile=any & " +
                "netsh advfirewall firewall add rule name=\"PhoneBridge LAN\" dir=in action=allow protocol=UDP localport=45990 profile=any";

            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{cmd}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(8000);
            PairingStatusText = "Windows Firewall rules added for PhoneBridge (ports 45990-45992). Direct QR scan from phone is now open!";
        }
        catch
        {
            PairingStatusText = "Firewall prompt cancelled — you can still pair directly from PC using 'Pair / Connect' below!";
        }
    }

    [RelayCommand]
    private async Task ConnectDiscoveredPhoneAsync(DiscoveredDevice? dev)
    {
        if (dev is null) return;
        PairingStatusText = $"Connecting to {dev.DeviceName} ({dev.Endpoint})...";
        try
        {
            await _host.Mesh.InitiateOutboundPairingOrConnectAsync(
                dev.IpAddress,
                dev.ControlPort,
                dev.CertificateFingerprint);
            PairingStatusText = $"Connected securely to {dev.DeviceName}.";
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            PairingStatusText = $"Connection failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ConnectManualEndpointAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualTargetIpPort)) return;
        string raw = ManualTargetIpPort.Trim();
        string host = raw.Contains(':') ? raw[..raw.LastIndexOf(':')] : raw;
        int port = raw.Contains(':') && int.TryParse(raw[(raw.LastIndexOf(':') + 1)..], out int p)
            ? p
            : ProtocolConstants.ControlTlsPort;

        PairingStatusText = $"Connecting to {host}:{port}...";
        try
        {
            await _host.Mesh.InitiateOutboundPairingOrConnectAsync(
                host,
                port);
            PairingStatusText = $"Connected to {host}:{port}.";
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            PairingStatusText = $"Manual connection failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ConnectUsbAdbTunnelAsync()
    {
        var (ok, msg) = await _host.Mirroring.EnableUsbNexLinkTunnelAsync();
        PairingStatusText = msg;
        if (ok)
        {
            ManualTargetIpPort = $"127.0.0.1:{ProtocolConstants.ControlTlsPort}";
            await ConnectManualEndpointAsync();
        }
    }

    [RelayCommand]
    private async Task DisconnectTrustedDeviceAsync(TrustedDevice? dev)
    {
        if (dev is null) return;
        await _host.Mesh.DisconnectDeviceAsync(dev.DeviceId);
        await RefreshAllAsync();
    }

    [RelayCommand]
    private async Task RevokeTrustedDeviceAsync(TrustedDevice? dev)
    {
        if (dev is null) return;
        await _host.Mesh.RevokeAndRemoveDeviceAsync(dev.DeviceId, purgeLocalHistory: true);
        await RefreshAllAsync();
    }

    // Remote Device Quick Actions
    [RelayCommand]
    public async Task RingPhoneAsync() => await SendSimpleCommandAsync("ring_start");

    [RelayCommand]
    public async Task StopRingingPhoneAsync() => await SendSimpleCommandAsync("ring_stop");

    [RelayCommand]
    public async Task TogglePhoneDndAsync()
    {
        bool currentDnd = _host.GetActiveTelemetry()?.IsDndEnabled ?? false;
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload("dnd_set", BoolValue: !currentDnd),
                targetDeviceId: session.DeviceId));
        }
    }

    [RelayCommand]
    private async Task OpenUrlOnPhoneAsync()
    {
        if (string.IsNullOrWhiteSpace(UrlToOpen)) return;
        await SendSimpleCommandAsync("open_url", UrlToOpen.Trim());
    }

    [RelayCommand]
    private async Task SendTextToPhoneAsync()
    {
        if (string.IsNullOrWhiteSpace(TextToPush)) return;
        await SendSimpleCommandAsync("send_text", TextToPush.Trim());
        TextToPush = "";
    }

    [RelayCommand]
    private async Task LaunchAndroidAppAsync()
    {
        if (string.IsNullOrWhiteSpace(LaunchPackageName)) return;
        await SendSimpleCommandAsync("launch_app", LaunchPackageName.Trim());
    }

    private async Task SendSimpleCommandAsync(string cmd, string? arg = null)
    {
        if (_host.Mesh.ActiveSession is { IsConnected: true } session)
        {
            await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                MessageTypes.DeviceCommand,
                _host.Identity.DeviceId,
                new DeviceCommandPayload(cmd, Argument: arg),
                targetDeviceId: session.DeviceId));
        }
    }

    // Screen Mirroring Commands
    private MirroringConfig BuildMirrorConfig() => new()
    {
        MaxResolution = MirrorResolution,
        BitrateMbps = MirrorBitrateMbps,
        MaxFps = MirrorMaxFps,
        StartFullscreen = MirrorFullscreen,
        StayAwake = MirrorStayAwake,
        TurnPhoneScreenOff = MirrorTurnPhoneScreenOff,
        EnableAudio = MirrorEnableAudio
    };

    [RelayCommand]
    private async Task ProbeAdbDevicesAsync()
    {
        MirrorStatus = await _host.Mirroring.ProbeAdbDevicesAsync();
        MirrorActionFeedback = MirrorStatus.DiagnosticMessage;
    }

    [RelayCommand]
    private async Task PairWirelessDebuggingAsync()
    {
        var (ok, msg) = await _host.Mirroring.PairWirelessDebuggingAsync(WirelessPairEndpoint, WirelessPairSixDigitCode);
        MirrorActionFeedback = msg;
        if (ok) WirelessPairSixDigitCode = "";
    }

    [RelayCommand]
    private async Task ConnectWirelessDebuggingAsync()
    {
        var (_, msg) = await _host.Mirroring.ConnectWirelessAdbAsync(WirelessConnectEndpoint);
        MirrorActionFeedback = msg;
    }

    [RelayCommand]
    public async Task StartMirroringSessionAsync()
    {
        var (_, msg) = await _host.Mirroring.StartScreenMirroringAsync(BuildMirrorConfig());
        MirrorActionFeedback = msg;
    }

    [RelayCommand]
    private async Task StartMirroringWithRecordingAsync()
    {
        string recordDir = Path.Combine(_host.Transfers.DefaultIncomingDirectory, "Recordings");
        Directory.CreateDirectory(recordDir);
        string mp4 = Path.Combine(recordDir, $"NEXLINK_Mirror_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        var (_, msg) = await _host.Mirroring.StartScreenMirroringAsync(BuildMirrorConfig(), recordToFilePath: mp4);
        MirrorActionFeedback = msg;
    }

    [RelayCommand]
    private void StopMirroringSession()
    {
        _host.Mirroring.StopScreenMirroring();
        MirrorActionFeedback = "Screen mirroring stopped.";
    }

    [RelayCommand]
    private async Task CapturePhoneScreenshotAsync()
    {
        string shotsDir = Path.Combine(_host.Transfers.DefaultIncomingDirectory, "Screenshots");
        var (_, _, msg) = await _host.Mirroring.CapturePhoneScreenshotAsync(shotsDir);
        MirrorActionFeedback = msg;
    }

    [RelayCommand]
    private async Task BrowseScrcpyToolsFolderAsync()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select Folder Containing scrcpy.exe and adb.exe"
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _host.Mirroring.SetCustomToolsDirectory(dlg.FolderName);
            await _host.Repository.SaveSettingAsync("custom_scrcpy_dir", dlg.FolderName);
            MirrorStatus = await _host.Mirroring.ProbeAdbDevicesAsync();
            MirrorActionFeedback = $"Configured tools directory: {dlg.FolderName}";
        }
    }

    // Theme & Customization Commands
    [RelayCommand]
    public async Task SelectThemePresetAsync(NexLinkThemeId themeId)
    {
        var def = NexLinkThemeEngine.BuiltInThemes.First(t => t.Id == themeId);
        SelectedThemeId = themeId;
        CustomAccentHex = "";
        CustomBackgroundHex = "";
        CornerRadiusValue = def.DefaultCornerRadius;
        ActiveThemeName = def.DisplayName;
        await ApplyThemeCustomizationAsync();
    }

    [RelayCommand]
    public async Task CycleThemeAsync()
    {
        var all = NexLinkThemeEngine.BuiltInThemes;
        int index = all.ToList().FindIndex(t => t.Id == SelectedThemeId);
        var next = all[(index + 1 + all.Count) % all.Count];
        await SelectThemePresetAsync(next.Id);
    }

    [RelayCommand]
    private async Task SelectAccentSwatchAsync(string? hex)
    {
        CustomAccentHex = hex ?? "";
        await ApplyThemeCustomizationAsync();
    }

    [RelayCommand]
    public async Task ApplyThemeCustomizationAsync()
    {
        var updated = new ThemeCustomization
        {
            Theme = SelectedThemeId,
            CustomAccentHex = string.IsNullOrWhiteSpace(CustomAccentHex) ? null : CustomAccentHex.Trim(),
            CustomBackgroundHex = string.IsNullOrWhiteSpace(CustomBackgroundHex) ? null : CustomBackgroundHex.Trim(),
            CornerRadiusBase = CornerRadiusValue,
            Density = IsCompactDensity ? UiDensity.Compact : UiDensity.Comfortable,
            Sidebar = SelectedSidebarAppearance,
            Animation = SelectedAnimationIntensity,
            NotificationSoundStyle = SelectedSoundStyle,
            GlobalNotificationPrivacy = _host.ThemeEngine.Current.GlobalNotificationPrivacy
        };
        await _host.ThemeEngine.UpdateAndPersistThemeAsync(updated);
        ActiveThemeName = NexLinkThemeEngine.BuiltInThemes
            .FirstOrDefault(t => t.Id == updated.Theme)?.DisplayName ?? ActiveThemeName;

        _host.Clipboard.AutoSyncOutboundEnabled = AutoSyncClipboard;
        await _host.Repository.SaveSettingAsync("clipboard_autosync", AutoSyncClipboard);
    }

    [RelayCommand]
    private void PreviewNotificationSound() => SynthesizedSoundService.PlayNotificationChime(SelectedSoundStyle);

    [RelayCommand]
    private async Task BrowseDefaultIncomingFolderAsync()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select Default Folder for Incoming Phone Files"
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            DefaultIncomingFolder = dlg.FolderName;
            _host.Transfers.DefaultIncomingDirectory = dlg.FolderName;
            await _host.Repository.SaveSettingAsync("default_incoming_folder", dlg.FolderName);
        }
    }

    // Automation Rules Commands
    [RelayCommand]
    private async Task AddAutomationRuleAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRuleName)) return;
        var rule = new AutomationRule
        {
            RuleId = "rule-" + Guid.NewGuid().ToString("N")[..8],
            Name = NewRuleName.Trim(),
            IsEnabled = true,
            UserConfirmedPermission = true,
            Trigger = NewRuleTrigger,
            TriggerParameter = NewRuleTriggerParam.Trim(),
            Action = NewRuleAction,
            ActionParameter = NewRuleActionParam.Trim()
        };
        await _host.Repository.UpsertAutomationRuleAsync(rule);
        NewRuleName = "";
        await RefreshAllAsync();
    }

    [RelayCommand]
    private async Task ToggleAutomationRuleAsync(AutomationRule? rule)
    {
        if (rule is null) return;
        await _host.Repository.UpsertAutomationRuleAsync(rule);
    }

    [RelayCommand]
    private async Task DeleteAutomationRuleAsync(AutomationRule? rule)
    {
        if (rule is null) return;
        await _host.Repository.DeleteAutomationRuleAsync(rule.RuleId);
        await RefreshAllAsync();
    }

    [RelayCommand]
    private async Task PurgeAllLocalDataAsync()
    {
        var confirm = System.Windows.MessageBox.Show(
            "This will disconnect all paired phones and permanently delete all locally cached notifications, messages, contacts, call logs, and trusted device keys.\n\nProceed?",
            "NEXLINK Privacy Purge",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);

        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        var devices = await _host.Repository.GetTrustedDevicesAsync();
        foreach (var d in devices)
            await _host.Mesh.RevokeAndRemoveDeviceAsync(d.DeviceId, purgeLocalHistory: true);

        await _host.Repository.ClearClipboardHistoryAsync(keepPinned: false);
        await RefreshAllAsync();
    }
}
