using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CheeseGit.App.ViewModels;

namespace CheeseGit.App.Views;

public partial class StagingView : UserControl
{
    private const int UnstagedRow = 1;
    private const int StagedRow = 3;
    private const int CommitFormRow = 5;

    // Header (32 px) plus about two file rows, so neither list can be dragged shut.
    private const double MinListHeight = 80;
    private const double MinListShare = 0.1;

    public StagingView()
    {
        InitializeComponent();
        Layout.RowDefinitions[UnstagedRow].MinHeight = MinListHeight;
        Layout.RowDefinitions[StagedRow].MinHeight = MinListHeight;
        CommitSplitter.DragCompleted += (_, _) =>
        {
            if (Main is not { } main) return;
            main.Settings.CommitFormHeight = Layout.RowDefinitions[CommitFormRow].ActualHeight;
            main.Store.Save();
        };
        ListsSplitter.DragCompleted += (_, _) =>
        {
            if (Main is not { } main) return;
            var unstaged = Layout.RowDefinitions[UnstagedRow].ActualHeight;
            var staged = Layout.RowDefinitions[StagedRow].ActualHeight;
            if (unstaged + staged <= 0) return;
            main.Settings.UnstagedListShare = unstaged / (unstaged + staged);
            ApplyListShare(main.Settings.UnstagedListShare);
            main.Store.Save();
        };
    }

    private MainViewModel? Main => (this.FindAncestorOfType<RepoView>()?.DataContext as RepoTabViewModel)?.Shell as MainViewModel;

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Main is not { } main) return;
        Layout.RowDefinitions[CommitFormRow].Height = new GridLength(Math.Clamp(main.Settings.CommitFormHeight, 140, 480));
        ApplyListShare(main.Settings.UnstagedListShare);
    }

    // Star rows, not pixels: the lists keep their proportion when the window or the commit form is resized.
    private void ApplyListShare(double share)
    {
        share = double.IsFinite(share) ? Math.Clamp(share, MinListShare, 1 - MinListShare) : 0.5;
        Layout.RowDefinitions[UnstagedRow].Height = new GridLength(share, GridUnitType.Star);
        Layout.RowDefinitions[StagedRow].Height = new GridLength(1 - share, GridUnitType.Star);
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not StagingViewModel { Filter.Length: > 0 } vm) return;
        vm.Filter = "";
        e.Handled = true;
    }
}
