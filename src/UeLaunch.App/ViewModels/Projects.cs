using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

public sealed partial class ProjectItemViewModel(Shell shell, ProjectInfo info) : ObservableObject
{
    public Shell Shell { get; } = shell;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenedText), nameof(EngineLabel), nameof(EngineMissing), nameof(EngineTip))]
    public partial ProjectInfo Info { get; set; } = info;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial SizeSnapshot? Size { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial bool IsMeasuring { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    public partial long LiveBytes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenedText))]
    public partial DateTime? LaunchedAtUtc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteLabel))]
    public partial bool IsFavorite { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HiddenLabel))]
    public partial bool IsHidden { get; set; }

    public string Name => Info.Name;
    public DateTime? LastOpenedUtc => LaunchedAtUtc > Info.OpenedUtc || Info.OpenedUtc is null ? LaunchedAtUtc : Info.OpenedUtc;
    public string OpenedText => LastOpenedUtc is { } time ? "Opened " + TimeText.Relative(time) : "Never opened";
    public string FavoriteLabel => IsFavorite ? "Remove from favorites" : "Add to favorites";
    public string HiddenLabel => IsHidden ? "Show in the list" : "Hide from the list";

    public EngineInstall? Engine => Shell.EngineFor(Info);
    public bool EngineMissing => Engine is null;
    public string EngineLabel => Engine is { } engine
        ? "UE " + engine.ShortVersion + (engine.IsSourceBuild ? " source" : "")
        : Info.EngineAssociation.Length is > 0 and < 12 ? "UE " + Info.EngineAssociation : "Unknown engine";
    public string EngineTip => Engine is { } engine ? engine.Root : "This engine is not installed";

    /// <summary>The last known size stays visible while a new scan runs.</summary>
    public string SizeText => IsMeasuring && Size is null
        ? LiveBytes > 0 ? ByteSize.Format(LiveBytes) + "…" : "Waiting"
        : Size is null ? "Not measured" : ByteSize.Format(Size.TotalBytes);

    /// <summary>Kept only while its page runs a long task, so coming back shows the progress.</summary>
    internal ProjectDetailsViewModel? BusyDetails { get; set; }

    [RelayCommand] private void Open() => Shell.Page = BusyDetails ?? new ProjectDetailsViewModel(Shell, this);
    [RelayCommand] private void Launch() => Shell.Launch(this);
    [RelayCommand] private void Measure() => Shell.Measure(Info.Directory, urgent: true);
    [RelayCommand] private void ShowFolder() => Shell.OpenExternal(Info.Directory);

    [RelayCommand]
    private void ToggleFavorite()
    {
        Shell.Store.Project(Info.Path).Favorite = IsFavorite = !IsFavorite;
        Shell.Store.Save();
        Shell.Projects.ApplyFilter();
    }

    [RelayCommand]
    private void ToggleHidden()
    {
        Shell.Store.Project(Info.Path).Hidden = IsHidden = !IsHidden;
        Shell.Store.Save();
        Shell.Projects.ApplyFilter();
    }

    public void EngineChanged()
    {
        OnPropertyChanged(nameof(EngineLabel));
        OnPropertyChanged(nameof(EngineMissing));
        OnPropertyChanged(nameof(EngineTip));
    }
}

/// <summary>One visual row. Rows are what the list virtualizes, so only cards on screen exist.</summary>
public sealed record ProjectRow(IReadOnlyList<ProjectItemViewModel> Items, int Columns);

public sealed partial class ProjectsViewModel : PageViewModel
{
    public const string AnyEngine = "All engines";
    private readonly Shell _shell;
    private List<ProjectItemViewModel> _visible = [];
    private int _columns = 3;
    private bool _loaded;

    public ProjectsViewModel(Shell shell)
    {
        _shell = shell;
        IsList = shell.Settings.ListView;
        Sort = Sorts.Contains(shell.Settings.Sort) ? shell.Settings.Sort : Sorts[0];
    }

    public Shell Shell => _shell;
    public List<ProjectItemViewModel> All { get; private set; } = [];
    public string[] Sorts { get; } = ["Opened", "Name", "Size", "Created", "Engine"];
    public string[] Tabs { get; } = ["All", "Favorites", "Recent", "Hidden"];

