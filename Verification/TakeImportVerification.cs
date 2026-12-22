using System.IO;
using System.Text;
using System.Text.Json;
namespace ValorantMvm;

// CPU-only checks of the take importer. The recording is generated here, so no game data is needed.
static class TakeImportVerification
{
 const int Rate=128;const string Scene="3f0c2e5b1c5a4b6d8e7f90123456789abcdef0123456789abcdef0123456789a";
 // Eight seconds: the runner walks along -Z, jumps, scopes, reloads, throws a knife swing, walks through a portal and dies at the end.
 // Bot 0 dies, comes back elsewhere and dies again; bot 1 never moves; bot 2 is already down.
 internal static byte[] Take(int seconds=8,double? trimIn=2,double? trimOut=6,string? scene=Scene,string mapId="local-haven")
 {
  var frames=new List<object>();var count=seconds*Rate+1;
  for(var i=0;i<count;i++)
  {
   var s=(double)i/Rate;var air=s is >1 and <1.6;var f=new Dictionary<string,object?>
   {
    ["x"]=2+(s>=5?20:0),["y"]=air?.6*Math.Sin((s-1)/.6*Math.PI):0,["z"]=-5*s,["vx"]=0,["vy"]=air?1.5*Math.Cos((s-1)/.6*Math.PI):0,["vz"]=-5,["yaw"]=Math.PI/2*s/seconds,["pitch"]=.1,["grounded"]=!air,["crouched"]=s is >2 and <2.5,
    ["weapon"]=s<3?0:s<4?16:12,["shot"]=i is 64 or 80||i==(int)(3.5*Rate)||i==(int)(4.5*Rate),["reloading"]=s is >.7 and <1.9,["scoped"]=s is >3.2 and <3.8,["health"]=s>=7.5?0:100
   };
   if(i==5*Rate)f["teleport"]=true;if(i==64)f["tracer"]=new{start=new[]{2,1.5,-2.5},end=new[]{2,1.5,-30.25},impact=new[]{2,1.5,-30.25}};if(s>=7.5){f["deathZone"]="body";f["deathYaw"]=Math.PI/2*s/seconds;}
   var first=s<2||s is >=4 and <6;
   f["bots"]=new object[]{new object[]{s<4?3:-8,0,s<4?-10-s:4,0,0,first?100:0,i==32},new object[]{0,0,-20,1,0,100,false},new object[]{9,0,9,0,0,0,false}};
   if(!first)f["botDeathZones"]=new object?[]{"head",null,null};if(!first)f["botDeathYaws"]=new object?[]{Math.PI,null,null};if(i==0)f["botDeathAges"]=new object?[]{null,null,.5};
   if(s is >1.2 and <1.8)f["boostTeammate"]=new{x=2.0,y=0.0,z=-6.0,yaw=0.0,speed=0.0,crouched=true};
   frames.Add(f);
  }
  var take=new Dictionary<string,object?>{["format"]="valorant-source-replay",["version"]=1,["mapId"]=mapId,["checkpointId"]=null,["tickRate"]=Rate,["agentCode"]="Vampire",["weaponSkins"]=new Dictionary<string,string>{["0"]="ak:test"},["events"]=new[]{new{tick=(int)(1.01*Rate),type="jump"}},["frames"]=frames,
   ["edit"]=new{trimIn,trimOut,interpolation="linear",cameraKeys=new[]{new{t=1.0,x=1.0,y=2.0,z=3.0,yaw=.5,pitch=-.2,roll=.1,fov=70.0},new{t=3.0,x=2.0,y=2.0,z=3.0,yaw=.6,pitch=-.2,roll=0.0,fov=60.0}}}};
  if(scene is not null)take["sceneSha256"]=scene;return JsonSerializer.SerializeToUtf8Bytes(take);
 }
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static bool Near(double a,double b,double by=.6)=>Math.Abs(a-b)<=by;
  static bool Refuses(Action act){try{act();return false;}catch(InvalidDataException){return true;}}
  var bytes=Take();var take=SourceTakeFile.Parse(bytes);
  Require(take.Rate==Rate&&take.Frames.Count==8*Rate+1&&Near(take.Seconds,8,1e-9)&&take.MapId=="local-haven"&&take.Agent=="Vampire"&&take.SceneSha256==Scene,"A take is read with its map, agent and length");
  Require(Refuses(()=>SourceTakeFile.Parse("{\"format\":\"other\"}"u8.ToArray()))&&Refuses(()=>SourceTakeFile.Parse(bytes[..(bytes.Length/2)]))&&Refuses(()=>SourceTakeFile.Parse("[1,2]"u8.ToArray()))&&Refuses(()=>SourceTakeFile.Parse([])),"Other files and cut-off takes are refused with a plain reason");
  Require(SourceTakeFile.Parse([0xEF,0xBB,0xBF,..bytes]).Frames.Count==take.Frames.Count,"A take saved with a byte-order mark opens");

