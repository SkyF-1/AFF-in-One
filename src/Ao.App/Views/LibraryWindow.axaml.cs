using System.ComponentModel;
using Ao.App.Library;
using Ao.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Views;

/// <summary>谱面库窗口。扫描、索引和磁盘操作串行执行，列表筛选和定位留在界面线程。</summary>
public partial class LibraryWindow : Window
{
    private readonly ChartLibrary _library = ChartLibrary.Create();
    private readonly LibraryBrowser _browser = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly SemaphoreSlim _operations = new(1);
    private readonly MainWindowViewModel _host = null!;
    private bool _binding;
    private LibrarySection? Scope => Locations.SelectedItem as LibrarySection;
    private LibraryRow? Selected => Songs.SelectedItem as LibraryRow;
    private CancellationToken Token => _closed.Token;
    internal bool Working => _operations.CurrentCount == 0;

    /// <summary>初始化谱面库界面。</summary>
    public LibraryWindow()
    {
        InitializeComponent();
        PrepareBrowser();
        LibraryDrop.Attach(DropArea, folders => _ = ShowChartsAsync(folders));
        AttachDragging();
        Songs.ContextRequested += OnSongMenu;
        Locations.ContextRequested += OnLocationMenu;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F5 && !Working) { e.Handled = true; OnRefresh(null, e); }
            if (e.Key == Key.P && e.KeyModifiers == KeyModifiers.Alt || e.Key == Key.Escape && _drawer)
            {
                e.Handled = true;
                OnToggleDetails(null, e);
            }
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                Search.Focus();
                Search.SelectAll();
            }
        };
    }

    internal LibraryWindow(MainWindowViewModel host) : this()
    {
        _host = host;
        _host.Project.PropertyChanged += OnProjectChanged;
        _host.PropertyChanged += OnHostChanged;
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        if (_host != null)
        {
            _host.Project.PropertyChanged -= OnProjectChanged;
            _host.PropertyChanged -= OnHostChanged;
        }
        base.OnClosed(e);
    }

    private void OnProjectChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ProjectContentViewModel.Folder)) return;
        _browser.MarkActive(_host.LibraryActiveFolder);
        ShowLevel();
    }

    private void OnHostChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.IsConnected)) UpdateDetails();
    }

    private void Message(string text)
    {
        if (Token.IsCancellationRequested) return;
        Status.Text = text;
        ToolTip.SetTip(Status, text);
        Notice.IsVisible = text.Length != 0;
        if (text.Length > 0) _host.Log.Append($"谱面库：{text}");
    }

    private void DismissNotice(object? sender, RoutedEventArgs e) => Message("");

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await _operations.WaitAsync(Token);
            try
            {
                Token.ThrowIfCancellationRequested();
                Commands.IsEnabled = BrowserArea.IsEnabled = RootButton.IsEnabled = MigrateButton.IsEnabled = false;
                Total.Text = "处理中…";
                Message("");
                await action();
            }
            finally
            {
                _operations.Release();
                if (!Token.IsCancellationRequested)
                {
                    Commands.IsEnabled = BrowserArea.IsEnabled = RootButton.IsEnabled = MigrateButton.IsEnabled = true;
                    UpdateCount();
                }
            }
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception ex) { Message(ex.Message); }
    }

    private void UpdateCount()
    {
        Total.Text = $"{Songs.ItemCount} / {_browser.Rows.Length} 首";
        MigrateButton.IsVisible = _browser.Rows.Any(r => r.External && !r.Song.Missing);
    }

    internal Task ShowChartsAsync(string[]? folders = null) => RunAsync(() => LoadChartsAsync(folders));

    private async Task LoadChartsAsync(string[]? folders)
    {
        var result = await ReloadAsync(imports: folders, locate: _host.LibraryActiveFolder);
        if (folders == null || result.Focus == null) return;
        var external = result.Added.Where(path => !Contains(result.Root, path)).ToArray();
        if (external.Length == 0)
        {
            if (result.Notices.Length == 0) Message(result.Added.Length == 0 ? "已收录，已定位到原记录。" : $"已收录 {result.Added.Length} 首谱面。");
            return;
        }
        await ConfirmMovesAsync(external, result.Root, importing: true);
    }

    private async Task<LibrarySnapshot> ReloadAsync(string? root = null, string[]? imports = null,
        string? locate = null, string? category = null)
    {
        string? previous = Selected?.Folder;
        var data = await Task.Run(() => _library.Scan(root, imports, Token), Token);
        Token.ThrowIfCancellationRequested();
        if (!Comparer.Equals(_browser.Root, data.Root))
        {
            SaveFold();
            _folded = new(_settings.Folders.GetValueOrDefault(data.Root) ?? [], Comparer);
        }
        _browser.Load(data, _host.LibraryActiveFolder);
        // 同名替换不会触发封面路径变化，详情栏跨刷新复用同一个控件。
        DetailCover.ShowCover(null);
        RootPath.Text = data.Root;
        ToolTip.SetTip(RootPath, data.Root);
        string? focus = data.Focus ?? locate;
        if (!_browser.Rows.Any(r => Comparer.Equals(r.Folder, focus))) focus = null;
        RebuildScopes(focus ?? previous, focus != null || root != null, category);
        if (data.Notices.Length != 0) Message(string.Join(Environment.NewLine, data.Notices.Take(5)));
        return data;
    }

    private void RebuildScopes(string? focus, bool reset, string? category = null)
    {
        var prior = Scope;
        _binding = true;
        try
        {
            if (reset || category != null) Search.Text = "";
            if (category != null)
                for (var p = Path.GetDirectoryName(category); p != null; p = Path.GetDirectoryName(p)) _folded.Remove(p);
            var choices = _browser.Sections(Collapsed, Search.Text, prior);
            Locations.ItemsSource = choices;
            Locations.SelectedItem = category != null
                ? choices.FirstOrDefault(c => c.Kind == SectionKind.Managed && Comparer.Equals(c.Path, category)) ?? choices[0]
                : reset ? choices[0] : choices.FirstOrDefault(c => c.Kind == prior?.Kind && Comparer.Equals(c.Path, prior.Path)) ?? choices[0];
        }
        finally { _binding = false; }
        Filter(focus);
    }

    private void OnScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_binding) Filter(Selected?.Folder);
    }

    private void OnSearch(object? sender, TextChangedEventArgs e)
    {
        if (_binding || Songs == null || _browser.Root.Length == 0) return;
        _searchFold.Clear();
        RefreshTree(Scope);
    }

    private void Filter(string? focus)
    {
        var rows = _browser.Filter(Scope, Search.Text);
        _binding = true;
        try
        {
            Songs.ItemsSource = rows;
            Songs.SelectedItem = rows.FirstOrDefault(row => Comparer.Equals(row.Folder, focus)) ?? rows.FirstOrDefault();
            Empty.Text = _browser.Rows.Length == 0 ? "拖入谱面文件夹，或点击「添加谱面」" : "没有符合条件的谱面";
            Empty.IsVisible = rows.Length == 0;
        }
        finally { _binding = false; }
        if (Songs.SelectedIndex >= 0) Songs.ScrollIntoView(Songs.SelectedIndex);
        UpdateCount();
        UpdateDetails();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_binding) UpdateDetails();
    }

    private void UpdateDetails()
    {
        int count = Songs.SelectedItems?.Count ?? 0;
        ExportText.Text = count > 1 ? $"导出 ({count})" : "导出";
        SlstButton.IsEnabled = count == 1 && Selected is { Song.Missing: false };
        Details.IsVisible = count == 1 && Selected != null;
        if (Selected is not { } row) { ShowLevel(); return; }
        SelectedName.Text = row.Song.Title;
        SelectedPath.Text = row.Folder;
        ToolTip.SetTip(SelectedPath, row.Folder);
        MoveButton.IsVisible = row.External && !row.Song.Missing;
        LevelPicker.IsVisible = !row.Song.Missing;
        var levels = row.Song.Levels;
        int prior = LevelPicker.SelectedItem is Difficulty old && Comparer.Equals(_pickerFolder, row.Folder)
            ? old.Number : row.Active ? _host.LibraryActiveDifficulty : -1;
        _pickerFolder = row.Folder;
        LevelPicker.ItemsSource = levels;
        LevelPicker.SelectedItem = levels.FirstOrDefault(l => l.Number == prior)
            ?? levels.FirstOrDefault(l => l.Rating is not ("" or "—"))
            ?? levels.FirstOrDefault(l => l.Number == 2) ?? levels.FirstOrDefault();
        OpenButton.IsEnabled = !row.Song.Missing && _host.IsConnected;
        ToolTip.SetTip(OpenButton, _host.IsConnected ? "打开所选难度" : "请先连接 Arcade-plus");
        ShowLevel();
    }

    private string? _pickerFolder;
    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = RunAsync(() => ReloadAsync());

    private void OnAdd(object? sender, RoutedEventArgs e) => _ = RunAsync(async () =>
    {
        var selected = await StorageProvider.OpenFolderPickerAsync(new() { Title = "添加谱面文件夹", AllowMultiple = true });
        var folders = selected.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (folders.Length > 0) await LoadChartsAsync(folders);
    });

    private void OnChangeRoot(object? sender, RoutedEventArgs e) => _ = RunAsync(async () =>
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择谱面目录", AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        if (Comparer.Equals(Full(path), _browser.Root)) return;
        if (await Ask("更改谱面目录？", path + Environment.NewLine +
            "文件保留在原位置。新目录外的已收录谱面将显示为外部引用。", "更改") != null)
            await ReloadAsync(root: path);
    });

    private void OnFavorite(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LibraryRow row }) return;
        _ = RunAsync(async () =>
        {
            bool value = !row.Favorite;
            await Task.Run(() => _library.SetFavorite(row.Folder, value), Token);
            Token.ThrowIfCancellationRequested();
            row.Favorite = value;
            RebuildScopes(Selected?.Folder, false);
        });
    }

    private void OnSongDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Control c || c.FindAncestorOfType<Button>(includeSelf: true) != null ||
            c.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is not LibraryRow row) return;
        Songs.SelectedItem = row;
        OnOpen(null, e);
    }

    private void OnSongKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is not Button) { e.Handled = true; OnOpen(null, e); }
    }

    private void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        if (row.Song.Missing) { Message($"找不到谱面，请检查 {row.Folder}"); return; }
        if (!_host.IsConnected) { Message("请先连接 Arcade-plus。"); return; }
        if (LevelPicker.SelectedItem is Difficulty level)
            _ = RunAsync(() => _host.OpenChartAsync(Path.Combine(row.Folder, $"{level.Number}.aff")));
    }

    private Task<string?> Ask(string title, string detail, string accept, string? cancel = "取消",
        bool safeDefault = false, string? name = null)
    {
        Token.ThrowIfCancellationRequested();
        return LibraryDialog.Ask(this, title, detail, accept, cancel, safeDefault, name);
    }

    private void OnMove(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } row) _ = RunAsync(() => ConfirmMovesAsync([row.Folder], _browser.Root));
    }

    private void OnMigrate(object? sender, RoutedEventArgs e)
    {
        var folders = _browser.Rows.Where(row => row.External && !row.Song.Missing).Select(row => row.Folder).ToArray();
        _ = RunAsync(() => ConfirmMovesAsync(folders, _browser.Root, migrate: true));
    }

    private async Task ConfirmMovesAsync(string[] paths, string target, bool importing = false, bool migrate = false)
    {
        var movable = paths.Where(p => _host.LibraryActiveFolder is not { } active || !Contains(p, active)).ToArray();
        var messages = paths.Except(movable, Comparer).Select(path => $"「{Path.GetFileName(path)}」被 A+ 占用，已保留原位置。").ToList();
        if (movable.Length == 0)
        {
            if (messages.Count > 0) await Ask("A+ 正在编辑此谱面", string.Join(Environment.NewLine, messages) +
                Environment.NewLine + "请在 A+ 中关闭该工程或切换曲目后再移动。", "知道了", null);
            return;
        }

        string subject = paths.Length == 1
            ? "「" + (_browser.Rows.FirstOrDefault(r => Comparer.Equals(r.Folder, paths[0]))?.Song.Title ?? Path.GetFileName(paths[0])) + "」"
            : $" {paths.Length} 首谱面";
        string title = importing ? $"已收录{subject}" : migrate ? $"迁移{subject}？" : $"移动{subject}？";
        string description = importing ? "是否将谱面文件夹移入谱面目录？" : $"将移动 {movable.Length} 个完整文件夹。";
        string list = string.Join(Environment.NewLine, movable);
        string destination = movable.Length == 1 ? Path.Combine(target, Path.GetFileName(movable[0])) : target;
        string detail = $"{description}\n\n当前位置\n{list}\n\n目标位置\n{destination}";
        if (movable.Any(p => File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "songlist"))))
            detail += "\n\n来源目录包含 songlist。移动会让原壳子找不到这些文件，建议保留原位置。";
        if (messages.Count > 0) detail += "\n\n" + string.Join(Environment.NewLine, messages);
        if (await Ask(title, detail, importing ? "移入谱面目录" : "移动", importing ? "保留原位置" : "取消", true) == null)
            return;
        string? first = null;
        int success = 0;
        foreach (string source in movable)
        {
            Token.ThrowIfCancellationRequested();
            try
            {
                string moved = await MoveAsync(source, target, Path.GetFileName(source), false);
                first ??= moved;
                success++;
            }
            catch (Exception ex) when (!Token.IsCancellationRequested) { messages.Add(ex.Message); }
        }
        await ReloadAsync(locate: first);
        Message(string.Join(Environment.NewLine, new[] { $"已移动 {success} 个谱面文件夹。" }.Concat(messages)));
    }

    private async Task<string> MoveAsync(string source, string parent, string name, bool category)
    {
        string target = await Task.Run(() => _library.MoveAsync(source, parent, name, category, _host.CheckLibraryOccupancyAsync, Token), Token);
        Token.ThrowIfCancellationRequested();
        _host.LibraryFolderChanged(source, target);
        return target;
    }
}
