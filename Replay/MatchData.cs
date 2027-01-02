using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
public enum PovKind{None=0,CameraOnly=1,CameraAndWeapon=2}
public enum MatchEventKind{Kill,Death,SpikePlant,SpikeDefuse,Ultimate,RoundStart,SpikePickup,SpikePlantStart,SpikeDefuseStart,SpikeExplode}
public sealed record MatchPlayer(int Index,int CharacterGuid,int PlayerStateGuid,string AgentCodename,string AgentName,bool AgentNameInferred,
 char Team,bool TeamInferred,bool IsRecordingPlayer,uint ColorArgb,string Label);
// Winner, reason and attacking side are the game's own result rows, or worked out from the spike, the kills and the starting places (…Inferred).
// '?' = unknown. Score = rounds won after this round; null from the first round without a known winner. EndPhaseMs = the round-end phase change.
public sealed record MatchRound(int Number,long StartMs,long EndMs,long? CombatStartMs=null)
{
 public char Winner {get;init;}='?';public string WinReason {get;init;}="";public bool WinnerInferred {get;init;}
 public char Attackers {get;init;}='?';public bool AttackersInferred {get;init;}
 public (int A,int B)? Score {get;init;}public long EndPhaseMs {get;init;}=-1;
}
// Wallbang = the fatal damage RPC's recorded bIsWallPenetration flag (match-data "wallbang").
public sealed record MatchKill(long TimeMs,int Killer,int Victim,string Weapon,bool Headshot){public bool Wallbang {get;init;}}
// What the preparation could not use and left out of the lists of a match. The panel "What this match shows" tells it (MatchGaps.ForRecorded).
public sealed record MatchLeftOut(int Kills=0,int Shots=0,int Hits=0,int Deaths=0,int Ultimates=0,int Plants=0,int Defuses=0)
{
 public IReadOnlyList<string> Agents {get;init;}=[];
 internal static MatchLeftOut Read(IReadOnlyDictionary<string,int> counts,int kills,int deaths,IReadOnlyList<string> agents)
 {
  int N(params string[] names)=>names.Sum(n=>counts.GetValueOrDefault(n));
  return new(kills,N("shot_without_one_active_shooter","shot_effect_of_another_player","shot_from_an_unknown_gun","shot_without_usable_values","shot_with_a_used_number"),N("hit_with_another_origin","hit_without_usable_values"),
   deaths+N("death_of_an_unknown_player"),N("ultimate_without_known_player"),N("plant_without_known_player"),N("defuse_without_known_player")){Agents=agents};
 }
}
public sealed record MatchEvent(long TimeMs,MatchEventKind Kind,int Player,int OtherPlayer,string Label);
public sealed record PovBand(long StartMs,long EndMs,PovKind Kind);
internal readonly record struct RecordedPawnSpan(int CharacterGuid,long StartMs,long EndMs)
{
 internal bool Contains(long time)=>time>=StartMs&&time<=EndMs;
 internal long LimitEnd(long endExclusive)=>Math.Min(endExclusive,EndMs+1);
}
// ViewYawDeg/ViewPitchDeg are the recorded UE view angles (wrapped to -180..180), not the native camera yaw (native = Wrap(90+yaw)).
public readonly record struct PlayerSample(bool Alive,string Status,Point3D NativeRootCm,double ViewYawDeg,double ViewPitchDeg,bool Crouched);
// Whole-match data of the owned replay, built offline by tools-match/build_match_data.py from the audited parser export and pinned here.
// Alive = round start to kill (plus corroborated resurrections), never row presence: rows continue ~2.75 s after a kill. Nothing is
// interpolated across a cut (gap > 250 ms, server tick not advancing, round start, teleport > 10 m). Teams, agent display names and round winners are
// inferred; player names are never decoded. All time ranges are closed [StartMs, EndMs] in replay milliseconds.
public sealed partial class MatchData
{
 public const string MatchDataSha256="dc84d5771b1520fa39ae87cceaabfe2ca13165b7af01636dc8babe93a87fb81c";
 public const string TracksSha256="3302c8e2d4c5a1762e01cf58ac270d3bab5848f055f0aa561509798586e076f8";
 public const string GunfireSha256="5bdd986dcac11b72e15fcc32e543c493b2c55e7fee338eb219f7e1721cba72e1";
 public const string ManifestSha256="727a6792a8c9388f69d48535bd7a3ee5fef6a1abbe455c68f31c618036846ad8";
 public const long ExpectedDurationMs=1016006;public const int RecordingCharacterGuid=1510;public const int ExpectedTrackSamples=1030834;
 // Tag anchors are presentation estimates: standing = capsule top (measured 100.15 cm half-height); crouched height is not recorded.
 public const double TagStandingCm=100.15,TagCrouchedCm=80;
 public static string DataDirectory=>ReplayPacks.Active.MatchDirectory;
 sealed class Track(int[] t,uint[] tick,int[] x,int[] y,int[] z,ushort[] yaw,ushort[] pitch,byte[] flags)
 {public readonly int[] T=t;public readonly uint[] Tick=tick;public readonly int[] X=x,Y=y,Z=z;public readonly ushort[] Yaw=yaw,Pitch=pitch;public readonly byte[] Flags=flags;}
 sealed class PlayerData
 {
  public double[]? SourceEyeZ;
  public required Track Track;public required (long Start,long End)[] Alive;public required PovBand[] Bands;public required long[] CrouchT;public required bool[] CrouchV;
  public required long[] EquipT;public required string[] EquipName;public required long[] Shots;public required (long Start,long End,int Pawn)[] Possession;
  public RecordedPawnSpan[]? Generations;public long? TerminalPawnEnd;
 }
 readonly PlayerData[] data;readonly double eyeOffsetCm;readonly ReplayPack pack;
 public long DurationMs {get;}public IReadOnlyList<MatchPlayer> Players {get;}public IReadOnlyList<MatchRound> Rounds {get;}public IReadOnlyList<MatchKill> Kills {get;}
 // Every recorded death in time order: the kills, and the deaths whose killer is not known (Killer -1 and no weapon; the spike, a fall).
 public IReadOnlyList<MatchKill> Deaths {get;private set;}public MatchLeftOut LeftOut {get;private set;}=new();
 public IReadOnlyList<MatchEvent> Events {get;}public int RecordingPlayer {get;}
 // Events for timeline markers: the raw list, except that one player's recorded characterUltimateUsed events less than 3 s apart share one marker
 // (the first, labelled with their count; Jett #866 has 4 within 0.516 s), and spike pickups, plant starts and defuse starts are left out. Events keeps every raw event.
 public IReadOnlyList<MatchEvent> TimelineEvents {get;}
 public IReadOnlyList<ReplaySegment> WeaponWindows {get;}public double EyeOffsetCm=>eyeOffsetCm;public double PovHorizontalFov {get;}public int TrackSamples {get;}
 internal string? SourceMatchSha256{get;private init;}
 // Recorded team names ("Red", "Blue") when the replay holds them; the reason is the preparation's own sentence for teams that stayed unknown.
 IReadOnlyDictionary<char,string> teamNames=new Dictionary<char,string>();internal string TeamsUnknownReason {get;private set;}="";
 internal bool TeamsKnown=>Players.Any(p=>MatchTeams.Known(p.Team));internal string TeamNameRecorded(char team)=>teamNames.TryGetValue(team,out var name)?name:"";
 internal string TeamName(char team)=>TeamNameRecorded(team) is {Length:>0} name?name:$"Team {team}";
 internal int SameTeamKills=>Kills.Count(k=>k.Killer!=k.Victim&&SameTeam(k.Killer,k.Victim)==true);
 // A round counts from its end phase on. Null: no teams, or a winner before this time is unknown.
 internal (int A,int B)? ScoreAt(long timeMs)
 {
  if(!TeamsKnown)return null;
  var done=Rounds.LastOrDefault(r=>(r.EndPhaseMs>=0?r.EndPhaseMs:r.EndMs+1)<=timeMs);return done is null?(0,0):done.Score;
 }
 MatchData(ReplayPack pack,PlayerData[] d,double eye,double fov,long duration,MatchPlayer[] players,MatchRound[] rounds,MatchKill[] kills,MatchEvent[] events,MatchEvent[] timeline,ReplaySegment[] windows)
 {this.pack=pack;data=d;eyeOffsetCm=eye;PovHorizontalFov=fov;DurationMs=duration;Players=players;Rounds=rounds;Kills=Deaths=kills;Events=events;TimelineEvents=timeline;WeaponWindows=windows;RecordingPlayer=Array.FindIndex(players,p=>p.IsRecordingPlayer);TrackSamples=d.Sum(p=>p.Track.T.Length);}
 static readonly ReplayCache<MatchData> bundled=new();
 // Cached per active replay after the first successful hash-checked load (about 26 MB for Pearl); a failed load is not cached.
 public static MatchData LoadBundled()=>bundled.Get(p=>p.SourceMatch??Load(p.MatchDirectory,p));
 internal static MatchData LoadForPack(ReplayPack pack)=>pack.SourceMatch??bundled.GetFor(pack,p=>Load(p.MatchDirectory,p));
 static byte[] ReadPinned(string path,string sha256,long maximum)
 {
  if(!File.Exists(path))throw new InvalidDataException("Whole-match data is missing: "+Path.GetFileName(path)+". Restore this build's source-match folder.");
  var bytes=File.ReadAllBytes(path);if(bytes.Length<2||bytes.Length>maximum||Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=sha256)throw new InvalidDataException("Whole-match data changed: "+Path.GetFileName(path)+" no longer matches its pinned SHA-256.");
  return bytes;
 }
 static string? RoundText(JsonElement round,string name)=>round.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 static char? RoundTeam(JsonElement round,string name)=>RoundText(round,name) is {Length:1} team&&MatchTeams.Known(team[0])?team[0]:null;
 static void Require(bool condition,string message){if(!condition)throw new InvalidDataException("Whole-match data is inconsistent: "+message);}
 public static MatchData Load(string directory)=>Load(directory,ReplayPacks.Pearl);
 // pack = the replay whose pins and counts apply. The built-in Pearl pack keeps every original fixed check (16 windows, 9 rounds, 70
 // cross-team kills, one recording player #1510, 1,030,834 samples). Another replay re-derives them from its manifest counts, allows
 // 0 weapon windows (no owned first-person clip), recorded self-kills (killer == victim) and no or one named recording player, and takes
 // the eye offset / POV FOV convention from its manifest when the match data leaves them null (labelled inferred in the manifest).
 internal static MatchData Load(string directory,ReplayPack pack)
 {
  var json=ReadPinned(Path.Combine(directory,"match-data.json"),pack.MatchDataSha256,8<<20);var bin=ReadPinned(Path.Combine(directory,"player-tracks.bin"),pack.TracksSha256,256<<20);
  ReadPinned(Path.Combine(directory,"gunfire.json"),pack.GunfireSha256,16<<20);
  var leftOut=new Dictionary<string,int>(StringComparer.Ordinal);
  using(var manifest=JsonDocument.Parse(ReadPinned(Path.Combine(directory,"manifest.json"),pack.ManifestSha256,1<<20)))
  {var o=manifest.RootElement.GetProperty("outputs");Require(o.GetProperty("match-data.json").GetProperty("sha256").GetString()==pack.MatchDataSha256&&o.GetProperty("player-tracks.bin").GetProperty("sha256").GetString()==pack.TracksSha256&&o.GetProperty("gunfire.json").GetProperty("sha256").GetString()==pack.GunfireSha256,"manifest outputs");
   if(manifest.RootElement.TryGetProperty("left_out",out var counted)&&counted.ValueKind==JsonValueKind.Object)foreach(var c in counted.EnumerateObject())if(c.Value.ValueKind==JsonValueKind.Number&&c.Value.TryGetInt32(out var n)&&n>0)leftOut[c.Name]=n;}
  using var doc=JsonDocument.Parse(json);var d=doc.RootElement;var builtIn=pack.BuiltIn;var cn=pack.Counts;
  int? recordedGuid=d.GetProperty("recording_player_guid").ValueKind==JsonValueKind.Number?d.GetProperty("recording_player_guid").GetInt32():null;
  Require(d.GetProperty("schema").GetString()=="mvm-match-data-1"&&d.GetProperty("source_replay_sha256").GetString()==pack.ReplaySha256&&d.GetProperty("duration_ms").GetInt64()==pack.DurationMs&&(builtIn?recordedGuid==RecordingCharacterGuid:recordedGuid==pack.RecordingGuid),"identity");
  var duration=d.GetProperty("duration_ms").GetInt64();
  double Convention(string name,double? fallback){var v=d.GetProperty(name);if(v.ValueKind==JsonValueKind.Number)return v.GetDouble();Require(!builtIn&&fallback is >0 and <1000,name+" (no recorded value and no manifest convention)");return fallback!.Value;}
  var eye=Convention("eye_offset_cm",pack.EyeOffsetCm);var fov=Convention("pov_horizontal_fov",pack.PovFov);
  var windows=d.GetProperty("supported_segments").EnumerateArray().Select(w=>new ReplaySegment(w[0].GetInt64(),w[1].GetInt64())).ToArray();Require(windows.Length==cn.WeaponWindows&&(!builtIn||windows.Length==16),$"{cn.WeaponWindows} weapon windows");
  var pj=d.GetProperty("players").EnumerateArray().ToArray();Require(MatchTeams.CountValid(pj.Length)&&pj.Length==cn.Players&&(!builtIn||pj.Length==MatchTeams.MaxPlayers),"1 to 10 players, as counted in the manifest");
  var players=pj.Select((p,i)=>new MatchPlayer(p.GetProperty("index").GetInt32(),p.GetProperty("character_guid").GetInt32(),p.GetProperty("player_state_guid").GetInt32(),p.GetProperty("agent_codename").GetString()!,p.GetProperty("agent_name").GetString()!,
   p.GetProperty("agent_name_inferred").GetBoolean(),p.GetProperty("team").GetString()![0],p.GetProperty("team_inferred").GetBoolean(),p.GetProperty("is_recording_player").GetBoolean(),p.GetProperty("color_argb").GetUInt32(),p.GetProperty("label").GetString()!)).ToArray();
  // Normalize codename-only presentation centrally, so player strips, nameplates and camera labels agree.
  // Native identity and the original hash-pinned replay products are untouched.
  for(var i=0;i<players.Length;i++)players[i]=AgentDisplayNames.Normalize(players[i]);
  var evidence=!builtIn&&d.TryGetProperty("team_evidence",out var teamEvidence)&&teamEvidence.ValueKind==JsonValueKind.Object?teamEvidence:default;
  string? EvidenceText(string name)=>evidence.ValueKind==JsonValueKind.Object&&evidence.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
  int[] unresolved=evidence.ValueKind==JsonValueKind.Object&&evidence.TryGetProperty("unresolved_players",out var open)&&open.ValueKind==JsonValueKind.Array?[..open.EnumerateArray().Select(v=>v.GetInt32())]:[];
  var names=new Dictionary<char,string>();if(evidence.ValueKind==JsonValueKind.Object&&evidence.TryGetProperty("names",out var named)&&named.ValueKind==JsonValueKind.Object)foreach(var n in named.EnumerateObject())
  {Require(n.Name is "A" or "B"&&n.Value.GetString() is {Length:>0 and <=24} text&&text.All(char.IsAsciiLetterOrDigit),"team names");names[n.Name[0]]=n.Value.GetString()!;}
  Require(players.Select((p,i)=>p.Index==i).All(x=>x)&&(builtIn?players.Count(p=>p.IsRecordingPlayer)==1&&players.Single(p=>p.IsRecordingPlayer).CharacterGuid==RecordingCharacterGuid:players.Count(p=>p.IsRecordingPlayer)==(pack.RecordingGuid is null?0:1)&&players.Where(p=>p.IsRecordingPlayer).All(p=>p.CharacterGuid==pack.RecordingGuid))&&players.Select(p=>p.CharacterGuid).Distinct().Count()==players.Length&&MatchTeams.RosterValid(players,EvidenceText("status"),unresolved)&&(!builtIn||players.Count(p=>p.Team=='A')==5),"player roster");
  var rounds=d.GetProperty("rounds").EnumerateArray().Select(r=>new MatchRound(r.GetProperty("number").GetInt32(),r.GetProperty("start_ms").GetInt64(),r.GetProperty("end_ms").GetInt64(),r.TryGetProperty("combat_start_ms",out var combat)&&combat.ValueKind==JsonValueKind.Number?combat.GetInt64():null)
   {Winner=RoundTeam(r,"winner")??RoundTeam(r,"winner_inferred")??'?',WinReason=RoundText(r,"win_reason")??RoundText(r,"win_reason_inferred")??"",WinnerInferred=RoundText(r,"winner_source")!="recorded",Attackers=RoundTeam(r,"attackers")??'?',AttackersInferred=RoundText(r,"attackers_source")!="recorded",EndPhaseMs=r.TryGetProperty("end_phase_ms",out var end)&&end.ValueKind==JsonValueKind.Number?end.GetInt64():-1}).ToArray();
  Require(rounds.Length==cn.Rounds&&rounds.Length>0&&rounds.Select((r,i)=>r.Number==i+1&&r.StartMs<=r.EndMs&&(r.CombatStartMs is null||r.CombatStartMs>=r.StartMs&&r.CombatStartMs<=r.EndMs)&&(i==0||r.StartMs==rounds[i-1].EndMs+1)).All(x=>x)&&rounds[^1].EndMs==duration,$"{cn.Rounds} contiguous rounds");
  Require(rounds.All(r=>r.Winner=='?'&&r.Attackers=='?')||players.Any(p=>MatchTeams.Known(p.Team)),"a side or winner without teams");
  // The score follows the winners; a written score has to say the same.
  (int A,int B)? score=(0,0);var ri=0;foreach(var r in d.GetProperty("rounds").EnumerateArray())
  {
   score=score is { } s&&rounds[ri].Winner is 'A' or 'B'?(s.A+(rounds[ri].Winner=='A'?1:0),s.B+(rounds[ri].Winner=='B'?1:0)):null;
   if(r.TryGetProperty("score",out var said))Require(said.ValueKind==JsonValueKind.Null?score is null:score is { } c&&said.GetProperty("A").GetInt32()==c.A&&said.GetProperty("B").GetInt32()==c.B,"round score");
   rounds[ri]=rounds[ri] with{Score=score};ri++;
  }
  bool Index(int i)=>i>=0&&i<players.Length;
  var kills=d.GetProperty("kills").EnumerateArray().Select(k=>new MatchKill(k.GetProperty("time_ms").GetInt64(),k.GetProperty("killer").GetInt32(),k.GetProperty("victim").GetInt32(),k.GetProperty("weapon").GetString()!,k.GetProperty("headshot").GetBoolean()){Wallbang=k.TryGetProperty("wallbang",out var wb)&&wb.GetBoolean()}).ToArray();
  // Recorded self-kills remain self-kills. In the built-in match every other kill crosses teams; an import may hold a real team kill (SameTeamKills).
  Require(kills.Length==cn.Kills&&kills.Count(k=>k.Killer==k.Victim)==cn.SelfKills&&(!builtIn||cn.SelfKills==0)&&kills.All(k=>Index(k.Killer)&&Index(k.Victim)&&(k.Killer==k.Victim||!builtIn||MatchTeams.Relation(players[k.Killer],players[k.Victim]) is not true)&&k.TimeMs>=0&&k.TimeMs<=duration)&&kills.Zip(kills.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs),$"{cn.Kills} kills ({cn.SelfKills} self), others cross-team in the built-in match");
  var ej=d.GetProperty("events").EnumerateArray().ToArray();
  var events=ej.Select(e=>new MatchEvent(e.GetProperty("time_ms").GetInt64(),Enum.Parse<MatchEventKind>(e.GetProperty("kind").GetString()!),e.GetProperty("player").GetInt32(),e.GetProperty("other_player").GetInt32(),e.GetProperty("label").GetString()!)).ToArray();
  var timeline=Enumerable.Range(0,events.Length).Where(i=>!ej[i].TryGetProperty("timeline_marker",out var shown)||shown.GetBoolean()).Select(i=>ej[i].TryGetProperty("timeline_label",out var l)?events[i] with{Label=l.GetString()!}:events[i]).ToArray();
  timeline=timeline.Where(e=>e.Kind is not(MatchEventKind.SpikePickup or MatchEventKind.SpikePlantStart or MatchEventKind.SpikeDefuseStart)).ToArray();
  events=events.Select(e=>e with{Label=AgentDisplayNames.References(e.Label)}).ToArray();
  timeline=timeline.Select(e=>e with{Label=AgentDisplayNames.References(e.Label)}).ToArray();
  Require(Enumerable.Range(0,events.Length).Where(i=>ej[i].TryGetProperty("timeline_marker",out var shown)&&!shown.GetBoolean()).All(i=>events[i].Kind==MatchEventKind.Ultimate&&events.Take(i).LastOrDefault(e=>e.Kind==MatchEventKind.Ultimate&&e.Player==events[i].Player) is { } prev&&events[i].TimeMs-prev.TimeMs<3000),"collapsed ultimate events chain to their marker");
  Require(events.Zip(events.Skip(1)).All(p=>p.First.TimeMs<=p.Second.TimeMs)&&events.All(e=>e.Kind==MatchEventKind.RoundStart?e.Player==-1:Index(e.Player)||e.Kind==MatchEventKind.SpikeExplode&&e.Player==-1)&&events.Count(e=>e.Kind==MatchEventKind.Kill)==cn.Kills&&events.Count(e=>e.Kind==MatchEventKind.Death)==cn.Kills&&events.Count(e=>e.Kind==MatchEventKind.RoundStart)==cn.Rounds&&(builtIn||Enum.GetValues<MatchEventKind>().All(k=>events.Count(e=>e.Kind==k)==cn.EventCount(k.ToString()))),"events");
  // player-tracks.bin: "MVMTRK1\0", version 1, player count (1 to 10), then per player struct-of-arrays (see match-data.json player_tracks)
  Require(BitConverter.IsLittleEndian&&bin.AsSpan(0,8).SequenceEqual("MVMTRK1\0"u8)&&BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(8))==1&&BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(12))==players.Length&&bin.Length>=16+16*players.Length,"track header");
  var result=new PlayerData[players.Length];var pawnGuids=players.Select(p=>p.CharacterGuid).ToHashSet();
  for(var i=0;i<players.Length;i++)
  {
   var p=pj[i];var guid=BinaryPrimitives.ReadInt32LittleEndian(bin.AsSpan(16+16*i));var n=BinaryPrimitives.ReadInt32LittleEndian(bin.AsSpan(20+16*i));var off=BinaryPrimitives.ReadInt64LittleEndian(bin.AsSpan(24+16*i));
   Require(guid==players[i].CharacterGuid&&n==p.GetProperty("track_samples").GetInt32()&&n>1&&off>=16+16L*players.Length&&off+25L*n<=bin.Length,"track directory");
   var at=(int)off;T[] Take<T>(int size) where T:struct{var a=MemoryMarshal.Cast<byte,T>(bin.AsSpan(at,size*n)).ToArray();at+=size*n;return a;}
   var track=new Track(Take<int>(4),Take<uint>(4),Take<int>(4),Take<int>(4),Take<int>(4),Take<ushort>(2),Take<ushort>(2),Take<byte>(1));
   Require(track.T[0]==p.GetProperty("track_first_ms").GetInt64()&&track.T[^1]==p.GetProperty("track_last_ms").GetInt64()&&(track.Flags[0]&2)!=0,"track endpoints");
   for(var k=1;k<n;k++)if(track.T[k]<=track.T[k-1])Require(false,"track time order");
   (long,long)[] Pairs(string name)=>p.GetProperty(name).EnumerateArray().Select(x=>(x[0].GetInt64(),x[1].GetInt64())).ToArray();
   var alive=Pairs("alive");var bands=p.GetProperty("pov_bands").EnumerateArray().Select(x=>new PovBand(x[0].GetInt64(),x[1].GetInt64(),(PovKind)x[2].GetInt32())).ToArray();
   Require(alive.Select((a,j)=>a.Item1<=a.Item2&&(j==0||a.Item1>alive[j-1].Item2)).All(x=>x),"alive intervals");
   Require(bands.Length>0&&bands[0].StartMs==0&&bands[^1].EndMs==duration&&bands.Select((b,j)=>b.StartMs<=b.EndMs&&Enum.IsDefined(b.Kind)&&(j==0||b.StartMs==bands[j-1].EndMs+1&&b.Kind!=bands[j-1].Kind)).All(x=>x),"POV bands tile the match");
   Require(players[i].IsRecordingPlayer?bands.Where(b=>b.Kind==PovKind.CameraAndWeapon).Select(b=>new ReplaySegment(b.StartMs,b.EndMs)).SequenceEqual(windows):bands.All(b=>b.Kind!=PovKind.CameraAndWeapon),$"weapon bands are the recording player's {windows.Length} windows");
   RecordedPawnSpan[]? generations=null;
   long? terminalEnd=null;
   if(p.TryGetProperty("actor_generations",out var generationRows))
   {
    generations=generationRows.EnumerateArray().Select(g=>new RecordedPawnSpan(g.GetProperty("character_guid").GetInt32(),g.GetProperty("start_ms").GetInt64(),g.GetProperty("end_ms").GetInt64())).ToArray();
    Require(generations.Length>=2&&generations[0].CharacterGuid==guid&&
     generations.All(g=>g.CharacterGuid>0&&g.StartMs>=0&&g.StartMs<=g.EndMs&&g.EndMs<=duration)&&
     generations.Zip(generations.Skip(1)).All(g=>g.First.EndMs<g.Second.StartMs)&&
     generations.Skip(1).All(g=>pawnGuids.Add(g.CharacterGuid)),"unique non-overlapping actor generations");
   }
   else if(p.TryGetProperty("actor_lifecycle",out var lifecycle)&&lifecycle.ValueKind==JsonValueKind.Object)
   {
    var end=lifecycle.GetProperty("available_until_ms").GetInt64();
    Require(end>=0&&end<duration&&lifecycle.GetProperty("destroyed_ms").GetInt64()==end+1,"terminal actor lifetime");
    terminalEnd=end;
   }
   var crouch=Pairs("crouch_held_toggles");var equip=p.GetProperty("equipment").EnumerateArray().Select(x=>(x[0].GetInt64(),x[2].GetString()!)).ToArray();
   foreach(var row in p.GetProperty("equipment").EnumerateArray())if(row.GetArrayLength()>3&&row[3].ValueKind==JsonValueKind.String)GeneralPovWeapon.RegisterGun(row[2].GetString()!,row[3].GetString()!);
   result[i]=new PlayerData{Track=track,Alive=alive,Bands=bands,CrouchT=crouch.Select(c=>c.Item1).ToArray(),CrouchV=crouch.Select(c=>c.Item2!=0).ToArray(),EquipT=equip.Select(e=>e.Item1).ToArray(),EquipName=equip.Select(e=>e.Item2).ToArray(),Generations=generations,TerminalPawnEnd=terminalEnd,
    Shots=p.GetProperty("shot_times_ms").EnumerateArray().Select(x=>x.GetInt64()).ToArray(),Possession=p.GetProperty("possessing_other_pawn").EnumerateArray().Select(x=>(x[0].GetInt64(),x[1].GetInt64(),x[2].GetInt32())).Where(x=>x.Item3!=0).ToArray()};// pawn 0 = no pawn (c3c0d9b3: Jett #1596 after her pawn closed)
  }
  var match=new MatchData(pack,result,eye,fov,duration,players,rounds,kills,events,timeline,windows){SourceMatchSha256=pack.MatchDataSha256,teamNames=names,TeamsUnknownReason=EvidenceText("reason")??""};
  Require(match.TrackSamples==cn.TrackSamples&&d.GetProperty("counts").GetProperty("track_samples").GetInt32()==cn.TrackSamples,"track sample count");
  foreach(var k in kills)Require(match.IsAlive(k.Victim,k.TimeMs-1)&&!match.IsAlive(k.Victim,k.TimeMs),"victim alive until its kill");
  // Deaths without a known killer are a list of their own, read after every count above: kills and events stay what they were.
  JsonElement[] Optional(string name)=>d.TryGetProperty(name,out var rows)&&rows.ValueKind==JsonValueKind.Array?[..rows.EnumerateArray()]:[];
  var alone=Optional("deaths_without_kill").Select(k=>new MatchKill(k.GetProperty("time_ms").GetInt64(),-1,k.GetProperty("victim").GetInt32(),"",false)).ToArray();
  Require(alone.All(k=>Index(k.Victim)&&k.TimeMs>=0&&k.TimeMs<=duration&&!match.IsAlive(k.Victim,k.TimeMs)),"deaths without a known killer");
  var told=alone.Where(k=>match.IsAlive(k.Victim,k.TimeMs-1)).ToArray();match.Deaths=[..kills.Concat(told).OrderBy(k=>k.TimeMs)];
  match.LeftOut=MatchLeftOut.Read(leftOut,d.TryGetProperty("kill_calls_left_out",out var calls)&&calls.ValueKind==JsonValueKind.Number?Math.Max(0,calls.GetInt32()):0,alone.Length-told.Length,
   [..Optional("players_left_out").Select(p=>p.TryGetProperty("agent_codename",out var agent)&&agent.ValueKind==JsonValueKind.String?agent.GetString()!:"")]);
  return match;
 }
 PlayerData P(int player)=>player>=0&&player<data.Length?data[player]:throw new ArgumentOutOfRangeException(nameof(player),"This match has no player with that index.");
 static int Upper(long[] values,long t){var lo=0;var hi=values.Length;while(lo<hi){var mid=(lo+hi)>>1;if(values[mid]<=t)lo=mid+1;else hi=mid;}return lo;}
 public int IndexOfGuid(int characterGuid)=>Players.FirstOrDefault(p=>p.CharacterGuid==characterGuid)?.Index??-1;
 internal bool HasPawnBoundaries(int player)
 {var state=P(player);return state.Generations is not null||state.TerminalPawnEnd is not null;}
 internal RecordedPawnSpan? RecordedPawnAt(int player,long time)
 {
  var state=P(player);
  if(state.Generations is { } generations)
  {
   foreach(var generation in generations)if(generation.Contains(time))return generation;
   return null;
  }
  var end=state.TerminalPawnEnd??DurationMs;
  return time>=0&&time<=end?new(Players[player].CharacterGuid,0,end):null;
 }
 public bool? SameTeam(int first,int second)=>first>=0&&first<Players.Count&&second>=0&&second<Players.Count?MatchTeams.Relation(Players[first],Players[second]):null;
 public IReadOnlyList<PovBand> PovBands(int player)=>P(player).Bands;
 public IReadOnlyList<(long Start,long End)> AliveIntervals(int player)=>P(player).Alive;
 public bool IsAlive(int player,long timeMs){foreach(var (s,e) in P(player).Alive){if(timeMs<s)return false;if(timeMs<=e)return true;}return false;}
 public PovKind PovKindAt(int player,long timeMs)
 {var b=P(player).Bands;var lo=0;var hi=b.Length-1;if(timeMs<0||timeMs>DurationMs)return PovKind.None;while(lo<hi){var mid=(lo+hi+1)>>1;if(b[mid].StartMs<=timeMs)lo=mid;else hi=mid-1;}return b[lo].Kind;}
 public MatchRound? RoundAt(long timeMs)=>Rounds.FirstOrDefault(r=>timeMs>=r.StartMs&&timeMs<=r.EndMs);
 internal bool IsBuyPhase(long timeMs)=>RoundAt(timeMs) is {CombatStartMs:{} combat} r&&timeMs>=r.StartMs&&timeMs<combat;
 // Recorded AresInventory current equippable name (parser name or class short name); cosmetics are not resolved.
 // Recorded held state belongs to the pawn that emitted it, including when
 // the same PlayerState later possesses a replacement of that pawn.
 static int LastPawnObservation(PlayerData player,long[] times,long timeMs)
 {
  var index=Upper(times,timeMs)-1;
  if(index<0||player.Generations is null)return index;
  foreach(var generation in player.Generations)
   if(timeMs>=generation.StartMs&&timeMs<=generation.EndMs)
    return times[index]>=generation.StartMs?index:-1;
  return -1;
 }
 // The recorded names of everything any player held.
 internal IReadOnlySet<string> EquipmentNames=>data.SelectMany(p=>p.EquipName).OfType<string>().ToHashSet(StringComparer.Ordinal);
 public string? EquipmentAt(int player,long timeMs){var p=P(player);var i=LastPawnObservation(p,p.EquipT,timeMs);return i>=0?p.EquipName[i]:null;}
 public long EquipmentStartAt(int player,long timeMs){var p=P(player);var i=LastPawnObservation(p,p.EquipT,timeMs);return i>=0?p.EquipT[i]:timeMs;}
 public bool ShotWithin(int player,long timeMs,long windowMs=350){var p=P(player);var i=LastPawnObservation(p,p.Shots,timeMs);return i>=0&&timeMs<p.Shots[i]+windowMs;}
 public IReadOnlyList<long> ShotTimes(int player)=>P(player).Shots;
 internal IReadOnlyList<int> SampleTimes(int player)=>P(player).Track.T;
 // (previous, next) sample times around every cut after the first sample: no value is produced strictly between them.
 internal IEnumerable<(long Prev,long Next)> Cuts(int player){var k=P(player).Track;for(var i=1;i<k.T.Length;i++)if((k.Flags[i]&(pack.SourceMap is null?2:6))!=0)yield return(k.T[i-1],k.T[i]);}
 internal IEnumerable<long> IsolatedSampleTimes(int player){var k=P(player).Track;for(var i=0;i<k.T.Length;i++)if((k.Flags[i]&2)!=0&&(i+1==k.T.Length||(k.Flags[i+1]&2)!=0))yield return k.T[i];}
 public int? PossessedPawnAt(int player,long timeMs){foreach(var (s,e,pawn) in P(player).Possession)if(timeMs>=s&&timeMs<=e)return pawn;return null;}
 readonly record struct Hit(int A,int B,double Alpha,bool Observed);
 Hit? Resolve(Track k,long time)
 {
  if(time<0||time>DurationMs)return null;var lo=0;var hi=k.T.Length;
  while(lo<hi){var mid=(lo+hi)>>1;if(k.T[mid]<time)lo=mid+1;else hi=mid;}
  // A lone sample cut on both sides gives no data: all 20 are the round-start millisecond still carrying the previous round's tick and position.
  if(lo<k.T.Length&&k.T[lo]==time)return (k.Flags[lo]&2)!=0&&(lo+1==k.T.Length||(k.Flags[lo+1]&2)!=0)?null:new(lo,lo,0,true);
  if(lo==0||lo==k.T.Length||(k.Flags[lo]&2)!=0)return null;// before/after coverage or a cut: no data, never bridged
  if(pack.SourceMap is not null&&(k.Flags[lo]&4)!=0)return new(lo-1,lo-1,0,true);// Hold at the entrance until the recorded teleport tick.
  return new(lo-1,lo,(double)(time-k.T[lo-1])/(k.T[lo]-k.T[lo-1]),false);
 }
 static double L(double x,double y,double alpha)=>x+(y-x)*alpha;
 static double A(double x,double y,double alpha)=>CameraMath.Wrap(x+CameraMath.Wrap(y-x)*alpha);
 static double Deg(ushort raw)=>raw*360d/65536;
 public PlayerSample? Sample(int player,long timeMs)
 {
  var p=P(player);var k=p.Track;if(Resolve(k,timeMs) is not { } h)return null;
  if(!h.Observed&&Players[player].AgentCodename=="Wraith"&&HavenOmenTimeline.HasTeleportCut(pack,Players[player].CharacterGuid,k.T[h.A],k.T[h.B]))return null;
  Point3D Root(int i)=>new(k.X[i]/100d,-(k.Y[i]/100d),k.Z[i]/100d);var a=Root(h.A);var b=Root(h.B);
  var root=h.Observed?a:new Point3D(L(a.X,b.X,h.Alpha),L(a.Y,b.Y,h.Alpha),L(a.Z,b.Z,h.Alpha));
  var yaw=h.Observed?CameraMath.Wrap(Deg(k.Yaw[h.A])):A(Deg(k.Yaw[h.A]),Deg(k.Yaw[h.B]),h.Alpha);var pitch=h.Observed?CameraMath.Wrap(Deg(k.Pitch[h.A])):A(Deg(k.Pitch[h.A]),Deg(k.Pitch[h.B]),h.Alpha);
  var c=LastPawnObservation(p,p.CrouchT,timeMs);var alive=IsAlive(player,timeMs);var pawn=PossessedPawnAt(player,timeMs);
  var status=(alive?h.Observed?"Observed":"Interpolated estimate":"Dead (recorded rows continue after the kill)")+(pawn is { } o?$" / player state controls pawn #{o}; body shown":"")+(IsOutsidePlayArea(root)?" / off the map (outside the play area)":"");
  return new PlayerSample(alive,status,root,yaw,pitch,c>=0&&p.CrouchV[c]);
 }
 // Same convention as ReplayClip's camera: native (x,-y,z+eye), yaw Wrap(90+yaw), pitch Wrap(pitch), interpolated in the same order.
 public CameraPose? PovCamera(int player,long timeMs,double fov)
 {
  if(!double.IsFinite(fov)||fov<=0||fov>=180)throw new ArgumentOutOfRangeException(nameof(fov));
  var k=P(player).Track;if(PovKindAt(player,timeMs)==PovKind.None||!IsAlive(player,timeMs)||Resolve(k,timeMs) is not { } h)return null;
  if(!h.Observed&&Players[player].AgentCodename=="Wraith"&&HavenOmenTimeline.HasTeleportCut(pack,Players[player].CharacterGuid,k.T[h.A],k.T[h.B]))return null;
  var eyeZ=P(player).SourceEyeZ;
  CameraPose Pose(int i)=>new(k.X[i]/100d,-(k.Y[i]/100d),eyeZ?[i]??k.Z[i]/100d+eyeOffsetCm,CameraMath.Wrap(90+Deg(k.Yaw[i])),CameraMath.Wrap(Deg(k.Pitch[i])),0,fov);
  var a=Pose(h.A);if(h.Observed)return a;var b=Pose(h.B);var t=h.Alpha;
  return new(L(a.X,b.X,t),L(a.Y,b.Y,t),L(a.Z,b.Z,t),A(a.Yaw,b.Yaw,t),A(a.Pitch,b.Pitch,t),0,fov);
 }
 // The POV camera at t, or the last valid one before t (the first one when t precedes all coverage). Live=false when held.
 public (CameraPose Pose,bool Live) PovCameraOrLastValid(int player,long timeMs,double fov)
 {
  if(PovCamera(player,timeMs,fov) is { } live)return(live,true);
  var bands=P(player).Bands;var held=bands.LastOrDefault(b=>b.Kind!=PovKind.None&&b.StartMs<=timeMs)??bands.First(b=>b.Kind!=PovKind.None);
  var t=Math.Clamp(timeMs,held.StartMs,held.EndMs);if(PovCamera(player,t,fov) is { } camera)return(camera,false);
  // Source FXCs can add a small teleport cut inside an otherwise valid recorded
  // POV band. Hold its observed source endpoint; never retry the interior time
  // or interpolate a route to the destination. Other band failures stay errors.
  var k=P(player).Track;
  if(Players[player].AgentCodename=="Wraith"&&Resolve(k,t) is {Observed:false} cut&&HavenOmenTimeline.HasTeleportCut(pack,Players[player].CharacterGuid,k.T[cut.A],k.T[cut.B])&&PovCamera(player,k.T[cut.A],fov) is { } source)return(source,false);
  throw new InvalidDataException("POV band without a camera sample.");
 }
 // Every recorded sample lies in native x -462..11108, |y| <= 6018, z 280..1228 cm except Iso's ultimate arena (about x -50000, z -49900);
 // this box adds 95 m or more on every side. A position outside it is recorded but the world has nothing there.
 // Another replay uses its map pack's play area (MapPack.PlayArea); a map without one (placeholder) never claims a position is off the map.
 public static bool OutsidePlayArea(Point3D nativeCm)=>OutsidePackPlayArea(ReplayPacks.Active,nativeCm);
 internal bool IsOutsidePlayArea(Point3D nativeCm)=>OutsidePackPlayArea(pack,nativeCm);
 static bool OutsidePackPlayArea(ReplayPack pack,Point3D nativeCm)=>pack.BuiltIn?nativeCm.X< -10000||nativeCm.X>21000||Math.Abs(nativeCm.Y)>16000||nativeCm.Z< -9000||nativeCm.Z>11000:
  ReplayPacks.MapFor(pack)?.PlayArea is { } a&&(nativeCm.X<a[0]||nativeCm.Y<a[1]||nativeCm.Z<a[2]||nativeCm.X>a[3]||nativeCm.Y>a[4]||nativeCm.Z>a[5]);
 public static Point3D TagAnchorCm(PlayerSample s)=>new(s.NativeRootCm.X,s.NativeRootCm.Y,s.NativeRootCm.Z+(s.Crouched?TagCrouchedCm:TagStandingCm));
 // Alive players with a recorded sample at t, for PlayerTagsOverlay.Update.
 public IReadOnlyList<(string Label,Point3D NativeHeadCm,uint Argb)> Tags(long timeMs,int excludePlayer=-1,IReadOnlySet<int>? hidden=null)
 {
  var tags=new List<(string,Point3D,uint)>();
  for(var i=0;i<data.Length;i++)if(i!=excludePlayer&&hidden?.Contains(i)!=true&&Sample(i,timeMs) is {Alive:true} s)tags.Add((Players[i].Label,TagAnchorCm(s),Players[i].ColorArgb));
  return tags;
 }
}
