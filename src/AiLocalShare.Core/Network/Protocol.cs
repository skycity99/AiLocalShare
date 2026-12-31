using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiLocalShare.Core.Network;

public enum FrameType : byte
{
    Hello = 1,
    HelloAck = 2,
    Ping = 3,
    Pong = 4,
    DisconnectNotice = 5,
    TextMessage = 10,
    MessageAck = 11,
    Typing = 12,
    MessageRecall = 13,
    MessageRecallAck = 14,
    MessageReaction = 15,
    MessageReactionAck = 16,
    MessageEdit = 17,
    MessageEditAck = 18,
    FileOffer = 20,
    FileAccept = 21,
    FileReject = 22,
    FileChunk = 23,
    FileDone = 24,
    FileCancel = 25,
    FileDoneAck = 26,
    FilePause = 27,
    FileResume = 28,
    TrustPrompt = 30,
    TrustResponse = 31,
    WhiteboardOp = 40,
    WhiteboardSyncReq = 41,
    WhiteboardSyncSnapshot = 42,
    WhiteboardCursor = 43,
    WhiteboardAsset = 44,
    CallInvite = 50,
    CallAccept = 51,
    CallReject = 52,
    CallHangup = 53,
    CallMediaState = 54,
    CallConfigUpdate = 55,
    CallKeyframeReq = 56,
    CallAnnotateOp = 57,
    CallAnnotateClear = 58,
    GameInvite = 60,
    GameAccept = 61,
    GameReject = 62,
    GameStart = 63,
    GameStateSync = 64,
    GameAttack = 65,
    GameEvent = 66,
    GameRematch = 67,
    GameLeave = 68,
    GameRoomUpdate = 69,
    MessagePin = 70,
    MessagePinAck = 71,
    ErrorNotice = 99
}

[Flags]
public enum FrameFlags : byte
{
    None = 0,
    Encrypted = 1 << 0,
    HighPriority = 1 << 1
}

public sealed record ProtocolFrame(FrameType Type, FrameFlags Flags, byte[] Payload);

public static class FrameCodec
{
    public const byte Magic0 = (byte)'A';
    public const byte Magic1 = (byte)'L';
    public const int HeaderSize = 8; // Magic(2) + Type(1) + Flags(1) + Length(4)
    public const int MaxPayloadSize = 16 * 1024 * 1024; // 16 MB safety cap

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] SerializeFrame(FrameType type, FrameFlags flags, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[HeaderSize + payload.Length];
        buffer[0] = Magic0;
        buffer[1] = Magic1;
        buffer[2] = (byte)type;
        buffer[3] = (byte)flags;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(4, 4), payload.Length);
        payload.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    public static byte[] SerializeJson<T>(T value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    public static T? DeserializeJson<T>(ReadOnlySpan<byte> utf8) =>
        JsonSerializer.Deserialize<T>(utf8, JsonOptions);

    public static async Task<ProtocolFrame?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        int read = await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
        if (read == 0)
            return null; // Clean EOF
        if (read < HeaderSize)
            throw new EndOfStreamException("Incomplete frame header.");

        if (header[0] != Magic0 || header[1] != Magic1)
            throw new InvalidDataException($"Invalid frame magic: {header[0]:X2} {header[1]:X2}");

        var type = (FrameType)header[2];
        var flags = (FrameFlags)header[3];
        int length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        if (length < 0 || length > MaxPayloadSize)
            throw new InvalidDataException($"Invalid frame payload length: {length}");

        var payload = new byte[length];
        if (length > 0)
        {
            int bodyRead = await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
            if (bodyRead < length)
                throw new EndOfStreamException("Incomplete frame payload.");
        }

        return new ProtocolFrame(type, flags, payload);
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (n == 0)
                return total;
            total += n;
        }
        return total;
    }
}

