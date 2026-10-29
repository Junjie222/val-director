using System.Text.Json;
namespace ValorantMvm;
static class CampathWorldVerification
{
 internal static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Output must be new.");var checks=new List<string>();
  void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var shot=new CameraShot{Id="guide",Name="Guide",DemoId=ReplayClip.ExpectedReplaySha256,Interpolation=CameraInterpolation.Spline,Keys=[new(){TimeMs=0,X=100,Y=200,Z=150,Yaw=90,Fov=80},new(){TimeMs=1000,X=500,Y=400,Z=180,Yaw=40,Fov=90},new(){TimeMs=2000,X=700,Y=300,Z=160,Yaw=0,Fov=60}]};
  var lines=GpuWorldRenderer.BuildCampathLines([shot],shot.Id,1);Check(lines.Count>70,"Spline guide and camera frustums are generated.");
  Check(lines.All(l=>double.IsFinite(l.A.X+l.A.Y+l.A.Z+l.B.X+l.B.Y+l.B.Z)),"All guide geometry is finite world-space geometry.");
  Check(lines.Any(l=>Math.Abs(l.A.X-100)<.001&&Math.Abs(l.A.Y-200)<.001),"Guide starts at the first authored world coordinate.");
  Check(GpuWorldRenderer.BuildCampathLines([],"",-1).Count==0,"No authored paths create no guide lines.");
  var draft=CameraMath.CopyShot(shot);draft.Keys=draft.Keys.Take(1).ToList();Check(GpuWorldRenderer.BuildCampathLines([draft],draft.Id,0).Count==11,"A one-key draft shows its position and camera frustum.");
  Check(CameraMath.Sample(shot,1000).X==500,"Guide sampling preserves the authored middle key.");
  NativeStage.WriteAtomicFile(output,s=>JsonSerializer.Serialize(s,new{Passed=true,Checks=checks}));
 }
}
