using System.ComponentModel;
using Ao.App.Settings;
using Ao.App.Library;
using Ao.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Ao.App.Views;

/// <summary>
/// 主窗口：菜单收起、浮动窗口生命周期、拖拽停靠、停靠区尺寸。
/// 数据与命令都在 <see cref="MainWindowViewModel"/>。
/// </summary>
public partial class MainWindow : Window
{
    private PanelWindowManager? _panelWindows;
    private MainWindowViewModel? _viewModel;
    private StatisticsWindow? _statisticsWindow;
    private FullChartWindow? _fullChartWindow;
    private LibraryWindow? _library;
    private bool _opened;
    private bool _closing;
    private bool _readyToClose;

    private double _leftWidth = 300;
    private double _rightWidth = 320;
    private double _bottomHeight = 220;
    private double _overviewWidth = 240;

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
        LibraryDrop.Attach(ProjectButton, folders => OpenLibrary(folders));
        DataContextChanged += OnDataContextChanged;
        DockArea.SizeChanged += (_, _) => ConstrainDockSizes();
        RightColumn.PropertyChanged += (_, e) =>
        {
            if (e.Property == ColumnDefinition.WidthProperty) ConstrainDockSizes();
        };

        // 在文本框/数值框之前拦截快捷键，保证 A+ 的撤销/重做始终可用
        WindowShortcuts.Attach(this, () => _viewModel);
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
        _opened = true;
        OpenWorkspace();
    }

    private void OpenWorkspace()
    {
        if (_viewModel == null || _closing || _panelWindows != null) return;
        RestoreWindowBounds(_viewModel.Workspace);
        _panelWindows = new PanelWindowManager(this, _viewModel);
        _ = _viewModel.StartupSequenceAsync();
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 异步清理后的第二次 Close 只是完成已获准的关闭，不再重复通知或保存。
        if (_readyToClose) return;
        if (_closing)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
        if (e.Cancel) return;

        _closing = true;
        DataContextChanged -= OnDataContextChanged;
        var model = _viewModel;
        CaptureDockMetrics();
        // 先让浮窗记录尺寸，退出过程中禁止把“正在浮动”改写为“已关闭”。
        DetachWorkspace();
        if (model == null) return;
        model.SaveWorkspace(_leftWidth, _rightWidth, _bottomHeight, Width, Height, Position.X, Position.Y,
            WindowState == WindowState.Maximized, _overviewWidth);

        var cleanup = model.DisposeAsync();
        if (cleanup.IsCompletedSuccessfully) return;
        IsEnabled = false;
        e.Cancel = true;
        _ = FinishCloseAsync(cleanup);
    }

    private async Task FinishCloseAsync(ValueTask cleanup)
    {
        try { await cleanup; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError(Loc.Format("Window.CouldNotCloseTheAOSession", ex)); }
        Dispatcher.UIThread.Post(() =>
        {
            _readyToClose = true;
            if (PlatformImpl != null) Close();
        });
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
        if (WorkspaceGrid.ColumnDefinitions[2].Width.Value > 0) _overviewWidth = WorkspaceGrid.ColumnDefinitions[2].Width.Value;
    }

    // ------------------------------------------------------------ 面板 / 浮动

    private void DetachWorkspace()
    {
        _panelWindows?.Dispose();
        _panelWindows = null;
        _statisticsWindow?.Close();
        _fullChartWindow?.Close();
        _library?.Close();
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.LayoutApplied -= ApplyDockMetrics;
            _viewModel.ExitRequested -= OnExitRequested;
            _viewModel.PreferencesRequested -= OnPreferencesRequested;
            _viewModel.ShortcutSettingsRequested -= OnShortcutSettingsRequested;
            _viewModel.StatisticsRequested -= OnStatisticsRequested;
            _viewModel.OpenChartFileRequested -= OnOpenChartFileRequested;
            _viewModel.Overview.PropertyChanged -= OnOverviewPropertyChanged;
            _viewModel.Overview.FullChartRequested -= ShowFullChart;
            _viewModel.Overview.PreviewRequested -= OnPreviewRequested;
            _viewModel = null;
        }
    }

    private void OnExitRequested(object? sender, EventArgs e) => Close();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachWorkspace();
        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel == null) return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.LayoutApplied += ApplyDockMetrics;
        _viewModel.ExitRequested += OnExitRequested;
        _viewModel.PreferencesRequested += OnPreferencesRequested;
        _viewModel.ShortcutSettingsRequested += OnShortcutSettingsRequested;
        _viewModel.StatisticsRequested += OnStatisticsRequested;
        _viewModel.OpenChartFileRequested += OnOpenChartFileRequested;
        _viewModel.Overview.PropertyChanged += OnOverviewPropertyChanged;
        _viewModel.Overview.FullChartRequested += ShowFullChart;
        _viewModel.Overview.PreviewRequested += OnPreviewRequested;

        ApplyDockMetrics(_viewModel.Workspace);
        PopulateWindowMenu();
        if (_opened) OpenWorkspace();
    }

    private void ApplyDockMetrics(WorkspaceLayout layout)
    {
        _leftWidth = layout.LeftWidth;
        _rightWidth = layout.RightWidth;
        _bottomHeight = layout.BottomHeight;
        _overviewWidth = layout.OverviewWidth;
        LeftColumn.Width = new GridLength(_leftWidth);
        RightColumn.Width = new GridLength(_rightWidth);
        BottomRow.Height = new GridLength(_bottomHeight);
        WorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(_overviewWidth);
        UpdateDockMetrics();
    }

    private async void OnPreferencesRequested(object? sender, EventArgs e)
    {
        if (_viewModel == null) return;

        var dialogViewModel = new PreferencesViewModel(
            _viewModel.Preferences,
            _viewModel.CommitPreferences,
            _viewModel.PreviewTheme,
            _viewModel.PreviewSkin,
            forgetSkin: _viewModel.ForgetRemovedSkin);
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

    private void ShowFullChart()
    {
        if (_viewModel == null || _closing) return;
        if (_fullChartWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new FullChartWindow { DataContext = _viewModel.Overview };
        window.Closed += (_, _) => _fullChartWindow = null;
        _fullChartWindow = window;
        // 导览浮窗可在主窗口最小化时使用，全谱也应独立于主窗口显示。
        window.Show();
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
        if (e.PropertyName == nameof(MainWindowViewModel.DisplayLanguage) &&
            _statisticsWindow?.DataContext is StatisticsViewModel report)
            report.RefreshLanguage();

        if (e.PropertyName == nameof(MainWindowViewModel.DisplayedChart) &&
            _statisticsWindow?.DataContext is StatisticsViewModel statistics)
            statistics.ResetChart(_viewModel?.DisplayedChart != null);

        if (e.PropertyName is nameof(MainWindowViewModel.HasLeftPanel)
            or nameof(MainWindowViewModel.HasCenterPanel)
            or nameof(MainWindowViewModel.HasRightPanel)
            or nameof(MainWindowViewModel.HasBottomPanel)
            or nameof(MainWindowViewModel.HasFarRightPanel))
        {
            UpdateDockMetrics();
        }
    }

    private void OnOverviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(OverviewViewModel.ContentWidth)) UpdateDockMetrics();
    }

    // ------------------------------------------------------------ 停靠区尺寸

    private void UpdateDockMetrics()
    {
        if (_viewModel == null) return;

        bool left = _viewModel.HasLeftPanel;
        bool right = _viewModel.HasRightPanel;
        bool bottom = _viewModel.HasBottomPanel;
        ColumnDefinition overview = WorkspaceGrid.ColumnDefinitions[2];
        bool fixedOverview = _viewModel.FarRightPanel?.Content is OverviewViewModel;
        overview.MinWidth = 0; overview.MaxWidth = double.PositiveInfinity;
        OverviewSplitter.IsEnabled = !fixedOverview;
        if (_viewModel.HasFarRightPanel)
        {
            if (fixedOverview)
            {
                double width = _viewModel.Overview.PanelWidth + 8; // 面板边框 2 + 外边距 6。
                overview.MinWidth = width; overview.MaxWidth = width;
                overview.Width = new GridLength(width);
            }
            else if (overview.Width.Value <= 0) overview.Width = new GridLength(_overviewWidth);
        }
        else
        {
            if (overview.Width.Value > 0) _overviewWidth = overview.Width.Value;
            overview.Width = new GridLength(0);
        }
        WorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(_viewModel.HasFarRightPanel ? 6 : 0);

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
        ConstrainDockSizes();
    }

    // 六轨总览、更窄的主窗口或大屏保存的布局都可能挤掉中央列。
    // 只约束实际显示尺寸，空间恢复后继续使用原来的分隔条位置。
    private void ConstrainDockSizes()
    {
        if (_viewModel is not { } model) return;
        static double Minimum(PanelViewModel? panel) => panel?.Content switch
        {
            null => 0,
            EditContentViewModel => 302,
            OverviewViewModel overview => overview.PanelWidth + 2,
            ProjectContentViewModel => 204,
            _ => 166
        };

        var center = DockGrid.ColumnDefinitions[2];
        LeftColumn.MinWidth = Minimum(model.LeftPanel);
        RightColumn.MinWidth = Minimum(model.RightPanel);
        center.MinWidth = Math.Max(166, Minimum(model.CenterPanel));
        double middle = center.MinWidth + LeftSplitterColumn.Width.Value + RightSplitterColumn.Width.Value;
        WorkspaceGrid.ColumnDefinitions[0].MinWidth = middle + LeftColumn.MinWidth + RightColumn.MinWidth + DockArea.Margin.Left + DockArea.Margin.Right;
        if (model.FarRightPanel?.Content is not OverviewViewModel)
            WorkspaceGrid.ColumnDefinitions[2].MinWidth = model.HasFarRightPanel ? Minimum(model.FarRightPanel) + 6 : 0;

        if (DockArea.Bounds.Width <= 0) return;
        double available = DockArea.Bounds.Width - middle;
        RightColumn.MaxWidth = Math.Max(RightColumn.MinWidth, available - LeftColumn.MinWidth);
        double right = Math.Clamp(RightColumn.Width.Value, RightColumn.MinWidth, RightColumn.MaxWidth);
        LeftColumn.MaxWidth = Math.Max(LeftColumn.MinWidth, available - right);
        BottomRow.MinHeight = model.BottomPanel?.Content switch { null => 0, EditContentViewModel => 220, _ => 90 };
        BottomRow.MaxHeight = Math.Max(BottomRow.MinHeight, DockArea.Bounds.Height - 226);
    }

    // ------------------------------------------------------------ 拖拽停靠

    /// <summary>拖动时更新高亮区域。</summary>
    /// <param name="windowPoint">指针在窗口坐标系中的位置。</param>
    /// <param name="panel">正在拖动的面板。</param>
    public void UpdateDropTarget(Point windowPoint, PanelViewModel panel)
    {
        _viewModel?.SetDropTarget(ShowDockGuide(windowPoint) ?? ZoneAt(windowPoint));
    }

    /// <summary>松开鼠标时提交停靠。</summary>
    /// <param name="panel">正在拖动的面板。</param>
    /// <param name="windowPoint">指针在窗口坐标系中的位置。</param>
    public void CommitDrop(PanelViewModel panel, Point windowPoint)
    {
        if (_viewModel == null) return;
        DockPosition? zone = ShowDockGuide(windowPoint) ?? ZoneAt(windowPoint);
        ClearDropTarget();
        if (zone.HasValue) _viewModel.MovePanel(panel, zone.Value);
        else if (!new Rect(ClientSize).Contains(windowPoint))
        {
            var pointer = this.PointToScreen(windowPoint);
            _viewModel.ToggleFloat(panel);
            _panelWindows?.PlaceAt(panel, pointer);
        }
    }

    /// <summary>清除拖放高亮。</summary>
    public void ClearDropTarget()
    {
        DockGuide.IsVisible = false;
        _viewModel?.SetDropTarget(null);
    }

    internal bool PreviewFloatingDrop(PixelPoint pointer)
    {
        _viewModel?.SetDropTarget(FloatingDropAt(pointer));
        return DockGuide.IsVisible;
    }

    internal DockPosition? FloatingDropAt(PixelPoint pointer)
        => ShowDockGuide(this.PointToClient(pointer));

    // 浮窗只有在明确的停靠目标上松开才回到主窗；其他位置允许自由摆放。
    private DockPosition? ShowDockGuide(Point windowPoint)
    {
        var local = this.TranslatePoint(windowPoint, WorkspaceGrid);
        var size = WorkspaceGrid.Bounds.Size;
        DockGuide.IsVisible = IsVisible && WindowState != WindowState.Minimized &&
                              local.HasValue && new Rect(size).Contains(local.Value);
        if (!DockGuide.IsVisible || local is not { } point) return null;

        DockPosition? hit = null;
        foreach (var target in DockGuide.Children)
        {
            var zone = Enum.Parse<DockPosition>((string)target.Tag!);
            var x = zone switch
            {
                DockPosition.Left => size.Width * 0.12,
                DockPosition.Right => size.Width * 0.68,
                DockPosition.FarRight => size.Width * 0.9,
                _ => size.Width * 0.4
            };
            var y = size.Height * (zone == DockPosition.Bottom ? 0.84 : 0.42);
            var bounds = new Rect(x - target.Width / 2, y - target.Height / 2, target.Width, target.Height);
            Canvas.SetLeft(target, bounds.X);
            Canvas.SetTop(target, bounds.Y);
            if (bounds.Contains(point)) hit = zone;
        }
        return hit;
    }

    private DockPosition? ZoneAt(Point windowPoint)
    {
        Point? workspacePoint = this.TranslatePoint(windowPoint, WorkspaceGrid);
        if (workspacePoint is { } wp && wp.Y >= 0 && wp.Y <= WorkspaceGrid.Bounds.Height &&
            wp.X >= WorkspaceGrid.Bounds.Width - Math.Max(WorkspaceGrid.ColumnDefinitions[2].ActualWidth, 30) &&
            wp.X <= WorkspaceGrid.Bounds.Width) return DockPosition.FarRight;
        Point? local = this.TranslatePoint(windowPoint, DockArea);
        if (local is not { } point) return null;

        double width = DockArea.Bounds.Width;
        double height = DockArea.Bounds.Height;
        if (width <= 0 || height <= 0) return null;
        if (point.X < 0 || point.X > width || point.Y < 0 || point.Y > height) return null;

        double bottomBand = Math.Max(BottomRow.ActualHeight + BottomSplitterRow.ActualHeight, height * 0.18);
        if (point.Y >= height - bottomBand) return DockPosition.Bottom;

        double leftBand = Math.Max(LeftColumn.ActualWidth + LeftSplitterColumn.ActualWidth, width * 0.18);
        if (point.X < leftBand) return DockPosition.Left;

        double rightBand = Math.Max(RightColumn.ActualWidth + RightSplitterColumn.ActualWidth, width * 0.18);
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
                Header = Loc.Get("Common.None"),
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
        var layouts = new MenuItem { Header = Loc.Get("Window.WorkspaceLayouts") };
        PopulateLayouts(layouts);
        WindowMenuItem.Items.Add(layouts);
        WindowMenuItem.Items.Add(new Separator());
        foreach (PanelViewModel panel in _viewModel.Panels)
        {
            WindowMenuItem.Items.Add(new MenuItem
            {
                Header = panel.IsFloating ? Loc.Format("Window.Floating", panel.Title) : panel.Title,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = panel.IsOpen,
                Command = _viewModel.TogglePanelCommand,
                CommandParameter = panel
            });
        }

        WindowMenuItem.Items.Add(new Separator());
        bool hasFloats = _viewModel.Panels.Any(p => p.IsFloating);
        WindowMenuItem.Items.Add(new MenuItem
        {
            Header = Loc.Get("Window.DockAllPanels"), IsEnabled = hasFloats,
            Command = new RelayCommand(_viewModel.DockAll)
        });
        WindowMenuItem.Items.Add(new MenuItem
        {
            Header = Loc.Get("Window.RecoverOffScreenWindows"), IsEnabled = hasFloats,
            Command = new RelayCommand(() => _panelWindows?.RecoverWindows())
        });
        WindowMenuItem.Items.Add(new MenuItem
        {
            Header = Loc.Get("Window.RestoreDefaultLayout"),
            Command = _viewModel.ResetLayoutCommand
        });
    }

    private void OnLayoutsOpened(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.Source, LayoutsMenuItem)) PopulateLayouts(LayoutsMenuItem);
    }

    private void PopulateLayouts(MenuItem root)
    {
        if (_viewModel == null) return;
        root.Items.Clear();
        void AddLayout(string name, object key, System.Windows.Input.ICommand command) => root.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = name, MaxWidth = 280, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis },
            CommandParameter = key,
            Command = command
        });
        var applyPreset = new RelayCommand<LayoutPreset>(preset => _viewModel?.ApplyLayout(preset));
        foreach (var preset in Enum.GetValues<LayoutPreset>())
            AddLayout(MainWindowViewModel.PresetName(preset), preset, applyPreset);
        if (_viewModel.Workspace.Layouts.Count > 0)
        {
            root.Items.Add(new Separator());
            var applySaved = new RelayCommand<string>(name => { if (name != null) _viewModel?.ApplySavedLayout(name); });
            foreach (string name in _viewModel.Workspace.Layouts.Keys.Order()) AddLayout(name, name, applySaved);
        }
        root.Items.Add(new Separator());
        var manage = new MenuItem { Header = Loc.Get("Window.ManageLayouts") };
        manage.Click += OnManageLayouts;
        root.Items.Add(manage);
    }

    private async void OnManageLayouts(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } model) return;
        var dialog = new LayoutsWindow { DataContext = model };
        await dialog.ShowDialog(this);
    }

    internal string? SaveCurrentLayout(string name)
    {
        if (_viewModel == null) return Loc.Get("Window.WorkspaceClosed");
        CaptureDockMetrics();
        _panelWindows?.CapturePlacements();
        return _viewModel.SaveLayout(name, _leftWidth, _rightWidth, _bottomHeight, _overviewWidth);
    }

    private void OnOpenLibrary(object? sender, RoutedEventArgs e) => OpenLibrary();

    private void OnPreviewRequested(PreviewSource source) => OpenLibrary(preview: source);

    private void OpenLibrary(string[]? folders = null, PreviewSource? preview = null)
    {
        if (_viewModel == null || _closing) return;
        if (_library == null)
        {
            _library = new LibraryWindow(_viewModel);
            _library.Closed += (_, _) => _library = null;
            _library.Show(this);
        }
        if (_library.WindowState == WindowState.Minimized) _library.WindowState = WindowState.Normal;
        _library.Activate();
        _ = preview == null ? _library.ShowChartsAsync(folders) : _library.ShowPreviewAsync(preview);
    }
    private void OnToggleLog(object? sender, RoutedEventArgs e) => ToggleSummary("log");

    private void ToggleSummary(string id)
    {
        if (_viewModel?.Panels.FirstOrDefault(p => p.Id == id) is not { } panel) return;
        if (panel.IsFloating) _panelWindows?.Activate(panel);
        else _viewModel.TogglePanelCommand.Execute(panel);
    }

    private async void OnOpenChartFileClick(object? sender, RoutedEventArgs e)
        => await OpenChartFileDialogAsync();

    private async void OnOpenChartFileRequested(object? sender, EventArgs e)
        => await OpenChartFileDialogAsync();

    private async Task OpenChartFileDialogAsync()
    {
        var model = _viewModel;
        if (model == null) return;

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = Loc.Get("Window.OpenChart"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(Loc.Get("Window.ArcaeaChartAff"))
                    {
                        Patterns = new[] { "*.aff" }
                    }
                }
            });

        if (files.Count == 0 || _viewModel != model) return;

        string? path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        await model.OpenChartAsync(path);
    }
}
