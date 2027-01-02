using System.Globalization;
using System.Text.Json;
namespace ValorantMvm;

// One recorded effect that may be heard: the game path of the effect, who played it (0 = nobody known), and its own place when it does not move with
// its player. EndMs is the recorded end; Stopped says that it was stopped there, and not only gone with its actor.
readonly record struct EffectSound(long StartMs,long? EndMs,bool Stopped,int CharacterGuid,string Path)
{
 internal (double X,double Y,double Z)? At {get;init;}
}

// The sounds of abilities, the spike, knives and other effects. The effect and its times are recorded in the replay, and the effect itself names the sound;
// which of several similar clips plays, how loud it is and how far it carries is a best guess.
sealed partial class NativeReplayAudioSession
{
 internal const string WorldEffectsSchema="mvm-world-effects-1",OldSet="The prepared sounds are from before this match.",NoClip="Its prepared sound could not be read, or no memory was left for it.",NoEnd="It goes on until it is stopped, and its end is not recorded.",NoOwner="Only its player hears it, and the replay does not say who that is.";
 const double EffectFarCm=5000,SpikeFarCm=12_000;const int MaxEffectRows=100_000;
 static readonly string[] EffectKinds=["Ability sounds","Spike sounds","Other effect sounds"];
 // The recorded effects without a sound, the most frequent first, each with the reason. Effects that are silent in the game are not among them.
 internal IReadOnlyList<(string Effect,int Count,string Reason)> UnheardEffects {get;private set;}=[];
 static int EffectKind(string path)=>path.Contains("/Bomb/",StringComparison.OrdinalIgnoreCase)?1:path.StartsWith("/Game/Characters/",StringComparison.OrdinalIgnoreCase)?0:2;
 // Everything a match recorded: the effects of players, and those of thrown and placed things and the spike. One that is in both lists is taken once.
 internal static IReadOnlyList<EffectSound> EffectSounds(MatchData match,ReplayPack pack)
 {
  var guids=match.Players.Select(p=>p.CharacterGuid).ToArray();var found=new List<EffectSound>();var seen=new HashSet<(string,int,long)>();
  foreach(var e in RecordedAbilityEffects.LoadForPack(pack).Effects)
  {
   (double X,double Y,double Z)? at=e.FinalLocationUe is { Length:3 } p?(p[0],-p[1],p[2]):null;
   found.Add(new(e.TimeMs,e.StopMs,e.StopMs is not null,guids[e.Player],e.Path){At=at});seen.Add((e.Path,guids[e.Player],e.TimeMs));
  }
  if(pack.WorldEffects is { } layer&&File.Exists(layer.Path))found.AddRange(WorldSounds(layer,pack.ReplaySha256,guids).Where(e=>e.CharacterGuid==0||!seen.Contains((e.Path,e.CharacterGuid,e.StartMs))));
  return[..found.OrderBy(e=>e.StartMs)];
 }
 // The layer of effects on things (WorldEffects in tools/replaykit/build_stream_layers.py). players: the character of each player, in the order of the match.
 internal static IReadOnlyList<EffectSound> WorldSounds(PackLayer layer,string replaySha256,IReadOnlyList<int> players)=>Guard(()=>
 {
  using var doc=JsonDocument.Parse(LayerRows.File(layer.Path,layer.Sha256));var found=new List<EffectSound>();
  static double? Number(JsonElement row,string name)=>row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():null;
  foreach(var row in LayerRows.Root(doc,WorldEffectsSchema,replaySha256).GetProperty("effects").EnumerateArray())
  {
   var path=Text(row,"effect");var start=row.GetProperty("start_ms").GetInt64();long? end=Number(row,"end_ms") is { } last?(long)last:null;var who=Number(row,"player") is { } index?(int)index:-1;
   if(start<0||who>=players.Count)throw Bad("A recorded effect is invalid.");
   (double X,double Y,double Z)? at=Number(row,"x") is { } x&&Number(row,"y") is { } y&&Number(row,"z") is { } z?(x,-y,z):null;
   found.Add(new(start,end,row.TryGetProperty("stopped",out var stopped)&&stopped.ValueKind==JsonValueKind.True,who<0?0:players[who],path){At=at});
  }
  return(IReadOnlyList<EffectSound>)found;
 });
 internal IReadOnlyList<ActionCoverage> AddEffectSounds(string bankFolder,IReadOnlyList<EffectSound> effects)=>Guard(()=>
 {
  var sounds=OpenBank(bankFolder);var skip=new HashSet<string>(StringComparer.Ordinal);var lacking=new Dictionary<string,string>(StringComparer.Ordinal);if(effects.Count>MaxEffectRows)throw Bad("There are too many recorded effects.");
  // Effects without any sound in the game are not missing, and a shot is already played as a shot.
  if(sounds.Catalog.TryGetProperty("silent",out var silent))foreach(var path in silent.EnumerateArray())skip.Add(path.GetString()??"");
  if(sounds.Catalog.TryGetProperty("lacking",out var gone))foreach(var row in gone.EnumerateObject())lacking[row.Name]=row.Value.GetString()??"";
  foreach(var gun in sounds.Catalog.GetProperty("weapons").EnumerateObject())if(gun.Value.ValueKind==JsonValueKind.Object&&gun.Value.TryGetProperty("modes",out var modes)&&modes.ValueKind==JsonValueKind.Object)foreach(var mode in modes.EnumerateObject())skip.Add(mode.Name);
  var added=new List<AudioEvent>();int[] total=[0,0,0],sounded=[0,0,0];var without=new Dictionary<string,(int Count,string Reason)>(StringComparer.Ordinal);var n=0;
  foreach(var e in effects)
  {
   n++;if(skip.Contains(e.Path))continue;var kind=EffectKind(e.Path);total[kind]++;var before=added.Count;var start=checked(e.StartMs*TimelineSampleRate/1000);
   var once=sounds.FindSmall("effects",e.Path);var goes=sounds.FindSmall("effects",e.Path,"loop");var end=sounds.FindSmall("effects",e.Path,"end");
   if(start>=0&&start<=DurationFrames&&(e.CharacterGuid>0||e.At is not null))
   {
    long? stop=e.EndMs is { } last&&last>e.StartMs?Math.Min(checked(last*TimelineSampleRate/1000),DurationFrames):null;var id="effect-"+n.ToString("D6",CultureInfo.InvariantCulture);var far=kind==1?SpikeFarCm:EffectFarCm;
    if(once is not null)Add(added,id,once,n,start,null,false,e,far,EffectAudience(sounds.Catalog,e.Path));
    if(goes is not null&&stop>start)Add(added,id+"-loop",goes,0,start,stop,true,e,far,EffectAudience(sounds.Catalog,e.Path,"loop"));
    if(end is not null&&e.Stopped&&stop is { } over)Add(added,id+"-end",end,n,over,null,false,e,far,EffectAudience(sounds.Catalog,e.Path,"end"));
   }
   if(added.Count>before){sounded[kind]++;continue;}
   var hasEnded=e.EndMs is { } endMs&&endMs>e.StartMs;
   var why=lacking.TryGetValue(e.Path,out var reason)?reason:goes is not null&&!hasEnded||end is not null&&(!e.Stopped||!hasEnded)?NoEnd:once is not null||goes is not null||end is not null?e.CharacterGuid<=0&&e.At is null?"Its place is not recorded.":NoOwner:sounds.Lists("effects",e.Path)?NoClip:OldSet;without[e.Path]=(without.GetValueOrDefault(e.Path).Count+1,why);
  }
  Replace(AudioFamily.Effects,added,sounds);UnheardEffects=[..without.OrderByDescending(m=>m.Value.Count).ThenBy(m=>m.Key,StringComparer.Ordinal).Select(m=>(m.Key,m.Value.Count,m.Value.Reason))];
  return(IReadOnlyList<ActionCoverage>)[..EffectKinds.Select((name,i)=>new ActionCoverage(name,total[i],sounded[i]))];
 });
 static string? EffectAudience(JsonElement catalog,string path,string? moment=null)
 {
  if(!catalog.TryGetProperty("effects",out var all)||all.ValueKind!=JsonValueKind.Object||!all.TryGetProperty(path,out var row)||row.ValueKind!=JsonValueKind.Object)return null;
  if(moment is not null&&(!row.TryGetProperty(moment,out row)||row.ValueKind!=JsonValueKind.Object))return null;
  return row.TryGetProperty("audience",out var aud)&&aud.ValueKind==JsonValueKind.String?aud.GetString():null;
 }
 // One clip of several, or all of them for a sound that goes on. What the player hears of their own effect has no distance, unless it has a place of its own.
 // Tagged audibility ("self", "allies", "enemies") routes through NativeAudioAudibility so team/owner-scoped effects stay restricted to their audience.
 static void Add(List<AudioEvent> to,string id,GunClips clips,int pick,long start,long? stop,bool loop,EffectSound e,double far,string? audience=null)
 {
  if(audience=="self")
  {
   if(e.CharacterGuid<=0)return;var side=clips.First.Length>0?clips.First:clips.Third;
   for(var i=0;i<side.Length;i++)if(loop||i==pick%side.Length)to.Add(new(id+"-first"+(loop?i.ToString(CultureInfo.InvariantCulture):""),side[i],start,stop,0,loop,clips.Gain,clips.Gain,1,new(e.CharacterGuid,true,true,false,false,null){At=e.At},AudioFamily.Effects,e.At is null?0:far));
   return;
  }
  if(audience=="allies")
  {
   if(e.CharacterGuid<=0)return;
   for(var i=0;i<clips.First.Length;i++)if(loop||i==pick%clips.First.Length)to.Add(new(id+"-first"+(loop?i.ToString(CultureInfo.InvariantCulture):""),clips.First[i],start,stop,0,loop,clips.Gain,clips.Gain,1,new(e.CharacterGuid,true,true,false,false,null){At=e.At},AudioFamily.Effects,e.At is null?0:far));
   for(var i=0;i<clips.Third.Length;i++)if(loop||i==pick%clips.Third.Length)to.Add(new(id+"-third"+(loop?i.ToString(CultureInfo.InvariantCulture):""),clips.Third[i],start,stop,0,loop,clips.Gain,clips.Gain,1,new(e.CharacterGuid,false,false,true,false,null),AudioFamily.Effects,far));
   return;
  }
  if(audience=="enemies")
  {
   if(e.CharacterGuid<=0)return;var side=clips.Third.Length>0?clips.Third:clips.First;
   for(var i=0;i<side.Length;i++)if(loop||i==pick%side.Length)to.Add(new(id+"-third"+(loop?i.ToString(CultureInfo.InvariantCulture):""),side[i],start,stop,0,loop,clips.Gain,clips.Gain,1,new(e.CharacterGuid,false,false,false,true,null),AudioFamily.Effects,far));
   return;
  }
  foreach(var own in new[]{true,false})
  {
   if(own&&e.CharacterGuid<=0)continue;var side=own?clips.First:clips.Third;
   for(var i=0;i<side.Length;i++)if(loop||i==pick%side.Length)to.Add(new(id+(own?"-first":"-third")+(loop?i.ToString(CultureInfo.InvariantCulture):""),side[i],start,stop,0,loop,clips.Gain,clips.Gain,1,new(e.CharacterGuid,own,null,null,null,null,ThirdPersonOnly:!own){At=e.At},AudioFamily.Effects,own&&e.At is null?0:far));
  }
 }
}
