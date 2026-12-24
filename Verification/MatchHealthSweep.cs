using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The picture part of the whole-match health check: chooses few moments that show every agent, gun with skin and ability at least once,
// takes them off-screen through the ordinary export pass, runs the picture rules on them and lays them out on contact sheets.
static class SweepPlan
{
 // Clear = nothing between the camera and the player; Blocked = no room, dead, or blinded.
 internal sealed record Moment(long TimeMs,int Player,string[] Targets,bool Clear,bool Still,bool Blocked);
 internal sealed record Choice(Moment[] Moments,IReadOnlySet<string> Covered,IReadOnlySet<string> Missing);
 // Greedy: the moment that shows the most targets not yet shown, preferring a clear view and a standing player. Same input, same result.
 internal static Choice Choose(IReadOnlyList<Moment> moments,int most)
 {
  var open=moments.SelectMany(m=>m.Targets).ToHashSet(StringComparer.Ordinal);var covered=new HashSet<string>(StringComparer.Ordinal);var chosen=new List<Moment>();var left=moments.OrderBy(m=>m.TimeMs).ThenBy(m=>m.Player).ToList();
  while(open.Count>0&&chosen.Count<most)
  {
   Moment? best=null;var bestScore=int.MinValue;
   foreach(var m in left)
   {
    var fresh=m.Targets.Count(open.Contains);if(fresh==0)continue;var score=fresh+(m.Clear?3:0)+(m.Still?2:0)-(m.Blocked?6:0);
    if(score>bestScore){best=m;bestScore=score;}
   }
   if(best is null)break;chosen.Add(best);left.Remove(best);foreach(var t in best.Targets)if(open.Remove(t))covered.Add(t);
  }
  return new([..chosen.OrderBy(m=>m.TimeMs).ThenBy(m=>m.Player)],covered,open);
 }
 // Which faults get a picture: the worst few of each rule, and only where a picture can show something.
 internal static HealthFault[] Faults(IEnumerable<HealthFault> rows,int perRule=3,int most=30)=>[..rows.Where(r=>(r.Player>=0||r.Place is not null)&&(r.Severity is "wrong" or "missing"||r.Severity=="needs eyes"&&r.Place is not null)&&!r.Rule.StartsWith("picture-",StringComparison.Ordinal)&&
  r.Rule is not("body-asset" or "arms-asset" or "gun-asset" or "gun-hold" or "clip" or "skin" or "ability-class" or "ability-part" or "ability-held" or "effect-class")).GroupBy(r=>r.Rule).SelectMany(g=>g.Take(perRule)).Take(most)];
 // Places that lie apart: the first one given, then always the one farthest from all chosen.
 internal static Point3D[] Spots(IReadOnlyList<Point3D> points,int most,double leastApartCm)
 {
  var chosen=new List<Point3D>();if(points.Count==0)return[];chosen.Add(points[0]);
  while(chosen.Count<most)
  {
   var far=points.Select(p=>(P:p,D:chosen.Min(c=>(c-p).Length))).MaxBy(x=>x.D);if(far.D<leastApartCm)break;chosen.Add(far.P);
  }
  return[..chosen];
 }
}

