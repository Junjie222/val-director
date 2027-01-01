using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Ability effects for any match from sets prepared on this PC: which set and game version is used, what happens to a changed file, the
// first-person arms put together from several agents, a plain ball for an untranslated smoke, and what is named as not shown. Made-up agents and files.
public static class EffectSetsVerification
{
 const string Puff="/Game/Characters/Testagent/S0/Effects/PS_Puff",Bare="/Game/Characters/Testagent/S0/Effects/PS_Bare",Replay="cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
 static string Version(string number)=>"++Ares-Core+release-"+number;
 static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
 static string Class(string agent,string name)=>$"/Game/Characters/{agent}/S0/Ability_Q/{name}";
 static JsonElement Json(string json)=>JsonDocument.Parse(json).RootElement.Clone();
 // One dot that lives two seconds.
 static readonly JsonElement dot=Json("""[{"emitter":"Dot","required":{"type":"ParticleModuleRequired","properties":{"Material":{"ObjectName":"Material'M_Dot'","ObjectPath":"/Game/Characters/Testagent/S0/Effects/M_Dot.0"},"bUseLocalSpace":true,"EmitterDuration":4.0,"EmitterLoops":1}},"spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,"modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[2],"Op":1,"EntryCount":1,"EntryStride":1}}}}]}]""");
 // The same with a material the data does not have.
 static readonly JsonElement bareDot=Json(dot.GetRawText().Replace("M_Dot","M_Unknown",StringComparison.Ordinal));
 static object Puffs(string name="Puff")=>new{components=new[]{new{name,type="ParticleSystemComponent",particle=Puff}}};
 static byte[] Effects(params (string Class,object Row)[] actors)=>JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-native-vfx-1",materials=new Dictionary<string,object>{["/Game/Characters/Testagent/S0/Effects/M_Dot"]=new{blend="EBlendMode::BLEND_Translucent",shading="EMaterialShadingModel::MSM_Unlit",textures=new{}}},meshes=new{},particles=new Dictionary<string,object>{[Puff]=new{emitters=dot},[Bare]=new{emitters=bareDot}},actors=actors.ToDictionary(a=>a.Class,a=>a.Row)});
 static string Write(string packs,string id,string[] builds,DateTime made,(string Code,byte[] Json)[] agents,object[]? left=null,object[]? files=null,string schema=EffectSets.Schema,int kit=EffectSets.Kit)
 {
  var root=Path.Combine(packs,EffectSets.Folder,id);
  foreach(var (code,json) in agents){Directory.CreateDirectory(Path.Combine(root,code));File.WriteAllBytes(Path.Combine(root,code,"native-vfx.json"),json);}
  var list=Path.Combine(root,EffectSets.Manifest);File.WriteAllText(list,JsonSerializer.Serialize(new{schema,kit,replay_builds=builds,agents=agents.Select(a=>new{code=a.Code,manifest=a.Code+"/native-vfx.json",sha256=Sha(a.Json),bytes=a.Json.Length,classes_in_game=3,classes_exported=2}),left_out=left??[],files=files??[]}));File.SetLastWriteTimeUtc(list,made);return root;
 }
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-effect-sets-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   string made=Version("13.11"),near=Version("13.09"),older=Version("13.05"),other=Version("14.01");var day=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
   Require(EffectSets.ChooseBuild(made,[older,made,near])==made&&EffectSets.ChooseBuild(Version("13.10"),[older,near])==near&&EffectSets.ChooseBuild(Version("13.10"),[near,made])==made,"The match's own version is used, else the nearest one, the newer of two");
   Require(EffectSets.ChooseBuild(other,[made,near]) is null&&EffectSets.ChooseBuild("unknown",[made]) is null&&EffectSets.ChooseBuild(Version("13.10"),[made],true) is null&&EffectSets.VersionName(near)=="13.09","Another release line is never used");

   // Two sets of this version and one of an older one. The newest set's file of Second is changed after it was made.
   var packs=Path.Combine(folder,"packs");string zone=Class("Testagent","GameObject_Testagent_Q_Zone"),gone=Class("Testagent","GameObject_Testagent_Q_Gone"),empty=Class("Testagent","GameObject_Testagent_Q_Empty"),thrown=Class("Testagent","Projectile_Testagent_Q_Throw"),second=Class("Second","GameObject_Second_Q_Zone"),third=Class("Third","GameObject_Third_Q_Zone");
   var newest=Write(packs,"generated-3",[made],day.AddDays(3),[("Testagent",Effects((zone,Puffs()),(empty,new{components=Array.Empty<object>()}),(thrown,Puffs()))),("Second",Effects((second,Puffs()))),("_Core",Effects((Class("_Core","GameObject_Core"),Puffs())))],[new{agent="Testagent",@class=gone,reason="no picture"}]);
   File.AppendAllText(Path.Combine(newest,"Second","native-vfx.json")," ");
   var previous=Write(packs,"generated-2",[made],day.AddDays(2),[("Testagent",Effects((zone,Puffs("Old")))),("Second",Effects((second,Puffs("Kept"))))]);
   var nearSet=Write(packs,"generated-1",[near],day.AddDays(4),[("Third",Effects((third,Puffs()))),("Fourth",Effects((Class("Fourth","GameObject_Fourth"),Puffs())))]);
   Write(packs,"generated-0",[made],day.AddDays(5),[("Testagent",Effects())],schema:"other");Write(packs,"generated-x",[other],day.AddDays(6),[("Testagent",Effects())]);
   var sets=EffectSets.Discover([packs,Path.Combine(folder,"nowhere")]);Require(sets.Count==4&&sets[0].Builds![0]==other&&!sets.Any(s=>s.Root.EndsWith("generated-0",StringComparison.Ordinal)),"Prepared sets are found, one with an unknown format is passed over");
   var roster=new HashSet<string>(["Testagent","Second","Third"],StringComparer.OrdinalIgnoreCase);var choice=EffectSets.Choose(made,roster,sets);
   string[] From(EffectSets.Choice c)=>[..c.Sources.Select(s=>Path.GetFileName(s.Folder)+":"+s.Agent)];
   Require(From(choice).SequenceEqual(["generated-3:Testagent","generated-3:_Core","generated-2:Second","generated-1:Third"]),"Each agent of the match comes from the best set that holds it");
   Require(choice.Refused.Count==0&&choice.NearBuild==near&&EffectSets.Choose(made,roster,sets,exactOnly:true).NearBuild is null,"Only the agent taken from another version is noted");
   var refused=EffectSets.Choose(made,roster,[..sets.Where(s=>s.Root==newest)]);Require(refused.Refused.ContainsKey("Second")&&From(refused).SequenceEqual(["generated-3:Testagent","generated-3:_Core"]),"A changed file leaves its agent out and the others load");
   Require(EffectSets.Choose(Version("15.00"),roster,sets).Sources.Count==0,"A match of another release line has no effects instead of wrong ones");
   // What "Prepare this match" still has to make: only this match's agents count, from its own version or the installed one. A whole bundle names no agents, its classes do.
   var bundle=Path.Combine(folder,"bundle");Directory.CreateDirectory(bundle);File.WriteAllBytes(Path.Combine(bundle,"native-vfx.json"),Effects((third,Puffs()),("/Game/Maps/Jam/Door",Puffs())));EffectSets.Set whole=new(bundle,[made],DateTime.MinValue,null,[],new Dictionary<string,string>());
   string Lacks(string build,string? installed,params EffectSets.Set[] here)=>string.Join(' ',EffectSets.Lacking(build,roster,here,installed));EffectSets.Set[] made13=[..sets.Where(s=>s.Builds![0]==made)];
   Require(Lacks(made,made,made13)=="Third"&&Lacks(made,near,[..sets])==""&&Lacks(near,made,made13)=="Third"&&Lacks(near,null,made13)=="Third"&&Lacks(made,made)=="Second Testagent Third","An agent of the match without effects is named although a set of this version is there");
   Require(EffectSets.Choose(made,roster,[whole]).Without.SequenceEqual(["Second","Testagent"])&&Lacks(made,made,[..made13,whole])==""&&Lacks(near,made,whole)=="Second Testagent"&&EffectSets.Choose(made,null,[whole]).Without.Count==0,"A whole bundle stands only for the agents it has effects of");
   var lone=new HashSet<string>(["Third"],StringComparer.OrdinalIgnoreCase);string Still(string id,object[] left,int kit=EffectSets.Kit)=>string.Join(' ',EffectSets.Lacking(made,lone,[EffectSets.ReadSet(Write(Path.Combine(folder,"other"),id,[made],day,[("Third",Effects((third,Puffs())))],left,kit:kit))!],made));
   Require(Still("a",[])==""&&Still("b",[new{agent="Third",@class="Small",reason="a part"}])==""&&Still("c",[new{agent="Third",@class=EffectSets.Animations,reason="too little memory"}])=="Third"&&Still("d",[new{agent=EffectSets.Common,@class=(string?)null,reason="too little memory"}])==EffectSets.Common&&Still("e",[],EffectSets.Kit-1)=="Third","An agent without its animations, the effects of the guns and a set of an older kit are made again");
   // A match of an older version whose own common effects were made before the orbs were added.
   string shot=Class("_Common","Shot"),jewel=Class("_Common","Orb");var kits=Path.Combine(folder,"kits");Write(kits,"old",[near],day,[(EffectSets.Common,Effects((shot,Puffs("Old"))))],kit:EffectSets.Kit-1);Write(kits,"new",[made],day,[(EffectSets.Common,Effects((shot,Puffs("New")),(jewel,Puffs())))]);
   var both=EffectSets.Choose(near,lone,EffectSets.Discover([kits]));var filled=new NativeVfx(both.Sources);Require(From(both).SequenceEqual(["old:_Common","new:_Common"])&&filled.ActorFor(shot)!.Components[0].Name=="Old"&&filled.ActorFor(jewel) is not null&&EffectSets.Choose(made,lone,EffectSets.Discover([kits])).Sources.Count==1,"What a newer kit added to the common effects fills the gaps of an older one, which keeps its own");
   Require(Lacks(made,other,[..sets])=="Third"&&!EffectSets.Fits(made,other)&&EffectSets.Fits(near,made),"Effects of another release line do not count for a match");
   var vfx=new NativeVfx(choice.Sources);Require(vfx.ActorFor(zone)!.Components[0].Name=="Puff"&&vfx.ActorFor(second)!.Components[0].Name=="Kept"&&vfx.ActorFor(third) is not null&&vfx.ActorFor(Class("Fourth","GameObject_Fourth")) is null&&vfx.System(Puff) is not null,"The effects of several files are one, and the better file wins");

