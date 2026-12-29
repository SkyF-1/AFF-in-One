using Ao.App.Library;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

/// <summary>选图、裁剪并返回共用曲绘，保存由调用方负责。</summary>
public partial class CoverCropWindow : Window
{
    private CoverImage? _image;
    private Bitmap? _preview;

    /// <summary>创建裁剪窗口。</summary>
    public CoverCropWindow()
    {
        InitializeComponent();
        Preview.Crop = Crop;
        Crop.Changed += () =>
        {
            Zoom.Value = Crop.Zoom;
            Percentage.Text = $"{Crop.Zoom * 100:0}%";
            Preview.InvalidateVisual();
        };
        Zoom.ValueChanged += (_, _) => Crop.SetZoom(Zoom.Value);
        Closed += (_, _) =>
        {
            _preview?.Dispose();
            _image?.Dispose();
        };
    }

    internal static async Task<CoverEdit?> PickAsync(Window owner, string folder, string? path = null, bool saveDirectly = false)
    {
        path ??= await SelectFileAsync(owner);
        if (path == null || !owner.IsVisible) return null;
        bool hd = File.Exists(Path.Combine(folder, "1080_base.jpg")) || File.Exists(Path.Combine(folder, "1080_base_256.jpg"));
        var window = new CoverCropWindow();
        window.SyncHighResolution.IsVisible = hd;
        window.SyncHighResolution.IsChecked = hd;
        if (saveDirectly) window.Confirm.Content = Loc.Get("Common.Save");
        window.Opened += (_, _) => _ = window.LoadAsync(path);
        return await window.ShowDialog<CoverEdit?>(owner);
    }

    private static async Task<string?> SelectFileAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Cover.SelectCover"),
            FileTypeFilter = [new FilePickerFileType(Loc.Get("Cover.Cover")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }]
        });
        if (files.Count == 0) return null;
        using var file = files[0];
        return file.TryGetLocalPath() ?? throw new IOException(Loc.Get("Cover.ChooseALocalImage"));
    }

    private void SetBusy(bool busy)
    {
        Reselect.IsEnabled = !busy;
        Body.IsEnabled = Confirm.IsEnabled = !busy && _image != null;
        if (busy) Error.IsVisible = false;
    }

    private void ShowError(Exception ex)
    {
        Error.Text = ex is InvalidDataException ? ex.Message : Loc.Get("Cover.CouldNotProcessTheCoverCheck");
        Error.IsVisible = true;
        System.Diagnostics.Trace.TraceWarning(Loc.Get("Cover.CouldNotProcessCover"), ex);
    }

    private async Task LoadAsync(string path)
    {
        SetBusy(true);
        CoverImage? next = null;
        try
        {
            next = await Task.Run(() => CoverImage.Load(path));
            if (!IsVisible) return;
            var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, next.Pixels.GetPixels(),
                new(next.Width, next.Height), new(96, 96), next.Pixels.RowBytes);
            Crop.SetImage(bitmap);
            _preview?.Dispose();
            _preview = bitmap;
            _image?.Dispose();
            _image = next;
            next = null;
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            next?.Dispose();
            SetBusy(false);
        }
    }

    private async void OnReselect(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (await SelectFileAsync(this) is { } path && IsVisible) await LoadAsync(path);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private async void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (_image is not { } source) return;
        SetBusy(true);
        _image = null; // 编码期间即使窗口关闭，也由这里释放原图。
        var area = Crop.Selection;
        bool hd = SyncHighResolution.IsChecked == true;
        try
        {
            var result = await Task.Run(() => source.Encode((float)area.X, (float)area.Y, (float)area.Width, hd));
            if (IsVisible) Close(result);
        }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            if (!IsVisible) source.Dispose();
            else
            {
                _image = source;
                SetBusy(false);
            }
        }
    }
}
