using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Models;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;

namespace AiLocalShare.App.ViewModels;

public static class FormatHelpers
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F2} MB";
        return $"{mb / 1024.0:F2} GB";
    }

    public static string FormatSpeed(double bytesPerSec) =>
        bytesPerSec <= 0 ? "" : $"{FormatBytes((long)bytesPerSec)}/s";

    public static string GetInitials(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var parts = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        return name.Length >= 2
            ? name[..2].ToUpperInvariant()
            : name.ToUpperInvariant();
    }

    public static string TransportLabel(TransportMode mode, string? broadcastPath = null) => mode switch
    {
        TransportMode.TcpOutbound => LocalizationService.Instance["Transport.TcpOutbound"],
        TransportMode.TcpInbound => LocalizationService.Instance["Transport.TcpInbound"],
        TransportMode.UdpReliable => LocalizationService.Instance["Transport.UdpReliable"],
        TransportMode.UdpBroadcast => string.IsNullOrWhiteSpace(broadcastPath)
            ? LocalizationService.Instance["Transport.UdpBroadcast"]
            : $"{LocalizationService.Instance["Transport.UdpBroadcast"]} ({broadcastPath})",
        TransportMode.Connecting => LocalizationService.Instance["Transport.Connecting"],
        _ => LocalizationService.Instance["Transport.Disconnected"]
    };

    public static (string Label, WpfBrush BadgeBrush) GetFileBadge(string? fileName, bool isFolderBatch)
    {
        if (isFolderBatch)
            return ("DIR", MakeFrozenBrush(217, 119, 6));

        string ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => ("PDF", MakeFrozenBrush(220, 38, 38)),
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => ("ZIP", MakeFrozenBrush(124, 58, 237)),
            ".doc" or ".docx" or ".txt" or ".md" or ".rtf" => ("DOC", MakeFrozenBrush(37, 99, 235)),
            ".xls" or ".xlsx" or ".csv" => ("XLS", MakeFrozenBrush(22, 163, 74)),
            ".ppt" or ".pptx" => ("PPT", MakeFrozenBrush(234, 88, 12)),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" => ("IMG", MakeFrozenBrush(14, 165, 233)),
            ".cs" or ".py" or ".js" or ".ts" or ".json" or ".xml" or ".xaml" or ".cpp" or ".java" => ("CODE", MakeFrozenBrush(13, 148, 136)),
            ".exe" or ".msi" or ".bat" or ".ps1" => ("APP", MakeFrozenBrush(190, 24, 93)),
            _ => ("FILE", MakeFrozenBrush(100, 116, 139))
        };
    }

    private static SolidColorBrush MakeFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class PeerViewModel : ObservableObject
{
    public PeerInfo Model { get; private set; }

    private bool _isSelectedForBroadcast;
    public bool IsSelectedForBroadcast
    {
        get => _isSelectedForBroadcast;
        set => SetProperty(ref _isSelectedForBroadcast, value);
    }

    private string _lastMessagePreview = string.Empty;
    public string LastMessagePreview
    {
        get => _lastMessagePreview;
        set => SetProperty(ref _lastMessagePreview, value);
    }

    private string _lastMessageTimeText = string.Empty;
    public string LastMessageTimeText
    {
        get => _lastMessageTimeText;
        set => SetProperty(ref _lastMessageTimeText, value);
    }

    private ChatMessage? _lastMessage;

    public PeerViewModel(PeerInfo model)
    {
        Model = model;
    }

    public void UpdateLastMessage(ChatMessage? msg)
    {
        _lastMessage = msg;
        if (msg is null)
        {
            LastMessagePreview = string.Empty;
            LastMessageTimeText = string.Empty;
            return;
        }

        string prefix = msg.IsOutgoing ? LocalizationService.Instance["Peer.YouPrefix"] : "";
        if (msg.IsRecalled)
        {
            LastMessagePreview = $"{prefix}{LocalizationService.Instance["Peer.RecalledPreview"]}";
            LastMessageTimeText = msg.TimestampUtc.ToLocalTime().ToString("HH:mm");
            return;
        }

        LastMessagePreview = msg.Kind == ChatMessageKind.Text
            ? $"{prefix}{msg.Text.Replace('\r', ' ').Replace('\n', ' ')}"
            : $"{prefix}📎 {msg.FileName}";
        LastMessageTimeText = msg.TimestampUtc.ToLocalTime().ToString("HH:mm");
    }

    public void RefreshLocalization()
    {
        UpdateLastMessage(_lastMessage);
        OnPropertyChanged(string.Empty);
    }

    public void UpdateFrom(PeerInfo model)
    {
        Model = model;
        OnPropertyChanged(string.Empty);
    }

    public string DeviceId => Model.DeviceId;
    public string MachineName => Model.MachineName;
    public string EffectiveName => Model.EffectiveName;
    public bool CanRemoveOffline => !Model.IsOnline && !IsConnected;
    public string Initials => FormatHelpers.GetInitials(EffectiveName);
    public string IpAddress => string.IsNullOrWhiteSpace(Model.IpAddress) ? LocalizationService.Instance["Peer.UnknownIp"] : Model.IpAddress;
    public string Subtitle => Model.IsTyping
        ? LocalizationService.Instance["Peer.Typing"]
        : $"{IpAddress} · {TransportLabel}";

    public bool IsOnline => Model.IsOnline;
    public bool IsPinned => Model.IsPinned;
    public int UnreadCount => Model.UnreadCount;
    public bool IsEncrypted => Model.IsEncrypted;
    public string CipherName => Model.CipherName;
    public string SafetyCode => Model.SafetyCode ?? string.Empty;
    public bool HasSafetyCode => Model.IsEncrypted && !string.IsNullOrWhiteSpace(Model.SafetyCode);
    public string RemoteIdentityFingerprint => Model.RemoteIdentityFingerprint ?? "-";
    public IdentityTrustState TrustState => Model.TrustState;
    public bool IsTrustVerified => Model.TrustState == IdentityTrustState.Verified;
    public bool IsIdentityChanged => Model.TrustState == IdentityTrustState.IdentityChanged;
    public bool ShowTrustBanner => Model.IsEncrypted && IsConnected &&
        Model.TrustState is IdentityTrustState.UnverifiedNew or IdentityTrustState.IdentityChanged;
    public bool CanTrustCurrentIdentity => Model.IsEncrypted && IsConnected &&
        !string.IsNullOrWhiteSpace(Model.RemoteIdentityFingerprint) &&
        Model.TrustState != IdentityTrustState.Verified;
    public string TrustStateLabel => Model.TrustState switch
    {
        IdentityTrustState.Verified => LocalizationService.Instance["Security.TrustVerified"],
        IdentityTrustState.TrustedTofu => LocalizationService.Instance["Security.TrustTofu"],
        IdentityTrustState.UnverifiedNew => LocalizationService.Instance["Security.TrustUnverified"],
        IdentityTrustState.IdentityChanged => LocalizationService.Instance["Security.TrustChanged"],
        _ => LocalizationService.Instance["Security.TrustUnknown"]
    };
    public WpfBrush TrustStateBrush => Model.TrustState switch
    {
        IdentityTrustState.Verified => FrozenGreen,
        IdentityTrustState.TrustedTofu => FrozenAmber,
        IdentityTrustState.IdentityChanged => FrozenRed,
        IdentityTrustState.UnverifiedNew => FrozenAmber,
        _ => FrozenGray
    };
    public string TrustBannerText => Model.TrustState == IdentityTrustState.IdentityChanged
        ? LocalizationService.Instance.Format("Security.ChangedBanner", Model.SafetyCode ?? "-", Model.RemoteIdentityFingerprint ?? "-")
        : LocalizationService.Instance.Format("Security.VerifyBanner", Model.SafetyCode ?? "-", Model.RemoteIdentityFingerprint ?? "-");
    public WpfBrush TrustBannerBrush => Model.TrustState == IdentityTrustState.IdentityChanged ? FrozenRed : FrozenAmber;
    private static readonly SolidColorBrush FrozenRed = MakeColorBrush(239, 68, 68);
    public TransportMode TransportMode => Model.TransportMode;
    public string TransportLabel => FormatHelpers.TransportLabel(Model.TransportMode, Model.BroadcastPath);
    public string RttLabel => Model.RttMs >= 0 ? $"{Model.RttMs} ms" : "-";
    public string LastHeartbeatLabel => Model.LastHeartbeatUtc.HasValue
        ? Model.LastHeartbeatUtc.Value.ToLocalTime().ToString("HH:mm:ss")
        : "-";
    public string RudpTelemetryText => Model.TransportMode switch
    {
        TransportMode.UdpReliable => LocalizationService.Instance.Format("Peer.RudpTelemetry", Model.RudpCwnd, Model.RudpRtoMs, Model.PacketsSent, Model.PacketsRetransmitted, Model.EstimatedLossPercent),
        TransportMode.UdpBroadcast => LocalizationService.Instance.Format("Peer.BroadcastRudpTelemetry", Model.BroadcastPath ?? "AUTO", Model.RudpCwnd, Model.RudpRtoMs, Model.PacketsSent, Model.PacketsRetransmitted, Model.EstimatedLossPercent),
        _ => LocalizationService.Instance["Peer.TcpTelemetry"]
    };
    public string? LastError => Model.LastError;
    public bool IsConnected => Model.TransportMode is TransportMode.TcpOutbound or TransportMode.TcpInbound or TransportMode.UdpReliable or TransportMode.UdpBroadcast;
    public bool IsConnecting => Model.TransportMode == TransportMode.Connecting;
    public bool IsDisconnected => Model.TransportMode == TransportMode.Disconnected;
    public bool IsManuallyDisconnected => Model.IsManuallyDisconnected;
    public bool IsUdpFallback => Model.TransportMode is TransportMode.UdpReliable or TransportMode.UdpBroadcast;

    public string ConnectionStateLabel => Model.TransportMode switch
    {
        TransportMode.TcpOutbound or TransportMode.TcpInbound or TransportMode.UdpReliable or TransportMode.UdpBroadcast => LocalizationService.Instance["Peer.StateConnected"],
        TransportMode.Connecting => LocalizationService.Instance["Peer.StateConnecting"],
        _ => LocalizationService.Instance["Peer.StateDisconnected"]
    };

    public WpfBrush ConnectionStateBrush => Model.TransportMode switch
    {
        TransportMode.TcpOutbound or TransportMode.TcpInbound or TransportMode.UdpReliable or TransportMode.UdpBroadcast => FrozenGreen,
        TransportMode.Connecting => FrozenAmber,
        _ => FrozenGray
    };

    private static readonly SolidColorBrush FrozenGreen = MakeColorBrush(34, 197, 94);
    private static readonly SolidColorBrush FrozenAmber = MakeColorBrush(245, 158, 11);
    private static readonly SolidColorBrush FrozenGray = MakeColorBrush(118, 124, 139);

    private static SolidColorBrush MakeColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class ReactionPillViewModel
{
    public required string Emoji { get; init; }
    public required int Count { get; init; }
    public bool ShowCount => Count > 1;
    public required bool IsMine { get; init; }
    public required string ToolTipText { get; init; }
    public required ChatMessageViewModel ParentMessage { get; init; }
    public BitmapSource ColorIcon => Views.ColorEmojiRenderer.Render(Emoji, 32);
}

public sealed class ChatMessageViewModel : ObservableObject
{
    public ChatMessage Model { get; }
    private readonly string _selfDeviceId;
    private readonly Func<string, string>? _peerNameResolver;
    private BitmapImage? _thumbnail;

    public bool ShowDateHeader { get; set; }
    public string DateHeaderText { get; set; } = string.Empty;

    public ChatMessageViewModel(ChatMessage model, string selfDeviceId = "", Func<string, string>? peerNameResolver = null)
    {
        Model = model;
        _selfDeviceId = selfDeviceId;
        _peerNameResolver = peerNameResolver;
        TryLoadThumbnail();
    }

    public string Id => Model.Id;
    public string? TransferId => Model.TransferId;
    public bool IsOutgoing => Model.IsOutgoing;
    public bool IsIncoming => !Model.IsOutgoing;
    public bool IsRecalled => Model.IsRecalled;
    public bool IsNotRecalled => !Model.IsRecalled;
    public bool IsText => !IsRecalled && Model.Kind == ChatMessageKind.Text;
    public bool IsFileOrImage => !IsRecalled && Model.Kind is ChatMessageKind.File or ChatMessageKind.Image;
    public bool IsImage => !IsRecalled && Model.Kind == ChatMessageKind.Image && _thumbnail is not null;
    public bool CanRecall => Model.IsOutgoing && !Model.IsRecalled;
    public bool IsTextFailed => Model.IsOutgoing && !Model.IsRecalled && Model.Kind == ChatMessageKind.Text && Model.DeliveryState == MessageDeliveryState.Failed;
    public bool CanResendAny => !Model.IsRecalled && (IsText || (Model.IsOutgoing && !string.IsNullOrWhiteSpace(Model.LocalFilePath)));
    public bool CanEditResend => (IsText && !IsRecalled) || (IsRecalled && !string.IsNullOrEmpty(RecalledDraftText));
    public string? RecalledDraftText { get; set; }
    public bool CanReEditRecalled => IsRecalled && !string.IsNullOrEmpty(RecalledDraftText);
    public string? MyReactionEmoji
    {
        get
        {
            if (Model.IsRecalled || string.IsNullOrEmpty(_selfDeviceId)) return null;
            lock (Model.Reactions)
                return Model.Reactions.FirstOrDefault(r => string.Equals(r.ReactorDeviceId, _selfDeviceId, StringComparison.OrdinalIgnoreCase))?.Emoji;
        }
    }
    public bool IsQuickLikeSelected => string.Equals(MyReactionEmoji, "👍", StringComparison.Ordinal);
    public bool IsQuickHeartSelected => string.Equals(MyReactionEmoji, "❤️", StringComparison.Ordinal);
    public bool IsQuickLaughSelected => string.Equals(MyReactionEmoji, "😆", StringComparison.Ordinal);
    public bool IsQuickWowSelected => string.Equals(MyReactionEmoji, "😮", StringComparison.Ordinal);
    public bool HasReactions => !Model.IsRecalled && Model.Reactions.Count > 0;
    public IReadOnlyList<ReactionPillViewModel> ReactionPills
    {
        get
        {
            if (Model.IsRecalled) return [];
            List<MessageReaction> snapshot;
            lock (Model.Reactions)
            {
                if (Model.Reactions.Count == 0) return [];
                snapshot = Model.Reactions.ToList();
            }

            string youLabel = LocalizationService.Instance["Reaction.You"];
            return snapshot
                .GroupBy(r => r.Emoji, StringComparer.Ordinal)
                .OrderBy(g => g.Min(x => x.UpdatedUtc))
                .Select(g =>
                {
                    bool isMine = !string.IsNullOrEmpty(_selfDeviceId) &&
                                  g.Any(x => string.Equals(x.ReactorDeviceId, _selfDeviceId, StringComparison.OrdinalIgnoreCase));
                    var names = g
                        .OrderByDescending(x => string.Equals(x.ReactorDeviceId, _selfDeviceId, StringComparison.OrdinalIgnoreCase))
                        .Select(x => string.Equals(x.ReactorDeviceId, _selfDeviceId, StringComparison.OrdinalIgnoreCase)
                            ? youLabel
                            : (_peerNameResolver?.Invoke(x.ReactorDeviceId) ?? x.ReactorDeviceId))
                        .ToList();
                    return new ReactionPillViewModel
                    {
                        Emoji = g.Key,
                        Count = g.Count(),
                        IsMine = isMine,
                        ToolTipText = string.Join("、", names),
                        ParentMessage = this
                    };
                })
                .ToList();
        }
    }
    public string RecalledLabel => Model.IsOutgoing
        ? LocalizationService.Instance["Chat.RecalledSelf"]
        : LocalizationService.Instance["Chat.RecalledPeer"];
    public BitmapImage? Thumbnail => _thumbnail;

    public string Text => Model.Text;
    public bool IsEmojiOnly => IsText && DetectEmojiOnly(Model.Text);
    public bool IsStandardText => IsText && !IsEmojiOnly;
    public IReadOnlyList<BitmapSource> EmojiBubbleIcons => IsEmojiOnly
        ? Views.ColorEmojiRenderer.RenderGraphemes(Model.Text, 44)
        : [];

    private static bool DetectEmojiOnly(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        int count = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(trimmed);
        while (enumerator.MoveNext())
        {
            string elem = enumerator.GetTextElement();
            if (string.IsNullOrWhiteSpace(elem)) continue;
            bool hasEmojiScalar = false;
            foreach (var rune in elem.EnumerateRunes())
            {
                int v = rune.Value;
                if (v is >= 0x1F000 and <= 0x1FAFF ||
                    v is >= 0x2600 and <= 0x27BF ||
                    v is >= 0x2300 and <= 0x23FF ||
                    v == 0x2B50 || v == 0x2B55 || v == 0x203C || v == 0x2049)
                {
                    hasEmojiScalar = true;
                    break;
                }
            }
            if (!hasEmojiScalar) return false;
            count++;
            if (count > 3) return false;
        }
        return count is >= 1 and <= 3;
    }
    public string TimestampText => Model.TimestampUtc.ToLocalTime().ToString("HH:mm");
    public string FullTimestampText => Model.TimestampUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    public string DeliveryText => !Model.IsOutgoing ? "" : Model.DeliveryState switch
    {
        MessageDeliveryState.Sending => LocalizationService.Instance["Message.Sending"],
        MessageDeliveryState.Sent => LocalizationService.Instance["Message.Sent"],
        MessageDeliveryState.Delivered => LocalizationService.Instance["Message.Delivered"],
        MessageDeliveryState.Failed => LocalizationService.Instance["Message.Failed"],
        _ => ""
    };

    public string FileTitle => Model.RootFolderName is not null
        ? $"{Model.RootFolderName} / {Model.RelativePath}"
        : Model.FileName ?? LocalizationService.Instance["Message.DefaultFileName"];

    public string FileTypeBadge => FormatHelpers.GetFileBadge(Model.FileName, Model.RootFolderName is not null).Label;
    public WpfBrush FileTypeBadgeBrush => FormatHelpers.GetFileBadge(Model.FileName, Model.RootFolderName is not null).BadgeBrush;

    public string FileSizeText => FormatHelpers.FormatBytes(Model.FileSize);
    public string? LocalFilePath => Model.LocalFilePath;

    public double ProgressPercent => Model.ProgressPercent;
    public bool IsTransferActive => Model.TransferState is TransferState.Queued or TransferState.Negotiating or TransferState.Transferring;
    public bool IsTransferCompleted => Model.TransferState == TransferState.Completed;
    public bool IsTransferFailed => Model.TransferState is TransferState.Failed or TransferState.Cancelled;
    public bool CanResend => Model.IsOutgoing && Model.TransferState is TransferState.Failed or TransferState.Cancelled;
    public bool NeedsManualApproval => !Model.IsOutgoing && Model.TransferState == TransferState.Negotiating;

    public string TransferStatusText => Model.TransferState switch
    {
        TransferState.Queued => LocalizationService.Instance["Transfer.Queued"],
        TransferState.Negotiating => Model.IsOutgoing
            ? LocalizationService.Instance["Transfer.NegotiatingOutgoing"]
            : LocalizationService.Instance["Transfer.NegotiatingIncoming"],
        TransferState.Transferring => $"{Model.ProgressPercent:F0}% · {FormatHelpers.FormatSpeed(Model.BytesPerSecond)}",
        TransferState.Completed => LocalizationService.Instance["Transfer.Completed"],
        TransferState.Cancelled => LocalizationService.Instance["Transfer.Cancelled"],
        TransferState.Failed => LocalizationService.Instance.Format("Transfer.FailedFormat", LocalizationService.Instance.TranslateCoreMessage(Model.TransferError)),
        _ => ""
    };

    public void RefreshFromModel()
    {
        TryLoadThumbnail();
        OnPropertyChanged(string.Empty);
    }

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);

    public void RefreshReactions()
    {
        OnPropertyChanged(nameof(MyReactionEmoji));
        OnPropertyChanged(nameof(IsQuickLikeSelected));
        OnPropertyChanged(nameof(IsQuickHeartSelected));
        OnPropertyChanged(nameof(IsQuickLaughSelected));
        OnPropertyChanged(nameof(IsQuickWowSelected));
        OnPropertyChanged(nameof(HasReactions));
        OnPropertyChanged(nameof(ReactionPills));
    }

    private void TryLoadThumbnail()
    {
        if (Model.IsRecalled || Model.Kind != ChatMessageKind.Image)
        {
            _thumbnail = null;
            return;
        }
        if (_thumbnail is not null) return;
        if (string.IsNullOrWhiteSpace(Model.LocalFilePath) || !File.Exists(Model.LocalFilePath)) return;
        if (!Model.IsOutgoing && Model.TransferState != TransferState.Completed) return;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 240;
            bmp.UriSource = new Uri(Model.LocalFilePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            _thumbnail = bmp;
        }
        catch
        {
            _thumbnail = null;
        }
    }
}

