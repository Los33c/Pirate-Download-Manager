using System.Collections;
using PDM.Core;

namespace PDM.App;

internal sealed class MainForm : Form
{
    private static (string Title, int Width)[] ColumnDefs =>
        [(L.T("File Name"), 190), ("Q", 24), (L.T("Size"), 78), (L.T("Status"), 72), (L.T("Time left"), 84), (L.T("Transfer rate"), 94), (L.T("Last Try Date"), 98), (L.T("Description"), 120)];

    private readonly AppController _app;
    private readonly GridList _list = new() { Dock = DockStyle.Fill, AllowColumnReorder = true };
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.FixedSingle };
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5 };
    private readonly ToolStrip _toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, AutoSize = false, Padding = new Padding(0), Renderer = new PdmRenderer() };
    private readonly Dictionary<Guid, ListViewItem> _rows = [];
    private readonly Dictionary<Glyph, ToolStripButton> _buttons = [];
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private string _find = "";
    private Func<DownloadItem, bool> _filter = _ => true;

    private DownloadManager Manager => _app.Manager;
    private Settings Settings => _app.Settings;

    public MainForm(AppController app)
    {
        _app = app;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Font;
        Text = $"{AppPaths.AppName} {Application.ProductVersion}";
        Icon = Icons.App;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        MinimumSize = new Size(480, 300);
        ClientSize = new Size(940, 440);
        StartPosition = FormStartPosition.CenterScreen;
        if (L.IsRightToLeft)
        {
            RightToLeft = RightToLeft.Yes;
            _list.RightToLeft = _tree.RightToLeft = RightToLeft.No; // file names and sizes read left to right
        }

        BuildList();
        BuildTree();
        var menu = BuildMenu();
        BuildToolbar();
        Controls.Add(_split);
        Controls.Add(_toolbar);
        Controls.Add(menu);
        MainMenuStrip = menu;

        if (Settings.WindowBounds is [var x, var y, var w, var h] && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(x, y, w, 40))))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(x, y, w, h);
        }
        if (Settings.Maximized) WindowState = FormWindowState.Maximized;

        _timer.Tick += (_, _) => RefreshActive();
        _timer.Start();
        Reload();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _split.Panel1MinSize = 60;
        _split.SplitterDistance = LogicalToDeviceUnits(150);
        _split.Panel1Collapsed = !Settings.ShowCategories;
    }

    // ---------------------------------------------------------------- list

    private void BuildList()
    {
        var defs = ColumnDefs;
        for (var i = 0; i < defs.Length; i++)
            _list.Columns.Add(defs[i].Title, Settings.ColumnWidths is { } w && w.Length == defs.Length ? w[i] : DefaultWidth(i));
        _list.SmallImageList = new ImageList { ImageSize = new Size(1, LogicalToDeviceUnits(17)) }; // sets the row height
        _list.RowImage = r => Icons.ForFile(((DownloadItem)r.Tag!).FileName);
        _list.ListViewItemSorter = new RowSorter(this);
        _list.SortMark = (Settings.SortColumn, Settings.SortDescending);
        _list.ColumnClick += (_, e) => SortBy(e.Column);
        _list.SelectedIndexChanged += (_, _) => UpdateCommands();
        _list.ItemActivate += (_, _) => OpenSelected();
        _list.ContextMenuStrip = BuildContextMenu();
        _list.ClientSizeChanged += (_, _) => FillWidth();
        _split.Panel2.Controls.Add(_list);
    }

    private int DefaultWidth(int column)
    {
        var (title, width) = ColumnDefs[column];
        var room = LogicalToDeviceUnits(width);
        if (L.Code == "en" || title == "Q") return room;
        if (column == 3) title = new[] { title, L.T("Complete"), L.T("Connecting") }.MaxBy(t => t.Length)!;
        return Math.Max(room, TextRenderer.MeasureText(title, Theme.Font).Width + LogicalToDeviceUnits(16)); // and the sort mark
    }

    /// <summary>The last column always ends at the window edge, or keeps a readable minimum.</summary>
    private void FillWidth()
    {
        var last = _list.Columns[^1];
        var others = _list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) - last.Width;
        var width = Math.Max(LogicalToDeviceUnits(120), _list.ClientSize.Width - others);
        if (last.Width != width) last.Width = width;
    }

    private void SortBy(int column)
    {
        Settings.SortDescending = Settings.SortColumn == column && !Settings.SortDescending;
        Settings.SortColumn = column;
        _list.SortMark = (column, Settings.SortDescending);
        _list.Sort();
        _list.Invalidate(true);
    }

    private sealed class RowSorter(MainForm form) : IComparer
    {
        public int Compare(object? a, object? b)
        {
            var (x, y) = ((DownloadItem)((ListViewItem)a!).Tag!, (DownloadItem)((ListViewItem)b!).Tag!);
            var r = form.Settings.SortColumn switch
            {
                0 => StringComparer.CurrentCultureIgnoreCase.Compare(x.FileName, y.FileName),
                1 => x.InQueue.CompareTo(y.InQueue),
                2 => Nullable.Compare(x.TotalSize, y.TotalSize),
                3 => Progress(x).CompareTo(Progress(y)),
                7 => StringComparer.CurrentCultureIgnoreCase.Compare(x.Description, y.Description),
                _ => x.LastTry.CompareTo(y.LastTry),
            };
            if (r == 0) r = x.Added.CompareTo(y.Added);
            return form.Settings.SortDescending ? -r : r;
        }

        private static double Progress(DownloadItem i) => i.Status == DownloadStatus.Complete ? 101 : i.Percent;
    }

    private void Reload()
    {
        var selected = Selected.Select(i => i.Id).ToHashSet();
        _list.BeginUpdate();
        _list.Items.Clear();
        _rows.Clear();
        foreach (var i in Manager.Items)
            if (_filter(i)) AddRow(i).Selected = selected.Contains(i.Id);
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.EnsureVisible(_list.Items.Count - 1);
        UpdateCommands();
    }

    private ListViewItem AddRow(DownloadItem item)
    {
        var row = new ListViewItem(item.FileName) { Tag = item };
        for (var c = 1; c < _list.Columns.Count; c++) row.SubItems.Add("");
        _rows[item.Id] = row;
        Fill(row, item);
        _list.Items.Add(row);
        return row;
    }

    private void Fill(ListViewItem row, DownloadItem i)
    {
        var s = i.Status == DownloadStatus.Downloading ? Manager.SessionOf(i) : null;
        var speed = s?.Speed ?? 0;
        GridList.SetText(row, 0, i.FileName);
        GridList.SetText(row, 1, i.InQueue ? "●" : "");
        GridList.SetText(row, 2, Format.Size(i.TotalSize));
        GridList.SetText(row, 3, i.Status switch
        {
            DownloadStatus.Complete => L.T("Complete"),
            DownloadStatus.Error => L.T("Error"),
            _ => i.TotalSize is > 0 ? $"{i.Percent:0.00}%" : i.Downloaded > 0 ? Format.Size(i.Downloaded) : s is not null || Manager.IsPreparing(i) ? L.T("Connecting") : "",
        });
        GridList.SetText(row, 4, speed > 0 && i.TotalSize is { } t ? Format.TimeLeft((t - i.Downloaded) / speed) : "");
        GridList.SetText(row, 5, Format.Speed(speed));
        GridList.SetText(row, 6, L.Date(i.LastTry));
        GridList.SetText(row, 7, i.Description.Length > 0 ? i.Description : i.Error ?? "");
    }

    private void RefreshActive()
    {
        if (!Visible || Manager.ActiveCount == 0) return;
        foreach (var i in Manager.Items)
            if (i.Status == DownloadStatus.Downloading && _rows.TryGetValue(i.Id, out var row)) Fill(row, i);
    }

    public void OnItemChanged(DownloadItem item, ChangeKind kind)
    {
        var show = kind != ChangeKind.Removed && Manager.Items.Contains(item) && _filter(item);
        if (_rows.TryGetValue(item.Id, out var row))
        {
            if (show) Fill(row, item);
            else { _rows.Remove(item.Id); row.Remove(); }
        }
        else if (show) AddRow(item).EnsureVisible();
        UpdateCommands();
    }

    private DownloadItem[] Selected => [.. _list.SelectedItems.Cast<ListViewItem>().Select(r => (DownloadItem)r.Tag!)];

    // ---------------------------------------------------------------- categories

    private void BuildTree()
    {
        _tree.BackColor = Theme.Dark ? Theme.Window : Color.White;
        _tree.ForeColor = Theme.Text;
        _tree.LineColor = Theme.Dim;
        Theme.DarkScroll(_tree);
        var size = LogicalToDeviceUnits(16);
        var images = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        images.Images.Add("all", Icons.Folder(size, null));
        images.Images.Add("unfinished", Icons.Folder(size, Color.FromArgb(0xF0, 0x8A, 0x24)));
        images.Images.Add("finished", Icons.Folder(size, Color.FromArgb(0x2E, 0xB8, 0x4A)));
        images.Images.Add("queue", Icons.Folder(size, Color.FromArgb(0x3A, 0x86, 0xE0)));
        foreach (var (name, ext) in Categories.All) images.Images.Add(name, Icons.ForFile(name == "Video" ? "x.mp4" : "x." + ext[0]));
        _tree.ImageList = images;

        Node(L.T("All Downloads"), "all", _ => true).Expand();
        Node(L.T("Unfinished"), "unfinished", i => i.Status != DownloadStatus.Complete);
        Node(L.T("Finished"), "finished", i => i.Status == DownloadStatus.Complete);
        var queues = _tree.Nodes.Add("q", L.T("Queues"), "queue", "queue");
        queues.Tag = (Func<DownloadItem, bool>)(i => i.InQueue);
        queues.Nodes.Add("mq", L.T("Main download queue"), "queue", "queue").Tag = queues.Tag;
        _tree.SelectedNode = _tree.Nodes[0];
        _tree.AfterSelect += (_, e) => { _filter = (Func<DownloadItem, bool>)e.Node!.Tag!; Reload(); };

        TreeNode Node(string text, string image, Func<DownloadItem, bool> filter)
        {
            var n = _tree.Nodes.Add(text, text, image, image);
            n.Tag = filter;
            foreach (var (name, _) in Categories.All)
                n.Nodes.Add(name, L.T(name), name, name).Tag = (Func<DownloadItem, bool>)(i => filter(i) && i.Category == name);
            return n;
        }

        var header = new Panel { Dock = DockStyle.Top, Height = 18, BackColor = Theme.Dark ? Color.FromArgb(0x5F, 0x5F, 0x5F) : Color.FromArgb(0xE1, 0xE6, 0xEE) };
        var close = new Label { Text = "✕", Dock = DockStyle.Right, Width = 18, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand, AccessibleName = L.T("Hide categories") };
        close.Click += (_, _) => ToggleCategories();
        header.Controls.Add(new Label { Text = L.T("Categories"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
        header.Controls.Add(close);
        _split.Panel1.Controls.Add(_tree);
        _split.Panel1.Controls.Add(header);
    }

    private void ToggleCategories()
    {
        Settings.ShowCategories = !Settings.ShowCategories;
        _split.Panel1Collapsed = !Settings.ShowCategories;
    }

    // ---------------------------------------------------------------- menus and toolbar

    private static ToolStripMenuItem Item(string text, Action click, Func<bool>? enabled = null, Keys keys = Keys.None, string? hint = null) =>
        new(text, null, (_, _) => click()) { Tag = enabled, ShortcutKeys = keys, ShortcutKeyDisplayString = hint };

    private static void AutoEnable(ToolStripDropDown menu) => menu.Opening += (_, _) =>
    {
        foreach (ToolStripItem i in menu.Items)
            if (i.Tag is Func<bool> f) i.Enabled = f();
    };

    private MenuStrip BuildMenu()
    {
        var bar = new MenuStrip { Renderer = new PdmRenderer(), Padding = new Padding(2, 2, 0, 3), Font = Theme.Font, BackColor = Theme.MenuBar };
        Top(L.T("&Tasks"),
            Item(L.T("Add new download"), _app.AddUrl, null, Keys.Control | Keys.N),
            Item(L.T("Add multiple links"), _app.AddLinks, null, Keys.Control | Keys.Shift | Keys.N),
            new ToolStripSeparator(),
            Item(L.T("Exit"), _app.Exit));
        Top(L.T("&File"),
            Item(L.T("Stop Download"), StopSelected, CanStop),
            Item(L.T("Remove"), DeleteSelected, Any),
            Item(L.T("Download Now"), ResumeSelected, CanResume),
            Item(L.T("Redownload"), RedownloadSelected, Any));

        var limiter = new ToolStripMenuItem(L.T("Speed Limiter"));
        var limitOn = Item(L.T("Turn on"), () => SetLimiter(true));
        var limitOff = Item(L.T("Turn off"), () => SetLimiter(false));
        limiter.DropDownItems.AddRange([limitOn, limitOff, new ToolStripSeparator(), Item(L.T("Settings..."), () => _app.ShowOptions(OptionsForm.ConnectionTab))]);
        limiter.DropDownOpening += (_, _) => { limitOn.Checked = Settings.SpeedLimitEnabled; limitOff.Checked = !Settings.SpeedLimitEnabled; };
        Top(L.T("&Downloads"),
            Item(L.T("Stop All"), StopAll, () => Manager.ActiveCount > 0),
            new ToolStripSeparator(),
            Item(L.T("Delete All Completed"), DeleteCompleted, AnyCompleted),
            new ToolStripSeparator(),
            Item(L.T("Find"), Find, null, Keys.Control | Keys.F),
            Item(L.T("Find Next"), FindNext, null, Keys.F3),
            new ToolStripSeparator(),
            Item(L.T("Start queue"), StartQueue, CanStartQueue),
            Item(L.T("Stop queue"), StopQueue, () => Manager.QueueRunning),
            new ToolStripSeparator(),
            limiter,
            new ToolStripSeparator(),
            Item(L.T("Options"), () => _app.ShowOptions()));

        var arrange = new ToolStripMenuItem(L.T("Arrange files"));
        foreach (var (column, title) in new[]
                 {
                     (0, L.T("by file name")), (1, L.T("by queue")), (2, L.T("by size")), (3, L.T("by status")), (6, L.T("by last try date")), (7, L.T("by description")),
                 })
        {
            var i = Item(title, () => SortBy(column));
            arrange.DropDownItems.Add(i);
            arrange.DropDownOpening += (_, _) => i.Checked = Settings.SortColumn == column;
        }
        var hide = Item(L.T("Hide categories"), ToggleCategories);
        var dark = Item(L.T("Dark Mode support"), ToggleDark);
        var large = Item(L.T("Large toolbar buttons"), () => { Settings.LargeToolbar = !Settings.LargeToolbar; BuildToolbar(); });
        Top(L.T("&View"), hide, arrange, large, dark).DropDownOpening += (_, _) =>
        {
            hide.Text = Settings.ShowCategories ? L.T("Hide categories") : L.T("Show categories");
            dark.Checked = Settings.DarkModeSupport;
            large.Checked = Settings.LargeToolbar;
        };
        Top(L.T("&Help"),
            Item(L.T("Browser integration..."), _app.ShowBrowserIntegration),
            new ToolStripSeparator(),
            Item(L.F("About {0}", AppPaths.AppName), () => Ui.Message(this,
                $"{AppPaths.AppName} {Application.ProductVersion}\n\n" + L.F("Made by {0}", "Los33"), L.T("About"), MessageBoxButtons.OK, MessageBoxIcon.Information)));
        return bar;

        ToolStripMenuItem Top(string text, params ToolStripItem[] items)
        {
            var m = new ToolStripMenuItem(text);
            m.DropDownItems.AddRange(items);
            AutoEnable(m.DropDown);
            bar.Items.Add(m);
            return m;
        }
    }

    private void BuildToolbar()
    {
        _toolbar.SuspendLayout();
        foreach (var b in _buttons.Values) b.Image?.Dispose();
        _toolbar.Items.Clear();
        _buttons.Clear();
        _toolbar.Font = Theme.Font;
        var size = LogicalToDeviceUnits(Settings.LargeToolbar ? 30 : 20);
        _toolbar.ImageScalingSize = new Size(size, size);
        _toolbar.Height = size + LogicalToDeviceUnits(27);
        Add(Glyph.Add, L.T("Add URL"), _app.AddUrl);
        Add(Glyph.AddMany, L.T("Add multiple links"), _app.AddLinks);
        Add(Glyph.Resume, L.T("Resume"), ResumeSelected);
        Add(Glyph.Stop, L.T("Stop"), StopSelected);
        Add(Glyph.StopAll, L.T("Stop All"), StopAll);
        Add(Glyph.Delete, L.T("Delete"), DeleteSelected);
        Add(Glyph.DeleteDone, L.T("Delete Completed"), DeleteCompleted);
        Add(Glyph.Options, L.T("Options"), () => _app.ShowOptions());
        Add(Glyph.QueueStart, L.T("Start Queue"), StartQueue);
        Add(Glyph.QueueStop, L.T("Stop Queue"), StopQueue);
        _toolbar.ResumeLayout();
        UpdateCommands();

        void Add(Glyph glyph, string text, Action click)
        {
            var b = new ToolStripButton(text, Icons.Toolbar(glyph, size, true))
            {
                TextImageRelation = TextImageRelation.ImageAboveText, AutoSize = false, Margin = Padding.Empty, ToolTipText = text, Tag = true,
                Size = new Size(Math.Max(LogicalToDeviceUnits(Settings.LargeToolbar ? 70 : 62), TextRenderer.MeasureText(text, Theme.Font).Width + 8), _toolbar.Height - 2),
            };
            b.Click += (_, _) => click();
            _toolbar.Items.Add(b);
            _buttons[glyph] = b;
        }
    }

    private ContextMenuStrip BuildContextMenu()
    {
        bool OneDone() => Selected is [{ Status: DownloadStatus.Complete }];
        var m = new ContextMenuStrip { Renderer = new PdmRenderer(), Font = Theme.Font };
        m.Items.AddRange(
        [
            Item(L.T("Open"), OpenSelected, OneDone),
            Item(L.T("Open with..."), () => Program.OpenWith(Selected[0].FullPath), OneDone),
            Item(L.T("Open folder"), () => Program.ShowInFolder(Selected[0].FullPath), OneDone),
            new ToolStripSeparator(),
            Item(L.T("Move/Rename"), MoveSelected, OneDone, hint: "Ctrl+M"),
            new ToolStripSeparator(),
            Item(L.T("Redownload"), RedownloadSelected, Any),
            new ToolStripSeparator(),
            Item(L.T("Resume Download"), ResumeSelected, CanResume),
            Item(L.T("Stop Download"), StopSelected, CanStop),
            new ToolStripSeparator(),
            Item(L.T("Remove"), DeleteSelected, Any, hint: "Del"),
            new ToolStripSeparator(),
            Item(L.T("Add to queue"), () => SetQueued(true), () => Selected.Any(i => !i.InQueue && i.Status != DownloadStatus.Complete)),
            Item(L.T("Delete from queue"), () => SetQueued(false), () => Selected.Any(i => i.InQueue)),
            new ToolStripSeparator(),
            Item(L.T("Properties"), ShowProperties, () => Selected.Length == 1),
        ]);
        AutoEnable(m);
        return m;
    }

    private void UpdateCommands()
    {
        if (_buttons.Count == 0) return;
        Set(Glyph.Resume, CanResume());
        Set(Glyph.Stop, CanStop());
        Set(Glyph.StopAll, Manager.ActiveCount > 0);
        Set(Glyph.Delete, Any());
        Set(Glyph.DeleteDone, AnyCompleted());
        Set(Glyph.QueueStart, CanStartQueue());
        Set(Glyph.QueueStop, Manager.QueueRunning);

        void Set(Glyph g, bool on)
        {
            var b = _buttons[g];
            if (b.Tag is bool was && was == on) return;
            b.Tag = b.Enabled = on;
            var old = b.Image;
            b.Image = Icons.Toolbar(g, _toolbar.ImageScalingSize.Width, on);
            old?.Dispose();
        }
    }

    // ---------------------------------------------------------------- commands

    private bool Any() => _list.SelectedItems.Count > 0;
    private bool AnyCompleted() => Manager.Items.Any(i => i.Status == DownloadStatus.Complete);
    private static bool IsStopped(DownloadItem i) => i.Status is not (DownloadStatus.Complete or DownloadStatus.Downloading);
    private bool CanResume() => Selected.Any(IsStopped);
    private bool CanStop() => Selected.Any(i => i.Status == DownloadStatus.Downloading);
    private bool CanStartQueue() => !Manager.QueueRunning && Manager.Items.Any(i => i.InQueue);

    private void ResumeSelected()
    {
        var items = Selected.Where(IsStopped).ToArray();
        if (items.Length == 1) _app.Resume(items[0]);
        else foreach (var i in items) _app.Resume(i, show: false);
    }

    private void StopSelected() { foreach (var i in Selected) Manager.Stop(i); }
    private void StopAll() { Manager.StopAll(); UpdateCommands(); }
    private void StartQueue() { Manager.StartQueue(); UpdateCommands(); }
    private void StopQueue() { Manager.StopQueue(); UpdateCommands(); }

    private void SetQueued(bool on)
    {
        foreach (var i in Selected)
            if (!on || i.Status != DownloadStatus.Complete) Manager.SetQueued(i, on);
    }

    private void OpenSelected()
    {
        if (Selected is not [var i]) return;
        if (i.Status == DownloadStatus.Downloading) _app.ShowProgress(i);
        else if (i.Status != DownloadStatus.Complete) ShowProperties();
        else if (File.Exists(i.FullPath)) Program.ShellOpen(i.FullPath);
        else Ui.Message(this, L.T("The file was moved or deleted."), AppPaths.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async void DeleteSelected()
    {
        var items = Selected;
        if (items.Length == 0) return;
        using var f = new DeleteForm(items);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        var files = f.DeleteFiles;
        foreach (var i in items) await Manager.RemoveAsync(i, files);
    }

    private async void DeleteCompleted()
    {
        if (Ui.Message(this, L.T("Remove all completed downloads from the list?\n\nThe downloaded files stay on your disk."), L.T("Delete Completed"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (var i in Manager.Items.Where(i => i.Status == DownloadStatus.Complete)) await Manager.RemoveAsync(i);
    }

    private async void RedownloadSelected()
    {
        var items = Selected;
        foreach (var i in items) await Manager.RedownloadAsync(i);
        if (items.Length == 1 && Settings.ShowStartDialog) _app.ShowProgress(items[0]);
    }

    private void MoveSelected()
    {
        if (Selected is not [{ Status: DownloadStatus.Complete } i]) return;
        using var d = new SaveFileDialog { InitialDirectory = i.SaveDir, FileName = i.FileName, Title = L.T("Move/Rename"), Filter = L.T("All files") + "|*.*", OverwritePrompt = true };
        if (d.ShowDialog(this) != DialogResult.OK || d.FileName == i.FullPath) return;
        try { File.Move(i.FullPath, d.FileName, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Ui.Message(this, e.Message, L.T("Move/Rename"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        i.SaveDir = Path.GetDirectoryName(d.FileName)!;
        i.FileName = Path.GetFileName(d.FileName);
        OnItemChanged(i, ChangeKind.Updated);
        Manager.Save();
    }

    private void ShowProperties()
    {
        if (Selected is not [var i]) return;
        using var f = new PropertiesForm(i);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        OnItemChanged(i, ChangeKind.Updated);
        Manager.Save();
    }

    private void SetLimiter(bool on) { Settings.SpeedLimitEnabled = on; Settings.Save(); Manager.ApplySettings(); }

    private void ToggleDark()
    {
        Settings.DarkModeSupport = !Settings.DarkModeSupport;
        Settings.Save();
        Ui.Message(this, L.F("The new look is used the next time {0} starts.", AppPaths.AppName), L.T("Dark Mode support"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Find()
    {
        using var f = new FindForm(_find);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _find = f.Query;
        FindNext();
    }

    private void FindNext()
    {
        if (_find.Length == 0) { Find(); return; }
        var start = _list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] + 1 : 0;
        for (var n = 0; n < _list.Items.Count; n++)
        {
            var row = _list.Items[(start + n) % _list.Items.Count];
            var i = (DownloadItem)row.Tag!;
            if (!new[] { i.FileName, i.Url, i.Description }.Any(t => t.Contains(_find, StringComparison.CurrentCultureIgnoreCase))) continue;
            _list.SelectedItems.Clear();
            row.Selected = row.Focused = true;
            row.EnsureVisible();
            return;
        }
        Ui.Message(this, L.F("Nothing matches \"{0}\".", _find), L.T("Find"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (_list.Focused)
        {
            switch (key)
            {
                case Keys.Control | Keys.A: foreach (ListViewItem r in _list.Items) r.Selected = true; return true;
                case Keys.Delete: DeleteSelected(); return true;
                case Keys.Control | Keys.M: MoveSelected(); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, key);
    }

    // ---------------------------------------------------------------- closing

    public void SaveLayout()
    {
        if (!IsHandleCreated) return;
        Settings.Maximized = WindowState == FormWindowState.Maximized;
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (b.Width > 0) Settings.WindowBounds = [b.X, b.Y, b.Width, b.Height];
        Settings.ColumnWidths = [.. _list.Columns.Cast<ColumnHeader>().Select(c => c.Width)];
    }

    /// <summary>The window is replaced when the language changes.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // keep running in the tray, like IDM
            SaveLayout();
            Settings.Save();
            Hide();
        }
        else _app.Exit();
        base.OnFormClosing(e);
    }
}
