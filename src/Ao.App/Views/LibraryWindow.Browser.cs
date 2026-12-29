using Ao.App.Library;
using Ao.App.ViewModels;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static Ao.App.Library.LibraryPath;

namespace Ao.App.Views;

public partial class LibraryWindow
{
    private sealed class ViewSettings
    {
        public int Mode { get; set; } = 1;
        public bool Details { get; set; } = true;
        public double Width { get; set; } = 250;
        public Dictionary<string, string[]> Folders { get; set; } = [];
    }

    private static string SettingsFile => Path.Combine(SettingsPaths.ConfigDirectory, "library-view.json");
    private readonly ViewSettings _settings = JsonFile<ViewSettings>.Load(SettingsFile, out _);
    private readonly HashSet<string> _searchFold = new(Comparer);
    private HashSet<string> _folded = new(Comparer);
    private HashSet<string> Collapsed => string.IsNullOrWhiteSpace(Search.Text) ? _folded : _searchFold;
    private bool _drawer;
    private bool Narrow => Bounds.Width is > 0 and < 960;
    private int _currentView = -1;
    private IDataTemplate? _listTemplate;
    private readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(650) };

    private void PrepareBrowser()
    {
        _settings.Folders ??= [];
        _listTemplate = Songs.ItemTemplate;
        ViewMode.SelectedIndex = Math.Clamp(_settings.Mode, 0, 4);
        ViewMode.SelectionChanged += (_, _) => SetView();
        SetView();
        Songs.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control || e.Delta.Y == 0) return;
            e.Handled = true;
            ViewMode.SelectedIndex = Math.Clamp(_currentView + Math.Sign(e.Delta.Y), 0, 4);
        }, RoutingStrategies.Tunnel);
        Locations.AddHandler(KeyDownEvent, OnTreeKey, RoutingStrategies.Tunnel);
        LevelPicker.SelectionChanged += (_, _) => ShowLevel();
        DetailCover.Requested += EditCover;
        SizeChanged += (_, _) => LayoutDetails();
        LayoutDetails();
        _hover.Tick += (_, _) =>
        {
            _hover.Stop();
            if (_target?.DataContext is LibrarySection { Branch: true, Expanded: false } section && _dragging != null)
                ToggleFolder(section);
        };
        Closed += (_, _) =>
        {
            _hover.Stop();
            SaveFold();
            if (JsonFile<ViewSettings>.Save(SettingsFile, _settings) is { } warning)
                System.Diagnostics.Trace.TraceWarning(warning);
        };
    }

    private void SaveFold()
    {
        if (_browser.Root.Length > 0) _settings.Folders[_browser.Root] = _folded.ToArray();
    }

    private void SetView()
    {
        int mode = ViewMode.SelectedIndex;
        if (mode < 0 || mode == _currentView) return;
        int anchor = Songs.SelectedIndex;
        var visible = Songs.GetRealizedContainers().Where(c => c.Bounds.Height > 0 &&
            c.TranslatePoint(default, Songs) is { } pos && pos.Y + c.Bounds.Height > 0 && pos.Y < Songs.Bounds.Height)
            .Select(Songs.IndexFromContainer).ToArray();
        if (visible.Length > 0 && !visible.Contains(anchor)) anchor = visible[0];
        Songs.Classes.Set("compact", mode == 0);
        Songs.Classes.Set("detailed", mode == 1);
        Songs.Classes.Set("medium", mode == 3);
        ListHeader.IsVisible = mode < 2;
        if ((_currentView < 2) != (mode < 2))
            Songs.ItemsPanel = mode < 2
                ? new FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
                : new FuncTemplate<Panel?>(() => new WrapPanel());
        Songs.ItemTemplate = mode < 2 ? _listTemplate : (IDataTemplate)Resources[mode == 2 ? "TileView" : "CoverView"]!;
        _currentView = _settings.Mode = mode;
        if (anchor >= 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (!Token.IsCancellationRequested && anchor < Songs.ItemCount && mode == _currentView)
                    Songs.ScrollIntoView(anchor);
            }, DispatcherPriority.Loaded);
    }

    private void OnExpandFolder(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LibrarySection item }) ToggleFolder(item);
        e.Handled = true;
    }

    private void ToggleFolder(LibrarySection folder)
    {
        if (!folder.Branch) return;
        if (folder.Expanded) Collapsed.Add(folder.Key);
        else Collapsed.Remove(folder.Key);
        RefreshTree(Scope, folder);
    }

    private void RefreshTree(LibrarySection? prior, LibrarySection? fallback = null)
    {
        var choices = _browser.Sections(Collapsed, Search.Text, prior);
        LibrarySection? Find(LibrarySection? old) => choices.FirstOrDefault(c => c.Kind == old?.Kind && Comparer.Equals(c.Path, old.Path));
        _binding = true;
        try
        {
            Locations.ItemsSource = choices;
            Locations.SelectedItem = Find(prior) ?? Find(fallback) ?? choices[0];
        }
        finally { _binding = false; }
        if (fallback == null || prior?.Key != Scope?.Key) Filter(Selected?.Folder);
    }

    private void OnTreeKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || Scope is not { } item) return;
        e.Handled = true;
        bool expand = e.Key == Key.Right;
        if (item.Branch && expand != item.Expanded) ToggleFolder(item);
        else if (expand && item.Expanded && Locations.SelectedIndex + 1 < Locations.ItemCount)
            Locations.SelectedIndex++;
        else if (!expand && item.Level > 0)
            Locations.SelectedItem = Locations.Items.Cast<LibrarySection>().Take(Locations.SelectedIndex).Last(s => s.Level < item.Level);
        Locations.ScrollIntoView(Locations.SelectedIndex);
        Locations.ContainerFromIndex(Locations.SelectedIndex)?.Focus();
    }

    private void OnToggleDetails(object? sender, RoutedEventArgs e)
    {
        if (Narrow) _drawer = !_drawer;
        else _settings.Details = !_settings.Details;
        LayoutDetails();
    }

    private void LayoutDetails()
    {
        bool narrow = Narrow;
        if (!narrow) _drawer = false;
        bool visible = narrow ? _drawer : _settings.Details;
        DetailsButton.IsChecked = SidePane.IsVisible = visible;
        double width = Math.Clamp(_settings.Width, 222, Math.Max(222, Math.Min(380, (Bounds.Width > 0 ? Bounds.Width : Width) - 680)));
        SidePane.Width = width;
        Grid.SetColumn(SidePane, narrow ? 1 : 2);
        BrowserArea.ColumnDefinitions[2].Width = new GridLength(visible && !narrow ? width : 0);
    }

    private void OnResizePane(object? sender, VectorEventArgs e)
    {
        _settings.Width = Math.Clamp(SidePane.Width - e.Vector.X, 222, 380);
        LayoutDetails();
    }

    private void ShowLevel()
    {
        var many = Songs.SelectedItems?.OfType<LibraryRow>().ToArray() ?? [];
        var row = Selected;
        bool single = many.Length == 1 && row != null;
        SingleInfo.IsVisible = single;
        MultiInfo.IsVisible = !single;
        MultiInfo.Text = many.Length == 0 ? Loc.Get("Library.NoChartSelected") :
            Loc.Format("Library.SelectedInLibraryExternalMissingFiles", many.Length, many.Count(r => !r.External), many.Count(r => r.External), many.Count(r => r.Song.Missing));
        LevelTabs.Children.Clear();
        if (!single || row == null) { DetailCover.ShowCover(null); return; }
        var song = row.Song;
        var selected = LevelPicker.SelectedItem as Difficulty;
        foreach (var level in song.Levels)
        {
            var button = new Button { Content = level.Label, Padding = new Thickness(8, 4), Margin = new Thickness(0, 0, 5, 4) };
            if (level == selected) button.Classes.Add("accent");
            button.Click += (_, _) => LevelPicker.SelectedItem = level;
            LevelTabs.Children.Add(button);
        }
        DetailTitle.Text = row.DisplayTitle;
        DetailArtist.Text = song.Artist;
        DetailCover.IsEnabled = !song.Missing;
        DetailCover.ShowCover(selected?.Cover ?? song.SharedCover, selected?.Cover != null);
        ActiveInfo.IsVisible = row.Active;
        Designer.Text = selected?.Designer ?? "—";
        Illustrator.Text = selected?.Illustrator ?? "—";
        DetailFile.Text = selected is { } l ? $"{l.Number}.aff  →  " + (song.Destination(l.Number) is >= 0 and <= 4
            ? new Difficulty(song.Destination(l.Number), "").Label : Loc.Get("Library.Exclude")) : Loc.Get("Library.MissingFiles");
        Modified.Text = selected?.Modified?.ToString("yyyy-MM-dd HH:mm") ?? "—";
        var previous = Song.ValidBpm(selected == null ? null : song.ProjectBpm(selected));
        var bpm = Song.ValidBpm(song.SlstBpm);
        UseSlstBpm.IsVisible = previous != null && bpm != null && previous != bpm;
        UseSlstBpm.IsEnabled = _host.IsConnected;
        UseSlstBpm.Content = Loc.Format("Library.OpenAtBPMFromSLST", bpm);
        DetailBpm.Text = UseSlstBpm.IsVisible ? $"SLST {bpm} · A+ {previous}" : (bpm ?? previous)?.ToString() ?? "—";
        DetailLocation.Text = row.Location;
        ToolTip.SetTip(DetailLocation, row.Folder);
        DetailPack.Text = song.Pack ?? "—";
        DetailBg.Text = song.Background ?? "—";
        PreviewRange.IsEnabled = !song.Missing;
        bool valid = song.PreviewEnd > song.PreviewStart && song.PreviewStart >= 0;
        Duration.Text = valid ? Loc.Format("Library.PreviewDuration", (song.PreviewEnd - song.PreviewStart) / 1000d) : "";
        PreviewRange.Content = valid ? $"▶   {PreviewWave.Stamp(song.PreviewStart)} – {PreviewWave.Stamp(song.PreviewEnd)}" : Loc.Get("Library.SetPreviewRange");
        ToolTip.SetTip(PreviewRange, valid ? Loc.Get("Library.LoopAndEditThePreviewRange") : Loc.Get("Library.OpenPreviewEditor"));
    }
    private void OnOpenWithBpm(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { Song: var song } row || LevelPicker.SelectedItem is not Difficulty level ||
            Song.ValidBpm(song.SlstBpm) is not { } bpm || Song.ValidBpm(song.ProjectBpm(level)) is not { } old) return;
        _ = RunAsync(async () =>
        {
            string target = level.SeparateAudio ? level.Label : Loc.Get("Library.AllDifficultiesWithSharedAudio");
            if (await Ask(Loc.Get("Library.ReplaceTheAProjectsBaseBPM"), $"{row.DisplayTitle} · {target}\n{old} → {bpm} BPM", Loc.Get("Library.ReplaceAndOpen"), safeDefault: true) != null)
                await _host.OpenLibraryChartAsync(Path.Combine(song.Folder, $"{level.Number}.aff"), bpm, old, level.SeparateAudio);
        });
    }

    private void OnPreviewRange(object? sender, RoutedEventArgs e)
    {
        if (Selected is { } row) EditSong(row.Song, preview: true);
    }
}
