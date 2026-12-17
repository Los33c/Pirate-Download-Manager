using PDM.Core;

namespace PDM.App;

/// <summary>What reading a page of a DDL site gave.</summary>
/// <param name="Referrer">What to open the links with.</param>
/// <param name="IsFile">The address is a file and no page.</param>
/// <param name="Problem">Why the page could not be read.</param>
internal sealed record DdlFound(DdlResult Result, string? Referrer = null, bool IsFile = false, string? Problem = null);

/// <summary>Gets the links to file hosts from a page of a DDL site without showing anything.</summary>
internal static class DdlReader
{
    private static readonly DdlResult Nothing = new([], []);

    /// <summary>
    /// Reads the page directly, and in a browser out of sight when the site only lets those in or the links need JavaScript.
    /// <paramref name="askUser"/> is called when a CAPTCHA needs a person. Null when the user closed that page.
    /// </summary>
    public static async Task<DdlFound?> FindAsync(Settings settings, DownloadRequest r, DdlSite site, Action<HostBrowser> askUser)
    {
        var hosts = Hosts.Active(settings);
        var agent = settings.UserAgent;
        var found = new DdlFound(Nothing);
        var followed = new DdlFollowed();
        try
        {
            var blocked = false;
            try
            {
                var page = await Task.Run(() => Ddl.ReadAsync(r, agent, CancellationToken.None));
                if (page is null) return new(Nothing, IsFile: true);
                found = await ScanAsync(page, site, hosts, followed);
                if (found.Result.Hosts.Length > 0 || hosts.Length == 0 || !HostPage.HasScript(page.Html)) return found;
            }
            catch (HostException e) when (e.NeedsBrowser) { blocked = true; }

            // Links that redirect are enough when nothing was seen yet. Otherwise they were followed already, in vain.
            var (shown, closed) = await HostBrowser.ReadPageInBackgroundAsync(settings, r.Url, r.Referrer, p => Ddl.HasLinks(p, hosts, blocked), blocked, askUser);
            if (shown is not null) return await ScanAsync(shown, site, hosts, followed);
            if (closed) return null;
            return blocked ? found with { Problem = L.T("The server did not answer in time.") } : found;
        }
        catch (Exception e) when (e is HostException or HttpRequestException or OperationCanceledException or IOException)
        {
            return found.Result.OtherSites.Length > 0 ? found : found with { Problem = AppController.Describe(e) };
        }
    }

    /// <summary>The same in a window, for when the user wants to get to the links by hand. Null when the page never loaded.</summary>
    public static async Task<DdlFound?> FindByHandAsync(Settings settings, DownloadRequest r, DdlSite site, IWin32Window owner)
    {
        var hosts = Hosts.Active(settings);
        try
        {
            return HostBrowser.ReadPage(settings, r.Url, r.Referrer, p => Ddl.HasLinks(p, hosts, false), owner) is { } page ? await ScanAsync(page, site, hosts) : null;
        }
        catch (Exception e) when (e is HostException or HttpRequestException or OperationCanceledException or IOException) { return new(Nothing, Problem: AppController.Describe(e)); }
    }

    private static async Task<DdlFound> ScanAsync(DdlPage page, DdlSite site, HostScript[] hosts, DdlFollowed? followed = null)
    {
        var referrer = site.SendReferrer ? page.AsReferrer : null;
        return new(await Task.Run(() => Ddl.ScanAsync(page, hosts, referrer, null, CancellationToken.None, followed)), referrer);
    }
}
