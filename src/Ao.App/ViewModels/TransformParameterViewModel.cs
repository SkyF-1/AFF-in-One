using System.Globalization;
using Ao.Core.Transforms;

namespace Ao.App.ViewModels;

/// <summary>变换参数的可编辑项：数字输入或下拉选项。</summary>
public sealed class TransformParameterViewModel : ObservableObject
{
    private decimal? _value;
    private TransformChoice? _selectedChoice;

    /// <summary>由参数定义构造。</summary>
    /// <param name="definition">参数定义。</param>
    public TransformParameterViewModel(TransformParameter definition)
    {
        Definition = definition;
        _value = (decimal)definition.DefaultValue;

        if (definition.Kind == TransformParameterKind.Choice && definition.Choices is { Count: > 0 })
        {
            _selectedChoice = definition.Choices.FirstOrDefault(c => c.Value == definition.DefaultValue)
                              ?? definition.Choices[0];
        }
    }

    /// <summary>参数定义。</summary>
    public TransformParameter Definition { get; }

    /// <summary>参数键。</summary>
    public string Key => Definition.Key;

    /// <summary>显示名称。</summary>
    public string DisplayName => Definition.DisplayName;

    /// <summary>最小值。</summary>
    public decimal Minimum => (decimal)Definition.Minimum;

    /// <summary>最大值。</summary>
    public decimal Maximum => (decimal)Definition.Maximum;

    /// <summary>是否为下拉选项。</summary>
    public bool IsChoice => Definition.Kind == TransformParameterKind.Choice;

    /// <summary>是否为数字输入。</summary>
    public bool IsNumber => !IsChoice;

    /// <summary>可选项。</summary>
    public IReadOnlyList<TransformChoice> Choices => Definition.Choices ?? Array.Empty<TransformChoice>();

    /// <summary>当前数值（数字参数）。</summary>
    public decimal? Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    /// <summary>当前选项（选项参数）。</summary>
    public TransformChoice? SelectedChoice
    {
        get => _selectedChoice;
        set => Set(ref _selectedChoice, value);
    }

    /// <summary>数字框的格式字符串。</summary>
    public string FormatString => "0." + new string('#', Math.Max(1, Definition.Decimals));

    /// <summary>转换为变换使用的值。</summary>
    /// <returns>数字，或选项对应的数值。</returns>
    public double ToDouble()
        => IsChoice
            ? _selectedChoice?.Value ?? Definition.DefaultValue
            : (double)(_value ?? 0m);

    /// <summary>把值格式化为文本（用于日志）。</summary>
    /// <returns>格式化后的文本。</returns>
    public string ToDisplayString()
        => IsChoice
            ? _selectedChoice?.Label ?? ""
            : ToDouble().ToString("0.####", CultureInfo.InvariantCulture);
}
