using System.Text.RegularExpressions;

namespace PDM.Core;

/// <summary>Finds web addresses in pasted text.</summary>
public static partial class Links
{
    [GeneratedRegex("""https?://[^\s"'<>]+""", RegexOptions.IgnoreCase)] private static partial Regex Address();

    /// <summary>Addresses as they are written, with where they start.</summary>
    internal static IEnumerable<(int At, string Address)> Places(string text) => Address().Matches(text).Where(m => m.Length < 4096).Select(m => (m.Index, m.Value));

    /// <summary>Every http(s) address in the text once, in order.</summary>
    public static string[] In(string text) =>
    [
        .. Address().Matches(text).Select(m => m.Value).Where(a => a.Length < 4096)
            .Select(a => Uri.TryCreate(a, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.AbsoluteUri : null).OfType<string>().Distinct(),
    ];
}
