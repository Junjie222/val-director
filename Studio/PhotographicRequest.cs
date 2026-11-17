using System.Runtime.CompilerServices;
using System.IO;
using System.Text.Json;

[assembly: InternalsVisibleTo("PhotographicWorkflow")]
namespace ValorantMvm;

// Captured on the Studio dispatcher before waiting for preparation or dependencies. Mutable
// project, object and key graphs are private serialized values; each attempt gets fresh copies.
sealed class PhotographicRequest
{
 readonly byte[] projectJson;readonly string objectsJson;readonly CompositionSettings composition;readonly ReplayFrame frame;
 internal PhotographicStillDialog.Selection Selection {get;}
 internal bool AuthoredCamera {get;}internal bool OpenFolder {get;}
 internal string ReplaySha {get;}internal string SceneSha {get;}
 internal string? ProjectFolder {get;}
 internal JsonElement Movement {get;}
 internal CineProject Project=>JsonSerializer.Deserialize<CineProject>(projectJson,CineProjectStore.Options)!;
 internal CompositionSettings Composition=>composition with{Objects=JsonSerializer.Deserialize<SceneObject[]>(objectsJson)};
 internal ReplayFrame Frame=>frame with{WorldSkins=frame.WorldSkins is null?null:Array.AsReadOnly(frame.WorldSkins.ToArray()),Hidden=frame.Hidden?.Snapshot()};
 internal PhotographicRequest(PhotographicStillDialog.Selection selection,CineProject project,ReplayFrame frame,CompositionSettings composition,bool authoredCamera,bool openFolder,string replaySha,string sceneSha,object movement,string? projectFolder=null)
 {
  if(selection.Width is <16 or >16384||selection.Height is <16 or >16384||selection.Samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(selection));
  Selection=(selection.IsProof?selection.AsProof():selection) with{Folder=Path.GetFullPath(selection.Folder)};projectJson=CineProjectStore.Serialize(project);
  objectsJson=JsonSerializer.Serialize(composition.Objects??[]);this.composition=composition with{Objects=null};
  this.frame=frame with{WorldSkins=frame.WorldSkins is null?null:Array.AsReadOnly(frame.WorldSkins.ToArray()),Hidden=frame.Hidden?.Snapshot()};
  AuthoredCamera=authoredCamera;OpenFolder=openFolder;ReplaySha=replaySha;SceneSha=sceneSha;Movement=JsonSerializer.SerializeToElement(movement);ProjectFolder=projectFolder;
 }
 internal static (int Width,int Height) ProofSize(int width,int height)
 {
  if(width<16||height<16)throw new ArgumentOutOfRangeException(nameof(width));
  var scale=Math.Min(1,Math.Min(960d/width,540d/height));
  var w=(int)Math.Round(width*scale,MidpointRounding.AwayFromZero);var h=(int)Math.Round(height*scale,MidpointRounding.AwayFromZero);
  if(w<16||h<16)throw new ArgumentOutOfRangeException(nameof(width),"Proof aspect ratio is too narrow.");
  return(Math.Min(960,w),Math.Min(540,h));
 }
}

internal enum PhotographicState{Complete,Cancelled,Failed,Rejected}
internal sealed record PhotographicOutcome(string Attempt,PhotographicState State,string? Output=null,string? Receipt=null,string? WorkDirectory=null,string? Error=null);
internal sealed record PhotographicStage(string Attempt,string Stage,string? WorkDirectory,int Sample=0,int Total=0,int? ProcessId=null,DateTime? ProcessStartedUtc=null,JsonElement? Device=null);

// Scene export pose capture and native drawing read these values. Scope them only around
// synchronous capture/draw, never across an await or an editor/save dispatcher callback.
internal sealed record PhotographicDrawState(SceneKeyAnimation Keys,EffectSwitches Effects,string? ProjectFolder=null)
{
 internal IDisposable Enter()=>new Scope(this);
 // ExportLoadedAsync captures poses synchronously, then returns its file-writing task.
 internal T Capture<T>(Func<T> capture){using var scope=Enter();return capture();}
 sealed class Scope:IDisposable
 {
  readonly SceneKeyAnimation keys=RenderSettings.SceneKeys;readonly EffectSwitches effects=EffectSwitches.Current;readonly string? projectFolder=ScreenMedia.ProjectFolder;
  internal Scope(PhotographicDrawState state){RenderSettings.SceneKeys=state.Keys;EffectSwitches.Current=state.Effects;ScreenMedia.ProjectFolder=state.ProjectFolder;}
  public void Dispose(){RenderSettings.SceneKeys=keys;EffectSwitches.Current=effects;ScreenMedia.ProjectFolder=projectFolder;}
 }
}
