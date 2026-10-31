namespace ValorantMvm;

// The audio worker samples this immutable path, never an editor or mutable project/WPF state.
static class NativeAudioCameraPath
{
 internal static Func<long,CameraPose?> Capture(CameraShot? shot,CameraPose freePose)
 {
  if(shot is null)return _=>null; // The caller resolves a recorded player listener from match data.
  var frozen=CameraMath.CopyShot(shot);
  if(frozen.Keys.Count==0)return _=>freePose;
  if(frozen.Keys.Count==1)
  {
   var key=frozen.Keys[0];var pose=new CameraPose(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov);
   return _=>pose;
  }
  return time=>CameraMath.Sample(frozen,Math.Clamp(time,0,86_400_000));
 }
}
