using System.Windows;
using System.Windows.Controls;

namespace PowerLedger.App.Aero;

/// <summary>
/// Holds its child to the width the rest of its panel makes and asks none of its own (Plan AG): the overlay's line of apps
/// sits under the watts as wide as the watts' row, so a long name never widens the pill; the child is laid out again in
/// the width it is given, where a line of text that does not fit ends in its ellipsis.
/// </summary>
internal sealed class TakesNoWidth : Decorator
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is not { } child) return default;
        child.Measure(constraint);
        return new Size(0, child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child is not { } child) return arrangeSize;
        child.Measure(new Size(arrangeSize.Width, double.PositiveInfinity));
        child.Arrange(new Rect(new Point(0, 0), new Size(arrangeSize.Width, Math.Max(arrangeSize.Height, child.DesiredSize.Height))));
        return arrangeSize;
    }
}
