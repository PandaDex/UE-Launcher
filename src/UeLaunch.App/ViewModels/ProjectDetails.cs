using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

public sealed record FolderShare(string Name, long Bytes, double Percent, string Category)
{
    public string SizeText => ByteSize.Format(Bytes);
    public string PercentText => Percent is > 0 and < 0.1 ? "< 0.1%" : $"{Percent:0.#}%";
}

public sealed partial class CleanTargetViewModel(CleanTarget target) : ObservableObject
{
    public CleanTarget Target { get; } = target;
    public string SizeText => ByteSize.Format(Target.Bytes);
    [ObservableProperty] public partial bool IsSelected { get; set; } = target.Recommended;
}

public sealed partial class PluginViewModel(ProjectDetailsViewModel owner, PluginInfo info) : ObservableObject
{
    public PluginInfo Info { get; } = info;
    public string Byline => string.Join("  ", new[] { Info.Version, Info.Author }.Where(s => s.Length > 0));
    [ObservableProperty] public partial bool IsEnabled { get; set; } = info.Enabled ?? true;
    partial void OnIsEnabledChanged(bool value) => owner.SetPlugin(this, value);
}

public sealed record LargeAsset(string Path, string SizeText);
public sealed record DuplicateRow(string Paths, string Text);
public sealed record AssetTypeRow(string Extension, string Text);

public enum ProjectTab { Overview, Cleanup, Assets, Plugins, Log, Git, Snapshots }

public sealed partial class ProjectDetailsViewModel : PageViewModel
{
    private readonly DispatcherTimer _logTimer;
    private readonly HashSet<ProjectTab> _loaded = [];
    private CancellationTokenSource _leaving = new();
    private CancellationTokenSource? _work;
    private List<LogLine> _logLines = [];
    private (string? Path, long Length) _logSeen;
    private bool _readingLog;

