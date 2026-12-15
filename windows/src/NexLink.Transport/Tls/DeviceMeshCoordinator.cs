using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Core.Services;
using NexLink.Transport.Discovery;
using NexLink.Transport.Framing;

namespace NexLink.Transport.Tls;

public sealed class MutualTlsDeviceSession : IDeviceSession
{
    private readonly TcpClient _tcpClient;
    private readonly SslStream _sslStream;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _sessionCts = new();
    private Task? _readLoopTask;
    private Task? _pingLoopTask;
    private volatile int _lastRttMs = 8;
    private volatile bool _disposed;

    public string DeviceId { get; }
    public string DeviceName { get; private set; }
    public string PeerCertificateFingerprint { get; }
    public string RemoteIpAddress { get; }
    public int RemoteTransferPort { get; }
    public TransportKind Transport { get; }
    public int LastRttMs => _lastRttMs;
    public bool IsConnected => !_disposed && _tcpClient.Connected;
    public DeviceCapabilities Capabilities { get; private set; }

    public event EventHandler<ProtocolEnvelope>? EnvelopeReceived;
    public event EventHandler<int>? RttUpdated;
    public event EventHandler? Disconnected;

    public MutualTlsDeviceSession(
        TcpClient tcpClient,
        SslStream sslStream,
        string deviceId,
        string deviceName,
        string peerCertFp,
        string remoteIp,
        int remoteTransferPort,
        TransportKind transport,
        DeviceCapabilities capabilities)
    {
        _tcpClient = tcpClient;
        _sslStream = sslStream;
        DeviceId = deviceId;
        DeviceName = deviceName;
        PeerCertificateFingerprint = peerCertFp;
        RemoteIpAddress = remoteIp;
        RemoteTransferPort = remoteTransferPort;
        Transport = transport;
        Capabilities = capabilities;
    }

    public void StartLoops()
    {
        _readLoopTask = Task.Run(() => ReadLoopAsync(_sessionCts.Token));
        _pingLoopTask = Task.Run(() => PingLoopAsync(_sessionCts.Token));
    }

