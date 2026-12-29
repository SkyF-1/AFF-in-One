using Ao.App.Shortcuts;
using Ao.App.ViewModels;
using Ao.Bridge.V6;
using Ao.Core.Session;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ao.App.Views;

/// <summary>主窗口与其浮动窗口共用的全局快捷键。</summary>
internal static class WindowShortcuts
{
    internal static void Attach(Window window, Func<MainWindowViewModel?> host)
    {
        var native = new NativeKeys(host);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (native.IsHeld(e.Key)) { e.Handled = true; return; }
            if (e.Key == Key.Escape && e.Source is OverviewCanvas canvas && canvas.CancelRangeDrag())
            {
                e.Handled = true;
                return;
            }
            var modifiers = e.Source is OverviewCanvas overview ? overview.ShortcutModifiers(e.KeyModifiers) : e.KeyModifiers;
            HandlePreviewKeyDown(e, modifiers, host());
            if (!e.Handled) native.Press(e, modifiers);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (native.Release(e.Key)) e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (InputBlocked(e.Source)) native.Reset();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Activated += (_, _) => native.Refresh();
        window.Deactivated += (_, _) =>
        {
            (window.FocusManager?.GetFocusedElement() as OverviewCanvas)?.ResetRangeShift();
            native.Reset();
        };
        window.Closed += (_, _) => native.Reset();
    }

    private static bool InputBlocked(object? source) => source is Visual visual &&
        visual.GetSelfAndVisualAncestors().Any(v => v is TextBox or NumericUpDown or MenuBase or MenuItem or
            ComboBox { IsDropDownOpen: true } or Popup { IsOpen: true });

    // 每个普通窗口只负责自己按下的键。切换窗口或关闭时，不能把未收到的 KeyUp 留在 A+。
    private sealed class NativeKeys
    {
        private sealed class PressedKey(ShortcutBindingDto binding)
        {
            internal readonly ShortcutBindingDto Binding = binding;
            internal bool Sent, Released;
        }

        private readonly Func<MainWindowViewModel?> _host;
        private readonly Dictionary<Key, PressedKey> _held = new();
        private int _generation;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        private ArcadeSession? _session;
        private ChartSession? _chart;

        internal NativeKeys(Func<MainWindowViewModel?> host)
        {
            _host = host;
            _timer.Tick += (_, _) =>
            {
                if (_session?.CurrentChart != _chart || _chart?.Ended.IsCancellationRequested != false) Reset();
                else Send("keep", null);
            };
        }

        internal async void Refresh()
        {
            if (_host()?.ShortcutSession is not { } session) return;
            try { await session.RefreshNativeShortcutsAsync(CancellationToken.None); }
            catch (Exception ex) { if (session.IsConnected) _host()?.Log.Append(Loc.Get("Shortcut.CouldNotLoadAShortcuts") + BridgeText.Describe(ex)); }
        }

        internal bool IsHeld(Key key) => _held.ContainsKey(key);

