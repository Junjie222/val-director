using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The spike's record, its light, what hands and bodies do with it and the prepared set's reader. Made-up data only.
internal static class SpikeVerification
{
 const long Duration=200_000;static readonly long[] Rounds=[0,100_000];
 static SpikeData Data(string json,long[]? rounds=null)=>SpikeData.Read(Encoding.UTF8.GetBytes(json),"aa","bb",Duration,4,rounds??Rounds);
 const string Match="""
 {"schema":"mvm-spike-1","source_replay_sha256":"AA","source_match_sha256":"bb",
  "carried":[{"player":1,"start_ms":1000,"end_ms":20000},{"player":2,"start_ms":110000,"end_ms":120000}],
  "dropped":[{"start_ms":20000,"end_ms":25000,"x":100,"y":200,"z":30,"yaw":45},{"start_ms":5,"end_ms":9,"x":null,"y":1,"z":2,"yaw":0}],
  "plants":[{"player":1,"creature_guid":null,"start_ms":26000,"end_ms":26500,"completed":false,"x":null,"y":null,"z":null,"site":"A"},
            {"player":1,"creature_guid":null,"start_ms":30000,"end_ms":34000,"completed":true,"x":500,"y":-600,"z":70,"yaw":12,"site":"A"},
            {"player":2,"creature_guid":77,"start_ms":116000,"end_ms":120000,"completed":true,"x":1,"y":2,"z":3,"site":null}],
  "defuses":[{"player":3,"creature_guid":null,"start_ms":50000,"end_ms":52000,"completed":false},{"player":3,"creature_guid":null,"start_ms":60000,"half_ms":63500,"end_ms":67000,"completed":true}],
  "exploded":[{"time_ms":165000,"x":1,"y":2,"z":3}]}
 """;
 static readonly SpikeLight Lamp=new(45,[(45,1),(20,.5),(10,.25),(5,.15),(1,.1)],[(0,0),(2.1,0),(2.13,5),(2.48,1)]);
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Check(bool value,string name){if(!value)throw new InvalidDataException("Spike check failed: "+name);checks.Add(name);}
  bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
  Record(Check,Refused);Effects(Check);Light(Check);Hands(Check);Creature(Check);Prepared(Check,Refused);return checks;
 }
 static void Record(Action<bool,string> check,Func<Action,bool> refused)
 {
  var data=Data(Match);
  check(data.Carried.Count==2&&data.Dropped.Count==1&&data.Plants.Count==3&&data.Defuses.Count==2&&data.Exploded.Count==1&&data.LeftOut==1,"a dropped row without a place is left out and counted, the rest is read");
  check(data.CarrierAt(999) is null&&data.CarrierAt(1000)?.Player==1&&data.CarrierAt(19_999)?.Player==1&&data.CarrierAt(20_000) is null&&data.CarrierAt(115_000) is {Player:2,CreatureGuid:77}&&!data.Carries(1,115_000),"a carrier has the spike from its first to before its last millisecond");
  check(data.World.Count==2&&data.PlantedAt(33_999) is null&&data.PlantedAt(34_000) is {DefusedMs:67_000}&&data.PlantedAt(99_999) is not null&&data.PlantedAt(100_000) is null,"a planted spike stands until its round ends, and an unfinished plant puts none down");
  check(data.PlantedAt(121_000) is {Explosion.TimeMs:165_000}&&data.PlantedAt(164_999) is not null&&data.PlantedAt(165_000) is null,"a planted spike is gone when it explodes");
  check(data.PlantingBy(2,117_000) is null&&data.PlantingAt(117_000)?.CreatureGuid==77,"a creature's plant is not its player's own");
  check(Data(Match.Replace("\"end_ms\":120000}],","\"end_ms\":120000},{\"player\":0,\"start_ms\":80000,\"end_ms\":81000}],")).PlantedAt(80_000) is null,"the next carried spike ends the planted one, also where a round start is late");
  SpikePresentation.Standing? StandingAt(SpikeData from,long time)=>SpikePresentation.StandingAt(from,time,Lamp);
  var standing=StandingAt(data,21_000);check(standing is {State:"dropped",Yaw:45}&&standing.Root==new Point3D(100,-200,30),"a dropped spike lies at its recorded place in the app's axes");
  standing=StandingAt(data,40_000);check(standing is {State:"planted",Yaw:12,HalfDone:false,Power:3}&&standing.Root==new Point3D(500,600,70),"a planted spike stands at its recorded place and heading, its lamps on");
  check(StandingAt(data,51_000) is {State:"defusing",HalfDone:false}&&StandingAt(data,53_000) is {State:"planted"}&&StandingAt(data,64_000) is {State:"defusing",HalfDone:true}&&StandingAt(data,70_000) is {State:"defused",Power:0,HalfDone:true},"a defuse shows while it runs with its recorded half, a broken-off one ends, a finished one puts the lamps out");
  check(StandingAt(data,10_000) is null&&StandingAt(data,28_000) is null,"nothing stands in the world while a player has the spike or nothing is recorded");
  (string Class,Point3D At,long StartMs)[] Effects(long time)=>NativeVfxScene.SpikeEffects(data,time,5000).ToArray();
  check(Effects(165_000).Single()==(NativeVfxScene.SpikeDetonation,new Point3D(1,2,3),165_000)&&Effects(164_999).Length==0&&Effects(170_000).Length==0&&Effects(67_100).Single()==(NativeVfxScene.SpikeDefused,new Point3D(500,-600,70),67_000)&&Effects(52_100).Length==0,"the explosion and a finished defuse play their effect at the recorded place, a broken-off one does not");
  check(!SpikeData.Empty.Any&&StandingAt(SpikeData.Empty,1000) is null,"a match without the record shows no spike");
  var thrown=Data("""{"schema":"mvm-spike-1","dropped":[{"thrown_ms":1000,"start_ms":1400,"end_ms":5000,"x":300,"y":0,"z":10,"yaw":-170,"flight":[[1000,100,0,110,170,0],[1200,200,0,210,170,40]]},{"thrown_ms":6000,"start_ms":6300,"end_ms":6300,"landed":false,"x":9,"y":9,"z":9,"yaw":0,"flight":[[6000,1,1,1,0,0],[6300,9,9,9,0,0]]},{"start_ms":7000,"end_ms":8000,"x":1,"y":1,"z":1,"yaw":5,"flight":[[7000,1,1],"x"]}]}""");
  standing=StandingAt(thrown,1300);check(StandingAt(thrown,999) is null&&standing is {State:"dropped",Pitch:20}&&standing.Root==new Point3D(250,0,110)&&Math.Abs(Math.IEEERemainder(standing.Yaw-180,360))<1e-9,"a thrown spike flies along its recorded way, turning the short way round");
  check(StandingAt(thrown,2000) is {Yaw:-170,Pitch:0}&&StandingAt(thrown,6100) is not null&&StandingAt(thrown,6300) is null&&StandingAt(thrown,7500) is {Yaw:5},"it then lies where it landed; one caught in the air never lies; a damaged way is left out");
  check(!data.Carries(2,117_000)&&data.CarriedBy(77,112_000)&&!data.CarriedBy(77,109_000)&&data.Carries(1,2000),"a creature that plants had the spike since it took it, not its player");
  var unseen=Data("""{"schema":"mvm-spike-1","plants":[{"player":1,"start_ms":null,"end_ms":9000,"completed":true,"x":1,"y":2,"z":3},{"player":1,"start_ms":null,"end_ms":9500,"completed":false}]}""");check(unseen is {LeftOut:1,World.Count:1}&&StandingAt(unseen,9000) is {State:"planted",Yaw:0},"a plant whose start is not recorded still stands from its end");
  check(refused(()=>Data("""{"schema":"mvm-spike-2"}"""))&&refused(()=>Data("{"))&&refused(()=>Data("""{"schema":"mvm-spike-1","source_replay_sha256":"cc"}""")),"another format, a cut file and another replay's record are refused");
  check(Data("""{"schema":"mvm-spike-1","carried":[{"player":9,"start_ms":1,"end_ms":2},{"player":0,"start_ms":5,"end_ms":5},{"player":0,"start_ms":"x","end_ms":5},7],"dropped":null}""") is {Any:false,LeftOut:4},"a player outside the match, an empty span and rows of another kind are left out");
 }
 // A made-up effect set that has the explosion as one dot and does not have the finished defuse.
 static void Effects(Action<bool,string> check)
 {
  var folder=Path.Combine(Path.GetTempPath(),"mvm-spike-effects-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var set=Encoding.UTF8.GetBytes("""
   {"schema":"mvm-native-vfx-1","materials":{"/Test/M_Dot":{"blend":"EBlendMode::BLEND_Translucent","shading":"EMaterialShadingModel::MSM_Unlit","textures":{}},"/Test/Radianite_Explosion_Dome":{"blend":"EBlendMode::BLEND_Translucent","shading":"EMaterialShadingModel::MSM_Unlit","textures":{}}},"meshes":{},
    "particles":{"/Test/Dot":{"emitters":[SHELL,{"emitter":"Dot","required":{"type":"ParticleModuleRequired","properties":{"Material":{"ObjectPath":"/Test/M_Dot.0"},"bUseLocalSpace":true,"EmitterDuration":4.0,"EmitterLoops":1}},
     "spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,
     "modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[2],"Op":1,"EntryCount":1,"EntryStride":1}}}}]}]}},
    "actors":{"DETONATION":{"components":[{"name":"Blast","type":"ParticleSystemComponent","particle":"/Test/Dot"}],"scalars":{"InitialLifeSpan":10}}}}
   """.Replace("SHELL","""
   {"emitter":"Shell","required":{"type":"ParticleModuleRequired","properties":{"Material":{"ObjectPath":"/Test/Radianite_Explosion_Dome.0"},"bUseLocalSpace":true,"EmitterDuration":4.0,"EmitterLoops":1}},
     "spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,
     "modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[1],"Op":1,"EntryCount":1,"EntryStride":1}}}},
      {"type":"ParticleModuleColorOverLife","properties":{"ColorOverLife":{"Table":{"Values":[1,1,1],"Op":1,"EntryCount":1,"EntryStride":3}},"AlphaOverLife":{"Table":{"TimeScale":1,"Values":[1,0],"Op":1,"EntryCount":2,"EntryStride":1}}}},
      {"type":"ParticleModuleParameterDynamic","properties":{"DynamicParams":[{"ValueMethod":"EEmitterDynamicParameterValue::EDPV_UserSet","ParamValue":{"Table":{"TimeScale":1,"Values":[-2,1],"Op":1,"EntryCount":2,"EntryStride":1}}}]}}]}
   """).Replace("DETONATION",NativeVfxScene.SpikeDetonation));
   File.WriteAllBytes(Path.Combine(folder,"native-vfx.json"),set);File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(new Dictionary<string,string>{["native-vfx.json"]=Convert.ToHexStringLower(SHA256.HashData(set))}));
   NativeVfxScene.SpikeForChecks=(Data(Match),new NativeVfx(folder));
   foreach(var (view,parts) in new (string,Func<ReplayFrame,IReadOnlyList<NativeVfxScene.Part>>)[]{("raster",NativeVfxScene.RasterWorld),("traced",f=>NativeVfxScene.World(f))})
   {
    IReadOnlyList<NativeVfxScene.Part> At(long time)=>parts(new(time,new CameraPose(-300,0,0,0,0,0,90),0,0,false,false,"spike-check"));var seen=At(166_500);
    double Middle(int axis){var v=seen[0].Vertices;var n=0;var sum=0d;for(var i=axis;i<v.Length;i+=12){sum+=v[i];n++;}return sum/n;}
    check(seen.Count==1&&seen[0].Source.StartsWith(NativeVfxScene.SpikeDetonation,StringComparison.Ordinal)&&Math.Abs(Middle(0)-1)<.01&&Math.Abs(Middle(1)+2)<.01&&Math.Abs(Middle(2)-3)<.01&&At(164_900).Count==0&&At(168_000).Count==0&&At(67_100).Count==0,"the explosion is drawn at its recorded place and time in the "+view+" view, and an effect the set does not have is not");
    float Shell(long time)=>At(time).SingleOrDefault(p=>p.Source.EndsWith(" / Shell",StringComparison.Ordinal))?.Alpha??0;
    check(Shell(165_300)==0&&Math.Abs(Shell(165_500)-.5f)<.001f&&Math.Abs(Shell(165_900)-1)<.001f,"the blast's shell comes up with its own parameter and does not fade by the module's default in the "+view+" view");
   }
  }
  finally{NativeVfxScene.SpikeForChecks=null;Directory.Delete(folder,true);}
 }
 static void Light(Action<bool,string> check)
 {
  bool Near(double value,double wanted)=>Math.Abs(value-wanted)<1e-6;int Beeps(double from,double to){var n=0;for(var t=(int)(from*1000);t<(int)(to*1000);t++)if(Lamp.Planted((t+1)/1000d)>Lamp.Planted(t/1000d))n++;return n;}
  check(Near(Lamp.Planted(0),3)&&Near(Lamp.Planted(.25),1.5)&&Near(Lamp.Planted(7),3)&&Lamp.Planted(.6)==0&&Lamp.Planted(.999)==0&&Lamp.Planted(-1)==0&&Lamp.Planted(45)==1,"each beep flashes and fades, and the lamps are dark until the next");
  check(Beeps(5,10)==5&&Beeps(26,31)==10&&Beeps(35.5,39.5)==16&&Beeps(44.05,44.95)==9,"the beeps come faster with 20, 10, 5 and 1 seconds left");
  check(Lamp.Planting(1)==0&&Near(Lamp.Planting(2.13),5)&&Near(Lamp.Planting(2.305),3)&&Lamp.Planting(4)==1&&Lamp.LitFrom==2.13,"a plant switches the lamps on with a flash");
  using var damaged=JsonDocument.Parse("""{"fuse_seconds":45,"beeps":[[45,1],[20,0]],"plant_power":[]}""");var refused=false;try{SpikeLight.Read(damaged.RootElement);}catch(InvalidDataException){refused=true;}check(refused,"a beep without a length is refused");
 }
 static AbilityViewmodels.Montage Montage(string action,string target,string clip,double length,bool loops=false)=>new(action,target,clip+"_Montage",length,1,1,.1,.2,true,false,[new(clip,0,0,length,1)],[new("Default",loops?"Default":"",0)],[]);
 static void Hands(Action<bool,string> check)
 {
  var data=Data(Match);var montages=new AbilityViewmodels.Ability("E","","",new Dictionary<string,string>(),[Montage("equip","arms","Equip",1),Montage("plant","arms","Plant",4),Montage("plant","gun","PlantGun",4),Montage("defuse","arms","Defuse",2,true)],null,[],[]);
  var hands=new SpikeLibrary.Hands("E","Rig",new Dictionary<string,string>{["arms_reference"]="Idle",["arms_idle"]="IdleAdd",["gun_idle"]="GunIdle"},montages);
  PovRigAnimation.AbilityRequest At(int player,long equipped,long time)=>SpikePresentation.HandsAt(hands,equipped,data,player,time);
  var equip=At(1,1000,1500);check(equip is {LibraryWeapon:"Rig",State:"equip"}&&equip.Layered!.Layers.Single() is {Clip:"Equip",Seconds:.5,Weight:1}&&equip.Layered.ArmsReference=="Idle"&&equip.Layered.GunBase=="GunIdle","drawing the object plays its own clip from the recorded change");
  check(At(1,1000,3000) is {State:"idle",Layered.Layers.Count:0},"the hands then hold it");
  var plant=At(1,29_500,32_000).Layered!;check(plant.Layers.Count(l=>l.Clip=="Plant"&&l.Seconds==2)==1&&plant.Layers.Any(l=>l.Target=="gun"&&l.Clip=="PlantGun")&&plant.Phase=="plant","planting plays on the hands and on the spike from its recorded start");
  var broken=At(1,25_900,26_600).Layered!.Layers.Single(l=>l.Clip=="Plant");check(Math.Abs(broken.Weight-.5)<1e-6&&At(1,25_900,26_800).Layered!.Layers.All(l=>l.Clip!="Plant"),"a broken-off plant blends out over the clip's own time");
  check(At(3,59_990,66_500).Layered!.Layers.Single(l=>l.Clip=="Defuse").Seconds is >.49 and <.51,"a defuse goes on in its loop for as long as it is recorded");
  check(At(2,115_000,117_000).Layered!.Phase=="idle","a creature's plant does not move its player's hands");
  check(SpikePresentation.HandsAt(hands with{Rig=null},0,data,0,5000).LibraryWeapon=="Hands:E","empty hands ask for no object");
  var lit=hands with{RigLit="RigLit",LitFrom=2.13};check(SpikePresentation.HandsAt(lit,29_500,data,1,32_100).LibraryWeapon=="Rig"&&SpikePresentation.HandsAt(lit,29_500,data,1,32_200).LibraryWeapon=="RigLit"&&SpikePresentation.HandsAt(lit,25_900,data,1,26_600).LibraryWeapon=="Rig","the spike in the hands lights up during the plant");
  var effects=new AbilityViewmodels.Ability("effects","","",new Dictionary<string,string>(),[Montage("FXC_UseOrb","arms","Orb",2),Montage("FXC_UseOrb","gun","OrbGun",2)],null,[],[]);SpikePresentation.Move[] recorded=[new("FXC_UseOrb",1000,1500),new("FXC_UseOrb",9900,12_000),new("FXC_Other",10_100,null)];
  var moves=SpikePresentation.Moves(recorded,10_000,11_000);check(moves.Count==2&&moves[0].StartMs==9900&&SpikePresentation.Moves(recorded,20_000,21_000).Count==0,"an effect belongs to what the hands hold when it starts, also a moment before");
  var orb=SpikePresentation.HandsAt(hands with{Rig=null},10_000,data,0,11_000,effects,moves).Layered!;check(orb.Phase=="FXC_UseOrb"&&orb.Layers.Single() is {Clip:"Orb",Seconds:1.1,Weight:1}&&SpikePresentation.HandsAt(hands with{Rig=null},10_000,data,0,12_300,effects,moves).Layered!.Layers.Count==0,"empty hands move with the recorded effect and rest when it stops");
  check(SpikePresentation.Leaf("/Game/A/FXC_UseOrb")=="FXC_UseOrb"&&SpikePresentation.Leaf("/Game/A/B.B_C")=="B","an effect is found by its name");
  var body=new SpikeLibrary.Hands("E",null,new Dictionary<string,string>{["upper_idle"]="HoldUpper"},new("E","","",new Dictionary<string,string>(),[Montage("plant","upper","PlantUpper",4),Montage("plant","lower","PlantLower",4)],null,[],[]));
  var pose=SpikePresentation.BodyPoseAt(body,29_500,data,1,32_000);check(pose.Count==3&&pose[0] is {Clip:"HoldUpper",Upper:true,Loop:true,Weight:1}&&pose.Any(l=>l is {Clip:"PlantLower",Upper:false,Loop:false})&&pose.Any(l=>l is {Clip:"PlantUpper",Upper:true}),"a planting body moves its upper and lower half over its hold");
 }
 // Every clip of the made-up creature lifts its one joint to a height of its own; the run with the spike has its own matrices.
 static void Creature(Action<bool,string> check)
 {
  float[] Lift(float height)=>[1,0,0,0,1,0,0,0,1,0,0,height,1,0,0,0,1,0,0,0,1,0,0,height];string[] names=["intro","run","attack","plant","defuse_intro","defuse"];
  var rig=new AbilityCreatures.Rig("made up",1,names.Select((n,i)=>(n,i)).ToDictionary(x=>x.n,x=>new AbilityCreatures.Clip(2,1,x.i*24)),names.SelectMany((_,i)=>Lift(i*10)).ToArray());var held=new AbilityCreatures.Clip(2,1,0,Lift(90));
  AbilityCreatures.Plan Guessed(params (string State,double From,double To)[] spans)=>new(spans.Select(s=>new AbilityCreatures.Span(s.State,s.From,s.To)).ToArray(),Enumerable.Range(0,400).Select(i=>i*.05).ToArray());
  static string Spans(AbilityCreatures.Plan p)=>string.Join(" ",p.Spans.Select(s=>FormattableString.Invariant($"{s.State}:{s.From:0.##}-{s.To:0.##}")));
  var data=Data(Match);var times=SpikeCreature.TimesOf(data,77,109_000,12);check(times.Carry==(1,11)&&times.Plants.Single()==(7,11)&&times.Defuses.Count==0&&!SpikeCreature.TimesOf(data,78,109_000,12).Any,"a creature's recorded spike is read in seconds of its own life");
  var guess=Guessed(("intro",0,.4),("run",.4,6.5),("defuse",6.5,13));var (own,plan)=SpikeCreature.Recorded(rig,guess,times,held);
  check(Spans(plan)=="intro:0-0.4 run:0.4-1 run_spike:1-7 plant:7-13","it runs with the spike held up and plants at the recorded time instead of the guessed move, then holds its last pose");
  check(AbilityCreatures.Matrices(own,plan,5)[11]==90&&AbilityCreatures.Matrices(own,plan,.8)[11]==10&&AbilityCreatures.Matrices(own,plan,9)[11]==30,"the run with the spike has frames of its own");
  check(Spans(SpikeCreature.Recorded(rig,guess,times,null).Plan)=="intro:0-0.4 run:0.4-7 plant:7-13","without that run it runs as always");
  check(Spans(SpikeCreature.Recorded(rig,Guessed(("run",0,2),("plant",2,9)),new(null,[],[(2.5,4),(5,8.5)]),null).Plan)=="run:0-2.5 defuse_intro:2.5-3.5 defuse:3.5-5 defuse_intro:5-6 defuse:6-9","each recorded try to defuse starts anew");
  var same=SpikeCreature.Recorded(rig,guess,new(null,[],[]),held);check(ReferenceEquals(same.Plan,guess)&&ReferenceEquals(same.Rig,rig),"a creature without the spike moves as before");
  var turned=Matrix4x4.CreateFromYawPitchRoll(.3f,.5f,-.2f)*Matrix4x4.CreateTranslation(1,2,3);var unreal=SpikeCreature.Unreal(turned);var back=SpikeCreature.Gltf(unreal);
  check(unreal[9]==100&&unreal[10]==300&&unreal[11]==200&&(back.Translation-turned.Translation).Length()<1e-5&&Math.Abs(back.M12-turned.M12)+Math.Abs(back.M31-turned.M31)<1e-6,"a place on the creature survives the way to the game's axes and back");
 }
 // One triangle on one bone, with one material.
 static byte[] Glb()
 {
  var bin=new List<byte>();void F(params float[] v){foreach(var x in v)bin.AddRange(BitConverter.GetBytes(x));}
  F(0,0,0, 1,0,0, 0,1,0);F(0,0,1, 0,0,1, 0,0,1);F(0,0, 1,0, 0,1);for(var i=0;i<3;i++)bin.AddRange(new byte[]{0,0,0,0});F(1,0,0,0, 1,0,0,0, 1,0,0,0);F(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);foreach(var i in new ushort[]{0,1,2,0})bin.AddRange(BitConverter.GetBytes(i));
  var views=new[]{(0,36),(36,36),(72,24),(96,12),(108,48),(156,64),(220,6)};
  var json=JsonSerializer.Serialize(new{asset=new{version="2.0"},nodes=new object[]{new{name="Root",children=new[]{1}},new{name="Lid"},new{name="Mesh",mesh=0,skin=0}},skins=new[]{new{joints=new[]{0},inverseBindMatrices=5}},materials=new[]{new{name="Lamp"}},
   meshes=new[]{new{primitives=new[]{new{attributes=new{POSITION=0,NORMAL=1,TEXCOORD_0=2,JOINTS_0=3,WEIGHTS_0=4},indices=6,material=0}}}},buffers=new[]{new{byteLength=bin.Count}},bufferViews=views.Select(v=>new{buffer=0,byteOffset=v.Item1,byteLength=v.Item2}),
   accessors=new object[]{new{bufferView=0,componentType=5126,count=3,type="VEC3"},new{bufferView=1,componentType=5126,count=3,type="VEC3"},new{bufferView=2,componentType=5126,count=3,type="VEC2"},new{bufferView=3,componentType=5121,count=3,type="VEC4"},new{bufferView=4,componentType=5126,count=3,type="VEC4"},new{bufferView=5,componentType=5126,count=1,type="MAT4"},new{bufferView=6,componentType=5123,count=3,type="SCALAR"}}});
  var text=Encoding.UTF8.GetBytes(json);Array.Resize(ref text,(text.Length+3)/4*4);for(var i=text.Length-1;i>=0&&text[i]==0;i--)text[i]=32;
  return [.."glTF"u8,..BitConverter.GetBytes(2),..BitConverter.GetBytes(28+text.Length+bin.Count),..BitConverter.GetBytes(text.Length),.."JSON"u8,..text,..BitConverter.GetBytes(bin.Count),.."BIN\0"u8,..bin];
 }
 static void Prepared(Action<bool,string> check,Func<Action,bool> refused)
 {
  var folder=Path.Combine(Path.GetTempPath(),"mvm-spike-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);var factory=GeneralPovWeapon.MaterialFactory;var observer=GeneralPovWeapon.MaterialObserver;
  try
  {
   GeneralPovWeapon.MaterialFactory=NativeCosmeticMaterials.Create;GeneralPovWeapon.MaterialObserver=NativeCosmeticMaterials.Observe;
   object Put(string name,byte[] bytes){File.WriteAllBytes(Path.Combine(folder,name),bytes);return new{file=name,sha256=Convert.ToHexStringLower(SHA256.HashData(bytes))};}
   var values=new List<byte>();values.AddRange("MVMPOV01"u8.ToArray());values.AddRange(BitConverter.GetBytes(1));values.AddRange(BitConverter.GetBytes(0));foreach(var height in new[]{0f,20f})foreach(var x in new[]{0,0,0,1,0,0,height,1,1,1f})values.AddRange(BitConverter.GetBytes(x));
   object Clip(string name,string target)=>new{name,target,weapon="E",state="idle",byte_offset=16,frames=2,length=1.0,rate=1.0,bones=new[]{"Root"},keyed="1",reliable="1"};
   object Play(string action,string target,string clip)=>new{action,target,montage=clip,length=1.0,blend_in=0.0,blend_out=.2,segments=new[]{new{clip,start_pos=0.0,anim_start=0.0,anim_end=1.0,rate=1.0}},sections=new[]{new{name="Default",next="",time=0.0}}};
   var glow=new{name="Lamp",native_parameters=new{BlendMode=0,Colors=new Dictionary<string,object>{["Base Color"]=new{R=.01,G=.01,B=.01,A=1.0}},Scalars=new{},Properties=new{}},textures=new{}};
   var rig=Put("spike.glb",Glb());var animation=Put("a.bin",[..values]);
   object Manifest(object? changed=null)=>new
   {
    schema=SpikeLibrary.Schema,animation_binary=changed??animation,clips=new[]{Clip("Idle","arms"),Clip("Draw","arms"),Clip("Open","object")},rigs=new[]{new{code="Spike",rig,materials=new[]{glow}}},objects=new[]{new{id="spike",rig,materials=new[]{glow}}},
    first_person=new[]{new{equipment_class="E",rig="Spike",slots=new{arms_reference="Idle"},montages=new[]{Play("equip","arms","Draw")}}},
    third_person=new{held=new[]{new{equipment_class="E",@object="spike",bone="Hand",socket=new{translation_ue_cm=new[]{0,0,100}},montages=new[]{Play("plant","object","Open")}}},back=new{@object="spike",bone="Spine",socket=new{translation_ue_cm=new[]{0,50,0}}},bodies=new[]{new{equipment_class="E",slots=new{upper_idle="Hold"},montages=new[]{Play("plant","upper","P")}}},
     creatures=new[]{new{mesh="/Test/Creature",rig,run="Open",@object="spike",bone="Root",socket=new{translation_ue_cm=new[]{0,0,5}}}}},
    effects=new{first_person=new[]{Play("FXC_UseOrb","arms","Draw")},body=new[]{Play("FXC_UseOrb","upper","Body")},@object=new[]{Play("FXC_UseOrb","object","Open")}},
    world=new{lamps=new[]{new{name="Lamp",colour=new[]{4,0,0}}},light=new{fuse_seconds=45,beeps=new[]{new[]{45,1}},plant_power=new[]{new[]{0,0},new[]{1,0},new[]{2,1}}},poses=new{dropped=new{@object="spike"},planted=new{@object="spike",clip="Open",at="end"}}}
   };
   void Write(object manifest)=>File.WriteAllText(Path.Combine(folder,SpikeLibrary.ManifestFile),JsonSerializer.Serialize(manifest));
   Write(Manifest());var library=SpikeLibrary.Read(folder);
   check(library.FirstPerson["E"].Rig=="Spike"&&library.Held["E"].Montages is not null&&library.Back is {Bone:"Spine"}&&library.Bodies["E"].Slots["upper_idle"]=="Hold"&&library.HandClips.Count()==2&&library.HandRigs.Count()==1&&library.Clips.Count==1&&library.HandEffects.Montages.Length==1&&library.BodyEffects.Montages.Length==1&&library.ObjectEffects.Montages.Length==1&&library.Light.LitFrom==2,"a prepared spike is read with its hands, its places on the body and its clips");
   var dropped=SpikePresentation.WorldParts(library,new(new(),0,"dropped",0,false));var planted=SpikePresentation.WorldParts(library,new(new(),0,"planted",1,false));
   check(dropped.Length==1&&dropped[0].Vertices[2]==0&&Math.Abs(planted[0].Vertices[2]-20)<1e-4,"the planted spike is held at the end of its clip, the dropped one at rest");
   var dark=SpikePresentation.WorldParts(library,new(new(),0,"planted",0,false));Vector3 Shine(RecordedPlayers.Part part)=>NativeCosmeticMaterials.TryGet(part.Material,out var b)?b!.EmissionLinear:default;
   check(ReferenceEquals(dark[0].Vertices,planted[0].Vertices)&&Shine(planted[0]).X==4&&Shine(dark[0]).X==0&&Shine(SpikePresentation.WorldParts(library,new(new(),0,"planted",2.5,false))[0]).X==10,"only the lamp's glow changes with its flashes, not the mesh");
   check(ReferenceEquals(SpikePresentation.WorldParts(library,new(new(),0,"planted",1.02,false))[0].Material,planted[0].Material),"each brightness is one material, made once");
   check(SpikePresentation.WorldParts(library,new(new(),0,"defusing",0,true)).Length==1,"without a defuse clip the planted pose stays");
   var tilted=SpikePresentation.WorldParts(library,new(new(),0,"dropped",0,false,90));check(Math.Abs(tilted[0].Vertices[12]-dropped[0].Vertices[12]*0)<1e-3&&Math.Abs(tilted[0].Vertices[14]-dropped[0].Vertices[12])<1e-3,"a thrown spike tilts nose up with a positive pitch");
   IReadOnlyList<RecordedPlayers.Part> Held(long time)=>SpikePresentation.Mounted(library,library.Held["E"],bone=>bone=="Hand"?Matrix4x4.Identity:null,time,[("plant",1000,null)],[]);
   check(Shine(Held(1700)[0]).X==0&&Shine(Held(3500)[0]).X==4&&Math.Abs(Held(1700)[0].Vertices[2]-(100+20*.7f))<.1,"a planted spike in a body's hands plays its clip and lights up");
   var carrier=library.Carrier("/Test/Creature");check(carrier is{Joints:1,Joint:0,RunClip:{Frames:2,Own:{ } moved}}&&carrier.Hold==Matrix4x4.Identity&&Math.Abs(moved[23]-20)<1e-4&&moved[11]==0&&library.Carrier("/Test/Other") is null&&Math.Abs(library.Creatures["/Test/Creature"].Relative.M42-.05f)<1e-6,"a creature that carries the spike is read with its bone and its run");
   Write(Manifest(new{file="a.bin",sha256=new string('0',64)}));check(refused(()=>SpikeLibrary.Read(folder)),"a changed file is refused");
   Write(new{schema="other"});check(refused(()=>SpikeLibrary.Read(folder)),"another format is refused");
  }
  finally{GeneralPovWeapon.MaterialFactory=factory;GeneralPovWeapon.MaterialObserver=observer;Directory.Delete(folder,true);}
 }
}