static class ContactSheets
{
 internal const int Columns=4,TileWidth=480,TileHeight=270,Label=42,PerSheet=24;
 internal sealed record Tile(BitmapSource Picture,string Caption,bool Marked);
 internal static int Pages(int count)=>(count+PerSheet-1)/PerSheet;
 internal static (int Page,int Column,int Row) Place(int index)=>(index/PerSheet,index%PerSheet%Columns,index%PerSheet/Columns);
 internal static BitmapSource Draw(IReadOnlyList<Tile> tiles)
 {
  var rows=(tiles.Count+Columns-1)/Columns;var visual=new DrawingVisual();using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(21,23,26)),null,new Rect(0,0,Columns*TileWidth,rows*(TileHeight+Label)));
   for(var i=0;i<tiles.Count;i++)
   {
    double x=i%Columns*TileWidth,y=i/Columns*(TileHeight+Label);dc.DrawImage(tiles[i].Picture,new Rect(x,y,TileWidth,TileHeight));if(tiles[i].Marked)dc.DrawRectangle(null,new Pen(new SolidColorBrush(Color.FromRgb(230,90,70)),4),new Rect(x+2,y+2,TileWidth-4,TileHeight-4));
    dc.DrawText(new FormattedText(tiles[i].Caption,TimelineInk.Inv,FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,Brushes.White,1){MaxTextWidth=TileWidth-12,MaxLineCount=2,Trimming=TextTrimming.CharacterEllipsis},new(x+6,y+TileHeight+4));
   }
  }
  var bitmap=new RenderTargetBitmap(Columns*TileWidth,rows*(TileHeight+Label),96,96,PixelFormats.Pbgra32);bitmap.Render(visual);bitmap.Freeze();return bitmap;
 }
 internal static void Save(BitmapSource bitmap,string file){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);}
}

