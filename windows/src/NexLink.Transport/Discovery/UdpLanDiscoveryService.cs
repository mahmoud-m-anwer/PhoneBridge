using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Transport.Framing;

namespace NexLink.Transport.Discovery;

public sealed class UdpLanDiscoveryService : IAsyncDisposable
{
    private readonly LocalDeviceIdentity _identity;
    private readonly int _controlPort;
    private readonly int _transferPort;
    private readonly int _udpPort;
    private readonly ConcurrentDictionary<string, DiscoveredDevice> _discovered = new();
    private readonly SemaphoreSlim _probeLock = new(1, 1);

    private UdpClient? _listenerClient;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private Task? _beaconHeartbeatTask;

    public event EventHandler<DiscoveredDevice>? DeviceDiscovered;
    public event EventHandler<DiscoveredDevice>? ReverseConnectRequested;
    public Func<bool>? ShouldSkipSubnetProbe { get; set; }

    public UdpLanDiscoveryService(
        LocalDeviceIdentity identity,
        int controlPort = ProtocolConstants.ControlTlsPort,
        int transferPort = ProtocolConstants.TransferTlsPort,
        int udpPort = ProtocolConstants.DiscoveryUdpPort)
    {
        _identity = identity;
        _controlPort = controlPort;
        _transferPort = transferPort;
        _udpPort = udpPort;
    }

    public IReadOnlyCollection<DiscoveredDevice> DiscoveredDevices => _discovered.Values.ToList();

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();

        _listenerClient = new UdpClient { EnableBroadcast = true };
        _listenerClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listenerClient.Client.Bind(new IPEndPoint(IPAddress.Any, _udpPort));

        try
        {
            _listenerClient.JoinMulticastGroup(IPAddress.Parse(ProtocolConstants.MulticastAddress));
        }
        catch
        {
            // Fallback to subnet broadcast if multicast join is restricted on virtual NICs
        }

