using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PDM.Core;

namespace PDM.App;

/// <summary>
/// A real browser (Edge WebView2) for sites that need JavaScript or a CAPTCHA. It works out of sight: the host file's
/// clicks are done there, and the download is caught when it starts instead of being saved here. Only when the page needs
/// a person, for a CAPTCHA or because the clicks lead nowhere, the user is asked to take over in the window.
/// </summary>
internal sealed class HostBrowser : Form
{
    private static readonly SemaphoreSlim OneAtATime = new(1);

    private readonly WebView2 _view = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new() { Dock = DockStyle.Top, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle, RightToLeft = RightToLeft.No, TabStop = false };
    private readonly System.Windows.Forms.Timer _clicker = new() { Interval = 1000 };
    private readonly Settings _settings;
    private readonly string _url;
    private readonly string? _referrer;
    private readonly bool _record;
    /// <summary>Reading a page instead of looking for a download: says whether what is there now is enough.</summary>
    private readonly Func<DdlPage, bool>? _enough;
    private readonly HostStep[] _allSteps;
    private Queue<HostStep> _steps;
    /// <summary>What was clicked since the page loaded, and where. A null step is a recorded click of the user's.</summary>
    private readonly List<(string Url, HostStep? Step)> _clickedHere = [];
    private int _seen;
    private bool _busy, _caught;

    /// <summary>Seconds a CAPTCHA may take to pass by itself, as some do, before the user is asked.</summary>
    private const int CaptchaPatience = 10;
    /// <summary>Seconds without getting any further before the user is asked. Countdowns on these sites can be long.</summary>
    private const int StuckPatience = 120, NothingToClickPatience = 20;
    /// <summary>Seconds a loaded page gets to show links, and seconds it gets to load, when reading one out of sight.</summary>
    private const int LinkPatience = 10, LoadPatience = 60, ReadPatience = 120;
    /// <summary>Seconds a completely loaded page may go without any change before it is taken to have no links to show.</summary>
    private const int QuietPatience = 5;
    /// <summary>Seconds to hold out for a better button than a link to another site that only resembles the wanted one.</summary>
    private const int AwayPatience = 60;
    private readonly Action<HostBrowser>? _askUser;
    private bool _background, _asked, _gaveUp;
    /// <summary>The site turned the app away before, so a CAPTCHA on the page is in the way and not just part of a comment form.</summary>
    private bool _guarded;
    private int _reads, _quiet;
    private int _idle, _captcha, _away;
    private bool _stepped;
    /// <summary>The hint to go back to while SmartScreen's red page is in the way, otherwise null.</summary>
    private string? _hintBeforeBlock;
    /// <summary>
    /// Edge shows its red page instead of the site. Only for those who have SmartScreen switched on, so nothing about it may end up
    /// in a host file. Going on anyway is for the user to decide: the app never does that by itself.
    /// </summary>
    private bool Blocked => _hintBeforeBlock is not null;

    /// <summary>The download that was caught, or null when the window was closed first.</summary>
    public ResolvedLink? Link { get; private set; }
    /// <summary>Why the browser could not be opened.</summary>
    public string? Problem { get; private set; }
    /// <summary>Texts of what the user clicked on the way, when recording.</summary>
    public List<string> Clicks { get; } = [];
    /// <summary>The page the first click was made on, after any redirects, when recording.</summary>
    public Uri? Landed { get; private set; }
    /// <summary>The page as it was last seen, when reading one.</summary>
    private DdlPage? Page { get; set; }
    /// <summary>What the user has to do here.</summary>
    public string Hint { get; private set; }
    /// <summary>A CAPTCHA was on the page for longer than those take that pass by themselves.</summary>
    public bool CaptchaSeen { get; private set; }
    private readonly Label _hint;

