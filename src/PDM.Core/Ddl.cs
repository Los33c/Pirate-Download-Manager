using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PDM.Core;

/// <summary>A site whose pages list links to file hosts.</summary>
public sealed class DdlSite
{
    /// <summary><c>example.com</c> also covers everything below it, such as www.example.com.</summary>
    public string Site { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Open the links with the page as the referrer. Some lead nowhere, or to an advertisement, without it.</summary>
    public bool SendReferrer { get; set; } = true;
}

/// <summary>The links on a page that lead to one file host.</summary>
public sealed record DdlHost(string Name, string[] Links);

/// <param name="Hosts">Known file hosts, the one with the most links first.</param>
/// <param name="OtherSites">Where the remaining links to other sites go, for when nothing known was found.</param>
public sealed record DdlResult(DdlHost[] Hosts, string[] OtherSites);

/// <summary>A page as it was read, with what its site needs to recognize the visitor again.</summary>
/// <param name="Asked">The address the user gave, which may have redirected to <paramref name="Address"/>.</param>
public sealed record DdlPage(Uri Asked, Uri Address, string Html, string? Cookies, string UserAgent)
{
    /// <summary>It redirected to another site, so it may have been a single link and no page full of them.</summary>
    public bool Left => Hosts.SiteOf(Asked.Host) != Hosts.SiteOf(Address.Host);
    /// <summary>The referrer its links are opened with.</summary>
    public string AsReferrer => Left ? new Uri(Asked, "/").AbsoluteUri : Address.GetLeftPart(UriPartial.Query);
}

/// <summary>What opening links to other sites gave, so that the same page read again in a browser doesn't open them all again.</summary>
public sealed class DdlFollowed
{
    internal readonly ConcurrentDictionary<string, Uri> Ends = [];
    private readonly ConcurrentDictionary<string, (int Stayed, bool Led)> _sites = [];
    private const int Enough = 3;

    /// <summary>Several links to this site led nowhere else and none did, so it is no redirector: a file host without a host file, or a dead site.</summary>
    internal bool IsPointless(Uri link) => _sites.TryGetValue(Hosts.SiteOf(link.Host), out var s) && !s.Led && s.Stayed >= Enough;

    internal void Add(Uri link, Uri end)
    {
        Ends[link.AbsoluteUri] = end;
        var site = Hosts.SiteOf(link.Host);
        var led = Hosts.SiteOf(end.Host) != site;
        _sites.AddOrUpdate(site, _ => (led ? 0 : 1, led), (_, s) => (led ? s.Stayed : s.Stayed + 1, s.Led || led));
    }
}

/// <summary>Finds the links to file hosts on the pages of DDL sites, also those that go through a redirect first.</summary>
public static partial class Ddl
{
    private const int Timeout = 2000, MaxHops = 10, Parallel = 24, ParallelPerSite = 6, MaxInterstitial = 64 * 1024;
    private static readonly TimeSpan LinkTime = TimeSpan.FromSeconds(15), OtherSiteTime = TimeSpan.FromSeconds(8);

