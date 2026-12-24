using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What abilities and shots leave in the world of a match on a PC that has none of the developer's private files. Made-up players,
// recorded objects and effect files; no replay, game data, window or graphics card is used.
static class WorldEffectsVerification
{
 const long Duration=20000;const string Folder="MVM_NATIVE_VFX_DIR",Build="++Ares-Core+release-99.01",Orb="/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q_Heal_HealPool_High";
 static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
 static JsonObject Node(object value)=>JsonSerializer.SerializeToNode(value)!.AsObject();
 static JsonObject Thing(int id,string path,string kind,double x,double y,double z,long start=0,long end=Duration,int character=0)=>Node(new{actor_guid=id,class_path=path,archetype_path="Default__X",kind,start_ms=start,end_ms_exclusive=end,end_recorded=true,location_source_cm=new[]{x,y,z},rotation_source_deg=new{pitch=0,yaw=0,roll=0},rotation_basis="recorded",effect_context_character_guid=character});
 static ReplayFrame At(long time,double x,double y,double z)=>new(time,new(x,y,z,0,0,0,90),0,0,false,false,"world effects check",Pov:PovKind.None);
 // One made-up match, the app's open match until it is disposed. prepared = the folder of its prepared effects.
 sealed class Opened:IDisposable
 {
  readonly ReplayPack before=ReplayPacks.Active;readonly ReplayRosterVerification.Sample sample;readonly string? folder=Environment.GetEnvironmentVariable(Folder);
  internal Opened(string teams,string[] agents,JsonObject[] things,JsonObject[]? stays=null,JsonObject[]? effects=null,string? prepared=null,(int Killer,int Victim)[]? kills=null)
  {
   sample=new(teams,kills??[]);for(var i=0;i<agents.Length;i++){var p=sample.Match["players"]![i]!;p["agent_codename"]=agents[i];p["agent_name"]=agents[i];}
   JsonObject Layer(string name,object data,object counts){var bytes=JsonSerializer.SerializeToUtf8Bytes(data);File.WriteAllBytes(Path.Combine(sample.Root,name),bytes);return Node(new{file=name,sha256=Sha(bytes),counts});}
   var pack=sample.Read(m=>
   {
    var layers=m["layers"]!.AsObject();var replay=new string('a',64);
    layers["abilities"]=Layer("ability-data.json",new{schema="mvm-ability-data-1",source_replay_sha256=replay,duration_ms=Duration,objects=things,equipment=Array.Empty<int>(),realm_intervals=stays??[]},new{objects=things.Length,equipment=0,realms=stays?.Length??0,kinds=things.GroupBy(t=>(string)t["kind"]!).ToDictionary(g=>g.Key,g=>g.Count())});
    if(effects is not null)layers["recorded_effects"]=Layer("recorded-effects.json",new{schema="mvm-recorded-ability-effects-1",source_replay_sha256=replay,duration_ms=Duration,participants=teams.Select((_,i)=>new{character_guid=100+i,player=i}),effects=effects.OrderBy(e=>(long)e["time_ms"]!),resources=Array.Empty<int>()},new{effects=effects.Length,resources=0});
   });
   Environment.SetEnvironmentVariable(Folder,prepared??Path.Combine(sample.Root,"nothing-prepared"));ReplayPacks.Activate(pack);
  }
  public void Dispose(){ReplayPacks.Activate(before);Environment.SetEnvironmentVariable(Folder,folder);sample.Dispose();}
 }
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  WithoutIsoFiles(Require);EveryUltimate(Require);IsoFromPrepared(Require);ReadByTwoThreads(Require);ShotsOnWalls(Require);HitsAfterATeleport(Require);
  return lines;
 }
 // A player is hit at 1010 ms where he stood until his teleport at 1000 ms, 12 m away.
 static void HitsAfterATeleport(Action<bool,string> require)
 {
  Point3D? Root(int player,long time)=>player!=1||time<0?null:time<1000?new(0,0,100):new(1200,0,300);
  ShotEvents.Impact Hit(double x,double y,double z,int victim=1)=>new(new(x,y,z),new(1,0,0),101,victim,"Spine4","normal",40,false,false,500,0);
  require(ShotEvents.OnBody(Hit(5,20,160),1010,Root)==new Point3D(1205,20,360),"A hit judged at the place a teleported player just left splashes on his body where he is");
  require(ShotEvents.OnBody(Hit(5,20,160),900,Root)==new Point3D(5,20,160)&&ShotEvents.OnBody(Hit(1205,20,360),1010,Root)==new Point3D(1205,20,360)&&ShotEvents.OnBody(Hit(5,20,160),1500,Root)==new Point3D(5,20,160)&&ShotEvents.OnBody(Hit(5,20,160,-1),1010,Root)==new Point3D(5,20,160)&&ShotEvents.OnBody(Hit(5,20,160),1010,(_,_)=>null)==new Point3D(5,20,160),"Every other hit stays at its recorded point");
 }
 // Reyna's orb has nothing to do with Iso's private files, which no downloaded copy holds.
 static void WithoutIsoFiles(Action<bool,string> require)
 {
  using var match=new Opened("AB",["Vampire","Wushu"],[Thing(1,Orb,"world_object",100,200,50,1000,4000)]);
  require(AbilityPresentation.Available&&!AbilityPresentation.IsoAssets,"Recorded abilities are shown without Iso's private files");
  var world=AbilityPresentation.LoadBundled();require(world.RealmParts==0&&world.Sample(At(2000,0,0,0)).Count==0,"Reyna's soul orb without its prepared effect is left out, not shown as a ball");
  var off=Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF");Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");
  try{require(world.Sample(At(2000,0,0,0)) is [{Pose:"reyna_soul_orb_reconstructed",Root:{X:100,Y:-200,Z:50}}]&&world.Sample(At(4000,0,0,0)).Count==0,"With the game's own effects switched off the orb is a ball at its recorded place for its recorded time");}
  finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);}
 }
 // Two arenas stand for the whole match; both ultimates of the match are fought in the first one.
 const string Ult="/Game/Characters/Sequoia/S0/Ability_X/",ArenaClass=Ult+"Actor_Sequoia_X_StandardArena";
 static JsonObject Stay(int player,int arena,long start,long end)=>Node(new{player_index=player,character_guid=100+player,arena_guid=arena,start_ms=start,end_ms_inclusive=end,sample_count=2});
 static JsonObject[] Arenas()=>[Thing(10,ArenaClass,"iso_arena",-50000,0,-50000),Thing(11,ArenaClass,"iso_arena",-50000,20000,-50000),Thing(12,Ult+"Cover","iso_cover",-49500,300,-50000),Thing(13,Ult+"Cover","iso_cover",-49500,20300,-50000)];
 static NativeVfx.RecordedEffect Played(long time,int player,string path,long? stop=null)=>new(time,100+player,player,"play",(int)time+player,path,"recorded",stop,null,null,null,null,0);
 static void EveryUltimate(Action<bool,string> require)
 {
  using(var opened=new Opened("AB",["Sequoia","Wushu"],Arenas(),[Stay(0,10,3014,6000),Stay(1,10,3030,5500),Stay(0,10,13014,16000),Stay(1,10,13040,15000)]))
  {
   var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();NativeVfx.RecordedEffect first=Played(3000,0,NativeVfxScene.IsoWhileInArena,6000),second=Played(13000,0,NativeVfxScene.IsoWhileInArena,16000);
   var ults=NativeVfxScene.IsoUltsForEffects([first,Played(3010,1,NativeVfxScene.IsoWhileInArena,5500),Played(5600,0,NativeVfxScene.IsoFromArena),second,Played(13010,1,NativeVfxScene.IsoWhileInArena,15000)],data,match);
   require(ults is [{Caster:0,Victim:1,ArenaGuid:10,ArrivalMs:3000,DepartureMs:5600,RealmStartMs:3014},{Caster:0,Victim:1,ArenaGuid:10,ArrivalMs:13000,DepartureMs:16000,RealmStartMs:13014}],"Every ultimate of a match is found, each with its own times");
   require(data.RealmUseAt(10,3000) is null&&data.RealmUseAt(10,4000)==(3014,6000)&&data.RealmUseAt(10,12000)==(3014,6000)&&data.RealmUseAt(10,14000)==(13014,16000)&&data.RealmUseAt(11,14000) is null,"An arena that is used again starts anew");
   require(NativeVfxScene.RealmStop(data,first)==6000&&NativeVfxScene.RealmStop(data,second)==16000,"An effect without a recorded end stops with its own ultimate");
   var arena=data.WorldObjects[0];RecordedPlayers.Part[] wall=[new(new float[36],[0,1,2],new EmissiveMaterial(),true,false,true)];int Covers(long time)=>IsoCoverPresentation.Place(data,arena,time,wall,"check").Count(x=>x.Guid==12);
   require(Covers(3014+879)==0&&Covers(3014+880)==1&&Covers(8000)==0&&Covers(13014+879)==0&&Covers(13014+880)==1&&Covers(16001)==0&&IsoCoverPresentation.Place(data,data.WorldObjects[1],13900,wall,"check").Count==0,"The covers rise in every ultimate, only in the arena that is used");
  }
  using(var opened=new Opened("AB",["Sequoia","Sequoia"],Arenas(),[Stay(0,10,3014,6000),Stay(1,10,3014,6000)]))
  {
   NativeVfx.RecordedEffect[] together=[Played(1000,0,NativeVfxScene.IsoEquippedIdle,1500),Played(2000,1,NativeVfxScene.IsoEquippedIdle,3000),Played(3000,0,NativeVfxScene.IsoWhileInArena,6000),Played(3000,1,NativeVfxScene.IsoWhileInArena,6000)];
   require(NativeVfxScene.IsoUltsForEffects(together,AbilityData.LoadBundled(),MatchData.LoadBundled()) is [{Caster:1,Victim:0}],"When both players are Iso, the one who held the ultimate last cast it");
  }
 }
 // An effect set as the preparation writes it, for one agent, with a box, two pictures and made-up materials.
 const string Box="/Game/T/Box",IsoOrb="/Game/Characters/Sequoia/S0/Ability_E/GameObject_Sequoia_E_Orb";
 static byte[] Picture(int side,Func<int,int,byte> grey)
 {
  var px=new byte[side*side*4];for(var i=0;i<px.Length;i+=4){px[i]=px[i+1]=px[i+2]=grey(i/4%side,i/4/side);px[i+3]=255;}
  var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,px,side*4)));using var file=new MemoryStream();png.Save(file);return file.ToArray();
 }
 // One particle that is there all the time.
 static JsonObject Emitter(string name,string material,string? mesh=null,bool over=false)
 {
  var e=JsonNode.Parse("""{"required":{"type":"ParticleModuleRequired","properties":{"bUseLocalSpace":true,"EmitterDuration":4.0,"EmitterLoops":0}},"spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,"modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[4],"Op":1,"EntryCount":1,"EntryStride":1}}}}]}""")!.AsObject();
  e["emitter"]=name;e["required"]!["properties"]!["Material"]=Node(new{ObjectPath=material+".0"});if(mesh is not null)e["typedata"]=Node(new{type="ParticleModuleTypeDataMesh",properties=new{Mesh=new{ObjectPath=mesh+".0"},bOverrideMaterial=over}});return e;
 }
 static JsonObject Paint(string blend,string vector,double r,double g,double b,string? parameter=null,string? file=null)=>Node(new{blend="EBlendMode::BLEND_"+blend,shading="EMaterialShadingModel::MSM_Unlit",vectors=new Dictionary<string,object>{[vector]=new{R=r,G=g,B=b,A=1}},textures=parameter is null?new Dictionary<string,object>():new(){[parameter]=new{path="/Game/T/"+file,file}}});
 static void Prepare(string root)
 {
  var agent=Path.Combine(root,"Sequoia");Directory.CreateDirectory(agent);File.WriteAllBytes(Path.Combine(agent,"box.glb"),ScreenPropsVerification.TestGlb());
  File.WriteAllBytes(Path.Combine(agent,"mask.png"),Picture(2,(x,y)=>(byte)(x==0?0:255)));File.WriteAllBytes(Path.Combine(agent,"dot.png"),Picture(8,(x,y)=>(byte)(x is>2 and<5&&y is>2 and<5?255:0)));
  static JsonObject Fx(string name)=>Node(new{name,type="ParticleSystemComponent",particle="/Game/T/PS_"+name});static JsonObject System_(params JsonObject[] emitters)=>new(){["emitters"]=new JsonArray([..emitters])};
  var bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-native-vfx-1",
   materials=new Dictionary<string,object>{["/Game/T/Plain"]=Paint("Opaque","Color",.2,.4,.6),["/Game/T/Ring"]=Paint("Additive","Color",1,1,1),["/Game/T/Frame"]=Paint("Translucent","InnerFrameColor",3,2,1,"OpacityBig","mask.png"),["/Game/T/Dot"]=Paint("Translucent","Color",1,1,1,"Texture","dot.png"),["/Game/T/Card"]=Paint("Translucent","Color",1,1,1,"__referenced__Shape","dot.png")},
   meshes=new Dictionary<string,object>{[Box]=new{glb=true,file="box.glb",slots=new string?[]{"/Game/T/Plain",null}}},
   particles=new Dictionary<string,object>{["/Game/T/PS_Wall"]=System_(Emitter("Wall Background","/Game/T/Ring",Box),Emitter("Something else","/Game/T/Plain",Box,true)),["/Game/T/PS_Shield"]=System_(Emitter("FrameAll","/Game/T/Frame",Box,true),Emitter("Sparks","/Game/T/Dot")),["/Game/T/PS_Orb"]=System_(Emitter("Core","/Game/T/Dot"),Emitter("Glow","/Game/T/Card"))},
   actors=new Dictionary<string,object>
   {
    [ArenaClass]=new{components=new object[]{new{name="Ground",type="StaticMeshComponent",mesh=Box,location=new{X=0,Y=0,Z=10},scale=new{X=2,Y=2,Z=0}},new{name="Hidden",type="StaticMeshComponent",mesh=Box,hidden=true},new{name="Ring",type="StaticMeshComponent",mesh=Box,materials=new[]{"/Game/T/Ring"}}}},
    [NativeVfxScene.IsoWallVfx]=new{components=new[]{Fx("Wall")}},[IsoOrb]=new{components=new[]{Fx("Orb")}},[NativeVfxScene.IsoShieldEffect]=new{components=Array.Empty<object>(),hud=new[]{new{component="Shield",particle="/Game/T/PS_Shield",perspective="3P",key="EmitterTemplate3P",emitter_offset=new{X=0,Y=0,Z=101.5}}}}
   }});
  File.WriteAllBytes(Path.Combine(agent,"native-vfx.json"),bytes);
  File.WriteAllText(Path.Combine(root,EffectSets.Manifest),JsonSerializer.Serialize(new{schema=EffectSets.Schema,replay_builds=new[]{Build},agents=new[]{new{code="Sequoia",manifest="Sequoia/native-vfx.json",sha256=Sha(bytes),bytes=bytes.Length,classes_in_game=4,classes_exported=4}},left_out=Array.Empty<object>(),files=Array.Empty<object>()}));
 }
 // Iso's arena, its walls, his shield and his orb without the app's private files: drawn from the prepared effects, or named as missing.
 static void IsoFromPrepared(Action<bool,string> require)
 {
  JsonObject[] things=[..Arenas(),Thing(30,IsoShield,"iso_shield",0,0,0,1000,9000,100),Thing(31,IsoOrb,"iso_orb",300,400,100,1000,9000),Thing(32,IsoOrb+"_Other","iso_orb",300,400,100,1000,9000)];JsonObject[] stays=[Stay(0,10,3014,9000),Stay(1,10,3030,9000)];
  ReplayFrame Inside(long time)=>At(time,-50000,100,-49900);ReplayFrame Outside(long time)=>At(time,0,0,500);var folder=Path.Combine(Path.GetTempPath(),"mvm-world-effects-"+Guid.NewGuid().ToString("N"));
  using(var bare=new Opened("AB",["Sequoia","Wushu"],things,stays))
   require(AbilityPresentation.LoadBundled() is var none&&none.ArenaShown(Inside(4500)) is null&&none.Sample(Inside(4500)).Count==0,"Without prepared effects no arena is drawn and the map keeps its own light");
  Directory.CreateDirectory(folder);
  try
  {
   Prepare(folder);using var match=new Opened("AB",["Sequoia","Wushu"],things,stays,prepared:folder,kills:[(1,0)]);var world=AbilityPresentation.LoadBundled();var vfx=NativeVfx.LoadBundled();
   var ground=NativeVfxScene.IsoArenaParts(vfx,ArenaClass);require(ground is [{Blend:false,OpaqueAlpha:true} floor]&&floor.Vertices[..3].Zip(new[]{-170f,-100f,10f},(a,b)=>Math.Abs(a-b)).All(d=>d<.01)&&floor.Vertices[5]>.99&&IsoNativeMaterials.TryGet(floor.Material,out var light)&&light is {Textured:false}&&(light.Emission-new System.Numerics.Vector3(.2f,.4f,.6f)).Length()<1e-4,"The arena is its visible meshes where the class puts them, in their own colour");
   var frame=NativeVfxScene.IsoShieldParts(vfx);var alpha=new byte[16];if(frame is [{Material:EmissiveMaterial{Brush:ImageBrush{ImageSource:BitmapSource mask}}},..])mask.CopyPixels(alpha,8,0);
   require(frame is [{Blend:true,OpaqueAlpha:false},_]&&alpha[3]==0&&alpha[7]==255&&Math.Abs(frame[0].Vertices[2]-101.5)<.01,"The shield is its frame mesh, clear between the lines");
   require(world.ArenaShown(Inside(4500)) is {ActorGuid:10}&&world.ArenaShown(Outside(4500)) is null,"The arena's light is used only inside it");
   require(world.Sample(Inside(4500)).Select(i=>i.Pose).SequenceEqual(["iso_arena_prepared_meshes","iso_cover_prepared_mesh","iso_shield_prepared_frame"])&&world.Sample(Inside(3500)).All(i=>i.Pose!="iso_cover_prepared_mesh"),"Arena, walls and shield are drawn from the prepared effects at their times");
   var wearer=MatchData.LoadBundled().Sample(0,4500)!.Value.NativeRootCm;require(world.Sample(Outside(4500)) is [{Pose:"iso_shield_prepared_frame"} worn]&&Math.Abs(worn.Root.X-wearer.X)<.01&&Math.Abs(worn.Root.Z-(wearer.Z-RecordedSecondActor.CapsuleHalfHeightCm))<.01,"The shield is around the player who wears it");
   require(world.Sample(Outside(4500)with{PovCharacterGuid=100}).Count==0&&world.Sample(Outside(5500)).Count==0&&world.Sample(Outside(999)).Count==0,"It is not in the wearer's own view, not on a dead player and not there before its recorded start");
   NativeVfxScene.Part[] Of(ReplayFrame at,string source)=>[..NativeVfxScene.World(at).Where(p=>p.Source.StartsWith(source,StringComparison.Ordinal))];
   var orb=Of(Outside(4500),IsoOrb);require(orb.Length==1&&Math.Abs(orb[0].Vertices.Where((_,i)=>i%12==0).Average()-300)<1&&Math.Abs(orb[0].Vertices.Where((_,i)=>i%12==1).Average()+400)<1&&Of(Outside(9000),IsoOrb).Length==0,"The orb is drawn at its recorded place; a sprite without its own picture is left out");
   require(Of(Outside(4500),NativeVfxScene.IsoShieldEffect).Length==1&&Of(Outside(4500)with{PovCharacterGuid=100},NativeVfxScene.IsoShieldEffect).Length==0,"The shield's sparks follow its frame");
   require(EffectCoverage.Current() is {Actors:7,Drawn:6,Left:[{Kind:"iso_orb",Count:1,Reason:EffectCoverage.NotInData}]},"What of Iso cannot be drawn is counted");
  }
  finally{Directory.Delete(folder,true);}
  require(MatchGaps.ForIso(["iso_arena","iso_shield","iso_orb"],["iso_orb"]).ToArray() is [{Kind:MatchGaps.Iso,Mark:GapMark.BestGuess,Text:"Iso's arena, shield"},{Mark:GapMark.Missing,Text:"Iso's orb"}]&&!MatchGaps.ForIso([],[]).Any(),"The match's list says what of Iso is shown and what is missing");
 }
 // The drawing thread and the worker that lists what a match has ask the same set for pictures and meshes at the same time.
 static void ReadByTwoThreads(Action<bool,string> require)
 {
  var folder=Path.Combine(Path.GetTempPath(),"mvm-shared-effects-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   Prepare(folder);var agent=Path.Combine(folder,"Sequoia");var file=Path.Combine(agent,"native-vfx.json");var set=JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();const int many=1500;
   for(var i=0;i<many;i++)set["materials"]!["/Game/T/Many"+i]=Paint("Translucent","Color",1,1,i%7);var bytes=JsonSerializer.SerializeToUtf8Bytes(set);File.WriteAllBytes(file,bytes);
   var vfx=new NativeVfx([new EffectSets.Source(agent,"native-vfx.json",Sha(bytes),"Sequoia",Build)]);const int threads=4;var seen=new NativeVfx.Surface?[threads,many*2];var smokes=0;using var start=new Barrier(threads);var failed=new Exception?[threads];
   var all=Enumerable.Range(0,threads).Select(n=>new Thread(()=>
   {
    try{start.SignalAndWait();for(var i=0;i<many;i++){var name="/Game/T/Many"+i;seen[n,i*2]=vfx.SurfaceFor(name);seen[n,i*2+1]=vfx.SpriteSurfaceFor(name);if(vfx.SmokeLookFor(name) is not null||vfx.ScreenBuff(name) is not null||vfx.Trail(name) is not null)Interlocked.Increment(ref smokes);using(NativeVfx.EnterAudit(true))vfx.SurfaceFor(name);_=vfx.Mesh(Box);}}
    catch(Exception error){failed[n]=error;}
   })).ToArray();foreach(var t in all)t.Start();foreach(var t in all)t.Join();
   require(failed.All(e=>e is null)&&smokes==0&&Enumerable.Range(0,many*2).All(i=>seen[0,i] is { } first&&Enumerable.Range(1,threads-1).All(n=>ReferenceEquals(seen[n,i],first))),"Effects read by several threads at once are read whole, and every thread gets the same picture");
  }
  finally{Directory.Delete(folder,true);}
 }
 const string IsoShield="/Game/Characters/Sequoia/S0/Ability_E/GameObject_Sequoia_E_Shield";
 // Shots in a made-up room: a crate behind a window on one side, a thing whose name says nothing on the other.
 static MeshGeometry3D Panel(double x){var m=new MeshGeometry3D{Positions=[new(x,-900,-900),new(x,900,-900),new(x,900,900),new(x,-900,900)],TriangleIndices=[0,1,2,0,2,3]};m.Freeze();return m;}
 static void PrepareHits(string root,bool marks=false)
 {
  Prepare(root);var agent=Path.Combine(root,"Sequoia");var file=Path.Combine(agent,"native-vfx.json");var set=JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
  static JsonObject Once(string material){var e=Emitter("Burst",material);var p=e["required"]!["properties"]!;p["EmitterLoops"]=1;p["EmitterDuration"]=.1;e["modules"]![0]!["properties"]!["Lifetime"]!["Table"]!["Values"]=new JsonArray(.5);return e;}
  foreach(var (name,emitters) in new (string,JsonObject[])[]{("Wood",[Once("/Game/T/Dot")]),("Stone",[Once("/Game/T/Dot"),Once("/Game/VFX/Materials/HotCrack_RDF")]),("Splash",[Once("/Game/T/Dot")]),("Crack",[Once("/Game/VFX/Materials/HotCrack_RDF")])})set["particles"]!["/Game/T/PS_"+name]=new JsonObject{["emitters"]=new JsonArray([..emitters])};
  set["materials"]!["/Game/VFX/Materials/HotCrack_RDF"]=Paint("Translucent","Color",1,1,1,"Texture","dot.png");
  // A hole: the grey that leaves a wall alone, black in the middle, and one white corner.
  File.WriteAllBytes(Path.Combine(agent,"hole.png"),Picture(8,(x,y)=>(byte)(x is>2 and<5&&y is>2 and<5?0:x==0&&y==0?255:128)));
  set["materials"]!["/Game/T/Hole"]=Node(new{blend="EBlendMode::BLEND_Modulate2x",shading="EMaterialShadingModel::MSM_DefaultLit",textures=new{},texture_params=new{Emissive_Base=new{path="/Game/T/hole",file="hole.png",srgb=false}}});
  var bytes=JsonSerializer.SerializeToUtf8Bytes(set);File.WriteAllBytes(file,bytes);object holes=marks?new{Wood=new{materials=new[]{"/Game/T/Hole"},distance_curve="/Game/T/Far",DecalSize=10,LifeSpan=10,FadeOutTime=1,RandomRotationAngleRange=180}}:new{};
  Directory.CreateDirectory(Path.Combine(agent,"impacts"));static object Fx(string name,string? curve=null)=>new{particle="/Game/T/PS_"+name,distance_curve=curve,orientation="EAresHitImpactParticleOrientation::Normal"};
  File.WriteAllBytes(Path.Combine(agent,WallImpacts.FileName),JsonSerializer.SerializeToUtf8Bytes(new{schema=WallImpacts.Schema,replay_builds=new[]{Build},surface_names=new Dictionary<string,string>(),
   classes=new Dictionary<string,object>{["/Game/T/Through"]=new{particles=new{Concrete=Fx("Splash")}},["/Game/T/Stop"]=new{particles=new{Default=Fx("Splash"),Concrete=Fx("Stone","/Game/T/Far"),Wood=Fx("Wood"),Metal=Fx("Crack")},marks=holes}},
   curves=new Dictionary<string,object>{["/Game/T/Far"]=new{Keys=new[]{new{Time=0,Value=1,InterpMode="RCIM_Linear"},new{Time=1000,Value=3,InterpMode="RCIM_Linear"}}}},
   bullets=new Dictionary<string,object>{["/Game/T/Bullet"]=new{entry="/Game/T/Through",stop="/Game/T/Stop"}},guns=new Dictionary<string,object>{["AK"]=new{FiringState_GEN_VARIABLE="/Game/T/Bullet"}}}));
  var manifest=JsonNode.Parse(File.ReadAllBytes(Path.Combine(root,EffectSets.Manifest)))!;var row=manifest["agents"]![0]!;row["sha256"]=Sha(bytes);row["bytes"]=bytes.Length;File.WriteAllText(Path.Combine(root,EffectSets.Manifest),manifest.ToJsonString());
 }
 static void ShotsOnWalls(Action<bool,string> require)
 {
  require(WallImpacts.SurfaceOf("Sand_M3_CobbleStoneSand_MI")=="Sand"&&WallImpacts.SurfaceOf("Box_7_M0_RebelMetalCrates_MI")=="Metal"&&WallImpacts.SurfaceOf("Crate_1_M0_Wood_MI")=="Wood"&&WallImpacts.SurfaceOf("Adobe_M0_AdobeFlatWall_MI")=="Concrete"&&WallImpacts.SurfaceOf("Moped_0_M0_A_MI") is null&&WallImpacts.SurfaceOf(null) is null,"The kind of a wall is read from the name of its material");
  require(!WallImpacts.Stops("Vista_2_M0_MoutainsA_MI",false)&&!WallImpacts.Stops("Decal_1_GraffitiB_M1",false)&&!WallImpacts.Stops("Foliage_0_M0_MI",true)&&WallImpacts.Stops("Foliage_0_M0_MI",false)&&WallImpacts.Stops("Fence_0_M0_MI",true)&&WallImpacts.Stops(null,true),"The far backdrop, pictures on walls and cut-out leaves do not stop a bullet");
  JsonObject[] orb=[Thing(1,Orb,"world_object",100,200,50,1000,4000)];using(var bare=new Opened("AB",["Sequoia","Wushu"],orb))require(WallImpacts.Current is null,"Without prepared effects shots leave the walls as they are");
  var folder=Path.Combine(Path.GetTempPath(),"mvm-wall-hits-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   PrepareHits(folder);using var match=new Opened("AB",["Sequoia","Wushu"],orb,prepared:folder);
   var looks=WallImpacts.Current;if(looks is null)throw new InvalidDataException("The hit effects of the prepared set are read");require(looks.LongestMs==500&&looks.Guns.SequenceEqual(["AK"]),"The hit effects of the prepared set are read by gun");
   var room=WorldRays.Of("room",[(Panel(500),"Glass_M0_MI",false),(Panel(1000),"Crate_1_M0_Wood_MI",true),(Panel(-1000),"Moped_0_M0_A_MI",true)]);
   static ShotEvents.Shot Shot(long time,int id,string gun,Vector3D[] bullets,params ShotEvents.Impact[] hits)=>new(time,id,0,100,gun,300,"primary",10,null,null,new(0,0,0),0,0,new(1,0,0),bullets,hits);
   var shot=Shot(5000,1,"Vandal",[new(1,0,0),new(-1,0,0),new(0,1,0)]);var body=Shot(5000,2,"Vandal",[new(1,0,0)],new ShotEvents.Impact(new(300,0,0),new(-1,0,0),101,1,"Head","headshot",100,false,false,300,0));
   require(looks.Of(shot,room) is [{Projectile:0,Surface:"Wood",At.X:>999.9 and<1000.1,Normal.X:<-.99},{Projectile:1,Surface:"Concrete",At.X:<-999.9 and>-1000.1,Normal.X:>.99}],"Every bullet hits the first wall in its way, past the window; a wall that does not tell is stone, never the splash for the unknown");
   require(looks.Of(body,room).Count==0&&looks.Of(Shot(5000,3,"Classic",[new(1,0,0)]),room).Count==0,"A bullet that hit somebody makes no hole in the wall behind, and a gun without data none at all");
   require(looks.Of(shot,WorldRays.Of("tin",[(Panel(1000),"Metal_M0_MI",true)])) is [{Surface:"Concrete"}],"A surface whose effect cannot be drawn is shown as stone, and another map is looked at anew");
   (double,Vector3D)? Door(double time,Point3D from,Vector3D way,double range)=>time<6000&&way.X>.5&&range>700?(700d,new Vector3D(-1,0,0)):null;
   require(looks.Of(Shot(5000,6,"Vandal",[new(1,0,0),new(-1,0,0)]),room,Door) is [{Surface:"Concrete",At.X:>699.9 and<700.1,Mark:null},{At.X:<-999.9}]&&looks.Of(Shot(6000,7,"Vandal",[new(1,0,0)]),room,Door) is [{Surface:"Wood"}],"A door or a wall that breaks stops a bullet as long as it stands");
   IReadOnlyList<NativeVfxScene.Part> At_(long time)=>NativeVfxScene.WallHits(At(time,0,0,0),looks,room,[shot]);var seen=At_(5100);var wood=seen.Where(p=>p.Source.Contains("PS_Wood",StringComparison.Ordinal)).ToArray();var stone=seen.Where(p=>p.Source.Contains("PS_Stone",StringComparison.Ordinal)).ToArray();
   static double Tall(NativeVfxScene.Part p)=>p.Vertices.Where((_,i)=>i%12==2).Max()-p.Vertices.Where((_,i)=>i%12==2).Min();
   require(seen.Count==2&&wood is [{ } chips]&&stone is [{ } dust]&&Math.Abs(chips.Vertices[0]-1000)<5&&Math.Abs(dust.Vertices[0]+1000)<5&&Tall(chips)>.1&&Math.Abs(Tall(dust)/Tall(chips)-3)<.05,"The hits are drawn on their walls, as large as the game makes them at that distance, without the crack this app cannot draw");
   require(At_(4999).Count==0&&At_(5500).Count==0&&NativeVfxScene.WallHits(At(5100,0,0,0)).Count==0,"They are there from the shot until they end, and only on the real map of the match");
   var marked=Path.Combine(folder,"marked");Directory.CreateDirectory(marked);PrepareHits(marked,true);var bundle=Path.Combine(marked,"Sequoia");
   var holes=new WallImpacts(bundle,new NativeVfx([new EffectSets.Source(bundle,"native-vfx.json",Sha(File.ReadAllBytes(Path.Combine(bundle,"native-vfx.json"))),"Sequoia",Build)]));
   NativeVfxScene.Part[] Holes(long time,ShotEvents.Shot fired)=>[..NativeVfxScene.WallHits(At(time,0,0,0),holes,room,[fired]).Where(p=>p.Kind=="wall_mark")];
   var hole=Holes(5100,shot);require(looks.MarksMs==0&&holes.MarksMs==10000&&hole is [{Alpha:1,Additive:false,Indices.Length:96} one]&&one.Vertices[0] is >999 and<1000&&Math.Abs(one.Vertices.Where((_,i)=>i%12==1).Select(y=>(double)y*y).Zip(one.Vertices.Where((_,i)=>i%12==2).Select(z=>(double)z*z),(y,z)=>y+z).Max()-1800)<1,"A bullet leaves the game's mark flat on the wall it hits, as large as the game makes it at that distance");
   require(hole[0].Surface is {Width:8} picture&&picture.Bgra[(3*8+3)*4+3]==255&&picture.Bgra[(6*8+6)*4+3]==0&&picture.Bgra[3]==0&&hole[0].Emission==default,"A picture that multiplies the wall darkens it where it is dark and leaves it alone elsewhere");
   require(Holes(14500,shot) is [{Alpha:>.49f and<.51f}]&&Holes(15000,shot).Length==0&&Holes(4999,shot).Length==0,"The mark stays as long as in the game and fades at the end");
   var edge=Holes(5100,Shot(5000,4,"Vandal",[new Vector3D(1000,890,0)/Math.Sqrt(1000*1000+890*890)]));require(edge is [{Indices.Length:>0 and<96} cut]&&cut.Indices.All(i=>Math.Abs(cut.Vertices[i*12+1])<900.01),"A mark ends where its wall ends");
   ReplayFrame away=At(5100,0,0,0) with{Camera=new(0,0,0,-90,0,0,90)};ShotEvents.Shot[] burst=[shot,Shot(5050,5,"Vandal",[new Vector3D(1000,100,0)/Math.Sqrt(1000*1000+100*100)])];int Marks(ReplayFrame frame,bool all)=>NativeVfxScene.WallHits(frame,holes,room,burst,all).Count(p=>p.Kind=="wall_mark");
   require(NativeVfxScene.WallHits(At(5100,0,0,0),holes,room,burst) is [{Kind:"wall_mark",Indices.Length:192} both,..]&&both.Vertices.Length==2*25*12&&both.Indices.Max()==49,"Marks with the same picture are drawn as one, before everything see-through");
   require(Marks(away,false)==0&&Marks(away,true)==1&&NativeVfxScene.WallHits(away,holes,room,burst).Count==NativeVfxScene.WallHits(At(5100,0,0,0),holes,room,burst).Count-1,"A mark behind the camera costs nothing, and a traced picture still has it");
   MatchRound[] rounds=[new(1,1000,5040),new(2,5045,9000)];require(NativeVfxScene.RoundStart(rounds,5044)==1000&&NativeVfxScene.RoundStart(rounds,5045)==5045&&NativeVfxScene.RoundStart(rounds,500)==0&&NativeVfxScene.WallHits(At(5100,0,0,0),holes,room,burst,false,NativeVfxScene.RoundStart(rounds,5100)) is [{Kind:"wall_mark",Indices.Length:96},..]&&NativeVfxScene.WallHits(At(5100,0,0,0),holes,room,[shot],false,5045).Count==0,"A round begins without the marks of the one before");
   var ahead=NativeVfxScene.View.Of(new(0,0,0,0,0,0,90));require(NativeVfxScene.MarkSeen(ahead,new(0,-1000,0),3,90)&&!NativeVfxScene.MarkSeen(ahead,new(0,1000,0),3,90)&&NativeVfxScene.MarkSeen(ahead,new(0,2,0),3,90)&&!NativeVfxScene.MarkSeen(ahead,new(0,-30000,0),3,90)&&NativeVfxScene.MarkSeen(ahead,new(0,-30000,0),3,20),"Only marks behind the camera or below half a pixel are left out");
   require(NativeVfxScene.Joined([],seen).Count==2&&NativeVfxScene.Joined(seen,[]).Count==2&&NativeVfxScene.Joined(seen,seen).Count==4,"They are drawn together with the abilities");
  }
  finally{Directory.Delete(folder,true);}
  require(MatchGaps.ForWallHits(true,true).ToArray() is [{Kind:MatchGaps.WallHits,Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"bullet holes"}]&&MatchGaps.ForWallHits(true,true,true).ToArray() is [_,{Mark:GapMark.BestGuess,Text:"bullet holes"}]&&MatchGaps.ForWallHits(true,false).ToArray() is [{Mark:GapMark.Missing}]&&MatchGaps.ForWallHits(false,true).ToArray() is [{Mark:GapMark.Missing}],"The match's list says that hits on walls are guessed, and so are bullet holes when their marks are prepared");
 }
}
