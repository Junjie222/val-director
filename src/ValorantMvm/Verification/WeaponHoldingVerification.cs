using System.Numerics;
using System.Text.Json;
namespace ValorantMvm;

// CPU checks for the shared raster/tracer attachment registration. Native source-mesh
// contact and the reported replay fixture are checked separately with the asset probe.
static class WeaponHoldingVerification
{
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new Dictionary<string,bool>();
  var reference=Matrix4x4.CreateFromYawPitchRoll(.21f,-.14f,.32f)*Matrix4x4.CreateTranslation(.04f,-.03f,.02f);
  var hand=Matrix4x4.CreateFromYawPitchRoll(-.71f,.34f,.1f)*Matrix4x4.CreateTranslation(.4f,1.5f,.12f);
  var expected=reference*hand;
  var found=RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,hand,out var actual);
  Matrix4x4.Invert(actual,out var inverseSocket);Matrix4x4.Invert(reference,out var expectedHandInGun);
  checks["native_neutral_wrist_to_gun_relation_preserved"]=found&&Error(hand*inverseSocket,expectedHandInGun)<.00001f;
  checks["matrix_order_uses_bone_local_registration"]=found&&Error(actual,expected)<.00001f&&Error(actual,hand*reference)>.01f;
  var turned=hand*Matrix4x4.CreateFromYawPitchRoll(.7f,.1f,-.2f)*Matrix4x4.CreateTranslation(2,3,1);
  checks["follows_complete_animated_hand_frame"]=RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,turned,out var follow)&&Error(follow,reference*turned)<.00001f;
  checks["rifle_uses_hand_registration"]=RecordedWeaponAttachment.TrySocket("AK",false,false,false,reference,hand,out var rifle)&&Error(rifle,reference*hand)<.00001f;
  foreach(var state in new[]{("Melee",false,false,false),("Luger",true,false,false),("Luger",false,true,false)})checks[$"excluded_{state}"]=!RecordedWeaponAttachment.TrySocket(state.Item1,state.Item2,state.Item3,state.Item4,reference,hand,out _);
  checks["reload_equip_keep_primary_hand_registration"]=RecordedWeaponAttachment.TrySocket("Luger",false,false,true,reference,hand,out var action)&&Error(action,actual)<.00001f;
  checks["native_cosmetic_keeps_existing_registration"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,hand,out _,true);
  checks["missing_reference_keeps_legacy_socket"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,null,hand,out _);
  checks["missing_hand_keeps_legacy_socket"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,null,out _);
  var broken=reference;broken.M12=float.NaN;checks["nonfinite_reference_rejected"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,broken,hand,out _);
  broken=hand;broken.M41=float.PositiveInfinity;checks["nonfinite_hand_rejected"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,broken,out _);
  checks["singular_reference_rejected"]=!RecordedWeaponAttachment.TrySocket("Luger",false,false,false,default(Matrix4x4),hand,out _);
  _=RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,turned,out _);
  checks["reverse_seek_registration_is_stateless"]=RecordedWeaponAttachment.TrySocket("Luger",false,false,false,reference,hand,out var again)&&again==actual;
  File.WriteAllText(Path.Combine(output,"weapon-holding-verification.json"),JsonSerializer.Serialize(new{Passed=checks.Values.All(x=>x),Checks=checks},new JsonSerializerOptions{WriteIndented=true}));
  foreach(var item in checks)Console.WriteLine((item.Value?"PASS ":"FAIL ")+item.Key);return checks.Values.All(x=>x)?0:1;
 }
 static float Error(Matrix4x4 a,Matrix4x4 b){var m=a-b;return new[]{m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44}.Max(Math.Abs);}
}


