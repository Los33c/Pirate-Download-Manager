using System.Diagnostics;
using PDM.Core;
using Xunit;

namespace PDM.Tests;

public sealed class EngineTests : IDisposable
{
    private const int MB = 1024 * 1024;
    private readonly string _dir = Directory.CreateTempSubdirectory("pdmtest").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private DownloadItem Item(string url) => new()
    {
        Url = url, FileName = "file.bin", NameLocked = true, SaveDir = Path.Combine(_dir, "out"), PartPath = Path.Combine(_dir, "tmp", "x.pdmpart"),
    };

    private static async Task<DownloadSession> Run(DownloadItem item, int connections = 8)
    {
        var s = new DownloadSession(item, connections, new SpeedLimiter());
        s.Start();
        await s.Completion.WaitAsync(TimeSpan.FromSeconds(90));
        return s;
    }

    private static void AssertFile(DownloadItem item, byte[] expected)
    {
        Assert.True(File.Exists(item.FullPath));
        Assert.True(expected.AsSpan().SequenceEqual(File.ReadAllBytes(item.FullPath)), "file content differs");
        Assert.False(File.Exists(item.PartPath));
    }

    [Fact]
    public async Task Splits_over_many_connections_and_content_is_exact()
    {
        using var srv = new TestServer(24 * MB) { BytesPerSecond = 3 * MB };
        var item = Item(srv.BaseUrl + "f");
        var sw = Stopwatch.StartNew();
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.Equal(8, srv.PeakConnections);
        Assert.True(sw.Elapsed.TotalSeconds < 5, $"took {sw.Elapsed}"); // one connection would need 8 s or more
        Assert.True(item.Resumable);
    }

    [Fact]
    public async Task Fast_connections_take_work_from_slow_ones()
    {
        // Half the connections crawl. With fixed segments the 1 MB slices at 128 KB/s would take 8 s.
        using var srv = new TestServer(8 * MB) { SpeedOf = n => n % 2 == 0 ? 128 * 1024 : 4 * MB };
        var item = Item(srv.BaseUrl + "f");
        var sw = Stopwatch.StartNew();
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.True(srv.Requests > 8, "free connections should split again");
        Assert.True(sw.Elapsed.TotalSeconds < 5, $"took {sw.Elapsed}");
    }

    [Theory]
    [InlineData(0), InlineData(1), InlineData(1000), InlineData(512 * 1024), InlineData(MB + 1)]
    public async Task Small_files(int size)
    {
        using var srv = new TestServer(size);
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
    }

    [Fact]
    public async Task No_range_support_uses_one_connection()
    {
        using var srv = new TestServer(5 * MB) { Ranges = false };
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.False(item.Resumable);
        Assert.Equal(1, srv.Requests);
    }

    [Fact]
    public async Task Unknown_length()
    {
        using var srv = new TestServer(3 * MB) { Ranges = false, SendLength = false };
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.Equal(3 * MB, item.TotalSize);
    }

    [Fact]
    public async Task Pause_and_resume_keeps_progress()
    {
        using var srv = new TestServer(12 * MB) { BytesPerSecond = MB };
        var item = Item(srv.BaseUrl + "f");
        var s = new DownloadSession(item, 6, new SpeedLimiter());
        s.Start();
        while (item.Downloaded < 4 * MB) await Task.Delay(20);
        s.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.Completion);
        Assert.True(File.Exists(item.PartPath));
        var saved = item.Segments.Sum(x => x.Pos - x.Start);
        Assert.True(saved >= 4 * MB);

