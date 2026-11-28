using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scanpult.Core;

/// <summary>A date found in the recognized text, with its position on the page (normalized 0..1).</summary>
public sealed record DateCandidate(DateTime Date, int Page, double X, double Y, double W, double H, string Text, double Score);

/// <summary>
/// Finds dates in OCR words (German and English, numeric and with month names) and ranks the likely letter date first.
/// Purely local, rule based.
/// </summary>
public static partial class DateFinder
{
    private static readonly Dictionary<string, int> Months = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jan"] = 1, ["januar"] = 1, ["jänner"] = 1, ["january"] = 1,
        ["feb"] = 2, ["febr"] = 2, ["februar"] = 2, ["february"] = 2,
        ["mär"] = 3, ["märz"] = 3, ["maerz"] = 3, ["mar"] = 3, ["march"] = 3,
        ["apr"] = 4, ["april"] = 4,
        ["mai"] = 5, ["may"] = 5,
        ["jun"] = 6, ["juni"] = 6, ["june"] = 6,
        ["jul"] = 7, ["juli"] = 7, ["july"] = 7,
        ["aug"] = 8, ["august"] = 8,
        ["sep"] = 9, ["sept"] = 9, ["september"] = 9,
        ["okt"] = 10, ["oktober"] = 10, ["oct"] = 10, ["october"] = 10,
        ["nov"] = 11, ["november"] = 11,
        ["dez"] = 12, ["dezember"] = 12, ["dec"] = 12, ["december"] = 12,
    };

    private const string MonthNames = "januar|jänner|january|jan|februar|february|febr|feb|märz|maerz|march|mär|mar|april|apr|mai|may|juni|june|jun|juli|july|jul|august|aug|september|sept|sep|oktober|october|okt|oct|november|nov|dezember|december|dez|dec";

    // 14.11.2026 · 14.11.26 · 4.1.2026
    [GeneratedRegex(@"(?<!\d)(?<d>[0-3]?\d)\s?[.\/]\s?(?<m>[01]?\d)\s?[.\/]\s?(?<y>(?:19|20)\d{2}|\d{2})(?!\d)")]
    private static partial Regex NumericDmy();

    // 2026-11-14
    [GeneratedRegex(@"(?<!\d)(?<y>(?:19|20)\d{2})-(?<m>[01]?\d)-(?<d>[0-3]?\d)(?!\d)")]
    private static partial Regex Iso();

    // 14. November 2026 · 14 Nov 2026 · 14. Nov. 2026
    [GeneratedRegex(@"(?<!\d)(?<d>[0-3]?\d)\.?\s+(?<mon>" + MonthNames + @")\.?\s+(?<y>(?:19|20)\d{2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex DayMonthName();

    // November 14, 2026
    [GeneratedRegex(@"(?<mon>" + MonthNames + @")\.?\s+(?<d>[0-3]?\d)(?:st|nd|rd|th)?,?\s+(?<y>(?:19|20)\d{2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex MonthNameDay();

    [GeneratedRegex(@"(?i)\b(datum|date|den|vom|dated)\s*:?\s*$")]
    private static partial Regex GoodBefore();

    [GeneratedRegex(@"(?i)(bis(\s+zum)?|fällig\w*|faellig\w*|zahlbar|geboren|geb\.|gültig\w*|gueltig\w*|ablauf\w*|zeitraum|leistungszeitraum|frist|spätestens|valuta|due|until|expires?)\s*(am|zum|:)?\s*$")]
    private static partial Regex BadBefore();

    [GeneratedRegex(@"[A-ZÄÖÜ][\wäöüß\-]+,\s*(den\s*)?$")]
    private static partial Regex CityComma();

    /// <summary>All candidates, best first. <paramref name="reference"/> is the scan date (dates far after it are unlikely).</summary>
    public static List<DateCandidate> Find(List<List<OcrWord>> pages, DateTime reference)
    {
        var found = new List<DateCandidate>();
        for (var p = 0; p < pages.Count; p++)
        {
            foreach (var line in Lines(pages[p]))
            {
                // line text with a map from character index to word
                var sb = new StringBuilder();
                var owner = new List<int>();
                for (var i = 0; i < line.Count; i++)
                {
                    if (i > 0) { sb.Append(' '); owner.Add(-1); }
                    foreach (var _ in line[i].Text) owner.Add(i);
                    sb.Append(line[i].Text);
                }
                var text = sb.ToString();
                foreach (var (rx, kind) in new (Regex, int)[] { (NumericDmy(), 0), (Iso(), 1), (DayMonthName(), 2), (MonthNameDay(), 3) })
                {
                    foreach (Match m in rx.Matches(text))
                    {
                        if (!TryDate(m, kind, out var date)) continue;
                        var words = Enumerable.Range(m.Index, m.Length).Select(i => owner[i]).Where(i => i >= 0).Distinct().Select(i => line[i]).ToList();
                        if (words.Count == 0) continue;
                        var x0 = words.Min(w => w.X); var y0 = words.Min(w => w.Y);
                        var x1 = words.Max(w => w.X + w.W); var y1 = words.Max(w => w.Y + w.H);
                        var before = text[..m.Index];
                        var score = Score(date, reference, p, x0, y0, before, line.Count, kind);
                        if (found.Any(f => f.Page == p && Math.Abs(f.X - x0) < 0.01 && Math.Abs(f.Y - y0) < 0.01)) continue;
                        found.Add(new DateCandidate(date, p, x0, y0, x1 - x0, y1 - y0, m.Value, score));
                    }
                }
            }
        }
        // equal score: earlier page, then higher up on the page
        return found.OrderByDescending(f => f.Score).ThenBy(f => f.Page).ThenBy(f => f.Y).ToList();
    }

    private static bool TryDate(Match m, int kind, out DateTime date)
    {
        date = default;
        if (!int.TryParse(m.Groups["d"].Value, out var d) || !int.TryParse(m.Groups["y"].Value, out var y)) return false;
        int mo;
        if (kind >= 2)
        {
            var name = m.Groups["mon"].Value.TrimEnd('.');
            if (!Months.TryGetValue(name, out mo)) return false;
        }
        else if (!int.TryParse(m.Groups["m"].Value, out mo)) return false;
        if (y < 100) y += y > 50 ? 1900 : 2000;
        if (mo is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return false;
        date = new DateTime(y, mo, d);
        return true;
    }

    private static double Score(DateTime date, DateTime reference, int page, double x, double y, string before, int wordsInLine, int kind)
    {
        double s = 0;
        if (date > reference.AddDays(14)) s -= 3;            // letters are not dated in the future
        else if (date < reference.AddYears(-5)) s -= 1.5;     // old dates: often contract starts, birthdays
        else s += 1;
        if (page == 0) s += 2;
        if (y < 0.4) s += 1.5;                                // letter dates sit in the upper part
        if (x > 0.5) s += 1;                                  // ... usually on the right
        if (wordsInLine <= 4) s += 1;                         // a date alone on its line
        if (GoodBefore().IsMatch(before)) s += 2.5;
        if (CityComma().IsMatch(before)) s += 3;              // "München, den 14.11.2026"
        if (BadBefore().IsMatch(before)) s -= 4;              // "zahlbar bis 15.12.2026"
        if (kind == 2) s += 0.3;                              // "14. November 2026" is typical for letters
        return s;
    }

    private static IEnumerable<List<OcrWord>> Lines(List<OcrWord> words)
    {
        var lines = new List<List<OcrWord>>();
        foreach (var wd in words.OrderBy(x => x.Y + x.H / 2).ThenBy(x => x.X))
        {
            var cy = wd.Y + wd.H / 2;
            var line = lines.FirstOrDefault(l => Math.Abs(l.Average(x => x.Y + x.H / 2) - cy) < Math.Max(wd.H, l.Average(x => x.H)) * 0.5);
            if (line is null) lines.Add([wd]);
            else line.Add(wd);
        }
        foreach (var l in lines) l.Sort((a, b) => a.X.CompareTo(b.X));
        return lines;
    }
}
