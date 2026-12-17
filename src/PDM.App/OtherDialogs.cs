using System.Diagnostics;
using Microsoft.Win32;
using PDM.Core;

namespace PDM.App;

internal sealed class DeleteForm : DialogBase
{
    private readonly CheckBox _files;
    public bool DeleteFiles => _files.Checked;

    public DeleteForm(DownloadItem[] items) : base(L.T("Confirm deletion"), 420, 112)
    {
        AddData(items.Length == 1 ? L.F("Remove \"{0}\" from the list?", items[0].FileName) : L.F("Remove {0} downloads from the list?", items.Length), 14, 10, 392, 32);
        _files = AddCheck(L.T("Also delete the completed files from disk"), false, 14, 44, 392);
        _files.Enabled = items.Any(i => i.Status == DownloadStatus.Complete);
        AcceptButton = AddButton(L.T("Delete"), 216, 78, 92, () => DialogResult = DialogResult.OK);
        CancelButton = AddButton(L.T("Cancel"), 316, 78, 92, () => DialogResult = DialogResult.Cancel);
        Done();
    }
}

internal sealed class FindForm : DialogBase
{
    private readonly TextBox _text;
    public string Query => _text.Text.Trim();

    public FindForm(string last) : base(L.T("Find"), 400, 76)
    {
        AddLabel(L.T("Find what"), 10, 13, 60);
        _text = AddInput(last, 74, 12, 225);
        AcceptButton = AddButton(L.T("Find"), 310, 11, 80, () => { if (Query.Length > 0) DialogResult = DialogResult.OK; });
        CancelButton = AddButton(L.T("Cancel"), 310, 41, 80, () => DialogResult = DialogResult.Cancel);
        AddLabel(L.T("Looks in file names, addresses and descriptions."), 10, 42, 290).ForeColor = Theme.Dim;
        Done();
    }
}

internal sealed class PropertiesForm : DialogBase
{
    public PropertiesForm(DownloadItem item) : base(L.T("File Properties"), 500, 296)
    {
        var y = 14;
        Place(new PictureBox { Image = Icons.ForFile(item.FileName, true), SizeMode = PictureBoxSizeMode.CenterImage }, 14, 8, 40, 40);
        AddData(item.FileName, 100, y, 385).Font = Theme.Bold;
        y += 36;
        Row(L.T("Status"), item.Status switch
        {
            DownloadStatus.Error => item.Error ?? L.T("Error"),
            DownloadStatus.Complete => L.T("Complete"),
            _ => $"{(item.Status switch { DownloadStatus.Downloading => L.T("Downloading"), DownloadStatus.Queued => L.T("Queued"), _ => L.T("Paused") })} ({item.Percent:0.00}%)",
        });
        Row(L.T("Size"), item.TotalSize is null ? L.T("Unknown") : L.F("{0} ({1} Bytes)", Format.Size(item.TotalSize), $"{item.TotalSize:N0}"));
        Row(L.T("Save to"), item.FullPath);
        Row(L.T("Last try date"), item.LastTry.ToString("f"));
        Row(L.T("Resume"), item.Resumable switch { true => L.T("Yes"), false => L.T("No"), _ => L.T("Not known yet") });
        var locked = item.Status is DownloadStatus.Complete or DownloadStatus.Downloading;
        var url = Edit(L.T("Address"), item.Url, locked);
        var referrer = Edit(L.T("Web page"), item.Referrer ?? "", locked);
        var description = Edit(L.T("Description"), item.Description, false);
        if (!locked) AddLabel(L.T("If the link expired, paste a fresh address above and resume."), 100, y - 3, 385).ForeColor = Theme.Dim;

        AddButton(L.T("Open folder"), 14, 262, 95, () => Program.ShowInFolder(item.FullPath)).Enabled = item.Status == DownloadStatus.Complete;
        AcceptButton = AddButton(L.T("OK"), 296, 262, 90, () =>
        {
            if (!locked)
            {
                if (!Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    Warn(L.T("Enter an address that starts with http:// or https://."));
                    return;
                }
                item.Url = uri.AbsoluteUri;
                item.Referrer = referrer.Text.Trim();
            }
            item.Description = description.Text.Trim();
            DialogResult = DialogResult.OK;
        });
        CancelButton = AddButton(L.T("Cancel"), 395, 262, 90, () => DialogResult = DialogResult.Cancel);
        Done();

        void Row(string name, string value)
        {
            AddLabel(name, 14, y, 80);
            AddData(value, 100, y, 385);
            y += 21;
        }

        TextBox Edit(string name, string value, bool readOnly)
        {
            AddLabel(name, 14, y + 2, 80);
            var t = AddInput(value, 100, y, 385);
            t.ReadOnly = readOnly;
            y += 26;
            return t;
        }
    }
}