        // Through JSON, like an app restart.
        var json = System.Text.Json.JsonSerializer.Serialize([item], CoreJson.Default.ListDownloadItem);
        item = System.Text.Json.JsonSerializer.Deserialize(json, CoreJson.Default.ListDownloadItem)![0];
        srv.BytesSent = 0;
        srv.BytesPerSecond = 0;
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.Equal(12 * MB, item.Downloaded);
    }

    [Fact]
    public async Task Changed_file_restarts_instead_of_mixing_versions()
    {
        using var srv = new TestServer(8 * MB) { BytesPerSecond = MB };
        var item = Item(srv.BaseUrl + "f");
        var s = new DownloadSession(item, 4, new SpeedLimiter());
        s.Start();
        while (item.Downloaded < 2 * MB) await Task.Delay(20);
        s.Stop();
        try { await s.Completion; } catch (OperationCanceledException) { }
        new Random(99).NextBytes(srv.Data); // same size, new content
        srv.ETag = "\"v2\"";
        srv.BytesPerSecond = 0;
        await Run(item);
        AssertFile(item, srv.Data);
    }

    [Fact]
    public async Task Survives_dropped_connections()
    {
        using var srv = new TestServer(10 * MB) { Drop = (n, sent) => n % 3 == 0 && sent >= 300_000 };
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
    }

    [Fact]
    public async Task Connections_ask_for_exact_ranges_up_front()
    {
        using var srv = new TestServer(16 * MB) { BytesPerSecond = 2 * MB };
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.Equal(8, srv.PeakConnections);
        foreach (var start in Enumerable.Range(1, 7).Select(i => i * 2 * MB))
            Assert.Contains(srv.Log, l => l.Range == $"bytes={start}-{start + 2 * MB - 1}");
    }

    [Fact]
    public async Task Silent_connection_is_replaced_quickly()
    {
        using var srv = new TestServer(8 * MB) { BytesPerSecond = 2 * MB, Hang = (n, sent) => n == 3 && sent >= 200_000 };
        var item = Item(srv.BaseUrl + "f");
        var sw = Stopwatch.StartNew();
        await Run(item);
        AssertFile(item, srv.Data);
        Assert.True(sw.Elapsed.TotalSeconds < 15, $"took {sw.Elapsed}"); // the full timeout is 30 s
    }

    [Fact]
    public async Task Short_parts_are_continued_without_waiting()
    {
        using var srv = new TestServer(16 * MB) { MaxPart = 256 * 1024 };
        var item = Item(srv.BaseUrl + "f");
        var sw = Stopwatch.StartNew();
        await Run(item, 4);
        AssertFile(item, srv.Data);
        Assert.True(sw.Elapsed.TotalSeconds < 4, $"took {sw.Elapsed}"); // 64 parts; a retry pause after each would take 8 s
    }

    [Fact]
    public async Task Sixty_four_connections()
    {
        using var srv = new TestServer(64 * MB) { BytesPerSecond = MB };
        var item = Item(srv.BaseUrl + "f");
        await Run(item, 64);
        AssertFile(item, srv.Data);
        Assert.Equal(64, srv.PeakConnections);
    }

    [Fact]
    public async Task Respects_server_connection_limit()
    {
        using var srv = new TestServer(8 * MB) { MaxConnections = 2, BytesPerSecond = 2 * MB };
        var item = Item(srv.BaseUrl + "f");
        await Run(item);
        AssertFile(item, srv.Data);
    }

    [Fact]
    public async Task Cookies_stay_on_their_own_host()
    {
        using var cdn = new TestServer(2 * MB);
        using var site = new TestServer(0) { RedirectTo = cdn.BaseUrl + "real" };
        var item = Item(site.BaseUrl + "login-only");
        item.Referrer = "https://example.test/page";
        item.Secrets = new RequestSecrets("session=abc");
        await Run(item);
        AssertFile(item, cdn.Data);
        Assert.Equal("session=abc", site.Log[0].Cookie);
        Assert.All(cdn.Log, l => Assert.Null(l.Cookie));
        Assert.Equal("https://example.test/page", cdn.Log[0].Referer);
        Assert.Single(site.Log); // extra connections go straight to the final address
    }

    [Fact]
    public async Task Web_page_instead_of_file_is_an_error()
    {
        using var srv = new TestServer(5000) { ContentType = "text/html" };
        var item = Item(srv.BaseUrl + "f.zip");
        item.ExpectedMime = "application/zip";
        await Assert.ThrowsAsync<DownloadException>(() => Run(item));
    }

    [Fact]
    public async Task Speed_limit_is_honoured()
    {
        using var srv = new TestServer(3 * MB);
        var item = Item(srv.BaseUrl + "f");
        var s = new DownloadSession(item, 8, new SpeedLimiter { BytesPerSecond = MB });
        var sw = Stopwatch.StartNew();
        s.Start();
        await s.Completion;
        Assert.InRange(sw.Elapsed.TotalSeconds, 2.2, 4.5);
        AssertFile(item, srv.Data);
    }

    [Fact]
    public async Task Waits_for_confirmation_then_uses_the_chosen_name()
    {
        using var srv = new TestServer(MB) { Disposition = "attachment; filename=\"../../evil name.zip\"" };
        var item = Item(srv.BaseUrl + "f");
        item.NameLocked = false;
        item.Confirmed = false;
        var s = new DownloadSession(item, 4, new SpeedLimiter());
        s.Start();
        await Task.Delay(700);
        Assert.False(s.Completion.IsCompleted);
        Assert.Equal("evil name.zip", item.FileName);
        Directory.CreateDirectory(item.SaveDir);
        File.WriteAllText(item.FullPath, "existing");
        s.Confirm();
        await s.Completion;
        Assert.Equal("evil name_2.zip", item.FileName);
        Assert.Equal(srv.Data, File.ReadAllBytes(item.FullPath));
    }

    // ---------------------------------------------------------------- proxy

    private static Settings ProxySettings(ProxyType type, int port, string? login = null, string? password = null) => new()
    {
        ProxyMode = ProxyMode.Manual, ProxyType = type, ProxyHost = "127.0.0.1", ProxyPort = port, ProxyBypass = "",
        ProtectedProxyLogin = new RequestSecrets(null, login, password).Protect(),
    };

    private static async Task WithProxy(Settings s, Func<Task> action)
    {
        HttpFetcher.ApplyProxy(s);
        try { await action(); }
        finally { HttpFetcher.ApplyProxy(new Settings()); }
    }

    [Theory]
    [InlineData(ProxyType.Http, false), InlineData(ProxyType.Http, true), InlineData(ProxyType.Socks4, false), InlineData(ProxyType.Socks4a, false)]
    [InlineData(ProxyType.Socks5, false), InlineData(ProxyType.Socks5, true)]
    public async Task Every_connection_goes_through_the_proxy(ProxyType type, bool login)
    {
        using var srv = new TestServer(16 * MB) { BytesPerSecond = 2 * MB };
        using var proxy = new TestProxy { Login = login ? "me" : null, Password = login ? "p:ä" : null };
        var item = Item(srv.BaseUrl + "f");
        await WithProxy(ProxySettings(type, proxy.Port, proxy.Login, proxy.Password), () => Run(item));
        AssertFile(item, srv.Data);
        Assert.Equal(8, srv.PeakConnections);
        Assert.True(proxy.Connections >= 8, $"{proxy.Connections} connections used the proxy");
    }

    [Fact]
    public async Task Bypassed_sites_and_no_proxy_connect_directly()
    {
        using var srv = new TestServer(MB);
        using var proxy = new TestProxy();
        var s = ProxySettings(ProxyType.Http, proxy.Port);
        s.ProxyBypass = "*.test local*";
        await WithProxy(s, () => Run(Item(srv.BaseUrl + "a")));
        s.ProxyBypass = "";
        s.ProxyMode = ProxyMode.None;
        await WithProxy(s, () => Run(Item(srv.BaseUrl + "b")));
        Assert.Equal(0, proxy.Connections);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir, "out")).Length);
    }

    [Theory]
    [InlineData(ProxyType.Http, "http", true, "(407)"), InlineData(ProxyType.Http, "https", true, "(407)"), InlineData(ProxyType.Http, "https", false, "proxy refused")]
    [InlineData(ProxyType.Socks5, "http", true, "proxy")]
    public async Task Proxy_errors_name_the_proxy(ProxyType type, string scheme, bool wrongLogin, string expected)
    {
        using var proxy = new TestProxy { Login = wrongLogin ? "me" : null, Password = "right" };
        await WithProxy(ProxySettings(type, proxy.Port, "me", "wrong"), async () =>
        {
            var e = await Assert.ThrowsAsync<DownloadException>(() => Run(Item(scheme + "://files.test/f")));
            Assert.Contains(expected, e.Message);
        });
    }

    [Fact]
    public async Task Dead_proxy_is_not_bypassed()
    {
        using var srv = new TestServer(1000);
        int port;
        using (var gone = new TestProxy()) port = gone.Port;
        await WithProxy(ProxySettings(ProxyType.Http, port), async () =>
        {
            var e = await Assert.ThrowsAsync<DownloadException>(() => Run(Item(srv.BaseUrl + "f")));
            Assert.Contains("through the proxy", e.Message);
        });
        Assert.Equal(0, srv.Requests);
    }
}

