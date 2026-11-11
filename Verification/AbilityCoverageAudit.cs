using System.Text;
using System.Text.Json;
namespace ValorantMvm;

// --audit-abilities <replay.vrf> <new.json> (CPU): what a replay records of its agents' abilities and what this build draws of it.
// For every agent on the roster it lists the abilities held (first-person hands and third-person hold), the world actors spawned
// (projectiles, placed objects, ability pawns) and the recorded effect plays (casts, buffs, owner effects). Each world class and each
// effect is sampled at real replay times through the same effect passes the renderers use, so "drawn" means a part with that source
// came out for this replay, with its patch gates, pinned packs and dedicated routes applied. A class in the shared bundle also gets the
// static per-component status of NativeVfxAudit.Classify. It reports coverage; it does not judge how close a drawn effect is to the game.
// A text summary is written next to the JSON (<new>.txt).
static class AbilityCoverageAudit
{
 sealed record WorldRow(string Agent,string Class,string Kind,int Instances,int Samples,int DrawnSamples,string[] PartKinds,bool InSharedBundle,bool AdmittedOnThisBuild,string? StaticStatus,string[] NotDrawn);
 sealed record HeldRow(string Agent,string Class,int Uses,int[] Players,string FirstPerson,string ThirdPerson);
 sealed record EffectRow(string Agent,string Effect,int Plays,int Samples,int DrawnSamples,bool ThirdPersonMontage,bool FirstPersonMontage,string? Omitted);
 static string Leaf(string path)=>path.Split('/')[^1].Split('.')[0];
 // A part's source names the class or effect: by its full path, or by its name as a whole word (GameObject_Thumper_Concuss is not
 // GameObject_Thumper_ConcussPulse).
 static bool Names(string source,string path)
 {
  if(source.Contains(path,StringComparison.Ordinal))return true;var leaf=Leaf(path);
  for(var at=source.IndexOf(leaf,StringComparison.Ordinal);at>=0;at=source.IndexOf(leaf,at+1,StringComparison.Ordinal))
  {var end=at+leaf.Length;if((at==0||!(char.IsLetterOrDigit(source[at-1])||source[at-1]=='_'))&&(end==source.Length||!(char.IsLetterOrDigit(source[end])||source[end]=='_')))return true;}
  return false;
 }
 static string AgentOf(string path)=>path.Contains("/Characters/",StringComparison.Ordinal)?path.Split("/Characters/")[1].Split('/')[0]:"";
 internal static void Write(string replay,string file)
 {
  if(File.Exists(file))throw new IOException("Audit output must be new.");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");
  var clip=ReplayClip.MatchOnly(map,replay);var match=MatchData.LoadBundled();var notes=new List<string>();
  if(!AbilityData.Available){File.WriteAllText(file,JsonSerializer.Serialize(new{Replay=pack.Build,Passed=false,Reason="This replay has no recorded ability data."}));return;}
  var data=AbilityData.LoadBundled();var vfx=NativeVfx.BundleAvailable?NativeVfx.LoadBundled():null;
  var codenames=match.Players.Select(p=>p.AgentCodename).Distinct().Order(StringComparer.Ordinal).ToArray();string Name(string code)=>AgentDisplayNames.Name(code);
  // ---- world actors
  Dictionary<string,NativeVfxAudit.ClassStatus> statics=new(StringComparer.Ordinal);
  if(vfx is not null)try{foreach(var c in NativeVfxAudit.Classify(vfx,data,true))statics[c.ClassPath]=c;}catch(Exception e){notes.Add("Static class audit failed: "+e.Message);}
  AbilityPresentation? dedicated=null;try{dedicated=AbilityPresentation.LoadBundled();}catch(Exception e){notes.Add("Dedicated ability presentation unavailable: "+e.Message);}
  (int Count,string[] Kinds) Sample(long t,string needle,int guid=-1)
  {
   try
   {
    var frame=clip.SeekWorld(t);var parts=NativeVfxScene.RasterWorld(frame).Where(p=>Names(p.Source,needle)).ToArray();var kinds=parts.Select(p=>p.Kind).Distinct().ToList();var n=parts.Length;
    if(guid>0&&dedicated is not null){var own=dedicated.Sample(frame).Where(i=>i.Guid==guid).ToArray();if(own.Length>0){n+=own.Length;kinds.Add("dedicated:"+own[0].Pose);}}
    return(n,kinds.ToArray());
   }
   catch(Exception e){if(notes.Count<40)notes.Add($"Sampling {needle} at {t}: {e.Message}");return(0,[]);}
  }
  var world=new List<WorldRow>();
  foreach(var g in data.PresentationWorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!o.PresentationAnchorOnly).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
  {
   var instances=g.OrderBy(o=>o.StartMs).ToArray();var picked=instances.Length<=4?instances:[instances[0],instances[instances.Length/3],instances[2*instances.Length/3],instances[^1]];var samples=0;var drawn=0;var kinds=new HashSet<string>(StringComparer.Ordinal);
   foreach(var o in picked)foreach(var f in new[]{.2,.5,.8})
   {
    var life=Math.Max(1,Math.Min(o.EndMsExclusive,match.DurationMs)-o.StartMs);var t=o.StartMs+(long)(life*f);if(t<0||t>match.DurationMs)continue;
    samples++;var (n,k)=Sample(t,g.Key,o.ActorGuid);if(n>0){drawn++;foreach(var x in k)kinds.Add(x);}
   }
   statics.TryGetValue(g.Key,out var s);
   world.Add(new(AgentOf(g.Key),g.Key,instances[0].Kind,instances.Length,samples,drawn,[..kinds.Order(StringComparer.Ordinal)],vfx?.ActorFor(g.Key) is not null,vfx is not null&&NativeVfx.IsClassPatchCompatible(g.Key),s?.Status,s?.NotDrawn??[]));
  }
  // ---- held abilities
  AbilityViewmodels.Data? pov=null;try{pov=AbilityViewmodels.Load();}catch(Exception e){notes.Add("First-person ability library: "+e.Message);}
  ThirdPersonAbilityAnimations.Data? tp=null;try{tp=ThirdPersonAbilityAnimations.Load();}catch(Exception e){notes.Add("Third-person ability animations: "+e.Message);}
  var held=new List<HeldRow>();
  foreach(var g in data.EquipmentIntervals.GroupBy(e=>e.ClassName).OrderBy(g=>g.Key,StringComparer.Ordinal))
  {
   var players=g.Select(e=>e.Player).Distinct().Order().ToArray();var agent=players.Length>0&&players[0]>=0&&players[0]<match.Players.Count?match.Players[players[0]].AgentCodename:"";
   var first=pov is null?"library unavailable":!pov.Abilities.TryGetValue(g.Key,out var a)?"no first-person entry":!AbilityViewmodels.Enabled?"entry present, switched off on this build":$"hands{(a.Rig is null?"":" + held model")}, {a.Slots.Count} base slot(s), {a.Montages.Length} montage(s)";
   var third=tp is null?"library unavailable":tp.Bases.FirstOrDefault(b=>b.EquipmentClass==g.Key) is not { } b?"no third-person hold":!ThirdPersonAbilityAnimations.Enabled?"hold present, switched off on this build":$"hold with {b.Slots.Count} slot(s)";
   held.Add(new(agent,g.Key,g.Count(),players,first,third));
  }
  // ---- recorded effect plays
  var plays=pack.BuiltIn?vfx?.RecordedEffects??[]:RecordedAbilityEffects.ForPresentation();var omissions=new Dictionary<string,string>(StringComparer.Ordinal);
  try{foreach(var o in NativeVfxScene.RecordedKitOmissions)omissions.TryAdd(o.Container,o.Reason);}catch(Exception e){notes.Add("Owner effect catalog: "+e.Message);}
  var effects=new List<EffectRow>();
  foreach(var g in plays.Where(e=>e.Path is {Length:>0}).GroupBy(e=>e.Path!).OrderBy(g=>g.Key,StringComparer.Ordinal))
  {
   var all=g.OrderBy(e=>e.TimeMs).ToArray();var picked=all.Length<=4?all:[all[0],all[all.Length/3],all[2*all.Length/3],all[^1]];var samples=0;var drawn=0;
   foreach(var e in picked)foreach(var d in new long[]{60,250,700})
   {var t=e.TimeMs+d;if(e.StopMs is { } stop&&t>=stop||t>match.DurationMs)continue;samples++;if(Sample(t,g.Key).Count>0)drawn++;}
   var agent=AgentOf(g.Key);if(agent.Length==0&&all[0].Player>=0&&all[0].Player<match.Players.Count)agent=match.Players[all[0].Player].AgentCodename;
   effects.Add(new(agent,g.Key,all.Length,samples,drawn,tp?.ByEffect.ContainsKey(g.Key)==true,pov?.Abilities.Values.Any(a=>a.Montages.Any(m=>m.Fxc==g.Key||Leaf(m.Fxc)==Leaf(g.Key)))==true,omissions.GetValueOrDefault(g.Key)));
  }
  // ---- per agent
  string WorldState(WorldRow r)=>r.Samples==0?"not sampled":r.DrawnSamples==0?"NOT DRAWN":r.DrawnSamples<r.Samples?"drawn in part of its life":"drawn";
  var agents=codenames.Concat(world.Select(w=>w.Agent)).Concat(effects.Select(e=>e.Agent)).Where(a=>a.Length>0).Distinct().Order(StringComparer.Ordinal).Select(code=>new
  {
   Agent=code,Name=Name(code),OnRoster=codenames.Contains(code),Players=match.Players.Where(p=>p.AgentCodename==code).Select(p=>p.Label).ToArray(),
   Held=held.Where(h=>h.Agent==code).ToArray(),World=world.Where(w=>w.Agent==code).ToArray(),Effects=effects.Where(e=>e.Agent==code).ToArray()
  }).ToArray();
  var totals=new
  {
   WorldClasses=world.Count,WorldDrawn=world.Count(w=>w.DrawnSamples>0),WorldNotDrawn=world.Count(w=>w.Samples>0&&w.DrawnSamples==0),WorldInstances=world.Sum(w=>w.Instances),WorldInstancesOfUndrawnClasses=world.Where(w=>w.Samples>0&&w.DrawnSamples==0).Sum(w=>w.Instances),
   HeldClasses=held.Count,HeldWithHands=held.Count(h=>h.FirstPerson.StartsWith("hands",StringComparison.Ordinal)),HeldWithThirdPersonHold=held.Count(h=>h.ThirdPerson.StartsWith("hold with",StringComparison.Ordinal)),
   EffectClasses=effects.Count,EffectsDrawn=effects.Count(e=>e.DrawnSamples>0),EffectsWithThirdPersonMontage=effects.Count(e=>e.ThirdPersonMontage),EffectsWithFirstPersonMontage=effects.Count(e=>e.FirstPersonMontage),EffectPlays=effects.Sum(e=>e.Plays)
  };
  var gates=new{Build=pack.Build,Map=map.Codename,SharedBundle=vfx is not null,WholeBundleAdmitted=NativeVfx.Available,ScopedClaim=NativeVfx.ScopedClaimActive,FirstPersonAbilities=AbilityViewmodels.Enabled,ThirdPersonAbilityAnimations=ThirdPersonAbilityAnimations.Enabled};
  File.WriteAllText(file,JsonSerializer.Serialize(new{Gates=gates,Totals=totals,Agents=agents,Notes=notes,Scope="Drawn = a part with that class or effect as its source came out of the raster world effect pass (shared bundle, scoped claims and pinned per-build packs) or the dedicated ability presentation at sampled replay times. First-person effect parts and sounds are not sampled. Coverage only: no claim about how close a drawn effect is to the game."},new JsonSerializerOptions{WriteIndented=true}));
  var text=new StringBuilder();text.AppendLine($"{pack.Build} on {map.Codename}: bundle admitted whole={gates.WholeBundleAdmitted}, scoped claim={gates.ScopedClaim}, first-person abilities={gates.FirstPersonAbilities}, third-person ability animations={gates.ThirdPersonAbilityAnimations}");
  text.AppendLine($"world classes {totals.WorldDrawn}/{totals.WorldClasses} drawn ({totals.WorldInstancesOfUndrawnClasses} of {totals.WorldInstances} instances belong to undrawn classes); held {totals.HeldWithHands}/{totals.HeldClasses} with hands, {totals.HeldWithThirdPersonHold}/{totals.HeldClasses} with a third-person hold; effects {totals.EffectsDrawn}/{totals.EffectClasses} drawn, {totals.EffectsWithThirdPersonMontage} with a third-person montage");
  foreach(var a in agents)
  {
   text.AppendLine();text.AppendLine($"== {a.Name} ({a.Agent}){(a.OnRoster?"":" [not on the roster]")} {string.Join(", ",a.Players)}");
   foreach(var h in a.Held)text.AppendLine($"  held   {h.Class} x{h.Uses}: 1P {h.FirstPerson}; 3P {h.ThirdPerson}");
   foreach(var w in a.World)text.AppendLine($"  world  {Leaf(w.Class)} [{w.Kind}] x{w.Instances}: {WorldState(w)} {w.DrawnSamples}/{w.Samples}{(w.StaticStatus is null?"":" · static "+w.StaticStatus)}{(w.InSharedBundle?"":" · not in the shared bundle")}{(w.AdmittedOnThisBuild?"":" · not admitted on this build")}{(w.DrawnSamples==0&&w.NotDrawn.Length>0?" · "+w.NotDrawn[0]:"")}");
   foreach(var e in a.Effects)text.AppendLine($"  effect {Leaf(e.Effect)} x{e.Plays}: {(e.Samples==0?"not sampled":e.DrawnSamples>0?"drawn":"no world part")} {e.DrawnSamples}/{e.Samples}{(e.ThirdPersonMontage?" · 3P montage":"")}{(e.FirstPersonMontage?" · 1P montage":"")}{(e.Omitted is null?"":" · omitted: "+e.Omitted)}");
  }
  File.WriteAllText(Path.ChangeExtension(file,".txt"),text.ToString());
 }
}
