using Ao.App.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

internal static class TitleBarSmoke
{
    internal static void Check(Window window, Action<string, bool> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        check($"{window.Title} 已加载应用窗口图标", window.Icon is not null);
        var heading = window.GetVisualDescendants().OfType<WindowHeading>().Single();
        var area = heading.FindControl<Border>("DragArea")!;
        var centre = new Point(window.Bounds.Width / 2, 17);
        var target = WindowLifecycleSmoke.HitTest(window, centre, area);
        var close = window.InputHitTest(new Point(window.Bounds.Width - 24, 16)) as Visual;
        check($"{window.Title} 标题、图标和空白处可拖动，系统按钮除外",
            target == area && window.InputHitTest(new Point(20, 17)) == area &&
            window.InputHitTest(new Point(48, 17)) == area && close?.FindAncestorOfType<Button>(includeSelf: true) != null);
        if (target != area) return;

        // 截获本测试窗口收到的移动请求，避免启动依赖桌面鼠标的系统模态循环。
        int moves = 0;
        nint Observe(nint hwnd, uint msg, nint command, nint param, ref bool handled)
        {
            const int wmSysCommand = 0x0112, scMove = 0xF010;
            if (msg == wmSysCommand && ((int)command & 0xFFF0) == scMove)
            {
                moves++;
                handled = true;
            }
            return 0;
        }

        void Press(int clicks)
        {
            area.RaiseEvent(new PointerPressedEventArgs(area, new Pointer(121, PointerType.Mouse, true),
                window, centre, 1, new PointerPointProperties(RawInputModifiers.LeftMouseButton,
                    PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Win32Properties.AddWndProcHookCallback(window, Observe);
        try
        {
            Press(1);
            check($"{window.Title} 左键按下发出一次 Windows 移动请求", moves == 1);
            Press(2);
            if (window.CanResize && window.CanMaximize)
            {
                var margin = window.OffScreenMargin;
                var content = (Control)window.Content!;
                var position = content.TranslatePoint(default, window)!.Value;
                check("双击标题最大化，标题栏和底部内容都在屏幕内", window.WindowState == WindowState.Maximized &&
                    position.X >= margin.Left - 1 && position.Y >= margin.Top - 1 &&
                    position.X + content.Bounds.Width <= window.Bounds.Width - margin.Right + 1 &&
                    position.Y + content.Bounds.Height <= window.Bounds.Height - margin.Bottom + 1);
                Press(2);
            }
            check($"{window.Title} 双击后回到普通状态且不额外拖动", window.WindowState == WindowState.Normal && moves == 1);
        }
        finally
        {
            Win32Properties.RemoveWndProcHookCallback(window, Observe);
        }
    }
}
