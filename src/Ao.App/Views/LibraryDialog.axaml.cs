using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Ao.App.Views;

/// <summary>谱面库操作确认与文件夹命名。关闭窗口或 Esc 永远不会触发文件操作。</summary>
public partial class LibraryDialog : Window
{
    /// <summary>创建确认窗口。</summary>
    public LibraryDialog() => InitializeComponent();

    internal static Task<string?> Ask(Window owner, string question, string detail, string accept,
        string? cancel = "取消", bool safeDefault = false, string? name = null)
    {
        var dialog = new LibraryDialog();
        dialog.Question.Text = question;
        dialog.Explanation.Text = detail;
        dialog.AcceptButton.Content = accept;
        dialog.CancelButton.Content = cancel;
        dialog.CancelButton.IsVisible = cancel != null;
        dialog.AcceptButton.IsDefault = !safeDefault;
        dialog.CancelButton.IsDefault = safeDefault;
        (safeDefault ? dialog.CancelButton : dialog.AcceptButton).Classes.Add("accent");
        dialog.Input.IsVisible = name != null;
        dialog.Input.Text = name;
        dialog.Opened += (_, _) =>
        {
            if (name != null) { dialog.Input.Focus(); dialog.Input.SelectAll(); }
            else (safeDefault ? dialog.CancelButton : dialog.AcceptButton).Focus();
        };
        return dialog.ShowDialog<string?>(owner);
    }

    private void Cancel(object? sender, RoutedEventArgs e) => Close(null);
    private void Accept(object? sender, RoutedEventArgs e) => Close(Input.IsVisible ? Input.Text ?? "" : "ok");
}
