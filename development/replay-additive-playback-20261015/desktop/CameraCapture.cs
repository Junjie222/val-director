namespace ValorantMvm;
public sealed class PreviewBridge
{
 public required Func<long,CameraPose,bool,CameraShot> Capture {get;init;}
 public required Func<CameraShot> Refresh {get;init;}
 public required Func<string> Save {get;init;}
 public required Func<System.Windows.Window,Action<int,int>,CancellationToken,Task<string?>> Export {get;init;}
}
public sealed partial class ProjectSession
{
 internal string? SavedManifestHash=>expectedHash;
 public CameraShot CaptureCameraKey(string shotId,long time,CameraPose pose,bool cut)
 {
  CameraMath.ValidatePose(pose);
  EditCamera(state=>
  {
   var shot=state.Shots.FirstOrDefault(s=>s.Id==shotId)??throw new InvalidDataException("The preview path is no longer in this project.");
   var old=shot.Keys.FirstOrDefault(k=>k.TimeMs==time);var key=new CameraKey{Id=old?.Id??Guid.NewGuid().ToString("D"),TimeMs=time,X=pose.X,Y=pose.Y,Z=pose.Z,Yaw=pose.Yaw,Pitch=pose.Pitch,Roll=pose.Roll,Fov=pose.Fov,Cut=cut};
   if(old is not null)shot.Keys[shot.Keys.IndexOf(old)]=key;else shot.Keys.Add(key);
   shot.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));state.SelectedShotId=shotId;
  });
  return CameraMath.CopyShot(Document.Camera.Shots.First(s=>s.Id==shotId));
 }
}
