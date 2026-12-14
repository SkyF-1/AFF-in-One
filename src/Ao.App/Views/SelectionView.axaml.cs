using Avalonia.Controls;

namespace Ao.App.Views;

/// <summary>根据面板自身的逻辑宽度，同步切换表头和所有可见行的列。</summary>
public partial class SelectionView : UserControl
{
    /// <summary>创建选择列表。</summary>
    public SelectionView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            Classes.Set("withEnd", width >= 212);
            Classes.Set("withCoords", width >= 366);
            Classes.Set("withTrack", width >= 416);
            Classes.Set("withId", width >= 482);
            Classes.Set("withState", width >= 550);
        };
    }
}
