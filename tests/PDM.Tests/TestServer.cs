using System.Net;

namespace PDM.Tests;

/// <summary>Local file server with switches for the ways real servers misbehave.</summary>
public sealed class TestServer : IDisposable
{
    private readonly HttpListener _listener;
    private int _active, _requests;

    public byte[] Data;
    public string BaseUrl { get; }
    public bool Ranges = true;
    public bool SendLength = true;
    public string ETag = "\"v1\"";
    public int MaxConnections = int.MaxValue;
    public int BytesPerSecond;               // per connection
    public Func<int, int>? SpeedOf;          // request number => bytes per second
    public Func<int, long, bool>? Drop;      // (request number, bytes sent) => kill the connection
    public Func<int, long, bool>? Hang;      // (request number, bytes sent) => keep the connection open but send nothing more
    public long MaxPart = long.MaxValue;     // longest range answered in one response
    public string? Disposition;
    public string ContentType = "application/octet-stream";
    public string? RedirectTo;
    public bool Challenge;                   // answer like a site that only lets browsers in
    public int PeakConnections;
    public int Requests => _requests;
    public long BytesSent;
    public readonly List<(string Path, string? Cookie, string? Referer, string? Range)> Log = [];

    public TestServer(int size, int seed = 1)
    {
        Data = new byte[size];
        new Random(seed).NextBytes(Data);
        (_listener, BaseUrl) = Listen();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                _ = Task.Run(() => Handle(c));
            }
        });
    }

    /// <summary>Listens on a free port. A listener whose port is taken can't be used again, so every try needs a new one.</summary>
    public static (HttpListener Listener, string BaseUrl) Listen()
    {
        for (var port = Random.Shared.Next(20000, 49000); ; port++)
        {
            var url = $"http://localhost:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(url);
            try
            {
                listener.Start();
                return (listener, url);
            }
            catch (HttpListenerException) { listener.Close(); }
        }
    }

    private async Task Handle(HttpListenerContext c)
    {
        var number = Interlocked.Increment(ref _requests);
        var res = c.Response;
        var speed = SpeedOf?.Invoke(number) ?? BytesPerSecond;
        var range = c.Request.Headers["Range"];
        lock (Log) Log.Add((c.Request.Url!.AbsolutePath, c.Request.Headers["Cookie"], c.Request.Headers["Referer"], range));
        if (RedirectTo is not null) { res.StatusCode = 302; res.RedirectLocation = RedirectTo; res.Close(); return; }
        if (Challenge) { res.StatusCode = 403; res.AddHeader("cf-mitigated", "challenge"); res.Close(); return; }
        var active = Interlocked.Increment(ref _active);
        try
        {
            if (active > MaxConnections) { res.StatusCode = 503; res.Close(); return; }
            lock (Log) PeakConnections = Math.Max(PeakConnections, active);
            long from = 0, to = Data.Length - 1;
            var ifRange = c.Request.Headers["If-Range"];
            if (Ranges && range is not null && (ifRange is null || ifRange == ETag))
            {
                var p = range["bytes=".Length..].Split('-');
                from = long.Parse(p[0]);
                if (p[1].Length > 0) to = Math.Min(to, long.Parse(p[1]));
                if (from > to) { res.StatusCode = 416; res.AddHeader("Content-Range", $"bytes */{Data.Length}"); res.Close(); return; }
                if (to - from >= MaxPart) to = from + MaxPart - 1;
                res.StatusCode = 206;
                res.AddHeader("Content-Range", $"bytes {from}-{to}/{Data.Length}");
            }
            if (Ranges) res.AddHeader("Accept-Ranges", "bytes");
            if (ETag.Length > 0) res.AddHeader("ETag", ETag);
            if (Disposition is not null) res.AddHeader("Content-Disposition", Disposition);
            res.ContentType = ContentType;
            if (SendLength) res.ContentLength64 = to - from + 1; else res.SendChunked = true;
            long sent = 0;
            while (from <= to)
            {
                if (Drop?.Invoke(number, sent) == true) { res.Abort(); return; }
                if (Hang?.Invoke(number, sent) == true) { await Task.Delay(60000); res.Abort(); return; }
                var n = (int)Math.Min(speed > 0 ? Math.Max(1024, speed / 20) : 64 * 1024, to - from + 1);
                await res.OutputStream.WriteAsync(Data.AsMemory((int)from, n));
                from += n; sent += n;
                Interlocked.Add(ref BytesSent, n);
                if (speed > 0) await Task.Delay(50);
            }
            res.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or ProtocolViolationException) { try { res.Abort(); } catch { } }
        finally { Interlocked.Decrement(ref _active); }
    }

    public void Dispose() => _listener.Close();
}
