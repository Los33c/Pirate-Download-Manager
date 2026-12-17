using System.Net;
using System.Text.RegularExpressions;

namespace PDM.Core;

/// <summary>
/// Finds links and buttons by the text people see on them, and works out what clicking one would ask the server for.
/// Reads the HTML only, without running scripts; pages that need those are for the browser window.
/// </summary>
public static partial class HostPage
{
    /// <summary>What a click sends.</summary>
    public sealed record Request(Uri Address, bool Post, List<KeyValuePair<string, string>> Fields);

    private sealed class Form
    {
        public string? Id, Action, Method;
        public readonly List<KeyValuePair<string, string>> Fields = [];
        public int Start, End = int.MaxValue;
    }

    private sealed record Clickable(string Text, Dictionary<string, string> Attributes, bool IsLink, Form? Form);

    private const int Timeout = 2000;
    [GeneratedRegex(@"<!--.*?-->|<(script|style|noscript|template)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, Timeout)]
    private static partial Regex Unseen();
    [GeneratedRegex("""<(/?)([a-z][a-z0-9]*)\b((?>"[^"]*"|'[^']*'|[^'">])*)>""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex Tag();
    [GeneratedRegex("""([\w:-]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+)))?""", RegexOptions.None, Timeout)]
    private static partial Regex Attribute();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();
    [GeneratedRegex("""g-recaptcha|h-?captcha|cf-turnstile|challenges\.cloudflare\.com|cf-chl|recaptcha/api|data-sitekey|["'\s/_-]captcha["'\s/_.-]""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex CaptchaMark();
    [GeneratedRegex(@"<script\b", RegexOptions.IgnoreCase)] private static partial Regex ScriptTag();

    public static bool HasCaptcha(string html) => CaptchaMark().IsMatch(html);
    public static bool HasScript(string html) => ScriptTag().IsMatch(html);

    private static Dictionary<string, string> Attributes(string tag)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in Attribute().Matches(tag))
            found.TryAdd(a.Groups[1].Value, WebUtility.HtmlDecode(a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value));
        return found;
    }

    private static string Clean(string text) => Space().Replace(WebUtility.HtmlDecode(text), " ").Trim();

    /// <summary>The request a click on the link or button makes. <paramref name="text"/> is what it says, or #id.</summary>
    /// <exception cref="HostException">It is not there, or only a browser can press it.</exception>
    public static Request Click(string html, Uri page, string text)
    {
        var wanted = Clean(text);
        // Exactly that text wins over a longer one, so "Download" is not mistaken for "Downloads" in a menu.
        var matches = Clickables(html).Select(c => (Item: c, Rank: Rank(c, wanted))).Where(c => c.Rank > 0).OrderByDescending(c => c.Rank).Select(c => c.Item).ToArray();
        if (matches.Length == 0) throw Missing(html, wanted, page);
        foreach (var c in matches)
        {
            if (c.Attributes.ContainsKey("disabled")) continue;
            if (c.IsLink)
            {
                var href = c.Attributes.GetValueOrDefault("href")?.Trim() ?? "";
                if (href.Length > 0 && href[0] != '#' && Web(page, href) is { } link) return new(link, false, []);
            }
            else if (c.Form is { } form)
            {
                // Sending the form without the answer would only fail, so leave it to the user.
                var inside = html[form.Start..Math.Min(form.End, html.Length)];
                if (HasCaptcha(inside)) throw Captcha();
                if (Web(page, c.Attributes.GetValueOrDefault("formaction") ?? form.Action ?? "") is not { } action) continue;
                var fields = form.Fields.ToList();
                if (c.Attributes.GetValueOrDefault("name") is { Length: > 0 } name) fields.Add(new(name, c.Attributes.GetValueOrDefault("value") ?? ""));
                var post = (c.Attributes.GetValueOrDefault("formmethod") ?? form.Method)?.Equals("post", StringComparison.OrdinalIgnoreCase) == true;
                return new(action, post, fields);
            }
        }
        throw HasCaptcha(html) ? Captcha() : Script();
    }

    public static HostException Captcha() => new(L.T("The site asks for a CAPTCHA."), true);
    public static HostException Script() => new(L.T("The site needs JavaScript."), true);

    /// <summary>Something expected is not on the page. With a CAPTCHA or scripts on it, a browser may still show it.</summary>
    public static HostException Missing(string html, string what, Uri page) =>
        HasCaptcha(html) ? Captcha() : new(L.F("Could not find \"{0}\" on {1}.", what, page.AbsoluteUri), HasScript(html));

    private static Uri? Web(Uri page, string address) =>
        Uri.TryCreate(page, address.Length == 0 ? page.AbsoluteUri : address, out var u) && u.Scheme is "http" or "https" ? u : null;

    /// <summary>A file size, such as 235.7MB or (1,2 GiB). Also used in the browser window, so it has to mean the same in JavaScript.</summary>
    public const string SizePattern = @"[(\[]?(?<![\p{L}\p{N}.,])\d+(?:[.,]\d+)*\s?(?:bytes|[kmgt]i?b|[kmg]o|[кмгт]б)(?![\p{L}\p{N}])[)\]]?";
    [GeneratedRegex(SizePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout)] private static partial Regex Size();

    /// <summary>
    /// How well a button's text fits the wanted one, 0 for not at all. Buttons often show the size of the file, which is another one
    /// for every link, so what differs in nothing but that still fits, only less well.
    /// </summary>
    public static int Rank(string text, string wanted)
    {
        if (Fit(text, wanted) is > 0 and var fit) return fit + 3;
        var sizeless = Clean(Size().Replace(wanted, " "));
        return sizeless.Length == wanted.Length ? 0
            : sizeless.Length > 0 ? Fit(Clean(Size().Replace(text, " ")), sizeless)
            : Clean(Size().Replace(text, " ")).Length == 0 && text.Length > 0 ? 3 : 0; // nothing but a size
    }

    private static int Fit(string text, string wanted) =>
        wanted.Length == 0 ? 0
        : text.Equals(wanted, StringComparison.OrdinalIgnoreCase) ? 3
        : text.StartsWith(wanted + " ", StringComparison.OrdinalIgnoreCase) ? 2
        : text.Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    private static int Rank(Clickable c, string wanted) =>
        wanted.StartsWith('#') ? c.Attributes.GetValueOrDefault("id") == wanted[1..] ? 6 : 0 : Rank(c.Text, wanted);

    private static List<Clickable> Clickables(string html)
    {
        // Blanked, not removed, so positions stay those of the original.
        var seen = Unseen().Replace(html, m => new string(' ', m.Length));
        var forms = new List<Form>();
        var found = new List<(string Text, Dictionary<string, string> Attributes, bool IsLink, Form? Form)>();
        Form? form = null;
        (string Name, int Start, string Alt, Dictionary<string, string> Attributes)? open = null;
        foreach (Match m in Tag().Matches(seen))
        {
            var name = m.Groups[2].Value.ToLowerInvariant();
            var closing = m.Groups[1].Length > 0;
            if (closing)
            {
                if (open is { } o && o.Name == name)
                {
                    var text = Clean(Tag().Replace(seen[o.Start..m.Index], " ") + " " + o.Alt);
                    if (text.Length == 0) text = Clean(o.Attributes.GetValueOrDefault("title") ?? o.Attributes.GetValueOrDefault("aria-label") ?? "");
                    var type = o.Attributes.GetValueOrDefault("type");
                    var plain = name == "button" && type?.Equals("button", StringComparison.OrdinalIgnoreCase) == true; // does nothing without a script
                    found.Add((text, o.Attributes, name == "a", plain ? null : form));
                    open = null;
                }
                if (name == "form" && form is not null) { form.End = m.Index; form = null; }
                continue;
            }
            if (name is not ("a" or "button" or "form" or "input" or "img")) continue;
            var a = Attributes(m.Groups[3].Value);
            switch (name)
            {
                case "a" or "button": open = (name, m.Index + m.Length, "", a); break;
                case "img": if (open is { } p) open = p with { Alt = p.Alt + " " + a.GetValueOrDefault("alt") }; break;
                case "form":
                    form = new Form { Id = a.GetValueOrDefault("id"), Action = a.GetValueOrDefault("action"), Method = a.GetValueOrDefault("method"), Start = m.Index };
                    forms.Add(form);
                    break;
                case "input":
                    var kind = a.GetValueOrDefault("type")?.ToLowerInvariant() ?? "text";
                    if (kind is "submit" or "image" or "button")
                        found.Add((Clean(a.GetValueOrDefault("value") ?? a.GetValueOrDefault("alt") ?? a.GetValueOrDefault("title") ?? "Submit"), a, false, kind == "button" ? null : form));
                    else if (form is not null && a.GetValueOrDefault("name") is { Length: > 0 } field && !a.ContainsKey("disabled")
                             && kind is not ("file" or "reset") && (kind is not ("checkbox" or "radio") || a.ContainsKey("checked")))
                        form.Fields.Add(new(field, a.GetValueOrDefault("value") ?? (kind is "checkbox" or "radio" ? "on" : "")));
                    break;
            }
        }
        // A button may name a form it is not inside of.
        return [.. found.Select(c => new Clickable(c.Text, c.Attributes, c.IsLink,
            c.Attributes.GetValueOrDefault("form") is { Length: > 0 } id ? forms.FirstOrDefault(f => f.Id == id) : c.Form))];
    }
}
