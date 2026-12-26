using Ao.Core.Navigation;
using Avalonia.Input;

namespace Ao.App.Shortcuts;

/// <summary>编辑快捷键的解析、显示与桥接键名转换。</summary>
public static class ShortcutGestureHelper
{
    // 录入和实际使用导航手势时必须按相同规则识别修饰键。
    internal static bool TryNavigationModifiers(KeyModifiers keys, out NavigationModifiers modifiers)
    {
        modifiers = (keys.HasFlag(KeyModifiers.Control) ? NavigationModifiers.Control : 0) |
                    (keys.HasFlag(KeyModifiers.Shift) ? NavigationModifiers.Shift : 0) |
                    (keys.HasFlag(KeyModifiers.Alt) ? NavigationModifiers.Alt : 0);
        return (keys & ~(KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt)) == 0;
    }

    internal static NavigationInput NavigationButton(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => NavigationInput.Left,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => NavigationInput.Middle,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => NavigationInput.Right,
        _ => NavigationInput.None
    };

    /// <summary>固定的系统/菜单快捷键，不能被编辑快捷键占用。</summary>
    public static IReadOnlyList<KeyGesture> ReservedGestures { get; } = new[]
    {
        new KeyGesture(Key.Z, KeyModifiers.Control),
        new KeyGesture(Key.Z, KeyModifiers.Control | KeyModifiers.Shift),
        new KeyGesture(Key.Y, KeyModifiers.Control),
        new KeyGesture(Key.X, KeyModifiers.Control),
        new KeyGesture(Key.C, KeyModifiers.Control),
        new KeyGesture(Key.V, KeyModifiers.Control),
        new KeyGesture(Key.O, KeyModifiers.Control),
        new KeyGesture(Key.R, KeyModifiers.Control),
        new KeyGesture(Key.OemComma, KeyModifiers.Control),
        new KeyGesture(Key.F5, KeyModifiers.None),
        new KeyGesture(Key.F, KeyModifiers.Alt),
        new KeyGesture(Key.E, KeyModifiers.Alt),
        new KeyGesture(Key.S, KeyModifiers.Alt),
        new KeyGesture(Key.W, KeyModifiers.Alt),
        new KeyGesture(Key.X, KeyModifiers.Alt),
        new KeyGesture(Key.O, KeyModifiers.Alt)
    };

    /// <summary>尝试解析保存的快捷键文本。</summary>
    /// <param name="text">快捷键文本；空字符串表示未设置。</param>
    /// <param name="gesture">解析结果。</param>
    /// <returns>是否解析成功。</returns>
    public static bool TryParse(string? text, out KeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text)) return false;

        try
        {
            // Enum.Parse 会把末尾的数字当作 Key 枚举数值；Ctrl+1 应明确解析为主键盘 D1。
            int separator = text.LastIndexOf('+');
            string keyName = text[(separator + 1)..].Trim();
            if (keyName.Length == 1 && keyName[0] is >= '0' and <= '9')
                text = text[..(separator + 1)] + "D" + keyName;
            gesture = KeyGesture.Parse(text);
            return IsSupportedKey(gesture.Key) &&
                   (gesture.KeyModifiers != KeyModifiers.None || gesture.Key is >= Key.A and <= Key.Z) &&
                   (gesture.KeyModifiers & KeyModifiers.Meta) == 0;
        }
        catch (Exception)
        {
            gesture = null;
            return false;
        }
    }

    /// <summary>判断一个键是否可用于编辑快捷键。</summary>
    /// <param name="key">按键。</param>
    /// <returns>是否支持。</returns>
    public static bool IsSupportedKey(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return true;
        if (key is >= Key.D0 and <= Key.D9) return true;
        if (key is >= Key.F1 and <= Key.F12) return true;

        return key is Key.Left or Key.Right or Key.Up or Key.Down
            or Key.Home or Key.End or Key.PageUp or Key.PageDown
            or Key.Space or Key.Enter or Key.Tab or Key.Delete or Key.Back;
    }

    /// <summary>把 Avalonia 按键转换为 Unity Input System 的 <c>Key</c> 枚举名。</summary>
    /// <param name="key">按键。</param>
    /// <returns>枚举名；不支持时返回 <c>null</c>。</returns>
    public static string? ToUnityKeyName(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return key.ToString();
        if (key is >= Key.D0 and <= Key.D9) return "Digit" + ((int)key - (int)Key.D0);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Numpad" + ((int)key - (int)Key.NumPad0);
        if (key is >= Key.F1 and <= Key.F24) return key.ToString();

        return key switch
        {
            Key.Left => "LeftArrow",
            Key.Right => "RightArrow",
            Key.Up => "UpArrow",
            Key.Down => "DownArrow",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Tab => "Tab",
            Key.Delete => "Delete",
            Key.Back => "Backspace",
            Key.Insert => "Insert",
            Key.Apps => "ContextMenu",
            Key.NumLock => "NumLock",
            Key.CapsLock => "CapsLock",
            Key.Scroll => "ScrollLock",
            Key.PrintScreen => "PrintScreen",
            Key.Pause => "Pause",
            Key.Escape => "Escape",
            Key.OemTilde => "Backquote",
            Key.OemMinus => "Minus",
            Key.OemPlus => "Equals",
            Key.OemOpenBrackets => "LeftBracket",
            Key.OemCloseBrackets => "RightBracket",
            Key.OemPipe or Key.OemBackslash => "Backslash",
            Key.OemSemicolon => "Semicolon",
            Key.OemQuotes => "Quote",
            Key.OemComma => "Comma",
            Key.OemPeriod => "Period",
            Key.OemQuestion => "Slash",
            Key.Add => "NumpadPlus",
            Key.Subtract => "NumpadMinus",
            Key.Divide => "NumpadDivide",
            Key.Multiply => "NumpadMultiply",
            Key.Decimal => "NumpadPeriod",
            _ => null
        };
    }

    /// <summary>把按键事件转换为可保存的快捷键文本。</summary>
    /// <param name="key">按键。</param>
    /// <param name="modifiers">修饰键。</param>
    /// <returns>快捷键文本；不支持时返回 <c>null</c>。</returns>
    public static string? Format(Key key, KeyModifiers modifiers)
    {
        if (!IsSupportedKey(key)) return null;
        if (modifiers == KeyModifiers.None && key is not (>= Key.A and <= Key.Z)) return null;
        if ((modifiers & KeyModifiers.Meta) != 0) return null;

        return new KeyGesture(key, modifiers).ToString();
    }
}
