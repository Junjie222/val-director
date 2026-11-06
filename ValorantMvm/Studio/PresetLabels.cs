using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace ValorantMvm;

// Keep stable selection keys out of the narrow Properties column. The star and tooltip distinguish
// included starting points from editable saved copies, including copies with the same friendly name.
static class PresetLabels
{
 internal static DataTemplate Template(Func<string,string> displayName)
 {
  var text=new FrameworkElementFactory(typeof(TextBlock));
  text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
  text.SetBinding(TextBlock.TextProperty,new Binding{Converter=new Label(displayName,false)});
  text.SetBinding(FrameworkElement.ToolTipProperty,new Binding{Converter=new Label(displayName,true)});
  return new DataTemplate{VisualTree=text};
 }
 sealed class Label(Func<string,string> displayName,bool tooltip) : IValueConverter
 {
  public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
  {
   if(value is not string key)return "";var included=key.StartsWith("Built-in / ",StringComparison.Ordinal);var name=displayName(key);
   return tooltip?(included?"Included preset: ":"Saved preset: ")+name:name+(included?" ★":"");
  }
  public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
 }
}