   // What is drawn and what is not.
   object Object(int id,string path,string kind)=>new{actor_guid=id,class_path=path,archetype_path="Default__X",kind,start_ms=1000*id,end_ms_exclusive=1000*id+900,end_recorded=true,location_source_cm=new[]{0,0,0},rotation_source_deg=new{pitch=0,yaw=0,roll=0},rotation_basis=id==1?"omitted_by_the_network_means_zero":"recorded",effect_context_character_guid=0};
   var absent=Class("Testagent","GameObject_Testagent_Q_Unknown");var bytes=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-ability-data-1",source_replay_sha256=Replay,duration_ms=60000,objects=new[]{Object(1,zone,"world_object"),Object(2,gone,"world_object"),Object(3,gone,"world_object"),Object(4,absent,"world_object"),Object(5,empty,"world_object"),Object(6,thrown,"projectile"),Object(7,Class("Fifth","GameObject_Fifth_Q_Wall"),"world_object"),Object(8,"/Game/Characters/Testagent/S0/Ability_Q/Ability_Testagent_Q","equipment")},equipment=Array.Empty<object>(),realm_intervals=Array.Empty<object>()});
   var file=Path.Combine(folder,"ability-data.json");File.WriteAllBytes(file,bytes);
   var pack=new ReplayPack{Id="synthetic",Title="synthetic",ReplaySha256=Replay,ReplayBytes=1,Build=made,DurationMs=60000,MapCodename="Jam",MapName="Jam",ReplayPath="",BuiltIn=false,MatchDirectory="",MatchDataSha256="",TracksSha256="",GunfireSha256="",ManifestSha256="",Counts=new(10,1,0,0,0,0,0,0,new Dictionary<string,int>())};
   var data=AbilityData.Load(new PackLayer(file,Sha(bytes),Json("""{"objects":8,"equipment":0,"realms":0,"kinds":{"world_object":6,"projectile":1,"equipment":1}}""")),pack);
   Require(data.WorldObjects[0].OrientationEvidence=="rotation omitted: zero"&&data.WorldObjects[1].OrientationEvidence=="recorded rotation","A rotation the network left out is zero and is marked as such");
   var fuse=new NativeVfx([new EffectSets.Source(folder,"fuse.json",Fuse(folder,out var pull,out var ring,out var patch),"Testagent",made)]);string? Left(string path,long life=1305)=>NativeVfxScene.WhyNotDrawn(fuse,data,data.WorldObjects[0] with{ClassPath=path,StartMs=0,EndMsExclusive=life});
   Require(Left(pull) is null&&Left(pull,500)=="not_translated"&&Left(ring)=="not_translated"&&Left(patch)=="not_translated","What the class shows but this app cannot draw is told apart from a class that shows nothing");
   Things(folder,made,data.WorldObjects[0],Require);
   Require(Left(ring+"Burst") is null&&Left(patch+"Burst")=="not_translated","A ground patch of which only the burst can be drawn is not counted as drawn");
   string? Kept(double x,double z)=>NativeVfxScene.WhyNotDrawn(fuse,data,data.WorldObjects[0] with{ClassPath=ring+"Burst",LocationCm=new(x,0,z)});
   Require(Kept(0,-10000)=="not_translated"&&Kept(50000,-50000) is null&&Kept(0,-500) is null,"An object the game keeps far under the map until it bends it into place is not drawn there");
   Sheets(fuse,Require);
   string raw=dot.GetRawText();bool Mixed(string from,string to)=>NativeVfx.Misassigned(Json(raw.Replace(from,to,StringComparison.Ordinal)));
   Require(!NativeVfx.Misassigned(dot)&&Mixed("\"ParticleModuleSpawn\"","\"ParticleModuleSizeMultiplyLife\"")&&Mixed("\"ParticleModuleRequired\"","\"ParticleModuleParameterDynamic\"")&&Mixed("\"ParticleModuleLifetime\"","\"ParticleLODLevel\"")&&Mixed("\"typedata\":null","\"typedata\":{\"type\":\"ParticleModuleSubUV\"}"),"An effect whose emitters hold each other's parts is not drawn");
   bool Built(string name,string? type)=>NativeVfxScene.Shows(fuse,new(Class("Testagent",name),[],new Dictionary<string,double>(),default,[],new Dictionary<string,string>()){Other=type is null?[]:[new("Volume",type,[])]});
   Require(Built("Patch_Testagent_4_Field","GroundVolumeComponent")&&Built("GameObject_Testagent_Q_WallManager","WallMesh")&&Built("Path_Testagent_Trail",null)&&!Built("GameObject_Testagent_Q_Helper","CapsuleComponent"),"Ground patches, walls and trails made at run time are named as not shown");
   bool Trailed(string name,string? effect)=>NativeVfxScene.Shows(fuse,new(Class("Testagent",name),[],new Dictionary<string,double>(),default,[],new Dictionary<string,string>(),Fxc:effect is null?null:new Dictionary<string,string>{["EffectClass:Trail"]=effect}));
   Require(Trailed("Projectile_Testagent_Q_Eye",ring)&&!Trailed("Projectile_Testagent_Q_Eye",null)&&!Trailed("GameObject_Testagent_Q_Eye",ring),"A thrown thing that is only its trail is named as not shown when the trail cannot be drawn");
   Require(EffectCoverage.ShortName("/Game/Characters/Phoenix/S0/Ability_E/Production/Projectile_Phoenix_E_FlareCurve_Synced_Right")=="Curveball"&&EffectCoverage.ShortName("/Game/Characters/Testagent/S0/Ability_X/GameObject_Testagent_X_ForceProxyManager")=="Force Proxy"&&EffectCoverage.ShortName("/Game/Characters/Testagent/S0/Ability_4/Patch_Testagent_4_SlowField_Production")=="Slow Field","What is not shown has the ability's own name, or plain words");
   NativeVfx.Component Body(bool shown,string name="CharacterMesh0")=>new(name,"SkeletalMeshComponent",null,null,default,default,new(1,1,1),shown,null,"/Test/Mesh",[]);NativeVfx.Actor Steered(string name)=>new(Class("Testagent",name),[],new Dictionary<string,double>(),default,[],new Dictionary<string,string>());
   Require(NativeVfxScene.HiddenBody(Steered("Pawn_Testagent_Q_Scout"),Body(false),m=>m=="/Test/Mesh")&&!NativeVfxScene.HiddenBody(Steered("Pawn_Testagent_Q_Scout"),Body(false),_=>false)&&!NativeVfxScene.HiddenBody(Steered("Pawn_Testagent_Q_Scout"),Body(false,"InvisMesh"),_=>true)&&!NativeVfxScene.HiddenBody(Steered("GameObject_Testagent_Q_Trap"),Body(false),_=>true),"A creature a player steers has its body when its animations are there");
   var report=EffectCoverage.Of(vfx,data,choice);string Why(string path)=>report.Left.SingleOrDefault(m=>m.ClassPath==path) is { } m?m.Reason+m.Count:"drawn";
   Require(report is{Actors:7,Drawn:1}&&Why(zone)=="drawn"&&Why(gone)=="left_out2"&&Why(absent)=="not_bundled1"&&Why(empty)=="no_components1"&&Why(thrown)=="no_flight_path1"&&Why(Class("Fifth","GameObject_Fifth_Q_Wall"))=="agent_not_prepared1","Everything that is not drawn is counted with its reason");
   Require(report.Left.Single(m=>m.ClassPath==gone).Detail=="no picture","A class the preparation left out keeps the reason it gave");
   var notes=EffectCoverage.Notes(made,choice,report);Require(notes.Contains("Ability effects come from game version 13.09; this match is 13.11.")&&notes.Any(n=>n.StartsWith("Ability effects are not prepared for ",StringComparison.Ordinal)&&n.Contains("Fifth",StringComparison.Ordinal))&&notes.Any(n=>n.StartsWith("Not shown: ",StringComparison.Ordinal)&&n.Contains("Gone",StringComparison.Ordinal)),"The match information names the other version and what is missing");
   Require(EffectCoverage.Notes(made,refused,null).Any(n=>n.Contains("Second",StringComparison.Ordinal)&&n.Contains("changed",StringComparison.Ordinal))&&EffectCoverage.Notes(made,EffectSets.Choose(other,roster,[]),null).Single().Contains("No ability effects are prepared",StringComparison.Ordinal),"A refused file and a match without any set are said in words");
   Require(NativeVfxScene.InAuditScope(zone)&&NativeVfxScene.InAuditScope(Class("Newagent","GameObject_Newagent"))&&!NativeVfxScene.InAuditScope("/Game/Characters/Vampire/S0/Ability_Q/GameObject_Vampire_Q")&&!NativeVfxScene.InAuditScope("/Game/Maps/Jam/Door"),"An agent no code knows gets the general presentation, one with its own keeps it");

