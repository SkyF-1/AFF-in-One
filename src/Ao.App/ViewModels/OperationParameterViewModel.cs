using System.Collections.ObjectModel;
using System.Globalization;
using Ao.Core.Transforms;

namespace Ao.App.ViewModels;

/// <summary>枚举/标志参数中的一个可勾选项。</summary>
public sealed class ParameterOptionViewModel : ObservableObject
{
    private readonly TransformChoice _choice;
    private readonly Action<ParameterOptionViewModel>? _changed;
    private bool _isSelected;

    /// <summary>创建一个选项。</summary>
    /// <param name="choice">选项定义。</param>
    /// <param name="changed">勾选状态变化时的回调。</param>
    public ParameterOptionViewModel(TransformChoice choice, Action<ParameterOptionViewModel>? changed)
    {
        _choice = choice;
        Value = choice.Value;
        _changed = changed;
    }

    /// <summary>显示文本。</summary>
    public string Label => Loc.Get(_choice.LabelKey);

    /// <summary>补充说明。</summary>
    public string Description => _choice.DescriptionKey == null ? "" : Loc.Get(_choice.DescriptionKey);

    /// <summary>选项对应的数值。</summary>
    public double Value { get; }

    /// <summary>是否勾选。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!Set(ref _isSelected, value)) return;
            _changed?.Invoke(this);
        }
    }
}

/// <summary>
/// 编辑操作参数：小数、整数、单选枚举或多选标志枚举。
/// </summary>
public sealed class OperationParameterViewModel : ObservableObject
{
    private readonly decimal _minimum;
    private readonly decimal _maximum;
    private bool _updatingOptions;
    private decimal _value;
    private string _text;

    /// <summary>由参数定义创建。</summary>
    /// <param name="definition">参数定义。</param>
    public OperationParameterViewModel(TransformParameter definition)
    {
        Definition = definition;
        _minimum = (decimal)definition.Minimum;
        _maximum = (decimal)definition.Maximum;
        _value = Clamp((decimal)definition.DefaultValue);
        _text = Format(_value);
        Options = new ObservableCollection<ParameterOptionViewModel>();

        if (definition.Kind is TransformParameterKind.Choice or TransformParameterKind.Flags)
        {
            foreach (TransformChoice choice in definition.Choices ?? Array.Empty<TransformChoice>())
            {
                Options.Add(new ParameterOptionViewModel(choice, OnOptionChanged));
            }

            _updatingOptions = true;
            if (definition.Kind == TransformParameterKind.Flags)
            {
                foreach (ParameterOptionViewModel option in Options)
                {
                    option.IsSelected = ((int)definition.DefaultValue & (int)option.Value) != 0;
                }
            }
            else
            {
                ParameterOptionViewModel? selected = Options.FirstOrDefault(option => option.Value == definition.DefaultValue)
                    ?? Options.FirstOrDefault();
                if (selected != null) selected.IsSelected = true;
            }
            _updatingOptions = false;
        }
    }

    /// <summary>参数定义。</summary>
    public TransformParameter Definition { get; }

    /// <summary>参数键。</summary>
    public string Key => Definition.Key;

    /// <summary>显示名称。</summary>
    public string DisplayName => Loc.Get(Definition.DisplayNameKey);

    /// <summary>是否为数字参数。</summary>
    public bool IsNumeric => Definition.Kind is TransformParameterKind.Number or TransformParameterKind.Integer;

    /// <summary>是否为枚举参数。</summary>
    public bool IsEnum => Definition.Kind is TransformParameterKind.Choice or TransformParameterKind.Flags;

    /// <summary>是否为多选标志枚举。</summary>
    public bool IsFlags => Definition.Kind == TransformParameterKind.Flags;

    /// <summary>微调步长。</summary>
    public decimal StepSize => Definition.Kind == TransformParameterKind.Integer ? 1m : 0.01m;

    /// <summary>当前数值。</summary>
    public decimal NumericValue => _value;

    /// <summary>最小值。</summary>
    public decimal Minimum => _minimum;

    /// <summary>最大值。</summary>
    public decimal Maximum => _maximum;

    /// <summary>格式字符串。</summary>
    public string FormatString => Definition.Kind == TransformParameterKind.Integer
        ? "0"
        : "0.00";

    /// <summary>文本值。</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            if (TryParseValue(value, out decimal parsed))
            {
                _value = Clamp(parsed);
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>枚举/标志选项。</summary>
    public ObservableCollection<ParameterOptionViewModel> Options { get; }

    /// <summary>值变化事件。</summary>
    public event EventHandler? ValueChanged;

    /// <summary>按步长微调。</summary>
    /// <param name="direction">-1 或 +1。</param>
    public void Step(int direction)
    {
        SetValue(_value + StepSize * direction);
    }

    /// <summary>按水平拖拽距离快速调值。</summary>
    /// <param name="pixels">相对按下点的水平距离。</param>
    public void DragBy(double pixels)
    {
        if (!IsNumeric) return;
        int steps = (int)Math.Round(pixels / 6d, MidpointRounding.AwayFromZero);
        if (steps == 0) return;
        SetValue(_value + StepSize * steps);
    }

    /// <summary>以拖拽起点为基准设置数值。</summary>
    /// <param name="baseValue">按下时的数值。</param>
    /// <param name="pixels">相对按下点的水平距离。</param>
    public void SetFromDrag(decimal baseValue, double pixels)
    {
        if (!IsNumeric) return;
        SetValue(baseValue + StepSize * (decimal)(pixels / 6d));
    }

    /// <summary>把文本恢复为规范格式。</summary>
    public void NormalizeText()
    {
        int decimals = Definition.Kind == TransformParameterKind.Integer ? 0 : 2;
        _value = Clamp(decimal.Round(_value, decimals, MidpointRounding.AwayFromZero));
        _text = Format(_value);
        OnPropertyChanged(nameof(Text));
    }

    /// <summary>转换为业务值。</summary>
    public double ToDouble()
    {
        if (Definition.Kind == TransformParameterKind.Flags)
        {
            int flags = 0;
            foreach (ParameterOptionViewModel option in Options)
            {
                if (option.IsSelected) flags |= (int)option.Value;
            }
            return flags;
        }

        if (Definition.Kind == TransformParameterKind.Choice)
        {
            return Options.FirstOrDefault(option => option.IsSelected)?.Value
                ?? Definition.DefaultValue;
        }

        return (double)_value;
    }

    private void SetValue(decimal value)
    {
        _value = Clamp(value);
        _text = Format(_value);
        OnPropertyChanged(nameof(Text));
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnOptionChanged(ParameterOptionViewModel option)
    {
        if (_updatingOptions) return;
        _updatingOptions = true;
        try
        {
            if (Definition.Kind == TransformParameterKind.Choice)
            {
                if (option.IsSelected)
                {
                    foreach (ParameterOptionViewModel other in Options)
                    {
                        if (other != option) other.IsSelected = false;
                    }
                }
                else if (Options.All(item => !item.IsSelected))
                {
                    option.IsSelected = true;
                }
            }
        }
        finally
        {
            _updatingOptions = false;
        }

        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private decimal Clamp(decimal value) => Math.Min(_maximum, Math.Max(_minimum, value));

    private string Format(decimal value)
    {
        if (Definition.Kind == TransformParameterKind.Integer)
        {
            return decimal.Round(value, 0, MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture);
        }

        return value.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>解析显示文本；成功时返回解析出的数值。</summary>
    /// <param name="text">要解析的文本。</param>
    /// <param name="value">解析结果。</param>
    public static bool TryParseValue(string? text, out decimal value)
        => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || decimal.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