internal sealed class OptionsForm : DialogBase
{
    public const int ConnectionTab = 4, ProxyTab = 5, HostsTab = 6, DdlTab = 7;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "PirateDownloadManager";

    public OptionsForm(AppController app, int tab) : base(L.F("{0} Configuration", AppPaths.AppName), 430, 450)
    {
        var s = app.Settings;
        var tabs = Place(new TabPanel(), 8, 8, 414, 400);

        var general = Page(L.T("General"), L.T("Browser/System Integration"));
        var startup = AddCheck(L.T("Launch Pirate Download Manager on startup"), StartupEnabled(), 14, 48, 380, general);
        var capture = AddCheck(L.T("Capture downloads from the browser extension"), s.CaptureBrowserDownloads, 14, 72, 380, general);
        AddLabel(L.T("Downloads started in Chrome are caught by the Pirate Download Manager extension."), 14, 108, 380, general, h: 32);
        AddButton(L.T("Set up browser extension..."), 14, 144, 180, app.ShowBrowserIntegration, general);

        AddLabel(L.T("Language"), 14, 192, 110, general);
        // Automatic first, then every language under its own name.
        (string Code, string Name)[] languages = [("", L.T("Automatic (same as Windows)")), .. L.Languages()];
        var language = AddCombo(languages.Select(l => l.Name), "", 130, 190, 220, general);
        language.SelectedIndex = Math.Max(0, Array.FindIndex(languages, l => l.Code == s.Language));

        var types = Page(L.T("File types"), L.T("Downloaded file types"));
        AddLabel(L.T("Automatically start downloading the following file types:"), 14, 42, 380, types);
        var fileTypes = AddInput(s.FileTypes, 14, 62, 382, types, 90);
        AddButton(L.T("Default"), 316, 156, 80, () => fileTypes.Text = Settings.DefaultFileTypes, types);
        AddLabel(L.T("Don't start downloading automatically from the following sites:"), 14, 188, 380, types);
        var sites = AddInput(s.ExcludedSites, 14, 208, 382, types, 70);
        AddLabel(L.T("(separate names by spaces)"), 14, 284, 200, types);
        AddButton(L.T("Default"), 316, 282, 80, () => sites.Text = Settings.DefaultExcludedSites, types);

        var save = Page(L.T("Save to"), L.T("Categories, file types, folders"));
        var folders = CategoryNames.ToDictionary(c => c, s.FolderFor);
        var shown = Categories.General;
        AddLabel(L.T("Category"), 14, 42, 200, save);
        var category = AddCombo(CategoryNames, shown, 14, 61, 180, save);
        AddLabel(L.T("File types in this category"), 14, 92, 380, save);
        var extensions = AddInput("", 14, 111, 382, save, 42);
        extensions.ReadOnly = true;
        AddLabel(L.T("Default download directory for this category"), 14, 164, 380, save);
        var folder = AddInput("", 14, 183, 300, save);
        AddButton(L.T("Browse"), 320, 181, 76, () => Pick(folder), save);
        AddLabel(L.T("Temporary directory"), 14, 222, 380, save);
        var temp = AddInput(s.TempDir, 14, 241, 300, save);
        AddButton(L.T("Browse"), 320, 239, 76, () => Pick(temp), save);
        AddLabel(L.T("Unfinished downloads are kept here. When a file goes to another drive, they are kept in the destination folder instead, so finishing is instant."),
            14, 268, 382, save, ContentAlignment.TopLeft, 46);
        ShowCategory();
        category.SelectedIndexChanged += (_, _) =>
        {
            folders[shown] = folder.Text.Trim();
            shown = (string)category.SelectedItem!;
            ShowCategory();
        };

        var downloads = Page(L.T("Downloads"), L.T("Default download settings"));
        var showStart = AddCheck(L.T("Show start download dialog"), s.ShowStartDialog, 14, 46, 380, downloads);
        var immediate = AddCheck(L.T("Start downloading while displaying \"Download File Info\" dialog"), s.StartWhileDialogOpen, 14, 70, 390, downloads);
        var showDone = AddCheck(L.T("Show download complete dialog"), s.ShowCompleteDialog, 14, 94, 380, downloads);
        AddLabel(L.T("User-Agent for manually added downloads:"), 14, 130, 380, downloads);
        var agent = AddInput(s.UserAgent, 14, 149, 382, downloads);

        var connection = Page(L.T("Connection"), L.T("Connections and Limits"));
        AddLabel(L.T("Default max. connections number per file"), 14, 50, 236, connection);
        var max = AddCombo(["1", "2", "4", "8", "16", "24", "32", "48", "64"], s.MaxConnections.ToString(), 256, 48, 80, connection);
        if (max.SelectedIndex < 0) max.SelectedItem = "8";
        AddLabel(L.T("Files downloaded at the same time in queue"), 14, 80, 236, connection);
        var parallel = AddNumber(s.QueueParallel, 1, 20, 256, 79, 80, connection);
        var limit = AddCheck(L.T("Use Speed Limiter for all downloads"), s.SpeedLimitEnabled, 14, 122, 300, connection);
        AddLabel(L.T("Maximum download speed"), 32, 148, 200, connection);
        var speed = AddNumber(s.SpeedLimitKBps, 1, 10_000_000, 256, 147, 80, connection);
        AddLabel(L.T("KBytes/sec"), 340, 148, 66, connection);
        speed.Enabled = limit.Checked;
        limit.CheckedChanged += (_, _) => speed.Enabled = limit.Checked;

        var proxy = Page(L.T("Proxy"), L.T("Proxy server"));
        var mode = AddCombo([L.T("Use the Windows proxy settings"), L.T("No proxy"), L.T("Use this proxy:")], "", 14, 44, 250, proxy);
        AddLabel(L.T("Type"), 14, 80, 110, proxy);
        var kind = AddCombo(["HTTP", "HTTPS", "SOCKS4", "SOCKS4a", "SOCKS5"], "", 130, 78, 90, proxy);
        AddLabel(L.T("Address"), 14, 108, 110, proxy);
        var host = AddInput(s.ProxyHost, 130, 107, 140, proxy);
        AddLabel(L.T("Port"), 274, 108, 66, proxy, ContentAlignment.MiddleRight);
        var port = AddNumber(s.ProxyPort, 1, 65535, 342, 107, 54, proxy);
        var saved = RequestSecrets.Unprotect(s.ProtectedProxyLogin);
        var needsLogin = AddCheck(L.T("The proxy needs a login"), !string.IsNullOrEmpty(saved.Login), 14, 138, 380, proxy);
        AddLabel(L.T("Login"), 32, 164, 92, proxy);
        var login = AddInput(saved.Login ?? "", 130, 163, 170, proxy);
        AddLabel(L.T("Password"), 32, 190, 92, proxy);
        var password = AddInput(saved.Password ?? "", 130, 189, 170, proxy);
        password.UseSystemPasswordChar = true;
        AddLabel(L.T("Don't use the proxy for these sites:"), 14, 222, 380, proxy);
        var bypass = AddInput(s.ProxyBypass, 14, 242, 382, proxy, 60);
        AddLabel(L.T("(separate names by spaces)"), 14, 306, 380, proxy);
        AddLabel(L.T("A change applies to new connections. SOCKS4 proxies ignore the password."), 14, 328, 382, proxy, ContentAlignment.TopLeft, 34);
        mode.SelectedIndex = (int)s.ProxyMode;
        kind.SelectedIndex = (int)s.ProxyType;
        mode.SelectedIndexChanged += (_, _) => EnableProxy();
        needsLogin.CheckedChanged += (_, _) => EnableProxy();
        EnableProxy();

        var hostsPage = Page(L.T("File hosts"), L.T("Links to file hosts"));
        var hostLinks = AddCheck(L.T("Find the file behind links to these sites"), s.HostLinksEnabled, 14, 44, 380, hostsPage);
        AddLabel(L.T("Each host file in this folder says how to find the download on one site. Untick a host to switch it off."), 14, 68, 382, hostsPage, ContentAlignment.TopLeft, 32);
        var folderBox = AddInput(Hosts.Folder, 14, 102, 382, hostsPage);
        folderBox.ReadOnly = true;
        var hostList = Place(new CheckedListBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, CheckOnClick = true, IntegralHeight = false },
            14, 130, 382, 196, hostsPage);
        var disabled = new HashSet<string>(s.DisabledHosts, StringComparer.OrdinalIgnoreCase);
        HostFile[] hostFiles = [];
        var besideBox = false; // only the box itself switches a host; a click on its name just selects it
        hostList.MouseDown += (_, e) => besideBox = (hostList.RightToLeft == RightToLeft.Yes ? hostList.ClientSize.Width - e.X : e.X) > LogicalToDeviceUnits(18);
        hostList.MouseUp += (_, _) => besideBox = false;
        hostList.ItemCheck += (_, e) =>
        {
            if (hostFiles[e.Index].Problem is not null) e.NewValue = CheckState.Unchecked;
            else if (besideBox) e.NewValue = e.CurrentValue;
        };
        AddButton(L.T("Open folder"), 14, 334, 92, () => { Directory.CreateDirectory(Hosts.Folder); Program.ShellOpen(Hosts.Folder); }, hostsPage);
        AddButton(L.T("New host file..."), 112, 334, 110, () => { using var w = new HostWizard(app.Settings); w.ShowDialog(this); ShowHosts(w.SavedId); }, hostsPage);
        AddButton(L.T("Test..."), 228, 334, 80, () => { using var t = new HostTestForm(app.Settings); t.ShowDialog(this); }, hostsPage);
        AddButton(L.T("Reload"), 314, 334, 82, () => ShowHosts(), hostsPage);
        ShowHosts();

