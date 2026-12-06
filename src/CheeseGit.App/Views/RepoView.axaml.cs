using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CheeseGit.App.Controls;
using CheeseGit.App.ViewModels;

namespace CheeseGit.App.Views;

public partial class RepoView : UserControl
{
    private const double MinPanelWidth = 240;
    private const double MaxPanelWidth = 900;

    /// <summary>Room the history keeps for commit text beside the graph (old app: MIN_TEXT_WIDTH).</summary>
    private const double MinHistoryTextWidth = 320;

    /// <summary>The old app widened the panel for the graph up to this, no further.</summary>
    private const double MaxAutoWidth = 600;

    private static readonly TimeSpan WidthAnimation = TimeSpan.FromMilliseconds(200);

    private DiffViewModel? _diff;
    private RepoTabViewModel? _tab;
    private HistoryViewModel? _history;

    /// <summary>The width the user chose with the splitter; the history may show the panel wider.</summary>
    private double _userWidth = 340;

    private int _animation;

    public RepoView()
    {
        InitializeComponent();
        PanelSplitter.DragCompleted += (_, _) => SaveLayout();
        // The overlay stops the pointer; keys still reach whatever had focus (the history list, the commit message).
        AddHandler(KeyDownEvent, OnKeyWhileBlocked, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnKeyWhileBlocked, RoutingStrategies.Tunnel);
    }

    private void OnKeyWhileBlocked(object? sender, RoutedEventArgs e)
    {
        if (Tab?.IsBlocked == true) e.Handled = true;
    }

    private RepoTabViewModel? Tab => DataContext as RepoTabViewModel;

    private MainViewModel? Main => Tab?.Shell as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_diff is not null) _diff.PropertyChanged -= OnDiffPropertyChanged;
        _diff = Tab?.Diff;
        if (_diff is not null) _diff.PropertyChanged += OnDiffPropertyChanged;

        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
        if (_history is not null) _history.PropertyChanged -= OnHistoryPropertyChanged;
        _tab = Tab;
        _history = _tab?.History;
        if (_tab is not null) _tab.PropertyChanged += OnTabPropertyChanged;
        if (_history is not null) _history.PropertyChanged += OnHistoryPropertyChanged;

        if (Main is { } main) _userWidth = Math.Clamp(main.Settings.LeftPanelWidth, MinPanelWidth, MaxPanelWidth);
        UpdatePanelWidth(animate: false);
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RepoTabViewModel.IsHistoryTab)) UpdatePanelWidth(animate: true);
    }

    private void OnHistoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HistoryViewModel.View)) UpdatePanelWidth(animate: true);
    }

    /// <summary>
    /// The history needs the graph plus room for the commit text, so on that tab the panel grows
    /// (animated, like the old app's width transition) and the splitter cannot make it narrower.
    /// Other tabs go back to the width the user chose. The graph's full lane count is used, not
    /// the lanes on screen, so scrolling never resizes the panel.
    /// </summary>
    private void UpdatePanelWidth(bool animate)
    {
        var column = Layout.ColumnDefinitions[0];
        var min = MinPanelWidth;
        if (_tab is { IsHistoryTab: true } && _history?.View is { } view)
            min = Math.Clamp(GraphCell.ColumnWidth(view.Layout.LaneCount) + MinHistoryTextWidth, MinPanelWidth, MaxAutoWidth);
        var target = Math.Max(_userWidth, min);
        var from = column.ActualWidth;

        column.MinWidth = MinPanelWidth;
        var id = ++_animation;
        if (!animate || from <= 0 || Math.Abs(from - target) < 1 || TopLevel.GetTopLevel(this) is not { } top)
        {
            column.Width = new GridLength(target);
            column.MinWidth = min;
            return;
        }

        var start = TimeSpan.MinValue;
        top.RequestAnimationFrame(Step);

        void Step(TimeSpan now)
        {
            if (id != _animation) return;
            if (start == TimeSpan.MinValue) start = now;
            var t = Math.Clamp((now - start) / WidthAnimation, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 3);
            column.Width = new GridLength(from + (target - from) * eased);
            if (t < 1) top.RequestAnimationFrame(Step);
            else column.MinWidth = min;
        }
    }

    private void SaveLayout()
    {
        ++_animation;
        _userWidth = Layout.ColumnDefinitions[0].ActualWidth;
        if (Main is not { } main) return;
        main.Settings.LeftPanelWidth = _userWidth;
        main.Store.Save();
    }

    private void OnDiffPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiffViewModel.FocusSearchRequest))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    private async void OnLinesActivated(object? sender, LinesActivatedEventArgs e)
    {
        if (_diff is { } diff) await diff.ApplyLinesAsync(e.Selections, e.Discard);
    }

    /// <summary>Opens the branch dropdown (snapshots). The eye toggles need the graph, so the history loads too.</summary>
    public void OpenRemotePicker() => RemotePickerButton.Flyout?.ShowAt(RemotePickerButton);

    public void OpenBranchDropdown()
    {
        Tab?.History.EnsureLoaded();
        BranchButton.Flyout?.ShowAt(BranchButton);
    }

    /// <summary>The merge button's tooltip predicts conflicts once it is about to show (not for every row listed).</summary>
    private void OnMergeToolTipOpening(object? sender, CancelRoutedEventArgs e)
    {
        if (sender is Control { DataContext: MergeableBranchRow row }) _ = row.PredictAsync();
    }

    private void OnBranchRowEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: MergeableBranchRow row }) Tab?.History.HoverBranch(row.Graph?.FullName);
    }

    private void OnBranchRowExited(object? sender, PointerEventArgs e) => Tab?.History.HoverBranch(null);

    private void OnBranchButtonClick(object? sender, RoutedEventArgs e) => Tab?.History.EnsureLoaded();

    private BranchListViewModel? _branchList;

    private void OnBranchFlyoutOpened(object? sender, EventArgs e)
    {
        if (Tab?.BranchList is not { } list) return;
        _branchList = list;
        list.CloseRequested += CloseBranchDropdown;
        list.IsOpen = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => BranchSearch.Focus(), Avalonia.Threading.DispatcherPriority.Input);
    }

    private void OnBranchFlyoutClosed(object? sender, EventArgs e)
    {
        if (_branchList is not { } list) return;
        list.CloseRequested -= CloseBranchDropdown;
        list.IsOpen = false;
        _branchList = null;
    }

    private void CloseBranchDropdown() => BranchButton.Flyout?.Hide();

    private RemoteViewModel? _remote;

    private void OnRemoteFlyoutOpened(object? sender, EventArgs e)
    {
        if (Tab?.Remote is not { } r) return;
        _remote = r;
        r.PickerCloseRequested += CloseRemotePicker;
    }

    private void OnRemoteFlyoutClosed(object? sender, EventArgs e)
    {
        if (_remote is { } r) r.PickerCloseRequested -= CloseRemotePicker;
        _remote = null;
    }

    private void CloseRemotePicker() => RemotePickerButton.Flyout?.Hide();

    private void OnBranchSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _branchList is { } list)
        {
            list.SubmitCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_diff is not { } diff) return;
        switch (e.Key)
        {
            case Key.Enter when (e.KeyModifiers & KeyModifiers.Shift) != 0:
                diff.PreviousMatchCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                diff.NextMatchCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                diff.SearchQuery = "";
                DiffView.Focus();
                e.Handled = true;
                break;
        }
    }
}
