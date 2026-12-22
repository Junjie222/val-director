using System.Numerics;
namespace ValorantMvm;

// One replay-time camera policy shared by preview, exports and the immutable audio listener.
public static class BoneCameraPath
{
 public static CameraPose Sample(CameraShot shot,long timeMs,CameraPose emptyFallback,Func<int,long,string,BoneCameraFrame?>? frameAt=null)
  =>Sample(shot,timeMs,emptyFallback,frameAt,out _);
 public static CameraPose Sample(CameraShot shot,long timeMs,CameraPose emptyFallback,Func<int,long,string,BoneCameraFrame?>? frameAt,out bool attached)
  =>LookAtCamera.Apply(shot.LookAt,Moved(shot,timeMs,emptyFallback,frameAt,out attached),timeMs);
 // The camera as its keys and its attachment move it, before Look at turns it.
 internal static CameraPose Moved(CameraShot shot,long timeMs,CameraPose emptyFallback,Func<int,long,string,BoneCameraFrame?>? frameAt,out bool attached)
 {
  if(timeMs<0||timeMs>86400000)throw new InvalidDataException("Camera time must be between 0 and 24 hours.");
  var pose=BasePose(shot,timeMs,emptyFallback);
  attached=false;if(shot.BoneAttachment is null)return pose;
  var basis=NativeStage.CameraBasis(pose);
  var view=new BoneCameraView(new((float)pose.X,(float)pose.Y,(float)pose.Z),new((float)basis.Forward.X,(float)basis.Forward.Y,(float)basis.Forward.Z),new((float)basis.Up.X,(float)basis.Up.Y,(float)basis.Up.Z),(float)pose.Fov);
  var lookup=frameAt??(shot.BoneAttachment.ActorId is { } actorId?(_,t,b)=>ActorFrameAt(actorId,t,b):FrameAt);
  if(!BoneCamera.TryEvaluate(shot.BoneAttachment,timeMs,view,lookup,out var followed))return pose;
  var f=followed.Forward;var u=followed.Up;
  var horizontal=Math.Sqrt((double)f.X*f.X+(double)f.Y*f.Y);var yaw=Math.Atan2(f.X,f.Y);var pitch=Math.Atan2(f.Z,horizontal);
  // At vertical pitch the heading is determined by the up vector (roll is absorbed into yaw).
  if(horizontal<1e-6)yaw=Math.Atan2(-u.X*Math.Sign(f.Z),-u.Y*Math.Sign(f.Z));
  var neutral=new Vector3((float)(-Math.Sin(yaw)*Math.Sin(pitch)),(float)(-Math.Cos(yaw)*Math.Sin(pitch)),(float)Math.Cos(pitch));
  var right=Vector3.Normalize(Vector3.Cross(f,neutral));var roll=Math.Atan2(Vector3.Dot(u,right),Vector3.Dot(u,neutral));
  var result=new CameraPose(followed.Position.X,followed.Position.Y,followed.Position.Z,CameraMath.Wrap(yaw*180/Math.PI),pitch*180/Math.PI,CameraMath.Wrap(roll*180/Math.PI),pose.Fov);
  if(Math.Abs(result.X)>1000000||Math.Abs(result.Y)>1000000||Math.Abs(result.Z)>1000000)return pose;
  CameraMath.ValidatePose(result);attached=true;return result;
 }
 static CameraPose KeyPose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
 internal static CameraPose BasePose(CameraShot shot,long timeMs,CameraPose emptyFallback)=>shot.Keys.Count switch{0=>shot.BoneAttachment is not null?shot.BoneFallback??emptyFallback:emptyFallback,1=>KeyPose(shot.Keys[0]),_=>CameraMath.SampleUnattached(shot,timeMs)};
 internal static BoneCameraFrame? FrameAt(int player,long time,string bone)=>RecordedPlayers.Available?From(RecordedPlayers.LoadBundled(),player,time,bone):null;
 internal static BoneCameraFrame? ActorFrameAt(string actorId,long time,string bone)=>RecordedPlayers.Available?FromActor(RecordedPlayers.LoadBundled(),RenderSettings.Composition,RenderSettings.SceneKeys,actorId,time,bone):null;
 internal static Func<int,long,string,BoneCameraFrame?> CaptureProvider(BoneCameraAttachment? attachment=null)
 {
  if(!RecordedPlayers.Available)return (_,_,_)=>null;
  var source=RecordedPlayers.LoadBundled();
  if(attachment?.ActorId is { } actorId)
  {
   var composition=RenderSettings.CaptureComposition();
   var keys=RenderSettings.SceneKeys;
   return (_,time,bone)=>FromActor(source,composition,keys,actorId,time,bone);
  }
  return (player,time,bone)=>From(source,player,time,bone);
 }
 static BoneCameraFrame? From(RecordedPlayers source,int player,long time,string bone)
 {
  if(source.BoneFrameAt(player,time,bone) is not {} f)return null;
  return Adapt(f);
 }
 static BoneCameraFrame? FromActor(RecordedPlayers source,CompositionSettings composition,SceneKeyAnimation keys,string actorId,long time,string bone)
 {
  if(composition.Objects is not { } objects)return null;
  for(var slot=0;slot<objects.Count;slot++)
  {
   var o=objects[slot];
   if(o.Kind!="actor"||o.Hidden||o.Id!=actorId||o.Actor is null)continue;
   var sampled=keys.Sample(composition,time).Objects?.ElementAtOrDefault(slot)??o;
   var (shown,motion,_)=SceneActors.Evaluate(keys,sampled,time);
   return source.ActorBoneFrameAt(slot,shown,time,motion,bone) is { } f?Adapt(f):null;
  }
  return null;
 }
 internal static BoneCameraFrame Adapt((System.Windows.Media.Media3D.Point3D Origin,System.Windows.Media.Media3D.Vector3D X,System.Windows.Media.Media3D.Vector3D Y,System.Windows.Media.Media3D.Vector3D Z) f)
 {
  return new(new((float)f.Origin.X,(float)f.Origin.Y,(float)f.Origin.Z),new((float)f.X.X,(float)f.X.Y,(float)f.X.Z),new((float)f.Y.X,(float)f.Y.Y,(float)f.Y.Z),new((float)f.Z.X,(float)f.Z.Y,(float)f.Z.Z));
 }
}