  var project=CineProject.CreateNew("Take",take.Sha256,"");var note=TakeImport.Fill(project,take,"Triad",Scene);
  Require(note is null&&project.Demo.SourceTake is {InSeconds:0,OutSeconds:8,StartMs:TakeImport.ClipStartMs},"A short take is imported whole");
  var saved=CineProjectStore.Parse(CineProjectStore.Serialize(project),project.Demo.SourceTake!.DurationMs);
  Require(saved.SceneObjects!.Count==5&&saved.SelectedActorId==saved.SceneObjects[0].Id&&saved.WorkArea==new ReplayWorkArea(7000,11000)&&saved.PlayheadMs==7000,"The project saves and reopens with every actor, and the take's marks become the work area");
  var you=saved.SceneObjects[0];var actor=you.Actor!;var track=actor.Track!.Decode();const long t0=TakeImport.ClipStartMs;
  Require(actor.Agent=="Vampire"&&actor.IsBot is null&&track.StartMs==t0&&track.EndMs==t0+8000&&track.HasEyes(),"The runner is a playable actor over the whole clip");
  var mid=track.Sample(t0+2250);Require(Near(mid.X,200)&&Near(mid.Y,1125)&&Near(mid.Z,0)&&Near(mid.Yaw,90+90*2.25/8,.2)&&Near(mid.Pitch,.1*180/Math.PI,.05)&&Near(mid.EyeZ,102)&&mid.Crouch==1,"Position, facing, eye height and crouch convert to the scene's units");
  var before=track.Sample(t0+4990);var after=track.Sample(t0+5001);Require(Near(before.X,200)&&Near(after.X,2200),"A portal is a jump, not a glide");
  Require(actor.Airborne is {Count:1} air&&Near(air[0].StartMs,t0+1008,12)&&Near(air[0].EndMs,t0+1600,12),"The jump becomes one airborne span");
  Require(actor.EquipmentChanges!.Select(e=>e.Weapon).SequenceEqual(["AK","Boltsniper","Melee"])&&actor.Skin=="ak:test"&&actor.EquipmentChanges![1].Skin is null,"Weapon changes and skins follow the recording");
  Require(actor.Shots!.SequenceEqual([t0+500,t0+625,t0+3500])&&actor.ShotTracers is [{TimeMs:t0+500,Impact:true} line]&&Near(line.EndY,3025),"Shots and bullet lines keep their exact times");
  Require(actor.PovEvents!.Any(e=>e.Kind==ActorSettings.Reload&&Near(e.TimeMs,t0+703,8)&&Near(e.EndMs!.Value,t0+1900,8))&&actor.PovEvents!.Any(e=>e.Kind==ActorSettings.Attack&&e.TimeMs==t0+4500)&&actor.Actions!.Any(a=>a.Kind==ActorSettings.Play&&a.Clip=="knife-1"),"Reloads and knife swings are on the timeline");
  Require(actor.Actions![^1] is {Kind:ActorSettings.Death,TimeMs:t0+7500,Clip:"TP_Core_Death_Body_Back_SM"},"The runner's death uses the hit zone and the side the bullet came from");
  var sights=saved.SceneKeys!.Single(k=>k.Property.EndsWith(".actor-ads",StringComparison.Ordinal));var keys=new SceneKeyAnimation(saved.SceneKeys!);
  double Ads(long at)=>SceneActors.Evaluate(keys,you,at).Shown.Actor!.Ads;Require(sights.Keys.Count==5&&Ads(t0+3000)==0&&Ads(t0+3500)==1&&Ads(t0+3950)==0,"Scoping raises and lowers the sights");

