using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

/// <summary>A page that does work only while it is on screen.</summary>
public abstract class PageViewModel : ObservableObject
{
    public virtual void Enter() { }
    public virtual void Leave() { }
}

public sealed record ConfirmRequest(string Title, string Text, string Accept, bool IsDangerous, TaskCompletionSource<bool> Answer);

/// <summary>The main window's state: navigation, loaded engines and projects, and the size scan status.</summary>
public sealed partial class Shell : ObservableObject
{
    private readonly DispatcherTimer _scanTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly Dictionary<string, SizeScanJob> _sizeJobs = new(PathUtil.Comparer);

    public Shell(StateStore store)
    {
        Store = store;
        Scans = new SizeScanQueue { Gentle = Settings.GentleScanning };
        Projects = new ProjectsViewModel(this);
        EnginesPage = new EnginesViewModel(this);
        Tasks = new TasksViewModel(this);
        Vault = new VaultViewModel(this);
        SettingsPage = new SettingsViewModel(this);
        Palette = new PaletteViewModel(this);
        Updates = new UpdateViewModel(this);
        Page = Projects;

        _scanTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => ShowScanProgress());
        _scanTimer.Stop();
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => DismissToast());
        _toastTimer.Stop();
        Scans.Changed += job => Dispatcher.UIThread.Post(() => OnScanChanged(job));
        store.SaveFailed += e => Dispatcher.UIThread.Post(() => ShowError("Could not save settings: " + e.Message));
    }

    public StateStore Store { get; }
    public AppSettings Settings => Store.State.Settings;
    public SizeScanQueue Scans { get; }
    public List<EngineInstall> Engines { get; private set; } = [];

    public ProjectsViewModel Projects { get; }
    public EnginesViewModel EnginesPage { get; }
    public TasksViewModel Tasks { get; }
    public VaultViewModel Vault { get; }
    public SettingsViewModel SettingsPage { get; }
    public PaletteViewModel Palette { get; }
    public UpdateViewModel Updates { get; }

    /// <summary>True while a snapshot, cleanup or similar runs, on the open page or in the background.</summary>
    public bool IsWorking => Page is ProjectDetailsViewModel { IsBusy: true } || Projects.All.Any(p => p.BusyDetails is not null);

    [ObservableProperty] public partial PageViewModel Page { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string? ScanText { get; set; }
    [ObservableProperty] public partial string? Toast { get; set; }
    [ObservableProperty] public partial bool ToastIsError { get; set; }
    [ObservableProperty] public partial ConfirmRequest? Confirming { get; set; }

    public bool OnProjects => Page is ProjectsViewModel or ProjectDetailsViewModel;
    public bool OnEngines => Page == EnginesPage;
    public bool OnVault => Page == Vault;
    public bool OnTasks => Page == Tasks;
    public bool OnSettings => Page == SettingsPage;

    /// <summary>Raised when the app should close its window after a launch.</summary>
    public event Action? CloseRequested;

    partial void OnPageChanged(PageViewModel oldValue, PageViewModel newValue)
    {
        oldValue?.Leave();
        newValue.Enter();
        OnPropertyChanged(nameof(OnProjects));
        OnPropertyChanged(nameof(OnEngines));
        OnPropertyChanged(nameof(OnVault));
        OnPropertyChanged(nameof(OnTasks));
        OnPropertyChanged(nameof(OnSettings));
    }

    [RelayCommand]
    private void Navigate(string page) => Page = page switch
    {
        "engines" => EnginesPage,
        "vault" => Vault,
        "tasks" => Tasks,
        "settings" => SettingsPage,
        _ => Projects,
    };

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var manualEngines = Store.State.Engines.Where(e => e.Manual).Select(e => e.Path).ToList();
            var known = Store.State.Projects.Select(p => p.Path).ToList();
            var folders = Settings.ScanFolders.ToList();
            var (engines, projects) = await Task.Run(() => (EngineDiscovery.Find(manualEngines), ProjectDiscovery.Find(folders, known)));
            Engines = engines;
            EnginesPage.Load(engines);
            Projects.Load(projects);
            if (Settings.MeasureAutomatically) MeasureOutdated();
        }
        catch (Exception e) { ShowError("Refresh failed: " + e.Message); }
        finally { IsLoading = false; }
    }

    public EngineInstall? EngineFor(ProjectInfo project) => EngineDiscovery.Resolve(project.EngineAssociation, project.Directory, Engines);

    public void Measure(string directory, bool urgent = false) => Scans.Enqueue(directory, urgent);

    private void MeasureOutdated()
    {
        foreach (var item in Projects.All.Where(p => !p.IsHidden).OrderByDescending(p => p.LastOpenedUtc))
        {
            if (item.Size is null || item.Info.OpenedUtc > item.Size.ScannedAtUtc) Measure(item.Info.Directory);
        }
        foreach (var engine in EnginesPage.Items.Where(e => e.Size is null)) Measure(engine.Install.Root);
    }

    private void OnScanChanged(SizeScanJob job)
    {
        var project = Projects.All.FirstOrDefault(p => PathUtil.Same(p.Info.Directory, job.Directory));
        var engine = EnginesPage.Items.FirstOrDefault(e => PathUtil.Same(e.Install.Root, job.Directory));
        // Events arrive in order per job, but a finished job may be followed by a new one for the same folder.
        if (job.State is ScanState.Queued or ScanState.Running) _sizeJobs[job.Directory] = job;
        else if (_sizeJobs.GetValueOrDefault(job.Directory) == job) _sizeJobs.Remove(job.Directory);

        var active = _sizeJobs.ContainsKey(job.Directory);
        if (project is not null) project.IsMeasuring = active;
        if (engine is not null) engine.IsMeasuring = active;

        if (job is { State: ScanState.Done, Result: { } size })
        {
            if (project is not null)
            {
                Store.Project(project.Info.Path).Size = size;
                project.Size = size;
                Projects.OnSizeChanged();
                Store.Save();
            }
            else if (engine is not null)
            {
                Store.Engine(engine.Install.Root).Size = size;
                engine.Size = size;
                Store.Save();
            }
        }
        else if (job.State == ScanState.Failed) ShowError($"Could not measure {job.Directory}: {job.Error}");

        if (Scans.Running is null)
        {
            _scanTimer.Stop();
            ScanText = null;
            // Scanning hundreds of thousands of folders leaves garbage behind. Give it back to Windows right away.
            _ = Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true));
        }
        else if (!_scanTimer.IsEnabled)
        {
            _scanTimer.Start();
            ShowScanProgress();
        }
    }

    private void ShowScanProgress()
    {
        if (Scans.Running is not { } job) return;
        var waiting = Scans.Waiting;
        ScanText = $"Measuring {Path.GetFileName(job.Directory)}: {ByteSize.Format(job.Progress.Bytes)} in {job.Progress.Files:N0} files"
                   + (waiting > 0 ? $", {waiting} waiting" : "");
        var item = Projects.All.FirstOrDefault(p => PathUtil.Same(p.Info.Directory, job.Directory));
        item?.LiveBytes = job.Progress.Bytes;
        var engine = EnginesPage.Items.FirstOrDefault(e => PathUtil.Same(e.Install.Root, job.Directory));
        engine?.LiveBytes = job.Progress.Bytes;
    }

    [RelayCommand]
    private void CancelScans() => Scans.CancelAll();

    [RelayCommand]
    private void MeasureAll()
    {
        foreach (var item in Projects.All.Where(p => !p.IsHidden)) Measure(item.Info.Directory);
        foreach (var engine in EnginesPage.Items) Measure(engine.Install.Root);
    }

    public void Launch(ProjectItemViewModel project, LaunchProfile? profile = null)
    {
        if (EngineFor(project.Info) is not { } engine)
        {
            ShowError($"{project.Name} needs an engine that is not installed. Open the project's page to switch engine.");
            return;
        }
        if (!TryLaunch(engine, project.Info.Path, profile?.Arguments ?? "", project.Name)) return;
        var now = DateTime.UtcNow;
        Store.Project(project.Info.Path).LaunchedAtUtc = now;
        Store.Engine(engine.Root).LaunchedAtUtc = now;
        Store.Save();
        project.LaunchedAtUtc = now;
        Projects.ApplyFilter();
        if (Settings.CloseAfterLaunch) CloseRequested?.Invoke();
    }

    public void Launch(EngineItemViewModel engine)
    {
        if (!TryLaunch(engine.Install, null, "", engine.Title)) return;
        Store.Engine(engine.Install.Root).LaunchedAtUtc = engine.LaunchedAtUtc = DateTime.UtcNow;
        Store.Save();
        if (Settings.CloseAfterLaunch) CloseRequested?.Invoke();
    }

    private bool TryLaunch(EngineInstall engine, string? project, string arguments, string name)
    {
        try
        {
            Launcher.Open(engine, project, arguments);
            ShowMessage($"Starting {name}");
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ShowError($"Could not start {name}: {e.Message}");
            return false;
        }
    }

    /// <summary>Opens a folder, file or web address with the system's default app.</summary>
    public void OpenExternal(string target)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            ShowError($"Could not open {target}: {e.Message}");
        }
    }

    public Task<bool> ConfirmAsync(string title, string text, string accept, bool dangerous = false)
    {
        Confirming?.Answer.TrySetResult(false);
        var request = new ConfirmRequest(title, text, accept, dangerous, new TaskCompletionSource<bool>());
        Confirming = request;
        return request.Answer.Task;
    }

    [RelayCommand]
    public void AnswerConfirm(string answer)
    {
        var request = Confirming;
        Confirming = null;
        request?.Answer.TrySetResult(answer == "yes");
    }

    public void ShowMessage(string text) => ShowToast(text, false);
    public void ShowError(string text) => ShowToast(text, true);

    private void ShowToast(string text, bool error)
    {
        Toast = text;
        ToastIsError = error;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer.Stop();
        Toast = null;
    }
}
