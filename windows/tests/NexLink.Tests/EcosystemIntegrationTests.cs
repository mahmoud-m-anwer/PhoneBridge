using System.Security.Cryptography;
using System.Windows;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Core.Services;
using NexLink.Data;
using NexLink.Transport.Tls;
using NexLink.Transport.Transfers;
using NexLink.Windows.Services;
using NexLink.Windows.Themes;
using NexLink.Windows.ViewModels;

namespace NexLink.Tests;

public sealed class EcosystemIntegrationTests : IAsyncLifetime
{
    private string _rootDir = "";

    public Task InitializeAsync()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "NexLinkEcoTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_rootDir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch
        {
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ManualSixDigitSasPairing_AndSeamlessReconnectionAcrossWindowsAndAndroidRestarts()
    {
        string pcDir = Path.Combine(_rootDir, "pc_store");
        string phoneDir = Path.Combine(_rootDir, "phone_store");

        string pcIdStr;
        string phoneIdStr;

        // First boot: Manual 6-digit SAS pairing (no QR code)
        {
            var pcId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(pcDir, "sec"), "STUDIO-WIN11");
            var phoneId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(phoneDir, "sec"), "Galaxy S24 Ultra");
            pcIdStr = pcId.DeviceId;
            phoneIdStr = phoneId.DeviceId;

            await using var pcRepo = new SqliteNexLinkRepository(Path.Combine(pcDir, "pc.db"));
            await using var phoneRepo = new SqliteNexLinkRepository(Path.Combine(phoneDir, "phone.db"));
            await pcRepo.InitializeAsync();
            await phoneRepo.InitializeAsync();

            await using var pcMesh = new DeviceMeshCoordinator(pcId, pcRepo);
            await using var phoneMesh = new DeviceMeshCoordinator(phoneId, phoneRepo);

            string? observedPcSas = null;
            string? observedPhoneSas = null;

            pcMesh.PairingVerificationRequested += (_, prompt) =>
            {
                observedPcSas = prompt.SixDigitSas;
                prompt.UserDecision.TrySetResult(true);
            };

            pcMesh.Start(0);
            phoneMesh.Start(0);

            var session = await phoneMesh.InitiateOutboundPairingOrConnectAsync(
                "127.0.0.1",
                pcMesh.ListeningControlPort,
                manualSasApprover: sas =>
                {
                    observedPhoneSas = sas;
                    return Task.FromResult(true);
                });

            Assert.True(session.IsConnected);
            Assert.NotNull(observedPcSas);
            Assert.Equal(observedPcSas, observedPhoneSas);
        }

