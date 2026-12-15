using System.Net;
using System.Security.Authentication;
using System.Windows;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Core.Services;
using NexLink.Data;
using NexLink.Transport.Discovery;
using NexLink.Transport.Tls;
using NexLink.Transport.Transfers;
using NexLink.Windows.Themes;

namespace NexLink.Tests;

public sealed class FoundationTests : IAsyncLifetime
{
    private string _tempDir = "";
    private SqliteNexLinkRepository _serverRepo = null!;
    private SqliteNexLinkRepository _clientRepo = null!;

    public async Task InitializeAsync()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NexLinkTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _serverRepo = new SqliteNexLinkRepository(Path.Combine(_tempDir, "server.db"));
        _clientRepo = new SqliteNexLinkRepository(Path.Combine(_tempDir, "client.db"));
        await _serverRepo.InitializeAsync();
        await _clientRepo.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _serverRepo.DisposeAsync();
        await _clientRepo.DisposeAsync();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void CryptographicIdentity_PersistsWithDpapi_AndGeneratesConsistentSasAndQrProofs()
    {
        string idFolder = Path.Combine(_tempDir, "identity_pc");
        var firstLoad = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(idFolder, "TEST-PC", useDpapi: true);
        var secondLoad = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(idFolder, "TEST-PC", useDpapi: true);

        Assert.Equal(firstLoad.DeviceId, secondLoad.DeviceId);
        Assert.Equal(firstLoad.CertificateFingerprint, secondLoad.CertificateFingerprint);
        Assert.Equal(64, firstLoad.CertificateFingerprint.Length);

        string sas1 = CryptographicIdentityService.ComputeSixDigitSas("AABB", "CCDD", "nonce1", "nonce2");
        string sas2 = CryptographicIdentityService.ComputeSixDigitSas("ccdd", "aabb", "nonce1", "nonce2");
        Assert.Equal(6, sas1.Length);
        Assert.Equal(sas1, sas2);

        string token = CryptographicIdentityService.GenerateSecureNonce(24);
        string proof = CryptographicIdentityService.ComputeQrTokenProof(token, "CLIENTFP", "SERVERFP");
        Assert.True(CryptographicIdentityService.VerifyQrTokenProof(token, "clientfp", "serverfp", proof));
        Assert.False(CryptographicIdentityService.VerifyQrTokenProof(token, "TAMPERED", "serverfp", proof));
    }