public sealed class DiscoveryPacket
{
    public string Magic { get; set; } = "AILS_DISC_V1";
    public string PacketType { get; set; } = "ANNOUNCE"; // ANNOUNCE | BYE | REV_TCP_REQ | UDP_PUNCH_REQ | DISCONNECT_NOTICE | PATH_PROBE | PATH_PROBE_ACK
    public string DeviceId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public int TcpPort { get; set; }
    public int UdpTransportPort { get; set; }
    public int MediaUdpPort { get; set; }
    public int MediaTcpPort { get; set; }
    public bool SupportsEncryption { get; set; } = true;
    public bool PrefersEncryption { get; set; } = true;
    public string? TargetDeviceId { get; set; }
    public int TargetTcpPort { get; set; }
    public int TargetUdpPort { get; set; }
    public string? DeliveryMode { get; set; } // LIMITED_BCAST | DIRECTED_BCAST | MULTICAST | UNICAST
    public string? ProbeId { get; set; }
    public string? ReceivedDeliveryMode { get; set; } // Echoed by PATH_PROBE_ACK
    public long TimestampUnixMs { get; set; }
}

public sealed class HelloPayload
{
    public string DeviceId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public int TcpPort { get; set; }
    public int UdpTransportPort { get; set; }
    public int MediaUdpPort { get; set; }
    public int MediaTcpPort { get; set; }
    public bool SupportsEncryption { get; set; } = true;
    public bool EnableEncryption { get; set; } = true;
    public string SessionSalt { get; set; } = string.Empty;
    public string? PublicKeySpkiBase64 { get; set; }
    public string? IdentityPublicKeySpkiBase64 { get; set; }
    public string? EphemeralKeySignatureBase64 { get; set; }
    public string? PairingPin { get; set; }
}

public sealed class TextMessagePayload
{
    public string MessageId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public long TimestampUnixMs { get; set; }
    public string? ReplyToMessageId { get; set; }
    public string? ReplyToSenderName { get; set; }
    public string? ReplyToPreview { get; set; }
    public long? ReplyToTimestampUnixMs { get; set; }
    public string? ReplyToKind { get; set; }
}

public sealed class MessageEditPayload
{
    public string MessageId { get; set; } = string.Empty;
    public string NewText { get; set; } = string.Empty;
    public long EditedUnixMs { get; set; }
}

public sealed class MessageEditAckPayload
{
    public string MessageId { get; set; } = string.Empty;
    public long EditedUnixMs { get; set; }
}

public sealed class MessagePinPayload
{
    public string MessageId { get; set; } = string.Empty;
    public bool IsPinned { get; set; }
    public long PinnedUnixMs { get; set; }
}

public sealed class MessagePinAckPayload
{
    public string MessageId { get; set; } = string.Empty;
    public long PinnedUnixMs { get; set; }
}

public sealed class MessageAckPayload
{
    public string MessageId { get; set; } = string.Empty;
}

public sealed class MessageRecallPayload
{
    public string MessageId { get; set; } = string.Empty;
    public string? TransferId { get; set; }
    public long RecalledUnixMs { get; set; }
}

public sealed class MessageRecallAckPayload
{
    public string MessageId { get; set; } = string.Empty;
}

public sealed class MessageReactionPayload
{
    public string MessageId { get; set; } = string.Empty;
    public string ReactorDeviceId { get; set; } = string.Empty;
    public string? Emoji { get; set; } // null or empty = remove reaction
    public long UpdatedUnixMs { get; set; }
}

public sealed class MessageReactionAckPayload
{
    public string MessageId { get; set; } = string.Empty;
    public string ReactorDeviceId { get; set; } = string.Empty;
    public long UpdatedUnixMs { get; set; }
}

public sealed class TypingPayload
{
    public bool IsTyping { get; set; }
}

public sealed class FileOfferPayload
{
    public string TransferId { get; set; } = string.Empty;
    public string? BatchId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string? RootFolderName { get; set; }
    public long FileSize { get; set; }
    public string? Sha256 { get; set; }
    public bool IsImage { get; set; }
    public bool IsVoiceMessage { get; set; }
    public double? VoiceDurationSeconds { get; set; }
    public string? VoiceWaveformJson { get; set; }
    public int ChunkSize { get; set; } = 65536;
}

public sealed class FileAcceptPayload
{
    public string TransferId { get; set; } = string.Empty;
    public long ResumeOffset { get; set; }
}

