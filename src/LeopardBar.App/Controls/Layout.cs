using Avalonia;
using Avalonia.Controls;

namespace LeopardBar.App.Controls;

/// <summary>
/// A grid that fills its width: as many columns as fit at <see cref="MinItemWidth"/>, then every column stretched
/// equally, so the last column always reaches the right edge (a wrap panel of fixed width cards leaves a ragged gap).
/// </summary>
public sealed class FillGrid : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty = AvaloniaProperty.Register<FillGrid, double>(nameof(MinItemWidth), 300);
    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<FillGrid, double>(nameof(Spacing), 16);

    static FillGrid()
    {
        AffectsMeasure<FillGrid>(MinItemWidthProperty, SpacingProperty);
    }

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private (int Columns, double ItemWidth) Columns(double width)
    {
        if (double.IsInfinity(width) || width <= 0)
        {
            return (1, MinItemWidth);
        }

        int columns = Math.Max(1, (int)((width + Spacing) / (MinItemWidth + Spacing)));
        return (columns, (width - (Spacing * (columns - 1))) / columns);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        (int columns, double itemWidth) = Columns(availableSize.Width);
        double height = 0;
        double row = 0;
        int i = 0;
        foreach (Control child in Children)
        {
            child.Measure(new Size(itemWidth, double.PositiveInfinity));
            row = Math.Max(row, child.DesiredSize.Height);
            if (++i % columns == 0)
            {
                height += row + Spacing;
                row = 0;
            }
        }

        height += row;
        if (i > 0 && i % columns == 0)
        {
            height -= Spacing;
        }

        double width = double.IsInfinity(availableSize.Width) ? (columns * itemWidth) + ((columns - 1) * Spacing) : availableSize.Width;
        return new Size(width, Math.Max(0, height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int columns, double itemWidth) = Columns(finalSize.Width);
        double y = 0;
        int count = Children.Count;
        for (int start = 0; start < count; start += columns)
        {
            double rowHeight = 0;
            for (int c = 0; c < columns && start + c < count; c++)
            {
                rowHeight = Math.Max(rowHeight, Children[start + c].DesiredSize.Height);
            }

            for (int c = 0; c < columns && start + c < count; c++)
            {
                Children[start + c].Arrange(new Rect(c * (itemWidth + Spacing), y, itemWidth, rowHeight));
            }

            y += rowHeight + Spacing;
        }

        return finalSize;
    }
}

/// <summary>Sizes its child to the full width it gets and a height of width times <see cref="Ratio"/> (panel pictures are 462 / 1920).</summary>
public sealed class RatioBox : Decorator
{
    public static readonly StyledProperty<double> RatioProperty = AvaloniaProperty.Register<RatioBox, double>(nameof(Ratio), 462.0 / 1920);

    static RatioBox()
    {
        AffectsMeasure<RatioBox>(RatioProperty);
    }

    public double Ratio
    {
        get => GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 320 : availableSize.Width;
        var size = new Size(w, w * Ratio);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = new Size(finalSize.Width, finalSize.Width * Ratio);
        Child?.Arrange(new Rect(size));
        return size;
    }
}
