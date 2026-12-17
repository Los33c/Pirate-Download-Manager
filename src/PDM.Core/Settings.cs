using System.Runtime.InteropServices;
using System.Text.Json;

namespace PDM.Core;

public static class AppPaths
{
    public const string AppName = "Pirate Download Manager";
    /// <summary>PDM_DATA_DIR lets tests run a completely separate instance.</summary>
    public static readonly string? Override = Environment.GetEnvironmentVariable("PDM_DATA_DIR") is { Length: > 0 } d ? Path.GetFullPath(d) : null;
    public static readonly string Data = Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PirateDownloadManager");
    public static readonly string DefaultTemp = Path.Combine(Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PirateDownloadManager"), "Temp");
    public static string SettingsFile => Path.Combine(Data, "settings.json");
    public static string DownloadsFile => Path.Combine(Data, "downloads.json");

    /// <summary>Suffix for the mutex and pipe so separate data folders never talk to each other.</summary>
    public static readonly string InstanceKey = "PirateDownloadManager" +
        (Override is null ? "" : "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Override.ToLowerInvariant())))[..12]);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token);

    public static string Downloads
    {
        get
        {
            if (Override is not null) return Path.Combine(Override, "Downloads");
            try { return SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, 0); }
            catch { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
        }
    }
}

public sealed class Settings
{
    /// <summary>Must cover every type in <see cref="Categories"/>: what is missing here silently stays in the browser.</summary>
    public const string DefaultFileTypes =
        "3GP 7Z AAC ACE AIF APK APPX ARJ ASF AVI BAT BIN BZ2 CAB CSV DEB DMG DOC DOCX EPUB EXE FLAC FLV GZ GZIP IMG ISO JAR LZH " +
        "M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSIX MSIXBUNDLE MSU ODT OGG OGV OPUS PDF PLJ PPS PPT PPTX QT R0* R1* RA RAM RAR " +
        "RM RMVB RPM RTF SEA SIT SITX TAR TBZ2 TGZ TIF TIFF TS TXT TXZ WAV WEBM WMA WMV XLS XLSX XZ Z ZIP ZST";
    /// <summary>The default up to 1.0.2. It is saved in full, so <see cref="Load"/> has to replace it.</summary>
    private const string OldDefaultFileTypes =
        "3GP 7Z AAC ACE AIF APK ARJ ASF AVI BIN BZ2 EXE GZ GZIP IMG ISO LZH M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSU " +
        "OGG OGV PDF PLJ PPS PPT QT R0* R1* RA RAR RM RMVB SEA SIT SITX TAR TIF TIFF WAV WMA WMV Z ZIP";
    public const string DefaultExcludedSites = "*.update.microsoft.com download.windowsupdate.com *.download.windowsupdate.com";
    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";

    // General / capture
    public bool CaptureBrowserDownloads { get; set; } = true;
    public string FileTypes { get; set; } = DefaultFileTypes;
    public string ExcludedSites { get; set; } = DefaultExcludedSites;
    // Save to
    public string TempDir { get; set; } = AppPaths.DefaultTemp;
    public Dictionary<string, string> CategoryFolders { get; set; } = [];
    // Downloads
    /// <summary>Open "Download File Info" and the progress window for new downloads. Otherwise they only show up in the list.</summary>
    public bool ShowStartDialog { get; set; }
    public bool ShowCompleteDialog { get; set; }
    /// <summary>Set once the download windows, on by default up to 1.0.6, were turned off. Turning them on again after that lasts.</summary>
    public bool QuietDownloads { get; set; }
    public bool StartWhileDialogOpen { get; set; } = true;
    public string UserAgent { get; set; } = DefaultUserAgent;
    // Connection
    public int MaxConnections { get; set; } = 8;
    public int QueueParallel { get; set; } = 4;
    public bool SpeedLimitEnabled { get; set; }
    public int SpeedLimitKBps { get; set; } = 1000;
    // Proxy
    public ProxyMode ProxyMode { get; set; }
    public ProxyType ProxyType { get; set; }
    public string ProxyHost { get; set; } = "";
    public int ProxyPort { get; set; } = 8080;
    /// <summary>Login and password, encrypted for the current Windows user.</summary>
    public string? ProtectedProxyLogin { get; set; }
    public string ProxyBypass { get; set; } = "localhost 127.0.0.1";
    // File hosts
    /// <summary>Look for the file behind links to the sites in the host files.</summary>
    public bool HostLinksEnabled { get; set; } = true;
    /// <summary>File names of host files that are switched off.</summary>
    public List<string> DisabledHosts { get; set; } = [];
    /// <summary>File names of the host files that came with the app and were already offered, so a deleted one stays deleted.</summary>
    public List<string> BundledHosts { get; set; } = [];
    // DDL sites
    /// <summary>Sites whose pages are searched for links to file hosts.</summary>
    public List<DdlSite> DdlSites { get; set; } = [];
    // View
    /// <summary>Culture name such as "de", or empty to follow Windows.</summary>
    public string Language { get; set; } = "";
    public bool DarkModeSupport { get; set; } = true;
    public bool ShowCategories { get; set; } = true;
    public bool LargeToolbar { get; set; } = true;
    public bool IntegrationPromptShown { get; set; }
    public int[]? WindowBounds { get; set; }
    public bool Maximized { get; set; }
    public int[]? ColumnWidths { get; set; }
    public int SortColumn { get; set; } = 6;
    public bool SortDescending { get; set; }

    public string FolderFor(string category)
    {
        if (CategoryFolders.TryGetValue(category, out var dir) && !string.IsNullOrWhiteSpace(dir)) return dir;
        return category == Categories.General ? AppPaths.Downloads : Path.Combine(AppPaths.Downloads, category);
    }

    /// <summary>Why a browser download should stay in the browser, or null when it should be captured.</summary>
    public string? RejectReason(DownloadRequest r)
    {
        if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return L.T("unsupported address");
        if (r.Forced) return null;
        if (!CaptureBrowserDownloads) return L.T("capture is turned off");
        if (Split(ExcludedSites).Any(p => Wildcard(p, uri.Host))) return L.T("site is excluded");
        var ext = string.IsNullOrEmpty(r.FileName) ? "" : Path.GetExtension(FileNames.Sanitize(r.FileName)).TrimStart('.');
        if (ext.Length == 0) ext = Path.GetExtension(FileNames.FromUrl(uri)).TrimStart('.'); // servers sometimes send a name without one
        return ext.Length > 0 && Split(FileTypes).Any(p => Wildcard(p, ext)) ? null : L.T("file type is not in the list");
    }

    internal static string[] Split(string s) => s.Split([' ', '\r', '\n', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
    internal static bool Wildcard(string pattern, string value) => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, value);

    public static Settings Load() => (JsonFile.Load(AppPaths.SettingsFile, CoreJson.Default.Settings) ?? new()).Upgrade();

    /// <summary>
    /// Moves an untouched old default list to the current one; a list the user edited is left alone.
    /// Turns the download windows off, once.
    /// </summary>
    public Settings Upgrade()
    {
        if (FileTypes == OldDefaultFileTypes) FileTypes = DefaultFileTypes;
        if (!QuietDownloads) (QuietDownloads, ShowStartDialog, ShowCompleteDialog) = (true, false, false);
        return this;
    }

    public void Save() => JsonFile.Save(AppPaths.SettingsFile, this, CoreJson.Default.Settings);
}

public static class JsonFile
{
    public static T? Load<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (File.Exists(candidate)) return JsonSerializer.Deserialize(File.ReadAllBytes(candidate), type);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>Writes to a side file and swaps it in, so a crash can never leave a half written list.</summary>
    public static void Save<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var f = File.Create(tmp))
        {
            JsonSerializer.Serialize(f, value, type);
            f.Flush(true);
        }
        if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
        else File.Move(tmp, path);
    }
}
