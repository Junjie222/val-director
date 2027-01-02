namespace ValorantMvm;

// What the open match shows and what it does not: one row per feature, marked exact (recorded, or the game's own file), best guess or
// missing. Any part of the app may add rows for the open replay; a later row of the same kind and mark replaces the earlier one. Missing
// rows make the one line in the Studio and the Render window; the panel "What this match shows" lists all of them.
enum GapMark{Exact,BestGuess,Missing}
// Text is a short name that also reads inside the line ("Haven map", "2 skins"); Note is shown in the panel only.
sealed record MatchGap(string Kind,string Text,GapMark Mark,string Note="");
static class MatchGaps
{
 internal const string Map="Map",Light="Light",MapEffects="Water and mist",MapParticles="Steam and sparks",Version="Game version",Movement="Players",Teams="Teams",Animation="Animation",Agents="Agents",Skins="Gun skins",Sights="Reload and zoom",Inspections="Inspections",
  Abilities="Abilities",Blinds="Flash and nearsight",Deaths="Deaths",Dropped="Dropped guns",Orbs="Ultimate orbs",Iso="Iso's arena and shield",WallHits="Shots on walls",Walls="Breakable walls",Doors="Moving doors",Spike="Spike",GunSounds="Gun sounds",SkinSounds="Skin sounds",EffectSounds="Ability sounds",Sounds="Other sounds";
 static readonly string[] order=[Map,Light,MapEffects,MapParticles,Version,Agents,Skins,GunSounds,SkinSounds,EffectSounds,Sounds,Spike,Abilities,Iso,Blinds,WallHits,Walls,Doors,Orbs,Dropped,Deaths,Sights,Inspections,Animation,Movement,Teams];
 static readonly object gate=new();static readonly List<MatchGap> rows=[];static long version=-1;
 internal static event Action? Changed;
 // Rows of another replay are gone as soon as this one is asked for.
 static void Own(){var now=ReplayPacks.ActiveSelection.Version;if(now!=version){rows.Clear();version=now;}}
 internal static void Add(string kind,string text,GapMark mark,string note="")
 {
  var row=new MatchGap(kind,text,mark,note);
  lock(gate){Own();var i=rows.FindIndex(r=>r.Kind==kind&&r.Mark==mark);if(i>=0){if(rows[i]==row)return;rows[i]=row;}else rows.Add(row);}
  Changed?.Invoke();
 }
 internal static void Clear(string kind){lock(gate){Own();if(rows.RemoveAll(r=>r.Kind==kind)==0)return;}Changed?.Invoke();}
 internal static IReadOnlyList<MatchGap> Rows{get{lock(gate){Own();return [..rows.OrderBy(r=>Array.IndexOf(order,r.Kind) is var i&&i<0?order.Length:i).ThenBy(r=>r.Kind,StringComparer.Ordinal).ThenBy(r=>r.Mark)];}}}
 internal static string Label(GapMark mark)=>mark switch{GapMark.Exact=>"Exact",GapMark.BestGuess=>"Best guess",_=>"Missing"};
 // "Missing for this match: Haven map, 2 skins, gun sounds"; null when nothing is missing.
 internal static string? Line(IEnumerable<MatchGap> all,int most=5)
 {
  var missing=all.Where(r=>r.Mark==GapMark.Missing).Select(r=>r.Text).ToArray();if(missing.Length==0)return null;
  return "Missing for this match: "+(missing.Length<=most?string.Join(", ",missing):string.Join(", ",missing[..(most-1)])+$" and {missing.Length-most+1} more");
 }
 // ---- the facts this app knows about a match by itself
 // A layer that is not in the pack because nothing of its kind happened ("No dropped weapon was recorded in this replay.") is not missing.
 internal static bool NothingHappened(ReplayPack pack,string layer)=>pack.Absent.TryGetValue(layer,out var why)&&why.StartsWith("No",StringComparison.Ordinal)&&why.EndsWith(" in this replay.",StringComparison.Ordinal);
 internal static string Count(int n,string one,string? many=null)=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)+" "+(n==1?one:many??one+"s");
 internal static IEnumerable<MatchGap> For(ReplayPack pack,MapPack? map,MatchData match,int skins,int plainSkins,bool effects,PlayerBlinds blinds,MatchMapObjects objects,MapObjectAssets assets,Func<MatchMapObject,bool>? drawn=null,IReadOnlyCollection<string>? withoutEffects=null)
 {
  const GapMark exact=GapMark.Exact,guess=GapMark.BestGuess,missing=GapMark.Missing;
  if(map is not {Placeholder:false})yield return new(Map,pack.MapName+" map",missing,map is {Flat:true}?"The ground is a flat stand-in made from the players' paths.":"");
  else
  {
   var same=ReplayPacks.MapSupports(map,pack.Build);yield return new(Map,map.Name,same?exact:guess,same?"The map's own meshes and textures.":"Prepared from another game version, so parts can differ.");
   yield return map.HasSourceLighting?new(Light,"map light",guess,"The map's own sun, sky and baked light in this app's renderer."):new(Light,"map light",missing,"The map is drawn in plain colours.");
   (string Kind,string Name,string One,string Many)[] kinds=[("water","water","water surface","water surfaces"),("decals","wall marks","wall mark or sign","wall marks and signs"),("glows","light sheets","sheet of light, smoke or mist","sheets of light, smoke or mist"),("particles","particle effects","particle effect","particle effects"),("terrain","ground","piece of terrain","pieces of terrain"),("unreadable","unreadable parts","part that could not be read","parts that could not be read")];
   var without=kinds.Where(k=>assets.LeftOut.GetValueOrDefault(k.Kind)>0).ToArray();
   if(without.Length>0)yield return new(Map,"map details ("+string.Join(", ",without.Select(k=>k.Name))+")",missing,"The map is built without "+string.Join(", ",without.Select(k=>Count(assets.LeftOut[k.Kind],k.One,k.Many)))+".");
   if(map.Has(MapSurfaces.LayerName))yield return new(MapEffects,"water, light and mist",guess,"Drawn with the game's own small shaders in this app's light.");
   if(map.Has(LevelParticles.LayerName))yield return new(MapParticles,"steam, sparks and dust",guess,"The game's own particle systems; their random moments are not recorded.");
   foreach(var row in ForBackdrop(map))yield return row;
  }
  if(!pack.VersionTested)yield return new(Version,"not tested",guess,"This game version was not tested with this app.");
  foreach(var row in ForRecorded(match))yield return row;
  yield return new(Animation,"body and gun animation",guess,"The game's own animations, chosen by movement and actions.");
  yield return !match.Players.All(p=>MatchTeams.Known(p.Team))?new(Teams,"teams",missing):match.Players.Any(p=>p.TeamInferred)?new(Teams,"teams",guess,"Worked out from spawn sides and kills."):new(Teams,"teams",exact);
  var agents=match.Players.Select(p=>p.AgentCodename).Distinct().Count();var plain=pack.StandIns?.Agents??[];
  if(plain.Count>0)yield return new(Agents,Count(plain.Count,"agent"),missing,string.Join(", ",plain.Select(AgentDisplayNames.Name))+": shown with an older look or a plain grey one.");
  if(agents>plain.Count)yield return new(Agents,Count(agents-plain.Count,"agent"),exact,"The agents' own bodies and arms.");
  if(pack.Cosmetics is null)yield return new(Skins,"gun skins",missing,"Every gun has its default look.");
  else
  {
   if(plainSkins>0)yield return new(Skins,Count(plainSkins,"skin"),missing,"Shown with the gun's default look.");
   if(skins>plainSkins)yield return new(Skins,Count(skins-plainSkins,"skin"),guess,"Meshes and textures of the skin; some moving glows and glass are left out.");
  }
  yield return pack.WeaponState is null?new(Sights,"reloads and zoom",missing):new(Sights,"reloads and zoom",exact);
  yield return pack.Inspections is not null?new(Inspections,"gun inspections",exact):NothingHappened(pack,"inspections")?new(Inspections,"none in this match",exact):new(Inspections,"gun inspections",missing);
  foreach(var row in ForAbilities(pack.Abilities is not null,effects,withoutEffects??[]))yield return row;
  if(pack.Abilities is not null&&effects&&!NothingHappened(pack,"ground_patches"))foreach(var row in ForGround(pack.GroundPatches is null?null:GroundPatches.LoadFor(pack)))yield return row;
  if(pack.Abilities is not null&&effects&&!NothingHappened(pack,"walls")&&ForWalls(pack.Walls is null?null:RecordedWalls.LoadFor(pack)) is { } walls)yield return walls;
  var unwitnessed=match.Deaths.Count(d=>d.Killer<0);
  if(pack.Deaths is not null&&unwitnessed>0)yield return new(Deaths,Count(unwitnessed,"death")+" without a killer",guess,"How they fell is not recorded, so a common fall is used.");
  yield return pack.Deaths is not null?new(Deaths,"death animations",exact):match.Deaths.Count==0&&NothingHappened(pack,"deaths")?new(Deaths,"none in this match",exact):new(Deaths,"death animations",guess,"Not recorded, so a common fall is used.");
  yield return pack.DroppedWeapons is not null?new(Dropped,"dropped guns",exact):NothingHappened(pack,"dropped_weapons")?new(Dropped,"none in this match",exact):new(Dropped,"dropped guns",missing);
  if(pack.Blinds is null&&NothingHappened(pack,"blinds"))yield return new(Blinds,"none in this match",exact);
  else if(pack.Blinds is null||blinds.Problem is not null)yield return new(Blinds,"flashes",missing,blinds.Problem??"");
  else
  {
   var flashes=blinds.Rows.Count(b=>b.Kind==BlindKind.Flash);var near=blinds.Rows.Count-flashes;
   yield return new(Blinds,Count(flashes,"flash","flashes")+", "+Count(near,"nearsight"),guess,"Who, when and how long are recorded; the look follows the game's own effect settings.");
  }
  if(pack.MapObjects is null&&NothingHappened(pack,"map_objects"))yield return new(Orbs,"none in this match",exact);
  else if(pack.MapObjects is null||objects.Problem is not null)
  {
   yield return new(Orbs,"ultimate orbs",missing,objects.Problem??"");
   if(assets.Placed.Count>0)yield return new(Walls,"breaking walls",missing,"Shown whole the whole match.");
  }
  else
  {
   var without=objects.Unprepared(assets,drawn);var unread=assets.NotRead.Count(n=>objects.Rows.All(o=>o.Name!=n));
   foreach(var (kind,name,one,many) in new[]{(MapObjectKind.Orb,Orbs,"ultimate orb","ultimate orbs"),(MapObjectKind.Wall,Walls,"breakable wall","breakable walls"),(MapObjectKind.Door,Doors,"moving door","moving doors")})
   {
    var hidden=kind==MapObjectKind.Door?unread:0;var all=objects.Rows.Count(o=>o.Kind==kind&&!o.OfTheMap)+hidden;var gone=without.GetValueOrDefault(kind)+hidden;
    if(gone>0)yield return new(name,Count(gone,one,many),missing,hidden>0?"Open or closed is not read from the replay yet, so they are left out.":objects.Rows.Any(o=>o.Kind==kind&&assets.NotRead.Contains(o.Name))?"When one breaks is recorded, but not when one is closed, so it is left out.":"The times are recorded, but the look is not prepared.");
    if(all>gone)yield return new(name,Count(all-gone,one,many),kind==MapObjectKind.Orb?guess:exact,kind==MapObjectKind.Orb?"Recorded places and times; the glow is redrawn by this app.":"");
   }
  }
  foreach(var row in ForOtherSounds(pack,null))yield return row;
 }
 // What the preparation left out of this match, and the deaths whose killer it could not find, in one short line.
 internal static IEnumerable<MatchGap> ForRecorded(MatchData match)
 {
  const string text="positions, aim, shots and kills";var left=match.LeftOut;var alone=match.Deaths.Count(d=>d.Killer<0);
  string[] kinds=[..new[]{(N:left.Kills,One:"kill"),(N:left.Deaths,One:"death"),(N:left.Shots,One:"shot"),(N:left.Hits,One:"hit"),(N:left.Ultimates,One:"ultimate"),(N:left.Plants,One:"spike plant"),(N:left.Defuses,One:"spike defuse")}.Where(k=>k.N>0).Select(k=>Count(k.N,k.One))];
  string[] notes=[..new[]{alone>0?Count(alone,"death")+" without a known killer.":"",kinds.Length>0?"Left out: "+string.Join(", ",kinds)+".":""}.Where(n=>n.Length>0)];
  yield return notes.Length==0?new(Movement,text,GapMark.Exact):new(Movement,text,GapMark.BestGuess,string.Join(" ",notes));
  if(left.Agents.Count==0)yield break;var names=string.Join(", ",left.Agents.Where(a=>a.Length>0).Select(AgentDisplayNames.Name));
  yield return new(Movement,Count(left.Agents.Count,"player"),GapMark.Missing,(names.Length>0?names+": ":"")+"no movement was recorded.");
 }
 // Fire, slowing ground and wire. found: null when the prepared match does not say which ground it was.
 internal static IEnumerable<MatchGap> ForGround(GroundPatches? found)
 {
  if(found is null){yield return new(Abilities,"fire and slow on the ground",GapMark.Missing,"Which ground it was is not in this prepared match. Prepare the match again.");yield break;}
  static bool Ice(GroundPatch p)=>p.ClassPath.Contains("/Thorne/",StringComparison.OrdinalIgnoreCase);
  if(found.Rows.Any(p=>!Ice(p)))yield return new(Abilities,"fire and slow on the ground",GapMark.BestGuess,"Which ground it was and when is recorded; the look is the game's own.");
  if(found.Rows.Any(Ice))yield return new(Abilities,"Sage's ice on the ground",GapMark.BestGuess,"Recorded slow field cells with crystalline ground overlay and native particles.");
 }
 // Phoenix's fire, Viper's screen and Harbor's water. found: null when the prepared match does not say where they stood.
 internal static MatchGap? ForWalls(RecordedWalls? found)=>found is null?new(Abilities,"long walls",GapMark.Missing,"Where they stood is not in this prepared match. Prepare the match again."):
  found.Problem is { } why?new(Abilities,"long walls",GapMark.Missing,why):found.Rows.Count==0?null:new(Abilities,"long walls",GapMark.BestGuess,"Where they stood and when is recorded; how they open and close is close to the game, not exact.");
 // without: the agents of the match whose ability effects are not prepared.
 internal static IEnumerable<MatchGap> ForAbilities(bool recorded,bool effects,IReadOnlyCollection<string> without)
 {
  if(!recorded||!effects){yield return new(Abilities,recorded?"ability effects":"abilities",GapMark.Missing);yield break;}
  yield return new(Abilities,"abilities",GapMark.BestGuess,"Recorded times and places with the game's own effects, redrawn by this app.");
  if(without.Count>0)yield return new(Abilities,"abilities of "+Count(without.Count,"agent"),GapMark.Missing,string.Join(", ",without.Select(AgentDisplayNames.Name))+": their effects are not prepared.");
 }
 // The recorded gun skins as they are shown here, plain guns left out. buddies: how many different ones hung on the guns; hung: how many of them are prepared.
 internal static IEnumerable<MatchGap> ForSkins(IReadOnlyCollection<ShownSkin> worn,int buddies,int hung)
 {
  int Of(params SkinMatch[] kinds)=>worn.Count(s=>kinds.Contains(s.Match));int exact=Of(SkinMatch.Exact),near=Of(SkinMatch.StandardColours,SkinMatch.OtherColours,SkinMatch.OtherLevel),knives=Of(SkinMatch.DefaultKnife),gone=Of(SkinMatch.Missing);
  if(exact+near+knives+gone+buddies==0){yield return new(Skins,"none in this match",GapMark.Exact);yield break;}
  if(exact>0)yield return new(Skins,Count(exact,"skin"),GapMark.BestGuess,"Meshes and textures of the skin; some moving glows and glass are left out.");
  if(near>0)yield return new(Skins,Count(near,"skin")+" in another version",GapMark.BestGuess,"Shown in other colours or at another level of the same skin.");
  if(hung>0)yield return new(Skins,Count(hung,"gun buddy","gun buddies"),GapMark.BestGuess,"The recorded buddies; they sway with the weapon and recorded movement.");
  if(gone>0)yield return new(Skins,Count(gone,"skin"),GapMark.Missing,"Shown with the gun's default look.");
  if(knives>0)yield return new(Skins,Count(knives,"knife","knives")+" in first person",GapMark.Missing,"The animations are not prepared, so the hands hold the default knife.");
  if(buddies>hung)yield return new(Skins,Count(buddies-hung,"gun buddy","gun buddies"),GapMark.Missing,"Not prepared, so the guns are shown without them.");
 }
 static MatchGap[] ForWorn(ReplayPack pack)
 {
  if(pack.Cosmetics is null)return [];
  try
  {
   var recorded=CosmeticData.LoadBundled();var buddies=recorded.BuddiesByFirstUse();var rigs=PovRigAnimation.Available?PovRigAnimation.LoadBundled():null;
   ShownSkin Now(CosmeticAssetTuple skin)
   {
    if(rigs is null)return new(null,PreparedCosmetics.IsPlainGun(skin)?SkinMatch.PlainGun:SkinMatch.Missing);
    var here=rigs.HasCosmetic(skin.Key);var now=rigs.Shown(skin);return here&&now.Match==SkinMatch.Missing?SkinChoice.Itself(skin):now;
   }
   return [..ForSkins([..recorded.TuplesByFirstUse().Select(Now)],buddies.Count,buddies.Count(b=>PreparedCosmetics.Buddy(b.Charm,b.Level) is not null))];
  }
  catch(Exception e)when(LayerRows.Unreadable(e)){return [new(Skins,"gun skins",GapMark.Missing,"What was recorded about them cannot be read.")];}
 }
 // Gun shots, reloads and footsteps come from the sounds prepared on this PC. text null = the replay holds no shots to play.
 internal static IEnumerable<MatchGap> ForGuns(GunSoundCoverage? guns,string? text)
 {
  if(text is null)yield break;
  if(guns is null||guns.Shots>0&&guns.Sounded==0){yield return new(GunSounds,"gun sounds",GapMark.Missing,text);yield break;}
  yield return new(GunSounds,"gun sounds",GapMark.BestGuess,"The game's own sounds at the recorded times.\n"+text);
  if(guns.Missing.Count>0)yield return new(GunSounds,"sounds of "+Count(guns.Missing.Count,"gun"),GapMark.Missing,string.Join(", ",guns.Missing.Select(g=>g.Gun)));
  if(guns.Borrowed>0)yield return new(SkinSounds,"own sound of "+Count(guns.Borrowed,"skin shot"),GapMark.Missing,"The plain gun is heard instead.");
 }
 // The sounds that recorded effects name themselves: abilities, the spike, knives, orbs.
 internal static IEnumerable<MatchGap> ForEffectSounds(NativeReplayAudioSession? session)=>session is null?[]:ForEffectSounds(session.FamilyCount(AudioFamily.Effects),session.UnheardEffects);
 internal static IEnumerable<MatchGap> ForEffectSounds(int heard,IReadOnlyList<(string Effect,int Count,string Reason)> unheard)
 {
  if(heard>0)yield return new(EffectSounds,"ability and spike sounds",GapMark.BestGuess,"The sounds the recorded effects name, at their recorded times. Loudness, reach and the choice between similar clips are a best guess.");
  if(unheard.Count==0)yield break;if(heard==0){yield return new(EffectSounds,"ability and spike sounds",GapMark.Missing,unheard[0].Reason+" Prepare the sounds again.");yield break;}
  const int most=12;yield return new(EffectSounds,"sounds of "+Count(unheard.Count,"effect"),GapMark.Missing,string.Join("\n",unheard.Take(most).Select(u=>$"{u.Effect[(u.Effect.LastIndexOf('/')+1)..]}: {u.Reason}"))+(unheard.Count>most?$"\nand {unheard.Count-most} more":""));
 }
 internal const string NoVoices="This match was read before voice lines were. Import its file again.";
 // Voices, the announcer, the beeps of the spike and the sounds of kills.
 internal static IEnumerable<MatchGap> ForOtherSounds(ReplayPack pack,NativeReplayAudioSession? session)=>ForOtherSounds(pack.NativeAudio is not null||pack.VoiceLines is not null||NothingHappened(pack,"voice_lines"),
  pack.NativeAudio is not null||session is {} s&&s.VoiceEventCount+s.FamilyCount(AudioFamily.Announcer)>0,session?.UnheardLines??[],session?.NotFound??[]);
 internal static IEnumerable<MatchGap> ForOtherSounds(bool read,bool heard,IReadOnlyList<(string Line,int Count,string Reason)> unheard,IReadOnlyList<(string Part,string Reason)> notFound)
 {
  if(heard)yield return new(Sounds,"voices",GapMark.BestGuess,"The game's own voice lines at their recorded times, for those who heard them. Which of several takes is heard is a guess.");
  var gone=new List<string>();var why=new List<string>();if(!read){gone.Add("voices and announcer");why.Add(NoVoices);}
  if(unheard.Count>0){gone.Add(Count(unheard.Count,"voice line"));why.AddRange(unheard.GroupBy(u=>u.Reason).OrderByDescending(g=>g.Count()).Take(3).Select(g=>Count(g.Count(),"voice line")+": "+g.Key));}
  foreach(var (part,reason) in notFound){gone.Add(part);why.Add(part+": "+reason);}
  const int most=4;if(gone.Count>0)yield return new(Sounds,string.Join(", ",gone.Take(most))+(gone.Count>most?$" and {gone.Count-most} more":""),GapMark.Missing,string.Join("\n",why.Take(12)));
 }
 // problem null = it is drawn.
 internal static MatchGap ForSpike(string? problem)=>problem is null?new(Spike,"spike",GapMark.BestGuess,"Who carries it, where it lies and its times are recorded; the look is the game's own model."):new(Spike,"spike",GapMark.Missing,problem);
 // Guns newer than this app are drawn as the usual gun of their kind. standIns: name to weapon code, of every match opened so far.
 internal static IEnumerable<MatchGap> ForNewGuns(IEnumerable<string> held,IReadOnlyDictionary<string,string> standIns)
 {
  var guns=held.Where(standIns.ContainsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name=>$"{name}: shown as the {CinematicSkins.WeaponName(standIns[name])}").ToArray();
  if(guns.Length>0)yield return new(Skins,Count(guns.Length,"new gun"),GapMark.Missing,string.Join(", ",guns)+".");
 }
 // First-person hands of the recorded abilities, by agent and class. shown: true = drawn, false = the set could not make them or the thing in
 // them, null = nothing to say (the game has none for this class, or the whole agent is not prepared, which has its own row).
 internal static IEnumerable<MatchGap> ForHands(IEnumerable<(string Agent,string Class)> held,Func<string,bool?> shown,string? problem)
 {
  var all=held.Distinct().Select(h=>(h.Agent,h.Class,Shown:shown(h.Class))).ToArray();var gone=all.Where(h=>h.Shown==false).ToArray();
  if(all.Any(h=>h.Shown==true))yield return new(Abilities,"ability hands",GapMark.BestGuess,"In first person: the game's own hands and animations, chosen by what the player does.");
  if(gone.Length>0)yield return new(Abilities,"hands of "+Count(gone.Select(h=>h.Class).Distinct(StringComparer.Ordinal).Count(),"ability","abilities"),GapMark.Missing,string.Join(", ",gone.Select(h=>AgentDisplayNames.Name(h.Agent)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))+": not shown in first person while the ability is held.");
  if(problem is not null)yield return new(Abilities,(all.Any(h=>h.Shown==true)?"some ":"")+"ability hands",GapMark.Missing,"Their files cannot be read. "+problem);
 }
 // Agents whose ability animations could not be exported: without = their hands, casts and creatures at once, so these are not counted one by one.
 internal static IEnumerable<MatchGap> ForMovements(IReadOnlyCollection<string> without)
 {
  if(without.Count>0)yield return new(Abilities,"ability movements of "+Count(without.Count,"agent"),GapMark.Missing,string.Join(", ",without.Select(AgentDisplayNames.Name).Order(StringComparer.Ordinal))+": could not be prepared, so ability hands, casts and creatures are missing.");
 }
 // The agents of the match a set names under "animations" and that no other set has the hands of.
 internal static string[] WithoutMovements(IEnumerable<string> agents,IEnumerable<EffectSets.LeftOut> left,IEnumerable<string> prepared)
 {
  var failed=left.Where(l=>l.Class=="animations").Select(l=>l.Agent).ToHashSet(StringComparer.OrdinalIgnoreCase);failed.ExceptWith(prepared);return [..agents.Distinct(StringComparer.OrdinalIgnoreCase).Where(failed.Contains)];
 }
 static IEnumerable<MatchGap> Hands(MatchData match)
 {
  var held=AbilityData.LoadBundled().EquipmentIntervals.Where(e=>e.Player>=0&&e.Player<match.Players.Count).Select(e=>(match.Players[e.Player].AgentCodename,e.ClassName));
  var library=AbilityViewmodels.Enabled?AbilityViewmodels.Load():null;var empty=PovRigAnimation.Available?PovRigAnimation.LoadBundled().Itemless:null;var sets=EffectSets.Current.Left;var left=sets.Select(l=>l.Class).ToHashSet(StringComparer.Ordinal);
  var still=WithoutMovements(match.Players.Select(p=>p.AgentCodename),sets,library?.Abilities.Values.Select(a=>a.Agent)??[]);
  return ForMovements(still).Concat(ForHands(held.Where(h=>!still.Contains(h.AgentCodename)),name=>library is not null&&library.Abilities.TryGetValue(name,out var ability)?empty?.Contains(ability.Library)!=true:left.Contains(name)?(bool?)false:null,AbilityViewmodels.Enabled&&AbilityViewmodels.Available?AbilityViewmodels.LoadFailure:null));
 }
 // Recorded creatures whose bodies are left out because their movements could not be prepared, by class.
 internal static IEnumerable<MatchGap> ForCreatures(IEnumerable<string> classes)
 {
  var names=classes.Distinct(StringComparer.Ordinal).Select(c=>$"{AgentDisplayNames.Name(EffectSets.CodeOf(c)??"")} ({EffectCoverage.ShortName(c)})").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
  if(names.Length>0)yield return new(Abilities,Count(names.Length,"creature"),GapMark.Missing,string.Join(", ",names)+": not shown, because the movements could not be prepared.");
 }
 static IEnumerable<MatchGap> Creatures()
 {
  var vfx=NativeVfx.LoadBundled();var sets=EffectSets.Current;return ForCreatures(AbilityData.LoadBundled().PresentationWorldObjects.Where(o=>NativeVfxScene.LeavesBodyOut(vfx,o,sets)).Select(o=>o.ClassPath));
 }
 // Moving scenery far outside a map, such as a storm. The map preparation lists it with its materials, but how a material mixes its noise
 // pictures is not in those files. What the map's effect surfaces draw of it is not missing.
 internal static IEnumerable<MatchGap> ForBackdrop(MapPack map)
 {
  if(BackdropPieces(map.Root)-MapSurfaces.Vistas(map) is >0 and var left)yield return new(Map,"distant moving scenery",GapMark.Missing,Count(left,"piece")+" far outside the map, such as storm clouds or fog, not shown: how their moving materials are put together is not in the exported files.");
 }
 static int BackdropPieces(string? root)
 {
  if(root is null)return 0;var file=System.IO.Path.Combine(root,"mapkit-evidence","backdrop","backdrop-evidence.json");
  try
  {
   if(!System.IO.File.Exists(file))return 0;using var read=System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
   return read.RootElement.GetProperty("elements").EnumerateObject().Where(e=>e.Value.GetProperty("kind").GetString()=="vista").Sum(e=>e.Value.GetProperty("placement_count").GetInt32());
  }
  catch(Exception e)when(LayerRows.Unreadable(e)){return 0;}
 }
 // Effects the game shows on the screen of the player who has them (a rewind, a boost, being caught), by container and how often they were recorded.
 internal static IEnumerable<MatchGap> ForScreens(IReadOnlyDictionary<string,int> left)
 {
  if(left.Count==0)yield break;var names=left.Keys.GroupBy(c=>EffectSets.CodeOf(c)??"").Select(g=>g.Key.Length==0||g.Key.StartsWith('_')?"shared":AgentDisplayNames.Name(g.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
  yield return new(Abilities,"effects on the player's own screen",GapMark.Missing,string.Join(", ",names)+": what these abilities put around the view in first person cannot be redrawn by this app, so at most small sparks are shown.");
 }
 // The replay also records when each effect on a thrown or placed thing began and ended; so far those follow the thing itself.
 internal static IEnumerable<MatchGap> ForEffectTimes(PackLayer? recorded)
 {
  if(recorded is not null&&new[]{"one_shots","continuous","projectile_stops"}.Sum(name=>recorded.Count(name,0))>0)
   yield return new(Abilities,"effect times",GapMark.BestGuess,"Effects on thrown and placed things follow when the thing appears and ends. Their own recorded times are not used yet.");
 }
 static IEnumerable<MatchGap> SpikeHands()
 {
  if(PovRigAnimation.Available&&SpikeData.LoadBundled().Any&&SpikeLibrary.Load() is { } spike&&spike.FirstPerson.Values.Any(h=>h.Rig is { } rig&&PovRigAnimation.LoadBundled().Itemless.Contains(rig)))
   yield return new(Spike,"spike in the hands",GapMark.Missing,"Its model cannot be read, so no hands are shown in first person while it is held.");
 }
 // The rows about what players hold and send out. A part that cannot be read does not take the others' rows away.
 static MatchGap[] WithHeld(MatchGap[] found,MatchData match,ReplayPack pack)
 {
  var all=found.ToList();void Try(Func<IEnumerable<MatchGap>> rows){try{all.AddRange(rows().ToArray());}catch(Exception e)when(LayerRows.Unreadable(e)){}}
  Try(()=>ForNewGuns(match.EquipmentNames,GeneralPovWeapon.StandInGuns));
  if(NativeVfx.Available&&AbilityData.Available){Try(()=>Hands(match));Try(Creatures);Try(()=>ForScreens(NativeVfxScene.ScreenEffectsLeftOut(NativeVfx.LoadBundled(),NativeVfx.LoadBundled().RecordedEffects)));Try(()=>ForEffectTimes(pack.WorldEffects));}
  Try(SpikeHands);Try(()=>Chamber(match));
  string? aim=null;var pictures=false;try{aim=PresentationBindings.AimNote();pictures=PovRigAnimation.LoadBundled().HasScopePictures;}catch(Exception e)when(LayerRows.Unreadable(e)){}
  return [..WithAim(all,aim,pictures)];
 }
 // What aiming shows. note: why the zoom itself is a best guess; null where the replay holds the lens. pictures: the prepared guns bring their scope pictures.
 internal static IEnumerable<MatchGap> WithAim(IEnumerable<MatchGap> all,string? note,bool pictures=false)
 {
  var look="A gun's sight sits on the crosshair. "+(pictures?"Through a scope the view shows the gun's own scope picture, without its skin; how large it is in the view is a best guess.":"Through a scope the view is a plain dark ring with a dot, not the game's own picture.");
  foreach(var r in all)
  {
   if(r is not{Kind:Sights,Mark:GapMark.Exact}){yield return r;continue;}
   if(note is not null){yield return r with{Mark=GapMark.BestGuess,Note=note+" "+look};continue;}
   yield return r;yield return new(Sights,"sights and scopes",GapMark.BestGuess,look);
  }
 }
 // Chamber's own guns count as guns in the replay, but their models come with his abilities. shown: the gun can be drawn here.
 internal static IEnumerable<MatchGap> ForChamber(IEnumerable<string> held,Func<string,bool> shown)
 {
  var gone=held.Distinct(StringComparer.Ordinal).Where(gun=>!shown(gun)).Select(CinematicSkins.WeaponName).Order(StringComparer.Ordinal).ToArray();
  if(gone.Length>0)yield return new(Abilities,"Chamber's "+string.Join(" and ",gone),GapMark.Missing,"Not prepared, so he is shown without a gun while he holds "+(gone.Length==1?"it.":"them."));
 }
 static IEnumerable<MatchGap> Chamber(MatchData match)
 {
  if(!RecordedWeaponState.Available)return [];var library=AbilityViewmodels.Enabled&&AbilityData.Available?AbilityViewmodels.Load():null;var empty=PovRigAnimation.Available?PovRigAnimation.LoadBundled().Itemless:null;
  return ForChamber(HavenChamber.Held(match,RecordedWeaponState.LoadBundled()),gun=>library is not null&&empty is not null&&library.Abilities.TryGetValue(gun,out var ability)&&!empty.Contains(ability.Library));
 }
 // What Iso leaves in the world, by the kinds of his objects recorded in this match and the ones among them that cannot be drawn.
 internal static IEnumerable<MatchGap> ForIso(IReadOnlyCollection<string> recorded,IReadOnlyCollection<string> without)
 {
  string Names(bool absent)=>string.Join(", ",new[]{("iso_arena","arena"),("iso_cover","arena walls"),("iso_shield","shield"),("iso_orb","orb")}.Where(k=>recorded.Contains(k.Item1)&&without.Contains(k.Item1)==absent).Select(k=>k.Item2));
  if(Names(false) is {Length:>0} shown)yield return new(Iso,"Iso's "+shown,GapMark.BestGuess,"Recorded places and times; the materials are simplified and stand still.");
  if(Names(true) is {Length:>0} gone)yield return new(Iso,"Iso's "+gone,GapMark.Missing,"Not among the prepared effects.");
 }
 // What recorded shots do to the walls. prepared: the game's own hit effects are there; map: the real map is.
 internal static IEnumerable<MatchGap> ForWallHits(bool prepared,bool map,bool marks=false)
 {
  if(!prepared||!map){yield return new(WallHits,"hits and bullet holes on walls",GapMark.Missing,prepared?"The real map is needed for them.":"Not among the prepared effects.");yield break;}
  yield return new(WallHits,"hits on walls",GapMark.BestGuess,"The game's own dust and sparks where a recorded shot meets the map. The kind of wall is guessed.");
  yield return marks?new(WallHits,"bullet holes",GapMark.BestGuess,"The game's own marks where a recorded shot meets the map; scratched bright paint is left out."):new(WallHits,"bullet holes",GapMark.Missing,"Not among the prepared effects.");
 }
 // The rows about things abilities and shots leave in the world. The prepared effects are read for them, so they come a moment later.
 static void AddWorldEffects(long opened)
 {
  var found=new List<MatchGap>();
  try
  {
   if(AbilityData.Available&&AbilityData.LoadBundled().WorldObjects.Where(NativeVfxScene.IsoKind).Select(o=>o.Kind).ToHashSet() is {Count:>0} iso)
    found.AddRange(ForIso(iso,EffectCoverage.Current() is { } report?report.Left.Select(m=>m.Kind).Where(iso.Contains).ToHashSet():AbilityPresentation.IsoAssets?new HashSet<string>():iso));
  }
  catch(Exception e)when(LayerRows.Unreadable(e)){}
  try{if(ShotEvents.Available&&ShotEvents.LoadBundled().All.Count>0)found.AddRange(ForWallHits(WallImpacts.Current is not null,ReplayPacks.MapFor(ReplayPacks.Active) is {Placeholder:false},WallImpacts.Current?.MarksMs>0));}
  catch(Exception e)when(LayerRows.Unreadable(e)){}
  lock(gate){Own();if(version!=opened)return;rows.RemoveAll(r=>r.Kind is Iso or WallHits);rows.AddRange(found);}
  Changed?.Invoke();
 }
 // Rows for one kind the open match alone can tell, in place of what was said before.
 internal static void Set(string kind,IEnumerable<MatchGap> now){Clear(kind);foreach(var r in now)Add(r.Kind,r.Text,r.Mark,r.Note);}
 // Fills the rows of the open match. Rows other parts added for kinds not listed here stay.
 internal static void Collect(MatchData match)
 {
  var (pack,opened)=ReplayPacks.ActiveSelection;var map=ReplayPacks.MapFor(pack);
  MatchGap[] found=[..For(pack,map,match,0,0,NativeVfx.Available,PlayerBlinds.LoadBundled(),MatchMapObjects.LoadBundled(),MapObjectAssets.LoadFor(map),NativeVfxScene.DrawsMapObject,NativeVfx.Available?EffectSets.Current.Without:null),..ForWorn(pack)];
  if(!SpikeLibrary.Off&&(SpikeData.LoadBundled().Any||SpikeData.Problem is not null))found=[..found,ForSpike(SpikePresentation.Note())];
  found=WithHeld(found,match,pack);
  lock(gate){Own();if(version!=opened)return;foreach(var kind in found.Select(r=>r.Kind).Distinct())rows.RemoveAll(r=>r.Kind==kind);rows.AddRange(found);}
  Changed?.Invoke();_=Task.Run(()=>AddWorldEffects(opened));
 }
}
