using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Output choices are visible beside a local composition draft. Cancel never applies that draft to the project.
sealed class RenderDialog : Window
{
 public enum Target{Still,Shot,Window}
 public Target Choice {get;private set;}=Target.Still;
 readonly RadioButton still,shotTarget,windowTarget;readonly ComboBox quality,size,format;readonly TextBox folder,rate;readonly CheckBox openFolder;readonly TextBlock estimate,qualityDetail;
 readonly Image previewImage=new(){Name="RenderPreviewImage",Stretch=Stretch.Uniform};
 readonly TextBlock previewPlaceholder=Label("Preview this paused frame",true);
 CompositionSettings draft=RenderSettings.CaptureComposition();
 public CompositionPanel Composition {get;}
 public CompositionSettings DraftComposition=>draft with{};
 public event EventHandler<RenderPreviewRequest>? PreviewRenderRequested;
 public event EventHandler? PreviewCancelRequested;
 readonly long shotMs,windowMs;
 static Brush Res(string key)=>(Brush)Application.Current.FindResource(key);
 static TextBlock Label(string text,bool muted=false,double size=12)=>new(){Text=text,FontSize=size,Foreground=muted?Res("Muted"):Res("Text"),TextWrapping=TextWrapping.Wrap};
 public bool IncludeCrosshair {get;private set;}
 public RenderPreviewRequest CreatePreviewRequest(){var target=RenderSettings.Sizes[Math.Max(0,size.SelectedIndex)];return RenderPreviewRequest.Create(draft,Math.Max(0,quality.SelectedIndex),target.Width,target.Height);}
 public void SetPreviewStatus(string text,bool busy=false)=>Composition.SetPreviewStatus(text,busy);
 public void SetPreviewImage(byte[] pixels,int width,int height){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);bitmap.Freeze();previewImage.Source=bitmap;previewPlaceholder.Visibility=Visibility.Collapsed;}
 public void ClearPreviewImage(){previewImage.Source=null;previewPlaceholder.Visibility=Visibility.Visible;}
 public RenderDialog(Window owner,string? shotLabel,long shotDurationMs,string windowLabel,long windowDurationMs,bool sequenceAllowed=true,string? shotUnavailable=null,string? windowDescription=null,bool allowBoth=false,bool? crosshairOption=null,Target? initial=null)
 {
  Owner=owner;Title="Render";Width=1000;Height=800;MinWidth=860;MinHeight=560;MaxHeight=Math.Max(560,SystemParameters.WorkArea.Height-40);ResizeMode=ResizeMode.CanResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Res("Panel");ShowInTaskbar=false;shotMs=shotDurationMs;windowMs=windowDurationMs;
  var root=new DockPanel();Content=root;var header=new Border{Background=Res("PanelHeader"),Padding=new(18,12,18,12),BorderBrush=Res("Divider"),BorderThickness=new(0,0,0,1),Child=new StackPanel{Children={Label("Render",false,17),Label("Choose the output, then preview this frame before exporting. Changes apply when you render.",true,11.5)}}};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
  var footer=new DockPanel{Margin=new(18,10,18,14)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);var cancel=new Button{Content="Cancel",MinWidth=90,IsCancel=true};var go=new Button{Name="RenderConfirm",Content="Render",MinWidth=110,IsDefault=true,Style=(Style)Application.Current.FindResource("Primary")};actions.Children.Add(cancel);actions.Children.Add(go);estimate=Label("",true,11.5);estimate.Margin=new(0,0,14,0);estimate.VerticalAlignment=VerticalAlignment.Center;footer.Children.Add(estimate);
  var columns=new Grid{Margin=new(18,12,18,0)};columns.ColumnDefinitions.Add(new(){Width=new GridLength(1.05,GridUnitType.Star)});columns.ColumnDefinitions.Add(new(){Width=new GridLength(20)});columns.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(columns);
  var basic=new StackPanel();var left=new DockPanel();columns.Children.Add(left);left.Children.Add(new ScrollViewer{Content=basic,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  void Heading(string text){var h=Label(text,false,13);h.FontWeight=FontWeights.SemiBold;h.Margin=new(0,4,0,8);basic.Children.Add(h);}
  Heading("What to render");
  RadioButton TargetChoice(string title,string detail,bool enabled=true){var name=Label(title);var description=Label(detail,true,11);name.MaxWidth=description.MaxWidth=340;return new(){GroupName="what",IsEnabled=enabled,HorizontalContentAlignment=HorizontalAlignment.Stretch,Content=new StackPanel{Children={name,description}}};}
  still=TargetChoice("Current frame","One PNG of the current camera.");still.Name="RenderTargetStill";still.IsChecked=true;basic.Children.Add(still);
  shotTarget=TargetChoice(shotLabel is null?"Shot camera":"Shot camera — "+shotLabel,shotLabel is null?shotUnavailable??"Add two camera keys to render a shot.":"Render the selected interval with the campath camera.",shotLabel is not null&&sequenceAllowed);shotTarget.Name="RenderTargetShot";basic.Children.Add(shotTarget);
  windowTarget=TargetChoice("Player POV — "+windowLabel,windowDescription??"Render the selected replay interval.",sequenceAllowed&&(allowBoth||shotLabel is null));windowTarget.Name="RenderTargetPov";basic.Children.Add(windowTarget);
  CheckBox? cross=null;if(crosshairOption is bool on){var caption=Label("Include the default VALORANT crosshair in player-view renders",true,11);caption.MaxWidth=340;cross=new CheckBox{Content=caption,ToolTip="The player's own crosshair is not stored in this replay.",IsChecked=on,Margin=new(2,4,0,8)};basic.Children.Add(cross);}
  if(initial==Target.Shot&&shotTarget.IsEnabled)shotTarget.IsChecked=true;else if(initial==Target.Window&&windowTarget.IsEnabled)windowTarget.IsChecked=true;
  Heading("Quality & output");
  var output=new Grid();output.ColumnDefinitions.Add(new(){Width=new GridLength(94)});output.ColumnDefinitions.Add(new());basic.Children.Add(output);var row=0;
  void Row(string label,FrameworkElement control){output.RowDefinitions.Add(new(){Height=GridLength.Auto});var t=Label(label,true,11.5);t.Margin=new(0,0,8,7);t.VerticalAlignment=VerticalAlignment.Center;Grid.SetRow(t,row);Grid.SetRow(control,row);Grid.SetColumn(control,1);control.Margin=new(0,0,0,7);output.Children.Add(t);output.Children.Add(control);row++;}
  quality=new ComboBox{Name="RenderQuality",ItemsSource=RenderSettings.Qualities.Select((q,i)=>q.Label+(i==2?" · recommended":"")).ToArray(),SelectedIndex=RenderSettings.Quality};Row("Quality",quality);qualityDetail=Label("",true,11);Row("",qualityDetail);
  size=new ComboBox{Name="RenderResolution",ItemsSource=RenderSettings.Sizes.Select(s=>s.Label).ToArray(),SelectedIndex=RenderSettings.Size};Row("Resolution",size);
  format=new ComboBox{Name="RenderFormat",ItemsSource=new[]{"MP4 video · H.264","PNG image sequence"},SelectedIndex=RenderSettings.Video?0:1};Row("Clip format",format);
  rate=new TextBox{Name="RenderFrameRate",Text=RenderSettings.FrameRate.ToString(),ToolTip="Any frame rate from 1 to 240, including decimals or ratios such as 30000/1001"};var rateRow=new DockPanel();var presets=new Button{Content="Presets ▾",Padding=new(7,2,7,2),Margin=new(4,0,0,0)};DockPanel.SetDock(presets,Dock.Right);rateRow.Children.Add(presets);rateRow.Children.Add(rate);Row("Frame rate",rateRow);presets.Click+=(s,e)=>{var menu=new ContextMenu();foreach(var value in new[]{"24","25","30","48","50","60","120","24000/1001","30000/1001","60000/1001"}){var item=new MenuItem{Header=value};item.Click+=(a,b)=>rate.Text=value;menu.Items.Add(item);}menu.PlacementTarget=presets;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
  var folderRow=new DockPanel();var browse=new Button{Content="Browse…",Margin=new(4,0,0,0),Padding=new(7,3,7,3)};DockPanel.SetDock(browse,Dock.Right);folderRow.Children.Add(browse);folder=new TextBox{Name="RenderOutputFolder",Text=RenderSettings.OutputFolder};folderRow.Children.Add(folder);Row("Folder",folderRow);browse.Click+=(s,e)=>{var picker=new Microsoft.Win32.OpenFolderDialog{Title="Render output folder"};if(Directory.Exists(folder.Text))picker.InitialDirectory=folder.Text;if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
  openFolder=new CheckBox{Content="Open folder when finished",IsChecked=RenderSettings.OpenFolderWhenDone};Row("",openFolder);
  var previewBlock=new StackPanel{Margin=new(0,0,0,12)};var previewTitle=Label("Frame preview",false,13);previewTitle.Margin=new(0,0,0,7);previewBlock.Children.Add(previewTitle);var previewHost=new Grid{Height=180,Background=Brushes.Black};previewHost.Children.Add(previewImage);previewPlaceholder.HorizontalAlignment=HorizontalAlignment.Center;previewPlaceholder.VerticalAlignment=VerticalAlignment.Center;previewHost.Children.Add(previewPlaceholder);previewBlock.Children.Add(new Border{BorderBrush=Res("Divider"),BorderThickness=new(1),Child=previewHost});DockPanel.SetDock(previewBlock,Dock.Top);left.Children.Insert(0,previewBlock);
  Composition=new(()=>draft,s=>draft=s,CreatePreviewRequest);Composition.PreviewRenderRequested+=(s,e)=>PreviewRenderRequested?.Invoke(this,e);Composition.PreviewCancelRequested+=(s,e)=>PreviewCancelRequested?.Invoke(this,EventArgs.Empty);
  var right=new DockPanel();Grid.SetColumn(right,2);columns.Children.Add(right);var lookHeading=Label("Composition",false,13);lookHeading.FontWeight=FontWeights.SemiBold;lookHeading.Margin=new(2,4,0,8);DockPanel.SetDock(lookHeading,Dock.Top);right.Children.Add(lookHeading);var sceneHint=Label("Sun and fog are scene elements. Adjust them with the Scene tab in the main workspace.",true,11);sceneHint.Margin=new(2,0,0,8);DockPanel.SetDock(sceneHint,Dock.Top);right.Children.Add(sceneHint);right.Children.Add(new ScrollViewer{Content=Composition,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  void Update()
  {
   var qi=Math.Max(0,quality.SelectedIndex);var si=Math.Max(0,size.SelectedIndex);rate.IsEnabled=presets.IsEnabled=format.IsEnabled=still.IsChecked!=true;qualityDetail.Text=RenderSettings.Qualities[qi].Detail;Composition.RefreshPreviewRequest();
   if(!VideoFrameRate.TryParse(rate.Text,out var fps)){if(still.IsChecked==true)fps=RenderSettings.FrameRate;else{estimate.Text="Frame rate: enter 1–240 fps.";return;}}
   var per=RenderSettings.SecondsPerFrame(qi,si);var frames=still.IsChecked==true?1:(int)Math.Ceiling((shotTarget.IsChecked==true?shotMs:windowMs)*fps.Value/1000d);estimate.Text=qi>0&&draft.AdaptiveSampling?$"{frames} frames · adaptive, up to {RenderSettings.Qualities[qi].Samples} samples/pixel":$"Fixed-sample estimate: {RenderSettings.Duration(frames*per+(qi>0?8:0))} · {frames} "+(frames==1?"frame":"frames");if(qi==0&&draft.DepthOfField)estimate.Text+="\nDOF needs a traced quality.";
  }
  quality.SelectionChanged+=(s,e)=>Update();size.SelectionChanged+=(s,e)=>Update();rate.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>Update()));foreach(var target in new[]{still,shotTarget,windowTarget})target.Checked+=(s,e)=>Update();Composition.SettingsChanged+=(s,e)=>Update();Update();
  go.Click+=(s,e)=>
  {
   if(!Composition.CommitPendingEdits()){Composition.SetPreviewStatus("Check the highlighted number fields.");return;}
   if(CineProjectStore.FolderProblem(folder.Text.Trim()) is { } problem){estimate.Text=problem;folder.Focus();return;}
   if(!VideoFrameRate.TryParse(rate.Text,out var selectedRate)){if(still.IsChecked==true)selectedRate=RenderSettings.FrameRate;else{estimate.Text="Frame rate: enter 1–240 fps.";rate.Focus();return;}}
   RenderSettings.Quality=Math.Max(0,quality.SelectedIndex);RenderSettings.Size=Math.Max(0,size.SelectedIndex);RenderSettings.CustomFrameRate=selectedRate.ToString();RenderSettings.Video=format.SelectedIndex==0;RenderSettings.RestoreComposition(draft);RenderSettings.OutputFolder=folder.Text.Trim();RenderSettings.OpenFolderWhenDone=openFolder.IsChecked==true;
   Choice=still.IsChecked==true?Target.Still:shotTarget.IsChecked==true?Target.Shot:Target.Window;IncludeCrosshair=cross?.IsChecked==true;DialogResult=true;
  };
  Closed+=(s,e)=>PreviewCancelRequested?.Invoke(this,EventArgs.Empty);
 }
}
