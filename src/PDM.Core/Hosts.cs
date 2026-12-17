using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PDM.Core;

/// <summary>
/// One host file: how to get from a page link on a file host to the file itself. Written by users as JSON in
/// <see cref="Hosts.Folder"/>; nothing in it runs code, it only fetches pages and picks values out of them.
/// </summary>
public sealed class HostScript
{
    public string Name { get; set; } = "";
    /// <summary>The simple way to name the site: <c>example.com</c> also covers everything below it, such as www.example.com.</summary>
    public string? Site { get; set; }
    /// <summary>Shorthand for one step: the text on the link or button to click, after <see cref="Wait"/> seconds.</summary>
    public string? Click { get; set; }
    public int Wait { get; set; }
    /// <summary>Shorthand for one step, see <see cref="HostStep.Between"/>.</summary>
    public Dictionary<string, string[]>? Between { get; set; }
    /// <summary>Always use the browser window, for sites that need JavaScript or a CAPTCHA.</summary>
    public bool Browser { get; set; }
    /// <summary>Site names, wildcards allowed: <c>example.com</c>, <c>*.example.com</c>.</summary>
    public List<string> Hosts { get; set; } = [];
    /// <summary>Optional pattern the whole address must match. Its named groups become variables.</summary>
    public string? Match { get; set; }
    public string? UserAgent { get; set; }
    public List<HostStep> Steps { get; set; } = [];
    /// <summary>Address of the file, usually made of variables, such as <c>{link}</c>.</summary>
    public string Download { get; set; } = "";
    public string? FileName { get; set; }
    /// <summary>Referer sent with the download. By default the last page fetched.</summary>
    public string? Referrer { get; set; }
    /// <summary>Referer the link itself is opened with, when it did not come with one. For sites that turn visitors without one away.</summary>
    public string? LinkReferrer { get; set; }

    /// <summary>Every site pattern, however it was written.</summary>
    [JsonIgnore]
    public IEnumerable<string> Sites => Hosts.Select(h => h.Trim()).Concat(Settings.Split(Site ?? "").Select(PDM.Core.Hosts.SiteOf)
        .SelectMany(s => s.Contains('*') ? new[] { s } : [s, "*." + s]));

    /// <summary>The steps with the shorthand in front.</summary>
    [JsonIgnore]
    public IEnumerable<HostStep> AllSteps =>
        Click is not null || Between is not null ? Steps.Prepend(new HostStep { Click = Click, Wait = Wait, Between = Between })
        : Steps.Count == 0 && Download.Length == 0 ? [new HostStep()] // the link itself leads to the file
        : Steps;
}

/// <summary>One page fetched while looking for the file.</summary>
public sealed class HostStep
{
    /// <summary>Text on the link or button to press on the current page, or #id. Replaces <see cref="Url"/> and the form settings.</summary>
    public string? Click { get; set; }
    /// <summary>By default the link itself.</summary>
    public string? Url { get; set; }
    /// <summary>GET or POST. By default POST when there is a form or a body.</summary>
    public string? Method { get; set; }
    /// <summary>Seconds to wait before asking, for sites that count down.</summary>
    public int Wait { get; set; }
    /// <summary>Same as <see cref="Wait"/>, taken from a variable, such as <c>{countdown}</c>.</summary>
    public string? WaitFor { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    /// <summary>Send every hidden field of the previous page along, as a browser does when a form is submitted.</summary>
    public bool HiddenFields { get; set; }
    public Dictionary<string, string>? Form { get; set; }
    public string? Body { get; set; }
    public string? ContentType { get; set; }
    /// <summary>Don't follow a redirect: put where it points in this variable instead.</summary>
    public string? Location { get; set; }
    /// <summary>Pattern => message. When the page matches, the host file stops with that message.</summary>
    public Dictionary<string, string>? Errors { get; set; }
    /// <summary>Variable => pattern. A name ending in ? may be missing from the page.</summary>
    public Dictionary<string, string>? Extract { get; set; }
    /// <summary>Variable => the text right before and right after it. <see cref="Extract"/> without patterns.</summary>
    public Dictionary<string, string[]>? Between { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(HostScript))]
public sealed partial class HostJson : JsonSerializerContext;

/// <summary>A host file on disk. <see cref="Problem"/> says why it can't be used.</summary>
public sealed record HostFile(string Id, string Path, HostScript? Script, string? Problem)
{
    public string Name => Script?.Name is { Length: > 0 } n ? n : Id;
}

/// <summary>What a host file found: everything a download needs.</summary>
public sealed record ResolvedLink(string Url, string? FileName, string? Referrer, string? Cookies, string UserAgent);

/// <summary>The site said no, or the page was not what the host file expects. Shown to the user.</summary>
public sealed class HostException(string message, bool needsBrowser = false) : Exception(message)
{
    /// <summary>A CAPTCHA or JavaScript is in the way, so it may work in the browser window.</summary>
    public bool NeedsBrowser => needsBrowser;
}

public static partial class Hosts
{
    public static string Folder => Path.Combine(AppPaths.Data, "hosts");
    /// <summary>The host files that come with the app, next to the program.</summary>
    public static string BundledFolder => Path.Combine(AppContext.BaseDirectory, "hosts");
    private static readonly TimeSpan RegexTime = TimeSpan.FromSeconds(2);
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Reads every host file. Called for each new link, so an edited file applies at once.</summary>
    public static HostFile[] Load() => Load(Folder);