    private HostBrowser(Settings settings, string url, string? referrer, HostScript? script, Action<HostBrowser>? askUser = null, Func<DdlPage, bool>? enough = null)
    {
        (_settings, _url, _record, _enough) = (settings, url, script is null && enough is null, enough);
        _referrer = (script is null ? Hosts.WebAddress(referrer) : Hosts.ReferrerFor(script, referrer))?.GetLeftPart(UriPartial.Query);
        (_askUser, _background) = (askUser, askUser is not null);
        _allSteps = [.. script?.AllSteps.TakeWhile(s => s.Click is { } c && !c.Contains('{')) ?? []];
        _steps = new(_allSteps);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Font;
        Icon = Icons.App;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        ClientSize = new Size(1040, 720);
        if (_background)
        {
            // Shown, but beside all screens: pages in a hidden window are slowed down.
            StartPosition = FormStartPosition.Manual;
            Location = new Point(SystemInformation.VirtualScreen.Right + 200, SystemInformation.VirtualScreen.Top);
        }
        else StartPosition = FormStartPosition.CenterScreen;
        Text = $"{new Uri(url).Host} - {AppPaths.AppName}";
        _address.BackColor = Theme.Input;
        _address.ForeColor = Theme.Text;
        _address.Text = url;
        Hint = _enough is not null
            ? L.T("Go to where the links are, solving the CAPTCHA if there is one. This window closes by itself when it sees links to known file hosts.")
            : _record
                ? L.T("Click through to the download as you usually would. Your clicks are recorded, and nothing is downloaded.")
                : L.T("Solve the CAPTCHA if there is one, and click the download on the page. It is picked up as soon as it starts.");
        _hint = new Label
        {
            Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 4, 8, 4), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Bold,
            RightToLeft = L.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No,
            Text = Hint,
        };
        Controls.AddRange([_view, _address, _hint]); // the last one docks first
        if (_enough is not null) _clicker.Interval = 500; // the links are often there at once
        _clicker.Tick += async (_, _) =>
        {
            if (Blocked) return; // the user's turn, however long it takes
            if (_enough is not null)
            {
                if (_background && !_asked && ++_reads >= Ticks(ReadPatience)) // a page so busy that it doesn't even answer
                {
                    _gaveUp = true;
                    Close();
                    return;
                }
                await ReadAsync();
                return;
            }
            if (_background && ++_idle >= (_steps.Count > 0 || _stepped ? StuckPatience : NothingToClickPatience))
            {
                if (!_asked && _captcha == 0 && _steps.TryPeek(out var missing))
                {
                    _hint.Text = Hint = L.F("Could not find \"{0}\" on {1}.", missing.Click ?? "", new Uri(_url).Host);
                }
                AskUser();
            }
            await ClickNextAsync();
        };
        Shown += async (_, _) => await OpenAsync();
    }

    /// <summary>Gets to the file in a window the user sees. Throws <see cref="OperationCanceledException"/> when it is closed instead.</summary>
    public static async Task<ResolvedLink> FindAsync(Settings settings, string url, string? referrer, HostScript script, IWin32Window owner)
    {
        await OneAtATime.WaitAsync(); // several links at once would bury each other, and share one profile
        try
        {
            using var f = new HostBrowser(settings, url, referrer, script);
            f.ShowDialog(owner);
            return f.Result();
        }
        finally { OneAtATime.Release(); }
    }

    /// <summary>
    /// Gets to the file out of sight. <paramref name="askUser"/> is called when the page needs a person; nothing is shown
    /// until <see cref="Reveal"/>. Throws <see cref="OperationCanceledException"/> when the user closes the window then.
    /// </summary>
    public static async Task<ResolvedLink> FindInBackgroundAsync(Settings settings, string url, string? referrer, HostScript script, Action<HostBrowser> askUser)
    {
        await OneAtATime.WaitAsync();
        var waiting = true;
        void Next() // a page that waits for the user doesn't hold up the links after it
        {
            if (!waiting) return;
            waiting = false;
            OneAtATime.Release();
        }
        try
        {
            using var f = new HostBrowser(settings, url, referrer, script, b => { Next(); askUser(b); });
            var closed = new TaskCompletionSource();
            f.FormClosed += (_, _) => closed.TrySetResult();
            f.Show();
            await closed.Task;
            return f.Result();
        }
        finally { Next(); }
    }

    private ResolvedLink Result() => Link ?? throw (Problem is { } p ? new HostException(p) : new OperationCanceledException());

    private void AskUser()
    {
        if (!_background || _asked || _caught || IsDisposed) return;
        _asked = true;
        _askUser?.Invoke(this);
    }

    private void AskForCaptcha()
    {
        CaptchaSeen = true;
        AskUser();
    }

    /// <summary>Brings a window that worked out of sight to the user.</summary>
    public void Reveal()
    {
        if (IsDisposed || _caught) return;
        if (_background)
        {
            _background = false;
            Hide(); // the taskbar only notices the new style when the window is shown again
            UpdateStyles();
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2));
            Show();
            if (_steps.Count == 0 && _enough is null) _clicker.Stop();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override bool ShowWithoutActivation => _background;

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80, appWindow = 0x40000;
            var p = base.CreateParams;
            if (_background) p.ExStyle = (p.ExStyle | toolWindow) & ~appWindow; // not in the taskbar or Alt+Tab
            return p;
        }
    }

    /// <summary>Records the way to a download, for the host file wizard.</summary>
    public static async Task<(ResolvedLink? Link, List<string> Clicks, Uri? Landed, string? Problem)> RecordAsync(Settings settings, string url, string? referrer, IWin32Window owner)
    {
        await OneAtATime.WaitAsync();
        try
        {
            using var f = new HostBrowser(settings, url, referrer, null);
            f.ShowDialog(owner);
            return (f.Link, f.Clicks, f.Landed, f.Problem);
        }
        finally { OneAtATime.Release(); }
    }

    /// <summary>
    /// Shows a page until <paramref name="enough"/>, which is asked on a background thread, or until the user closes the window.
    /// Gives the page as it was then, or null when it never loaded.
    /// </summary>
    public static DdlPage? ReadPage(Settings settings, string url, string? referrer, Func<DdlPage, bool> enough, IWin32Window owner)
    {
        // Not in line with the others: the user is looking at this one, and those may take minutes out of sight.
        using var f = new HostBrowser(settings, url, referrer, null, enough: enough);
        f.ShowDialog(owner);
        return f.Problem is { } p ? throw new HostException(p) : f.Page;
    }

    /// <summary>
    /// The same out of sight. A page without such links is given as it is after a while; <paramref name="askUser"/> is only called
    /// for a CAPTCHA. Closed says that the user closed the page then.
    /// </summary>
    public static async Task<(DdlPage? Page, bool Closed)> ReadPageInBackgroundAsync(Settings settings, string url, string? referrer, Func<DdlPage, bool> enough,
        bool guarded, Action<HostBrowser> askUser)
    {
        using var f = new HostBrowser(settings, url, referrer, null, askUser, enough) { _guarded = guarded };
        var closed = new TaskCompletionSource();
        f.FormClosed += (_, _) => closed.TrySetResult();
        f.Show();
        await closed.Task;
        return f.Problem is { } p ? throw new HostException(p) : (f.Page, f.Page is null && !f._gaveUp);
    }

    /// <summary>How often the timer fires in so many seconds.</summary>
    private int Ticks(int seconds) => seconds * 1000 / _clicker.Interval;

    /// <summary>Out of sight, nobody closes a page that has no links. Once the user was asked, it is theirs.</summary>
    private void GiveUpAfter(int patience)
    {
        if (!_background || _asked || ++_idle < Ticks(patience)) return;
        _gaveUp = true;
        Close();
    }

    private async Task ReadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var core = _view.CoreWebView2;
            if (core is null || !Uri.TryCreate(core.Source, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
            {
                GiveUpAfter(LoadPatience);
                return;
            }
            // Nothing while Cloudflare checks the visitor. That often passes by itself.
            var json = await core.ExecuteScriptAsync("window._cf_chl_opt ? 'captcha' : document.readyState === 'loading' || !document.documentElement ? ''"
                + " : (document.readyState === 'complete' ? '+' : '-') + document.documentElement.outerHTML");
            var answer = await Task.Run(() => JsonSerializer.Deserialize<string>(json)); // pages can be megabytes, too much for the window's thread
            if (IsDisposed) return;
            _captcha = answer == "captcha" ? _captcha + 1 : 0;
            if (_captcha >= Ticks(CaptchaPatience)) AskForCaptcha();
            if (_captcha > 0) return;
            if (answer is not { Length: > 1 })
            {
                GiveUpAfter(LoadPatience);
                return;
            }
            var html = answer[1..];
            _quiet = answer[0] == '+' && html == Page?.Html ? _quiet + 1 : 0;
            var cookies = string.Join("; ", (await core.CookieManager.GetCookiesAsync(address.AbsoluteUri)).Select(c => $"{c.Name}={c.Value}"));
            var page = new DdlPage(new Uri(_url), address, html, cookies.Length > 0 ? cookies : null, core.Settings.UserAgent);
            if (Blocked) return;
            Page = page;
            // For a whole second, so that a page still adding links gets to finish.
            _seen = await Task.Run(() => _enough!(page)) ? _seen + 1 : 0;
            if (IsDisposed || Blocked) return;
            if (_seen > Ticks(1)) Close();
            else if (_seen == 0 && _guarded && HostPage.HasCaptcha(html) && _idle >= Ticks(LinkPatience) - 1) AskForCaptcha(); // the links are behind it
            else if (_seen == 0) GiveUpAfter(!_guarded && _quiet >= Ticks(QuietPatience) ? 0 : LinkPatience);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or JsonException) { } // closing, or between two pages
        finally { _busy = false; }
    }

    private async Task OpenAsync()
    {
        try
        {
            var options = new CoreWebView2EnvironmentOptions(ProxyArguments(_settings));
            var profile = Path.Combine(Path.GetDirectoryName(AppPaths.DefaultTemp)!, "Browser"); // kept, so logins last
            var environment = await CoreWebView2Environment.CreateAsync(null, profile, options);
            if (IsDisposed) return;
            await _view.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;
            var core = _view.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = s.AreHostObjectsAllowed = s.IsPasswordAutosaveEnabled = s.IsGeneralAutofillEnabled = false;
            s.IsWebMessageEnabled = _record;
            core.SourceChanged += (_, _) => { _address.Text = core.Source; _seen = _away = _quiet = 0; };
            core.ContentLoading += (_, e) => OnContent(e.IsErrorPage);
            core.DOMContentLoaded += async (_, _) => await LookForBlockAsync();
            core.WindowCloseRequested += (_, _) => { if (Blocked) BeginInvoke(Close); }; // the button on the red page
            core.DownloadStarting += OnDownload;
            core.NewWindowRequested += OnPopup;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.BasicAuthenticationRequested += (_, _) => BeginInvoke(AskUser); // the browser asks for the login itself
            if (_record)
            {
                core.WebMessageReceived += OnClicked;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(TextOf + Recorder);
            }
            Go(core);
            if (_steps.Count > 0 || _background || _enough is not null) _clicker.Start();
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            if (IsDisposed) return;
            Problem = L.F("The browser window could not be opened. It needs the Microsoft Edge WebView2 Runtime.\n\n{0}", e.Message);
            Close();
        }
    }

    private void Go(CoreWebView2 core)
    {
        if (_referrer is not null) ComeFrom(core, core.Environment, _referrer);
        core.Navigate(_referrer ?? _url);
    }

    /// <summary>
    /// The browser drops a Referer header it did not make itself. So it is given an empty page under the referrer's address, without
    /// asking that site, which goes straight on to the link. That way it lasts through redirects, and scripts see it as well.
    /// </summary>
    private void ComeFrom(CoreWebView2 core, CoreWebView2Environment environment, string referrer)
    {
        if (_comingFrom) return;
        _comingFrom = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += Answer;

        void Answer(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            _comingFrom = false;
            core.WebResourceRequested -= Answer;
            core.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
            if (e.Request.Uri != referrer) return;
            var html = $"<!DOCTYPE html><meta name=\"referrer\" content=\"unsafe-url\"><script>location.replace({JsonSerializer.Serialize(_url)})</script>";
            e.Response = environment.CreateWebResourceResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
        }
    }

    // ---------------------------------------------------------------- SmartScreen

    /// <summary>The red page has an address of its own that only scripts see; outside it goes by the address of the site. Its texts are translated, its ids are not.</summary>
    private const string IsBlockPage = "location.protocol === 'chrome-error:' && !!document.querySelector('#overrideLink,#DoOverride,#moreInformationDropdownLink')";

    private bool _errorPage, _comingFrom, _wentAgain;

    /// <summary>Another page is there, which also ends a block.</summary>
    private void OnContent(bool error)
    {
        _errorPage = error;
        if (!error) _clickedHere.Clear();
        if (_hintBeforeBlock is not { } hint) return;
        _hintBeforeBlock = null;
        _hint.Text = Hint = hint;
        _idle = _captcha = _seen = _away = _quiet = _reads = 0;
    }

    private async Task LookForBlockAsync()
    {
        if (!_errorPage || Blocked || _caught) return;
        var core = _view.CoreWebView2;
        try
        {
            if (await core.ExecuteScriptAsync(IsBlockPage) != "true" || !_errorPage || Blocked || _caught || IsDisposed) return;
            var address = core.Source;
            if (Hosts.WebAddress(address) is null)
            {
                // Rarely the red page comes before the site has an address, and going on from there leads nowhere. Once more, for one that works.
                if (!_wentAgain)
                {
                    _wentAgain = true;
                    _steps = new(_allSteps);
                    Clicks.Clear();
                    if (_steps.Count > 0) _clicker.Start(); // stops after the last step
                    Go(core);
                    return;
                }
                address = _url;
            }
            _hintBeforeBlock = Hint;
            _hint.Text = Hint = L.F("Microsoft Defender SmartScreen has blocked {0} as unsafe. Close this window to stop, or continue from the red page if you trust the site.",
                new Uri(address).Host);
            Page = null;
            if (address == _referrer) ComeFrom(core, core.Environment, _referrer);
            Rewind(address);
            AskUser();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or UriFormatException) { } // closing, or between two pages
    }

    /// <summary>
    /// SmartScreen often answers only after the page has loaded, and going on loads it again. So what was clicked on it in the meantime
    /// has to be clicked once more, and counts only once in a recording.
    /// </summary>
    private void Rewind(string address)
    {
        var again = _clickedHere.AsEnumerable().Reverse().TakeWhile(c => c.Url == address).Reverse().ToArray();
        _clickedHere.Clear();
        if (again.Length == 0) return;
        if (_record)
        {
            Clicks.RemoveRange(Clicks.Count - again.Length, again.Length);
            return;
        }
        _steps = new(again.Select(c => c.Step!).Concat(_steps));
        _clicker.Start(); // stops after the last step
    }

    /// <summary>The proxy from Options. A login is asked for by the browser itself.</summary>
    internal static string ProxyArguments(Settings s)
    {
        if (s.ProxyMode == ProxyMode.None) return "--no-proxy-server";
        if (s.ProxyMode != ProxyMode.Manual || Uri.CheckHostName(s.ProxyHost) == UriHostNameType.Unknown) return "";
        var scheme = s.ProxyType switch { ProxyType.Https => "https", ProxyType.Socks5 => "socks5", ProxyType.Socks4 or ProxyType.Socks4a => "socks4", _ => "http" };
        var bypass = string.Join(';', s.ProxyBypass.Split([' ', '\r', '\n', '\t', ',', ';', '"'], StringSplitOptions.RemoveEmptyEntries));
        return $"--proxy-server={scheme}://{new UriBuilder(scheme, s.ProxyHost, s.ProxyPort).Uri.Authority}" + (bypass.Length > 0 ? $" --proxy-bypass-list=\"{bypass}\"" : "");
    }

    private void OnDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_enough is not null)
        {
            e.Cancel = e.Handled = true; // only the page is of interest
            return;
        }
        var web = Uri.TryCreate(e.DownloadOperation.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        if (!web && !_record) // made inside the page (blob:), so only the browser can save it
        {
            BeginInvoke(AskUser);
            return;
        }
        e.Cancel = e.Handled = true;
        if (_caught) return;
        _caught = true;
        _clicker.Stop();
        BeginInvoke(async () => await FinishAsync(e.DownloadOperation.Uri, web));
    }

    private async Task FinishAsync(string url, bool web)
    {
        var core = _view.CoreWebView2;
        var (page, agent) = (core.Source, core.Settings.UserAgent);
        string? cookies = null;
        if (web)
        {
            try { cookies = string.Join("; ", (await core.CookieManager.GetCookiesAsync(url)).Select(c => $"{c.Name}={c.Value}")); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
        if (IsDisposed) return;
        Landed ??= Hosts.WebAddress(page);
        Link = new(url, null, page.StartsWith("http", StringComparison.Ordinal) ? page : _url, string.IsNullOrEmpty(cookies) ? null : cookies, agent);
        Close();
    }

    /// <summary>File hosts open advertisements in new windows. Only the site's own pages and links to files are followed, in this window.</summary>
    private void OnPopup(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) || to.Scheme is not ("http" or "https")) return;
        var (site, target) = (Hosts.SiteOf(_url), Hosts.SiteOf(e.Uri));
        var own = target == site || target.EndsWith("." + site, StringComparison.Ordinal);
        if (own || _enough is null && _settings.RejectReason(new DownloadRequest { Url = e.Uri }) is null) _view.CoreWebView2.Navigate(e.Uri);
    }

    // ---------------------------------------------------------------- clicking and recording

    /// <summary>What people see on a link or button.</summary>
    private const string TextOf = """
        const pdmSelector = 'a,button,[role=button],input[type=submit],input[type=button],input[type=image]';
        const pdmText = e => (e.innerText || e.value || e.title || e.getAttribute('aria-label') || e.alt
            || (e.querySelector('img[alt]') || {}).alt || '').replace(/\s+/g, ' ').trim();

        """;

    private const string Recorder = """
        document.addEventListener('click', e => {
            if (location.protocol === 'chrome-error:') return; // Edge's own pages, such as SmartScreen's red one, which others don't get
            if (window !== window.top || !e.isTrusted || e.detail > 1) return;
            const b = e.target.closest && e.target.closest(pdmSelector);
            if (!b) return;
            const text = pdmText(b) || (b.id ? '#' + b.id : '');
            if (text) window.chrome.webview.postMessage(text.slice(0, 120));
        }, true);
        """;

    /// <summary>Presses a button once it is there and usable. While a CAPTCHA on the page has no answer yet, that is the user's turn.</summary>
    private const string Clicker = """
        (() => {
            if (location.protocol === 'chrome-error:') return 'waiting'; // "Continue" must never press SmartScreen's "Continue to the unsafe site"
            const shown = e => e.getClientRects().length > 0 && getComputedStyle(e).visibility !== 'hidden';
            const frames = [...document.querySelectorAll('iframe')].filter(f => /captcha|challenges\.cloudflare/i.test(f.src) && shown(f) && !f.closest('.grecaptcha-badge'));
            const answers = [...document.querySelectorAll('[name=g-recaptcha-response],[name=h-captcha-response],[name=cf-turnstile-response]')];
            if (frames.length && !answers.some(a => a.value)) return 'captcha';
            if (window._cf_chl_opt) return 'captcha'; // Cloudflare's check in front of the whole site; its box can't be seen from here
            const want = WANT.replace(/\s+/g, ' ').trim().toLowerCase();
            // The same as HostPage.Rank: the size of the file on a button may be another one than in the host file.
            const sizeless = s => s.replace(SIZE, ' ').replace(/\s+/g, ' ').trim();
            const fit = (t, w) => !w ? 0 : t === w ? 3 : t.startsWith(w + ' ') ? 2 : t.includes(w) ? 1 : 0;
            const bare = sizeless(want);
            const rank = e => {
                if (want[0] === '#') return '#' + e.id.toLowerCase() === want ? 6 : 0;
                const t = pdmText(e).toLowerCase(), f = fit(t, want);
                return f ? f + 3 : bare === want ? 0 : bare ? fit(sizeless(t), bare) : t && !sizeless(t) ? 3 : 0;
            };
            // A link to another site that only resembles the text is likely an advertisement, such as "Free Download Manager" for
            // "Free download", while the real button is still to come after a countdown.
            const site = h => h.replace(/^www\./, '');
            const within = (a, b) => a === b || a.endsWith('.' + b);
            const away = e => {
                if (rank(e) === 6 || rank(e) === 3 || e.tagName !== 'A' || !/^https?:$/.test(e.protocol)) return false;
                const here = site(location.hostname), there = site(e.hostname);
                return !within(there, here) && !within(here, there);
            };
            const best = [...document.querySelectorAll(pdmSelector)].filter(e => shown(e) && !e.disabled && rank(e))
                .sort((a, b) => away(a) - away(b) || rank(b) - rank(a))[0];
            if (!best) return 'waiting';
            if (away(best) && !AWAY) return 'away ' + best.href;
            if (PRESS) best.click();
            return 'found';
        })()
        """;

    private void OnClicked(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (e.TryGetWebMessageAsString() is { Length: > 0 and <= 200 } text && Clicks.Count < 20 && !_caught)
            {
                Landed ??= Hosts.WebAddress(e.Source);
                Clicks.Add(text.ReplaceLineEndings(" "));
                _clickedHere.Add((e.Source, null));
            }
        }
        catch (ArgumentException) { } // not a text
    }

    private async Task ClickNextAsync()
    {
        if (_busy || _caught || (!_steps.TryPeek(out var step) && !_background)) return;
        _busy = true;
        try
        {
            var press = step is not null && _seen >= step.Wait;
            var script = Clicker.Replace("PRESS", press ? "true" : "false").Replace("AWAY", _away >= AwayPatience ? "true" : "false").Replace("SIZE", $"/{HostPage.SizePattern}/giu").Replace("WANT", JsonSerializer.Serialize(step?.Click ?? ""));
            var address = _view.CoreWebView2.Source;
            var answer = await _view.CoreWebView2.ExecuteScriptAsync("(() => {" + TextOf + "return " + script.Trim() + "; })()");
            _captcha = answer == "\"captcha\"" ? _captcha + 1 : 0;
            if (_captcha >= CaptchaPatience) AskForCaptcha();
            if (step is null) return; // without a step it only watches for a CAPTCHA
            if (JsonSerializer.Deserialize<string>(answer) is { } a && a.StartsWith("away ", StringComparison.Ordinal))
            {
                // Files are often kept on another site, so a link to one is fine right away.
                _away = _settings.RejectReason(new DownloadRequest { Url = a[5..] }) is null ? AwayPatience : _away + 1;
                return;
            }
            if (answer != "\"found\"") return;
            _idle = 0;
            if (!press) { _seen++; return; }
            _clickedHere.Add((address, _steps.Dequeue()));
            _stepped = true;
            _seen = _away = 0;
            if (_steps.Count == 0 && !_background) _clicker.Stop(); // from here on it is up to the page, or the user
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or JsonException) { } // closing, or between two pages
        finally { _busy = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _clicker.Dispose();
            _view.Dispose();
        }
        base.Dispose(disposing);
    }
}
