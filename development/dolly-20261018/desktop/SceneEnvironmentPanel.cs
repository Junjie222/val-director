using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ValorantMvm;

// Scene edits deliberately share the existing persisted fields. Colour grading and the viewport-look
// switch never own these values. Sun is directional; fog is a world-height layer, not a placed prop.
static class SceneEnvironmentEdits
{
 internal static CompositionSettings PreserveEnvironment(CompositionSettings source,CompositionSettings target)=>target with
 {
  CustomLighting=source.CustomLighting,SunAzimuth=source.SunAzimuth,SunElevation=source.SunElevation,SunIntensity=source.SunIntensity,
  SkyIntensity=source.SkyIntensity,SunWarmth=source.SunWarmth,SunAngularSize=source.SunAngularSize,
  CustomFog=source.CustomFog,FogEnabled=source.FogEnabled,FogDensity=source.FogDensity,FogHeightCm=source.FogHeightCm,
  FogHeightFalloff=source.FogHeightFalloff,FogStartCm=source.FogStartCm,FogRed=source.FogRed,FogGreen=source.FogGreen,FogBlue=source.FogBlue
 };
 internal static double CameraAzimuth(CameraPose camera)=>CameraMath.Wrap(90-camera.Yaw);
 internal static CompositionSettings PlaceSun(CompositionSettings s,CameraPose camera,double relativeYaw=0,double? elevation=null)=>s with
 {CustomLighting=true,SunAzimuth=CameraMath.Wrap(CameraAzimuth(camera)-relativeYaw),SunElevation=Math.Clamp(elevation??camera.Pitch,-10,90)};
 internal static CompositionSettings SunPreset(CompositionSettings s,CameraPose camera,int preset)=>PlaceSun(s,camera,-45,preset switch{0=>18,2=>8,_=>55}) with
 {SunIntensity=preset switch{0=>1.2,2=>1.5,_=>1.4},SkyIntensity=preset==2?.65:1,SunWarmth=preset switch{0=>.45,2=>.85,_=>0},SunAngularSize=preset==1?.5357:2};
 internal static CompositionSettings FogPreset(CompositionSettings s,int preset)=>s with
 {CustomFog=true,FogEnabled=preset!=3,FogDensity=preset switch{0=>.35,1=>1.2,2=>2.5,_=>s.FogDensity},FogHeightFalloff=1,FogStartCm=preset==0?700:0,FogRed=.62,FogGreen=.72,FogBlue=.8};
 internal static CompositionSettings ResetSun(CompositionSettings s)=>PreserveEnvironment(new CompositionSettings(),s) with
 {CustomFog=s.CustomFog,FogEnabled=s.FogEnabled,FogDensity=s.FogDensity,FogHeightCm=s.FogHeightCm,FogHeightFalloff=s.FogHeightFalloff,FogStartCm=s.FogStartCm,FogRed=s.FogRed,FogGreen=s.FogGreen,FogBlue=s.FogBlue};
 internal static CompositionSettings ResetFog(CompositionSettings s)=>PreserveEnvironment(new CompositionSettings(),s) with
 {CustomLighting=s.CustomLighting,SunAzimuth=s.SunAzimuth,SunElevation=s.SunElevation,SunIntensity=s.SunIntensity,SkyIntensity=s.SkyIntensity,SunWarmth=s.SunWarmth,SunAngularSize=s.SunAngularSize};
 internal static CompositionSettings FogAtCamera(CompositionSettings s,CameraPose camera)=>s with{CustomFog=true,FogEnabled=true,FogHeightCm=Math.Clamp(camera.Z,-100000,100000)};
}

