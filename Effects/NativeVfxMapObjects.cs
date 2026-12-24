using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Ultimate orbs: place and times are recorded (MatchMapObjects.cs), the look is the game's own orb class when the prepared effects
// carry it. Without that class an orb is not drawn, and the match lists it as missing.
internal static partial class NativeVfxScene
{
 internal static bool DrawsMapObject(MatchMapObject o)=>o is {Kind:MapObjectKind.Orb,Location:not null}&&Enabled&&NativeVfx.LoadBundled().ActorFor(o.ClassPath) is { } actor&&HasLook(NativeVfx.LoadBundled(),actor);
 // A class that only carries hidden parts, or parts whose own assets are not in the set, has no look to show.
 internal static bool HasLook(NativeVfx vfx,NativeVfx.Actor actor)=>actor.Components.Any(c=>c.Visible&&!OwnerIndicator(c)&&!FirstPersonOnly(actor,c)&&c.Mesh?.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)!=true&&
  (c.Type=="ParticleSystemComponent"?vfx.System(c.Particle) is not null:vfx.HasMesh(c.Mesh)&&c.Materials.Concat(vfx.MeshSlots(c.Mesh)).Any(m=>vfx.SurfaceFor(m) is not null)));
 static void AddMapObjects(List<Part> parts,NativeVfx vfx,double t,View view)
 {
  foreach(var o in MatchMapObjects.LoadBundled().Rows)
  {
   if(o.Kind!=MapObjectKind.Orb||o.Location is not { } at||!o.ShownAt(t)||vfx.ActorFor(o.ClassPath) is not { } actor||!HasLook(vfx,actor))continue;
   var m=Trs((Vector3D)at,new(o.Rotation.Pitch,o.Rotation.Yaw,o.Rotation.Roll),o.Scale);
   AddActor(parts,vfx,actor,new(_=>m,(t-o.StartMs)/1000d,(o.EndMs-o.StartMs)/1000d,o.Guid,o.ClassPath),true,view,false,null);
  }
 }
}
