using System.Runtime.InteropServices;
using PDM.Core;

namespace PDM.App;

/// <summary>Ties the windows, the tray icon, the browser pipe and the download manager together. Lives on the UI thread.</summary>
internal sealed class AppController : ApplicationContext
{
    private readonly CancellationTokenSource _pipeStop = new();
    private readonly NotifyIcon _tray;
    private readonly Control _ui = new();
    private readonly Dictionary<Guid, ProgressForm> _progress = [];
    private readonly HashSet<Guid> _exitWhenDone = [];
    private readonly System.Windows.Forms.Timer _idle = new();
    private readonly List<HostBrowser> _needUser = []; // file host pages waiting for the user, oldest first

    private readonly HashSet<string> _readingPages = []; // of DDL sites

    public DownloadManager Manager { get; }
    public Settings Settings => Manager.Settings;
    public MainForm Main { get; private set; }

    public AppController(DownloadManager manager, bool background)
    {
        Manager = manager;
        _ui.CreateControl();
        _ = _ui.Handle;
        Main = CreateMain();
        _idle.Tick += (_, _) => ReleaseMemory();
        ReleaseMemorySoon(5);

        _tray = new NotifyIcon { Icon = Icons.App, Text = AppPaths.AppName, ContextMenuStrip = BuildTrayMenu(), Visible = true };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMain(); };
        _tray.BalloonTipClicked += (_, _) => RevealHostPage();

