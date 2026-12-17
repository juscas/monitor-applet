using System.Windows;
using System.Windows.Controls;

namespace MonitorApplet;

/// <summary>
/// Takes the width it's given but asks for none, so the hint line never widens the window
/// (a wider window would shift the bar out from under the mouse).
/// </summary>
public sealed class ZeroWidthDecorator : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is null) return default;
        Child.Measure(new Size(double.PositiveInfinity, constraint.Height));
        return new Size(0, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }
}
