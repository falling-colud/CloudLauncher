using System.Diagnostics;
using CloudLauncher.Services;

namespace CloudLauncher;

/// <summary>Updates are offered in the window, so a version whose window does not open could not be replaced from inside. Every start
/// leaves a mark until its window has been up for a moment; a start that finds one looks for a newer version before it opens a window.</summary>
internal static class StartGuard
{
    private static string Mark => Path.Combine(AppSettings.DataRootPath, "start-pending");

    /// <summary>True when a newer version was put in and is starting in place of this one.</summary>
    public static bool Replaced()
    {
        try
        {
            if (!File.Exists(Mark) || File.ReadAllText(Mark) != AppVersion.CurrentString) return false;
            AppLog.Log("app", "The last start did not get as far as its window; looking for a newer version first.");
            // In a process of its own: the services may not touch the UI thread before the window system is set up.
            using var update = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--update") { UseShellExecute = false });
            if (update is null || !update.WaitForExit(TimeSpan.FromMinutes(10)) || update.ExitCode != 0) return false;
            LinuxUpdater.StartAgain(Environment.ProcessPath!);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.LogError("app", ex);
            return false;
        }
    }

    public static void Begin()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataRootPath);
            File.WriteAllText(Mark, AppVersion.CurrentString);
        }
        catch (Exception ex) { AppLog.LogError("app", ex); }
    }

    public static void WindowIsUp()
    {
        try { File.Delete(Mark); }
        catch (Exception ex) { AppLog.LogError("app", ex); }
    }
}
