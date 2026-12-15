using NexLink.Core.Models;
using NexLink.Core.Protocol;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Windows.Networking.Sockets;

namespace NexLink.Transport.Bluetooth;

public sealed record BluetoothPairedPhoneInfo(
    string DeviceId,
    string Name,
    ulong BluetoothAddress,
    string FormattedMacAddress,
    bool IsConnected,
    bool SupportsA2dpSink,
    bool HasHandsFreeAudioEndpoint);

public sealed record AudioEndpointItem(
    string Id,
    string Name,
    bool IsBluetoothHandsFree);

public sealed class WindowsBluetoothService : IAsyncDisposable
{
    private RfcommServiceProvider? _rfcommProvider;
    private StreamSocketListener? _rfcommListener;
    private AudioPlaybackConnection? _activeA2dpConnection;

    public bool IsBluetoothRadioPresent { get; private set; }
    public bool IsBluetoothRadioPoweredOn { get; private set; }
    public bool IsA2dpAudioSinkActive { get; private set; }
    public string ActiveAudioSinkDeviceName { get; private set; } = "";

    public event EventHandler<(Stream SocketStream, string RemoteBluetoothName)>? RfcommClientConnected;
    public event EventHandler<string>? BluetoothAudioStatusChanged;

    public async Task RefreshAdapterStatusAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null)
            {
                IsBluetoothRadioPresent = false;
                IsBluetoothRadioPoweredOn = false;
                return;
            }

            IsBluetoothRadioPresent = true;
            var radio = await adapter.GetRadioAsync();
            if (radio is not null)
            {
                IsBluetoothRadioPoweredOn = radio.State == Windows.Devices.Radios.RadioState.On;
            }
            else
            {
                // Unpackaged desktop fallback: if paired device enumeration succeeds and adapter exists, radio is active
                var anyPaired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
                IsBluetoothRadioPoweredOn = anyPaired.Count > 0;
            }
        }
        catch
        {
            IsBluetoothRadioPresent = false;
            IsBluetoothRadioPoweredOn = false;
        }
    }

    public async Task<IReadOnlyList<BluetoothPairedPhoneInfo>> GetPairedBluetoothPhonesAsync()
    {
        var results = new List<BluetoothPairedPhoneInfo>();
        try
        {
            await RefreshAdapterStatusAsync();
            string selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var devices = await DeviceInformation.FindAllAsync(selector);

            string a2dpSelector = AudioPlaybackConnection.GetDeviceSelector();
            var a2dpDevices = await DeviceInformation.FindAllAsync(a2dpSelector);
            var a2dpNames = a2dpDevices.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var renderEndpoints = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
            var hfpEndpointNames = renderEndpoints
                .Where(e => e.Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ||
                            e.Name.Contains("Headset", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Name)
                .ToList();

            foreach (var devInfo in devices)
            {
                using var btDevice = await BluetoothDevice.FromIdAsync(devInfo.Id);
                if (btDevice is null) continue;

                string formattedMac = FormatMacAddress(btDevice.BluetoothAddress);
                bool hasA2dp = a2dpNames.Contains(btDevice.Name);
                bool hasHfp = hfpEndpointNames.Any(h => h.Contains(btDevice.Name, StringComparison.OrdinalIgnoreCase));

                results.Add(new BluetoothPairedPhoneInfo(
                    DeviceId: devInfo.Id,
                    Name: btDevice.Name,
                    BluetoothAddress: btDevice.BluetoothAddress,
                    FormattedMacAddress: formattedMac,
                    IsConnected: btDevice.ConnectionStatus == BluetoothConnectionStatus.Connected,
                    SupportsA2dpSink: hasA2dp,
                    HasHandsFreeAudioEndpoint: hasHfp));
            }
        }
        catch
        {
            // Gracefully return empty list if OS Bluetooth service is disabled
        }

        return results;
    }

    public async Task<IReadOnlyList<AudioEndpointItem>> GetAvailablePcAudioEndpointsAsync()
    {
        var endpoints = new List<AudioEndpointItem>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
            foreach (var d in devices.Where(x => x.IsEnabled))
            {
                bool isHfp = d.Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase);
                endpoints.Add(new AudioEndpointItem(d.Id, d.Name, isHfp));
            }
        }
        catch
        {
        }
        return endpoints;
    }

    public async Task<(CallAudioTier Tier, string Diagnostic)> InspectCallAudioCapabilityAsync(string? phoneName)
    {
        await RefreshAdapterStatusAsync();
        if (!IsBluetoothRadioPresent)
        {
            return (CallAudioTier.CallControlOnly,
                "No Bluetooth adapter detected on this PC. Call notifications and network call controls work, " +
                "but two-way PC voice audio requires a Bluetooth Hands-Free (HFP) adapter.");
        }

        if (!IsBluetoothRadioPoweredOn)
        {
            return (CallAudioTier.CallControlOnly,
                "Windows Bluetooth is currently turned off. Enable Bluetooth in Windows Settings to route two-way call voice through your PC.");
        }

        var pairedPhones = await GetPairedBluetoothPhonesAsync();
        var match = ResolveBestMatchingBluetoothPhone(pairedPhones, phoneName);

        if (match is null)
        {
            return (CallAudioTier.CallControlOnly,
                "Pair your phone via Windows Bluetooth once to stream phone audio to your PC headset.");
        }

        if (IsA2dpAudioSinkActive)
        {
            return (CallAudioTier.FullTwoWayBluetoothHfp,
                $"PC Bluetooth Audio Sink active with '{ActiveAudioSinkDeviceName}' -> outputting to your PC headset. (Note: Windows 11 reserves SIM call mic for OS Phone Link; use Phone Speaker button for calls).");
        }

        return (CallAudioTier.CallControlOnly,
            $"Matched Bluetooth phone '{match.Name}' ({match.FormattedMacAddress}). Turn ON Bluetooth on your phone and click 'Connect BT Audio' to stream phone audio to your PC headset.");
    }

    private static BluetoothPairedPhoneInfo? ResolveBestMatchingBluetoothPhone(
        IReadOnlyList<BluetoothPairedPhoneInfo> candidates,
        string? phoneNameOrHint)
    {
        if (candidates.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(phoneNameOrHint))
        {
            // 1. Exact or substring name match (e.g. user selected "M" or "Engyy" directly)
            var direct = candidates.FirstOrDefault(p =>
                string.Equals(p.Name, phoneNameOrHint, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(phoneNameOrHint, StringComparison.OrdinalIgnoreCase) ||
                phoneNameOrHint.Contains(p.Name, StringComparison.OrdinalIgnoreCase));
            if (direct is not null) return direct;

            // 2. Match Huawei IEEE OUI prefixes when phone model is HUAWEI (e.g. HUAWEI DUB-LX1 -> DC:90:88 'M')
            if (phoneNameOrHint.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase))
            {
                var huawei = candidates.FirstOrDefault(p =>
                    p.SupportsA2dpSink &&
                    (p.FormattedMacAddress.StartsWith("DC:90:88", StringComparison.OrdinalIgnoreCase) ||
                     p.FormattedMacAddress.StartsWith("48:DB:50", StringComparison.OrdinalIgnoreCase) ||
                     p.FormattedMacAddress.StartsWith("88:28:B3", StringComparison.OrdinalIgnoreCase) ||
                     p.FormattedMacAddress.StartsWith("F4:63:1F", StringComparison.OrdinalIgnoreCase)));
                if (huawei is not null) return huawei;
            }
        }

        // 3. Prefer an already-connected A2DP-capable phone, otherwise the first A2DP-capable phone!
        return candidates.FirstOrDefault(p => p.IsConnected && p.SupportsA2dpSink)
               ?? candidates.FirstOrDefault(p => p.SupportsA2dpSink)
               ?? candidates.FirstOrDefault();
    }

    public async Task<IReadOnlyList<string>> GetA2dpAudioSourceNamesAsync()
    {
        try
        {
            var devs = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector());
            return devs.Select(d => d.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task<(bool Success, string Message)> EnablePcBluetoothSpeakerSinkAsync(string phoneName)
    {
        try
        {
            DisconnectA2dpSink();

            // 1. Automatically power ON the Windows Bluetooth Radio if it is currently turned off!
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null)
            {
                return (false, "No Bluetooth hardware adapter detected on this PC.");
            }

            var radio = await adapter.GetRadioAsync();
            if (radio is not null && radio.State != Windows.Devices.Radios.RadioState.On)
            {
                try
                {
                    await radio.SetStateAsync(Windows.Devices.Radios.RadioState.On);
                    await Task.Delay(900);
                }
                catch
                {
                }
            }

            await RefreshAdapterStatusAsync();
            if (!IsBluetoothRadioPoweredOn)
            {
                OpenWindowsBluetoothSettings();
                return (false, "Opened Windows Bluetooth Settings — switch Bluetooth 'On' and pair your phone once.");
            }

            string selector = AudioPlaybackConnection.GetDeviceSelector();
            var devices = await DeviceInformation.FindAllAsync(selector);
            var pairedPhones = await GetPairedBluetoothPhonesAsync();
            var resolvedPhone = ResolveBestMatchingBluetoothPhone(pairedPhones, phoneName);
            string effectiveName = resolvedPhone?.Name ?? phoneName;

            var target = string.IsNullOrWhiteSpace(effectiveName)
                ? devices.FirstOrDefault()
                : devices.FirstOrDefault(d => string.Equals(d.Name, effectiveName, StringComparison.OrdinalIgnoreCase) ||
                                              d.Name.Contains(effectiveName, StringComparison.OrdinalIgnoreCase) ||
                                              effectiveName.Contains(d.Name, StringComparison.OrdinalIgnoreCase))
                  ?? devices.FirstOrDefault();

            if (target is null)
            {
                OpenWindowsBluetoothSettings();
                string label = string.IsNullOrWhiteSpace(phoneName) ? "your phone" : phoneName;
                return (false, $"Bluetooth is ON! Opened Windows Settings — click 'Add device -> Bluetooth' once to pair {label}.");
            }

            var connection = AudioPlaybackConnection.TryCreateFromId(target.Id);
            if (connection is null)
            {
                return (false, $"Windows could not initialize AudioPlaybackConnection for '{target.Name}'.");
            }

            connection.StateChanged += (_, _) =>
            {
                IsA2dpAudioSinkActive = connection.State == AudioPlaybackConnectionState.Opened;
                ActiveAudioSinkDeviceName = IsA2dpAudioSinkActive ? target.Name : "";
                BluetoothAudioStatusChanged?.Invoke(this, IsA2dpAudioSinkActive
                    ? $"Streaming phone audio from '{target.Name}' to PC Headset!"
                    : "Bluetooth audio sink standby — turn ON Bluetooth on your phone.");
            };

            // CRITICAL WINRT SEQUENCE: Must await StartAsync() BEFORE calling OpenAsync(), otherwise Windows 11 Audio Broker returns UnknownFailure!
            _activeA2dpConnection = connection;
            await connection.StartAsync();

            if (connection.State == AudioPlaybackConnectionState.Opened)
            {
                IsA2dpAudioSinkActive = true;
                ActiveAudioSinkDeviceName = target.Name;
                BluetoothAudioStatusChanged?.Invoke(this, $"Streaming phone audio from '{target.Name}' to PC Headset!");
                return (true, $"Connected to '{target.Name}'! All phone music, YouTube & media sound now plays through your PC headset.");
            }

            var openResult = await connection.OpenAsync();
            if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success ||
                connection.State == AudioPlaybackConnectionState.Opened)
            {
                IsA2dpAudioSinkActive = true;
                ActiveAudioSinkDeviceName = target.Name;
                BluetoothAudioStatusChanged?.Invoke(this, $"Streaming phone audio from '{target.Name}' to PC Headset!");
                return (true, $"Connected to '{target.Name}'! All phone music, YouTube & media sound now plays through your PC headset.");
            }

            return (false, $"PC Speaker Sink ready for '{target.Name}' (status: {openResult.Status}) — make sure Bluetooth is ON on your phone!");
        }
        catch (Exception ex)
        {
            return (false, $"Bluetooth audio routing error: {ex.Message}");
        }
    }

    public static void OpenWindowsBluetoothSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    public void DisconnectA2dpSink()
    {
        if (_activeA2dpConnection is not null)
        {
            try { _activeA2dpConnection.Dispose(); } catch { }
            _activeA2dpConnection = null;
        }
        IsA2dpAudioSinkActive = false;
        ActiveAudioSinkDeviceName = "";
    }

    public async Task<bool> StartRfcommControlProviderAsync()
    {
        try
        {
            await RefreshAdapterStatusAsync();
            if (!IsBluetoothRadioPoweredOn) return false;

            var serviceId = RfcommServiceId.FromUuid(ProtocolConstants.RfcommServiceUuid);
            _rfcommProvider = await RfcommServiceProvider.CreateAsync(serviceId);
            if (_rfcommProvider is null) return false;

            _rfcommListener = new StreamSocketListener();
            _rfcommListener.ConnectionReceived += async (_, args) =>
            {
                try
                {
                    using var btDev = await BluetoothDevice.FromHostNameAsync(args.Socket.Information.RemoteAddress);
                    string name = btDev?.Name ?? args.Socket.Information.RemoteAddress.DisplayName;
                    RfcommClientConnected?.Invoke(this, (args.Socket.InputStream.AsStreamForRead(), name));
                }
                catch
                {
                }
            };

            await _rfcommListener.BindServiceNameAsync(
                _rfcommProvider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionWithAuthentication);

            _rfcommProvider.StartAdvertising(_rfcommListener, radioDiscoverable: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatMacAddress(ulong address)
    {
        byte[] bytes = BitConverter.GetBytes(address);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public ValueTask DisposeAsync()
    {
        DisconnectA2dpSink();
        try { _rfcommProvider?.StopAdvertising(); } catch { }
        try { _rfcommListener?.Dispose(); } catch { }
        _rfcommProvider = null;
        _rfcommListener = null;
        return ValueTask.CompletedTask;
    }
}