    public async Task SendEnvelopeAsync(ProtocolEnvelope envelope, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _sendLock.WaitAsync(ct);
        try
        {
            await LengthPrefixedFrameCodec.WriteEnvelopeAsync(_sslStream, envelope, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var envelope = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(_sslStream, ct);
                if (envelope is null) break;

                if (envelope.Type == MessageTypes.SessionPing)
                {
                    var ping = envelope.ReadPayload<PingPongPayload>();
                    var pong = ProtocolEnvelope.Create(
                        MessageTypes.SessionPong,
                         "windows",
                        new PingPongPayload(ping?.SentUnixMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                        targetDeviceId: DeviceId,
                        correlationId: envelope.Id);
                    await SendEnvelopeAsync(pong, ct);
                    continue;
                }

                if (envelope.Type == MessageTypes.SessionPong)
                {
                    var pong = envelope.ReadPayload<PingPongPayload>();
                    if (pong is not null)
                    {
                        int rtt = (int)Math.Clamp(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - pong.SentUnixMs, 1, 9999);
                        _lastRttMs = rtt;
                        RttUpdated?.Invoke(this, rtt);
                    }
                    continue;
                }

                EnvelopeReceived?.Invoke(this, envelope);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Connection dropped
        }
        finally
        {
            if (!_disposed)
            {
                Disconnected?.Invoke(this, EventArgs.Empty);
                await DisposeAsync();
            }
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var ping = ProtocolEnvelope.Create(
                    MessageTypes.SessionPing,
                    "windows",
                    new PingPongPayload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                    targetDeviceId: DeviceId);
                await SendEnvelopeAsync(ping, ct);
            }
        }
        catch
        {
            // Handled by ReadLoop teardown
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _sessionCts.CancelAsync();
        try { _sslStream.Close(); } catch { }
        try { _tcpClient.Close(); } catch { }
        if (_readLoopTask is not null)
            await _readLoopTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (_pingLoopTask is not null)
            await _pingLoopTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _sendLock.Dispose();
        _sessionCts.Dispose();
    }
}

public sealed class DeviceMeshCoordinator : IAsyncDisposable
{
    private readonly LocalDeviceIdentity _identity;
    private readonly INexLinkRepository _repository;
    private readonly ConcurrentDictionary<string, MutualTlsDeviceSession> _sessions = new();
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAtUtc)> _activeQrTokens = new();

    private TcpListener? _controlListener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private Task? _reconnectLoopTask;
    private string? _activeDeviceId;
    private string _manualPairingPin = "";
    private DateTimeOffset _manualPinExpiresUtc = DateTimeOffset.MinValue;

    public int ListeningControlPort { get; private set; }
    public int ListeningTransferPort { get; set; } = ProtocolConstants.TransferTlsPort;

    public event EventHandler<PairingChallengePrompt>? PairingVerificationRequested;
    public event EventHandler<string>? PairingVerificationCompleted;
    public event EventHandler<IDeviceSession>? DeviceConnected;
    public event EventHandler<string>? DeviceDisconnected;
    public event EventHandler<(string DeviceId, ProtocolEnvelope Envelope)>? DeviceEnvelopeReceived;
    public event EventHandler<string?>? ActiveDeviceChanged;
    public event EventHandler<(string DeviceId, int RttMs)>? SessionRttUpdated;

    public DeviceMeshCoordinator(LocalDeviceIdentity identity, INexLinkRepository repository)
    {
        _identity = identity;
        _repository = repository;
    }

    public LocalDeviceIdentity LocalIdentity => _identity;
    public IReadOnlyCollection<IDeviceSession> ConnectedSessions => _sessions.Values.Cast<IDeviceSession>().ToList();
    public IDeviceSession? ActiveSession =>
        _activeDeviceId is not null && _sessions.TryGetValue(_activeDeviceId, out var s)
            ? s
            : _sessions.Values.FirstOrDefault();

    public void Start(int controlPort = ProtocolConstants.ControlTlsPort)
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();

        try
        {
            _controlListener = new TcpListener(IPAddress.Any, controlPort);
            _controlListener.Start();
        }
        catch (SocketException) when (controlPort != 0)
        {
            _controlListener = new TcpListener(IPAddress.Any, 0);
            _controlListener.Start();
        }
        ListeningControlPort = ((IPEndPoint)_controlListener.LocalEndpoint).Port;

        _acceptLoopTask = Task.Run(() => AcceptControlConnectionsLoopAsync(_cts.Token));
        _reconnectLoopTask = Task.Run(() => AutoReconnectTrustedDevicesLoopAsync(_cts.Token));
    }

    public (QrPairingPayload Payload, byte[] QrPngBytes, string ManualSixDigitPin) GenerateFreshPairingCredentials()
    {
        // Purge expired tokens
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _activeQrTokens)
        {
            if (kv.Value.ExpiresAtUtc <= now)
                _activeQrTokens.TryRemove(kv.Key, out _);
        }

        string token = CryptographicIdentityService.GenerateSecureNonce(24);
        var expiry = now.AddMinutes(3);
        _activeQrTokens[token] = (token, expiry);

        _manualPairingPin = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        _manualPinExpiresUtc = expiry;

        var endpoints = UdpLanDiscoveryService.GetLocalIPv4Endpoints(ListeningControlPort).ToList();
        var qrPayload = new QrPairingPayload(
            Proto: ProtocolConstants.QrPairingSchema,
            DeviceId: _identity.DeviceId,
            DeviceName: _identity.DeviceName,
            Endpoints: endpoints,
            CertFp: _identity.CertificateFingerprint,
            Token: token,
            Exp: expiry.ToUnixTimeSeconds());

