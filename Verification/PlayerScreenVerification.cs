using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU only, made-up data: the flash and nearsight layer, how they look over time, map objects (orbs, walls, doors) with their prepared
// meshes, and the rows and the one line about what a match lacks. No replay, game data, window or installed preview is read.
static class PlayerScreenVerification
{
 static readonly string replay=new('a',64),mesh=new('b',64),other=new('c',64);
 static byte[] Json(object value)=>JsonSerializer.SerializeToUtf8Bytes(value);
 static readonly string Leer="/Game/Characters/Vampire/S0/Ability_4/Projectile_X",Paranoia="/Game/Characters/Wraith/S0/Ability_Q/Projectile_X",Flare="/Game/Characters/Phoenix/S0/Ability_E/Projectile_X",Orb="/Game/GameObjects/CollectibleOrbs/UltPointOrb",Rock="/Game/Environment/Breakables/Rock/BP_Rock",Plate="RespawningWallPlate_7",Box="DescentBox_v1_3";
 static bool Refused(Action a){try{a();return false;}catch(Exception e)when(LayerRows.Unreadable(e)){return true;}}
 static bool Near(double a,double b,double tolerance=1e-6)=>Math.Abs(a-b)<=tolerance;
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Player screen check failed: "+name);checks.Add(name);}
  Blinds(Check);Objects(Check);Gaps(Check);return checks;
 }
 static void Blinds(Action<bool,string> check)
 {
  PlayerBlinds Read(string sha,params object[] rows)=>PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=sha,blinds=rows}),replay,60_000,3);
  var layer=Read(replay,new{player=1,start_ms=9000,end_ms=11000,kind="nearsight",actor_class=Paranoia,cause="x"},new{player=1,start_ms=1000,end_ms=3000,kind="flash",actor_class=Flare},new{player=0,start_ms=59_000,end_ms=70_000,kind="flash",actor_class=(string?)null});
  check(layer.Rows.Count==3&&layer.Skipped==0&&layer.Rows[0].Kind==BlindKind.Flash&&layer.Rows[^1].EndMs==60_000,"Blinds load in time order and end with the match");
  check(layer.At(1,2000).Single().Kind==BlindKind.Flash&&!layer.At(0,2000).Any()&&!layer.At(1,3000).Any()&&!layer.At(1,8999).Any()&&!layer.At(7,2000).Any()&&!layer.At(-1,2000).Any(),"A blind belongs to its player and its time only");
  var odd=Read(replay,new{player=5,start_ms=1,end_ms=2,kind="flash"},new{player=0,start_ms=5,end_ms=5,kind="flash"},new{player=0,start_ms=5,end_ms=9,kind="stun"},"text",new{player=0,start_ms="1",end_ms=9,kind="flash"},new{player=2,start_ms=10,end_ms=20,kind="nearsight"});
  check(odd.Rows.Count==1&&odd.Skipped==5,"An unknown player, an empty time, another kind and a malformed row are left out and counted; the rest still loads");
  check(Refused(()=>Read(other))&&Refused(()=>PlayerBlinds.Read(Json(new{schema="mvm-blinds-9",source_replay_sha256=replay,blinds=Array.Empty<int>()}),replay,1,1))&&Refused(()=>PlayerBlinds.Read("{"u8.ToArray(),replay,1,1))&&Refused(()=>PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=replay}),replay,1,1)),"A layer of another replay, another version or a damaged file is refused as a whole");
  var flash=new PlayerBlind(0,1000,3000,BlindKind.Flash,Flare);double Cover(double t)=>BlindLook.View([flash],t,1).FlashCover;
  check(Cover(999)==0&&Cover(1000)==1&&Cover(2000)==1&&Cover(2475)is>.92 and<.96&&Cover(2950)is>.3 and<.4&&Cover(2999)is>0 and<.02&&Cover(3000)==0,"A flash is white at once, clears along the game's curves and is gone at its recorded end");
  var falling=Enumerable.Range(0,1900).Select(i=>Cover(1100+i)).ToArray();check(falling.Zip(falling.Skip(1)).All(p=>p.First>=p.Second-1e-6),"The white only gets weaker after it hit");
  var glance=new PlayerBlind(0,0,120,BlindKind.Flash,"");check(Enumerable.Range(0,120).Select(t=>BlindLook.FlashCover(glance,t)).All(v=>v is>=0 and<=1)&&BlindLook.FlashCover(glance,120)==0,"A very short flash stays inside its time");
  check(Near(BlindLook.View([flash],1100,.5).FlashCover,Cover(1100)*.5,1e-3)&&BlindLook.View([flash],1100,2).FlashCover<=1&&BlindLook.View([flash,glance with{EndMs=5000}],1100,1).FlashCover<=1,"Strength scales the flash, and two flashes never add up past white");
  var leer=new PlayerBlind(0,1000,3000,BlindKind.Nearsight,Leer);var omen=leer with{Cause=Paranoia};BlindView View(PlayerBlind b,double t)=>BlindLook.View([b],t,1);
  var full=View(leer,2000);check(full is{NearAmount:1,NearInnerCm:500,NearOuterCm:700,HasFlash:false},"Nearsight closes at the game's own distances");
  check(View(leer,1030)is{NearAmount:>0 and<1,NearInnerCm:>500}&&View(leer,1000).NearOuterCm>View(leer,1050).NearOuterCm,"It closes in from further away");
  check(View(leer,3100).HasNear&&!View(leer,3301).HasNear&&View(omen,3700).HasNear&&!View(omen,3751).HasNear&&PlayerBlinds.Read(Json(new{schema=PlayerBlinds.Schema,source_replay_sha256=replay,blinds=new[]{new{player=0,start_ms=1000,end_ms=3000,kind="nearsight",actor_class=Paranoia}}}),replay,9000,1).At(0,3700).Any(),"It clears after its recorded end, faster for Leer than for Paranoia");
  check(full.Near.R>full.Near.B&&View(omen,2000).Near is var purple&&purple.B>purple.R&&View(leer with{Cause=""},2000).HasNear,"Leer is red, Paranoia is purple, and an unknown cause is still dark");
  var pose=new CameraPose(0,0,0,0,0,0,90);ReplayFrame Frame(PovKind pov,int player=0)=>new(2000,pose,-1,-1,false,false,"check",Pov:pov){Player=player};
  check(PlayerBlinds.Applies(Frame(PovKind.CameraAndWeapon))&&PlayerBlinds.Applies(Frame(PovKind.CameraOnly))&&!PlayerBlinds.Applies(Frame(PovKind.None))&&!PlayerBlinds.Applies(Frame(PovKind.CameraAndWeapon,-1)),"Only a player's own view is blinded, never a free camera");
  // The switch: on by default, stored only when changed, keyed like the other effects.
  check(EffectSwitches.Default.Blinds is{Enabled:true,Strength:1}&&EffectSwitches.ForProject(EffectSwitches.Default)is null&&EffectSwitches.ForProject(EffectSwitches.Default with{Blinds=new(false)})is{Blinds.Enabled:false},"The switch is on by default and a changed one is kept in the project");
  var saved=JsonSerializer.Deserialize<EffectSwitches>(Encoding.UTF8.GetBytes("""{"Muzzle":{"Enabled":false,"Strength":1}}"""))!;check(saved.Blinds.IsDefault&&!saved.Muzzle.Enabled,"A project from before this switch opens with it on");
  var id=EffectKeyCatalog.Id(EffectSwitches.BlindsIndex,false);var keys=new SceneKeyAnimation([new SceneKeyTrack{Property=id,Keys=[new(){TimeMs=0,Value=[1],Ease=SceneKeyEase.Hold},new(){TimeMs=1000,Value=[0],Ease=SceneKeyEase.Hold}]}]);
  check(id.StartsWith(EffectKeyCatalog.BlindsPrefix,StringComparison.Ordinal)&&SceneKeyCatalog.All.Any(c=>c.Id==id)&&keys.SampleEffects(EffectSwitches.Default,500)is{Blinds.Enabled:true}&&keys.SampleEffects(EffectSwitches.Default,1500)is{Blinds.Enabled:false,Muzzle.Enabled:true},"The switch can be keyed on its own");
 }
 static object Asset(string file,string? name=null,double[]? at=null,double[]? move=null,string? sha=null,object? curve=null)=>new{file,sha256=sha??mesh,actor_name=name,location=at,rotation=new[]{0d,90,0},scale=new[]{1d,2,1},move,move_curve=curve};
 static MapObjectAssets Assets(string folder,params object[] rows)=>MapObjectAssets.Read(Json(new{schema=MapObjectAssets.Schema,codename="Test",objects=rows}),folder,"test");
 static MatchMapObjects Match(object orbs,object walls,object doors)=>MatchMapObjects.Read(Json(new{schema=MatchMapObjects.Schema,source_replay_sha256=replay,coordinates="ue_source_cm",orbs,walls,doors}),replay,100_000,[1000,40_000]);
 static void Objects(Action<bool,string> check)
 {
  var folder=Path.Combine(Path.GetTempPath(),"mvm-map-objects-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var match=Match(new object[]{new{actor_guid=5,class_path=Orb,x=100,y=200,z=300,start_ms=2000,end_ms=9000,picked_up_ms=(int?)null},new{actor_guid=6,class_path=Orb+".UltPointOrb_C",x=0,y=0,z=0,start_ms=2000,end_ms=30_000,picked_up_ms=8000}},
    new object[]{new{actor_guid=7,class_path=Rock,x=1,y=2,z=3,yaw=90,pitch=0,roll=0,scale=new[]{1,1,1},start_ms=0,end_ms=100_000,broken_ms=(int?)null},new{actor_guid=8,actor_name=Plate,start_ms=0,end_ms=100_000,breaks=new object[]{new object?[]{5000,40_000},new object?[]{60_000,null}}}},
    new object[]{new{actor_guid=9,actor_name=Box,start_ms=0,end_ms=100_000,moves=new object[]{new object?[]{10_000,12_000},new object?[]{70_000,null}}}});
   check(match.Rows.Count==5&&match.Skipped==0,"Orbs, walls and doors load");
   var shutter=Match(Array.Empty<int>(),Array.Empty<int>(),new object[]{new{actor_guid=10,actor_name="Shutter",start_ms=0,end_ms=100_000,changes=new object[]{new{time_ms=10_000,part="Door",values=new{IsOpen=true}},new{time_ms=50_000,part="Door",values=new{IsOpen=false}}},moves=new object[]{new object?[]{10_000,12_000},new object?[]{50_000,52_000}}}});
   var shutterDoor=shutter.Rows.Single();double Shutter(double t)=>shutterDoor.MovedAt(t,shutter.Rounds);
   check(Shutter(9000)==0&&Near(Shutter(11_000),.5)&&Shutter(30_000)==1&&Near(Shutter(51_000),.5)&&Shutter(60_000)==0,"A door with recorded IsOpen changes opens and closes in the recorded direction");
   MatchMapObject Row(int guid)=>match.Rows.Single(r=>r.Guid==guid);
   check(!Row(5).ShownAt(1999)&&Row(5).ShownAt(2000)&&!Row(5).ShownAt(9000),"An orb is there until it goes with its round");
   check(Row(6).ShownAt(7999)&&!Row(6).ShownAt(8000)&&!Row(6).ShownAt(29_000),"A picked up orb is gone from the moment it was taken");
   check(Row(8).ShownAt(4999)&&!Row(8).ShownAt(5000)&&!Row(8).ShownAt(39_999)&&Row(8).ShownAt(40_000)&&!Row(8).ShownAt(60_000)&&!Row(8).ShownAt(99_999),"A wall is gone from its break until it is whole again");
   double Moved(long t)=>Row(9).MovedAt(t,match.Rounds);check(Moved(9000)==0&&Near(Moved(11_000),.5)&&Moved(30_000)==1&&Moved(40_000)==0&&Moved(69_999)==0&&Moved(70_000)==1,"A door moves in its recorded time and is back when the next round begins");
   File.WriteAllBytes(Path.Combine(folder,"box.glb"),ScreenPropsVerification.TestGlb());var sha=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(folder,"box.glb"))));
   var assets=Assets(folder,Asset("box.glb",name:Plate,at:[10,20,30],sha:sha),Asset("box.glb",name:Box,at:[0,0,500],move:[0,0,-300],sha:sha),Asset("gone.glb",name:"RespawningWallPlate_9",at:[1,1,1]));
   var broken=Match(Array.Empty<int>(),new object[]{new{class_path=Rock,x=1,y=2,z=3,start_ms=0,end_ms=100_000,broken_ms=5}},Array.Empty<int>());
   check(assets.Count==3&&assets.For(Row(8))is not null&&match.Unprepared(assets)is{Count:1} left&&left[MapObjectKind.Orb]==2&&match.Unprepared(assets,o=>o.Kind==MapObjectKind.Orb).Count==0,"Walls and doors find their mesh by name, and an orb without a look is counted");
   check(Row(7).OfTheMap&&!broken.Rows[0].OfTheMap&&broken.Unprepared(assets)[MapObjectKind.Wall]==1,"A small breakable belongs to the map until it breaks");
   var props=Assets(folder,Asset("box.glb",name:"Pot",at:[1,2,3.4],sha:sha),Asset("box.glb",name:"Pot",at:[500,2,3],sha:sha));
   check(broken.Unprepared(props).Count==0&&broken.At(4,props).Count()==2&&broken.At(5,props).Single().Asset.Location.X==500,"A small breakable with its own mesh is found by its place and goes when it breaks");
   (SceneObjectPose Pose,MapObjectAsset Asset)[] At(long t)=>[..match.At(t,assets)];string Name(int guid)=>MatchMapObjects.IdPrefix+match.Rows.ToList().IndexOf(Row(guid));
   var early=At(3000);check(early.Select(o=>o.Pose.Object.Id).ToHashSet().SetEquals([Name(8),Name(9),MatchMapObjects.IdPrefix+"level/2"]),"Everything whole is drawn, also a wall the replay never mentions");
   check(At(20_000).Select(o=>o.Pose.Object.Id).ToHashSet().SetEquals([Name(9),MatchMapObjects.IdPrefix+"level/2"]),"Broken walls are not drawn");
   Point3D Place(int guid,long t)=>At(t).Single(o=>o.Pose.Object.Id==Name(guid)).Pose.Transform.Transform(new Point3D());
   check((Place(8,3000)-new Point3D(10,-20,30)).Length<1e-6,"A wall stands where the level puts it");
   check((Place(9,3000)-new Point3D(0,0,500)).Length<1e-6&&(Place(9,11_000)-new Point3D(0,0,350)).Length<1e-6&&(Place(9,30_000)-new Point3D(0,0,200)).Length<1e-6,"A door is drawn on its way");
   var plate=At(3000).Single(o=>o.Pose.Object.Id==Name(8)).Pose.Transform.Transform(new Point3D(10,0,40));(double Distance,Vector3D Normal)? Ahead(long t,double range=5000)=>match.InTheWay(t,assets,plate+new Vector3D(-1000,0,0),new(1,0,0),range);
   check(Ahead(3000) is { Distance:>800 and<1000,Normal.X:<-.99 } first&&Ahead(20_000) is null&&Ahead(41_000) is { } again&&Near(again.Distance,first.Distance)&&Ahead(3000,first.Distance-1) is null,"A wall stands in the way of a line until it breaks and when it is whole again");
   var way=Assets(folder,Asset("box.glb",name:Box,at:[0,0,500],curve:new[]{new[]{0d,0},[.2,.6],[1,1]})).Placed.Single();check(way.Way(0)==0&&Near(way.Way(.1),.3)&&Near(way.Way(.6),.8)&&way.Way(1)==1,"A door follows the game's own movement curve");
   check(Refused(()=>Assets(folder,Asset("box.glb",name:Box,at:[0,0,0],curve:new[]{new[]{0d,0},[.2]})))&&Refused(()=>Assets(folder,Asset("box.glb",name:Box,at:[0,0,0],curve:new[]{new[]{0d,0},[.2,.6]}))),"A broken movement curve is refused");
   check(assets.Load(assets.For(Row(8))!)is{Length:>0} parts&&ReferenceEquals(parts,assets.Load(assets.For(Row(8))!))&&assets.Load(assets.Placed.Single(a=>a.ActorName.EndsWith('9')))is null,"A prepared mesh loads once, and a missing one is left out");
   File.AppendAllText(Path.Combine(folder,"box.glb"),"x");check(Assets(folder,Asset("box.glb",name:Plate,at:[1,1,1],sha:sha))is var changed&&changed.Load(changed.For(Row(8))!)is null,"A changed mesh is left out");
   check(Refused(()=>Assets(folder,Asset("../box.glb",name:Plate,at:[1,1,1])))&&Refused(()=>Assets(folder,Asset("box.glb",name:Plate)))&&Refused(()=>Assets(folder,Asset("box.glb",name:Plate,at:[1,1,1],sha:"no")))&&Refused(()=>MapObjectAssets.Read(Json(new{schema=MapObjectAssets.Schema,codename="Else",objects=Array.Empty<int>()}),folder,"Test")),"A mesh outside its pack, a wall without a place and the objects of another map are refused");
   var odd=Match(new object[]{new{class_path=Orb,start_ms=5,end_ms=4,x=1,y=1,z=1},new{class_path=Orb,start_ms=5,end_ms=9},3},Array.Empty<int>(),new object[]{new{actor_name=Box,start_ms=0,end_ms=9,moves=new[]{1,2}}});
   check(odd.Rows.Count==0&&odd.Skipped==4,"Rows without a place, a name or a time are left out and counted");
  }
  finally{Directory.Delete(folder,true);}
 }
 static void Gaps(Action<bool,string> check)
 {
  MatchGap Missing(string kind,string text)=>new(kind,text,GapMark.Missing);
  check(MatchGaps.Line([Missing(MatchGaps.Map,"Haven map"),new(MatchGaps.Light,"map light",GapMark.BestGuess),Missing(MatchGaps.Skins,"2 skins"),Missing(MatchGaps.Sounds,"gun sounds")])=="Missing for this match: Haven map, 2 skins, gun sounds","The line names what is missing and nothing else");
  check(MatchGaps.Line([new(MatchGaps.Map,"Haven",GapMark.Exact)])is null&&MatchGaps.Line([])is null,"Nothing missing, no line");
  check(MatchGaps.Line(Enumerable.Range(1,8).Select(i=>Missing("k"+i,"t"+i)))=="Missing for this match: t1, t2, t3, t4 and 4 more","A long list stays one line");
  using var sample=new ReplayRosterVerification.Sample("AAB",[]);ReplayPack Pack(Action<JsonObject>? change=null)=>sample.Read(change);
  var match=sample.Load();JsonObject Receipt(params string[] agents)=>new(){["schema"]="mvm-replay-preparation-receipt-1",["map_inventory"]=null,["version_tested"]=false,["stand_ins"]=new JsonObject{["map"]=sample.FlatMap(),["agents"]=new JsonArray([..agents.Select(a=>(JsonNode)a)])}};
  var pack=Pack(m=>m["preparation"]=Receipt("Wushu"));var none=PlayerBlinds.LoadFor(pack);var nothing=MatchMapObjects.LoadFor(pack,[]);
  MatchGap[] For(ReplayPack p,MapPack? map,int skins=0,int plain=0,PlayerBlinds? blinds=null,MatchMapObjects? objects=null,MapObjectAssets? assets=null)=>[..MatchGaps.For(p,map,match,skins,plain,false,blinds??none,objects??nothing,assets??MapObjectAssets.None)];
  GapMark? Mark(MatchGap[] rows,string kind)=>rows.Where(r=>r.Kind==kind).Select(r=>(GapMark?)r.Mark).DefaultIfEmpty(null).Max();
  var flat=For(pack,pack.StandIns!.FlatMap);
  check(flat.Single(r=>r.Kind==MatchGaps.Map)is{Mark:GapMark.Missing,Text:"Lotus map"} map&&map.Note.Contains("flat",StringComparison.Ordinal)&&MatchGaps.Line(flat)!.StartsWith("Missing for this match: Lotus map, 1 agent",StringComparison.Ordinal),"A match on its flat map says so first");
  check(flat.Where(r=>r.Kind==MatchGaps.Agents).Select(r=>r.Mark).ToHashSet().SetEquals([GapMark.Missing,GapMark.Exact])&&Mark(flat,MatchGaps.Teams)==GapMark.Exact&&Mark(flat,MatchGaps.Skins)==GapMark.Missing&&Mark(flat,MatchGaps.Sounds)==GapMark.Missing&&Mark(flat,MatchGaps.Blinds)==GapMark.Missing&&Mark(flat,MatchGaps.Version)==GapMark.BestGuess,"Agents, teams, skins, sounds, flashes and an untested game version are listed");
  check(flat.Single(r=>r.Kind==MatchGaps.Movement)is{Mark:GapMark.Exact,Note:""},"With nothing left out, positions, shots and kills are exact");
  using(var torn=new ReplayRosterVerification.Sample("AAB",[(0,2)]).Fall(1,8000))
  {
   torn.Match["kill_calls_left_out"]=2;torn.LeftOut=new(){["shot_without_one_active_shooter"]=3,["hit_without_usable_values"]=1};
   check(MatchGaps.ForRecorded(torn.Load()).ToArray()is[{Mark:GapMark.BestGuess,Text:"positions, aim, shots and kills",Note:"1 death without a known killer. Left out: 2 kills, 3 shots, 1 hit."}],"Left-out kills and shots and deaths without a killer are told with their number");
   torn.LeftOut=null;torn.Match["kill_calls_left_out"]=0;torn.Match["players_left_out"]=new JsonArray(new JsonObject{["agent_codename"]="Wushu"},new JsonObject());var rows=MatchGaps.ForRecorded(torn.Load()).ToArray();
   check(rows is[{Mark:GapMark.BestGuess,Note:"1 death without a known killer."},{Mark:GapMark.Missing,Text:"2 players",Note:"Jett: no movement was recorded."}]&&MatchGaps.Line(rows)=="Missing for this match: 2 players","A left-out player is named as missing");
  }
  var quiet=Pack(m=>{m["preparation"]=Receipt();m["absent_layers"]=new JsonObject{["blinds"]="Nobody was flashed or nearsighted in this replay.",["map_objects"]="No ultimate orb, breakable wall or moving door was recorded in this replay.",["dropped_weapons"]="This layer could not be built for this replay; the rest of the match is complete."};});
  var calm=For(quiet,null);check(Mark(calm,MatchGaps.Blinds)==GapMark.Exact&&Mark(calm,MatchGaps.Orbs)==GapMark.Exact&&Mark(calm,MatchGaps.Dropped)==GapMark.Missing&&Mark(calm,MatchGaps.Map)==GapMark.Missing,"Nothing recorded is not the same as missing");
  // What only the open match can tell: gun sounds, the spike and the agents without prepared abilities.
  MatchGap[] Guns(GunSoundCoverage? g,string? text)=>[..MatchGaps.ForGuns(g,text)];
  check(Guns(null,null).Length==0&&Guns(null,GunSoundBank.NotPrepared)is[{Mark:GapMark.Missing,Text:"gun sounds"}]&&Guns(new(9,0,0,[]),"none")is[{Mark:GapMark.Missing}]&&Guns(new(9,7,0,[("Odin",2)]),"7 of 9")is[{Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"sounds of 1 gun",Note:"Odin"}],"Gun sounds are missing, there, or there without some guns");
  check(Guns(new(9,9,0,[]){Borrowed=4},"9 of 9")is[{Mark:GapMark.BestGuess},{Kind:MatchGaps.SkinSounds,Mark:GapMark.Missing,Text:"own sound of 4 skin shots"}],"Skin shots with the plain gun's sound are named");
  check(MatchGaps.ForSpike(null).Mark==GapMark.BestGuess&&MatchGaps.ForSpike("not prepared")is{Mark:GapMark.Missing,Note:"not prepared"},"The spike is drawn or named as missing");
  MatchGap[] Worn(int buddies,int hung,params SkinMatch[] how)=>[..MatchGaps.ForSkins([..how.Select(m=>new ShownSkin("made up",m))],buddies,hung)];
  check(Worn(0,0,SkinMatch.PlainGun,SkinMatch.Exact,SkinMatch.PlainGun)is[{Mark:GapMark.BestGuess,Text:"1 skin"}]&&Worn(0,0,SkinMatch.PlainGun)is[{Mark:GapMark.Exact}],"Plain guns are no missing skins");
  check(Worn(0,0,SkinMatch.StandardColours,SkinMatch.OtherLevel,SkinMatch.OtherColours)is[{Mark:GapMark.BestGuess,Text:"3 skins in another version"}]&&MatchGaps.Line(Worn(0,0,SkinMatch.Exact,SkinMatch.OtherLevel))is null,"A near version of a skin is a best guess, not missing");
  check(MatchGaps.Line(Worn(3,1,SkinMatch.Missing,SkinMatch.Exact,SkinMatch.PlainGun,SkinMatch.DefaultKnife))=="Missing for this match: 1 skin, 1 knife in first person, 2 gun buddies"&&Worn(2,2)is[{Mark:GapMark.BestGuess,Text:"2 gun buddies"}],"Only the skins, knives and buddies that are really missing are counted");
  check(MatchGaps.ForAbilities(true,true,["Wushu"]).ToArray()is[{Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"abilities of 1 agent"} named]&&named.Note.StartsWith("Jett",StringComparison.Ordinal)&&MatchGaps.ForAbilities(true,false,[]).Single().Text=="ability effects"&&MatchGaps.ForAbilities(true,true,[]).Count()==1,"An agent without prepared abilities is named");
  // The map names a door whose state no replay tells, and a shield this replay does name.
  var known=Match(Array.Empty<int>(),new object[]{new{actor_name="WindowShieldA",start_ms=0,end_ms=100_000,breaks=new object[]{new object?[]{10,null}}}},Array.Empty<int>());
  var silent=MapObjectAssets.Read(Json(new{schema=MapObjectAssets.Schema,codename="Test",objects=Array.Empty<int>(),not_read=new[]{"TimedDoor_1","WindowShieldA"}}),"","test");
  File.WriteAllText(Path.Combine(sample.Root,"objects.json"),"{}");var heard=For(Pack(m=>{m["preparation"]=Receipt();m["layers"]!["map_objects"]=new JsonObject{["file"]="objects.json",["sha256"]=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("{}"u8))};}),null,objects:known,assets:silent);
  check(heard.Single(r=>r.Kind==MatchGaps.Doors)is{Mark:GapMark.Missing,Text:"1 moving door"}&&heard.Single(r=>r.Kind==MatchGaps.Walls)is{Mark:GapMark.Missing,Text:"1 breakable wall"} shield&&shield.Note.Contains("not when one is closed",StringComparison.Ordinal),"A door whose state no replay tells is named as missing once");
  // What a finished map was built without is named, with the numbers in the panel.
  var bare=new MapPack{Codename="Test",Name="Made-up",BuiltIn=false,Placeholder=false,ScenePath=Path.Combine(sample.Root,"scene.glb"),SceneSha256=new string('a',64)};
  var holed=MapObjectAssets.Read(Json(new{schema=MapObjectAssets.Schema,codename="Test",objects=Array.Empty<int>(),left_out=new{water=3,decals=1,later=2,particles=0}}),"","test");
  check(For(pack,bare,assets:holed).Single(r=>r.Kind==MatchGaps.Map&&r.Mark==GapMark.Missing)is{Text:"map details (water, wall marks)",Note:"The map is built without 3 water surfaces, 1 wall mark or sign."}&&For(pack,bare).Count(r=>r.Kind==MatchGaps.Map)==1,"What a map is built without is named");
  // Rows any part may add: one per kind and mark, the latest wins.
  const string kind="Check";var changes=0;void Count()=>changes++;MatchGaps.Changed+=Count;
  try
  {
   MatchGaps.Clear(kind);changes=0;MatchGaps.Add(kind,"3 things",GapMark.Missing);MatchGaps.Add(kind,"2 things",GapMark.Missing);MatchGaps.Add(kind,"2 things",GapMark.Missing);MatchGaps.Add(kind,"1 thing",GapMark.Exact);
   check(MatchGaps.Rows.Where(r=>r.Kind==kind).Select(r=>r.Text).SequenceEqual(["1 thing","2 things"])&&changes==3,"A row is replaced by a later one of its kind and mark, and only a change is announced");
   MatchGaps.Clear(kind);check(MatchGaps.Rows.All(r=>r.Kind!=kind)&&changes==4,"A kind can be taken back");
  }
  finally{MatchGaps.Changed-=Count;MatchGaps.Clear(kind);}
 }
}