    [ObservableProperty] public partial IReadOnlyList<ProjectRow> Rows { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ProjectItemViewModel> ListItems { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> EngineFilters { get; set; } = [AnyEngine];
    [ObservableProperty] public partial string? EngineFilter { get; set; } = AnyEngine;
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial string Sort { get; set; }
    [ObservableProperty] public partial string Tab { get; set; } = "All";
    [ObservableProperty] public partial bool IsList { get; set; }
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string? EmptyText { get; set; }

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnTabChanged(string value) => ApplyFilter();
    partial void OnEngineFilterChanged(string? value) => ApplyFilter();

    partial void OnSortChanged(string value)
    {
        _shell.Settings.Sort = value;
        _shell.Store.Save();
        ApplyFilter();
    }

    partial void OnIsListChanged(bool value)
    {
        _shell.Settings.ListView = value;
        _shell.Store.Save();
        BuildRows();
    }

    public void SetColumns(int columns)
    {
        if (columns == _columns) return;
        _columns = columns;
        BuildRows();
    }

    public void Load(List<ProjectInfo> projects)
    {
        var existing = All.ToDictionary(p => p.Info.Path, PathUtil.Comparer);
        var records = _shell.Store.State.Projects.ToDictionary(p => p.Path, PathUtil.Comparer);
        var items = new List<ProjectItemViewModel>(projects.Count);
        foreach (var info in projects)
        {
            if (existing.TryGetValue(info.Path, out var item))
            {
                item.Info = info;
                item.EngineChanged();
            }
            else
            {
                item = new ProjectItemViewModel(_shell, info);
                if (records.TryGetValue(info.Path, out var record))
                {
                    item.IsFavorite = record.Favorite;
                    item.IsHidden = record.Hidden;
                    item.LaunchedAtUtc = record.LaunchedAtUtc;
                    item.Size = record.Size;
                }
            }
            items.Add(item);
        }
        All = items;
        _loaded = true;
        var selected = EngineFilter;
        EngineFilters = [AnyEngine, .. items.Select(i => i.EngineLabel).Distinct().OrderDescending()];
        EngineFilter = selected is not null && EngineFilters.Contains(selected) ? selected : AnyEngine;
        ApplyFilter();
    }

    public void OnSizeChanged()
    {
        if (Sort == "Size") ApplyFilter();
        else UpdateSummary();
    }

    public void ApplyFilter()
    {
        if (!_loaded) return;
        var items = All.Where(p => Tab == "Hidden" ? p.IsHidden : !p.IsHidden);
        if (Tab == "Favorites") items = items.Where(p => p.IsFavorite);
        if (Tab == "Recent") items = items.Where(p => p.LastOpenedUtc is not null);
        if (EngineFilter is not null and not AnyEngine) items = items.Where(p => p.EngineLabel == EngineFilter);
        if (Search.Trim() is { Length: > 0 } text)
            items = items.Where(p => p.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || p.Info.Path.Contains(text, StringComparison.OrdinalIgnoreCase));

        items = Tab == "Recent" ? items.OrderByDescending(p => p.LastOpenedUtc).Take(20) : Sort switch
        {
            "Name" => items.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            "Size" => items.OrderByDescending(p => p.Size?.TotalBytes ?? -1),
            "Created" => items.OrderByDescending(p => p.Info.CreatedUtc),
            "Engine" => items.OrderByDescending(p => p.EngineLabel).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(p => p.LastOpenedUtc),
        };
        var result = items.ToList();
        var changed = !result.SequenceEqual(_visible);
        _visible = result;
        EmptyText = _visible.Count > 0 ? null
            : All.Count == 0 ? "No projects found. Add one, or choose folders to scan in Settings."
            : Tab == "Favorites" && Search.Length == 0 ? "No favorites yet. Right-click a project to add it."
            : Tab == "Hidden" && Search.Length == 0 ? "No hidden projects."
            : "Nothing matches these filters.";
        UpdateSummary();
        if (changed) BuildRows();
    }

    private void UpdateSummary()
    {
        var total = _visible.Sum(p => p.Size?.TotalBytes ?? 0);
        Summary = (_visible.Count == 1 ? "1 project" : $"{_visible.Count} projects") + (total > 0 ? ", " + ByteSize.Format(total) : "");
    }

    private void BuildRows()
    {
        Rows = IsList ? [] : [.. _visible.Chunk(_columns).Select(c => new ProjectRow(c, _columns))];
        ListItems = IsList ? _visible : [];
    }

    /// <summary>Adds a picked .uproject file or every project inside a picked folder.</summary>
    public async Task AddAsync(IReadOnlyList<string> paths)
    {
        var files = paths.Where(p => p.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToList();
        var folders = paths.Where(Directory.Exists).Select(PathUtil.Normalize).ToList();
        if (files.Count + folders.Count == 0)
        {
            _shell.ShowError("Choose a .uproject file or a folder.");
            return;
        }
        foreach (var file in files) _shell.Store.Project(PathUtil.Normalize(file)).Hidden = false;
        foreach (var folder in folders)
        {
            if (!_shell.Settings.ScanFolders.Contains(folder, PathUtil.Comparer)) _shell.Settings.ScanFolders.Add(folder);
        }
        _shell.Store.Save();
        var before = All.Count;
        await _shell.RefreshAsync();
        var added = All.Count - before;
        _shell.ShowMessage(added switch { 0 => "No new projects there", 1 => "Added 1 project", _ => $"Added {added} projects" });
    }
}
