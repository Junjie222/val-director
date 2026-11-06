using System.Numerics;
namespace ValorantMvm;

// A reconstructed held-grip registration from the matching native first-person rig.
// The caller supplies source-derived matrices; no weapon-specific screenshot offset.
internal static class RecordedWeaponAttachment
{
 // Equip/reload retain a rigid primary-hand grip; switching registration at their
 // state edges would pop the gun even though the native right hand remains its anchor.
 // Every held gun (not melee) uses its native first-person grip relation to the right hand, so rifles sit in the hands instead of
 // following the generic skeleton socket (which floated the Vandal above Iso's grip). MVM_TP_GRIP_GHOST_ONLY=1 = the old Ghost-only rule.
 internal static bool Eligible(string weapon,bool dead,bool hidden,bool action,bool nativeCosmetic=false)=>(weapon=="Luger"||!GhostOnly&&weapon!="Melee")&&!dead&&!hidden&&!nativeCosmetic;
 internal static bool GhostOnly=>Environment.GetEnvironmentVariable("MVM_TP_GRIP_GHOST_ONLY")=="1";
 internal static bool TrySocket(string weapon,bool dead,bool hidden,bool action,Matrix4x4? gunInHand,Matrix4x4? hand,out Matrix4x4 socket,bool nativeCosmetic=false)
 {
  socket=default;
  if(!Eligible(weapon,dead,hidden,action,nativeCosmetic)||gunInHand is not { } reference||hand is not { } frame||!Finite(reference)||!Finite(frame)||!Matrix4x4.Invert(reference,out _)||!Matrix4x4.Invert(frame,out _))return false;
  var attached=reference*frame;if(!Finite(attached))return false;socket=attached;return true;
 }
 static bool Finite(Matrix4x4 m)=>float.IsFinite(m.M11)&&float.IsFinite(m.M12)&&float.IsFinite(m.M13)&&float.IsFinite(m.M14)&&float.IsFinite(m.M21)&&float.IsFinite(m.M22)&&float.IsFinite(m.M23)&&float.IsFinite(m.M24)&&float.IsFinite(m.M31)&&float.IsFinite(m.M32)&&float.IsFinite(m.M33)&&float.IsFinite(m.M34)&&float.IsFinite(m.M41)&&float.IsFinite(m.M42)&&float.IsFinite(m.M43)&&float.IsFinite(m.M44);
}

