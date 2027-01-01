using System.IO;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Looks only: what of every agent's abilities is not drawn. First each class of the prepared effect set (MVM_REPORT_SET names its folder),
// then each recorded ability object of the matches found under MVM_DATA_ROOTS. Matches are told apart by map and game version, never by a name.
public static class AbilityCoverageReport
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();if(Environment.GetEnvironmentVariable("MVM_REPORT_SET") is {Length:>0} folder&&EffectSets.ReadSet(folder) is { } set)lines.AddRange(OfSet(set));
  foreach(var pack in ReplayPacks.All.Where(p=>!p.BuiltIn&&p.Abilities is not null))
  {
   var choice=EffectSets.For(pack);if(choice.Sources.Count==0){lines.Add($"{pack.MapName} {pack.Build}: no effect set");continue;}
   ReplayPacks.Activate(pack);var r=EffectCoverage.Of(NativeVfx.LoadBundled(),AbilityData.LoadBundled(),choice);
   lines.Add($"{pack.MapName} {pack.Build}: {r.Drawn} of {r.Actors} recorded objects drawn; plain smokes: {string.Join(", ",r.Plain.Select(p=>AgentDisplayNames.Name(p.Key)+" "+p.Value))}");
   lines.AddRange(r.Left.OrderByDescending(m=>m.Count).Select(m=>$"  {m.Reason} {m.Count}x {m.Kind} {m.ClassPath}{(m.Detail is null?"":" ("+m.Detail+")")}"));
  }
  lines.AddRange(ReplayPacks.DiscoveryErrors.Select(e=>"error "+e));return lines;
 }
 static IEnumerable<string> OfSet(EffectSets.Set set)
 {
  foreach(var agent in set.Agents??[])
  {
   var vfx=new NativeVfx([new EffectSets.Source(set.Root,agent.File,agent.Sha256,agent.Code,"")]);int shown=0,drawn=0;var gone=new List<string>();
   foreach(var path in vfx.ActorPaths.Order(StringComparer.Ordinal))
   {
    var leaf=path[(path.LastIndexOf('/')+1)..];var kind=leaf.StartsWith("Projectile_",StringComparison.Ordinal)?"projectile":leaf.StartsWith("Pawn_",StringComparison.Ordinal)?"ability_pawn":leaf.StartsWith("GameObject_",StringComparison.Ordinal)||leaf.StartsWith("Patch_",StringComparison.Ordinal)||leaf.StartsWith("Zone_",StringComparison.Ordinal)?"world_object":null;
    if(kind is null||NativeVfxScene.OfClass(vfx,new AbilityData.Object(1,path,path,kind,0,20000,true,new Point3D(100,100,100),0,0)) is not { } seen)continue;
    shown++;if(seen)drawn++;else gone.Add(leaf);
   }
   var emitters=vfx.SystemPaths.SelectMany(p=>vfx.System(p)!.Emitters.Select(e=>(System:p,E:e))).ToArray();
   string? Why((string System,NativeVfx.Emitter E) x)=>x.E.Kind=="unsupported"?"kind not supported":NativeVfxScene.UntranslatedParticle(x.E) is { } why?"material: "+why:x.E.Material is null?"no material":!vfx.HasSurface(x.E.Material,true)?"material not readable or held back":null;
   var bad=emitters.Select(x=>(x.System,x.E,Why:Why(x))).Where(x=>x.Why is not null).ToArray();
   yield return $"{AgentDisplayNames.Name(agent.Code)} ({agent.Code}): {drawn} of {shown} world classes drawn; emitters not drawn {bad.Length} of {emitters.Length}; not drawn: {string.Join(", ",gone)}";
   foreach(var g in bad.GroupBy(x=>x.Why!).OrderByDescending(g=>g.Count()))yield return $"  {g.Count()} {g.Key}: {string.Join(", ",g.Select(x=>x.System[(x.System.LastIndexOf('/')+1)..]+"/"+x.E.Name+(x.E.Material is { } m?"<"+m[(m.LastIndexOf('/')+1)..]+">":"")).Distinct().Take(14))}";
  }
 }
}
internal static partial class NativeVfxScene
{
 // null = the class has nothing to see; else whether something of it can be drawn.
 internal static bool? OfClass(NativeVfx vfx,AbilityData.Object o)=>vfx.ActorFor(o.ClassPath) is not { } actor||!Shows(vfx,actor)?null:Drawable(vfx,actor,o)&&!Patch(actor);
}
