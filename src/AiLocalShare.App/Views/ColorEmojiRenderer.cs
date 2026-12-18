using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;

namespace AiLocalShare.App.Views;

/// <summary>
/// Renders true full-color Windows 11 Segoe UI Emoji glyphs via Direct2D + DirectWrite + WIC
/// using D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT (0x04), avoiding WPF TextBlock's monochrome fallback.
/// Zero third-party dependencies.
/// </summary>
public static class ColorEmojiRenderer
{
    private static readonly ConcurrentDictionary<(string Glyph, int SizePx), BitmapSource> Cache = new();
    private static readonly ConcurrentDictionary<string, (BitmapSource Bitmap, double W, double H)> RichTextCache = new();
    private static readonly object RenderLock = new();

    private static readonly Guid CLSID_WICImagingFactory2 = new("317d06e8-5f24-433d-bdf7-79ce68d8abc2");
    private static readonly Guid CLSID_WICImagingFactory1 = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid IID_IWICImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid GUID_WICPixelFormat32bppPBGRA = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
    private static readonly Guid IID_ID2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");
    private static readonly Guid IID_IDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("d2d1.dll", ExactSpelling = true)]
    private static extern int D2D1CreateFactory(
        int factoryType,
        ref Guid riid,
        IntPtr pFactoryOptions,
        out IntPtr ppIFactory);

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(
        int factoryType,
        ref Guid iid,
        out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_RENDER_TARGET_PROPERTIES
    {
        public int Type;        // 0 = DEFAULT
        public int DxgiFormat;  // 87 = DXGI_FORMAT_B8G8R8A8_UNORM
        public int AlphaMode;   // 1 = D2D1_ALPHA_MODE_PREMULTIPLIED
        public float DpiX;
        public float DpiY;
        public int Usage;       // 0 = NONE
        public int MinLevel;    // 0 = DEFAULT
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_COLOR_F
    {
        public float R, G, B, A;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_RECT_F
    {
        public float Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWRITE_TEXT_METRICS
    {
        public float Left;
        public float Top;
        public float Width;
        public float WidthIncludingTrailingWhitespace;
        public float Height;
        public float LayoutWidth;
        public float LayoutHeight;
        public uint MaxBidiReorderingDepth;
        public uint LineCount;
    }

    private static IntPtr _wicFactory;
    private static IntPtr _d2dFactory;
    private static IntPtr _dwriteFactory;
    private static bool _initAttempted;

    private static unsafe bool EnsureFactories()
    {
        if (_initAttempted)
            return _wicFactory != IntPtr.Zero && _d2dFactory != IntPtr.Zero && _dwriteFactory != IntPtr.Zero;

        _initAttempted = true;
        try
        {
            Guid iidWic = IID_IWICImagingFactory;
            Guid clsid2 = CLSID_WICImagingFactory2;
            if (CoCreateInstance(ref clsid2, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref iidWic, out _wicFactory) < 0 || _wicFactory == IntPtr.Zero)
            {
                Guid clsid1 = CLSID_WICImagingFactory1;
                CoCreateInstance(ref clsid1, IntPtr.Zero, 1, ref iidWic, out _wicFactory);
            }

            Guid iidD2d = IID_ID2D1Factory;
            D2D1CreateFactory(0 /* D2D1_FACTORY_TYPE_SINGLE_THREADED */, ref iidD2d, IntPtr.Zero, out _d2dFactory);

            Guid iidDw = IID_IDWriteFactory;
            DWriteCreateFactory(0 /* DWRITE_FACTORY_TYPE_SHARED */, ref iidDw, out _dwriteFactory);
        }
        catch
        {
            return false;
        }
        return _wicFactory != IntPtr.Zero && _d2dFactory != IntPtr.Zero && _dwriteFactory != IntPtr.Zero;
    }

    private static unsafe void ReleaseComPtr(ref IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        IntPtr p = ptr;
        ptr = IntPtr.Zero;
        void** vtbl = *(void***)p;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(p);
    }

    public static BitmapSource Render(string glyph, int sizePx = 32)
    {
        if (string.IsNullOrEmpty(glyph)) return BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4);
        return Cache.GetOrAdd((glyph, sizePx), key => RenderInternal(key.Glyph, key.SizePx));
    }

    public static List<BitmapSource> RenderGraphemes(string text, int sizePx = 40)
    {
        var list = new List<BitmapSource>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        var it = StringInfo.GetTextElementEnumerator(text.Trim());
        while (it.MoveNext())
        {
            string elem = it.GetTextElement();
            if (!string.IsNullOrWhiteSpace(elem))
                list.Add(Render(elem, sizePx));
        }
        return list;
    }

    public static bool IsEmojiElement(string? elem)
    {
        if (string.IsNullOrEmpty(elem)) return false;
        if (elem.Contains('\uFE0F') || elem.Contains('\u200D') || elem.Contains('\u20E3'))
            return true;

        foreach (var rune in elem.EnumerateRunes())
        {
            int v = rune.Value;
            if (v >= 0x1F000) return true;
            if (v is >= 0x2600 and <= 0x27BF) return true;
            if (v is 0x231A or 0x231B or (>= 0x23E9 and <= 0x23FA)
                or (>= 0x25AA and <= 0x25FE) or 0x2934 or 0x2935
                or (>= 0x2B05 and <= 0x2B55) or 0x3030 or 0x303D or 0x3297 or 0x3299)
                return true;
        }
        return false;
    }

    public static bool ContainsEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var it = StringInfo.GetTextElementEnumerator(text);
        while (it.MoveNext())
        {
            if (IsEmojiElement(it.GetTextElement()))
                return true;
        }
        return false;
    }

    public static List<(string Text, bool IsEmoji)> TokenizeText(string text)
    {
        var result = new List<(string Text, bool IsEmoji)>();
        if (string.IsNullOrEmpty(text)) return result;

        var buf = new StringBuilder();
        var it = StringInfo.GetTextElementEnumerator(text);
        while (it.MoveNext())
        {
            string elem = it.GetTextElement();
            if (IsEmojiElement(elem))
            {
                if (buf.Length > 0)
                {
                    result.Add((buf.ToString(), false));
                    buf.Clear();
                }
                result.Add((elem, true));
            }
            else
            {
                buf.Append(elem);
            }
        }
        if (buf.Length > 0)
            result.Add((buf.ToString(), false));
        return result;
    }

    public static WpfImage CreateInlineEmojiImage(string glyph, double fontSizeDip, int renderPx = 32)
    {
        double sz = Math.Clamp(Math.Round(fontSizeDip * 1.32, 1), 15, 64);
        var img = new WpfImage
        {
            Source = Render(glyph, renderPx),
            Tag = glyph,
            Width = sz,
            Height = sz,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0.5, 0, 0.5, -Math.Round(sz * 0.14, 1)),
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    /// <summary>
    /// Renders multiline mixed text + full-color Windows emojis (D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT)
    /// into a transparent 32bppPBGRA BitmapSource scaled at renderScale (default 2x) for crisp Whiteboard text.
    /// </summary>
    public static (BitmapSource Bitmap, double LogicalWidth, double LogicalHeight)? RenderTextBlockWithColorEmoji(
        string text,
        string fontFamily,
        double fontSizeDip,
        bool bold,
        bool italic,
        WpfColor fgColor,
        double maxWidthDip,
        double renderScale = 2.0)
    {
        if (string.IsNullOrEmpty(text)) return null;
        maxWidthDip = Math.Max(24, maxWidthDip);
        fontSizeDip = Math.Clamp(fontSizeDip, 8, 120);
        renderScale = Math.Clamp(renderScale, 1.0, 4.0);
        string fam = string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft JhengHei UI" : fontFamily;

        string key = $"{fam}|{fontSizeDip:F1}|{bold}|{italic}|#{fgColor.A:X2}{fgColor.R:X2}{fgColor.G:X2}{fgColor.B:X2}|{maxWidthDip:F0}|{renderScale:F2}|{text}";
        if (RichTextCache.TryGetValue(key, out var cached))
            return cached;

        var rendered = RenderRichTextInternal(text, fam, (float)fontSizeDip, bold, italic, fgColor, (float)maxWidthDip, (float)renderScale);
        if (rendered.HasValue)
        {
            if (RichTextCache.Count > 512)
                RichTextCache.Clear();
            RichTextCache[key] = rendered.Value;
        }
        return rendered;
    }

    private static unsafe (BitmapSource Bitmap, double LogicalWidth, double LogicalHeight)? RenderRichTextInternal(
        string text,
        string fontFamily,
        float fontSizeDip,
        bool bold,
        bool italic,
        WpfColor fgColor,
        float maxWidthDip,
        float renderScale)
    {
        lock (RenderLock)
        {
            if (!EnsureFactories()) return null;

            IntPtr textFormat = IntPtr.Zero;
            IntPtr textLayout = IntPtr.Zero;
            IntPtr wicBitmap = IntPtr.Zero;
            IntPtr renderTarget = IntPtr.Zero;
            IntPtr brush = IntPtr.Zero;

            try
            {
                void** dwVtbl = *(void***)_dwriteFactory;
                int hr;
                fixed (char* pFont = fontFamily)
                fixed (char* pLocale = "en-us")
                {
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)dwVtbl[15])(
                        _dwriteFactory, pFont, IntPtr.Zero, bold ? 700 : 400, italic ? 2 : 0, 5, fontSizeDip, pLocale, &textFormat);
                }
                if (hr < 0 || textFormat == IntPtr.Zero) return null;

                // IDWriteFactory slot 18 = CreateTextLayout
                fixed (char* pText = text)
                {
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, float, float, IntPtr*, int>)dwVtbl[18])(
                        _dwriteFactory, pText, (uint)text.Length, textFormat, maxWidthDip, 4096f, &textLayout);
                }
                if (hr < 0 || textLayout == IntPtr.Zero) return null;

                // IDWriteTextLayout slot 60 = GetMetrics
                DWRITE_TEXT_METRICS metrics = default;
                void** tlVtbl = *(void***)textLayout;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, DWRITE_TEXT_METRICS*, int>)tlVtbl[60])(textLayout, &metrics);
                if (hr < 0) return null;

                double logicalW = Math.Clamp(Math.Max(maxWidthDip, metrics.WidthIncludingTrailingWhitespace) + 4, 8, 2048);
                double logicalH = Math.Clamp(Math.Ceiling(metrics.Height) + 6, 8, 2048);

                uint pixW = (uint)Math.Clamp((int)Math.Ceiling(logicalW * renderScale), 2, 2560);
                uint pixH = (uint)Math.Clamp((int)Math.Ceiling(logicalH * renderScale), 2, 2560);

                void** wicVtbl = *(void***)_wicFactory;
                Guid fmt = GUID_WICPixelFormat32bppPBGRA;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Guid*, int, IntPtr*, int>)wicVtbl[17])(
                    _wicFactory, pixW, pixH, &fmt, 2, &wicBitmap);
                if (hr < 0 || wicBitmap == IntPtr.Zero) return null;

                void** d2dVtbl = *(void***)_d2dFactory;
                var rtProps = new D2D1_RENDER_TARGET_PROPERTIES
                {
                    Type = 0,
                    DxgiFormat = 87,
                    AlphaMode = 1,
                    DpiX = 96f * renderScale,
                    DpiY = 96f * renderScale,
                    Usage = 0,
                    MinLevel = 0
                };
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1_RENDER_TARGET_PROPERTIES*, IntPtr*, int>)d2dVtbl[13])(
                    _d2dFactory, wicBitmap, &rtProps, &renderTarget);
                if (hr < 0 || renderTarget == IntPtr.Zero) return null;

                void** rtVtbl = *(void***)renderTarget;
                var d2dFg = new D2D1_COLOR_F
                {
                    R = fgColor.R / 255f,
                    G = fgColor.G / 255f,
                    B = fgColor.B / 255f,
                    A = fgColor.A / 255f
                };
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, IntPtr, IntPtr*, int>)rtVtbl[8])(
                    renderTarget, &d2dFg, IntPtr.Zero, &brush);
                if (hr < 0 || brush == IntPtr.Zero) return null;

                ((delegate* unmanaged[Stdcall]<IntPtr, void>)rtVtbl[48])(renderTarget);
                var clear = new D2D1_COLOR_F { R = 0f, G = 0f, B = 0f, A = 0f };
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, void>)rtVtbl[47])(renderTarget, &clear);

                var rect = new D2D1_RECT_F { Left = 0f, Top = 0f, Right = maxWidthDip, Bottom = (float)logicalH };
                fixed (char* pText = text)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, D2D1_RECT_F*, IntPtr, int, int, void>)rtVtbl[27])(
                        renderTarget, pText, (uint)text.Length, textFormat, &rect, brush,
                        0x04 /* D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT */, 0);
                }

                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)rtVtbl[49])(renderTarget, IntPtr.Zero, IntPtr.Zero);
                if (hr < 0) return null;

                int stride = (int)pixW * 4;
                var pixels = new byte[stride * (int)pixH];
                void** bmpVtbl = *(void***)wicBitmap;
                fixed (byte* pDst = pixels)
                {
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, byte*, int>)bmpVtbl[7])(
                        wicBitmap, IntPtr.Zero, (uint)stride, (uint)pixels.Length, pDst);
                }
                if (hr < 0) return null;

                var bmp = BitmapSource.Create((int)pixW, (int)pixH, 96.0 * renderScale, 96.0 * renderScale, PixelFormats.Pbgra32, null, pixels, stride);
                bmp.Freeze();
                return (bmp, logicalW, logicalH);
            }
            catch
            {
                return null;
            }
            finally
            {
                ReleaseComPtr(ref brush);
                ReleaseComPtr(ref textLayout);
                ReleaseComPtr(ref textFormat);
                ReleaseComPtr(ref renderTarget);
                ReleaseComPtr(ref wicBitmap);
            }
        }
    }

    private static unsafe BitmapSource RenderInternal(string glyph, int sizePx)
    {
        lock (RenderLock)
        {
            if (!EnsureFactories())
                return CreateFallback(sizePx);

            IntPtr wicBitmap = IntPtr.Zero;
            IntPtr renderTarget = IntPtr.Zero;
            IntPtr textFormat = IntPtr.Zero;
            IntPtr brush = IntPtr.Zero;

            try
            {
                // 1. Create WIC PBGRA bitmap (IWICImagingFactory slot 17 = CreateBitmap)
                void** wicVtbl = *(void***)_wicFactory;
                Guid fmt = GUID_WICPixelFormat32bppPBGRA;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Guid*, int, IntPtr*, int>)wicVtbl[17])(
                    _wicFactory, (uint)sizePx, (uint)sizePx, &fmt, 2 /* WICBitmapCacheOnLoad */, &wicBitmap);
                if (hr < 0 || wicBitmap == IntPtr.Zero) return CreateFallback(sizePx);

                // 2. Create D2D1 WIC render target (ID2D1Factory slot 13 = CreateWicBitmapRenderTarget)
                void** d2dVtbl = *(void***)_d2dFactory;
                var rtProps = new D2D1_RENDER_TARGET_PROPERTIES
                {
                    Type = 0,
                    DxgiFormat = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
                    AlphaMode = 1,   // D2D1_ALPHA_MODE_PREMULTIPLIED
                    DpiX = 96f,
                    DpiY = 96f,
                    Usage = 0,
                    MinLevel = 0
                };
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1_RENDER_TARGET_PROPERTIES*, IntPtr*, int>)d2dVtbl[13])(
                    _d2dFactory, wicBitmap, &rtProps, &renderTarget);
                if (hr < 0 || renderTarget == IntPtr.Zero) return CreateFallback(sizePx);

                // 3. Create IDWriteTextFormat (IDWriteFactory slot 15 = CreateTextFormat)
                void** dwVtbl = *(void***)_dwriteFactory;
                float fontPt = sizePx * 0.78f;
                fixed (char* pFont = "Segoe UI Emoji")
                fixed (char* pLocale = "en-us")
                {
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)dwVtbl[15])(
                        _dwriteFactory, pFont, IntPtr.Zero, 400 /* NORMAL */, 0 /* NORMAL */, 5 /* NORMAL */, fontPt, pLocale, &textFormat);
                }
                if (hr < 0 || textFormat == IntPtr.Zero) return CreateFallback(sizePx);

                // Center align horizontally (slot 3) & vertically (slot 4)
                void** tfVtbl = *(void***)textFormat;
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)tfVtbl[3])(textFormat, 2 /* CENTER */);
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)tfVtbl[4])(textFormat, 2 /* CENTER */);

                // 4. Create solid default brush (ID2D1RenderTarget slot 8 = CreateSolidColorBrush)
                void** rtVtbl = *(void***)renderTarget;
                var black = new D2D1_COLOR_F { R = 1f, G = 1f, B = 1f, A = 1f };
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, IntPtr, IntPtr*, int>)rtVtbl[8])(
                    renderTarget, &black, IntPtr.Zero, &brush);
                if (hr < 0 || brush == IntPtr.Zero) return CreateFallback(sizePx);

                // 5. BeginDraw (slot 48), Clear transparent (slot 47), DrawText with ENABLE_COLOR_FONT (slot 27), EndDraw (slot 49)
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)rtVtbl[48])(renderTarget);
                var clear = new D2D1_COLOR_F { R = 0f, G = 0f, B = 0f, A = 0f };
                ((delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, void>)rtVtbl[47])(renderTarget, &clear);

                var rect = new D2D1_RECT_F { Left = 0f, Top = 0f, Right = sizePx, Bottom = sizePx };
                fixed (char* pText = glyph)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, D2D1_RECT_F*, IntPtr, int, int, void>)rtVtbl[27])(
                        renderTarget,
                        pText,
                        (uint)glyph.Length,
                        textFormat,
                        &rect,
                        brush,
                        0x04 /* D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT */,
                        0 /* DWRITE_MEASURING_MODE_NATURAL */);
                }

                hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)rtVtbl[49])(renderTarget, IntPtr.Zero, IntPtr.Zero);
                if (hr < 0) return CreateFallback(sizePx);

                // 6. Copy pixels from IWICBitmap (slot 7 = CopyPixels) into WPF BitmapSource
                int stride = sizePx * 4;
                var pixels = new byte[stride * sizePx];
                void** bmpVtbl = *(void***)wicBitmap;
                fixed (byte* pDst = pixels)
                {
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, byte*, int>)bmpVtbl[7])(
                        wicBitmap, IntPtr.Zero, (uint)stride, (uint)pixels.Length, pDst);
                }
                if (hr < 0) return CreateFallback(sizePx);

                var bmp = BitmapSource.Create(sizePx, sizePx, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return CreateFallback(sizePx);
            }
            finally
            {
                ReleaseComPtr(ref brush);
                ReleaseComPtr(ref textFormat);
                ReleaseComPtr(ref renderTarget);
                ReleaseComPtr(ref wicBitmap);
            }
        }
    }

    private static BitmapSource CreateFallback(int sizePx)
    {
        var bmp = BitmapSource.Create(sizePx, sizePx, 96, 96, PixelFormats.Pbgra32, null, new byte[sizePx * sizePx * 4], sizePx * 4);
        bmp.Freeze();
        return bmp;
    }
}

