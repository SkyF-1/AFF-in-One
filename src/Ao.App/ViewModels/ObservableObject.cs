using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ao.App.ViewModels;

/// <summary>最小可用的 INotifyPropertyChanged 基类。</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>赋值并在值变化时通知界面。</summary>
    /// <typeparam name="T">属性类型。</typeparam>
    /// <param name="field">字段引用。</param>
    /// <param name="value">新值。</param>
    /// <param name="propertyName">属性名，由编译器填充。</param>
    /// <returns>是否发生了变化。</returns>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    internal void NotifyLanguage(params string[] properties)
    {
        foreach (var property in properties) OnPropertyChanged(property);
    }

    /// <summary>触发属性变更通知。</summary>
    /// <param name="propertyName">属性名，由编译器填充。</param>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
