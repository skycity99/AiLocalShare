using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AiLocalShare.App.Media;

/// <summary>
/// Fast sender-side BGRA32 compositor that overlays a rounded-corner camera PiP bubble
/// with a subtle white border onto a shared screen frame in one single stream.
/// Zero protocol changes and fully captured by MP4 call recording.
/// </summary>
public static class CameraPipCompositor
{
    public static void Composite(
        RawVideoFrame screenFrame,
        RawVideoFrame cameraFrame,
        string corner,
        string sizePreset,
        bool mirrorCamera)
    {
        int sw = screenFrame.Width;
        int sh = screenFrame.Height;
        int cw = cameraFrame.Width;
        int ch = cameraFrame.Height;
        if (sw < 160 || sh < 120 || cw < 16 || ch < 16) return;

        double widthRatio = sizePreset switch
        {
            "Small" => 0.15,
            "Large" => 0.27,
            _ => 0.21 // Medium
        };

        int pipW = Math.Clamp((int)Math.Round(sw * widthRatio), 120, sw / 2);
        int pipH = Math.Clamp((int)Math.Round(pipW * (double)ch / Math.Max(1, cw)), 72, sh / 2);
        int margin = Math.Clamp((int)Math.Round(Math.Min(sw, sh) * 0.028), 10, 32);

        int dstX = corner switch
        {
            "BottomLeft" or "TopLeft" => margin,
            _ => sw - pipW - margin
        };
        int dstY = corner switch
        {
            "TopLeft" or "TopRight" => margin,
            _ => sh - pipH - margin
        };

        int radius = Math.Clamp(Math.Min(pipW, pipH) / 10, 8, 18);
        int borderPx = 2;

        // Precompute rounded rectangle bounds and copy pixels with nearest/bilinear-lite sampling
        byte[] dst = screenFrame.BgraData;
        byte[] src = cameraFrame.BgraData;
        int dstStride = sw * 4;
        int srcStride = cw * 4;
        int rOuterSq = radius * radius;

        for (int y = -borderPx; y < pipH + borderPx; y++)
        {
            int py = dstY + y;
            if ((uint)py >= (uint)sh) continue;

            for (int x = -borderPx; x < pipW + borderPx; x++)
            {
                int px = dstX + x;
                if ((uint)px >= (uint)sw) continue;

                // Signed corner distance check for smooth rounded border
                int dxCorner = 0;
                int dyCorner = 0;
                if (x < radius) dxCorner = radius - x;
                else if (x >= pipW - radius) dxCorner = x - (pipW - radius - 1);
                if (y < radius) dyCorner = radius - y;
                else if (y >= pipH - radius) dyCorner = y - (pipH - radius - 1);

                bool isBorder = x < 0 || y < 0 || x >= pipW || y >= pipH;
                if (dxCorner > 0 && dyCorner > 0)
                {
                    int distSq = dxCorner * dxCorner + dyCorner * dyCorner;
                    int rBorder = radius + borderPx;
                    if (distSq > rBorder * rBorder)
                        continue;
                    if (distSq > rOuterSq)
                        isBorder = true;
                }

                int dstIdx = py * dstStride + px * 4;
                if (isBorder)
                {
                    // Soft translucent white ring
                    dst[dstIdx] = (byte)((dst[dstIdx] + 255 * 2) / 3);
                    dst[dstIdx + 1] = (byte)((dst[dstIdx + 1] + 255 * 2) / 3);
                    dst[dstIdx + 2] = (byte)((dst[dstIdx + 2] + 255 * 2) / 3);
                    dst[dstIdx + 3] = 255;
                    continue;
                }

                int sx = (int)((long)x * cw / pipW);
                int sy = (int)((long)y * ch / pipH);
                if (mirrorCamera) sx = cw - 1 - sx;
                sx = Math.Clamp(sx, 0, cw - 1);
                sy = Math.Clamp(sy, 0, ch - 1);

                int srcIdx = sy * srcStride + sx * 4;
                dst[dstIdx] = src[srcIdx];
                dst[dstIdx + 1] = src[srcIdx + 1];
                dst[dstIdx + 2] = src[srcIdx + 2];
                dst[dstIdx + 3] = 255;
            }
        }
    }
}
