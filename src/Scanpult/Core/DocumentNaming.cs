using System.Text;

namespace Scanpult.Core;

public static class DocumentNaming
{
    /// <summary>Generic name: 2026-11-28_0081.</summary>
    public static string Generic(DateTime date, int number) => $"{date:yyyy-MM-dd}_{number:0000}";

    /// <summary>User name -> safe file name, exactly as typed (no date added).</summary>
    public static string FromUserName(DateTime date, string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        var clean = sb.ToString().Trim().TrimEnd('.');
        if (clean.Length > 120) clean = clean[..120].Trim();
        if (clean.Length == 0) return Generic(date, 0);
        return clean;
    }

    /// <summary>Returns a path in <paramref name="folder"/> that does not exist yet.</summary>
    public static string Unique(string folder, string baseName)
    {
        var path = Path.Combine(folder, baseName + ".pdf");
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{baseName} ({i}).pdf");
        return path;
    }
}
