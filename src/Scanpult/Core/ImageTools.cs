using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Scanpult.Core;

/// <summary>Image steps before the text recognition: document look (levels + sharpening), rotation, JPEG output.</summary>
public static class ImageTools
{
    /// <summary>
    /// Paper becomes pure white (removes show-through), text black, gentle sharpening. Levels come from the page
    /// itself: the paper level is the 60th percentile of the brightness, the darkest ink the 0.3rd.
    /// </summary>
    public static void Enhance(string src, string dst, int rotate = 0)
    {
        using var input = new Bitmap(src);
        using var bmp = To24Bit(input);
        var w = bmp.Width;
        var h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        var stride = data.Stride;
        var px = new byte[stride * h];
        Marshal.Copy(data.Scan0, px, 0, px.Length);

        // brightness histogram
        var hist = new long[256];
        for (var y = 0; y < h; y++)
        {
            var row = y * stride;
            for (var x = 0; x < w; x++)
            {
                var i = row + x * 3;
                hist[(px[i] * 114 + px[i + 1] * 587 + px[i + 2] * 299) / 1000]++;
            }
        }
        var total = (long)w * h;
        int Percentile(double p)
        {
            var target = total * p / 100;
            long acc = 0;
            for (var v = 0; v < 256; v++)
            {
                acc += hist[v];
                if (acc >= target) return v;
            }
            return 255;
        }
        double paper = Percentile(60), ink = Percentile(0.3);
        var white = paper - 12;
        var black = ink + (white - ink) * 0.25;
        var span = Math.Max(1.0, white - black);
        var lut = new byte[256];
        for (var v = 0; v < 256; v++)
            lut[v] = (byte)Math.Round(Math.Pow(Math.Clamp((v - black) / span, 0, 1), 1.15) * 255);
        for (var i = 0; i < px.Length; i++) px[i] = lut[px[i]];

        // unsharp mask: out = v + 0.8 * (v - blur), only where the difference exceeds 2 (keeps paper clean)
        var blur = BoxBlur(BoxBlur(px, w, h, stride), w, h, stride);
        Parallel.For(0, h, y =>
        {
            var row = y * stride;
            for (var x = 0; x < w * 3; x++)
            {
                var i = row + x;
                var d = px[i] - blur[i];
                if (Math.Abs(d) > 2) px[i] = (byte)Math.Clamp(px[i] + 0.8 * d, 0, 255);
            }
        });

        Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
        Rotate(bmp, rotate);
        var dpi = input.HorizontalResolution > 1 ? input.HorizontalResolution : 300;
        var angle = SkewAngle(bmp);
        if (Math.Abs(angle) < 0.15)
        {
            SaveJpeg(bmp, dst, dpi);
            return;
        }
        using var straight = RotateFine(bmp, -angle);
        SaveJpeg(straight, dst, dpi);
    }

    /// <summary>
    /// Skew of the text lines in degrees (positive = lines fall to the right), found by the projection profile:
    /// at the right angle the row sums of dark pixels alternate most sharply between lines and gaps.
    /// </summary>
    public static double SkewAngle(Bitmap bmp)
    {
        // work on a quarter-size dark-pixel mask
        var scale = 4;
        int w = bmp.Width / scale, h = bmp.Height / scale;
        if (w < 50 || h < 50) return 0;
        using var small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(bmp, new Rectangle(0, 0, w, h));
        }
        var data = small.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var bytes = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        small.UnlockBits(data);
        var dark = new List<(int x, int y)>();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * data.Stride + x * 3;
                if ((bytes[i] * 114 + bytes[i + 1] * 587 + bytes[i + 2] * 299) / 1000 < 128) dark.Add((x, y));
            }
        if (dark.Count < 200) return 0;

        double Score(double deg)
        {
            var t = Math.Tan(deg * Math.PI / 180);
            var rows = new int[h * 2 + 2];
            foreach (var (x, y) in dark)
            {
                var r = (int)Math.Round(y - x * t) + h / 2;
                if (r >= 0 && r < rows.Length) rows[r]++;
            }
            double sum = 0;
            for (var r = 1; r < rows.Length; r++)
            {
                double d = rows[r] - rows[r - 1];
                sum += d * d;
            }
            return sum;
        }

        double best = 0, bestScore = Score(0);
        for (var deg = -3.0; deg <= 3.0001; deg += 0.25)
        {
            var sc = Score(deg);
            if (sc > bestScore) (best, bestScore) = (deg, sc);
        }
        var coarse = best;
        for (var deg = coarse - 0.25; deg <= coarse + 0.2501; deg += 0.05)
        {
            var sc = Score(deg);
            if (sc > bestScore) (best, bestScore) = (deg, sc);
        }
        return best;
    }

    /// <summary>Rotates by a small angle (degrees, clockwise positive) around the centre; uncovered corners become white.</summary>
    private static Bitmap RotateFine(Bitmap src, double deg)
    {
        var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        dst.SetResolution(src.HorizontalResolution, src.VerticalResolution);
        using var g = Graphics.FromImage(dst);
        g.Clear(Color.White);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        g.TranslateTransform(src.Width / 2f, src.Height / 2f);
        g.RotateTransform((float)deg);
        g.TranslateTransform(-src.Width / 2f, -src.Height / 2f);
        g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
        return dst;
    }

    /// <summary>Only rotates (clockwise) and saves as JPEG; used when the enhancement is switched off.</summary>
    public static void RotateCopy(string src, string dst, int rotate)
    {
        if (rotate % 360 == 0)
        {
            File.Copy(src, dst, true);
            return;
        }
        using var bmp = new Bitmap(src);
        var dpi = bmp.HorizontalResolution > 1 ? bmp.HorizontalResolution : 300;
        Rotate(bmp, rotate);
        SaveJpeg(bmp, dst, dpi);
    }

    private static void Rotate(Bitmap bmp, int rotate)
    {
        switch ((rotate % 360 + 360) % 360)
        {
            case 90: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
            case 180: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
            case 270: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
        }
    }

    private static Bitmap To24Bit(Bitmap src)
    {
        var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
        bmp.SetResolution(src.HorizontalResolution, src.VerticalResolution);
        using var g = Graphics.FromImage(bmp);
        g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height));
        return bmp;
    }

    /// <summary>3x3 box blur per channel (two passes approximate a small Gaussian).</summary>
    private static byte[] BoxBlur(byte[] src, int w, int h, int stride)
    {
        var dst = new byte[src.Length];
        Parallel.For(0, h, y =>
        {
            var y0 = Math.Max(0, y - 1);
            var y1 = Math.Min(h - 1, y + 1);
            for (var x = 0; x < w; x++)
            {
                var x0 = Math.Max(0, x - 1);
                var x1 = Math.Min(w - 1, x + 1);
                for (var c = 0; c < 3; c++)
                {
                    int sum = 0, n = 0;
                    for (var yy = y0; yy <= y1; yy++)
                    {
                        var row = yy * stride;
                        for (var xx = x0; xx <= x1; xx++)
                        {
                            sum += src[row + xx * 3 + c];
                            n++;
                        }
                    }
                    dst[y * stride + x * 3 + c] = (byte)(sum / n);
                }
            }
        });
        return dst;
    }

    public static void SaveJpeg(Bitmap bmp, string path, float dpi, long quality = 88)
    {
        bmp.SetResolution(dpi, dpi);
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bmp.Save(path, codec, ps);
    }
}
