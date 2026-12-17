using PDM.Core;

namespace PDM.App;

/// <summary>Makes a host file by watching the user get to a download once.</summary>
internal sealed class HostWizard : DialogBase
{
    private readonly Settings _settings;
    private readonly TextBox _address, _referrer, _clicks, _name, _site;
    private readonly Button _open, _save;
    private bool _caught;
    private string _foundSite = "";

    public HostWizard(Settings settings) : base(L.T("New host file...").TrimEnd('.', ' '), 560, 384)
    {
        _settings = settings;
        AddLabel(L.T("Paste a link to any file on the site:"), 14, 12, 532);
        _address = AddInput("", 14, 32, 410);
        _open = AddButton(L.T("Open page..."), 434, 31, 112, () => _ = RecordAsync());
        AddLabel(L.T("Referrer (optional): the page the link is on, if the link doesn't open properly without it"), 14, 60, 532);
        _referrer = AddInput("", 14, 80, 532);
        AddLabel(L.T("Click through to the download as you usually would. Your clicks are recorded, and nothing is downloaded."), 14, 108, 532, align: ContentAlignment.TopLeft, h: 32);
        AddLabel(L.T("What to click, one per line. Remove anything that isn't needed, and shorten texts that contain the file's name or size."), 14, 146, 532, align: ContentAlignment.TopLeft, h: 32);
        _clicks = AddInput("", 14, 180, 532, h: 100);
        _clicks.AcceptsReturn = true;
        AddLabel(L.T("Name"), 14, 290, 80);
        _name = AddInput("", 100, 289, 446);
        AddLabel(L.T("Site"), 14, 317, 80);
        _site = AddInput("", 100, 316, 446);
        AddButton(L.T("Write by hand..."), 14, 350, 130, () =>
        {
            Program.ShellOpen("notepad.exe", $"\"{Hosts.CreateTemplate()}\"");
            DialogResult = DialogResult.OK;
        });
        _save = AddButton(L.T("Test and save"), 304, 350, 130, () => _ = SaveAsync());
        CancelButton = AddButton(L.T("Cancel"), 444, 350, 102, () => DialogResult = DialogResult.Cancel);
        Done();
        _address.TextChanged += (_, _) => { if (_site.Text == _foundSite) _site.Text = _foundSite = ""; }; // it belonged to the other link
        try { if (Parse(Clipboard.GetText()) is { } copied) _address.Text = copied.AbsoluteUri; }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private static Uri? Parse(string text) => Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : null;

    private Uri? Address()
    {
        if (Parse(_address.Text) is { } uri) return uri;
        Warn(L.T("Enter an address that starts with http:// or https://."));
        return null;
    }

    /// <summary>The referrer as typed, or null. Gives false after telling the user that it can't be one.</summary>
    private bool Referrer(out string? referrer)
    {
        referrer = Parse(_referrer.Text)?.AbsoluteUri;
        if (referrer is not null || _referrer.Text.Trim().Length == 0) return true;
        Warn(L.T("Enter an address that starts with http:// or https://."));
        _referrer.Focus();
        return false;
    }

    /// <summary>
    /// Fills in the site the host file is for. A link that came with a referrer, or is on a DDL site, only leads to the file host, so
    /// the host is where it ended. Otherwise the link itself is the host's, which may use more than one name.
    /// </summary>
    private void FillSite(Uri link, Uri landed, string? referrer)
    {
        if (_site.Text.Trim().Length > 0) return;
        var (from, to) = (Hosts.SiteOf(link.AbsoluteUri), Hosts.SiteOf(landed.AbsoluteUri));
        _site.Text = _foundSite = Ddl.Covers(from, to) ? from : referrer is not null || Ddl.Find(link.AbsoluteUri, _settings) is not null ? to : $"{from} {to}";
        if (_name.Text.Trim().Length == 0) _name.Text = _foundSite.Split(' ')[0];
    }

    private void Busy(bool on)
    {
        _open.Enabled = _save.Enabled = !on;
        UseWaitCursor = on;
    }

    /// <summary>The host file that was written, or null.</summary>
    public string? SavedId { get; private set; }

    private async Task RecordAsync()
    {
        if (Address() is not { } uri || !Referrer(out var referrer)) return;
        Busy(true);
        var (link, clicks, landed, problem) = await HostBrowser.RecordAsync(_settings, uri.AbsoluteUri, referrer, this);
        if (IsDisposed) return;
        Busy(false);
        if (problem is not null) { Warn(problem); return; }
        _caught = link is not null;
        _clicks.Lines = [.. clicks];
        if (landed is not null) FillSite(uri, landed, referrer);
    }

    private async Task SaveAsync()
    {
        if (Address() is not { } uri || !Referrer(out var referrer)) return;
        var clicks = _clicks.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        if (clicks.Length == 0 && !_caught)
        {
            Warn(L.T("Nothing was recorded yet. Open the page and click through to the download first."));
            return;
        }
        var agent = _settings.UserAgent;
        if (_site.Text.Trim().Length == 0)
        {
            Busy(true);
            var landed = await Task.Run(() => Ddl.FollowAsync(uri, referrer, agent, CancellationToken.None));
            if (IsDisposed) return;
            Busy(false);
            FillSite(uri, landed, referrer);
        }
        var sites = _site.Text.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(Hosts.SiteOf).Where(s => s.Length > 0).Distinct().ToArray();
        if (sites.Length == 0) return;
        var site = string.Join(' ', sites);
        var path = Hosts.PathFor(sites[0]);
        if (File.Exists(path) && Ui.Message(this, L.F("There is already a host file for {0}. Replace it?", site), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        // Without the browser is quicker and needs nobody, so that is used wherever it works.
        Busy(true);
        var script = new HostScript { Site = site, Steps = [.. clicks.Select(c => new HostStep { Click = c })] };
        bool browser;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await Task.Run(() => Hosts.ResolveAsync(script, new DownloadRequest { Url = uri.AbsoluteUri, Referrer = referrer }, agent, timeout.Token));
            browser = false;
        }
        catch (Exception e) when (e is HostException or HttpRequestException or OperationCanceledException or IOException) { browser = true; }
        if (IsDisposed) return;
        Busy(false);

        try { Hosts.Save(path, _name.Text.Trim() is { Length: > 0 } n ? n : sites[0], site, clicks, browser, referrer); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Warn(e.Message); return; }
        SavedId = Path.GetFileName(path);
        if (_settings.DisabledHosts.RemoveAll(id => id.Equals(SavedId, StringComparison.OrdinalIgnoreCase)) > 0) _settings.Save(); // made anew, so it is wanted
        Ui.Message(this, browser
            ? L.F("Saved. Links to {0} open in a browser window, where you solve the CAPTCHA if there is one.", site)
            : L.F("Saved. Files on {0} are found without opening the site.", site), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        DialogResult = DialogResult.OK;
    }
}
