using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PDM.Tests;

/// <summary>Local proxy that speaks HTTP (forwarding and CONNECT), SOCKS4, SOCKS4a and SOCKS5, with or without a login.</summary>
public sealed class TestProxy : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _connections;

    public string? Login, Password;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    /// <summary>Connections passed on to a server.</summary>
    public int Connections => _connections;

    public TestProxy()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(async () => { using (c) try { await Serve(c.GetStream()); } catch (Exception e) when (e is IOException or SocketException) { } });
            }
        });
    }

    private async Task Serve(NetworkStream s)
    {
        var first = new byte[1];
        await s.ReadExactlyAsync(first);
        if (first[0] == 5) await Socks5(s);
        else if (first[0] == 4) await Socks4(s);
        else await Http(s, (char)first[0]);
    }

    private static async Task<byte[]> Read(Stream s, int n) { var b = new byte[n]; await s.ReadExactlyAsync(b); return b; }
    private static int PortOf(byte[] b) => b[0] << 8 | b[1];
    private static async Task<string> ReadZ(Stream s)
    {
        var text = "";
        while ((await Read(s, 1))[0] is var b && b != 0) text += (char)b;
        return text;
    }

    private async Task Socks5(NetworkStream s)
    {
        await Read(s, (await Read(s, 1))[0]);
        await s.WriteAsync(new byte[] { 5, (byte)(Login is null ? 0 : 2) });
        if (Login is not null)
        {
            await Read(s, 1);
            var user = Encoding.UTF8.GetString(await Read(s, (await Read(s, 1))[0]));
            var pass = Encoding.UTF8.GetString(await Read(s, (await Read(s, 1))[0]));
            var ok = user == Login && pass == Password;
            await s.WriteAsync(new byte[] { 1, (byte)(ok ? 0 : 1) });
            if (!ok) return;
        }
        var type = (await Read(s, 4))[3];
        var host = type == 3 ? Encoding.ASCII.GetString(await Read(s, (await Read(s, 1))[0])) : new IPAddress(await Read(s, type == 1 ? 4 : 16)).ToString();
        await Relay(s, host, PortOf(await Read(s, 2)), [5, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
    }

    private async Task Socks4(NetworkStream s)
    {
        await Read(s, 1);
        var port = PortOf(await Read(s, 2));
        var ip = await Read(s, 4);
        await ReadZ(s);
        var host = ip is [0, 0, 0, not 0] ? await ReadZ(s) : new IPAddress(ip).ToString(); // SOCKS4a sends the name
        await Relay(s, host, port, [0, 90, 0, 0, 0, 0, 0, 0]);
    }

    private async Task Http(NetworkStream s, char first)
    {
        for (var head = first.ToString(); ; head = "")
        {
            while (!head.EndsWith("\r\n\r\n")) head += (char)(await Read(s, 1))[0];
            var want = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Login}:{Password}"));
            if (Login is not null && !head.Contains(want))
            {
                await s.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
                continue;
            }
            var target = head.Split(' ')[1];
            if (head.StartsWith("CONNECT"))
            {
                await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n"u8.ToArray()); // the tests have no https server to reach
                return;
            }
            var uri = new Uri(target);
            await Relay(s, uri.Host, uri.Port, [], Encoding.ASCII.GetBytes(head));
            return;
        }
    }

    private async Task Relay(NetworkStream client, string host, int port, byte[] reply, byte[]? request = null)
    {
        Interlocked.Increment(ref _connections);
        using var server = new TcpClient();
        await server.ConnectAsync(host, port);
        var remote = server.GetStream();
        await client.WriteAsync(reply);
        if (request is not null) await remote.WriteAsync(request);
        await Task.WhenAny(client.CopyToAsync(remote), remote.CopyToAsync(client));
    }

    public void Dispose() => _listener.Stop();
}
