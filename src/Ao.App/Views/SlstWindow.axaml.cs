using System.Globalization;
using System.Text.Json.Nodes;
using Ao.App.Library;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;

namespace Ao.App.Views;

internal sealed record SongEdit(string? Json, string Mapping, CoverEdit? Cover);

/// <summary>编辑单曲信息、难度映射和工程共用曲绘。</summary>
public partial class SlstWindow : Window
{
    private sealed record LevelRow(int Source, ComboBox Target, TextBox Rating, TextBox Designer, TextBox Jacket);
    private readonly List<LevelRow> _rows = [];
    private Song _song = null!;
    private JsonObject _data = new();
    private string _mapping = "01234";
    private readonly Func<SongEdit, Task> _save = null!;
    private bool _saving;
    private bool _coverChosen;
    private CoverEdit? _cover;
    private Bitmap? _coverPreview;
    private bool _changedBeforeSwitch;
    private object?[] _initialFields = [];

    /// <summary>创建配置编辑器。</summary>
    public SlstWindow() => InitializeComponent();

    private ShellCatalog? _catalog;
    private bool _rangeOnly;
    private int _request;

    internal SlstWindow(Song song, Func<SongEdit, Task> save, bool preview = false, PreviewSource? source = null) : this()
    {
        Title = Loc.Format("Slst.Edit", song.Title);
        _save = save;
        _song = song;
        _mapping = song.Mapping;
        _data = Slst.For(song);
        _rangeOnly = preview;
        LoadForm();
        _initialFields = MetadataFields();
        SongCover.ShowCover(song.SharedCover);
        SongCover.Requested += ChooseCover;
        ToolTip.SetTip(CoverNotice, song.Folder);
        PrepareAudio(preview, source);
        Pages.SelectionChanged += (_, _) => SwitchPage();
        Pages.SelectedIndex = preview ? 2 : 0;
        SwitchPage();
        BaseBpm.TextChanged += (_, _) => UpdateBpm();
        Pack.TextChanged += (_, _) => ShowResources();
        BackgroundId.TextChanged += (_, _) => ShowResources();
        ShellPicker.SelectionChanged += (_, _) =>
        {
            if (ShellPicker.SelectedItem is not ShellProfile item) return;
            try
            {
                var prefs = ExportPaths.Load();
                if (prefs.Shell != item.Folder) { prefs.Shell = item.Folder; prefs.Save(); }
                _ = LoadChoicesAsync(item.Folder);
            }
            catch (Exception ex) { ResourceStatus.Text = ex.Message; }
        };
        Opened += (_, _) => LoadShellList();
        Closing += (_, e) => { if (_saving) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _request++;
            _coverPreview?.Dispose();
        };
        UpdateBpm();
    }

