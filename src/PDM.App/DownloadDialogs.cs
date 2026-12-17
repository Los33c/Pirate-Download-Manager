using PDM.Core;

namespace PDM.App;

internal sealed class AddUrlForm : DialogBase
{
    private readonly TextBox _address, _login, _password;
    private readonly CheckBox _auth;
    public string Address { get; private set; } = "";
    public string? Login => _auth.Checked && _login.Text.Length > 0 ? _login.Text : null;
    public string? Password => _auth.Checked ? _password.Text : null;

    public AddUrlForm() : base(L.T("Enter new address to download"), 560, 98)
    {
        AddLabel(L.T("Address:"), 10, 13, 50);
        _address = AddInput("", 62, 12, 395);
        var box = Place(new GroupBox { ForeColor = Theme.Text }, 8, 38, 450, 50);
        _auth = AddCheck(L.T("Use authorization"), false, 10, -1, 120, box);
        AddLabel(L.T("Login"), 4, 21, 82, box, ContentAlignment.MiddleRight);
        _login = AddInput("", 90, 20, 120, box);
        AddLabel(L.T("Password"), 214, 21, 86, box, ContentAlignment.MiddleRight);
        _password = AddInput("", 305, 20, 120, box);
        _password.UseSystemPasswordChar = true;
        _login.Enabled = _password.Enabled = false;
        _auth.CheckedChanged += (_, _) => _login.Enabled = _password.Enabled = _auth.Checked;
        AcceptButton = AddButton(L.T("OK"), 470, 11, 80, Accept);
        CancelButton = AddButton(L.T("Cancel"), 470, 41, 80, () => DialogResult = DialogResult.Cancel);
        Done();
        // Offer the address the user just copied.
        try { if (Parse(Clipboard.GetText()) is { } uri) _address.Text = uri.AbsoluteUri; }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private static Uri? Parse(string text)
    {
        text = text.Trim();
        return text.Length is > 0 and < 4096 && Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : null;
    }

    private void Accept()
    {
        var text = _address.Text.Trim();
        var uri = Parse(text) ?? (text.Contains('.') && !text.Contains("://") ? Parse("https://" + text) : null);
        if (uri is null) { Warn(L.T("Enter an address that starts with http:// or https://.")); return; }
        Address = uri.AbsoluteUri;
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Many links at once, for the queue.</summary>
internal sealed class AddLinksForm : DialogBase
{
    private readonly TextBox _links;
    private readonly CheckBox _start;
    public string[] Addresses { get; private set; } = [];
    public bool StartQueue => _start.Checked;

    public AddLinksForm() : base(L.T("Add multiple links"), 560, 300)
    {
        AddLabel(L.T("One link per line:"), 10, 10, 540);
        _links = AddInput("", 10, 32, 540, h: 220);
        _links.AcceptsReturn = true;
        _links.MaxLength = 0; // no limit
        _links.ScrollBars = ScrollBars.Both;
        _links.WordWrap = false;
        _start = AddCheck(L.T("Start queue"), true, 10, 266, 330);
        AcceptButton = AddButton(L.T("OK"), 370, 264, 86, Accept);
        CancelButton = AddButton(L.T("Cancel"), 464, 264, 86, () => DialogResult = DialogResult.Cancel);
        Done();
        // Offer the links the user just copied.
        try { _links.Text = string.Join(Environment.NewLine, Links.In(Clipboard.GetText())); }
        catch (System.Runtime.InteropServices.ExternalException) { }
        _links.Select(_links.TextLength, 0);
    }

    private void Accept()
    {
        Addresses = Links.In(_links.Text);
        if (Addresses.Length == 0) Warn(L.T("Enter an address that starts with http:// or https://."));
        else DialogResult = DialogResult.OK;
    }
}

/// <summary>"Download File Info": shown for every new download while the data already starts coming in.</summary>
internal sealed class FileInfoForm : DialogBase
{
    private readonly AppController _app;
    private readonly DownloadItem _item;
    private readonly ComboBox _category;
    private readonly TextBox _path, _description;
    private readonly CheckBox _remember;
    private readonly PictureBox _icon;
    private readonly Label _size, _state;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private bool _pathEdited, _categoryEdited, _filling, _accepted;

    public FileInfoForm(AppController app, DownloadItem item) : base(L.T("Download File Info"), 560, 176)
    {
        _app = app;
        _item = item;
        AddLabel(L.T("URL"), 8, 13, 68, null, ContentAlignment.MiddleRight);
        AddInput(item.Url, 82, 12, 380).ReadOnly = true;
        AddLabel(L.T("Category"), 8, 41, 68, null, ContentAlignment.MiddleRight);
        _category = AddCombo(CategoryNames, item.Category, 82, 39, 160);
        AddLabel(L.T("Save As"), 8, 69, 68, null, ContentAlignment.MiddleRight);
        _path = AddInput(item.FullPath, 82, 68, 345);
        AddButton("...", 432, 66, 30, Browse);
        _remember = AddCheck("", false, 82, 92, 380);
        AddLabel(L.T("Description"), 8, 117, 68, null, ContentAlignment.MiddleRight);
        _description = AddInput("", 82, 116, 380);
        _icon = Place(new PictureBox { SizeMode = PictureBoxSizeMode.CenterImage }, 480, 14, 64, 48);
        _size = AddLabel("", 468, 66, 88, null, ContentAlignment.MiddleCenter);
        _state = AddLabel("", 468, 84, 88, null, ContentAlignment.TopCenter, 46);
        AddButton(L.T("Download Later"), 82, 145, 110, () => Finish(true));
        var start = AddButton(L.T("Start Download"), 217, 145, 110, () => Finish(false));
        AcceptButton = start;
        CancelButton = AddButton(L.T("Cancel"), 352, 145, 110, Close);
        AlsoFits(_remember, [.. CategoryNames.Select(RememberText)]);
        Done();

        SetRememberText();
        _path.TextChanged += (_, _) => { if (!_filling) _pathEdited = true; };
        _category.SelectedIndexChanged += (_, _) =>
        {
            SetRememberText();
            if (_filling) return;
            _categoryEdited = true;
            SetPath(Path.Combine(_app.Settings.FolderFor((string)_category.SelectedItem!), SafeName()));
        };
        _timer.Tick += (_, _) => UpdateInfo();
        _timer.Start();
        UpdateInfo();
        ActiveControl = start;
    }

    private static string RememberText(string category) => L.F("Remember this path for \"{0}\" category", L.T(category));
    private void SetRememberText() => _remember.Text = RememberText((string)_category.SelectedItem!);
    private string SafeName() => FileNames.Sanitize(_path.Text);
    private void SetPath(string p) { _filling = true; _path.Text = p; _filling = false; }

    private void UpdateInfo()
    {
        // The server may supply a better name than the address did.
        if (!_pathEdited && !_categoryEdited)
        {
            _filling = true;
            if ((string?)_category.SelectedItem != _item.Category) _category.SelectedItem = _item.Category;
            var p = Path.Combine(_item.SaveDir, FileNames.Unique(_item.SaveDir, _item.FileName));
            if (_path.Text != p) _path.Text = p;
            _filling = false;
        }
        _icon.Image = Icons.ForFile(_item.FileName, true);
        _size.Text = Format.Size(_item.TotalSize);
        _state.Text = _item.Status switch
        {
            DownloadStatus.Error => L.T("Error"),
            DownloadStatus.Downloading when _item.TotalSize is > 0 => L.F("{0}% received", _item.Percent.ToString("0")),
            DownloadStatus.Downloading => L.T("Connecting..."),
            _ => "",
        };
    }

    private void Browse()
    {
        using var d = new SaveFileDialog { FileName = SafeName(), Filter = L.T("All files") + "|*.*", OverwritePrompt = false };
        if (Path.GetDirectoryName(_path.Text) is { } dir && Directory.Exists(dir)) d.InitialDirectory = dir;
        if (d.ShowDialog(this) == DialogResult.OK) _path.Text = d.FileName;
    }

    private void Finish(bool later)
    {
        string? dir = null;
        var path = _path.Text.Trim();
        try
        {
            if (Path.IsPathFullyQualified(path) && Path.GetFileName(path).Length > 0) dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (dir is not null) Directory.CreateDirectory(dir);
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { dir = null; }
        if (dir is null)
        {
            Warn(L.T("The file can't be saved there. Choose another folder or name."));
            return;
        }
        _timer.Stop();
        // Keep the server's say on the name only if neither the user nor the server has settled it yet.
        _item.NameLocked = _item.NameLocked || _pathEdited || _item.TotalSize is not null;
        _item.FileName = FileNames.Unique(dir, SafeName());
        _item.SaveDir = dir;
        _item.Category = (string)_category.SelectedItem!;
        _item.Description = _description.Text.Trim();
        if (_remember.Checked)
        {
            _app.Settings.CategoryFolders[_item.Category] = dir;
            _app.Settings.Save();
        }
        _accepted = true;
        Close();
        _app.Accept(_item, later);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        if (!_accepted) _ = _app.Manager.RemoveAsync(_item);
        base.OnFormClosed(e);
    }
}

internal sealed class ProgressForm : DialogBase
{
    private const int FullHeight = 398, ShortHeight = 240;
    private readonly AppController _app;
    private readonly DownloadItem _item;
    private readonly Label _status, _size, _done, _rate, _left, _resume;
    private readonly ProgressStrip _bar;
    private readonly SegmentStrip _strip;
    private readonly GridList _connections;
    private readonly Button _pause, _details;
    private readonly CheckBox _limit;
    private readonly NumericUpDown _limitValue;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private bool _showDetails = true;

    public ProgressForm(AppController app, DownloadItem item) : base(item.FileName, 480, FullHeight)
    {
        _app = app;
        _item = item;
        MinimizeBox = true;
        var tabs = Place(new TabPanel(), 8, 8, 464, 162);
        var page = tabs.AddPage(L.T("Download status"));
        var url = AddInput(item.Url, 12, 8, 438, page);
        url.ReadOnly = true;
        url.TabStop = false;
        url.BorderStyle = BorderStyle.None;
        url.BackColor = page.BackColor;
        _status = Row(L.T("Status"), 28);
        _size = Row(L.T("File size"), 46);
        _done = Row(L.T("Downloaded"), 64);
        _rate = Row(L.T("Transfer rate"), 82);
        _left = Row(L.T("Time left"), 100);
        _resume = Row(L.T("Resume capability"), 118);

        var limitPage = tabs.AddPage(L.T("Speed Limiter"));
        _limit = AddCheck(L.T("Use Speed Limiter for this download"), false, 14, 14, 300, limitPage);
        AddLabel(L.T("Maximum download speed"), 32, 42, 145, limitPage);
        _limitValue = AddNumber(app.Settings.SpeedLimitKBps, 1, 10_000_000, 180, 41, 80, limitPage);
        AddLabel(L.T("KBytes/sec"), 266, 42, 100, limitPage);
        _limitValue.Enabled = false;
        _limit.CheckedChanged += (_, _) => { _limitValue.Enabled = _limit.Checked; ApplyLimit(); };
        _limitValue.ValueChanged += (_, _) => ApplyLimit();

        var donePage = tabs.AddPage(L.T("Options on completion"));
        var showDone = AddCheck(L.T("Show download complete dialog"), app.Settings.ShowCompleteDialog, 14, 14, 350, donePage);
        showDone.CheckedChanged += (_, _) => { app.Settings.ShowCompleteDialog = showDone.Checked; app.Settings.Save(); };
        var exit = AddCheck(L.T("Exit Pirate Download Manager when done"), false, 14, 38, 350, donePage);
        exit.CheckedChanged += (_, _) => app.SetExitWhenDone(item, exit.Checked);

        _bar = Place(new ProgressStrip(), 8, 178, 464, 18);
        _details = AddButton(L.T("<< Hide details"), 8, 207, 110, ToggleDetails);
        _pause = AddButton(L.T("Pause"), 272, 207, 95, TogglePause);
        CancelButton = AddButton(L.T("Cancel"), 377, 207, 95, () => { _app.Manager.Stop(_item); Close(); });
        AddLabel(L.T("Start positions and download progress by connections"), 8, 241, 464, null, ContentAlignment.MiddleCenter);
        _strip = Place(new SegmentStrip(), 8, 261, 464, 14);
        _connections = Place(new GridList { HeaderStyle = ColumnHeaderStyle.Nonclickable }, 8, 281, 464, 109);
        _connections.Columns.Add("N.", LogicalToDeviceUnits(34));
        _connections.Columns.Add(L.T("Downloaded"), LogicalToDeviceUnits(110));
        _connections.Columns.Add(L.T("Info"), LogicalToDeviceUnits(296));
        AlsoFits(_details, L.T("Show details >>"));
        AlsoFits(_pause, L.T("Start"));
        Done();
        _timer.Tick += (_, _) => UpdateInfo();
        _timer.Start();
        UpdateInfo();
        ActiveControl = _pause;

        Label Row(string name, int y)
        {
            AddLabel(name, 9, y, 110, page);
            return AddLabel("", 125, y, 325, page);
        }
    }

    private DownloadSession? Session => _app.Manager.SessionOf(_item);

    private void ApplyLimit()
    {
        if (Session is { } s) s.Limiter.BytesPerSecond = _limit.Checked ? (long)_limitValue.Value * 1024 : 0;
    }

    private void ToggleDetails()
    {
        _showDetails = !_showDetails;
        _details.Text = _showDetails ? L.T("<< Hide details") : L.T("Show details >>");
        ClientSize = new Size(ClientSize.Width, LogicalToDeviceUnits(_showDetails ? FullHeight : ShortHeight));
    }

    private void TogglePause()
    {
        if (Session is not null)
        {
            if (_item.Resumable == false && Ui.Message(this,
                    L.T("This server can't resume. If you pause, the download starts from the beginning next time.\n\nPause anyway?"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _app.Manager.Stop(_item);
        }
        else
        {
            _app.Manager.Start(_item);
            ApplyLimit();
        }
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        var s = Session;
        var title = _item.TotalSize is > 0 ? $"{_item.Percent:0}% {_item.FileName}" : _item.FileName;
        if (Text != title) Text = title;
        Set(_status, s?.Phase ?? _item.Status switch { DownloadStatus.Error => _item.Error ?? L.T("Error"), DownloadStatus.Complete => L.T("Complete"), _ => L.T("Paused") });
        _status.ForeColor = _item.Status != DownloadStatus.Error ? Theme.Accent : Theme.Dark ? Color.FromArgb(0xFF, 0x9A, 0x8A) : Color.Firebrick;
        Set(_size, _item.TotalSize is null ? L.T("Unknown") : Format.Size(_item.TotalSize));
        Set(_done, Format.Size(_item.Downloaded) + (_item.TotalSize is > 0 ? $"  ({_item.Percent:0.00} %)" : ""));
        Set(_rate, s is null ? "" : Format.Speed(s.Speed));
        Set(_left, s?.Speed > 0 && _item.TotalSize is { } t ? Format.TimeLeft((t - _item.Downloaded) / s.Speed) : "");
        Set(_resume, _item.Resumable switch { true => L.T("Yes"), false => L.T("No"), _ => "" });
        _bar.Percent = _item.Percent;
        Set(_pause, s is null ? L.T("Start") : L.T("Pause"));
        _pause.Enabled = s?.StopRequested != true;
        if (s is null) foreach (ListViewItem row in _connections.Items) GridList.SetText(row, 2, "");
        if (!_showDetails || s is null) return;

        _strip.SetSegments(s.SnapshotSegments(), _item.TotalSize ?? 0);
        while (_connections.Items.Count < s.Connections.Length)
        {
            var row = _connections.Items.Add((_connections.Items.Count + 1).ToString());
            row.SubItems.Add("");
            row.SubItems.Add("");
        }
        while (_connections.Items.Count > s.Connections.Length) _connections.Items.RemoveAt(_connections.Items.Count - 1);
        for (var i = 0; i < s.Connections.Length; i++)
        {
            var c = s.Connections[i];
            GridList.SetText(_connections.Items[i], 1, c.Downloaded > 0 ? Format.Size(c.Downloaded) : "");
            GridList.SetText(_connections.Items[i], 2, c.Info);
        }
    }

    private static void Set(Control c, string text) { if (c.Text != text) c.Text = text; }

    protected override void OnFormClosed(FormClosedEventArgs e) { _timer.Dispose(); base.OnFormClosed(e); }
}

internal sealed class CompleteForm : DialogBase
{
    public CompleteForm(AppController app, DownloadItem item) : base(L.T("Download complete"), 470, 200)
    {
        Place(new PictureBox { Image = Icons.ForFile(item.FileName, true), SizeMode = PictureBoxSizeMode.CenterImage }, 10, 10, 40, 40);
        AddLabel(L.T("Download complete"), 60, 10, 390).Font = Theme.Bold;
        AddLabel(L.F("Downloaded {0} ({1} Bytes)", Format.Size(item.TotalSize), $"{item.TotalSize:N0}"), 60, 30, 390);
        AddLabel(L.T("Address"), 10, 56, 300);
        AddInput(item.Url, 10, 74, 450).ReadOnly = true;
        AddLabel(L.T("The file saved as"), 10, 99, 300);
        AddInput(item.FullPath, 10, 117, 450).ReadOnly = true;
        var open = AddButton(L.T("Open"), 10, 146, 100, () => { Close(); Program.ShellOpen(item.FullPath); });
        AddButton(L.T("Open with..."), 118, 146, 100, () => { Close(); Program.OpenWith(item.FullPath); });
        AddButton(L.T("Open folder"), 226, 146, 100, () => { Close(); Program.ShowInFolder(item.FullPath); });
        CancelButton = AddButton(L.T("Close"), 360, 146, 100, Close);
        var hide = AddCheck(L.T("Don't show this dialog again"), false, 10, 175, 300);
        hide.CheckedChanged += (_, _) => { app.Settings.ShowCompleteDialog = !hide.Checked; app.Settings.Save(); };
        Done();
        ActiveControl = open;
    }
}
