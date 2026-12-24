using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using UeLaunch.App.Services;
using UeLaunch.App.ViewModels;
using UeLaunch.App.Views;
using UeLaunch.Core;

namespace UeLaunch.App;

public sealed class App : Application
{
    /// <summary>Loaded before the app starts, because it decides how the window is drawn.</summary>
    internal static StateStore? Store { get; set; }

    public override void Initialize()
    {
        // The interface is in English, so numbers use one matching format instead of a mix.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var store = Store!;
            Themes.Upgrade(store.State.Settings);
            Themes.Apply(store.State.Settings.Theme, store.State.Settings.Accent);
            var shell = new Shell(store);
            var window = new MainWindow { DataContext = shell };
            shell.CloseRequested += window.Close;
            shell.Updates.RestartRequested += window.Close;
            SingleInstance.OnActivate(() => Dispatcher.UIThread.Post(window.BringForward));
            desktop.MainWindow = window;
            desktop.Exit += (_, _) =>
            {
                shell.Scans.CancelAll();
                store.SaveNow();
            };
            _ = shell.RefreshAsync();
            _ = Task.Run(() =>
            {
                UpdateInstaller.CleanUp(AppContext.BaseDirectory);
                UpdateInstaller.StoreInstallation(AppContext.BaseDirectory, BuildInfo.Version);
            });
            _ = shell.Updates.CheckQuietlyAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
