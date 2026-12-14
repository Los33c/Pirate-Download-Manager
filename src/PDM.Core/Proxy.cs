using System.Net;

namespace PDM.Core;

public enum ProxyMode { System, None, Manual }
public enum ProxyType { Http, Https, Socks4, Socks4a, Socks5 }

/// <summary>
/// The proxy from the options. The connection pool asks for it on every request, so a change applies to the next
/// connection and leaves running ones alone.
/// </summary>
public sealed class ManualProxy : IWebProxy, ICredentials
{
    private sealed record State(Uri? Address, NetworkCredential? Login, string[] Bypass);
    private volatile State _state = new(null, null, []);

    public void Use(Settings s)
    {
        if (s.ProxyMode != ProxyMode.Manual || s.ProxyHost.Length == 0) { _state = new(null, null, []); return; }
        var secrets = RequestSecrets.Unprotect(s.ProtectedProxyLogin);
        _state = new(
            new UriBuilder(s.ProxyType.ToString().ToLowerInvariant(), s.ProxyHost, s.ProxyPort).Uri,
            string.IsNullOrEmpty(secrets.Login) ? null : new NetworkCredential(secrets.Login, secrets.Password),
            Settings.Split(s.ProxyBypass));
    }

    public bool Active => _state.Address is not null;
    public Uri? GetProxy(Uri destination) => IsBypassed(destination) ? null : _state.Address;
    public bool IsBypassed(Uri host) => _state is var s && (s.Address is null || s.Bypass.Any(p => Settings.Wildcard(p, host.Host)));

    public ICredentials? Credentials { get => this; set => throw new NotSupportedException(); }
    public NetworkCredential? GetCredential(Uri uri, string authType) => _state.Login;
}
