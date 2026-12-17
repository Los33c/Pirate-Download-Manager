using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace PDM.Core;

/// <summary>
/// Sends the GET requests for downloads. Redirects are followed by hand so the browser's cookies and any
/// login are only ever sent to the host they belong to.
/// </summary>
public static class HttpFetcher
{
    private static readonly ManualProxy Proxy = new();
    private static readonly Lazy<HttpClient> SystemClient = new(() => NewClient(null)); // reads the Windows settings itself, including scripts
    private static readonly Lazy<HttpClient> OwnClient = new(() => NewClient(Proxy));
    private static volatile bool _system = true;

    /// <summary>True when the options name a proxy, so a failed connection may be the proxy's fault.</summary>
    public static bool ProxyActive => Proxy.Active;

    /// <summary>Proxy for other requests, such as the pages host files read. Null means the Windows settings.</summary>
    public static IWebProxy? PageProxy => _system ? null : Proxy;

    public static void ApplyProxy(Settings s)
    {
        Proxy.Use(s);
        _system = s.ProxyMode == ProxyMode.System;
    }

    private static HttpClient NewClient(IWebProxy? proxy) => new(new SocketsHttpHandler
    {
        Proxy = proxy,
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
        MaxResponseDrainSize = 64 * 1024,
        MaxConnectionsPerServer = 256,
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<HttpResponseMessage> GetAsync(
        Uri uri, DownloadItem item, RequestSecrets secrets, CookieContainer jar,
        long? from, long? to, string? ifRange, CancellationToken ct)
    {
        var original = new Uri(item.Url);
        for (var hop = 0; hop < 20; hop++)
        {
            // HTTP/1.1 on purpose: HTTP/2 would put every segment on one TCP connection and gain nothing.
            using var req = new HttpRequestMessage(HttpMethod.Get, uri) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            var h = req.Headers;
            h.TryAddWithoutValidation("User-Agent", item.UserAgent is { Length: > 0 } ua ? ua : Settings.DefaultUserAgent);
            h.TryAddWithoutValidation("Accept", "*/*");
            h.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (item.Referrer is { Length: > 0 }) h.TryAddWithoutValidation("Referer", item.Referrer);
            if (from is not null)
            {
                h.Range = new RangeHeaderValue(from, to);
                if (ifRange is not null) h.TryAddWithoutValidation("If-Range", ifRange);
            }

            var trusted = uri.Host.Equals(original.Host, StringComparison.OrdinalIgnoreCase) && uri.Port == original.Port && uri.Scheme == original.Scheme
                          || original.Scheme == "http" && uri.Scheme == "https" && uri.Host.Equals(original.Host, StringComparison.OrdinalIgnoreCase);
            var cookies = MergeCookies(trusted ? secrets.Cookies : null, jar.GetCookieHeader(uri));
            if (cookies.Length > 0) h.TryAddWithoutValidation("Cookie", cookies);
            if (trusted && !string.IsNullOrEmpty(secrets.Login))
                h.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{secrets.Login}:{secrets.Password}")));

            var res = await (_system ? SystemClient : OwnClient).Value.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (res.Headers.TryGetValues("Set-Cookie", out var setCookies))
                foreach (var c in setCookies)
                    try { jar.SetCookies(uri, c); } catch (CookieException) { }

            if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } loc)
            {
                var next = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                res.Dispose();
                if (next.Scheme is not ("http" or "https")) throw new DownloadException(L.T("The server redirected to an unsupported address."));
                uri = next;
                continue;
            }
            res.RequestMessage ??= new HttpRequestMessage();
            res.RequestMessage.RequestUri = uri;
            return res;
        }
        throw new DownloadException(L.T("The server redirected too many times."));
    }

    private static string MergeCookies(string? browser, string jar)
    {
        if (string.IsNullOrEmpty(browser)) return jar;
        if (jar.Length == 0) return browser;
        var names = jar.Split(';').Select(c => c.Split('=')[0].Trim()).ToHashSet();
        var kept = browser.Split(';').Select(c => c.Trim()).Where(c => c.Length > 0 && !names.Contains(c.Split('=')[0].Trim()));
        return string.Join("; ", kept.Append(jar));
    }
}
