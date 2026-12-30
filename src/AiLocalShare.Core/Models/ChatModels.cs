namespace AiLocalShare.Core.Models;

public enum ChatMessageKind
{
    Text,
    Image,
    File,
    Voice,
    System
}

public enum MessageDeliveryState
{
    Sending,
    Sent,
    Delivered,
    Failed
}

public enum TransferState
{
    Queued,
    Negotiating,
    Transferring,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public sealed class MessageReaction
{
    public string ReactorDeviceId { get; set; } = string.Empty;
    public string Emoji { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class ChatMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string PeerDeviceId { get; set; }
    public bool IsOutgoing { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public ChatMessageKind Kind { get; set; } = ChatMessageKind.Text;
    public string Text { get; set; } = string.Empty;
    public MessageDeliveryState DeliveryState { get; set; } = MessageDeliveryState.Sent;
    public bool IsRecalled { get; set; }
    public DateTime? RecalledUtc { get; set; }
    public DateTime? EditedUtc { get; set; }
    public bool IsPinned { get; set; }
    public DateTime? PinnedUtc { get; set; }
    public List<MessageReaction> Reactions { get; set; } = [];

    // Optional reply/quote snapshot (Teams-style quote card inside bubble)
    public string? ReplyToMessageId { get; set; }
    public string? ReplyToSenderName { get; set; }
    public string? ReplyToPreview { get; set; }
    public DateTime? ReplyToTimestampUtc { get; set; }
    public ChatMessageKind? ReplyToKind { get; set; }

    // Optional voice message metadata (AAC .m4a)
    public double? VoiceDurationSeconds { get; set; }
    public string? VoiceWaveformJson { get; set; }

    // Optional file/image attachment metadata
    public string? TransferId { get; set; }
    public string? BatchId { get; set; }
    public string? FileName { get; set; }
    public string? RelativePath { get; set; }
    public string? RootFolderName { get; set; }
    public long FileSize { get; set; }
    public string? LocalFilePath { get; set; }
    public TransferState? TransferState { get; set; }
    public double ProgressPercent { get; set; }
    public double BytesPerSecond { get; set; }
    public string? TransferError { get; set; }
}

public sealed class FileTransferItem
{
    public required string TransferId { get; init; }
    public string? BatchId { get; init; }
    public required string PeerDeviceId { get; init; }
    public string PeerName { get; set; } = string.Empty;
    public bool IsOutgoing { get; init; }
    public required string FileName { get; init; }
    public string RelativePath { get; init; } = string.Empty;
    public string? RootFolderName { get; init; }
    public long TotalBytes { get; init; }
    public long TransferredBytes { get; set; }
    public double BytesPerSecond { get; set; }
    public double EtaSeconds { get; set; }
    public string? Sha256 { get; set; }
    public string LocalPath { get; set; } = string.Empty;
    public TransferState State { get; set; } = TransferState.Queued;
    public string? ErrorMessage { get; set; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public bool IsImage { get; init; }
    public bool IsVoiceMessage { get; init; }
    public double? VoiceDurationSeconds { get; init; }
    public string? VoiceWaveformJson { get; init; }
}

public sealed class DiagnosticEvent
{
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public string Category { get; init; } = "NET";
    public string Message { get; init; } = string.Empty;
    public string FormattedLine => $"{TimestampUtc.ToLocalTime():HH:mm:ss} [{Category}] {Message}";
}
