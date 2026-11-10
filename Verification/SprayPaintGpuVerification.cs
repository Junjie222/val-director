using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Spray paint on the GPU. --verify-spray-paint-gpu <replay.vrf> <new-dir>: an offscreen viewport on the Haven blood frame (1091069 ms,
// looking down at a floor beside a wall). A stroke is sprayed through camera rays along the wall foot, a second across the wall, and an
// image spray placed on the wall, as the Paint tool does. Fast raster, path-traced and Lit captures check: paint lands on both faces of
// the corner, the image reads the right way round, the scene lights the paint (night is darker), White world keeps or bleaches it
// (per stroke and the Look switch), draw on, raster vs traced colour, and byte-identity without paint (none, hidden, MVM_SPRAY_PAINT_OFF).
// --verify-spray-paint-studio <new-dir>: the Paint tool in the real Studio (bundled replay): P, strokes through the viewport with live
// preview and one undo step each, cancel, eraser, Outliner objects, hide, delete, image placement, draw on, save and reopen.
static partial class SprayPaintVerification
{
 static bool Pink(byte[] p,int i)=>p[i+2]>=70&&p[i+2]>=1.6*p[i+1]&&p[i]>=1.15*p[i+1];
 static double Luma(byte[] p,int i)=>.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];
 static double Chroma(byte[] p,int i)=>Math.Max(p[i],Math.Max(p[i+1],p[i+2]))-Math.Min(p[i],Math.Min(p[i+1],p[i+2]));
 static string Sha(byte[] p)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p));
 static int Px(Point p,int w)=>((int)p.Y*w+(int)p.X)*4;
 // A clean wall-floor corner in view: a camera ray hits the floor, horizontal rays from 4, 60 and 150 cm above it meet the same tall wall
 // a few cm away (not a prop or a plant), and the camera sees every test point along the corner on the floor and up the wall unoccluded.
 internal sealed record Corner(CameraPose Camera,Point3D Foot,Vector3D WallNormal,Vector3D Along,Point3D Decal);
 static bool Sees(WorldRays rays,Point3D eye,Point3D p){var d=p-eye;var l=d.Length;d/=l;return rays.Hit(eye,d,l+5) is { } h&&h.Distance>=l-2.5;}
 internal static double BestCornerScore;
 static Corner? FindCorner(WorldRays rays,CameraPose c,int w,int h)
 {
  var eye=new Point3D(c.X,c.Y,c.Z);var up=new Vector3D(0,0,1);
  for(var y=h/5;y<h*4/5;y+=18)for(var x=w/5;x<w*4/5;x+=18)
  {
   var ray=SceneObjectGizmo.Ray(c,new(x,y),w,h);if(rays.Hit(eye,ray,3000) is not { } hit||hit.Normal.Z<.95)continue;var p=eye+ray*hit.Distance;
   for(var k=0;k<16;k++)
   {
    var d=new Vector3D(Math.Cos(k*Math.PI/8),Math.Sin(k*Math.PI/8),0);if(rays.Hit(p+up*4,d,20) is not { } wall||Math.Abs(wall.Normal.Z)>.15||wall.Distance<6)continue;
    if(new[]{50.0,110}.Any(z=>rays.Hit(p+up*z,d,40) is not { } o||Math.Abs(o.Distance-wall.Distance)>3||Vector3D.DotProduct(o.Normal,wall.Normal)<.97))continue;
    var wn=new Vector3D(wall.Normal.X,wall.Normal.Y,0);wn.Normalize();var along=Vector3D.CrossProduct(wn,up);along.Normalize();var plane=p+d*wall.Distance;var foot=plane+wn*5;foot=new(foot.X,foot.Y,p.Z);
    var samples=Enumerable.Range(-8,17).SelectMany(i=>new[]{foot+along*(i*5)+wn*4,new Point3D(plane.X,plane.Y,p.Z)+along*(i*5)+wn*.5+up*8,new Point3D(plane.X,plane.Y,p.Z)+along*(i*5)+wn*.5+up*70}).ToArray();
    bool Clear(Point3D s)=>PlayerTagsOverlay.Project(c,w,h,s) is { } q&&q.X>8&&q.Y>8&&q.X<w-8&&q.Y<h-8&&Sees(rays,eye,s);
    var score=samples.Count(Clear)/(double)samples.Length;BestCornerScore=Math.Max(BestCornerScore,score);if(score<.75)continue;
    foreach(var side in new[]{-1.0,1.0})
    {
     var centre=new Point3D(plane.X,plane.Y,p.Z)+along*(side*90)+up*80+wn*.5;
     if(new[]{centre,centre+along*40,centre-along*40,centre+up*20,centre-up*20}.All(Clear))return new(c,foot,wn,along,centre-wn*.5);
    }
   }
  }
  return null;
 }
 // The blood check's camera first, then the same spot looking around.
 static Corner? SearchCorner(WorldRays rays,CameraPose start,int w,int h)
 {
  foreach(var c in new[]{start}.Concat(Enumerable.Range(1,11).SelectMany(i=>new[]{start with{Yaw=CameraMath.Wrap(start.Yaw+i*30),Pitch=-20},start with{Yaw=CameraMath.Wrap(start.Yaw+i*30),Pitch=-35}})))
   if(FindCorner(rays,c,w,h) is { } found)return found;
  return null;
 }
 internal static async Task RunGpuAsync(string replay,string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF",null);
  checks.Clear();var gstats=new JsonObject();
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  const long ms=1091069;const int W=960,H=540,TW=480,TH=270;
  var corner=SearchCorner(WorldRays.Current!,new CameraPose(-229.6,3984.8,298.5,270,-26.49,0,62),W,H)??throw new InvalidDataException($"No clean wall-floor corner in view (best {BestCornerScore:0.00} of the test points unoccluded).");
  var frame=clip.SeekWorld(ms) with{Camera=corner.Camera,FirstPersonWeapon=false};var cam=frame.Camera;
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  var frames=new Dictionary<string,string>();
  void Save(string name,byte[] px,int w,int h){frames[name]=Sha(px);ScreenPropsVerification.WritePng(Path.Combine(root,name+".png"),px,w,h);}
  try
  {
   RenderSettings.Quality=0;var rays=WorldRays.Current!;
   async Task<byte[]> Fast(string name,CompositionSettings c,int w=W,int h=H){var p=await gpu.CaptureExportFrameAsync(frame,w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings c,int w=TW,int h=TH,int spp=64){var p=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,false,c).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,w,h);return p;}
   int litW=0,litH=0;async Task<byte[]> Lit(string name,CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);litW=r.Width;litH=r.Height;return r.Pixels;}
   // ---- paint as the tool does: camera rays from this view
   var wn=corner.WallNormal;var along=corner.Along;var foot=corner.Foot;var eye=new Point3D(cam.X,cam.Y,cam.Z);gstats["Camera"]=$"{cam.X:0.#},{cam.Y:0.#},{cam.Z:0.#} yaw {cam.Yaw:0.#} pitch {cam.Pitch:0.#}";gstats["Corner"]=$"{foot.X:0.#},{foot.Y:0.#},{foot.Z:0.#} wall normal {wn.X:0.##},{wn.Y:0.##}";
   var pinkBrush=new PaintStroke{Red=.96,Green=.18,Blue=.52,Size=12,Softness=.4};
   var footStroke=Paint(rays,eye,Enumerable.Range(-14,29).Select(k=>foot+along*(k*5)),pinkBrush);
   var wallAt=foot-wn*5+new Vector3D(0,0,70);var wallStroke=Paint(rays,eye,Enumerable.Range(-10,21).Select(k=>wallAt+along*(k*5)+new Vector3D(0,0,Math.Sin(k*.5)*15)-wn*1),pinkBrush with{Red=.15,Green=.75,Blue=.95,Size=8});
   Check(footStroke.Sum(s=>s.Count)>=15&&wallStroke.Sum(s=>s.Count)>=10,"Strokes painted through camera rays along the wall foot and across the wall");
   var group=Group("Spray 1",[..footStroke,..wallStroke]);
   var src=Path.Combine(root,"image-source");Directory.CreateDirectory(src);var png=Path.Combine(src,"tag.png");ScreenPropsVerification.WritePng(png,TestImage(400,200),400,200);var folder=Path.Combine(root,"project");Directory.CreateDirectory(folder);ScreenMedia.ProjectFolder=folder;
   var (rel,sha)=SprayPaint.ImportImage(png,folder);var decal=SprayPaint.DecalAt(corner.Decal,wn,NativeStage.CameraBasis(cam).Up,rel,sha,"tag.png",2,80,"Tag");
   var day=new CompositionSettings{AdaptiveSampling=false};var painted=day with{Objects=[group,decal]};
   // ---- captures
   var none=await Fast("fast-none",day);var paint=await Fast("fast-paint",painted);var again=await Fast("fast-paint-again",painted);
   var hidden=await Fast("fast-paint-hidden",day with{Objects=[group with{Hidden=true},decal with{Hidden=true}]});
   Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF","1");var off=await Fast("fast-paint-off-hatch",painted);var tOffHatch=await Traced("traced-paint-off-hatch",painted);Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF",null);
   var white=day with{WhiteWorldAmount=1};var bleachGroup=group with{Paint=group.Paint! with{Strokes=[..group.Paint!.Strokes!.Select(s=>s with{WhiteWorld=false})]}};var bleachDecal=decal with{Paint=decal.Paint! with{WhiteWorld=false}};
   var fWhite=await Fast("fast-white",white);var fWhiteKeep=await Fast("fast-white-paint-keep",white with{Objects=[group,decal]});var fWhiteBleach=await Fast("fast-white-paint-bleach",white with{Objects=[bleachGroup,bleachDecal]});
   var fWhiteGlobal=await Fast("fast-white-paint-look-switch",white with{Objects=[group,decal],PaintBleached=true});
   var night=day with{CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.15,BakedBounce=.04,ExposureEv=-1,CustomFog=true,FogEnabled=false};var fNight=await Fast("fast-night-paint",night with{Objects=[group,decal]});var fNightNone=await Fast("fast-night-none",night);
   var drawn=group with{Paint=group.Paint! with{DrawOn=true,DrawStartMs=ms-500,DrawSeconds=2}};var fDraw=await Fast("fast-draw-on-quarter",day with{Objects=[drawn]});var fGroupOnly=await Fast("fast-group-only",day with{Objects=[group]});
   var tNone=await Traced("traced-none",day);var tPaint=await Traced("traced-paint",painted);var tHidden=await Traced("traced-paint-hidden",day with{Objects=[group with{Hidden=true},decal with{Hidden=true}]});
   var tWhite=await Traced("traced-white",white);var tWhiteKeep=await Traced("traced-white-paint-keep",white with{Objects=[group,decal]});var tWhiteBleach=await Traced("traced-white-paint-bleach",white with{Objects=[bleachGroup,bleachDecal]});
   var tNight=await Traced("traced-night-paint",night with{Objects=[group,decal]});
   var lNone=await Lit("lit-none",day);var lPaint=await Lit("lit-paint",painted);
   await Fast("look-fast-paint",painted,1280,720);await Fast("look-fast-white-keep",white with{Objects=[group,decal]},1280,720);await Fast("look-fast-white-bleach",white with{Objects=[bleachGroup,bleachDecal]},1280,720);await Traced("look-traced-paint",painted,960,540,128);
   File.WriteAllText(Path.Combine(root,"frames.json"),JsonSerializer.Serialize(frames,new JsonSerializerOptions{WriteIndented=true}));
   // ---- byte identity without paint
   Check(hidden.SequenceEqual(none)&&off.SequenceEqual(none),"Fast: hidden paint and MVM_SPRAY_PAINT_OFF=1 render byte-identical to no paint");
   Check(tHidden.SequenceEqual(tNone)&&tOffHatch.SequenceEqual(tNone),"Traced: hidden paint and MVM_SPRAY_PAINT_OFF=1 render byte-identical to no paint");
   Check(again.SequenceEqual(paint),"Fast: the same painted frame renders byte for byte");
   // ---- the corner: sample world points on the floor and up the wall along the stroke
   var floorPts=new List<Point>();var wallPts=new List<Point>();var litPts=new List<Point>();
   for(var k=-8;k<=8;k+=2){var onFloor=foot+along*(k*5)+wn*4;var onWall=foot+along*(k*5)-wn*5+new Vector3D(0,0,6);if(Sees(rays,eye,onFloor)&&PlayerTagsOverlay.Project(cam,W,H,onFloor) is { } a){floorPts.Add(a);if(PlayerTagsOverlay.Project(cam,litW,litH,onFloor) is { } l)litPts.Add(l);}if(Sees(rays,eye,onWall)&&PlayerTagsOverlay.Project(cam,W,H,onWall) is { } b)wallPts.Add(b);}
   int PinkAt(byte[] px,IEnumerable<Point> pts,int w)=>pts.Count(p=>Pink(px,Px(p,w)));
   gstats["CornerFloorPink"]=$"{PinkAt(paint,floorPts,W)}/{floorPts.Count}";gstats["CornerWallPink"]=$"{PinkAt(paint,wallPts,W)}/{wallPts.Count}";
   Check(floorPts.Count>=5&&wallPts.Count>=5&&PinkAt(none,floorPts,W)==0&&PinkAt(none,wallPts,W)==0,"The corner is in view and not pink without paint");
   Check(PinkAt(paint,floorPts,W)>=floorPts.Count*.8&&PinkAt(paint,wallPts,W)>=wallPts.Count*.8,"Fast: the wall-foot stroke covers the floor and wraps up the wall in the corner");
   gstats["LitFloorPink"]=$"{PinkAt(lPaint,litPts,litW)}/{litPts.Count}";Check(litPts.Count>=5&&PinkAt(lPaint,litPts,litW)>=litPts.Count*.7&&PinkAt(lNone,litPts,litW)==0,"Lit viewport: the stroke shows");
   var tFloor=floorPts.Select(p=>new Point(p.X*TW/W,p.Y*TH/H)).ToArray();var tWall=wallPts.Select(p=>new Point(p.X*TW/W,p.Y*TH/H)).ToArray();
   Check(PinkAt(tPaint,tFloor,TW)>=tFloor.Length*.7&&PinkAt(tPaint,tWall,TW)>=tWall.Length*.7&&PinkAt(tNone,tFloor,TW)==0,"Traced: the stroke covers the floor and wall faces of the corner");
   // ---- painted pixels: the mask is where the pink stroke changed the frame
   var mask=new List<int>();for(var i=0;i+3<paint.Length;i+=4)if(Pink(paint,i)&&!Pink(none,i))mask.Add(i);var tmask=new List<int>();for(var i=0;i+3<tPaint.Length;i+=4)if(Pink(tPaint,i)&&!Pink(tNone,i))tmask.Add(i);
   gstats["FastPinkPixels"]=mask.Count;gstats["TracedPinkPixels"]=tmask.Count;Check(mask.Count>800&&tmask.Count>150,"Both renderers show the pink stroke over a clear area");
   double Mean(byte[] px,IEnumerable<int> m,int c)=>m.Average(i=>(double)px[i+c]);
   var fr=Mean(paint,mask,2)/(Mean(paint,mask,0)+Mean(paint,mask,1)+Mean(paint,mask,2));var tr=Mean(tPaint,tmask,2)/(Mean(tPaint,tmask,0)+Mean(tPaint,tmask,1)+Mean(tPaint,tmask,2));
   var fl=mask.Average(i=>Luma(paint,i));var tl=tmask.Average(i=>Luma(tPaint,i));gstats["FastPinkRedShare"]=Math.Round(fr,3);gstats["TracedPinkRedShare"]=Math.Round(tr,3);gstats["FastPinkLuma"]=Math.Round(fl,1);gstats["TracedPinkLuma"]=Math.Round(tl,1);
   Check(Math.Abs(fr-tr)<.1&&Math.Abs(fl-tl)<Math.Max(fl,tl)*.4,"Raster and traced paint agree in colour (red share within 0.1) and brightness (within 40%)");
   // The scene lights the paint: at night the same pixels are much darker, in both renderers.
   var nl=mask.Average(i=>Luma(fNight,i));var tnl=tmask.Average(i=>Luma(tNight,i));gstats["FastNightPinkLuma"]=Math.Round(nl,1);gstats["TracedNightPinkLuma"]=Math.Round(tnl,1);
   Check(nl<fl*.7&&tnl<tl*.7,"The paint is lit by the scene: at night it is far darker (raster and traced)");
   // ---- White world
   int PinkIn(byte[] px,List<int> m)=>m.Count(i=>Pink(px,i));gstats["WhiteKeepPink"]=PinkIn(fWhiteKeep,mask);gstats["WhiteBleachPink"]=PinkIn(fWhiteBleach,mask);gstats["WhiteOnlyPink"]=PinkIn(fWhite,mask);
   Check(PinkIn(fWhite,mask)==0&&PinkIn(fWhiteKeep,mask)>=mask.Count*.7,"Fast: on White world the paint keeps its colours (Show in white world on)");
   var bleachChroma=mask.Average(i=>Chroma(fWhiteBleach,i));var whiteChroma=mask.Average(i=>Chroma(fWhite,i));var bleachLuma=mask.Average(i=>Luma(fWhiteBleach,i));var whiteLuma=mask.Average(i=>Luma(fWhite,i));
   gstats["BleachChroma"]=Math.Round(bleachChroma,2);gstats["WhiteChroma"]=Math.Round(whiteChroma,2);gstats["BleachLuma"]=Math.Round(bleachLuma,1);gstats["WhiteLuma"]=Math.Round(whiteLuma,1);
   Check(PinkIn(fWhiteBleach,mask)==0&&bleachChroma<whiteChroma+4&&bleachLuma<whiteLuma-1&&bleachLuma>whiteLuma*.85,"Fast: with it off the paint bleaches like the map, a faint imprint slightly darker than the white around it");
   Check(PinkIn(fWhiteGlobal,mask)==0,"Look > World style 'Paint keeps its colours' off bleaches all paint");
   Check(PinkIn(tWhite,tmask)==0&&PinkIn(tWhiteKeep,tmask)>=tmask.Count*.6&&PinkIn(tWhiteBleach,tmask)<=tmask.Count*.05,"Traced: White world keeps or bleaches paint the same way");
   // ---- draw on: halfway through, part of the strokes is drawn
   var groupMask=new List<int>();for(var i=0;i+3<fGroupOnly.Length;i+=4)if(Pink(fGroupOnly,i)&&!Pink(none,i))groupMask.Add(i);var half=PinkIn(fDraw,groupMask);gstats["DrawOnQuarterPink"]=$"{half}/{groupMask.Count}";
   Check(half>groupMask.Count*.15&&half<groupMask.Count*.85,"Draw on a quarter of the way through shows part of the first stroke");
   // ---- the image spray: left red, right blue, top band green, in raster and traced
   var (dc,dn,du,dv)=SprayPaint.DecalBasis(decal);var halfW=decal.WidthCm/2;var halfH=decal.HeightCm/2;
   (double B,double G,double R) ColourAt(byte[] px,Point3D p,int w,int h){var s=PlayerTagsOverlay.Project(cam,w,h,p)!.Value;var i=Px(s,w);return(px[i],px[i+1],px[i+2]);}
   foreach(var (name,px,w,h) in new[]{("Fast",paint,W,H),("Traced",tPaint,TW,TH)})
   {
    var left=ColourAt(px,dc-du*halfW*.5,w,h);var right=ColourAt(px,dc+du*halfW*.5,w,h);var top=ColourAt(px,dc+dv*halfH*.8,w,h);gstats[name+"DecalLeftRight"]=$"{left} / {right} / top {top}";
    Check(left.R>left.B*1.5&&right.B>right.R*1.5&&top.G>top.R*1.3&&top.G>top.B*1.3,name+": the image spray reads left to right (red, blue) with its green top band up");
   }
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,TimeMs=ms,frame.Camera,Checks=checks,Stats=gstats,Gpu=gpu.GpuName,Scope="Haven 1091069 ms, Fast 960x540 (and 1280x720 stills), path tracer 480x270 at 64 samples (and 960x540 at 128), Lit viewport."},new JsonSerializerOptions{WriteIndented=true}));
  }
  catch(Exception e){File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=false,Failure=e.Message,Checks=checks,Stats=gstats},new JsonSerializerOptions{WriteIndented=true}));throw;}
  finally{Environment.SetEnvironmentVariable("MVM_SPRAY_PAINT_OFF",null);gpu.Stop();viewer.Close();}
 }

 internal static async Task RunStudioAsync(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");checks.Clear();var sstats=new JsonObject();
  var store=new CineProjectStore(Path.Combine(root,"projects"),Path.Combine(root,"recent.json"));Keybinds.StorageFolder=Path.Combine(root,"keys");LookPresets.Folder=Path.Combine(root,"presets");
  RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.OutputFolder=Path.Combine(root,"renders");
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Paint",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("GPU studio not ready");
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(200);}
   w.SelectTab(0);w.SeekTo(462000);await Settle();var panel=w.ObjectPanel;var surface=w.Gpu.RenderSurface;
   T? Named<T>(string name) where T:FrameworkElement=>Props.Logical(panel).OfType<T>().FirstOrDefault(x=>x.Name==name)??Props.Logical(w).OfType<T>().FirstOrDefault(x=>x.Name==name);
   Check(Named<Expander>("PaintSection") is not null&&Named<ComboBox>("PaintToolChoice") is not null&&Named<ColorField>("PaintColour") is not null&&Named<ValueField>("PaintSize") is not null&&Named<ValueField>("PaintSoftness") is not null&&Named<ValueField>("PaintOpacity") is not null&&Named<CheckBox>("PaintBrushWhiteWorld") is not null,"Properties > Scene has a Paint section: tool, colour, size, softness, opacity, Show in white world");
   Check(w.KeyDownForChecks(Key.P,ModifierKeys.None)&&panel.Tool==SceneObjectsPanel.PaintTool.Spray&&w.PaintActive,"P turns the Paint tool on (Spray)");
   // Aim at the middle of the view and drag across it.
   double sw=surface.ActualWidth,sh=surface.ActualHeight;var start=new Point(sw*.35,sh*.62);var path=Enumerable.Range(0,25).Select(i=>new Point(sw*(.35+i*.012),sh*(.62+Math.Sin(i*.4)*.03))).ToArray();
   var before=RenderSettings.Composition;w.PaintPressAt(start,surface);var previewing=panel.Stroking;foreach(var p in path)w.PaintDragAt(p,surface);
   var live=RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Kind=="paint");Check(previewing&&live?.Paint?.Strokes is {Length:>0}&&live.Paint.Strokes.Sum(s=>s.Count)>=8,"Dragging previews the stroke live");
   Check(DragCancel.CancelActive()&&!panel.Stroking&&RenderSettings.Composition.Objects is null or {Count:0},"Esc during a stroke cancels it: nothing is painted");
   w.PaintPressAt(start,surface);foreach(var p in path)w.PaintDragAt(p,surface);w.EndPaintStroke(surface);await Settle();
   var group=RenderSettings.Composition.Objects?.SingleOrDefault(o=>o.Kind=="paint");Check(group is {Name:"Spray 1",Paint.Strokes.Length:>0}&&panel.SelectedId==group.Id,"Releasing lands the stroke in a new spray group 'Spray 1', selected");
   var outliner=Named<ListBox>("SceneObjectOutliner")!;Check(outliner.Items.OfType<SceneObject>().Any(o=>o.Id==group!.Id),"The spray group is an Outliner object");
   var lit=await w.Gpu.CaptureGpuPixelsAsync();ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-stroke.png"),lit.Pixels,lit.Width,lit.Height);var pinkPixels=0;for(var i=0;i+3<lit.Pixels.Length;i+=4)if(Pink(lit.Pixels,i))pinkPixels++;sstats["LitPinkPixels"]=pinkPixels;
   Check(pinkPixels>300,"The stroke shows in the Lit viewport");
   w.UndoAny();Check(RenderSettings.Composition.Objects is null or {Count:0},"Undo removes the stroke (one step)");w.RedoAny();Check(RenderSettings.Composition.Objects?.Single().Paint?.Strokes?.Length==group!.Paint!.Strokes!.Length,"Redo brings it back");
   // A second stroke goes into the same group; the eraser removes paint.
   w.PaintPressAt(new(sw*.4,sh*.7),surface);foreach(var p in path)w.PaintDragAt(new(p.X,p.Y+sh*.06),surface);w.EndPaintStroke(surface);var strokes=RenderSettings.Composition.Objects!.Single().Paint!.Strokes!;
   Check(RenderSettings.Composition.Objects!.Count==1&&strokes.Length>group.Paint.Strokes.Length,"The next stroke joins the existing group");
   await Settle();var two=await w.Gpu.CaptureGpuPixelsAsync();var pinkBefore=0;for(var i=0;i+3<two.Pixels.Length;i+=4)if(Pink(two.Pixels,i))pinkBefore++;sstats["LitPinkTwoStrokes"]=pinkBefore;ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-two-strokes.png"),two.Pixels,two.Width,two.Height);
   panel.SetPaintTool(SceneObjectsPanel.PaintTool.Eraser);SceneObjectsPanel.Brush=SceneObjectsPanel.Brush with{Size=40};w.PaintPressAt(start,surface);foreach(var p in path.Take(10))w.PaintDragAt(p,surface);w.EndPaintStroke(surface);await Settle();
   Check(RenderSettings.Composition.Objects!.Single().Paint!.Strokes!.Any(s=>s.Erase),"The eraser adds an eraser stroke to the group");
   var erased=await w.Gpu.CaptureGpuPixelsAsync();var pinkAfter=0;for(var i=0;i+3<erased.Pixels.Length;i+=4)if(Pink(erased.Pixels,i))pinkAfter++;sstats["LitPinkAfterErase"]=pinkAfter;ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-erased.png"),erased.Pixels,erased.Width,erased.Height);
   Check(pinkAfter<pinkBefore*.9&&pinkAfter>pinkBefore*.2,"Erasing removes part of the paint");
   // Properties of the group: draw on, white world, hide, delete.
   panel.Select(RenderSettings.Composition.Objects!.Single().Id);
   var drawOn=Named<CheckBox>("PaintDrawOn");Check(drawOn is not null&&Named<CheckBox>("PaintGroupWhiteWorld") is not null&&Named<ValueField>("Object_paint_reveal") is not null&&Named<ValueField>("Object_paint_opacity") is not null,"A selected spray group shows Draw on, Show in white world, Reveal and Paint opacity");
   drawOn!.IsChecked=true;var g2=RenderSettings.Composition.Objects!.Single();Check(g2.Paint is {DrawOn:true,DrawStartMs:462000},"Draw on starts at the playhead");
   var visible=Named<CheckBox>("ObjectVisible")!;visible.IsChecked=false;Check(RenderSettings.Composition.Objects!.Single().Hidden&&!SprayPaint.Build(RenderSettings.CompositionAt(462000),462000).Any,"Visible off hides the group");visible.IsChecked=true;drawOn.IsChecked=false;
   // Image spray: choose a PNG (copied next to the project), click a surface.
   var png=Path.Combine(root,"tag.png");ScreenPropsVerification.WritePng(png,TestImage(400,200),400,200);Check(panel.SetBrushImage(png)&&SceneObjectsPanel.BrushImage is { } bi&&ScreenMedia.Resolve(bi.Relative,bi.Sha) is not null,"Choose image… copies the PNG next to the project");
   var noImage=await w.Gpu.CaptureGpuPixelsAsync();panel.SetPaintTool(SceneObjectsPanel.PaintTool.Image);w.PaintPressAt(new(sw*.2,sh*.42),surface);await Settle();var decal=RenderSettings.Composition.Objects!.LastOrDefault(o=>o.Kind=="decal");
   Check(decal is {Paint.ImageName:"tag.png"}&&panel.SelectedId==decal.Id&&Named<TextBlock>("PaintDecalImage") is not null&&Named<ValueField>("Object_x") is not null,"Clicking a surface with the Image tool places a selected image spray with position, rotation and size rows");
   var withImage=await w.Gpu.CaptureGpuPixelsAsync();ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-image.png"),withImage.Pixels,withImage.Width,withImage.Height);
   static bool Primary(byte[] p,int i)=>p[i+2]>100&&p[i+1]<70&&p[i]<70||p[i]>100&&p[i+1]<70&&p[i+2]<70;int Count(byte[] px){var n=0;for(var i=0;i+3<px.Length;i+=4)if(Primary(px,i))n++;return n;}sstats["LitImagePixels"]=Count(withImage.Pixels)-Count(noImage.Pixels);
   Check(Count(withImage.Pixels)>Count(noImage.Pixels)+600,"The image spray shows in the Lit viewport");
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-ui-image-selected.png"));
   // Save, reopen.
   Check(w.SaveProject()&&store.Open(session.PathName).Project.SceneObjects is { } saved&&saved.Count==2&&saved[0].Paint!.Strokes!.Length==RenderSettings.Composition.Objects![0].Paint!.Strokes!.Length&&saved[1].Paint==RenderSettings.Composition.Objects[1].Paint,"The spray group and image spray save with the project and reopen");
   Check(File.Exists(Path.Combine(Path.GetDirectoryName(session.PathName)!,decal!.Paint!.Image!.Replace('/',Path.DirectorySeparatorChar))),"The image sits next to the project in paint-images");
   // Paint tool off: P again, and Esc.
   Check(w.KeyDownForChecks(Key.P,ModifierKeys.None)&&panel.Tool==SceneObjectsPanel.PaintTool.Off,"P turns the tool off again");w.KeyDownForChecks(Key.P,ModifierKeys.None);Check(w.KeyDownForChecks(Key.Escape,ModifierKeys.None)&&panel.Tool==SceneObjectsPanel.PaintTool.Off,"Esc turns the Paint tool off");
   panel.Select(decal.Id);panel.Delete();Check(RenderSettings.Composition.Objects!.All(o=>o.Kind!="decal"),"Delete removes the image spray");
   // Typed graffiti: the Text tool sprays the typed text as an image spray; it is retyped and reseeded from its rows.
   int PinkCount(byte[] px){var n=0;for(var i=0;i+3<px.Length;i+=4)if(Pink(px,i))n++;return n;}
   SceneObjectsPanel.DrawOnNew=false;SceneObjectsPanel.BrushText="HELLO";SceneObjectsPanel.BrushTextSeed=3;SceneObjectsPanel.BrushTextStyle=0;SceneObjectsPanel.TextHeightCm=120;panel.SetPaintTool(SceneObjectsPanel.PaintTool.Text);
   Check(Named<TextBox>("PaintText") is not null&&Named<ComboBox>("PaintTextFont") is not null&&Named<ComboBox>("PaintTextStyle") is not null&&Named<ValueField>("PaintTextSeed") is not null&&Named<ValueField>("PaintTextHeight") is not null&&Named<CheckBox>("PaintDrawOnNew") is not null,"Paint has the Text tool's rows: text, font, style, height, seed, and Draw on new paint");
   await Settle();var noText=await w.Gpu.CaptureGpuPixelsAsync();w.PaintPressAt(new(sw*.62,sh*.72),surface);await Settle();var typed=RenderSettings.Composition.Objects!.LastOrDefault(o=>o.Kind=="decal");
   Check(typed is {Paint:{Text:"HELLO",TextSeed:3,ImageName:"Text: HELLO"}}&&typed.HeightCm==120&&panel.SelectedId==typed.Id&&Named<TextBox>("PaintDecalText") is not null&&Named<ValueField>("PaintDecalTextSeed") is not null&&Named<ComboBox>("PaintDecalFont") is not null&&Named<ColorField>("PaintDecalTextColour") is not null,"Clicking a surface with the Text tool sprays the typed text: an image spray that keeps its text, font, style, colour and seed");
   var withText=await w.Gpu.CaptureGpuPixelsAsync();ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-text.png"),withText.Pixels,withText.Width,withText.Height);sstats["LitTextPixels"]=PinkCount(withText.Pixels)-PinkCount(noText.Pixels);
   Check(PinkCount(withText.Pixels)>PinkCount(noText.Pixels)+300,"The typed text shows in the Lit viewport in the brush colour");
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-ui-text-selected.png"));
   var firstSha=typed!.Paint!.ImageSha256;Check(Named<ValueField>("PaintDecalTextSeed")!.TypeForChecks("11"),"The text seed takes a typed value");var reseeded=RenderSettings.Composition.Objects!.Single(o=>o.Id==typed.Id);
   Check(reseeded.Paint is {TextSeed:11,Text:"HELLO"}&&reseeded.Paint.ImageSha256!=firstSha,"A new text seed redraws the lettering");
   panel.RetypeForChecks("GG WP");var retyped=RenderSettings.Composition.Objects!.Single(o=>o.Id==typed.Id);
   Check(retyped.Paint is {Text:"GG WP",TextSeed:11,ImageName:"Text: GG WP"}&&retyped.HeightCm==reseeded.HeightCm&&retyped.WidthCm!=reseeded.WidthCm,"Retyping keeps the height and refits the width");
   await Settle();var retypedLit=await w.Gpu.CaptureGpuPixelsAsync();ScreenPropsVerification.WritePng(Path.Combine(root,"studio-lit-text-retyped.png"),retypedLit.Pixels,retypedLit.Width,retypedLit.Height);
   w.UndoAny();Check(RenderSettings.Composition.Objects!.Single(o=>o.Id==typed.Id).Paint is {Text:"HELLO",TextSeed:11},"Undo puts the previous text back");w.RedoAny();
   var pink=System.Windows.Media.Color.FromRgb(245,46,133);var one=GraffitiText.Render("HELLO",GraffitiText.DefaultFont,0,3,pink);
   Check(one.Png.AsSpan().SequenceEqual(GraffitiText.Render("HELLO",GraffitiText.DefaultFont,0,3,pink).Png)&&!one.Png.AsSpan().SequenceEqual(GraffitiText.Render("HELLO",GraffitiText.DefaultFont,0,4,pink).Png),"The same seed draws the same lettering; another seed draws another");
   for(var style=0;style<GraffitiText.Styles.Length;style++)File.WriteAllBytes(Path.Combine(root,"text-style-"+GraffitiText.Styles[style].ToLowerInvariant()+".png"),GraffitiText.Render("Valorant 13",GraffitiText.DefaultFont,style,5,pink).Png);
   Check(w.SaveProject()&&store.Open(session.PathName).Project.SceneObjects!.Single(o=>o.Id==typed.Id).Paint==RenderSettings.Composition.Objects!.Single(o=>o.Id==typed.Id).Paint,"The typed spray saves with the project and reopens with its text settings");
   panel.SetPaintTool(SceneObjectsPanel.PaintTool.Off);panel.Select(typed.Id);panel.Delete();Check(RenderSettings.Composition.Objects!.All(o=>o.Kind!="decal"),"Delete removes the typed spray");
   // The Scene page's effect sections, opened for a picture of their header switches and key toggles.
   foreach(var name in new[]{"SceneShaftSection","SceneDustSection","SceneColourWaveSection","SceneBloodSection"})if(Named<Expander>(name) is { } section)section.IsExpanded=true;
   Named<Expander>("SceneDustSection")?.BringIntoView();await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-ui-scene-air.png"));
   Named<Expander>("SceneBloodSection")?.BringIntoView();await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-ui-scene-blood.png"));
   Check(Named<CheckBox>("SceneBlood") is not null&&Named<CheckBox>("SceneColourWave") is not null&&Named<CheckBox>("SceneFlowersEnabled") is not null&&Named<CheckBox>("SceneDustEnabled") is not null&&Named<CheckBox>("SceneShaftsEnabled") is not null&&Named<CheckBox>("SceneSunEnabled") is not null,"Sun, Light shafts, Dust, Flower bloom, Colour wave and Blood each have a header switch");
   var menu=w.ObjectAddMenu(new Button());Check(menu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"Spray group"))&&menu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"Image spray…")),"Outliner + offers Spray group and Image spray…");
   await Settle();await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-ui-final.png"));
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=sstats},new JsonSerializerOptions{WriteIndented=true}));
  }
  catch(Exception e){File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=false,Failure=e.Message,Checks=checks,Stats=sstats},new JsonSerializerOptions{WriteIndented=true}));throw;}
  finally{w.Close();}
 }
}
