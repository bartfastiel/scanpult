using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Scanpult.Core;

/// <summary>PDF work without external tools: merge, reorder/rotate/remove pages, image-only pages, words with positions.</summary>
public static class PdfTools
{
    /// <summary>Joins single-page PDFs into one file (written to a temp file first, then moved).</summary>
    public static void Merge(IEnumerable<string> pdfs, string outPdf)
    {
        using var dst = new PdfDocument();
        foreach (var path in pdfs)
        {
            using var src = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            foreach (var page in src.Pages) dst.AddPage(page);
        }
        SaveReplacing(dst, outPdf);
    }

    /// <summary>New page list: (original index, extra clockwise rotation). Pages not listed are removed; the text layer stays.</summary>
    public static void Edit(string pdf, IEnumerable<(int page, int rotate)> ops)
    {
        using var src = PdfReader.Open(new MemoryStream(File.ReadAllBytes(pdf)), PdfDocumentOpenMode.Import);
        using var dst = new PdfDocument();
        foreach (var (index, rotate) in ops)
        {
            var page = dst.AddPage(src.Pages[index]);
            page.Rotate = ((page.Rotate + rotate) % 360 + 360) % 360;
        }
        SaveReplacing(dst, pdf);
    }

    /// <summary>A page that is only the given JPEG (no text), sized by its resolution.</summary>
    public static void ImagePage(string jpeg, string outPdf, double dpi, int rotate = 0)
    {
        using var doc = new PdfDocument();
        AddImagePage(doc, jpeg, dpi, rotate);
        SaveReplacing(doc, outPdf);
    }

    private static void AddImagePage(PdfDocument doc, string jpeg, double dpi, int rotate)
    {
        using var img = XImage.FromFile(jpeg);
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(img.PixelWidth * 72.0 / dpi);
        page.Height = XUnit.FromPoint(img.PixelHeight * 72.0 / dpi);
        using (var g = XGraphics.FromPdfPage(page))
            g.DrawImage(img, 0, 0, page.Width.Point, page.Height.Point);
        if (rotate != 0) page.Rotate = rotate;
    }

    /// <summary>
    /// The scanned image of each page as a JPEG file (taken over as it is when the page holds a JPEG; otherwise the
    /// page is rendered), with the page's size and rotation.
    /// </summary>
    public static async Task<List<(string jpeg, double dpi, int rotate)>> ExtractPageImagesAsync(string pdf, string dir)
    {
        Directory.CreateDirectory(dir);
        var result = new List<(string, double, int)>();
        var bytes = await File.ReadAllBytesAsync(pdf);
        using var src = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        for (var i = 0; i < src.PageCount; i++)
        {
            var page = src.Pages[i];
            var path = Path.Combine(dir, $"page_{i + 1:000}.jpg");
            var widthPt = page.MediaBox.Width;
            var image = LargestImage(page);
            double dpi;
            if (image is { jpeg: { } data, width: > 0 })
            {
                await File.WriteAllBytesAsync(path, data);
                dpi = image.Value.width * 72.0 / widthPt;
            }
            else
            {
                dpi = 300;
                await RenderPageAsync(bytes, (uint)i, path, dpi, widthPt);
            }
            result.Add((path, dpi, page.Rotate));
        }
        return result;
    }

    private static (byte[]? jpeg, int width)? LargestImage(PdfPage page)
    {
        var xobjects = page.Resources?.Elements.GetDictionary("/XObject");
        if (xobjects is null) return null;
        (byte[]? jpeg, int width)? best = null;
        var bestArea = 0L;
        foreach (var key in xobjects.Elements.Keys)
        {
            if (xobjects.Elements[key] is not PdfReference { Value: PdfDictionary dict }) continue;
            if (dict.Elements.GetName("/Subtype") != "/Image") continue;
            var w = dict.Elements.GetInteger("/Width");
            var h = dict.Elements.GetInteger("/Height");
            if ((long)w * h <= bestArea) continue;
            bestArea = (long)w * h;
            var filter = dict.Elements["/Filter"];
            var isJpeg = filter is PdfName { Value: "/DCTDecode" } || (filter is PdfArray { Elements.Count: 1 } arr && arr.Elements[0] is PdfName { Value: "/DCTDecode" });
            best = (isJpeg ? dict.Stream?.Value : null, w);
        }
        return best;
    }

