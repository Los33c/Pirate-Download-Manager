using System.Text.Json.Serialization;

namespace PDM.Core;

public enum DownloadStatus { Paused, Downloading, Queued, Complete, Error }

/// <summary>A contiguous byte range. <see cref="Pos"/> is the next byte to write, <see cref="End"/> is inclusive.</summary>
public sealed class Segment
{
    public long Start { get; set; }
    public long Pos { get; set; }
    public long End { get; set; }

    /// <summary>End (exclusive) of the bytes already claimed by the worker but maybe not on disk yet. Splits never go below it.</summary>
    [JsonIgnore] public long Claimed;
    [JsonIgnore] public int Owner = -1;
    [JsonIgnore] public long OwnedSince, OwnedFrom;
    /// <summary>Last byte the owner's current response will deliver. Less than <see cref="End"/> when the server sends short parts.</summary>
    [JsonIgnore] public long ResponseEnd;

    [JsonIgnore] public long Remaining => End - Pos + 1;
    [JsonIgnore] public bool Done => Pos > End;
}

/// <summary>Everything persisted about one download.</summary>
public sealed class DownloadItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    /// <summary>The page link a host file turned into <see cref="Url"/>, so the link can be found again when it expires.</summary>
    public string? SourceUrl { get; set; }
    /// <summary>The referrer <see cref="SourceUrl"/> has to be opened with, while <see cref="Referrer"/> is the one for the file.</summary>
    public string? SourceReferrer { get; set; }
    public string FileName { get; set; } = "";
    public string SaveDir { get; set; } = "";
    public string Category { get; set; } = Categories.General;
    public string Description { get; set; } = "";
    public string? Referrer { get; set; }
    public string? UserAgent { get; set; }
    /// <summary>Cookie header, login and password, encrypted for the current Windows user.</summary>
    public string? ProtectedSecrets { get; set; }

    public long? TotalSize { get; set; }
    public long Downloaded { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Paused;
    public string? Error { get; set; }
    public bool? Resumable { get; set; }
    /// <summary>Content type the browser saw, to notice when we get a login page instead.</summary>
    public string? ExpectedMime { get; set; }
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime LastTry { get; set; } = DateTime.Now;
    public bool InQueue { get; set; }
    public string PartPath { get; set; } = "";
    public List<Segment> Segments { get; set; } = [];
    /// <summary>Set once the user (or the caller) picked the name, so server headers no longer change it.</summary>
    public bool NameLocked { get; set; }
    /// <summary>False while the "Download File Info" dialog is open: the data may finish, but the file is not put in place yet.</summary>
    [JsonIgnore] public bool Confirmed { get; set; } = true;

    /// <summary>Still a link to a file host's page: the host file has to find the file first.</summary>
    [JsonIgnore] public bool NeedsLink => SourceUrl is not null && SourceUrl == Url;

    /// <summary>What to open the link to the file host's page with. Older entries only have the file's.</summary>
    [JsonIgnore] public string? LinkReferrer => NeedsLink ? Referrer : SourceReferrer ?? Referrer;

    public void SetHostLink()
    {
        SourceUrl = Url;
        ExpectedMime = "application/octet-stream"; // the page itself is never the file
    }

    [JsonIgnore] public string FullPath => Path.Combine(SaveDir, FileName);
    [JsonIgnore] public double Percent => TotalSize is > 0 ? Math.Min(100, Downloaded * 100.0 / TotalSize.Value) : 0;

    [JsonIgnore]
    public RequestSecrets Secrets
    {
        get => RequestSecrets.Unprotect(ProtectedSecrets);
        set => ProtectedSecrets = value.Protect();
    }
}

/// <summary>A download request coming from the browser extension or the command line.</summary>
public sealed class DownloadRequest
{
    public string Type { get; set; } = "download";
    public string Url { get; set; } = "";
    public string? FileName { get; set; }
    public string? Referrer { get; set; }
    public string? UserAgent { get; set; }
    public string? Cookies { get; set; }
    public string? Mime { get; set; }
    public long? Size { get; set; }
    /// <summary>True for "Download with..." in the context menu: skip the file type filter.</summary>
    public bool Forced { get; set; }
}

public sealed class HostReply
{
    public bool Ok { get; set; }
    public string? Reason { get; set; }
    public string? Version { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DownloadRequest))]
[JsonSerializable(typeof(HostReply))]
[JsonSerializable(typeof(List<DownloadItem>))]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(RequestSecrets))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class CoreJson : JsonSerializerContext;
