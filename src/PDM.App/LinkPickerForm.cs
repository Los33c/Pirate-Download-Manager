using PDM.Core;

namespace PDM.App;

/// <summary>Shows which file hosts the links on a page of a DDL site go to, once they are found, and lets the user choose.</summary>
internal sealed class LinkPickerForm : DialogBase
{
    private readonly Settings _settings;
    private readonly DownloadRequest _request;
    private readonly DdlSite _site;
    private readonly Label _status;
    private readonly ListBox _hosts;
    private readonly CheckedListBox _links;
    private readonly CheckBox _start;
    private readonly Button _open, _ok;
    private DdlHost[] _found = [];
    private readonly Dictionary<DdlHost, HashSet<string>> _unticked = [];
    private bool _filling;

    /// <summary>The chosen links, or none when the window was closed instead.</summary>
    public string[] Addresses { get; private set; } = [];
    /// <summary>What to open the links with.</summary>
    public string? Referrer { get; private set; }
    public bool StartQueue => _start.Checked;

    public LinkPickerForm(Settings settings, DownloadRequest request, DdlSite site, DdlFound found, bool startQueue) : base(L.T("Choose a file host"), 640, 386)
    {
        (_settings, _request, _site) = (settings, request, site);
        AddInput(request.Url, 14, 12, 612).ReadOnly = true;
        _status = AddLabel("", 14, 38, 612, align: ContentAlignment.MiddleLeft, h: 64);
        _hosts = Place(new ListBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false }, 14, 108, 180, 234);
        _links = Place(new CheckedListBox { BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false,
            CheckOnClick = true, HorizontalScrollbar = true, RightToLeft = RightToLeft.No }, 202, 108, 424, 234);
        _start = AddCheck(L.T("Start queue"), startQueue, 14, 352, 180);
        _open = AddButton(L.T("Open page..."), 290, 352, 130, () => _ = OpenPageAsync());
        _ok = AddButton(L.T("OK"), 430, 352, 94, Accept);
        AcceptButton = _ok;
        CancelButton = AddButton(L.T("Cancel"), 532, 352, 94, Close);
        _hosts.SelectedIndexChanged += (_, _) => ShowLinks();
        _links.ItemCheck += (_, e) =>
        {
            if (_filling || Chosen is not { } host) return;
            if (e.NewValue == CheckState.Checked) _unticked[host].Remove(host.Links[e.Index]);
            else _unticked[host].Add(host.Links[e.Index]);
        };
        Done();
        Fill(found);
    }

    private DdlHost? Chosen => _hosts.SelectedIndex >= 0 ? _found[_hosts.SelectedIndex] : null;

    private void Fill(DdlFound found)
    {
        Referrer = found.Referrer;
        _found = found.Result.Hosts;
        _unticked.Clear();
        _hosts.Items.Clear();
        _links.Items.Clear();
        foreach (var h in _found)
        {
            _unticked[h] = [];
            _hosts.Items.Add($"{h.Name} ({h.Links.Length})");
        }
        var others = found.Result.OtherSites;
        _status.Text = found.Problem ?? (_found.Length > 0
            ? L.T("Choose the file host to download from. Its ticked links are added to the queue.")
            : L.F("No links to known file hosts were found. The page links to: {0}\nAdd a host file in Options > File hosts, or open the page if its links only show in a browser.",
                others.Length == 0 ? "-" : string.Join(", ", others.Take(6)) + (others.Length > 6 ? ", ..." : "")));
        _ok.Enabled = _found.Length > 0;
        if (_found.Length == 0) return;
        _hosts.SelectedIndex = 0;
        ActiveControl = _hosts;
    }

    private async Task OpenPageAsync()
    {
        _open.Enabled = _ok.Enabled = false;
        UseWaitCursor = true;
        var found = await DdlReader.FindByHandAsync(_settings, _request, _site, this);
        if (IsDisposed) return;
        UseWaitCursor = false;
        _open.Enabled = true;
        _ok.Enabled = _found.Length > 0;
        if (found is not null && (found.Result.Hosts.Length > 0 || _found.Length == 0)) Fill(found); // a worse result doesn't replace a better one
    }

    private void ShowLinks()
    {
        _filling = true;
        _links.BeginUpdate();
        _links.Items.Clear();
        if (Chosen is { } host)
            foreach (var link in host.Links) _links.Items.Add(link, !_unticked[host].Contains(link));
        _links.EndUpdate();
        _filling = false;
    }

    private void Accept()
    {
        Addresses = [.. _links.CheckedItems.Cast<string>()];
        if (Addresses.Length > 0) Close();
    }
}
