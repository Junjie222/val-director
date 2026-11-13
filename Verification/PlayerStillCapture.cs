using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Stills of one recorded player, seen from the front and a little to the side, for looking at how the body holds and fires a weapon,
// and the player's own first-person view at the same time (-pov), for looking at the arms and the weapon.
// Offscreen GPU on a real replay, Fast 960x540. It saves frames and what the body and first-person layers report at each time; it judges nothing.
// --capture-player <replay.vrf> <new-dir> <player index> <ms[,ms...]>
static class PlayerStillCapture
{
 internal static async Task RunAsync(string replay,string root,int player,long[] times)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var bodies=RecordedPlayers.LoadBundled();
  if(player<0||player>=match.Players.Count||times.Length is <1 or >24)throw new InvalidDataException("Give a player index of this match and 1 to 24 times.");
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(clip.SeekWorld(times[0]));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  try
  {
   RenderSettings.Quality=0;var plain=new CompositionSettings{AdaptiveSampling=false};var stills=new List<object>();
   foreach(var t in times)
   {
    if(match.Sample(player,t) is not {Alive:true} at||bodies.AnimationAt(player,t) is not {IsDead:false} state){stills.Add(new{TimeMs=t,Skipped="The player is not alive at this time."});continue;}
    var yaw=at.ViewYawDeg*Math.PI/180;var centre=at.NativeRootCm;
    // The most open of five directions around the player's front.
    var (reach,d)=new[]{40d,-40,75,-75,15}.Select(side=>{var a=-yaw+side*Math.PI/180;var dir=new Vector3D(Math.Cos(a),Math.Sin(a),0);return(WorldRays.Current!.Hit(centre+new Vector3D(0,0,40),dir,400)?.Distance??400,dir);}).OrderByDescending(x=>x.Item1).First();
    if(reach<90){stills.Add(new{TimeMs=t,Skipped="No room in front of the player for a camera."});continue;}
    var camera=ThirdPersonAdsVerification.LookAt(centre+d*Math.Min(270,reach-30)+new Vector3D(0,0,55),centre+new Vector3D(0,0,30),60);
    var frame=clip.SeekWorld(t) with{Camera=camera,FirstPersonWeapon=false};var name=$"p{player}-{state.Weapon}-{t}";
    // The first render at a new replay time settles the frame's exposure; the second is saved.
    await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var pixels=await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var bitmap=BitmapSource.Create(960,540,96,96,PixelFormats.Bgra32,null,pixels,960*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);
    var fire=bodies.FireLayersForChecks(player,t);var action=bodies.WeaponActionForChecks(player,t);
    var own=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,player,t,match.PovHorizontalFov));
    // The viewport builds the arms and weapon for the frame it is showing; give it that frame and a few draws before the capture.
    gpu.SetReplayFrame(own);var drawn=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<drawn+5;tries++)await Task.Delay(50);
    await gpu.CaptureExportFrameAsync(own,960,540,CancellationToken.None,own.FirstPersonWeapon,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var ownPixels=await gpu.CaptureExportFrameAsync(own,960,540,CancellationToken.None,own.FirstPersonWeapon,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    var ownBitmap=BitmapSource.Create(960,540,96,96,PixelFormats.Bgra32,null,ownPixels,960*4);var ownEncoder=new PngBitmapEncoder();ownEncoder.Frames.Add(BitmapFrame.Create(ownBitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+"-pov.png"),ownEncoder.Save);
    var pose=GeneralPovWeapon.PoseInfo(own);
    stills.Add(new{Name=name,TimeMs=t,Agent=match.Players[player].AgentName,state.Weapon,FireClip=fire.Clip,FireLayers=fire.Count,ActionClip=action.Clip,ActionWeight=action.Weight,
     FirstPerson=pose is null?null:new{pose.Weapon,pose.State,pose.ArmClip,pose.GunClip,pose.ArmParts,pose.GunParts,Drawn=own.FirstPersonWeapon}});
   }
   File.WriteAllText(Path.Combine(root,"stills.json"),JsonSerializer.Serialize(new{Player=player,Stills=stills,Gpu=gpu.GpuName,Scope="Fast 960x540 stills of one recorded player; which clip plays, its phase and blends are the app's inference."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{gpu.Stop();viewer.Close();}
 }
}
