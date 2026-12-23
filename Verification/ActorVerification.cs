using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actors (Scene objects > Actor, SceneActors.cs): an authored agent body with a held gun standing on the map. Offscreen GPU on a real
// replay: every loaded agent poses with every weapon; the keyed path gives walking, running and strafing; shots add recoil, a flash and
// a tracer; a reload plays its clip; crouch and aim pitch change the pose; the actor is drawn in Fast renders, the tracer and the Lit
// viewport and leaves with MVM_ACTORS_OFF=1. The frames it saves are for looking at; the checks do not judge how natural a pose is.
// --verify-actors-gpu <replay.vrf> <new-dir>
static class ActorVerification
{
 static int Differ(byte[] a,byte[] b){var n=0;for(var i=0;i+3<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 static CameraPose LookAt(Point3D from,Point3D to,double fov)
 {
  var d=to-from;d.Normalize();var pitch=Math.Asin(d.Z)*180/Math.PI;CameraPose? best=null;var score=double.NegativeInfinity;
  foreach(var yaw in new[]{Math.Atan2(d.X,d.Y),Math.Atan2(d.X,-d.Y),Math.Atan2(d.Y,d.X),-Math.Atan2(d.Y,d.X)})foreach(var p in new[]{pitch,-pitch})
  {var pose=new CameraPose(from.X,from.Y,from.Z,yaw*180/Math.PI,p,0,fov);var s=Vector3D.DotProduct(NativeStage.CameraBasis(pose).Forward,d);if(s>score){score=s;best=pose;}}
  return score>.999&&best is not null?best:throw new InvalidDataException("Camera convention changed.");
 }
 static double Top(RecordedPlayers.Instance i)=>i.Parts.Take(i.BodyParts).Max(p=>Enumerable.Range(0,p.Vertices.Length/12).Max(k=>p.Vertices[k*12+2]));
 // Largest distance (cm) any body vertex moved between two poses of the same agent.
 static double Moved(RecordedPlayers.Instance a,RecordedPlayers.Instance b)
 {
  double max=0;for(var p=0;p<a.BodyParts;p++){var u=a.Parts[p].Vertices;var v=b.Parts[p].Vertices;for(var k=0;k+2<u.Length;k+=12){var dx=u[k]-v[k];var dy=u[k+1]-v[k+1];var dz=u[k+2]-v[k+2];max=Math.Max(max,Math.Sqrt(dx*dx+dy*dy+dz*dz));}}
  return max;
 }
 internal static async Task RunGpuAsync(string replay,string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_ACTORS_OFF",null);
  var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Check(bool ok,string name){if(!ok){File.WriteAllText(System.IO.Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));throw new InvalidDataException(name);}checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var bodies=RecordedPlayers.LoadBundled();
  // A spot a recorded player stood on: the recording player's own place early in the match, seen from 3 m away at a three-quarter angle.
  var recorder=Math.Clamp(match.RecordingPlayer,0,match.Players.Count-1);long at=0;PlayerSample? stood=null;for(var t=30000L;t<match.DurationMs&&stood is null;t+=5000)if(match.Sample(recorder,t) is {Alive:true} s){stood=s;at=t;}
  if(stood is not { } place)throw new InvalidDataException("The recording player is never observed alive.");
  var feet=new Point3D(place.NativeRootCm.X,place.NativeRootCm.Y,place.NativeRootCm.Z-RecordedSecondActor.CapsuleHalfHeightCm);
  if(WorldRays.Current!.Hit(feet+new Vector3D(0,0,60),new(0,0,-1),400) is { } floor)feet=new(feet.X,feet.Y,feet.Z+60-floor.Distance);
  // Face the most open horizontal direction, so the walk and the camera have room.
  double facing=0,open=0;for(var a=0;a<360;a+=15){var d=new Vector3D(Math.Cos(a*Math.PI/180),Math.Sin(a*Math.PI/180),0);var reach=WorldRays.Current.Hit(feet+new Vector3D(0,0,110),d,3000)?.Distance??3000;if(reach>open){open=reach;facing=a;}}
  var yaw=CameraMath.Wrap(facing);var forward=new Vector3D(Math.Cos(yaw*Math.PI/180),Math.Sin(yaw*Math.PI/180),0);var view=(yaw+35)*Math.PI/180;var away=Math.Min(300,Math.Max(120,open-40));
  var camera=LookAt(feet+new Vector3D(Math.Cos(view)*away,Math.Sin(view)*away,150),feet+new Vector3D(0,0,105),60);
  // A time when no recorded player stands within 6 m of the spot, so the frames show the actor alone.
  long ms=at+20000;for(var t=at+20000;t<match.DurationMs;t+=1000){if(Enumerable.Range(0,match.Players.Count).All(p=>match.Sample(p,t) is not {Alive:true} other||(other.NativeRootCm-place.NativeRootCm).Length>600)){ms=t;break;}}
  stats["TimeMs"]=ms;stats["Feet"]=new[]{feet.X,feet.Y,feet.Z};stats["Yaw"]=yaw;stats["OpenCm"]=open;
  var agents=bodies.ActorAgents;var guns=bodies.ActorWeapons;var agent=agents.Contains(match.Players[recorder].AgentCodename)?match.Players[recorder].AgentCodename:agents[0];
  var actor=new SceneObject{Kind="actor",Name="Actor",Actor=new(){Agent=agent,Weapon="AK"},X=feet.X,Y=feet.Y,Z=feet.Z,Yaw=yaw};var id=actor.Id;
  string Key(string f)=>ObjectKeyCatalog.Id(id,f);
  SceneKeyAnimation Route(double speed,double facingYaw)
  {
   var half=(long)Math.Round(150/speed*1000);var a=feet-forward*150;var b=feet+forward*150;SceneKey K(long t,double v)=>new(){TimeMs=t,Value=[v],Ease=SceneKeyEase.Linear};
   return new([new SceneKeyTrack{Property=Key("x"),Keys=[K(ms-half,a.X),K(ms+half,b.X)]},new SceneKeyTrack{Property=Key("y"),Keys=[K(ms-half,a.Y),K(ms+half,b.Y)]},new SceneKeyTrack{Property=Key("yaw"),Keys=[K(ms-half,facingYaw),K(ms+half,facingYaw)]}]);
  }
  var none=SceneKeyAnimation.Empty;var plain=new CompositionSettings{AdaptiveSampling=false};CompositionSettings With(SceneObject o)=>plain with{Objects=[o]};
  RecordedPlayers.ActorPose Pose(SceneObject o,SceneKeyAnimation keys,long t){var (shown,travel,_)=SceneActors.Evaluate(keys,keys.Sample(With(o),t).Objects![0],t);return bodies.Actor(0,shown,t,travel)??throw new InvalidDataException("No pose for "+o.Actor!.Agent+".");}
  // ---- model: validation, keys, every agent with every weapon
  SceneObjects.Validate([actor]);var json=JsonSerializer.Serialize(new[]{actor with{Actor=actor.Actor with{Shots=[100,200],Actions=[new(500,ActorSettings.Reload)]}}});var back=JsonSerializer.Deserialize<SceneObject[]>(json)!;SceneObjects.Validate(back);
  Check(back[0].Actor is {Agent:var ba,Weapon:"AK",Shots:{Count:2},Actions:{Count:1}}&&ba==agent,"An actor is saved and read back with its agent, weapon, shots and actions");
  bool Refused(SceneObject o){try{SceneObjects.Validate([o]);return false;}catch(InvalidDataException){return true;}}
  Check(Refused(actor with{Actor=null})&&Refused(actor with{Kind="prop",Asset="native:x"})&&Refused(actor with{Attachment="root",Player=0})&&Refused(actor with{Actor=actor.Actor with{Shots=[200,100]}})&&Refused(actor with{Actor=actor.Actor with{AimPitch=120}})&&Refused(actor with{Actor=actor.Actor with{Actions=[new(5,"dance")]}}),"Malformed actors are refused: no settings, settings on another kind, attached to a player, unordered shots, an aim past ±89°, an unknown action");
  Check(SceneKeyCatalog.Find(Key("actor-pitch")) is {Min:-89,Max:89}&&SceneKeyCatalog.Find(Key("actor-crouch")) is {Min:0,Max:1}&&SceneKeyCatalog.Find(Key("x")) is not null,"Position, yaw, aim pitch and crouch are keyable");
  var combos=0;var armed=0;
  foreach(var a in agents)foreach(var w in guns)
  {
   var pose=Pose(actor with{Actor=new(){Agent=a,Weapon=w}},none,ms).Instance;combos++;if(pose.GunParts>0)armed++;
   if(pose.BodyParts==0||pose.Parts.Any(p=>p.Vertices.Any(v=>!float.IsFinite(v)))||Top(pose) is <100 or >300)throw new InvalidDataException($"{a} with {w} does not pose.");
  }
  stats["Agents"]=agents.Count;stats["Weapons"]=guns.Count;stats["Combinations"]=combos;
  Check(agents.Count>0&&guns.Count>0&&armed==combos,$"Every loaded agent ({agents.Count}) stands with every weapon ({guns.Count}) in hand");
  var idle=Pose(actor,none,ms);Check(idle.Instance.Root==feet&&idle.Instance.Yaw==-yaw&&RecordedPlayers.IsActor(idle.Instance)&&idle.Muzzle is { } tip&&(tip-feet).Length is >60 and <260&&Vector3D.DotProduct(tip-feet,forward)>10,"The actor stands on its point facing its yaw, the gun's barrel ahead of it");
  // ---- motion from the keyed path
  var walkKeys=Route(240,yaw);var runKeys=Route(540,yaw);var strafeKeys=Route(240,CameraMath.Wrap(yaw+90));
  SceneActors.Motion Motion(SceneKeyAnimation keys,long t)=>SceneActors.MotionAt(keys,keys.Sample(With(actor),t).Objects![0],t);
  var mw=Motion(walkKeys,ms);var mr=Motion(runKeys,ms);var mstrafe=Motion(strafeKeys,ms);var before=Motion(walkKeys,ms-5000);var after=Motion(walkKeys,ms+5000);
  stats["WalkSpeed"]=mw.Speed;stats["RunSpeed"]=mr.Speed;stats["WalkDirection"]=mw.Direction;stats["StrafeDirection"]=mstrafe.Direction;stats["WalkCyclesMid"]=mw.Cycles;stats["WalkCyclesEnd"]=after.Cycles;
  Check(Math.Abs(mw.Speed-240)<3&&Math.Abs(mr.Speed-540)<6&&Math.Abs(mw.Direction)<1&&Math.Abs(Math.Abs(mstrafe.Direction)-90)<1,"The keyed path gives the speed and the travel direction against the facing (forward, and sideways when turned 90°)");
  Check(before is {Speed:0,Cycles:0}&&after.Speed==0&&Math.Abs(after.Cycles-300/BodyMotion.Stride(240,0))<.05&&mw.Cycles>0&&mw.Cycles<after.Cycles&&Motion(none,ms)==default,"Strides add up along the path and stop with it; an actor without position keys stands still");
  var walk=Pose(actor,walkKeys,ms);var walkLater=Pose(actor,walkKeys,ms+200);var run=Pose(actor,runKeys,ms);
  stats["WalkPoseCm"]=Moved(idle.Instance,walk.Instance);stats["WalkStrideCm"]=Moved(walk.Instance,walkLater.Instance);stats["RunPoseCm"]=Moved(walk.Instance,run.Instance);
  Check(Moved(idle.Instance,walk.Instance)>8&&Moved(walk.Instance,walkLater.Instance)>8&&Moved(walk.Instance,run.Instance)>4&&(walk.Instance.Root-feet).Length<1&&walk.Instance.Pose.StartsWith("walk",StringComparison.Ordinal)&&run.Instance.Pose.StartsWith("walk/run",StringComparison.Ordinal),"Walking and running pose the legs, and the stride advances with time");
  // ---- shots, reload, equip, crouch, aim
  var shooter=actor with{Actor=actor.Actor with{Shots=[ms-25]}};var shot=Pose(shooter,none,ms);var burst=SceneActors.WithShots(null,ms,5,SceneActors.ShotIntervalMs("AK"));
  stats["RecoilCm"]=Moved(idle.Instance,shot.Instance);Check(Moved(idle.Instance,shot.Instance)>.3&&Moved(Pose(actor,none,ms-100).Instance,Pose(shooter,none,ms-100).Instance)==0&&Moved(Pose(actor,none,ms+4000).Instance,Pose(shooter,none,ms+4000).Instance)<.01,"A shot kicks the upper body for a moment: nothing before it, settled after it");
  Check(burst.Length==5&&burst[0]==ms&&burst[4]==ms+4*103&&SceneActors.WithShots(burst,ms,5,103).Length==5&&SceneActors.WithAction([new(ms,ActorSettings.Reload)],ms,ActorSettings.Equip) is [{Kind:ActorSettings.Equip}],"A burst is spaced at the weapon's fire rate; adding the same moment twice keeps one");
  var reloadSeconds=bodies.ActorActionSeconds("AK",ActorSettings.Reload);var reloader=actor with{Actor=actor.Actor with{Actions=[new(ms-(long)(reloadSeconds*500),ActorSettings.Reload)]}};var reload=Pose(reloader,none,ms);
  stats["ReloadSeconds"]=reloadSeconds;stats["ReloadPoseCm"]=Moved(idle.Instance,reload.Instance);
  Check(reloadSeconds>.5&&Moved(idle.Instance,reload.Instance)>4&&reload.Instance.Pose.Contains("Reload (authored)",StringComparison.Ordinal)&&Moved(Pose(actor,none,ms+(long)(reloadSeconds*1000)).Instance,Pose(reloader,none,ms+(long)(reloadSeconds*1000)).Instance)<.01,"A reload plays the weapon's own clip for its length, then the hold returns");
  var equipSeconds=bodies.ActorActionSeconds("AK",ActorSettings.Equip);var equip=Pose(actor with{Actor=actor.Actor with{Actions=[new(ms-(long)(equipSeconds*400),ActorSettings.Equip)]}},none,ms);
  stats["EquipSeconds"]=equipSeconds;Check(equipSeconds>.2&&Moved(idle.Instance,equip.Instance)>2&&equip.Instance.Pose.Contains("Equip (authored)",StringComparison.Ordinal),"An equip plays the weapon's draw");
  var crouched=Pose(actor with{Actor=actor.Actor with{Crouch=1}},none,ms);var up=Pose(actor with{Actor=actor.Actor with{AimPitch=45}},none,ms);var down=Pose(actor with{Actor=actor.Actor with{AimPitch=-45}},none,ms);
  stats["StandTopCm"]=Top(idle.Instance);stats["CrouchTopCm"]=Top(crouched.Instance);stats["AimUpMuzzleZ"]=up.Muzzle!.Value.Z-feet.Z;stats["AimDownMuzzleZ"]=down.Muzzle!.Value.Z-feet.Z;
  Check(Top(crouched.Instance)<Top(idle.Instance)-25&&crouched.Instance.Root==feet,"Crouch lowers the body while the feet stay on the point");
  Check(up.Muzzle.Value.Z>idle.Muzzle!.Value.Z+8&&down.Muzzle.Value.Z<idle.Muzzle.Value.Z-8&&up.Aim.Z>.69&&down.Aim.Z< -.69,"Aim pitch tilts the upper body and the gun up and down");
  // ---- death, the dropped gun, jump, aim down sights, skins, the event list
  var deaths=bodies.ActorDeaths;var dieAt=ms-2500;SceneObject Dying(string clip,long when)=>actor with{Actor=actor.Actor with{Actions=[new(when,ActorSettings.Death,clip)]}};
  double GunTop(RecordedPlayers.Instance i)=>i.Parts.Skip(i.BodyParts).Max(p=>Enumerable.Range(0,p.Vertices.Length/12).Max(k=>p.Vertices[k*12+2]));double GunLow(RecordedPlayers.Instance i)=>i.Parts.Skip(i.BodyParts).Min(p=>Enumerable.Range(0,p.Vertices.Length/12).Min(k=>p.Vertices[k*12+2]));
  var dead=Pose(Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,ms);var dyingNow=Pose(Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,dieAt);var falling=Pose(Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,dieAt+300);
  stats["Deaths"]=deaths.Count;stats["DeadTopCm"]=Top(dead.Instance);stats["DeadGunTopCm"]=GunTop(dead.Instance);stats["DeadGunLowCm"]=GunLow(dead.Instance);stats["FallingGunTopCm"]=GunTop(falling.Instance);stats["HeldGunTopCm"]=GunTop(idle.Instance);
  Check(deaths.Count>=20&&deaths.Contains(RecordedPlayers.ActorDefaultDeath)&&deaths.All(d=>!d.Contains("InAir",StringComparison.Ordinal))&&SceneActors.DeathName("TP_Core_Death_Head_Front_SM")=="Head, from front, light","The standing death animations are offered by what they show");
  Check(dead.Instance.IsDead&&dead.Instance.DeathAgeMs==2500&&Top(dead.Instance)<Top(idle.Instance)-90&&dead.Instance.Pose.Contains("authored death",StringComparison.Ordinal)&&dead.Muzzle is null&&Moved(Pose(actor,none,dieAt-1).Instance,Pose(Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,dieAt-1).Instance)==0,"A death lays the body down; before it the actor is untouched");
  Check(Math.Abs(GunTop(dyingNow.Instance)-GunTop(Pose(actor,none,dieAt).Instance))<.5&&GunTop(falling.Instance)<GunTop(dyingNow.Instance)-20&&GunTop(dead.Instance)<30&&GunLow(dead.Instance)>-12,"The gun leaves the hand at the death, falls and comes to rest on the floor");
  Environment.SetEnvironmentVariable("MVM_ACTOR_GUN_DROP_OFF","1");var heldDead=Pose(Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,ms);Environment.SetEnvironmentVariable("MVM_ACTOR_GUN_DROP_OFF",null);
  Check(Moved(heldDead.Instance,dead.Instance)==0&&Math.Abs(GunTop(heldDead.Instance)-GunTop(dead.Instance))>.01,"MVM_ACTOR_GUN_DROP_OFF=1 keeps the gun in the dead hand; the body is the same");
  // A path keyed past the death does not move the body: it stays where it died.
  var walkDead=Pose(Dying(RecordedPlayers.ActorDefaultDeath,ms-300),walkKeys,ms+400);var whereDied=walkKeys.Sample(With(actor),ms-300).Objects![0];
  Check(Math.Abs(walkDead.Instance.Root.X-whereDied.X)<12&&Math.Abs(walkDead.Instance.Root.Y-whereDied.Y)<12&&(walkDead.Instance.Root-feet).Length>40,"An actor that dies while walking stays where it fell");
  double lowest=double.MaxValue,highest=0;foreach(var a in agents)foreach(var d in deaths){var p=Pose((actor with{Actor=new(){Agent=a,Weapon="AK",Actions=[new(dieAt,ActorSettings.Death,d)]}}),none,ms).Instance;if(!p.IsDead||p.Parts.Any(q=>q.Vertices.Any(v=>!float.IsFinite(v))))throw new InvalidDataException($"{a} does not die with {d}.");var top=Top(p);lowest=Math.Min(lowest,top);highest=Math.Max(highest,top);}
  stats["DeadTopLowestCm"]=lowest;stats["DeadTopHighestCm"]=highest;Check(highest<Top(idle.Instance)-40,$"Every agent falls with every death ({agents.Count} × {deaths.Count})");
  Check(Refused(actor with{Actor=actor.Actor with{Actions=[new(5,ActorSettings.Death,"A"),new(9,ActorSettings.Death,"B")]}})&&Refused(actor with{Actor=actor.Actor with{Actions=[new(5,ActorSettings.Death)]}})&&Refused(actor with{Actor=actor.Actor with{Actions=[new(5,ActorSettings.Jump,"A")]}})&&Refused(actor with{Actor=actor.Actor with{Ads=2}})&&SceneActors.WithAction([new(5,ActorSettings.Death,"A"),new(9,ActorSettings.Jump)],20,ActorSettings.Death,"B") is [{Kind:ActorSettings.Jump},{Kind:ActorSettings.Death,Clip:"B",TimeMs:20}],"One death per actor: a second is refused in a file and replaces the first in the Studio");
  var jumper=actor with{Actor=actor.Actor with{Actions=[new(ms-360,ActorSettings.Jump)]}};var apex=Pose(jumper,none,ms);var rising=Pose(jumper,none,ms-260);var landing=Pose(jumper,none,ms+460);var landed=Pose(jumper,none,ms+2500);
  stats["JumpApexCm"]=apex.Instance.Root.Z-feet.Z;stats["JumpPoseCm"]=Moved(idle.Instance,apex.Instance);
  Check(Math.Abs(apex.Instance.Root.Z-feet.Z-SceneActors.JumpApexCm)<.5&&rising.Instance.Root.Z>feet.Z+20&&rising.Instance.Root.Z<apex.Instance.Root.Z&&rising.Instance.Pose.StartsWith("jump",StringComparison.Ordinal)&&Moved(idle.Instance,apex.Instance)>5,"A jump lifts the actor to its apex and poses it in the air");
  Check(landing.Instance.Root==feet&&landing.Instance.Pose.StartsWith("landing",StringComparison.Ordinal)&&landed.Instance.Root==feet&&Moved(Pose(actor,none,ms+2500).Instance,landed.Instance)<.01,"It lands on its point and settles back into the hold");
  var sighted=Pose(actor with{Actor=actor.Actor with{Ads=1}},none,ms);var pistol=actor with{Actor=actor.Actor with{Weapon="Luger"}};stats["AdsPoseCm"]=Moved(idle.Instance,sighted.Instance);
  Check(bodies.ActorHasAds("AK")&&!bodies.ActorHasAds("Luger")&&Moved(idle.Instance,sighted.Instance)>2&&Moved(Pose(pistol,none,ms).Instance,Pose(pistol with{Actor=pistol.Actor! with{Ads=1}},none,ms).Instance)==0&&SceneKeyCatalog.Find(Key("actor-ads")) is {Min:0,Max:1},"Aim down sights raises the gun on weapons that have that hold, leaves the others alone, and is keyable");
  var listed=SceneActors.Events(actor.Actor with{Shots=[..burst,ms+5000],Actions=[new(ms+1000,ActorSettings.Reload),new(ms+9000,ActorSettings.Death,RecordedPlayers.ActorDefaultDeath)]});
  Check(listed.Select(e=>e.Label).SequenceEqual(["Burst × 5","Reload","Shot","Death · Body, from front, light"])&&SceneActors.Without(actor.Actor with{Shots=[..burst,ms+5000]},listed[0]).Shots is [var kept]&&kept==ms+5000,"The performance lists bursts, shots and actions in time order, and one can be removed");
  var skinChoice=CinematicSkinCatalog.All.FirstOrDefault(c=>c.ThirdPerson&&guns.Contains(c.Weapon));stats["ThirdPersonSkins"]=CinematicSkinCatalog.All.Count(c=>c.ThirdPerson);
  if(skinChoice is not null){var skinned=Pose(actor with{Actor=new(){Agent=agent,Weapon=skinChoice.Weapon,Skin=skinChoice.Key}},none,ms).Instance;stats["SkinStatus"]=skinned.CosmeticStatus;Check(skinned.CosmeticStatus=="native carried cosmetic"&&skinned.CosmeticKey==skinChoice.Key&&skinned.GunParts>0,"A weapon skin from the catalog is drawn in the actor's hands");}
  // ---- frames
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  var shotCamera=camera;ReplayFrame Frame(long t)=>clip.SeekWorld(t) with{Camera=shotCamera,FirstPersonWeapon=false};var frame=Frame(ms);
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(System.IO.Path.Combine(root,name+".png"),encoder.Save);}
  try
  {
   RenderSettings.Quality=0;
   async Task<byte[]> Fast(string name,SceneObject? o,SceneKeyAnimation keys,long t,int w=640,int h=360){RenderSettings.SceneKeys=keys;var c=keys.Sample(o is null?plain:With(o),t);c.Validate();var p=await gpu.CaptureExportFrameAsync(Frame(t),w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,SceneObject? o,int w=320,int h=180,int spp=16){RenderSettings.SceneKeys=none;var p=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,false,o is null?plain:With(o)).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,w,h);return p;}
   async Task<byte[]> Lit(string name,SceneObject? o){RenderSettings.SceneKeys=none;RenderSettings.Composition=o is null?plain:With(o);gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);return r.Pixels;}
   var fPlain=await Fast("fast-plain",null,none,ms);var fIdle=await Fast("fast-idle",actor,none,ms);var fShot=await Fast("fast-shot",shooter,none,ms);var fShotBare=await Fast("fast-shot-no-effects",shooter with{Actor=shooter.Actor! with{ShotEffects=false}},none,ms);
   stats["FastActorPixels"]=Differ(fPlain,fIdle);stats["FastShotEffectPixels"]=Differ(fShot,fShotBare);
   Check(Differ(fPlain,fIdle)>=3000,"Fast render: the actor is in the frame");
   Check(Differ(fShot,fShotBare)>=40&&Differ(fShotBare,fIdle)>0,"Fast render: a shot draws its flash and tracer; with Shot effects off only the recoil remains");
   Environment.SetEnvironmentVariable("MVM_ACTORS_OFF","1");var fOff=await Fast("fast-off",actor,none,ms);Environment.SetEnvironmentVariable("MVM_ACTORS_OFF",null);
   Check(fOff.AsSpan().SequenceEqual(fPlain)&&(await Fast("fast-hidden",actor with{Hidden=true},none,ms)).AsSpan().SequenceEqual(fPlain),"MVM_ACTORS_OFF=1 or a hidden actor leaves the frame exactly as it is without one");
   var tPlain=await Traced("traced-plain",null);var tIdle=await Traced("traced-idle",shooter);stats["TracedActorPixels"]=Differ(tPlain,tIdle);Check(Differ(tPlain,tIdle)>=700,"Path tracer: the actor is in the frame");
   var lPlain=await Lit("lit-plain",null);var lIdle=await Lit("lit-idle",actor);stats["LitActorPixels"]=Differ(lPlain,lIdle);Check(Differ(lPlain,lIdle)>=3000,"Lit viewport: the actor is in the frame");
   // Stills to look at: one per behaviour, then other agents and weapons.
   foreach(var (name,o,keys,t) in new (string,SceneObject,SceneKeyAnimation,long)[]{("idle",actor,none,ms),("walk",actor,walkKeys,ms),("walk-later",actor,walkKeys,ms+200),("run",actor,runKeys,ms),("strafe",actor,strafeKeys,ms),("shot",shooter,none,ms),("reload",reloader,none,ms),("crouch",actor with{Actor=actor.Actor with{Crouch=1}},none,ms),("death-falling",Dying(RecordedPlayers.ActorDefaultDeath,ms-350),none,ms),("death",Dying(RecordedPlayers.ActorDefaultDeath,dieAt),none,ms),("death-headshot",Dying("TP_Core_Death_Head_Front_LG",dieAt),none,ms),("death-from-behind",Dying("TP_Core_Death_Body_Back_SM",dieAt),none,ms),("death-leg",Dying("TP_Core_Death_Leg_Left_LG",dieAt),none,ms),("jump",jumper,none,ms),("jump-running",jumper,runKeys,ms),("ads",actor with{Actor=actor.Actor with{Ads=1}},none,ms),("ads-crouch",actor with{Actor=actor.Actor with{Ads=1,Crouch=1}},none,ms),("aim-up",actor with{Actor=actor.Actor with{AimPitch=45}},none,ms)})
    await Fast("look-"+name,o,keys,t,960,540);
   // The deaths again from above and further back, where the fallen body and the dropped gun are both in view.
   shotCamera=LookAt(feet+new Vector3D(Math.Cos(view)*260,Math.Sin(view)*260,360),feet+new Vector3D(0,0,20),75);
   foreach(var (name,o,t) in new (string,SceneObject,long)[]{("falling",Dying(RecordedPlayers.ActorDefaultDeath,ms-350),ms),("body-front",Dying(RecordedPlayers.ActorDefaultDeath,dieAt),ms),("head-front",Dying("TP_Core_Death_Head_Front_LG",dieAt),ms),("body-behind",Dying("TP_Core_Death_Body_Back_SM",dieAt),ms),("leg-left",Dying("TP_Core_Death_Leg_Left_LG",dieAt),ms),("headshot",Dying("TP_Core_Death_Headshot01",dieAt),ms)})
    await Fast("wide-death-"+name,o,none,t,960,540);
   shotCamera=camera;
   var others=agents.Where(a=>a!=agent).Take(3).ToArray();var held=new[]{"Luger","Boltsniper","MP5"}.Where(guns.Contains).ToArray();
   for(var i=0;i<others.Length;i++)await Fast("look-agent-"+others[i],actor with{Actor=new(){Agent=others[i],Weapon=held.Length>0?held[i%held.Length]:"AK"}},none,ms,960,540);
   // A reload in ten steps, then every weapon as it is held and a third of the way through its reload.
   for(var i=0;i<10;i++)await Fast("reload-"+i,actor with{Actor=actor.Actor with{Actions=[new(ms-(long)(reloadSeconds*100*i)-30,ActorSettings.Reload)]}},none,ms,960,540);
   foreach(var gun in guns){var seconds=bodies.ActorActionSeconds(gun,ActorSettings.Reload);await Fast("hold-"+gun,actor with{Actor=actor.Actor with{Weapon=gun}},none,ms,960,540);if(seconds>0)await Fast("hold-"+gun+"-reload",actor with{Actor=actor.Actor with{Weapon=gun,Actions=[new(ms-(long)(seconds*350),ActorSettings.Reload)]}},none,ms,960,540);}
   // The hands on every gun from close by, from both sides, and two other agents' hands on the rifles.
   {
    var hands=feet+forward*45+new Vector3D(0,0,146);
    async Task Grip(string name,SceneObject o,double turn){var from=(yaw+turn)*Math.PI/180;shotCamera=LookAt(hands+new Vector3D(Math.Cos(from)*115,Math.Sin(from)*115,10),hands,45);await Fast(name,o,none,ms,1280,720);}
    foreach(var gun in guns){hands=feet+forward*45+new Vector3D(0,0,gun is "HMG" or "LMG"?108:gun=="Slim"?126:146);var holding=actor with{Actor=actor.Actor with{Weapon=gun}};await Grip($"grip-{gun}-a",holding,75);await Grip($"grip-{gun}-b",holding,-75);}
    hands=feet+forward*45+new Vector3D(0,0,146);foreach(var other in others.Take(2))foreach(var gun in new[]{"AK","Carbine"}.Where(guns.Contains))await Grip($"grip-{gun}-{other}",actor with{Actor=new(){Agent=other,Weapon=gun}},75);
    shotCamera=camera;
   }
   // The guns that work an action after each shot (pump, bolt, lever), a moment and a while after one.
   foreach(var gun in new[]{"PumpShotgun","Boltsniper","Leversniper","DoubleSniper"}.Where(guns.Contains))foreach(var since in new[]{120,320,600})await Fast($"fire-{gun}-{since}",actor with{Actor=actor.Actor with{Weapon=gun,Shots=[ms-since]}},none,ms,960,540);
   // Preset animations partway through: each must move the body, and the ones that put the gun away must leave none drawn.
   SceneObject Playing(string weapon,string key,double part=.45)=>actor with{Actor=actor.Actor with{Weapon=weapon,Actions=[new(ms-(long)(bodies.ActorPresetSeconds(weapon,key)*1000*part),ActorSettings.Play,key)]}};
   var presets=bodies.ActorPresets("AK");stats["Presets"]=presets.Count;
   Check(presets.Count>=10&&presets.All(p=>bodies.ActorPresetSeconds("AK",p.Key)>0)&&bodies.ActorPresetSeconds("AK","knife-1")==0,"Preset animations are offered for the weapon that can play them");
   foreach(var preset in presets){var posed=Pose(Playing("AK",preset.Key),none,ms);Check(Moved(idle.Instance,posed.Instance)>.5&&(posed.Instance.GunParts==0)==preset.HideWeapon,"Preset moves the body: "+preset.Label);}
   SceneObjects.Validate([Playing("AK","flinch-body-front")]);
   foreach(var key in new[]{"flinch-body-front","flinch-head-back","flinch-leg-left","equip-fast","orb","dart","throw-1","throw-2","defuse"})if(presets.Any(p=>p.Key==key))await Fast("preset-"+key,Playing("AK",key),none,ms,960,540);
   if(guns.Contains("Melee")&&bodies.ActorPresetSeconds("Melee","knife-1")>0)for(var n=1;n<=4;n++)await Fast("preset-knife-"+n,Playing("Melee","knife-"+n),none,ms,960,540);
   await Traced("look-traced-shot",shooter,640,360,48);
   File.WriteAllText(System.IO.Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(System.IO.Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,TimeMs=ms,Camera=camera,Agent=agent,Checks=checks,Stats=stats,Gpu=gpu.GpuName,Scope="One replay; Fast 640x360 (960x540 stills), path tracer 320x180 at 16 samples, Lit viewport at the window size. Poses are the inferred Core graph the recorded players use; the checks measure that controls act, not that a pose matches the game."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{RenderSettings.SceneKeys=none;gpu.Stop();viewer.Close();}
 }
 // --verify-actors-studio <new-dir>: the Studio's own controls on the bundled replay. Add an actor, change its agent and weapon, set
 // shots, a burst and a reload at the playhead, clear them, key a walk, aim it, save and reopen, delete.
 internal static async Task RunStudioAsync(string root)
 {
  root=System.IO.Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_ACTORS_OFF",null);
  var checks=new List<string>();var stats=new Dictionary<string,object>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var store=new CineProjectStore(System.IO.Path.Combine(root,"projects"),System.IO.Path.Combine(root,"recent.json"));Keybinds.StorageFolder=System.IO.Path.Combine(root,"keys");LookPresets.Folder=System.IO.Path.Combine(root,"presets");
  RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.OutputFolder=System.IO.Path.Combine(root,"renders");
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Actors",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("GPU studio not ready");
   async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(200);}
   void Save(string name,byte[] pixels,int width,int height){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(System.IO.Path.Combine(root,name+".png"),encoder.Save);}
   const long t0=462000;w.SelectTab(0);w.SeekTo(t0);await Settle();var panel=w.ObjectPanel;var said="";panel.Message+=m=>said=m;
   T? Named<T>(string name) where T:FrameworkElement=>Props.Logical(panel).OfType<T>().FirstOrDefault(x=>x.Name==name);
   void Click(string name)=>(Named<System.Windows.Controls.Button>(name)??throw new InvalidDataException(name+" is missing.")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   SceneObject? Actor()=>RenderSettings.Composition.Objects?.SingleOrDefault(x=>x.Kind=="actor");
   var empty=await w.Gpu.CaptureGpuPixelsAsync();Click("ObjectAddActor");await Settle();var o=Actor()!;
   Check(o is {Actor:{Weapon:"AK",ShotEffects:true}}&&panel.SelectedId==o.Id&&o.Name.EndsWith(" actor",StringComparison.Ordinal)&&RecordedPlayers.LoadBundled().ActorAgents.Contains(o.Actor.Agent),"The Actor button stands an agent with a Vandal in front of the camera, selected in the Outliner");
   var shown=await w.Gpu.CaptureGpuPixelsAsync();Save("studio-actor",shown.Pixels,shown.Width,shown.Height);stats["ViewportActorPixels"]=Differ(empty.Pixels,shown.Pixels);Check(Differ(empty.Pixels,shown.Pixels)>=3000,"The actor shows in the viewport");
   Check(new[]{"ActorWalkToView","ActorRunToView","ActorAimAtView","ActorShoot","ActorBurst","ActorReload","ActorEquip","ActorClearAfter","ActorClearAll","ActorJump","ActorDie","ActorRemoveEvent"}.All(n=>Named<System.Windows.Controls.Button>(n) is not null)&&Named<System.Windows.Controls.ComboBox>("ActorDeathKind") is {Items.Count:>=20}&&Named<System.Windows.Controls.ListBox>("ActorEventList") is not null&&Named<ValueField>("Object_actor_ads") is not null&&Named<System.Windows.Controls.ComboBox>("ActorAgent") is not null&&Named<System.Windows.Controls.ComboBox>("ActorWeapon") is not null&&Named<ValueField>("Object_actor_pitch") is not null&&Named<ValueField>("Object_actor_crouch") is not null&&Named<ValueField>("Object_yaw") is not null&&Named<ValueField>("Object_roll") is null&&Named<System.Windows.Controls.CheckBox>("ActorShotEffects") is not null,"Its rows: agent, weapon, position, yaw, aim pitch, crouch, the move and aim helpers, shoot, burst, reload, equip, clear, shot effects");
   // Shots and actions at the playhead.
   Click("ActorShoot");Check(Actor()!.Actor!.Shots is [t0],"Shoot adds one shot at the playhead");
   SceneObjectsPanel.ActorBurstCount=5;w.SeekTo(t0+1000);Click("ActorBurst");var interval=SceneActors.ShotIntervalMs("AK");Check(Actor()!.Actor!.Shots is {Count:6} burst&&burst[1]==t0+1000&&burst[5]==t0+1000+4*interval,"Burst adds its shots from the playhead at the Vandal's fire rate");
   w.SeekTo(t0+2000);Click("ActorReload");w.SeekTo(t0+6000);Click("ActorEquip");Check(Actor()!.Actor!.Actions is [{TimeMs:t0+2000,Kind:ActorSettings.Reload},{TimeMs:t0+6000,Kind:ActorSettings.Equip}],"Reload and Equip start at the playhead");
   panel.Refresh();Check(Named<System.Windows.Controls.TextBlock>("ActorEvents")!.Text.StartsWith("6 shots · 1 reloads · 1 equips",StringComparison.Ordinal),"The Performance row counts them");
   w.UndoAny();Check(Actor()!.Actor!.Actions is {Count:1},"Undo takes the last action back");w.RedoAny();Check(Actor()!.Actor!.Actions is {Count:2},"Redo returns it");
   w.SeekTo(t0+1000);Click("ActorClearAfter");Check(Actor()!.Actor is {Shots:[t0],Actions:null},"Clear from playhead keeps what came before it");
   // Jump, death and the event list.
   w.SeekTo(t0+500);Click("ActorJump");w.SeekTo(t0+3000);var deathKind=Named<System.Windows.Controls.ComboBox>("ActorDeathKind")!;var headshot=RecordedPlayers.LoadBundled().ActorDeaths.ToList().IndexOf("TP_Core_Death_Head_Front_SM");deathKind.SelectedIndex=headshot;Click("ActorDie");
   Check(headshot>=0&&Actor()!.Actor!.Actions is [{TimeMs:t0+500,Kind:ActorSettings.Jump,Clip:null},{TimeMs:t0+3000,Kind:ActorSettings.Death,Clip:"TP_Core_Death_Head_Front_SM"}],"Jump and Die start at the playhead; the death is the one chosen in the Death row");
   w.SeekTo(t0+4000);Click("ActorDie");Check(Actor()!.Actor!.Actions is [{Kind:ActorSettings.Jump},{TimeMs:t0+4000,Kind:ActorSettings.Death}],"A second Die moves the death");
   panel.Refresh();var eventList=Named<System.Windows.Controls.ListBox>("ActorEventList")!;Check(eventList.Items.Count==3&&eventList.Items[0]!.ToString()!.EndsWith("Shot",StringComparison.Ordinal)&&eventList.Items[2]!.ToString()!.Contains("Death · Head, from front, light",StringComparison.Ordinal)&&Named<System.Windows.Controls.TextBlock>("ActorEvents")!.Text.Contains("1 jumps · dead",StringComparison.Ordinal),"The list shows the shot, the jump and the death in time order");
   await Settle();var fallen=await w.Gpu.CaptureGpuPixelsAsync();Save("studio-actor-dead",fallen.Pixels,fallen.Width,fallen.Height);Check(Differ(shown.Pixels,fallen.Pixels)>=1500,"The viewport shows the actor down");
   eventList.SelectedIndex=1;Check(w.TimeMs==t0+500,"Choosing an entry moves the playhead to it");Click("ActorRemoveEvent");Check(Actor()!.Actor!.Actions is [{Kind:ActorSettings.Death}],"Remove selected takes that entry out");
   panel.Refresh();eventList.SelectedIndex=1;Click("ActorRemoveEvent");Check(Actor()!.Actor is {Shots:[t0],Actions:null},"Removing the death brings the actor back to life");
   // Weapon and agent.
   var guns=RecordedPlayers.LoadBundled().ActorWeapons;var agents=RecordedPlayers.LoadBundled().ActorAgents;var gun=Named<System.Windows.Controls.ComboBox>("ActorWeapon")!;var agent=Named<System.Windows.Controls.ComboBox>("ActorAgent")!;
   Check(gun.Items.Count==guns.Count&&gun.Items.Contains("Vandal")&&(string)gun.SelectedItem=="Vandal"&&agent.Items.Count==agents.Count,"Weapons are listed by name; every loaded agent can be chosen");
   var ghost=guns.ToList().IndexOf("Luger");gun.SelectedIndex=ghost;var other=agents.First(a=>a!=o.Actor!.Agent);agent.SelectedIndex=agents.ToList().IndexOf(other);await Settle();
   Check(Actor()!.Actor is {Weapon:"Luger"} changed&&changed.Agent==other&&Actor()!.Name==AgentDisplayNames.Name(other)+" actor","Choosing a weapon and an agent changes the actor, and its default name follows the agent");var swapped=await w.Gpu.CaptureGpuPixelsAsync();Save("studio-actor-swapped",swapped.Pixels,swapped.Width,swapped.Height);Check(Differ(shown.Pixels,swapped.Pixels)>=500,"The viewport shows the new agent and weapon");
   // A keyed walk: 3 m at walking speed, one undo step.
   w.SeekTo(t0);string Key(string f)=>ObjectKeyCatalog.Id(o.Id,f);var target=new Point3D(o.X+300,o.Y,o.Z);
   Check(panel.ActorMoveTo(target,SceneObjectsPanel.ActorWalkSpeed)&&RenderSettings.SceneKeys.Span(Key("x")) is (t0,t0+1250)&&RenderSettings.SceneKeys.Has(Key("y"))&&RenderSettings.SceneKeys.Has(Key("z"))&&RenderSettings.SceneKeys.Has(Key("yaw")),"A move keys position and facing at the playhead and at the arrival, 3 m later at walking speed");
   w.SeekTo(t0+625);panel.Refresh();var mid=RenderSettings.CompositionAt(t0+625).Objects!.Single(x=>x.Id==o.Id);stats["MidWalkX"]=mid.X-o.X;stats["MotionText"]=Named<System.Windows.Controls.TextBlock>("ActorMotion")!.Text;
   Check(Math.Abs(mid.X-o.X-150)<.5&&Math.Abs(mid.Yaw)<.01&&Named<System.Windows.Controls.TextBlock>("ActorMotion")!.Text=="Walking 240 cm/s","Halfway the actor is halfway, facing the way it walks, and the Motion row reads its speed");
   await Settle();var walking=await w.Gpu.CaptureGpuPixelsAsync();Save("studio-actor-walking",walking.Pixels,walking.Width,walking.Height);
   w.UndoAny();Check(!RenderSettings.SceneKeys.Has(Key("x"))&&!RenderSettings.SceneKeys.Has(Key("yaw")),"The move is one undo step");w.RedoAny();Check(RenderSettings.SceneKeys.Span(Key("x")) is (t0,t0+1250),"Redo keys it again");
   // Aim at a point up and to the side: the yaw is keyed (it is animated), the aim pitch is a plain value.
   w.SeekTo(t0+3000);var here=RenderSettings.CompositionAt(t0+3000).Objects!.Single(x=>x.Id==o.Id);var eyeZ=here.Z+RecordedSecondActor.CapsuleHalfHeightCm+MatchData.LoadBundled().EyeOffsetCm;
   panel.ActorAimAt(new Point3D(here.X,here.Y+500,eyeZ+500));var aimed=RenderSettings.CompositionAt(t0+3000).Objects!.Single(x=>x.Id==o.Id);stats["AimYaw"]=aimed.Yaw;stats["AimPitch"]=aimed.Actor!.AimPitch;
   Check(Math.Abs(aimed.Yaw-90)<.01&&Math.Abs(aimed.Actor.AimPitch-45)<.01&&RenderSettings.SceneKeys.Span(Key("yaw")) is (t0,t0+3000),"Aim at a point turns the actor to it and tilts its aim");
   w.ShowPropertySection("objects");panel.OpenEditor();await Settle();await DollyVerification.CaptureAsync(w,System.IO.Path.Combine(root,"studio-window.png"));
   // Save, reopen.
   Check(w.SaveProject()&&store.Open(session.PathName).Project is {SceneObjects:[{Kind:"actor",Actor:{Weapon:"Luger",Shots:[t0]} saved}],SceneKeys:{Count:4}}&&saved.Agent==other&&Math.Abs(saved.AimPitch-45)<.01,"The actor, its shots and its keys save with the project and reopen");
   panel.Select(o.Id);panel.Delete();Check(Actor() is null&&!RenderSettings.SceneKeys.Has(Key("x")),"Deleting the actor removes it and its keys");
   w.UndoAny();Check(Actor() is {Actor.Weapon:"Luger"}&&RenderSettings.SceneKeys.Has(Key("x")),"Undo brings the actor and its keys back");
   File.WriteAllText(System.IO.Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,LastMessage=said,Scope="Bundled replay in the Studio at 462000 ms; buttons are clicked through their Click event, not with the mouse."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{w.Close();}
 }
}
