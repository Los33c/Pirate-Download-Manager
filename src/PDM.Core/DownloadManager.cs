namespace PDM.Core;

public enum ChangeKind { Added, Updated, Removed, Completed, Failed }

/// <summary>Owns the download list: starting, stopping, the main queue and saving to disk. Events may come from any thread.</summary>
public sealed class DownloadManager : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Lock _saveLock = new();
    private readonly List<DownloadItem> _items;
    private readonly Dictionary<Guid, DownloadSession> _sessions = [];
    private readonly Timer _timer;
    private volatile bool _dirty;
    private int _tick;

    public Settings Settings { get; }
    public SpeedLimiter GlobalLimiter { get; } = new();
    public bool QueueRunning { get; private set; }
    public event Action<DownloadItem, ChangeKind>? Changed;

    public DownloadManager(Settings settings)
    {
        Settings = settings;
        _items = JsonFile.Load(AppPaths.DownloadsFile, CoreJson.Default.ListDownloadItem) ?? [];
        foreach (var i in _items)
            if (i.Status is DownloadStatus.Downloading or DownloadStatus.Queued) i.Status = DownloadStatus.Paused; // last run was interrupted
        DeleteOrphans();
        ApplySettings();
        _timer = new Timer(_ => Tick(), null, 1000, 1000);
    }

    /// <summary>Parts left by a crash while the "Download File Info" dialog was open belong to no entry.</summary>
    private void DeleteOrphans()
    {
        if (!Directory.Exists(Settings.TempDir)) return;
        var used = _items.Select(i => i.PartPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var f in Directory.EnumerateFiles(Settings.TempDir, "*.pdmpart"))
                if (!used.Contains(f) && Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out _)) TryDelete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public DownloadItem[] Items { get { lock (_lock) return [.. _items]; } }
    public DownloadSession? SessionOf(DownloadItem item) { lock (_lock) return _sessions.GetValueOrDefault(item.Id); }
    public int ActiveCount { get { lock (_lock) return _sessions.Count; } }

    public void ApplySettings()
    {
        GlobalLimiter.BytesPerSecond = Settings.SpeedLimitEnabled ? Settings.SpeedLimitKBps * 1024L : 0;
        HttpFetcher.ApplyProxy(Settings);
    }

    /// <summary>Builds an item from a request without adding it to the list.</summary>
    public DownloadItem CreateItem(DownloadRequest r, string? login = null, string? password = null)
    {
        var uri = new Uri(r.Url);
        var named = !string.IsNullOrWhiteSpace(r.FileName);
        var item = new DownloadItem
        {
            Url = uri.AbsoluteUri,
            FileName = named ? FileNames.Sanitize(r.FileName) : FileNames.FromUrl(uri),
            NameLocked = named,
            Referrer = r.Referrer,
            UserAgent = string.IsNullOrEmpty(r.UserAgent) ? Settings.UserAgent : r.UserAgent,
            ExpectedMime = r.Mime,
            Secrets = new RequestSecrets(r.Cookies, login, password),
        };
        item.Category = Categories.For(item.FileName);
        item.SaveDir = Settings.FolderFor(item.Category);
        return item;
    }

    public DownloadItem? FindUnfinished(string url) => Items.FirstOrDefault(i => i.Url == url && i.Status != DownloadStatus.Complete);

    public void Add(DownloadItem item)
    {
        lock (_lock) _items.Add(item);
        Raise(item, ChangeKind.Added);
    }

    public DownloadSession? Start(DownloadItem item)
    {
        DownloadSession session;
        lock (_lock)
        {
            if (_sessions.TryGetValue(item.Id, out var running)) return running;
            if (item.Status == DownloadStatus.Complete) return null;
            if (string.IsNullOrEmpty(item.PartPath)) item.PartPath = PartPathFor(item);
            item.Status = DownloadStatus.Downloading;
            item.Error = null;
            item.LastTry = DateTime.Now;
            session = new DownloadSession(item, Settings.MaxConnections, GlobalLimiter);
            _sessions[item.Id] = session;
        }
        session.MetadataChanged += () =>
        {
            if (!item.NameLocked)
            {
                item.Category = Categories.For(item.FileName);
                item.SaveDir = Settings.FolderFor(item.Category);
            }
            Raise(item, ChangeKind.Updated);
        };
        session.Start();
        _ = WatchAsync(session);
        Raise(item, ChangeKind.Updated);
        return session;
    }

    private async Task WatchAsync(DownloadSession s)
    {
        var item = s.Item;
        var kind = ChangeKind.Updated;
        try
        {
            await s.Completion.ConfigureAwait(false);
            item.Status = DownloadStatus.Complete;
            item.InQueue = false;
            item.ProtectedSecrets = null; // no reason to keep cookies or logins once the file is here
            kind = ChangeKind.Completed;
        }
        catch (Exception) when (s.StopRequested) { item.Status = DownloadStatus.Paused; }
        catch (Exception e)
        {
            item.Status = DownloadStatus.Error;
            item.Error = DownloadSession.Describe(e);
            item.InQueue = false; // a broken entry must not block the rest of the queue
            kind = ChangeKind.Failed;
        }
        bool known;
        lock (_lock)
        {
            _sessions.Remove(item.Id);
            known = _items.Contains(item);
        }
        if (known || kind == ChangeKind.Failed) Raise(item, kind);
        PumpQueue();
    }

    /// <summary>
    /// Parts go to the temp folder, or beside the destination when that is on another drive, so finishing is
    /// an instant rename instead of a long copy.
    /// </summary>
    private string PartPathFor(DownloadItem item)
    {
        var dir = Settings.TempDir;
        if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(dir)), Path.GetPathRoot(Path.GetFullPath(item.SaveDir)), StringComparison.OrdinalIgnoreCase))
            dir = item.SaveDir;
        return Path.Combine(dir, item.Id.ToString("N") + ".pdmpart");
    }

    public void Stop(DownloadItem item)
    {
        item.InQueue = item.InQueue && !QueueRunning;
        SessionOf(item)?.Stop();
    }

    public async Task StopAndWaitAsync(DownloadItem item)
    {
        if (SessionOf(item) is not { } s) return;
        s.Stop();
        try { await s.Completion.ConfigureAwait(false); } catch { }
    }

    public void StopAll()
    {
        QueueRunning = false;
        DownloadSession[] all;
        lock (_lock) all = [.. _sessions.Values];
        foreach (var s in all) s.Stop();
    }

    /// <summary>Removes the entry and any partial data; the finished file only when asked.</summary>
    public async Task RemoveAsync(DownloadItem item, bool deleteFile = false)
    {
        lock (_lock) _items.Remove(item);
        await StopAndWaitAsync(item).ConfigureAwait(false);
        TryDelete(item.PartPath);
        if (deleteFile && item.Status == DownloadStatus.Complete) TryDelete(item.FullPath);
        Raise(item, ChangeKind.Removed);
    }

    private static void TryDelete(string path)
    {
        try { if (path.Length > 0) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Starts over from zero, keeping the entry.</summary>
    public async Task RedownloadAsync(DownloadItem item)
    {
        await StopAndWaitAsync(item).ConfigureAwait(false);
        TryDelete(item.PartPath);
        item.PartPath = "";
        item.Segments = [];
        item.Downloaded = 0;
        item.TotalSize = null;
        item.Resumable = null;
        item.NameLocked = true;
        item.Status = DownloadStatus.Paused;
        Start(item);
    }

    // ---------------------------------------------------------------- queue

    public void SetQueued(DownloadItem item, bool queued)
    {
        item.InQueue = queued;
        Raise(item, ChangeKind.Updated);
        PumpQueue();
    }

    public void StartQueue() { QueueRunning = true; PumpQueue(); }

    public void StopQueue()
    {
        QueueRunning = false;
        foreach (var i in Items.Where(i => i.InQueue)) SessionOf(i)?.Stop();
    }

    private void PumpQueue()
    {
        if (!QueueRunning) return;
        while (true)
        {
            DownloadItem? next;
            lock (_lock)
            {
                if (_items.Count(i => i.InQueue && _sessions.ContainsKey(i.Id)) >= Math.Max(1, Settings.QueueParallel)) return;
                next = _items.FirstOrDefault(i => i.InQueue && i.Status is not DownloadStatus.Complete && !_sessions.ContainsKey(i.Id));
                if (next is null)
                {
                    if (!_items.Any(i => i.InQueue)) QueueRunning = false;
                    return;
                }
            }
            Start(next);
        }
    }

    // ---------------------------------------------------------------- saving

    private void Raise(DownloadItem item, ChangeKind kind)
    {
        _dirty = true;
        Changed?.Invoke(item, kind);
    }

    private void Tick()
    {
        if (++_tick % 10 == 0 && ActiveCount > 0)
        {
            DownloadSession[] all;
            lock (_lock) all = [.. _sessions.Values];
            foreach (var s in all) s.Checkpoint();
            _dirty = true;
        }
        if (_dirty) Save();
        if (ActiveCount > 0) MemoryKeeper.Tick();
    }

    public void Save()
    {
        lock (_saveLock)
        {
            _dirty = false;
            try { JsonFile.Save(AppPaths.DownloadsFile, [.. Items], CoreJson.Default.ListDownloadItem); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _dirty = true; }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Task[] running;
        lock (_lock) running = [.. _sessions.Values.Select(s => s.Completion)];
        StopAll();
        try { Task.WaitAll(running, TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        Save();
    }
}
