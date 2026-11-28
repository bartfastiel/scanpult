using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Scanpult.Core;

/// <summary>Same blank-page rule as pipeline.py: share of pixels darker than 160, margins ignored, below 0.05 %.</summary>
public static class ImageCheck
{
    public static bool IsBlank(string path) => InkFraction(path) < 0.0005;

    public static double InkFraction(string path)
    {
        try
        {
            using var src = new Bitmap(path);
            int mx = (int)(src.Width * 0.04), my = (int)(src.Height * 0.04);
            var crop = new Rectangle(mx, my, src.Width - 2 * mx, src.Height - 2 * my);
            int w = Math.Max(1, crop.Width / 4), h = Math.Max(1, crop.Height / 4);
            using var small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(src, new Rectangle(0, 0, w, h), crop, GraphicsUnit.Pixel);
            }
            var data = small.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var bytes = new byte[data.Stride * h];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                long dark = 0;
                for (var y = 0; y < h; y++)
                {
                    var row = y * data.Stride;
                    for (var x = 0; x < w; x++)
                    {
                        var i = row + x * 3;
                        var lum = (bytes[i] * 114 + bytes[i + 1] * 587 + bytes[i + 2] * 299) / 1000;
                        if (lum < 160) dark++;
                    }
                }
                return (double)dark / ((long)w * h);
            }
            finally
            {
                small.UnlockBits(data);
            }
        }
        catch
        {
            return 1; // unreadable: never treat as blank
        }
    }
}
