using Ao.App.Library;
using Ao.App.Views;
using Ao.Core.Preferences;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static WindowLifecycleSmoke;

internal static class CoverEditorSmoke
{
    private static void PumpUntil(Func<bool> condition) => WindowLifecycleSmoke.PumpUntil(condition);

    private static void Click(Window window, string name) =>
        window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Drop(Window owner, string target, string path)
    {
        var file = owner.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
        PumpUntil(() => file.IsCompleted);
        using var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateFile(file.Result!));
        var button = owner.FindControl<CoverButton>(target)!;
        button.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, transfer, button, new Point(12, 12), KeyModifiers.None)
        { DragEffects = DragDropEffects.Copy | DragDropEffects.Move });
    }

    private static void CheckOutput(string path, int side, bool red, Action<string, bool> check)
    {
        using var bitmap = SKBitmap.Decode(path);
        var pixel = bitmap.GetPixel(side / 2, side / 2);
        check($"曲绘 {side} 像素，尺寸和选区一致", bitmap.Width == side && bitmap.Height == side &&
            (red ? pixel.Red > 240 && pixel.Blue < 10 : pixel.Blue > 240 && pixel.Red < 10));
    }

    public static void Run(LibraryWindow library, IClassicDesktopStyleApplicationLifetime desktop, string folder,
        Action<string, bool> check)
    {
        var png = Path.Combine(SettingsPaths.ConfigDirectory, "landscape.png");
        var full = Path.Combine(folder, "base.jpg");
        var small = Path.Combine(folder, "base_256.jpg");
        using (var bitmap = new SKBitmap(960, 480))
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Blue);
            using var paint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 320, 480, paint);
            paint.Color = SKColors.Transparent;
            paint.BlendMode = SKBlendMode.Src;
            canvas.DrawRect(800, 0, 160, 480, paint);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(png, data.ToArray());
            foreach (var format in new[] { SKEncodedImageFormat.Webp, SKEncodedImageFormat.Jpeg })
            {
                string fixture = png + "." + format;
                using var encoded = bitmap.Encode(format, 100);
                File.WriteAllBytes(fixture, encoded.ToArray());
                using var image = CoverImage.Load(fixture);
                check($"曲绘支持 {format}", image.Width == 960 && image.Height == 480 && image.Pixels.GetPixel(12, 12).Red > 240);
                if (format == SKEncodedImageFormat.Jpeg)
                {
                    // EXIF 方向 6，顺时针旋转 90 度。
                    var app1 = Convert.FromHexString("FFE100224578696600004D4D002A00000008000101120003000000010006000000000000");
                    File.WriteAllBytes(fixture, [0xff, 0xd8, .. app1, .. encoded.ToArray()[2..]]);
                    using var rotated = CoverImage.Load(fixture);
                    check("手机照片依照 EXIF 旋转后再裁剪", rotated.Width == 480 && rotated.Height == 960 &&
                        rotated.Pixels.GetPixel(300, 100).Red > 240 && rotated.Pixels.GetPixel(300, 500).Blue > 240);
                }
            }
        }
        using (var image = CoverImage.Load(png))
            check("透明 PNG 区域铺白底", image.Pixels.GetPixel(900, 100) == SKColors.White);

        SlstWindow Edit()
        {
            Click(library, "SlstButton");
            return desktop.Windows.OfType<SlstWindow>().Single();
        }
        CoverCropWindow Crop(Window owner)
        {
            Drop(owner, owner == library ? "DetailCover" : "SongCover", png);
            var window = desktop.Windows.OfType<CoverCropWindow>().Single();
            PumpUntil(() => window.FindControl<Button>("Confirm")!.IsEnabled);
            window.UpdateLayout();
            return window;
        }
        var editor = Edit();
        Drop(editor, "SongCover", Path.Combine(folder, "2.aff"));
        var invalid = desktop.Windows.OfType<CoverCropWindow>().Single();
        PumpUntil(() => invalid.FindControl<TextBlock>("Error")!.IsVisible);
        check("损坏的图片不能提交，可重新选择", !invalid.FindControl<Button>("Confirm")!.IsEnabled &&
            invalid.FindControl<Button>("Reselect")!.IsEnabled);
        Click(invalid, "Cancel");
        PumpUntil(() => editor.FindControl<CoverButton>("SongCover")!.IsEnabled);
        var window = Crop(editor);
        var crop = window.FindControl<CoverCropCanvas>("Crop")!;
        check("默认居中正方形裁剪", crop.Selection == new Rect(240, 0, 480, 480));
        Preview(window, "library-cover-crop");
        var pointer = new Pointer(185, PointerType.Mouse, true);
        var center = new Rect(crop.Bounds.Size).Center;
        crop.RaiseEvent(new PointerWheelEventArgs(crop, pointer, crop, center, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, 3)));
        crop.RaiseEvent(new PointerPressedEventArgs(crop, pointer, crop, center, 2,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        var end = center + new Vector(700, 0);
        crop.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, crop, pointer, crop, end, 3,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        crop.RaiseEvent(new PointerReleasedEventArgs(crop, pointer, crop, end, 4,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        check("滚轮缩放，拖动到原图边缘不越界", crop.Selection.X == 0 && crop.Selection.Width < 480 &&
            crop.Selection.Width == crop.Selection.Height);
        Click(window, "Confirm");
        PumpUntil(() => editor.FindControl<Button>("UndoCover")!.IsVisible);
        check("裁剪确定后仍未写文件", !File.Exists(full) && !File.Exists(small));
        editor.UpdateLayout();
        Preview(editor, "library-cover-pending");
        Click(editor, "Mode");
        Click(editor, "Mode");
        Click(editor, "Save");
        PumpUntil(() => !library.Working);
        CheckOutput(full, 512, true, check);
        CheckOutput(small, 256, true, check);
        check("仅修改曲绘时 JSON 往返不新建 SLST 或重排难度", ChartLibrary.Create().ReadSong(folder) is
            { Slst: null, Mapping: "01234" });

        editor = Edit();
        Click(Crop(editor), "Confirm");
        PumpUntil(() => editor.FindControl<Button>("UndoCover")!.IsVisible);
        editor.Close();
        PumpUntil(() => !library.Working);
        CheckOutput(full, 512, true, check);
        CheckOutput(small, 256, true, check);
        var detail = library.FindControl<CoverButton>("DetailCover")!.FindControl<LibraryCover>("Current")!;
        var list = library.FindControl<ListBox>("Songs")!;
        LibraryCover? RowCover() => list.GetVisualDescendants().OfType<LibraryCover>().FirstOrDefault(c => c.CoverPath == small);
        PumpUntil(() => detail.Source != null && RowCover()?.Source != null);
        var oldDetail = detail.Source;
        var oldRow = RowCover()!.Source;
        Click(Crop(library), "Confirm");
        PumpUntil(() => !library.Working && detail.Source != null && RowCover()?.Source != null);
        check("详情栏直接换图，列表和详情刷新同名图片", oldDetail != detail.Source && oldRow != RowCover()!.Source);
        CheckOutput(full, 512, false, check);
        CheckOutput(small, 256, false, check);

        editor = Edit();
        Click(Crop(editor), "Confirm");
        PumpUntil(() => editor.FindControl<Button>("UndoCover")!.IsVisible);
        Click(editor, "UndoCover");
        Click(editor, "Save");
        PumpUntil(() => !library.Working);
        check("撤销换图再保存不写入 SLST", ChartLibrary.Create().ReadSong(folder).Slst == null);

        var hd = Path.Combine(folder, "1080_base.jpg");
        File.Copy(full, hd);
        var old = File.ReadAllBytes(full);
        editor = Edit();
        editor.FindControl<TextBox>("Version")!.Text = "2026.12";
        window = Crop(editor);
        check("发现已有高清曲绘时可同步更新", window.FindControl<CheckBox>("SyncHighResolution") is
            { IsVisible: true, IsChecked: true });
        window.FindControl<CoverCropCanvas>("Crop")!.SetZoom(2, new Point(0, 0));
        Click(window, "Confirm");
        PumpUntil(() => editor.FindControl<Button>("UndoCover")!.IsVisible);
        using (File.Open(small, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(editor, "Save");
            PumpUntil(() => editor.IsEnabled);
            check("文件被占用时仍可重试，没有提交部分曲绘或配置",
                editor.IsVisible && editor.FindControl<Button>("UndoCover")!.IsVisible &&
                File.ReadAllBytes(full).SequenceEqual(old) && ChartLibrary.Create().ReadSong(folder).Slst == null);
        }
        Click(editor, "Save");
        PumpUntil(() => !library.Working);
        var saved = Slst.ParseOne(ChartLibrary.Create().ReadSong(folder).Slst!);
        using var high = SKBitmap.Decode(hd);
        check("重试同时保存曲绘和单曲信息，曲绘不写入 SLST", high.Width == 1080 && high.Height == 1080 &&
            !File.ReadAllBytes(full).SequenceEqual(old) && saved["version"]?.ToString() == "2026.12" &&
            !saved.ToJsonString().Contains("base.jpg"));
    }
}
