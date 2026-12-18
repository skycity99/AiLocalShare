using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfClipboard = System.Windows.Clipboard;
using WinFormsClipboard = System.Windows.Forms.Clipboard;

namespace AiLocalShare.App.Services;

/// <summary>
/// Robust Windows clipboard image extractor that solves two classic WPF/screenshot-tool issues:
/// 1) Third-party capture tools writing 32bpp DIBs with Alpha=0 on every pixel (causing invisible transparent PNGs).
/// 2) Apps writing raw "PNG" / "image/png" streams or GDI+ HBITMAPs that WPF Clipboard.GetImage() drops or corrupts.
/// Zero third-party dependencies.
/// </summary>
public static class ClipboardImageHelper
{
    public static bool HasClipboardImage()
    {
        try
        {
            if (WpfClipboard.ContainsImage() || WinFormsClipboard.ContainsImage())
                return true;
            var data = WpfClipboard.GetDataObject();
            return data is not null && (data.GetDataPresent("PNG") || data.GetDataPresent("image/png"));
        }
        catch
        {
            return false;
        }
    }

    public static (byte[] PngBytes, int Width, int Height)? TryExtractClipboardImagePng()
    {
        // Retry briefly in case the source screenshot app just wrote to the clipboard and still holds OpenClipboard
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                // 1. Prefer lossless raw PNG stream if provided by capture tool / browser
                var dataObj = WpfClipboard.GetDataObject();
                if (dataObj is not null)
                {
                    foreach (string fmt in new[] { "PNG", "image/png" })
                    {
                        if (dataObj.GetDataPresent(fmt) && dataObj.GetData(fmt) is MemoryStream pngStream && pngStream.Length > 0)
                        {
                            pngStream.Position = 0;
                            var dec = BitmapDecoder.Create(pngStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            if (dec.Frames.Count > 0)
                            {
                                var res = EncodeBitmapSourceToOpaqueSafePng(dec.Frames[0]);
                                if (res is not null) return res;
                            }
                        }
                    }
                }

                // 2. WinForms GDI+ Clipboard.GetImage() handles CF_DIB / CF_DIBV5 / CF_BITMAP from external capture tools reliably
                if (WinFormsClipboard.ContainsImage())
                {
                    using var gdiImg = WinFormsClipboard.GetImage();
                    if (gdiImg is Bitmap bmp)
                    {
                        var res = EncodeGdiBitmapToOpaqueSafePng(bmp);
                        if (res is not null) return res;
                    }
                }

                // 3. Fallback to WPF Clipboard.GetImage()
                if (WpfClipboard.ContainsImage())
                {
                    var src = WpfClipboard.GetImage();
                    if (src is not null)
                    {
                        var res = EncodeBitmapSourceToOpaqueSafePng(src);
                        if (res is not null) return res;
                    }
                }

                return null;
            }
            catch (COMException) when (attempt < 2)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    public static (byte[] PngBytes, int Width, int Height)? EncodeGdiBitmapToOpaqueSafePng(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        if (w <= 0 || h <= 0) return null;

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
            }

            FixZeroAlphaChannelIfNeeded(pixels);
            return EncodeBgraPixelsToPng(pixels, w, h);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    public static (byte[] PngBytes, int Width, int Height)? EncodeBitmapSourceToOpaqueSafePng(BitmapSource src)
    {
        int w = src.PixelWidth;
        int h = src.PixelHeight;
        if (w <= 0 || h <= 0) return null;

        BitmapSource bgra = src.Format == PixelFormats.Bgra32
            ? src
            : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);

        int stride = w * 4;
        byte[] pixels = new byte[stride * h];
        bgra.CopyPixels(pixels, stride, 0);

        FixZeroAlphaChannelIfNeeded(pixels);
        return EncodeBgraPixelsToPng(pixels, w, h);
    }

    private static void FixZeroAlphaChannelIfNeeded(byte[] bgraPixels)
    {
        // Many third-party Windows screenshot tools fill BGR bytes cleanly and leave the 4th byte (Alpha) = 0x00.
        // If ALL pixels have Alpha == 0 while RGB pixels are non-zero (or image is completely invisible),
        // promote Alpha to 255 so the image renders visibly instead of as an invisible frame!
        bool anyNonZeroAlpha = false;
        for (int i = 3; i < bgraPixels.Length; i += 4)
        {
            if (bgraPixels[i] != 0)
            {
                anyNonZeroAlpha = true;
                break;
            }
        }

        if (!anyNonZeroAlpha)
        {
            for (int i = 3; i < bgraPixels.Length; i += 4)
                bgraPixels[i] = 255;
        }
    }

    private static (byte[] PngBytes, int Width, int Height) EncodeBgraPixelsToPng(byte[] pixels, int w, int h)
    {
        int stride = w * 4;
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        using var ms = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        enc.Save(ms);
        return (ms.ToArray(), w, h);
    }
}
