using System.Diagnostics;
using System.Text.RegularExpressions;
using Scanpult.Core;

// Usage: dotnet run -c Release --project tools/OcrCheck -- <truth.txt> <page1.jpg> [page2.jpg ...]
// Runs the OCR session on scanned pages (blank check, orientation, deskew, enhancement, Tesseract) and compares the
// recognized text per page with the ground truth: character similarity and the differing words.
if (args.Length < 2)
{
    Console.WriteLine("usage: OcrCheck <truth.txt> <page1.jpg> [page2.jpg ...]");
    return 2;
}
static string Norm(string s) => Regex.Replace(s, @"\s+", " ").Trim();
var truth = File.ReadAllText(args[0]).Split("=== page ").Skip(1).Select(b => Regex.Replace(Norm(b), @"^\d+ ", "")).ToList();
var outPdf = Path.Combine(Path.GetTempPath(), "scanpult-ocrcheck.pdf");

var settings = new Settings { Language = "auto", Enhance = true, RemoveBlankPages = true };
var sw = Stopwatch.StartNew();
using (var session = new OcrSession(settings))
{
    for (var i = 1; i < args.Length; i++) session.AddPage(i, args[i]);
    var r = await session.FinishAsync(outPdf, CancellationToken.None);
    Console.WriteLine($"{r.Pages} of {r.Total} pages kept (blank: {string.Join(", ", r.BlankPages)}), {sw.Elapsed.TotalSeconds:0.0} s");
    if (!r.Ok) { Console.WriteLine(r.Message); return 1; }
}

var pages = PdfTools.ReadWords(outPdf);
for (var i = 0; i < Math.Min(pages.Count, truth.Count); i++)
{
    var got = Norm(string.Join(" ", pages[i].Select(w => w.Text)));
    Console.WriteLine($"page {i + 1}: {Similarity(truth[i], got) * 100:0.00} %");
    foreach (var (a, b) in WordDiff(truth[i].Split(' '), got.Split(' '))) Console.WriteLine($"   '{a}' -> '{b}'");
}
return 0;

// 1 - Levenshtein distance / longer length
static double Similarity(string a, string b)
{
    var prev = new int[b.Length + 1];
    var cur = new int[b.Length + 1];
    for (var j = 0; j <= b.Length; j++) prev[j] = j;
    for (var i = 1; i <= a.Length; i++)
    {
        cur[0] = i;
        for (var j = 1; j <= b.Length; j++)
            cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        (prev, cur) = (cur, prev);
    }
    return 1 - (double)prev[b.Length] / Math.Max(1, Math.Max(a.Length, b.Length));
}

// differing stretches of words (longest common subsequence)
static IEnumerable<(string, string)> WordDiff(string[] a, string[] b)
{
    var l = new int[a.Length + 1, b.Length + 1];
    for (var i = a.Length - 1; i >= 0; i--)
        for (var j = b.Length - 1; j >= 0; j--)
            l[i, j] = a[i] == b[j] ? l[i + 1, j + 1] + 1 : Math.Max(l[i + 1, j], l[i, j + 1]);
    int x = 0, y = 0;
    var da = new List<string>();
    var db = new List<string>();
    while (x < a.Length || y < b.Length)
    {
        if (x < a.Length && y < b.Length && a[x] == b[y])
        {
            if (da.Count + db.Count > 0) { yield return (string.Join(' ', da), string.Join(' ', db)); da.Clear(); db.Clear(); }
            x++; y++;
        }
        else if (y < b.Length && (x == a.Length || l[x, y + 1] >= l[x + 1, y])) db.Add(b[y++]);
        else da.Add(a[x++]);
    }
    if (da.Count + db.Count > 0) yield return (string.Join(' ', da), string.Join(' ', db));
}
