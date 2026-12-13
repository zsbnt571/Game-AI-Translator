using System.Globalization;
using W=System.Windows;
using C=System.Windows.Controls;
using D=System.Windows.Data;
using M=System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal sealed class TrimmedCaption : D.IMultiValueConverter, System.ComponentModel.INotifyPropertyChanged
{
    private static readonly TrimmedCaption converter=new();
    public bool Enabled {get;private set;}=true;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    internal static void Enable(bool enabled)
    {
        if(converter.Enabled==enabled)return;
        converter.Enabled=enabled;
        converter.PropertyChanged?.Invoke(converter,new(nameof(Enabled)));
    }
    internal static D.MultiBinding Tip(C.TextBlock? label=null)
    {
        var binding=new D.MultiBinding{Converter=converter,Mode=D.BindingMode.OneWay};
        foreach(string path in new[]{".","Text","ActualWidth","FontFamily","FontStyle","FontWeight","FontStretch","FontSize","FlowDirection","Visibility","Padding","Language"})
        {
            var property=new D.Binding(path);
            if(label==null)property.RelativeSource=D.RelativeSource.Self;else property.Source=label;
            binding.Bindings.Add(property);
        }
        binding.Bindings.Add(new D.Binding(nameof(Enabled)){Source=converter});
        if(label==null)binding.Bindings.Add(new D.Binding("ToolTip"){RelativeSource=new D.RelativeSource(D.RelativeSourceMode.FindAncestor,typeof(C.Button),1),FallbackValue=null});
        return binding;
    }
    public object? Convert(object[] values,Type target,object parameter,CultureInfo culture)
    {
        if(values[0] is not C.TextBlock label || label.Visibility!=W.Visibility.Visible || label.ActualWidth<=0 ||
            string.IsNullOrEmpty(label.Text) || !Enabled || values.Length>13 && values[13]!=null && values[13]!=W.DependencyProperty.UnsetValue)return null;
        var face=new M.Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch);
        var text=new M.FormattedText(label.Text,label.Language.GetSpecificCulture(),label.FlowDirection,
            face,label.FontSize,M.Brushes.Black,M.VisualTreeHelper.GetDpi(label).PixelsPerDip);
        return text.Width>label.ActualWidth-label.Padding.Left-label.Padding.Right+0.1?label.Text:null;
    }
    public object[] ConvertBack(object value,Type[] targets,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}