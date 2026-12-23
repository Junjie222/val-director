using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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
  internal Opened(string teams,string[] agents,JsonObject[] things,JsonObject[]? stays=null,JsonObject[]? effects=null,string? prepared=null)
  {
   sample=new(teams,[]);for(var i=0;i<agents.Length;i++){var p=sample.Match["players"]![i]!;p["agent_codename"]=agents[i];p["agent_name"]=agents[i];}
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
  WithoutIsoFiles(Require);EveryUltimate(Require);
  return lines;
 }
 // Reyna's orb has nothing to do with Iso's private files, which no downloaded copy holds.
 static void WithoutIsoFiles(Action<bool,string> require)
 {
  using var match=new Opened("AB",["Vampire","Wushu"],[Thing(1,Orb,"world_object",100,200,50,1000,4000)]);
  require(AbilityPresentation.Available&&!AbilityPresentation.IsoAssets,"Recorded abilities are shown without Iso's private files");
  var world=AbilityPresentation.LoadBundled();require(world.RealmParts==0&&world.Sample(At(2000,0,0,0)) is [{Pose:"reyna_soul_orb_reconstructed",Root:{X:100,Y:-200,Z:50}}]&&world.Sample(At(4000,0,0,0)).Count==0,"Reyna's soul orb is shown at its recorded place for its recorded time");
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
}
