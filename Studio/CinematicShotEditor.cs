using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
namespace ValorantMvm;
// Campaths for the shot camera: several named campaths over the whole match, keys dropped while the
// replay keeps playing (Capture), undo/redo by deep JSON copies, and a PNG export. Only the independent authored camera is
// edited; recorded replay state is never changed. The caller's list is edited in place and holds the same shots as Shots.
// Shots/Active are live objects: read them, edit only through this class (an edit replaces the shot objects; re-read after Changed).
sealed partial class CinematicShotEditor
{
 public const int MaxKeys=1000,MaxShots=1000,UndoLimit=100;
 sealed record State(List<CameraShot> Shots,string ActiveId);
 readonly IList<CameraShot> shots;readonly ReadOnlyCollection<CameraShot> view;readonly string demo;readonly long duration;readonly Func<long,ReplayFrame> world;
 readonly List<string> undo=[],redo=[];string activeId;
 readonly Func<int,long,string,BoneCameraFrame?>? boneFrameAt;
 public CinematicShotEditor(IList<CameraShot> shots,string demoId,long durationMs,Func<long,ReplayFrame> worldAt)
 {
  ArgumentNullException.ThrowIfNull(shots);ArgumentNullException.ThrowIfNull(worldAt);
  if(!CampathRenderInfo.Sha256(demoId))throw new InvalidDataException("Cameras need the replay identity (its lowercase SHA-256).");
  if(durationMs<1||durationMs>86_400_000)throw new InvalidDataException("Camera range must be 1 ms to 24 hours.");
  if(shots.IsReadOnly)throw new ArgumentException("The camera list must be editable: the editor edits the project's list in place.",nameof(shots));
  this.shots=shots;view=new(shots);demo=demoId;duration=durationMs;world=worldAt;
  Check(this.shots);
  // Projects from before say "Campath 1" where the app named the camera itself; a name someone typed stays.
  foreach(var shot in this.shots)if(OldName().Match(shot.Name) is {Success:true} old&&"Camera "+old.Groups[1].Value is var name&&this.shots.All(s=>s.Name!=name))shot.Name=name;
  if(this.shots.Count==0)this.shots.Add(Empty(NextName(this.shots)));activeId=this.shots[0].Id;
 }
 public IReadOnlyList<CameraShot> Shots=>view;
 internal CinematicShotEditor(IList<CameraShot> shots,string demoId,long durationMs,Func<long,ReplayFrame> worldAt,Func<int,long,string,BoneCameraFrame?> frameAt):this(shots,demoId,durationMs,worldAt){boneFrameAt=frameAt;}
 public bool AttachmentResolved {get;private set;}
 public void SetBoneAttachment(BoneCameraAttachment? attachment,CameraPose? fallback=null)
 {
  BoneCamera.Validate(attachment);if(fallback is not null)CameraMath.ValidatePose(fallback);Edit((list,active)=>{active.BoneAttachment=attachment;active.BoneFallback=attachment is null?null:fallback??active.BoneFallback;pendingMessage=attachment is null?"Bone camera detached; authored keys retained.":$"{active.Name}: attached to player {attachment.PlayerIndex+1}, {attachment.Bone}.";return 0;});
 }
 public CameraShot Active=>shots.First(s=>s.Id==activeId);
 public int ActiveIndex=>shots.IndexOf(Active);
 public long DurationMs=>duration;
 public bool CanUndo=>undo.Count>0;public bool CanRedo=>redo.Count>0;
 public int UndoDepth=>undo.Count;
 // New undoable edits so far (Undo/Redo do not count): the studio orders campath and scene-key undo by it.
 public int Edits {get;private set;}
 // The key the last Capture/MoveKey touched (keeps a timeline selection after re-sorting) and a status line for the UI.
 public string? LastKeyId {get;private set;}
 string message="";
 public string LastMessage {get=>message;private set{message=value;MessageChanged?.Invoke();}}
 // Folder the latest ExportAsync call created, also when it was cancelled or failed part-way (finished frames are kept, no
 // proof.json); null when that call created no folder.
 public string? LastExportFolder {get;private set;}
 // Changed: the campaths, the active campath or its keys changed (refresh lists and the timeline). MessageChanged: LastMessage was
 // set, also by outcomes that change nothing ("No change.", a refused move, a missed delete, a refused render), which raise no Changed.
 public event Action? Changed;
 public event Action? MessageChanged;
 // The first edit of a session loads the project format and this class's code, which took 80-300 ms at the first key a user dropped in flight.
 // A throwaway editor does that beforehand, away from the UI thread.
 internal static void Warm()
 {
  var e=new CinematicShotEditor([],new string('0',64),10_000,_=>throw new InvalidOperationException("Not rendered."));
  for(var i=0;i<3;i++)e.CaptureView(1000+i*1000,new(i*10,0,0,i,0,0,103),false,new(0,0,0,0,0,0,103));e.Undo();GpuWorldRenderer.BuildCampathLines(e.Shots,e.Active.Id,0);
 }
 CameraShot Empty(string name)=>new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=demo,Keys=[],Interpolation=CameraInterpolation.Cinematic};
 [GeneratedRegex(@"^(?:Camera|Campath) (\d{1,6})$")] private static partial Regex CampathName();
 [GeneratedRegex(@"^Campath (\d{1,6}(?: copy)?)$")] private static partial Regex OldName();
 static string NextName(IEnumerable<CameraShot> list)=>"Camera "+(list.Select(s=>CampathName().Match(s.Name)).Where(m=>m.Success).Select(m=>int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max()+1);
 static string CleanName(string? name)
 {var clean=(name??"").Trim();if(clean.Length is 0 or >128)throw new InvalidDataException("A camera name needs 1-128 characters.");return clean;}
 void Check(IList<CameraShot> list)
 {
  if(list.Count>MaxShots)throw new InvalidDataException("A project holds at most 1,000 cameras.");
  var ids=new HashSet<string>();var keyIds=new HashSet<string>();
  foreach(var shot in list)
  {
   CameraMath.ValidateDraft(shot,duration);
   if(shot.DemoId!=demo)throw new InvalidDataException("A camera belongs to a different replay.");
   if(!ids.Add(shot.Id)||shot.Keys.Any(k=>!keyIds.Add(k.Id)))throw new InvalidDataException("Camera and key IDs must be unique across the project.");
  }
 }
 string Snapshot()=>JsonSerializer.Serialize(new State(shots.ToList(),activeId));
 void Apply(State state){shots.Clear();foreach(var shot in state.Shots)shots.Add(shot);activeId=state.ActiveId;}
 // Every edit runs on a deep copy; it commits only when the result validates and differs from the current state.
 // The closure reports through selectAfter/pendingKey/pendingMessage, which apply only when the edit validates; a valid edit that
 // changes nothing shows unchangedMessage ("No change." unless the closure says why) instead of pendingMessage.
 // `gesture` marks the steps of one drag: together they are one undo step, and CancelGesture takes them back.
 T Edit<T>(Func<List<CameraShot>,CameraShot,T> change,object? gesture=null)
 {
  selectAfter=pendingKey=unchangedMessage=null;pendingMessage="";
  var before=Snapshot();var work=JsonSerializer.Deserialize<State>(before)!;var active=work.Shots.First(s=>s.Id==work.ActiveId);
  var result=change(work.Shots,active);var nextActive=work.Shots.Any(s=>s.Id==selectAfter)?selectAfter!:work.Shots.Any(s=>s.Id==active.Id)?active.Id:work.Shots[0].Id;
  // A legacy hard cut that becomes the first key (moved ahead of it, or the key before it deleted) cannot cut; say so.
  var cleared=work.Shots.Count(s=>s.Keys.Count>0&&s.Keys[0].Cut);foreach(var shot in work.Shots)if(shot.Keys.Count>0)shot.Keys[0].Cut=false;
  Check(work.Shots);var next=new State(work.Shots,nextActive);if(pendingKey is not null)LastKeyId=pendingKey;
  if(JsonSerializer.Serialize(next)==before){LastMessage=unchangedMessage??"No change.";return result;}
  var going=gesture is not null&&ReferenceEquals(gesture,drag)&&undo.Count>0;drag=gesture;redo.Clear();Apply(next);if(!going){undo.Add(before);if(undo.Count>UndoLimit)undo.RemoveAt(0);Edits++;}
  LastMessage=cleared>0?pendingMessage+" The hard cut on the new first key was removed (a first key cannot cut); Undo restores it.":pendingMessage;Changed?.Invoke();return result;
 }
 object? drag;
 internal void CancelGesture(object gesture){if(!ReferenceEquals(gesture,drag)||undo.Count==0)return;drag=null;Apply(JsonSerializer.Deserialize<State>(undo[^1])!);undo.RemoveAt(undo.Count-1);Edits--;LastMessage="Drag cancelled: nothing changed.";Changed?.Invoke();}
 internal void SetLookAt(CameraLookAt? look,string name,object? gesture=null)
 {look?.Validate();Edit((list,active)=>{active.LookAt=look;pendingMessage=look is null?$"{active.Name} looks along its keys again.":$"{active.Name} looks at {name}.";return 0;},gesture);}
 string? selectAfter,pendingKey,unchangedMessage;string pendingMessage="";
 public void Select(string id)
 {
  if(!shots.Any(s=>s.Id==id))throw new InvalidDataException("That camera is no longer in this project.");
  if(id==activeId)return;activeId=id;LastMessage=$"{Active.Name} selected.";Changed?.Invoke();
 }
 public CameraShot NewShot(string? name=null)
 {
  var clean=name is null?null:CleanName(name);
  return Edit((list,active)=>{var shot=Empty(clean??NextName(list));list.Insert(list.IndexOf(active)+1,shot);selectAfter=shot.Id;pendingMessage=$"{shot.Name} created. Drop keys with the Add key binding while the replay plays.";return shot;});
 }
 public void Duplicate()=>Edit((list,active)=>
 {
  var copy=CameraMath.CopyShot(active);copy.Id=Guid.NewGuid().ToString("D");foreach(var key in copy.Keys)key.Id=Guid.NewGuid().ToString("D");
  copy.Name=(active.Name+" copy").Length<=128?active.Name+" copy":active.Name[..123]+" copy";list.Insert(list.IndexOf(active)+1,copy);selectAfter=copy.Id;
  pendingMessage=$"{copy.Name} created.";return 0;
 });
 // Deleting the only campath leaves a fresh empty "Campath 1"; when it already is one, nothing changes (no undo step).
 public void DeleteActive()
 {
  var lone=Active;if(shots.Count==1&&lone.Keys.Count==0&&lone.BoneAttachment is null&&lone.LookAt is null&&lone.Interpolation==CameraInterpolation.Cinematic&&lone.Name==NextName([]))
  {LastMessage=$"No change: {lone.Name} is the only camera and already empty.";return;}
  Edit((list,active)=>
  {
   var index=list.IndexOf(active);list.Remove(active);if(list.Count==0)list.Add(Empty(NextName(list)));
   selectAfter=list[Math.Min(index,list.Count-1)].Id;pendingMessage=$"{active.Name} deleted. Undo restores it.";return 0;
  });
 }
 public void Rename(string name){var clean=CleanName(name);Edit((list,active)=>{active.Name=clean;pendingMessage=$"Renamed to {clean}.";return 0;});}
 // Spline smooths the whole path; switching an older take to Spline turns its hard cuts into ordinary keys (undoable).
 public void SetInterpolation(CameraInterpolation mode)
 {
  if(!Enum.IsDefined(mode))throw new InvalidDataException("Camera interpolation mode is unsupported.");
  Edit((list,active)=>
  {
   var cuts=mode is CameraInterpolation.Spline or CameraInterpolation.Cinematic?active.Keys.Count(k=>k.Cut):0;active.Interpolation=mode;if(cuts>0)foreach(var key in active.Keys)key.Cut=false;
   pendingMessage=$"{active.Name}: {mode} interpolation."+(cuts==0?"":cuts==1?" Its hard cut is now an ordinary key; Undo restores it.":$" Its {cuts} hard cuts are now ordinary keys; Undo restores them.");return 0;
  });
 }
 // Adds an imported campath (for example ReplayCinematicTake.ImportShot); colliding IDs are replaced by new ones.
 public CameraShot Add(CameraShot imported)
 {
  var copy=CameraMath.CopyShot(imported);if(copy.DemoId!=demo)throw new InvalidDataException("This camera belongs to a different replay.");
  CameraMath.ValidateDraft(copy,duration);
  return Edit((list,active)=>
  {
   var ids=list.Select(s=>s.Id).ToHashSet();var keyIds=list.SelectMany(s=>s.Keys).Select(k=>k.Id).ToHashSet();
   if(ids.Contains(copy.Id))copy.Id=Guid.NewGuid().ToString("D");foreach(var key in copy.Keys)if(!keyIds.Add(key.Id))key.Id=Guid.NewGuid().ToString("D");
   list.Add(copy);selectAfter=copy.Id;pendingMessage=$"{copy.Name} added with {copy.Keys.Count} keys.";return copy;
  });
 }
 static CameraKey NewKey(long time,CameraPose pose)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=time,X=pose.X,Y=pose.Y,Z=pose.Z,Yaw=pose.Yaw,Pitch=pose.Pitch,Roll=pose.Roll,Fov=pose.Fov,Cut=false};
 // Following an attachment already includes its angular offset. Capture the underlying authored view so a new key cannot apply it twice.
 public void CaptureView(long timeMs,CameraPose visiblePose,bool following,CameraPose emptyFallback)=>Capture(timeMs,AuthoredView(timeMs,visiblePose,following,emptyFallback));
 // Replace selected key with the visible view, with the same attachment rule as CaptureView.
 public bool ReplaceKeyView(string keyId,long timeMs,CameraPose visiblePose,bool following,CameraPose emptyFallback)=>ReplaceKey(keyId,AuthoredView(timeMs,visiblePose,following,emptyFallback));
 CameraPose AuthoredView(long timeMs,CameraPose visiblePose,bool following,CameraPose emptyFallback)
 {
  CameraMath.ValidatePose(visiblePose);
  return following&&Active.BoneAttachment is not null?BoneCameraPath.BasePose(Active,timeMs,emptyFallback) with{Fov=visiblePose.Fov}:visiblePose;
 }
 public void SetFollowedLens(long timeMs,double fov,CameraPose emptyFallback)
 {
  if(Active.BoneAttachment is null)throw new InvalidOperationException("No bone camera is attached.");
  var pose=BoneCameraPath.BasePose(Active,timeMs,emptyFallback) with{Fov=fov};CameraMath.ValidatePose(pose);
  if(Active.Keys.Count==0)SetBoneAttachment(Active.BoneAttachment,pose);else Capture(timeMs,pose);
 }
 static int Nearest(List<CameraKey> keys,long time,long tolerance)
 {var best=-1;long gap=long.MaxValue;for(var i=0;i<keys.Count;i++){var d=Math.Abs(keys[i].TimeMs-time);if(d<=tolerance&&d<gap){gap=d;best=i;}}return best;}
 // Drops a key at the replay time with this view. A key within snapMs is re-posed in place (keeps its time and ID).
 public void Capture(long timeMs,CameraPose pose,long snapMs=16)
 {
  CameraMath.ValidatePose(pose);if(timeMs<0||timeMs>duration)throw new InvalidDataException($"Keys must lie within the match (0-{duration/1000d:0.000} s).");
  if(snapMs<0)throw new InvalidDataException("Key snapping cannot be negative.");
  Edit((list,active)=>
  {
   var index=Nearest(active.Keys,timeMs,snapMs);
   if(index>=0){var old=active.Keys[index];var key=NewKey(old.TimeMs,pose);key.Id=old.Id;active.Keys[index]=key;pendingKey=key.Id;pendingMessage=$"Key {index+1} at {old.TimeMs/1000d:0.000} s re-captured. Replay keeps playing.";return 0;}
   if(active.Keys.Count>=MaxKeys)throw new InvalidDataException("A camera holds at most 1,000 keys.");
   var added=NewKey(timeMs,pose);active.Keys.Add(added);active.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));pendingKey=added.Id;
   pendingMessage=$"Key {active.Keys.IndexOf(added)+1} of {active.Keys.Count} captured at {timeMs/1000d:0.000} s. Replay keeps playing.";return 0;
  });
 }
 // Replace selected key: writes a view into one key of the active campath by its ID, keeping its time, ID and cut. One undo step; false
 // when the key is not in the active campath or already has this view (nothing recorded).
 public bool ReplaceKey(string keyId,CameraPose pose)
 {
  CameraMath.ValidatePose(pose);var index=Active.Keys.FindIndex(k=>k.Id==keyId);if(index<0){LastMessage="That key is not in the active camera.";return false;}
  var edits=Edits;
  Edit((list,active)=>
  {
   var key=active.Keys[index];key.X=pose.X;key.Y=pose.Y;key.Z=pose.Z;key.Yaw=pose.Yaw;key.Pitch=pose.Pitch;key.Roll=pose.Roll;key.Fov=pose.Fov;pendingKey=key.Id;
   pendingMessage=$"Key {index+1} at {key.TimeMs/1000d:0.000} s replaced with the current view.";unchangedMessage=$"Key {index+1} already has this view.";return 0;
  });
  return Edits!=edits;
 }
 public bool DeleteKeyAt(long timeMs,long toleranceMs=16)
 {
  var index=Nearest(Active.Keys,timeMs,Math.Max(0,toleranceMs));if(index<0){LastMessage="No key at this time.";return false;}
  Edit((list,active)=>{var key=active.Keys[index];active.Keys.RemoveAt(index);pendingMessage=$"Key at {key.TimeMs/1000d:0.000} s deleted.";return 0;});return true;
 }
 // Delete a timeline selection by stable IDs, scoped to the active campath, as one undoable edit.
 public int DeleteKeys(IEnumerable<string> keyIds)
 {
  var ids=keyIds.ToHashSet(StringComparer.Ordinal);var count=Active.Keys.Count(k=>ids.Contains(k.Id));
  if(count==0){LastMessage="No selected camera keys.";return 0;}
  return Edit((list,active)=>{var removed=active.Keys.RemoveAll(k=>ids.Contains(k.Id));pendingMessage=$"{removed} camera key{(removed==1?"":"s")} deleted. Undo restores them.";return removed;});
 }
 // Moves a key in time (clamped to the match). Times stay strictly increasing: landing on another key nudges 1 ms forward
 // (backward at the end of the match); keys re-sort, so LastKeyId tracks the moved key.
 public void MoveKey(int index,long newTimeMs)
 {
  var keys=Active.Keys;if(index<0||index>=keys.Count)throw new ArgumentOutOfRangeException(nameof(index),"There is no key at that position.");
  var target=Math.Clamp(newTimeMs,0,duration);if(keys[index].TimeMs==target){LastKeyId=keys[index].Id;LastMessage="No change.";return;}
  Edit((list,active)=>
  {
   var key=active.Keys[index];var original=key.TimeMs;var occupied=active.Keys.Where(k=>k!=key).Select(k=>k.TimeMs).ToHashSet();var time=target;
   while(occupied.Contains(time)&&time<duration)time++;
   if(occupied.Contains(time)){time=target;while(occupied.Contains(time)&&time>0)time--;}
   if(occupied.Contains(time))throw new InvalidDataException("There is no free millisecond for this key.");
   key.TimeMs=time;active.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));pendingKey=key.Id;
   unchangedMessage=$"Key stays at {original/1000d:0.000} s: another key holds {target/1000d:0.000} s and the nearest free time is its own.";
   pendingMessage=time==target?$"Key moved to {time/1000d:0.000} s.":$"Key moved to {time/1000d:0.000} s ({Math.Abs(time-target)} ms from another key's time).";return 0;
  });
 }
 // Moves a selection in time as a block: the spacing between its keys stays. The block stops at the ends of the match, and steps aside by
 // whole milliseconds when one of its keys would land on a key that is not moving. One undo step.
 public bool MoveKeys(IEnumerable<string> keyIds,long deltaMs)
 {
  var ids=keyIds.ToHashSet(StringComparer.Ordinal);var moving=Active.Keys.Where(k=>ids.Contains(k.Id)).Select(k=>k.TimeMs).ToArray();if(moving.Length==0){LastMessage="No selected camera keys.";return false;}
  var others=Active.Keys.Where(k=>!ids.Contains(k.Id)).Select(k=>k.TimeMs).ToHashSet();var delta=FreeOffset(moving,Math.Clamp(deltaMs,-moving[0],duration-moving[^1]),others);var edits=Edits;if(delta==0){LastMessage="No change.";return false;}
  Edit((list,active)=>{foreach(var k in active.Keys)if(ids.Contains(k.Id))k.TimeMs+=delta;active.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));pendingMessage=$"{moving.Length} camera key{(moving.Length==1?"":"s")} moved {(delta<0?"−":"+")}{Math.Abs(delta)/1000d:0.000} s.";return 0;});return Edits!=edits;
 }
 // The offset nearest to the one asked for that puts none of these times on a taken one or outside the match.
 long FreeOffset(long[] times,long wanted,HashSet<long> taken)
 {
  bool Fits(long d)=>times[0]+d>=0&&times[^1]+d<=duration&&times.All(t=>!taken.Contains(t+d));
  for(long step=0;step<=MaxKeys*2;step++){if(Fits(wanted+step))return wanted+step;if(Fits(wanted-step))return wanted-step;}throw new InvalidDataException("There is no room for these keys here.");
 }
 // Copies of the selected keys, in time order. They can go into any campath of any project.
 public CameraKey[] CopyKeys(IEnumerable<string> keyIds){var ids=keyIds.ToHashSet(StringComparer.Ordinal);return JsonSerializer.Deserialize<CameraKey[]>(JsonSerializer.Serialize(Active.Keys.Where(k=>ids.Contains(k.Id))))!;}
 // Pastes copied keys with the first one at timeMs and returns the new IDs. One undo step.
 public string[] PasteKeys(IReadOnlyList<CameraKey> copied,long timeMs)
 {
  if(copied.Count==0)return [];if(Active.Keys.Count+copied.Count>MaxKeys)throw new InvalidDataException("A camera holds at most 1,000 keys.");
  var times=copied.Select(k=>k.TimeMs).ToArray();if(times[^1]-times[0]>duration){LastMessage="The copied keys are longer than this replay.";return [];}
  var offset=FreeOffset(times,Math.Clamp(timeMs-times[0],-times[0],duration-times[^1]),Active.Keys.Select(k=>k.TimeMs).ToHashSet());
  return Edit((list,active)=>
  {
   var added=JsonSerializer.Deserialize<CameraKey[]>(JsonSerializer.Serialize(copied))!;foreach(var k in added){k.Id=Guid.NewGuid().ToString("D");k.TimeMs+=offset;}
   active.Keys.AddRange(added);active.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));pendingKey=added[0].Id;pendingMessage=$"{added.Length} camera key{(added.Length==1?"":"s")} pasted at {added[0].TimeMs/1000d:0.000} s.";return added.Select(k=>k.Id).ToArray();
  });
 }
 // Graph edit: one key's time and view together, as a single undo step. The time follows MoveKey's rule (clamped to the match,
 // nudged a millisecond off a time another key holds); the key keeps its ID and cut. False when nothing changed.
 public bool EditKey(string keyId,long newTimeMs,CameraPose pose)
 {
  CameraMath.ValidatePose(pose);var index=Active.Keys.FindIndex(k=>k.Id==keyId);if(index<0){LastMessage="That key is not in the active camera.";return false;}
  var target=Math.Clamp(newTimeMs,0,duration);var edits=Edits;
  Edit((list,active)=>
  {
   var key=active.Keys[index];var occupied=active.Keys.Where(k=>k!=key).Select(k=>k.TimeMs).ToHashSet();var time=target;
   while(occupied.Contains(time)&&time<duration)time++;
   if(occupied.Contains(time)){time=target;while(occupied.Contains(time)&&time>0)time--;}
   if(occupied.Contains(time))throw new InvalidDataException("There is no free millisecond for this key.");
   key.TimeMs=time;key.X=pose.X;key.Y=pose.Y;key.Z=pose.Z;key.Yaw=pose.Yaw;key.Pitch=pose.Pitch;key.Roll=pose.Roll;key.Fov=pose.Fov;
   active.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));pendingKey=key.Id;
   pendingMessage=$"Key {active.Keys.IndexOf(key)+1} edited in the graph ({time/1000d:0.000} s).";unchangedMessage="Key unchanged.";return 0;
  });
  return Edits!=edits;
 }
 // Retiming the whole active campath (Fit / Scale): each key keeps its ID, pose, cut and place in the order, the campath its
 // interpolation; only times change, by one linear map rounded to whole ms. Rounding collisions are nudged 1 ms apart (forward, then
 // back from hi) so times stay strictly increasing inside lo..hi. One undo step; a refusal (false, LastMessage says why) changes nothing.
 public const double MinScale=0.01,MaxScale=100;
 static string Sec(long ms)=>$"{ms/1000d:0.000} s";
 // Fit: the first key goes to startMs, the last to endMs, the keys between keep their fraction of the span.
 public bool FitToRange(long startMs,long endMs)
 {
  var keys=Active.Keys;if(keys.Count<2){LastMessage="Fit needs a camera with at least two keys.";return false;}
  if(startMs<0||endMs>duration||endMs<=startMs){LastMessage=$"The range {Sec(startMs)} – {Sec(endMs)} must lie within the match (0 – {Sec(duration)}) and end after it starts.";return false;}
  if(endMs-startMs<keys.Count-1){LastMessage=$"{endMs-startMs} ms cannot hold {keys.Count} keys 1 ms apart.";return false;}
  long first=keys[0].TimeMs,last=keys[^1].TimeMs;var ratio=(double)(endMs-startMs)/(last-first);
  return Retime(t=>startMs+(t-first)*ratio,startMs,endMs,(name,_)=>$"{name} fitted to {Sec(startMs)} – {Sec(endMs)}: {keys.Count} keys, timing ×{ratio:0.###}.",$"{Active.Name} already spans {Sec(startMs)} – {Sec(endMs)}.");
 }
 // Scale: every key's distance to pivotMs is multiplied by factor (MinScale..MaxScale). Keys pushed outside the match refuse the scale
 // rather than being clamped, which would change their relative timing.
 public bool ScaleAround(long pivotMs,double factor)
 {
  var keys=Active.Keys;if(keys.Count<2){LastMessage="Scale needs a camera with at least two keys.";return false;}
  if(!double.IsFinite(factor)||factor<MinScale||factor>MaxScale){LastMessage=$"The scale factor must be between {MinScale} and {MaxScale} (2 = twice as long, 0.5 = half as long).";return false;}
  if(pivotMs<0||pivotMs>duration){LastMessage=$"The pivot {Sec(pivotMs)} is outside the match (0 – {Sec(duration)}).";return false;}
  double Map(long t)=>pivotMs+(t-pivotMs)*factor;double lo=Math.Round(Map(keys[0].TimeMs),MidpointRounding.AwayFromZero),hi=Math.Round(Map(keys[^1].TimeMs),MidpointRounding.AwayFromZero);
  if(lo<0||hi>duration){LastMessage=$"Scaling ×{factor:0.###} around {Sec(pivotMs)} would move keys outside the match ({Sec((long)Math.Max(lo,-86_400_000))} – {Sec((long)Math.Min(hi,86_400_000))}; the match is 0 – {Sec(duration)}). Use a smaller factor or move the playhead.";return false;}
  return Retime(Map,0,duration,(name,next)=>$"{name} scaled ×{factor:0.###} around {Sec(pivotMs)}: {Sec(next[0])} – {Sec(next[^1])}.",$"Scaling ×{factor:0.###} leaves the key times as they are.");
 }
 bool Retime(Func<long,double> map,long lo,long hi,Func<string,long[],string> done,string same)
 {
  var times=Active.Keys.Select(k=>k.TimeMs).ToArray();var n=times.Length;var next=new long[n];
  for(var i=0;i<n;i++)next[i]=Math.Clamp((long)Math.Round(map(times[i]),MidpointRounding.AwayFromZero),lo,hi);
  for(var i=1;i<n;i++)if(next[i]<=next[i-1])next[i]=next[i-1]+1;
  if(next[^1]>hi){next[^1]=hi;for(var i=n-2;i>=0;i--)if(next[i]>=next[i+1])next[i]=next[i+1]-1;}
  if(next[0]<lo)throw new InvalidDataException($"{n} keys do not fit 1 ms apart in {Sec(lo)} – {Sec(hi)}.");
  var edits=Edits;
  Edit((list,active)=>{for(var i=0;i<n;i++)active.Keys[i].TimeMs=next[i];pendingMessage=done(active.Name,next);unchangedMessage=same;return 0;});return Edits!=edits;
 }
 // The Scale dialog's text: "2", "0.5", "1,5", "2x", "×0.75", "50%"; null when it is not a finite number.
 public static double? ParseScaleFactor(string? text)
 {
  var t=(text??"").Trim().Replace(',','.');var percent=t.EndsWith('%');t=t.TrimEnd('%').Trim().Trim('x','X','×').Trim();
  if(t.Length==0||!double.TryParse(t,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var v)||!double.IsFinite(v))return null;return percent?v/100:v;
 }
 // The authored camera at a replay time: none without keys, the single key's view, or the sampled path (held outside its keys).
 public CameraPose? PathPose(long timeMs,CameraPose? emptyFallback=null)
 {
  var shot=Active;AttachmentResolved=false;if(shot.Keys.Count==0&&shot.BoneAttachment is null)return null;
  var pose=BoneCameraPath.Sample(shot,Math.Clamp(timeMs,0,86400000),emptyFallback??new(0,0,0,0,0,0,103),boneFrameAt,out var attached);AttachmentResolved=attached;return pose;
 }
 public void Undo(){drag=null;if(undo.Count==0){LastMessage="Nothing to undo.";return;}redo.Add(Snapshot());Apply(JsonSerializer.Deserialize<State>(undo[^1])!);undo.RemoveAt(undo.Count-1);LastMessage="Undone.";Changed?.Invoke();}
 public void Redo(){drag=null;if(redo.Count==0){LastMessage="Nothing to redo.";return;}undo.Add(Snapshot());Apply(JsonSerializer.Deserialize<State>(redo[^1])!);redo.RemoveAt(redo.Count-1);LastMessage="Redone.";Changed?.Invoke();}
 static string FolderName(string name)
 {
  var invalid=Path.GetInvalidFileNameChars();var safe=new string(name.Select(c=>invalid.Contains(c)||char.IsControl(c)?'_':c).ToArray()).Trim().TrimEnd('.');
  return safe.Length==0?"Camera":safe.Length>48?safe[..48].TrimEnd():safe;
 }
 // Renders the active campath from its first to its last key into a NEW folder "<name> <yyyyMMdd-HHmmss>-<6 hex>".
 // Each frame is worldAt(t) with Camera = PathPose(t); renderFrame returns top-down BGRA at RenderSettings.ExportWidth x ExportHeight
 // and must draw the authored camera without the player POV weapon layer. info declares the renderer, any overlay it adds and the
 // world source for proof.json (default: renderer and world undeclared, no scene).
 // Outcome contract (deliberate, like the take export and the still render): it returns the finished folder and never returns null.
 // A refusal or failure throws (InvalidDataException/IOException, or whatever renderFrame throws) and cancellation throws
 // OperationCanceledException; in both cases LastMessage says what happened and LastExportFolder names a folder kept with its finished
 // frames and no proof.json (null when no folder was made). UI callers must catch both.
 // One render at a time: a call made while IsExporting throws InvalidOperationException and leaves the running render alone.
 // restorePreview runs once after every render this call started (finished, failed or cancelled), after its last frame: renderFrame
 // usually moves the live preview (GpuReplayViewport.CaptureExportFrameAsync calls SetReplayFrame); restore it here or right after.
 public bool IsExporting {get;private set;}
 public async Task<string?> ExportAsync(Window owner,string parentFolder,int fps,Action<int,int> progress,CancellationToken ct,
  Func<ReplayFrame,Task<byte[]>> renderFrame,CampathRenderInfo? info=null,Action? restorePreview=null)
 {
  ArgumentNullException.ThrowIfNull(owner);ArgumentNullException.ThrowIfNull(renderFrame);owner.Dispatcher.VerifyAccess();
  if(IsExporting){LastMessage="A camera render is already running; wait for it or cancel it first.";throw new InvalidOperationException(LastMessage);}
  IsExporting=true;LastExportFolder=null;string? created=null;
  try
  {
   var shot=CameraMath.CopyShot(Active);if(shot.Keys.Count<2)throw new InvalidDataException("Add at least two keys to this camera before rendering.");
   if(fps<1||fps>60)throw new InvalidDataException("Camera frame rate must be 1-60 FPS.");if(string.IsNullOrWhiteSpace(parentFolder))throw new InvalidDataException("Choose a render folder.");
   var output=Path.Combine(Path.GetFullPath(parentFolder),$"{FolderName(shot.Name)} {DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
   if(Directory.Exists(output)||File.Exists(output))throw new IOException("The camera render folder already exists.");created=output;
   var renderInfo=info??CampathRenderInfo.Default;if(boneFrameAt is not null)renderInfo=renderInfo with{BoneFrameAt=boneFrameAt};
   await ReplaySequenceExport.RunCampathAsync(shot,world,renderFrame,output,fps,RenderSettings.ExportWidth,RenderSettings.ExportHeight,renderInfo,progress,ct);
   LastExportFolder=output;LastMessage=$"Rendered {shot.Name} to {output}.";return output;
  }
  catch(Exception error)
  {
   if(created is not null&&Directory.Exists(created))LastExportFolder=created;
   static string Kept(string dir){try{return Directory.GetFiles(dir,"frame-*.png").Length.ToString(System.Globalization.CultureInfo.InvariantCulture);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){return "an unknown number of";}}
   var where=LastExportFolder is null?"no frames were written":$"{Kept(LastExportFolder)} finished frames kept in {LastExportFolder} (no proof.json)";
   LastMessage=error is OperationCanceledException?$"Render cancelled; {where}.":$"Render failed: {error.Message} ({where}).";throw;
  }
  finally{IsExporting=false;restorePreview?.Invoke();}
 }
}
