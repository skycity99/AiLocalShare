using System.Runtime.InteropServices;
using AiLocalShare.App.Media.Native;
using AiLocalShare.Core.Models;

namespace AiLocalShare.App.Media;

public static class WindowsMediaProbe
{
    public static List<MediaDeviceInfo> EnumerateCameras()
    {
        var list = new List<MediaDeviceInfo>();
        try
        {
            MfNative.EnsureMfStarted();
            int hr = MfNative.MFCreateAttributes(out var attrs, 1);
            if (hr < 0 || attrs is null) return list;

            try
            {
                var keyType = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
                var vidCap = MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
                attrs.SetGUID(ref keyType, ref vidCap);

                hr = MfNative.MFEnumDeviceSources(attrs, out IntPtr ppDevices, out uint count);
                if (hr < 0 || ppDevices == IntPtr.Zero) return list;

                try
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr pAct = Marshal.ReadIntPtr(ppDevices, (int)(i * IntPtr.Size));
                        if (pAct == IntPtr.Zero) continue;
                        try
                        {
                            var act = (IMFActivate)Marshal.GetObjectForIUnknown(pAct);
                            try
                            {
                                string name = GetAttrString(act, MfGuids.MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? $"Camera {i + 1}";
                                string symLink = GetAttrString(act, MfGuids.MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK) ?? name;
                                bool builtIn = name.Contains("Integrated", StringComparison.OrdinalIgnoreCase)
                                            || name.Contains("User Facing", StringComparison.OrdinalIgnoreCase)
                                            || name.Contains("Built-in", StringComparison.OrdinalIgnoreCase)
                                            || name.Contains("Internal", StringComparison.OrdinalIgnoreCase)
                                            || symLink.Contains("acpi", StringComparison.OrdinalIgnoreCase);
                                list.Add(new MediaDeviceInfo(symLink, name, MediaDeviceKind.Camera, IsDefault: i == 0, IsBuiltIn: builtIn));
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(act);
                            }
                        }
                        finally
                        {
                            Marshal.Release(pAct);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(ppDevices);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(attrs);
            }
        }
        catch
        {
            // Return whatever was enumerated cleanly
        }
        return list;
    }

    public static List<MediaDeviceInfo> EnumerateAudioDevices(MediaDeviceKind kind)
    {
        var list = new List<MediaDeviceInfo>();
        if (kind is not (MediaDeviceKind.Microphone or MediaDeviceKind.Speaker))
            return list;

        EDataFlow flow = kind == MediaDeviceKind.Microphone ? EDataFlow.eCapture : EDataFlow.eRender;
        try
        {
            var enumerator = WasapiNative.CreateEnumerator();
            try
            {
                string? defaultId = null;
                if (enumerator.GetDefaultAudioEndpoint(flow, ERole.eCommunications, out var defDev) >= 0 && defDev is not null)
                {
                    try { defDev.GetId(out defaultId); }
                    finally { Marshal.ReleaseComObject(defDev); }
                }
                else if (enumerator.GetDefaultAudioEndpoint(flow, ERole.eConsole, out var conDev) >= 0 && conDev is not null)
                {
                    try { conDev.GetId(out defaultId); }
                    finally { Marshal.ReleaseComObject(conDev); }
                }

                if (enumerator.EnumAudioEndpoints(flow, WasapiConstants.DEVICE_STATE_ACTIVE, out var col) >= 0 && col is not null)
                {
                    try
                    {
                        col.GetCount(out uint count);
                        for (uint i = 0; i < count; i++)
                        {
                            if (col.Item(i, out var dev) < 0 || dev is null) continue;
                            try
                            {
                                dev.GetId(out string id);
                                string name = WasapiNative.GetDeviceFriendlyName(dev);
                                bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                                bool isBuiltIn = name.Contains("Realtek", StringComparison.OrdinalIgnoreCase)
                                              || name.Contains("Intel", StringComparison.OrdinalIgnoreCase)
                                              || name.Contains("Array", StringComparison.OrdinalIgnoreCase);
                                list.Add(new MediaDeviceInfo(id, name, kind, isDef, isBuiltIn));
                            }
                            finally
                            {
                                Marshal.ReleaseComObject(dev);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(col);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch { }

        return list.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<CodecCapabilityInfo> ProbeNativeCodecs()
    {
        var results = new List<CodecCapabilityInfo>();
        try
        {
            MfNative.EnsureMfStarted();

            results.Add(ProbeVideoCodec("H.264 (AVC)", MfGuids.MFVideoFormat_H264));
            results.Add(ProbeVideoCodec("H.265 (HEVC)", MfGuids.MFVideoFormat_HEVC));
            results.Add(ProbeVideoCodec("VP8", MfGuids.MFVideoFormat_VP80));
            results.Add(ProbeVideoCodec("VP9", MfGuids.MFVideoFormat_VP90));

            results.Add(ProbeAudioCodec("Opus", MfGuids.MFAudioFormat_Opus));
            results.Add(ProbeAudioCodec("AAC", MfGuids.MFAudioFormat_AAC));
            results.Add(new CodecCapabilityInfo(
                "PCM (Uncompressed Fallback)",
                IsVideo: false,
                HasHardwareEncoder: false,
                HasSoftwareEncoder: true,
                HasHardwareDecoder: false,
                HasSoftwareDecoder: true,
                PreferredEncoderName: "Windows Native PCM",
                PreferredDecoderName: "Windows Native PCM"));
        }
        catch { }
        return results;
    }

    private static CodecCapabilityInfo ProbeVideoCodec(string label, Guid subtype)
    {
        var hwEnc = FindMftNames(MfGuids.MFT_CATEGORY_VIDEO_ENCODER, MfGuids.MFMediaType_Video, subtype, isOutputMatch: true, hardwareOnly: true);
        var swEnc = FindMftNames(MfGuids.MFT_CATEGORY_VIDEO_ENCODER, MfGuids.MFMediaType_Video, subtype, isOutputMatch: true, hardwareOnly: false);
        var hwDec = FindMftNames(MfGuids.MFT_CATEGORY_VIDEO_DECODER, MfGuids.MFMediaType_Video, subtype, isOutputMatch: false, hardwareOnly: true);
        var swDec = FindMftNames(MfGuids.MFT_CATEGORY_VIDEO_DECODER, MfGuids.MFMediaType_Video, subtype, isOutputMatch: false, hardwareOnly: false);

        return new CodecCapabilityInfo(
            label,
            IsVideo: true,
            HasHardwareEncoder: hwEnc.Count > 0,
            HasSoftwareEncoder: swEnc.Count > 0,
            HasHardwareDecoder: hwDec.Count > 0,
            HasSoftwareDecoder: swDec.Count > 0,
            PreferredEncoderName: hwEnc.FirstOrDefault() ?? swEnc.FirstOrDefault() ?? "Unavailable",
            PreferredDecoderName: hwDec.FirstOrDefault() ?? swDec.FirstOrDefault() ?? "Unavailable");
    }

    private static CodecCapabilityInfo ProbeAudioCodec(string label, Guid subtype)
    {
        var swEnc = FindMftNames(MfGuids.MFT_CATEGORY_AUDIO_ENCODER, MfGuids.MFMediaType_Audio, subtype, isOutputMatch: true, hardwareOnly: false);
        var swDec = FindMftNames(MfGuids.MFT_CATEGORY_AUDIO_DECODER, MfGuids.MFMediaType_Audio, subtype, isOutputMatch: false, hardwareOnly: false);

        return new CodecCapabilityInfo(
            label,
            IsVideo: false,
            HasHardwareEncoder: false,
            HasSoftwareEncoder: swEnc.Count > 0,
            HasHardwareDecoder: false,
            HasSoftwareDecoder: swDec.Count > 0,
            PreferredEncoderName: swEnc.FirstOrDefault() ?? "Unavailable",
            PreferredDecoderName: swDec.FirstOrDefault() ?? "Unavailable");
    }

    public static List<string> FindMftNames(
        Guid category,
        Guid majorType,
        Guid subtype,
        bool isOutputMatch,
        bool hardwareOnly)
    {
        var names = new List<string>();
        uint flags = hardwareOnly
            ? (MfConstants.MFT_ENUM_FLAG_HARDWARE | MfConstants.MFT_ENUM_FLAG_FIELDOFUSE | MfConstants.MFT_ENUM_FLAG_SORTANDFILTER)
            : (MfConstants.MFT_ENUM_FLAG_SYNCMFT | MfConstants.MFT_ENUM_FLAG_ASYNCMFT | MfConstants.MFT_ENUM_FLAG_LOCALMFT | MfConstants.MFT_ENUM_FLAG_FIELDOFUSE | MfConstants.MFT_ENUM_FLAG_SORTANDFILTER);

        var typeInfo = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = majorType,
            guidSubtype = subtype
        };

        IntPtr ppActivate = IntPtr.Zero;
        uint count = 0;
        int hr = isOutputMatch
            ? MfNative.MFTEnumEx(category, flags, IntPtr.Zero, ref typeInfo, out ppActivate, out count)
            : MfNative.MFTEnumEx(category, flags, ref typeInfo, IntPtr.Zero, out ppActivate, out count);

        if (hr < 0 || ppActivate == IntPtr.Zero) return names;

        try
        {
            for (uint i = 0; i < count; i++)
            {
                IntPtr pAct = Marshal.ReadIntPtr(ppActivate, (int)(i * IntPtr.Size));
                if (pAct == IntPtr.Zero) continue;
                try
                {
                    var act = (IMFActivate)Marshal.GetObjectForIUnknown(pAct);
                    try
                    {
                        string name = GetAttrString(act, MfGuids.MFT_FRIENDLY_NAME_Attribute) ?? "Media Foundation Transform";
                        names.Add(name);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(act);
                    }
                }
                finally
                {
                    Marshal.Release(pAct);
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(ppActivate);
        }

        return names;
    }

    internal static IMFTransform? ActivateBestMft(
        Guid category,
        Guid majorType,
        Guid subtype,
        bool isOutputMatch,
        bool preferHardware,
        out string backendName,
        out bool isHardware)
    {
        if (preferHardware)
        {
            var hw = TryActivateFirst(category, majorType, subtype, isOutputMatch, hardwareOnly: true, out backendName);
            if (hw is not null)
            {
                isHardware = true;
                return hw;
            }
        }

        var sw = TryActivateFirst(category, majorType, subtype, isOutputMatch, hardwareOnly: false, out backendName);
        isHardware = false;
        return sw;
    }

    private static IMFTransform? TryActivateFirst(
        Guid category,
        Guid majorType,
        Guid subtype,
        bool isOutputMatch,
        bool hardwareOnly,
        out string backendName)
    {
        backendName = "None";
        uint flags = hardwareOnly
            ? (MfConstants.MFT_ENUM_FLAG_HARDWARE | MfConstants.MFT_ENUM_FLAG_FIELDOFUSE | MfConstants.MFT_ENUM_FLAG_SORTANDFILTER)
            : (MfConstants.MFT_ENUM_FLAG_SYNCMFT | MfConstants.MFT_ENUM_FLAG_ASYNCMFT | MfConstants.MFT_ENUM_FLAG_LOCALMFT | MfConstants.MFT_ENUM_FLAG_FIELDOFUSE | MfConstants.MFT_ENUM_FLAG_SORTANDFILTER);

        var typeInfo = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = majorType,
            guidSubtype = subtype
        };

        IntPtr ppActivate = IntPtr.Zero;
        uint count = 0;
        int hr = isOutputMatch
            ? MfNative.MFTEnumEx(category, flags, IntPtr.Zero, ref typeInfo, out ppActivate, out count)
            : MfNative.MFTEnumEx(category, flags, ref typeInfo, IntPtr.Zero, out ppActivate, out count);

        if (hr < 0 || ppActivate == IntPtr.Zero || count == 0)
        {
            if (ppActivate != IntPtr.Zero) Marshal.FreeCoTaskMem(ppActivate);
            return null;
        }

        IMFTransform? activated = null;
        try
        {
            for (uint i = 0; i < count; i++)
            {
                IntPtr pAct = Marshal.ReadIntPtr(ppActivate, (int)(i * IntPtr.Size));
                if (pAct == IntPtr.Zero) continue;
                try
                {
                    if (activated is null)
                    {
                        var act = (IMFActivate)Marshal.GetObjectForIUnknown(pAct);
                        try
                        {
                            string friendly = GetAttrString(act, MfGuids.MFT_FRIENDLY_NAME_Attribute) ?? "MFT";
                            var iidTransform = typeof(IMFTransform).GUID;
                            if (act.ActivateObject(ref iidTransform, out object obj) >= 0 && obj is IMFTransform xform)
                            {
                                UnlockAsyncIfNeeded(xform);
                                backendName = friendly;
                                activated = xform;
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(act);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(pAct);
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(ppActivate);
        }

        return activated;
    }

    private static void UnlockAsyncIfNeeded(IMFTransform xform)
    {
        try
        {
            if (xform.GetAttributes(out var attrs) >= 0 && attrs is not null)
            {
                try
                {
                    var key = MfGuids.MF_TRANSFORM_ASYNC_UNLOCK;
                    attrs.SetUINT32(ref key, 1);
                }
                finally
                {
                    Marshal.ReleaseComObject(attrs);
                }
            }
        }
        catch { }
    }

    internal static string? GetAttrString(IMFActivate attrs, Guid key)
    {
        if (attrs.GetAllocatedString(ref key, out string val, out _) >= 0)
            return val;
        return null;
    }
}
