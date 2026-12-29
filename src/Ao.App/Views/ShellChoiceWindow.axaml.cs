using Ao.App.Library;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Ao.App.Views;

/// <summary>曲包选择与壳子背景浏览。搜索独立于当前 ID。</summary>
public partial class ShellChoiceWindow : Window
{
    private readonly ShellChoice[] _items = [];
    private readonly string? _current;

    /// <summary>初始化资源选择窗口。</summary>
    public ShellChoiceWindow() => InitializeComponent();

    internal ShellChoiceWindow(ShellCatalog catalog, bool pack, string? current, bool replacing = false) : this()
    {
        string kind = pack ? Loc.Get("Library.Pack") : Loc.Get("Library.Background");
        Title = replacing ? Loc.Format("Shell.ChooseReplacementFor", kind) : Loc.Format("Shell.SelectResource", kind);
        _items = pack ? catalog.Packs : catalog.Backgrounds;
        _current = current;
        Current.Text = replacing ? Loc.Format("Shell.MissingFromTargetShell", kind, current) : Loc.Format("Shell.CurrentID", current);
        ToolTip.SetTip(Current, Current.Text);
        Confirm.Content = replacing ? Loc.Get("Shell.ReplaceOnlyInThisShell") : Loc.Get("Shell.Select");
        ShowAll.IsVisible = !pack;
        ShowAll.IsChecked = !_items.Any(c => c.Used) || _items.Any(c => c.Id == current && !c.Used);
        if (!pack)
        {
            Choices.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel());
            Choices.ItemTemplate = (IDataTemplate)Resources["Picture"]!;
        }
        Choices.SelectionChanged += (_, _) => Confirm.IsEnabled = Choices.SelectedItem != null;
        Refresh();
        Opened += (_, _) =>
        {
            Filter.Focus();
            if (Choices.SelectedIndex >= 0) Choices.ScrollIntoView(Choices.SelectedIndex);
        };
    }

    private void OnFilter(object? sender, RoutedEventArgs e) => Refresh();
    private void Refresh()
    {
        string term = Filter.Text?.Trim() ?? "";
        var rows = _items.Where(c => (c.Image == null || c.Used || ShowAll.IsChecked == true) &&
            c.Label.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Choices.ItemsSource = rows;
        Choices.SelectedItem = rows.FirstOrDefault(x => x.Id == _current) ?? (rows.Length == 1 ? rows[0] : null);
        NoResults.IsVisible = rows.Length == 0;
        Confirm.IsEnabled = Choices.SelectedItem != null;
    }
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (Choices.SelectedItem is ShellChoice item) Close(item.Id);
    }
    private void OnDoubleTap(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is ShellChoice item)
            Close(item.Id);
    }
}
