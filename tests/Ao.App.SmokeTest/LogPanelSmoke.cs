using Ao.App.ViewModels;
using Ao.App.Views;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ShapePath = Avalonia.Controls.Shapes.Path;

internal static class LogPanelSmoke
{
    internal static void Check(Window window, MainWindowViewModel model, Action<string, bool> check)
    {
        var floating = window is FloatingPanelWindow;
        var log = model.Log;
        var hosts = window.GetVisualDescendants().OfType<PanelHost>().ToArray();
        var host = hosts.Single(h => (h.DataContext as PanelViewModel)?.Content == log);
        var box = host.GetVisualDescendants().OfType<TextBox>().Single();
        var copy = host.FindControl<Button>("CopyLogButton")!;
        var icon = (ShapePath)copy.Content!;
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        void Preview(string name)
        {
            Layout();
            using var image = new RenderTargetBitmap(PixelSize.FromSize(host.Bounds.Size, 1));
            image.Render(host);
            image.Save(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        }

        log.Clear();
        Layout();
        check("复制按钮只在日志面板显示，空日志禁用", !copy.IsEnabled && copy.IsVisible &&
            hosts.Count(h => h.FindControl<Button>("CopyLogButton")!.IsVisible) == 1);
        log.Append("已连接 Arcade-plus。");
        log.Append("已打开谱面  Aurora  ·  Future");
        log.Append("选中 12 个物件，其中 4 个 Arc。");
        log.Append("平移完成，已更新 4 个 Arc。");
        model.PreviewTheme(floating ? ThemePreference.Light : ThemePreference.Dark);
        Layout();

        var presenter = box.GetVisualDescendants().OfType<LogTextPresenter>().Single();
        var times = presenter.TextLayout.TextLines;
        check("时间戳单独着色，正文保留完整日志", times.Count == 4 &&
            times.All(line => line.TextRuns[0].Properties?.ForegroundBrush == presenter.TimestampBrush) &&
            times[0].TextRuns.Any(run => run.Properties?.ForegroundBrush == presenter.Foreground) &&
            presenter.TimestampBrush != presenter.Foreground && presenter.Text == log.Text && copy.IsEnabled);
        var pointer = new Pointer(123, PointerType.Mouse, true);
        var point = presenter.TranslatePoint(new Point(110, 12), window)!.Value;
        var target = WindowLifecycleSmoke.HitTest(window, point, presenter);
        check("日志文本可直接点击", target == presenter);
        if (target != presenter) return;
        target.RaiseEvent(new PointerPressedEventArgs(target, pointer, window, point, 1,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        target.RaiseEvent(new PointerReleasedEventArgs(target, pointer, window, point, 2,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        Layout();
        check("点击日志后保持只读且无焦点底框", box.IsReadOnly && box.IsFocused && box.CaretIndex > 0 &&
            !box.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "PART_BorderElement"));
        Preview(floating ? "log-light" : "log-dark");

        box.SelectionStart = log.Text.IndexOf("选中", StringComparison.Ordinal);
        box.SelectionEnd = log.Text.Length;
        Layout();
        var selected = log.Text[box.SelectionStart..];
        string? copied = null;
        // 截获 CopyingToClipboard，测试只在内存中检查内容。
        box.CopyingToClipboard += (_, e) => { e.Handled = true; copied = box.SelectedText; };
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Control });
        check("Ctrl+C 只复制跨行选区", selected.StartsWith("选中") && copied == selected &&
            presenter.SelectionStart == box.SelectionStart && presenter.SelectionEnd == box.SelectionEnd);

        copy.Focus(NavigationMethod.Pointer);
        host.CopyLogAsync(s => { copied = s; return Task.CompletedTask; }).GetAwaiter().GetResult();
        Layout();
        check("一键复制全部日志并保留手动选区", copied == log.Text && box.SelectedText == selected &&
            icon.Data == window.FindResource("CheckIcon"));
        Preview(floating ? "log-light-copied" : "log-dark-copied");
        if (!floating)
        {
            var deadline = Environment.TickCount64 + 3000;
            while (icon.Data == window.FindResource("CheckIcon") && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(20);
                Layout();
            }
            check("复制反馈自动恢复双纸张图标", icon.Data == window.FindResource("CopyIcon"));
        }
        host.CopyLogAsync(_ => Task.FromException(new IOException("测试剪贴板占用"))).GetAwaiter().GetResult();
        Layout();
        check("剪贴板忙时显示失败图标，不篡改日志", icon.Data == window.FindResource("AlertIcon") && log.Text == copied);
        log.Append(new string('A', 220) + string.Concat(Enumerable.Repeat(Environment.NewLine + "后续行", 30)));
        Layout();
        var scroll = box.GetVisualDescendants().OfType<ScrollViewer>().Single();
        check("长日志仍支持横向和纵向滚动", scroll.Extent.Width > scroll.Viewport.Width &&
            scroll.Extent.Height > scroll.Viewport.Height && presenter.Text == log.Text);
        log.Clear();
        Layout();
        check("清空后同步清除显示并禁用复制", string.IsNullOrEmpty(presenter.Text) && !copy.IsEnabled);
        model.PreviewTheme(model.Preferences.Appearance.Theme);
        Layout();
    }
}