        Manager.Changed += OnChanged;
        Manager.FindLink = FindQueuedLinkAsync;
        _ = Task.Run(() => Ipc.ServeAsync(OnPipeRequest, _pipeStop.Token));
        if (!background)
        {
            ShowMain();
            if (!Settings.IntegrationPromptShown && AppPaths.Override is null)
            {
                Settings.IntegrationPromptShown = true;
                Settings.Save();
                _ui.BeginInvoke(() => ShowBrowserIntegration());
            }
        }
    }

    private MainForm CreateMain()
    {
        var main = new MainForm(this);
        main.VisibleChanged += (_, _) => ReleaseMemorySoon(3);
        return main;
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new PdmRenderer(), RightToLeft = L.IsRightToLeft ? RightToLeft.Yes : RightToLeft.No };
        var captcha = menu.Items.Add(L.T("The site asks for a CAPTCHA."), null, (_, _) => RevealHostPage());
        captcha.Visible = false;
        menu.Opening += (_, _) =>
        {
            captcha.Visible = _needUser.Count > 0;
            captcha.Text = _needUser.FirstOrDefault() is { CaptchaSeen: false } page ? page.Hint.Replace("&", "&&") : L.T("The site asks for a CAPTCHA.");
        };
        menu.Items.Add(L.F("Open {0}", AppPaths.AppName), null, (_, _) => ShowMain());
        menu.Items.Add(L.T("Add URL..."), null, (_, _) => AddUrl());
        menu.Items.Add(L.T("Add multiple links"), null, (_, _) => AddLinks());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Start queue"), null, (_, _) => Manager.StartQueue());
        menu.Items.Add(L.T("Stop all"), null, (_, _) => Manager.StopAll());
        menu.Items.Add(L.T("Options..."), null, (_, _) => ShowOptions());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Exit"), null, (_, _) => Exit());
        return menu;
    }

    /// <summary>Builds the main window and the tray menu again in the language from the settings. Dialogs pick it up when they open.</summary>
    private void ChangeLanguage()
    {
        L.Use(Settings.Language);
        var (old, oldMenu) = (Main, _tray.ContextMenuStrip);
        old.SaveLayout();
        Settings.ColumnWidths = null; // the titles have other lengths now
        Main = CreateMain();
        _tray.ContextMenuStrip = BuildTrayMenu();
        if (old.Visible) ShowMain();
        old.Dispose();
        oldMenu?.Dispose();
    }

    // ---------------------------------------------------------------- requests

    private HostReply OnPipeRequest(DownloadRequest r)
    {
        var version = Application.ProductVersion;
        switch (r.Type)
        {
            case "show": _ui.BeginInvoke(ShowMain); break;
            case "exit": _ui.BeginInvoke(Exit); break;
            case "options": _ui.BeginInvoke(() => ShowOptions()); break;
            case "download":
                if (Settings.RejectReason(r) is { } why) return new() { Ok = false, Reason = why, Version = version };
                Post(r);
                break;
            case "ping": break;
            default: return new() { Ok = false, Reason = L.T("unknown request"), Version = version };
        }
        return new() { Ok = true, Version = version };
    }

    public void Post(DownloadRequest r) => _ui.BeginInvoke(() => AddDownload(r));

    public void AddUrl()
    {
        using var f = new AddUrlForm();
        if (f.ShowDialog(Main.Visible ? Main : null) == DialogResult.OK)
            AddDownload(new DownloadRequest { Url = f.Address, Forced = true }, f.Login, f.Password);
    }

    public void AddLinks()
    {
        using var f = new AddLinksForm();
        if (f.ShowDialog(Main.Visible ? Main : null) != DialogResult.OK) return;
        var pages = f.Addresses.ToLookup(a => Ddl.Find(a, Settings) is not null);
        if (pages[false].Any()) QueueLinks(pages[false], f.StartQueue);
        if (pages[true].Any()) _ = PickFromPagesAsync([.. pages[true]], f.StartQueue);
    }

    /// <summary>One page after the other, so the windows don't cover each other.</summary>
    private async Task PickFromPagesAsync(string[] addresses, bool start)
    {
        foreach (var address in addresses)
            if (Ddl.Find(address, Settings) is { } site)
                await AddFromPageAsync(site, new DownloadRequest { Url = address, Forced = true }, start, () => QueueLinks([address], start));
    }

    /// <summary>A page of a DDL site: its links are found out of sight, then the user picks one of the file hosts and its links go to the queue.</summary>
    private async Task AddFromPageAsync(DdlSite site, DownloadRequest r, bool start, Action addAsFile)
    {
        if (!_readingPages.Add(r.Url)) return; // nothing shows yet, so it is easily added twice
        DdlFound? found;
        try
        {
            _tray.ShowBalloonTip(3000, AppPaths.AppName, L.F("Getting the download link from {0}...", site.Site), ToolTipIcon.Info);
            found = await DdlReader.FindAsync(Settings, r, site, AskForHostPage);
        }
        finally { _readingPages.Remove(r.Url); }
        if (found is null || _pipeStop.IsCancellationRequested) return;
        if (found.IsFile)
        {
            addAsFile();
            return;
        }
        using var f = new LinkPickerForm(Settings, r, site, found, start);
        var closed = new TaskCompletionSource();
        f.FormClosed += (_, _) => closed.TrySetResult();
        f.Show();
        ForceForeground(f);
        await closed.Task;
        if (f.Addresses.Length > 0) QueueLinks(f.Addresses, f.StartQueue, f.Referrer);
    }

    /// <summary>Puts links at the end of the main queue. Links to file hosts are looked up when their turn comes.</summary>
    public void QueueLinks(IEnumerable<string> addresses, bool start, string? referrer = null)
    {
        foreach (var address in addresses)
        {
            if (Manager.FindUnfinished(address) is { } existing)
            {
                if (referrer is not null) // it may have failed for want of one
                {
                    if (existing.SourceUrl is not null && !existing.NeedsLink) existing.SourceReferrer = referrer;
                    else existing.Referrer = referrer;
                }
                if (!existing.InQueue && existing.Status != DownloadStatus.Downloading) Manager.SetQueued(existing, true);
                continue;
            }
            var item = Manager.CreateItem(new DownloadRequest { Url = address, Referrer = referrer, Forced = true });
            Manager.IsHostLink(item);
            item.InQueue = true;
            Manager.Add(item);
        }
        if (start) Manager.StartQueue();
    }

    public void AddDownload(DownloadRequest r, string? login = null, string? password = null)
    {
        var item = Manager.CreateItem(r, login, password);
        if (Manager.FindUnfinished(item.Url) is { } existing)
        {
            var answer = TopMost(owner => Ui.Message(owner,
                L.F("This address is already in the download list:\n\n{0}\n\nYes - continue the existing download\nNo - add it again as a new download", existing.FileName),
                L.T("Duplicate download link"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question));
            if (answer == DialogResult.Cancel) return;
            if (answer == DialogResult.Yes)
            {
                if (Manager.SessionOf(existing) is null && item.ProtectedSecrets is not null) existing.ProtectedSecrets = item.ProtectedSecrets;
                Resume(existing);
                return;
            }
        }

        // The browser names the type of a download it hands over, and that is a file.
        if (Ddl.Find(item.Url, Settings) is { } site && (string.IsNullOrEmpty(r.Mime) || r.Mime.Contains("html", StringComparison.OrdinalIgnoreCase)))
        {
            _ = AddFromPageAsync(site, r, true, () => AddNew(item));
            return;
        }
        if (Hosts.Find(item.Url, Settings) is { } host)
        {
            _ = AddFromHostAsync(host, r, item, login, password);
            return;
        }
        AddNew(item);
    }

    /// <summary>A link to a file host page: the host file finds the file, which then starts in the list without opening a window.</summary>
    private async Task AddFromHostAsync(HostScript host, DownloadRequest r, DownloadItem page, string? login, string? password)
    {
        ResolvedLink link;
        try { link = await ResolveAsync(host, r); }
        catch (OperationCanceledException e) when (e is not TaskCanceledException) { return; } // the browser window was closed
        catch (Exception e) when (e is HostException or HttpRequestException or TaskCanceledException or IOException)
        {
            var answer = TopMost(owner => Ui.Message(owner,
                L.F("Could not get the download link from {0}.\n\n{1}\n\nDownload the address as it is?", host.Name, Describe(e)),
                AppPaths.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning));
            if (answer == DialogResult.Yes) AddNew(page);
            return;
        }
        var item = Manager.CreateItem(new DownloadRequest
        {
            Url = link.Url, FileName = link.FileName ?? r.FileName, Referrer = link.Referrer, UserAgent = link.UserAgent, Cookies = link.Cookies, Forced = true,
            Mime = "application/octet-stream", // so an expired link that gives a web page is an error, not a file
        }, login, password);
        item.SourceUrl = page.Url;
        item.SourceReferrer = r.Referrer;
        item.Description = page.Description;
        Manager.Add(item);
        Manager.Start(item);
    }

    /// <summary>Finds the file quietly, with a browser out of sight when the site needs one.</summary>
    private async Task<ResolvedLink> ResolveAsync(HostScript host, DownloadRequest r, bool quiet = false)
    {
        if (!quiet) _tray.ShowBalloonTip(3000, AppPaths.AppName, L.F("Getting the download link from {0}...", host.Name), ToolTipIcon.Info);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var userAgent = Settings.UserAgent;
        try { return await Task.Run(() => Hosts.ResolveAsync(host, r, userAgent, timeout.Token)); }
        catch (HostException e) when (e.NeedsBrowser) { }
        return await HostBrowser.FindInBackgroundAsync(Settings, r.Url, r.Referrer, host, AskForHostPage);
    }

    /// <summary>A file host page needs a person. A notification says so; the page opens from there or from the tray menu.</summary>
    private void AskForHostPage(HostBrowser page)
    {
        _needUser.Add(page);
        page.FormClosed += (_, _) => _needUser.Remove(page);
        _tray.ShowBalloonTip(10000, page.Text, page.Hint, ToolTipIcon.Info);
    }

    private void RevealHostPage()
    {
        if (_needUser.FirstOrDefault() is not { } page) return;
        page.Reveal();
        ForceForeground(page);
    }

    internal static string Describe(Exception e) => e switch
    {
        HostException => e.Message,
        TaskCanceledException => L.T("The server did not answer in time."),
        _ => DownloadSession.Describe(e),
    };

    private void AddNew(DownloadItem item)
    {
        if (!Settings.ShowStartDialog)
        {
            Manager.Add(item);
            Manager.Start(item);
            return;
        }
        item.Confirmed = false;
        if (Settings.StartWhileDialogOpen) Manager.Start(item);
        var f = new FileInfoForm(this, item);
        f.Show();
        ForceForeground(f);
    }

    /// <summary>Called by the "Download File Info" dialog.</summary>
    public void Accept(DownloadItem item, bool later)
    {
        item.InQueue = later;
        Manager.Add(item);
        if (later)
        {
            Manager.SessionOf(item)?.Stop();
            item.Confirmed = true;
            return;
        }
        if (Manager.SessionOf(item) is { } s) s.Confirm();
        item.Confirmed = true;
        Resume(item);
    }

    /// <summary>Continues a download. The progress window opens with it when the download windows are on.</summary>
    public void Resume(DownloadItem item, bool show = true)
    {
        if (item.Status == DownloadStatus.Complete || Manager.IsPreparing(item)) return;
        show &= Settings.ShowStartDialog;
        // Links that host files find usually expire, so a failed one is looked up again.
        if ((Manager.SessionOf(item) is null && Manager.IsHostLink(item) || item.Status == DownloadStatus.Error) && item.SourceUrl is { } source && Manager.SessionOf(item) is null && Hosts.Find(source, Settings) is { } host)
        {
            _ = RefreshAndResumeAsync(item, host, source, show);
            return;
        }
        Manager.Start(item);
        if (show) ShowProgress(item);
    }

    private async Task RefreshAndResumeAsync(DownloadItem item, HostScript host, string source, bool show)
    {
        try { await RefreshLinkAsync(item, host, source); }
        catch (OperationCanceledException e) when (e is not TaskCanceledException) { return; } // the browser window was closed
        catch (Exception e) when (e is HostException or HttpRequestException or TaskCanceledException or IOException)
        {
            if (item.NeedsLink)
            {
                Manager.Fail(item, Describe(e));
                return;
            }
            item.Error = Describe(e); // the old address may still work, so try it anyway
        }
        Manager.Start(item);
        if (show) ShowProgress(item);
    }

    private async Task RefreshLinkAsync(DownloadItem item, HostScript host, string source, bool quiet = false)
    {
        var secrets = item.Secrets;
        var referrer = item.LinkReferrer;
        var link = await ResolveAsync(host, new DownloadRequest { Url = source, Referrer = referrer, UserAgent = item.UserAgent, Cookies = secrets.Cookies }, quiet);
        if (item.NeedsLink && !item.NameLocked)
        {
            item.NameLocked = !string.IsNullOrWhiteSpace(link.FileName);
            item.FileName = item.NameLocked ? FileNames.Sanitize(link.FileName) : FileNames.FromUrl(new Uri(link.Url));
            item.Category = Categories.For(item.FileName);
            item.SaveDir = Settings.FolderFor(item.Category);
        }
        item.SourceReferrer = referrer;
        item.Url = link.Url;
        item.Referrer = link.Referrer;
        item.UserAgent = link.UserAgent;
        item.Secrets = new RequestSecrets(link.Cookies, secrets.Login, secrets.Password);
    }

    /// <summary>For the queue, which asks from any thread. Gives what went wrong, or null.</summary>
    private Task<string?> FindQueuedLinkAsync(DownloadItem item)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.BeginInvoke(async () =>
        {
            try
            {
                if (Hosts.Find(item.Url, Settings) is not { } host) throw new HostException(L.T("No host file matches this address."));
                await RefreshLinkAsync(item, host, item.Url, quiet: true);
                done.SetResult(null);
            }
            catch (OperationCanceledException e) when (e is not TaskCanceledException) { done.SetResult(HostPage.Captcha().Message); } // the page was closed
            catch (Exception e) { done.SetResult(Describe(e)); }
        });
        return done.Task;
    }

    public void ShowProgress(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Complete) return;
        if (!_progress.TryGetValue(item.Id, out var f))
        {
            f = new ProgressForm(this, item);
            _progress[item.Id] = f;
            f.FormClosed += (_, _) => _progress.Remove(item.Id);
            f.Show();
        }
        if (f.WindowState == FormWindowState.Minimized) f.WindowState = FormWindowState.Normal;
        ForceForeground(f);
    }

    public void SetExitWhenDone(DownloadItem item, bool on) { if (on) _exitWhenDone.Add(item.Id); else _exitWhenDone.Remove(item.Id); }

    private void OnChanged(DownloadItem item, ChangeKind kind)
    {
        if (_ui.IsDisposed) return;
        try
        {
            _ui.BeginInvoke(() =>
            {
                Main.OnItemChanged(item, kind);
                if (kind is ChangeKind.Completed or ChangeKind.Removed && _progress.TryGetValue(item.Id, out var f)) f.Close();
                // Idle connections stay open for 20 s in case another download wants them.
                if (Manager.ActiveCount == 0) ReleaseMemorySoon(25);
                if (kind != ChangeKind.Completed) return;
                if (_exitWhenDone.Remove(item.Id)) { Exit(); return; }
                // Queue items finish quietly, as in IDM.
                if (Settings.ShowCompleteDialog && !Manager.QueueRunning)
                {
                    var done = new CompleteForm(this, item);
                    done.Show();
                    ForceForeground(done);
                }
            });
        }
        catch (InvalidOperationException) { } // shutting down
    }

    // ---------------------------------------------------------------- windows

    public void ShowMain()
    {
        Main.Show();
        if (Main.WindowState == FormWindowState.Minimized) Main.WindowState = FormWindowState.Normal;
        ForceForeground(Main);
    }

    public void ShowOptions(int tab = 0)
    {
        var language = Settings.Language;
        using var f = new OptionsForm(this, tab);
        if (f.ShowDialog(Main.Visible ? Main : null) == DialogResult.OK)
        {
            Settings.Save();
            Manager.ApplySettings();
            // Later, because the menu or button that opened the dialog belongs to the window being replaced.
            if (Settings.Language != language) _ui.BeginInvoke(ChangeLanguage);
        }
    }

    public void ShowBrowserIntegration()
    {
        using var f = new IntegrationForm();
        f.ShowDialog(Main.Visible ? Main : null);
    }

    private static DialogResult TopMost(Func<IWin32Window, DialogResult> show)
    {
        using var owner = new Form { TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1), Opacity = 0 };
        owner.Show();
        owner.Activate();
        return show(owner);
    }

    /// <summary>The request usually comes while the browser is in front, so a plain Activate would only flash the taskbar.</summary>
    private static void ForceForeground(Form f)
    {
        f.TopMost = true;
        f.Activate();
        f.BringToFront();
        f.TopMost = false;
    }

    // ---------------------------------------------------------------- memory

    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(nint process, nint min, nint max);

    /// <summary>Waits for things to settle; every call starts the wait again.</summary>
    private void ReleaseMemorySoon(int seconds)
    {
        _idle.Stop();
        _idle.Interval = seconds * 1000;
        _idle.Start();
    }

    /// <summary>Gives memory back once nothing is downloading. What stays in use is paged in again when it is touched.</summary>
    private void ReleaseMemory()
    {
        _idle.Stop();
        if (Manager.ActiveCount > 0) return; // the end of the last download asks again
        var inTray = !Application.OpenForms.Cast<Form>().Any(f => f.Visible);
        Task.Run(() =>
        {
            MemoryKeeper.Release();
            if (inTray) SetProcessWorkingSetSize(-1, -1, -1); // -1 is this process; only while no window is open, so nothing feels slow
        });
    }

    public void Exit()
    {
        if (_pipeStop.IsCancellationRequested) return;
        _pipeStop.Cancel();
        Main.SaveLayout();
        Settings.Save();
        _tray.Visible = false;
        foreach (var f in Application.OpenForms.Cast<Form>().ToArray()) f.Hide();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Manager.Changed -= OnChanged;
            _idle.Dispose();
            _tray.Dispose();
            Main.Dispose();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
