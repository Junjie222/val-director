using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// CPU only: the readers of the layers the importer writes, on made-up rows, and the replay counts and offers on Home.
// MVM_CHECK_PACK=<replay-manifest.json> also loads every layer of one real prepared replay; its numbers are not printed.
static class ImportedLayersVerification
{
 const long Duration=20000;const string Creature="/Game/Characters/Test/S0/Ability_E/Pawn_Test_Creature",Thrown="/Game/Characters/Test/S0/Ability_Q/Projectile_Test";
 static readonly string Replay=new('a',64);
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  void Refused(Action action,string name){try{action();}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or KeyNotFoundException or JsonException){checks.Add(name);return;}throw new InvalidOperationException("Accepted: "+name);}
  var old=Directory.CreateTempSubdirectory("mvm-old-motion-").FullName;try{Require(HavenSovaMotionVerification.Run(old)==0,"The older drone file is still read as before");}finally{Directory.Delete(old,true);}
  Motion(Require,Refused);Inspections(Require,Refused);Home(Require);
  if(Environment.GetEnvironmentVariable("MVM_CHECK_PACK") is {Length:>0} pack)RealPack(pack,Require);
  return checks;
 }
 static byte[] Bytes(object value)=>JsonSerializer.SerializeToUtf8Bytes(value);
 static string Sha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
 static void Motion(Action<bool,string> require,Action<Action,string> refused)
 {
  object Track(int guid,string path,string source,params double[][] rows)=>new{actor_guid=guid,class_path=path,source,rows};
  byte[] File_(params object[] tracks)=>Bytes(new{schema=HavenSovaMotion.CompactSchema,source_replay_sha256=Replay,duration_ms=Duration,tracks});
  HavenSovaMotion.Data Read(byte[] bytes,int tracks,int samples)=>HavenSovaMotion.Read(bytes,Sha(bytes),Replay,Duration,tracks,samples);
  AbilityData.Object Actor(int guid,string path,string kind)=>new(guid,path,path,kind,1000,3000,true,new(10,-20,30),45,0,-15);
  var data=Read(File_(Track(5,Creature,"movement",[1000,0,0,50,10,80],[1100,100,0,50,20,80],[1500,100,0,50,20,80],[1600,200,0,50,20,80]),Track(6,Thrown,"replicated_movement",[1200,500,600,700,90,30])),2,5);
  require(data.Tracks.Count==2&&data.Classes[5]==Creature&&data.Flights.SetEquals([6]),"Creatures of any class and projectiles are read from one file");
  var path=HavenSovaMotion.Path(Actor(5,Creature,"ability_pawn"),data)!;var middle=path(.05);var rest=path(.3);
  require(Math.Abs(middle.OffsetX-50)<1e-9&&Math.Abs(rest.OffsetX-100)<1e-9&&Math.Abs(path(9).OffsetX-200)<1e-9,"A creature moves between its recorded rows, rests, and stays at its last one");
  require(middle.M13==0&&middle.M33==1&&Math.Abs(middle.M11-Math.Cos(Math.PI/12))<1e-9,"A creature turns with its yaw and never tilts with its view");
  require(HavenSovaMotion.Path(Actor(5,Thrown,"ability_pawn"),data)is null&&HavenSovaMotion.Path(Actor(7,Creature,"ability_pawn"),data)is null&&HavenSovaMotion.Path(Actor(5,Creature,"ability_pawn")with{StartMs=5000,EndMsExclusive=6000},data)is null,"Another class, another actor and another time get no path");
  var flight=HavenSovaMotion.Flight(Actor(6,Thrown,"projectile"),data)!;
  require(flight.Count==2&&flight[0]is{TimeMs:1000,YawDeg:45,ViewPitchDeg:-15}&&flight[0].Position==new System.Windows.Media.Media3D.Point3D(10,20,30)&&flight[1].Position.X==500,"A projectile starts at its spawn and goes on through its recorded positions");
  require(HavenSovaMotion.Flight(Actor(5,Creature,"ability_pawn"),data)is null&&HavenSovaMotion.Path(Actor(6,Thrown,"ability_pawn"),data)is null,"Creatures and projectiles are never mixed up");
  double[][] ok=[[1000,0,0,0,0,0]];
  refused(()=>Read(File_(Track(5,Creature,"movement",ok)),1,2),"A wrong number of rows is refused");
  refused(()=>Read(File_(Track(5,Creature,"movement",ok),Track(5,Creature,"movement",ok)),2,2),"The same actor twice is refused");
  refused(()=>Read(File_(Track(5,Creature,"guessed",ok)),1,1),"A track without a recorded source is refused");
  refused(()=>Read(File_(Track(5,"C:/elsewhere","movement",ok)),1,1),"A class outside the game is refused");
  refused(()=>Read(File_(Track(5,Creature,"movement",[1000,0,0,0,0,0],[1000,1,0,0,0,0])),1,2),"Rows out of order are refused");
  refused(()=>Read(File_(Track(5,Creature,"movement",[Duration+1,0,0,0,0,0])),1,1),"Rows after the end of the match are refused");
  refused(()=>Read(File_(Track(5,Creature,"movement",[1000,0,0,0,0])),1,1),"A short row is refused");
 }
 static void Inspections(Action<bool,string> require,Action<Action,string> refused)
 {
  var folder=Directory.CreateTempSubdirectory("mvm-layers-").FullName;
  try
  {
   object Row(int id,int player)=>new{effectId=id,player,characterGuid=100+player,weaponActor=300+player,weaponClass="Vandal",startReplayMs=1000+id*10,stopReplayMs=2000+id*10,classPath="/Game/Test/FXC_Test_Inspect.FXC_Test_Inspect_C",package="/Game/Test/FXC_Test_Inspect",
    startMovementTime=(double?)null,stopMovementTime=(double?)null,nativeGroupActor=1,nativeGroupObject=2,sourceId="made-up source "+new string('x',300),startPacket=1,stopPacket=2,playEventLine=id*2+1,stopEventLine=id*2+2};
   RecordedInspections Load(int count,int players,int player)
   {
    var rows=Enumerable.Range(0,count).Select(i=>Row(i,player)).ToArray();var bytes=Bytes(new{schema="mvm-recorded-inspection-1",source_replay_sha256=Replay,duration_ms=1_000_000,effects=rows,effect_count=count,distinct_start_group_count=count,native_class_count=1});
    var file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");File.WriteAllBytes(file,bytes);using var counts=JsonDocument.Parse($$"""{"effects":{{count}},"start_groups":{{count}},"classes":1}""");
    return RecordedInspections.Load(new PackLayer(file,Sha(bytes),counts.RootElement.Clone()),Pack(players));
   }
   require(Load(5000,1,0).All.Count==5000,"A long match with one player and 5,000 inspections is read");
   require(Load(3,10,9).ActiveForWeapon(309,1500).Count==3,"The tenth player's inspections are found by gun and time");
   refused(()=>Load(1,2,2),"An inspection by a player outside the match is refused");
  }
  finally{Directory.Delete(folder,true);}
 }
 static ReplayPack Pack(int players)=>new()
 {
  Id="made-up",Title="made-up",ReplaySha256=Replay,ReplayBytes=1,Build="++Ares-Core+release-99.01",DurationMs=1_000_000,MapCodename="Jam",MapName="Jam",ReplayPath="made-up.vrf",BuiltIn=false,
  MatchDirectory="",MatchDataSha256=Replay,TracksSha256=Replay,GunfireSha256=Replay,ManifestSha256=Replay,Counts=new(players,1,0,0,0,0,0,0,new Dictionary<string,int>())
 };
 static void Home(Action<bool,string> require)
 {
  DemoInfo Card(ReplayPreparationState? state=null,bool ready=false,bool needs=false,bool checking=false)=>new("x.vrf","x","",[],ready,ready?null:"made-up"){PreparationState=state,NeedsAssets=needs,InspectionPending=checking};
  require(DemoInfo.Count([])==""&&DemoInfo.Count([Card(ready:true)])=="1 ready","Ready replays are counted");
  require(DemoInfo.Count([Card(ready:true),Card(ReplayPreparationState.NeedsMapAssets)])=="1 ready  ·  1 needs its map"&&DemoInfo.Count([Card(needs:true),Card(ReplayPreparationState.NeedsAgentAssets)])=="0 ready  ·  2 need their map","A replay that only needs its map is never counted as not supported");
  require(DemoInfo.Count([Card(checking:true),Card(ReplayPreparationState.Preparing),Card(ReplayPreparationState.Queued),Card(ReplayPreparationState.Failed),Card(ReplayPreparationState.Cancelled),Card(ReplayPreparationState.UnsupportedVersion),Card()])=="0 ready  ·  1 checking  ·  2 preparing  ·  1 failed  ·  1 cancelled  ·  2 not supported","Every other state is named by what it is");
  require(AutomaticReplayImport.OlderNote(null,null) is {CanPrepare:true,Note:{} offer}&&offer.Contains("older Valorant Director",StringComparison.Ordinal),"Older data is offered to be prepared again");
  require(AutomaticReplayImport.OlderNote(ReplayPreparationState.Preparing,"x") is {CanPrepare:false,Note:not null}&&AutomaticReplayImport.OlderNote(ReplayPreparationState.Failed,"Because.") is {CanPrepare:true,Note:{} failed}&&failed.EndsWith("Because.",StringComparison.Ordinal),"Preparing again says so, and a failure keeps the older data and gives the reason");
 }
 static void RealPack(string manifest,Action<bool,string> require)
 {
  var pack=ReplayPacks.ReadReplay(manifest);var match=MatchData.Load(pack.MatchDirectory,pack);
  void Layer(PackLayer? layer,string name,Action<PackLayer> load){if(layer is null){require(pack.Absent.ContainsKey(name),name+" is absent and named");return;}load(layer);require(true,name+" loads");}
  Layer(pack.AbilityMotion,"ability_motion",l=>HavenSovaMotion.Read(File.ReadAllBytes(l.Path),l.Sha256,pack.ReplaySha256,pack.DurationMs,l.Count("tracks"),l.Count("samples")));
  Layer(pack.Inspections,"inspections",l=>RecordedInspections.Load(l,pack));Layer(pack.WeaponState,"weapon_state",l=>RecordedWeaponState.Load(l,pack));
  Layer(pack.DroppedWeapons,"dropped_weapons",_=>DroppedWeaponData.Load(pack));
  Layer(pack.Deaths,"deaths",_=>{if(NativeDeathData.Load(pack,match).All.Count!=pack.Deaths!.Count("recorded"))throw new InvalidDataException("deaths");});
  Layer(pack.Cosmetics,"cosmetics",l=>CosmeticData.Load(l,pack));Layer(pack.RecordedEffects,"recorded_effects",l=>RecordedAbilityEffects.LoadWithMatch(l,pack,match));
  Layer(pack.Abilities,"abilities",l=>AbilityData.Load(l,pack));Layer(pack.MovementState,"movement_state",l=>RecordedMovementState.Load(l,pack,match.Players.Select(p=>p.CharacterGuid).ToArray()));
  Layer(pack.AbilityPresentation,"ability_presentation",l=>{var shown=AbilityData.Load(pack.Abilities!,pack).PresentationWorldObjects;if(shown.Count(o=>o.ContextCharacterGuid>0)==0)throw new InvalidDataException("no owners");});
  foreach(var (layer,name) in new[]{(pack.Spike,"spike"),(pack.Blinds,"blinds"),(pack.WorldEffects,"world_effects"),(pack.MapObjects,"map_objects")})
   Layer(layer,name,l=>{var bytes=File.ReadAllBytes(l.Path);using var doc=JsonDocument.Parse(bytes);if(Sha(bytes)!=l.Sha256||doc.RootElement.GetProperty("source_replay_sha256").GetString()!=pack.ReplaySha256)throw new InvalidDataException(name);});
 }
}
