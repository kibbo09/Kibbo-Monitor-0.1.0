using System.Windows;
using System.Windows.Controls;

namespace KibboMonitor.App.Controls;

public sealed class DashboardGrid : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = Columns(availableSize.Width);
        var columnWidth = availableSize.Width / columns;
        var width = 0d;
        var height = 0d;

        for (var first = 0; first < InternalChildren.Count; first += columns)
        {
            var last = Math.Min(first + columns, InternalChildren.Count);
            var rowHeight = 0d;
            var rowWidth = 0d;
            for (var i = first; i < last; i++)
            {
                var child = InternalChildren[i];
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                rowWidth += child.DesiredSize.Width;
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }

            width = Math.Max(width, rowWidth);
            height += rowHeight;
        }

        return new Size(double.IsInfinity(availableSize.Width) ? width : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Columns(finalSize.Width);
        var width = finalSize.Width / columns;
        var top = 0d;
        for (var first = 0; first < InternalChildren.Count; first += columns)
        {
            var last = Math.Min(first + columns, InternalChildren.Count);
            var height = 0d;
            for (var i = first; i < last; i++)
                height = Math.Max(height, InternalChildren[i].DesiredSize.Height);

            for (var i = first; i < last; i++)
                InternalChildren[i].Arrange(new Rect((i - first) * width, top, width, height));

            top += height;
        }
        return finalSize;
    }

    private static int Columns(double width) => double.IsFinite(width) && width >= 660 ? 2 : 1;
}