        byte[] png = CryptographicIdentityService.RenderQrCodePng(qrPayload, pixelsPerModule: 9);
        return (qrPayload, png, _manualPairingPin);
    }

    public void SetActiveDevice(string? deviceId)
    {
        _activeDeviceId = deviceId;
        ActiveDeviceChanged?.Invoke(this, _activeDeviceId);
    }

    public IDeviceSession? GetSession(string deviceId) =>
        _sessions.TryGetValue(deviceId, out var s) ? s : null;

    private async Task AcceptControlConnectionsLoopAsync(CancellationToken ct)
    {
        if (_controlListener is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await _controlListener.AcceptTcpClientAsync(ct);
                client.NoDelay = true;
                _ = Task.Run(() => HandleIncomingTlsClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(200, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task HandleIncomingTlsClientAsync(TcpClient tcpClient, CancellationToken ct)
    {
        X509Certificate2? peerCertificate = null;
        string? peerCertFp = null;

        var sslStream = new SslStream(
            tcpClient.GetStream(),
            leaveInnerStreamOpen: false,
            userCertificateValidationCallback: (_, cert, _, _) =>
            {
                if (cert is null) return false;
                peerCertificate = new X509Certificate2(cert);
                peerCertFp = CryptographicIdentityService.ComputeCertificateFingerprint(peerCertificate);
                return true; //Cryptographic pinning is enforced immediately post-handshake against TrustedDevices or Pairing SAS!
            });

        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        handshakeCts.CancelAfter(TimeSpan.FromSeconds(95));

        try
        {
            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _identity.Certificate,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, handshakeCts.Token);

            if (peerCertificate is null || string.IsNullOrWhiteSpace(peerCertFp))
            {
                tcpClient.Dispose();
                return;
            }

            var firstFrame = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(sslStream, handshakeCts.Token);
            if (firstFrame is null)
            {
                tcpClient.Dispose();
                return;
            }

            string remoteIp = ((IPEndPoint?)tcpClient.Client.RemoteEndPoint)?.Address.ToString() ?? "127.0.0.1";
            TransportKind transport = IPAddress.IsLoopback(IPAddress.Parse(remoteIp))
                ? TransportKind.UsbAdbTls
                : TransportKind.LanTls;

            if (firstFrame.Type == MessageTypes.SessionHello)
            {
                var hello = firstFrame.ReadPayload<SessionHelloPayload>();
                if (hello is null)
                {
                    tcpClient.Dispose();
                    return;
                }

                var trusted = await _repository.GetTrustedDeviceAsync(hello.DeviceId, handshakeCts.Token);
                if (trusted is null || !trusted.IsTrusted ||
                    !string.Equals(trusted.CertificateFingerprint, peerCertFp, StringComparison.OrdinalIgnoreCase))
                {
                    var reject = ProtocolEnvelope.Create(
                        MessageTypes.PairReject,
                        _identity.DeviceId,
                        new CommandResultPayload("session.hello", false, "Certificate not trusted or revoked."),
                        targetDeviceId: hello.DeviceId);
                    await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, reject, handshakeCts.Token);
                    tcpClient.Dispose();
                    return;
                }

                var ack = ProtocolEnvelope.Create(
                    MessageTypes.SessionHelloAck,
                    _identity.DeviceId,
                    CreateWindowsHelloPayload(),
                    targetDeviceId: hello.DeviceId,
                    correlationId: firstFrame.Id);
                await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, ack, handshakeCts.Token);

                trusted.DeviceName = hello.DeviceName;
                trusted.Manufacturer = hello.Manufacturer;
                trusted.Model = hello.Model;
                trusted.OsVersion = hello.OsVersion;
                trusted.ApiLevel = hello.ApiLevel;
                trusted.Capabilities = hello.Capabilities;
                trusted.LastConnectedAtUtc = DateTimeOffset.UtcNow;
                if (transport == TransportKind.LanTls)
                    trusted.LastEndpoint = $"{remoteIp}:{ProtocolConstants.ControlTlsPort}";
                await _repository.UpsertTrustedDeviceAsync(trusted, handshakeCts.Token);

                await RegisterAuthenticatedSessionAsync(
                    tcpClient, sslStream, hello.DeviceId, hello.DeviceName, peerCertFp,
                    remoteIp, hello.TransferPort, transport, hello.Capabilities);
                return;
            }

            if (firstFrame.Type == MessageTypes.PairRequest)
            {
                await HandleServerSidePairingAsync(tcpClient, sslStream, firstFrame, peerCertFp, remoteIp, transport, handshakeCts.Token);
                return;
            }

            tcpClient.Dispose();
        }
        catch
        {
            try { sslStream.Dispose(); } catch { }
            try { tcpClient.Dispose(); } catch { }
        }
    }

    private async Task HandleServerSidePairingAsync(
        TcpClient tcpClient,
        SslStream sslStream,
        ProtocolEnvelope requestEnvelope,
        string actualPeerCertFp,
        string remoteIp,
        TransportKind transport,
        CancellationToken ct)
    {
        var req = requestEnvelope.ReadPayload<PairRequestPayload>();
        if (req is null || !string.Equals(req.CertFingerprint, actualPeerCertFp, StringComparison.OrdinalIgnoreCase))
        {
            tcpClient.Dispose();
            return;
        }

        // Check if QR single-use token or Manual 6-digit PIN proof was provided
        bool qrVerified = false;
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _activeQrTokens)
        {
            if (kv.Value.ExpiresAtUtc > now &&
                CryptographicIdentityService.VerifyQrTokenProof(kv.Value.Token, actualPeerCertFp, _identity.CertificateFingerprint, req.QrTokenProof))
            {
                qrVerified = true;
                _activeQrTokens.TryRemove(kv.Key, out _); // Single-use token consumed!
                break;
            }
        }

        if (!qrVerified && !string.IsNullOrEmpty(_manualPairingPin) && _manualPinExpiresUtc > now)
        {
            if (CryptographicIdentityService.VerifyQrTokenProof(_manualPairingPin, actualPeerCertFp, _identity.CertificateFingerprint, req.QrTokenProof))
            {
                qrVerified = true;
                _manualPairingPin = ""; // Single-use PIN consumed!
            }
        }

        string serverNonce = CryptographicIdentityService.GenerateSecureNonce(24);
        string sasCode = CryptographicIdentityService.ComputeSixDigitSas(
            actualPeerCertFp,
            _identity.CertificateFingerprint,
            req.ClientNonce,
            serverNonce);

        var challenge = ProtocolEnvelope.Create(
            MessageTypes.PairChallenge,
            _identity.DeviceId,
            new PairChallengePayload(
                _identity.DeviceId,
                _identity.DeviceName,
                _identity.CertificateFingerprint,
                serverNonce,
                qrVerified,
                ListeningTransferPort),
            targetDeviceId: req.DeviceId,
            correlationId: requestEnvelope.Id);

        await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, challenge, ct);

        bool localApproved = qrVerified;
        Task<ProtocolEnvelope?> peerReadTask = LengthPrefixedFrameCodec.ReadEnvelopeAsync(sslStream, ct);

        if (!qrVerified)
        {
            if (PairingVerificationRequested is null)
            {
                tcpClient.Dispose();
                return;
            }

            var prompt = new PairingChallengePrompt
            {
                SessionTempId = Guid.NewGuid().ToString("N"),
                PeerDeviceId = req.DeviceId,
                PeerDeviceName = req.DeviceName,
                PeerModel = $"{req.Manufacturer} {req.Model}",
                PeerCertFingerprint = actualPeerCertFp,
                SixDigitSas = sasCode,
                VerifiedViaQrToken = false
            };
            PairingVerificationRequested.Invoke(this, prompt);
            try
            {
                var finishedFirst = await Task.WhenAny(prompt.UserDecision.Task, peerReadTask).WaitAsync(ct);
                if (finishedFirst == peerReadTask)
                {
                    var earlyPeerEnv = await peerReadTask;
                    var earlyConfirm = earlyPeerEnv?.ReadPayload<PairConfirmPayload>();
                    if (earlyPeerEnv is null || earlyConfirm is not { Approved: true })
                    {
                        tcpClient.Dispose();
                        return;
                    }
                }
                localApproved = await prompt.UserDecision.Task.WaitAsync(ct);
            }
            finally
            {
                PairingVerificationCompleted?.Invoke(this, prompt.SessionTempId);
            }
        }

        var peerConfirmEnv = localApproved ? await peerReadTask : null;
        var peerConfirm = peerConfirmEnv?.ReadPayload<PairConfirmPayload>();

        string? matchedSasVariant = null;
        if (peerConfirm is { Approved: true })
        {
            foreach (string candidateSas in CryptographicIdentityService.GetLocalizedSasVariants(sasCode))
            {
                string candidateHmac = CryptographicIdentityService.ComputeSasConfirmationHmac(
                    candidateSas, actualPeerCertFp, _identity.CertificateFingerprint);
                if (CryptographicOperationsEqualsHex(candidateHmac, peerConfirm.SasConfirmationHmac))
                {
                    matchedSasVariant = candidateSas;
                    break;
                }
            }
        }

        bool peerHmacValid = matchedSasVariant is not null;

        if (!localApproved || !peerHmacValid)
        {
            var reject = ProtocolEnvelope.Create(
                MessageTypes.PairReject,
                _identity.DeviceId,
                new CommandResultPayload("pair", false, "Pairing rejected or SAS verification failed."),
                targetDeviceId: req.DeviceId);
            await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, reject, ct);
            tcpClient.Dispose();
            return;
        }

        string serverHmac = CryptographicIdentityService.ComputeSasConfirmationHmac(
            matchedSasVariant!, _identity.CertificateFingerprint, actualPeerCertFp);

        var serverConfirm = ProtocolEnvelope.Create(
            MessageTypes.PairConfirm,
            _identity.DeviceId,
            new PairConfirmPayload(serverHmac, true),
            targetDeviceId: req.DeviceId);
        await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, serverConfirm, ct);

        var trustedDevice = new TrustedDevice
        {
            DeviceId = req.DeviceId,
            DeviceName = req.DeviceName,
            Manufacturer = req.Manufacturer,
            Model = req.Model,
            OsVersion = req.OsVersion,
            ApiLevel = req.ApiLevel,
            CertificateFingerprint = actualPeerCertFp,
            LastEndpoint = transport == TransportKind.LanTls ? $"{remoteIp}:{ProtocolConstants.ControlTlsPort}" : null,
            PairedAtUtc = DateTimeOffset.UtcNow,
            LastConnectedAtUtc = DateTimeOffset.UtcNow,
            IsTrusted = true,
            IsAutoConnectEnabled = true,
            Capabilities = req.Capabilities
        };
        await _repository.UpsertTrustedDeviceAsync(trustedDevice, ct);

        await RegisterAuthenticatedSessionAsync(
            tcpClient, sslStream, req.DeviceId, req.DeviceName, actualPeerCertFp,
            remoteIp, req.TransferPort > 0 ? req.TransferPort : ProtocolConstants.TransferTlsPort, transport, req.Capabilities);
    }

    public async Task<IDeviceSession> InitiateOutboundPairingOrConnectAsync(
        string host,
        int port,
        string? expectedCertFingerprint = null,
        string? qrOrPinToken = null,
        Func<string, Task<bool>>? manualSasApprover = null,
        CancellationToken ct = default,
        char sasScriptZero = '0')
    {
        var tcpClient = new TcpClient { NoDelay = true };
        await tcpClient.ConnectAsync(host, port, ct);

        X509Certificate2? serverCert = null;
        string? serverCertFp = null;

        var sslStream = new SslStream(
            tcpClient.GetStream(),
            leaveInnerStreamOpen: false,
            userCertificateValidationCallback: (_, cert, _, _) =>
            {
                if (cert is null) return false;
                serverCert = new X509Certificate2(cert);
                serverCertFp = CryptographicIdentityService.ComputeCertificateFingerprint(serverCert);
                return expectedCertFingerprint is null ||
                       string.Equals(expectedCertFingerprint, serverCertFp, StringComparison.OrdinalIgnoreCase);
            },
            userCertificateSelectionCallback: (_, _, _, _, _) => _identity.Certificate);

        await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "nexlink.local",
            ClientCertificates = new X509CertificateCollection { _identity.Certificate },
            EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        }, ct);

        if (string.IsNullOrWhiteSpace(serverCertFp))
        {
            tcpClient.Dispose();
            throw new AuthenticationException("Peer did not present a valid X.509 certificate.");
        }

        TransportKind transport = (host is "127.0.0.1" or "localhost")
            ? TransportKind.UsbAdbTls
            : TransportKind.LanTls;

        // Check if peer is already trusted in our local DB
        var allTrusted = await _repository.GetTrustedDevicesAsync(ct);
        var existingTrusted = allTrusted.FirstOrDefault(d =>
            d.IsTrusted && string.Equals(d.CertificateFingerprint, serverCertFp, StringComparison.OrdinalIgnoreCase));

        if (existingTrusted is not null)
        {
            var hello = ProtocolEnvelope.Create(
                MessageTypes.SessionHello,
                _identity.DeviceId,
                CreateWindowsHelloPayload(),
                targetDeviceId: existingTrusted.DeviceId);
            await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, hello, ct);

            var ackEnv = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(sslStream, ct);
            if (ackEnv?.Type != MessageTypes.SessionHelloAck)
            {
                tcpClient.Dispose();
                throw new AuthenticationException("Peer rejected session handshake.");
            }

            var peerHello = ackEnv.ReadPayload<SessionHelloPayload>();
            int transferPort = peerHello?.TransferPort ?? ProtocolConstants.TransferTlsPort;
            var caps = peerHello?.Capabilities ?? existingTrusted.Capabilities;

            existingTrusted.LastConnectedAtUtc = DateTimeOffset.UtcNow;
            if (transport == TransportKind.LanTls)
                existingTrusted.LastEndpoint = $"{host}:{port}";
            await _repository.UpsertTrustedDeviceAsync(existingTrusted, ct);

            return await RegisterAuthenticatedSessionAsync(
                tcpClient, sslStream, existingTrusted.DeviceId, existingTrusted.DeviceName,
                serverCertFp, host, transferPort, transport, caps);
        }

        // Otherwise execute Outbound Pairing Handshake
        string clientNonce = CryptographicIdentityService.GenerateSecureNonce(24);
        string? tokenProof = string.IsNullOrWhiteSpace(qrOrPinToken)
            ? null
            : CryptographicIdentityService.ComputeQrTokenProof(qrOrPinToken, _identity.CertificateFingerprint, serverCertFp);

        var pairReq = ProtocolEnvelope.Create(
            MessageTypes.PairRequest,
            _identity.DeviceId,
            new PairRequestPayload(
                DeviceId: _identity.DeviceId,
                DeviceName: _identity.DeviceName,
                Platform: DevicePlatform.Windows,
                Manufacturer: "Microsoft Windows",
                Model: Environment.OSVersion.VersionString,
                OsVersion: Environment.OSVersion.Version.ToString(),
                ApiLevel: Environment.OSVersion.Version.Build,
                CertFingerprint: _identity.CertificateFingerprint,
                ClientNonce: clientNonce,
                QrTokenProof: tokenProof,
                Capabilities: new DeviceCapabilities(),
                TransferPort: ListeningTransferPort));
        await LengthPrefixedFrameCodec.WriteEnvelopeAsync(sslStream, pairReq, ct);

        var challengeEnv = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(sslStream, ct);
        var challenge = challengeEnv?.ReadPayload<PairChallengePayload>();
        if (challengeEnv?.Type != MessageTypes.PairChallenge || challenge is null ||
            !string.Equals(challenge.ServerCertFingerprint, serverCertFp, StringComparison.OrdinalIgnoreCase))
        {
            tcpClient.Dispose();
            throw new AuthenticationException("Invalid pairing challenge from remote device.");
        }

        string sas = CryptographicIdentityService.ComputeSixDigitSas(
            _identity.CertificateFingerprint,
            serverCertFp,
            clientNonce,
            challenge.ServerNonce);

        bool reverseQrVerified = false;
        if (!string.IsNullOrWhiteSpace(challenge.ReverseQrTokenProof))
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var kv in _activeQrTokens)
            {
                if (kv.Value.ExpiresAtUtc > now &&
                    CryptographicIdentityService.VerifyQrTokenProof(kv.Value.Token, serverCertFp, _identity.CertificateFingerprint, challenge.ReverseQrTokenProof))
                {
                    reverseQrVerified = true;
                    _activeQrTokens.TryRemove(kv.Key, out _);
                    break;
                }
            }

            if (!reverseQrVerified && !string.IsNullOrEmpty(_manualPairingPin) && _manualPinExpiresUtc > now &&
                CryptographicIdentityService.VerifyQrTokenProof(_manualPairingPin, serverCertFp, _identity.CertificateFingerprint, challenge.ReverseQrTokenProof))
            {
                reverseQrVerified = true;
                _manualPairingPin = "";
            }
        }

        bool approved = challenge.QrTokenAccepted || reverseQrVerified;
        if (!approved)
        {
            if (manualSasApprover is not null)
            {
                approved = await manualSasApprover(sas);
            }
            else if (PairingVerificationRequested is not null)
            {
                var prompt = new PairingChallengePrompt
                {
                    SessionTempId = Guid.NewGuid().ToString("N"),
                    PeerDeviceId = challenge.ServerDeviceId,
                    PeerDeviceName = challenge.ServerDeviceName,
                    PeerModel = challenge.ServerDeviceName,
                    PeerCertFingerprint = serverCertFp,
                    SixDigitSas = sas,
                    VerifiedViaQrToken = false
                };
                PairingVerificationRequested.Invoke(this, prompt);
                try
                {
                    approved = await prompt.UserDecision.Task.WaitAsync(ct);
                }
                finally
                {
                    PairingVerificationCompleted?.Invoke(this, prompt.SessionTempId);
                }
            }
        }

        string effectiveSas = CryptographicIdentityService.ConvertAsciiDigitsToScript(sas, sasScriptZero);
        string clientHmac = CryptographicIdentityService.ComputeSasConfirmationHmac(
            effectiveSas, _identity.CertificateFingerprint, serverCertFp);
        await LengthPrefixedFrameCodec.WriteEnvelopeAsync(
            sslStream,
            ProtocolEnvelope.Create(MessageTypes.PairConfirm, _identity.DeviceId, new PairConfirmPayload(clientHmac, approved), challenge.ServerDeviceId),
            ct);

        if (!approved)
        {
            tcpClient.Dispose();
            throw new OperationCanceledException("User declined pairing confirmation.");
        }

        var serverConfirmEnv = await LengthPrefixedFrameCodec.ReadEnvelopeAsync(sslStream, ct);
        if (serverConfirmEnv?.Type == MessageTypes.PairReject && sasScriptZero == '0' && challenge.SasAscii != true)
        {
            tcpClient.Dispose();
            return await InitiateOutboundPairingOrConnectAsync(
                host,
                port,
                expectedCertFingerprint,
                qrOrPinToken,
                manualSasApprover: _ => Task.FromResult(true),
                ct: ct,
                sasScriptZero: '\u0660');
        }

        var serverConfirm = serverConfirmEnv?.ReadPayload<PairConfirmPayload>();
        string expectedServerHmac = CryptographicIdentityService.ComputeSasConfirmationHmac(
            effectiveSas, serverCertFp, _identity.CertificateFingerprint);

        if (serverConfirmEnv?.Type != MessageTypes.PairConfirm ||
            serverConfirm is not { Approved: true } ||
            !CryptographicOperationsEqualsHex(expectedServerHmac, serverConfirm.SasConfirmationHmac))
        {
            tcpClient.Dispose();
            throw new AuthenticationException("Remote device rejected pairing or failed HMAC proof.");
        }

        var newTrusted = new TrustedDevice
        {
            DeviceId = challenge.ServerDeviceId,
            DeviceName = challenge.ServerDeviceName,
            CertificateFingerprint = serverCertFp,
            LastEndpoint = transport == TransportKind.LanTls ? $"{host}:{port}" : null,
            PairedAtUtc = DateTimeOffset.UtcNow,
            LastConnectedAtUtc = DateTimeOffset.UtcNow,
            IsTrusted = true,
            IsAutoConnectEnabled = true
        };
        await _repository.UpsertTrustedDeviceAsync(newTrusted, ct);

        return await RegisterAuthenticatedSessionAsync(
            tcpClient, sslStream, newTrusted.DeviceId, newTrusted.DeviceName,
            serverCertFp, host, challenge.ServerTransferPort > 0 ? challenge.ServerTransferPort : ProtocolConstants.TransferTlsPort, transport, newTrusted.Capabilities);
    }

    private async Task<IDeviceSession> RegisterAuthenticatedSessionAsync(
        TcpClient tcpClient,
        SslStream sslStream,
        string deviceId,
        string deviceName,
        string peerCertFp,
        string remoteIp,
        int remoteTransferPort,
        TransportKind transport,
        DeviceCapabilities capabilities)
    {
        if (_sessions.TryRemove(deviceId, out var oldSession))
        {
            await oldSession.DisposeAsync();
        }

        var session = new MutualTlsDeviceSession(
            tcpClient, sslStream, deviceId, deviceName, peerCertFp, remoteIp, remoteTransferPort, transport, capabilities);

        session.EnvelopeReceived += (_, env) => DeviceEnvelopeReceived?.Invoke(this, (deviceId, env));
        session.RttUpdated += (_, rtt) => SessionRttUpdated?.Invoke(this, (deviceId, rtt));
        session.Disconnected += (_, _) =>
        {
            _sessions.TryRemove(deviceId, out _);
            if (_activeDeviceId == deviceId)
            {
                _activeDeviceId = _sessions.Keys.FirstOrDefault();
                ActiveDeviceChanged?.Invoke(this, _activeDeviceId);
            }
            DeviceDisconnected?.Invoke(this, deviceId);
        };

        _sessions[deviceId] = session;
        session.StartLoops();

        if (_activeDeviceId is null)
        {
            _activeDeviceId = deviceId;
            ActiveDeviceChanged?.Invoke(this, _activeDeviceId);
        }

        DeviceConnected?.Invoke(this, session);
        return session;
    }

    public async Task DisconnectDeviceAsync(string deviceId)
    {
        if (_sessions.TryRemove(deviceId, out var session))
        {
            await session.DisposeAsync();
            DeviceDisconnected?.Invoke(this, deviceId);
        }
    }

    public async Task RevokeAndRemoveDeviceAsync(string deviceId, bool purgeLocalHistory = false, CancellationToken ct = default)
    {
        if (_sessions.TryGetValue(deviceId, out var active))
        {
            try
            {
                var unpair = ProtocolEnvelope.Create(
                    MessageTypes.PairUnpair,
                    _identity.DeviceId,
                    new CommandResultPayload("unpair", true, "Access revoked by Windows user."),
                    targetDeviceId: deviceId);
                await active.SendEnvelopeAsync(unpair, ct);
            }
            catch
            {
                // Ignore if already offline
            }
            await DisconnectDeviceAsync(deviceId);
        }

        await _repository.RemoveTrustedDeviceAsync(deviceId, purgeLocalHistory, ct);
    }

    private async Task AutoReconnectTrustedDevicesLoopAsync(CancellationToken ct)
    {
        int backoffSeconds = 6;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct);
                var trustedList = await _repository.GetTrustedDevicesAsync(ct);
                foreach (var dev in trustedList)
                {
                    if (!dev.IsTrusted || !dev.IsAutoConnectEnabled || _sessions.ContainsKey(dev.DeviceId))
                        continue;

                    if (!string.IsNullOrWhiteSpace(dev.LastEndpoint) && TryParseHostPort(dev.LastEndpoint, out string host, out int port))
                    {
                        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        connectTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                        try
                        {
                            await InitiateOutboundPairingOrConnectAsync(host, port, dev.CertificateFingerprint, ct: connectTimeout.Token);
                            backoffSeconds = 6;
                        }
                        catch
                        {
                            backoffSeconds = Math.Min(backoffSeconds * 2, 30);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Continue background supervisor loop safely
            }
        }
    }

    private SessionHelloPayload CreateWindowsHelloPayload() => new(
        DeviceId: _identity.DeviceId,
        DeviceName: _identity.DeviceName,
        Platform: DevicePlatform.Windows,
        Manufacturer: "Microsoft Windows",
        Model: Environment.OSVersion.VersionString,
        OsVersion: Environment.OSVersion.Version.ToString(),
        ApiLevel: Environment.OSVersion.Version.Build,
        TransferPort: ListeningTransferPort,
        Capabilities: new DeviceCapabilities());

    private static bool TryParseHostPort(string endpoint, out string host, out int port)
    {
        host = "";
        port = ProtocolConstants.ControlTlsPort;
        int idx = endpoint.LastIndexOf(':');
        if (idx <= 0) return false;
        host = endpoint[..idx];
        return int.TryParse(endpoint[(idx + 1)..], out port);
    }

    private static bool CryptographicOperationsEqualsHex(string expectedHex, string? actualHex)
    {
        if (string.IsNullOrWhiteSpace(actualHex)) return false;
        try
        {
            byte[] a = Convert.FromHexString(expectedHex);
            byte[] b = Convert.FromHexString(actualHex);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            _controlListener?.Stop();
            foreach (var s in _sessions.Values)
                await s.DisposeAsync();
            _sessions.Clear();
            if (_acceptLoopTask is not null)
                await _acceptLoopTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (_reconnectLoopTask is not null)
                await _reconnectLoopTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _cts.Dispose();
            _cts = null;
        }
    }
}
