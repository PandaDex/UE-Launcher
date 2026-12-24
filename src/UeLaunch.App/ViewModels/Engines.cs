using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UeLaunch.App.Services;
using UeLaunch.Core;

namespace UeLaunch.App.ViewModels;

public sealed partial class EngineItemViewModel(Shell shell, EngineInstall install) : ObservableObject
{
    public EngineInstall Install { get; } = install;
    public Shell Shell { get; } = shell;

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
    [NotifyPropertyChangedFor(nameof(LaunchedText))]
    public partial DateTime? LaunchedAtUtc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? Nickname { get; set; }

    [ObservableProperty] public partial bool IsRenaming { get; set; }
    [ObservableProperty] public partial string EditedName { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<PluginInfo>? Plugins { get; set; }

    public string Title => string.IsNullOrEmpty(Nickname) ? "Unreal Engine " + Install.ShortVersion : Nickname;
    public string Kind => (Install.IsSourceBuild ? "Source build" : "Epic Games Launcher") + " " + Install.Version;
    public bool CanLaunch => Install.EditorPath is not null;
    public string LaunchedText => !CanLaunch ? "Not compiled yet"
        : LaunchedAtUtc is { } time ? "Launched " + TimeText.Relative(time) : "Not launched from here yet";
    public string SizeText => IsMeasuring && Size is null
        ? LiveBytes > 0 ? ByteSize.Format(LiveBytes) + "…" : "Waiting"
        : Size is null ? "Not measured" : ByteSize.Format(Size.TotalBytes);

    [RelayCommand] private void Launch() => Shell.Launch(this);
    [RelayCommand] private void Measure() => Shell.Measure(Install.Root, urgent: true);
    [RelayCommand] private void ShowFolder() => Shell.OpenExternal(Install.Root);

    [RelayCommand]
    private void Rename()
    {
        EditedName = Nickname ?? "";
        IsRenaming = true;
    }

    [RelayCommand]
    private void SaveName()
    {
        Nickname = EditedName.Trim() is { Length: > 0 } name ? name : null;
        Shell.Store.Engine(Install.Root).Nickname = Nickname;
        Shell.Store.Save();
        IsRenaming = false;
    }

    [RelayCommand]
    private void Remove()
    {
        var record = Shell.Store.Engine(Install.Root);
        record.Hidden = true;
        record.Manual = false;
        Shell.Store.Save();
        Shell.EnginesPage.Load(Shell.Engines);
        Shell.ShowMessage($"{Title} removed from the list. Its files were not touched. Add it again to bring it back.");
    }

    [RelayCommand]
    private async Task TogglePluginsAsync() => Plugins = Plugins is null ? await Task.Run(() => PluginReader.ForEngine(Install)) : null;
}

public sealed partial class EnginesViewModel(Shell shell) : PageViewModel
{
    public Shell Shell { get; } = shell;
    [ObservableProperty] public partial IReadOnlyList<EngineItemViewModel> Items { get; set; } = [];
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    public void Load(IReadOnlyList<EngineInstall> engines)
    {
        var existing = Items.ToDictionary(i => i.Install.Root, PathUtil.Comparer);
        var items = new List<EngineItemViewModel>();
        foreach (var engine in engines)
        {
            var record = Shell.Store.Engine(engine.Root);
            if (record.Hidden) continue;
            items.Add(new EngineItemViewModel(Shell, engine)
            {
                Nickname = record.Nickname, Size = record.Size, LaunchedAtUtc = record.LaunchedAtUtc,
                IsMeasuring = existing.GetValueOrDefault(engine.Root)?.IsMeasuring ?? false,
            });
        }
        Items = items;
        IsEmpty = items.Count == 0;
    }

    public async Task AddAsync(string folder)
    {
        var root = PathUtil.Normalize(folder);
        // Accept the Engine subfolder as well; it is an easy mistake to make.
        if (!EngineDiscovery.IsEngineRoot(root) && Path.GetDirectoryName(root) is { } parent && EngineDiscovery.IsEngineRoot(parent)) root = parent;
        if (await Task.Run(() => EngineDiscovery.Read(root)) is null)
        {
            Shell.ShowError("That folder is not an Unreal Engine installation. Choose the folder that contains \"Engine\".");
            return;
        }
        var record = Shell.Store.Engine(root);
        record.Manual = true;
        record.Hidden = false;
        Shell.Store.Save();
        await Shell.RefreshAsync();
    }
}
