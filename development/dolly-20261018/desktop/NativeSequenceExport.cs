using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace ValorantMvm;
public sealed partial class NativeStage
{
 sealed class SequenceSource
 {
  public required ProjectSession Project;public required CameraShot Shot;public required string Directory;public required int Fps;public required int Count;public required long Start;public required long End;public required bool Imported;public GltfScene? Scene;
 }
 sealed class SequencePlan
 {
  public required SequenceSource Source;public required NativeStage Stage;public readonly RenderTargetBitmap Bitmap=new(1280,720,96,96,PixelFormats.Pbgra32);public readonly List<object> Frames=[];
 }
 static SequenceSource LoadSequence(string projectPath,string directory,int fps,bool imported,string? shotId,CancellationToken cancellation)
 {
  cancellation.ThrowIfCancellationRequested();if(fps<1||fps>60)throw new InvalidDataException("PNG frame rate must be between 1 and 60.");
  if(File.Exists(directory)||(System.IO.Directory.Exists(directory)&&System.IO.Directory.EnumerateFileSystemEntries(directory).Any()))throw new IOException("PNG output folder must be new or empty; existing files are preserved.");
  var project=ProjectSession.Open(projectPath);var selected=shotId??project.Document.Camera.SelectedShotId;
  var shot=project.Document.Camera.Shots.FirstOrDefault(s=>s.Id==selected)??(shotId is null?project.Document.Camera.Shots.FirstOrDefault():null)??throw new InvalidDataException("Author and select a path first.");
  var start=shot.Keys[0].TimeMs;var end=shot.Keys[^1].TimeMs;if(end-start>30000)throw new InvalidDataException("PNG export supports paths of at most 30 seconds.");
  cancellation.ThrowIfCancellationRequested();var scene=imported?project.LoadImportedScene():null;cancellation.ThrowIfCancellationRequested();
  return new SequenceSource{Project=project,Shot=CameraMath.CopyShot(shot),Scene=scene,Directory=Path.GetFullPath(directory),Fps=fps,Count=(int)Math.Ceiling((end-start)*fps/1000d)+1,Start=start,End=end,Imported=imported};
 }
 static SequencePlan PrepareSequence(SequenceSource source)
 {var plan=new SequencePlan{Source=source,Stage=new NativeStage(source.Shot,source.Scene)};System.IO.Directory.CreateDirectory(source.Directory);return plan;}
 // Only this call's temporary file is removed. A committed destination is never overwritten.
 internal static void WriteAtomicFile(string path,Action<Stream> write)
 {
  var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";
  try{using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){write(output);output.Flush(true);}File.Move(temporary,path);}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
 static void WriteSequenceFrame(SequencePlan plan,int index)
 {
  var source=plan.Source;var time=Math.Min(source.End,source.Start+(long)Math.Round(index*1000d/source.Fps));plan.Stage.SetTime(time);var path=Path.Combine(source.Directory,$"frame-{index:0000}.png");
  plan.Stage.RenderCleanFrame(plan.Bitmap);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(plan.Bitmap));WriteAtomicFile(path,encoder.Save);
  plan.Frames.Add(new{Index=index,TimeMs=time,Sha256=ProjectSession.Hash(path),Pose=plan.Stage.CurrentPose});
 }
 static void CompleteSequence(SequencePlan plan)
 {
  var source=plan.Source;var proof=new{Complete=true,Provenance=source.Imported?"Local static GLB; authored camera path, not replay reconstruction":"Original authored geometry; not VALORANT assets or replay reconstruction",SceneName=source.Imported?source.Project.Document.Scene!.Name:null,SceneScopeNote=source.Scene?.ScopeNote,SceneSha256=source.Imported?source.Project.Document.Scene!.Sha256:null,ProjectSha256=source.Project.SavedManifestHash,NativeRenderer="WPF Viewport3D",Width=1280,Height=720,Overlays=false,ShotId=source.Shot.Id,Shot=source.Shot,Fps=source.Fps,Frames=plan.Frames};
  WriteAtomicFile(Path.Combine(source.Directory,"proof.json"),output=>JsonSerializer.Serialize(output,proof,new JsonSerializerOptions{WriteIndented=true}));
 }
 public static void ExportSequence(string projectPath,string directory,int fps=12,bool useImported=false)
 {var plan=PrepareSequence(LoadSequence(projectPath,directory,fps,useImported,null,default));for(var i=0;i<plan.Source.Count;i++)WriteSequenceFrame(plan,i);CompleteSequence(plan);}
 public static async Task ExportSequenceAsync(string projectPath,string directory,int fps=24,string? shotId=null,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  // Hashing, GLB parsing, and frozen geometry construction run away from the UI dispatcher.
  var source=await Task.Run(()=>LoadSequence(projectPath,directory,fps,true,shotId,cancellation),cancellation);cancellation.ThrowIfCancellationRequested();var plan=PrepareSequence(source);
  for(var i=0;i<source.Count;i++){cancellation.ThrowIfCancellationRequested();WriteSequenceFrame(plan,i);progress?.Invoke(i+1,source.Count);await Dispatcher.Yield(DispatcherPriority.Background);}
  cancellation.ThrowIfCancellationRequested();CompleteSequence(plan);
 }
}