    [Fact]
    public void SafeFileValidator_BlocksPathTraversalAndAlternateDataStreams()
    {
        Assert.Throws<SecurityException>(() => SafeFileValidator.SanitizeFileName(".."));
        Assert.Throws<SecurityException>(() => SafeFileValidator.SanitizeFileName("invoice.pdf:Zone.Identifier"));

        string traversalCleaned = SafeFileValidator.SanitizeFileName("../../etc/passwd");
        Assert.Equal("passwd", traversalCleaned);

        string reservedCleaned = SafeFileValidator.SanitizeFileName("CON.txt");
        Assert.Equal("_CON.txt", reservedCleaned);

        string safeDest = SafeFileValidator.ResolveSafeDestinationPath(Path.Combine(_tempDir, "inbox"), "../photo.jpg", out bool dup);
        Assert.False(dup);
        Assert.StartsWith(Path.GetFullPath(Path.Combine(_tempDir, "inbox")), safeDest, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SqliteRepository_StoresAndSearchesNotificationsSmsContactsAndSettings()
    {
        await _serverRepo.UpsertNotificationAsync(new PhoneNotification
        {
            NotificationKey = "pkg|101",
            DeviceId = "dev-1",
            PackageName = "com.whatsapp",
            AppName = "WhatsApp",
            Title = "Omar",
            Content = "Meeting moved to 4 PM",
            SupportsReply = true
        });

        await _serverRepo.UpsertContactsBatchAsync("dev-1",
        [
            new ContactItem
            {
                ContactId = "c-1",
                DeviceId = "dev-1",
                DisplayName = "Omar Khaled",
                PhoneNumbers = ["+201001234567"]
            }
        ]);

        await _serverRepo.UpsertSmsMessagesAsync("dev-1",
        [
            new SmsMessageItem
            {
                MessageId = "m-1",
                ThreadId = "t-1",
                DeviceId = "dev-1",
                Address = "+201001234567",
                Body = "Deployment succeeded on staging"
            }
        ]);

        var searchSvc = new UniversalSearchService(_serverRepo);
        var notifHits = await searchSvc.SearchAsync("Meeting");
        Assert.Contains(notifHits, r => r.Category == "Notifications" && r.Title == "Omar");

        var contactHits = await searchSvc.SearchAsync("Khaled");
        Assert.Contains(contactHits, r => r.Category == "Contacts");

        var smsHits = await searchSvc.SearchAsync("Deployment");
        Assert.Contains(smsHits, r => r.Category == "Messages");

        var themeEngine = new NexLinkThemeEngine(_serverRepo);
        var targetDict = new ResourceDictionary();
        await themeEngine.UpdateAndPersistThemeAsync(new ThemeCustomization
        {
            Theme = NexLinkThemeId.Amoled,
            CustomAccentHex = "#FF6B00",
            CornerRadiusBase = 14,
            Density = UiDensity.Compact
        }, targetDict);

        var reloadedEngine = new NexLinkThemeEngine(_serverRepo);
        await reloadedEngine.LoadAndApplySavedThemeAsync(targetDict);
        Assert.Equal(NexLinkThemeId.Amoled, reloadedEngine.Current.Theme);
        Assert.Equal("#FF6B00", reloadedEngine.Current.CustomAccentHex);
        Assert.Equal(new CornerRadius(14), targetDict["CardCornerRadius"]);
    }

    [Fact]
    public async Task MutualTlsMesh_PairsViaQrToken_ExchangesEnvelopes_RejectsUntrustedCert_AndTransfersLargeFileWithSha256()
    {
        var serverId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_tempDir, "srv_id"), "WIN-PC");
        var clientId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_tempDir, "cli_id"), "PIXEL-9");

        await using var serverMesh = new DeviceMeshCoordinator(serverId, _serverRepo);
        await using var clientMesh = new DeviceMeshCoordinator(clientId, _clientRepo);

        await using var serverTransfer = new ChunkedBinaryTransferService(serverId, _serverRepo, Path.Combine(_tempDir, "srv_downloads"));
        await using var clientTransfer = new ChunkedBinaryTransferService(clientId, _clientRepo, Path.Combine(_tempDir, "cli_downloads"));

        serverTransfer.Start(0);
        clientTransfer.Start(0);
        serverMesh.ListeningTransferPort = serverTransfer.ListeningPort;
        clientMesh.ListeningTransferPort = clientTransfer.ListeningPort;

        serverMesh.Start(0);
        clientMesh.Start(0);

        var (qrPayload, qrPngBytes, _) = serverMesh.GenerateFreshPairingCredentials();
        Assert.True(qrPngBytes.Length > 200);

        var serverEnvelopeTcs = new TaskCompletionSource<ProtocolEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transferCompleteTcs = new TaskCompletionSource<FileTransferJob>(TaskCreationOptions.RunContinuationsAsynchronously);

        serverMesh.DeviceEnvelopeReceived += async (_, args) =>
        {
            if (args.Envelope.Type == MessageTypes.NotificationPosted)
            {
                serverEnvelopeTcs.TrySetResult(args.Envelope);
            }
            else if (args.Envelope.Type == MessageTypes.TransferOffer)
            {
                var offer = args.Envelope.ReadPayload<TransferOfferPayload>()!;
                var decision = await serverTransfer.RegisterIncomingOfferAsync(args.DeviceId, "PIXEL-9", offer);
                var session = serverMesh.GetSession(args.DeviceId)!;
                await session.SendEnvelopeAsync(ProtocolEnvelope.Create(
                    MessageTypes.TransferAccept,
                    serverId.DeviceId,
                    decision,
                    targetDeviceId: args.DeviceId));
            }
        };

        clientMesh.DeviceEnvelopeReceived += (_, args) =>
        {
            if (args.Envelope.Type == MessageTypes.TransferAccept)
            {
                var decision = args.Envelope.ReadPayload<TransferDecisionPayload>()!;
                var session = clientMesh.GetSession(args.DeviceId)!;
                _ = clientTransfer.ExecuteOutboundStreamUploadAsync(session, decision.TransferId, decision.ResumeOffsetBytes);
            }
        };

        serverTransfer.TransferCompleted += (_, job) => transferCompleteTcs.TrySetResult(job);

        // 1. Pair using QR single-use cryptographic token
        var pairedSession = await clientMesh.InitiateOutboundPairingOrConnectAsync(
            "127.0.0.1",
            serverMesh.ListeningControlPort,
            expectedCertFingerprint: qrPayload.CertFp,
            qrOrPinToken: qrPayload.Token);

        Assert.True(pairedSession.IsConnected);

        // 2. Send real-time encrypted notification over Mutual TLS 1.3
        await pairedSession.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.NotificationPosted,
            clientId.DeviceId,
            new PhoneNotification
            {
                NotificationKey = "msg|42",
                DeviceId = clientId.DeviceId,
                PackageName = "org.thoughtcrime.securesms",
                AppName = "Signal",
                Title = "Encrypted Ping",
                Content = "Hello over Mutual TLS 1.3!"
            }));

        var receivedEnv = await serverEnvelopeTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var receivedNotif = receivedEnv.ReadPayload<PhoneNotification>();
        Assert.NotNull(receivedNotif);
        Assert.Equal("Hello over Mutual TLS 1.3!", receivedNotif!.Content);

        // 3. Stream a 1.5 MB binary file over dedicated TLS transfer socket and verify SHA-256 integrity
        string sampleFile = Path.Combine(_tempDir, "camera_photo_raw.bin");
        byte[] sampleBytes = new byte[1536 * 1024];
        Random.Shared.NextBytes(sampleBytes);
        await File.WriteAllBytesAsync(sampleFile, sampleBytes);

        await clientTransfer.EnqueueUploadFilesOrFoldersAsync(pairedSession, [sampleFile]);
        var completedJob = await transferCompleteTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TransferState.Completed, completedJob.State);
        Assert.Equal(completedJob.Sha256Expected, completedJob.Sha256Actual);
        Assert.True(File.Exists(completedJob.DestinationPath));
        Assert.Equal(sampleBytes.Length, new FileInfo(completedJob.DestinationPath).Length);

        // 4. Verify rogue device with unpinned certificate is rejected when impersonating trusted DeviceId
        var rogueId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_tempDir, "rogue_id"), "ROGUE");
        await _clientRepo.UpsertTrustedDeviceAsync(new TrustedDevice
        {
            DeviceId = serverId.DeviceId,
            DeviceName = "WIN-PC",
            CertificateFingerprint = serverId.CertificateFingerprint
        });
        await using var rogueMesh = new DeviceMeshCoordinator(rogueId, _clientRepo);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            rogueMesh.InitiateOutboundPairingOrConnectAsync("127.0.0.1", serverMesh.ListeningControlPort, serverId.CertificateFingerprint));
    }

    [Fact]
    public async Task UdpDiscovery_ReceivesPresenceBeaconOverLoopback()
    {
        var senderId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_tempDir, "udp_a"), "PHONE-A");
        var receiverId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_tempDir, "udp_b"), "PC-B");

        int testUdpPort = Random.Shared.Next(47000, 49000);
        await using var listener = new UdpLanDiscoveryService(receiverId, udpPort: testUdpPort);
        await using var announcer = new UdpLanDiscoveryService(senderId, udpPort: testUdpPort);

        var discoveredTcs = new TaskCompletionSource<DiscoveredDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        listener.DeviceDiscovered += (_, dev) => discoveredTcs.TrySetResult(dev);
        listener.Start();

        await announcer.BroadcastPresenceBeaconAsync(new IPEndPoint(IPAddress.Loopback, testUdpPort));
        var discovered = await discoveredTcs.Task.WaitAsync(TimeSpan.FromSeconds(4));

        Assert.Equal(senderId.DeviceId, discovered.DeviceId);
        Assert.Equal("PHONE-A", discovered.DeviceName);
        Assert.Equal(senderId.CertificateFingerprint, discovered.CertificateFingerprint);
    }

    [Fact]
    public async Task ContactsOrdering_PutsArabicAndEnglishNamesFirst_AndMergesDuplicates()
    {
        await _serverRepo.UpsertContactsBatchAsync("dev-huawei",
        [
            new ContactItem { ContactId = "1", DeviceId = "dev-huawei", DisplayName = "*35", PhoneNumbers = ["*35"] },
            new ContactItem { ContactId = "2", DeviceId = "dev-huawei", DisplayName = "*35", PhoneNumbers = ["*35"] },
            new ContactItem { ContactId = "3", DeviceId = "dev-huawei", DisplayName = "+201096086936", PhoneNumbers = ["+201096086936"] },
            new ContactItem { ContactId = "4", DeviceId = "dev-huawei", DisplayName = "أحمد محمود", PhoneNumbers = ["01096086936"] },
            new ContactItem { ContactId = "5", DeviceId = "dev-huawei", DisplayName = "Mohamed Ali", PhoneNumbers = ["+201156185997"] }
        ]);

        var results = await _serverRepo.GetContactsAsync("dev-huawei");

        // Real named contacts (Mohamed Ali & أحمد محمود) appear BEFORE *35, and duplicate +201096086936 / *35 are merged!
        Assert.Equal(3, results.Count);
        Assert.True(char.IsLetter(results[0].DisplayName[0]));
        Assert.True(char.IsLetter(results[1].DisplayName[0]));
        Assert.Equal("*35", results[2].DisplayName);
    }
}
