using System.Collections.Concurrent;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A creature an ability sends out whose movements could not be prepared would slide over the map as a stiff model. Its body is left out, its
// effects stay, and the match says so. Traps, darts and turrets have no movements either, but they rest in the game too and stay as they are.
internal static partial class NativeVfxScene
{
 internal const string NotAnimated="not_animated";const double CreatureTravelCm=100;
 // Of the open match: every recorded creature with the actor it is drawn from.
 static readonly ReplayCache<ConcurrentDictionary<(int Guid,NativeVfx Bundle),NativeVfx.Actor>> creatureBodies=new();
 // The names of the bodies to leave out: a creature that really travels, a body without movements, and a set that names it as not made.
 internal static string[] StiffBodies(AbilityData.Object o,NativeVfx.Actor actor,Func<double,Matrix3D>? path,Func<string,bool> animated,IReadOnlyList<EffectSets.LeftOut> left)
 {
  if(o.Kind!="ability_pawn"||path is null||left.Count==0)return [];
  var bodies=actor.Components.Where(c=>c.Visible&&c.Type=="SkeletalMeshComponent"&&c.Mesh is { } mesh&&!animated(mesh)&&left.Any(l=>l.Class==mesh[(mesh.LastIndexOf('/')+1)..])).Select(c=>c.Name).ToArray();
  return bodies.Length>0&&Travels(path,(o.EndMsExclusive-o.StartMs)/1000d)?bodies:[];
 }
 // Whether it goes on over the ground after it has been thrown or set down.
 static bool Travels(Func<double,Matrix3D> path,double life)
 {
  var landed=Math.Min(1.5,life/2);var from=path(landed);
  for(var s=landed;s<=Math.Min(life,600);s+=.25){var at=path(s);var x=at.OffsetX-from.OffsetX;var y=at.OffsetY-from.OffsetY;if(x*x+y*y>CreatureTravelCm*CreatureTravelCm)return true;}
  return false;
 }
 internal static bool LeavesBodyOut(NativeVfx vfx,AbilityData.Object o,EffectSets.Choice sets)
  =>o.Kind=="ability_pawn"&&vfx.ActorFor(o.ClassPath) is { } actor&&StiffBodies(o,actor,RecordedPath(vfx,o),AbilityCreatures.Has,sets.Left).Length>0;
 // The actor as it is drawn: without its stiff bodies. What hangs on them keeps its place.
 static NativeVfx.Actor WithoutStiffBodies(NativeVfx vfx,AbilityData.Object o,NativeVfx.Actor actor)
 {
  if(o.Kind!="ability_pawn")return actor;
  var drawn=creatureBodies.Get(_=>new()).GetOrAdd((o.ActorGuid,vfx),_=>StiffBodies(o,actor,RecordedPath(vfx,o),AbilityCreatures.Has,EffectSets.Current.Left) is {Length:>0} names?Hide(actor,names):actor);
  if(!ReferenceEquals(drawn,actor))DropSink?.Invoke(o.ActorGuid,o.ClassPath,NotAnimated,null);return drawn;
 }
 internal static NativeVfx.Actor Hide(NativeVfx.Actor actor,string[] names)=>actor with{Components=[..actor.Components.Select(c=>names.Contains(c.Name)?c with{Visible=false}:c)]};
}
