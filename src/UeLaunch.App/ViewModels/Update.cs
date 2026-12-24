using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

public sealed partial class UpdateViewModel(Shell shell) : ObservableObject
{
    private static string AppFolder => AppContext.BaseDirectory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(InstallLabel))]
    public partial UpdateInfo? Update { get; set; }

    [ObservableProperty] public partial string Status { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(InstallCommand))]
    [NotifyPropertyChangedFor(nameof(InstallLabel))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallLabel))]
    public partial int Percent { get; set; }

    public bool IsAvailable => Update is not null;
    public string InstallLabel => IsBusy && IsAvailable ? $"Downloading, {Percent}%" : $"Update to {Update?.Version}";
    private bool IsIdle => !IsBusy;

    /// <summary>Raised when the new version is in place and the app should make way for it.</summary>
    public event Action? RestartRequested;

    /// <summary>The check at startup. Stays silent when offline.</summary>
    public async Task CheckQuietlyAsync()
    {
        if (!shell.Settings.CheckForUpdates) return;
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (!IsBusy) await CheckAsync();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CheckAsync()
    {
        IsBusy = true;
        Status = "Checking";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var result = await new UpdateClient(http).CheckAsync(Version.Parse(BuildInfo.Version));
            Update = result.Update;
            Status = result.Update is { } update ? $"Version {update.Version} is available ({ByteSize.Format(update.Bytes)})."
                : result.HasReleases ? "You have the latest version." : "No releases have been published yet.";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
                                      or KeyNotFoundException or InvalidOperationException or IOException)
        {
            Status = "Could not check for updates. Try again later.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void ShowRelease() => shell.OpenExternal(Update?.PageUrl ?? UpdateClient.Repository);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task InstallAsync()
    {
        if (Update is not { } update) return;
        if (!UpdateInstaller.CanInstall(AppFolder))
        {
            ShowRelease(); // running from source
            return;
        }
        if (WorkIsRunning()) return;
        if (!await shell.ConfirmAsync($"Update to {update.Version}?",
                $"UE Launcher will download {ByteSize.Format(update.Bytes)} and restart. Your settings are kept.", "Update and restart")) return;

        IsBusy = true;
        Percent = 0;
        try
        {
            var staging = UpdateInstaller.StagingFolder(AppFolder);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            await new UpdateClient(http).DownloadAsync(update, staging, new Progress<CopyProgress>(p => Percent = (int)p.Percent));
            if (WorkIsRunning()) return; // started during the download
            await Task.Run(() => UpdateInstaller.Install(staging, AppFolder));
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppFolder, UpdateInstaller.AppFile),
                [SingleInstance.AfterUpdate, Environment.ProcessId.ToString()]) { UseShellExecute = false });
            RestartRequested?.Invoke();
        }
        catch (UnauthorizedAccessException)
        {
            shell.ShowError($"UE Launcher may not change its own folder, {AppFolder}. Move it to a folder you own, or install the new version by hand.");
        }
        catch (Exception e) { shell.ShowError("The update failed: " + e.Message); }
        finally { IsBusy = false; }
    }

    private bool WorkIsRunning()
    {
        if (!shell.IsWorking) return false;
        shell.ShowError("A project task is still running. Update when it has finished.");
        return true;
    }
}
