namespace AiLocalShare.Core.Models;

public enum VideoCodecType
{
    H264,
    H265,
    Vp8,
    Vp9
}

public enum AudioCodecType
{
    Opus,
    Aac,
    Pcm
}

public enum MediaTransportProtocol
{
    Udp,
    Tcp
}

public enum VideoResolutionPreset
{
    P480,
    P720,
    P1080
}

public enum MediaDeviceKind
{
    Camera,
    Microphone,
    Speaker
}

public enum CallState
{
    Idle,
    OutgoingRinging,
    IncomingRinging,
    Connecting,
    Active,
    Ended
}

public enum VideoSourceMode
{
    Camera,
    Screen
}

public enum ScreenShareTargetKind
{
    Monitor,
    Window
}

public sealed record ScreenShareTarget(
    ScreenShareTargetKind Kind,
    nint Handle,
    string Id,
    string DisplayName,
    string SubLabel,
    int Width,
    int Height,
    bool IsPrimary = false,
    bool IsMinimized = false,
    bool IsCurrentApp = false,
    int Left = 0,
    int Top = 0);

public sealed record MediaDeviceInfo(
    string Id,
    string Name,
    MediaDeviceKind Kind,
    bool IsDefault = false,
    bool IsBuiltIn = false);

public sealed record CodecCapabilityInfo(
    string CodecName,
    bool IsVideo,
    bool HasHardwareEncoder,
    bool HasSoftwareEncoder,
    bool HasHardwareDecoder,
    bool HasSoftwareDecoder,
    string PreferredEncoderName,
    string PreferredDecoderName)
{
    public bool CanEncode => HasHardwareEncoder || HasSoftwareEncoder;
    public bool CanDecode => HasHardwareDecoder || HasSoftwareDecoder;
}

public sealed class CallStatsSnapshot
{
    public MediaTransportProtocol Transport { get; set; } = MediaTransportProtocol.Udp;
    public VideoCodecType VideoCodec { get; set; } = VideoCodecType.H264;
    public AudioCodecType AudioCodec { get; set; } = AudioCodecType.Opus;
    public string EncoderBackend { get; set; } = "None";
    public string DecoderBackend { get; set; } = "None";
    public bool IsHardwareEncode { get; set; }
    public bool IsHardwareDecode { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public int VideoBitrateKbps { get; set; }
    public int AudioBitrateKbps { get; set; }
    public int RttMs { get; set; } = -1;
    public double JitterMs { get; set; }
    public double PacketLossPercent { get; set; }
    public long TotalSentBytes { get; set; }
    public long TotalReceivedBytes { get; set; }
}