  var bot=saved.SceneObjects[1];var lives=bot.Actor!.Actions!;
  Require(lives.Select(a=>a.Kind).SequenceEqual([ActorSettings.Death,ActorSettings.Respawn,ActorSettings.Death])&&lives[0].TimeMs==t0+2000&&lives[1].TimeMs==t0+4000&&lives[2].TimeMs==t0+6000,"A bot can die, come back and die again");
  Require(SceneActors.DeathAt(lives,t0+1999) is null&&SceneActors.DeathAt(lives,t0+3999) is {TimeMs:t0+2000}&&SceneActors.DeathAt(lives,t0+4000) is null&&SceneActors.DeathAt(lives,t0+8000) is {TimeMs:t0+6000},"Each life ends at its own death");
  Require(lives[0].Clip=="TP_Core_Death_Head_Front_SM","A shot from the front throws the bot backwards");
  var bt=bot.Actor.Track!.Decode();Require(Near(bt.Sample(t0+3990).X,300)&&Near(bt.Sample(t0+4001).X,-800)&&bot.Actor.Shots!.SequenceEqual([t0+250]),"A returning bot appears at its new place, and its shots are kept");
  Require(saved.SceneObjects[2].Actor!.Track!.Count==2&&saved.SceneObjects[2].Actor!.Actions is null,"A bot that never moves costs two samples");
  Require(saved.SceneObjects[3].Actor!.Actions is [{Kind:ActorSettings.Death,TimeMs:t0-500}],"A bot that was already down lies there from the start");
  var helper=saved.SceneObjects[4];double Shown(long at)=>keys.SampleProperty(ObjectKeyCatalog.Id(helper.Id,"visible"),at)![0];Require(Shown(t0+500)==0&&Shown(t0+1500)==1&&Shown(t0+3000)==0,"The boost teammate is only there during the boost");
  var path=saved.Shots.Single();var key=path.Keys[0];Require(path.Keys.Count==2&&path.Interpolation==CameraInterpolation.Linear&&key.TimeMs==t0+1000&&Near(key.X,100)&&Near(key.Y,-300)&&Near(key.Z,200)&&Near(key.Yaw,-.5*180/Math.PI,.01)&&Near(key.Fov,102.45,.1)&&saved.ActiveTab==CineProject.TabShot,"Camera keys from the take become the first campath");

