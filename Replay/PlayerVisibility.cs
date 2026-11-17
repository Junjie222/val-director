namespace ValorantMvm;

// Player visibility (right-click a card in the Studio's player strip): the project's hidden players as MatchPlayer indexes, sorted and
// unique (CineProject.HiddenPlayers; absent while everyone is visible, so older and untouched projects keep their exact bytes).
// A hidden player leaves the frame completely: body, held and dropped weapons, corpse, shots (muzzle, tracer, impacts), body hits on
// them, ability objects and ability effects they own. The map, sky, weather and authored scene stay. The camera choosing a player
// (Player camera on them, POV frames) keeps that player whole: only third-person presence of the others is removed.
static class PlayerVisibility
{
 internal const int MaxPlayers=64;
 internal enum Command{ShowOnly,Hide,Show,ShowAll}
 // Sorted unique indexes; null when nobody is hidden.
 internal static List<int>? Normalize(IEnumerable<int>? hidden){var list=hidden?.Distinct().Order().ToList();return list is {Count:>0}?list:null;}
 internal static bool IsHidden(IReadOnlyList<int>? hidden,int player)=>hidden?.Contains(player)==true;
 internal static List<int>? Hide(IReadOnlyList<int>? hidden,int player)=>Normalize([..hidden??[],player]);
 internal static List<int>? Show(IReadOnlyList<int>? hidden,int player)=>Normalize(hidden?.Where(p=>p!=player));
 internal static List<int>? ShowOnly(int player,int count)=>Normalize(Enumerable.Range(0,count).Where(p=>p!=player));
 internal static List<int>? Apply(IReadOnlyList<int>? hidden,Command command,int player,int count)=>command switch
 {Command.ShowOnly=>ShowOnly(player,count),Command.Hide=>Hide(hidden,player),Command.Show=>Show(hidden,player),_=>null};
 internal static bool Same(IReadOnlyList<int>? a,IReadOnlyList<int>? b)=>(a??[]).SequenceEqual(b??[]);
 internal static void Validate(IReadOnlyList<int>? hidden)
 {
  if(hidden is null)return;if(hidden.Count==0)throw new InvalidDataException("Hidden players must be omitted when everyone is visible.");
  for(var i=0;i<hidden.Count;i++){if(hidden[i] is <0 or >=MaxPlayers)throw new InvalidDataException("A hidden player is out of range.");if(i>0&&hidden[i]<=hidden[i-1])throw new InvalidDataException("Hidden players must be listed once each, in order.");}
 }
 internal static HiddenPlayers? For(IReadOnlyList<int>? hidden,MatchData match)=>hidden is {Count:>0}?new(hidden.Where(i=>i>=0&&i<match.Players.Count),match):null;
 // The player a recorded ability actor leaves with: NativeVfxScene.OwnerOf (effect-context character, else the only player of that agent).
 // Reyna's actors carry no context character and a match can have two Reynas, so for visibility only (INFERRED, never used for team
 // looks): a soul orb belongs to the Reyna whose recorded kill dropped it (victim within 4 m, orb within 1.5 s), a Leer to the Reyna
 // whose recorded Leer equip interval was nearest before it. -1 = unattributed (stays visible).
 static readonly Dictionary<AbilityData.Object,int> owners=new(ReferenceEqualityComparer.Instance);static readonly object ownersGate=new();
 internal static int OwnerOf(AbilityData.Object o)
 {
  lock(ownersGate)if(owners.TryGetValue(o,out var known))return known;
  var owner=NativeVfxScene.OwnerOf(o);
  // Iso's covers are unowned level children of an arena (IsoCoverPresentation's association): they belong to that arena's caster.
  if(owner<0&&o.Kind=="iso_cover"&&AbilityData.Available&&AbilityData.LoadBundled().WorldObjects.FirstOrDefault(x=>x.Kind=="iso_arena"&&Math.Abs(x.LocationCm.Z-o.LocationCm.Z)<.01&&Math.Pow(x.LocationCm.X-o.LocationCm.X,2)+Math.Pow(x.LocationCm.Y-o.LocationCm.Y,2)<1000d*1000) is { } arena)owner=NativeVfxScene.OwnerOf(arena);
  if(owner<0&&o.ClassPath.Contains("/Characters/"+AgentKitStates.Reyna+"/",StringComparison.Ordinal))
  {
   var match=MatchData.LoadBundled();bool Reyna(int p)=>p>=0&&p<match.Players.Count&&match.Players[p].AgentCodename==AgentKitStates.Reyna;
   if(o.ClassPath.Contains("Vampire_Q_Heal_HealPool",StringComparison.Ordinal))
    owner=match.Kills.Where(k=>Reyna(k.Killer)&&Math.Abs(k.TimeMs-o.StartMs)<=1500&&match.Sample(k.Victim,Math.Max(0,k.TimeMs-30)) is { } v&&Math.Pow(v.NativeRootCm.X-o.LocationCm.X,2)+Math.Pow(v.NativeRootCm.Y-o.LocationCm.Y,2)<400d*400)
     .OrderBy(k=>Math.Abs(k.TimeMs-o.StartMs)).Select(k=>k.Killer).DefaultIfEmpty(-1).First();
   else if(o.ClassPath.Contains("Vampire_4_NearsightA",StringComparison.OrdinalIgnoreCase)&&AbilityData.Available)
    owner=AbilityData.LoadBundled().EquipmentIntervals.Where(e=>Reyna(e.Player)&&e.ClassName=="Ability_Vampire_4_NearsightAoE"&&e.StartMs<=o.StartMs&&o.StartMs<=e.EndMsExclusive+3000)
     .OrderBy(e=>o.StartMs-e.EndMsExclusive<0?0:o.StartMs-e.EndMsExclusive).Select(e=>e.Player).DefaultIfEmpty(-1).First();
  }
  lock(ownersGate){if(owners.Count>100_000)owners.Clear();owners[o]=owner;}return owner;
 }
 internal static string MenuText(Command command)=>command switch{Command.ShowOnly=>"Show only this player",Command.Hide=>"Hide this player",Command.Show=>"Show this player",_=>"Show all players"};
}

