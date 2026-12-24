using System.Globalization;
using System.Text.Json;
namespace ValorantMvm;

// One reload or drawn gun: when it began and ended, who did it and with which gun (its class path in the replay).
readonly record struct GunAction(long StartMs,long EndMs,int CharacterGuid,string ClassPath,bool Reload);
// How many recorded actions of one kind have a sound.
readonly record struct ActionCoverage(string Name,int Total,int Sounded){public override string ToString()=>string.Create(CultureInfo.InvariantCulture,$"{Name}: {Sounded:N0} of {Total:N0}");}

// Reloads, drawn guns and footsteps. Their times are recorded in the replay; which clip plays and how far it carries is a best guess.
sealed partial class NativeReplayAudioSession
{
 internal const string StepsSchema="mvm-recorded-movement-sounds-1";const double HandlingFarCm=2500,StepsFarCm=5000;const int MaxStepRows=60_000,TailMs=250;
 internal string StepsSha256 {get;private set;}="";
 static readonly string[] StepKinds=["footstep","jump_launch","jump_land"];
 void Add(List<AudioEvent> to,string id,GunClips clips,int pick,long start,long? stop,int guid,AudioFamily family,double far)
 {
  if(clips.First.Length>0)to.Add(new(id+"-first",clips.First[pick%clips.First.Length],start,stop,0,false,clips.Gain,clips.Gain,1,new(guid,true,null,null,null,null),family));
  if(clips.Third.Length>0)to.Add(new(id+"-third",clips.Third[pick%clips.Third.Length],start,stop,0,false,clips.Gain,clips.Gain,1,new(guid,false,null,null,null,null,ThirdPersonOnly:true),family,far));
 }
 void Replace(AudioFamily family,List<AudioEvent> added,Bank sounds)
 {
  SetEvents(events.Where(e=>e.Family!=family).Concat(added));if(added.Count>0)WeaponBankSha256=sounds.Sha256;if(ResolutionPolicyId==ShotsPolicyId)BankSha256=WeaponBankSha256;
 }
 static string ClassPackage(string path){var dot=path.LastIndexOf('.');return dot>path.LastIndexOf('/')?path[..dot]:path;}
 // Reloads and drawn guns from the recorded weapon states. A gun drawn before its player is in the match is left out.
 internal static IReadOnlyList<GunAction> GunActions(MatchData match,RecordedWeaponState states)
 {
  var found=new List<GunAction>();
  for(var i=0;i<match.Players.Count;i++)foreach(var held in states.EquippedIntervals(i))
  {
   if(held.ClassPath is not { } type||!type.Contains("/Gun",StringComparison.Ordinal))continue;var guid=match.Players[i].CharacterGuid;
   if(match.IsAlive(i,held.StartMs))found.Add(new(held.StartMs,held.EndMsExclusive,guid,type,false));
   foreach(var reload in states.Reloads(held.WeaponGuid))if(reload.StartMs>=held.StartMs&&reload.StartMs<held.EndMsExclusive)found.Add(new(reload.StartMs,Math.Min(reload.EndMsExclusive,held.EndMsExclusive),guid,type,true));
  }
  return[..found.OrderBy(a=>a.StartMs).ThenBy(a=>a.CharacterGuid)];
 }
 // The clip of a reload stops when the reload was broken off, and the one of a drawn gun when it was put away again.
 internal IReadOnlyList<ActionCoverage> AddGunActions(string bankFolder,IReadOnlyList<GunAction> actions)=>Guard(()=>
 {
  var sounds=OpenBank(bankFolder);var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var gun in sounds.Catalog.GetProperty("weapons").EnumerateObject())if(gun.Value.ValueKind==JsonValueKind.Object&&gun.Value.TryGetProperty("weapon_class",out var type)&&type.ValueKind==JsonValueKind.String)names.TryAdd(ClassPackage(type.GetString()!),gun.Name);
  var added=new List<AudioEvent>();int[] total=[0,0],sounded=[0,0];var n=0;
  foreach(var a in actions)
  {
   n++;var kind=a.Reload?0:1;total[kind]++;if(!names.TryGetValue(ClassPackage(a.ClassPath),out var gun)||sounds.Find("weapons",gun,a.Reload?"reload":"equip") is not { } clips)continue;
   var start=checked(a.StartMs*TimelineSampleRate/1000);if(start<0||start>DurationFrames||a.CharacterGuid<=0||a.EndMs<=a.StartMs)continue;
   sounded[kind]++;Add(added,"handling-"+n.ToString("D6",CultureInfo.InvariantCulture),clips,n,start,Math.Min(checked((a.EndMs+TailMs)*TimelineSampleRate/1000),DurationFrames),a.CharacterGuid,AudioFamily.Handling,HandlingFarCm);
  }
  Replace(AudioFamily.Handling,added,sounds);return(IReadOnlyList<ActionCoverage>)[new("Reloads",total[0],sounded[0]),new("Drawn guns",total[1],sounded[1])];
 });
 // The layer of recorded footsteps (MovementSounds in tools/replaykit/build_stream_layers.py). players: the character and agent of each player, in the order
 // of the match. An agent without clips of their own, or in an older set, gets the usual ones.
 internal ActionCoverage AddSteps(string bankFolder,PackLayer layer,IReadOnlyList<(int Guid,string Agent)> players)=>Guard(()=>
 {
  var sounds=OpenBank(bankFolder);var bytes=ReadBytes(layer.Path,MaxJsonBytes,default);var hash=Hash(bytes);if(!string.Equals(hash,layer.Sha256,StringComparison.OrdinalIgnoreCase))throw Bad("The recorded footsteps changed since they were prepared.");
  var root=Json(bytes);if(Text(root,"schema")!=StepsSchema||Text(root,"source_replay_sha256")!=ReplaySha256||!root.GetProperty("kinds").EnumerateArray().Select(k=>k.GetString()).SequenceEqual(StepKinds))throw Bad("The recorded footsteps belong to another replay.");
  var added=new List<AudioEvent>();int total=0,sounded=0;
  foreach(var row in root.GetProperty("rows").EnumerateArray())
  {
   if(++total>MaxStepRows)throw Bad("There are too many recorded footsteps.");var ms=row[0].GetInt64();var who=row[1].GetInt32();var kind=row[2].GetInt32();var surface=row[3].GetInt32();
   if(kind<0||kind>=StepKinds.Length||who<0||who>=players.Count||ms<0)throw Bad("A recorded footstep is invalid.");
   if((sounds.Find("movement",StepKinds[kind],"surfaces",surface.ToString(CultureInfo.InvariantCulture))??sounds.Find("movement",StepKinds[kind],"agents",players[who].Agent)??sounds.Find("movement",StepKinds[kind])) is not { } clips)continue;
   var start=checked(ms*TimelineSampleRate/1000);if(start>DurationFrames)continue;sounded++;Add(added,"step-"+total.ToString("D6",CultureInfo.InvariantCulture),clips,total,start,null,players[who].Guid,AudioFamily.Steps,StepsFarCm);
  }
  StepsSha256=hash;Replace(AudioFamily.Steps,added,sounds);return new ActionCoverage("Footsteps",total,sounded);
 });
 static T Guard<T>(Func<T> work)
 {
  try{return work();}
  catch(Exception e)when(e is JsonException or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException or ArgumentException or IndexOutOfRangeException){throw new InvalidDataException("These sounds could not be read.",e);}
 }
}