public sealed class ColorEmojiConverter : IValueConverter
{
    public int SizePx { get; set; } = 24;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string glyph && !string.IsNullOrWhiteSpace(glyph))
        {
            int sz = parameter is string s && int.TryParse(s, out int p) ? p : SizePx;
            return ColorEmojiRenderer.Render(glyph, sz);
        }
        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Populates a WPF TextBlock with inline Run + full-color Direct2D Emoji Images
/// so short single-line previews (sidebar, badges) render color emojis instead of monochrome outlines.
/// </summary>
public static class ColorEmojiHelper
{
    public static readonly DependencyProperty InlineTextProperty = DependencyProperty.RegisterAttached(
        "InlineText",
        typeof(string),
        typeof(ColorEmojiHelper),
        new PropertyMetadata(null, OnInlineTextChanged));

    public static string? GetInlineText(DependencyObject obj) => (string?)obj.GetValue(InlineTextProperty);
    public static void SetInlineText(DependencyObject obj, string? value) => obj.SetValue(InlineTextProperty, value);

    private static void OnInlineTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb) return;
        tb.Inlines.Clear();
        string? text = e.NewValue as string;
        if (string.IsNullOrEmpty(text)) return;

        foreach (var (seg, isEmoji) in ColorEmojiRenderer.TokenizeText(text))
        {
            if (isEmoji)
            {
                var img = ColorEmojiRenderer.CreateInlineEmojiImage(seg, tb.FontSize, 24);
                tb.Inlines.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Center });
            }
            else
            {
                tb.Inlines.Add(new Run(seg));
            }
        }
    }
}
