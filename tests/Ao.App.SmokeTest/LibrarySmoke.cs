using Ao.App.Library;
using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NAudio.Wave;
using System.Text.Json.Nodes;
using static WindowLifecycleSmoke;

internal static class LibrarySmoke
{
    private static void PumpUntil(Func<bool> condition) => WindowLifecycleSmoke.PumpUntil(condition);
    private static string Temp => SettingsPaths.ConfigDirectory;
    private static string Chart(string parent, string name, string metadata = "")
    {
        var folder = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
        File.WriteAllText(Path.Combine(folder, "2.aff"), "AudioOffset:0\n-");
        if (metadata.Length > 0) File.WriteAllText(Path.Combine(folder, "slst.txt"), metadata);
        return folder;
    }

    internal static string ActiveChart() => Path.Combine(Chart(Path.Combine(Temp, "A+"), "Aurora"), "2.aff");

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "waveOutGetNumDevs")]
    private static extern uint WaveOutDeviceCount();

    private static void AudioFixture(string folder, bool silence)
    {
        using var file = new WaveFileWriter(Path.Combine(folder, "base.wav"), new WaveFormat(16000, 16, 1));
        var data = new float[16000 * 13];
        if (!silence)
            for (int i = 0; i < data.Length; i++) data[i] = (i % 23 - 11) / 15f * (0.6f + 0.33f * MathF.Sin(i / 4500f));
        file.WriteSamples(data, 0, data.Length);
    }

    private static void CheckPreview(Action<string, bool> check)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Temp, "wave")).FullName;
        AudioFixture(folder, false);
        var clip = PreviewAudio.Load(folder, default);
        check("本地解码提取时长与波形，不保留音频文件占用", clip.Duration == 13000 && clip.Peaks.Max() > .5f);
        using (File.Open(Path.Combine(folder, "base.wav"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        var player = new PreviewStream(clip);
        var buffer = new float[800];
        player.Configure(new(125, 150), true, false, 125);
        check("试听选区无缝循环，逐帧匹配", player.Read(buffer, 0, buffer.Length) == 800 &&
            buffer.Take(400).SequenceEqual(buffer.Skip(400)) && buffer[0] == clip.Sample(2000));
        player.Configure(new(125, 150), false, true, 125);
        check("关闭循环后按终点截断，淡入淡出不修改原音频", player.Read(buffer, 0, buffer.Length) == 400 &&
            player.Read(buffer, 0, buffer.Length) == 0 && buffer[0] == 0 && buffer[399] == 0 && clip.Sample(2000) != 0);
        check("反向框选、负偏移和越界平移", PreviewRange.FromChart(3000, 200, -400, 2000) == new PreviewRange(0, 2000) &&
            new PreviewRange(1000, 2000).Slide(-1500, 3000) == new PreviewRange(0, 1000) &&
            new PreviewRange(1000, 2000).Slide(2500, 3000) == new PreviewRange(2000, 3000));
        // 两个 1 秒双声道静音样本，44100 Hz，用 libsndfile 编码。
        foreach (string ext in new[] { "mp3", "ogg" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "preview-silence." + ext), Path.Combine(folder, "base." + ext));
            var sample = PreviewAudio.Load(folder, default);
            check($"本地解码 {ext} 静音样本 {sample.Duration} ms", sample.Channels == 2 && sample.FileName == "base." + ext &&
                Math.Abs(sample.Duration - 1000) < 60 && sample.Peaks.All(x => x < 0.001f));
        }
    }

    private static void CheckDisk(Action<string, bool> check)
    {
        string parent = Path.Combine(Temp, "disk");
        string database = Path.Combine(parent, "test.db");
        string root = Path.Combine(parent, "songs");
        var lib = new ChartLibrary(database, root);
        string song = Chart(root, "Alpha");
        var meta = Directory.CreateDirectory(Path.Combine(song, "Arcade")).FullName;
        File.WriteAllText(Path.Combine(meta, "Project.arcade"), """{"Title":"秋之歌","Artist":"Autumn","Difficulties":[null,null,{"Rating":"9+"}]}""");
        Chart(meta, "Backup");
        string remote = Chart(root + "2", "Alpha", """{"id":"another","title_localized":{"en":"A-Light"},"difficulties":[{"ratingClass":2,"rating":10,"ratingPlus":true}]}""");
        var first = lib.Scan(imports: [remote, remote + Path.DirectorySeparatorChar, song]);
        check("谱面目录按实际路径分类，同名工程独立，重复导入去重，不扫描工程备份",
            first.Songs.Length == 2 && first.Added.SequenceEqual([remote]) && first.Songs.Count(s => LibraryPath.Contains(root, s.Folder)) == 1);
        check("识别 Project.arcade 和单曲 SLST 的等级", first.Songs.Any(s => s.Title == "秋之歌" && s.Summary == "FTR 9+") &&
            first.Songs.Any(s => s.Id == "another" && s.Summary == "FTR 10+"));
        var project = first.Songs.Single(s => s.Folder == song);
        check("无多语言元数据时从工程标题初始化 SLST", project.EnglishTitle == null &&
            Slst.For(project)["title_localized"]?["en"]?.ToString() == "秋之歌");
        check("重复收录只定位", lib.Scan(imports: [remote]) is { Added.Length: 0, Focus: var f } && f == remote);
        lib.SetFavorite(remote, true);
        lib = new(database, root);
        check("重启后收藏仍在", lib.Scan().Songs.Single(s => s.Folder == remote).Favorite);
        lib.Remove(song);
        check("目录内从库移除不会删除文件，重新扫描也不会加回", lib.Scan().Songs.Length == 1 && SongMetadata.HasChart(song));
        check("主动拖入可以恢复排除记录", lib.Scan(imports: [song]).Added.Single() == song);
        string folder = lib.CreateFolder(root, "演示");
        static Task<string?> Offline() => Task.FromResult<string?>(null);
        bool Refuses(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }
        check("禁止越级目录名和覆盖原目标", Refuses(() => lib.CreateFolder(root, @"..\危险")) &&
            Refuses(() => lib.MoveAsync(remote, root, "Alpha", false, Offline, default).GetAwaiter().GetResult()) && Directory.Exists(remote));
        check("移动、回收前检查正在编辑的工程", Refuses(() => lib.MoveAsync(remote, folder, "Alpha", false, () => Task.FromResult<string?>(remote), default).GetAwaiter().GetResult()) &&
            Refuses(() => lib.DeleteAsync(remote, () => Task.FromResult<string?>(remote), default).GetAwaiter().GetResult()) && Directory.Exists(remote));
        string moved = lib.MoveAsync(remote, folder, "Alpha", false, Offline, default).GetAwaiter().GetResult();
        check("整目录移动保留收藏并更新真实路径", !Directory.Exists(remote) && lib.Scan().Songs.Single(s => s.Favorite).Folder == moved);
        check("禁止改名 A+ 所在上级文件夹", Refuses(() => lib.MoveAsync(folder, root, "占用", true, () => Task.FromResult<string?>(moved), default).GetAwaiter().GetResult()));
        string renamed = lib.MoveAsync(folder, root, "归档", true, Offline, default).GetAwaiter().GetResult();
        check("分类改名更新子工程", lib.Scan().Songs.Single(s => s.Favorite).Folder == Path.Combine(renamed, "Alpha"));
        Directory.Move(Path.Combine(renamed, "Alpha"), Path.Combine(renamed, "After"));
        check("同盘外部改名通过目录标识重新定位", lib.Scan().Songs is { Length: 2 } two &&
            two.Any(s => s.Favorite && s.Folder == Path.Combine(renamed, "After")));
        string other = Directory.CreateDirectory(Path.Combine(parent, "existing")).FullName;
        Chart(other, "Bravo");
        File.WriteAllText(Path.Combine(other, "songlist"), """{"songs":[{"id":"Bravo","title_localized":{"en":"Broken Stars"},"artist":"Comet"}]}""");
        File.WriteAllText(Path.Combine(other, "Bravo", "songlist.txt"), "{invalid");
        var next = lib.Scan(other);
        check("切换目录自动扫描总表，旧目录保留原位成为外部引用",
            next.Songs.Length == 3 && next.Songs.Count(s => !LibraryPath.Contains(other, s.Folder)) == 2 &&
            next.Songs.Any(s => s.Title == "Broken Stars") && next.Songs.Any(s => s.Favorite) && Directory.Exists(song));
        File.Move(Path.Combine(song, "2.aff"), Path.Combine(song, "disabled.aff"));
        check("缺失的原文件仍保留在列表，根目录持久化",
            new ChartLibrary(database, root).Scan() is { Root: var persisted, Songs: var records } && persisted == other && records.Any(s => s.Missing && s.Title == "秋之歌"));
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Drop(MainWindow main, string[] folders)
    {
        var button = main.FindControl<Button>("ProjectButton")!;
        var transfer = new DataTransfer();
        foreach (var path in folders)
        {
            var item = main.StorageProvider.TryGetFolderFromPathAsync(new Uri(path));
            PumpUntil(() => item.IsCompleted);
            transfer.Add(DataTransferItem.CreateFile(item.Result!));
        }
        button.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, transfer, button, new Point(4, 4), KeyModifiers.None)
        { DragEffects = DragDropEffects.Copy | DragDropEffects.Move });
    }

    public static void Run(MainWindow main, MainWindowViewModel host, IClassicDesktopStyleApplicationLifetime desktop, Action<string, bool> check)
    {
        CheckDisk(check);
        CheckPreview(check);
        CoverSaveSmoke.Run(Temp, check);
        LibraryExportSmoke.Run(Temp, check);
        var shell = Path.Combine(Temp, "export", "shell");
        var backgrounds = Directory.CreateDirectory(Path.Combine(shell, "img", "bg")).FullName;
        File.WriteAllText(Path.Combine(backgrounds, "base_light.jpg"), "fixture");
        File.Copy(Path.Combine(shell, "songs", "test", "base.jpg"), Path.Combine(backgrounds, "another.jpg"));
        File.WriteAllText(Path.Combine(shell, "songs", "packlist"),
            """{"packs":[{"id":"base"},{"id":"winter","name_localized":{"en":"Winter 2026"}}]}""");
        File.WriteAllText(Path.Combine(Temp, "library-exports.json"),
            System.Text.Json.JsonSerializer.Serialize(new { shell = Path.Combine(shell, "songs") }));
        string root = Path.Combine(Temp, "谱面");
        string a = Chart(Path.Combine(root, "自制谱"), "996", """{"title_localized":{"en":"996","zh-Hans":"九九六"},"artist":"李化禹","difficulties":[{"ratingClass":2,"rating":9,"ratingPlus":true},{"ratingClass":3,"rating":10,"chartDesigner":"Echo","jacketDesigner":"Mio"}]}""");
        File.Copy(Path.Combine(a, "2.aff"), Path.Combine(a, "3.aff"));
        File.SetLastWriteTime(Path.Combine(a, "3.aff"), new DateTime(2025, 2, 2, 12, 30, 0));
        Chart(Path.Combine(root, "自制谱"), "Last Fireworks", """{"artist":"Kohta Imafuku"}""");
        Chart(Path.Combine(root, "合作谱"), "葬歌", """{"artist":"ilem"}""");
        var x = Chart(Path.Combine(Temp, "下载"), "xday2k", """{"title_localized":{"en":"X-DAY2000","ja":"テスト"},"artist":"LindaAI-CUE","bpm":"190","bpm_base":190,"audioPreview":25411,"audioPreviewEnd":42352,"difficulties":[{"ratingClass":2,"rating":10,"chartDesigner":"tester"}]}""");
        AudioFixture(x, false);
        var b = Chart(Path.Combine(Temp, "其他"), "脑壳疼", """{"artist":"ilem"}""");
        File.WriteAllText(Path.Combine(b, "base_256.jpg"), "invalid cover");
        var button = main.FindControl<Button>("ProjectButton")!;
        Click(button);
        var lib = desktop.Windows.OfType<LibraryWindow>().Single();
        PumpUntil(() => !lib.Working);
        Click(button);
        PumpUntil(() => !lib.Working);
        var songs = lib.FindControl<ListBox>("Songs")!;
        var sections = lib.FindControl<ListBox>("Locations")!;
        check("谱面库入口单实例，保持工程面板折叠", !host.HasLeftPanel && songs.ItemCount == 3 &&
            desktop.Windows.OfType<LibraryWindow>().Single() == lib && DragDrop.GetAllowDrop(button));
        Drop(main, [x, b]);
        PumpUntil(() => desktop.Windows.OfType<LibraryDialog>().Any() || !lib.Working);
        var dialog = desktop.Windows.OfType<LibraryDialog>().Single();
        check("批量拖入后先收录，一次询问，默认保留原位",
            songs.ItemCount == 5 && dialog.FindControl<Button>("CancelButton")!.IsDefault && ChartLibraryCount() == 5);
        dialog.UpdateLayout();
        Preview(dialog, "library-import");
        dialog.Close();
        PumpUntil(() => !lib.Working);
        check("关闭对话框保留外部引用", Directory.Exists(x) && songs.SelectedItem is LibraryRow { External: true });
        lib.UpdateLayout();
        Preview(lib, "library");
        var localizedRow = songs.Items.OfType<LibraryRow>().Single(row => row.Folder == a);
        string sourceSlst = Slst.For(localizedRow.Song).ToJsonString();
        check("简体中文优先显示已有中文曲名", localizedRow.DisplayTitle == "九九六");
        var selectedSong = songs.SelectedItem;
        var saved = host.Preferences.Clone();
        var english = saved.Clone();
        english.Appearance.Language = Ao.Core.Localization.Loc.English;
        host.CommitPreferences(english);
        Dispatcher.UIThread.RunJobs();
        lib.UpdateLayout();
        check("切换语言保留谱面库选区和自定义文件夹名称", songs.SelectedItem == selectedSong &&
            sections.Items.Cast<LibrarySection>().Any(s => s.Label == "All charts") &&
            sections.Items.Cast<LibrarySection>().Any(s => s.Label == "自制谱"));
        check("切换到英文只改变显示曲名，SLST 序列化完全一致",
            localizedRow.DisplayTitle == "996" && sourceSlst == Slst.For(localizedRow.Song).ToJsonString());
        Preview(lib, "library-en");
        host.CommitPreferences(saved);
        Dispatcher.UIThread.RunJobs();
        lib.UpdateLayout();
        var row = songs.GetVisualDescendants().OfType<ListBoxItem>().First();
        check("列表行高 62，显示单曲标题", Math.Abs(row.Bounds.Height - 62) < 1 &&
            songs.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "X-DAY2000"));
        check("详情栏跟随当前难度", lib.FindControl<TextBlock>("Designer")!.Text == "tester" &&
            lib.FindControl<TextBlock>("Modified")!.Text == File.GetLastWriteTime(Path.Combine(x, "2.aff")).ToString("yyyy-MM-dd HH:mm"));
        void ToggleRoot()
        {
            lib.UpdateLayout();
            Click(sections.GetVisualDescendants().OfType<Button>().First(btn => btn.Name == "ExpandFolder" && btn.DataContext is LibrarySection { IsRoot:true }));
        }
        ToggleRoot();
        check("收起根目录保留外部引用及选曲", !sections.Items.OfType<LibrarySection>().Any(s => s.IsCategory)
            && sections.Items.OfType<LibrarySection>().Any(s => s.Kind == SectionKind.Parent) && ((LibraryRow)songs.SelectedItem!).Folder == x);
        ToggleRoot();
        check("重新展开根目录", sections.Items.OfType<LibrarySection>().Any(s => s.IsCategory));
        var modes = lib.FindControl<TabStrip>("ViewMode")!;
        foreach (int mode in new[] { 0, 2, 3, 4, 1 })
        {
            modes.SelectedIndex = mode;
            Dispatcher.UIThread.RunJobs();
            lib.UpdateLayout();
            var firstRow = songs.GetRealizedContainers().First();
            check($"切换视图 {mode} 保留定位、布局与行高 {firstRow.Bounds.Size}",
                ((LibraryRow)songs.SelectedItem!).Folder == x && (mode >= 2
                ? songs.ItemsPanelRoot is WrapPanel && firstRow.Bounds.Width < 260
                : Math.Abs(firstRow.Bounds.Height - (mode == 0 ? 34 : 62)) < 1));
            if (mode is 2 or 3 or 4) Preview(lib, "library-mode" + mode);
        }
        var search = lib.FindControl<TextBox>("Search")!;
        ToggleRoot();
        search.Text = "996";
        Dispatcher.UIThread.RunJobs();
        check("搜索临时展开目录树", sections.Items.Cast<LibrarySection>().Any(s => s.Label == "自制谱"));
        Click(lib.FindControl<WrapPanel>("LevelTabs")!.Children.OfType<Button>().Last());
        check("切换难度更新谱师、曲绘、时间与打开目标", lib.FindControl<TextBlock>("Designer")!.Text == "Echo" &&
            lib.FindControl<TextBlock>("Illustrator")!.Text == "Mio" && lib.FindControl<TextBlock>("Modified")!.Text == "2025-02-02 12:30" &&
            lib.FindControl<ComboBox>("LevelPicker")!.SelectedItem is Difficulty { Number: 3 });
        search.Text = "";
        Dispatcher.UIThread.RunJobs();
        check("清空搜索恢复目录折叠", !sections.Items.Cast<LibrarySection>().Any(s => s.IsCategory));
        ToggleRoot();
        search.Text = "x2k";
        Dispatcher.UIThread.RunJobs();
        lib.UpdateLayout();
        check("搜索省略字母与标点", songs.ItemCount == 1 && ((LibraryRow)songs.SelectedItem!).Folder == x);
        Click(songs.GetVisualDescendants().OfType<Button>().First(btn => btn.Name == "FavoriteButton" && btn.IsEffectivelyVisible));
        PumpUntil(() => !lib.Working);
        search.Text = "";
        Dispatcher.UIThread.RunJobs();
        sections.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        check("收藏筛选跨越存放位置", songs.ItemCount == 1 && songs.SelectedItem is LibraryRow { Favorite: true, External: true });
        sections.SelectedIndex = 0;
        Drop(main, [x]);
        PumpUntil(() => !lib.Working);
        check("再次拖入直接定位，未弹出移动确认", songs.ItemCount == 5 &&
            !desktop.Windows.OfType<LibraryDialog>().Any() && ((LibraryRow)songs.SelectedItem!).Folder == x);
        CoverEditorSmoke.Run(lib, desktop, x, check);
        host.CommitPreferences(english);
        Dispatcher.UIThread.RunJobs();
        Click(lib.FindControl<Button>("SlstButton")!);
        PumpUntil(() => desktop.Windows.OfType<SlstWindow>().Any() || !lib.Working);
        var editor = desktop.Windows.OfType<SlstWindow>().Single();
        PumpUntil(() => editor.FindControl<Button>("BgOptions")!.IsEnabled);
        check("编辑器读取已选壳子的曲包与背景", editor.FindControl<Button>("PackOptions")!.IsEnabled &&
            editor.FindControl<TextBox>("BackgroundId")!.Text == "base_light" &&
            editor.FindControl<TextBox>("Pack")!.Text == "base");
        editor.UpdateLayout();
        Preview(editor, "library-slst");
        var tabs = editor.FindControl<TabStrip>("Pages")!;
        tabs.SelectedIndex = 3;
        foreach (bool pack in new[] { true, false })
        {
            Click(editor.FindControl<Button>(pack ? "PackOptions" : "BgOptions")!);
            PumpUntil(() => desktop.Windows.OfType<ShellChoiceWindow>().Any());
            var pick = desktop.Windows.OfType<ShellChoiceWindow>().Single();
            var list = pick.FindControl<ListBox>("Choices")!;
            if (!pack) pick.FindControl<CheckBox>("ShowAll")!.IsChecked = true;
            pick.FindControl<TextBox>("Filter")!.Text = pack ? "Winter 2026" : "another";
            Dispatcher.UIThread.RunJobs();
            check("可从已有 ID 改选其他" + (pack ? "曲包" : "背景"), list.ItemCount == 1 && list.SelectedItem is ShellChoice);
            Click(pick.FindControl<Button>("Confirm")!);
            PumpUntil(() => editor.FindControl<TextBox>(pack ? "Pack" : "BackgroundId")!.Text == (pack ? "winter" : "another"));
        }
        editor.UpdateLayout();
        PumpUntil(() => editor.FindControl<LibraryCover>("BackgroundPreview")!.Source != null);
        Preview(editor, "library-shell");
        tabs.SelectedIndex = 2;
        var wave = editor.FindControl<PreviewWave>("Wave")!;
        PumpUntil(() => wave.Audio != null);
        editor.FindControl<TextBox>("Begin")!.Text = "2100";
        editor.FindControl<TextBox>("End")!.Text = "9200";
        Dispatcher.UIThread.RunJobs();
        check("试听毫秒输入与选区同步", wave.Range == new PreviewRange(2100, 9200));
        wave.Playhead = 3250;
        wave.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.I });
        check("I 标记起点", editor.FindControl<TextBox>("Begin")!.Text == "3250");
        var pointer = new Pointer(179, PointerType.Mouse, true);
        double Pixel(double ms) => Math.Round(10 + ms * (wave.Bounds.Width - 20) / 13000);
        int TimeAtPixel(double ms) => (int)Math.Round((Pixel(ms) - 10) * 13000 / (wave.Bounds.Width - 20));
        void Drag(double from, double to)
        {
            Point At(double ms) => new(Pixel(ms), 60);
            wave.RaiseEvent(new PointerPressedEventArgs(wave, pointer, wave, At(from), 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            wave.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, wave, pointer, wave, At(to), 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            wave.RaiseEvent(new PointerReleasedEventArgs(wave, pointer, wave, At(to), 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        }
        Drag(9200, 9800);
        var dragged = new PreviewRange(3250, TimeAtPixel(9800));
        check("拖动终点只改变结束时间", wave.Range == dragged);
        Drag(5200, 6200);
        dragged = dragged.Slide(TimeAtPixel(6200) - TimeAtPixel(5200), 13000);
        check("拖动中间保持区间长度", wave.Range == dragged);
        Drag(dragged.Start, 3600);
        dragged = dragged with { Start = TimeAtPixel(3600) };
        check("拖动起点双向回填输入框", editor.FindControl<TextBox>("Begin")!.Text == dragged.Start.ToString() && wave.Range == dragged);
        wave.RaiseEvent(new PointerWheelEventArgs(wave, pointer, wave, new Point(302, 50), 4,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, 1)));
        check("放大波形不改变选区", wave.VisibleDuration < 13000 && wave.Range == dragged);
        Click(editor.FindControl<Button>("FitWave")!);
        check("全曲恢复波形", wave.VisibleDuration == 13000);
        editor.UpdateLayout();
        Preview(editor, "library-wave");
        tabs.SelectedIndex = 1;
        editor.FindControl<TextBox>("SongTitle")!.Text = "X-DAY2000 (Edit)";
        editor.FindControl<StackPanel>("Levels")!.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 3;
        Click(editor.FindControl<Button>("Mode")!);
        var raw = editor.FindControl<TextBox>("Raw")!;
        check("SLST 表单可导出为 JSON 并保留曲名", raw.IsVisible && raw.Text!.Contains("X-DAY2000 (Edit)"));
        var edited = raw.Text!;
        var noEnglish = Slst.ParseOne(edited);
        noEnglish["title_localized"]!.AsObject().Remove("en");
        raw.Text = noEnglish.ToJsonString();
        Click(editor.FindControl<Button>("Mode")!);
        check("缺少英文曲名时表单不以显示曲名代填", !raw.IsVisible &&
            string.IsNullOrEmpty(editor.FindControl<TextBox>("SongTitle")!.Text));
        Click(editor.FindControl<Button>("Mode")!);
        check("表单往返不新增英文曲名字段", raw.IsVisible &&
            JsonNode.DeepEquals(Slst.ParseOne(raw.Text!)["title_localized"], noEnglish["title_localized"]));
        raw.Text = edited;
        Click(editor.FindControl<Button>("Save")!);
        PumpUntil(() => !lib.Working);
        var savedSong = ChartLibrary.Create().Scan().Songs.Single(s => s.Folder == x);
        check("重新打开保留试听区间", savedSong.PreviewStart == dragged.Start && savedSong.PreviewEnd == dragged.End);
        check("实际保存新曲包和新背景 ID", savedSong.Pack == "winter" && savedSong.Background == "another");
        Click(lib.FindControl<Button>("SlstButton")!);
        PumpUntil(() => desktop.Windows.OfType<SlstWindow>().Any());
        var again = desktop.Windows.OfType<SlstWindow>().Single();
        PumpUntil(() => again.FindControl<Button>("PackOptions")!.IsEnabled);
        check("重新打开编辑器不受下拉过滤影响", again.FindControl<TextBox>("Pack")!.Text == "winter" &&
            again.FindControl<TextBox>("BackgroundId")!.Text == "another");
        again.Close();
        PumpUntil(() => !lib.Working);
        check("表单编辑单曲、配置导出难度，保持其他语种和原谱面不变", savedSong.EnglishTitle == "X-DAY2000 (Edit)" &&
              savedSong.LocalizedTitles["ja"] == "テスト" &&
              savedSong.Destination(2) == 3 && File.Exists(Path.Combine(x, "2.aff")) &&
              !File.ReadAllText(Path.Combine(x, "slst.txt")).Contains("Edit"));
        songs.SelectedItems!.Add(songs.Items.OfType<LibraryRow>().First(r => r.Folder == b));
        modes.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        check("Ctrl 多选后可以批量导出，隐藏单首操作", songs.SelectedItems.Count == 2 &&
            !lib.FindControl<Button>("SlstButton")!.IsEnabled && lib.FindControl<TextBlock>("ExportText")!.Text!.Contains("2"));
        host.CommitPreferences(saved);
        Dispatcher.UIThread.RunJobs();
        check("切回中文保留全部已选谱面", songs.SelectedItems.Count == 2);
        modes.SelectedIndex = 1;
        songs.SelectedItems.Remove(songs.Items.OfType<LibraryRow>().First(r => r.Folder == b));
        Click(lib.FindControl<Button>("MoveButton")!);
        PumpUntil(() => desktop.Windows.OfType<LibraryDialog>().Any());
        Click(desktop.Windows.OfType<LibraryDialog>().Single().FindControl<Button>("CancelButton")!);
        PumpUntil(() => !lib.Working);
        check("取消移动不影响文件或收藏", Directory.Exists(x) && Directory.Exists(a) && ((LibraryRow)songs.SelectedItem!).Favorite);
        lib.Close();
        Dispatcher.UIThread.RunJobs();
        int ChartLibraryCount() => ChartLibrary.Create().Scan().Songs.Length;
    }

    public static void CheckActive(MainWindow main, IClassicDesktopStyleApplicationLifetime desktop, Action<string, bool> check)
    {
        string path = Path.GetDirectoryName(ActiveChart())!;
        Drop(main, [path]);
        var lib = desktop.Windows.OfType<LibraryWindow>().Single();
        PumpUntil(() => desktop.Windows.OfType<LibraryDialog>().Any() || !lib.Working);
        var dialog = desktop.Windows.OfType<LibraryDialog>().Single();
        check("A+ 占用阻止移动，保留引用", dialog.FindControl<TextBlock>("Explanation")!.Text!.Contains("被 A+ 占用") &&
            !dialog.FindControl<Button>("CancelButton")!.IsVisible && Directory.Exists(path));
        dialog.Close();
        PumpUntil(() => !lib.Working);
        Click(main.FindControl<Button>("ProjectButton")!);
        PumpUntil(() => !lib.Working);
        check("打开谱面库自动定位当前 A+ 工程", lib.FindControl<ListBox>("Songs")!.SelectedItem is LibraryRow { Active: true, External: true });
        lib.UpdateLayout();
        Preview(lib, "library-active");
        var overview = ((MainWindowViewModel)main.DataContext!).Overview;
        AudioFixture(path, true);
        var original = """{"id":"Aurora","custom":"preserve","difficulties":[{"ratingClass":2,"rating":9},{"ratingClass":3,"rating":10,"chartDesigner":"Mio"}]}""";
        File.WriteAllText(Path.Combine(path, "slst.txt"), original);
        overview.SetTimeRange(400, 4400);
        var canvas = main.GetVisualDescendants().OfType<OverviewCanvas>().Single();
        var right = new Pointer(183, PointerType.Mouse, true);
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, right, canvas, new Point(15, 92), 3,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased),
            KeyModifiers.None, MouseButton.Right));
        Dispatcher.UIThread.RunJobs();
        check("导览右键菜单提供设为试听片段", canvas.RangeMenu.IsOpen && canvas.RangeMenu.Items.Count == 1);
        if (canvas.RangeMenu.IsOpen)
        {
            var option = canvas.RangeMenu.Items.Cast<MenuItem>().Single();
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            canvas.RangeMenu.Close();
        }
        else _ = overview.RequestPreviewAsync(overview.State!.ChartId, overview.TimeRange!.Value);
        PumpUntil(() => desktop.Windows.OfType<SlstWindow>().Any());
        var editor = desktop.Windows.OfType<SlstWindow>().Single();
        var wave = editor.FindControl<PreviewWave>("Wave")!;
        PumpUntil(() => wave.Audio != null);
        check("导览选段进入试听页，AudioOffset 只加一次", wave.Range == new PreviewRange(525, 4525) &&
            editor.FindControl<TabStrip>("Pages")!.SelectedIndex == 2);
        if (OperatingSystem.IsWindows() && WaveOutDeviceCount() > 0)
        {
            PumpUntil(() => wave.Playhead > 525);
            var play = editor.FindControl<Button>("Play")!;
            Click(play);
            check("静音输出能播放和暂停", play.Content?.ToString() == "继续");
            Click(play);
            check("试听暂停后可继续", play.Content?.ToString() == "暂停");
        }
        Click(editor.FindControl<Button>("Save")!);
        PumpUntil(() => !lib.Working);
        check("试听片段持久化至谱面库", ChartLibrary.Create().ReadSong(path) is { PreviewStart:525, PreviewEnd:4525 });
        var expected = Slst.ParseOne(original);
        expected["audioPreview"] = 525;
        expected["audioPreviewEnd"] = 4525;
        check("导览只改起止时间，保留扩展字段和缺少对应文件的难度",
            JsonNode.DeepEquals(expected, Slst.ParseOne(ChartLibrary.Create().ReadSong(path).Slst!)) &&
            File.ReadAllText(Path.Combine(path, "slst.txt")) == original);
        string source = Chart(Path.Combine(Temp, "下载"), "ToLibrary");
        Drop(main, [source]);
        PumpUntil(() => desktop.Windows.OfType<LibraryDialog>().Any() || !lib.Working);
        Click(desktop.Windows.OfType<LibraryDialog>().Single().FindControl<Button>("AcceptButton")!);
        PumpUntil(() => !lib.Working);
        string managed = Path.Combine(Temp, "谱面", "ToLibrary");
        check("拖入未占用的谱面并确认移动，列表与磁盘同步", !Directory.Exists(source) &&
            File.Exists(Path.Combine(managed, "2.aff")) && lib.FindControl<ListBox>("Songs")!.SelectedItem is LibraryRow { External: false });
        lib.Close();
        Dispatcher.UIThread.RunJobs();
        Click(main.FindControl<Button>("ProjectButton")!);
        lib = desktop.Windows.OfType<LibraryWindow>().Single();
        PumpUntil(() => !lib.Working);
        check("重开谱面库保留移动后的单条记录", lib.FindControl<ListBox>("Songs")!.Items.OfType<LibraryRow>()
            .Count(r => !r.External && r.Folder == managed) == 1);
        lib.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        lib.Width = lib.MinWidth;
        Dispatcher.UIThread.RunJobs();
        lib.UpdateLayout();
        Preview(lib, "library-light");
        lib.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