public class RuleTests
{
    [Theory]
    [InlineData("a/b\\c.zip", "c.zip"), InlineData("con.txt", "_con.txt"), InlineData("", "download"), InlineData("a:b?.zip", "a_b_.zip"), InlineData("x.exe. ", "x.exe")]
    [InlineData("..", "download")]
    public void Sanitize(string input, string expected) => Assert.Equal(expected, FileNames.Sanitize(input));

    [Theory]
    [InlineData("https://x.test/a.zip", null, true), InlineData("https://x.test/a.r07", null, true), InlineData("https://x.test/page", null, false)]
    [InlineData("https://x.test/get?id=1", "Setup.EXE", true), InlineData("blob:https://x.test/1", "a.zip", false), InlineData("https://download.windowsupdate.com/a.exe", null, false)]
    public void Capture_filter(string url, string? name, bool captured) =>
        Assert.Equal(captured, new Settings().RejectReason(new DownloadRequest { Url = url, FileName = name }) is null);

    [Theory]
    [InlineData("https://x.test/setup.exe", "setup", true), InlineData("https://x.test/setup.exe", "notes.xyz", false), InlineData("https://x.test/get", "setup", false)]
    public void Name_without_extension_falls_back_to_the_address(string url, string name, bool captured) => Capture_filter(url, name, captured);