// One project state of hidden players for frames. Frames compare it by reference, so a changed choice is a different frame.
sealed class HiddenPlayers
{
 internal HiddenPlayers Snapshot()=>new(this);
 HiddenPlayers(HiddenPlayers source){guids=new(source.guids);Indexes=source.Indexes.ToHashSet();Guids=source.Guids.ToHashSet();}
 readonly Dictionary<int,int> guids=[];
 internal IReadOnlySet<int> Indexes {get;}internal IReadOnlySet<int> Guids {get;}
 internal HiddenPlayers(IEnumerable<int> indexes,MatchData match)
 {var set=indexes.ToHashSet();Indexes=set;foreach(var i in set)guids[i]=match.Players[i].CharacterGuid;Guids=guids.Values.Where(g=>g>0).ToHashSet();}
 internal int GuidOf(int player)=>guids.TryGetValue(player,out var g)?g:-1;
 readonly Dictionary<(ShotEvents Source,int Keep),ShotEvents> shots=[];readonly object gate=new();
 // The recorded gunfire without hidden shooters' shots, keeping the POV player's own (cached per source and POV player).
 internal ShotEvents Shots(ShotEvents source,int keepGuid)
 {
  var keep=Indexes.FirstOrDefault(i=>keepGuid>0&&GuidOf(i)==keepGuid,-1);
  lock(gate){if(shots.TryGetValue((source,keep),out var cached))return cached;if(shots.Count>32)shots.Clear();return shots[(source,keep)]=source.Without(keep<0?Indexes:Indexes.Where(i=>i!=keep).ToHashSet());}
 }
}
