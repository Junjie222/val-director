namespace ValorantMvm;
// MatchData -> SequencerTimeline / PlayersStrip feed. Add together with MatchData.cs (and drop the timeline copy's MatchTypesStub.cs).
// Index i of every list is MatchData player index i, so PlayerSelected(i) / MarkerClicked(m).Player are MatchData indexes as they are.
// ColorArgb is the team colour (kill ticks are coloured by the killer's team); MatchPlayer.ColorArgb stays the per-player 3D tag colour.
// AgentNameInferred / TeamInferred / AgentCodename travel with every player, so hover text can say what is recorded vs inferred (Iris is
// a codename-only agent). Kills come from MatchData.Kills (hover detail "Weapon · headshot", plus "[agent names inferred]" when MatchData's
// own Kill event label carries it); Death events repeat the kills and are left out (the timeline would draw a repeated Death once anyway),
// while a recorded death without a known killer is a Death mark of its own;
// plants, defuses and ultimates come from TimelineEvents (one marker per burst of a player's ultimate events < 3 s apart), with the label's
// "(…)" note and its "[agent names inferred]" flag as the detail; a burst's detail adds its raw event count and span, counted from Events.
static class TimelineFeed
{
 public static TimelinePlayer[] Players(MatchData m)=>[..m.Players.Select(p=>new TimelinePlayer(p.Label,TimelineInk.TeamColor(p.Team),p.Team,m.Kills.Count(k=>k.Killer==p.Index),m.Deaths.Count(k=>k.Victim==p.Index),m.AliveIntervals(p.Index),p.IsRecordingPlayer,
  p.AgentNameInferred,p.TeamInferred,p.AgentCodename){TeamName=m.TeamNameRecorded(p.Team)})];
 public static TimelineRound[] Rounds(MatchData m)=>[..m.Rounds.Select(r=>new TimelineRound(r.Number,r.StartMs,r.EndMs){WinnerArgb=MatchTeams.Known(r.Winner)?TimelineInk.TeamColor(r.Winner):0,Score=r.Score is { } s?$"{s.A}–{s.B}":"",Facts=RoundFacts(m,r)})];
 // Hover lines of a round: who attacks, who won and why, the score after it.
 static string[] RoundFacts(MatchData m,MatchRound r)
 {
  if(!m.TeamsKnown)return m.TeamsUnknownReason.Length>0?["Teams unknown",m.TeamsUnknownReason]:[];
  string Note(bool inferred)=>inferred?" (inferred)":"";var facts=new List<string>();
  if(MatchTeams.Known(r.Attackers))facts.Add($"{m.TeamName(r.Attackers)} attacks{Note(r.AttackersInferred)}");
  facts.Add(MatchTeams.Known(r.Winner)?$"{m.TeamName(r.Winner)} won{(r.WinReason is ""or"unknown"?"":" · "+r.WinReason)}{Note(r.WinnerInferred)}":"Winner unknown");
  if(r.Score is { } s)facts.Add($"Score {m.TeamName('A')} {s.A}–{s.B} {m.TeamName('B')}");return [..facts];
 }
 // The line next to the time: round, score so far, attacking side. "inferred" is added when any of it is not recorded.
 public static string RoundText(MatchData m,long timeMs)
 {
  if(m.RoundAt(timeMs) is not { } r)return "before round 1";var text=$"Round {r.Number} of {m.Rounds.Count}";if(!m.TeamsKnown)return m.TeamsUnknownReason.Length>0?text+" · Teams unknown":text;
  var inferred=MatchTeams.Known(r.Attackers)&&r.AttackersInferred;
  if(m.ScoreAt(timeMs) is { } s){text+=$" · {m.TeamName('A')} {s.A}–{s.B} {m.TeamName('B')}";inferred|=s!=(0,0)&&m.Rounds.Any(x=>x.WinnerInferred&&x.EndPhaseMs<=timeMs&&x.Number<=r.Number&&x.Winner!='?');}
  if(MatchTeams.Known(r.Attackers))text+=$" · {m.TeamName(r.Attackers)} attacks";return inferred?text+" · inferred":text;
 }
 public static TimelineMarker[] Markers(MatchData m)=>[..m.Kills.Select(k=>new TimelineMarker(k.TimeMs,k.Killer,k.Victim,MatchEventKind.Kill,KillDetail(m,k))),..m.Deaths.Where(k=>k.Killer<0).Select(k=>new TimelineMarker(k.TimeMs,k.Victim,-1,MatchEventKind.Death,"")),
  ..m.TimelineEvents.Where(e=>e.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse or MatchEventKind.Ultimate).Select(e=>new TimelineMarker(e.TimeMs,e.Player,e.OtherPlayer,e.Kind,Detail(m,e)))];
 // a shown ultimate stands for the player's raw ultimate events from its time up to their next shown one
 static string Detail(MatchData m,MatchEvent e)
 {
  var note=Note(e.Label);if(e.Kind!=MatchEventKind.Ultimate)return note;
  var next=m.TimelineEvents.Where(x=>x.Kind==MatchEventKind.Ultimate&&x.Player==e.Player&&x.TimeMs>e.TimeMs).Select(x=>x.TimeMs).DefaultIfEmpty(long.MaxValue).Min();
  var raw=m.Events.Where(x=>x.Kind==MatchEventKind.Ultimate&&x.Player==e.Player&&x.TimeMs>=e.TimeMs&&x.TimeMs<next).Select(x=>x.TimeMs).ToList();if(raw.Count<2)return note;
  var (text,inferred)=TimelineInk.SplitFlag(note);var span=((raw.Max()-raw.Min())/1000d).ToString("0.000",TimelineInk.Inv);
  return $"{raw.Count} events within {span} s{(text.Length>0?" · "+text:"")}{(inferred?" "+TimelineInk.InferredFlag:"")}";
 }
 static string KillDetail(MatchData m,MatchKill k)
 {
  var d=k.Headshot?$"{k.Weapon} · headshot":k.Weapon;var e=m.Events.FirstOrDefault(e=>e.Kind==MatchEventKind.Kill&&e.TimeMs==k.TimeMs&&e.Player==k.Killer&&e.OtherPlayer==k.Victim);
  return e is not null&&TimelineInk.SplitFlag(e.Label).Inferred?$"{d} {TimelineInk.InferredFlag}":d;
 }
 static string Note(string label)
 {
  var (text,inferred)=TimelineInk.SplitFlag(label);var a=text.LastIndexOf('(');var b=text.LastIndexOf(')');var note=a>=0&&b>a+1?text[(a+1)..b]:"";
  return inferred?(note.Length>0?$"{note} {TimelineInk.InferredFlag}":TimelineInk.InferredFlag):note;
 }
 // MatchMoments -> Moments lane labels (Id = MatchMoment.Id; the derived ones keep their basis line for hover).
 public static TimelineMoment[] Moments(IEnumerable<MatchMoment> moments)=>[..moments.Select(m=>new TimelineMoment(m.Id,m.StartMs,m.EndMs,m.Player,m.Badge,m.Title+(m.Derived?"  (derived)":""),m.Detail,m.Basis,m.Argb,m.Priority))];
 public static TimelineBand[] Coverage(MatchData m,int player)=>[..m.PovBands(player).Select(b=>new TimelineBand(b.StartMs,b.EndMs,b.Kind))];
 public static string CoverageLabel(MatchData m,int player){var l=m.Players[player].Label;var tag=TimelineInk.Tag(l);return $"POV · {TimelineInk.Agent(l)}{(tag.Length>0?" "+tag:"")}";}
 // Load once and on every player switch (both controls show the same selection; neither raises PlayerSelected from these calls).
 public static void Show(MatchData m,SequencerTimeline seq,PlayersStrip strip,int player,bool fit=false)
 {
  var players=Players(m);seq.SetRange(0,m.DurationMs,fit);seq.SetMatch(Rounds(m),players,Markers(m),player);
  var valid=player>=0&&player<players.Length;seq.SetCoverage(valid?Coverage(m,player):[],valid?CoverageLabel(m,player):"");strip.SetPlayers(players,player);
 }
}