        internal async void Press(KeyEventArgs e, KeyModifiers modifiers)
        {
            var host = _host();
            if (host?.ShortcutSession is not { NativeShortcuts: { } bindings, CurrentChart: { } chart } session ||
                (modifiers & KeyModifiers.Meta) != 0 || InputBlocked(e.Source) ||
                ShortcutGestureHelper.ReservedGestures.Any(g => g.Key == e.Key && g.KeyModifiers == modifiers)) return;
            if (e.Source is Button && e.Key is Key.Space or Key.Enter ||
                e.Source is ComboBox or ListBoxItem or Slider && e.Key is Key.Space or Key.Enter or Key.Up or Key.Down or Key.Left or Key.Right) return;
            string? name = e.PhysicalKey switch
            {
                PhysicalKey.NumPadEnter => "NumpadEnter",
                PhysicalKey.NumPadEqual => "NumpadEquals",
                >= PhysicalKey.NumPad0 and <= PhysicalKey.NumPad9 => "Numpad" + (e.PhysicalKey - PhysicalKey.NumPad0),
                _ => ShortcutGestureHelper.ToUnityKeyName(e.Key)
            };
            if (name == null) return;
            var binding = bindings.FirstOrDefault(b => b.Key == name && b.Ctrl == modifiers.HasFlag(KeyModifiers.Control) &&
                b.Shift == modifiers.HasFlag(KeyModifiers.Shift) && b.Alt == modifiers.HasFlag(KeyModifiers.Alt));
            if (binding == null) return;
            if (_chart != null && _chart != chart) Reset();
            _session = session;
            _chart = chart;
            var press = new PressedKey(binding);
            _held.Add(e.Key, press);
            e.Handled = true;
            int generation = _generation;
            if (binding.Action is not ("Play When Holding" or "Preview When Holding" or "Play Or Pause") &&
                !await host.WaitForSelectionAsync()) return;
            if (generation != _generation || chart.Ended.IsCancellationRequested || host.ShortcutSession != session) return;

            // 极快的点按可能在粘贴回执之前就松开。保持按下、松开次序，不延迟已按下键的释放。
            press.Sent = true;
            Send("down", binding);
            if (press.Released) Send("up", binding);
            else _timer.Start();
        }

        internal bool Release(Key key)
        {
            if (!_held.Remove(key, out var press)) return false;
            press.Released = true;
            if (press.Sent) Send("up", press.Binding);
            if (_held.Count == 0) _timer.Stop();
            return true;
        }

        internal void Reset()
        {
            ++_generation;
            if (_held.Count > 0) Send("reset", null);
            _held.Clear();
            _timer.Stop();
            _chart = null;
            _session = null;
        }

        private async void Send(string kind, ShortcutBindingDto? binding)
        {
            if (_session is not { } session || _chart is not { } chart || chart.Ended.IsCancellationRequested) return;
            try { await session.ForwardNativeShortcutAsync(chart, kind, binding); }
            catch (Exception ex)
            {
                if (!chart.Ended.IsCancellationRequested && kind == "down")
                {
                    _host()?.Log.Append(Loc.Get("Shortcut.AShortcutNotExecuted") + BridgeText.Describe(ex));
                    Refresh();
                }
            }
        }
    }

    /// <summary>在隧道阶段处理快捷键，优先于文本框等控件。</summary>
    /// <param name="e">键盘事件。</param>
    /// <param name="modifiers">扣除框选手势占用的 Shift 后的修饰键。</param>
    /// <param name="viewModel">主窗口视图模型。</param>
    private static void HandlePreviewKeyDown(KeyEventArgs e, KeyModifiers modifiers, MainWindowViewModel? viewModel)
    {
        if (viewModel == null) return;

        bool textInput = InputBlocked(e.Source);
        if (!textInput && viewModel.TryHandleEditShortcut(e.Key, modifiers))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5)
        {
            if (viewModel.ConnectCommand.CanExecute(null))
            {
                viewModel.ConnectCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if ((modifiers & KeyModifiers.Control) == 0) return;
        bool shift = (modifiers & KeyModifiers.Shift) != 0;

        switch (e.Key)
        {
            case Key.Z when shift && viewModel.RedoCommand.CanExecute(null):
                viewModel.RedoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Z when viewModel.UndoCommand.CanExecute(null):
                viewModel.UndoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.X when !shift && !textInput && viewModel.CutCommand.CanExecute(null):
                viewModel.CutCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.C when !shift && !textInput && viewModel.CopyCommand.CanExecute(null):
                viewModel.CopyCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.V when !shift && !textInput && viewModel.PasteCommand.CanExecute(null):
                viewModel.PasteCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemComma:
                viewModel.OpenPreferencesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.O:
                viewModel.RequestOpenChartFile();
                e.Handled = true;
                break;
            case Key.Y when viewModel.RedoCommand.CanExecute(null):
                viewModel.RedoCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.R when viewModel.RefreshCommand.CanExecute(null):
                viewModel.RefreshCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