    private static HostFile[] Load(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var found = new List<HostFile>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
                found.Add(Read(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return [.. found];
    }

    /// <summary>
    /// Copies host files that came with the app to the user's folder, each one only once: what the user changed, deleted or
    /// already has a host file for is left alone. True when the settings changed and need saving.
    /// </summary>
    public static bool AddBundled(Settings settings, string from, string to)
    {
        var changed = false;
        var own = Load(to);
        foreach (var f in Load(from))
        {
            if (f.Problem is not null || settings.BundledHosts.Contains(f.Id, StringComparer.OrdinalIgnoreCase)) continue;
            var path = Path.Combine(to, f.Id);
            var covered = own.Any(o => o.Script is { } s && s.Sites.Any(p => f.Script!.Sites.Any(site => Settings.Wildcard(p, site))));
            try
            {
                if (!covered && !File.Exists(path))
                {
                    Directory.CreateDirectory(to);
                    File.Copy(f.Path, path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // again at the next start
            settings.BundledHosts.Add(f.Id);
            changed = true;
        }
        return changed;
    }

    public static HostFile Read(string path)
    {
        var id = Path.GetFileName(path);
        try
        {
            var script = JsonSerializer.Deserialize(File.ReadAllBytes(path), HostJson.Default.HostScript);
            if (script is null) return new(id, path, null, "the file is empty");
            return new(id, path, script, Check(script));
        }
        catch (JsonException e) { return new(id, path, null, e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(id, path, null, e.Message); }
    }

    /// <summary>Mistakes that would only show up later, on some link.</summary>
    private static string? Check(HostScript s)
    {
        if (!s.Sites.Any(h => h.Length > 0)) return "\"site\" (or \"hosts\") is missing";
        var last = s.AllSteps.LastOrDefault();
        if (string.IsNullOrWhiteSpace(s.Download) && !s.Browser && last is { Click: null } && (last.Extract ?? (object?)last.Between ?? last.Location) is not null)
            return "\"download\" is missing";
        if (s.AllSteps.SelectMany(t => t.Between ?? []).FirstOrDefault(b => b.Value is not { Length: 2 } || b.Value.Any(string.IsNullOrEmpty)) is { Key: { } bad })
            return $"\"between\": \"{bad}\" needs two texts, the one before and the one after";
        var patterns = s.Steps.SelectMany(t => (t.Extract?.Values ?? Enumerable.Empty<string>()).Concat(t.Errors?.Keys ?? Enumerable.Empty<string>())).Prepend(s.Match ?? "");
        foreach (var p in patterns)
            try { _ = new Regex(p, Options, RegexTime); }
            catch (ArgumentException e) { return $"pattern {p}: {e.Message}"; }
        foreach (var t in s.Steps)
            if (t.Method is { } m && !m.Equals("GET", StringComparison.OrdinalIgnoreCase) && !m.Equals("POST", StringComparison.OrdinalIgnoreCase))
                return $"method {m} is not GET or POST";
        return null;
    }

    /// <summary>The first usable, switched on host file for the address.</summary>
    public static HostScript? Find(string url, Settings settings)
    {
        if (!settings.HostLinksEnabled || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return Active(settings).FirstOrDefault(s => Matches(s, uri));
    }

    /// <summary>Every usable, switched on host file.</summary>
    public static HostScript[] Active(Settings settings) => !settings.HostLinksEnabled ? [] :
        [.. Load().Where(f => f.Problem is null && !settings.DisabledHosts.Contains(f.Id, StringComparer.OrdinalIgnoreCase)).Select(f => f.Script!)];

    public static Uri? WebAddress(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : null;

    /// <summary>What to open a link with: the page it came from, else what the host file says.</summary>
    public static Uri? ReferrerFor(HostScript script, string? cameFrom) => WebAddress(cameFrom) ?? WebAddress(script.LinkReferrer);

    public static bool Matches(HostScript s, Uri uri) =>
        s.Sites.Any(h => Settings.Wildcard(h, uri.Host)) && (string.IsNullOrEmpty(s.Match) || IsMatch(uri.AbsoluteUri, s.Match));

    private static bool IsMatch(string text, string pattern)
    {
        try { return Regex.IsMatch(text, pattern, Options, RegexTime); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The bare site name out of an address or whatever was typed: https://www.example.com/x gives example.com.</summary>
    public static string SiteOf(string address)
    {
        var s = address.Trim().ToLowerInvariant();
        if (s.IndexOf("://", StringComparison.Ordinal) is >= 0 and var scheme) s = s[(scheme + 3)..];
        s = s.Split('/', '?', '#')[0].Split(':')[0];
        return s.StartsWith("www.", StringComparison.Ordinal) ? s[4..] : s;
    }

    /// <summary>Where <see cref="Save"/> puts the host file for a site.</summary>
    public static string PathFor(string site) => Path.Combine(Folder, FileNames.Sanitize(site) + ".json");

    /// <summary>Writes a host file in the simple format.</summary>
    public static void Save(string path, string name, string site, IReadOnlyList<string> clicks, bool browser, string? linkReferrer = null)
    {
        var json = new JsonObject { ["name"] = name, ["site"] = site };
        if (clicks.Count == 1) json["click"] = clicks[0];
        else if (clicks.Count > 1) json["steps"] = new JsonArray([.. clicks.Select(c => new JsonObject { ["click"] = c })]);
        if (browser) json["browser"] = true;
        if (!string.IsNullOrEmpty(linkReferrer)) json["linkReferrer"] = linkReferrer;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Relaxed, so that button texts in other scripts stay readable.
        File.WriteAllText(path, json.ToJsonString(new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n", new UTF8Encoding(false));
    }

    /// <summary>Writes a host file to start from and returns its path.</summary>
    public static string CreateTemplate()
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, "my-host.json");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"my-host-{n}.json");
        File.WriteAllText(path, Template, new UTF8Encoding(false));
        return path;
    }

    public const string Template = """
        // Tells Pirate Download Manager how to find the file behind a link to one site.
        // Lines starting with // are notes and can be deleted.
        {
          "name": "My host",

          // The site. This also covers www.example.com and so on.
          "site": "example.com",

          // The text on the link or button that starts the download, as you see it on the page.
          "click": "Download",

          // More than one page? Use this instead of "click". "wait" is in seconds, for countdowns:
          // "steps": [
          //   { "click": "Free download" },
          //   { "wait": 5, "click": "Download now" }
          // ],

          // Does the site need JavaScript or a CAPTCHA? This always opens it in a browser window.
          // "browser": true,

          // Does the site only open links that come from a certain page? Put that page here.
          // "linkReferrer": "https://example.org/",

          // README.md describes everything else, for difficult sites.
        }

        """;

    // ---------------------------------------------------------------- resolving

    private const int MaxPage = 8 * 1024 * 1024, MaxWait = 600;

    /// <summary>
    /// Runs the host file against the link. Cookies from the browser go with the first page; the cookies the site
    /// hands out on the way go with the download.
    /// </summary>
    /// <exception cref="HostException">With <see cref="HostException.NeedsBrowser"/> when only a browser can get further.</exception>
    public static async Task<ResolvedLink> ResolveAsync(HostScript script, DownloadRequest r, string userAgent, CancellationToken ct)
    {
        try { return await FindFileAsync(script, r, userAgent, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is UriFormatException or RegexMatchTimeoutException or ArgumentException or InvalidOperationException) { throw new HostException($"Host file: {e.Message}"); }
    }

    private static async Task<ResolvedLink> FindFileAsync(HostScript script, DownloadRequest r, string userAgent, CancellationToken ct)
    {
        if (script.Browser) throw HostPage.Script();
        var start = new Uri(r.Url);
        var agent = script.UserAgent is { Length: > 0 } a ? a : r.UserAgent is { Length: > 0 } b ? b : userAgent;
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["url"] = start.AbsoluteUri, ["host"] = start.Host, ["path"] = start.AbsolutePath,
        };
        var page = ReferrerFor(script, r.Referrer) ?? start;
        vars["page"] = page.AbsoluteUri;
        if (!string.IsNullOrEmpty(script.Match))
        {
            var rx = new Regex(script.Match, Options, RegexTime);
            var m = rx.Match(start.AbsoluteUri);
            foreach (var name in rx.GetGroupNames().Where(n => !int.TryParse(n, out _)))
                vars[name] = m.Groups[name].Value;
        }

        var jar = JarOf(start, r.Cookies);
        using var client = NewClient(jar);

        var body = "";
        var loaded = false;
        foreach (var step in script.AllSteps)
        {
            if (step.Click is not null && !loaded) // the page with the button comes first
            {
                var first = await FetchAsync(client, new HostStep(), new(start, false, []), vars, page, agent, ct).ConfigureAwait(false);
                if (first.File is { } direct) return new(direct.AbsoluteUri, null, page.AbsoluteUri, Cookies(jar, direct), agent);
                (body, page, loaded) = (first.Body ?? "", first.Page, true);
                vars["page"] = page.AbsoluteUri;
            }
            var wait = step.Wait + (step.WaitFor is { Length: > 0 } w && int.TryParse(Fill(w, vars).Trim(), out var n) ? n : 0);
            if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Min(wait, MaxWait)), ct).ConfigureAwait(false);

            var request = step.Click is { } click ? HostPage.Click(body, page, Fill(click, vars)) : RequestOf(step, vars, body, page);
            var fetched = await FetchAsync(client, step, request, vars, page, agent, ct).ConfigureAwait(false);
            if (fetched.File is { } file) // the site handed over the file itself, so there is nothing left to look for
                return new(file.AbsoluteUri, null, page.AbsoluteUri, Cookies(jar, file), agent);
            if (fetched.Body is null) continue; // a redirect went into a variable
            (body, page, loaded) = (fetched.Body, fetched.Page, true);
            vars["page"] = page.AbsoluteUri;

            foreach (var (pattern, message) in step.Errors ?? [])
                if (Regex.IsMatch(body, pattern, Options, RegexTime)) throw new HostException(Fill(message, vars));
            foreach (var (key, pattern) in step.Extract ?? [])
            {
                var optional = key.EndsWith('?');
                var name = key.TrimEnd('?');
                var m = new Regex(pattern, Options, RegexTime).Match(body);
                if (!m.Success)
                {
                    if (!optional) throw Unfound(body, name, page);
                    vars[name] = "";
                    continue;
                }
                var g = m.Groups.TryGetValue(name, out var named) && named.Success ? named : m.Groups.Count > 1 ? m.Groups[1] : m.Groups[0];
                vars[name] = WebUtility.HtmlDecode(g.Value).Trim();
            }
            foreach (var (key, around) in step.Between ?? [])
            {
                var name = key.TrimEnd('?');
                var begin = body.IndexOf(around[0], StringComparison.OrdinalIgnoreCase);
                if (begin >= 0) begin += around[0].Length;
                var to = begin < 0 ? -1 : body.IndexOf(around[1], begin, StringComparison.OrdinalIgnoreCase);
                if (to < 0 && !key.EndsWith('?')) throw Unfound(body, name, page);
                vars[name] = to < 0 ? "" : WebUtility.HtmlDecode(body[begin..to]).Trim();
            }
        }

        if (script.Download.Length == 0) // the last click should have been the file
            throw HostPage.HasCaptcha(body) ? HostPage.Captcha()
                : new HostException(L.T("The server sent a web page instead of the file. The link may have expired or need a login."), HostPage.HasScript(body));

        var link = Fill(script.Download, vars).Trim();
        if (!Uri.TryCreate(page, link, out var target) || target.Scheme is not ("http" or "https"))
            throw new HostException(L.F("Could not find \"{0}\" on {1}.", script.Download, page.AbsoluteUri));
        var fileName = script.FileName is { Length: > 0 } f ? Fill(f, vars).Trim() : null;
        var referrer = script.Referrer is { Length: > 0 } rf ? Fill(rf, vars).Trim() : page.AbsoluteUri;
        return new(target.AbsoluteUri, string.IsNullOrEmpty(fileName) ? null : fileName, referrer, Cookies(jar, target), agent);
    }

    /// <summary>Cookies from a browser, as they stand in its Cookie header.</summary>
    internal static CookieContainer JarOf(Uri site, string? cookies)
    {
        var jar = new CookieContainer();
        foreach (var c in (cookies ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            try { var eq = c.IndexOf('='); if (eq > 0) jar.Add(site, new Cookie(c[..eq].Trim(), c[(eq + 1)..].Trim())); }
            catch (CookieException) { }
        return jar;
    }

    /// <summary>For pages. Redirects are left to the caller.</summary>
    internal static HttpClient NewClient(CookieContainer jar) => new(new SocketsHttpHandler
    {
        CookieContainer = jar, UseCookies = true, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(20), Proxy = HttpFetcher.PageProxy, UseProxy = true,
    })
    { Timeout = TimeSpan.FromSeconds(60) };

    internal static void AddBrowserHeaders(HttpRequestMessage req, string agent, Uri? referrer)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", agent);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,application/json;q=0.8,*/*;q=0.7");
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        if (referrer is not null) req.Headers.TryAddWithoutValidation("Referer", WithoutFragment(referrer));
    }

    /// <summary>Browsers never send the part behind the #.</summary>
    private static string WithoutFragment(Uri u) => u.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);

    internal static string? Cookies(CookieContainer jar, Uri target) => jar.GetCookieHeader(target) is { Length: > 0 } c ? c : null;

    internal sealed record Fetched(Uri Page, string? Body, Uri? File);

    /// <summary>A patterns-based host file knows better than the page whether scripts matter, so only a CAPTCHA asks for the browser.</summary>
    private static HostException Unfound(string body, string name, Uri page) =>
        HostPage.HasCaptcha(body) ? HostPage.Captcha() : new(L.F("Could not find \"{0}\" on {1}.", name, page.AbsoluteUri));

    private static HostPage.Request RequestOf(HostStep step, Dictionary<string, string> vars, string previous, Uri page)
    {
        var fields = new List<KeyValuePair<string, string>>();
        if (step.HiddenFields) fields.AddRange(HiddenFields(previous));
        foreach (var (k, v) in step.Form ?? []) { fields.RemoveAll(f => f.Key == k); fields.Add(new(k, Fill(v, vars))); }
        var post = step.Method?.Equals("POST", StringComparison.OrdinalIgnoreCase) ?? (fields.Count > 0 || step.Body is not null);
        return new(new Uri(page, Fill(step.Url ?? "{url}", vars).Trim()), post, fields);
    }

    internal static async Task<Fetched> FetchAsync(HttpClient client, HostStep step, HostPage.Request request, Dictionary<string, string> vars, Uri referrer,
        string agent, CancellationToken ct)
    {
        var (uri, post, fields) = request;
        if (!post && fields.Count > 0) // a GET form puts its fields in the address
        {
            var query = string.Join('&', fields.Select(f => Uri.EscapeDataString(f.Key) + "=" + Uri.EscapeDataString(f.Value)));
            uri = new UriBuilder(uri) { Query = uri.Query.TrimStart('?') is { Length: > 0 } q ? q + "&" + query : query }.Uri;
        }

        for (var hop = 0; hop < 10; hop++)
        {
            using var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, uri);
            AddBrowserHeaders(req, agent, referrer);
            foreach (var (k, v) in step.Headers ?? [])
            {
                req.Headers.Remove(k);
                req.Headers.TryAddWithoutValidation(k, Fill(v, vars));
            }
            if (post)
                req.Content = step.Body is { } b
                    ? new StringContent(Fill(b, vars), Encoding.UTF8, step.ContentType ?? "application/json")
                    : new FormUrlEncodedContent(fields);

            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } loc)
            {
                var next = new Uri(uri, loc);
                if (step.Location is { Length: > 0 } into)
                {
                    vars[into] = next.AbsoluteUri;
                    return new(uri, null, null);
                }
                if (next.Scheme is not ("http" or "https")) throw new HostException(L.T("The server redirected to an unsupported address."));
                if ((int)res.StatusCode is 301 or 302 or 303) post = false;
                uri = next; // the referrer stays, as in a browser: a site at the end of the redirects may check it
                continue;
            }
            if (IsFile(res)) return new(uri, null, uri);
            if (!res.IsSuccessStatusCode && await BlockedAsync(res, ct).ConfigureAwait(false)) throw HostPage.Captcha();
            if (!res.IsSuccessStatusCode) throw new HostException(L.F("The server answered with error {0}.", (int)res.StatusCode) + "\n" + uri.AbsoluteUri);
            try { await res.Content.LoadIntoBufferAsync(MaxPage, ct).ConfigureAwait(false); }
            catch (HttpRequestException) { return new(uri, null, uri); } // too big for a page
            return new(uri, await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false), null);
        }
        throw new HostException(L.T("The server redirected too many times."));
    }

    /// <summary>A "prove you are human" page comes with an error status.</summary>
    private static async Task<bool> BlockedAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if ((int)res.StatusCode is not (403 or 429 or 503)) return false;
        if (res.Headers.Contains("cf-mitigated")) return true;
        try
        {
            await res.Content.LoadIntoBufferAsync(1024 * 1024, ct).ConfigureAwait(false);
            return HostPage.HasCaptcha(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (HttpRequestException) { return false; }
    }

    private static bool IsFile(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode) return false;
        if (res.Content.Headers.ContentDisposition?.DispositionType.Equals("attachment", StringComparison.OrdinalIgnoreCase) == true) return true;
        var type = res.Content.Headers.ContentType?.MediaType;
        return type is not null && !type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && !type.EndsWith("json", StringComparison.OrdinalIgnoreCase)
               && !type.EndsWith("xml", StringComparison.OrdinalIgnoreCase) && !type.EndsWith("javascript", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex InputTag();
    [GeneratedRegex("""([\w:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""")] private static partial Regex Attribute();

    public static IEnumerable<KeyValuePair<string, string>> HiddenFields(string html)
    {
        foreach (Match tag in InputTag().Matches(html))
        {
            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match a in Attribute().Matches(tag.Value))
                attrs.TryAdd(a.Groups[1].Value, WebUtility.HtmlDecode(a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value));
            if (attrs.GetValueOrDefault("type")?.Equals("hidden", StringComparison.OrdinalIgnoreCase) == true && attrs.GetValueOrDefault("name") is { Length: > 0 } name)
                yield return new(name, attrs.GetValueOrDefault("value") ?? "");
        }
    }

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)((?:\|[a-z0-9]+)*)\}")] private static partial Regex Variable();

    /// <summary>Puts variables into a template. Braces that don't hold a name, as in JSON bodies, stay as they are.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, string> vars) => Variable().Replace(template, m =>
    {
        if (!vars.TryGetValue(m.Groups[1].Value, out var v)) throw new HostException($"Host file: no variable {{{m.Groups[1].Value}}} at this point.");
        foreach (var filter in m.Groups[2].Value.Split('|', StringSplitOptions.RemoveEmptyEntries)) v = Filter(filter, v);
        return v;
    });

    private static string Filter(string name, string v)
    {
        try { return Apply(name, v); }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException) { throw new HostException($"Host file: |{name} can't read \"{v}\"."); }
    }

    private static string Apply(string name, string v) => name switch
    {
        "url" => Uri.EscapeDataString(v),
        "unurl" => WebUtility.UrlDecode(v),
        "html" => WebUtility.HtmlDecode(v),
        "trim" => v.Trim(),
        "unjson" => JsonDocument.Parse("\"" + v + "\"").RootElement.GetString() ?? "",
        "base64" => Encoding.UTF8.GetString(Convert.FromBase64String(Pad(v.Trim().Replace('-', '+').Replace('_', '/')))),
        _ => throw new HostException($"Host file: no filter |{name}."),
    };

    internal static string Pad(string s) => s.Length % 4 == 0 ? s : s + new string('=', 4 - s.Length % 4);
}
