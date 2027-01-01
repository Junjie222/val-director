namespace ValorantMvm;

// What of a match's recorded ability objects is drawn and what is not, with the reason and the class name, for the replay information, the
// match health check and the coverage report.
static class EffectCoverage
{
 internal const string AgentNotPrepared="agent_not_prepared",LeftOut="left_out",NotInData="not_bundled",NothingToDraw="no_components",NotTranslated="not_translated",NoFlightPath="no_flight_path";// no_components: its class shows nothing by itself
 // Kind of the recorded object, how many of them, why (one of the codes above) and what the set's own list says about the class.
 internal sealed record Missing(string ClassPath,string Agent,string Kind,int Count,string Reason,string? Detail);
 // Plain = the drawn smokes that are only a plain ball, by agent.
 internal sealed record Report(int Actors,int Drawn,IReadOnlyList<Missing> Left,IReadOnlyDictionary<string,int> Plain);
 static readonly ReplayCache<Report> cache=new();
 internal static bool Counts(AbilityData.Object o)=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!o.PresentationAnchorOnly;
 // Of the open match; null when it has no recorded abilities or no effects are prepared for it.
 internal static Report? Current(){if(!AbilityData.Available||!NativeVfx.Available)return null;return cache.Get(_=>Of(NativeVfx.LoadBundled(),AbilityData.LoadBundled(),EffectSets.Current));}
 internal static Report Of(NativeVfx vfx,AbilityData data,EffectSets.Choice sets)
 {
  var actors=0;var drawn=0;var plain=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);var left=new Dictionary<(string Class,string Reason),Missing>();var agents=vfx.ActorPaths.Select(EffectSets.CodeOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
  var listed=new Dictionary<string,string>(StringComparer.Ordinal);foreach(var l in sets.Left)listed.TryAdd(NativeVfx.Package(l.Class)??l.Class,l.Reason);
  foreach(var o in data.PresentationWorldObjects.Where(o=>Counts(o)||NativeVfxScene.IsoKind(o)))
  {
   actors++;if((NativeVfxScene.LeavesBodyOut(vfx,o,sets)?NativeVfxScene.NotAnimated:NativeVfxScene.IsoKind(o)?NativeVfxScene.WhyIsoNotDrawn(vfx,o):NativeVfxScene.WhyNotDrawn(vfx,data,o)) is not { } reason){drawn++;if(NativeVfxScene.ShownPlain(vfx,o)&&EffectSets.CodeOf(o.ClassPath) is { } smoker)plain[smoker]=plain.GetValueOrDefault(smoker)+1;continue;}
   var path=NativeVfx.Package(o.ClassPath)??o.ClassPath;var agent=EffectSets.CodeOf(path)??"";string? detail=null;
   if(reason==NotInData){if(listed.TryGetValue(path,out var why)){reason=LeftOut;detail=why;}else if(agent.Length>0&&!agents.Contains(agent)){reason=AgentNotPrepared;detail=sets.Refused.GetValueOrDefault(agent);}}
   left[(path,reason)]=left.TryGetValue((path,reason),out var m)?m with{Count=m.Count+1}:new(path,agent,o.Kind,1,reason,detail);
  }
  return new(actors,drawn,[..left.Values.OrderBy(m=>m.ClassPath,StringComparer.Ordinal)],plain);
 }
 // The ability's own name by a part of the class name, for the agents where it is known.
 static readonly (string Agent,string Part,string Name)[] abilities=[("Phoenix","FlareCurve","Curveball"),("Phoenix","Molotov","Hot Hands"),("Phoenix","FlameWall","Blaze"),("Thorne","SlowField","Slow Orb"),("Thorne","Wall","Barrier Orb"),("Sarge","Molotov","Incendiary"),
  ("BountyHunter","Trail","terror trail"),("BountyHunter","LoSReveal","Haunt"),("BountyHunter","Divebomb","Haunt"),("BountyHunter","WaveForm","Nightfall"),("BountyHunter","Tether","Seize"),("BountyHunter","WolfHound","Prowler"),("Deadeye","_Slow","Trademark"),("Deadeye","_Trap","Trademark"),
  ("Cable","NetToss","GravNet"),("Cable","RemovableNet","GravNet"),("Cable","SoundSensor","Sonic Sensor"),("Cable","StealthingTrap","Sonic Sensor"),("Cable","FishingHook","Annihilation"),("Vampire","_Heal","Devour"),("Guide","Scout","Trailblazer"),("Guide","HawkFlash","Guiding Light"),
  ("Wraith","GlobalTeleport","From the Shadows"),("Wraith","Teleport","Shrouded Step"),("Wraith","NearsightMissile","Paranoia"),("Sequoia","LineCapture","Kill Contract"),("Sequoia","FragileMissile","Undercut"),("AggroBot","ExplodeyPatch","Mosh Pit"),("Gumshoe","TripWire","Trapwire"),("Gumshoe","Cage","Cyber Cage"),("Gumshoe","Camera","Spycam")];
 // "Curveball" of ".../Projectile_Phoenix_E_FlareCurve_Synced", else the words of the class name: "Force Proxy" of ".../GameObject_X_X_ForceProxyManager".
 internal static string ShortName(string classPath)
 {
  var leaf=classPath.Split('/')[^1];var own=EffectSets.CodeOf(classPath)??"";foreach(var a in abilities)if(a.Agent.Equals(own,StringComparison.OrdinalIgnoreCase)&&leaf.Contains(a.Part,StringComparison.OrdinalIgnoreCase))return a.Name;
  return System.Text.RegularExpressions.Regex.Replace(Words(classPath),"(?<=[a-z])(?=[A-Z])"," ");
 }
 static string Words(string classPath)
 {
  var words=classPath.Split('/')[^1].Split('_').ToList();var agent=EffectSets.CodeOf(classPath)??"";
  words.RemoveAll(w=>w.Length<2||w is "GameObject" or "Projectile" or "Pawn" or "Patch" or "Zone" or "Production" or "ProductionNEW" or "PDS" or "V2"||w.Equals(agent,StringComparison.OrdinalIgnoreCase));return words.Count==0?classPath.Split('/')[^1]:string.Join(' ',words.Select(w=>w.Length>7&&w.EndsWith("Manager",StringComparison.Ordinal)?w[..^7]:w));
 }
 // Plain lines for the user: where the effects come from and what is missing. Empty = everything is drawn from the match's own version.
 internal static IReadOnlyList<string> Notes(string build,EffectSets.Choice sets,Report? report)
 {
  var lines=new List<string>();if(sets.Sources.Count==0){lines.Add("No ability effects are prepared for this match.");return lines;}
  if(sets.NearBuild is { } near)lines.Add($"Ability effects come from game version {EffectSets.VersionName(near)}; this match is {EffectSets.VersionName(build)}.");
  foreach(var (agent,why) in sets.Refused.OrderBy(r=>r.Key,StringComparer.Ordinal))lines.Add($"{Name(agent)}: {why}.");
  if(report is null)return lines;
  var absent=report.Left.Where(m=>m.Reason==AgentNotPrepared&&!sets.Refused.ContainsKey(m.Agent)).Select(m=>Name(m.Agent)).Distinct().Order(StringComparer.Ordinal).ToArray();if(absent.Length>0)lines.Add($"Ability effects are not prepared for {string.Join(", ",absent)}.");
  var parts=report.Left.Where(m=>m.Reason is not(AgentNotPrepared or NothingToDraw)).GroupBy(m=>m.Agent).OrderBy(g=>Name(g.Key),StringComparer.Ordinal).Select(g=>$"{Name(g.Key)} ({string.Join(", ",g.Select(m=>ShortName(m.ClassPath)).Distinct())})").ToArray();if(parts.Length>0)lines.Add($"Not shown: {string.Join("; ",parts)}.");
  if(report.Plain.Count>0)lines.Add($"Smokes of {string.Join(", ",report.Plain.Keys.Select(Name).Order(StringComparer.Ordinal))} are shown as a plain grey ball.");
  return lines;
 }
 static string Name(string code)=>AgentDisplayNames.Name(code);
}
internal static partial class NativeVfxScene
{
 // null = something of this recorded actor is drawn from this data at some time; else the reason code. The same rules as AddSharedWorld.
 internal static string? WhyNotDrawn(NativeVfx vfx,AbilityData data,AbilityData.Object o)
 {
  if(NativeVfx.SmokesOn&&NeedsBall(vfx,o))return null;if(vfx.ActorFor(o.ClassPath) is not { } actor)return EffectCoverage.NotInData;if(actor.Components.Length==0&&!HasWorldFx(vfx,o,actor)&&GroundPatches.LoadBundled().For(o) is null&&actor.Wall is null)return Shows(vfx,actor)?EffectCoverage.NotTranslated:EffectCoverage.NothingToDraw;
  if(o.Kind=="projectile"&&RecordedPath(vfx,o) is null&&ImpactFor(data,o) is null&&StraightFlight(vfx,o) is null)return EffectCoverage.NoFlightPath;
  if(o.Kind!="projectile"&&Parked(o)&&RecordedPath(vfx,o) is null)return Shows(vfx,actor)?EffectCoverage.NotTranslated:EffectCoverage.NothingToDraw;
  // Of a ground patch the patch itself counts, not its burst: it needs its recorded tiles and the game's own shader.
  if(actor.Wall is not null&&DrawsWall(vfx,actor,o)||DrawsLine(vfx,actor))return null;if(Patch(actor)&&GroundPatches.LoadBundled().For(o) is { } laid&&(laid.Cells?CellSystem(vfx,actor,true) is not null:DrawsGround(vfx,actor)))return null;return Drawable(vfx,actor,o)&&!Patch(actor)?null:Shows(vfx,actor)?EffectCoverage.NotTranslated:EffectCoverage.NothingToDraw;
 }
 // Kept on the world's own axis, a hundred metres or more under the map: the game bends such an object along a line it works out itself (the
 // warning along the way of Deadlock's Annihilation), and the replay does not hold that line. Drawn where it is kept it is a tube in the void.
 internal static bool Parked(AbilityData.Object o)=>o.LocationCm is{X:0,Y:0,Z:<=-9000};
 // The class has something to see in the game (a visible part, a ground patch, an effect it plays), whether or not it is drawn here.
 // A ground patch, a wall or a trail is put together at run time from cells or segments, so its class names no part. A thrown thing that
 // plays an effect of its own all the way is seen by it, also when the set could not say what the effect looks like.
 static bool Patch(NativeVfx.Actor actor)=>!IsSmokeZone(actor)&&!IsOmenSmokeZone(actor)&&actor.Other.Any(o=>o.Type is "GroundVolumeComponent" or "WallMesh");
 internal static bool Shows(NativeVfx vfx,NativeVfx.Actor actor)=>Patch(actor)||actor.Path[(actor.Path.LastIndexOf('/')+1)..].StartsWith("Path_",StringComparison.Ordinal)||
  actor.Components.Any(c=>c.Visible&&!FirstPersonOnly(actor,c)&&!OwnerIndicator(c)&&c.Mesh?.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)!=true&&(c.Particle is not null||vfx.HasMesh(c.Mesh)))||actor.Templates.Count>0||
  actor.Path[(actor.Path.LastIndexOf('/')+1)..].StartsWith("Projectile_",StringComparison.Ordinal)&&actor.Fxc?.Any(f=>f.Key.StartsWith("EffectClass:",StringComparison.Ordinal))==true||
  vfx.ActorFxc(actor.Path).Any(f=>!f.Property.Contains('.',StringComparison.Ordinal)&&!f.Property.Contains(':',StringComparison.Ordinal)&&vfx.Fxc(f.Fxc)?.Spawners.Any(s=>s.Ally is not null||s.Enemy is not null)==true);
 static bool Drawable(NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o)
 {
  var audit=InAuditScope(o.ClassPath);bool Draws(string? path)=>vfx.System(path) is { } system&&Translatable(system) is { } drawn&&drawn.Emitters.Any(e=>vfx.HasSurface(e.Material,audit));
  if(NativeVfx.SmokesOn&&(IsOmenSmokeZone(actor)||IsSmokeZone(actor)))return true;
  if(actor.Components.Any(c=>(c.Visible||HiddenBody(actor,c,AbilityCreatures.Has))&&!FirstPersonOnly(actor,c)&&!OwnerIndicator(c)&&c.Mesh?.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)!=true&&(c.Type=="ParticleSystemComponent"&&Draws(c.Particle)||vfx.HasMesh(c.Mesh)&&(c.Materials.Length>0?c.Materials:vfx.MeshSlots(c.Mesh)).Concat(vfx.MeshSlots(c.Mesh)).Any(m=>vfx.HasSurface(m,audit)))))return true;
  if(NativeVfx.SmokesOn&&o.Kind=="projectile"&&actor.Fxc?.Any(f=>f.Key.StartsWith("EffectClass:",StringComparison.Ordinal)&&vfx.ActorFor(f.Value) is { } fxc&&fxc.Components.Any(c=>c.Type=="ParticleSystemComponent"&&c.Visible&&Draws(c.Particle)))==true)return true;
  if(!audit)return false;var stop=(o.EndMsExclusive-o.StartMs)/1000d;
  if(ScriptStates(actor,stop).Any(s=>Draws(s.System)))return true;
  bool Plays(string effect)=>vfx.Fxc(effect)?.Spawners.Any(s=>Draws(s.Ally)||Draws(s.Enemy))==true||vfx.ActorFor(effect)?.Components.Any(c=>KitComponent(c)&&c.Socket is not {Length:>0}&&Draws(c.Particle))==true;
  if(ThingEffects.LoadBundled().For(o).Any(e=>Plays(e.Path))||actor.ScriptEffects.Any(e=>Plays(e.Effect)))return true;
  return AttachedTemplates.Any(k=>actor.Templates.TryGetValue(k,out var t)&&Draws(t))||vfx.ActorFxc(actor.Path).Any(f=>When(f.Property) switch{FxcWhen.None=>false,FxcWhen.Windup=>WindupWindows(actor,stop).Count>0,FxcWhen.Explode=>ExplodeAt(actor,stop) is not null,FxcWhen.End=>o.EndRecorded,_=>true}&&vfx.Fxc(f.Fxc)?.Spawners.Any(s=>Draws(s.Ally)||Draws(s.Enemy))==true);
 }
}
