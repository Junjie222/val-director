using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
public sealed partial class NativeStage : Grid
{
 CameraShot shot;
 readonly Viewport3D viewport;
 readonly Grid renderSurface;
 readonly Border viewportHost;
 readonly string sceneLabel;
 readonly DirectionalLight? importedHeadlight;
 readonly PerspectiveCamera camera=new(){NearPlaneDistance=1,FarPlaneDistance=12000};
 readonly PerspectiveCamera? viewmodelCamera;
 readonly ModelVisual3D? viewmodelVisual;readonly ViewmodelAnimation? replayAnimation;readonly ViewmodelAdditive? replayAdditive;readonly ReconstructionAnimation? reconstructionAnimation;readonly BasePistolViewmodel? basePistol;readonly AkViewmodel? ak;
 public int? ViewmodelAssetFrame {get;private set;}
 public bool ViewmodelFireActive {get;private set;}
 public string? ViewmodelAssetSequence {get;private set;}
 readonly ModelVisual3D? replayBoltVisual;readonly Model3DGroup? replayBoltModel;
 readonly Model3DGroup? visibleWorld;readonly GeometryModel3D[]? worldCandidates;Rect3D[]? worldCandidateBounds;readonly int totalWorldModels;
 internal GltfScene? ImportedScene {get;}
 public int VisibleWorldModels{get{FlushCull();return visibleWorld?.Children.Count??totalWorldModels;}}
 public bool ReplayCullingEnabled=>visibleWorld is not null;
 public bool ReplayBoltVisible {get;private set;}=true;
 public bool HasViewmodel=>viewmodelCamera is not null;
 internal double? ViewmodelFov=>viewmodelCamera?.FieldOfView;
 internal Model3D? ViewmodelContent=>viewmodelVisual?.Content;
 readonly TextBlock readout=new(){FontFamily=new("Consolas"),FontSize=11,Foreground=Brushes.White,Margin=new(12,6,12,6)};
 // Minimal cinematic chrome: the host window shows heading/readout in its own overlay instead of these bars.
 internal void UseMinimalChrome(){RowDefinitions[0].Height=new GridLength(0);RowDefinitions[2].Height=new GridLength(0);foreach(UIElement child in Children)if(child is Border b&&GetRow(b) is 0 or 2)b.Visibility=Visibility.Collapsed;}
 internal string HeadingText=>string.Join("\n",Children.OfType<Border>().Where(b=>GetRow(b)==0).SelectMany(b=>Texts(b.Child)));
 internal string ReadoutText=>readout.Text;
 static IEnumerable<string> Texts(object? node)=>node switch{TextBlock t=>[t.Text],Panel p=>p.Children.Cast<object>().SelectMany(Texts),Border b=>Texts(b.Child),_=>[]};

