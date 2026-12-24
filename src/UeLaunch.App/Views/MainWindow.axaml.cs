using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using UeLaunch.App.ViewModels;

namespace UeLaunch.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private Shell Shell => (Shell)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not Shell shell) return;
        Width = Math.Max(MinWidth, shell.Settings.WindowWidth);
        Height = Math.Max(MinHeight, shell.Settings.WindowHeight);
        shell.PropertyChanged += OnShellChanged;
        shell.Palette.PropertyChanged += OnPaletteChanged;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            Shell.Settings.WindowWidth = Width;
            Shell.Settings.WindowHeight = Height;
        }
        Shell.Page.Leave();
        base.OnClosing(e);
    }

    public void BringForward()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Shell.Confirming) && Shell.Confirming is not null)
            Dispatcher.UIThread.Post(() => ConfirmCancel.Focus());
    }

    private void OnPaletteChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaletteViewModel.IsOpen) && Shell.Palette.IsOpen)
            Dispatcher.UIThread.Post(() => PaletteBox.Focus());
    }

    private void OnPaletteKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Down: Shell.Palette.Move(1); break;
            case Key.Up: Shell.Palette.Move(-1); break;
            case Key.Enter: Shell.Palette.RunSelected(); break;
            case Key.Escape: Shell.Palette.Toggle(); break;
            default: e.Handled = false; break;
        }
    }

    private void OnPaletteTapped(object? sender, TappedEventArgs e) => Shell.Palette.RunSelected();
    private void OnPaletteBackdrop(object? sender, PointerPressedEventArgs e) => Shell.Palette.Toggle();

    private void OnConfirmKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Shell.AnswerConfirm("no");
        e.Handled = true;
    }
}
