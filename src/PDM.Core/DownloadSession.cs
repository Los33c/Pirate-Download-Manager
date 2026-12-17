using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PDM.Core;

/// <summary>What one connection is doing, for the progress dialog.</summary>
public sealed class ConnectionState
{
    public long Downloaded;
    public string Info = "";
    internal bool Receiving;
    internal long RetryAt;
    internal long WaitingSince;                // when the current wait for the network began, 0 when not waiting
    internal long LastData;
    internal int Patience;                     // how long a silent connection is tolerated while others make progress
    internal CancellationTokenSource? Request;
    internal byte[]? Buffer;                   // kept between requests, only while the connection is working
}

public readonly record struct SegmentView(long Start, long Pos, long End, bool Active);

public sealed class DownloadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Downloads one file over several connections with dynamic segmentation: the first connection starts alone, and
/// then the rest is cut into one range per connection, so each can finish its request and reuse the open connection.
/// A connection that runs out of work takes over part of the range that would finish last. All connections write straight into one sparse file, so there is no joining step at the end.
/// </summary>
public sealed class DownloadSession
{
    private const long MinSplit = 64 * 1024;       // never split a range into pieces smaller than this
    private const long AlwaysSplit = 1024 * 1024;  // ranges this big are worth splitting however fast they run
    private const double MinSplitSeconds = 1;      // smaller ones only if their owner needs at least this long
    private const int MaxFailures = 10;            // consecutive failures without a single byte of progress
    private const int MinPatience = 6000;          // a silent connection is replaced after this long, doubling each time
    private const int MaxPatience = 30000;
    public const int ConnectionLimit = 64;
    private const int PlainBuffer = 128 * 1024;
    private const int SecureBuffer = 32 * 1024;    // TLS hands over records of at most 16 KB, so more would never be filled
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    private sealed class Restart(string why) : Exception(why);

    private readonly Lock _lock = new();
    private readonly SpeedLimiter _global;
    private readonly int _maxConnections;
    private readonly CancellationTokenSource _stop = new();
    private readonly CookieContainer _jar = new();
    private readonly TaskCompletionSource _confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private RequestSecrets _secrets = new();
    private List<Segment> _segments = [];
    private Uri _effective = null!;
    private SafeFileHandle? _file;
    private TaskCompletionSource _metadata = NewSignal();
    private TaskCompletionSource _allDone = NewSignal();
    private long _received;
    private int _failures;
    private bool _unknownSizeDone;

    public DownloadItem Item { get; }
    public SpeedLimiter Limiter { get; } = new();
    public ConnectionState[] Connections { get; }
    public string Phase { get; private set; } = L.T("Connecting...");
    public double Speed { get; private set; }
    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool StopRequested => _stop.IsCancellationRequested;

    /// <summary>Raised when size, name or resume capability become known.</summary>
    public event Action? MetadataChanged;

