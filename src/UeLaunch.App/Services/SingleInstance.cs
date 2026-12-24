namespace UeLaunch.App.Services;

/// <summary>Two copies would overwrite each other's saved state, so a second start brings the first window forward instead.</summary>
public static class SingleInstance
{
    public const string AfterUpdate = "--after-update";
    private static EventWaitHandle? _signal;
    private static Mutex? _running; // the installer looks for this name, see installer.iss

    /// <summary>After an update the old version starts the new one, then saves its state and exits. This waits for that.</summary>
    public static void WaitForOldVersion(string[] args)
    {
        if (args is not [AfterUpdate, var id] || !int.TryParse(id, out var processId)) return;
        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(processId);
            old.WaitForExit(TimeSpan.FromSeconds(20));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // already gone
    }

    public static bool TryClaim()
    {
        _running ??= new Mutex(false, "UELauncherIsRunning");
        if (!OperatingSystem.IsWindows()) return true; // named events exist only on Windows
        // A separate data folder is a separate instance.
        var data = Environment.GetEnvironmentVariable("UELAUNCH_DATA") ?? "";
        var name = @"Local\UeLaunch-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(data))[^Math.Min(80, data.Length * 2)..];
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, name, out var isFirst);
        if (!isFirst) _signal.Set();
        return isFirst;
    }

    public static void OnActivate(Action action)
    {
        if (_signal is not null) ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => action(), null, Timeout.Infinite, executeOnlyOnce: false);
    }
}
