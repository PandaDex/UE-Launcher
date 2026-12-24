using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using UeLaunch.App.ViewModels;

namespace UeLaunch.App.Views;

internal static class Pick
{
    public static async Task<string?> FolderAsync(Control owner, string title)
    {
        var folders = await TopLevel.GetTopLevel(owner)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}

public sealed partial class ProjectsView : UserControl
{
    private const double CardWidth = 250;

    public ProjectsView()
    {
        InitializeComponent();
        Body.SizeChanged += (_, e) => (DataContext as ProjectsViewModel)?.SetColumns(Math.Max(1, (int)((e.NewSize.Width - 48) / CardWidth)));
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private ProjectsViewModel Model => (ProjectsViewModel)DataContext!;

    private async void OnAddProject(object? sender, RoutedEventArgs e)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose Unreal projects", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Unreal project") { Patterns = ["*.uproject"] }],
        });
        if (files.Count > 0) await Model.AddAsync([.. files.Select(f => f.TryGetLocalPath()).OfType<string>()]);
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync(this, "Choose a folder with projects") is { } folder) await Model.AddAsync([folder]);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is { } files) await Model.AddAsync([.. files.Select(f => f.TryGetLocalPath()).OfType<string>()]);
    }
}

public sealed partial class EnginesView : UserControl
{
    public EnginesView() => InitializeComponent();

    private async void OnAddEngine(object? sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync(this, "Choose an Unreal Engine folder") is { } folder) await ((EnginesViewModel)DataContext!).AddAsync(folder);
    }

    private void OnRenameKey(object? sender, KeyEventArgs e)
    {
        if ((sender as Control)?.DataContext is not EngineItemViewModel engine) return;
        if (e.Key == Key.Enter) engine.SaveNameCommand.Execute(null);
        else if (e.Key == Key.Escape) engine.IsRenaming = false;
    }
}

public sealed partial class VaultView : UserControl
{
    public VaultView() => InitializeComponent();

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync(this, "Choose the vault cache folder") is { } folder) ((VaultViewModel)DataContext!).SetFolder(folder);
    }
}

public sealed partial class TasksView : UserControl
{
    public TasksView() => InitializeComponent();
}

public sealed partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
    private SettingsViewModel Model => (SettingsViewModel)DataContext!;

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync(this, "Choose a folder to scan for projects") is { } folder) Model.AddScanFolder(folder);
    }

    private async void OnSnapshotFolder(object? sender, RoutedEventArgs e)
    {
        if (await Pick.FolderAsync(this, "Choose where to save snapshots") is { } folder) Model.SetSnapshotFolder(folder);
    }
}

public sealed partial class ProjectDetailsView : UserControl
{
    public ProjectDetailsView()
    {
        InitializeComponent();
        // Follow new lines, unless the user has scrolled up to read something.
        LogList.PropertyChanged += (_, e) =>
        {
            if (e.Property != ItemsControl.ItemsSourceProperty) return;
            var atEnd = LogList.Scroll is not { } scroll || scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 20;
            if (atEnd) Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(LogList.ItemCount - 1), DispatcherPriority.Background);
        };
    }
}
