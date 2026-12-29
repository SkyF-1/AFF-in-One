using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Ao.App.Views;

/// <summary>仅为屏幕上的行解码缩略图，虚拟化回收时释放，文件不保持打开。</summary>
public sealed class LibraryCover : Image
{
    /// <summary>封面文件路径。</summary>
    public static readonly StyledProperty<string?> CoverPathProperty =
        AvaloniaProperty.Register<LibraryCover, string?>(nameof(CoverPath));

    /// <summary>封面文件路径。</summary>
    public string? CoverPath
    {
        get => GetValue(CoverPathProperty);
        set => SetValue(CoverPathProperty, value);
    }

    private int _revision;
    private bool _inView;
    private static readonly SemaphoreSlim Decoders = new(3);

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CoverPathProperty && _inView) Refresh();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EffectiveViewportChanged += OnViewport;
    }

    private void OnViewport(object? sender, EffectiveViewportChangedEventArgs e)
    {
        bool visible = e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        if (visible == _inView) return;
        _inView = visible;
        if (visible) Refresh(); else Clear();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EffectiveViewportChanged -= OnViewport;
        _inView = false;
        Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private void Clear()
    {
        _revision++;
        var previous = Source as Bitmap;
        Source = null;
        previous?.Dispose();
    }

    private async void Refresh()
    {
        Clear();
        if (CoverPath is not { } path) return;
        int width = Math.Clamp((int)Bounds.Width * 2, 96, 720);
        int revision = _revision;
        await Decoders.WaitAsync();
        try
        {
            if (revision != _revision) return;
            var bitmap = await Task.Run(() =>
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Bitmap.DecodeToWidth(file, width);
            });
            if (revision == _revision) Source = bitmap;
            else bitmap.Dispose();
        }
        catch (Exception ex)
        {
            // Skia 遇到无效的图片头也可能抛出 NullReferenceException。封面解码失败只影响该行。
            System.Diagnostics.Trace.TraceWarning(Loc.Format("Library.CannotReadCover", path, ex.Message));
        }
        finally { Decoders.Release(); }
    }
}
