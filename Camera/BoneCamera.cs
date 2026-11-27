using System.Numerics;
namespace ValorantMvm;
// Pure attachment evaluator. Coordinates and offsets are native centimetres; angles are degrees.
public sealed record BoneCameraAttachment([property:System.Text.Json.Serialization.JsonRequired]int PlayerIndex,[property:System.Text.Json.Serialization.JsonRequired]string Bone,float X=0,float Y=0,float Z=0,float Yaw=0,float Pitch=0,float Roll=0,bool FollowRotation=true,[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]string? ActorId=null);
public readonly record struct BoneCameraFrame(Vector3 Origin,Vector3 X,Vector3 Y,Vector3 Z);
public readonly record struct BoneCameraView(Vector3 Position,Vector3 Forward,Vector3 Up,float Fov);
public static class BoneCamera
{
 public static BoneCameraView Evaluate(BoneCameraAttachment? attachment,long timeMs,BoneCameraView fallback,Func<int,long,string,BoneCameraFrame?> frameAt)
 {
  return TryEvaluate(attachment,timeMs,fallback,frameAt,out var view)?view:fallback;
 }
 public static void Validate(BoneCameraAttachment? a)
 {
  if(a is null)return;
  if(a.PlayerIndex is <0 or >255||string.IsNullOrWhiteSpace(a.Bone)||a.Bone.Length>256||a.Bone.Any(char.IsControl))throw new InvalidDataException("Choose a recorded player and a valid rig bone name.");
  if(a.ActorId is not null&&(string.IsNullOrWhiteSpace(a.ActorId)||a.ActorId.Length>128||a.ActorId.Any(char.IsControl)))throw new InvalidDataException("Choose a valid actor for the bone camera.");
  if(!float.IsFinite(a.X)||!float.IsFinite(a.Y)||!float.IsFinite(a.Z)||MathF.Abs(a.X)>100000||MathF.Abs(a.Y)>100000||MathF.Abs(a.Z)>100000)throw new InvalidDataException("Bone camera offsets must be finite and within +/-100,000 cm.");
  if(!float.IsFinite(a.Yaw)||!float.IsFinite(a.Pitch)||!float.IsFinite(a.Roll)||MathF.Abs(a.Yaw)>180||MathF.Abs(a.Pitch)>90||MathF.Abs(a.Roll)>180)throw new InvalidDataException("Bone camera yaw/roll must be within +/-180 degrees; pitch within +/-90.");
 }
 public static bool TryEvaluate(BoneCameraAttachment? attachment,long timeMs,BoneCameraView fallback,Func<int,long,string,BoneCameraFrame?> frameAt,out BoneCameraView view)
 {
  view=fallback;
  if(attachment is not {} a||a.PlayerIndex<0||string.IsNullOrWhiteSpace(a.Bone)||timeMs<0)return false;
  if(!float.IsFinite(a.X)||!float.IsFinite(a.Y)||!float.IsFinite(a.Z)||!float.IsFinite(a.Yaw)||!float.IsFinite(a.Pitch)||!float.IsFinite(a.Roll))return false;
  if(frameAt(a.PlayerIndex,timeMs,a.Bone) is not {} b||!Finite(b.Origin)||!Axis(b.X,out var x)||!Axis(b.Y,out var y)||!Axis(b.Z,out var z))return false;
  // Hierarchical nonuniform scale can shear valid rig axes. A camera needs a rigid frame:
  // preserve bone X, remove Y's X component, then recover Z with its original handedness.
  if(!Axis(y-x*Vector3.Dot(x,y),out y)||!Axis(Vector3.Cross(x,y),out var normal))return false;
  var handedness=Vector3.Dot(normal,z);if(MathF.Abs(handedness)<1e-5f)return false;z=handedness<0?-normal:normal;
  var position=b.Origin+x*a.X+y*a.Y+z*a.Z;if(!Finite(position))return false;
  var yaw=a.Yaw*MathF.PI/180;var pitch=a.Pitch*MathF.PI/180;var roll=a.Roll*MathF.PI/180;
  var forward=new Vector3(MathF.Sin(yaw)*MathF.Cos(pitch),MathF.Cos(yaw)*MathF.Cos(pitch),MathF.Sin(pitch));
  var up=new Vector3(-MathF.Sin(yaw)*MathF.Sin(pitch),-MathF.Cos(yaw)*MathF.Sin(pitch),MathF.Cos(pitch));
  up=up*MathF.Cos(roll)+Vector3.Cross(forward,up)*MathF.Sin(roll);
  Vector3 Map(Vector3 v)=>x*v.X+y*v.Y+z*v.Z;
  if(a.FollowRotation){forward=Map(forward);up=Map(up);}
  else
  {
   if(!Axis(fallback.Forward,out var f)||!Axis(fallback.Up,out var u)||!Axis(Vector3.Cross(f,u),out var r))return false;
   Vector3 ViewMap(Vector3 v)=>r*v.X+f*v.Y+u*v.Z;
   forward=ViewMap(forward);up=ViewMap(up);
  }
  if(!Axis(forward,out forward)||!Axis(Vector3.Cross(forward,up),out var right)||!Axis(Vector3.Cross(right,forward),out up))return false;
  view=new(position,forward,up,fallback.Fov);return true;
 }
 static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
 static bool Axis(Vector3 v,out Vector3 normalized){normalized=default;var length=v.Length();if(!Finite(v)||!float.IsFinite(length)||length<1e-6f)return false;normalized=v/length;return true;}
}
