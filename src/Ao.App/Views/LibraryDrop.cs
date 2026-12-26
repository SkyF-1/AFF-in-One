using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Ao.App.Views;

internal static class LibraryDrop
{
    // Explorer 只交出文件夹路径。即使用户选择稍后移动，也不让拖放源自行删除文件。
    public static void Attach(Control control, Action<string[]> receive)
    {
        DragDrop.SetAllowDrop(control, true);
        control.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (!e.DataTransfer.Contains(DataFormat.File)) return;
            e.DragEffects = (e.DragEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy :
                (e.DragEffects & DragDropEffects.Link);
            control.Classes.Set("selected", e.DragEffects != DragDropEffects.None);
            e.Handled = true;
        });
        control.AddHandler(DragDrop.DragLeaveEvent, (_, _) => control.Classes.Remove("selected"));
        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            control.Classes.Remove("selected");
            if (!e.DataTransfer.Contains(DataFormat.File)) return;
            e.Handled = true;
            var folders = e.DataTransfer.TryGetFiles()?.OfType<IStorageFolder>()
                .Select(item => item.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            e.DragEffects = folders.Length == 0 ? DragDropEffects.None :
                (e.DragEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : (e.DragEffects & DragDropEffects.Link);
            if (folders.Length > 0) receive(folders);
        });
    }
}
