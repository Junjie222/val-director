using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ValorantMvm;

// Render window (UE Movie Render Queue style): what to render, ranked quality with time estimates, output and look.
sealed class RenderDialog : Window
{
 public enum Target{Still,Shot,Window}
 public Target Choice {get;private set;}=Target.Still;
 readonly RadioButton still,shotTarget,windowTarget;readonly RadioButton[] quality;readonly ComboBox size,rate,look,focus;readonly TextBox folder;readonly CheckBox openFolder;readonly TextBlock estimate;
 readonly long shotMs,windowMs;
 static Brush Res(string key)=>(Brush)Application.Current.FindResource(key);
 static TextBlock Label(string text,bool muted=false,double size=12)=>new(){Text=text,FontSize=size,Foreground=muted?Res("Muted"):Res("Text"),TextWrapping=TextWrapping.Wrap,MaxWidth=480};
 public bool IncludeCrosshair {get;private set;}
 public RenderDialog(Window owner,string? shotLabel,long shotDurationMs,string windowLabel,long windowDurationMs,bool sequenceAllowed=true,string? shotUnavailable=null,string? windowDescription=null,bool allowBoth=false,bool? crosshairOption=null,Target? initial=null)
 {
  Owner=owner;Title="Render";Width=560;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Res("Panel");ShowInTaskbar=false;
  shotMs=shotDurationMs;windowMs=windowDurationMs;
  var root=new StackPanel{Margin=new(0)};Content=root;
  root.Children.Add(new Border{Background=Res("PanelHeader"),Padding=new(16,12,16,12),BorderBrush=Res("Divider"),BorderThickness=new(0,0,0,1),Child=new StackPanel{Children={Label("Render",false,16),Label("Path-traced renders use the same scene and camera as the viewport.",true,11.5)}}});
  var body=new StackPanel{Margin=new(16,12,16,8)};root.Children.Add(body);
  Expander Section(string header,UIElement content){var e=new Expander{Header=header,Content=content,Margin=new(0,0,0,8)};body.Children.Add(e);return e;}
  var what=new StackPanel();
  still=new RadioButton{GroupName="what",IsChecked=true,Content=new StackPanel{Children={Label("Current frame"),Label("One still image of what the viewport shows (PNG).",true,11)}}};what.Children.Add(still);
  shotTarget=new RadioButton{GroupName="what",IsEnabled=shotLabel is not null&&sequenceAllowed,Content=new StackPanel{Children={Label(shotLabel is null?"Shot camera":"Shot camera — "+shotLabel),Label(shotLabel is null?shotUnavailable??"Create a shot camera first (Shot camera button).":"Image sequence along your camera keys.",true,11)}}};what.Children.Add(shotTarget);
  windowTarget=new RadioButton{GroupName="what",IsEnabled=sequenceAllowed&&(allowBoth||shotLabel is null),Content=new StackPanel{Children={Label("Player POV — "+windowLabel),Label(windowDescription??"Image sequence of the recorded view for this replay window.",true,11)}}};what.Children.Add(windowTarget);
  CheckBox? cross=null;if(crosshairOption is bool on){cross=new CheckBox{Content=Label("Draw VALORANT's default crosshair on player-view renders (not this player's own crosshair: it is not in the replay)",true,11.5),IsChecked=on,Margin=new(2,6,0,0)};what.Children.Add(cross);}
  if(initial==Target.Shot&&shotTarget.IsEnabled)shotTarget.IsChecked=true;else if(initial==Target.Window&&windowTarget.IsEnabled)windowTarget.IsChecked=true;
  Section("What to render",what);
  var q=new StackPanel();quality=new RadioButton[RenderSettings.Qualities.Length];
  for(var i=0;i<quality.Length;i++){var (l,d,_)=RenderSettings.Qualities[i];var star=i==quality.Length-1?"  ★ best":i==2?"  recommended":"";quality[i]=new RadioButton{GroupName="quality",IsChecked=RenderSettings.Quality==i,Tag=i,Content=new StackPanel{Children={Label($"{i+1}. {l}{star}"),Label(d,true,11)}}};q.Children.Add(quality[i]);}
  Section("Quality (lowest to highest)",q);
  var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(130)});grid.ColumnDefinitions.Add(new());var row=0;
  void Row(string label,FrameworkElement control){grid.RowDefinitions.Add(new(){Height=GridLength.Auto});var t=Label(label,true);t.VerticalAlignment=VerticalAlignment.Center;Grid.SetRow(t,row);Grid.SetRow(control,row);Grid.SetColumn(control,1);control.Margin=new(0,0,0,6);grid.Children.Add(t);grid.Children.Add(control);row++;}
  size=new ComboBox{ItemsSource=RenderSettings.Sizes.Select(s=>s.Label).ToArray(),SelectedIndex=RenderSettings.Size};Row("Resolution",size);
  rate=new ComboBox{ItemsSource=RenderSettings.Rates.Select(r=>$"{r} fps").ToArray(),SelectedIndex=RenderSettings.Rate};Row("Frame rate",rate);
  var folderRow=new DockPanel();var browse=new Button{Content="Browse…",Margin=new(4,0,0,0)};DockPanel.SetDock(browse,Dock.Right);folderRow.Children.Add(browse);folder=new TextBox{Text=RenderSettings.OutputFolder};folderRow.Children.Add(folder);Row("Output folder",folderRow);
  browse.Click+=(s,e)=>{var picker=new Microsoft.Win32.OpenFolderDialog{Title="Render output folder"};if(Directory.Exists(folder.Text))picker.InitialDirectory=folder.Text;if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
  openFolder=new CheckBox{Content="Open the folder when finished",IsChecked=RenderSettings.OpenFolderWhenDone};Row("",openFolder);
  Section("Output",grid);
  var lookGrid=new Grid();lookGrid.ColumnDefinitions.Add(new(){Width=new GridLength(130)});lookGrid.ColumnDefinitions.Add(new());row=0;
  look=new ComboBox{ItemsSource=RenderSettings.Looks,SelectedIndex=RenderSettings.Look};focus=new ComboBox{ItemsSource=RenderSettings.Focuses.Select(f=>f.Label).ToArray(),SelectedIndex=RenderSettings.Focus};
  void LookRow(string label,FrameworkElement control){lookGrid.RowDefinitions.Add(new(){Height=GridLength.Auto});var t=Label(label,true);t.VerticalAlignment=VerticalAlignment.Center;Grid.SetRow(t,row);Grid.SetRow(control,row);Grid.SetColumn(control,1);control.Margin=new(0,0,0,6);lookGrid.Children.Add(t);lookGrid.Children.Add(control);row++;}
  LookRow("Colour",look);LookRow("Depth of field",focus);var lookSection=Section("Look (path traced)",lookGrid);
  estimate=Label("",false,12);estimate.Margin=new(2,4,0,0);body.Children.Add(estimate);
  var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,8,16,14)};root.Children.Add(buttons);
  var cancel=new Button{Content="Cancel",MinWidth=90,IsCancel=true};var go=new Button{Content="Render",MinWidth=110,IsDefault=true,Style=(Style)Application.Current.FindResource("Primary")};buttons.Children.Add(cancel);buttons.Children.Add(go);
  void Update(){var qi=quality.First(r=>r.IsChecked==true).Tag is int v?v:0;lookSection.IsEnabled=qi>0;rate.IsEnabled=still.IsChecked!=true;
   var per=RenderSettings.SecondsPerFrame(qi,size.SelectedIndex);var fps=RenderSettings.Rates[Math.Max(0,rate.SelectedIndex)];
   var frames=still.IsChecked==true?1:(int)Math.Ceiling((shotTarget.IsChecked==true?shotMs:windowMs)*fps/1000d)+1;
   estimate.Text=frames==1?$"Estimated time: about {RenderSettings.Duration(per+(qi>0?8:0))} for one {RenderSettings.Sizes[size.SelectedIndex].Label} image.":$"Estimated time: about {RenderSettings.Duration(frames*per+(qi>0?8:0))} ({frames} frames × {RenderSettings.Duration(per)}).";}
  foreach(var r in quality)r.Checked+=(s,e)=>Update();foreach(var r in new[]{still,shotTarget,windowTarget})r.Checked+=(s,e)=>Update();size.SelectionChanged+=(s,e)=>Update();rate.SelectionChanged+=(s,e)=>Update();Update();
  go.Click+=(s,e)=>
  {
   RenderSettings.Quality=quality.First(r=>r.IsChecked==true).Tag is int v?v:0;RenderSettings.Size=size.SelectedIndex;RenderSettings.Rate=rate.SelectedIndex;RenderSettings.Look=look.SelectedIndex;RenderSettings.Focus=focus.SelectedIndex;
   RenderSettings.OutputFolder=folder.Text.Trim();RenderSettings.OpenFolderWhenDone=openFolder.IsChecked==true;
   Choice=still.IsChecked==true?Target.Still:shotTarget.IsChecked==true?Target.Shot:Target.Window;IncludeCrosshair=cross?.IsChecked==true;DialogResult=true;
  };
 }
}
