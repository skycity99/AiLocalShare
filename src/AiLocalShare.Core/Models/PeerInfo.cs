namespace AiLocalShare.Core.Models;

public enum IdentityTrustState
{
    Unknown,
    UnverifiedNew,
    TrustedTofu,
    Verified,
    IdentityChanged
}

public sealed class PeerInfo
{
    public required string DeviceId { get; init; }
    public string DisplayName { get; set; } = string.Empty;
    public string CustomAlias { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public int TcpPort { get; set; }
    public int UdpTransportPort { get; set; }
    public bool SupportsEncryption { get; set; } = true;
    public bool PrefersEncryption { get; set; } = true;

    public bool IsOnline { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;

    public TransportMode TransportMode { get; set; } = TransportMode.Disconnected;
    public bool IsEncrypted { get; set; }
    public string CipherName { get; set; } = "Plaintext";
    public int RttMs { get; set; } = -1;
    public int RudpCwnd { get; set; }
    public int RudpRtoMs { get; set; }
    public long PacketsSent { get; set; }
    public long PacketsRetransmitted { get; set; }
    public double EstimatedLossPercent => PacketsSent > 0 ? Math.Round(PacketsRetransmitted * 100.0 / PacketsSent, 2) : 0;
    public string? BroadcastPath { get; set; } // MULTICAST | LIMITED_BCAST
    public DateTime? LastHeartbeatUtc { get; set; }
    public string? LastError { get; set; }

    public int UnreadCount { get; set; }
    public bool IsPinned { get; set; }
    public bool IsTrusted { get; set; }
    public IdentityTrustState TrustState { get; set; } = IdentityTrustState.Unknown;
    public string? SafetyCode { get; set; }
    public string? RemoteIdentityFingerprint { get; set; }
    public string? RemoteIdentityFingerprintFull { get; set; }
    public bool IsManual { get; set; }
    public bool IsManuallyDisconnected { get; set; }
    public bool IsTyping { get; set; }

    public string EffectiveName => string.IsNullOrWhiteSpace(CustomAlias)
        ? (string.IsNullOrWhiteSpace(DisplayName) ? MachineName : DisplayName)
        : CustomAlias;
}
