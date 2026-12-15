using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NexLink.Core.Models;
using NexLink.Core.Protocol;
using NexLink.Core.Security;
using NexLink.Core.Services;
using NexLink.Transport.Framing;

namespace NexLink.Transport.Transfers;

public sealed class ChunkedBinaryTransferService : IAsyncDisposable
{
    private readonly LocalDeviceIdentity _identity;
    private readonly INexLinkRepository _repository;
    private readonly ConcurrentDictionary<string, FileTransferJob> _jobs = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _jobTokens = new();

    private TcpListener? _transferListener;
    private CancellationTokenSource? _listenerCts;
    private Task? _acceptTask;
    private string _incomingDirectory;

    public int ListeningPort { get; private set; }
    public string DefaultIncomingDirectory
    {
        get => _incomingDirectory;
        set
        {
            Directory.CreateDirectory(value);
            _incomingDirectory = value;
        }
    }

    public event EventHandler<FileTransferJob>? TransferUpdated;
    public event EventHandler<FileTransferJob>? TransferCompleted;

    public ChunkedBinaryTransferService(LocalDeviceIdentity identity, INexLinkRepository repository, string? defaultIncomingDir = null)
    {
        _identity = identity;
        _repository = repository;
        _incomingDirectory = defaultIncomingDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "NEXLINK");
        Directory.CreateDirectory(_incomingDirectory);
    }

    public IReadOnlyList<FileTransferJob> ActiveAndRecentJobs =>
        _jobs.Values.OrderByDescending(j => j.StartedAtUtc).ToList();

    public void Start(int port = ProtocolConstants.TransferTlsPort)
    {
        if (_listenerCts is not null) return;
        _listenerCts = new CancellationTokenSource();
        try
        {
            _transferListener = new TcpListener(IPAddress.Any, port);
            _transferListener.Start();
        }
        catch (SocketException) when (port != 0)
        {
            _transferListener = new TcpListener(IPAddress.Any, 0);
            _transferListener.Start();
        }
        ListeningPort = ((IPEndPoint)_transferListener.LocalEndpoint).Port;
        _acceptTask = Task.Run(() => AcceptIncomingStreamsLoopAsync(_listenerCts.Token));
    }

    public async Task<TransferDecisionPayload> RegisterIncomingOfferAsync(
        string deviceId,
        string deviceName,
        TransferOfferPayload offer,
        string? customDestinationFolder = null,
        CancellationToken ct = default)
    {
        string targetRoot = string.IsNullOrWhiteSpace(customDestinationFolder) ? _incomingDirectory : customDestinationFolder;
        string finalDestPath = SafeFileValidator.ResolveSafeDestinationPath(targetRoot, offer.FileName, out bool duplicateExists);
        string partialPath = finalDestPath + ".nexpart";

        long resumeOffset = 0;
        if (File.Exists(partialPath))
        {
            long existingPartLen = new FileInfo(partialPath).Length;
            if (existingPartLen > 0 && existingPartLen < offer.SizeBytes)
                resumeOffset = existingPartLen;
        }

        var job = new FileTransferJob
        {
            TransferId = offer.TransferId,
            BatchId = offer.BatchId,
            DeviceId = deviceId,
            DeviceName = deviceName,
            Direction = TransferDirection.AndroidToWindows,
            FileName = Path.GetFileName(finalDestPath),
            SourcePath = offer.RelativePath,
            DestinationPath = finalDestPath,
            TotalBytes = offer.SizeBytes,
            TransferredBytes = resumeOffset,
            ResumeOffsetBytes = resumeOffset,
            Sha256Expected = offer.Sha256,
            DuplicateDetected = duplicateExists,
            State = TransferState.Connecting
        };

        _jobs[job.TransferId] = job;
        _jobTokens[job.TransferId] = new CancellationTokenSource();
        await _repository.UpsertFileTransferAsync(job, ct);
        TransferUpdated?.Invoke(this, job);

        return new TransferDecisionPayload(offer.TransferId, Accepted: true, ResumeOffsetBytes: resumeOffset);
    }

    public async Task<IReadOnlyList<FileTransferJob>> EnqueueUploadFilesOrFoldersAsync(
        IDeviceSession session,
        IEnumerable<string> localPaths,
        string remoteTargetFolder = "Download/NEXLINK",
        CancellationToken ct = default)
    {
        string batchId = Guid.NewGuid().ToString("N");
        var createdJobs = new List<FileTransferJob>();

        foreach (string path in localPaths)
        {
            if (Directory.Exists(path))
            {
                string rootFolderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                foreach (string subFile in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(path, subFile).Replace('\\', '/');
                    string remotePath = $"{remoteTargetFolder.TrimEnd('/')}/{rootFolderName}/{rel}";
                    createdJobs.Add(await CreateAndSendUploadOfferAsync(session, subFile, remotePath, batchId, ct));
                }
            }
            else if (File.Exists(path))
            {
                string fileName = Path.GetFileName(path);
                string remotePath = $"{remoteTargetFolder.TrimEnd('/')}/{fileName}";
                createdJobs.Add(await CreateAndSendUploadOfferAsync(session, path, remotePath, batchId, ct));
            }
        }

        return createdJobs;
    }

    private async Task<FileTransferJob> CreateAndSendUploadOfferAsync(
        IDeviceSession session,
        string localFilePath,
        string remoteRelativePath,
        string batchId,
        CancellationToken ct)
    {
        var fi = new FileInfo(localFilePath);
        string sha256 = await SafeFileValidator.ComputeFileSha256Async(localFilePath, ct);
        string transferId = Guid.NewGuid().ToString("N");

        var job = new FileTransferJob
        {
            TransferId = transferId,
            BatchId = batchId,
            DeviceId = session.DeviceId,
            DeviceName = session.DeviceName,
            Direction = TransferDirection.WindowsToAndroid,
            FileName = fi.Name,
            SourcePath = localFilePath,
            DestinationPath = remoteRelativePath,
            TotalBytes = fi.Length,
            Sha256Expected = sha256,
            Sha256Actual = sha256,
            State = TransferState.Queued
        };

        _jobs[transferId] = job;
        _jobTokens[transferId] = new CancellationTokenSource();
        await _repository.UpsertFileTransferAsync(job, ct);
        TransferUpdated?.Invoke(this, job);

        var offer = ProtocolEnvelope.Create(
            MessageTypes.TransferOffer,
            _identity.DeviceId,
            new TransferOfferPayload(
                TransferId: transferId,
                BatchId: batchId,
                FileName: fi.Name,
                RelativePath: remoteRelativePath,
                SizeBytes: fi.Length,
                Sha256: sha256,
                MimeType: GuessMimeType(fi.Extension)),
            targetDeviceId: session.DeviceId);

        await session.SendEnvelopeAsync(offer, ct);
        return job;
    }

    public async Task ExecuteOutboundStreamUploadAsync(
        IDeviceSession session,
        string transferId,
        long remoteResumeOffsetBytes = 0)
    {
        if (!_jobs.TryGetValue(transferId, out var job))
            return;

        if (!_jobTokens.TryGetValue(transferId, out var jobCts) || jobCts.IsCancellationRequested)
        {
            jobCts = new CancellationTokenSource();
            _jobTokens[transferId] = jobCts;
        }

        CancellationToken ct = jobCts.Token;
        byte[]? chunkBuffer = null;

        try
        {
            job.State = TransferState.Connecting;
            job.ResumeOffsetBytes = remoteResumeOffsetBytes;
            job.TransferredBytes = remoteResumeOffsetBytes;
            TransferUpdated?.Invoke(this, job);

            using var tcpClient = new TcpClient { NoDelay = true, SendBufferSize = 256 * 1024 };
            await tcpClient.ConnectAsync(session.RemoteIpAddress, session.RemoteTransferPort, ct);

            await using var sslStream = new SslStream(
                tcpClient.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    string fp = CryptographicIdentityService.ComputeCertificateFingerprint(cert);
                    return string.Equals(fp, session.PeerCertificateFingerprint, StringComparison.OrdinalIgnoreCase);
                },
                userCertificateSelectionCallback: (_, _, _, _, _) => _identity.Certificate);

            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "nexlink.local",
                ClientCertificates = new X509CertificateCollection { _identity.Certificate },
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, ct);

            await LengthPrefixedFrameCodec.WriteJsonObjectAsync(
                sslStream,
                new BinaryStreamHeader(job.TransferId, remoteResumeOffsetBytes, job.TotalBytes - remoteResumeOffsetBytes),
                ct);

            var readyAck = await LengthPrefixedFrameCodec.ReadJsonObjectAsync<BinaryStreamReadyAck>(sslStream, ct);
            if (readyAck is null || readyAck.Status != "ready")
            {
                throw new IOException(readyAck?.Error ?? "Remote device did not accept binary transfer stream.");
            }

            long actualOffset = Math.Clamp(readyAck.ResumeOffsetBytes, 0, job.TotalBytes);
            job.ResumeOffsetBytes = actualOffset;
            job.TransferredBytes = actualOffset;
            job.State = TransferState.Transferring;
            TransferUpdated?.Invoke(this, job);

            chunkBuffer = ArrayPool<byte>.Shared.Rent(ProtocolConstants.StreamChunkSizeBytes);
            await using var fs = new FileStream(job.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, ProtocolConstants.StreamChunkSizeBytes, useAsync: true);
            if (actualOffset > 0)
                fs.Seek(actualOffset, SeekOrigin.Begin);

            var sw = Stopwatch.StartNew();
            long bytesSinceLastTick = 0;

            while (job.TransferredBytes < job.TotalBytes)
            {
                int read = await fs.ReadAsync(chunkBuffer.AsMemory(0, ProtocolConstants.StreamChunkSizeBytes), ct);
                if (read <= 0) break;

                await sslStream.WriteAsync(chunkBuffer.AsMemory(0, read), ct);
                job.TransferredBytes += read;
                bytesSinceLastTick += read;

                if (sw.ElapsedMilliseconds >= 150 || job.TransferredBytes == job.TotalBytes)
                {
                    job.SpeedBytesPerSec = bytesSinceLastTick / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    bytesSinceLastTick = 0;
                    sw.Restart();
                    TransferUpdated?.Invoke(this, job);
                }
            }

            await sslStream.FlushAsync(ct);
            job.State = TransferState.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
            TransferCompleted?.Invoke(this, job);
        }
        catch (OperationCanceledException)
        {
            if (job.State != TransferState.Paused)
                job.State = TransferState.Cancelled;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
        }
        catch (Exception ex)
        {
            job.State = TransferState.Failed;
            job.ErrorMessage = ex.Message;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
        }
        finally
        {
            if (chunkBuffer is not null)
                ArrayPool<byte>.Shared.Return(chunkBuffer);
        }
    }

    /// <summary>
    /// Outbound pull fallback for Android -> Windows file transfers when Windows Public Firewall blocks inbound port 45992.
    /// Waits briefly for direct push; if job is still Connecting, pulls the encrypted stream directly from Android's 45992 server.
    /// </summary>
    public async Task ExecuteOutboundStreamDownloadFallbackAsync(IDeviceSession session, string transferId)
    {
        await Task.Delay(1200);
        if (!_jobs.TryGetValue(transferId, out var job) || job.State != TransferState.Connecting)
            return;

        var jobCts = _jobTokens.GetOrAdd(transferId, _ => new CancellationTokenSource());
        CancellationToken ct = jobCts.Token;
        byte[]? chunkBuffer = null;

        try
        {
            string partialPath = job.DestinationPath + ".nexpart";
            long existingOffset = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
            if (existingOffset > job.TotalBytes) existingOffset = 0;

            using var tcpClient = new TcpClient { NoDelay = true, ReceiveBufferSize = 256 * 1024 };
            await tcpClient.ConnectAsync(session.RemoteIpAddress, session.RemoteTransferPort, ct);

            await using var sslStream = new SslStream(
                tcpClient.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    string fp = CryptographicIdentityService.ComputeCertificateFingerprint(cert);
                    return string.Equals(fp, session.PeerCertificateFingerprint, StringComparison.OrdinalIgnoreCase);
                },
                userCertificateSelectionCallback: (_, _, _, _, _) => _identity.Certificate);

            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "nexlink.local",
                ClientCertificates = new X509CertificateCollection { _identity.Certificate },
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, ct);

            if (job.State != TransferState.Connecting)
                return;

            await LengthPrefixedFrameCodec.WriteJsonObjectAsync(
                sslStream,
                new BinaryStreamHeader(job.TransferId, existingOffset, job.TotalBytes - existingOffset, Direction: "pull"),
                ct);

            var readyAck = await LengthPrefixedFrameCodec.ReadJsonObjectAsync<BinaryStreamReadyAck>(sslStream, ct);
            if (readyAck is null || readyAck.Status != "ready")
                return;

            job.ResumeOffsetBytes = existingOffset;
            job.TransferredBytes = existingOffset;
            job.State = TransferState.Transferring;
            TransferUpdated?.Invoke(this, job);

            chunkBuffer = ArrayPool<byte>.Shared.Rent(ProtocolConstants.StreamChunkSizeBytes);
            await using (var fs = new FileStream(
                             partialPath,
                             existingOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             ProtocolConstants.StreamChunkSizeBytes,
                             useAsync: true))
            {
                if (existingOffset > 0)
                    fs.Seek(existingOffset, SeekOrigin.Begin);

                var sw = Stopwatch.StartNew();
                long bytesSinceLastTick = 0;

                while (job.TransferredBytes < job.TotalBytes)
                {
                    int toRead = (int)Math.Min(ProtocolConstants.StreamChunkSizeBytes, job.TotalBytes - job.TransferredBytes);
                    int read = await sslStream.ReadAsync(chunkBuffer.AsMemory(0, toRead), ct);
                    if (read <= 0)
                        throw new EndOfStreamException("Connection closed before file pull completed.");

                    await fs.WriteAsync(chunkBuffer.AsMemory(0, read), ct);
                    job.TransferredBytes += read;
                    bytesSinceLastTick += read;

                    if (sw.ElapsedMilliseconds >= 150 || job.TransferredBytes == job.TotalBytes)
                    {
                        job.SpeedBytesPerSec = bytesSinceLastTick / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        bytesSinceLastTick = 0;
                        sw.Restart();
                        TransferUpdated?.Invoke(this, job);
                    }
                }
                await fs.FlushAsync(ct);
            }

            job.State = TransferState.Verifying;
            TransferUpdated?.Invoke(this, job);

            string computedSha256 = await SafeFileValidator.ComputeFileSha256Async(partialPath, ct);
            job.Sha256Actual = computedSha256;

            if (!string.IsNullOrWhiteSpace(job.Sha256Expected) &&
                !string.Equals(job.Sha256Expected, computedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partialPath);
                throw new CryptographicException("SHA-256 checksum mismatch! Corrupted file discarded.");
            }

            string finalPath = job.DestinationPath;
            if (File.Exists(finalPath))
            {
                string dir = Path.GetDirectoryName(finalPath)!;
                string stem = Path.GetFileNameWithoutExtension(finalPath);
                string ext = Path.GetExtension(finalPath);
                finalPath = Path.Combine(dir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
                job.DestinationPath = finalPath;
            }

            File.Move(partialPath, finalPath);
            job.State = TransferState.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
            TransferCompleted?.Invoke(this, job);
        }
        catch (OperationCanceledException)
        {
            if (job.State != TransferState.Paused)
                job.State = TransferState.Cancelled;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
        }
        catch (Exception ex)
        {
            job.State = TransferState.Failed;
            job.ErrorMessage = ex.Message;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
        }
        finally
        {
            if (chunkBuffer is not null)
                ArrayPool<byte>.Shared.Return(chunkBuffer);
        }
    }

    public void PauseTransfer(string transferId)
    {
        if (_jobs.TryGetValue(transferId, out var job) &&
            job.State is TransferState.Transferring or TransferState.Connecting)
        {
            job.State = TransferState.Paused;
            job.ResumeOffsetBytes = job.TransferredBytes;
            if (_jobTokens.TryRemove(transferId, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
            }
            TransferUpdated?.Invoke(this, job);
        }
    }

    public void CancelTransfer(string transferId)
    {
        if (_jobs.TryGetValue(transferId, out var job))
        {
            job.State = TransferState.Cancelled;
            if (_jobTokens.TryRemove(transferId, out var cts))
            {
                cts.Cancel();
                cts.Dispose();
            }
            string partPath = job.DestinationPath + ".nexpart";
            if (job.Direction == TransferDirection.AndroidToWindows && File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch { }
            }
            TransferUpdated?.Invoke(this, job);
        }
    }

    private async Task AcceptIncomingStreamsLoopAsync(CancellationToken ct)
    {
        if (_transferListener is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await _transferListener.AcceptTcpClientAsync(ct);
                client.NoDelay = true;
                client.ReceiveBufferSize = 256 * 1024;
                _ = Task.Run(() => HandleIncomingBinaryStreamAsync(client, ct), ct);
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

    private async Task HandleIncomingBinaryStreamAsync(TcpClient tcpClient, CancellationToken serverCt)
    {
        string? peerCertFp = null;
        byte[]? chunkBuffer = null;
        FileTransferJob? job = null;

        try
        {
            await using var sslStream = new SslStream(
                tcpClient.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    peerCertFp = CryptographicIdentityService.ComputeCertificateFingerprint(cert);
                    return true;
                });

            await sslStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _identity.Certificate,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, serverCt);

            // Verify peer certificate belongs to a trusted device!
            var trustedDevices = await _repository.GetTrustedDevicesAsync(serverCt);
            var trustedPeer = trustedDevices.FirstOrDefault(d =>
                d.IsTrusted && string.Equals(d.CertificateFingerprint, peerCertFp, StringComparison.OrdinalIgnoreCase));

            if (trustedPeer is null)
            {
                tcpClient.Dispose();
                return;
            }

            var header = await LengthPrefixedFrameCodec.ReadJsonObjectAsync<BinaryStreamHeader>(sslStream, serverCt);
            if (header is null || !_jobs.TryGetValue(header.TransferId, out job) || job.DeviceId != trustedPeer.DeviceId)
            {
                await LengthPrefixedFrameCodec.WriteJsonObjectAsync(
                    sslStream,
                    new BinaryStreamReadyAck("error", 0, "Unknown or unauthorized transfer ID."),
                    serverCt);
                tcpClient.Dispose();
                return;
            }

            var jobCts = _jobTokens.GetOrAdd(job.TransferId, _ => new CancellationTokenSource());
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt, jobCts.Token);
            CancellationToken ct = linkedCts.Token;

            string partialPath = job.DestinationPath + ".nexpart";
            long existingOffset = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
            if (existingOffset > job.TotalBytes) existingOffset = 0;

            await LengthPrefixedFrameCodec.WriteJsonObjectAsync(
                sslStream,
                new BinaryStreamReadyAck("ready", existingOffset),
                ct);

            job.ResumeOffsetBytes = existingOffset;
            job.TransferredBytes = existingOffset;
            job.State = TransferState.Transferring;
            TransferUpdated?.Invoke(this, job);

            chunkBuffer = ArrayPool<byte>.Shared.Rent(ProtocolConstants.StreamChunkSizeBytes);
            await using (var fs = new FileStream(
                             partialPath,
                             existingOffset > 0 ? FileMode.OpenOrCreate : FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             ProtocolConstants.StreamChunkSizeBytes,
                             useAsync: true))
            {
                if (existingOffset > 0)
                    fs.Seek(existingOffset, SeekOrigin.Begin);

                var sw = Stopwatch.StartNew();
                long bytesSinceLastTick = 0;

                while (job.TransferredBytes < job.TotalBytes)
                {
                    int toRead = (int)Math.Min(ProtocolConstants.StreamChunkSizeBytes, job.TotalBytes - job.TransferredBytes);
                    int read = await sslStream.ReadAsync(chunkBuffer.AsMemory(0, toRead), ct);
                    if (read <= 0)
                        throw new EndOfStreamException("Connection closed before file transfer completed.");

                    await fs.WriteAsync(chunkBuffer.AsMemory(0, read), ct);
                    job.TransferredBytes += read;
                    bytesSinceLastTick += read;

                    if (sw.ElapsedMilliseconds >= 150 || job.TransferredBytes == job.TotalBytes)
                    {
                        job.SpeedBytesPerSec = bytesSinceLastTick / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        bytesSinceLastTick = 0;
                        sw.Restart();
                        TransferUpdated?.Invoke(this, job);
                    }
                }
                await fs.FlushAsync(ct);
            }

            // Verify cryptographic SHA-256 integrity across the full reassembled file
            job.State = TransferState.Verifying;
            TransferUpdated?.Invoke(this, job);

            string computedSha256 = await SafeFileValidator.ComputeFileSha256Async(partialPath, ct);
            job.Sha256Actual = computedSha256;

            if (!string.IsNullOrWhiteSpace(job.Sha256Expected) &&
                !string.Equals(job.Sha256Expected, computedSha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partialPath);
                throw new CryptographicException("SHA-256 checksum mismatch! Corrupted file discarded.");
            }

            string finalPath = job.DestinationPath;
            if (File.Exists(finalPath))
            {
                string dir = Path.GetDirectoryName(finalPath)!;
                string stem = Path.GetFileNameWithoutExtension(finalPath);
                string ext = Path.GetExtension(finalPath);
                finalPath = Path.Combine(dir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
                job.DestinationPath = finalPath;
            }

            File.Move(partialPath, finalPath);
            job.State = TransferState.Completed;
            job.CompletedAtUtc = DateTimeOffset.UtcNow;
            await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
            TransferUpdated?.Invoke(this, job);
            TransferCompleted?.Invoke(this, job);
        }
        catch (OperationCanceledException)
        {
            if (job is not null)
            {
                if (job.State != TransferState.Paused)
                    job.State = TransferState.Cancelled;
                await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
                TransferUpdated?.Invoke(this, job);
            }
        }
        catch (Exception ex)
        {
            if (job is not null)
            {
                job.State = TransferState.Failed;
                job.ErrorMessage = ex.Message;
                await _repository.UpsertFileTransferAsync(job, CancellationToken.None);
                TransferUpdated?.Invoke(this, job);
            }
        }
        finally
        {
            if (chunkBuffer is not null)
                ArrayPool<byte>.Shared.Return(chunkBuffer);
            try { tcpClient.Dispose(); } catch { }
        }
    }

    private static string GuessMimeType(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };

    public async ValueTask DisposeAsync()
    {
        if (_listenerCts is not null)
        {
            await _listenerCts.CancelAsync();
            _transferListener?.Stop();
            foreach (var cts in _jobTokens.Values)
            {
                await cts.CancelAsync();
                cts.Dispose();
            }
            _jobTokens.Clear();
            if (_acceptTask is not null)
                await _acceptTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _listenerCts.Dispose();
            _listenerCts = null;
        }
    }
}
