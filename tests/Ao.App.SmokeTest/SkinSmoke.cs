using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Preferences;
using Ao.Core.Skins;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static WindowLifecycleSmoke;

internal static class SkinSmoke
{
    // 只在 Program 设置的临时配置目录内安装、更新和删除样本。
    internal static void Run(Action<string, bool> check, string path)
    {
        var app = (Ao.App.App)Application.Current!;
        var desktop = (IClassicDesktopStyleApplicationLifetime)app.ApplicationLifetime!;
        var main = (MainWindow)desktop.MainWindow!;
        var model = (MainWindowViewModel)main.DataContext!;
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
        });
        using var bridge = new SelectionFilterBridge();
        var skin = SkinCatalog.Read(path);
        void Paint()
        {
            Dispatcher.UIThread.RunJobs();
            foreach (var win in desktop.Windows.ToArray()) win.UpdateLayout();
        }
        bool Active() => app.InterfaceSkins.CurrentId == skin.Id;
        bool UsesPalette(IReadOnlyDictionary<string,string> palette) =>
            main.Background is ISolidColorBrush b && b.Color == Color.Parse(palette["AppBackground"]) &&
            main.TryFindResource("SkinTitleArt", main.ActualThemeVariant, out var title) && title is DrawingBrush;
        bool UsesPrimary(IReadOnlyDictionary<string, string> palette)
        {
            var content = main.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ApplyEditButton")
                .GetVisualDescendants().OfType<ContentPresenter>().First();
            return content.Background is ISolidColorBrush bg && bg.Color == Color.Parse(palette["PrimaryBrush"]) &&
                content.Foreground is ISolidColorBrush fg && fg.Color == Color.Parse(palette["PrimaryForeground"]);
        }
        PreferencesWindow Open()
        {
            model.OpenPreferencesCommand.Execute(null);
            Paint();
            return desktop.Windows.OfType<PreferencesWindow>().Single();
        }

        main.Show();
        Paint();
        var original = main.Background;
        check("无外部皮肤时使用默认资源", app.InterfaceSkins.CurrentId == "" && original != null);
        model.Preferences.Connection.Host = "127.0.0.1";
        model.Preferences.Connection.Port = bridge.Port;
        model.ConnectCommand.Execute(null);
        WindowLifecycleSmoke.PumpUntil(() => model.IsConnected && !model.Busy && model.Overview.Scene != null);
        model.ApplyLayout(LayoutPreset.Standard);
        Paint();
        var scene = model.Overview.Scene;
        var dialog = Open();
        var vm = (PreferencesViewModel)dialog.DataContext!;
        vm.RequestSkinImport(path);
        vm.ThemeIndex = (int)ThemePreference.Light;
        Paint();
        var picker = dialog.FindControl<ComboBox>("SkinPicker")!;
        check("导入后即时预览，选中已安装包", Active() && picker.SelectedIndex > 0 && vm.CanRemoveSkin &&
            vm.SkinId == skin.Id && !vm.HasError && UsesPalette(skin.Light));
        if (!Active()) throw new InvalidOperationException(vm.ErrorMessage + model.Log.Latest);
        Preview(dialog, "skin-settings");
        vm.RequestSkinImport(Path.Combine(SettingsPaths.ConfigDirectory, "missing.aoskin"));
        check("无效导入保留已选皮肤并显示错误", vm.HasError && vm.SkinId == skin.Id && Active());
        vm.RequestSkinImport(path);
        check("同 ID 更新需确认，未确认时不可保存", vm.HasSkinConfirmation && !vm.CanSave);
        vm.CancelSkinAction();
        vm.RequestSkinImport(path);
        vm.ConfirmSkinAction();
        Paint();
        check("确认同 ID 更新后保留选中状态", !vm.HasSkinConfirmation && vm.CanSave && vm.SkinId == skin.Id &&
            picker.SelectedIndex == vm.SkinIndex);
        dialog.Close();
        Paint();
        check("取消预览恢复默认，保留已安装的文件", !Active() && main.Background == original &&
            new SkinCatalog().Discover().Any(s => s.Id == skin.Id));

        dialog = Open();
        vm = (PreferencesViewModel)dialog.DataContext!;
        picker = dialog.FindControl<ComboBox>("SkinPicker")!;
        picker.SelectedIndex = vm.SkinOptions.ToList().FindIndex(s => s.Label.StartsWith(skin.Name + " ", StringComparison.Ordinal));
        vm.ThemeIndex = (int)ThemePreference.Light;
        vm.SelectedLanguage = vm.LanguageOptions.Single(option => option.Id == Ao.Core.Localization.Loc.English);
        vm.ApplyCommand.Execute(null);
        Paint();
        check("切换英文保留已选的外部皮肤、作者名称和主题", Active() && UsesPalette(skin.Light) &&
            vm.SkinId == skin.Id && picker.SelectedIndex > 0 && vm.ThemeIndex == (int)ThemePreference.Light &&
            vm.SkinOptions[picker.SelectedIndex].Label.StartsWith(skin.Name + " ", StringComparison.Ordinal));
        Paint();
        vm.ResetDefaultsCommand.Execute(null);
        check("恢复默认可预览", !Active());
        dialog.Close();
        Paint();
        var persisted = new PreferencesStore(SettingsPaths.PreferencesFile).Load(out var warning);
        check("应用后持久化，取消恢复已应用外观", warning == null && Active() && UsesPalette(skin.Light) &&
            persisted.Appearance.Skin == skin.Id && persisted.Appearance.Theme == ThemePreference.Light);
        Preview(main, "skin-light");
        check("浅色主按钮使用皮肤配色", UsesPrimary(skin.Light));
        model.CycleThemeCommand.Execute(null);
        Paint();
        check("主窗口切换深色保持皮肤，导览仍可用", Active() && UsesPalette(skin.Dark) &&
            model.Overview.Scene != null && scene != null);
        Preview(main, "skin-dark");
        check("深色主按钮使用皮肤配色", UsesPrimary(skin.Dark));
        dialog = Open();
        vm = (PreferencesViewModel)dialog.DataContext!;
        vm.MaxLinesText = "9950";
        vm.RequestSkinRemoval();
        Paint();
        Preview(dialog, "skin-remove");
        check("移除前保留皮肤", vm.HasSkinConfirmation && Active());
        vm.ConfirmSkinAction();
        Paint();
        check("确认移除后恢复默认，外部源文件不受影响", !Active() && vm.SkinIndex == 0 &&
            File.Exists(path) && !new SkinCatalog().Discover().Any(s => s.Id == skin.Id));
        dialog.Close();
        Paint();
        var removed = new PreferencesStore(SettingsPaths.PreferencesFile).Load(out warning);
        check("移除当前皮肤后取消，清除已保存的标识且不提交其他设置", warning == null &&
            removed.Appearance.Skin == "" && model.Preferences.Appearance.Skin == "" &&
            removed.Logs.MaxLines == persisted.Logs.MaxLines && !Active());
        check("缺包时不影响默认外观", app.InterfaceSkins.Apply(skin.Id) != null && !Active());
        main.Close();
        WindowLifecycleSmoke.PumpUntil(() => !main.IsVisible);
    }
}
