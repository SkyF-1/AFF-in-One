using System.ComponentModel;
using Ao.App.Settings;
using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

/// <summary>
/// 主窗口：菜单收起、浮动窗口生命周期、拖拽停靠、停靠区尺寸。
/// 数据与命令都在 <see cref="MainWindowViewModel"/>。
/// </summary>
public partial class MainWindow : Window
{
    private readonly Dictionary<PanelViewModel, FloatingPanelWindow> _floating = new();
    private MainWindowViewModel? _viewModel;
    private StatisticsWindow? _statisticsWindow;

    private double _leftWidth = 300;
    private double _rightWidth = 320;
    private double _bottomHeight = 220;

    private ColumnDefinition LeftColumn => DockGrid.ColumnDefinitions[0];
    private ColumnDefinition LeftSplitterColumn => DockGrid.ColumnDefinitions[1];
    private ColumnDefinition RightSplitterColumn => DockGrid.ColumnDefinitions[3];
    private ColumnDefinition RightColumn => DockGrid.ColumnDefinitions[4];
    private RowDefinition BottomSplitterRow => DockArea.RowDefinitions[1];
    private RowDefinition BottomRow => DockArea.RowDefinitions[2];

    /// <summary>创建窗口。</summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // 在文本框/数值框之前拦截快捷键，保证 A+ 的撤销/重做始终可用
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        WindowShortcuts.HandlePreviewKeyDown(e, DataContext as MainWindowViewModel);
    }

    private async void OnSelectionMenuSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, SelectionMenuItem) || _viewModel == null) return;
        await _viewModel.SelectionFilter.RefreshAsync();
    }

    /// <inheritdoc />
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_viewModel == null) return;

        RestoreWindowBounds(_viewModel.Workspace);

        foreach (PanelViewModel panel in _viewModel.Panels)
        {
            if (panel.IsOpen && panel.IsFloating) ShowFloating(panel);
        }

        _ = _viewModel.StartupSequenceAsync();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _statisticsWindow?.Close();

        if (_viewModel != null)
        {
            CaptureDockMetrics();
            PixelPoint position = Position;
            _viewModel.SaveWorkspace(
                _leftWidth,
                _rightWidth,
                _bottomHeight,
                Width,
                Height,
                position.X,
                position.Y,
                WindowState == Avalonia.Controls.WindowState.Maximized);
        }

        base.OnClosing(e);
    }

    private void RestoreWindowBounds(WorkspaceState workspace)
    {
        Width = Math.Max(MinWidth, workspace.WindowWidth);
        Height = Math.Max(MinHeight, workspace.WindowHeight);

        if (workspace.WindowX is int x && workspace.WindowY is int y)
        {
            var point = new PixelPoint(x, y);
            var rect = new PixelRect(
                point,
                new PixelSize((int)Width, (int)Height));

            bool visible = Screens.All.Any(screen => screen.WorkingArea.Intersects(rect));
            if (visible)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = point;
            }
        }

        if (workspace.WindowMaximized) WindowState = Avalonia.Controls.WindowState.Maximized;
    }

    private void CaptureDockMetrics()
    {
        if (LeftColumn.Width.Value > 0) _leftWidth = LeftColumn.Width.Value;
        if (RightColumn.Width.Value > 0) _rightWidth = RightColumn.Width.Value;
        if (BottomRow.Height.Value > 0) _bottomHeight = BottomRow.Height.Value;
    }

    // ------------------------------------------------------------ 面板 / 浮动

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PreferencesRequested -= OnPreferencesRequested;
            _viewModel.ShortcutSettingsRequested -= OnShortcutSettingsRequested;
            _viewModel.StatisticsRequested -= OnStatisticsRequested;
            _viewModel.OpenChartFileRequested -= OnOpenChartFileRequested;
        }

        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel == null) return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.PreferencesRequested += OnPreferencesRequested;
        _viewModel.ShortcutSettingsRequested += OnShortcutSettingsRequested;
        _viewModel.StatisticsRequested += OnStatisticsRequested;
        _viewModel.OpenChartFileRequested += OnOpenChartFileRequested;
        foreach (PanelViewModel panel in _viewModel.Panels)
        {
            panel.PropertyChanged += OnPanelPropertyChanged;
        }

        _leftWidth = _viewModel.Workspace.LeftWidth;
        _rightWidth = _viewModel.Workspace.RightWidth;
        _bottomHeight = _viewModel.Workspace.BottomHeight;
        UpdateDockMetrics();
        PopulateWindowMenu();
    }

    private async void OnPreferencesRequested(object? sender, EventArgs e)
    {
        if (_viewModel == null) return;

        var dialogViewModel = new PreferencesViewModel(
            _viewModel.Preferences,
            _viewModel.CommitPreferences,
            _viewModel.PreviewTheme);
        var window = new PreferencesWindow { DataContext = dialogViewModel };
        dialogViewModel.CloseRequested += (_, _) => window.Close();

        await window.ShowDialog(this);
    }

    private async void OnShortcutSettingsRequested(object? sender, EventArgs e)
    {
        if (_viewModel == null) return;

        var dialogViewModel = new ShortcutSettingsViewModel(
            _viewModel.Preferences.Shortcuts,
            _viewModel.CommitShortcutSettings);
        var window = new ShortcutSettingsWindow { DataContext = dialogViewModel };
        dialogViewModel.CloseRequested += (_, _) => window.Close();

        await window.ShowDialog(this);
    }

    private void OnStatisticsRequested(object? sender, EventArgs e)
    {
        if (_viewModel == null) return;

        if (_statisticsWindow != null)
        {
            _statisticsWindow.Activate();
            if (_statisticsWindow.DataContext is StatisticsViewModel existing)
            {
                _ = existing.RefreshAsync();
            }

            return;
        }

        var viewModel = new StatisticsViewModel(_viewModel.LoadChartStatisticsAsync);
        var window = new StatisticsWindow
        {
            DataContext = viewModel
        };

        window.Closed += (_, _) => _statisticsWindow = null;
        _statisticsWindow = window;
        window.Show(this);
        _ = viewModel.RefreshAsync();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.HasLeftPanel)
            or nameof(MainWindowViewModel.HasCenterPanel)
            or nameof(MainWindowViewModel.HasRightPanel)
            or nameof(MainWindowViewModel.HasBottomPanel))
        {
            UpdateDockMetrics();
        }
    }

    private void OnPanelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PanelViewModel panel) return;

        if (e.PropertyName == nameof(PanelViewModel.IsFloating))
        {
            if (panel.IsFloating) ShowFloating(panel);
            else HideFloating(panel);
        }
        else if (e.PropertyName == nameof(PanelViewModel.IsOpen) && !panel.IsOpen)
        {
            HideFloating(panel);
        }
    }

    private void ShowFloating(PanelViewModel panel)
    {
        if (_floating.ContainsKey(panel)) return;

        var window = new FloatingPanelWindow
        {
            DataContext = panel,
            HostViewModel = _viewModel,
            Title = panel.Title,
            Topmost = panel.IsTopmost
        };

        _floating[panel] = window;
        window.Closed += (_, _) =>
        {
            _floating.Remove(panel);
            panel.IsFloating = false;
        };

        window.Show();
    }

    private void HideFloating(PanelViewModel panel)
    {
        if (!_floating.TryGetValue(panel, out FloatingPanelWindow? window)) return;

        _floating.Remove(panel);
        window.Close();
    }

    // ------------------------------------------------------------ 停靠区尺寸

    private void UpdateDockMetrics()
    {
        if (_viewModel == null) return;

        bool left = _viewModel.HasLeftPanel;
        bool right = _viewModel.HasRightPanel;
        bool bottom = _viewModel.HasBottomPanel;

        // 记住用户拖动分隔条后的尺寸；只在显隐切换时改写行列宽高
        if (left)
        {
            if (LeftColumn.Width.Value <= 0) LeftColumn.Width = new GridLength(_leftWidth);
        }
        else
        {
            if (LeftColumn.Width.Value > 0) _leftWidth = LeftColumn.Width.Value;
            LeftColumn.Width = new GridLength(0);
        }

        if (right)
        {
            if (RightColumn.Width.Value <= 0) RightColumn.Width = new GridLength(_rightWidth);
        }
        else
        {
            if (RightColumn.Width.Value > 0) _rightWidth = RightColumn.Width.Value;
            RightColumn.Width = new GridLength(0);
        }

        if (bottom)
        {
            if (BottomRow.Height.Value <= 0) BottomRow.Height = new GridLength(_bottomHeight);
        }
        else
        {
            if (BottomRow.Height.Value > 0) _bottomHeight = BottomRow.Height.Value;
            BottomRow.Height = new GridLength(0);
        }

        LeftSplitterColumn.Width = new GridLength(left ? 6 : 0);
        RightSplitterColumn.Width = new GridLength(right ? 6 : 0);
        BottomSplitterRow.Height = new GridLength(bottom ? 6 : 0);
    }

    // ------------------------------------------------------------ 拖拽停靠

    /// <summary>拖动时更新高亮区域。</summary>
    /// <param name="windowPoint">指针在窗口坐标系中的位置。</param>
    /// <param name="panel">正在拖动的面板。</param>
    public void UpdateDropTarget(Point windowPoint, PanelViewModel panel)
    {
        _viewModel?.SetDropTarget(ZoneAt(windowPoint));
    }

    /// <summary>松开鼠标时提交停靠。</summary>
    /// <param name="panel">正在拖动的面板。</param>
    /// <param name="windowPoint">指针在窗口坐标系中的位置。</param>
    public void CommitDrop(PanelViewModel panel, Point windowPoint)
    {
        DockPosition? zone = ZoneAt(windowPoint);
        if (zone.HasValue && _viewModel != null) _viewModel.MovePanel(panel, zone.Value);
    }

    /// <summary>清除拖放高亮。</summary>
    public void ClearDropTarget() => _viewModel?.SetDropTarget(null);

    private DockPosition? ZoneAt(Point windowPoint)
    {
        Point? local = this.TranslatePoint(windowPoint, DockArea);
        if (local is not { } point) return null;

        double width = DockArea.Bounds.Width;
        double height = DockArea.Bounds.Height;
        if (width <= 0 || height <= 0) return null;
        if (point.X < 0 || point.X > width || point.Y < 0 || point.Y > height) return null;

        double bottomBand = Math.Max(BottomRow.Height.Value + BottomSplitterRow.Height.Value, height * 0.18);
        if (point.Y >= height - bottomBand) return DockPosition.Bottom;

        double leftBand = Math.Max(LeftColumn.Width.Value + LeftSplitterColumn.Width.Value, width * 0.18);
        if (point.X < leftBand) return DockPosition.Left;

        double rightBand = Math.Max(RightColumn.Width.Value + RightSplitterColumn.Width.Value, width * 0.18);
        if (point.X > width - rightBand) return DockPosition.Right;

        return DockPosition.Center;
    }

    // ------------------------------------------------------------ 菜单

    private void OnFileMenuSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        // SubmenuOpened 会从嵌套子菜单冒泡上来；只在文件菜单本身展开时刷新。
        if (!ReferenceEquals(e.Source, FileMenuItem)) return;
        if (_viewModel == null) return;

        // 文件夹内容可能已在外部变化；每次展开都重新扫描。
        _viewModel.RefreshRecentMenus();
        PopulateRecentChartsMenu();
    }

    private void OnRecentChartsSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        // 文件夹子菜单展开时不要重建父列表，否则会销毁正在使用的文件夹子菜单。
        if (!ReferenceEquals(e.Source, RecentChartsMenuItem)) return;
        PopulateRecentChartsMenu();
    }

    private void PopulateRecentChartsMenu()
    {
        RecentChartsMenuItem.Items.Clear();

        if (_viewModel == null || _viewModel.RecentFolders.Count == 0)
        {
            RecentChartsMenuItem.Items.Add(new MenuItem
            {
                Header = "(无)",
                IsEnabled = false
            });
            return;
        }

        foreach (RecentFolderMenuItemViewModel folder in _viewModel.RecentFolders)
        {
            var folderItem = new MenuItem { Header = folder.DisplayName };
            ToolTip.SetTip(folderItem, folder.FullPath);

            foreach (RecentChartMenuItemViewModel chart in folder.Charts)
            {
                folderItem.Items.Add(new MenuItem
                {
                    Header = chart.FileName,
                    Command = chart.OpenCommand
                });
            }

            RecentChartsMenuItem.Items.Add(folderItem);
        }
    }

    private void OnWindowMenuSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, WindowMenuItem)) return;
        PopulateWindowMenu();
    }

    private void PopulateWindowMenu()
    {
        if (_viewModel == null) return;

        WindowMenuItem.Items.Clear();
        foreach (PanelViewModel panel in _viewModel.Panels)
        {
            WindowMenuItem.Items.Add(new MenuItem
            {
                Header = $"{panel.CheckMark}  {panel.Title}",
                Command = _viewModel.TogglePanelCommand,
                CommandParameter = panel
            });
        }

        WindowMenuItem.Items.Add(new Separator());
        WindowMenuItem.Items.Add(new MenuItem
        {
            Header = "恢复默认布局(_R)",
            Command = _viewModel.ResetLayoutCommand
        });
    }

    private async void OnOpenChartFileClick(object? sender, RoutedEventArgs e)
        => await OpenChartFileDialogAsync();

    private async void OnOpenChartFileRequested(object? sender, EventArgs e)
        => await OpenChartFileDialogAsync();

    private async Task OpenChartFileDialogAsync()
    {
        if (_viewModel == null) return;

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "打开谱面",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Arcaea 谱面 (*.aff)")
                    {
                        Patterns = new[] { "*.aff" }
                    }
                }
            });

        if (files.Count == 0) return;

        string? path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        await _viewModel.OpenChartAsync(path);
    }
}
