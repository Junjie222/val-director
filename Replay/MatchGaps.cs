namespace ValorantMvm;

// What the open match shows and what it does not: one row per feature, marked exact (recorded, or the game's own file), best guess or
// missing. Any part of the app may add rows for the open replay; a later row of the same kind and mark replaces the earlier one. Missing
// rows make the one line in the Studio and the Render window; the panel "What this match shows" lists all of them.
enum GapMark{Exact,BestGuess,Missing}
// Text is a short name that also reads inside the line ("Haven map", "2 skins"); Note is shown in the panel only.
sealed record MatchGap(string Kind,string Text,GapMark Mark,string Note="");
static class MatchGaps
{
 internal const string Map="Map",Light="Light",Version="Game version",Movement="Players",Teams="Teams",Animation="Animation",Agents="Agents",Skins="Gun skins",Sights="Reload and zoom",Inspections="Inspections",
  Abilities="Abilities",Blinds="Flash and nearsight",Deaths="Deaths",Dropped="Dropped guns",Orbs="Ultimate orbs",Iso="Iso's arena and shield",WallHits="Shots on walls",Walls="Breakable walls",Doors="Moving doors",Spike="Spike",GunSounds="Gun sounds",Sounds="Other sounds";
 static readonly string[] order=[Map,Light,Version,Agents,Skins,GunSounds,Sounds,Spike,Abilities,Iso,Blinds,WallHits,Walls,Doors,Orbs,Dropped,Deaths,Sights,Inspections,Animation,Movement,Teams];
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
  }
  if(!pack.VersionTested)yield return new(Version,"not tested",guess,"This game version was not tested with this app.");
  yield return new(Movement,"positions, aim, shots and kills",exact);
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
  yield return pack.Deaths is not null?new(Deaths,"death animations",exact):NothingHappened(pack,"deaths")?new(Deaths,"none in this match",exact):new(Deaths,"death animations",guess,"Not recorded, so a common fall is used.");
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
   var without=objects.Unprepared(assets,drawn);
   foreach(var (kind,name,one,many) in new[]{(MapObjectKind.Orb,Orbs,"ultimate orb","ultimate orbs"),(MapObjectKind.Wall,Walls,"breakable wall","breakable walls"),(MapObjectKind.Door,Doors,"moving door","moving doors")})
   {
    var all=objects.Rows.Count(o=>o.Kind==kind&&!o.OfTheMap);var gone=without.GetValueOrDefault(kind);
    if(gone>0)yield return new(name,Count(gone,one,many),missing,"The times are recorded, but the look is not prepared.");
    if(all>gone)yield return new(name,Count(all-gone,one,many),kind==MapObjectKind.Orb?guess:exact,kind==MapObjectKind.Orb?"Recorded places and times; the glow is redrawn by this app.":"");
   }
  }
  yield return pack.NativeAudio is null?new(Sounds,"voices and ability sounds",missing):new(Sounds,"voices and ability sounds",guess,"The game's own sound files at their recorded times.");
 }
 // without: the agents of the match whose ability effects are not prepared.
 internal static IEnumerable<MatchGap> ForAbilities(bool recorded,bool effects,IReadOnlyCollection<string> without)
 {
  if(!recorded||!effects){yield return new(Abilities,recorded?"ability effects":"abilities",GapMark.Missing);yield break;}
  yield return new(Abilities,"abilities",GapMark.BestGuess,"Recorded times and places with the game's own effects, redrawn by this app.");
  if(without.Count>0)yield return new(Abilities,"abilities of "+Count(without.Count,"agent"),GapMark.Missing,string.Join(", ",without.Select(AgentDisplayNames.Name))+": their effects are not prepared.");
 }
 // Gun shots, reloads and footsteps come from the sounds prepared on this PC. text null = the replay holds no shots to play.
 internal static IEnumerable<MatchGap> ForGuns(GunSoundCoverage? guns,string? text)
 {
  if(text is null)yield break;
  if(guns is null||guns.Shots>0&&guns.Sounded==0){yield return new(GunSounds,"gun sounds",GapMark.Missing,text);yield break;}
  yield return new(GunSounds,"gun sounds",GapMark.BestGuess,"The game's own sounds at the recorded times.\n"+text);
  if(guns.Missing.Count>0)yield return new(GunSounds,"sounds of "+Count(guns.Missing.Count,"gun"),GapMark.Missing,string.Join(", ",guns.Missing.Select(g=>g.Gun)));
 }
 // problem null = it is drawn.
 internal static MatchGap ForSpike(string? problem)=>problem is null?new(Spike,"spike",GapMark.BestGuess,"Who carries it, where it lies and its times are recorded; the look is the game's own model."):new(Spike,"spike",GapMark.Missing,problem);
 // What Iso leaves in the world, by the kinds of his objects recorded in this match and the ones among them that cannot be drawn.
 internal static IEnumerable<MatchGap> ForIso(IReadOnlyCollection<string> recorded,IReadOnlyCollection<string> without)
 {
  string Names(bool absent)=>string.Join(", ",new[]{("iso_arena","arena"),("iso_cover","arena walls"),("iso_shield","shield"),("iso_orb","orb")}.Where(k=>recorded.Contains(k.Item1)&&without.Contains(k.Item1)==absent).Select(k=>k.Item2));
  if(Names(false) is {Length:>0} shown)yield return new(Iso,"Iso's "+shown,GapMark.BestGuess,"Recorded places and times; the materials are simplified and stand still.");
  if(Names(true) is {Length:>0} gone)yield return new(Iso,"Iso's "+gone,GapMark.Missing,"Not among the prepared effects.");
 }
 // What recorded shots do to the walls. prepared: the game's own hit effects are there; map: the real map is.
 internal static IEnumerable<MatchGap> ForWallHits(bool prepared,bool map)
 {
  if(!prepared||!map){yield return new(WallHits,"hits and bullet holes on walls",GapMark.Missing,prepared?"The real map is needed for them.":"Not among the prepared effects.");yield break;}
  yield return new(WallHits,"hits on walls",GapMark.BestGuess,"The game's own dust and sparks where a recorded shot meets the map. The kind of wall is guessed.");
  yield return new(WallHits,"bullet holes",GapMark.Missing,"This app cannot draw them.");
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
  try{if(ShotEvents.Available&&ShotEvents.LoadBundled().All.Count>0)found.AddRange(ForWallHits(WallImpacts.Current is not null,ReplayPacks.MapFor(ReplayPacks.Active) is {Placeholder:false}));}
  catch(Exception e)when(LayerRows.Unreadable(e)){}
  lock(gate){Own();if(version!=opened)return;rows.RemoveAll(r=>r.Kind is Iso or WallHits);rows.AddRange(found);}
  Changed?.Invoke();
 }
 // Rows for one kind the open match alone can tell, in place of what was said before.
 internal static void Set(string kind,IEnumerable<MatchGap> now){Clear(kind);foreach(var r in now)Add(r.Kind,r.Text,r.Mark,r.Note);}
 // Fills the rows of the open match. Rows other parts added for kinds not listed here stay.
 internal static void Collect(MatchData match)
 {
  var (pack,opened)=ReplayPacks.ActiveSelection;var map=ReplayPacks.MapFor(pack);var skins=0;var plain=0;
  if(CosmeticData.Available)
   try{var keys=CosmeticData.LoadBundled().TupleKeysByFirstUse();skins=keys.Count;plain=PovRigAnimation.Available&&PovRigAnimation.LoadBundled() is { } rigs?keys.Count(k=>!rigs.HasCosmetic(k)):skins;}
   catch(Exception e)when(LayerRows.Unreadable(e)){}
  var found=For(pack,map,match,skins,plain,NativeVfx.Available,PlayerBlinds.LoadBundled(),MatchMapObjects.LoadBundled(),MapObjectAssets.LoadFor(map),NativeVfxScene.DrawsMapObject,NativeVfx.Available?EffectSets.Current.Without:null).ToArray();
  if(!SpikeLibrary.Off&&(SpikeData.LoadBundled().Any||SpikeData.Problem is not null))found=[..found,ForSpike(SpikePresentation.Note())];
  lock(gate){Own();if(version!=opened)return;foreach(var kind in found.Select(r=>r.Kind).Distinct())rows.RemoveAll(r=>r.Kind==kind);rows.AddRange(found);}
  Changed?.Invoke();_=Task.Run(()=>AddWorldEffects(opened));
 }
}