    public ProjectDetailsViewModel(Shell shell, ProjectItemViewModel item)
    {
        Shell = shell;
        Item = item;
        Engines = [.. shell.Engines.Where(e => e.Associations.Count > 0)];
        SelectedEngine = item.Engine;
        _logTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => _ = ReadLogAsync());
        _logTimer.Stop();
    }

    public Shell Shell { get; }
    public ProjectItemViewModel Item { get; }
    public ProjectInfo Info => Item.Info;
    public IReadOnlyList<EngineInstall> Engines { get; }
    public List<LaunchProfile> Profiles => [.. Shell.Store.State.Profiles];
    public string? Solution => new[] { ".sln", ".slnx" }.Select(e => Path.Combine(Info.Directory, Info.Name + e)).FirstOrDefault(File.Exists);
    public bool HasSolution => Solution is not null;
    public string SnapshotFolder => Snapshots.FolderFor(Info, Shell.Settings.SnapshotFolder);

    [ObservableProperty] public partial int TabIndex { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwitchEngineCommand))]
    public partial EngineInstall? SelectedEngine { get; set; }
    [ObservableProperty] public partial IReadOnlyList<HealthFinding> Findings { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<FolderShare> Folders { get; set; } = [];
    [ObservableProperty] public partial string? ScannedText { get; set; }

    /// <summary>What a long task is doing right now. While it is set, no other task can start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    public partial string? BusyText { get; set; }
    public bool IsBusy => BusyText is not null;

    [ObservableProperty] public partial IReadOnlyList<CleanTargetViewModel>? CleanTargets { get; set; }
    [ObservableProperty] public partial string? CleanSummary { get; set; }

    [ObservableProperty] public partial string? AssetSummary { get; set; }
    [ObservableProperty] public partial IReadOnlyList<LargeAsset> LargeAssets { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DuplicateRow> Duplicates { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<AssetTypeRow> AssetTypes { get; set; } = [];

    [ObservableProperty] public partial IReadOnlyList<PluginViewModel> Plugins { get; set; } = [];

    [ObservableProperty] public partial IReadOnlyList<LogLine> Log { get; set; } = [];
    [ObservableProperty] public partial string LogStatus { get; set; } = "";
    [ObservableProperty] public partial string LogSearch { get; set; } = "";
    [ObservableProperty] public partial bool OnlyProblems { get; set; }

    [ObservableProperty] public partial GitStatus? Git { get; set; }
    [ObservableProperty] public partial string? GitText { get; set; }
    [ObservableProperty] public partial bool CanInitGit { get; set; }

    [ObservableProperty] public partial IReadOnlyList<SnapshotInfo> SnapshotList { get; set; } = [];

    public override void Enter()
    {
        _leaving = new CancellationTokenSource();
        Item.PropertyChanged += OnItemChanged;
        ShowOverview();
        _ = LoadTabAsync();
    }

    public override void Leave()
    {
        Item.PropertyChanged -= OnItemChanged;
        _logTimer.Stop();
        _leaving.Cancel();
        Item.BusyDetails = IsBusy ? this : null;
    }

    private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Item.Size) or nameof(Item.Info)) ShowOverview();
    }

    partial void OnTabIndexChanged(int value) => _ = LoadTabAsync();
    partial void OnLogSearchChanged(string value) => FilterLog();
    partial void OnOnlyProblemsChanged(bool value) => FilterLog();

    /// <summary>Each tab does its work the first time it is shown.</summary>
    private async Task LoadTabAsync()
    {
        var tab = (ProjectTab)TabIndex;
        if (tab == ProjectTab.Log)
        {
            _logTimer.Start();
            await ReadLogAsync();
            return;
        }
        _logTimer.Stop();
        if (!_loaded.Add(tab)) return;
        try
        {
            switch (tab)
            {
                case ProjectTab.Cleanup: await FindCleanTargetsAsync(); break;
                case ProjectTab.Plugins:
                    var plugins = await Task.Run(() => PluginReader.ForProject(Info));
                    Plugins = [.. plugins.Select(p => new PluginViewModel(this, p))];
                    break;
                case ProjectTab.Git: await LoadGitAsync(); break;
                case ProjectTab.Snapshots: await LoadSnapshotsAsync(); break;
            }
        }
        catch (OperationCanceledException) { _loaded.Remove(tab); }
        catch (Exception e)
        {
            _loaded.Remove(tab);
            Shell.ShowError(e.Message);
        }
    }

    private async void ShowOverview()
    {
        var (info, engine, size) = (Info, Item.Engine, Item.Size);
        if (size is not null)
        {
            Folders =
            [
                .. size.Folders.OrderByDescending(f => f.Value).Take(14).Select(f => new FolderShare(
                    f.Key.Length == 0 ? "Files in the project root" : f.Key, f.Value,
                    size.TotalBytes == 0 ? 0 : f.Value * 100.0 / size.TotalBytes, Controls.SizeBar.CategoryOf(f.Key))),
            ];
            ScannedText = $"{size.FileCount:N0} files, measured {Services.TimeText.Relative(size.ScannedAtUtc)}"
                          + (size.UnreadableFolders > 0 ? $". {size.UnreadableFolders} folders could not be read, so the real size is larger." : "");
        }
        Findings = await Task.Run(() => ProjectHealth.Check(info, engine, size));
    }

    [RelayCommand] private void Back() => Shell.Page = Shell.Projects;
    [RelayCommand] private void LaunchWith(LaunchProfile profile) => Shell.Launch(Item, profile);
    [RelayCommand] private void CancelWork() => _work?.Cancel();

    [RelayCommand]
    private void OpenSolution()
    {
        if (Solution is { } solution) Shell.OpenExternal(solution);
    }

    private bool CanSwitchEngine => SelectedEngine is not null && SelectedEngine != Item.Engine;

    [RelayCommand(CanExecute = nameof(CanSwitchEngine))]
    private async Task SwitchEngineAsync()
    {
        if (SelectedEngine is not { } engine || engine == Item.Engine) return;
        var older = Item.Engine is { } current && Version.Parse(engine.Version) < Version.Parse(current.Version);
        var text = $"{Info.Name} will open with Unreal Engine {engine.Version}. "
                   + (older ? "Assets saved in a newer version will not load in an older one."
                       : "Assets you save there will no longer open in the previous version. Take a snapshot first if you are unsure.");
        if (!await Shell.ConfirmAsync("Switch engine?", text, "Switch engine"))
        {
            SelectedEngine = Item.Engine;
            return;
        }
        try
        {
            UprojectFile.SetEngine(Info.Path, engine.Associations.First());
            if (ProjectDiscovery.Read(Info.Path, Info.OpenedUtc) is { } updated) Item.Info = updated;
            SwitchEngineCommand.NotifyCanExecuteChanged();
            Shell.ShowMessage($"{Info.Name} now uses Unreal Engine {engine.Version}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            SelectedEngine = Item.Engine;
            Shell.ShowError("Could not change the .uproject file: " + e.Message);
        }
    }

    private async Task FindCleanTargetsAsync()
    {
        CleanSummary = "Measuring folders";
        var targets = await ProjectCleaner.FindAsync(Info, _leaving.Token);
        CleanTargets = [.. targets.Select(t => new CleanTargetViewModel(t))];
        CleanSummary = targets.Count == 0 ? "Nothing to clean." : null;
    }

    [RelayCommand]
    private async Task CleanAsync()
    {
        var chosen = CleanTargets?.Where(t => t.IsSelected).Select(t => t.Target).ToList() ?? [];
        if (chosen.Count == 0 || IsBusy) return;
        var names = string.Join(", ", chosen.Select(t => t.Folder));
        if (!await Shell.ConfirmAsync($"Delete {ByteSize.Format(chosen.Sum(t => t.Bytes))}?",
                $"These folders in {Info.Name} will be permanently deleted: {names}. Content, Source and Config are not affected.", "Delete", dangerous: true)) return;
        await RunAsync("Preparing", async _ =>
        {
            var result = await ProjectCleaner.CleanAsync(Info, chosen, new Progress<string>(SetBusy));
            if (result.Failures.Count > 0)
                Shell.ShowError($"Freed {ByteSize.Format(result.FreedBytes)}. {result.Failures.Count} items could not be deleted, for example {result.Failures[0]}");
            else Shell.ShowMessage($"Freed {ByteSize.Format(result.FreedBytes)}");
            await FindCleanTargetsAsync();
            Shell.Measure(Info.Directory, urgent: true);
        });
    }

    [RelayCommand]
    private Task AnalyzeAssetsAsync() => RunAsync("Listing files", async ct =>
    {
        var report = await AssetAnalyzer.AnalyzeAsync(Info.Directory, new Progress<string>(SetBusy), ct);
        var wasted = report.Duplicates.Sum(d => d.Wasted);
        AssetSummary = $"{report.Count:N0} files, {ByteSize.Format(report.Bytes)}. "
                       + (wasted > 0 ? $"{report.Duplicates.Count:N0} sets of identical files waste {ByteSize.Format(wasted)}." : "No identical files.");
        AssetTypes = [.. report.Groups.Take(8).Select(g => new AssetTypeRow(g.Extension, $"{g.Count:N0} files, {ByteSize.Format(g.Bytes)}"))];
        LargeAssets = [.. report.Largest.Select(a => new LargeAsset(a.RelativePath, ByteSize.Format(a.Bytes)))];
        Duplicates =
        [
            .. report.Duplicates.Take(200).Select(d => new DuplicateRow(
                string.Join("\n", d.Paths.Take(8)) + (d.Paths.Count > 8 ? $"\nand {d.Paths.Count - 8} more" : ""),
                $"{d.Paths.Count} × {ByteSize.Format(d.BytesEach)}")),
        ];
    });

    internal void SetPlugin(PluginViewModel plugin, bool enabled)
    {
        try
        {
            UprojectFile.SetPlugin(Info.Path, plugin.Info.Name, enabled);
            Shell.ShowMessage($"{plugin.Info.Title} {(enabled ? "enabled" : "disabled")}. Restart the editor to apply.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Shell.ShowError("Could not change the .uproject file: " + e.Message);
        }
    }

    private async Task ReadLogAsync()
    {
        if (_readingLog) return;
        _readingLog = true;
        try
        {
            var seen = _logSeen;
            var directory = Info.Directory;
            var (path, length, lines) = await Task.Run<(string?, long, List<LogLine>?)>(() =>
            {
                var latest = LogReader.Latest(directory);
                if (latest is null) return (null, 0L, null);
                var size = new FileInfo(latest).Length;
                return (latest, size, (latest, size) == seen ? null : LogReader.Tail(latest));
            });
            if (path is null) LogStatus = "No logs yet. They appear after the project has been opened.";
            else if (lines is not null)
            {
                _logSeen = (path, length);
                _logLines = lines;
                FilterLog();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogStatus = e.Message; }
        finally { _readingLog = false; }
    }

    private void FilterLog()
    {
        IEnumerable<LogLine> lines = _logLines;
        if (OnlyProblems) lines = lines.Where(l => l.Level != LogLevel.Normal);
        if (LogSearch.Length > 0) lines = lines.Where(l => l.Text.Contains(LogSearch, StringComparison.OrdinalIgnoreCase));
        Log = [.. lines];
        if (_logSeen.Path is null) return;
        LogStatus = $"{Path.GetFileName(_logSeen.Path)}, {ByteSize.Format(_logSeen.Length)}. "
                    + $"{_logLines.Count(l => l.Level == LogLevel.Error)} errors and {_logLines.Count(l => l.Level == LogLevel.Warning)} warnings in the last {_logLines.Count:N0} lines.";
    }

    [RelayCommand]
    private void OpenLog()
    {
        if (_logSeen.Path is { } path) Shell.OpenExternal(path);
    }

    [RelayCommand]
    private async Task LoadGitAsync()
    {
        CanInitGit = false;
        if (Core.Git.ReadBranch(Info.Directory) is null)
        {
            Git = null;
            GitText = "This project folder is not a Git repository.";
            CanInitGit = true;
            return;
        }
        GitText = "Reading status";
        try
        {
            Git = await Core.Git.StatusAsync(Info.Directory, _leaving.Token);
            GitText = $"On {Git.Branch}. "
                      + (Git.Changed + Git.Untracked == 0 ? "Everything is committed." : $"{Git.Changed} changed and {Git.Untracked} new files.")
                      + (Git.Upstream is null ? " Not linked to a remote branch."
                          : Git.Ahead + Git.Behind == 0 ? $" In step with {Git.Upstream}." : $" {Git.Ahead} ahead and {Git.Behind} behind {Git.Upstream}.");
        }
        catch (InvalidOperationException e) { GitText = e.Message; }
    }

    [RelayCommand]
    private async Task InitGitAsync()
    {
        if (!await Shell.ConfirmAsync("Set up Git?",
                "This creates a repository in the project folder, plus .gitignore and .gitattributes files for Unreal if they are missing. Assets use Git LFS. Nothing is committed.", "Set up Git")) return;
        await RunAsync("Setting up Git", async ct =>
        {
            await Core.Git.InitAsync(Info.Directory, ct);
            await LoadGitAsync();
        });
    }

    private async Task LoadSnapshotsAsync()
    {
        var folder = SnapshotFolder;
        SnapshotList = await Task.Run(() => Snapshots.List(folder));
    }

    [RelayCommand]
    private Task CreateSnapshotAsync() => RunAsync("Preparing snapshot", async ct =>
    {
        await Snapshots.CreateAsync(Info, SnapshotFolder, new Progress<CopyProgress>(p => SetBusy($"Saving snapshot, {p.Percent:0}% of {ByteSize.Format(p.Total)}")), ct);
        await LoadSnapshotsAsync();
        Shell.ShowMessage("Snapshot saved");
    });

    [RelayCommand]
    private async Task RestoreSnapshotAsync(SnapshotInfo snapshot)
    {
        var parent = Path.GetDirectoryName(Info.Directory)!;
        var target = Path.Combine(parent, $"{Path.GetFileName(Info.Directory)} restored {snapshot.CreatedAt:yyyy-MM-dd HH.mm.ss}");
        if (!await Shell.ConfirmAsync("Restore snapshot?", $"It will be unpacked as a separate project into {target}. The current project stays as it is.", "Restore")) return;
        await RunAsync("Preparing", async ct =>
        {
            await Snapshots.RestoreAsync(snapshot.Path, target, new Progress<CopyProgress>(p => SetBusy($"Restoring, {p.Percent:0}% of {ByteSize.Format(p.Total)}")), ct);
            Shell.Store.Project(Path.Combine(target, Path.GetFileName(Info.Path)));
            Shell.Store.Save();
            await Shell.RefreshAsync();
            Shell.ShowMessage("Restored to " + target);
        });
    }

    [RelayCommand]
    private async Task DeleteSnapshotAsync(SnapshotInfo snapshot)
    {
        if (!await Shell.ConfirmAsync("Delete snapshot?", $"{Path.GetFileName(snapshot.Path)} ({ByteSize.Format(snapshot.Bytes)}) will be permanently deleted.", "Delete", dangerous: true)) return;
        await RunAsync("Deleting", async _ =>
        {
            await Task.Run(() => File.Delete(snapshot.Path));
            await LoadSnapshotsAsync();
        });
    }

    private void SetBusy(string text)
    {
        if (IsBusy) BusyText = text; // progress can arrive just after the task ended
    }

    /// <summary>Runs one long task at a time. It continues if the user opens another page, and can be cancelled.</summary>
    private async Task RunAsync(string text, Func<CancellationToken, Task> action)
    {
        if (IsBusy) return;
        BusyText = text;
        using var work = _work = new CancellationTokenSource();
        try { await action(work.Token); }
        catch (OperationCanceledException) { Shell.ShowMessage("Cancelled"); }
        catch (Exception e) { Shell.ShowError(e.Message); }
        finally
        {
            _work = null;
            BusyText = null;
            Item.BusyDetails = null;
        }
    }
}
