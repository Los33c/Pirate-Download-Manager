using System.Net;
using System.Text;
using System.Text.Json;
using PDM.Core;
using Xunit;

namespace PDM.Tests;

/// <summary>Host files against a local site that works like a typical file host: a page, a form with a token, a redirect to the file.</summary>
public sealed class HostTests : IDisposable
{
    private readonly HttpListener _listener;
    private readonly string _base;
    private readonly List<string> _log = [];
    private readonly string _dir = Directory.CreateTempSubdirectory("pdmhost").FullName;

    public HostTests()
    {
        (_listener, _base) = TestServer.Listen();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                try { await Handle(c); } catch { }
            }
        });
    }

    public void Dispose()
    {
        _listener.Close();
        Directory.Delete(_dir, true);
    }

    private async Task Handle(HttpListenerContext c)
    {
        var req = c.Request;
        var res = c.Response;
        var form = req.HasEntityBody ? await new StreamReader(req.InputStream).ReadToEndAsync() : "";
        lock (_log) _log.Add($"{req.HttpMethod} {req.Url!.AbsolutePath} cookie={req.Headers["Cookie"]} form={form}");
        switch (req.Url.AbsolutePath)
        {
            case "/file/abc123":
                res.AddHeader("Set-Cookie", "sess=s1; Path=/");
                await Html(res, """
                    <html><h1>My &amp; File.zip</h1>
                    <form method="post" action="/go"><input type="hidden" name="op" value="download2"><input type='hidden' name="token" value="t0k">
                    <input type="submit" value="Download"></form><span id="cd">2</span></html>
                    """);
                break;
            case "/file/gone":
                await Html(res, "<p>Sorry, the file was not found.</p>");
                break;
            case "/go" when req.HttpMethod == "POST" && form.Contains("token=t0k") && form.Contains("op=download2") && req.Headers["Cookie"] == "sess=s1":
                res.StatusCode = 302;
                res.RedirectLocation = "/dl/My%20File.zip?sig=9";
                res.Close();
                break;
            case "/simple":
                await Html(res, """
                    <a href="/downloads">Downloads</a><!-- <a href="/old">Download</a> --><script>var x = '<a href="/js">Download</a>';</script>
                    <a class="b" href="/direct/x?a=1&amp;b=2"><img alt=""><b>Download</b>
                    (25 MB)</a><a href="/page2">Next   page</a>
                    """);
                break;
            case "/page2":
                await Html(res, """
                    <form action="/search"><input name="q"><button>Search</button></form>
                    <form method="POST" action="/go"><input type="hidden" name="op" value="download2"><input type="hidden" name="token" value="t0k">
                    <input type="checkbox" name="ad" checked><input type="checkbox" name="no"><button name="method" value="free"><span>Free</span> download</button></form>
                    """);
                break;
            case "/go" when form == "op=download2&token=t0k&ad=on&method=free":
                res.StatusCode = 302;
                res.RedirectLocation = "/direct/x";
                res.Close();
                break;
            case "/captcha":
                await Html(res, """<form method="post" action="/go"><div class="g-recaptcha" data-sitekey="k"></div><button>Download</button></form>""");
                break;
            case "/script":
                await Html(res, """<script src="a.js"></script><button onclick="go()">Download</button> <a href="#">Get it</a>""");
                break;
            case "/blocked":
                res.StatusCode = 403;
                await Html(res, """<script src="https://challenges.cloudflare.com/turnstile/v0/api.js"></script>""");
                break;
            case "/forbidden":
                res.StatusCode = 403;
                await Html(res, "no");
                break;
            case "/direct/x":
                res.ContentType = "application/zip";
                res.AddHeader("Content-Disposition", "attachment; filename=x.zip");
                await res.OutputStream.WriteAsync(new byte[100]);
                res.Close();
                break;
            case "/api":
                res.ContentType = "application/json";
                await Write(res, """{"url":"https:\/\/cdn.example\/a.bin?x=1&y=2","b64":"aHR0cHM6Ly9jZG4uZXhhbXBsZS9iLmJpbg"}""");
                break;
            default:
                res.StatusCode = 404;
                res.Close();
                break;
        }
    }

    private static Task Html(HttpListenerResponse res, string html) { res.ContentType = "text/html; charset=utf-8"; return Write(res, html); }

    private static async Task Write(HttpListenerResponse res, string text)
    {
        var b = Encoding.UTF8.GetBytes(text);
        res.ContentLength64 = b.Length;
        await res.OutputStream.WriteAsync(b);
        res.Close();
    }

    private static HostScript Parse(string json) => JsonSerializer.Deserialize(json, HostJson.Default.HostScript)!;

    private static Task<ResolvedLink> Resolve(HostScript s, string url) =>
        Hosts.ResolveAsync(s, new DownloadRequest { Url = url }, "test-agent", new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);

    private const string FormHost = """
        // comments and trailing commas are allowed
        {
          "name": "Local",
          "hosts": ["localhost"],
          "match": "/file/(?<id>[a-z0-9]+)",
          "steps": [
            {
              "url": "{url}",
              "errors": { "not found": "{id} was removed" },
              "extract": { "name": "<h1>([^<]+)</h1>", "countdown": "id=\"cd\">(\\d+)<", "missing?": "nothing-like-this" },
            },
            { "url": "/go", "waitFor": "{countdown}", "hiddenFields": true, "location": "link" },
          ],
          "download": "{link}",
          "fileName": "{name}",
        }
        """;

    [Fact]
    public async Task Follows_page_form_and_redirect_to_the_file()
    {
        var s = Parse(FormHost);
        Assert.True(Hosts.Matches(s, new Uri(_base + "file/abc123")));
        Assert.False(Hosts.Matches(s, new Uri(_base + "other/abc123")));
        var started = DateTime.UtcNow;
        var link = await Resolve(s, _base + "file/abc123");
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromSeconds(1.9), "waits for the countdown");
        Assert.Equal(_base + "dl/My%20File.zip?sig=9", link.Url);
        Assert.Equal("My & File.zip", link.FileName);
        Assert.Equal("sess=s1", link.Cookies);
        Assert.Equal(_base + "file/abc123", link.Referrer);
        Assert.Equal("test-agent", link.UserAgent);
    }

    [Fact]
    public async Task Error_patterns_give_their_message()
    {
        var e = await Assert.ThrowsAsync<HostException>(() => Resolve(Parse(FormHost.Replace("[a-z0-9]+", "[a-z]+")), _base + "file/gone"));
        Assert.Equal("gone was removed", e.Message);
    }

    [Fact]
    public async Task Missing_value_is_reported()
    {
        var s = Parse("""{ "hosts": ["localhost"], "steps": [{ "extract": { "link": "no-such-thing" } }], "download": "{link}" }""");
        var e = await Assert.ThrowsAsync<HostException>(() => Resolve(s, _base + "file/gone"));
        Assert.Contains("link", e.Message);
    }

    [Fact]
    public async Task A_step_that_gets_the_file_ends_the_search()
    {
        var s = Parse("""{ "hosts": ["localhost"], "steps": [{ "url": "{url}" }, { "url": "/never" }], "download": "{nothing}" }""");
        var link = await Resolve(s, _base + "direct/x");
        Assert.Equal(_base + "direct/x", link.Url);
        Assert.DoesNotContain(_log, l => l.Contains("/never"));
    }

    [Fact]
    public async Task Filters_decode_json_and_base64()
    {
        var s = Parse("""
            { "hosts": ["localhost"],
              "steps": [{ "url": "/api", "extract": { "u": "\"url\":\"([^\"]+)\"", "b": "\"b64\":\"([^\"]+)\"" } }],
              "download": "{u|unjson}", "fileName": "{b|base64}" }
            """);
        var link = await Resolve(s, _base + "start");
        Assert.Equal("https://cdn.example/a.bin?x=1&y=2", link.Url);
        Assert.Equal("https://cdn.example/b.bin", link.FileName);
    }

    [Theory]
    [InlineData("""{ "site": "localhost", "click": "Download" }""", "simple", "direct/x?a=1&b=2")]
    [InlineData("""{ "site": "localhost", "steps": [{ "click": "next page" }, { "click": "Free download", "wait": 1 }] }""", "simple", "direct/x")]
    [InlineData("""{ "site": "localhost" }""", "direct/x", "direct/x")]
    [InlineData("""{ "site": "localhost", "between": { "to": ["class=\"b\" href=\"", "\""] }, "download": "{to}" }""", "simple", "direct/x?a=1&b=2")]
    public async Task Simple_format_finds_the_file(string json, string path, string expected)
    {
        var link = await Resolve(Parse(json), _base + path);
        Assert.Equal(_base + expected, link.Url);
    }

    [Theory]
    [InlineData("Download File 119.7GB", "Download File 235.7MB", 3)] // recorded on another file
    [InlineData("Download File 235.7MB", "Download File 235.7MB", 6)] // the very one wins
    [InlineData("Download (1,2 GiB) now", "Download (300 KB) now", 3)]
    [InlineData("Скачать 1.2 ГБ", "Скачать 300 МБ", 3)]
    [InlineData("700 MB", "1.4 GB", 3)]
    [InlineData("Search", "1.4 GB", 0)]
    [InlineData("Copy link", "Download File 235.7MB", 0)]
    [InlineData("Download 1080p", "Download 720p", 0)]
    [InlineData("Download", "Download", 6)]
    [InlineData("Download 5 MB", "Download", 5)]
    [InlineData("Downloads", "Download", 4)]
    public void File_sizes_on_buttons_may_differ(string text, string wanted, int rank) => Assert.Equal(rank, HostPage.Rank(text, wanted));

    [Theory]
    [InlineData("captcha", "Download", true)]
    [InlineData("script", "Download", true)]
    [InlineData("script", "Get it", true)]
    [InlineData("script", "Not there", true)]
    [InlineData("blocked", "Download", true)]
    [InlineData("forbidden", "Download", false)]
    [InlineData("file/gone", "Download", false)]
    [InlineData("page2", "Search", false)] // leads to an error, not to a file
    public async Task Captcha_and_scripts_ask_for_the_browser(string path, string click, bool browser)
    {
        var e = await Assert.ThrowsAsync<HostException>(() => Resolve(new HostScript { Site = "localhost", Click = click }, _base + path));
        Assert.Equal(browser, e.NeedsBrowser);
        Assert.DoesNotContain(_log, l => l.Contains("POST")); // a form with a CAPTCHA is not sent without its answer
    }

    [Fact]
    public async Task Browser_setting_skips_the_quick_way()
    {
        Assert.True((await Assert.ThrowsAsync<HostException>(() => Resolve(Parse("""{ "site": "localhost", "browser": true }"""), _base + "simple"))).NeedsBrowser);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Bad_addresses_in_a_host_file_are_reported()
    {
        await Assert.ThrowsAsync<HostException>(() => Resolve(Parse("""{ "site": "localhost", "steps": [{ "url": "http://[" }], "download": "{url}" }"""), _base + "simple"));
    }

    [Fact]
    public void Saved_files_can_be_read_back()
    {
        var path = Path.Combine(_dir, "saved.json");
        Hosts.Save(path, "Прим\"ер", "example.com", ["Скачать", "a \\ b"], true);
        var f = Hosts.Read(path);
        Assert.Null(f.Problem);
        Assert.Equal("Прим\"ер", f.Name);
        Assert.Equal(["Скачать", "a \\ b"], f.Script!.AllSteps.Select(s => s.Click));
        Assert.True(f.Script.Browser);
        Assert.Contains("Скачать", File.ReadAllText(path));
        Hosts.Save(path, "x", "example.com", ["Download"], false);
        Assert.Equal("Download", Hosts.Read(path).Script!.Click);
    }

    [Theory]
    [InlineData("https://www.Example.com:8080/x?y", "example.com")]
    [InlineData("example.com", "example.com")]
    [InlineData("dl.example.com/a", "dl.example.com")]
    public void Site_names_are_taken_from_addresses(string typed, string site)
    {
        Assert.Equal(site, Hosts.SiteOf(typed));
        Assert.True(Hosts.Matches(new HostScript { Site = typed }, new Uri($"https://www.{site}/f")));
        Assert.True(Hosts.Matches(new HostScript { Site = typed }, new Uri($"https://{site}/f")));
        Assert.False(Hosts.Matches(new HostScript { Site = typed }, new Uri($"https://not{site}/f")));
    }

    [Fact]
    public void Templates_leave_other_braces_alone_and_escape()
    {
        var vars = new Dictionary<string, string> { ["id"] = "a b&c" };
        Assert.Equal("""{"id":"a%20b%26c"} {1,2}""", Hosts.Fill("""{"id":"{id|url}"} {1,2}""", vars));
        Assert.Throws<HostException>(() => Hosts.Fill("{nope}", vars));
    }

    [Fact]
    public void Broken_files_are_listed_with_the_reason()
    {
        File.WriteAllText(Path.Combine(_dir, "bad.json"), """{ "hosts": ["x.com"], "steps": [{ "extract": { "a": "([" } }], "download": "{a}" }""");
        File.WriteAllText(Path.Combine(_dir, "nohost.json"), """{ "download": "{url}" }""");
        File.WriteAllText(Path.Combine(_dir, "notjson.json"), "hello");
        File.WriteAllText(Path.Combine(_dir, "template.json"), Hosts.Template);
        Assert.Contains("pattern", Hosts.Read(Path.Combine(_dir, "bad.json")).Problem);
        Assert.Contains("hosts", Hosts.Read(Path.Combine(_dir, "nohost.json")).Problem);
        Assert.NotNull(Hosts.Read(Path.Combine(_dir, "notjson.json")).Problem);
        File.WriteAllText(Path.Combine(_dir, "between.json"), """{ "site": "x.com", "between": { "a": ["one"] }, "download": "{a}" }""");
        Assert.Contains("between", Hosts.Read(Path.Combine(_dir, "between.json")).Problem);
        var template = Hosts.Read(Path.Combine(_dir, "template.json"));
        Assert.Null(template.Problem);
        Assert.True(Hosts.Matches(template.Script!, new Uri("https://www.example.com/file/Ab12")));
    }

    [Fact]
    public void Host_files_that_come_with_the_app_are_usable()
    {
        var files = Directory.GetFiles(Hosts.BundledFolder, "*.json").Select(Hosts.Read).ToArray();
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.Null(f.Problem));
    }

    [Fact]
    public void Host_files_that_come_with_the_app_are_added_once()
    {
        var (from, to) = (Path.Combine(_dir, "from"), Path.Combine(_dir, "to", "hosts"));
        string[] Names() => [.. Directory.GetFiles(to).Select(f => Path.GetFileName(f)).Order()];
        foreach (var site in new[] { "a.test", "b.test" }) Hosts.Save(Path.Combine(from, site + ".json"), site, site, ["Download"], true);
        var settings = new Settings();
        Assert.True(Hosts.AddBundled(settings, from, to));
        Assert.Equal(["a.test.json", "b.test.json"], Names());

        File.Delete(Path.Combine(to, "a.test.json"));
        File.WriteAllText(Path.Combine(to, "b.test.json"), "mine");
        Assert.False(Hosts.AddBundled(settings, from, to));
        Assert.Equal(["b.test.json"], Names());
        Assert.Equal("mine", File.ReadAllText(Path.Combine(to, "b.test.json")));

        // A later version brings two more; the user already has a file for one of the sites, under another name.
        foreach (var site in new[] { "c.test", "d.test" }) Hosts.Save(Path.Combine(from, site + ".json"), site, site, ["Download"], true);
        Hosts.Save(Path.Combine(to, "own.json"), "own", "c.test", ["Get"], false);
        Assert.True(Hosts.AddBundled(settings, from, to));
        Assert.Equal(["b.test.json", "d.test.json", "own.json"], Names());
    }

    [Fact]
    public void Hidden_fields_are_read_from_any_quoting()
    {
        var f = Hosts.HiddenFields("""<input type="hidden" name="a" value="1"><input name='b' type='HIDDEN' value='x &amp; y'><input type="text" name="c" value="3"><input type=hidden name=d>""").ToArray();
        Assert.Equal([new("a", "1"), new("b", "x & y"), new("d", "")], f);
    }
}
