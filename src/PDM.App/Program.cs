using System.Diagnostics;
using PDM.Core;

namespace PDM.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var exit = args.Contains("--exit");
        var background = args.Contains("--background");
        var url = args.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || a.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, AppPaths.InstanceKey + "-app", out var first);
        if (!first || exit)
        {
            if (first) return 0; // asked to exit, but nothing is running
            var request = new DownloadRequest { Type = exit ? "exit" : url is null ? "show" : "download", Url = url ?? "", Forced = true };
            if (!background || exit) Task.Run(() => Ipc.SendToAppAsync(request, 5000)).Wait();
            // The installer waits for this process, so only return once the files are free.
            if (exit) try { mutex.WaitOne(15000); } catch (AbandonedMutexException) { }
            return 0;
        }

        ApplicationConfiguration.Initialize();
        var settings = Settings.Load();
        if (Hosts.AddBundled(settings, Hosts.BundledFolder, Hosts.Folder)) settings.Save();
        L.Use(settings.Language);
        // Before the color mode: setting that can create a window, and after that this call throws.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.SetColorMode(settings.DarkModeSupport ? SystemColorMode.System : SystemColorMode.Classic);
        Application.ThreadException += (_, e) =>
            Ui.Message(null, e.Exception.Message, AppPaths.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);

        using var manager = new DownloadManager(settings);
        using var controller = new AppController(manager, background);
        if (url is not null) controller.Post(new DownloadRequest { Url = url, Forced = true });
        Application.Run(controller);
        return 0;
    }

    /// <summary>Opens a file, folder or program through the shell.</summary>
    public static void ShellOpen(string target, string? args = null)
    {
        try { Process.Start(new ProcessStartInfo(target, args ?? "") { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            if (e is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 }) return; // user said no
            Ui.Message(null, e.Message, AppPaths.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static void OpenWith(string file) => ShellOpen("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + file);

    public static void ShowInFolder(string file)
    {
        if (File.Exists(file)) ShellOpen("explorer.exe", $"/select,\"{file}\"");
        else if (Directory.Exists(Path.GetDirectoryName(file))) ShellOpen(Path.GetDirectoryName(file)!);
        else Ui.Message(null, L.T("The folder no longer exists."), AppPaths.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