        var ddlPage = Page(L.T("DDL sites"), L.T("Links to file hosts"));
        AddLabel(L.T("When you add a link to a page on one of these sites, the app finds the links to known file hosts on it and lets you choose a host. Untick a site to switch it off."),
            14, 40, 382, ddlPage, ContentAlignment.TopLeft, 48);
        var newSite = AddInput("", 14, 94, 290, ddlPage);
        var siteList = Place(new CheckedListBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false },
            14, 122, 382, 180, ddlPage);
        var ddlSites = s.DdlSites.Select(d => new DdlSite { Site = d.Site, Enabled = d.Enabled, SendReferrer = d.SendReferrer }).ToList();
        foreach (var d in ddlSites) siteList.Items.Add(d.Site, d.Enabled);
        siteList.ItemCheck += (_, e) => ddlSites[e.Index].Enabled = e.NewValue == CheckState.Checked;
        var sendReferrer = AddCheck(L.T("Send the page as the referrer when opening its links"), false, 14, 308, 382, ddlPage);
        sendReferrer.CheckedChanged += (_, _) => { if (siteList.SelectedIndex is >= 0 and var i) ddlSites[i].SendReferrer = sendReferrer.Checked; };
        Button? removeSite = null;
        removeSite = AddButton(L.T("Remove"), 310, 334, 86, () =>
        {
            if (siteList.SelectedIndex is not (>= 0 and var i)) return;
            ddlSites.RemoveAt(i);
            siteList.Items.RemoveAt(i);
            siteList.SelectedIndex = Math.Min(i, ddlSites.Count - 1);
            ShowSite();
        }, ddlPage);
        AddButton(L.T("Add"), 310, 92, 86, () => AddSite(), ddlPage).TabIndex = newSite.TabIndex;
        siteList.SelectedIndexChanged += (_, _) => ShowSite();
        if (ddlSites.Count > 0) siteList.SelectedIndex = 0;
        ShowSite();

        AcceptButton = AddButton(L.T("OK"), 246, 416, 84, () =>
        {
            // Enter after typing a site adds it, and a forgotten one is not lost.
            if (newSite.Text.Trim().Length > 0)
            {
                var typing = newSite.Focused;
                if (!AddSite() || typing) return;
            }
            folders[shown] = folder.Text.Trim();
            if (folders.Values.Append(temp.Text.Trim()).FirstOrDefault(d => !Path.IsPathFullyQualified(d)) is { } bad)
            {
                Warn(L.F("\"{0}\" is not a full folder path.", bad));
                return;
            }
            var address = host.Text.Trim();
            if (mode.SelectedIndex == (int)ProxyMode.Manual && Uri.CheckHostName(address) == UriHostNameType.Unknown)
            {
                Warn(L.T("Enter the proxy address without http:// and without the port, for example proxy.example.com or 10.0.0.1."));
                tabs.SelectPage(ProxyTab);
                host.Focus();
                return;
            }
            s.Language = languages[language.SelectedIndex].Code;
            s.ProxyMode = (ProxyMode)mode.SelectedIndex;
            s.ProxyType = (ProxyType)kind.SelectedIndex;
            s.ProxyHost = address;
            s.ProxyPort = (int)port.Value;
            s.ProtectedProxyLogin = needsLogin.Checked ? new RequestSecrets(null, login.Text.Trim(), password.Text).Protect() : null;
            s.ProxyBypass = bypass.Text.Trim();
            s.CaptureBrowserDownloads = capture.Checked;
            s.FileTypes = fileTypes.Text.Trim();
            s.ExcludedSites = sites.Text.Trim();
            foreach (var (name, dir) in folders)
                if (dir != s.FolderFor(name)) s.CategoryFolders[name] = dir;
            s.TempDir = temp.Text.Trim();
            s.ShowStartDialog = showStart.Checked;
            s.StartWhileDialogOpen = immediate.Checked;
            s.ShowCompleteDialog = showDone.Checked;
            s.UserAgent = agent.Text.Trim();
            s.MaxConnections = int.Parse((string)max.SelectedItem!);
            s.QueueParallel = (int)parallel.Value;
            s.SpeedLimitEnabled = limit.Checked;
            s.SpeedLimitKBps = (int)speed.Value;
            KeepHostChoices();
            s.HostLinksEnabled = hostLinks.Checked;
            s.DisabledHosts = [.. disabled.Order(StringComparer.OrdinalIgnoreCase)];
            s.DdlSites = ddlSites;
            if (startup.Checked != StartupEnabled()) SetStartup(startup.Checked);
            DialogResult = DialogResult.OK;
        });
        CancelButton = AddButton(L.T("Cancel"), 338, 416, 84, () => DialogResult = DialogResult.Cancel);
        Done();
        tabs.SelectPage(tab);

        bool AddSite()
        {
            if (Ddl.SiteFrom(newSite.Text) is not { } site)
            {
                tabs.SelectPage(DdlTab);
                Warn(L.T("Enter a site, for example example.com."));
                newSite.Focus();
                return false;
            }
            var at = ddlSites.FindIndex(d => d.Site == site);
            if (at < 0)
            {
                at = ddlSites.Count;
                ddlSites.Add(new DdlSite { Site = site });
                siteList.Items.Add(site, true);
            }
            siteList.SelectedIndex = at;
            newSite.Clear();
            return true;
        }

        void ShowSite()
        {
            var i = siteList.SelectedIndex;
            sendReferrer.Enabled = removeSite!.Enabled = i >= 0;
            sendReferrer.Checked = i >= 0 && ddlSites[i].SendReferrer;
        }

        // Remembers what was ticked, so reloading the list keeps it.
        void KeepHostChoices()
        {
            for (var i = 0; i < hostFiles.Length; i++)
            {
                if (hostFiles[i].Problem is not null) continue;
                if (hostList.GetItemChecked(i)) disabled.Remove(hostFiles[i].Id);
                else disabled.Add(hostFiles[i].Id);
            }
        }

        void ShowHosts(string? switchOn = null)
        {
            KeepHostChoices();
            hostFiles = Hosts.Load();
            if (switchOn is not null) disabled.Remove(switchOn);
            disabled.RemoveWhere(id => !hostFiles.Any(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase))); // a new file of that name starts switched on
            hostList.BeginUpdate();
            hostList.Items.Clear();
            foreach (var f in hostFiles)
            {
                var text = f.Problem is null ? $"{f.Name}  ({string.Join(", ", f.Script!.Sites)})" : $"{f.Id}  -  {f.Problem}";
                hostList.Items.Add(text, f.Problem is null && !disabled.Contains(f.Id));
            }
            hostList.EndUpdate();
        }

        void EnableProxy()
        {
            var on = mode.SelectedIndex == (int)ProxyMode.Manual;
            kind.Enabled = host.Enabled = port.Enabled = needsLogin.Enabled = bypass.Enabled = on;
            login.Enabled = password.Enabled = on && needsLogin.Checked;
        }

        Panel Page(string title, string heading)
        {
            var p = tabs.AddPage(title);
            AddLabel(heading, 14, 12, 382, p, ContentAlignment.MiddleRight).Font = Theme.Bold;
            return p;
        }

        void ShowCategory()
        {
            folder.Text = folders[shown];
            extensions.Text = shown == Categories.General
                ? L.T("The file types that are not listed in any other category")
                : string.Join(' ', Categories.All.First(c => c.Name == shown).Extensions);
        }
    }

    private void Pick(TextBox box)
    {
        using var d = new FolderBrowserDialog { InitialDirectory = box.Text };
        if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.SelectedPath;
    }

    private static bool StartupEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunName) is string;
    }

    private static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --background");
        else k.DeleteValue(RunName, false);
    }
}

