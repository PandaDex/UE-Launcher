using Avalonia;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        SingleInstance.WaitForOldVersion(args);
        if (!SingleInstance.TryClaim()) return 0;
        // UELAUNCH_DATA lets tests and portable installs keep their own settings.
        App.Store = new StateStore(Environment.GetEnvironmentVariable("UELAUNCH_DATA") ?? StateStore.DefaultDirectory);
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // The graphics driver alone takes about 85 MB, and this window is mostly still. So the CPU draws it by default.
        if (!App.Store.State.Settings.UseGraphicsCard)
            builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder.StartWithClassicDesktopLifetime(args);
    }
}