static class MatchHealthSweep
{
 internal const int Width=960,Height=540;
 // One picture to take: Kind "free" or "first person"; Clear = a living player stands in clear view of this camera.
 internal sealed record Shot(string Name,string Kind,long TimeMs,int Player,string Agent,string Caption,string[] Targets,CameraPose? Camera,bool Clear,HealthFault? Fault=null);
 internal sealed record Taken(string Name,string File,string Kind,long TimeMs,int Player,string Agent,string[] Targets,int Sheet,int Tile,double MapShare,double PlayerShare,double HandsShare,string[] Marks);
 internal sealed record Result(Taken[] Pictures,string[] Sheets,string[] Failed,string? Gpu);
 static byte Group(byte[] cover,int i){var best=0;var most=0;for(var k=0;k<4;k++)if(cover[i*4+k]>most){most=cover[i*4+k];best=k+1;}return(byte)best;}
 internal static HealthPicture Picture(PassFrame passes,CameraPose camera)
 {
  int w=passes.Width,h=passes.Height;var all=passes.Layer(RenderLayer.Everything);var depth=all.Depth??new float[w*h];var normals=all.Normal??new float[w*h*3];var cover=passes.EverythingGroups??new byte[w*h*4];var group=new byte[w*h];var clean=new float[w*h];
  for(var i=0;i<group.Length;i++){group[i]=Group(cover,i);clean[i]=float.IsFinite(depth[i])&&depth[i]>0?depth[i]:0;}
  return new(w,h,360/Math.PI*Math.Atan(Math.Tan(camera.Fov*Math.PI/360)*h/w),camera.Pitch,all.Beauty??new byte[w*h*4],clean,normals,group);
 }
 // Where a pixel's line of sight meets the height of the feet: inside the played area there has to be ground.
 internal static Func<int,int,bool> Ground(CameraPose camera,double floorZ,Func<double,double,bool> played)
 {
  var (forward,up)=NativeStage.CameraBasis(camera);forward.Normalize();up.Normalize();var right=Vector3D.CrossProduct(forward,up);right.Normalize();var tx=Math.Tan(camera.Fov*Math.PI/360);var ty=tx*Height/Width;
  return(x,y)=>{var d=forward+right*(tx*(2*(x+.5)/Width-1))+up*(ty*(1-2*(y+.5)/Height));if(d.Z>-1e-3)return false;var t=(floorZ-camera.Z)/d.Z;return t is >0 and <4000&&played(camera.X+d.X*t,camera.Y+d.Y*t);};
 }
 internal static async Task<Result> TakeAsync(GpuReplayViewport gpu,ReplayClip clip,MatchData match,IReadOnlyList<Shot> shots,string folder,HealthLog log,bool flatMap,Func<CameraPose,long,int,Func<int,int,bool>> ground,Func<string?> stop,Action<string> say)
 {
  Directory.CreateDirectory(folder);var taken=new List<Taken>();var tiles=new List<ContactSheets.Tile>();var sheets=new List<string>();var failed=new List<string>();RenderSettings.Quality=0;var plain=new CompositionSettings{AdaptiveSampling=false};var passes=new RenderPassSettings{Streams=["everything.depth","everything.normal"]};
  void Sheet(){if(tiles.Count==0)return;var name=$"contact-sheet-{sheets.Count+1:00}.png";ContactSheets.Save(ContactSheets.Draw(tiles),Path.Combine(folder,name));sheets.Add(name);tiles.Clear();}
  foreach(var shot in shots)
  {
   if(stop() is { } why){failed.Add($"{shots.Count-taken.Count-failed.Count} pictures were not taken: {why}");break;}
   try
   {
    var own=shot.Camera is null;var frame=own?GeneralPovWeapon.ForPresentation(clip.SeekPov(match,shot.Player,shot.TimeMs,match.PovHorizontalFov)):clip.SeekWorld(shot.TimeMs) with{Camera=shot.Camera!,FirstPersonWeapon=false};
    // The viewport builds arms and gun for the frame it shows; it needs that frame and a few draws before the capture.
    if(own){gpu.SetReplayFrame(frame);var drawn=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<drawn+5;tries++)await Task.Delay(30);}
    // The first render at a new time settles the exposure; the second one counts.
    await gpu.CaptureExportFrameAsync(frame,480,270,CancellationToken.None,own&&frame.FirstPersonWeapon,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var image=await gpu.CapturePassesAsync(frame,Width,Height,passes,CancellationToken.None,own&&frame.FirstPersonWeapon,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var picture=Picture(image,frame.Camera);var bitmap=BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,Opaque(picture.Bgra),Width*4);bitmap.Freeze();var file=shot.Name+".png";ContactSheets.Save(bitmap,Path.Combine(folder,file));
    var before=Marks(log);PictureRules.Check(log,picture,new(shot.Name,shot.TimeMs,shot.Player,shot.Agent,shot.Clear,own&&frame.FirstPersonWeapon&&GeneralPovWeapon.EquipmentCode(frame.Equipment) is not null,ground(frame.Camera,shot.TimeMs,shot.Player),flatMap,file,AimView.Scoped(frame)));
    var marks=Marks(log).Where(m=>m.Value>before.GetValueOrDefault(m.Key)).Select(m=>m.Key).ToArray();var small=new TransformedBitmap(bitmap,new ScaleTransform(.5,.5));small.Freeze();
    taken.Add(new(shot.Name,file,shot.Kind,shot.TimeMs,shot.Player,shot.Agent,shot.Targets,sheets.Count+1,tiles.Count+1,PictureRules.Share(picture,1),PictureRules.Share(picture,2),PictureRules.Share(picture,3),marks));
    tiles.Add(new(new WriteableBitmap(small),$"{taken.Count}. {shot.Caption}"+(marks.Length>0?" · "+string.Join(", ",marks.Select(m=>HealthRules.Titles[m])):""),marks.Length>0));if(tiles.Count==ContactSheets.PerSheet)Sheet();
    if(taken.Count%10==0)say($"{taken.Count} of {shots.Count} pictures");
   }
   catch(Exception e)when(e is not OutOfMemoryException){failed.Add($"{shot.Name}: {e.GetType().Name} {HealthWalk.Plain(e.Message)}");if(gpu.GpuName.Length==0)break;}
  }
  Sheet();File.WriteAllText(Path.Combine(folder,"sweep.json"),JsonSerializer.Serialize(new{Schema="mvm-match-health-sweep-1",Gpu=gpu.GpuName,Width,Height,Sheets=sheets,Pictures=taken,Failed=failed},new JsonSerializerOptions{WriteIndented=true}));
  return new([..taken],[..sheets],[..failed],gpu.GpuName);
 }
 static Dictionary<string,int> Marks(HealthLog log)=>HealthRules.Titles.Keys.Where(k=>k.StartsWith("picture-",StringComparison.Ordinal)).ToDictionary(k=>k,log.Count);
 static byte[] Opaque(byte[] bgra){var copy=(byte[])bgra.Clone();for(var i=3;i<copy.Length;i+=4)copy[i]=255;return copy;}
}
