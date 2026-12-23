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
  WithoutIsoFiles(Require);
  return lines;
 }
 // Reyna's orb has nothing to do with Iso's private files, which no downloaded copy holds.
 static void WithoutIsoFiles(Action<bool,string> require)
 {
  using var match=new Opened("AB",["Vampire","Wushu"],[Thing(1,Orb,"world_object",100,200,50,1000,4000)]);
  require(AbilityPresentation.Available&&!AbilityPresentation.IsoAssets,"Recorded abilities are shown without Iso's private files");
  var world=AbilityPresentation.LoadBundled();require(world.RealmParts==0&&world.Sample(At(2000,0,0,0)) is [{Pose:"reyna_soul_orb_reconstructed",Root:{X:100,Y:-200,Z:50}}]&&world.Sample(At(4000,0,0,0)).Count==0,"Reyna's soul orb is shown at its recorded place for its recorded time");
 }
}
