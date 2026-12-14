using System.Globalization;

namespace PDM.Core;

/// <summary>
/// Translations. The English text is the key, and lang\&lt;culture&gt;.json next to the program maps it to another language.
/// Adding a file there adds the language; whatever it does not contain stays English.
/// </summary>
public static class L
{
    private static volatile Dictionary<string, string> _texts = [];
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "lang");
    private static string FileOf(string code) => Path.Combine(Folder, code + ".json");

    public static string Code { get; private set; } = "en";
    public static bool IsRightToLeft { get; private set; }

    /// <summary>Every language that can be chosen, under its own name.</summary>
    public static (string Code, string Name)[] Languages()
    {
        var found = new List<(string Code, string Name)> { ("en", "English") };
        if (Directory.Exists(Folder))
            foreach (var f in Directory.EnumerateFiles(Folder, "*.json"))
            {
                var code = Path.GetFileNameWithoutExtension(f);
                try
                {
                    var c = CultureInfo.GetCultureInfo(code);
                    found.Add((code, c.TextInfo.ToTitleCase(c.NativeName)));
                }
                catch (CultureNotFoundException) { }
            }
        return [.. found.DistinctBy(l => l.Code).OrderBy(l => l.Name, StringComparer.InvariantCultureIgnoreCase)];
    }

    /// <summary>Switches to a language; an empty code follows Windows. Regional variants fall back to their parent (pt-AO to pt).</summary>
    public static void Use(string? code)
    {
        CultureInfo culture;
        try { culture = string.IsNullOrEmpty(code) ? CultureInfo.CurrentUICulture : CultureInfo.GetCultureInfo(code); }
        catch (CultureNotFoundException) { culture = CultureInfo.CurrentUICulture; }
        // Windows says Bokmål or Nynorsk, and neither has "no" as its parent.
        if (culture.TwoLetterISOLanguageName is "nb" or "nn") culture = CultureInfo.GetCultureInfo("no");
        for (var c = culture; c.Name.Length > 0 && c.Name != "en"; c = c.Parent)
        {
            if (!File.Exists(FileOf(c.Name)) || JsonFile.Load(FileOf(c.Name), CoreJson.Default.DictionaryStringString) is not { } texts) continue;
            (_texts, Code, IsRightToLeft) = (texts, c.Name, c.TextInfo.IsRightToLeft);
            return;
        }
        (_texts, Code, IsRightToLeft) = ([], "en", false);
    }

    public static string T(string english) => _texts.TryGetValue(english, out var t) && t.Length > 0 ? t : english;

    public static string F(string english, params object?[] args)
    {
        try { return string.Format(T(english), args); }
        catch (FormatException) { return string.Format(english, args); } // a bad placeholder in a translation
    }

    public static string Date(DateTime d) => d.ToString(Code == "en" ? "MMM dd yyyy" : "d");
}