public sealed class FileRejectPayload
{
    public string TransferId { get; set; } = string.Empty;
    public string Reason { get; set; } = "Rejected";
}

public sealed class FileDonePayload
{
    public string TransferId { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long TotalBytes { get; set; }
}

public sealed class FileDoneAckPayload
{
    public string TransferId { get; set; } = string.Empty;
    public bool Verified { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class FileCancelPayload
{
    public string TransferId { get; set; } = string.Empty;
    public string Reason { get; set; } = "Cancelled";
}

public sealed class FilePausePayload
{
    public string TransferId { get; set; } = string.Empty;
    public string Reason { get; set; } = "Paused";
}

public sealed class FileResumePayload
{
    public string TransferId { get; set; } = string.Empty;
    public long ResumeOffset { get; set; }
}

public sealed class ErrorNoticePayload
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class WhiteboardCursorPayload
{
    public double X { get; set; }
    public double Y { get; set; }
    public bool IsVisible { get; set; }
    public bool IsLaser { get; set; }
    public string ColorHex { get; set; } = "#EF4444";
    public string? ActiveStrokeId { get; set; }
}

public sealed class WhiteboardAssetPayload
{
    public string AssetId { get; set; } = string.Empty;
    public string MimeType { get; set; } = "image/png";
    public string Base64Data { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class CallInvitePayload
{
    public string CallId { get; set; } = string.Empty;
    public bool VideoEnabled { get; set; } = true;
    public bool AudioEnabled { get; set; } = true;
    public string Transport { get; set; } = "Udp";
    public string VideoCodec { get; set; } = "H264";
    public string AudioCodec { get; set; } = "Opus";
    public int VideoBitrateKbps { get; set; } = 2500;
    public int AudioBitrateKbps { get; set; } = 64;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    public int MediaUdpPort { get; set; }
    public int MediaTcpPort { get; set; }
    public List<string> SupportedVideoCodecs { get; set; } = [];
    public List<string> SupportedAudioCodecs { get; set; } = [];
}

public sealed class CallAcceptPayload
{
    public string CallId { get; set; } = string.Empty;
    public bool VideoEnabled { get; set; } = true;
    public bool AudioEnabled { get; set; } = true;
    public string Transport { get; set; } = "Udp";
    public string VideoCodec { get; set; } = "H264";
    public string AudioCodec { get; set; } = "Opus";
    public int VideoBitrateKbps { get; set; } = 2500;
    public int AudioBitrateKbps { get; set; } = 64;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    public int MediaUdpPort { get; set; }
    public int MediaTcpPort { get; set; }
}

public sealed class CallRejectPayload
{
    public string CallId { get; set; } = string.Empty;
    public string Reason { get; set; } = "Rejected";
}

public sealed class CallHangupPayload
{
    public string CallId { get; set; } = string.Empty;
    public string Reason { get; set; } = "Ended";
}

public sealed class CallMediaStatePayload
{
    public string CallId { get; set; } = string.Empty;
    public bool MicMuted { get; set; }
    public bool CameraEnabled { get; set; }
    public bool ScreenSharing { get; set; }
    public bool SystemAudioEnabled { get; set; }
    public bool CameraPipOverlayEnabled { get; set; }
    public bool ScreenAnnotateEnabled { get; set; }
}

public sealed class CallAnnotateOpPayload
{
    public string CallId { get; set; } = string.Empty;
    public string OpType { get; set; } = "Stroke"; // Stroke | Cursor | Undo | Preview
    public string? AuthorDeviceId { get; set; }
    public string? ElementId { get; set; }
    public string? Kind { get; set; } // Pen | Highlighter | Arrow | Rect | Callout | Laser
    public string ColorHex { get; set; } = "#EF4444";
    public double StrokeWidth { get; set; } = 4.0;
    public double Opacity { get; set; } = 1.0;
    public int CalloutNumber { get; set; } = 1;
    // Normalized [0..1] coordinates relative to the shared screen/window frame
    public List<double>? PointsXy { get; set; }
    public double CursorX { get; set; }
    public double CursorY { get; set; }
    public bool CursorVisible { get; set; }
    public long TimestampUnixMs { get; set; }
}

public sealed class CallAnnotateClearPayload
{
    public string CallId { get; set; } = string.Empty;
}

public sealed class CallConfigUpdatePayload
{
    public string CallId { get; set; } = string.Empty;
    public string Transport { get; set; } = "Udp";
    public string VideoCodec { get; set; } = "H264";
    public string AudioCodec { get; set; } = "Opus";
    public int VideoBitrateKbps { get; set; } = 2500;
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
}

public sealed class CallKeyframeReqPayload
{
    public string CallId { get; set; } = string.Empty;
}

public sealed class GameRoomSlot
{
    public int GlobalSlot { get; set; }
    public string? DeviceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool IsAi { get; set; }
    public int AiDifficulty { get; set; } = 1; // TetrisAiDifficulty
    public string State { get; set; } = "Empty"; // "Empty" | "Invited" | "Ready" | "Declined" | "Left" | "KO"
    public int Rank { get; set; }
}

public sealed class GameRoomUpdatePayload
{
    public string RoomId { get; set; } = string.Empty;
    public string MatchId { get; set; } = string.Empty;
    public string GameKind { get; set; } = "Tetris";
    public string HostDeviceId { get; set; } = string.Empty;
    public int BoardWidth { get; set; } = 10;
    public int BoardHeight { get; set; } = 20;
    public int StartLevel { get; set; } = 1;
    public bool EnableAttacks { get; set; } = true;
    public int AttackTargetMode { get; set; }
    public int GarbageMode { get; set; }
    public List<GameRoomSlot> Slots { get; set; } = [];
    public string? ExtraJson { get; set; }
}

public sealed class GameInvitePayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public string? HostDeviceId { get; set; }
    public int GlobalSlot { get; set; } = 1;
    public string GameKind { get; set; } = "Tetris";
    public int BoardWidth { get; set; } = 10;
    public int BoardHeight { get; set; } = 20;
    public int StartLevel { get; set; } = 1;
    public int Seed { get; set; }
    public int RngMode { get; set; }
    public bool EnableSkillsAndZone { get; set; } = true;
    public bool EnableSpecialBlocks { get; set; } = true;
    public bool EnableCascadeGravity { get; set; }
    public bool EnablePartialClear { get; set; }
    public int MaxShiftCharges { get; set; } = 3;
    public bool EnableAttacks { get; set; } = true;
    public int AttackTargetMode { get; set; }
    public int GarbageMode { get; set; }
    public List<GameRoomSlot>? Slots { get; set; }
    public string? ExtraJson { get; set; }
}

public sealed class GameAcceptPayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public int GlobalSlot { get; set; } = 1;
    public string GameKind { get; set; } = "Tetris";
    public int BoardWidth { get; set; } = 10;
    public int BoardHeight { get; set; } = 20;
    public int StartLevel { get; set; } = 1;
    public int Seed { get; set; }
}

public sealed class GameRejectPayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public int GlobalSlot { get; set; }
    public string Reason { get; set; } = "Declined";
}

public sealed class GameStartPayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public string? HostDeviceId { get; set; }
    public string GameKind { get; set; } = "Tetris";
    public int BoardWidth { get; set; } = 10;
    public int BoardHeight { get; set; } = 20;
    public int StartLevel { get; set; } = 1;
    public int Seed { get; set; }
    public long StartUnixMs { get; set; }
    public int RngMode { get; set; }
    public bool EnableSkillsAndZone { get; set; } = true;
    public bool EnableSpecialBlocks { get; set; } = true;
    public bool EnableCascadeGravity { get; set; }
    public bool EnablePartialClear { get; set; }
    public int MaxShiftCharges { get; set; } = 3;
    public bool EnableAttacks { get; set; } = true;
    public int AttackTargetMode { get; set; }
    public int GarbageMode { get; set; }
    public List<GameRoomSlot>? Slots { get; set; }
    public string? ExtraJson { get; set; }
}

public sealed class GameStateSyncPayload
{
    public string MatchId { get; set; } = string.Empty;
    public uint Seq { get; set; }
    public byte SlotIndex { get; set; }
    public bool BoardChanged { get; set; } = true;
    public float FallProgress { get; set; }
    public float GravityIntervalMs { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? CellsBase64 { get; set; }
    public string? SpecialCellsBase64 { get; set; }
    public int ActiveKind { get; set; }
    public int ActiveRotation { get; set; }
    public int ActiveX { get; set; }
    public int ActiveY { get; set; }
    public int GhostY { get; set; }
    public int ActiveSpecialKind { get; set; }
    public int ActiveSpecialCellIndex { get; set; } = -1;
    public int HoldKind { get; set; }
    public int Score { get; set; }
    public int Lines { get; set; }
    public int Level { get; set; }
    public int Combo { get; set; }
    public int PendingGarbage { get; set; }
    public int Energy { get; set; }
    public bool ShiftAvailable { get; set; } = true;
    public int ShiftsRemaining { get; set; } = 3;
    public bool IsZoneActive { get; set; }
    public double ZoneTimeRemainingSec { get; set; }
    public int ZoneBankedLines { get; set; }
    public bool IsBackToBack { get; set; }
    public double SpeedSpikeSec { get; set; }
    public double BlindNextSec { get; set; }
    public double HoldLockedSec { get; set; }
    public bool IsGameOver { get; set; }
    public string? ExtraJson { get; set; }
}

public sealed class GameAttackPayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? AttackId { get; set; }
    public byte FromSlot { get; set; }
    public byte TargetSlot { get; set; } = 255; // 255 = legacy 1v1 unspecified, 0..3 = authoritative target global slot
    public int Lines { get; set; }
    public int AccentColorId { get; set; }
    public int Combo { get; set; }
}

public sealed class GameEventPayload
{
    public string MatchId { get; set; } = string.Empty;
    public byte SlotIndex { get; set; }
    public int Rank { get; set; }
    public string? TargetDeviceId { get; set; }
    public string EventType { get; set; } = string.Empty; // "GameOver" | "LineClear" | "GarbageApplied" | "Shift" | "Skill" | "Zone" | "KO"
    public int Value { get; set; }
    public double DurationSec { get; set; }
    public string? JsonData { get; set; }
    public int FinalScore { get; set; }
    public int FinalLines { get; set; }
}

public sealed class GameRematchPayload
{
    public string MatchId { get; set; } = string.Empty;
    public string NewMatchId { get; set; } = string.Empty;
    public int Seed { get; set; }
    public int BoardWidth { get; set; } = 10;
    public int StartLevel { get; set; } = 1;
    public bool IsAccept { get; set; }
    public string? ExtraJson { get; set; }
}

public sealed class GameLeavePayload
{
    public string MatchId { get; set; } = string.Empty;
    public string? RoomId { get; set; }
    public byte SlotIndex { get; set; }
    public string Reason { get; set; } = "Left";
}

public static class FileChunkCodec
{
    // [16B TransferId UTF-8/32B hex][8B Offset][raw data...]
    // Using 32-byte ASCII hex of GUID (N format) + 8-byte int64 offset = 40 bytes fixed header
    public const int HeaderSize = 40;

    public static byte[] Encode(string transferId, long offset, ReadOnlySpan<byte> data)
    {
        var idNormalized = transferId.Length >= 32
            ? transferId[..32]
            : transferId.PadRight(32, '\0');

        var buffer = new byte[HeaderSize + data.Length];
        Encoding.ASCII.GetBytes(idNormalized, buffer.AsSpan(0, 32));
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(32, 8), offset);
        data.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    public static (string TransferId, long Offset, ReadOnlyMemory<byte> Data) Decode(byte[] payload)
    {
        if (payload.Length < HeaderSize)
            throw new InvalidDataException("FileChunk payload too short.");

        string id = Encoding.ASCII.GetString(payload, 0, 32).TrimEnd('\0');
        long offset = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(32, 8));
        return (id, offset, payload.AsMemory(HeaderSize));
    }
}
