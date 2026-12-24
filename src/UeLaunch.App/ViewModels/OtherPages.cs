using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

public sealed record ProcessRow(UnrealProcess Process)
{
    public string Memory => ByteSize.Format(Process.MemoryBytes);
    public string Project => Process.Project is { } path ? Path.GetFileNameWithoutExtension(path) : "";
    public string Started => Process.StartedAt is { } time ? "Started " + TimeText.Relative(time.ToUniversalTime()) : "";
}

public sealed partial class TasksViewModel : PageViewModel
{
    private readonly Shell _shell;
    private readonly DispatcherTimer _timer;
    private bool _reading;

    public TasksViewModel(Shell shell)
    {
        _shell = shell;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = ReadAsync());
        _timer.Stop();
    }

    [ObservableProperty] public partial IReadOnlyList<ProcessRow> Items { get; set; } = [];
    [ObservableProperty] public partial string Summary { get; set; } = "";

    public override void Enter()
    {
        _timer.Start();
        _ = ReadAsync();
    }

    public override void Leave() => _timer.Stop();

    private async Task ReadAsync()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var list = await Task.Run(UnrealProcesses.List);
            Items = [.. list.OrderBy(p => p.Kind != "Editor").ThenByDescending(p => p.MemoryBytes).Select(p => new ProcessRow(p))];
            Summary = list.Count == 0 ? "No Unreal processes are running."
                : $"{(list.Count == 1 ? "1 process" : list.Count + " processes")} using {ByteSize.Format(list.Sum(p => p.MemoryBytes))} of memory";
        }
        catch (Exception e) { Summary = "Could not list processes: " + e.Message; }
        finally { _reading = false; }
    }

    [RelayCommand]
    private async Task EndAsync(ProcessRow row)
    {
        var warning = row.Process.Kind == "Editor" ? " Unsaved changes will be lost." : "";
        if (!await _shell.ConfirmAsync($"End {row.Process.Name}?", $"The process will stop immediately.{warning}", "End process", dangerous: true)) return;
        try { await Task.Run(() => UnrealProcesses.Kill(row.Process)); }
        catch (Exception e) { _shell.ShowError($"Could not end {row.Process.Name}: {e.Message}"); }
        await ReadAsync();
    }
}

public sealed partial class VaultViewModel(Shell shell) : PageViewModel
{
    private List<VaultItem> _all = [];

    public string Folder => shell.Settings.VaultFolder ?? FabVault.DefaultFolder;
    public string[] Types { get; } = ["All types", "Content pack", "Plugin", "Project"];
    [ObservableProperty] public partial IReadOnlyList<VaultItem> Items { get; set; } = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string Type { get; set; } = "All types";
    [ObservableProperty] public partial string Summary { get; set; } = "";

    partial void OnSearchChanged(string value) => Filter();
    partial void OnTypeChanged(string value) => Filter();

    public override async void Enter()
    {
        var folder = Folder;
        _all = await Task.Run(() => FabVault.Find(folder));
        Filter();
    }

    // Read again on the next visit; no need to hold it meanwhile.
    public override void Leave() => (_all, Items) = ([], []);

    private void Filter()
    {
        Items =
        [
            .. _all.Where(i => (Type == Types[0] || i.Type == Type)
                               && (i.Title.Contains(Search, StringComparison.OrdinalIgnoreCase) || i.Category.Contains(Search, StringComparison.OrdinalIgnoreCase))),
        ];
        Summary = _all.Count == 0 ? $"No downloaded assets in {Folder}" : $"{Items.Count} of {_all.Count} downloaded assets";
    }

    public void SetFolder(string folder)
    {
        shell.Settings.VaultFolder = folder;
        shell.Store.Save();
        Enter();
    }

    [RelayCommand] private void ShowFolder(VaultItem item) => shell.OpenExternal(item.Directory);

    [RelayCommand]
    private void OpenFab(VaultItem item)
    {
        if (item.Url is { } url) shell.OpenExternal(url);
    }
}

public sealed partial class ProfileViewModel(SettingsViewModel owner, LaunchProfile profile) : ObservableObject
{
    public LaunchProfile Profile { get; } = profile;
    [ObservableProperty] public partial string Name { get; set; } = profile.Name;
    [ObservableProperty] public partial string Arguments { get; set; } = profile.Arguments;

    partial void OnNameChanged(string value)
    {
        Profile.Name = value;
        owner.Shell.Store.Save();
    }

    partial void OnArgumentsChanged(string value)
    {
        Profile.Arguments = value;
        owner.Shell.Store.Save();
    }
}

