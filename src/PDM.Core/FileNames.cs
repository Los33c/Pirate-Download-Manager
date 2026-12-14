using System.Net.Http.Headers;
using System.Text;

namespace PDM.Core;

public static class Categories
{
    public const string General = "General";
    public static readonly (string Name, string[] Extensions)[] All =
    [
        ("Compressed", ["zip", "rar", "7z", "gz", "gzip", "tar", "bz2", "xz", "zst", "ace", "arj", "lzh", "sit", "sitx", "sea", "z", "iso", "img"]),
        ("Documents", ["doc", "docx", "pdf", "ppt", "pptx", "pps", "xls", "xlsx", "txt", "rtf", "odt", "epub", "csv"]),
        ("Music", ["mp3", "wav", "wma", "mpa", "ram", "ra", "aac", "aif", "m4a", "flac", "ogg", "opus"]),
        ("Programs", ["exe", "msi", "msix", "msu", "apk", "bat", "jar"]),
        ("Video", ["avi", "mpg", "mpe", "mpeg", "asf", "wmv", "mov", "qt", "rm", "mp4", "flv", "m4v", "webm", "ogv", "mkv", "ts", "3gp", "rmvb"]),
    ];

    public static string For(string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return All.FirstOrDefault(c => c.Extensions.Contains(ext)).Name ?? General;
    }
}

public static class FileNames
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
          "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    /// <summary>Turns anything a server or page supplies into a plain, safe file name (never a path).</summary>
    public static string Sanitize(string? name)
    {
        name ??= "";
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            if (!char.IsControl(c) && c is not ('\u202A' or '\u202B' or '\u202D' or '\u202E' or '\u2066' or '\u2067' or '\u2068'))
                sb.Append(Invalid.Contains(c) ? '_' : c);
        name = sb.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "download";
        if (Reserved.Contains(name.Split('.')[0])) name = "_" + name;
        if (name.Length > 200)
        {
            var ext = Path.GetExtension(name);
            if (ext.Length > 20) ext = "";
            name = name[..(200 - ext.Length)] + ext;
        }
        return name;
    }

    public static string FromUrl(Uri uri)
    {
        var last = uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..];
        return Sanitize(Uri.UnescapeDataString(last));
    }

    public static string? FromHeaders(HttpContentHeaders headers)
    {
        var cd = headers.ContentDisposition;
        var name = cd?.FileNameStar ?? cd?.FileName?.Trim('"');
        if (string.IsNullOrWhiteSpace(name) && headers.TryGetValues("Content-Disposition", out var raw))
        {
            // Header .NET refuses to parse (unquoted spaces, etc).
            var m = System.Text.RegularExpressions.Regex.Match(string.Join(";", raw), "filename\\s*=\\s*\"?([^\";]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) name = m.Groups[1].Value;
        }
        if (string.IsNullOrWhiteSpace(name)) return null;
        // Raw UTF-8 bytes arrive decoded as Latin-1.
        if (cd?.FileNameStar is null && name.Any(c => c is >= '\u0080' and <= '\u00ff') && name.All(c => c <= '\u00ff'))
        {
            try { name = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(name)); } catch (DecoderFallbackException) { }
        }
        if (name.Contains('%')) name = Uri.UnescapeDataString(name);
        return Sanitize(name);
    }

    public static string AddExtensionFromMime(string name, string? mime)
    {
        if (Path.HasExtension(name)) return name;
        var ext = mime?.ToLowerInvariant() switch
        {
            "application/zip" or "application/x-zip-compressed" => ".zip",
            "application/pdf" => ".pdf",
            "application/x-7z-compressed" => ".7z",
            "application/vnd.rar" or "application/x-rar-compressed" => ".rar",
            "application/gzip" or "application/x-gzip" => ".gz",
            "application/x-msdownload" or "application/vnd.microsoft.portable-executable" => ".exe",
            "application/vnd.android.package-archive" => ".apk",
            "audio/mpeg" => ".mp3",
            "video/mp4" => ".mp4",
            "video/webm" => ".webm",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "text/html" => ".html",
            "text/plain" => ".txt",
            _ => "",
        };
        return name + ext;
    }

    /// <summary>"file.zip" becomes "file_2.zip" when taken, the way IDM numbers duplicates.</summary>
    public static string Unique(string dir, string name, Func<string, bool>? alsoTaken = null)
    {
        bool Taken(string n) => File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n)) || alsoTaken?.Invoke(Path.Combine(dir, n)) == true;
        if (!Taken(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 2; ; i++)
            if (!Taken($"{stem}_{i}{ext}")) return $"{stem}_{i}{ext}";
    }
}

public static class Format
{
    public static string Size(long? bytes) => bytes switch
    {
        null => "",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.00}  KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.00}  MB",
        _ => $"{bytes / 1073741824.0:0.00}  GB",
    };

    public static string Speed(double bytesPerSecond) => bytesPerSecond < 1 ? "" : L.F("{0}/sec", Size((long)bytesPerSecond));

    public static string TimeLeft(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds > 99 * 86400) return "";
        var t = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if (t.TotalDays >= 1) return L.F("{0} day(s) {1} hour(s)", (int)t.TotalDays, t.Hours);
        if (t.TotalHours >= 1) return L.F("{0} hour(s) {1} min", t.Hours, t.Minutes);
        return t.TotalMinutes >= 1 ? L.F("{0} min {1} sec", t.Minutes, t.Seconds) : L.F("{0} sec", t.Seconds);
    }
}
