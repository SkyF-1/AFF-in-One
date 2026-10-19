using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ao.App.ViewModels;

namespace Ao.App.Views;

/// <summary>带左右微调按钮、支持水平拖拽调值的数字输入框。</summary>
public partial class NumericSpinner : UserControl
{
    private double _dragStartX;
    private decimal _dragStartValue;
    private bool _dragging;
    private bool _pointerPressed;

    /// <summary>创建控件。</summary>
    public NumericSpinner()
    {
        InitializeComponent();
        ValueBox.AddHandler(
            InputElement.PointerPressedEvent,
            OnPointerPressed,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        ValueBox.AddHandler(
            InputElement.PointerMovedEvent,
            OnPointerMoved,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        ValueBox.AddHandler(
            InputElement.PointerReleasedEvent,
            OnPointerReleased,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        ValueBox.AddHandler(
            InputElement.PointerCaptureLostEvent,
            OnPointerCaptureLost,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    private void OnMinus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OperationParameterViewModel vm) vm.Step(-1);
    }

    private void OnPlus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OperationParameterViewModel vm) vm.Step(1);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not OperationParameterViewModel vm) return;
        if (!e.GetCurrentPoint(ValueBox).Properties.IsLeftButtonPressed) return;
        _pointerPressed = true;
        _dragStartX = e.GetPosition(ValueBox).X;
        _dragStartValue = OperationParameterViewModel.TryParseValue(ValueBox.Text, out decimal displayed)
            ? displayed
            : vm.NumericValue;
        _dragging = false;
        e.Pointer.Capture(ValueBox);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is not OperationParameterViewModel vm) return;
        if (!_pointerPressed) return;
        if (!e.GetCurrentPoint(ValueBox).Properties.IsLeftButtonPressed)
        {
            _pointerPressed = false;
            return;
        }

        double delta = e.GetPosition(ValueBox).X - _dragStartX;
        if (!_dragging && Math.Abs(delta) < 4) return;
        if (!_dragging)
        {
            _dragging = true;
            ValueBox.IsReadOnly = true;
        }
        vm.SetFromDrag(_dragStartValue, delta);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pointerPressed) return;
        _pointerPressed = false;
        e.Pointer.Capture(null);
        ValueBox.IsReadOnly = false;
        if (!_dragging) return;
        _dragging = false;
        if (DataContext is OperationParameterViewModel vm) vm.NormalizeText();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _pointerPressed = false;
        _dragging = false;
        ValueBox.IsReadOnly = false;
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (!_dragging && DataContext is OperationParameterViewModel vm) vm.NormalizeText();
    }
}
