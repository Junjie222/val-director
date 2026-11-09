using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Keep authored world vectors independent of a frozen owner's pitch and scale. Callers keep
// emitter-local launch and radial motion in the existing local path.
internal readonly record struct FixedFrameParticleMotion(Vector3D Launch, Vector3D Acceleration)
{
 internal static Matrix3D? InverseLinearBasis(Matrix3D owner)
 {
  owner.OffsetX=owner.OffsetY=owner.OffsetZ=0;
  if(!owner.HasInverse)return null;
  owner.Invert();
  return owner;
 }

 internal Vector3D Travel(double travel)=>Launch*travel;
 internal Vector3D Drift(double age)=>Acceleration*(.5*age*age);
 internal Vector3D Velocity(double age,double decay)=>Launch*decay+Acceleration*age;
}