    [GeneratedRegex(@"<!--.*?-->|<(script|style)\b[^>]*>.*?</\1\s*>|<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, Timeout)]
    private static partial Regex Unseen();
    [GeneratedRegex("""\s(?:href|data-href|data-url|data-link)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex LinkAttribute();
    [GeneratedRegex("<[^>]*>", RegexOptions.None, Timeout)] private static partial Regex AnyTag();
    [GeneratedRegex("""<base\b[^>]*\shref\s*=\s*["']?([^"'\s>]+)""", RegexOptions.IgnoreCase, Timeout)] private static partial Regex BaseTag();
    /// <summary>Addresses on the site itself that send the visitor on, such as /out/123 or /?go=abc.</summary>
    [GeneratedRegex(@"(?<![\w-])(go|goto|out|away|exit|leave|link|links|redirect|redir|r|dl|download|downloads|external|visit|get|url)(?![\w-])", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex SendsOn();
    /// <summary>Parts of a page, which never redirect to a file host.</summary>
    [GeneratedRegex(@"\.(?:css|js|png|jpe?g|gif|webp|avif|svg|ico|woff2?)$", RegexOptions.IgnoreCase)] private static partial Regex PagePart();
    [GeneratedRegex("aHR0c[A-Za-z0-9+/_-]+")] private static partial Regex Base64Address();
    [GeneratedRegex("""<meta\b[^>]*http-equiv\s*=\s*["']?refresh\b[^>]*?\burl\s*=\s*['"]?([^"'>\s]+)""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex MetaRefresh();
    [GeneratedRegex("""\blocation(?:\.href)?\s*=\s*["'](https?:[^"']+)["']|\blocation\.(?:replace|assign)\(\s*["'](https?:[^"']+)["']""", RegexOptions.IgnoreCase, Timeout)]
    private static partial Regex ScriptRedirect();

    /// <summary>Sites in the menus and footers of most pages, which never lead to a file.</summary>
    private static readonly string[] Social =
    [
        "facebook.com", "twitter.com", "x.com", "t.me", "telegram.me", "youtube.com", "youtu.be", "reddit.com", "pinterest.com", "instagram.com", "tumblr.com",
        "discord.gg", "discord.com", "whatsapp.com", "wa.me", "linkedin.com", "vk.com", "google.com", "imdb.com", "wikipedia.org", "themoviedb.org", "steampowered.com",
    ];

    /// <summary>The switched on DDL site an address belongs to.</summary>
    public static DdlSite? Find(string url, Settings settings) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? settings.DdlSites.FirstOrDefault(s => s.Enabled && Covers(s.Site, uri.Host)) : null;

    public static bool Covers(string site, string host) =>
        site.Length > 0 && (host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase));

    /// <summary>The site in what was typed, or null when it can't be one.</summary>
    public static string? SiteFrom(string typed)
    {
        var site = Hosts.SiteOf(typed);
        return Uri.CheckHostName(site) != UriHostNameType.Unknown && (site.Contains('.') || site == "localhost") ? site : null;
    }

    /// <summary>Reads a page. Null means the address is a file and no page.</summary>
    /// <exception cref="HostException">With <see cref="HostException.NeedsBrowser"/> when the site only lets browsers in.</exception>
    public static async Task<DdlPage?> ReadAsync(DownloadRequest r, string userAgent, CancellationToken ct)
    {
        var start = new Uri(r.Url);
        var agent = r.UserAgent is { Length: > 0 } a ? a : userAgent;
        var referrer = Hosts.WebAddress(r.Referrer) ?? new Uri(start, "/");
        var jar = Hosts.JarOf(start, r.Cookies);
        using var client = Hosts.NewClient(jar);
        var got = await Hosts.FetchAsync(client, new HostStep(), new(start, false, []), [], referrer, agent, ct).ConfigureAwait(false);
        return got.Body is null ? null : new(start, got.Page, got.Body, Hosts.Cookies(jar, got.Page), agent);
    }

    /// <summary>Every web address on the page once, in order: what links point to and what is written out as text.</summary>
    public static Uri[] LinksOn(DdlPage page)
    {
        var html = Unseen().Replace(page.Html, " ");
        var root = BaseTag().Match(html) is { Success: true } b && Uri.TryCreate(page.Address, WebUtility.HtmlDecode(b.Groups[1].Value), out var r) ? r : page.Address;
        var found = new List<(int At, Uri Link)>();
        foreach (Match m in LinkAttribute().Matches(html))
        {
            var address = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
            if (address.Length is > 0 and < 4096 && address[0] != '#' && Uri.TryCreate(root, address, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0)
                found.Add((m.Index, WithoutFragment(u)));
        }
        // Tags become as many spaces as they were long, so that both kinds stay in the order of the page.
        var text = AnyTag().Replace(html, m => new string(' ', m.Length));
        foreach (var (at, address) in Links.Places(text))
            if (Uri.TryCreate(WebUtility.HtmlDecode(address), UriKind.Absolute, out var u) && u.Host.Length > 0) found.Add((at, WithoutFragment(u)));
        return [.. found.OrderBy(f => f.At).Select(f => f.Link).DistinctBy(u => u.AbsoluteUri)];
    }

    /// <summary>Some hosts keep the key of a file behind the #, so only the fragment of plain jumps within a page is dropped.</summary>
    private static Uri WithoutFragment(Uri u) => u.Fragment.Length <= 1 && u.OriginalString.EndsWith('#') ? new Uri(u.AbsoluteUri.TrimEnd('#')) : u;

    /// <summary>
    /// The file host a link goes to without asking anybody: directly, or written inside the link as in <c>/out?url=https%3A%2F%2F...</c>
    /// </summary>
    private static (Uri Link, HostScript Host)? Known(Uri link, Uri page, HostScript[] hosts)
    {
        foreach (var u in Inside(link).Append(link))
        {
            if (u.PathAndQuery.Length <= 1 && u.Fragment.Length <= 1) continue; // the host's front page, usually an advertisement
            // With a host file for the DDL site itself every menu entry would match, unless it says which addresses it means.
            if (hosts.FirstOrDefault(h => Hosts.Matches(h, u) && (u.Authority != page.Authority || !string.IsNullOrEmpty(h.Match))) is { } host) return (u, host);
        }
        return null;
    }

    private static IEnumerable<Uri> Inside(Uri link)
    {
        var rest = link.PathAndQuery + link.Fragment;
        foreach (var text in new[] { rest, Uri.UnescapeDataString(rest) }.Distinct())
        {
            foreach (var address in Links.In(text.Replace('&', ' '))) yield return new Uri(address);
            foreach (Match m in Base64Address().Matches(text))
            {
                string plain;
                try { plain = Encoding.UTF8.GetString(Convert.FromBase64String(Hosts.Pad(m.Value.Replace('-', '+').Replace('_', '/')))); }
                catch (FormatException) { continue; }
                foreach (var address in Links.In(plain)) yield return new Uri(address);
            }
        }
    }

    /// <summary>Whether a link has to be opened to see where it goes.</summary>
    private static bool WorthOpening(Uri link, Uri page)
    {
        // A public page has no business sending requests into the user's own network.
        if (!page.IsLoopback && (link.IsLoopback || link.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || !link.Host.Contains('.'))) return false;
        if (link.AbsoluteUri == page.AbsoluteUri || link.PathAndQuery.Length <= 1 || PagePart().IsMatch(link.AbsolutePath)) return false;
        if (IsOwn(link, page)) return SendsOn().IsMatch(link.PathAndQuery);
        return !Social.Any(s => Covers(s, link.Host));
    }

    private static bool IsOwn(Uri link, Uri page) => Hosts.SiteOf(link.Host) == Hosts.SiteOf(page.Host) && link.Port == page.Port;

    /// <summary>Whether the page shows links already, without asking any other server.</summary>
    /// <param name="redirects">Also count links that have to be opened to know where they go.</param>
    public static bool HasLinks(DdlPage page, HostScript[] hosts, bool redirects)
    {
        try { return LinksOn(page).Any(l => Known(l, page.Address, hosts) is not null || redirects && WorthOpening(l, page.Address)); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>Sorts the links on the page by file host. Links that only redirect are followed, with <paramref name="referrer"/>.</summary>
    /// <param name="progress">How many of the links that had to be opened are done, and how many there are.</param>
    /// <param name="followed">Kept by the caller when the same page may be scanned again.</param>
    public static async Task<DdlResult> ScanAsync(DdlPage page, HostScript[] hosts, string? referrer, Action<int, int>? progress, CancellationToken ct,
        DdlFollowed? followed = null)
    {
        if (page.Left && hosts.FirstOrDefault(h => Hosts.Matches(h, page.Address)) is { } landed)
            return new([new(landed.Name, [page.Address.AbsoluteUri])], []);

        Uri[] links;
        try { links = LinksOn(page); }
        catch (RegexMatchTimeoutException) { links = []; }
        var found = links.Select(l => Known(l, page.Address, hosts)).ToArray();
        var open = Enumerable.Range(0, links.Length).Where(i => found[i] is null && WorthOpening(links[i], page.Address)).ToArray();
        var ends = new Uri?[links.Length];
        var done = 0;
        if (open.Length > 0)
        {
            progress?.Invoke(0, open.Length);
            using var client = Hosts.NewClient(Hosts.JarOf(page.Address, page.Cookies));
            using var slots = new SemaphoreSlim(Parallel);
            followed ??= new();
            // Site by site at the same time, so that a slow one doesn't hold up the others, and none gets too many requests at once.
            await Task.WhenAll(open.GroupBy(i => links[i].Authority).Select(site => System.Threading.Tasks.Parallel.ForEachAsync(site,
                new ParallelOptions { MaxDegreeOfParallelism = ParallelPerSite, CancellationToken = ct }, async (i, stop) =>
            {
                ends[i] = await EndOfAsync(links[i], stop).ConfigureAwait(false);
                if (ends[i] is { } end) found[i] = Known(end, page.Address, hosts);
                progress?.Invoke(Interlocked.Increment(ref done), open.Length);
            }))).ConfigureAwait(false);

            async Task<Uri?> EndOfAsync(Uri link, CancellationToken stop)
            {
                // The site's own redirects may depend on its cookies, which a browser has more of, so those are always opened.
                var own = IsOwn(link, page.Address);
                if (!own && followed.Ends.TryGetValue(link.AbsoluteUri, out var before)) return before;
                await slots.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    if (!own && followed.IsPointless(link)) return null;
                    var end = await FollowAsync(client, link, Hosts.WebAddress(referrer), page.UserAgent, u => Known(u, page.Address, hosts) is not null,
                        own ? LinkTime : OtherSiteTime, stop).ConfigureAwait(false);
                    if (!own) followed.Add(link, end);
                    return end;
                }
                finally { slots.Release(); }
            }
        }
        return new(
            [.. found.Where(f => f is not null).Select(f => f!.Value).DistinctBy(f => f.Link.AbsoluteUri).GroupBy(f => f.Host)
                .Select(g => new DdlHost(NameOf(g.Key), [.. g.Select(f => f.Link.AbsoluteUri)])).OrderByDescending(h => h.Links.Length)],
            [.. open.Where(i => found[i] is null).Select(i => Hosts.SiteOf((ends[i] ?? links[i]).Host)).Where(s => s != Hosts.SiteOf(page.Address.Host)).Distinct()]);
    }

    private static string NameOf(HostScript h) => h.Name.Length > 0 ? h.Name : h.Sites.First();

    /// <summary>Where an address ends up after its redirects.</summary>
    public static async Task<Uri> FollowAsync(Uri link, string? referrer, string userAgent, CancellationToken ct)
    {
        using var client = Hosts.NewClient(new CookieContainer());
        return await FollowAsync(client, link, Hosts.WebAddress(referrer), userAgent, _ => false, LinkTime, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Follows redirects, also those a page makes by itself, until <paramref name="arrived"/> or the end. Like a browser, the same
    /// referrer goes with every redirect of the server. A link that fails gives how far it got.
    /// </summary>
    private static async Task<Uri> FollowAsync(HttpClient client, Uri link, Uri? referrer, string userAgent, Func<Uri, bool> arrived, TimeSpan patience, CancellationToken ct)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(patience);
        var uri = link;
        try
        {
            for (var hop = 0; hop < MaxHops && !arrived(uri); hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                Hosts.AddBrowserHeaders(req, userAgent, referrer);
                using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
                Uri? next;
                if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } loc) next = new Uri(uri, loc);
                else
                {
                    if (!res.IsSuccessStatusCode || res.Content.Headers.ContentType?.MediaType?.Contains("html", StringComparison.OrdinalIgnoreCase) != true) break;
                    try { await res.Content.LoadIntoBufferAsync(MaxInterstitial, time.Token).ConfigureAwait(false); }
                    catch (HttpRequestException) { break; } // a page that only sends the visitor on is small
                    next = RedirectIn(await res.Content.ReadAsStringAsync(time.Token).ConfigureAwait(false), uri);
                    if (next is null) break;
                    referrer = uri;
                }
                if (next.Scheme is not ("http" or "https") || next.AbsoluteUri == uri.AbsoluteUri) break;
                uri = next;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or IOException or UriFormatException or InvalidOperationException or RegexMatchTimeoutException) { }
        return uri;
    }

    private static Uri? RedirectIn(string html, Uri page)
    {
        if (MetaRefresh().Match(html) is { Success: true } m && Uri.TryCreate(page, WebUtility.HtmlDecode(m.Groups[1].Value), out var refresh)) return refresh;
        return ScriptRedirect().Match(html) is { Success: true } s
               && Uri.TryCreate((s.Groups[1].Success ? s.Groups[1] : s.Groups[2]).Value.Replace("\\/", "/"), UriKind.Absolute, out var to) ? to : null;
    }
}
