using System.Numerics;
using System.Windows.Media.Media3D;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Read-only answers for the whole-match health check (Verification/MatchHealthAudit.cs). Nothing here changes what is drawn.
internal sealed partial class PovRigAnimation
{
 readonly Dictionary<string,string> rigRoots=new(StringComparer.Ordinal);
 // Where the first-person arms of an agent came from.
 internal string ArmSource(string agent)
 {
  if(!agents.TryGetValue(agent,out var rig))return "missing";
  return rig.Parts.Length>0&&rig.Parts.All(p=>ReferenceEquals(p.Material,ReplayStandInRig.Grey))?"grey stand-in":rigRoots.TryGetValue(agent,out var root)?RecordedPlayers.SourceOf(root):"bundled";
 }
 // The guns whose own sight shows while aiming; a gun outside this list has only the sights that are part of its model.
 internal bool HasZoomSight(string weapon)=>zoomSightByWeapon.ContainsKey(weapon);
 internal bool HasSightLibrary=>zoomSightByWeapon.Count>0;
 internal bool HasClip(string weapon,string target,string state)=>Find(weapon,target,state) is not null;
 // Camera space, cm: x forward, y left, z up. ArmTurnDeg = the largest turn of the six arm joints from the built-in pose.
 internal sealed record HealthView(double ArmTurnDeg,Rect3D Gun,Point3D? RightHand);
 internal HealthView? HealthViewOf(Model3DGroup model,PoseInfo info)
 {
  ArmPose? arm;lock(gate)if(!armPoses.TryGetValue(model,out arm))return null;var angles=new List<double>();
  foreach(var name in new[]{"L_Shoulder","R_Shoulder","L_Elbow","R_Elbow","L_Hand","R_Hand"})
  {
   var i=Array.IndexOf(arm.Rig.Names,name);if(i<0)continue;var parent=arm.Rig.Parents[i];var local=parent>=0&&Matrix4x4.Invert(arm.Pose[parent],out var inverse)?arm.Pose[i]*inverse:arm.Pose[i];
   if(Matrix4x4.Decompose(local,out _,out var turn,out _))angles.Add(2*Math.Acos(Math.Clamp(Math.Abs(NQuaternion.Dot(NQuaternion.Normalize(turn),NQuaternion.Normalize(arm.Rig.Bind[i].Q))),0,1))*180/Math.PI);
  }
  var gun=Rect3D.Empty;for(var i=info.ArmParts;i<Math.Min(model.Children.Count,info.ArmParts+info.GunParts);i++)gun.Union(model.Children[i].Bounds);
  var hand=ArmBoneUe(model,"R_Hand");return new(angles.Count==0?double.NaN:angles.Max(),gun,hand is { } h?new(h.OffsetX,-h.OffsetY,h.OffsetZ):null);
 }
}