    public DownloadSession(DownloadItem item, int maxConnections, SpeedLimiter global)
    {
        Item = item;
        _global = global;
        _maxConnections = Math.Clamp(maxConnections, 1, ConnectionLimit);
        Connections = [.. Enumerable.Range(0, _maxConnections).Select(_ => new ConnectionState())];
        if (item.Confirmed) _confirmed.SetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Start() => Completion = Task.Run(RunAsync);
    public void Stop() => _stop.Cancel();
    /// <summary>Lets a download started behind the "Download File Info" dialog move into place.</summary>
    public void Confirm() { Item.Confirmed = true; _confirmed.TrySetResult(); }

    public SegmentView[] SnapshotSegments()
    {
        lock (_lock) return [.. _segments.Select(s => new SegmentView(s.Start, s.Pos, s.End, s.Owner >= 0))];
    }

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        _secrets = Item.Secrets;
        _effective = new Uri(Item.Url);
        using var sampler = new Timer(_ => Sample(), null, 250, 250);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try { await TransferAsync(ct).ConfigureAwait(false); break; }
                catch (Restart r)
                {
                    if (attempt >= 2) throw new DownloadException(r.Message);
                    ResetProgress();
                }
            }
            await FinishAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            Speed = 0;
            _file?.Dispose();
            _file = null;
        }
    }

    // ---------------------------------------------------------------- transfer

    private async Task TransferAsync(CancellationToken outer)
    {
        OpenPartFile();
        _metadata = NewSignal();
        _allDone = NewSignal();
        Phase = L.T("Connecting...");
        bool resumed;
        lock (_lock)
        {
            _segments = [.. Item.Segments.Select(s => new Segment { Start = s.Start, Pos = s.Pos, End = s.End, Claimed = s.Pos })];
            resumed = _segments.Count > 0;
            if (!resumed) _segments.Add(new Segment { Start = 0, Pos = 0, End = long.MaxValue - 1 });
            Item.Downloaded = _segments.Sum(s => s.Pos - s.Start);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var workers = new List<Task> { WorkerAsync(0, cts.Token) };
        try
        {
            // The first connection learns size and resume support; only then is it worth opening more.
            await Task.WhenAny(_metadata.Task, workers[0]).ConfigureAwait(false);
            if (_metadata.Task.IsCompleted && Item.Resumable == true)
                for (var i = 1; i < _maxConnections; i++) workers.Add(WorkerAsync(i, cts.Token));

            var pending = new List<Task>(workers);
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(done);
                await done.ConfigureAwait(false); // the first real failure ends the transfer
            }
        }
        finally
        {
            cts.Cancel();
            try { await Task.WhenAll(workers).ConfigureAwait(false); } catch { /* the first failure is already propagating */ }
            Checkpoint();
        }
        outer.ThrowIfCancellationRequested();
    }

    private async Task WorkerAsync(int slot, CancellationToken ct)
    {
        var conn = Connections[slot];
        conn.Downloaded = 0;
        conn.RetryAt = 0;
        conn.Patience = MinPatience;
        var penalty = 2000;
        while (!ct.IsCancellationRequested)
        {
            if (AllDone()) { _allDone.TrySetResult(); break; }
            Segment? seg = null;
            if (Environment.TickCount64 >= conn.RetryAt) seg = Acquire(slot);
            if (seg is null)
            {
                if (conn.RetryAt == 0) conn.Info = "";
                await Task.WhenAny(_allDone.Task, Task.Delay(100, ct)).ConfigureAwait(false);
                continue;
            }

            var before = conn.Downloaded;
            try
            {
                await FetchAsync(conn, seg, ct).ConfigureAwait(false);
                conn.RetryAt = 0;
                penalty = 2000;
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested && !IsDiskError(e))
            {
                if (conn.Downloaded > before) { Volatile.Write(ref _failures, 0); penalty = 2000; }
                var status = (e as HttpRequestException)?.StatusCode;
                conn.Receiving = false;
                if (Connections.Any(c => c != conn && c.Receiving))
                {
                    // Others are fine, so the server most likely limits connections. Back off and leave the work to them.
                    conn.Info = status is null ? L.T("Connection lost, waiting...") : L.F("Server refused connection ({0})", (int)status);
                }
                else
                {
                    if (_effective.AbsoluteUri != new Uri(Item.Url).AbsoluteUri) _effective = new Uri(Item.Url); // redirect target may have expired
                    else if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.MethodNotAllowed or HttpStatusCode.ProxyAuthenticationRequired)
                        throw new DownloadException(Describe(e), e);
                    if (Interlocked.Increment(ref _failures) > (_metadata.Task.IsCompleted ? MaxFailures : 3)) throw new DownloadException(Describe(e), e);
                    conn.Info = L.T("Connection lost, retrying...");
                }
                conn.RetryAt = Environment.TickCount64 + (conn.Downloaded > before ? 500 : penalty);
                penalty = Math.Min(penalty * 2, 30000);
            }
            finally
            {
                conn.Receiving = false;
                Release(seg);
            }
        }
        conn.Buffer = null;
        conn.Info = AllDone() ? L.T("Disconnected") : L.T("Paused");
    }

    private bool AllDone()
    {
        lock (_lock) return _unknownSizeDone || _segments.All(s => s.Done);
    }

    /// <summary>
    /// Cuts the remaining ranges into about one piece per connection before the connections start. Every request then
    /// asks for exactly what it will read. Splitting running requests instead would cost each of them a reconnect.
    /// </summary>
    private void Presplit()
    {
        lock (_lock)
        {
            if (Item.TotalSize is null) return;
            var open = _segments.Where(s => !s.Done).ToList();
            var parts = open.ToDictionary(s => s, _ => 1);
            long Left(Segment s) => s.End - Math.Max(s.Claimed, s.Pos) + 1;
            for (var n = open.Count; n > 0 && n < _maxConnections; n++)
            {
                var big = open.MaxBy(s => Left(s) / parts[s])!;
                if (Left(big) / (parts[big] + 1) < AlwaysSplit / 2) break;
                parts[big]++;
            }
            foreach (var s in open)
            {
                long count = parts[s], from = Math.Max(s.Claimed, s.Pos), size = Left(s) / count, end = s.End;
                if (count == 1) continue;
                s.End = from + size - 1;
                var at = _segments.IndexOf(s);
                for (var i = 1; i < count; i++)
                {
                    var start = from + size * i;
                    _segments.Insert(at + i, new Segment { Start = start, Pos = start, Claimed = start, End = i == count - 1 ? end : start + size - 1 });
                }
            }
        }
    }

    private Segment? Acquire(int slot)
    {
        lock (_lock)
        {
            var free = _segments.Where(s => !s.Done && s.Owner < 0).MaxBy(s => s.Remaining);
            if (free is not null)
            {
                free.Owner = slot;
                free.Claimed = free.Pos;
                free.OwnedSince = Environment.TickCount64;
                free.OwnedFrom = free.Pos;
                free.ResponseEnd = 0;
                return free;
            }
            if (Item.Resumable != true || Item.TotalSize is null) return null;
            // Help whoever would finish last, so one slow connection cannot hold up the end of the download.
            var average = Speed / Math.Max(1, Connections.Count(c => c.Receiving));
            var big = _segments.Where(s => s.End - Math.Max(s.Claimed, s.Pos) + 1 >= MinSplit * 2)
                .OrderByDescending(s => SecondsLeft(s, average)).ThenByDescending(s => s.Remaining).FirstOrDefault();
            if (big is null) return null;
            var from = Math.Max(big.Claimed, big.Pos);
            var left = big.End - from + 1;
            if (left < AlwaysSplit && SecondsLeft(big, average) < MinSplitSeconds) return null;
            // Share by speed so both finish together; a half each would leave a slow connection to be split again and again.
            var speed = BytesPerSecond(big, average);
            var keep = speed + average > 0 ? Math.Clamp(speed / (speed + average), 0.05, 0.75) : 0.5;
            var mid = Math.Clamp(from + (long)(left * keep), from + MinSplit, big.End + 1 - MinSplit);
            var half = new Segment { Start = mid, Pos = mid, Claimed = mid, End = big.End, Owner = slot, OwnedSince = Environment.TickCount64, OwnedFrom = mid };
            big.End = mid - 1;
            _segments.Insert(_segments.IndexOf(big) + 1, half);
            return half;
        }
    }

    private static double BytesPerSecond(Segment s, double averageSpeed)
    {
        var elapsed = Environment.TickCount64 - s.OwnedSince;
        return elapsed > 500 ? (s.Pos - s.OwnedFrom) * 1000.0 / elapsed : averageSpeed;
    }

    private static double SecondsLeft(Segment s, double averageSpeed) => s.Remaining / Math.Max(1, BytesPerSecond(s, averageSpeed));

    private void Release(Segment seg)
    {
        lock (_lock)
        {
            seg.Owner = -1;
            seg.Claimed = seg.Pos;
            // A connection that was refused before its first byte: give the range back to the neighbour it was split from,
            // if that one's response still covers it. Otherwise it stays free for the next connection.
            if (seg.Pos != seg.Start) return;
            var i = _segments.IndexOf(seg);
            if (i > 0 && _segments[i - 1] is { Owner: >= 0, Done: false } prev && prev.End == seg.Start - 1 && prev.ResponseEnd >= seg.End)
            {
                prev.End = seg.End;
                _segments.RemoveAt(i);
            }
        }
    }

    private async Task FetchAsync(ConnectionState conn, Segment seg, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);
        conn.Request = stall;
        Volatile.Write(ref conn.WaitingSince, Environment.TickCount64);
        try { await FetchAsync(conn, seg, stall, ct).ConfigureAwait(false); }
        finally
        {
            Volatile.Write(ref conn.WaitingSince, 0);
            conn.Request = null;
        }
    }

    private async Task FetchAsync(ConnectionState conn, Segment seg, CancellationTokenSource stall, CancellationToken ct)
    {
        var first = !_metadata.Task.IsCompleted;
        var known = Item.TotalSize is not null && Item.Segments.Count > 0 || !first;
        long from = seg.Pos, end;
        lock (_lock)
        {
            end = seg.End;
            seg.ResponseEnd = known && Item.TotalSize is not null ? end : long.MaxValue;
        }
        conn.Info = L.T("Send GET...");

        HttpResponseMessage res;
        try
        {
            res = await HttpFetcher.GetAsync(_effective, Item, _secrets, _jar, from, known && Item.TotalSize is not null ? end : null, known ? Validator() : null, stall.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("The server did not answer in time.")); }

        using (res)
        {
            MemoryKeeper.Check(); // opening connections allocates the most; the manager checks once a second for the rest
            var range = res.Content.Headers.ContentRange;
            if (res.StatusCode == HttpStatusCode.PartialContent)
            {
                if (range?.From != from) throw new Restart(L.T("The server returned the wrong part of the file."));
                if (known && range.Length is { } len && Item.TotalSize is { } total && len != total) throw new Restart(L.T("The file has changed on the server."));
                if (range.To is { } to) lock (_lock) seg.ResponseEnd = Math.Min(seg.ResponseEnd, to); // some servers limit the size of a part
            }
            else if (res.StatusCode == HttpStatusCode.OK)
            {
                // Also true at offset 0 when resuming: If-Range did not match, so this is a different file.
                if (from > 0 || known && Item.Resumable == true)
                {
                    if (Connections.Any(c => c != conn && c.Receiving)) throw new HttpRequestException("Range ignored", null, HttpStatusCode.OK);
                    throw new Restart(L.T("The file has changed on the server, or it no longer supports resume."));
                }
            }
            else if (res.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                if (known) throw new Restart(L.T("The file has changed on the server."));
                if (range?.Length == 0) { TakeMetadata(res, 0, false); lock (_lock) _segments.Clear(); return; }
                throw new HttpRequestException("Range not satisfiable", null, res.StatusCode);
            }
            else if (first && Item.SourceUrl is null && res.Headers.Contains("cf-mitigated"))
                throw new DownloadException(L.T("This site only lets browsers in. Add a host file for it in Options > File hosts, or switch its host file on."));
            else throw new HttpRequestException($"{(int)res.StatusCode} {res.ReasonPhrase}", null, res.StatusCode);

            if (first)
            {
                var partial = res.StatusCode == HttpStatusCode.PartialContent;
                var size = partial ? range!.Length : res.Content.Headers.ContentLength;
                TakeMetadata(res, size, size is > 0 && (partial || res.Headers.AcceptRanges.Contains("bytes")));
            }

            lock (_lock) if (seg.Done) return; // empty file
            conn.Receiving = true;
            conn.Info = L.T("Receiving data...");
            Phase = L.T("Receiving data...");
            await CopyAsync(conn, seg, res, stall, ct).ConfigureAwait(false);
        }
    }

    private async Task CopyAsync(ConnectionState conn, Segment seg, HttpResponseMessage res, CancellationTokenSource stall, CancellationToken ct)
    {
        var size = res.RequestMessage?.RequestUri?.Scheme == "https" ? SecureBuffer : PlainBuffer;
        if (conn.Buffer?.Length != size) conn.Buffer = GC.AllocateUninitializedArray<byte>(size);
        var buffer = conn.Buffer;
        await using var body = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            Volatile.Write(ref conn.WaitingSince, Environment.TickCount64);
            int n;
            try { n = await body.ReadAsync(buffer.AsMemory(0, ReadSize(buffer.Length)), stall.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("The server stopped sending data.")); }
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
            Volatile.Write(ref conn.WaitingSince, 0);

            if (n == 0)
            {
                lock (_lock) if (Item.TotalSize is not null && seg.Pos > seg.ResponseEnd) return; // a short part, complete: ask for the next one
                if (Item.TotalSize is not null) throw new IOException(L.T("The connection was closed early."));
                lock (_lock) { seg.End = seg.Pos - 1; _unknownSizeDone = true; }
                return;
            }

            long at;
            lock (_lock)
            {
                // The range may have been cut short by a split while we were reading.
                at = seg.Pos;
                n = (int)Math.Min(n, seg.End - at + 1);
                seg.Claimed = at + n;
            }
            if (n > 0) await RandomAccess.WriteAsync(_file!, buffer.AsMemory(0, n), at, ct).ConfigureAwait(false);
            bool finished;
            lock (_lock)
            {
                seg.Pos = at + n;
                Item.Downloaded += n;
                finished = seg.Done;
            }
            conn.Downloaded += n;
            Volatile.Write(ref conn.LastData, Environment.TickCount64);
            Interlocked.Add(ref _received, n);
            Volatile.Write(ref _failures, 0);

            // The last piece of a range counts too, or many short ranges would exceed the limit.
            await Limiter.WaitAsync(n, ct).ConfigureAwait(false);
            await _global.WaitAsync(n, ct).ConfigureAwait(false);
            if (finished) return;
        }
    }

    private int ReadSize(int max)
    {
        long a = Limiter.BytesPerSecond, b = _global.BytesPerSecond;
        var rate = a == 0 ? b : b == 0 ? a : Math.Min(a, b);
        return rate == 0 ? max : (int)Math.Clamp(rate / 10, 2048, max);
    }

    private string? Validator() =>
        Item.ETag is { Length: > 0 } tag && !tag.StartsWith("W/") ? tag : Item.LastModified?.ToUniversalTime().ToString("R");

    private void TakeMetadata(HttpResponseMessage res, long? size, bool resumable)
    {
        var headers = res.Content.Headers;
        var mime = headers.ContentType?.MediaType;
        if (Item.Segments.Count == 0)
        {
            if (Item.ExpectedMime is { Length: > 0 } want && mime is "text/html" && !want.Contains("html", StringComparison.OrdinalIgnoreCase))
                throw new DownloadException(L.T("The server sent a web page instead of the file. The link may have expired or need a login."));
            if (!Item.NameLocked)
                Item.FileName = FileNames.FromHeaders(headers) ?? FileNames.AddExtensionFromMime(FileNames.FromUrl(res.RequestMessage!.RequestUri!), mime);
            if (size is { } s && DriveFree() is { } free && free < s)
                throw new DownloadException(L.F("There is not enough free disk space. The file needs {0}.", Format.Size(s)));
        }
        else size ??= Item.TotalSize;
        _effective = res.RequestMessage!.RequestUri!;
        lock (_lock)
        {
            Item.TotalSize = size;
            Item.Resumable = resumable;
            Item.ETag = res.Headers.ETag?.ToString();
            Item.LastModified = headers.LastModified;
            if (size is { } total && Item.Segments.Count == 0)
            {
                _segments[0].End = total - 1;
                MarkSparse(_file!, true);
                RandomAccess.SetLength(_file!, total);
            }
        }
        if (resumable) Presplit(); // before the first connection reads on, so the pieces are exact
        _metadata.TrySetResult();
        MetadataChanged?.Invoke();
    }

    // ---------------------------------------------------------------- part file

    private long? DriveFree()
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Item.PartPath))!).AvailableFreeSpace; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void OpenPartFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Item.PartPath)!);
        var usable = File.Exists(Item.PartPath) && Item.Resumable == true && Item.TotalSize is not null && new FileInfo(Item.PartPath).Length == Item.TotalSize;
        if (!usable) ResetProgress();
        _file ??= File.OpenHandle(Item.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
    }

    private void ResetProgress()
    {
        _file?.Dispose();
        _file = null;
        File.Delete(Item.PartPath);
        _effective = new Uri(Item.Url);
        _unknownSizeDone = false;
        lock (_lock)
        {
            _segments = [];
            Item.Segments = [];
            Item.Downloaded = 0;
            Item.TotalSize = null;
            Item.Resumable = null;
        }
    }

    /// <summary>Publishes resume positions into the item, but only for bytes already flushed to disk.</summary>
    public void Checkpoint()
    {
        List<Segment> copy;
        lock (_lock)
        {
            if (Item.TotalSize is null || Item.Resumable != true) return;
            copy = [.. _segments.Select(s => new Segment { Start = s.Start, Pos = s.Pos, End = s.End })];
        }
        try { if (_file is { IsClosed: false } f) RandomAccess.FlushToDisk(f); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { return; }
        Item.Segments = copy;
    }

    private async Task FinishAsync(CancellationToken ct)
    {
        Phase = L.T("Completing...");
        var size = RandomAccess.GetLength(_file!);
        if (Item.TotalSize is { } total && size != total) throw new DownloadException(L.T("The downloaded file has the wrong size."));
        Item.TotalSize = Item.Downloaded = size;
        Checkpoint();
        MarkSparse(_file!, false);
        _file!.Dispose();
        _file = null;
        MetadataChanged?.Invoke();

        await _confirmed.Task.WaitAsync(ct).ConfigureAwait(false);
        Phase = L.T("Moving to the destination folder...");
        Directory.CreateDirectory(Item.SaveDir);
        // Same mark browsers leave, so SmartScreen and Office still treat the file as coming from the internet.
        try { File.WriteAllText(Item.PartPath + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
        while (true)
        {
            Item.FileName = FileNames.Unique(Item.SaveDir, Item.FileName);
            try { File.Move(Item.PartPath, Item.FullPath, false); break; }
            catch (IOException) when (File.Exists(Item.FullPath) && File.Exists(Item.PartPath)) { }
        }
        Item.Segments = [];
        Phase = L.T("Complete");
    }

    private void Sample()
    {
        var now = Environment.TickCount64;
        var bytes = Interlocked.Read(ref _received);
        lock (_samples)
        {
            _samples.Enqueue((now, bytes));
            while (_samples.Count > 2 && now - _samples.Peek().Time > 4000) _samples.Dequeue();
            var (t0, b0) = _samples.Peek();
            if (now > t0) Speed = (bytes - b0) * 1000.0 / (now - t0);
        }
        ReplaceSilentConnections(now);
    }

    /// <summary>
    /// One connection going silent while others went on receiving is a dead connection, not a network problem. Waiting
    /// out the full timeout would hold up the whole file, so its request is cancelled and the range is fetched again.
    /// </summary>
    private void ReplaceSilentConnections(long now)
    {
        foreach (var c in Connections)
        {
            var since = Volatile.Read(ref c.WaitingSince);
            if (since == 0 || now - since < c.Patience) continue;
            if (!Connections.Any(o => o != c && Volatile.Read(ref o.LastData) > since + 500)) continue; // all silent since then: an outage
            c.Patience = Math.Min(c.Patience * 2, MaxPatience);
            try { c.Request?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    // ---------------------------------------------------------------- errors

    /// <summary>Local file problems must stop the download; retrying the network would not help.</summary>
    private static bool IsDiskError(Exception e) =>
        e is IOException && (e.HResult & 0xFFFF) is 112 or 39 or 5 or 19 or 21 or 1117 && (e.HResult >> 16 & 0x1FFF) == 7;

    public static string Describe(Exception e) => e switch
    {
        DownloadException => e.Message,
        HttpRequestException { StatusCode: HttpStatusCode.ProxyAuthenticationRequired } => L.T("The proxy needs a login and password (407). Check the proxy settings."),
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => L.T("The proxy refused the connection. Check the proxy settings."),
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => L.T("The file was not found on the server (404)."),
        HttpRequestException { StatusCode: HttpStatusCode.Gone } => L.T("The file is no longer on the server (410)."),
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => L.T("The server needs a login and password (401)."),
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => L.T("The server refused access (403). The link may have expired."),
        HttpRequestException { StatusCode: { } code } => L.F("The server answered with error {0}.", (int)code),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError } when HttpFetcher.ProxyActive => L.T("Could not connect through the proxy. Check the proxy settings."),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => L.T("The server name could not be found. Check your internet connection."),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => L.T("A secure connection could not be established."),
        HttpRequestException => L.T("Could not connect to the server."),
        IOException when (e.HResult & 0xFFFF) is 112 or 39 => L.T("The disk is full."),
        _ => e.Message,
    };

    // ---------------------------------------------------------------- sparse files

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, in byte input, int inSize, nint output, int outSize, out int returned, nint overlapped);

    /// <summary>Without this NTFS zero-fills everything before the first write near the end of a large file.</summary>
    private static void MarkSparse(SafeFileHandle file, bool on)
    {
        const uint FSCTL_SET_SPARSE = 0x900C4;
        byte flag = on ? (byte)1 : (byte)0;
        DeviceIoControl(file, FSCTL_SET_SPARSE, in flag, 1, 0, 0, out _, 0); // best effort: not every file system supports it
    }
}
