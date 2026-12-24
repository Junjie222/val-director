using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Stills of the weapon skins a match recorded, for looking at them: the holder's own first-person view and the gun from its right and left side in
// the holder's hands, at a moment where the holder stands still with it. Offscreen GPU on a real replay, Fast 960x540, with contact sheets of eight
// skins each. It saves frames and what is drawn for each recorded skin; it judges nothing.
// --capture-skins <replay.vrf> <new-dir> <all | key,key,...> [traced]
static class SkinStillCapture
{
 sealed record Moment(int Player,long TimeMs,string? Buddy,double Speed);
 sealed record Row(string Title,string Detail,BitmapSource?[] Views);
 const int W=960,H=540,PerSheet=8;
 internal static async Task RunAsync(string replay,string root,string which,bool traced)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var bodies=RecordedPlayers.LoadBundled();var cosmetics=CosmeticData.LoadBundled();var library=PovRigAnimation.LoadBundled();
  var asked=which=="all"?null:which.Split(',').ToHashSet(StringComparer.Ordinal);var moments=Moments(match,bodies,cosmetics);var hung=new HashSet<string>(StringComparer.Ordinal);
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=W,Height=H};
  gpu.SetReplayFrame(clip.SeekWorld(0));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  var rows=new List<Row>();var report=new List<object>();var sheets=0;var known=new HashSet<string>(StringComparer.Ordinal);
  try
  {
   RenderSettings.Quality=0;var plain=new CompositionSettings{AdaptiveSampling=false};
   async Task<BitmapSource> Shoot(ReplayFrame frame,string file,bool ray=false)
   {
    // The first render at a new replay time settles the frame's exposure; the second is kept.
    byte[]? pixels=null;if(ray)pixels=await gpu.CapturePathTracedFrameAsync(frame,W,H,32,null,frame.FirstPersonWeapon,plain).WaitAsync(TimeSpan.FromMinutes(8));else for(var i=0;i<2;i++)pixels=await gpu.CaptureExportFrameAsync(frame,W,H,CancellationToken.None,frame.FirstPersonWeapon,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var bitmap=BitmapSource.Create(W,H,96,96,PixelFormats.Bgra32,null,pixels!,W*4);bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,file+".png"),encoder.Save);return bitmap;
   }
   foreach(var tuple in cosmetics.TuplesByFirstUse().Where(t=>asked?.Contains(t.Key)??true))
   {
    var shown=library.Shown(tuple);var made=PreparedCosmetics.Find(shown.Key);var title=(made?.Name??Leaf(tuple.Skin))+(made?.Variant is { } variant?" · "+variant:"")+(made?.Level is { } level?" · "+level:"");
    if(!moments.TryGetValue(tuple.Key,out var held)){report.Add(new{tuple.Key,Title=title,Shown=shown.Key,Match=shown.Match.ToString(),Skipped="Nobody stands still with it for two seconds."});continue;}
    (Moment At,Point3D Centre,double Size,Vector3D Side,double Right,double Left)? best=null;
    foreach(var at in held.OrderBy(m=>m.Buddy is { } b&&!hung.Contains(b)?0:1).ThenBy(m=>m.Speed).Take(24))
    {
     if(Gun(bodies,at) is not { } gun)continue;var room=(double sign)=>WorldRays.Current!.Hit(gun.Centre,gun.Side*sign,gun.Size*2.2)?.Distance??gun.Size*2.2;var next=(at,gun.Centre,gun.Size,gun.Side,room(1),room(-1));
     if(best is null||Math.Min(next.Item5,next.Item6)>Math.Min(best.Value.Right,best.Value.Left)*1.15)best=next;if(Math.Min(best.Value.Right,best.Value.Left)>=gun.Size*2)break;
    }
    if(best is not { } pick){report.Add(new{tuple.Key,Title=title,Shown=shown.Key,Match=shown.Match.ToString(),Skipped="No gun is drawn in the holder's hands."});continue;}
    if(pick.At.Buddy is { } worn)hung.Add(worn);var t=pick.At.TimeMs;var weapon=bodies.AnimationAt(pick.At.Player,t)!.Weapon;var name=$"{report.Count:00}-{weapon}-{tuple.Key[..8]}";
    var views=new BitmapSource?[3];var own=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,pick.At.Player,t,match.PovHorizontalFov));
    // The viewport builds the arms and weapon for the frame it is showing; give it that frame and a few draws before the capture.
    gpu.SetReplayFrame(own);var drawn=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<drawn+5;tries++)await Task.Delay(50);
    views[0]=await Shoot(own,name+"-pov",traced);var pose=GeneralPovWeapon.PoseInfo(own);
    foreach(var (index,sign,room) in new[]{(1,1d,pick.Right),(2,-1d,pick.Left)})
    {
     var far=Math.Min(pick.Size*1.5,room-12);if(far<25)continue;var fov=Math.Clamp(2*Math.Atan(pick.Size*.62/far)*180/Math.PI,12,95);
     views[index]=await Shoot(clip.SeekWorld(t) with{Camera=ThirdPersonAdsVerification.LookAt(pick.Centre+pick.Side*(sign*far)+new Vector3D(0,0,far*.12),pick.Centre,fov),FirstPersonWeapon=false},name+(index==1?"-right":"-left"),traced);
    }
    // The surfaces of this skin the app has no rule for; they are left out of the picture.
    var undrawn=NativeCosmeticMaterials.Unsupported.Where(m=>known.Add(m.Name)).Select(m=>m.Name+": "+m.Reason).ToArray();
    var buddy=PreparedCosmetics.FindBuddy(pick.At.Buddy);rows.Add(new($"{rows.Count+1}. {weapon}: {title}",shown.Match+(made?.LeftOut is {Count:>0} left?" · without "+string.Join(", ",left):"")+(pick.At.Buddy is null?"":" · buddy "+(buddy?.Name??"not prepared")),views));
    report.Add(new{tuple.Key,Title=title,Shown=shown.Key,Match=shown.Match.ToString(),shown.Note,Weapon=weapon,pick.At.Player,pick.At.TimeMs,Buddy=buddy?.Name??pick.At.Buddy,ThirdPerson=bodies.CosmeticForChecks(pick.At.Player,t).Status,LeftOut=made?.LeftOut,Undrawn=undrawn,
     FirstPerson=pose is null?null:new{pose.State,pose.ArmClip,pose.GunClip,pose.GunParts,pose.CosmeticKey,pose.NativeGunClipRoute}});
    if(rows.Count==PerSheet){Sheet(rows,Path.Combine(root,$"sheet-{++sheets:00}.png"));rows.Clear();}
   }
   if(rows.Count>0)Sheet(rows,Path.Combine(root,$"sheet-{++sheets:00}.png"));
   File.WriteAllText(Path.Combine(root,"skins.json"),JsonSerializer.Serialize(new{Skins=report,Failures=library.PreparedFailures,Told=PresentationBindings.SkinsTold(),Gpu=gpu.GpuName,Scope="Fast 960x540 stills of recorded skins at a moment where the holder stands still; clip phase is the app's inference."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{gpu.Stop();viewer.Close();}
 }
 static string Leaf(string path)=>path[(path.LastIndexOf('/')+1)..].Split('.')[0].Replace("_PrimaryAsset","",StringComparison.OrdinalIgnoreCase);
 // For each recorded skin the moments, half a second apart, where a living player has held it for two seconds and walks at most slowly.
 static Dictionary<string,List<Moment>> Moments(MatchData match,RecordedPlayers bodies,CosmeticData cosmetics)
 {
  var found=new Dictionary<string,List<Moment>>(StringComparer.Ordinal);
  for(var p=0;p<match.Players.Count;p++)for(long t=0;t<match.DurationMs;t+=500)
   if(cosmetics.At(p,t) is {AssetTuple:{ } tuple} held&&t>held.EquipStartMs+2000&&t+400<held.EquipEndMs&&(!found.TryGetValue(tuple.Key,out var list)||list.Count<400)&&match.Sample(p,t) is {Alive:true}&&match.RoundAt(t) is not null&&bodies.AnimationAt(p,t) is {IsDead:false,HideEquippable:false} state&&state.Motion.SpeedCmPerSecond<60&&bodies.WeaponActionForChecks(p,t).Clip.Length==0)
   {if(list is null)found[tuple.Key]=list=[];list.Add(new(p,t,PresentationBindings.BuddyKey(held),state.Motion.SpeedCmPerSecond));}
  return found;
 }
 // Middle, length and right-hand side of the gun a player holds, in the world.
 static (Point3D Centre,double Size,Vector3D Side)? Gun(RecordedPlayers bodies,Moment at)
 {
  if(bodies.Sample(at.TimeMs).FirstOrDefault(i=>i.Player==at.Player) is not {GunParts:>0} holder)return null;var a=-holder.Yaw*Math.PI/180;double c=Math.Cos(a),s=Math.Sin(a),along0=1e9,along1=-1e9,side0=1e9,side1=-1e9,z0=1e9,z1=-1e9;
  // Along the player's facing the body-local X axis; the gun points roughly there while it is held.
  foreach(var part in holder.Parts.Skip(holder.BodyParts))for(var k=0;k<part.Vertices.Length;k+=12){double x=part.Vertices[k],y=part.Vertices[k+1],z=part.Vertices[k+2];along0=Math.Min(along0,x);along1=Math.Max(along1,x);side0=Math.Min(side0,y);side1=Math.Max(side1,y);z0=Math.Min(z0,z);z1=Math.Max(z1,z);}
  if(along1<=along0)return null;double mx=(along0+along1)/2,my=(side0+side1)/2,length=Math.Max(along1-along0,Math.Max((side1-side0)*.8,(z1-z0)*1.6));
  var across=along1-along0>=side1-side0?new Vector3D(-s,c,0):new Vector3D(c,s,0);return(new(c*mx-s*my+holder.Root.X,s*mx+c*my+holder.Root.Y,(z0+z1)/2+holder.Root.Z),Math.Max(length,22),across);
 }
 static void Sheet(IReadOnlyList<Row> rows,string file)
 {
  const int tw=480,th=270,label=36,pad=8;var width=3*(tw+pad)+pad;var height=rows.Count*(th+label+pad)+pad;var visual=new DrawingVisual();var face=new Typeface("Segoe UI");
  FormattedText Text(string text,double size,byte shade)=>new(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,size,new SolidColorBrush(Color.FromRgb(shade,shade,shade)),1){MaxTextWidth=width-2*pad,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
  using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,27)),null,new Rect(0,0,width,height));
   for(var i=0;i<rows.Count;i++)
   {
    var y=pad+i*(th+label+pad);dc.DrawText(Text(rows[i].Title,14,255),new Point(pad,y));dc.DrawText(Text(rows[i].Detail,11,170),new Point(pad,y+18));
    for(var k=0;k<3;k++)if(rows[i].Views[k] is { } view)dc.DrawImage(view,new Rect(pad+k*(tw+pad),y+label,tw,th));
   }
  }
  var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);target.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));NativeStage.WriteAtomicFile(file,encoder.Save);
 }
}
