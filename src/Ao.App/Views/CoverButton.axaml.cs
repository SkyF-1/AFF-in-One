using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

/// <summary>共用曲绘入口。点击选择图片，拖入时只接受一份本地文件。</summary>
public partial class CoverButton : UserControl
{
    internal event Action<string?>? Requested;

    /// <summary>创建曲绘选择按钮。</summary>
    public CoverButton()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!e.DataTransfer.Contains(DataFormat.File)) return;
            e.DragEffects &= DragDropEffects.Copy;
            Choose.Classes.Set("selected", e.DragEffects != DragDropEffects.None);
            e.Handled = true;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Choose.Classes.Remove("selected"));
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            Choose.Classes.Remove("selected");
            if (!e.DataTransfer.Contains(DataFormat.File)) return;
            e.Handled = true;
            e.DragEffects &= DragDropEffects.Copy;
            if (e.DragEffects == DragDropEffects.None) return;
            if (e.DataTransfer.TryGetFiles()?.ToArray() is [IStorageFile file] && file.TryGetLocalPath() is { } path)
                Requested?.Invoke(path);
            else e.DragEffects = DragDropEffects.None;
        });
    }

    private void OnChoose(object? sender, RoutedEventArgs e) => Requested?.Invoke(null);

    internal void ShowCover(string? path, bool independent = false, Bitmap? pending = null)
    {
        Current.CoverPath = path;
        Pending.Source = pending;
        bool empty = path == null && pending == null;
        Choose.Classes.Set("occupied", !empty);
        ActionLabel.Text = independent ? Loc.Get("Cover.SharedCover") : Loc.Get("Cover.ChangeCover");
        AutomationProperties.SetName(Choose, empty ? Loc.Get("Cover.AddSharedCover") : Loc.Get("Cover.ChangeSharedCover"));
        ToolTip.SetTip(Choose, independent
            ? Loc.Get("Cover.ReplaceTheSharedCoverAndKeep")
            : Loc.Get("Cover.ChooseImageHint"));
    }
}
