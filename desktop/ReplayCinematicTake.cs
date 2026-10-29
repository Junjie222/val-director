using System.Text.Json;
using System.Windows;

namespace ValorantMvm;

// A camera-only project bound to one validated interval of the owned replay.
// Recorded replay state is never edited or synthesized by this project.
// Format 2 (Dolly pass) is a whole-match campath: 0..1000 keys anywhere in 0..WholeMatchMs, any interpolation, no new hard cuts.
// Format 2 files are edited and rendered by CinematicShotEditor (ImportShot + Add); the window-bound bridge/export refuse them.
sealed class ReplayCinematicTake
{
 sealed record Saved(string Format,string SourceReplaySha256,string SourceClipSha256,string SceneSha256,
  ReplaySegment SourceWindow,CameraShot Shot);
 public const long WholeMatchMs=1_016_006;// owned-replay-clip.json DurationMs (hash-pinned clip); MatchData.DurationMs must equal it
 const string FormatV1="mvm-replay-camera-take-1",FormatV2="mvm-replay-camera-take-2";
 static readonly ReplaySegment WholeMatch=new(0,WholeMatchMs);
 readonly ReplayClip clip;
 readonly ReplaySegment window;
 readonly string path;
 readonly bool wholeMatch;
 CameraShot shot;
 string? savedHash;
 ReplayCinematicTake(ReplayClip source,ReplaySegment sourceWindow,CameraShot camera,string file,bool v2=false)
 {clip=source;window=sourceWindow;wholeMatch=v2;shot=CameraMath.CopyShot(camera);path=Path.GetFullPath(file);Validate(shot);}
 public CameraShot Shot=>CameraMath.CopyShot(shot);
 public string PathName=>path;
 public bool IsWholeMatch=>wholeMatch;
 public static string DefaultPath()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
  "VALORANT Movie Maker","Cinematic Takes","Take-"+Guid.NewGuid().ToString("N")+".mvmshot.json");
 static CameraKey Key(long time,CameraPose pose)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=time,
  X=pose.X,Y=pose.Y,Z=pose.Z,Yaw=pose.Yaw,Pitch=pose.Pitch,Roll=pose.Roll,Fov=pose.Fov};
 public static ReplayCinematicTake Create(ReplayClip clip,long time,string path)
 {
  var window=clip.SegmentAt(time)??throw new InvalidDataException("Create a camera take inside a validated replay window.");
  var duration=Math.Min(2000,window.EndMs-window.StartMs);
  if(duration<1000)throw new InvalidDataException("This replay window is too short for a camera take.");
  var start=Math.Min(Math.Max(time,window.StartMs),window.EndMs-duration);var end=start+duration;
  var camera=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name=$"Owned replay camera take {start/1000d:0.000}-{end/1000d:0.000} s",
   DemoId=ReplayClip.ExpectedReplaySha256,Keys=[Key(start,clip.Seek(start).Camera),Key(end,clip.Seek(end).Camera)]};
  return new(clip,window,camera,path);
 }
 public static ReplayCinematicTake Load(ReplayClip clip,string path)
 {
  var data=JsonSerializer.Deserialize<Saved>(File.ReadAllText(path))??throw new InvalidDataException("Camera take is empty.");
  if(data.Format==FormatV2){CheckV2(data);return new ReplayCinematicTake(clip,WholeMatch,data.Shot,path,true){savedHash=ProjectSession.Hash(path)};}
  if(data.Format!="mvm-replay-camera-take-1"||data.SourceReplaySha256!=ReplayClip.ExpectedReplaySha256||
     data.SourceClipSha256!=ReplayClip.ExpectedClipSha256||data.SceneSha256!=ReplayClip.ExpectedSceneSha256||
     clip.SegmentAt(data.SourceWindow.StartMs)!=data.SourceWindow)
   throw new InvalidDataException("Camera take does not match this validated owned replay.");
  var take=new ReplayCinematicTake(clip,data.SourceWindow,data.Shot,path){savedHash=ProjectSession.Hash(path)};
  return take;
 }
 // Whole-match campath identity of the active replay. The first replay: its replay, owned clip and B Site scene (as always). Another
 // replay: its replay SHA-256, no clip ("none") and its map pack's scene, over 0..its own duration. Format-1 takes stay first-replay only.
 static (string Replay,string Clip,string Scene,ReplaySegment Window,long Ms) Identity()
 {
  var pack=ReplayPacks.Active;if(pack.BuiltIn)return(ReplayClip.ExpectedReplaySha256,ReplayClip.ExpectedClipSha256,ReplayClip.ExpectedSceneSha256,WholeMatch,WholeMatchMs);
  return(pack.ReplaySha256,"none",ReplayPacks.MapFor(pack)?.SceneSha256??"none",new(0,pack.DurationMs),pack.DurationMs);
 }
 static void CheckV2(Saved data)
 {
  var id=Identity();
  if(data.Format!=FormatV2||data.SourceReplaySha256!=id.Replay||data.SourceClipSha256!=id.Clip||
     data.SceneSha256!=id.Scene||data.SourceWindow!=id.Window||data.Shot is null)
   throw new InvalidDataException("Campath file does not match this validated owned replay.");
  ValidateWholeMatch(data.Shot);
 }
 static void ValidateWholeMatch(CameraShot value)
 {var id=Identity();CameraMath.ValidateDraft(value,id.Ms);if(value.DemoId!=id.Replay)throw new InvalidDataException("Campath belongs to a different replay.");}
 // Reads a v1 take (window-bound, legacy Linear/Ease and cuts kept as saved) or a v2 campath; returns a copy of its camera path.
 // With a clip, a v1 window must be one of the clip's validated windows exactly (as Load requires).
 public static CameraShot ImportShot(string path,ReplayClip? clip=null)
 {
  var data=JsonSerializer.Deserialize<Saved>(File.ReadAllText(path))??throw new InvalidDataException("Camera take is empty.");
  if(data.Format==FormatV2){CheckV2(data);return CameraMath.CopyShot(data.Shot);}
  if(data.Format!=FormatV1||data.SourceReplaySha256!=ReplayClip.ExpectedReplaySha256||data.SourceClipSha256!=ReplayClip.ExpectedClipSha256||
     data.SceneSha256!=ReplayClip.ExpectedSceneSha256||data.SourceWindow is null||data.Shot is null||data.SourceWindow.StartMs<0||
     data.SourceWindow.EndMs<=data.SourceWindow.StartMs||data.SourceWindow.EndMs>WholeMatchMs||(clip is not null&&clip.SegmentAt(data.SourceWindow.StartMs)!=data.SourceWindow))
   throw new InvalidDataException("Camera take does not match this validated owned replay.");
  ValidateWindow(data.SourceWindow,data.Shot);ValidateWholeMatch(data.Shot);return CameraMath.CopyShot(data.Shot);
 }
 // Writes one campath as a v2 file (temp file + move). An existing file is replaced only when overwrite is set.
 public static string SaveShot(string path,CameraShot shot,bool overwrite=false)
 {
  var copy=CameraMath.CopyShot(shot);ValidateWholeMatch(copy);var full=Path.GetFullPath(path);
  if(!overwrite&&(File.Exists(full)||Directory.Exists(full)))throw new IOException("A campath file already exists at this path.");
  Directory.CreateDirectory(Path.GetDirectoryName(full)!);
  var id=Identity();var data=new Saved(FormatV2,id.Replay,id.Clip,id.Scene,id.Window,copy);
  var temporary=full+"."+Guid.NewGuid().ToString("N")+".partial";
  try{File.WriteAllText(temporary,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,full,overwrite);}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
  return full;
 }
 void Validate(CameraShot value)
 {
  if(wholeMatch){ValidateWholeMatch(value);return;}
  ValidateWindow(window,value);
 }
 static void ValidateWindow(ReplaySegment window,CameraShot value)
 {
  if(!Guid.TryParse(value.Id,out _)||string.IsNullOrWhiteSpace(value.Name)||value.Keys.Count is <2 or >100||
     value.Keys[0].TimeMs<window.StartMs||value.Keys[^1].TimeMs>window.EndMs||
     value.Keys[^1].TimeMs-value.Keys[0].TimeMs>10_000||value.Keys[0].Cut)
   throw new InvalidDataException("Camera take must stay within one validated window for at most ten seconds.");
  long previous=-1;
  foreach(var key in value.Keys)
  {
   if(!Guid.TryParse(key.Id,out _)||key.TimeMs<=previous||key.TimeMs<window.StartMs||key.TimeMs>window.EndMs)
    throw new InvalidDataException("Camera keys must be ordered and source-gated.");
   CameraMath.ValidatePose(new(key.X,key.Y,key.Z,key.Yaw,key.Pitch,key.Roll,key.Fov));previous=key.TimeMs;
  }
 }
 const string WholeMatchRefusal="This is a whole-match campath (format 2). Open it in the Shot camera campath list; the camera take window edits one replay window only.";
 public PreviewBridge CreateBridge()=>wholeMatch?throw new InvalidDataException(WholeMatchRefusal):new()
 {
  Refresh=()=>Shot,
  Capture=(time,pose,cut)=>Capture(time,pose,cut),
  Save=Save,
  Export=async(owner,progress,cancellation)=>
  {
   var picker=new Microsoft.Win32.OpenFolderDialog{Title="Export authored replay camera PNGs to a parent folder"};
   if(picker.ShowDialog(owner)!=true)return null;
   var output=Path.Combine(picker.FolderName,"MVM Camera Take "+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
   return await ExportToAsync((NativeStageWindow)owner,output,24,progress,cancellation);
  },
  Delete=Delete,
  EditableRange=()=>(Math.Max(window.StartMs,shot.Keys[^1].TimeMs-10_000),Math.Min(window.EndMs,shot.Keys[0].TimeMs+10_000)),
  ExportTo=async(owner,folder,fps,progress,cancellation)=>
  {
   var output=Path.Combine(folder,"MVM Camera Take "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
   return await ExportToAsync((NativeStageWindow)owner,output,fps,progress,cancellation);
  }
 };
 // Remove the key at this time. A take keeps at least two keys; the first key can never be a hard cut.
 // A whole-match (v2) campath may become empty.
 public CameraShot Delete(long time)
 {
  var next=Shot;var key=next.Keys.FirstOrDefault(k=>k.TimeMs==time)??throw new InvalidDataException("There is no key at this time.");
  if(!wholeMatch&&next.Keys.Count<=2)throw new InvalidDataException("A camera take needs at least two keys (start and end).");
  next.Keys.Remove(key);if(next.Keys.Count>0)next.Keys[0].Cut=false;Validate(next);shot=next;return Shot;
 }
 public CameraShot Capture(long time,CameraPose pose,bool cut)
 {
  CameraMath.ValidatePose(pose);if(cut&&wholeMatch)throw new InvalidDataException("Whole-match campaths take no new hard cuts.");var next=Shot;var previous=next.Keys.FirstOrDefault(key=>key.TimeMs==time);
  var key=Key(time,pose);if(previous is not null){key.Id=previous.Id;next.Keys[next.Keys.IndexOf(previous)]=key;}
  else next.Keys.Add(key);
  key.Cut=cut;next.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));Validate(next);shot=next;return Shot;
 }
 public string Save()
 {
  Validate(shot);if(File.Exists(path)&&savedHash!=ProjectSession.Hash(path))throw new IOException("Camera take changed on disk; reopen it before saving.");
  Directory.CreateDirectory(Path.GetDirectoryName(path)!);
  var data=new Saved(wholeMatch?FormatV2:"mvm-replay-camera-take-1",ReplayClip.ExpectedReplaySha256,ReplayClip.ExpectedClipSha256,
   ReplayClip.ExpectedSceneSha256,window,Shot);
  var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";
  try{File.WriteAllText(temporary,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,path,true);}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
  savedHash=ProjectSession.Hash(path);return path;
 }
 public async Task<string> ExportToAsync(NativeStageWindow owner,string directory,int fps,
  Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  if(wholeMatch)throw new InvalidDataException(WholeMatchRefusal);
  Save();var gpu=owner.GpuViewport??throw new InvalidOperationException("A live native GPU preview is required for a replay camera export.");
  await ReplaySequenceExport.RunGpuCinematicAsync(clip,gpu,Shot,path,directory,fps,progress,cancellation);return directory;
 }
}