   // Files beside the effects: at the set's root or in an agent's own folder.
   var nothing=Path.Combine(folder,"nothing");void Put(string path){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,"{}");}
   Put(Path.Combine(previous,"creatures","creatures.json"));Put(Path.Combine(newest,"Testagent","creatures","creatures.json"));Put(Path.Combine(nearSet,"Fourth","creatures","creatures.json"));
   Require(EffectSets.FoldersOf(choice,"creatures/creatures.json").Select(f=>Path.GetRelativePath(packs,f).Replace('\\','/')).SequenceEqual(["effects/generated-3/Testagent","effects/generated-2"])&&EffectSets.Owner(choice,Path.Combine(nearSet,"Third")) is{Exact:false,Build:var build}&&build==near,"Creatures and arms are found beside the list and in the folders of this match's agents");
   var casts=Path.Combine(folder,"casts");Directory.CreateDirectory(casts);File.WriteAllText(Path.Combine(casts,"manifest.json"),"""{"ability_supplements":[{"agent":"Testagent","file":"a"},{"agent":"Outsider","file":"b"},{"file":"c"}]}""");
   Require(EffectSets.Supplements(casts,roster) is{Length:2} mine&&mine[1].GetProperty("file").GetString()=="c"&&EffectSets.Supplements(casts) is{Length:3}&&EffectSets.Supplements(nothing) is null,"Held and cast abilities are read for the match's agents only");
   Arms(folder,newest,previous,Require);Smoke(folder,data,Require);
   Require(ReplayAbilityPresentation.AllowedPolicy(zone,"rotation omitted: zero",false)&&ReplayAbilityPresentation.AllowedPolicy(zone,"rotation omitted by the network: zero",false)&&!ReplayAbilityPresentation.AllowedPolicy(zone,"rotation omitted: zero",true)&&!ReplayAbilityPresentation.AllowedPolicy(zone,"inferred neutral radial local frame",false)&&ReplayAbilityPresentation.AllowedPolicy("/Game/Characters/Wushu/S0/Ability_4/GameObject_Wushu_4_SmokeZone","inferred neutral radial local frame",false),"A rotation left out by the network is accepted for every class, the older wording for its classes only");
   Func<double,System.Windows.Media.Media3D.Matrix3D> flight=s=>new(1,0,0,0,0,1,0,0,0,0,1,0,1000*s,0,0,1);AbilityData.Object At(int id,long start,double x)=>new(id,zone,"Default__X",id==1?"projectile":"world_object",start,start+2000,true,new(x,0,0),0,0);
   Require(NativeVfxScene.EndsAt(flight,At(1,0,0),At(2,1500,1400))&&!NativeVfxScene.EndsAt(flight,At(1,0,0),At(3,1500,300))&&!NativeVfxScene.EndsAt(flight,At(1,0,0),At(4,2600,2600))&&!NativeVfxScene.EndsAt(flight,At(1,0,0),At(1,0,0)),"With a recorded path a throw ends in the object that appears where it is");
   Require(!NativeVfxScene.Follows(At(1,0,0),At(2,0,0))&&NativeVfxScene.Follows(At(1,0,0),At(2,16,0))&&!NativeVfxScene.Follows(At(1,0,0),At(2,60000,0)),"An object that appears together with a missile is its companion, not where it landed");
   var line=NativeVfxScene.LaunchLine(new(1,"/Game/Characters/X/S0/Ability_Q/Projectile_X","Projectile_X","projectile",0,1500,true,new(100,200,300),90,0),2000);
   Require(Math.Abs(line(.5).OffsetY-(line(0).OffsetY+1000))<1e-6&&Math.Abs(line(9).OffsetY-line(1.5).OffsetY)<1e-6&&Math.Abs(line(1).OffsetX-line(0).OffsetX)<1e-6&&Math.Abs(line(1).OffsetZ-line(0).OffsetZ)<1e-6,"A line missile flies along its launch direction at its own speed until its recorded end");
   var before=WorldRays.Current;WorldRays Wall(string name,bool solid){var m=new System.Windows.Media.Media3D.MeshGeometry3D{Positions=[new(-900,-1200,-900),new(900,-1200,-900),new(900,-1200,900),new(-900,-1200,900)],TriangleIndices=[0,1,2,0,2,3]};m.Freeze();return WorldRays.Of(name+Guid.NewGuid(),[(m,name,solid)]);}
   double Reach(WorldRays? map,double from=200)=>NativeVfxScene.LaunchLine(new(1,"/Game/Characters/X/S0/Ability_Q/Projectile_X","Projectile_X","projectile",0,1500,true,new(100,-from,300),90,0),2000,(at,way,range)=>NativeVfxScene.WallAhead(map,at,way,range))(1.5).OffsetY;
   try{WorldRays.BindForChecks(Wall("brick",true));Require(double.IsPositiveInfinity(NativeVfxScene.WallAhead(new(100,200,300),new(0,1,0),3000)),"Walls that are not the map of the open match stop no flight");Require(Math.Abs(Reach(Wall("brick",true))-1200)<.01&&Math.Abs(Reach(Wall("glass",false))-3200)<.01&&Math.Abs(Reach(null)-3200)<.01&&Math.Abs(Reach(Wall("brick",true),1199)-4199)<.01&&NativeVfxScene.PassesWalls("/Game/X/Projectile_Wraith_Q_NearsightMissile")&&NativeVfxScene.PassesWalls("/Game/X/Projectile_Mage_Q_Wall")&&NativeVfxScene.PassesWalls("/Game/X/Projectile_X_ThroughWall")&&!NativeVfxScene.PassesWalls("/Game/ThroughWall/Projectile_X")&&!NativeVfxScene.PassesWalls("/Game/X/Projectile_X"),"A guessed straight flight ends at the first solid wall of the map; the missiles that go through walls do not");}
   finally{WorldRays.BindForChecks(before);}
   Require(NativeVfxScene.FliesStraight("/Game/X/Projectile_X",0)&&!NativeVfxScene.FliesStraight("/Game/X/Projectile_X",double.NaN)&&!NativeVfxScene.FliesStraight("/Game/X/Projectile_Mage_Q_Wall",double.NaN)&&!NativeVfxScene.FliesStraight("/Game/X/Projectile_Wraith_Q_NearsightMissile",1)&&NativeVfxScene.FliesStraight("/Game/X/Projectile_Wraith_Q_NearsightMissile",double.NaN),"Only a class without gravity, or a missile measured to fly straight, is drawn on its launch line");
   var motion=Path.Combine(folder,"motion");Require(HavenSovaMotionVerification.Run(motion)==0,"Recorded paths of ability objects are read");
  }
  finally{Directory.Delete(folder,true);}
  return lines;
 }
 // A pull that explodes after its own time, a ring whose material is unknown and a ground patch that is only described by its cells.
 static string Fuse(string folder,out string pull,out string ring,out string patch)
 {
  pull=Class("Testagent","GameObject_Testagent_Q_Pull");ring=Class("Testagent","GameObject_Testagent_Q_Ring");patch=Class("Testagent","Patch_Testagent_Q_Fire");string windup=Class("Testagent","FXC_Testagent_Windup"),explode=Class("Testagent","FXC_Testagent_Explode");
  var row=new Dictionary<string,object>{[pull]=new{scalars=new{ExplodeTimer=.8},fxc=new{WindupFXC=windup,ExplodeFXC=explode}},[ring]=new{components=new[]{new{name="Ring",type="ParticleSystemComponent",particle=Bare}}},[patch]=new{templates=new{FriendlyPatchEffectTemplate=Puff}}};
  var burst=new[]{new{name="Burst",type="ParticleSystemComponent",particle=Puff}};row[ring+"Burst"]=new{components=burst};row[patch+"Burst"]=new{components=burst,other_components=new[]{new{name="Volume",type="GroundVolumeComponent"}}};
  var root=System.Text.Json.Nodes.JsonNode.Parse(Effects([..row.Select(r=>(r.Key,r.Value))]))!.AsObject();var spawners=new[]{new{component="Puff",type="ParticleSystemComponent",ally=Puff,enemy=Puff}};
  root["fxc_spawns"]=JsonSerializer.SerializeToNode(new Dictionary<string,object>{[windup]=new{spawners},[explode]=new{spawners}});var json=JsonSerializer.SerializeToUtf8Bytes(root);File.WriteAllBytes(Path.Combine(folder,"fuse.json"),json);return Sha(json);
 }
 // Effects the match says a thing played, and effects whose systems only the script names.
 static void Things(string folder,string made,AbilityData.Object thing,Action<bool,string> require)
 {
  string wall=Class("Testagent","GameObject_Testagent_E_Wall"),spawned=Class("Testagent","FXC_Testagent_Spawned"),broken=Class("Testagent","FXC_Testagent_Destroyed"),own=Class("Testagent","FXC_Testagent_Own"),off=Class("Testagent","FXC_Testagent_Disabled"),parts=Class("Testagent","FXC_Testagent_Loop");
  var row=new Dictionary<string,object>{[wall]=new{fxc=new Dictionary<string,object>{["FXC_WallDestroyed"]=broken,["WallSpawnFXC"]=spawned,["Handler.FXC_Disabled"]=off}},[broken]=new{script=new{particles=new[]{Puff}}},[own]=new{spawners=new[]{new{component="Puff",type="Comp_FXC_SpawnParticle_Team_C",ally=Puff,enemy=Puff,scale=new{X=0,Y=0,Z=0}}}},[off]=new{templates=new{FriendlyEmitter=Puff,EnemyEmitter=Puff}},[parts]=new{components=new[]{new{name="Loop",type="ParticleSystemComponent",particle=Puff}}}};
  var root=System.Text.Json.Nodes.JsonNode.Parse(Effects([..row.Select(r=>(r.Key,r.Value))]))!.AsObject();root["fxc_spawns"]=JsonSerializer.SerializeToNode(new Dictionary<string,object>{[spawned]=new{spawners=new[]{new{component="Puff",type="ParticleSystemComponent",ally=Puff,enemy=Puff}}}});
  var json=JsonSerializer.SerializeToUtf8Bytes(root);File.WriteAllBytes(Path.Combine(folder,"things.json"),json);var vfx=new NativeVfx([new EffectSets.Source(folder,"things.json",Sha(json),"Testagent",made)]);
  var o=thing with{ActorGuid=7,ClassPath=wall,StartMs=1000,EndMsExclusive=5000,EndRecorded=true};var before=ThingEffects.CheckRows;
  object Played(string effect,long start,long? end=null,int guid=7,string? owner=null)=>new{actor_guid=guid,effect,play=end is null?"one_shot":"continuous",start_ms=start,end_ms=end,class_path=owner??wall};
  ThingEffects Said(params object[] effects)=>ThingEffects.Read(JsonSerializer.SerializeToUtf8Bytes(new{schema=ThingEffects.Schema,source_replay_sha256="a",effects}),"a");
  string[] At(long time){var found=new List<NativeVfxScene.Part>();NativeVfxScene.AddWorldFx(found,vfx,vfx.ActorFor(wall)!,o,_=>Matrix3D.Identity,(time-o.StartMs)/1000d,4,true,new(500,0,0),null);return [..found.Select(p=>p.Source.Split(" / ")[1]).Distinct(StringComparer.Ordinal)];}
  try
  {
   ThingEffects.CheckRows=Said();require(At(1050) is ["WallSpawnFXC"]&&At(3000).Length==0&&At(5050) is ["FXC_WallDestroyed"],"Without a word from the match an effect starts when its property's name says, also when only its script names the system");
   ThingEffects.CheckRows=Said(Played(spawned,2000),Played(off,3000,3500));require(At(1050).Length==0&&At(2050) is ["recorded effect"]&&At(3050) is ["recorded effect"]&&At(5050) is ["FXC_WallDestroyed"],"An effect the match records starts at its recorded time only, also one no name gives a time for");
   ThingEffects.CheckRows=Said(Played(broken,9000,null,8),Played(spawned,9000,null,8),Played(parts,3000,3500));require(At(5050).Length==0&&At(3050) is ["FXC_Testagent_Loop"],"A thing the match does not say broke does not break, and an effect made of fixed parts shows them");
   ThingEffects.CheckRows=Said(Played(off,20000,21000),Played(off,2000,2500,7,Class("Testagent","GameObject_Testagent_Q_Ring")));require(!ThingEffects.CheckRows.For(o).Any(),"An actor number used again by another thing or later in the match is not mixed up");
   ThingEffects.CheckRows=Said(Played(off,2000,1000),Played(off,-5),new{effect=off});require(ThingEffects.CheckRows is{Rows.Count:0,Skipped:3},"Rows that make no sense are left out");
  }
  finally{ThingEffects.CheckRows=before;}
  var burst=vfx.ActorFor(wall)! with{Scalars=new Dictionary<string,double>{["ConcussDelay"]=1},Templates=new Dictionary<string,string>{["ConcussHitEmitterTemplate"]="/P/Snap"},ScriptParticles=["/P/Windup_RW","/P/Windup_1"]};
  require(NativeVfxScene.ScriptStates(burst,2).SequenceEqual(new[]{("/P/Windup_1",0d,1d),("/P/Snap",1d,2d)})&&!NativeVfxScene.ScriptStates(vfx.ActorFor(wall)!,2).Any(),"A stun builds up and goes off at the time of its class");
  // Two properties of one class name the same effect; a thrown thing carries it as well.
  var doubled=vfx.ActorFor(wall)! with{Path="",Fxc=new Dictionary<string,string>{["EffectClass:Comp_Trail"]=parts}};var twice=vfx.ActorFor(wall)!;
  ThingEffects.CheckRows=Said(Played(parts,4000,4500));
  try
  {
   int Count(NativeVfx.Actor actor,string kind){var found=new List<NativeVfxScene.Part>();NativeVfxScene.AddWorldFx(found,vfx,actor,o with{Kind=kind},_=>Matrix3D.Identity,3.2,4,true,new(500,0,0),null);return found.Count;}
   require(Count(twice,"world_object")==1&&Count(doubled,"projectile")==0,"What rides a thrown thing is not drawn a second time");
  }
  finally{ThingEffects.CheckRows=before;}
  NativeVfx.Component Part(string name,string particle)=>new(name+"_GEN_VARIABLE","ParticleSystemComponent",null,null,default,default,new(1,1,1),true,"/Game/P/"+particle,null,[]);
  string Seen(bool? ally,params NativeVfx.Component[] all)=>string.Join(",",all.Where(c=>!NativeVfx.OtherSide(all,c,ally)).Select(c=>c.Particle![8..]));
  var twins=new[]{Part("Body","Proj"),Part("BodyFOE","Proj_FOE"),Part("Doloran","Door"),Part("Dolorean_Foe","Door_Foe"),Part("Lock","LockEnemy")};
  require(Seen(true,twins)=="Proj,Door,LockEnemy"&&Seen(null,twins)=="Proj,Door,LockEnemy"&&Seen(false,twins)=="Proj_FOE,Door_Foe,LockEnemy","Of two versions side by side only the one for the viewer's team is drawn, and one that stands alone stays");
  string Starts(string thing,params string[] effects)=>string.Join(",",NativeVfx.ScriptStarts("/Game/Characters/T/"+thing,effects.Select(e=>"/Game/Characters/T/"+e)).Select(s=>s.Effect[19..]+(s.AtEnd?" end":"")));
  require(Starts("Projectile_T_Q_Flash","FXC_T_Q_Flash_Projectile","FXC_T_Q_Flash_Bounce","FXC_T_Q_Explosion_Production","FXC_T_Q_PreExplo","FXC_T_Q_ProjectileTargeting","FXC_T_Q_Windup")=="FXC_T_Q_Flash_Projectile,FXC_T_Q_Explosion_Production end"&&
   Starts("GameObject_T_X_ResTarget","FXC_T_X_ResTarget","FXC_T_X_Destroyed","FXC_T_X_InWorldLoop","FXC_T_X_Explosion","FXC_T_X_TimerLoop")=="FXC_T_X_ResTarget,FXC_T_X_InWorldLoop"&&Starts("Ability_T_Q","FXC_T_Q_Projectile")=="","What only the script starts plays when its name leaves no doubt: in flight, at the end, or all along");
  doubled=vfx.ActorFor(wall)! with{Path="",ScriptEffects=[(parts,false)]};ThingEffects.CheckRows=Said();
  try
  {
   string Played2(){var found=new List<NativeVfxScene.Part>();NativeVfxScene.AddWorldFx(found,vfx,doubled,o,_=>Matrix3D.Identity,1,4,true,new(500,0,0),null);return string.Join(",",found.Select(p=>p.Source.Split(" / ")[1]));}
   var unsaid=Played2();ThingEffects.CheckRows=Said(Played(parts,90000,null,8));require(unsaid=="FXC_Testagent_Loop"&&Played2()=="","An effect only the script starts gives way to what the match records of it");
   doubled=doubled with{ScriptEffects=[(own,false)]};require(Played2()=="script effect"&&vfx.Fxc(own)!.Spawners is [{Scale:{X:1,Y:1,Z:1}}],"An effect class that lists its own systems plays them, and one that grows from nothing is shown grown");
  }
  finally{ThingEffects.CheckRows=before;}
  NativeVfx.FxcSpawner[] Named(string effect,params string[] script)=>NativeVfx.NamedStarts("/Game/Characters/T/"+effect,[],script.Select(s=>"/Game/P/"+s));
  require(Named("FXC_T_Bomb","dome_01","dome_foe_02","core_01","core_01_Foe") is [{Ally:"/Game/P/dome_01",Enemy:"/Game/P/dome_foe_02"},{Ally:"/Game/P/core_01",Enemy:"/Game/P/core_01_Foe"}]&&Named("FXC_T_Tether","Seize_Outro_Core","Seize_Outro_Core_Ally") is [{Type:NativeVfx.NamedOutro,Ally:"/Game/P/Seize_Outro_Core_Ally",Enemy:"/Game/P/Seize_Outro_Core"}],"The two teams' versions of a system are found by name");
  require(Named("FXC_T_Wall","Form_2","Form_3L","Form_3R","Form_Full") is [{Ally:"/Game/P/Form_Full"}]&&Named("FXC_T_Equip","Glow").Length==0&&Named("FXC_T_Cast","Cast_1P","Cast_HUD").Length==0,"Choices the script makes, and what only the player himself sees, are not started");
  require(NativeVfx.Side(Named("FXC_T_Cast","Cast_FOE")[0],true) is null&&NativeVfx.Side(Named("FXC_T_Cast","Cast_FOE")[0],false) is not null,"A friend's effect is not shown in the enemy's colours");
 }
 // A material that plays its own picture sheet: the right picture, or nothing, never the whole sheet.
 static void Sheets(NativeVfx vfx,Action<bool,string> require)
 {
  var dotted=vfx.System(Puff)!.Emitters[0];NativeVfx.Emitter Feeds(string name,string kind="sprite")=>dotted with{Kind=kind,Modules=[Json("""{"type":"ParticleModuleParameterDynamic","properties":{"DynamicParams":[{"ParamName":"NAME"}]}}""".Replace("NAME",name,StringComparison.Ordinal))]};
  NativeVfx.Surface Sheet(string picture,int columns)=>new("made","/Test/M_Sheet","translucent","unlit",1,1,[255,255,255,255],1,1,new(1,1,1),false,"__referenced__"+picture){FlipColumns=columns,FlipRows=columns};
  NativeVfx.Particle Shown(NativeVfx.Surface sheet,string name,double value)=>new(dotted,sheet,default,default,default,new(1,1,1),1,1,1,1,0,1,1,0,0,0,default,"PSA_Square","",0,0,0,1,2,1,[(name,value)]);
  var played=NativeVfxScene.AuditFlipbook(vfx,Shown(Sheet("Made_Flares",4),"Anim Phase",.5));require(played is{Columns:4,Rows:4,Frame:8},"A sheet with a known layout shows the picture its phase asks for");
  require(NativeVfxScene.UnlaidFlipbook(Shown(Sheet("Made_4x4",0),"Anim Phase",.5))&&!NativeVfxScene.UnlaidFlipbook(Shown(Sheet("Made_4x4",0),"Glow",.5))&&!NativeVfxScene.UnlaidFlipbook(Shown(Sheet("Made_Ring",0),"Anim Phase",.5)),"A sheet known only by its name is not shown whole");
  require(vfx.GraphFlipbook(Feeds("RandomChannel"),Sheet("Made_Flares",4))&&!vfx.GraphFlipbook(Feeds("Anim Phase"),Sheet("Made_Flares",4))&&vfx.GraphFlipbook(Feeds("AnimPhase","mesh"),Sheet("Made_Flipbook",0))&&!vfx.GraphFlipbook(Feeds("AnimPhase"),Sheet("Made_Flipbook",0)),"A sheet with a picture in each colour channel, or spread over a mesh, is not drawn");
  string? Picture(string picked,params (string,string)[] pictures)=>NativeVfx.SheetPicture(picked,pictures,4,4);
  require(Picture("Emissive",("Emissive","Made_Soft"),("Texture","Made_TrailFB"),("Parent","Made_Poof_4x4_Blur"))=="Texture"&&Picture("Emissive",("Emissive","Made_Soft"),("Parent","Made_Poof_4x4_Blur"))=="Parent"&&Picture("Emissive",("Emissive","Made_Puff_4x3a"),("Parent","Made_Poof_4x4")) is null&&Picture("Emissive",("Emissive","Made_Soft"),("Parent","Made_Flash_1x4")) is null&&Picture("Emissive",("Emissive","Made_White"),("Alpha_Base","Made_Ring_4x4")) is null,"A picture that is cut into a grid is the sheet, not the soft square laid over it");
  NativeVfx.Surface Card(string blend,Func<int,int,int> light,int sheet=0)=>new("card"+Guid.NewGuid(),"/Test/M_Card","EBlendMode::"+blend,"",32,32,[..Enumerable.Range(0,32*32).SelectMany(i=>new[]{(byte)255,(byte)255,(byte)255,(byte)light(i%32,i/32)})],1,1,new(1,1,1),false,"Made"){FlipColumns=sheet,FlipRows=sheet};
  int Corner(NativeVfx.Surface s)=>vfx.SoftCard(s).Bgra[3];int Middle(NativeVfx.Surface s){var c=vfx.SoftCard(s);return c.Bgra[(c.Height/2*c.Width+c.Width/2)*4+3];}var noise=Card("BLEND_Translucent",(x,y)=>120+(x*7+y*5)%60);var dot=Card("BLEND_Translucent",(x,y)=>Math.Max(0,255-20*(int)Math.Sqrt((x-16)*(x-16)+(y-16)*(y-16))));var ramp=Card("BLEND_Translucent",(_,y)=>y*8);
  require(Corner(noise)==0&&Middle(noise)>100&&ReferenceEquals(vfx.SoftCard(dot),dot)&&ReferenceEquals(vfx.SoftCard(ramp),ramp)&&Corner(Card("BLEND_Masked",(_,_)=>200))==200&&Corner(Card("BLEND_Translucent",(_,_)=>200,4))==200,"A card whose picture has no shape of its own fades out round instead of being a hard square");
 }
 // Two agents with one ability each. Every clip is two frames of one bone, filled with the ability's own number.
 static void Arms(string folder,string set,string plainSet,Action<bool,string> require)
 {
  void Write(string root,string agent,float value,bool list)
  {
   var at=Path.Combine(root,"ability-pov");Directory.CreateDirectory(at);var clip=new float[20];Array.Fill(clip,value);var binary=new byte[16+80];"MVMPOV01"u8.CopyTo(binary);Buffer.BlockCopy(clip,0,binary,16,80);var name="Ability_"+agent;
   var json=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-ability-pov-2",animation_binary=new{file="ability-pov.bin",sha256=Sha(binary)},abilities=new[]{new{equipment_class=name,agent,library=name,slots=new{arms_reference="ref "+agent},montages=Array.Empty<object>(),rig=(string?)null}},
    clips=new[]{new{name="ref "+agent,target="arms",weapon=name,byte_offset=16,frames=2,bones=new[]{"Root"}}},rigs=Array.Empty<object>(),recorded_effects=Array.Empty<object>()});
   File.WriteAllBytes(Path.Combine(at,"ability-pov.bin"),binary);File.WriteAllBytes(Path.Combine(at,"ability-pov.json"),json);
   if(list)File.WriteAllText(Path.Combine(root,"manifest.json"),JsonSerializer.Serialize(new{files=new[]{new{file="ability-pov/ability-pov.json",sha256=Sha(json)},new{file="ability-pov/ability-pov.bin",sha256=Sha(binary)}}}));
  }
  string a=Path.Combine(set,"Testagent"),b=Path.Combine(plainSet,"Second"),c=Path.Combine(plainSet,"Testagent");Write(a,"Testagent",1,true);Write(b,"Second",2,false);Write(c,"Outsider",3,false);
  var arms=new PovLibrary(new HashSet<string>(["testagent","Second"],StringComparer.OrdinalIgnoreCase));arms.Add(a);arms.Add(b);arms.Add(c);var (list,clips)=arms.Build();var root=list.RootElement;
  var read=root.GetProperty("clips").EnumerateArray().ToDictionary(x=>x.GetProperty("name").GetString()!,x=>BitConverter.ToSingle(clips,(int)x.GetProperty("byte_offset").GetInt64()+76));
  require(root.GetProperty("abilities").GetArrayLength()==2&&read.Count==2&&read["ref Testagent"]==1&&read["ref Second"]==2&&clips.Length==16+160,"The arms of the match's agents are put together, each with its own clips");
  var one=new PovLibrary(null);one.Add(a);require(one.Build().Clips.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(a,"ability-pov","ability-pov.bin"))),"A single folder is passed on as it is");
  bool Refused(string at){try{new PovLibrary(null).Add(at);return false;}catch(InvalidDataException){return true;}}
  File.AppendAllText(Path.Combine(a,"ability-pov","ability-pov.json")," ");var broken=Refused(a);var bin=Path.Combine(b,"ability-pov","ability-pov.bin");var bytes=File.ReadAllBytes(bin);bytes[^1]^=1;File.WriteAllBytes(bin,bytes);var mixed=new PovLibrary(null);mixed.Add(c);bool Changed(){try{mixed.Add(b);return false;}catch(InvalidDataException){return true;}}
  require(broken&&Changed(),"Changed arm files are refused, listed or not");
 }
 // A smoke zone of an agent whose smoke materials have no translation.
 static void Smoke(string folder,AbilityData data,Action<bool,string> require)
 {
  string zone=Class("Newagent","GameObject_Newagent_Q_Smoke"),bare=Class("Newagent","GameObject_Newagent_Q_BareSmoke"),loop=Class("Newagent","FXC_Newagent_Loop"),end=Class("Newagent","FXC_Newagent_End");
  var times=new{SmokeDelayTime=1.0,SmokeDuration=10.0,SmokeContractDuration=1.0,SmokeExpandDuration=.5,SmokeEndTelegraphDuration=2.0};var spawners=new[]{new{component="Puff",ally=Puff,enemy=Puff}};
  var json=Effects((zone,new{scalars=times,fxc=new{FXC_SmokeIntroLoop=loop,FXC_SmokeEndTelegraph=end}}),(bare,new{scalars=times,fxc=new{FXC_SmokeIntroLoop=loop}}),(loop,new{spawners}),(end,new{spawners,scalars=new Dictionary<string,double>{["Extra Triangle Radius"]=450}}));
  var at=Path.Combine(folder,"smoke");Directory.CreateDirectory(at);File.WriteAllBytes(Path.Combine(at,"native-vfx.json"),json);var vfx=new NativeVfx([new EffectSets.Source(at,"native-vfx.json",Sha(json),"Newagent",Version("13.11"))]);
  AbilityData.Object Zone(string path)=>new(1,path,"Default__X","world_object",0,12100,true,default,0,0);NativeVfxScene.PlainSmoke? Ball(string path)=>NativeVfxScene.PlainSmokeFor(vfx,vfx.ActorFor(path)!,NativeVfxScene.SmokePhases(vfx,vfx.ActorFor(path)!,Zone(path),true,out _));
  require(Ball(zone) is{RadiusCm:450}&&Ball(bare) is{RadiusCm:NativeVfxScene.PlainSmokeRadiusCm},"An unknown smoke is a plain ball of its own size, else of the usual one");
  var actor=vfx.ActorFor(zone)!;double Size(double age)=>NativeVfxScene.PlainSmokeSize(actor,age,11);require(Size(.9)==0&&Size(1.25) is >.5 and <1&&Size(5)==1&&Size(11.5) is >0 and <1&&Size(12)==0,"It waits, opens, holds and closes with the smoke's own times");
  // Without a set for the match a plain smoke is still drawn: a traced frame must not ask the missing set about it.
  var off=Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF");Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");
  try
  {
   var part=new NativeVfxScene.Part(new float[36],[0,1,2],new("made up","made up","BLEND_Translucent","MSM_Unlit",1,1,[90,86,84,255],0,1,new(1,1,1),false,""),new(5,5,5),1,false,false,"particle","/Game/Characters/Vampire/Made/Up",0);
   require(!GpuWorldRenderer.RasterOnly(part)&&!GpuWorldRenderer.UsesHdrCoverage(part),"A traced frame of a match without an effect set asks for none");
  }finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);}
  // Brimstone's smoke: its solid ball has a look of its own, the see-through layers over it are left out, other agents' materials are not touched.
  object Bomb(string parent,string blend)=>new{chain=new[]{new{path="/Test/"+parent+"_Inst"},new{path="/Test/"+parent}},blend="EBlendMode::"+blend,shading="EMaterialShadingModel::MSM_Unlit",scalars=new Dictionary<string,double>{["EmissiveA_Power"]=2},textures=new{}};
  var bombs=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-native-vfx-1",materials=new Dictionary<string,object>{["shell"]=Bomb("SmokeBomb","BLEND_Opaque"),["end"]=Bomb("SmokeBomb_Dissipation_MAT","BLEND_Masked"),["copy"]=Bomb("SmokeBomb_Dissipation_MAT","BLEND_Translucent"),["inside"]=Bomb("SmokeBomb_Interior_MAT","BLEND_Masked"),["lines"]=Bomb("SmokeBomb_b_Trans_AllInOne_MAT","BLEND_Translucent"),["other"]=Bomb("SmokeBombPoof","BLEND_Translucent")},meshes=new{},particles=new{},actors=new{}});
  File.WriteAllBytes(Path.Combine(at,"bombs.json"),bombs);var bomb=new NativeVfx([new EffectSets.Source(at,"bombs.json",Sha(bombs),"Newagent",Version("13.11"))]);int Family(string m)=>bomb.SmokeLookFor(m)?.Family??0;
  require(Family("shell")==10&&Family("end")==10&&Family("inside")==11&&Family("copy")==0&&Family("lines")==0&&Family("other")==0&&bomb.SmokeLookFor("shell") is{Shell:true,Dynamic:null} solid&&solid.Params[15]==2&&bomb.SmokeLayerLeftOut("copy")&&bomb.SmokeLayerLeftOut("lines")&&!bomb.SmokeLayerLeftOut("shell")&&!bomb.SmokeLayerLeftOut("other"),"Brimstone's smoke has its own look, and layers that cannot be read are left out");
  bool Gone(string name)=>NativeVfxScene.OmenLayerLeftOut("/Game/Characters/Wraith/S0/VFX/Materials/"+name);
  require(Gone("Dome_Overlay")&&!Gone("Dome_Inner")&&!Gone("Dome_outter")&&!Gone("radial_anim")&&!NativeVfxScene.OmenLayerLeftOut("/Game/Characters/Other/S0/VFX/Materials/Dome_Overlay"),"Omen's smoke is a ball: the see-through layer with a tall neck is left out");
  // What the game puts on the player's own screen: a large card without its material's own masks is left out and named, sparks stay.
  static float[] Card(double depth,double half){var v=new float[36];for(var i=0;i<3;i++){v[i*12]=(float)depth;v[i*12+1]=(float)(i==1?half:-half);v[i*12+2]=(float)(i==2?half:-half);}return v;}
  string rewind=Class("Testagent","FXC_Testagent_Q_Timer"),aura=Class("Testagent","FXC_Testagent_Q_Aura");object Screen(bool camera)=>new{components=Array.Empty<object>(),hud=new[]{new{component="Bars",particle=Puff,attach_camera=camera,perspective=camera?"HUD":"3P"}}};
  var screens=Effects((rewind,Screen(true)),(aura,Screen(false)));File.WriteAllBytes(Path.Combine(at,"screens.json"),screens);var shown=new NativeVfx([new EffectSets.Source(at,"screens.json",Sha(screens),"Testagent",Version("13.11"))]);
  NativeVfxScene.Part OnScreen(double depth,double half,bool fades=false)=>new(Card(depth,half),[0,1,2],new("made up",Bare,"BLEND_Additive","MSM_Unlit",1,1,[255,255,255,255],1,1,new(1,1,1),false,"",Fades:fades),new(1,1,1),1,true,false,"particle",rewind,depth);
  require(NativeVfxScene.FlatScreenCard(shown,rewind,OnScreen(6.4,3))&&!NativeVfxScene.FlatScreenCard(shown,rewind,OnScreen(50,1))&&!NativeVfxScene.FlatScreenCard(shown,rewind,OnScreen(6.4,3,true))&&!NativeVfxScene.LargeOnScreen([]),"A large card on the player's own screen is drawn only when its look is known");
  NativeVfx.RecordedEffect Played(string path,string kind="play")=>new(1000,1,0,kind,1,path,"recorded",2000,null,null,null,null,0);var leftOut=NativeVfxScene.ScreenEffectsLeftOut(shown,[Played(rewind),Played(rewind,"oneshot"),Played(rewind,"at_location"),Played(aura),Played(aura+"_Unknown")]);
  require(leftOut.Count==1&&leftOut[rewind]==2&&MatchGaps.ForScreens(leftOut).ToArray() is [{Kind:MatchGaps.Abilities,Mark:GapMark.Missing}]&&!MatchGaps.ForScreens(new Dictionary<string,int>()).Any(),"Such effects are named as missing; what others see on the body is not one of them");
  // Storm clouds and fog far outside a map are listed by its preparation, not drawn, and named; the sky dome is drawn.
  MapPack Far(string mapName,string? evidence)
  {
   var mapRoot=Path.Combine(at,mapName);var listed=Path.Combine(mapRoot,"mapkit-evidence","backdrop");Directory.CreateDirectory(listed);if(evidence is not null)File.WriteAllText(Path.Combine(listed,"backdrop-evidence.json"),evidence);
   return new(){Codename="Testmap",Name="Test map",BuiltIn=false,Placeholder=false,ScenePath=Path.Combine(mapRoot,"scene.glb"),SceneSha256=new string('a',64),Root=mapRoot};
  }
  const string dome="\"sky\":{\"kind\":\"sky\",\"placement_count\":1}";
  require(MatchGaps.ForBackdrop(Far("far-storm","{\"elements\":{\"vista:Storm\":{\"kind\":\"vista\",\"placement_count\":3},"+dome+"}}")).ToArray() is [{Kind:MatchGaps.Map,Mark:GapMark.Missing} storm]&&storm.Note.StartsWith("3 pieces",StringComparison.Ordinal)&&
   !MatchGaps.ForBackdrop(Far("far-sky","{\"elements\":{"+dome+"}}")).Any()&&!MatchGaps.ForBackdrop(Far("far-none",null)).Any()&&!MatchGaps.ForBackdrop(Far("far-broken","{")).Any(),"Moving scenery far outside the map is named as missing");
  // The game renamed the property of the lasting effect, and a smoke can have another structure than the shared one.
  string renamed=Class("Newagent","GameObject_Newagent_Q_NewSmoke"),unlike=Class("Newagent","GameObject_Newagent_4_Smoke"),omen="/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke";
  var later=Effects((renamed,new{scalars=times,fxc=new{FXC_SmokeLoop=loop}}),(unlike,Puffs()),(omen,new{scalars=times,fxc=new{FXC_SmokeLoop=loop}}),(loop,new{spawners}));File.WriteAllBytes(Path.Combine(at,"later.json"),later);
  var now=new NativeVfx([new EffectSets.Source(at,"later.json",Sha(later),"Newagent",Version("13.11"))]);bool Zoned(string path)=>NativeVfxScene.SmokePhases(now,now.ActorFor(path)!,Zone(path),true,out _) is [{Key:"FXC_SmokeIntroLoop",Start:1},..]&&!NativeVfxScene.NeedsBall(now,Zone(path));
  require(Zoned(renamed)&&Zoned(omen)&&!NativeVfxScene.IsOmenSmokeZone(now.ActorFor(omen)!),"A smoke keeps its phases when the game renames the property of its lasting effect");
  require(NativeVfxScene.HasLook(now,now.ActorFor(unlike)!)&&!NativeVfxScene.HasLook(now,now.ActorFor(renamed)!),"An orb whose class carries nothing to draw is named as missing instead of counted as shown");
  require(NativeVfxScene.NeedsBall(now,Zone(unlike))&&NativeVfxScene.ShownPlain(now,Zone(unlike))&&NativeVfxScene.WhyNotDrawn(now,data,Zone(unlike)) is null&&!NativeVfxScene.NeedsBall(null,Zone("/Game/Characters/Global/Smoke/GameObject_Zone_Smoke_ApplyBuffsOnCameraEnter")),"A smoke with an unknown structure is a ball, a helper object of the game is not");
  var called="/Game/Characters/Other/S0/Ability_MapTargetSmoke/GameObject_Other_4_Smoke_ProductionNEW";AbilityData.Object Named(string leaf,string kind="world_object")=>Zone(Class("Other",leaf)) with{Kind=kind};
  require(NativeVfxScene.IsSmokeByName(Zone(called))&&NativeVfxScene.IsSmokeByName(Named("Zone_Other_4_Smoke"))&&NativeVfxScene.IsSmokeByName(Named("GameObject_Other_NewSmoke_PDS"))&&!NativeVfxScene.IsSmokeByName(Named("GameObject_Other_4_SmokeManager_Production"))&&!NativeVfxScene.IsSmokeByName(Named("Projectile_Other_4_Smoke","projectile"))&&!NativeVfxScene.IsSmokeByName(Named("Ability_Other_4_Smoke","equipment")),"A smoke is told by its class name, its manager, throw and held ability are not smokes");
  double Later(string path,double age)=>NativeVfxScene.SmokeSizeByName(Zone(path),age);require(NativeVfxScene.WhyNotDrawn(vfx,data,Zone(called)) is null&&NativeVfxScene.ShownPlain(vfx,Zone(called))&&Later(called,.9)==0&&Later(called,6)==1&&Later(called,11.8) is >0 and <1&&Later(called,12.1)<1e-9&&Later(Class("Other","Zone_Other_4_Smoke"),.6)==1,"A smoke outside the prepared effects is still a ball for its recorded life");
 }
}