  // The hidden world camera and the timeline feed read the same clip.
  var map=new MapPack{Codename="Triad",Name="Haven",BuiltIn=false,Placeholder=false,ScenePath=Environment.ProcessPath!,SceneSha256=Scene};var binding=saved.Demo.SourceTake!;
  var pack=new ReplayPack{Id=take.Sha256,Title="take",ReplaySha256=take.Sha256,ReplayBytes=take.Bytes,Build="take",DurationMs=binding.DurationMs,MapCodename="Triad",MapName="Haven",ReplayPath="",BuiltIn=false,SourceMap=map,MatchDirectory="",MatchDataSha256="",GunfireSha256="",TracksSha256="",ManifestSha256="",Counts=new(1,1,0,0,0,0,0,0,new Dictionary<string,int>())};
  var match=MatchData.FromSourceTake(pack,binding,take,null);var camera=ReplayClip.MatchOnly(map,"take check").SeekWorld(match,t0+2250).Camera;
  Require(Near(camera.X,mid.X)&&Near(camera.Y,mid.Y)&&Near(camera.Z,mid.EyeZ),"The world camera and the runner agree");
  var feed=SandboxMatchFeed.TryBuild(match,saved.HiddenPlayers,saved.SceneObjects,saved.WorkArea)!;
  Require(feed.Kills.Count(k=>k.Victim==feed.IndexOfActor(bot.Id))==2&&feed.Players[feed.IndexOfActor(bot.Id)].Alive.SequenceEqual([(t0,t0+2000),(t0+4000,t0+6000)])&&feed.IndexOfActor(saved.SceneObjects[3].Id)<0,"The timeline shows both kills of the returning bot and leaves out the one that was already down");
  var edited=SceneActors.WithAction(lives,t0+5000,ActorSettings.Death,"TP_Core_Death_Body_Front_SM");Require(edited.Count(a=>a.Kind==ActorSettings.Death)==2&&edited[^1].TimeMs==t0+5000,"Moving a death only changes the life it belongs to");
  Require(Refuses(()=>(actor with{Actions=[new(1,ActorSettings.Death,"A"),new(2,ActorSettings.Death,"B")]}).Validate()),"Two deaths in one life are refused");

  // Long recordings: the marked part, or the last quarter of an hour.
  var longTake=SourceTakeFile.Parse(Take(1000,100,160));var part=TakeImport.Clip(longTake);Require(part is {In:100,Out:160,Note:not null},"A long recording imports its marked part");
  var tail=TakeImport.Clip(SourceTakeFile.Parse(Take(1000,null,null)));Require(tail is {In:100,Out:1000,Note:not null},"Without marks the last 15 minutes are imported");
  var big=CineProject.CreateNew("Long",longTake.Sha256,"");TakeImport.Fill(big,SourceTakeFile.Parse(Take(900,null,null)),"Triad",Scene);var size=CineProjectStore.Serialize(big).Length;
  Require(size<CineProjectStore.MaxBytes&&big.SceneObjects![0].Actor!.Track!.Count<=ActorMotionTrack.MaxSamples,$"A 15-minute clip fits a project ({size/1024/1024d:0.0} MB)");

  // Files: a copy of the take sits beside the project, the original is untouched and a second import reopens the first project.
  var root=Path.Combine(Path.GetTempPath(),"take-import-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  try
  {
   var file=Path.Combine(root,"Haven 12.take.json");File.WriteAllBytes(file,bytes);var projects=Path.Combine(root,"projects");var store=new CineProjectStore(projects,Path.Combine(root,"recent.json"));
   var first=TakeImport.Import(store,file,take,map);var again=TakeImport.Import(store,file);
   Require(!first.Existing&&File.Exists(first.ProjectPath)&&Path.GetFileName(first.ProjectPath)=="Haven 12.mvmcine"&&CineProjectStore.HashFile(Path.Combine(projects,"Haven 12.take.json"))==take.Sha256&&File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes),"The project gets its own copy of the take");
   Require(again.Existing&&again.ProjectPath==first.ProjectPath&&SourceTakeSession.Locate(CineProjectStore.Read(first.ProjectPath),first.ProjectPath)==Path.Combine(projects,"Haven 12.take.json"),"Opening the same take again opens its project");
   File.WriteAllBytes(file,Take(4,null,null));var other=TakeImport.Import(store,file,SourceTakeFile.Read(file),map);Require(!other.Existing&&Path.GetFileName(other.ProjectPath)=="Haven 12 2.mvmcine","Another take with the same name gets its own project");
   Require(Refuses(()=>SourceTakeSession.FindMap(SourceTakeFile.Parse(Take(2,null,null,new string('0',64),"local-nowhere")))),"A take from an unknown map is refused");
  }
  finally{Directory.Delete(root,true);}
  return checks;
 }
 static bool HasEyes(this ActorMotionTrack.Decoded track)=>track.Stride==8;
}
