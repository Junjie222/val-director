using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Ultimate orbs: place and times are recorded (MatchMapObjects.cs), the look is the game's own orb class when the prepared effects
// carry it. Without that class an orb is not drawn, and the match lists it as missing.
internal static partial class NativeVfxScene
{
 internal static bool DrawsMapObject(MatchMapObject o)=>o is {Kind:MapObjectKind.Orb,Location:not null}&&Enabled&&NativeVfx.LoadBundled().ActorFor(o.ClassPath) is {Components.Length:>0};
 static void AddMapObjects(List<Part> parts,NativeVfx vfx,double t,View view)
 {
  foreach(var o in MatchMapObjects.LoadBundled().Rows)
  {
   if(o.Kind!=MapObjectKind.Orb||o.Location is not { } at||!o.ShownAt(t)||vfx.ActorFor(o.ClassPath) is not {Components.Length:>0} actor)continue;
   var m=Trs((Vector3D)at,new(o.Rotation.Pitch,o.Rotation.Yaw,o.Rotation.Roll),o.Scale);
   AddActor(parts,vfx,actor,new(_=>m,(t-o.StartMs)/1000d,(o.EndMs-o.StartMs)/1000d,o.Guid,o.ClassPath),true,view,false,null);
  }
 }
}