    [Fact]
    public void Every_category_type_is_captured_by_default() =>
        Assert.All(Categories.All.SelectMany(c => c.Extensions), e => Capture_filter("https://x.test/get", "a." + e, true));

    [Fact]
    public void Old_default_file_types_are_upgraded_but_edited_ones_are_kept()
    {
        const string old = "3GP 7Z AAC ACE AIF APK ARJ ASF AVI BIN BZ2 EXE GZ GZIP IMG ISO LZH M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSU " +
            "OGG OGV PDF PLJ PPS PPT QT R0* R1* RA RAR RM RMVB SEA SIT SITX TAR TIF TIFF WAV WMA WMV Z ZIP";
        Assert.Equal(Settings.DefaultFileTypes, new Settings { FileTypes = old }.Upgrade().FileTypes);
        Assert.Equal("ZIP EXE", new Settings { FileTypes = "ZIP EXE" }.Upgrade().FileTypes);
    }

    [Fact]
    public void Download_windows_are_turned_off_once()
    {
        var s = new Settings { ShowStartDialog = true, ShowCompleteDialog = true }.Upgrade();
        Assert.False(s.ShowStartDialog || s.ShowCompleteDialog);
        s.ShowStartDialog = s.ShowCompleteDialog = true; // turned on in Options
        s.Upgrade();
        Assert.True(s.ShowStartDialog && s.ShowCompleteDialog);
    }

    [Fact]
    public async Task A_browser_check_asks_for_a_host_file()
    {
        using var srv = new TestServer(1000) { Challenge = true };
        var part = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pdmpart");
        var s = new DownloadSession(new() { Url = srv.BaseUrl + "f", FileName = "f", SaveDir = Path.GetTempPath(), PartPath = part }, 8, new SpeedLimiter());
        s.Start();
        var e = await Assert.ThrowsAsync<DownloadException>(() => s.Completion.WaitAsync(TimeSpan.FromSeconds(30)));
        File.Delete(part);
        Assert.Contains("host file", e.Message);
        Assert.Equal(1, srv.Requests); // asking again would not help
    }

    [Fact]
    public void Links_are_found_in_pasted_text()
    {
        Assert.Equal(["https://a.example/x.zip", "http://b.example/?q=1&r=2"],
            Links.In("First: https://a.example/x.zip\r\n\r\nnothing here\n<a href=\"http://b.example/?q=1&r=2\">\tHTTPS://a.example/x.zip ftp://c.example/f"));
        Assert.Empty(Links.In("no links, https:// either"));
    }

    [Fact]
    public void Proxy_password_is_encrypted_and_survives_saving()
    {
        var s = new Settings { ProxyMode = ProxyMode.Manual, ProxyType = ProxyType.Socks5, ProtectedProxyLogin = new RequestSecrets(null, "me", "hunter2").Protect() };
        var json = System.Text.Json.JsonSerializer.Serialize(s, CoreJson.Default.Settings);
        Assert.DoesNotContain("hunter2", json);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, CoreJson.Default.Settings)!;
        Assert.Equal((ProxyMode.Manual, ProxyType.Socks5), (back.ProxyMode, back.ProxyType));
        Assert.Equal("hunter2", RequestSecrets.Unprotect(back.ProtectedProxyLogin).Password);
    }

    [Fact]
    public void Secrets_are_encrypted_at_rest()
    {
        var item = new DownloadItem { Secrets = new RequestSecrets("c=1", "me", "hunter2") };
        Assert.DoesNotContain("hunter2", System.Text.Json.JsonSerializer.Serialize([item], CoreJson.Default.ListDownloadItem));
        Assert.Equal("hunter2", item.Secrets.Password);
    }
}
