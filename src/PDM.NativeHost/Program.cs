using System.Diagnostics;
using PDM.Core;

// Started by the browser for a single message: check the capture rules, hand the download to the app
// (starting it when needed) and tell the extension whether the browser should let go of it.
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();

HostReply reply;
try
{
    var request = await Ipc.ReadAsync(input, CoreJson.Default.DownloadRequest);
    if (request is null) return 0;
    reply = await HandleAsync(request);
}
catch (Exception e) { reply = new HostReply { Ok = false, Reason = e.Message }; }
await Ipc.WriteAsync(output, reply, CoreJson.Default.HostReply);
return 0;

static async Task<HostReply> HandleAsync(DownloadRequest r)
{
    var version = typeof(Settings).Assembly.GetName().Version?.ToString(3);
    var settings = Settings.Load();
    L.Use(settings.Language);
    switch (r.Type)
    {
        case "ping": return new() { Ok = true, Version = version };
        case "download" when settings.RejectReason(r) is { } why: return new() { Ok = false, Reason = why, Version = version };
        case "download" or "show" or "options": break;
        default: return new() { Ok = false, Reason = L.T("unknown request"), Version = version };
    }

    if (await Ipc.SendToAppAsync(r, 300) is { } quick) return quick;

    var app = Path.Combine(AppContext.BaseDirectory, "PirateDM.exe");
    if (!File.Exists(app)) return new() { Ok = false, Reason = L.T("Pirate Download Manager is not installed correctly") };
    // Through the shell, so the app does not inherit the browser's pipes.
    Process.Start(new ProcessStartInfo(app, "--background") { UseShellExecute = true })?.Dispose();
    return await Ipc.SendToAppAsync(r, 10000) ?? new() { Ok = false, Reason = L.T("Pirate Download Manager did not start") };
}