public sealed class TransferViewModel : ObservableObject
{
    public FileTransferItem Model { get; private set; }

    public TransferViewModel(FileTransferItem model)
    {
        Model = model;
    }

    public void UpdateFrom(FileTransferItem model)
    {
        Model = model;
        OnPropertyChanged(string.Empty);
    }

    public string TransferId => Model.TransferId;
    public string DirectionLabel => Model.IsOutgoing
        ? LocalizationService.Instance["Transfers.DirectionSend"]
        : LocalizationService.Instance["Transfers.DirectionReceive"];
    public string PeerName => Model.PeerName;
    public string FileDisplayName => Model.RootFolderName is not null
        ? $"{Model.RootFolderName}\\{Model.RelativePath}"
        : Model.FileName;
    public string SizeProgressText => $"{FormatHelpers.FormatBytes(Model.TransferredBytes)} / {FormatHelpers.FormatBytes(Model.TotalBytes)}";
    public double ProgressPercent => Model.TotalBytes > 0 ? Model.TransferredBytes * 100.0 / Model.TotalBytes : 100;
    public string SpeedText => Model.State == TransferState.Transferring ? FormatHelpers.FormatSpeed(Model.BytesPerSecond) : "";
    public string StateText => Model.State switch
    {
        TransferState.Queued => LocalizationService.Instance["Transfer.Queued"],
        TransferState.Negotiating => LocalizationService.Instance["Transfer.Negotiating"],
        TransferState.Transferring => LocalizationService.Instance.Format("Transfer.Transferring", ProgressPercent),
        TransferState.Completed => LocalizationService.Instance["Transfer.Completed"],
        TransferState.Cancelled => LocalizationService.Instance["Transfer.Cancelled"],
        TransferState.Failed => LocalizationService.Instance.Format("Transfer.FailedFormat", LocalizationService.Instance.TranslateCoreMessage(Model.ErrorMessage)),
        _ => Model.State.ToString()
    };

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);
    public bool IsActive => Model.State is TransferState.Queued or TransferState.Negotiating or TransferState.Transferring;
    public bool IsCompleted => Model.State == TransferState.Completed;
    public bool CanResend => Model.IsOutgoing && Model.State is TransferState.Failed or TransferState.Cancelled;
    public string LocalPath => Model.LocalPath;
}
