using System.Net;
using System.Text;
using System.Text.Json;
using PDM.Core;
using Xunit;

namespace PDM.Tests;

/// <summary>Pages of DDL sites: which links are found, and that redirects get the referrer they ask for.</summary>
public sealed class DdlTests : IDisposable
{
    private readonly HttpListener _listener;
    private readonly string _base;
    private readonly List<(string Path, string? Referrer)> _log = [];

    private static readonly HostScript Rapid = new() { Name = "Rapid", Site = "rapid.test" }, Nitro = new() { Site = "nitro.test" };
    private static readonly HostScript[] Known = [Rapid, Nitro];

    public DdlTests()
    {
        (_listener, _base) = TestServer.Listen();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => { try { Handle(c); } catch { } });
            }
        });
    }

    public void Dispose() => _listener.Close();

    private void Handle(HttpListenerContext c)
    {
        var (path, referrer, res) = (c.Request.Url!.AbsolutePath, c.Request.Headers["Referer"], c.Response);
        lock (_log) _log.Add((path, referrer));
        var fromPage = referrer == _base + "post/1";
        string? html = null;
        switch (path)
        {
            case "/post/1": html = "<a href='/out/1'>Part 1</a><a href='/out/2'>Part 2</a><a href='/go?id=3'>Part 3</a><a href='/out/dead'>x</a><a href='/about'>About</a>"; break;
            case "/out/1": Redirect(fromPage ? "/out/hop" : "https://ads.test/buy"); return;
            case "/out/hop": Redirect(fromPage ? "https://rapid.test/f/1" : "https://ads.test/buy"); return; // a browser keeps the referrer through redirects
            case "/out/2": html = """<html><meta http-equiv="refresh" content="0; url=https://rapid.test/f/2?a=1&amp;b=2"></html>"""; break;
            case "/go": html = """<script>setTimeout(() => { window.location.href = "https://nitro.test/f/3"; }, 10)</script>"""; break;
            case var p when p.StartsWith("/file/"): html = "a file host without a host file"; break;
            case var p when p.StartsWith("/s/"): Redirect("https://rapid.test/f/" + p[3..]); return;
            case "/moved": Redirect("https://rapid.test/f/9"); return;
            case "/blocked": res.StatusCode = 403; res.AddHeader("cf-mitigated", "challenge"); res.Close(); return;
            case "/file.zip": res.ContentType = "application/zip"; res.Close([1, 2, 3], false); return;
            case "/hop": Redirect("/needs"); return;
            case "/needs" when referrer == "https://ddl.test/post": res.ContentType = "application/zip"; res.Close([1, 2, 3], false); return;
            default: res.StatusCode = 404; break;
        }
        res.ContentType = "text/html; charset=utf-8";
        res.Close(Encoding.UTF8.GetBytes(html ?? "nothing"), false);

        void Redirect(string to) { res.StatusCode = 302; res.RedirectLocation = to; res.Close(); }
    }

    private static DdlPage Page(string html, string address = "https://www.ddl.test/post/1") => new(new Uri(address), new Uri(address), html, null, "test");
    private static Task<DdlResult> Scan(DdlPage page, string? referrer = null) => Ddl.ScanAsync(page, Known, referrer, null, default);

    [Fact]
    public async Task Links_are_found_wherever_they_are_and_sorted_by_host()
    {
        var hidden = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://rapid.test/f/4"));
        var result = await Scan(Page($"""
            <!-- <a href="https://rapid.test/f/old">x</a> --><script>var a = "https://rapid.test/f/script";</script>
            <a href="https://rapid.test/">Get premium</a><a href="https://nitro.test/f/1">n</a><a href='https://rapid.test/f/1?a=1&amp;b=2'>1</a>
            <pre>https://www.rapid.test/f/2
            https://rapid.test/f/3</pre><a href="https://rapid.test/f/3">again</a>
            <a href="/out/?to={hidden}">4</a><a href="https://anon.test/?https%3A%2F%2Frapid.test%2Ff%2F5">5</a>
            <a href="/menu">Menu</a><a href="https://facebook.com/share">f</a><a href="#top">top</a><a href="https://rapid.test/f/6#key">6</a>
            """));
        Assert.Equal(["Rapid", "nitro.test"], result.Hosts.Select(h => h.Name));
        Assert.Equal(["https://rapid.test/f/1?a=1&b=2", "https://www.rapid.test/f/2", "https://rapid.test/f/3", "https://rapid.test/f/4", "https://rapid.test/f/5", "https://rapid.test/f/6#key"],
            result.Hosts[0].Links);
        Assert.Empty(result.OtherSites);
    }

    [Fact]
    public async Task Redirects_are_followed_with_the_page_as_referrer()
    {
        var page = await Ddl.ReadAsync(new DownloadRequest { Url = _base + "post/1" }, "test", default);
        var result = await Ddl.ScanAsync(page!, Known, page!.AsReferrer, null, default);
        Assert.Equal(["https://rapid.test/f/1", "https://rapid.test/f/2?a=1&b=2"], result.Hosts.Single(h => h.Name == "Rapid").Links);
        Assert.Equal(["https://nitro.test/f/3"], result.Hosts.Single(h => h.Name == "nitro.test").Links);
        Assert.DoesNotContain(_log, l => l.Path == "/about");
        Assert.All(_log.Where(l => l.Path.StartsWith("/out")), l => Assert.Equal(_base + "post/1", l.Referrer));
    }

    [Fact]
    public async Task Without_the_referrer_the_link_goes_elsewhere()
    {
        var result = await Scan(Page("<a href='/out/1'>1</a>", _base + "post/1"));
        Assert.Empty(result.Hosts);
        Assert.Equal(["ads.test"], result.OtherSites);
    }

    [Fact]
    public async Task Public_pages_cannot_reach_into_the_local_network()
    {
        await Scan(Page($"<a href='{_base}out/1'>1</a><a href='http://192.168.0.1/reboot'>2</a>"));
        Assert.Empty(_log);
    }

    private static string Many(int count, Func<int, string> link) => string.Concat(Enumerable.Range(0, count).Select(i => $"<a href='{link(i)}'>{i}</a>"));

    [Fact]
    public async Task Sites_that_lead_nowhere_are_not_asked_for_every_link()
    {
        // Another port counts as another site.
        var result = await Scan(Page(Many(60, i => $"{_base}file/{i}") + "<a href='https://rapid.test/f/1'>1</a>", "http://localhost:1/post"));
        Assert.Equal(["https://rapid.test/f/1"], Assert.Single(result.Hosts).Links);
        Assert.InRange(_log.Count, 3, 10);
    }

    [Fact]
    public async Task Redirecting_sites_are_asked_for_every_link_in_order()
    {
        var result = await Scan(Page(Many(60, i => $"{_base}s/{i}"), "http://127.0.0.1:1/post"));
        Assert.Equal(Enumerable.Range(0, 60).Select(i => $"https://rapid.test/f/{i}"), Assert.Single(result.Hosts).Links);
    }

    [Fact]
    public async Task Other_sites_are_not_asked_again_when_the_page_is_read_again()
    {
        var page = Page($"<a href='{_base}s/1'>1</a><a href='{_base}file/1'>2</a>", "http://127.0.0.1:1/post");
        var followed = new DdlFollowed();
        for (var i = 0; i < 2; i++)
            Assert.Equal(["https://rapid.test/f/1"], Assert.Single((await Ddl.ScanAsync(page, Known, null, null, default, followed)).Hosts).Links);
        Assert.Equal(2, _log.Count);
    }

    [Fact]
    public async Task Parts_of_the_page_are_not_opened()
    {
        await Scan(Page($"<link rel='alternate' href='{_base}file/feed'><a href='{_base}file/cover.jpg'>1</a><a href='{_base}file/a.css?v=2'>2</a>", "http://127.0.0.1:1/post"));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Files_and_blocked_pages_are_told_apart_from_pages()
    {
        Assert.Null(await Ddl.ReadAsync(new DownloadRequest { Url = _base + "file.zip" }, "test", default));
        Assert.True((await Assert.ThrowsAsync<HostException>(() => Ddl.ReadAsync(new DownloadRequest { Url = _base + "blocked" }, "test", default))).NeedsBrowser);
    }

    [Fact]
    public async Task A_link_that_redirects_to_a_host_is_one_link()
    {
        var page = new DdlPage(new Uri("https://ddl.test/out/1"), new Uri("https://rapid.test/f/1"), "<a href='/f/other'>Other</a>", null, "test");
        Assert.Equal("https://ddl.test/", page.AsReferrer);
        Assert.Equal(["https://rapid.test/f/1"], Assert.Single((await Scan(page)).Hosts).Links);
    }

    [Fact]
    public void Pages_waiting_for_their_links_are_recognized()
    {
        Assert.True(Ddl.HasLinks(Page("<a href='https://rapid.test/f/1'>1</a>"), Known, false));
        Assert.False(Ddl.HasLinks(Page("<a href='/out/1'>1</a>"), Known, false));
        Assert.True(Ddl.HasLinks(Page("<a href='/out/1'>1</a>"), Known, true));
        Assert.False(Ddl.HasLinks(Page("<a href='/how-to-download-games'>1</a>"), Known, true));
    }

    [Fact]
    public async Task Host_files_open_the_link_with_its_referrer()
    {
        var r = new DownloadRequest { Url = _base + "hop" };
        await Assert.ThrowsAsync<HostException>(() => Hosts.ResolveAsync(new HostScript { Site = "localhost" }, r, "test", default));
        r.Referrer = "https://ddl.test/post";
        Assert.Equal(_base + "needs", (await Hosts.ResolveAsync(new HostScript { Site = "localhost" }, r, "test", default)).Url);
        r.Referrer = null;
        Assert.Equal(_base + "needs", (await Hosts.ResolveAsync(new HostScript { Site = "localhost", LinkReferrer = "https://ddl.test/post" }, r, "test", default)).Url);
    }

    [Fact]
    public void Sites_are_matched_and_saved()
    {
        Assert.Equal("ddl.test", Ddl.SiteFrom("https://www.ddl.test/some/post"));
        Assert.Null(Ddl.SiteFrom("not a site"));
        var s = new Settings { DdlSites = [new() { Site = "ddl.test", SendReferrer = false }, new() { Site = "off.test", Enabled = false }] };
        s = JsonSerializer.Deserialize(JsonSerializer.Serialize(s, CoreJson.Default.Settings), CoreJson.Default.Settings)!;
        Assert.False(Ddl.Find("https://www.ddl.test/post", s)!.SendReferrer);
        Assert.Null(Ddl.Find("https://notddl.test/post", s));
        Assert.Null(Ddl.Find("https://off.test/post", s));
        Assert.Empty(JsonSerializer.Deserialize("{}", CoreJson.Default.Settings)!.DdlSites);
    }

    [Fact]
    public void The_link_keeps_its_referrer_once_the_file_is_found()
    {
        var item = new DownloadItem { Url = "https://rapid.test/f/1", Referrer = "https://ddl.test/post" };
        item.SetHostLink();
        Assert.Equal("https://ddl.test/post", item.LinkReferrer);
        (item.SourceReferrer, item.Url, item.Referrer) = (item.LinkReferrer, "https://cdn.rapid.test/x", "https://rapid.test/f/1");
        Assert.Equal("https://ddl.test/post", item.LinkReferrer);
    }
}
