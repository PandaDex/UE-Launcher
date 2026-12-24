using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeLaunch.App.Controls;
using UeLaunch.App.Services;
using UeLaunch.App.ViewModels;
using UeLaunch.App.Views;
using UeLaunch.Core;
using UeLaunch.Tests;
using Xunit.Abstractions;

namespace UeLaunch.UiTests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class UiTests(ITestOutputHelper output) : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private (Shell, MainWindow) Start(AppSettings? settings = null)
    {
        var store = new StateStore(_temp.At("data"));
        if (settings is not null) store.State.Settings = settings;
        Themes.Apply(store.State.Settings.Theme, store.State.Settings.Accent);
        var shell = new Shell(store);
        var window = new MainWindow { DataContext = shell };
        window.Show();
        return (shell, window);
    }

    private static async Task Until(Func<bool> done, int seconds = 30)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, "timed out");
            await Task.Delay(20);
        }
        await Task.Delay(60);
    }

    private ProjectInfo Info(int i) => new()
    {
        Path = _temp.At($"P{i}/P{i}.uproject"), Name = "P" + i, EngineAssociation = "0.1", HasSource = false,
        CreatedUtc = DateTime.UtcNow, OpenedUtc = DateTime.UtcNow.AddMinutes(-i), Thumbnail = null, Branch = null,
    };

    [Fact]
    public Task Only_visible_cards_exist_for_a_thousand_projects() => Session.Dispatch(async () =>
    {
        var (shell, window) = Start();
        shell.Projects.Load([.. Enumerable.Range(0, 1000).Select(Info)]);
        await Task.Delay(200);
        window.CaptureRenderedFrame();
        Assert.InRange(window.GetVisualDescendants().OfType<Thumbnail>().Count(), 4, 60);
        shell.Projects.Search = "P999";
        Assert.Single(shell.Projects.Rows);
        window.Close();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Palette_and_confirm_dialog_work_from_the_keyboard() => Session.Dispatch(async () =>
    {
        var (shell, window) = Start();
        window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        await Task.Delay(100);
        Assert.True(shell.Palette.IsOpen);
        window.KeyTextInput("tasks");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Same(shell.Tasks, shell.Page);
        Assert.False(shell.Palette.IsOpen);
        var answer = shell.ConfirmAsync("Delete?", "Text", "Delete", true);
        await Task.Delay(100);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.False(await answer);
        window.Close();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Hovering_the_size_bar_explains_the_colour_under_the_mouse() => Session.Dispatch(async () =>
    {
        var (shell, window) = Start();
        shell.Projects.Load([Info(0)]);
        const long gb = 1L << 30;
        shell.Projects.All[0].Size = new SizeSnapshot
        {
            TotalBytes = 100 * gb, ScannedAtUtc = DateTime.UtcNow,
            Folders = new() { ["Content"] = 50 * gb, ["Intermediate"] = 30 * gb, ["Saved"] = 20 * gb - 1000, ["Source"] = 1000 },
        };
        await Task.Delay(200);
        window.CaptureRenderedFrame();
        var bar = window.GetVisualDescendants().OfType<SizeBar>().First();
        string? TipAt(double x)
        {
            window.MouseMove(bar.TranslatePoint(new Point(x, 1), window)!.Value); // the edge of the hover area, above the bar
            return ToolTip.GetTip(bar) as string;
        }
        Assert.Equal("Content: 50.0 GB (50%)", TipAt(bar.Bounds.Width / 4));
        Assert.StartsWith("Code, plugins and config: 1000 B (< 0.1%)\nSource", TipAt(bar.Bounds.Width / 2 - 2));
        Assert.Equal("Generated files: 50.0 GB (50%)\nIntermediate  30.0 GB\nSaved  20.0 GB", TipAt(bar.Bounds.Width - 5));
        await Task.Delay(500);
        Assert.True(ToolTip.GetIsOpen(bar));
        if (Environment.GetEnvironmentVariable("UELAUNCH_SHOTS") is { } folder)
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "8-hover.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.MouseMove(new Point(5, 5));
        Assert.Null(ToolTip.GetTip(bar));
        window.Close();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task Update_button_appears_only_when_there_is_an_update() => Session.Dispatch(async () =>
    {
        var (shell, window) = Start();
        Button[] Buttons() => [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content as string == "Update to 9.8.7")];
        Assert.Empty(Buttons());
        shell.Updates.Update = new UpdateInfo(new Version(9, 8, 7), UpdateClient.Repository, "", 17_000_000, "");
        shell.Updates.Status = "Version 9.8.7 is available (16.2 MB).";
        await Task.Delay(100);
        Assert.Single(Buttons());
        shell.Page = shell.SettingsPage;
        await Task.Delay(200);
        window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Extent.Height > 700).ScrollToEnd();
        await Task.Delay(200);
        if (Environment.GetEnvironmentVariable("UELAUNCH_SHOTS") is { } folder)
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "8-update.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        window.Close();
        return true;
    }, CancellationToken.None);

    [Theory]
    [InlineData("Graphite", "#2D8CFF", "Launchpad", "")]
    [InlineData("Warm", "#8B6CF0", "Launchpad", "#8B6CF0")]
    [InlineData("Unlit", "#2D8CFF", "Unlit", "#2D8CFF")]
    public void Old_theme_settings_are_upgraded(string theme, string accent, string newTheme, string newAccent)
    {
        var settings = new AppSettings { Theme = theme, Accent = accent };
        Themes.Upgrade(settings);
        Assert.Equal((newTheme, newAccent), (settings.Theme, settings.Accent));
    }

    [Fact]
    public Task Theme_accent_and_scale_apply_and_are_saved() => Session.Dispatch(async () =>
    {
        var (shell, window) = Start();
        shell.Page = shell.SettingsPage;
        shell.SettingsPage.Theme = Themes.Find("Blueprint");
        shell.SettingsPage.Accent = "#7DB84A";
        shell.SettingsPage.ScaleIndex = 4;
        await Task.Delay(200);
        Assert.Equal(Avalonia.Media.Color.Parse("#0B1B33"), ((Avalonia.Media.ISolidColorBrush)window.Background!).Color);
        Assert.Equal(1.25, window.GetVisualDescendants().OfType<LayoutTransformControl>().First().LayoutTransform!.Value.M11);
        shell.Store.SaveNow();
        var saved = new StateStore(_temp.At("data")).State.Settings;
        Assert.Equal(("Blueprint", "#7DB84A", 1.25), (saved.Theme, saved.Accent, saved.UiScale));
        if (Environment.GetEnvironmentVariable("UELAUNCH_SHOTS") is { } folder)
        {
            shell.SettingsPage.ScaleIndex = 2;
            shell.SettingsPage.ResetAccentCommand.Execute(null);
            foreach (var theme in Themes.All)
            {
                shell.SettingsPage.Theme = theme;
                await Task.Delay(100);
                window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Extent.Height > 700).ScrollToEnd();
                await Task.Delay(200);
                window.CaptureRenderedFrame()!.Save(Path.Combine(folder, $"7-{theme.Name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        window.Close();
        return true;
    }, CancellationToken.None);

    /// <summary>
    /// Renders each page with this computer's projects. Set UELAUNCH_SHOTS to an output folder to run it.
    /// Nothing in the projects is changed: only pages that read are opened.
    /// </summary>
    [Fact]
    public Task Screenshots_and_responsiveness() => Session.Dispatch(async () =>
    {
        if (Environment.GetEnvironmentVariable("UELAUNCH_SHOTS") is not { } folder) return true;
        Directory.CreateDirectory(folder);
        var (shell, window) = Start();
        async Task Shot(string name)
        {
            await Task.Delay(350);
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }

        // How late does the UI thread answer while real folders are being measured?
        double worst = 0;
        var last = Stopwatch.GetTimestamp();
        var beat = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.Input, (_, _) =>
        {
            worst = Math.Max(worst, Stopwatch.GetElapsedTime(last).TotalMilliseconds);
            last = Stopwatch.GetTimestamp();
        });
        await shell.RefreshAsync();
        await Task.Delay(500); // first layout is not part of the measurement
        worst = 0;
        last = Stopwatch.GetTimestamp();
        window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "0-scanning.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        last = Stopwatch.GetTimestamp();
        worst = 0;
        await Until(() => shell.Scans.Running is null, 90);
        beat.Stop();
        output.WriteLine($"longest UI gap while scanning: {worst:0} ms");

        await Shot("1-projects");
        shell.Projects.IsList = true;
        await Shot("2-list");
        shell.Projects.IsList = false;
        var project = shell.Projects.All.MaxBy(p => p.Size?.TotalBytes ?? 0)!;
        project.OpenCommand.Execute(null);
        var details = (ProjectDetailsViewModel)shell.Page;
        await Shot("3-overview");
        foreach (var tab in new[] { ProjectTab.Cleanup, ProjectTab.Plugins, ProjectTab.Log, ProjectTab.Git, ProjectTab.Snapshots })
        {
            details.TabIndex = (int)tab;
            if (tab == ProjectTab.Cleanup) await Until(() => details.CleanTargets is not null, 60);
            await Task.Delay(700);
            await Shot("4-" + tab);
        }
        foreach (var page in new[] { "engines", "vault", "tasks", "settings" })
        {
            shell.NavigateCommand.Execute(page);
            await Task.Delay(500);
            await Shot("5-" + page);
        }
        shell.Palette.Toggle();
        await Shot("6-palette");
        shell.Palette.Toggle();
        shell.SettingsPage.Theme = Themes.Find("Daylight");
        shell.Page = shell.Projects;
        await Shot("9-daylight-projects");
        project.OpenCommand.Execute(null);
        await Shot("9-daylight-overview");
        window.Close();
        return true;
    }, CancellationToken.None);
}