 public long TimeMs {get;private set;}
 public CameraPose CurrentPose {get;private set;}=new(0,0,0,0,0,0,90);
 // A collapsed stage (GPU viewport active) never draws, but rebuilding its 9,271-leaf visible-world group on
 // every pose marshals the scene to WPF's render thread and blocked playback for seconds. Defer the rebuild
 // until the stage is shown or explicitly rendered; MVM_STAGE_EAGER_CULL=1 restores the old behaviour.
 bool cullPending;readonly bool eagerCull=Environment.GetEnvironmentVariable("MVM_STAGE_EAGER_CULL")=="1";
 public int DeferredCullUpdates {get;private set;}
 void FlushCull(){if(!cullPending)return;cullPending=false;var basis=CameraBasis(CurrentPose);UpdateVisibleWorld(basis.Forward,basis.Up);}
 public Rect3D SceneBounds {get;}
 public FrameworkElement NavigationSurface=>viewportHost;
 public NativeStage(CameraShot source,GltfScene? imported=null,bool replayMode=false,bool disableReplayCulling=false,bool authoredCamera=false)
 {
  IsVisibleChanged+=(s,e)=>{if(IsVisible)FlushCull();};
  ImportedScene=imported;totalWorldModels=imported?.Model.Children.Count??0;
  shot=CameraMath.CopyShot(source);
  SceneBounds=imported?.Bounds??new Rect3D(-950,-700,-40,2300,3100,600);
  sceneLabel=authoredCamera?"Authored replay camera":replayMode?"Recorded replay POV":imported is null?"Original stage":"Imported static scene";
  Background=new SolidColorBrush(Color.FromRgb(0xbf,0xcb,0xd0));
  RowDefinitions.Add(new(){Height=new GridLength(string.IsNullOrEmpty(imported?.ScopeNote)?32:72)});RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});RowDefinitions.Add(new(){Height=new GridLength(32)});
  var heading=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Child=new TextBlock{Text=replayMode?(imported?.ReplayReconstruction is not null?"RECONSTRUCTED ANIMATION PREVIEW - APPROXIMATE POSES / 46.927-80.987":"REPLAY POV - OWNED REPLAY / SOURCE-GATED COMPACT + BASEPISTOL + AK WINDOWS"):imported is null?"ORIGINAL COURTYARD STUDY · NOT VALORANT RECONSTRUCTION":"IMPORTED STATIC SCENE · "+imported.Name+" · MANUAL CAMERA PATH / NO GAME CONNECTION",Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=12,Margin=new(12,8,12,0),TextTrimming=TextTrimming.CharacterEllipsis}};if(!string.IsNullOrEmpty(imported?.ScopeNote))
  {var title=heading.Child;heading.Child=null;var lines=new StackPanel();lines.Children.Add(title);lines.Children.Add(new TextBlock{Name="SceneScopeNote",Text=imported.ScopeNote,Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(12,3,12,3),ToolTip=imported.ScopeNote});heading.Child=lines;}Children.Add(heading);
  viewport=new Viewport3D{Camera=camera};renderSurface=new Grid{Width=1280,Height=720,Background=Background};renderSurface.Children.Add(viewport);viewportHost=new Border{Background=Brushes.Black,Child=new Viewbox{Stretch=Stretch.Uniform,Child=renderSurface}};SetRow(viewportHost,1);Children.Add(viewportHost);
  var world=new Model3DGroup();world.Children.Add(new AmbientLight(Color.FromRgb(90,90,90)));if(imported is null)world.Children.Add(new DirectionalLight(Color.FromRgb(255,243,220),new(-.4,-.7,-1)));else{importedHeadlight=new DirectionalLight(Color.FromRgb(190,190,190),new(0,1,0));world.Children.Add(importedHeadlight);}
  void Box(double x,double y,double z,double sx,double sy,double sz,byte r,byte g,byte b)=>world.Children.Add(BoxModel(new(x,y,z),new(sx,sy,sz),Color.FromRgb(r,g,b)));
  if(imported is null)
  {
  Box(200,850,-20,2300,3100,40,186,170,140);
  for(var x=-600;x<1100;x+=200)for(var y=-300;y<2100;y+=200)Box(x,y,1,194,194,2,(byte)(190+(x/200%2==0?4:0)),180,155);
  Box(-680,900,220,70,2200,440,221,210,185);Box(1100,900,220,70,2200,440,216,206,180);
  Box(-420,1850,260,450,80,520,215,203,176);Box(820,1850,260,550,80,520,215,203,176);Box(200,1850,440,1600,80,160,215,203,176);
  Box(-350,980,160,70,70,320,202,190,160);Box(750,980,160,70,70,320,202,190,160);Box(200,980,320,1200,90,60,187,173,138);
  Box(-470,1350,85,260,210,170,73,105,105);Box(-465,1350,181,270,220,22,98,132,130);
  Box(660,1450,65,210,170,130,151,116,78);Box(660,1450,136,215,175,12,179,138,86);
  Box(-690,800,470,160,2200,30,196,155,108);Box(1110,800,470,160,2200,30,196,155,108);
  Box(-645,500,220,15,180,180,74,103,111);Box(1064,1200,220,15,180,180,74,103,111);
  }
  else{if(replayMode&&!disableReplayCulling&&imported.Model.Children.Count>=500){worldCandidates=imported.Model.Children.OfType<GeometryModel3D>().ToArray();if(worldCandidates.Length!=imported.Model.Children.Count)throw new InvalidDataException("Culled replay world must contain geometry leaves only.");if(GltfScene.StartupLegacy)worldCandidateBounds=worldCandidates.Select(model=>model.Bounds).ToArray();visibleWorld=new Model3DGroup();world.Children.Add(visibleWorld);}else world.Children.Add(imported.Model);camera.FarPlaneDistance=Math.Max(12000,Math.Sqrt(imported.Bounds.SizeX*imported.Bounds.SizeX+imported.Bounds.SizeY*imported.Bounds.SizeY+imported.Bounds.SizeZ*imported.Bounds.SizeZ)*6);}
  var visual=new ModelVisual3D{Content=world};viewport.Children.Add(visual);
  if(imported?.ReplayBoltModel.Children.Count>0){replayBoltModel=imported.ReplayBoltModel;replayBoltVisual=new ModelVisual3D{Content=replayBoltModel};viewport.Children.Add(replayBoltVisual);}
  if(imported?.CameraRelativeModel.Children.Count>0&&!authoredCamera)
  {
   // Recovered camera-local glTF uses +X forward, +Y up, +Z right.
   // Import maps this to native +X forward, +Z up, -Y right.
   viewmodelCamera=new PerspectiveCamera{Position=new(0,0,0),LookDirection=new(1,0,0),UpDirection=new(0,0,1),NearPlaneDistance=.05,FarPlaneDistance=1000};
   var layer=new Viewport3D{Camera=viewmodelCamera,IsHitTestVisible=false};var model=new Model3DGroup();model.Children.Add(new AmbientLight(Color.FromRgb(90,90,90)));model.Children.Add(new DirectionalLight(Color.FromRgb(190,190,190),new(1,0,0)));layer.Children.Add(new ModelVisual3D{Content=model});viewmodelVisual=new ModelVisual3D{Content=imported.CameraRelativeModel};layer.Children.Add(viewmodelVisual);renderSurface.Children.Add(layer);replayAnimation=replayMode?imported.ReplayAnimation:null;replayAdditive=replayMode?imported.ReplayAdditive:null;reconstructionAnimation=replayMode?imported.ReplayReconstruction:null;basePistol=replayMode?imported.ReplayBasePistol:null;ak=replayMode?imported.ReplayAk:null;
  }
  var footer=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Child=readout};SetRow(footer,2);Children.Add(footer);SetTime(shot.Keys[0].TimeMs);
 }
 static GeometryModel3D BoxModel(Point3D center,Vector3D size,Color color)
 {
  var mesh=new MeshGeometry3D();var x=size.X/2;var y=size.Y/2;var z=size.Z/2;
  Point3D P(double a,double b,double c)=>center+new Vector3D(a,b,c);
  void Quad(Point3D a,Point3D b,Point3D c,Point3D d,Vector3D normal){var start=mesh.Positions.Count;foreach(var point in new[]{a,b,c,d}){mesh.Positions.Add(point);mesh.Normals.Add(normal);}foreach(var index in new[]{0,1,2,2,3,0})mesh.TriangleIndices.Add(start+index);}
  Quad(P(-x,-y,z),P(x,-y,z),P(x,y,z),P(-x,y,z),new(0,0,1));Quad(P(-x,y,-z),P(x,y,-z),P(x,-y,-z),P(-x,-y,-z),new(0,0,-1));
  Quad(P(x,-y,-z),P(x,y,-z),P(x,y,z),P(x,-y,z),new(1,0,0));Quad(P(-x,y,-z),P(-x,-y,-z),P(-x,-y,z),P(-x,y,z),new(-1,0,0));
  Quad(P(x,y,-z),P(-x,y,-z),P(-x,y,z),P(x,y,z),new(0,1,0));Quad(P(-x,-y,-z),P(x,-y,-z),P(x,-y,z),P(-x,-y,z),new(0,-1,0));
  mesh.Freeze();var material=new DiffuseMaterial(new SolidColorBrush(color));material.Freeze();var model=new GeometryModel3D(mesh,material){BackMaterial=material};model.Freeze();return model;
 }
 public static (Vector3D Forward,Vector3D Up) CameraBasis(CameraPose pose)
 {
  var yaw=pose.Yaw*Math.PI/180;var pitch=pose.Pitch*Math.PI/180;
  var forward=new Vector3D(Math.Sin(yaw)*Math.Cos(pitch),Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(pitch));
  var up=new Vector3D(-Math.Sin(yaw)*Math.Sin(pitch),-Math.Cos(yaw)*Math.Sin(pitch),Math.Cos(pitch));
  var roll=new RotateTransform3D(new QuaternionRotation3D(new Quaternion(forward,pose.Roll)));up=roll.Transform(up);return(forward,up);
 }
 public void SetTime(long time)
 {
  SetPose(CameraMath.Sample(shot,time),time);
 }
 public void ReplaceShot(CameraShot source)=>shot=CameraMath.CopyShot(source);
 public void SetReplayFrame(ReplayFrame frame)
 {
  SetPose(frame.Camera,frame.TimeMs);ReplayBoltVisible=frame.BoltPresent;if(replayBoltVisual is not null)replayBoltVisual.Content=frame.BoltPresent?replayBoltModel:null;
  // The inferred Oni2 equip pose sits at the edge of the recovered viewmodel lens.
  // Widen only its presentation framing; world camera and source vertices stay fixed.
  if(viewmodelCamera is not null&&frame.Reconstructed&&frame.Equipment=="MeleeOni2V3")
   viewmodelCamera.FieldOfView=Math.Min(130,frame.Camera.Fov+12);
  // POV/world frames (SeekPov/SeekWorld) carry no first-person weapon: no viewmodel sampling (the samplers refuse times outside the 16 windows).
  if(!frame.FirstPersonWeapon){if(viewmodelVisual is not null)viewmodelVisual.Content=null;ViewmodelAssetSequence=null;ViewmodelAssetFrame=null;ViewmodelFireActive=false;}
  else if(frame.AnimationRule==GeneralPovWeapon.Rule&&viewmodelVisual is not null)
  {viewmodelVisual.Content=GeneralPovWeapon.Sample(frame,ImportedScene);ViewmodelAssetSequence=GeneralPovWeapon.SequenceName(frame);ViewmodelAssetFrame=0;ViewmodelFireActive=false;}
  else if(replayAnimation is not null&&viewmodelVisual is not null)
  {
   ViewmodelFireActive=frame.Equipment.StartsWith("AK",StringComparison.Ordinal)&&ak is not null?ak.IsFiring(frame.TimeMs):replayAnimation.IsFiring(frame.TimeMs);
   if(!frame.Reconstructed&&frame.Equipment.StartsWith("AK",StringComparison.Ordinal)&&ak is not null)
   {ViewmodelAssetFrame=ak.FrameIndex(frame.TimeMs);ViewmodelAssetSequence=ak.SequenceName(frame.TimeMs);viewmodelVisual.Content=ak.Sample(frame.TimeMs);}
   else if(!frame.Reconstructed&&frame.Equipment.StartsWith("BasePistol",StringComparison.Ordinal)&&basePistol is not null)
   {ViewmodelAssetFrame=basePistol.FrameIndex(frame.TimeMs);ViewmodelAssetSequence=basePistol.SequenceName(frame.TimeMs);viewmodelVisual.Content=basePistol.Sample(frame.TimeMs);}
   else if(frame.Reconstructed&&reconstructionAnimation is not null&&replayAdditive is not null)
   {ViewmodelAssetFrame=reconstructionAnimation.FrameIndex(frame);ViewmodelAssetSequence=reconstructionAnimation.SequenceName(frame);viewmodelVisual.Content=reconstructionAnimation.Sample(frame,replayAnimation,replayAdditive);}
   else if(!ViewmodelFireActive&&replayAdditive is not null)
   {ViewmodelAssetFrame=replayAdditive.FrameIndex(frame.TimeMs);ViewmodelAssetSequence=replayAdditive.SequenceName(frame.TimeMs);viewmodelVisual.Content=replayAdditive.Sample(frame.TimeMs);}
   else{ViewmodelAssetFrame=replayAnimation.FrameIndex(frame.TimeMs);ViewmodelAssetSequence=replayAnimation.SequenceName(frame.TimeMs);viewmodelVisual.Content=replayAnimation.Sample(frame.TimeMs);}
  }
  readout.Text=frame.Reconstructed?FormattableString.Invariant($"RECONSTRUCTED {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | {frame.AnimationRule} ({frame.AnimationConfidence}) | pose phase inferred"):
   FormattableString.Invariant($"Replay {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | Bolt {(frame.BoltPresent?"present":"absent")} | {frame.MotionEvidence} | pose phase inferred");
 }
 public void SetPose(CameraPose pose,long time)
 {
  CameraMath.ValidatePose(pose);if(time<0||time>86_400_000)throw new InvalidDataException("Preview time must be within 24 hours.");
  var basis=CameraBasis(pose);TimeMs=time;CurrentPose=pose;camera.Position=new(pose.X,pose.Y,pose.Z);camera.LookDirection=basis.Forward;camera.UpDirection=basis.Up;camera.FieldOfView=pose.Fov;
  if(viewmodelCamera is not null)viewmodelCamera.FieldOfView=pose.Fov;
  var center=new Point3D(SceneBounds.X+SceneBounds.SizeX/2,SceneBounds.Y+SceneBounds.SizeY/2,SceneBounds.Z+SceneBounds.SizeZ/2);var radius=Math.Sqrt(SceneBounds.SizeX*SceneBounds.SizeX+SceneBounds.SizeY*SceneBounds.SizeY+SceneBounds.SizeZ*SceneBounds.SizeZ)/2;camera.FarPlaneDistance=Math.Max(12000,(camera.Position-center).Length+radius*2);
  if(importedHeadlight is not null)importedHeadlight.Direction=basis.Forward;
  if(visibleWorld is not null){if(eagerCull||IsVisible){cullPending=false;UpdateVisibleWorld(basis.Forward,basis.Up);}else{cullPending=true;DeferredCullUpdates++;}}
  readout.Text=FormattableString.Invariant($"{sceneLabel} | t={time} ms | XYZ {pose.X:0.##}, {pose.Y:0.##}, {pose.Z:0.##} | FOV {pose.Fov:0.##} horizontal degrees | no game connection");
 }
 void UpdateVisibleWorld(Vector3D forward,Vector3D up)
 {
  if(visibleWorld is null||worldCandidates is null)return;
  // The 9,271 leaf bounds (~0.2 s uncached) are computed on the first cull, not in the constructor: in GPU mode the stage
  // is collapsed and may never cull (MVM_STARTUP_LEGACY=1 computes them up front as before).
  worldCandidateBounds??=worldCandidates.Select(model=>model.Bounds).ToArray();
  var chosen=new List<GeometryModel3D>();var origin=camera.Position;
  for(var i=0;i<worldCandidates.Length;i++)
  {
   var box=worldCandidateBounds[i];if(box.IsEmpty)continue;
   var center=new Point3D(box.X+box.SizeX/2,box.Y+box.SizeY/2,box.Z+box.SizeZ/2);var radius=Math.Sqrt(box.SizeX*box.SizeX+box.SizeY*box.SizeY+box.SizeZ*box.SizeZ)/2;
   var delta=center-origin;var depth=Vector3D.DotProduct(delta,forward);if(depth+radius<camera.NearPlaneDistance||depth-radius>camera.FarPlaneDistance)continue;
   // Only remove geometry whose bounding sphere is wholly behind the near plane.
   // The previous side-plane approximation changed pixels in this imported scene.
   chosen.Add(worldCandidates[i]);
  }
  if(chosen.Count==visibleWorld.Children.Count&&chosen.SequenceEqual(visibleWorld.Children.Cast<GeometryModel3D>()))return;
  visibleWorld.Children.Clear();foreach(var model in chosen)visibleWorld.Children.Add(model);
 }
 public RenderTargetBitmap RenderFrame(int width,int height)
 {
  if(width<320||width>4096||height<240||height>2160)throw new InvalidDataException("Frame dimensions outside the proof renderer's bounds.");
  FlushCull();Measure(new Size(width,height));Arrange(new Rect(0,0,width,height));UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(this);return bitmap;
 }
 public RenderTargetBitmap RenderCleanFrame(int width,int height)
 {
  if(width<320||width>4096||height<240||height>2160)throw new InvalidDataException("Frame dimensions outside supported bounds.");
  var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);RenderCleanFrame(bitmap);return bitmap;
 }
 internal void RenderCleanFrame(RenderTargetBitmap bitmap)
 =>RenderCleanFrame(bitmap,null);
 internal void RenderCleanFrame(RenderTargetBitmap bitmap,Action<string,double>? measured)
 {
  var width=bitmap.PixelWidth;var height=bitmap.PixelHeight;if(bitmap.IsFrozen||width<320||width>4096||height<240||height>2160)throw new InvalidDataException("Reusable frame buffer must be mutable and within supported bounds.");
  FlushCull();var clock=measured is null?null:System.Diagnostics.Stopwatch.StartNew();
  renderSurface.Width=width;renderSurface.Height=height;renderSurface.Measure(new Size(width,height));renderSurface.Arrange(new Rect(0,0,width,height));renderSurface.UpdateLayout();
  measured?.Invoke("Layout",clock!.Elapsed.TotalMilliseconds);clock?.Restart();bitmap.Clear();
  measured?.Invoke("Clear",clock!.Elapsed.TotalMilliseconds);clock?.Restart();bitmap.Render(renderSurface);
  measured?.Invoke("Render",clock!.Elapsed.TotalMilliseconds);
 }
}