public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(Shell shell)
    {
        Shell = shell;
        ScanFolders = new(shell.Settings.ScanFolders);
        Profiles = new(shell.Store.State.Profiles.Select(p => new ProfileViewModel(this, p)));
    }

    public Shell Shell { get; }
    private AppSettings S => Shell.Settings;

    public ObservableCollection<string> ScanFolders { get; }
    public ObservableCollection<ProfileViewModel> Profiles { get; }
    public IReadOnlyList<Theme> AllThemes => Themes.All;
    public IReadOnlyList<string> Accents => Themes.Accents;
    public string SnapshotFolderText => S.SnapshotFolder ?? "Next to each project, in \"UE Launcher Snapshots\"";

    public bool MeasureAutomatically { get => S.MeasureAutomatically; set => Set(() => S.MeasureAutomatically = value); }
    public bool CloseAfterLaunch { get => S.CloseAfterLaunch; set => Set(() => S.CloseAfterLaunch = value); }
    public bool CheckForUpdates { get => S.CheckForUpdates; set => Set(() => S.CheckForUpdates = value); }
    public bool UseGraphicsCard { get => S.UseGraphicsCard; set => Set(() => S.UseGraphicsCard = value); }
    public bool GentleScanning { get => S.GentleScanning; set => Set(() => S.GentleScanning = Shell.Scans.Gentle = value); }

    public Theme? Theme
    {
        get => Themes.Find(S.Theme);
        set { if (value is not null) ApplyTheme(value.Name, S.Accent); }
    }

    /// <summary>Null while the theme's own accent is used.</summary>
    public string? Accent
    {
        get => Accents.Contains(S.Accent) ? S.Accent : null;
        set { if (value is not null) ApplyTheme(S.Theme, value); }
    }
    public bool HasOwnAccent => S.Accent.Length > 0;

    [RelayCommand] private void ResetAccent() => ApplyTheme(S.Theme, "");

    private void ApplyTheme(string theme, string accent)
    {
        if (theme == S.Theme && accent == S.Accent) return;
        Set(() => (S.Theme, S.Accent) = (theme, accent));
        Themes.Apply(theme, accent);
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(Accent));
        OnPropertyChanged(nameof(HasOwnAccent));
    }

    private static readonly double[] Scales = [0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75];
    public string[] ScaleNames { get; } = [.. Scales.Select(s => $"{s * 100:0}%")];
    public double UiScale => Math.Clamp(S.UiScale, Scales[0], Scales[^1]);

    public int ScaleIndex
    {
        get => Array.IndexOf(Scales, UiScale);
        set
        {
            if (value < 0) return;
            Set(() => S.UiScale = Scales[value]);
            OnPropertyChanged(nameof(UiScale));
        }
    }

    private void Set(Action change)
    {
        change();
        Shell.Store.Save();
    }

    public override void Enter()
    {
        ScanFolders.Clear();
        foreach (var folder in S.ScanFolders) ScanFolders.Add(folder);
    }

    public void AddScanFolder(string folder)
    {
        folder = PathUtil.Normalize(folder);
        if (ScanFolders.Contains(folder, PathUtil.Comparer)) return;
        ScanFolders.Add(folder);
        Set(() => S.ScanFolders.Add(folder));
        _ = Shell.RefreshAsync();
    }

    [RelayCommand]
    private void RemoveScanFolder(string folder)
    {
        ScanFolders.Remove(folder);
        Set(() => S.ScanFolders.Remove(folder));
        _ = Shell.RefreshAsync();
    }

    public void SetSnapshotFolder(string? folder)
    {
        Set(() => S.SnapshotFolder = folder);
        OnPropertyChanged(nameof(SnapshotFolderText));
    }

    [RelayCommand] private void ResetSnapshotFolder() => SetSnapshotFolder(null);

    [RelayCommand]
    private void AddProfile()
    {
        var profile = new LaunchProfile { Name = "New profile" };
        Set(() => Shell.Store.State.Profiles.Add(profile));
        Profiles.Add(new ProfileViewModel(this, profile));
    }

    [RelayCommand]
    private void RemoveProfile(ProfileViewModel profile)
    {
        Set(() => Shell.Store.State.Profiles.Remove(profile.Profile));
        Profiles.Remove(profile);
    }
}

public sealed record PaletteItem(string Title, string Hint, Action Run);

public sealed partial class PaletteViewModel(Shell shell) : ObservableObject
{
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PaletteItem> Items { get; set; } = [];
    [ObservableProperty] public partial int Selected { get; set; }

    partial void OnQueryChanged(string value) => Filter();

    [RelayCommand]
    public void Toggle()
    {
        IsOpen = !IsOpen;
        Query = "";
        if (IsOpen) Filter();
        else Items = [];
    }

    public void Move(int by)
    {
        if (Items.Count > 0) Selected = (Selected + by + Items.Count) % Items.Count;
    }

    [RelayCommand]
    public void RunSelected()
    {
        if (Selected < 0 || Selected >= Items.Count) return;
        var item = Items[Selected];
        Toggle();
        item.Run();
    }

    private void Filter()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items = [.. Everything().Where(i => words.All(w => i.Title.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(12)];
        Selected = -1; // the list drops its selection when the items change, so force an update
        Selected = 0;
    }

    private IEnumerable<PaletteItem> Everything()
    {
        foreach (var project in shell.Projects.All.Where(p => !p.IsHidden).OrderByDescending(p => p.LastOpenedUtc))
        {
            yield return new($"Launch {project.Name}", project.EngineLabel, () => shell.Launch(project));
            if (Query.Length > 0) yield return new($"Details of {project.Name}", project.Info.Directory, () => project.OpenCommand.Execute(null));
        }
        foreach (var engine in shell.EnginesPage.Items.Where(e => e.CanLaunch))
            yield return new($"Launch {engine.Title}", engine.Install.Root, () => shell.Launch(engine));
        foreach (var (title, page) in new[] { ("Projects", "projects"), ("Engines", "engines"), ("Fab vault", "vault"), ("Tasks", "tasks"), ("Settings", "settings") })
            yield return new($"Go to {title}", "", () => shell.NavigateCommand.Execute(page));
        yield return new("Refresh projects and engines", "", () => shell.RefreshCommand.Execute(null));
        yield return new("Measure all sizes again", "", () => shell.MeasureAllCommand.Execute(null));
    }
}
