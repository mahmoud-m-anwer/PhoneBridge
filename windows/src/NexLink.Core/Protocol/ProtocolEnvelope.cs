using System.Text.Json;
using System.Text.Json.Serialization;
using NexLink.Core.Models;

namespace NexLink.Core.Protocol;

public static class NexLinkJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static byte[] SerializeToUtf8Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Json) => JsonSerializer.Deserialize<T>(utf8Json, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public static class ProtocolConstants
{
    public const string DiscoverySchema = "nexlink.discovery.v1";
    public const string QrPairingSchema = "nexlink.pair.v1";
    public const string MulticastAddress = "239.255.77.88";
    public const int DiscoveryUdpPort = 45990;
    public const int ControlTlsPort = 45991;
    public const int TransferTlsPort = 45992;
    public static readonly Guid RfcommServiceUuid = Guid.Parse("8e6f4a20-7b3c-4d9a-9c1a-5f2e8d10b401");
    public const int MaxControlFrameBytes = 8 * 1024 * 1024;
    public const int StreamChunkSizeBytes = 128 * 1024;
}

public sealed class ProtocolEnvelope
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string Type { get; set; }
    public long Timestamp { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public required string SourceDeviceId { get; set; }
    public string? TargetDeviceId { get; set; }
    public string? CorrelationId { get; set; }
    public JsonElement? Payload { get; set; }

    public static ProtocolEnvelope Create<TPayload>(
        string type,
        string sourceDeviceId,
        TPayload payload,
        string? targetDeviceId = null,
        string? correlationId = null)
    {
        return new ProtocolEnvelope
        {
            Type = type,
            SourceDeviceId = sourceDeviceId,
            TargetDeviceId = targetDeviceId,
            CorrelationId = correlationId,
            Payload = JsonSerializer.SerializeToElement(payload, NexLinkJson.Options)
        };
    }

    public TPayload? ReadPayload<TPayload>()
    {
        if (Payload is null || Payload.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return default;
        return Payload.Value.Deserialize<TPayload>(NexLinkJson.Options);
    }
}

public static class MessageTypes
{
    public const string PairRequest = "pair.request";
    public const string PairChallenge = "pair.challenge";
    public const string PairConfirm = "pair.confirm";
    public const string PairReject = "pair.reject";
    public const string PairUnpair = "pair.unpair";

    public const string SessionHello = "session.hello";
    public const string SessionHelloAck = "session.hello.ack";
    public const string SessionPing = "session.ping";
    public const string SessionPong = "session.pong";
    public const string DeviceProbe = "device.probe";
    public const string DeviceProbeAck = "device.probe.ack";

    public const string DeviceStatus = "device.status";
    public const string DeviceCommand = "device.command";
    public const string DeviceCommandResult = "device.command.result";
    public const string DeviceAppsList = "device.apps.list";

    public const string NotificationPosted = "notification.posted";
    public const string NotificationRemoved = "notification.removed";
    public const string NotificationSnapshot = "notification.snapshot";
    public const string NotificationDismiss = "notification.dismiss";
    public const string NotificationReply = "notification.reply";
    public const string NotificationReplyResult = "notification.reply.result";

    public const string CallState = "call.state";
    public const string CallHistorySync = "call.history.sync";
    public const string CallCommand = "call.command";
    public const string CallCommandResult = "call.command.result";

    public const string ContactsSyncRequest = "contacts.sync.request";
    public const string ContactsSyncBatch = "contacts.sync.batch";
    public const string SmsThreadsRequest = "sms.threads.request";
    public const string SmsThreadsBatch = "sms.threads.batch";
    public const string SmsMessagesRequest = "sms.messages.request";
    public const string SmsMessagesBatch = "sms.messages.batch";
    public const string SmsReceived = "sms.received";
    public const string SmsSend = "sms.send";
    public const string SmsSendResult = "sms.send.result";

    public const string ClipboardPush = "clipboard.push";

    public const string GalleryListRequest = "gallery.list.request";
    public const string GalleryListResponse = "gallery.list.response";
    public const string GalleryThumbnailRequest = "gallery.thumbnail.request";
    public const string GalleryThumbnailResponse = "gallery.thumbnail.response";
    public const string GalleryDownloadRequest = "gallery.download.request";

    public const string MediaSessionState = "media.session.state";
    public const string MediaSessionCommand = "media.session.command";

    public const string FsListRequest = "fs.list.request";
    public const string FsListResponse = "fs.list.response";
    public const string TransferOffer = "transfer.offer";
    public const string TransferAccept = "transfer.accept";
    public const string TransferReject = "transfer.reject";
    public const string TransferControl = "transfer.control";
    public const string TransferComplete = "transfer.complete";
}

public sealed record DiscoveryBeaconPayload(
    string Schema,
    string DeviceId,
    string DeviceName,
    DevicePlatform Platform,
    string Manufacturer,
    string Model,
    string OsVersion,
    int ApiLevel,
    int ControlPort,
    int TransferPort,
    string CertFingerprint,
    long Timestamp,
    bool ReverseConnectRequested = false,
    string? TargetDeviceId = null);

public sealed record QrPairingPayload(
    string Proto,
    string DeviceId,
    string DeviceName,
    List<string> Endpoints,
    string CertFp,
    string Token,
    long Exp);

public sealed record PairRequestPayload(
    string DeviceId,
    string DeviceName,
    DevicePlatform Platform,
    string Manufacturer,
    string Model,
    string OsVersion,
    int ApiLevel,
    string CertFingerprint,
    string ClientNonce,
    string? QrTokenProof,
    DeviceCapabilities Capabilities,
    int TransferPort = ProtocolConstants.TransferTlsPort);

public sealed record PairChallengePayload(
    string ServerDeviceId,
    string ServerDeviceName,
    string ServerCertFingerprint,
    string ServerNonce,
    bool QrTokenAccepted,
    int ServerTransferPort = ProtocolConstants.TransferTlsPort,
    string? ReverseQrTokenProof = null,
    bool? SasAscii = null);

public sealed record PairConfirmPayload(
    string SasConfirmationHmac,
    bool Approved);

public sealed record SessionHelloPayload(
    string DeviceId,
    string DeviceName,
    DevicePlatform Platform,
    string Manufacturer,
    string Model,
    string OsVersion,
    int ApiLevel,
    int TransferPort,
    DeviceCapabilities Capabilities);

public sealed record PingPongPayload(long SentUnixMs);

public sealed record DeviceCommandPayload(
    string Command,
    string? Argument = null,
    int? NumericValue = null,
    bool? BoolValue = null);

public sealed record CommandResultPayload(
    string Command,
    bool Success,
    string Message,
    string? ExtraJson = null);

public sealed record NotificationDismissPayload(
    string? NotificationKey,
    bool DismissAll = false);

public sealed record NotificationReplyPayload(
    string NotificationKey,
    string ReplyText);

public sealed record CallCommandPayload(
    string Action,
    string? PhoneNumber = null,
    string? CallId = null,
    bool? BoolState = null,
    int? Volume = null);

public sealed record SmsMessagesRequestPayload(string ThreadId, int Limit = 100);
public sealed record SmsSendPayload(string Address, string Body, string? ThreadId = null);

public sealed record FsListRequestPayload(string RootCategory, string RelativePath = "");
public sealed record FsListResponsePayload(string RootCategory, string RelativePath, List<RemoteStorageEntry> Entries);

public sealed record TransferOfferPayload(
    string TransferId,
    string BatchId,
    string FileName,
    string RelativePath,
    long SizeBytes,
    string Sha256,
    string MimeType,
    long ResumeOffsetBytes = 0);

public sealed record TransferDecisionPayload(
    string TransferId,
    bool Accepted,
    long ResumeOffsetBytes = 0,
    string? Reason = null);

public sealed record BinaryStreamHeader(
    string TransferId,
    long OffsetBytes,
    long LengthBytes,
    string Direction = "push");

public sealed record BinaryStreamReadyAck(
    string Status,
    long ResumeOffsetBytes,
    string? Error = null);

public sealed record GalleryListRequestPayload(int Offset = 0, int Limit = 80, string Filter = "all");
public sealed record GalleryThumbnailRequestPayload(string MediaId, int MaxDimension = 320);
public sealed record GalleryThumbnailResponsePayload(string MediaId, string? JpegBase64);
public sealed record GalleryDownloadRequestPayload(string MediaId);
