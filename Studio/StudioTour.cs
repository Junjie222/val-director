using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --capture-studio <new-dir> <ms> tour[=lights|knives|agents|camera]: numbered pictures of the editor while it is used (lights added and coloured,
// knives and agents changed, a campath played), for trailers and the README. The project is a sandbox and nothing of the user's is touched.
static partial class StudioTour
{
 static int Width=1920;
 static IEnumerable<T> Find<T>(DependencyObject d) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(d);i++){var c=VisualTreeHelper.GetChild(d,i);if(c is T t)yield return t;foreach(var x in Find<T>(c))yield return x;}}
 // The whole window, with the interface drawn at the output size instead of being enlarged.
 static async Task SaveAsync(StudioWindow w,string path)
 {
  var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<60&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(10);
  var (px,pw,ph)=await w.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(15));var picture=BitmapSource.Create(pw,ph,96,96,PixelFormats.Bgra32,null,px,pw*4);picture.Freeze();
  static UIElement? Surface(Panel p){foreach(UIElement c in p.Children){if(c.GetType().Name=="GLWpfControl")return c;if(c is Panel inner&&Surface(inner) is { } f)return f;}return null;}
  var surface=Surface(w.Gpu)??throw new InvalidOperationException("GL surface not found.");var host=(Panel)VisualTreeHelper.GetParent(surface);var image=new Image{Source=picture,Stretch=Stretch.Fill,IsHitTestVisible=false};RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
  Grid.SetRow(image,Grid.GetRow(surface));Grid.SetColumn(image,Grid.GetColumn(surface));Grid.SetRowSpan(image,Grid.GetRowSpan(surface));Grid.SetColumnSpan(image,Grid.GetColumnSpan(surface));host.Children.Insert(host.Children.IndexOf(surface)+1,image);
  try
  {
   var root=(FrameworkElement)w.Content;root.UpdateLayout();var scale=Width/root.ActualWidth;var bitmap=new RenderTargetBitmap(Width,(int)Math.Round(root.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);var visual=new DrawingVisual();
   using(var drawing=visual.RenderOpen()){var all=new Rect(0,0,root.ActualWidth,root.ActualHeight);drawing.DrawRectangle(w.Background,null,all);drawing.DrawRectangle(new VisualBrush(root),null,all);}
   bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=new FileStream(path,FileMode.CreateNew);encoder.Save(file);
  }
  finally{host.Children.Remove(image);}
 }
 static CameraPose Aim(Point3D eye,Point3D target,double fov){var line=target-eye;line.Normalize();return new(eye.X,eye.Y,eye.Z,Math.Atan2(line.X,line.Y)*180/Math.PI,Math.Asin(line.Z)*180/Math.PI,0,fov);}
 internal static async Task RunAsync(StudioWindow w,string root,long at,string? only,List<object> report)
 {
  w.Width=1616;w.Height=930;w.UpdateLayout();await Task.Delay(400);RenderSettings.Quality=0;w.HideTourTags();var count=0;var folder="";
  void Scene(string name){folder=Path.Combine(root,name);Directory.CreateDirectory(folder);count=0;}
  async Task Frame()=>await SaveAsync(w,Path.Combine(folder,$"{count++:0000}.png"));
  void Show(string name){w.UpdateLayout();if(Find<FrameworkElement>(w).FirstOrDefault(e=>e.Name==name) is not { } part)return;foreach(var e in Find<Expander>(part))if(e.Name is "CinematicSkinsSection" or "SceneObjectsSection")e.IsExpanded=true;w.UpdateLayout();part.BringIntoView();w.UpdateLayout();}
  bool Wants(string name)=>only is null||only.Split('+').Contains(name);
  var plain=RenderSettings.Composition;
  // One actor in front of the camera, seen from a little to the side.
  (SceneObject Actor,Point3D Feet,Vector3D Toward,Vector3D Side) Stage(string? agent)
  {
   w.SelectTab(0);w.SeekTo(at);var actor=w.ObjectPanel.AddActor(agent)??throw new InvalidDataException("No actor could be added.");var feet=new Point3D(actor.X,actor.Y,actor.Z);
   foreach(var p in w.MatchForChecks.Players)if(w.MatchForChecks.Sample(p.Index,at) is { } near&&(near.NativeRootCm-feet).Length<900)w.SetPlayerVisibility(p.Index,PlayerVisibility.Command.Hide);
   var c=w.FreePose;var toward=new Vector3D(c.X-feet.X,c.Y-feet.Y,0);toward.Normalize();return(actor,feet,toward,new Vector3D(-toward.Y,toward.X,0));
  }
  if(only is "find" or "take"){await FirstPersonAsync(w,root,only,Show,report);return;}
  if(Wants("lights"))
  {
   Scene("lights");var (_,feet,toward,side)=Stage(null);w.SetFreePoseForChecks(Aim(feet+toward*340+side*95+new Vector3D(0,0,122),feet+new Vector3D(0,0,103),62));w.ShowPropertySection("objects");
   w.SetCompositionForChecks(RenderSettings.Composition with{CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.55,BakedBounce=.2,ExposureEv=.35,CustomFog=true,FogEnabled=false});w.ObjectPanel.ProjectChanged();for(var i=0;i<10;i++)await Frame();
   foreach(var (name,place,red,green,blue) in new[]{("Red key",side*125+toward*75+new Vector3D(0,0,165),1d,.16,.22),("Blue rim",side*-125-toward*60+new Vector3D(0,0,170),.1,.45,1d),("Warm fill",toward*120-side*70+new Vector3D(0,0,60),1d,.62,.25)})
   {
    w.ObjectPanel.Add("point");var target=feet+place;w.ObjectPanel.Edit(o=>o with{Name=name,X=target.X-side.X*60,Y=target.Y-side.Y*60,Z=target.Z,Intensity=0,RangeCm=900,Red=red,Green=green,Blue=blue});Show("SceneObjectsPanel");
    var gesture=new object();for(var i=1;i<=26;i++){var k=1-Math.Pow(1-i/26d,3);w.ObjectPanel.Edit(o=>o with{X=target.X-side.X*60*(1-k),Y=target.Y-side.Y*60*(1-k),Intensity=Math.Round((name=="Warm fill"?12:42)*k,1)},gesture);w.Refresh();await Frame();}
   }
   for(var i=1;i<=40;i++){var a=i/40d*50*Math.PI/180;var eye=feet+(toward*Math.Cos(a)-side*Math.Sin(a))*340+side*95*(1-i/40d)+new Vector3D(0,0,122);w.SetFreePoseForChecks(Aim(eye,feet+new Vector3D(0,0,103),62));await Frame();}
   report.Add(new{Kind="tour_lights",Frames=count,Objects=RenderSettings.Composition.Objects?.Count});w.SetCompositionForChecks(plain);w.ObjectPanel.ProjectChanged();
  }
  if(Wants("agents"))
  {
   Scene("agents");var bodies=RecordedPlayers.LoadBundled();var (actor,feet,toward,side)=Stage(null);w.SetFreePoseForChecks(Aim(feet+toward*340+side*80+new Vector3D(0,0,122),feet+new Vector3D(0,0,103),62));w.ShowPropertySection("objects");Show("SceneObjectsPanel");
   var agents=bodies.ActorAgents.Take(12).ToArray();var guns=bodies.ActorWeapons.Where(g=>g!="Melee").ToArray();var n=0;
   foreach(var agent in agents)
   {
    var gun=guns[n++*3%guns.Length];w.ObjectPanel.Edit(o=>o with{Name=AgentDisplayNames.Name(agent)+" actor",Actor=o.Actor! with{Agent=agent,Weapon=gun}});w.Refresh();
    for(var i=0;i<10;i++){w.SetFreePoseForChecks(Aim(feet+toward*340+side*(80-(n*10+i)*.35)+new Vector3D(0,0,122),feet+new Vector3D(0,0,103),62));w.SeekTo(at+(n*10+i)*9);await Frame();}
   }
   report.Add(new{Kind="tour_agents",Frames=count,Agents=agents,Guns=guns});w.SetCompositionForChecks(plain);w.ObjectPanel.ProjectChanged();
  }
  if(Wants("knives"))
  {
   Scene("knives");w.SelectTab(1);long? found=null;
   foreach(var p in w.MatchForChecks.Players.Select(p=>p.Index))
   {
    w.SelectPlayer(p);for(var t=Math.Max(0,at-120000);t<at+240000&&found is null;t+=500){w.SeekTo(t);if(!Knife())continue;var whole=true;for(var x=t;x<t+4600&&whole;x+=400){w.SeekTo(x);whole=Knife();}if(whole)found=t;}
    if(found is not null)break;
   }
   bool Knife()=>w.Current is {FirstPersonWeapon:true} f&&GeneralPovWeapon.EquipmentCode(f.Equipment)=="Melee";
   if(found is not { } start)throw new InvalidDataException("No long enough knife moment was found.");
   w.SeekTo(start);w.ShowPropertySection("skins");Show("CinematicSkinPanel");if(Find<Button>(w).FirstOrDefault(b=>b.Name=="CinematicSkinKnives") is { } knives)knives.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));Show("CinematicSkinPanel");
   var all=CinematicSkinCatalog.All.Where(s=>s.Weapon=="Melee").DistinctBy(s=>s.Name).ToArray();var pick=Enumerable.Range(0,Math.Min(9,all.Length)).Select(i=>all[i*all.Length/Math.Min(9,all.Length)]).ToArray();var clock=0;for(;clock<8;clock++){w.SeekTo(start+clock*33);await Frame();}
   foreach(var skin in pick)
   {
    w.ChooseSkin("Melee",skin.Key);w.UpdateLayout();if(Find<System.Windows.Controls.Primitives.ToggleButton>(w).FirstOrDefault(b=>b.IsChecked==true&&Find<TextBlock>(b).Any(t=>t.Text==skin.Name)) is { } row)row.BringIntoView();
    for(var i=0;i<14;i++,clock++){w.SeekTo(start+clock*33);await Frame();}
   }
   report.Add(new{Kind="tour_knives",Frames=count,Start=start,Knives=pick.Select(s=>s.Name),All=all.Length});w.ResetTourSkins();
  }
  if(Wants("camera"))
  {
   Scene("camera");var match=w.MatchForChecks;var kill=w.ClipSource().Kills.OrderBy(k=>Math.Abs(k.StartMs-at)).First();var place=match.Sample(kill.Player,kill.StartMs)!.Value.NativeRootCm;w.SelectTab(0);w.ShowPropertySection("camera");
   foreach(var (ms,x,y,z) in new[]{(-1500L,-330d,180d,60d),(-300L,-150d,260d,20d),(900L,210d,220d,70d)}){w.SeekTo(kill.StartMs+ms);w.SetFreePoseForChecks(Aim(place+new Vector3D(x,y,z),place+new Vector3D(0,0,30),65));w.AddKey();await Frame();await Frame();}
   w.SetLookAt(new(){Target=FocusTracking.PlayerTarget(kill.Player)});w.Timeline.Fit(kill.StartMs-2500,kill.StartMs+1900);for(var i=0;i<=72;i++){w.SeekTo(kill.StartMs-1500+i*33);await Frame();}
   report.Add(new{Kind="tour_camera",Frames=count,kill.Player,kill.StartMs});
  }
 }
}
