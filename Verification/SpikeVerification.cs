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
            {"player":1,"creature_guid":null,"start_ms":30000,"end_ms":34000,"completed":true,"x":500,"y":-600,"z":70,"site":"A"},
            {"player":2,"creature_guid":77,"start_ms":116000,"end_ms":120000,"completed":true,"x":1,"y":2,"z":3,"site":null}],
  "defuses":[{"player":3,"creature_guid":null,"start_ms":50000,"end_ms":52000,"completed":false},{"player":3,"creature_guid":null,"start_ms":60000,"end_ms":67000,"completed":true}],
  "exploded":[{"time_ms":165000,"x":1,"y":2,"z":3}]}
 """;
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Check(bool value,string name){if(!value)throw new InvalidDataException("Spike check failed: "+name);checks.Add(name);}
  bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
  Record(Check,Refused);Light(Check);Hands(Check);Prepared(Check,Refused);return checks;
 }
 static void Record(Action<bool,string> check,Func<Action,bool> refused)
 {
  var data=Data(Match);
  check(data.Carried.Count==2&&data.Dropped.Count==1&&data.Plants.Count==3&&data.Defuses.Count==2&&data.Exploded.Count==1&&data.LeftOut==1,"a dropped row without a place is left out and counted, the rest is read");
  check(data.CarrierAt(999) is null&&data.CarrierAt(1000)?.Player==1&&data.CarrierAt(19_999)?.Player==1&&data.CarrierAt(20_000) is null&&data.Carries(2,115_000)&&!data.Carries(1,115_000),"a carrier has the spike from its first to before its last millisecond");
  check(data.World.Count==2&&data.PlantedAt(33_999) is null&&data.PlantedAt(34_000) is {DefusedMs:67_000}&&data.PlantedAt(99_999) is not null&&data.PlantedAt(100_000) is null,"a planted spike stands until its round ends, and an unfinished plant puts none down");
  check(data.PlantedAt(121_000) is {Explosion.TimeMs:165_000}&&data.PlantedAt(164_999) is not null&&data.PlantedAt(165_000) is null,"a planted spike is gone when it explodes");
  check(data.PlantingBy(2,117_000) is null&&data.PlantingAt(117_000)?.CreatureGuid==77,"a creature's plant is not its player's own");
  check(Data(Match.Replace("\"end_ms\":120000}],","\"end_ms\":120000},{\"player\":0,\"start_ms\":80000,\"end_ms\":81000}],")).PlantedAt(80_000) is null,"the next carried spike ends the planted one, also where a round start is late");
  var standing=SpikePresentation.StandingAt(data,21_000);check(standing is {State:"dropped",Yaw:45}&&standing.Root==new Point3D(100,-200,30),"a dropped spike lies at its recorded place in the app's axes");
  standing=SpikePresentation.StandingAt(data,40_000,(player,time)=>player==1&&time==34_000?12:null);check(standing is {State:"planted",Yaw:12,DefuseProgress:0}&&standing.Root==new Point3D(500,600,70),"a planted spike stands at its recorded place, facing as its planter looked");
  check(SpikePresentation.StandingAt(data,51_000) is {State:"defusing",DefuseProgress:>.14 and <.15}&&SpikePresentation.StandingAt(data,53_000) is {State:"planted"}&&SpikePresentation.StandingAt(data,70_000) is {State:"defused",Light:0},"a defuse shows while it runs, a broken-off one ends, a finished one puts the light out");
  check(SpikePresentation.StandingAt(data,10_000) is null&&SpikePresentation.StandingAt(data,28_000) is null,"nothing stands in the world while a player has the spike or nothing is recorded");
  check(!SpikeData.Empty.Any&&SpikePresentation.StandingAt(SpikeData.Empty,1000) is null,"a match without the record shows no spike");
  check(refused(()=>Data("""{"schema":"mvm-spike-2"}"""))&&refused(()=>Data("{"))&&refused(()=>Data("""{"schema":"mvm-spike-1","source_replay_sha256":"cc"}""")),"another format, a cut file and another replay's record are refused");
  check(Data("""{"schema":"mvm-spike-1","carried":[{"player":9,"start_ms":1,"end_ms":2},{"player":0,"start_ms":5,"end_ms":5},{"player":0,"start_ms":"x","end_ms":5},7],"dropped":null}""") is {Any:false,LeftOut:4},"a player outside the match, an empty span and rows of another kind are left out");
 }
 static void Light(Action<bool,string> check)
 {
  check(SpikeLight.FlashesUntil(25)==25&&SpikeLight.FlashesUntil(35)==45&&SpikeLight.FlashesUntil(40)==65&&SpikeLight.FlashesUntil(45)==105,"the light flashes faster in four steps");
  check(SpikeLight.At(0)==1&&SpikeLight.At(1)==1&&SpikeLight.At(.9)==0&&SpikeLight.At(-1)==0&&SpikeLight.At(45)==1,"each flash starts bright and is dark before the next");
  check(SpikeLight.At(25.5)>.999&&SpikeLight.At(25.45)==0&&SpikeLight.At(40.125)>.999&&SpikeLight.At(40.12)==0,"the faster steps still go dark between two flashes");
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
  var body=new SpikeLibrary.Hands("E",null,new Dictionary<string,string>{["upper_idle"]="HoldUpper"},new("E","","",new Dictionary<string,string>(),[Montage("plant","upper","PlantUpper",4),Montage("plant","lower","PlantLower",4)],null,[],[]));
  var pose=SpikePresentation.BodyPoseAt(body,29_500,data,1,32_000);check(pose.Count==3&&pose[0] is {Clip:"HoldUpper",Upper:true,Loop:true,Weight:1}&&pose.Any(l=>l is {Clip:"PlantLower",Upper:false,Loop:false})&&pose.Any(l=>l is {Clip:"PlantUpper",Upper:true}),"a planting body moves its upper and lower half over its hold");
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
   var glow=new{name="Lamp",native_parameters=new{BlendMode=0,Colors=new Dictionary<string,object>{["Emissive Color"]=new{R=4.0,G=0.0,B=0.0,A=1.0}},Scalars=new{},Properties=new{BasePropertyOverrides=new{ShadingModel="EMaterialShadingModel::MSM_Unlit"}}},textures=new{}};
   var rig=Put("spike.glb",Glb());var animation=Put("a.bin",[..values]);
   object Manifest(object? changed=null)=>new
   {
    schema=SpikeLibrary.Schema,animation_binary=changed??animation,clips=new[]{Clip("Idle","arms"),Clip("Draw","arms"),Clip("Open","object")},rigs=new[]{new{code="Spike",rig,materials=new[]{glow}}},objects=new[]{new{id="spike",rig,materials=new[]{glow}}},
    first_person=new[]{new{equipment_class="E",rig="Spike",slots=new{arms_reference="Idle"},montages=new[]{Play("equip","arms","Draw")}}},
    third_person=new{held=new[]{new{equipment_class="E",@object="spike",bone="Hand",socket=new{translation_ue_cm=new[]{0,0,100}},montages=new[]{Play("plant","object","Open")}}},back=new{@object="spike",bone="Spine",socket=new{translation_ue_cm=new[]{0,50,0}}},bodies=new[]{new{equipment_class="E",slots=new{upper_idle="Hold"},montages=new[]{Play("plant","upper","P")}}}},
    world=new{lamps=new[]{"Lamp"},poses=new{dropped=new{@object="spike"},planted=new{@object="spike",clip="Open",at="end"}}}
   };
   void Write(object manifest)=>File.WriteAllText(Path.Combine(folder,SpikeLibrary.ManifestFile),JsonSerializer.Serialize(manifest));
   Write(Manifest());var library=SpikeLibrary.Read(folder);
   check(library.FirstPerson["E"].Rig=="Spike"&&library.Held["E"].Montages is not null&&library.Back is {Bone:"Spine"}&&library.Bodies["E"].Slots["upper_idle"]=="Hold"&&library.HandClips.Count()==2&&library.HandRigs.Count()==1&&library.Clips.Count==1,"a prepared spike is read with its hands, its places on the body and its clips");
   var dropped=SpikePresentation.WorldParts(library,new(new(),0,"dropped",0,0,0));var planted=SpikePresentation.WorldParts(library,new(new(),0,"planted",0,1,0));
   check(dropped.Length==1&&dropped[0].Vertices[2]==0&&Math.Abs(planted[0].Vertices[2]-20)<1e-4,"the planted spike is held at the end of its clip, the dropped one at rest");
   var dark=SpikePresentation.WorldParts(library,new(new(),0,"planted",0,0,0));Vector3 Shine(RecordedPlayers.Part part)=>NativeCosmeticMaterials.TryGet(part.Material,out var b)?b!.EmissionLinear:default;
   check(ReferenceEquals(dark[0].Vertices,planted[0].Vertices)&&Shine(planted[0]).X==4&&Math.Abs(Shine(dark[0]).X-.08f)<1e-5,"only the lamp's glow changes with its flashes, not the mesh");
   check(ReferenceEquals(SpikePresentation.WorldParts(library,new(new(),0,"planted",0,0,0))[0].Material,dark[0].Material),"each brightness is one material, made once");
   check(SpikePresentation.WorldParts(library,new(new(),0,"defusing",0,0,.6)).Length==1,"without a defuse clip the planted pose stays");
   Write(Manifest(new{file="a.bin",sha256=new string('0',64)}));check(refused(()=>SpikeLibrary.Read(folder)),"a changed file is refused");
   Write(new{schema="other"});check(refused(()=>SpikeLibrary.Read(folder)),"another format is refused");
  }
  finally{GeneralPovWeapon.MaterialFactory=factory;GeneralPovWeapon.MaterialObserver=observer;Directory.Delete(folder,true);}
 }
}
