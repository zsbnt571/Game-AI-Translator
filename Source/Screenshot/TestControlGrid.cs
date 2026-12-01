using W = System.Windows;
using C = System.Windows.Controls;

namespace ScreenshotTranslationUiTester;

internal sealed class TestControlGrid(double columnWidth = 150, int maxColumns = 4) : C.Panel
{
    private const double Gap = 8;
    private int Columns(double width, int count)
    {
        int fit = (int)Math.Max(1, Math.Floor((width + Gap) / (columnWidth + Gap)));
        int columns = Math.Max(1, Math.Min(Math.Min(maxColumns, count), fit));
        return count == 4 && columns == 3 ? 2 : columns;
    }

    internal static C.TextBlock Heading(string title)
    {
        var heading = NativeDialogControls.Text(title);
        heading.Margin = new(2, 4, 0, 4);
        heading.SetResourceReference(C.TextBlock.ForegroundProperty, "Fusion.Text");
        return heading;
    }

    internal static TestControlGrid Row(params W.FrameworkElement[] controls)
    {
        var row = new TestControlGrid { Margin = new(0, 6, 0, 10) };
        foreach (var control in controls)
        {
            control.Margin = new(0);
            row.Children.Add(control);
        }
        return row;
    }

    protected override W.Size MeasureOverride(W.Size available) => Layout(available.Width, false);
    protected override W.Size ArrangeOverride(W.Size final)
    {
        Layout(final.Width, true);
        return final;
    }

    private W.Size Layout(double width, bool arrange)
    {
        var items = InternalChildren.Cast<W.UIElement>().Where(c => c.Visibility != W.Visibility.Collapsed).ToArray();
        if (!double.IsFinite(width)) width = (columnWidth + Gap) * Math.Min(maxColumns, items.Length) - Gap;
        width = Math.Max(0, width);
        int columns = Columns(width, items.Length);
        double cell = Math.Max(0, (width - Gap * (columns - 1)) / columns), top = 0;
        for (int first = 0; first < items.Length; first += columns)
        {
            int end = Math.Min(first + columns, items.Length);
            double height = 0;
            for (int j = first; j < end; j++)
            {
                if (!arrange) items[j].Measure(new(cell, double.PositiveInfinity));
                height = Math.Max(height, items[j].DesiredSize.Height);
            }
            if (arrange)
                for (int j = first; j < end; j++) items[j].Arrange(new((j - first) * (cell + Gap), top, cell, height));
            top += height + Gap;
        }
        return new(width, Math.Max(0, top - Gap));
    }
}
