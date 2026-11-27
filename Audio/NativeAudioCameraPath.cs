namespace ValorantMvm;

// The audio worker samples this immutable path, never an editor or mutable project/WPF state.
static class NativeAudioCameraPath
{
 internal static Func<long,CameraPose?> Capture(CameraShot? shot,CameraPose freePose,Func<int,long,string,BoneCameraFrame?>? frameAt=null)
 {
  if(shot is null)return _=>null; // The caller resolves a recorded player listener from match data.
  var frozen=CameraMath.CopyShot(shot);
  var provider=frameAt??(frozen.BoneAttachment is null?null:BoneCameraPath.CaptureProvider(frozen.BoneAttachment));
  return time=>BoneCameraPath.Sample(frozen,Math.Clamp(time,0,86400000),freePose,provider);
 }
}
