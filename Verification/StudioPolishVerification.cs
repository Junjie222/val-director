using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-studio-polish <new-dir>: the reworked studio off-screen with the real GPU: fixed Outliner/Properties layout, Space never
// swallowed by a focused button, work-area slide on the ruler, timeline fill, progressive Rendered shading, custom-sun relight
// (raster and traced), light shafts, dust and custom fog colour. Sandboxed project store and keybinds.
static class StudioPolishVerification
{
 static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{if(root is T t)yield return t;var n=VisualTreeHelper.GetChildrenCount(root);for(var i=0;i<n;i++)foreach(var c in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return c;}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Studio polish verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Polish check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var passed=false;string? failure=null;
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  void Press(Key key){var source=PresentationSource.FromVisual(w)!;w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);Require(w.Gpu.RenderCallbacks>=2,"Studio presents GPU frames off-screen");
   // ---- layout
   Require(w.Properties.Selected=="look"&&Math.Abs(Find<FrameworkElement>(w).Single(e=>e.Name=="TimelinePanel").ActualHeight-StudioLayout.Default.Timeline)<1.5,"A new installation opens on the Look page with the default timeline height");w.ShowPropertySection("camera");w.UpdateLayout();
   var named=Find<FrameworkElement>(w).ToArray();
   Require(named.Any(e=>e.Name=="Outliner")&&named.Any(e=>e.Name=="CampathList")&&named.Any(e=>e.Name=="PropertiesPanel")&&named.Any(e=>e.Name=="TimelinePanel"),"Outliner, Properties and Timeline are fixed panels");
   Require(!named.OfType<TabItem>().Any(t=>t.Name.StartsWith("DockTab",StringComparison.Ordinal))&&!named.OfType<TextBlock>().Any(t=>t.Text.Contains("RMB + WASD flies",StringComparison.Ordinal)),"No movable dock tabs and no camera-controls explanation panel");
   Require(w.Properties.Ids.SequenceEqual(new[]{"camera","look","scene","objects","skins","overlays","sound"}),"Properties pages are Camera, Look, World, Objects, Skins, Overlays and Sound");
   Require(named.OfType<Segmented>().Count(s=>s.Name=="ViewportDisplayMode")==1&&ViewportDisplayModes.Choices.All(c=>named.OfType<ToggleButton>().Any(b=>b.Name=="Shading"+c.Mode)),"Viewport shading shows every mode side by side, including Rendered");
   // ---- only what applies to the camera in use
   var outliner=named.Single(e=>e.Name=="Outliner");var sections=named.OfType<Expander>().Where(e=>e.Name.Length>0).GroupBy(e=>e.Name).ToDictionary(g=>g.Key,g=>g.First());bool Shown(string name)=>sections.TryGetValue(name,out var s)&&s.Visibility==Visibility.Visible;
   w.ShowPropertySection("camera");w.SelectTab(0);w.UpdateLayout();Require(outliner.IsVisible&&w.PlayerRows.IsVisible&&Shown("CameraNavigationSection")&&!Shown("SmoothViewSection")&&!Shown("PovMotionSection"),"The Free camera shows the shots panel and its own settings only");
   w.SelectTab(1);w.UpdateLayout();Require(outliner.IsVisible&&w.PlayerRows.IsVisible&&named.Single(e=>e.Name=="CampathList").IsVisible&&w.KeysPart.Body.IsVisible&&!Shown("CameraNavigationSection")&&Shown("SmoothViewSection")&&Shown("PovMotionSection"),"The Player view keeps the players, cameras and camera keys on the left and shows its own settings only");
   double Top(UIElement e)=>e.TranslatePoint(new Point(),outliner).Y;Require(Top(named.Single(e=>e.Name=="CampathList"))<Top(w.KeysPart.Header)&&Top(w.KeysPart.Header)<Top(w.PlayersPart.Header)&&w.KeysPart.Title=="Keys of "+w.Editor.Active.Name,"From the top the left panel lists the cameras, the keys of the active one and the players");
   w.PlayersPart.Folded=true;w.UpdateLayout();Require(!w.PlayerRows.IsVisible&&w.PlayersPart.Header.IsVisible&&w.PlayersPart.Readout.Length>0,"The players list folds to its header, which still names the selected player");w.PlayersPart.Folded=false;w.UpdateLayout();Require(w.PlayerRows.IsVisible&&w.PlayersPart.Readout.Length==0,"The players list opens again");
   var before=w.Gpu.ActualWidth*w.Gpu.ActualHeight;w.ToggleSettings();w.UpdateLayout();Require(!w.Properties.IsVisible&&w.Gpu.ActualWidth*w.Gpu.ActualHeight>=before,"Hiding the settings gives the viewer the room");
   w.Properties.Jump(w.Properties.SearchIndex().First(h=>h.Label=="Fly speed"));w.UpdateLayout();Require(w.Properties.IsVisible&&outliner.IsVisible&&Shown("CameraNavigationSection"),"A search result opens its page and the camera it belongs to");w.SelectTab(0);
   // ---- the cameras on the left are the switch: the player's own view first, then every camera
   void Click(UIElement row){row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonDownEvent});w.UpdateLayout();}bool CameraLit(int i)=>((DockPanel)w.CampathRowsForChecks.Children[i]).Background is SolidColorBrush{Color.A:255};
   var cameras=w.Editor.Shots.Count;Require(cameras>0&&!w.PlayerViewLit&&CameraLit(w.Editor.ActiveIndex)&&Top(w.PlayerViewRow)<Top(w.CampathRowsForChecks),"The Cameras list starts with Player view; in the Free camera the active camera is lit");
   Click(w.PlayerViewRow);Require(w.Tab==1&&w.PlayerViewLit&&w.PlayerViewLine.Length>0&&!Enumerable.Range(0,cameras).Any(CameraLit),"A click on Player view looks through the selected player, who is named there, and no camera is lit");
   Click(w.CampathRowsForChecks.Children[w.Editor.ActiveIndex]);Require(w.Tab==0&&!w.PlayerViewLit&&CameraLit(w.Editor.ActiveIndex),"A click on the camera that was already picked goes back to it");
   w.SelectTab(1);w.NewCamera();w.UpdateLayout();Require(w.Tab==0&&w.Editor.Shots.Count==cameras+1&&w.Editor.ActiveIndex==cameras&&CameraLit(cameras),"A new camera is added at the end of the list and is looked through at once");w.Editor.DeleteActive();w.UpdateLayout();
   var keysBefore=w.Editor.Active.Keys.Count;w.SelectTab(1);w.AddKey();Require(w.Tab==0&&w.Editor.Active.Keys.Count==keysBefore+1,"A key added in the Player view starts a camera from that view in the Free camera");w.Dispatch(KeyAction.DeleteKey);Require(w.Editor.Active.Keys.Count==keysBefore,"That key can be deleted again");
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-layout.png"));
   // ---- layouts: arrange, save by name, change everything, come back
   {
    w.Properties.FocusSearch();w.UpdateLayout();var picked=w.Properties.SearchBox;var frame=Find<Border>(picked).First();Require(frame.BorderThickness==new Thickness(0),"The settings search is one box: the text field inside draws no frame of its own");
    var first=w.CurrentLayout();var mine=first with{Left=290,Right=440,Timeline=300,Page="scene",Folded=["PlayersPart"],Moments=true,PlayerRows=true};
    w.ApplyLayout(mine);w.UpdateLayout();var panel=named.Single(e=>e.Name=="TimelinePanel");
    Require(w.CurrentLayout().LooksLike(mine)&&Math.Abs(outliner.ActualWidth-290)<1.5&&Math.Abs(panel.ActualHeight-300)<1.5&&w.Properties.Selected=="scene"&&w.PlayersPart.Folded&&w.Timeline.PlayersExpanded,"A layout sets the panel sizes, the open page, what is folded and the timeline rows");
    MenuItem Entry(string header){w.LayoutsMenuForChecks.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent,w.LayoutsMenuForChecks));return w.LayoutsMenuForChecks.Items.OfType<MenuItem>().Single(m=>(string)m.Header==header);}
    void Choose(MenuItem item)=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
    const string night="(Night) edit_2";var nightItem=night.Replace("_","__");string? asked=null;w.PromptForChecks=(title,label,value)=>{asked=value;return night;};Choose(Entry("Save layout as…"));w.PromptForChecks=null;
    Require(asked=="My layout"&&StudioLayouts.Find(night)!.LooksLike(mine)&&Entry(nightItem).IsChecked&&!Entry(StudioLayouts.DefaultName).IsChecked,"View > Layouts > Save layout as… keeps the arrangement under the typed name and ticks it");
    Choose(Entry(StudioLayouts.DefaultName));w.UpdateLayout();Require(w.CurrentLayout().LooksLike(StudioLayout.Default)&&Entry(StudioLayouts.DefaultName).IsChecked&&w.PlayerRows.IsVisible,"Default layout brings back the arrangement of a new installation");
    w.ToggleSettings();w.UpdateLayout();Choose(Entry(nightItem));w.UpdateLayout();Require(w.CurrentLayout().LooksLike(mine),"The saved layout comes back, also from hidden settings");
    w.FindCommand();var search=w.CommandSearchForChecks!;search.Type(night);var hits=search.Results.Where(r=>r.Label==night).ToArray();search.Type("Save layout");var saves=search.Results.Count(r=>r.Label=="Save layout as");search.Close();Require(hits.Length==2&&saves==1,"Find a command lists a layout by its own name, whatever characters it has, and the other layout commands beside it");
    w.ObjectPanel.ProjectChanged();Require(w.CurrentLayout().LooksLike(mine),"Another project in the same window leaves the open settings page as it is");
    StudioLayouts.Save("Wide",mine with{Left=1200,Right=1600});Choose(Entry("Wide"));w.UpdateLayout();Require(Entry("Wide").IsChecked&&!Entry(nightItem).IsChecked,"A layout from a larger window is ticked after it was chosen, although its panels are narrower here");StudioLayouts.Delete("Wide");
    w.ApplyLayout(mine with{Right=1400,RightShown=false});w.UpdateLayout();w.ToggleSettings();w.UpdateLayout();Require(w.Gpu.ActualWidth>=100,"Showing settings that were arranged in a larger window leaves the picture its room");
    w.ApplyLayout(mine with{Left=1200,Right=1600});w.UpdateLayout();Require(w.Gpu.ActualWidth>=100&&outliner.ActualWidth>=StudioLayout.MinLeft-1,"Side panels from a larger window leave the picture its room");
    w.ApplyLayout(mine);w.SelectTab(1);w.SelectTab(0);w.UpdateLayout();Require(w.CurrentLayout().LooksLike(mine),"Changing the camera leaves the arrangement as it is");w.KeepLayout();StudioLayouts.Load();Require(StudioLayouts.Last.LooksLike(mine),"The arrangement is written and read back as it is");
    Choose(Entry("Delete layout").Items.OfType<MenuItem>().Single(m=>(string)m.Header==nightItem));Require(StudioLayouts.Saved.Count==0,"A layout can be deleted from the menu");
    w.ApplyLayout(first);w.KeepLayout();w.UpdateLayout();Require(w.CurrentLayout().LooksLike(first),"The first arrangement is back");
   }
   // ---- timeline fill and work area slide
   w.UpdateLayout();var scroller=named.OfType<ScrollViewer>().Single(s=>s.Name=="TimelineScroller");Require(w.Timeline.ActualHeight>=scroller.ViewportHeight-1,"The timeline fills its panel down to the bottom edge");
   w.Timeline.Fit(440000,500000);w.Timeline.SetWorkArea(new ReplayWorkArea(450000,460000),true);w.SeekTo(480000);var dirtyBefore=w.Dirty;
   var x=w.Timeline.XForChecks(455000);w.Timeline.DragWorkAreaForChecks(x,x+w.Timeline.XForChecks(465000)-w.Timeline.XForChecks(455000));
   Require(w.Timeline.WorkArea==new ReplayWorkArea(460000,470000)&&w.Project.WorkArea==new ReplayWorkArea(460000,470000)&&w.Dirty,"Dragging the ruler's work-area bar slides both ends and updates the project");
   stats["WorkAreaSlide"]=new{From="450000-460000",To=w.Project.WorkArea,DirtyBefore=dirtyBefore};
   // ---- Space with a focused button: playback toggles, the button is not pressed
   w.SelectTab(1);w.SeekTo(462000);var fit=Find<Button>(w).First(b=>b.ToolTip as string=="Fit the timeline to this round (F)");fit.Focusable=true;fit.Focus();var view=(w.Timeline.ViewStart,w.Timeline.ViewEnd);
   Require(Keyboard.FocusedElement==fit||NativePlacement.Offscreen,"A toolbar button holds focus before Space");Press(System.Windows.Input.Key.Space);
   Require(w.IsPlaying&&(w.Timeline.ViewStart,w.Timeline.ViewEnd)==view,"Space plays the Player view even when a button has focus, and does not press that button");
   Press(System.Windows.Input.Key.Space);Require(!w.IsPlaying,"Space pauses again");fit.Focusable=false;
   w.SelectTab(0);w.SeekTo(462000);w.Refresh();await Settle();
   // ---- Rendered shading
   var lit=await w.Gpu.CaptureGpuPixelsAsync();StudioWindow.ViewportTraceSamples=48;w.SetViewportMode(ViewportDisplayMode.Rendered);w.RestartViewportTraceForChecks();
   Require(w.Gpu.ViewportTraceActive,"Rendered shading starts a progressive trace of the still frame");
   for(var i=0;i<600&&!w.Gpu.ViewportTraceDone;i++)await Task.Delay(50);await Settle();
   Require(w.Gpu.ViewportTraceDone&&w.Gpu.ViewportTraceShown>=2,"The viewport shows intermediate and final traced images");var rendered=await w.Gpu.CaptureGpuPixelsAsync();
   Require(Changed(lit.Pixels,rendered.Pixels)>1000,"The Rendered viewport differs from the Lit raster");Save(rendered.Pixels,rendered.Width,rendered.Height,Path.Combine(root,"viewport-rendered.png"));Save(lit.Pixels,lit.Width,lit.Height,Path.Combine(root,"viewport-lit.png"));
   w.TogglePlay();Require(!w.Gpu.ViewportTraceActive,"Playback stops the viewport trace and shows Lit");w.StopPlayback();for(var i=0;i<40&&!w.Gpu.ViewportTraceActive;i++)await Task.Delay(50);Require(w.Gpu.ViewportTraceActive,"Pausing restarts it");
   w.SetViewportMode(ViewportDisplayMode.Lit);Require(!w.Gpu.ViewportTraceActive,"Leaving Rendered shading stops tracing");stats["Rendered"]=new{Samples=StudioWindow.ViewportTraceSamples,Changed=Changed(lit.Pixels,rendered.Pixels)};
   // ---- relight: custom sun keeps the bake
   var custom=SceneEnvironmentEdits.PlaceSun(new CompositionSettings(),w.FreePose,40,35);
   Environment.SetEnvironmentVariable("MVM_RELIGHT_OFF","1");w.SetCompositionForChecks(custom);w.Refresh();await Settle();var oldRaster=await w.Gpu.CaptureGpuPixelsAsync();var oldTrace=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,24,composition:custom);
   Environment.SetEnvironmentVariable("MVM_RELIGHT_OFF",null);w.Refresh();await Settle();var relitRaster=await w.Gpu.CaptureGpuPixelsAsync();var relitTrace=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,24,composition:custom);
   Require(Changed(oldRaster.Pixels,relitRaster.Pixels)>2000&&Changed(oldTrace,relitTrace)>2000,"A custom sun now keeps the map's baked light in both renderers");
   Save(oldRaster.Pixels,oldRaster.Width,oldRaster.Height,Path.Combine(root,"relight-off-raster.png"));Save(relitRaster.Pixels,relitRaster.Width,relitRaster.Height,Path.Combine(root,"relight-on-raster.png"));Save(oldTrace,480,270,Path.Combine(root,"relight-off-traced.png"));Save(relitTrace,480,270,Path.Combine(root,"relight-on-traced.png"));
   var dim=custom with{BakedBounce=0};w.SetCompositionForChecks(dim);w.Refresh();await Settle();var noBounce=await w.Gpu.CaptureGpuPixelsAsync();Require(Changed(relitRaster.Pixels,noBounce.Pixels)>2000,"Map bounce scales the kept baked light");
   stats["Relight"]=new{RasterChanged=Changed(oldRaster.Pixels,relitRaster.Pixels),TracedChanged=Changed(oldTrace,relitTrace),BounceChanged=Changed(relitRaster.Pixels,noBounce.Pixels)};
   // ---- shafts and dust (path traced), against the sun
   var beams=SceneEnvironmentEdits.PlaceSun(custom,w.FreePose,10,18);var clear=beams with{ShaftAmount=0,DustAmount=0};
   var a=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,24,composition:clear);var b=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,24,composition:beams with{ShaftAmount=4,DustAmount=0});var c=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,24,composition:beams with{ShaftAmount=0,DustAmount=4,DustBrightness=20});
   Require(Changed(a,b)>2000,"Light shafts add visible scattering");Require(Changed(a,c)>20,"Dust adds sunlit specks");Save(a,480,270,Path.Combine(root,"air-clear.png"));Save(b,480,270,Path.Combine(root,"air-shafts.png"));Save(c,480,270,Path.Combine(root,"air-dust.png"));
   stats["Air"]=new{Shafts=Changed(a,b),Dust=Changed(a,c)};
   // ---- custom fog colour reaches the live viewport
   var fogA=new CompositionSettings{CustomFog=true,FogEnabled=true,FogDensity=3,FogRed=.9,FogGreen=.4,FogBlue=.2};var fogB=fogA with{FogRed=.2,FogGreen=.5,FogBlue=.95};
   w.SetCompositionForChecks(fogA);w.Refresh();await Settle();var fa=await w.Gpu.CaptureGpuPixelsAsync();w.SetCompositionForChecks(fogB);w.Refresh();await Settle();var fb=await w.Gpu.CaptureGpuPixelsAsync();
   Require(Changed(fa.Pixels,fb.Pixels)>1000,"A custom fog colour changes the live viewport");stats["FogColour"]=Changed(fa.Pixels,fb.Pixels);
   w.SetCompositionForChecks(new CompositionSettings());passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_RELIGHT_OFF",null);
   File.WriteAllText(Path.Combine(root,"studio-polish-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(StudioPolishVerification).Assembly.Location),Checks=checks,Stats=stats,Scope="Off-screen native studio with the real GPU renderer and routed key events; physical mouse/keyboard on the user's monitor is not exercised."},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
