using System.Globalization;
using System.Text.Json;
namespace ValorantMvm;

// One kill as its killer hears it. InRound: the how many-th kill of that player in the round. Held: the guns the player had in hand shortly before, the
// latest first, each with the level of its recorded skin.
readonly record struct KillSound(long TimeMs,int KillerGuid,int InRound,string Weapon,IReadOnlyList<(string ClassPath,string? SkinLevel)> Held);
// One planted spike: from the end of its plant until it is defused or goes off, its place in the app's coordinates, and the recorded changes of its beat.
readonly record struct SpikeBeat(long StartMs,long EndMs,(double X,double Y,double Z) At,IReadOnlyList<(long Ms,int State)> Changes);

// Voice lines, the announcer, the planted spike and kills. Who says what and when, and who hears it, is recorded in the replay; so are the kills and the
// changes of the spike's beat. Which of several takes of a line is heard, and how loud everything is, is a best guess.
sealed partial class NativeReplayAudioSession
{
 internal const string VoiceSchema="mvm-voice-lines-1";
 const double BeepFarCm=6100;const int MaxVoiceRows=60_000,HeldBeforeKillMs=3000;
 // The spike's own class: seconds between two beeps for each of its five beats, and how long after the plant each begins.
 static readonly int[] BeepEveryMs=[1000,500,250,150,100],BeatAfterMs=[0,25_000,35_000,40_000,44_000];
 // The recorded voice lines without a sound, the most frequent first, each with the reason.
 internal IReadOnlyList<(string Line,int Count,string Reason)> UnheardLines {get;private set;}=[];
 // What the preparation looked for and did not find in the game: spike beep, kill sound.
 internal IReadOnlyList<(string Part,string Reason)> NotFound {get;private set;}=[];
 IReadOnlyList<(string Part,string Reason)> missingKills=[];
 // Events of this file stand beside others of the same family, so a second call replaces only its own.
 void ReplaceOwn(string prefix,List<AudioEvent> added,Bank sounds)
 {
  SetEvents(events.Where(e=>!e.Id.StartsWith(prefix,StringComparison.Ordinal)).Concat(added));if(added.Count>0)WeaponBankSha256=sounds.Sha256;if(ResolutionPolicyId==ShotsPolicyId)BankSha256=WeaponBankSha256;
  IEnumerable<(string Part,string Reason)> other=sounds.Catalog.TryGetProperty("unfound",out var list)&&list.ValueKind==JsonValueKind.Object
   ?list.EnumerateObject().Where(p=>!p.Name.StartsWith("kill sound",StringComparison.Ordinal)).Select(p=>(Part:p.Name,Reason:p.Value.ValueKind==JsonValueKind.String?p.Value.GetString()??"":""))
   :Array.Empty<(string Part,string Reason)>();
  NotFound=[..other,..missingKills];
 }
 // The layer of recorded voice lines (VoiceLines in tools/replaykit/build_stream_layers.py). players: the character of each player, in the order of the
 // match. rounds: when each begins and which side attacks. A replay whose voice lines were already prepared as a session of their own keeps those.
 internal IReadOnlyList<ActionCoverage> AddVoiceLines(string bankFolder,PackLayer layer,IReadOnlyList<int> players,IReadOnlyList<(long StartMs,char Attackers)> rounds)=>Guard(()=>
 {
  if(CapturedEventCount>0)return(IReadOnlyList<ActionCoverage>)[];
  var sounds=OpenBank(bankFolder);using var doc=JsonDocument.Parse(LayerRows.File(layer.Path,layer.Sha256));var added=new List<AudioEvent>();int[] total=[0,0],sounded=[0,0];var without=new Dictionary<string,int>(StringComparer.Ordinal);var n=0;
  foreach(var row in LayerRows.Root(doc,VoiceSchema,ReplaySha256).GetProperty("lines").EnumerateArray())
  {
   if(++n>MaxVoiceRows)throw Bad("There are too many recorded voice lines.");var line=Text(row,"event");var ms=checked(row.GetProperty("time_ms").GetInt64()+(LayerRows.Ms(row,"delay_ms")??0));var announcer=LayerRows.Text(row,"announcer");
   var who=announcer is null?row.GetProperty("player").GetInt32():-1;if(ms<0||announcer is null&&(who<0||who>=players.Count))throw Bad("A recorded voice line is invalid.");
   var kind=announcer is null?0:1;total[kind]++;var start=checked(ms*TimelineSampleRate/1000);
   if(sounds.FindSmall("lines",line) is not { } clips||(clips.Third.Length>0?clips.Third:clips.First) is not [var take,..]){without[line]=without.GetValueOrDefault(line)+1;continue;}
   if(start>DurationFrames)continue;sounded[kind]++;var id="voice-"+n.ToString("D6",CultureInfo.InvariantCulture);
   if(announcer is not null){added.Add(new(id,take,start,null,0,false,clips.Gain,clips.Gain,1,new(0,false,null,null,null,null){For=Side(announcer,ms,rounds)},AudioFamily.Announcer));continue;}
   bool Flag(string name)=>row.TryGetProperty(name,out var flag)&&flag.ValueKind==JsonValueKind.True;bool self=Flag("self"),allies=Flag("allies"),enemies=Flag("enemies");
   var reach=LayerRows.Number(row,"range_cm");double? near=reach is >0 and <=1_000_000?reach:null;var family=AudioMix.Classify(line,false);var own=clips.First.Length>0?clips.First[0]:take;
   if(self&&(allies||enemies)&&ReferenceEquals(own,take)){added.Add(new(id,take,start,null,0,false,clips.Gain,clips.Gain,1,new(players[who],false,true,allies,enemies,near),family,near??0));continue;}
   if(self)added.Add(new(id+"-first",own,start,null,0,false,clips.Gain,clips.Gain,1,new(players[who],false,true,false,false,null),family));
   if(allies||enemies)added.Add(new(id+"-third",take,start,null,0,false,clips.Gain,clips.Gain,1,new(players[who],false,false,allies,enemies,near),family,near??0));
  }
  ReplaceOwn("voice-",added,sounds);var lacking=sounds.Catalog.TryGetProperty("lacking",out var gone)&&gone.ValueKind==JsonValueKind.Object?gone:default;
  string Why(string line)=>lacking.ValueKind==JsonValueKind.Object&&lacking.TryGetProperty(line,out var said)&&said.ValueKind==JsonValueKind.String?said.GetString()??"":sounds.Lists("lines",line)?NoClip:OldSet;
  UnheardLines=[..without.OrderByDescending(m=>m.Value).ThenBy(m=>m.Key,StringComparer.Ordinal).Select(m=>(m.Key,m.Value,Why(m.Key)))];
  return(IReadOnlyList<ActionCoverage>)[new("Voice lines",total[0],sounded[0]),new("Announcer",total[1],sounded[1])];
 });
 // An announcer line is for one side. Without a watched player, or where the sides are not known, the attackers' announcer is heard, so that never two speak at once.
 static NativeAudioAudibility.Audience Side(string announcer,long ms,IReadOnlyList<(long StartMs,char Attackers)> rounds)
 {
  var attackers=rounds.Count>0?rounds[0].Attackers:'?';foreach(var round in rounds)if(round.StartMs<=ms)attackers=round.Attackers;
  var team=announcer switch{"attackers"=>attackers,"defenders"=>attackers=='A'?'B':attackers=='B'?'A':'?',_=>'?'};return new(team,announcer!="defenders");
 }
 // Every kill of a match except one of a teammate or of oneself, which the game does not count.
 internal static IReadOnlyList<KillSound> KillSounds(MatchData match,RecordedWeaponState? states,CosmeticData? skins)
 {
  var found=new List<KillSound>();var counts=new Dictionary<(int Round,int Player),int>();
  foreach(var kill in match.Kills.OrderBy(k=>k.TimeMs))
  {
   if(kill.Killer<0||kill.Killer>=match.Players.Count||kill.Killer==kill.Victim||match.SameTeam(kill.Killer,kill.Victim)==true)continue;
   var round=match.Rounds.Count(r=>r.StartMs<=kill.TimeMs);var number=counts[(round,kill.Killer)]=counts.GetValueOrDefault((round,kill.Killer))+1;
   var held=states?.EquippedIntervals(kill.Killer).Where(h=>h.ClassPath is not null&&h.StartMs<=kill.TimeMs&&h.EndMsExclusive>kill.TimeMs-HeldBeforeKillMs).OrderByDescending(h=>h.StartMs).Select(h=>(h.ClassPath!,skins?.SkinLevelAt(h.WeaponGuid,Math.Min(kill.TimeMs,h.EndMsExclusive-1)))).ToArray();
   found.Add(new(kill.TimeMs,match.Players[kill.Killer].CharacterGuid,number,kill.Weapon,held??[]));
  }
  return found;
 }
 // Only the killer hears it. A skin with a kill sound of its own has one for each kill of the round or one for all of them.
 internal IReadOnlyList<ActionCoverage> AddKillSounds(string bankFolder,IReadOnlyList<KillSound> kills)=>Guard(()=>
 {
  var sounds=OpenBank(bankFolder);var added=new List<AudioEvent>();int sounded=0,borrowed=0,n=0;var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var gun in sounds.Catalog.GetProperty("weapons").EnumerateObject())if(gun.Value.ValueKind==JsonValueKind.Object&&gun.Value.TryGetProperty("weapon_class",out var type)&&type.ValueKind==JsonValueKind.String)names.TryAdd(ClassPackage(type.GetString()!),gun.Name);
  GunClips? Numbered(string label,int number){for(var at=number;at>=0;at--)if(sounds.FindSmall("kills",label,at.ToString(CultureInfo.InvariantCulture)) is { First.Length:>0 } clips)return clips;return null;}
  var unfoundKills=new List<(string Key,string Reason)>();
  if(sounds.Catalog.TryGetProperty("unfound",out var list)&&list.ValueKind==JsonValueKind.Object)
   foreach(var p in list.EnumerateObject())if(p.Name.StartsWith("kill sound",StringComparison.Ordinal))unfoundKills.Add((p.Name,p.Value.ValueKind==JsonValueKind.String?p.Value.GetString()??"":""));
  string? plainReason=unfoundKills.Where(u=>u.Key=="kill sound"||u.Key=="kill sound plain"||u.Key.StartsWith("kill sound plain ",StringComparison.Ordinal)).Select(u=>u.Reason).FirstOrDefault();
  string? SkinUnfound(string level)
  {
   var byPath="kill sound "+level;var shortName=KillSkinLabel(level);var byShort="kill sound "+shortName;
   foreach(var (key,reason) in unfoundKills)
    if(key.Equals(byPath,StringComparison.Ordinal)||key.StartsWith(byPath+" ",StringComparison.Ordinal)||key.Equals(byShort,StringComparison.Ordinal)||key.StartsWith(byShort+" ",StringComparison.Ordinal))return reason;
   return null;
  }
  var plainMissed=false;var missedSkins=new Dictionary<string,string>(StringComparer.Ordinal);
  foreach(var kill in kills)
  {
   n++;var level=kill.Held.Where(h=>names.TryGetValue(ClassPackage(h.ClassPath),out var gun)&&gun==kill.Weapon).Select(h=>h.SkinLevel).FirstOrDefault();var own=level is null?null:Numbered(level,kill.InRound);
   if(own is null&&level is not null&&!Plain(sounds,kill.Weapon,level,"kill")&&SkinUnfound(level) is { } skinWhy)missedSkins.TryAdd(level,skinWhy);
   var plain=own is null?Numbered("plain",kill.InRound):null;
   if((own??plain) is not { } clips){if(plainReason is not null)plainMissed=true;continue;}
   var start=checked(kill.TimeMs*TimelineSampleRate/1000);if(start<0||start>DurationFrames||kill.KillerGuid<=0)continue;
   sounded++;if(own is null&&level is not null&&!Plain(sounds,kill.Weapon,level,"kill"))borrowed++;Add(added,"kill-"+n.ToString("D6",CultureInfo.InvariantCulture),clips,n,start,null,kill.KillerGuid,AudioFamily.Weapons,WeaponFarCm);
  }
  var missed=new List<(string Part,string Reason)>();
  if(plainMissed&&plainReason is not null)missed.Add(("kill sounds (plain)",plainReason));
  if(missedSkins.Count==1){var one=missedSkins.First();missed.Add(($"kill sounds ({KillSkinLabel(one.Key)})",one.Value));}
  else if(missedSkins.Count>1)
  {
   var labels=missedSkins.Keys.Select(KillSkinLabel).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
   var top=missedSkins.Values.GroupBy(r=>r,StringComparer.Ordinal).OrderByDescending(g=>g.Count()).First().Key;
   var shown=labels.Length<=4?string.Join(", ",labels):string.Join(", ",labels[..4])+$" and {labels.Length-4} more";
   missed.Add(($"kill sounds ({labels.Length} skins)",$"{shown}. {top}"));
  }
  missingKills=missed;
  ReplaceOwn("kill-",added,sounds);return(IReadOnlyList<ActionCoverage>)[new("Kill sounds",kills.Count,sounded,borrowed)];
 });
 static string KillSkinLabel(string level)
 {
  var leaf=level[(level.LastIndexOf('/')+1)..];
  return leaf.EndsWith("_PrimaryAsset",StringComparison.Ordinal)?leaf[..^13]:leaf;
 }
 // Every planted spike of a match with the changes of its beat, from the layer of voice lines where that was read.
 internal static IReadOnlyList<SpikeBeat> SpikeBeats(SpikeData spike,IReadOnlyList<(long Ms,int State)> changes)=>
  [..spike.World.Select(p=>
  {
   var end=Math.Min(p.DefusedMs??p.Explosion?.TimeMs??p.EndMsExclusive,p.StartMs+SpikeData.FuseMs);
   return new SpikeBeat(p.StartMs,end,(p.At.X,-p.At.Y,p.At.Z),[..changes.Where(c=>c.Ms>=p.StartMs-500&&c.Ms<end)]);
  }).Where(b=>b.EndMs>b.StartMs)];
 internal static IReadOnlyList<(long Ms,int State)> BeatChanges(PackLayer? layer,string replaySha256)=>layer is null||!File.Exists(layer.Path)?[]:Guard(()=>
 {
  using var doc=JsonDocument.Parse(LayerRows.File(layer.Path,layer.Sha256));
  return(IReadOnlyList<(long Ms,int State)>)[..LayerRows.Root(doc,VoiceSchema,replaySha256).GetProperty("beeps").EnumerateArray().Select(b=>(b.GetProperty("time_ms").GetInt64(),b.GetProperty("state").GetInt32())).Where(b=>b.Item2 is >=0 and <=5).OrderBy(b=>b.Item1)];
 });
 // The times of all beeps of one spike. Each recorded change begins with a beep; without any, the beat follows the spike's own clock.
 internal static IEnumerable<long> Beeps(SpikeBeat spike)
 {
  var changes=spike.Changes.Count>0?spike.Changes.ToList():[..BeatAfterMs.Select((after,state)=>(spike.StartMs+after,state))];if(changes[0].Ms>spike.StartMs+BeepEveryMs[0])changes.Insert(0,(spike.StartMs,0));
  for(var i=0;i<changes.Count;i++)
  {
   var (from,state)=changes[i];if(state>=BeepEveryMs.Length)continue;var to=i+1<changes.Count?Math.Min(changes[i+1].Ms,spike.EndMs):spike.EndMs;for(var at=Math.Max(from,0);at<to;at+=BeepEveryMs[state])yield return at;
  }
 }
 internal IReadOnlyList<ActionCoverage> AddSpikeSounds(string bankFolder,IReadOnlyList<SpikeBeat> spikes)=>Guard(()=>
 {
  var sounds=OpenBank(bankFolder);var added=new List<AudioEvent>();int total=0,sounded=0,n=0;var beep=Heard(sounds.FindSmall("spike","beep"));
  foreach(var spike in spikes)
  {
   n++;var id="spike-"+n.ToString("D4",CultureInfo.InvariantCulture);var stop=Math.Min(checked(spike.EndMs*TimelineSampleRate/1000),DurationFrames);
   foreach(var ms in Beeps(spike))
   {
    total++;var start=checked(ms*TimelineSampleRate/1000);if(beep is not { } tick||start>=DurationFrames)continue;
    sounded++;added.Add(new(id+"-beep-"+total.ToString("D6",CultureInfo.InvariantCulture),tick.Clip,start,null,0,false,tick.Gain,tick.Gain,1,new(0,false,null,null,null,null){At=spike.At},AudioFamily.Effects,BeepFarCm));
   }
   // The charge: a step that begins before the spike is defused stops with it.
   if(!sounds.Catalog.TryGetProperty("spike",out var part)||!part.TryGetProperty("charge",out var charge))continue;
   foreach(var step in charge.EnumerateObject())
    if(step.Value.TryGetProperty("after_ms",out var after)&&after.TryGetInt64(out var late)&&late>=0&&spike.StartMs+late<spike.EndMs&&checked((spike.StartMs+late)*TimelineSampleRate/1000) is var begins&&begins<stop&&Heard(sounds.FindSmall("spike","charge",step.Name)) is { } hum)
     added.Add(new(id+"-charge-"+step.Name,hum.Clip,begins,stop,0,false,hum.Gain,hum.Gain,1,new(0,false,null,null,null,null){At=spike.At},AudioFamily.Effects,SpikeFarCm));
  }
  ReplaceOwn("spike-",added,sounds);return(IReadOnlyList<ActionCoverage>)[new("Spike beeps",total,sounded)];
 });
 // The clip for everybody of a sound that belongs to no player.
 static (PcmClip Clip,double Gain)? Heard(GunClips? clips)
 {
  if(clips is null)return null;var side=clips.Third.Length>0?clips.Third:clips.First;if(side.Length==0)return null;return(side[0],clips.Gain);
 }
 // Everything this file adds for one match, each on its own, so that one that cannot be read leaves the others. Voice lines
 // are the most, so they come last: what the clips may take of the memory goes to the others first.
 internal static Func<NativeReplayAudioSession,string,IEnumerable<ActionCoverage>>[] Scene(MatchData match,ReplayPack pack,Func<RecordedWeaponState?> states,Func<CosmeticData?> skins)=>
 [
  (s,bank)=>s.AddKillSounds(bank,KillSounds(match,states(),skins())),
  (s,bank)=>pack.Spike is { } layer&&File.Exists(layer.Path)?s.AddSpikeSounds(bank,SpikeBeats(SpikeData.Load(layer,pack.ReplaySha256,pack.MatchDataSha256,pack.DurationMs,match.Players.Count,[..match.Rounds.Select(r=>r.StartMs)]),BeatChanges(pack.VoiceLines,pack.ReplaySha256))):[],
  (s,bank)=>pack.VoiceLines is { } lines&&File.Exists(lines.Path)?s.AddVoiceLines(bank,lines,[..match.Players.Select(p=>p.CharacterGuid)],[..match.Rounds.Select(r=>(r.StartMs,r.Attackers))]):[]
 ];
}
