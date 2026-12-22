using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Outside player cameras and clip plans, without a replay, a GPU or a window.
static class PlayerViewVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Player view check failed: "+name);passed.Add(name);}
  static double Far(CameraPose a,CameraPose b)=>(new Point3D(a.X,a.Y,a.Z)-new Point3D(b.X,b.Y,b.Z)).Length;
  static bool Throws(Action a){try{a();return false;}catch(InvalidDataException){return true;}}
  var follow=PlayerViewOffsets.Follow;var wide=PlayerViewOffsets.Wide;const long end=20_000;
  // Standing still, facing +Y.
  CameraPose Still(long t)=>new(1000,2000,300,0,0,0,103);var camera=new PlayerViewCamera();
  var behind=camera.Pose("still",PlayerView.Follow,follow,5000,90,end,Still,null);
  Check(behind.Y<2000-250&&Math.Abs(behind.X-1050)<1&&behind.Z>300&&behind.Fov==90&&behind.Roll==0,"Follow stands behind, above and to the right of the player");
  Check(Math.Abs(behind.Yaw)<5&&Math.Abs(behind.Pitch)<5,"Follow looks where the player aims");
  var front=camera.Pose("still",PlayerView.Follow,follow with{AngleDeg=180},5000,90,end,Still,null);Check(front.Y>2250&&Math.Abs(CameraMath.Wrap(front.Yaw-180))<12,"turned half way round it looks back at the player");
  var up=camera.Pose("up",PlayerView.Follow,follow,5000,90,end,t=>Still(t) with{Pitch=40},null);Check(up.Pitch>25,"Follow looks up with the player");
  // Turning on the spot: Follow swings round, Wide stays.
  CameraPose Turning(long t)=>Still(t) with{Yaw=CameraMath.Wrap(t*.09)};
  var wideA=camera.Pose("turn",PlayerView.Wide,wide,4000,90,end,Turning,null);var wideB=camera.Pose("turn",PlayerView.Wide,wide,9000,90,end,Turning,null);Check(Far(wideA,wideB)<1e-6&&Math.Abs(CameraMath.Wrap(wideA.Yaw-wideB.Yaw))<1e-9,"Wide does not turn with the player");
  Check(Far(camera.Pose("turn",PlayerView.Follow,follow,4000,90,end,Turning,null),camera.Pose("turn",PlayerView.Follow,follow,6000,90,end,Turning,null))>400,"Follow turns with the player");
  Check(Math.Abs(CameraMath.Wrap(camera.Pose("turn",PlayerView.Follow,follow with{SideCm=0},6000,90,end,Turning,null).Yaw-Turning(6000).Yaw))<.5,"a steady turn is followed without lagging behind it");
  // A sharp flick is smoothed, and no single millisecond moves the camera far.
  CameraPose Flick(long t)=>Still(t) with{Yaw=t<6000?0:t<6060?(t-6000)*1.5:90};var previous=camera.Pose("flick",PlayerView.Follow,follow,5400,90,end,Flick,null);var step=0d;
  for(var t=5401d;t<6700;t++){var next=camera.Pose("flick",PlayerView.Follow,follow,t,90,end,Flick,null);step=Math.Max(step,Far(previous,next));previous=next;}
  Check(step is >.2 and <4,$"a flick swings the camera smoothly ({step:0.00} cm in the fastest millisecond)");
  // A respawn is a cut: nothing in between, and each side only knows its own movement.
  CameraPose Respawn(long t)=>t<8000?Still(t):Still(t) with{X=9000,Yaw=180};
  var last=camera.Pose("respawn",PlayerView.Follow,follow,7999,90,end,Respawn,null);var first=camera.Pose("respawn",PlayerView.Follow,follow,8000,90,end,Respawn,null);
  Check(last.X<1100&&first.X>8800&&Far(first,camera.Pose("respawn",PlayerView.Follow,follow,9500,90,end,Respawn,null))<1e-6,"a respawn is a clean cut");
  CameraPose Between(long t)=>t<8009?Still(t):Still(t) with{X=9000};Check(camera.Pose("between",PlayerView.Follow,follow,8008,90,end,Between,null).X<1100&&camera.Pose("between",PlayerView.Follow,follow,8009,90,end,Between,null).X>8800,"a cut between two steps falls on the recorded moment");
  // Walking backwards into a wall: the camera is in front of it at every moment and gets there without a jump.
  static MeshGeometry3D Wall(double y){var m=new MeshGeometry3D{Positions=[new(-5000,y,-5000),new(5000,y,-5000),new(5000,y,5000),new(-5000,y,5000)],TriangleIndices=[0,1,2,0,2,3]};m.Freeze();return m;}
  var walls=new WorldRays("check",[Wall(1000)]);CameraPose Retreat(long t)=>Still(t) with{Y=2000-Math.Clamp(t-2000,0,4000)*.22};
  var inFront=true;step=0;previous=camera.Pose("retreat",PlayerView.Follow,follow,1500,90,end,Retreat,walls);
  for(var t=1502d;t<9000;t+=2){var next=camera.Pose("retreat",PlayerView.Follow,follow,t,90,end,Retreat,walls);inFront&=next.Y>1000;step=Math.Max(step,Far(previous,next));previous=next;}
  Check(inFront,"the camera never passes through a wall");Check(step<3,$"it moves in ahead of a wall ({step:0.00} cm in the fastest 2 ms)");
  Check(Far(camera.Pose("retreat",PlayerView.Follow,follow,1500,90,end,Retreat,walls),camera.Pose("retreat",PlayerView.Follow,follow,1500,90,end,Retreat,null))<1e-6,"a wall far away changes nothing");
  // A doorway passed at running speed: a narrow post behind the player for a moment.
  var post=new MeshGeometry3D{Positions=[new(1000,1850,-5000),new(1080,1850,-5000),new(1080,1850,5000),new(1000,1850,5000)],TriangleIndices=[0,1,2,0,2,3]};post.Freeze();var posts=new WorldRays("post",[post]);
  CameraPose Strafe(long t)=>Still(t) with{X=t*.6-2000};step=0;previous=camera.Pose("post",PlayerView.Follow,follow,3500,90,end,Strafe,posts);for(var t=3501d;t<7000;t++){var next=camera.Pose("post",PlayerView.Follow,follow,t,90,end,Strafe,posts);step=Math.Max(step,Far(previous,next));previous=next;}
  Check(step<2.2,$"something passing between them eases the camera in and out ({step:0.00} cm in the fastest millisecond)");
  // The same moment gives the same camera whatever was asked before.
  var fresh=new PlayerViewCamera();foreach(var t in new[]{6100d,5200,6033.5,6020})Check(fresh.Pose("flick",PlayerView.Follow,follow,t,90,end,Flick,walls)==camera.Pose("flick",PlayerView.Follow,follow,t,90,end,Flick,walls),$"scrubbing to {t} ms gives the played picture");
  Check(camera.Pose("still",PlayerView.Follow,follow,0,90,end,Still,null).Fov==90&&camera.Pose("still",PlayerView.Wide,wide,end,90,end,Still,null).Fov==90,"the first and last moments have a camera");
  // Stored with the project.
  var none=new CinePlayerView();Check(CinePlayerView.Store(none) is null&&CinePlayerView.Store(none.With(PlayerView.Follow)) is {Mode:"follow",Follow:null},"first person is left out of the project; an outside view stores what differs");
  var turned=none.With(PlayerView.Wide).With(PlayerView.Wide,wide with{AngleDeg=90});Check(turned.With(PlayerView.Follow).With(PlayerView.Wide).Offsets(PlayerView.Wide).AngleDeg==90&&turned.With(PlayerView.Wide,wide).Wide is null,"each view keeps its own position");
  var json=System.Text.Json.JsonSerializer.Serialize(turned,CineProjectStore.Options);Check(System.Text.Json.JsonSerializer.Deserialize<CinePlayerView>(json,CineProjectStore.Options)==turned&&!json.Contains("Valid",StringComparison.Ordinal),"a view survives saving");
  Check(Throws(()=>new CinePlayerView{Mode="orbit"}.Validate())&&Throws(()=>none.With(PlayerView.Follow,follow with{DistanceCm=5}).Validate())&&Throws(()=>none.With(PlayerView.Wide,wide with{AngleDeg=double.NaN}).Validate()),"an unknown view or an impossible position is refused");
  // A hidden player someone follows stays in the picture; the others stay out.
  var world=new ReplayFrame(0,Still(0),0,0,false,false,"",FirstPersonWeapon:false,Pov:PovKind.None);Check(world.KeptGuid==-1&&(world with{FollowedGuid=42}).KeptGuid==42&&(world with{Pov=PovKind.CameraOnly,PovCharacterGuid=7,FollowedGuid=42}).KeptGuid==7,"the followed player is kept");

  // Clip plans.
  ClipPick Kill(int who,long t,int round=1,string what="Vandal")=>new(who,"P"+who,t,t,round,what,[t]);
  var plan=ClipPlanner.Build([Kill(1,30_000),Kill(0,10_000),Kill(0,12_500),Kill(0,20_000)],2,1.2,0,60_000);
  Check(plan.Length==3&&plan[0] is {Player:0,StartMs:8000,EndMs:13_700}&&plan[0].KillsMs.SequenceEqual([10_000L,12_500])&&plan[1].StartMs==18_000&&plan[2].Player==1,"kills close together become one clip, in time order");
  Check(plan[0].Name=="01 P0 R1 2 kills"&&plan[2].Name=="03 P1 R1 Vandal","clips are named by order, player, round and what happened");
  Check(ClipPlanner.Build([Kill(0,500),Kill(1,59_900)],2,1.2,0,60_000) is [{StartMs:0},{EndMs:60_000}],"clips stay inside the replay");
  Check(ClipPlanner.Build([Kill(0,10_000)],2,1.2,0,60_000,(p,t)=>(9000,10_300)) is [{StartMs:9000,EndMs:10_300}],"a first person clip ends with the player's life");
  Check(ClipPlanner.Build([Kill(0,10_000),Kill(1,10_100)],2,1.2,0,60_000).Length==2,"two players' kills stay two clips");
  Check(ClipPlanner.FileName("a/b:c*?  d...")=="a b c d"&&ClipPlanner.FileName("///")=="Clip"&&ClipPlanner.FileName(new string('x',200)).Length==80,"file names are safe");
  var slowed=ClipPlanner.SlowKills([10_000,10_200,14_000],0);TimeCurve.Validate(slowed);Check(slowed.Min(p=>p.Speed)<.5&&TimeCurve.SpeedAt(slowed,10_100)<.5&&TimeCurve.SpeedAt(slowed,14_100)<.5&&TimeCurve.SpeedAt(slowed,12_000)==1,"each kill is slowed and real time returns between them");
  return passed;
 }
}