/// <summary>Chrome only installs extensions silently from its own store, so this walks through loading the bundled one.</summary>
internal sealed class IntegrationForm : DialogBase
{
    private static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "extension");

    public IntegrationForm() : base(L.T("Browser integration"), 500, 266)
    {
        AddLabel(L.T("Add the extension to Chrome"), 14, 10, 470).Font = Theme.Bold;
        AddLabel(L.T("Chrome does not let programs add extensions by themselves, so this is done once by hand:"), 14, 30, 470);
        Step(1, L.T("Open Chrome and go to chrome://extensions"), 58);
        AddButton(L.T("Copy address"), 376, 58, 110, () => Clipboard.SetText("chrome://extensions"));
        Step(2, L.T("Turn on \"Developer mode\" in the top right corner"), 90);
        Step(3, L.T("Click \"Load unpacked\" and choose the extension folder"), 122);
        AddButton(L.T("Copy folder path"), 376, 122, 110, () => Clipboard.SetText(ExtensionFolder));
        AddInput(ExtensionFolder, 34, 152, 452).ReadOnly = true;
        AddLabel(L.T("If another download manager such as IDM captures from Chrome, turn that off in its options. Otherwise it takes the downloads first."), 14, 182, 470, h: 34);
        AddButton(L.T("Open Chrome"), 14, 230, 110, OpenChrome);
        AddButton(L.T("Open folder"), 132, 230, 110, () => Program.ShellOpen(ExtensionFolder));
        var close = AddButton(L.T("Close"), 396, 230, 90, Close);
        AcceptButton = CancelButton = close;
        Done();
        ActiveControl = close;
    }

    private void Step(int n, string text, int y)
    {
        AddLabel($"{n}.", 14, y + 3, 20);
        AddLabel(text, 34, y + 3, 336);
    }

    private void OpenChrome()
    {
        try { Process.Start(new ProcessStartInfo("chrome.exe") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Warn(L.T("Google Chrome was not found on this computer.")); }
    }
}

