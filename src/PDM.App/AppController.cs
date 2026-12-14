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

        Manager.Changed += OnChanged;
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
        menu.Items.Add(L.F("Open {0}", AppPaths.AppName), null, (_, _) => ShowMain());
        menu.Items.Add(L.T("Add URL..."), null, (_, _) => AddUrl());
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

        if (!Settings.ShowStartDialog)
        {
            Manager.Add(item);
            Resume(item);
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

    public void Resume(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Complete) return;
        Manager.Start(item);
        ShowProgress(item);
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