        _listenTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _beaconHeartbeatTask = Task.Run(() => PeriodicBeaconAndProbeLoopAsync(_cts.Token));
    }

    private async Task PeriodicBeaconAndProbeLoopAsync(CancellationToken ct)
    {
        try
        {
            await BroadcastPresenceBeaconAsync(probeSubnets: false, ct: ct);
            await Task.Delay(750, ct);
            await ProbeLocalSubnetsForPeersAsync(ct);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            int tick = 0;
            while (await timer.WaitForNextTickAsync(ct))
            {
                tick++;
                bool shouldProbeSubnet = (tick % 4 == 0);
                await BroadcastPresenceBeaconAsync(probeSubnets: shouldProbeSubnet, ct: ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public async Task BroadcastPresenceBeaconAsync(
        IPEndPoint? explicitTarget = null,
        bool probeSubnets = false,
        CancellationToken ct = default)
    {
        var beacon = new DiscoveryBeaconPayload(
            Schema: ProtocolConstants.DiscoverySchema,
            DeviceId: _identity.DeviceId,
            DeviceName: _identity.DeviceName,
            Platform: DevicePlatform.Windows,
            Manufacturer: "Microsoft Windows",
            Model: Environment.OSVersion.VersionString,
            OsVersion: Environment.OSVersion.Version.ToString(),
            ApiLevel: Environment.OSVersion.Version.Build,
            ControlPort: _controlPort,
            TransferPort: _transferPort,
            CertFingerprint: _identity.CertificateFingerprint,
            Timestamp: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        byte[] datagram = NexLinkJson.SerializeToUtf8Bytes(beacon);

        // Send directly from _listenerClient (bound to :45990) so Windows Stateful Firewall punches return UDP hole!
        UdpClient? boundSender = _listenerClient;
        using var fallbackSender = boundSender is null ? new UdpClient { EnableBroadcast = true } : null;
        var activeSender = boundSender ?? fallbackSender!;

        if (explicitTarget is not null)
        {
            try { await activeSender.SendAsync(datagram, explicitTarget, ct); } catch { }
            return;
        }

        var targets = new HashSet<IPEndPoint>
        {
            new(IPAddress.Parse(ProtocolConstants.MulticastAddress), _udpPort),
            new(IPAddress.Broadcast, _udpPort)
        };

        foreach (var broadcastIp in GetLocalDirectedBroadcastAddresses())
        {
            targets.Add(new IPEndPoint(broadcastIp, _udpPort));
        }

        foreach (var target in targets)
        {
            try
            {
                await activeSender.SendAsync(datagram, target, ct);
            }
            catch
            {
                // Ignore unreachable virtual adapter broadcast failures
            }
        }

        if (probeSubnets)
        {
            _ = ProbeLocalSubnetsForPeersAsync(ct);
        }
    }

    /// <summary>
    /// Active outbound /24 TCP+TLS discovery sweep on port 45991.
    /// Completely bypasses Windows Public Firewall inbound UDP/TCP blocks with zero admin privileges.
    /// </summary>
    public async Task ProbeLocalSubnetsForPeersAsync(CancellationToken ct = default)
    {
        if (_controlPort != ProtocolConstants.ControlTlsPort) return;
        if (ShouldSkipSubnetProbe?.Invoke() == true) return;
        if (!await _probeLock.WaitAsync(0, ct)) return;

        try
        {
            var candidateIps = GetLocalSubnetHostAddresses().ToList();
            if (candidateIps.Count == 0) return;

            using var gate = new SemaphoreSlim(48);
            var tasks = candidateIps.Select(async ip =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    await ProbeSingleHostAsync(ip, _controlPort, ct);
                }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks);
        }
        catch
        {
        }
        finally
        {
            _probeLock.Release();
        }
    }

    private async Task ProbeSingleHostAsync(string ip, int port, CancellationToken outerCt)
    {
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        connectCts.CancelAfter(280);

        using var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(ip, port, connectCts.Token);
        }
        catch
        {
            return;
        }

        // Port 45991 is open! Perform quick Mutual TLS probe to identify the Android peer.
        using var tlsCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        tlsCts.CancelAfter(1800);

        X509Certificate2? peerCert = null;
        string? peerFp = null;

        try
        {
            await using var ssl = new SslStream(
                tcp.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    peerCert = new X509Certificate2(cert);
                    peerFp = CryptographicIdentityService.ComputeCertificateFingerprint(peerCert);
                    return true;
                },
                userCertificateSelectionCallback: (_, _, _, _, _) => _identity.Certificate);

            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "nexlink.local",
                ClientCertificates = new X509CertificateCollection { _identity.Certificate },
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, tlsCts.Token);

            if (peerCert is null || string.IsNullOrWhiteSpace(peerFp) ||
                string.Equals(peerFp, _identity.CertificateFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Send device.probe envelope (supported by updated Android PhoneBridge APK)
            var probeEnv = ProtocolEnvelope.Create(MessageTypes.DeviceProbe, _identity.DeviceId, new { });
            await LengthPrefixedFrameCodec.WriteEnvelopeAsync(ssl, probeEnv, tlsCts.Token);

            DiscoveryBeaconPayload? probeBeacon = null;
            try
            {
                var reply = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(ssl, tlsCts.Token);
                if (reply?.Type == MessageTypes.DeviceProbeAck)
                {
                    probeBeacon = reply.ReadPayload<DiscoveryBeaconPayload>();
                }
            }
            catch
            {
                // Older APK closes socket on unknown probe frame; fall back to certificate Subject!
            }

            if (probeBeacon is not null && probeBeacon.DeviceId != _identity.DeviceId)
            {
                RegisterDiscovered(new DiscoveredDevice
                {
                    DeviceId = probeBeacon.DeviceId,
                    DeviceName = probeBeacon.DeviceName,
                    Platform = probeBeacon.Platform,
                    Manufacturer = probeBeacon.Manufacturer,
                    Model = probeBeacon.Model,
                    OsVersion = probeBeacon.OsVersion,
                    ApiLevel = probeBeacon.ApiLevel,
                    IpAddress = ip,
                    ControlPort = port,
                    TransferPort = probeBeacon.TransferPort > 0 ? probeBeacon.TransferPort : ProtocolConstants.TransferTlsPort,
                    CertificateFingerprint = peerFp,
                    DiscoveredVia = TransportKind.LanTls,
                    LastSeenUtc = DateTimeOffset.UtcNow
                });
            }
            else if (peerCert.Subject.Contains("NEXLINK", StringComparison.OrdinalIgnoreCase))
            {
                string cn = ExtractCommonName(peerCert.Subject) ?? $"android-{ip}";
                RegisterDiscovered(new DiscoveredDevice
                {
                    DeviceId = cn,
                    DeviceName = $"Android Phone ({ip})",
                    Platform = DevicePlatform.Android,
                    Manufacturer = "Android",
                    Model = ip,
                    OsVersion = "Android",
                    ApiLevel = 34,
                    IpAddress = ip,
                    ControlPort = port,
                    TransferPort = ProtocolConstants.TransferTlsPort,
                    CertificateFingerprint = peerFp,
                    DiscoveredVia = TransportKind.LanTls,
                    LastSeenUtc = DateTimeOffset.UtcNow
                });
            }
        }
        catch
        {
        }
    }

    private void RegisterDiscovered(DiscoveredDevice device)
    {
        bool changed = !_discovered.TryGetValue(device.DeviceId, out var prev) ||
                       !string.Equals(prev.IpAddress, device.IpAddress, StringComparison.OrdinalIgnoreCase) ||
                       prev.ControlPort != device.ControlPort;
        _discovered[device.DeviceId] = device;
        if (changed)
        {
            DeviceDiscovered?.Invoke(this, device);
        }
    }

    private static string? ExtractCommonName(string subject)
    {
        foreach (string part in subject.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                return part[3..].Trim();
        }
        return null;
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        if (_listenerClient is null) return;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult received = await _listenerClient.ReceiveAsync(ct);
                if (received.Buffer.Length > 4096) continue;

                var beacon = NexLinkJson.Deserialize<DiscoveryBeaconPayload>(received.Buffer);
                if (beacon is null ||
                    beacon.Schema != ProtocolConstants.DiscoverySchema ||
                    beacon.DeviceId == _identity.DeviceId)
                {
                    continue;
                }

                long skewMs = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - beacon.Timestamp);
                if (skewMs > 300_000) continue;

                var device = new DiscoveredDevice
                {
                    DeviceId = beacon.DeviceId,
                    DeviceName = beacon.DeviceName,
                    Platform = beacon.Platform,
                    Manufacturer = beacon.Manufacturer,
                    Model = beacon.Model,
                    OsVersion = beacon.OsVersion,
                    ApiLevel = beacon.ApiLevel,
                    IpAddress = received.RemoteEndPoint.Address.ToString(),
                    ControlPort = beacon.ControlPort,
                    TransferPort = beacon.TransferPort,
                    CertificateFingerprint = beacon.CertFingerprint,
                    DiscoveredVia = TransportKind.LanTls,
                    LastSeenUtc = DateTimeOffset.UtcNow
                };

                RegisterDiscovered(device);

                if (beacon.ReverseConnectRequested &&
                    (string.IsNullOrWhiteSpace(beacon.TargetDeviceId) ||
                     string.Equals(beacon.TargetDeviceId, _identity.DeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    ReverseConnectRequested?.Invoke(this, device);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    public static IReadOnlyList<string> GetLocalIPv4Endpoints(int port)
    {
        var endpoints = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(unicast.Address))
                {
                    endpoints.Add($"{unicast.Address}:{port}");
                }
            }
        }

        if (endpoints.Count == 0)
            endpoints.Add($"127.0.0.1:{port}");

        return endpoints;
    }

    private static IEnumerable<string> GetLocalSubnetHostAddresses()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            // Prioritize Wi-Fi & Ethernet interfaces
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                    IPAddress.IsLoopback(unicast.Address))
                    continue;

                byte[] ip = unicast.Address.GetAddressBytes();
                if (ip[0] == 169 && ip[1] == 254) continue; // skip APIPA

                string selfIp = unicast.Address.ToString();
                string prefix = $"{ip[0]}.{ip[1]}.{ip[2]}.";
                for (int host = 1; host <= 254; host++)
                {
                    string candidate = prefix + host;
                    if (candidate != selfIp && seen.Add(candidate))
                    {
                        yield return candidate;
                    }
                }
            }
        }
    }

    private static IEnumerable<IPAddress> GetLocalDirectedBroadcastAddresses()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                    continue;

                byte[] ipBytes = unicast.Address.GetAddressBytes();
                byte[] maskBytes = unicast.IPv4Mask.GetAddressBytes();
                byte[] bcast = new byte[4];
                for (int i = 0; i < 4; i++)
                    bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);

                yield return new IPAddress(bcast);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            _listenerClient?.Close();
            _listenerClient?.Dispose();
            if (_listenTask is not null)
                await _listenTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_beaconHeartbeatTask is not null)
                await _beaconHeartbeatTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
            _cts = null;
        }
        _probeLock.Dispose();
    }
}