sealed class SceneEnvironmentPanel : StackPanel
{
 static readonly ControlTemplate ElementTemplate=(ControlTemplate)XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Border x:Name="Tile" Background="#292D31" BorderBrush="#454D55" BorderThickness="1" CornerRadius="3" Padding="{TemplateBinding Padding}">
   <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
  </Border>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Tile" Property="Background" Value="#343E47"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="Tile" Property="Background" Value="#263E51"/><Setter TargetName="Tile" Property="BorderBrush" Value="#69B6EB"/></Trigger>
   <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Tile" Property="BorderBrush" Value="White"/></Trigger>
   <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> set;readonly Func<CameraPose> camera;
 readonly List<Action<CompositionSettings>> refresh=[];readonly List<Func<bool>> commit=[];readonly List<Action> clearDrafts=[];
 readonly StackPanel sun=new(),fog=new();readonly ToggleButton sunItem,fogItem;readonly SunPlacementMap sky;
 readonly TextBlock sunState,fogState,position;bool updating;int selected;
 public event EventHandler? SettingsChanged;
 static Brush Ink(string resource,Color fallback)=>Application.Current?.TryFindResource(resource) as Brush??new SolidColorBrush(fallback);
 static TextBlock Text(string value,bool muted=false,double size=11.5)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,FontSize=size,Foreground=Ink(muted?"Muted":"Text",muted?Colors.LightGray:Colors.White),VerticalAlignment=VerticalAlignment.Center};
 internal CompositionSettings Capture()=>get() with{};
 internal int SelectedElement=>selected;
 internal SceneEnvironmentPanel(Func<CameraPose> camera,Func<CompositionSettings>? get=null,Action<CompositionSettings>? set=null)
 {
  if((get is null)!=(set is null))throw new ArgumentException("Scene editing needs both a reader and writer.");this.get=get??(()=>RenderSettings.CaptureComposition());this.set=set??(s=>RenderSettings.Composition=s);this.camera=camera;
  Name="SceneEnvironment";Margin=new(10,8,10,10);
  var title=Text("Scene environment",false,15);title.FontWeight=FontWeights.SemiBold;Children.Add(title);
  var intro=Text("Select an element to shape the light and atmosphere. Changes appear in the viewport and in renders.",true);intro.Margin=new(0,4,0,10);Children.Add(intro);
  var elements=new UniformGrid{Columns=2,Margin=new(0,0,0,12)};Children.Add(elements);
  (ToggleButton Button,TextBlock State) Element(string label,string glyph,string name)
  {
   var text=Text(label,false,13);text.FontWeight=FontWeights.SemiBold;var state=Text("",true,10.5);state.Margin=new(0,3,0,0);
   var icon=Text(glyph,false,23);icon.Margin=new(0,0,9,0);icon.Foreground=new SolidColorBrush(label=="Sun"?Color.FromRgb(247,202,113):Color.FromRgb(162,199,220));
   var row=new StackPanel{Orientation=Orientation.Horizontal,Children={icon,new StackPanel{Children={text,state}}}};
   var button=new ToggleButton{Name=name,Content=row,Template=ElementTemplate,Padding=new(10,8,10,8),Margin=new(0,0,label=="Sun"?5:0,0),HorizontalContentAlignment=HorizontalAlignment.Left,ToolTip="Select "+label.ToLowerInvariant()+" scene element"};AutomationProperties.SetName(button,label+" scene element");elements.Children.Add(button);return(button,state);
  }
  (sunItem,sunState)=Element("Sun","☀","SceneSunElement");(fogItem,fogState)=Element("Fog","≋","SceneFogElement");sunItem.Click+=(s,e)=>SelectElement(0);fogItem.Click+=(s,e)=>SelectElement(1);
  Children.Add(sun);Children.Add(fog);
  var useSun=new CheckBox{Name="SceneSunEnabled",Content="Use my sun lighting",Margin=new(0,0,0,6),ToolTip="Replace the map lighting with the sun below. Reset returns to the original map lighting."};sun.Children.Add(useSun);useSun.Checked+=(s,e)=>Change(v=>v with{CustomLighting=true});useSun.Unchecked+=(s,e)=>Change(v=>v with{CustomLighting=false});refresh.Add(s=>useSun.IsChecked=s.CustomLighting);
  var sunTools=new StackPanel();sun.Children.Add(sunTools);refresh.Add(s=>sunTools.Opacity=s.CustomLighting?1:.62);
  var sunHint=Text("Where should the light come from? Drag the sun across the sky below, relative to your current view. This enables your sun.",true);sunHint.Margin=new(0,0,0,6);sunTools.Children.Add(sunHint);
  sky=new SunPlacementMap{Name="SceneSunSky",Height=137,MinWidth=180,ToolTip="Drag horizontally around your view; drag up for a higher sun. Arrow keys move 5°, Shift moves 1°."};sunTools.Children.Add(sky);sky.Placed+=(azimuth,elevation)=>Change(v=>v with{CustomLighting=true,SunAzimuth=azimuth,SunElevation=elevation});
  position=Text("",true,10.5);position.Margin=new(0,4,0,7);sunTools.Children.Add(position);
  var placement=new UniformGrid{Columns=3,Margin=new(0,0,0,5)};sunTools.Children.Add(placement);
  foreach(var item in new[]{("From left",-70d),("From front",0d),("From right",70d)}){var offset=item.Item2;placement.Children.Add(Button(item.Item1,"SceneSun"+item.Item1.Replace(" ",""),()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera(),offset,Math.Max(15,v.SunElevation)))));}
  sunTools.Children.Add(Button("Place sun where camera looks","SceneSunFromCamera",()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera()))));
  var directionHelp=Text("Fly with RMB + WASD, aim at a point in the sky, then place the sun there. The sun lights the whole scene; it has no distance.",true,10.5);directionHelp.Margin=new(0,4,0,10);sunTools.Children.Add(directionHelp);
  Presets(sunTools,"Start with",new[]{"Morning","Daylight","Sunset"},i=>Change(v=>SceneEnvironmentEdits.SunPreset(v,camera(),i)),"SceneSunPreset");
  Number(sunTools,"Brightness","SceneSunBrightness",0,8,.1,s=>s.SunIntensity,(s,v)=>s with{CustomLighting=true,SunIntensity=v},"0 = no direct sun");
  Number(sunTools,"Fill light","SceneSkyBrightness",0,4,.1,s=>s.SkyIntensity,(s,v)=>s with{CustomLighting=true,SkyIntensity=v},"Light in shaded areas");
  Number(sunTools,"Warmth","SceneSunWarmth",-1,1,.05,s=>s.SunWarmth,(s,v)=>s with{CustomLighting=true,SunWarmth=v},"Cool blue ↔ warm gold");
  var fine=new StackPanel();sunTools.Children.Add(new Expander{Header="Fine adjustment",Content=fine,Margin=new(0,3,0,6)});
  Number(fine,"Sun height","SceneSunElevation",-10,90,1,s=>s.SunElevation,(s,v)=>s with{CustomLighting=true,SunElevation=v},"Degrees above the horizon");
  Number(fine,"Shadow softness","SceneSunSoftness",.1,10,.1,s=>s.SunAngularSize,(s,v)=>s with{CustomLighting=true,SunAngularSize=v},"Larger sun = softer traced shadows");
  sun.Children.Add(Button("Reset sun to map lighting","SceneSunReset",()=>Reset(SceneEnvironmentEdits.ResetSun)));
  sun.Children.Add(Text("Lighting is visible in Lit mode. Render preview shows traced light and shadow softness.",true,10.5));
  var useFog=new CheckBox{Name="SceneFogEnabled",Content="Enable fog",Margin=new(0,0,0,6),ToolTip="Toggle scene fog. Reset restores the map's original fog."};fog.Children.Add(useFog);useFog.Checked+=(s,e)=>Change(v=>v with{CustomFog=true,FogEnabled=true});useFog.Unchecked+=(s,e)=>Change(v=>v with{CustomFog=true,FogEnabled=false});refresh.Add(s=>useFog.IsChecked=!s.CustomFog||s.FogEnabled);
  fog.Children.Add(Text("Fog softens distant scenery and gathers below a world-height layer. Start with a preset, then adjust its amount.",true));
  Presets(fog,"Start with",new[]{"Haze","Mist","Heavy","Clear"},i=>Change(v=>SceneEnvironmentEdits.FogPreset(v,i)),"SceneFogPreset");
  Number(fog,"Amount","SceneFogAmount",0,5,.05,s=>s.FogDensity,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogDensity=v},"Less ↔ thicker");
  var colourTitle=Text("Fog colour",true);colourTitle.Margin=new(0,5,0,5);fog.Children.Add(colourTitle);
  var colours=new UniformGrid{Columns=3,Margin=new(0,0,0,6)};fog.Children.Add(colours);
  (string Name,byte R,byte G,byte B)[] palette=[("Pearl",184,193,195),("Blue",138,176,207),("Warm",218,191,150),("White",226,230,229),("Teal",124,180,181),("Violet",164,156,192)];
  foreach(var tone in palette)
  {
   var swatch=new Border{Width=13,Height=13,Background=new SolidColorBrush(Color.FromRgb(tone.R,tone.G,tone.B)),Margin=new(0,0,5,0)};
   var button=Button(new StackPanel{Orientation=Orientation.Horizontal,Children={swatch,Text(tone.Name,false,10.5)}},"SceneFogColour"+tone.Name,()=>Change(s=>s with{CustomFog=true,FogEnabled=true,FogRed=tone.R/255d,FogGreen=tone.G/255d,FogBlue=tone.B/255d}));colours.Children.Add(button);
  }
  var currentColour=new Border{Height=4,Margin=new(0,0,0,8)};fog.Children.Add(currentColour);refresh.Add(s=>{currentColour.Background=new SolidColorBrush(Color.FromRgb((byte)Math.Round(s.FogRed*255),(byte)Math.Round(s.FogGreen*255),(byte)Math.Round(s.FogBlue*255)));currentColour.ToolTip=s.CustomFog?"Your fog colour":"Stored colour; map fog is active until you edit";});
  Number(fog,"Clear foreground","SceneFogStart",0,1000,1,s=>s.FogStartCm/100,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogStartCm=v*100},"Metres before fog starts");
  Number(fog,"Layer height","SceneFogHeight",-1000,1000,.1,s=>s.FogHeightCm/100,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogHeightCm=v*100},"Metres above world zero");
  fog.Children.Add(Button("Put fog layer at camera height","SceneFogAtCamera",()=>Change(v=>SceneEnvironmentEdits.FogAtCamera(v,camera()))));
  fog.Children.Add(Text("Move the camera to the height you want, then use this button. Raise the layer to cover more of the scene.",true,10.5));
  var fogFine=new StackPanel();fog.Children.Add(new Expander{Header="Fine adjustment",Content=fogFine,Margin=new(0,8,0,6)});
  Number(fogFine,"Layer fade","SceneFogFalloff",0,4,.05,s=>s.FogHeightFalloff,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogHeightFalloff=v},"Higher values keep fog closer to its layer");
  fog.Children.Add(Button("Reset fog to map atmosphere","SceneFogReset",()=>Reset(SceneEnvironmentEdits.ResetFog)));
  var footer=Text("Scene elements are saved with the project. “Show look in viewport” only controls colour and framing.",true,10.5);footer.Margin=new(0,12,0,0);Children.Add(footer);
  SelectElement(0);Refresh();
 }
 Button Button(object label,string name,Action action)
 {var b=new Button{Name=name,Content=label,Padding=new(6,5,6,5),Margin=new(0,0,3,4),HorizontalContentAlignment=HorizontalAlignment.Center};b.Click+=(s,e)=>action();return b;}
 void Presets(Panel parent,string label,string[] names,Action<int> choose,string id)
 {var title=Text(label,true);title.Margin=new(0,8,0,5);parent.Children.Add(title);var grid=new UniformGrid{Columns=names.Length,Margin=new(0,0,0,5)};parent.Children.Add(grid);for(var i=0;i<names.Length;i++){var index=i;grid.Children.Add(Button(names[i],id+i,()=>choose(index)));}}
 internal void SelectElement(int index){selected=index==1?1:0;sunItem.IsChecked=selected==0;fogItem.IsChecked=selected==1;sun.Visibility=selected==0?Visibility.Visible:Visibility.Collapsed;fog.Visibility=selected==1?Visibility.Visible:Visibility.Collapsed;}
 internal void Refresh(){updating=true;try{var s=Capture();foreach(var action in refresh)action(s);sunState.Text=s.CustomLighting?"Your lighting":"Map lighting";fogState.Text=!s.CustomFog?"Map atmosphere":s.FogEnabled?"Your atmosphere":"Off";RefreshCamera();}finally{updating=false;}}
 // A project boundary discards the previous project's drafts. Playback and camera refresh deliberately
 // use Refresh/RefreshCamera so incomplete numbers in the current project remain editable.
 internal void RestoreProjectSettings(){foreach(var clear in clearDrafts)clear();Refresh();}
 internal void RefreshCamera(){var s=Capture();sky.Update(s,camera());var relative=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera())-s.SunAzimuth);position.Text=$"Sun {s.SunElevation:0.#}° above horizon · {(Math.Abs(relative)<15?"ahead":Math.Abs(relative)>165?"behind":relative<0?"to your left":"to your right")}";}
 internal bool CommitPendingEdits(){var valid=true;foreach(var apply in commit)valid=apply()&&valid;return valid;}
 void Reset(Func<CompositionSettings,CompositionSettings> edit){foreach(var clear in clearDrafts)clear();Change(edit);Refresh();}
 void Change(Func<CompositionSettings,CompositionSettings> edit){if(updating)return;var before=Capture();var after=edit(before);after.Validate();if(after==before)return;set(after);Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 void Number(Panel parent,string label,string name,double min,double max,double step,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,string help)
 {
  var field=new StackPanel{Margin=new(0,5,0,3)};parent.Children.Add(field);var head=new Grid();head.ColumnDefinitions.Add(new());head.ColumnDefinitions.Add(new(){Width=new GridLength(63)});field.Children.Add(head);head.Children.Add(Text(label));var number=new TextBox{Name=name+"Value",Padding=new(3,2,3,2),TextAlignment=TextAlignment.Right,FontSize=11,ToolTip=help};Grid.SetColumn(number,1);head.Children.Add(number);
  var slider=new Slider{Name=name,Minimum=min,Maximum=max,SmallChange=step,LargeChange=step*5,TickFrequency=step,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,Margin=new(0,3,0,0),ToolTip=help};field.Children.Add(slider);field.Children.Add(Text(help,true,10.5));AutomationProperties.SetName(slider,label);AutomationProperties.SetName(number,label+" value");
  var draft=new NumericSettingDraft(min,max);var error=Text("",false,10.5);error.Foreground=Brushes.Salmon;error.Visibility=Visibility.Collapsed;field.Children.Add(error);
  void Error(){error.Text=draft.Error??"";error.Visibility=draft.Error is null?Visibility.Collapsed:Visibility.Visible;}
  void Write(){var was=updating;updating=true;try{number.Text=draft.Text;Error();}finally{updating=was;}}
  bool Commit(){if(updating||!draft.IsDirty)return draft.Error is null;if(!draft.TryCommit(out var value)){Error();return false;}Change(s=>edit(s,value));Write();return true;}
  slider.ValueChanged+=(s,e)=>{if(updating)return;draft.Refresh(e.NewValue,true);Change(v=>edit(v,e.NewValue));Write();};number.TextChanged+=(s,e)=>{if(!updating){draft.Edit(number.Text);Error();}};number.LostKeyboardFocus+=(s,e)=>Commit();number.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){Commit();e.Handled=true;}else if(e.Key==Key.Escape){draft.Refresh(read(Capture()),true);Write();e.Handled=true;}};
  commit.Add(()=>{var valid=Commit();if(!valid)SelectElement(fog.IsAncestorOf(field)?1:0);return valid;});clearDrafts.Add(()=>draft.Refresh(read(Capture()),true));refresh.Add(s=>{slider.Value=read(s);draft.Refresh(read(s));number.Text=draft.Text;Error();});
 }
}

