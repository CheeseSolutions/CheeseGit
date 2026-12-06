using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CheeseGit.App.ViewModels;

namespace CheeseGit.App.Views;

public partial class ChangeDetailsView : UserControl
{
    public ChangeDetailsView()
    {
        InitializeComponent();
        // Tunnel: the ListBox handles Up/Down itself (moving its own selection, which these lists bypass) before a bubbling handler would see them.
        Files.AddHandler(KeyDownEvent, OnFilesKeyDown, RoutingStrategies.Tunnel);
    }

    private ChangeDetailsViewModel? Details => DataContext as ChangeDetailsViewModel;

    private void OnFilePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: FileRow file } control || Details is not { } details) return;
        if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        details.SelectFile(file);
        Files.Focus();
        e.Handled = true;
    }

    private void OnFilesKeyDown(object? sender, KeyEventArgs e)
    {
        if (Details is not { } details || e.Key is not (Key.Up or Key.Down)) return;
        if (details.MoveFile(e.Key == Key.Up ? -1 : 1) is { } file) Files.ScrollIntoView(file);
        e.Handled = true;
    }

    // The menu's items inherit the row's DataContext from the row the menu opened on.
    private void OnCopyPath(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: FileRow row }) Details?.CopyPathCommand.Execute(row);
    }

    private void OnCopyName(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: FileRow row }) Details?.CopyNameCommand.Execute(row);
    }
}