    private static async Task RenderPageAsync(byte[] pdf, uint index, string jpegPath, double dpi, double widthPt)
    {
        using var mem = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await mem.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(pdf));
        mem.Seek(0);
        var doc = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(mem);
        using var page = doc.GetPage(index);
        using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(png, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)(widthPt / 72.0 * dpi) });
        using var bmp = new System.Drawing.Bitmap(png.AsStreamForRead());
        ImageTools.SaveJpeg(bmp, jpegPath, (float)dpi, 90);
    }

    /// <summary>Rebuilds the PDF from its page images: no text layer (e.g. handwriting that OCR turned into nonsense).</summary>
    public static async Task StripTextAsync(string pdf)
    {
        var dir = Path.Combine(AppPaths.WorkDir, "strip-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pages = await ExtractPageImagesAsync(pdf, dir);
            using var doc = new PdfDocument();
            foreach (var (jpeg, dpi, rotate) in pages) AddImagePage(doc, jpeg, dpi, rotate);
            SaveReplacing(doc, pdf);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    /// <summary>Recognizes the text again (other language) as the pages are shown now (rotation applied to the image).</summary>
    public static async Task ReocrAsync(string pdf, string lang)
    {
        var dir = Path.Combine(AppPaths.WorkDir, "reocr-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pages = await ExtractPageImagesAsync(pdf, dir);
            var parts = new string[pages.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, pages.Count), new ParallelOptions { MaxDegreeOfParallelism = OcrSession.Workers }, async (i, ct) =>
            {
                var (jpeg, dpi, rotate) = pages[i];
                var upright = Path.Combine(dir, $"upright_{i + 1:000}.jpg");
                ImageTools.RotateCopy(jpeg, upright, rotate);
                var part = Path.Combine(dir, $"ocr_{i + 1:000}.pdf");
                await Tesseract.OcrToPdfAsync(upright, lang, (int)Math.Round(dpi), part, ct);
                parts[i] = part;
            });
            Merge(parts, pdf);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    /// <summary>Recognized words per page, boxes normalized to the displayed (rotated) page, 0..1 from top-left.</summary>
    public static List<List<OcrWord>> ReadWords(string pdf)
    {
        var pages = new List<List<OcrWord>>();
        // read an unrotated copy (positions in the page's own space), then apply each page's rotation
        var rotations = new List<int>();
        var unrotated = new MemoryStream();
        using (var src = PdfReader.Open(new MemoryStream(File.ReadAllBytes(pdf)), PdfDocumentOpenMode.Modify))
        {
            foreach (var p in src.Pages)
            {
                rotations.Add(((p.Rotate % 360) + 360) % 360);
                p.Rotate = 0;
            }
            src.Save(unrotated, false);
        }
        unrotated.Position = 0;
        using var doc = UglyToad.PdfPig.PdfDocument.Open(unrotated);
        foreach (var page in doc.GetPages())
        {
            var rot = rotations[page.Number - 1];
            var box = page.MediaBox.Bounds;
            double w = box.Width, h = box.Height;
            var words = new List<OcrWord>();
            // Own word split (OCR text layers are often slightly skewed, which trips PdfPig's word extractors):
            // letters come in reading order; a word ends at a space or a line change.
            var cur = new System.Text.StringBuilder();
            double l = 0, bt = 0, r = 0, t = 0;
            UglyToad.PdfPig.Core.PdfRectangle? prev = null;
            void Flush()
            {
                if (cur.Length > 0 && !string.IsNullOrWhiteSpace(cur.ToString()))
                {
                    // unrotated, top-left normalized; then the page rotation (clockwise) as the viewer shows it
                    double x0 = (l - box.Left) / w, y0 = (box.Top - t) / h, x1 = (r - box.Left) / w, y1 = (box.Top - bt) / h;
                    (x0, y0, x1, y1) = rot switch
                    {
                        90 => (1 - y1, x0, 1 - y0, x1),
                        180 => (1 - x1, 1 - y1, 1 - x0, 1 - y0),
                        270 => (y0, 1 - x1, y1, 1 - x0),
                        _ => (x0, y0, x1, y1),
                    };
                    words.Add(new OcrWord(cur.ToString().Trim(), x0, y0, x1 - x0, y1 - y0));
                }
                cur.Clear();
            }
            foreach (var letter in page.Letters)
            {
                if (string.IsNullOrWhiteSpace(letter.Value))
                {
                    Flush();
                    prev = null;
                    continue;
                }
                var g = letter.GlyphRectangle;
                if (prev is { } pg)
                {
                    var height = Math.Max(Math.Max(g.Top - g.Bottom, pg.Top - pg.Bottom), 1e-6);
                    var newLine = Math.Abs((g.Bottom + g.Top) / 2 - (pg.Bottom + pg.Top) / 2) > height * 0.5;
                    if (newLine || g.Left < pg.Left - height * 0.1) Flush();
                }
                if (cur.Length == 0) (l, bt, r, t) = (g.Left, g.Bottom, g.Right, g.Top);
                else (l, bt, r, t) = (Math.Min(l, g.Left), Math.Min(bt, g.Bottom), Math.Max(r, g.Right), Math.Max(t, g.Top));
                cur.Append(letter.Value);
                prev = g;
            }
            Flush();
            pages.Add(words);
        }
        return pages;
    }

    private static void SaveReplacing(PdfDocument doc, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var tmp = target + ".part";
        doc.Save(tmp);
        File.Move(tmp, target, overwrite: true);
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
