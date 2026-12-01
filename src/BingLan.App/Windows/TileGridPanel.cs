using System.Windows;
using System.Windows.Controls;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace BingLan.App.Windows;

/// <summary>
/// Lays tiles out in as many equal columns as fit, stretching them to fill the row, so a
/// box never shows a strip of empty space on the right after the last full column.
/// Rows are measured one by one: a tile whose name wraps onto more lines only makes its own
/// row taller instead of stretching every row in the box.
/// </summary>
public sealed class TileGridPanel : Panel
{
    /// <summary>The narrowest a tile, including its margin, may become.</summary>
    public double MinTileWidth { get; set; } = 66d;

    private int Columns(double width) =>
        double.IsInfinity(width) || width <= 0d
            ? Math.Max(1, InternalChildren.Count)
            : Math.Max(1, (int)Math.Floor(width / MinTileWidth));

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        if (count == 0)
        {
            return new Size(0d, 0d);
        }

        var columns = Columns(availableSize.Width);
        var cellWidth = double.IsInfinity(availableSize.Width)
            ? MinTileWidth
            : availableSize.Width / columns;
        var total = 0d;
        for (var start = 0; start < count; start += columns)
        {
            var rowHeight = 0d;
            for (var index = start; index < Math.Min(start + columns, count); index++)
            {
                var child = InternalChildren[index];
                child.Measure(new Size(cellWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            }

            total += rowHeight;
        }

        return new Size(cellWidth * Math.Min(columns, count), total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        var columns = Columns(finalSize.Width);
        var cellWidth = finalSize.Width / columns;
        var top = 0d;
        for (var start = 0; start < count; start += columns)
        {
            var rowHeight = 0d;
            for (var index = start; index < Math.Min(start + columns, count); index++)
            {
                rowHeight = Math.Max(rowHeight, InternalChildren[index].DesiredSize.Height);
            }

            for (var index = start; index < Math.Min(start + columns, count); index++)
            {
                InternalChildren[index].Arrange(new Rect(
                    (index - start) * cellWidth,
                    top,
                    cellWidth,
                    rowHeight));
            }

            top += rowHeight;
        }

        return new Size(finalSize.Width, top);
    }
}