        // Simulate complete Windows & Android process restart -> verify pinned SessionHello reconnects without re-pairing!
        {
            var pcIdReloaded = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(pcDir, "sec"), "STUDIO-WIN11");
            var phoneIdReloaded = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(phoneDir, "sec"), "Galaxy S24 Ultra");
            Assert.Equal(pcIdStr, pcIdReloaded.DeviceId);
            Assert.Equal(phoneIdStr, phoneIdReloaded.DeviceId);

            await using var pcRepo = new SqliteNexLinkRepository(Path.Combine(pcDir, "pc.db"));
            await using var phoneRepo = new SqliteNexLinkRepository(Path.Combine(phoneDir, "phone.db"));
            await pcRepo.InitializeAsync();
            await phoneRepo.InitializeAsync();

            await using var pcMesh = new DeviceMeshCoordinator(pcIdReloaded, pcRepo);
            await using var phoneMesh = new DeviceMeshCoordinator(phoneIdReloaded, phoneRepo);

            bool sasTriggeredAgain = false;
            pcMesh.PairingVerificationRequested += (_, prompt) =>
            {
                sasTriggeredAgain = true;
                prompt.UserDecision.TrySetResult(false);
            };

            pcMesh.Start(0);
            var reconnectedSession = await phoneMesh.InitiateOutboundPairingOrConnectAsync(
                "127.0.0.1",
                pcMesh.ListeningControlPort,
                expectedCertFingerprint: pcIdReloaded.CertificateFingerprint);

            Assert.False(sasTriggeredAgain);
            Assert.True(reconnectedSession.IsConnected);
        }
    }

    [Fact]
    public async Task MultipleDevices_Notifications_QuickReply_Calls_Sms_Contacts_AndRevocation_EndToEnd()
    {
        await using var host = new NexLinkApplicationHost(Path.Combine(_rootDir, "app_host"));
        await host.Repository.InitializeAsync();
        await host.AutomationEngine.InitializeDefaultsAsync();
        host.Transfers.Start(0);
        host.Mesh.ListeningTransferPort = host.Transfers.ListeningPort;
        host.Mesh.Start(0);

        var shellVm = new MainShellViewModel(host);

        // Connect Phone 1 (Xiaomi 14) and Phone 2 (Pixel 9 Pro) simultaneously
        var phone1Id = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "p1"), "Xiaomi 14");
        var phone2Id = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "p2"), "Pixel 9 Pro");
        await using var p1Repo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "p1.db"));
        await using var p2Repo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "p2.db"));
        await p1Repo.InitializeAsync();
        await p2Repo.InitializeAsync();

        await using var p1Mesh = new DeviceMeshCoordinator(phone1Id, p1Repo);
        await using var p2Mesh = new DeviceMeshCoordinator(phone2Id, p2Repo);

        var (qr1, _, _) = host.Mesh.GenerateFreshPairingCredentials();
        var s1 = await p1Mesh.InitiateOutboundPairingOrConnectAsync("127.0.0.1", host.Mesh.ListeningControlPort, qr1.CertFp, qr1.Token);

        var (qr2, _, _) = host.Mesh.GenerateFreshPairingCredentials();
        var s2 = await p2Mesh.InitiateOutboundPairingOrConnectAsync("127.0.0.1", host.Mesh.ListeningControlPort, qr2.CertFp, qr2.Token);

        Assert.Equal(2, host.Mesh.ConnectedSessions.Count);

        // Track packets received by Phone 1 from Windows
        var phone1ReceivedEnvelopes = new List<ProtocolEnvelope>();
        var replyReceivedTcs = new TaskCompletionSource<NotificationReplyPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCmdTcs = new TaskCompletionSource<CallCommandPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var smsSendTcs = new TaskCompletionSource<SmsSendPayload>(TaskCreationOptions.RunContinuationsAsynchronously);

        p1Mesh.DeviceEnvelopeReceived += (_, args) =>
        {
            lock (phone1ReceivedEnvelopes) phone1ReceivedEnvelopes.Add(args.Envelope);
            if (args.Envelope.Type == MessageTypes.NotificationReply)
                replyReceivedTcs.TrySetResult(args.Envelope.ReadPayload<NotificationReplyPayload>()!);
            else if (args.Envelope.Type == MessageTypes.CallCommand)
                callCmdTcs.TrySetResult(args.Envelope.ReadPayload<CallCommandPayload>()!);
            else if (args.Envelope.Type == MessageTypes.SmsSend)
                smsSendTcs.TrySetResult(args.Envelope.ReadPayload<SmsSendPayload>()!);
        };

        host.Mesh.SetActiveDevice(phone1Id.DeviceId);

        // 1. Push notification with RemoteInput support -> send Quick Reply from Windows
        var bannerTcs = new TaskCompletionSource<PhoneNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.NotificationBannerRequested += (_, n) => bannerTcs.TrySetResult(n);

        await s1.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.NotificationPosted,
            phone1Id.DeviceId,
            new PhoneNotification
            {
                NotificationKey = "whatsapp|777",
                DeviceId = phone1Id.DeviceId,
                PackageName = "com.whatsapp",
                AppName = "WhatsApp",
                Title = "Nour",
                Content = "Are we shipping NEXLINK today?",
                SupportsReply = true
            }));

        var bannerNotif = await bannerTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Nour", bannerNotif.Title);

        var itemVm = new NotificationItemViewModel(bannerNotif, isMasked: false)
        {
            QuickReplyDraft = "Yes, tests are green!"
        };
        await shellVm.NotificationsVm.SendQuickReplyCommand.ExecuteAsync(itemVm);

        var deliveredReply = await replyReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("whatsapp|777", deliveredReply.NotificationKey);
        Assert.Equal("Yes, tests are green!", deliveredReply.ReplyText);

        // 2. Push Incoming Call -> Answer from Windows
        var callEventTcs = new TaskCompletionSource<ActiveCallSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ActiveCallChanged += (_, c) => { if (c is not null) callEventTcs.TrySetResult(c); };

        await s1.SendEnvelopeAsync(ProtocolEnvelope.Create(
            MessageTypes.CallState,
            phone1Id.DeviceId,
            new ActiveCallSession
            {
                CallId = "call-99",
                DeviceId = phone1Id.DeviceId,
                State = CallStateKind.IncomingRinging,
                PhoneNumber = "+201112223334",
                ContactName = "Engineering Lead",
                CanAnswer = true,
                CanReject = true
            }));

        var activeCall = await callEventTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(activeCall);
        Assert.NotEqual(CallAudioTier.None, activeCall!.AudioTier);

        shellVm.CallsVm.ActiveCall = activeCall;
        await shellVm.CallsVm.AnswerIncomingCallCommand.ExecuteAsync(null);
        var answeredCmd = await callCmdTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("answer", answeredCmd.Action);

        // 3. Send Outgoing SMS from Windows
        shellVm.MessagesVm.StartNewConversationCommand.Execute("+201555666777");
        shellVm.MessagesVm.ComposerBody = "Hello from NEXLINK Windows Desktop!";
        await shellVm.MessagesVm.SendSmsCommand.ExecuteAsync(null);

        var smsSent = await smsSendTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("+201555666777", smsSent.Address);
        Assert.Equal("Hello from NEXLINK Windows Desktop!", smsSent.Body);

        // 4. Revoke Phone 2 and verify it is disconnected and removed from TrustedDevices
        await host.Mesh.RevokeAndRemoveDeviceAsync(phone2Id.DeviceId, purgeLocalHistory: true);
        var remainingTrusted = await host.Repository.GetTrustedDevicesAsync();
        Assert.DoesNotContain(remainingTrusted, d => d.DeviceId == phone2Id.DeviceId);
        Assert.Contains(remainingTrusted, d => d.DeviceId == phone1Id.DeviceId);
    }

    [Fact]
    public async Task ChunkedFileTransfer_ResumesFromInterruptedPartialFile_AndPassesSha256Verification()
    {
        var srvId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "r_srv"), "PC");
        var cliId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "r_cli"), "PHONE");

        await using var srvRepo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "r_srv.db"));
        await using var cliRepo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "r_cli.db"));
        await srvRepo.InitializeAsync();
        await cliRepo.InitializeAsync();

        string inboxDir = Path.Combine(_rootDir, "inbox");
        await using var srvTransfers = new ChunkedBinaryTransferService(srvId, srvRepo, inboxDir);
        await using var cliTransfers = new ChunkedBinaryTransferService(cliId, cliRepo, Path.Combine(_rootDir, "outbox"));
        await using var srvMesh = new DeviceMeshCoordinator(srvId, srvRepo);
        await using var cliMesh = new DeviceMeshCoordinator(cliId, cliRepo);

        srvTransfers.Start(0);
        cliTransfers.Start(0);
        srvMesh.ListeningTransferPort = srvTransfers.ListeningPort;
        cliMesh.ListeningTransferPort = cliTransfers.ListeningPort;
        srvMesh.Start(0);
        cliMesh.Start(0);

        // Prepare a 3 MB file and pre-write the first 1 MB as an interrupted `.nexpart` file!
        string sourceFile = Path.Combine(_rootDir, "large_recording.mp4");
        byte[] fullData = new byte[3 * 1024 * 1024];
        RandomNumberGenerator.Fill(fullData);
        await File.WriteAllBytesAsync(sourceFile, fullData);

        Directory.CreateDirectory(inboxDir);
        string partialPath = Path.Combine(inboxDir, "large_recording.mp4.nexpart");
        await File.WriteAllBytesAsync(partialPath, fullData.AsSpan(0, 1024 * 1024).ToArray());

        long observedResumeOffset = -1;
        var doneTcs = new TaskCompletionSource<FileTransferJob>(TaskCreationOptions.RunContinuationsAsynchronously);

        srvMesh.DeviceEnvelopeReceived += async (_, args) =>
        {
            if (args.Envelope.Type == MessageTypes.TransferOffer)
            {
                var offer = args.Envelope.ReadPayload<TransferOfferPayload>()!;
                var decision = await srvTransfers.RegisterIncomingOfferAsync(args.DeviceId, "PHONE", offer);
                observedResumeOffset = decision.ResumeOffsetBytes;
                await srvMesh.GetSession(args.DeviceId)!.SendEnvelopeAsync(
                    ProtocolEnvelope.Create(MessageTypes.TransferAccept, srvId.DeviceId, decision, args.DeviceId));
            }
        };

        cliMesh.DeviceEnvelopeReceived += (_, args) =>
        {
            if (args.Envelope.Type == MessageTypes.TransferAccept)
            {
                var decision = args.Envelope.ReadPayload<TransferDecisionPayload>()!;
                _ = cliTransfers.ExecuteOutboundStreamUploadAsync(cliMesh.GetSession(args.DeviceId)!, decision.TransferId, decision.ResumeOffsetBytes);
            }
        };

        srvTransfers.TransferCompleted += (_, job) => doneTcs.TrySetResult(job);

        var (qr, _, _) = srvMesh.GenerateFreshPairingCredentials();
        var session = await cliMesh.InitiateOutboundPairingOrConnectAsync("127.0.0.1", srvMesh.ListeningControlPort, qr.CertFp, qr.Token);

        await cliTransfers.EnqueueUploadFilesOrFoldersAsync(session, [sourceFile]);
        var finalJob = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1024 * 1024, observedResumeOffset);
        Assert.Equal(TransferState.Completed, finalJob.State);
        Assert.Equal(finalJob.Sha256Expected, finalJob.Sha256Actual);
        Assert.Equal(fullData.Length, new FileInfo(finalJob.DestinationPath).Length);
    }

    [Fact]
    public async Task AllNineThemes_FocusMode_Profiles_AndAutomationEngine_BehaveConsistently()
    {
        await using var repo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "theme_auto.db"));
        await repo.InitializeAsync();

        var themeEngine = new NexLinkThemeEngine(repo);
        var dict = new ResourceDictionary();

        foreach (NexLinkThemeId id in Enum.GetValues<NexLinkThemeId>())
        {
            await themeEngine.UpdateAndPersistThemeAsync(new ThemeCustomization
            {
                Theme = id,
                CornerRadiusBase = 12,
                Sidebar = SidebarAppearance.CompactIcons
            }, dict);

            Assert.NotNull(dict["WindowBackgroundBrush"]);
            Assert.NotNull(dict["AccentPrimaryBrush"]);
            Assert.Equal(76.0, dict["SidebarWidth"]);

            if (id == NexLinkThemeId.Gaming)
            {
                // Gaming must NEVER apply rainbow gradients to buttons or icons; only razor RGB laser lines!
                Assert.IsType<System.Windows.Media.SolidColorBrush>(dict["AccentPrimaryBrush"]);
                Assert.IsType<System.Windows.Media.SolidColorBrush>(dict["PrimaryButtonBackgroundBrush"]);
                Assert.IsType<System.Windows.Media.LinearGradientBrush>(dict["RgbLaserBrush"]);
                Assert.Equal(Visibility.Visible, dict["RgbLineVisibility"]);
                Assert.Equal(nameof(ThemeLayoutArchetype.TacticalHud), dict["ActiveThemeArchetype"]);
            }
            else if (id is NexLinkThemeId.Amoled or NexLinkThemeId.Light)
            {
                Assert.Equal(nameof(ThemeLayoutArchetype.ClassicSidebar), dict["ActiveThemeArchetype"]);
                Assert.Equal(Visibility.Collapsed, dict["RgbLineVisibility"]);
            }
            else if (id == NexLinkThemeId.Business)
            {
                Assert.Equal(nameof(ThemeLayoutArchetype.EnterpriseRibbon), dict["ActiveThemeArchetype"]);
                Assert.Equal(new Thickness(3, 1, 1, 1), dict["CardBorderThickness"]);
            }
            else if (id == NexLinkThemeId.Minimal)
            {
                Assert.Equal(nameof(ThemeLayoutArchetype.ZenFloatingDock), dict["ActiveThemeArchetype"]);
                Assert.Equal(new Thickness(0, 0, 0, 1), dict["CardBorderThickness"]);
            }
        }

        var autoEngine = new AutomationAndFocusEngine(repo);
        await autoEngine.InitializeDefaultsAsync();

        // Focus mode suppresses non-whitelisted apps while allowing whitelisted ones
        autoEngine.StartFocusSession(30, whitelistedPackages: ["com.Slack"]);
        Assert.True(autoEngine.ShouldSuppressNotificationBanner("com.instagram.android", null));
        Assert.False(autoEngine.ShouldSuppressNotificationBanner("com.Slack", null));
        autoEngine.StopFocusSession();

        // Low-battery trigger (<15%) fires starter alert rule
        var firedLowBat = await autoEngine.EvaluateTriggerAsync(AutomationTriggerKind.BatteryBelowThreshold, "11");
        Assert.Contains(firedLowBat, r => r.RuleId == "rule-low-battery");

        // Normal battery (65%) does NOT fire low-battery rule
        var notFired = await autoEngine.EvaluateTriggerAsync(AutomationTriggerKind.BatteryBelowThreshold, "65");
        Assert.Empty(notFired);
    }

    [Fact]
    public async Task LegacyArabicIndicAndroidApk_QrScanPairsSeamlesslyWithWindowsPC()
    {
        var pcId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "pc_ar"), "DESKTOP-KD20CU2");
        var phoneId = CryptographicIdentityService.CreateEphemeralOrPersistedIdentity(Path.Combine(_rootDir, "phone_ar"), "Huawei Nova");

        await using var pcRepo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "pc_ar.db"));
        await using var phoneRepo = new SqliteNexLinkRepository(Path.Combine(_rootDir, "phone_ar.db"));
        await pcRepo.InitializeAsync();
        await phoneRepo.InitializeAsync();

        await using var pcMesh = new DeviceMeshCoordinator(pcId, pcRepo);
        await using var phoneMesh = new DeviceMeshCoordinator(phoneId, phoneRepo);
        var pcConnectedTcs = new TaskCompletionSource<IDeviceSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        pcMesh.DeviceConnected += (_, s) => pcConnectedTcs.TrySetResult(s);
        pcMesh.Start(0);

        var (qr, _, _) = pcMesh.GenerateFreshPairingCredentials();

        // Simulate legacy v1.0.0 Android APK running on an Arabic phone where "%06d".format produced Eastern Arabic-Indic digits (٠١٢٣٤٥٦٧٨٩)!
        var session = await phoneMesh.InitiateOutboundPairingOrConnectAsync(
            "127.0.0.1",
            pcMesh.ListeningControlPort,
            expectedCertFingerprint: qr.CertFp,
            qrOrPinToken: qr.Token,
            sasScriptZero: '\u0660');

        var pcSideSession = await pcConnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.IsConnected);
        Assert.True(pcSideSession.IsConnected);
        Assert.Single(pcMesh.ConnectedSessions);
    }
}