/// <summary>Runs the host files against an address and shows what they find, for people writing them.</summary>
internal sealed class HostTestForm : DialogBase
{
    private readonly Settings _settings;
    private readonly TextBox _address, _referrer, _result;
    private readonly Button _run;

    public HostTestForm(Settings settings) : base(L.T("Test host files"), 560, 304)
    {
        _settings = settings;
        AddLabel(L.T("Address:"), 10, 13, 60);
        _address = AddInput("", 72, 12, 380);
        _run = AddButton(L.T("Find link"), 462, 11, 88, () => _ = RunAsync());
        AddLabel(L.T("Referrer (optional): the page the link is on, if the link doesn't open properly without it"), 10, 38, 540);
        _referrer = AddInput("", 10, 58, 540);
        _result = AddInput("", 10, 88, 540, h: 172);
        _result.ReadOnly = true;
        _result.WordWrap = true;
        AcceptButton = _run;
        CancelButton = AddButton(L.T("Close"), 462, 270, 88, Close);
        Done();
        try { if (Clipboard.GetText().Trim() is { } c && Uri.TryCreate(c, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") _address.Text = u.AbsoluteUri; }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private async Task RunAsync()
    {
        if (!Uri.TryCreate(_address.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Warn(L.T("Enter an address that starts with http:// or https://."));
            return;
        }
        var typed = _referrer.Text.Trim();
        var from = Hosts.WebAddress(typed)?.AbsoluteUri;
        if (from is null && typed.Length > 0)
        {
            Warn(L.T("Enter an address that starts with http:// or https://."));
            return;
        }
        var agent = _settings.UserAgent;
        // Every usable file, switched off or not, so a new one can be tried before it is used.
        HostFile? FileFor(Uri u) => Hosts.Load().FirstOrDefault(f => f.Problem is null && Hosts.Matches(f.Script!, u));
        var file = FileFor(uri);
        if (file is null) // it may only lead to a file host
        {
            _run.Enabled = false;
            _result.Text = L.T("Looking for the download link...");
            var link = uri;
            uri = await Task.Run(() => Ddl.FollowAsync(link, from, agent, CancellationToken.None));
            if (IsDisposed) return;
            _run.Enabled = true;
            file = FileFor(uri);
        }
        if (file is null)
        {
            _result.Text = L.T("No host file matches this address.") + "\r\n" + uri.AbsoluteUri;
            return;
        }
        _run.Enabled = false;
        _result.Text = L.F("Host file: {0}", $"{file.Name} ({file.Id})") + "\r\n" + L.T("Looking for the download link...");
        var lines = new List<string> { L.F("Host file: {0}", $"{file.Name} ({file.Id})"), "" };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            ResolvedLink link;
            try { link = await Task.Run(() => Hosts.ResolveAsync(file.Script!, new DownloadRequest { Url = uri.AbsoluteUri, Referrer = from }, agent, timeout.Token)); }
            catch (HostException e) when (e.NeedsBrowser)
            {
                lines.Add(e.Message);
                link = await HostBrowser.FindAsync(_settings, uri.AbsoluteUri, from, file.Script!, this);
            }
            lines.Add($"{L.T("Address")}: {link.Url}");
            if (link.FileName is { } name) lines.Add($"{L.T("File Name")}: {name}");
            if (link.Referrer is { } referrer) lines.Add($"Referer: {referrer}");
            if (link.Cookies is { } cookies) lines.Add($"Cookie: {cookies}");
        }
        catch (OperationCanceledException e) when (e is not TaskCanceledException) { } // the browser window was closed
        catch (Exception e) when (e is HostException or HttpRequestException or TaskCanceledException or IOException)
        {
            lines.Add(e is HostException ? e.Message : DownloadSession.Describe(e));
        }
        if (IsDisposed) return;
        _result.Text = string.Join("\r\n", lines);
        _run.Enabled = true;
    }
}
