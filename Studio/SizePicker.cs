using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// The resolution row of the render dialogs: the listed sizes, and "Custom" with a width and a height of its own.
sealed class SizePicker:StackPanel
{
 readonly ComboBox list;readonly TextBox width,height;readonly Grid custom=new(){Margin=new(0,4,0,0),Visibility=Visibility.Collapsed};bool updating;
 internal event Action? Changed;
 internal string? Problem {get;private set;}
 // The last usable size; Problem says why the typed one is not.
 internal (int Width,int Height) Size {get;private set;}
 internal SizePicker(string name,int width,int height)
 {
  list=new ComboBox{Name=name+"Resolution",ItemsSource=RenderSettings.Sizes.Select(s=>s.Label).Append("Custom").ToArray()};Children.Add(list);Children.Add(custom);
  TextBox Field(string part,int column){var f=new TextBox{Name=name+part,Margin=new(0),ToolTip=part.EndsWith("Width",StringComparison.Ordinal)?"Width in pixels":"Height in pixels"};Grid.SetColumn(f,column);custom.Children.Add(f);f.TextChanged+=(s,e)=>Read();return f;}
  foreach(var star in new[]{true,false,true,false})custom.ColumnDefinitions.Add(new(){Width=star?new GridLength(1,GridUnitType.Star):GridLength.Auto});
  this.width=Field("CustomWidth",0);this.height=Field("CustomHeight",2);var times=Props.Label("×",true);times.Margin=new(6,0,6,0);Grid.SetColumn(times,1);custom.Children.Add(times);
  var turn=new Button{Name=name+"TurnSize",Content="Turn",Padding=new(7,2,7,2),Margin=new(4,0,0,0),ToolTip="Swap width and height"};Grid.SetColumn(turn,3);custom.Children.Add(turn);turn.Click+=(s,e)=>{var w=this.width.Text;updating=true;this.width.Text=this.height.Text;updating=false;this.height.Text=w;};
  list.SelectionChanged+=(s,e)=>Read();Set(width,height);
 }
 internal void Set(int w,int h)
 {
  updating=true;try{var row=Array.FindIndex(RenderSettings.Sizes,s=>s.Width==w&&s.Height==h);width.Text=w.ToString(CultureInfo.InvariantCulture);height.Text=h.ToString(CultureInfo.InvariantCulture);list.SelectedIndex=row<0?RenderSettings.Sizes.Length:row;}finally{updating=false;}Read();
 }
 void Read()
 {
  if(updating||width is null||height is null)return;var typed=list.SelectedIndex>=RenderSettings.Sizes.Length;custom.Visibility=typed?Visibility.Visible:Visibility.Collapsed;
  if(!typed)
  {
   var s=RenderSettings.Sizes[Math.Max(0,list.SelectedIndex)];Size=(s.Width,s.Height);Problem=null;
   updating=true;try{width.Text=s.Width.ToString(CultureInfo.InvariantCulture);height.Text=s.Height.ToString(CultureInfo.InvariantCulture);}finally{updating=false;}
  }
  else if(!int.TryParse(width.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var w)||!int.TryParse(height.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var h))Problem="Enter width and height in pixels.";
  else if(OutputFraming.Problem(w,h) is { } problem)Problem=problem;
  else{Problem=null;Size=(w,h);}
  Changed?.Invoke();
 }
}
