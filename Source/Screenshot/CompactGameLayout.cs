using W = System.Windows;
using C = System.Windows.Controls;
using P = System.Windows.Controls.Primitives;

namespace ScreenshotTranslationUiTester;

internal static class CompactGameLayout
{
    internal const double Gap=8, Height=34;
    internal static void SizeControl(C.Control control)
    {
        control.Height=Height;control.MinHeight=Height;control.MinWidth=0;control.Margin=new(0);
        control.HorizontalAlignment=W.HorizontalAlignment.Stretch;control.VerticalAlignment=W.VerticalAlignment.Center;
        control.VerticalContentAlignment=W.VerticalAlignment.Center;control.Padding=new(6,2,6,2);
    }
    internal static P.UniformGrid Actions(params C.Control[] controls)
    {
        var row=new P.UniformGrid{Rows=1,Margin=new(-Gap/2,0,-Gap/2,0)};
        foreach(var control in controls)
        {
            SizeControl(control);control.Margin=new(Gap/2,0,Gap/2,0);row.Children.Add(control);
        }
        return row;
    }
    internal static C.Grid FieldAction(C.Control field,C.Button action)
    {
        var grid=new C.Grid();
        for(int i=0;i<5;i++)grid.ColumnDefinitions.Add(new(){Width=i%2==0?new W.GridLength(1,W.GridUnitType.Star):new W.GridLength(Gap)});
        SizeControl(field);SizeControl(action);
        C.Grid.SetColumnSpan(field,3);C.Grid.SetColumn(action,4);grid.Children.Add(field);grid.Children.Add(action);
        return grid;
    }
    internal static C.Grid Setting(C.TextBlock label, W.FrameworkElement controls)
    {
        var grid=new C.Grid();grid.ColumnDefinitions.Add(new(){Width=new(82)});grid.ColumnDefinitions.Add(new());
        label.Margin=new(0,0,Gap,0);label.VerticalAlignment=W.VerticalAlignment.Center;
        C.Grid.SetColumn(controls,1);grid.Children.Add(label);grid.Children.Add(controls);return grid;
    }
    internal static void Add(C.Panel panel,W.FrameworkElement line,double gap=Gap)
    {
        var m=line.Margin;line.Margin=new(m.Left,gap,m.Right,m.Bottom);panel.Children.Add(line);
    }
    internal static C.Border Divider()
    {
        var line=new C.Border{Height=1};
        line.SetResourceReference(C.Border.BackgroundProperty,"Fusion.Border");return line;
    }
}
