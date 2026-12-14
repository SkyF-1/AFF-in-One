using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace Ao.App.Views;

/// <summary>只给每条日志开头的时间戳着色，保留原文本的换行、选择和复制位置。</summary>
internal sealed class LogTextPresenter : TextPresenter
{
    public static readonly StyledProperty<IBrush?> TimestampBrushProperty =
        AvaloniaProperty.Register<LogTextPresenter, IBrush?>(nameof(TimestampBrush));

    public IBrush? TimestampBrush
    {
        get => GetValue(TimestampBrushProperty);
        set => SetValue(TimestampBrushProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TimestampBrushProperty)
        {
            InvalidateTextLayout();
            InvalidateVisual();
        }
    }

    protected override TextLayout CreateTextLayout()
    {
        var text = Text;
        if (string.IsNullOrEmpty(text) || TimestampBrush == null) return base.CreateTextLayout();

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var time = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: TimestampBrush);
        var spans = new List<ValueSpan<TextRunProperties>>();
        // 日志是只读、不折行的纯文本。多行消息的续行没有时间戳。
        int start = 0;
        while (start < text.Length)
        {
            if (text.AsSpan(start) is ['[', _, _, ':', _, _, ':', _, _, ']', ' ', ..])
                spans.Add(new ValueSpan<TextRunProperties>(start, 10, time));
            int newline = text.IndexOf('\n', start);
            if (newline < 0) break;
            start = newline + 1;
        }

        return new TextLayout(text, typeface, FontSize, Foreground, lineHeight: LineHeight, textStyleOverrides: spans);
    }
}