    private async void ChooseCover(string? path)
    {
        if (!SongCover.IsEnabled || _saving) return;
        SongCover.IsEnabled = false;
        try
        {
            var edit = await CoverCropWindow.PickAsync(this, _song.Folder, path);
            if (edit == null || _closed.IsCancellationRequested) return;
            SetCover(edit);
            _coverChosen = true;
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { SongCover.IsEnabled = true; }
    }

    private void SetCover(CoverEdit? edit)
    {
        using var stream = edit == null ? null : new MemoryStream(edit.Full, writable: false);
        var preview = stream == null ? null : new Bitmap(stream);
        SongCover.ShowCover(edit == null ? _song.SharedCover : null, pending: preview);
        _coverPreview?.Dispose();
        _coverPreview = preview;
        _cover = edit;
        UndoCover.IsVisible = edit != null;
    }

    private void OnUndoCover(object? sender, RoutedEventArgs e) => SetCover(null);

    private void SwitchPage()
    {
        SongPage.IsVisible = Pages.SelectedIndex == 0;
        LevelPage.IsVisible = Pages.SelectedIndex == 1;
        AudioPage.IsVisible = Pages.SelectedIndex == 2;
        if (!AudioPage.IsVisible && _rangeOnly)
        {
            _rangeOnly = false;
            if (_missingNotice != null) Error.Text = _missingNotice;
        }
        ShellPage.IsVisible = Pages.SelectedIndex == 3;
        PageScroll.Offset = default;
        ChangeAudioPage();
    }

    private void UpdateBpm()
    {
        var bpm = Song.ValidBpm(BaseBpm.Text);
        var saved = Song.ValidBpm(_song.BaseBpm);
        BpmInfo.Text = bpm == null ? Loc.Get("Slst.NoBaseBPMSet") :
            saved == null ? Loc.Format("Slst.OpeningFromAOFillsInBPM", bpm) :
            saved == bpm ? Loc.Format("Slst.MatchesAProjectBPM", saved) : Loc.Format("Slst.AAlreadyHasBPMThisWill", saved);
        var own = _song.Levels.Where(l => l.SeparateAudio).Select(l =>
            $"{l.Number}.aff　{Song.ValidBpm(l.BaseBpm)?.ToString() ?? Loc.Get("Common.Unassigned")}");
        if (own.Any()) BpmInfo.Text += Loc.Get("Slst.SeparateAudio") + string.Join("　", own);
    }

    private void LoadShellList()
    {
        var prefs = ExportPaths.Load();
        ShellPicker.ItemsSource = prefs.Profiles;
        ShellPicker.SelectedItem = prefs.Profiles.FirstOrDefault(p => p.Folder == prefs.Shell);
        RefreshShell.IsEnabled = ShellPicker.SelectedItem != null;
        ShowResources();
    }

    private void ShowResources()
    {
        var pack = _catalog?.Packs.FirstOrDefault(x => x.Id == Pack.Text);
        var bg = _catalog?.Backgrounds.FirstOrDefault(x => x.Id == BackgroundId.Text);
        PackHint.Text = _catalog == null ? "" : pack?.Name ?? (_catalog.Packs.Length == 0 ? Loc.Get("Slst.CannotCheckPacks") : Loc.Get("Slst.PackMissingFromCurrentShell"));
        BgHint.Text = _catalog == null ? "" : bg == null ? (_catalog.HasBackgroundFolder ? Loc.Get("Slst.BackgroundMissingFromCurrentShell") : Loc.Get("Slst.CannotCheckBackgrounds"))
            : bg.Used ? Loc.Get("Shell.InSonglist") : Loc.Get("Slst.OtherImageCheckCompatibility");
        BackgroundPreview.CoverPath = bg?.Image;
        BgFrame.IsVisible = bg != null;
    }

    private async Task LoadChoicesAsync(string root)
    {
        int request = ++_request;
        _catalog = null;
        PackOptions.IsEnabled = BgOptions.IsEnabled = false;
        ResourceStatus.Text = Loc.Get("Slst.ReadingShell");
        ShowResources();
        try
        {
            var catalog = await Task.Run(() =>
            {
                if (!Directory.Exists(root)) throw new IOException(Loc.Get("Slst.ReferenceShellFolderUnavailable"));
                return ShellCatalog.Read(root);
            });
            if (request != _request) return;
            _catalog = catalog;
            PackOptions.IsEnabled = catalog.Packs.Length > 0;
            BgOptions.IsEnabled = catalog.Backgrounds.Length > 0;
            ResourceStatus.Text = Loc.Format("Slst.PacksBackgroundsInUseImages", catalog.Packs.Length, catalog.Backgrounds.Count(c => c.Used), catalog.Backgrounds.Length);
            ShowResources();
        }
        catch (Exception ex) { if (request == _request) ResourceStatus.Text = ex.Message; }
    }

    private async void OnShell(object? sender, RoutedEventArgs e)
    {
        try { if (await LibraryWindow.PickOutput(this, true) != null) LoadShellList(); }
        catch (Exception ex) { ResourceStatus.Text = ex.Message; }
    }

    private void OnRefreshShell(object? sender, RoutedEventArgs e)
    {
        if (ShellPicker.SelectedItem is ShellProfile item) _ = LoadChoicesAsync(item.Folder);
    }

    private void OnChoosePack(object? sender, RoutedEventArgs e) => ChooseResource(true);
    private void OnChooseBg(object? sender, RoutedEventArgs e) => ChooseResource(false);

    private async void ChooseResource(bool pack)
    {
        if (_catalog == null) return;
        var field = pack ? Pack : BackgroundId;
        try
        {
            var picker = new ShellChoiceWindow(_catalog, pack, field.Text);
            if (await picker.ShowDialog<string?>(this) is { } id) field.Text = id;
        }
        catch (Exception ex) { ResourceStatus.Text = ex.Message; }
    }

    private string? _missingNotice;

    private void LoadForm()
    {
        string Get(string key) => _data[key]?.ToString() ?? "";
        SongTitle.Text = (_data["title_localized"] as JsonObject)?["en"]?.ToString() ?? "";
        Artist.Text = Get("artist");
        SongId.Text = Get("id");
        Pack.Text = Get("set");
        DisplayBpm.Text = Get("bpm");
        BaseBpm.Text = Get("bpm_base");
        BackgroundId.Text = Get("bg");
        Begin.Text = Get("audioPreview");
        End.Text = Get("audioPreviewEnd");
        Version.Text = Get("version");
        Date.Text = Get("date");
        Side.SelectedIndex = int.TryParse(Get("side"), out var side) && side is >= 0 and <= 2 ? side : 0;
        _rows.Clear();
        Levels.Children.Clear();
        foreach (var level in _song.Levels)
        {
            int target = _mapping[level.Number] - '0';
            var config = Slst.Level(_data, target);
            var row = new LevelRow(level.Number, new ComboBox
            {
                ItemsSource = new[] { "PST", "PRS", "FTR", "BYD", "ETR", Loc.Get("Library.Exclude") },
                SelectedIndex = target is >= 0 and <= 4 ? target : 5,
                HorizontalAlignment = HorizontalAlignment.Stretch
            }, new TextBox
            {
                Text = (config?["rating"]?.ToString() ?? "0") +
                (config?["ratingPlus"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true ? "+" : "")
            },
                new TextBox { Text = config?["chartDesigner"]?.ToString() },
                new TextBox { Text = config?["jacketDesigner"]?.ToString() });
            var grid = new Grid { ColumnDefinitions = new("70,114,86,*,*"), ColumnSpacing = 8 };
            grid.Children.Add(new TextBlock { Text = $"{level.Number}.aff", VerticalAlignment = VerticalAlignment.Center });
            foreach (var control in new Control[] { row.Target, row.Rating, row.Designer, row.Jacket })
            {
                Grid.SetColumn(control, grid.Children.Count);
                grid.Children.Add(control);
            }
            _rows.Add(row);
            Levels.Children.Add(grid);
        }
        var missing = Enumerable.Range(0, 5).Where(n => int.TryParse(Slst.Level(_data, n)?["rating"]?.ToString(), out int r)
            && r > 0 && !_rows.Any(row => row.Target.SelectedIndex == n)).ToArray();
        _missingNotice = missing.Length == 0 ? null : Loc.Format("Slst.DifficultiesWithMissingFilesWillBe", string.Join(Loc.Get("Common.ListSeparator"), missing));
        if (!_rangeOnly && _missingNotice != null) Error.Text = _missingNotice;
    }

    private static int Integer(string? value, string name) => int.TryParse(value, out int n)
        ? n : throw new InvalidDataException(Loc.Format("Slst.MustBeAnInteger", name));

    private void ReadForm()
    {
        var data = _data.DeepClone().AsObject();
        var titles = data["title_localized"] as JsonObject;
        if ((SongTitle.Text ?? "") != (titles?["en"]?.ToString() ?? ""))
        {
            if (titles == null) data["title_localized"] = titles = new JsonObject();
            titles["en"] = SongTitle.Text?.Trim();
        }
        data["artist"] = Artist.Text?.Trim();
        data["id"] = SongId.Text?.Trim();
        data["set"] = Pack.Text?.Trim();
        data["bpm"] = DisplayBpm.Text?.Trim();
        if (decimal.TryParse(BaseBpm.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm)) data["bpm_base"] = bpm;
        else if (string.IsNullOrWhiteSpace(BaseBpm.Text)) data.Remove("bpm_base");
        else throw new InvalidDataException(Loc.Get("Slst.EnterANumberForBaseBPM"));
        data["side"] = Side.SelectedIndex;
        data["bg"] = BackgroundId.Text?.Trim();
        ReadRange(data);
        data["version"] = Version.Text ?? "";
        if (!long.TryParse(Date.Text, out var date)) throw new InvalidDataException(Loc.Get("Slst.UseUnixSecondsForTheDate"));
        data["date"] = date;
        var mapping = "xxxxx".ToCharArray();
        var levels = new Dictionary<int, JsonObject>();
        foreach (var row in _rows)
        {
            int target = row.Target.SelectedIndex;
            if (target is < 0 or > 4) continue;
            if (levels.ContainsKey(target)) throw new InvalidDataException(Loc.Get("Slst.DuplicateMapping"));
            string label = row.Rating.Text?.Trim() ?? "";
            bool plus = label.EndsWith('+');
            int rating = Integer(plus ? label[..^1] : label, Loc.Get("Slst.Rating"));
            var item = Slst.Level(_data, _mapping[row.Source] - '0')?.DeepClone().AsObject() ?? Slst.EmptyLevel(target);
            item["ratingClass"] = target;
            item["rating"] = rating;
            item["ratingPlus"] = plus;
            item["chartDesigner"] = row.Designer.Text ?? "";
            item["jacketDesigner"] = row.Jacket.Text ?? "";
            levels[target] = item;
            mapping[row.Source] = (char)('0' + target);
        }
        if (levels.Count == 0) throw new InvalidDataException(Loc.Get("Slst.NoDifficultySelected"));
        var output = new JsonArray();
        for (int n = 0; n <= Math.Max(2, levels.Keys.Max()); n++)
        {
            var original = Slst.Level(_data, n);
            var empty = int.TryParse(original?["rating"]?.ToString(), out int r) && r <= 0
                ? original!.DeepClone().AsObject() : Slst.EmptyLevel(n);
            output.Add(levels.GetValueOrDefault(n) ?? empty);
        }
        data["difficulties"] = output;
        _mapping = new(mapping);
        _data = data;
    }

    private void ReadRange(JsonObject data)
    {
        int start = Integer(Begin.Text, Loc.Get("Slst.PreviewStart")), end = Integer(End.Text, Loc.Get("Slst.PreviewEnd"));
        if (start < 0 || (start != 0 || end != 0) && start >= end)
            throw new InvalidDataException(Loc.Get("Slst.InvalidPreviewRange"));
        data["audioPreview"] = start;
        data["audioPreviewEnd"] = end;
    }

    private void ReadJson()
    {
        var parsed = Slst.ParseOne(Raw.Text ?? "");
        Slst.Validate(parsed, false);
        _data = parsed;
    }

    // 只换曲绘时跳过表单的默认值补全和难度映射，保留原有 SLST，允许未配置的工程直接换图。
    private object?[] MetadataFields() => Raw.IsVisible ? [Raw.Text] :
    [
        SongTitle.Text, Artist.Text, SongId.Text, Pack.Text, DisplayBpm.Text, BaseBpm.Text, BackgroundId.Text,
        Begin.Text, End.Text, Version.Text, Date.Text, Side.SelectedIndex,
        .. _rows.Select(row => (object)(row.Source, row.Target.SelectedIndex, row.Rating.Text, row.Designer.Text, row.Jacket.Text))
    ];

    private bool MetadataChanged => _changedBeforeSwitch || !_initialFields.SequenceEqual(MetadataFields());

    private void OnMode(object? sender, RoutedEventArgs e)
    {
        _rangeOnly = false;
        try
        {
            Error.Text = "";
            bool changed = MetadataChanged;
            if (Raw.IsVisible)
            {
                ReadJson();
                LoadForm();
                Mode.Content = Loc.Get("Slst.EditJSON");
            }
            else
            {
                ReadForm();
                Raw.Text = _data.ToJsonString(Slst.Format);
                Mode.Content = Loc.Get("Slst.BackToForm");
            }
            Form.IsVisible = Raw.IsVisible;
            Raw.IsVisible = !Raw.IsVisible;
            _changedBeforeSwitch = changed;
            _initialFields = MetadataFields();
            ChangeAudioPage();
        }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_saving || !SongCover.IsEnabled) return;
        try
        {
            bool coverOnly = _coverChosen && !MetadataChanged;
            if (coverOnly && _cover == null) { Close(false); return; }
            var edit = coverOnly ? new SongEdit(null, _song.Mapping, _cover) : ReadEdit();
            StopAudio();
            _saving = true;
            IsEnabled = false;
            await _save(edit);
            _saving = false;
            Close(true);
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { _saving = false; IsEnabled = true; }
    }

    private SongEdit ReadEdit()
    {
        if (Raw.IsVisible) ReadJson();
        else if (_rangeOnly)
        {
            // 只选段时不重新映射难度或填入默认值，保留暂时没有对应 AFF 的配置。
            if ((_song.Slst ?? _song.Imported) is { } original)
            {
                var existing = Slst.ParseOne(original);
                if (existing["difficulties"] is JsonArray { Count: > 0 } && existing["id"] != null)
                    _data = existing;
            }
            ReadRange(_data);
        }
        else ReadForm();
        Slst.Validate(_data, false);
        ValidateAudio();
        return new SongEdit(_data.ToJsonString(Slst.Format), _mapping, _cover);
    }

    private void OnReset(object? sender, RoutedEventArgs e)
    {
        SetCover(null);
        _changedBeforeSwitch = true;
        _rangeOnly = false;
        _mapping = "01234";
        var original = new SongMetadata().Describe(new LibraryRecord(_song.Folder, Path.GetFileName(_song.Folder),
            Original: _song.Imported));
        _data = Slst.For(original);
        Error.Text = "";
        LoadForm();
        Raw.Text = _data.ToJsonString(Slst.Format);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
