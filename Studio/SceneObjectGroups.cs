using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
namespace ValorantMvm;
// The Outliner's scene objects under Actors, Lights, Screens, Props and Paint, each with its own colour. Only the display is grouped; the
// project keeps its order.
static class SceneObjectGroups
{
 internal static readonly string[] Names=["Actors","Lights","Screens","Props","Paint"];
 internal static string Of(SceneObject o)=>o.IsLight?"Lights":o.Kind switch{"actor"=>"Actors","screen"=>"Screens","paint" or "decal"=>"Paint",_=>"Props"};
 static uint Colour(string group)=>group switch{"Actors"=>0xFF9B7BE8,"Lights"=>0xFFE8B94C,"Screens"=>0xFF4CA9E8,"Paint"=>0xFFE8709B,_=>0xFF6FBF73};
 internal static ListCollectionView? View(IReadOnlyList<SceneObject>? objects)
 {
  if(objects is null)return null;var view=new ListCollectionView(objects.ToList());view.GroupDescriptions.Add(new PropertyGroupDescription{Converter=new GroupName()});view.CustomSort=Comparer<object>.Create((a,b)=>Array.IndexOf(Names,Of((SceneObject)a)).CompareTo(Array.IndexOf(Names,Of((SceneObject)b))) is var d&&d!=0?d:Index(objects,a).CompareTo(Index(objects,b)));return view;
 }
 static int Index(IReadOnlyList<SceneObject> objects,object o){for(var i=0;i<objects.Count;i++)if(ReferenceEquals(objects[i],o))return i;return -1;}
 sealed class GroupName:IValueConverter{public object Convert(object v,Type t,object? p,CultureInfo c)=>Of((SceneObject)v);public object ConvertBack(object v,Type t,object? p,CultureInfo c)=>throw new NotSupportedException();}
 internal sealed class BarBrush:IValueConverter{public object Convert(object v,Type t,object? p,CultureInfo c)=>TimelineInk.B(Colour(Of((SceneObject)v)));public object ConvertBack(object v,Type t,object? p,CultureInfo c)=>throw new NotSupportedException();}
 static T Parse<T>(string xaml)=>(T)XamlReader.Parse(xaml.Replace("NS","xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"",StringComparison.Ordinal));
 internal static readonly DataTemplate Row=MakeRow();
 static DataTemplate MakeRow()
 {
  var bar=new FrameworkElementFactory(typeof(Border));bar.SetValue(FrameworkElement.WidthProperty,3d);bar.SetValue(FrameworkElement.HeightProperty,14d);bar.SetValue(Border.CornerRadiusProperty,new CornerRadius(1));bar.SetValue(FrameworkElement.MarginProperty,new Thickness(2,0,8,0));bar.SetBinding(Border.BackgroundProperty,new Binding{Converter=new BarBrush()});
  var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new Binding("Name"));name.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);name.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
  var row=new FrameworkElementFactory(typeof(DockPanel));row.AppendChild(bar);row.AppendChild(name);var template=new DataTemplate(typeof(SceneObject)){VisualTree=row};
  var hidden=new DataTrigger{Binding=new Binding("Hidden"),Value=true};hidden.Setters.Add(new Setter(UIElement.OpacityProperty,.45));template.Triggers.Add(hidden);template.Seal();return template;
 }
 internal static readonly GroupStyle Style=new(){HeaderTemplate=Parse<DataTemplate>("""<DataTemplate NS><TextBlock Text="{Binding Name}" Foreground="#8C8C8C" FontSize="10.5" Margin="4,5,0,2"/></DataTemplate>""")};
}
