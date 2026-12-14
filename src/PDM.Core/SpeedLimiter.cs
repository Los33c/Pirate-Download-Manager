namespace PDM.Core;

/// <summary>Token bucket shared by any number of connections. A rate of 0 means unlimited.</summary>
public sealed class SpeedLimiter
{
    private readonly Lock _lock = new();
    private double _tokens;
    private long _last = Environment.TickCount64;
    private long _rate;

    public long BytesPerSecond { get => Volatile.Read(ref _rate); set => Volatile.Write(ref _rate, Math.Max(0, value)); }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        var rate = BytesPerSecond;
        if (rate == 0) return;
        double debt;
        lock (_lock)
        {
            var now = Environment.TickCount64;
            // At most a quarter second of burst, so the limit is honoured smoothly.
            _tokens = Math.Min(rate / 4.0, _tokens + (now - _last) / 1000.0 * rate);
            _last = now;
            _tokens -= bytes;
            debt = -_tokens;
        }
        while (debt > 0 && !ct.IsCancellationRequested)
        {
            rate = BytesPerSecond;
            if (rate == 0) return;
            var slice = Math.Min(250, debt / rate * 1000);
            await Task.Delay(Math.Max(1, (int)slice), ct).ConfigureAwait(false);
            debt -= slice / 1000 * rate;
        }
    }
}