// A camera-relative sky, not a cosmetic illustration: pointer/keyboard position authors the exact
// world-space angles consumed by both renderers. Horizon stays at zero degrees, even when looking down.
sealed class SunPlacementMap : FrameworkElement
{
 CompositionSettings settings=new();CameraPose camera=new(0,0,0,0,0,0,90);
 internal event Action<double,double>? Placed;
 internal SunPlacementMap(){Focusable=true;Cursor=Cursors.Cross;AutomationProperties.SetName(this,"Sun position in sky");AutomationProperties.SetHelpText(this,"Drag to move the sun. Left and right turn around your current view; up raises the sun. Arrow keys move five degrees, Shift moves one degree.");}
 internal void Update(CompositionSettings s,CameraPose pose){if(settings==s&&camera==pose)return;settings=s;camera=pose;InvalidateVisual();}
 internal static (double Azimuth,double Elevation) FromPoint(double x,double y,double width,double height,CameraPose camera)
 {var relative=Math.Clamp(x/Math.Max(1,width),0,1)*360-180;return(CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-relative),Math.Clamp(90-Math.Clamp(y/Math.Max(1,height),0,1)*100,-10,90));}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);Focus();CaptureMouse();Place(e.GetPosition(this));e.Handled=true;}
 protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed){Place(e.GetPosition(this));e.Handled=true;}}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);if(IsMouseCaptured){ReleaseMouseCapture();e.Handled=true;}}
 void Place(Point point){var p=FromPoint(point.X,point.Y,ActualWidth,ActualHeight,camera);Placed?.Invoke(p.Azimuth,p.Elevation);}
 protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);var step=(Keyboard.Modifiers&ModifierKeys.Shift)!=0?1:5;var az=settings.SunAzimuth;var el=settings.SunElevation;switch(e.Key){case Key.Left:az+=step;break;case Key.Right:az-=step;break;case Key.Up:el+=step;break;case Key.Down:el-=step;break;default:return;}Placed?.Invoke(CameraMath.Wrap(az),Math.Clamp(el,-10,90));e.Handled=true;}
 protected override void OnRender(DrawingContext dc)
 {
  base.OnRender(dc);var w=ActualWidth;var h=ActualHeight;if(w<=0||h<=0)return;var horizon=h*.9;
  dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(41,68,91),Color.FromRgb(108,137,148),90),new Pen(IsKeyboardFocused?Brushes.White:new SolidColorBrush(Color.FromRgb(105,130,146)),1),new Rect(0,0,w,h),4,4);
  dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(47,55,59)),null,new Rect(0,horizon,w,h-horizon));var grid=new Pen(new SolidColorBrush(Color.FromArgb(85,211,225,233)),1);
  for(var i=1;i<4;i++)dc.DrawLine(grid,new Point(w*i/4,0),new Point(w*i/4,horizon));dc.DrawLine(grid,new Point(0,horizon),new Point(w,horizon));
  void Label(string value,double x,double y){var text=new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(text,new Point(Math.Clamp(x-text.Width/2,4,Math.Max(4,w-text.Width-4)),y));}
  Label("Left",w*.25,h-15);Label("Ahead",w*.5,h-15);Label("Right",w*.75,h-15);Label("High",w*.5,4);
  var relative=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-settings.SunAzimuth);var p=new Point((relative+180)/360*w,(90-settings.SunElevation)/100*h);p.X=Math.Clamp(p.X,10,w-10);p.Y=Math.Clamp(p.Y,10,h-10);
  dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(130,255,218,131)),1),new Point(w/2,horizon),p);var sun=new SolidColorBrush(Color.FromRgb(255,219,135));for(var i=0;i<8;i++){var a=i*Math.PI/4;dc.DrawLine(new Pen(sun,1.5),new Point(p.X+Math.Cos(a)*10,p.Y+Math.Sin(a)*10),new Point(p.X+Math.Cos(a)*14,p.Y+Math.Sin(a)*14));}dc.DrawEllipse(sun,new Pen(Brushes.White,1),p,6,6);
 }
}
