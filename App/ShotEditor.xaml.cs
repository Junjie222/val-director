using System.Globalization;
using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;
public partial class ShotEditor : UserControl
{
 ProjectSession? session;string? demoId,shotId,keyId;bool loading=true,draft;long lastSample=0;
 public event Action? Changed;
 public event Action<bool>? ExportBusyChanged;
 public Func<bool>? CanMutate {get;set;}
 CancellationTokenSource? runningExport;
 public bool IsExporting=>runningExport is not null;
 public void CancelCurrentExport()=>runningExport?.Cancel();
 public ShotEditor(){InitializeComponent();loading=false;Refresh();}
 CameraShot? CurrentShot=>session?.Document.Camera.Shots.FirstOrDefault(s=>s.Id==shotId);
 CameraKey? CurrentKey=>CurrentShot?.Keys.FirstOrDefault(k=>k.Id==keyId);
 public void Attach(ProjectSession? next,string? selectedDemo){if(!ReferenceEquals(session,next)){session=next;shotId=next?.Document.Camera.SelectedShotId??next?.Document.Camera.Shots.FirstOrDefault()?.Id;keyId=null;draft=false;SceneScaleField.Text=(next?.Document.Scene?.UnitScale??100).ToString("G",CultureInfo.InvariantCulture);Refresh();}demoId=selectedDemo;UpdateButtons();}
 void UpdateButtons()
 {
  var demo=session?.Document.Demos.FirstOrDefault(d=>d.Id==demoId);NewShotButton.IsEnabled=demo is not null;UndoButton.IsEnabled=session?.CanUndoCamera==true;RedoButton.IsEnabled=session?.CanRedoCamera==true;
  var source=session?.Document.Demos.FirstOrDefault(d=>d.Id==CurrentShot?.DemoId)??demo;
  ContextLabel.Text=source is null?"Select an imported replay to create a local path.":$"{source.DisplayName}  |  {source.DurationLabel}  |  manual project values";
  var wasLoading=loading;loading=true;Timeline.Maximum=Math.Max(1,Math.Min(86_400_000,source?.Metadata.DurationMs??5000));Timeline.IsEnabled=CurrentShot is not null;SampleButton.IsEnabled=CurrentShot is not null;NameField.IsEnabled=CurrentShot is not null;loading=wasLoading;DrawMarkers();
  SceneLabel.Text=session?.Document.Scene is SceneReference scene?$"Scene: {scene.Name} | scale {scene.UnitScale:G} | static imported content":"No scene imported. Import a self-contained static GLB with embedded PNG/JPEG textures.";
  FrameSceneButton.IsEnabled=session?.Document.Scene is not null&&demo is not null;PreviewSceneButton.IsEnabled=session?.Document.Scene is not null&&CurrentShot is not null;
  ExportSceneButton.IsEnabled=session?.Document.Scene is not null&&CurrentShot is not null;
 }
 void MarkerSizeChanged(object sender,SizeChangedEventArgs args)=>DrawMarkers();
 void DrawMarkers()
 {
  KeyMarkers.Children.Clear();if(CurrentShot is not CameraShot shot)return;
  foreach(var key in shot.Keys){var marker=new System.Windows.Shapes.Rectangle{Width=key.Id==keyId?3:2,Height=7,Fill=(System.Windows.Media.Brush)FindResource(key.Id==keyId?"Accent":"Muted")};Canvas.SetLeft(marker,Math.Clamp(key.TimeMs/Timeline.Maximum,0,1)*Math.Max(0,KeyMarkers.ActualWidth-3));KeyMarkers.Children.Add(marker);}
 }
 void TimelineChanged(object sender,RoutedPropertyChangedEventArgs<double> args)
 {
  if(loading)return;if(!TryCommitDraft()){loading=true;Timeline.Value=Math.Clamp(lastSample,0,Timeline.Maximum);loading=false;return;}
  SampleTime.Text=Math.Round(args.NewValue).ToString(CultureInfo.InvariantCulture);Sample(sender,new RoutedEventArgs());
 }
 void Refresh()
 {
  loading=true;ShotList.ItemsSource=session?.Document.Camera.Shots;ShotList.SelectedItem=CurrentShot;var shot=CurrentShot;KeyList.ItemsSource=shot?.Keys;
  keyId=shot?.Keys.FirstOrDefault(k=>k.Id==keyId)?.Id??shot?.Keys.FirstOrDefault()?.Id;KeyList.SelectedItem=CurrentKey;var key=CurrentKey;KeyForm.IsEnabled=key is not null;ApplyButton.IsEnabled=key is not null;RevertButton.IsEnabled=key is not null;NameField.Text=shot?.Name??"";EasePathField.IsEnabled=shot is not null;EasePathField.IsChecked=shot?.Interpolation==CameraInterpolation.EaseInOut;
  string Number(double? value)=>value?.ToString("G17",CultureInfo.InvariantCulture)??"";
  TimeField.Text=key?.TimeMs.ToString(CultureInfo.InvariantCulture)??"";XField.Text=Number(key?.X);YField.Text=Number(key?.Y);ZField.Text=Number(key?.Z);YawField.Text=Number(key?.Yaw);PitchField.Text=Number(key?.Pitch);RollField.Text=Number(key?.Roll);FovField.Text=Number(key?.Fov);CutField.IsChecked=key?.Cut==true;CutField.IsEnabled=key is not null&&shot!.Keys[0].Id!=key.Id;loading=false;draft=false;UpdateButtons();
 }
 void DraftChanged(object sender,TextChangedEventArgs args){if(!loading&&CurrentKey is not null){draft=true;Feedback.Text="Unapplied fields. Apply or Save validates them; Revert fields discards this draft.";}}
 void CutChanged(object sender,RoutedEventArgs args){if(!loading&&CurrentKey is not null)draft=true;}
 void EaseChanged(object sender,RoutedEventArgs args)
 {
  if(loading||CurrentShot is not CameraShot target)return;var selected=EasePathField.IsChecked==true?CameraInterpolation.EaseInOut:CameraInterpolation.Linear;
  if(!TryCommitDraft()){loading=true;EasePathField.IsChecked=target.Interpolation==CameraInterpolation.EaseInOut;loading=false;return;}
  try{session!.EditCamera(state=>state.Shots.First(s=>s.Id==target.Id).Interpolation=selected);Refresh();Changed?.Invoke();Feedback.Text=selected==CameraInterpolation.EaseInOut?"Ease in/out selected. The camera stops at each key; cuts stay exact. Save to retain it.":"Linear interpolation selected. Save to retain it.";}catch(Exception error){Refresh();Feedback.Text=error.Message;}
 }
 public bool TryCommitDraft()
 {
  if(!draft)return true;
  try{var old=CurrentKey??throw new InvalidDataException("Select a keyframe.");var selectedShot=CurrentShot!;double Number(TextBox field)=>double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:throw new InvalidDataException("Enter finite numbers using a decimal point.");if(!long.TryParse(TimeField.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var time))throw new InvalidDataException("Time must be whole milliseconds.");var key=new CameraKey{Id=old.Id,TimeMs=time,X=Number(XField),Y=Number(YField),Z=Number(ZField),Yaw=Number(YawField),Pitch=Number(PitchField),Roll=Number(RollField),Fov=Number(FovField),Cut=CutField.IsChecked==true};session!.EditCamera(state=>{var shot=state.Shots.First(s=>s.Id==selectedShot.Id);shot.Name=NameField.Text.Trim();shot.Keys[shot.Keys.FindIndex(k=>k.Id==key.Id)]=key;});Refresh();Changed?.Invoke();Feedback.Text="Validated local values applied. Save the project to retain them.";return true;}catch(Exception error){Feedback.Text=error.Message+" Draft retained; correct it or use Revert fields.";return false;}
 }
 void ShotSelected(object sender,SelectionChangedEventArgs args){if(loading)return;var next=(ShotList.SelectedItem as CameraShot)?.Id;if(next==shotId)return;if(!TryCommitDraft()){loading=true;ShotList.SelectedItem=CurrentShot;loading=false;return;}shotId=next;keyId=null;session?.SelectShot(next);Refresh();Changed?.Invoke();}
 void KeySelected(object sender,SelectionChangedEventArgs args){if(loading)return;var next=(KeyList.SelectedItem as CameraKey)?.Id;if(next==keyId)return;if(!TryCommitDraft()){loading=true;KeyList.SelectedItem=CurrentKey;loading=false;return;}keyId=next;Refresh();}
 void Act(Action action){if(!TryCommitDraft())return;try{action();Refresh();Changed?.Invoke();}catch(Exception error){Feedback.Text=error.Message;}}
 void NewShot(object sender,RoutedEventArgs args)=>Act(()=>{var demo=session?.Document.Demos.FirstOrDefault(d=>d.Id==demoId)??throw new InvalidDataException("Select an imported replay in the library first.");var shot=CameraMath.CreateShot(demo,$"Shot {session!.Document.Camera.Shots.Count+1}");session.EditCamera(state=>{state.Shots.Add(shot);state.SelectedShotId=shot.Id;});shotId=shot.Id;keyId=shot.Keys[0].Id;Feedback.Text="Two keys created at 0 and up to 5000 ms. Both poses are manual zeros until edited.";});
 void DeleteShot(object sender,RoutedEventArgs args)=>Act(()=>{if(CurrentShot is null)return;session!.EditCamera(state=>{state.Shots.RemoveAll(s=>s.Id==shotId);state.SelectedShotId=state.Shots.FirstOrDefault()?.Id;});shotId=session.Document.Camera.SelectedShotId;keyId=null;});
 void AddKey(object sender,RoutedEventArgs args)=>Act(()=>{var shot=CurrentShot??throw new InvalidDataException("Create or select a shot.");var demo=session!.Document.Demos.First(d=>d.Id==shot.DemoId);var last=shot.Keys[^1];if(last.TimeMs>=demo.Metadata.DurationMs)throw new InvalidDataException("No room after the last key. Edit its time first.");var key=new CameraKey{Id=Guid.NewGuid().ToString("D"),TimeMs=Math.Min(last.TimeMs+1000,demo.Metadata.DurationMs),X=last.X,Y=last.Y,Z=last.Z,Yaw=last.Yaw,Pitch=last.Pitch,Roll=last.Roll,Fov=last.Fov};session.EditCamera(state=>state.Shots.First(s=>s.Id==shot.Id).Keys.Add(key));keyId=key.Id;});
 void DeleteKey(object sender,RoutedEventArgs args)=>Act(()=>{var shot=CurrentShot??throw new InvalidDataException("Select a shot.");if(shot.Keys.Count<=2)throw new InvalidDataException("A shot needs at least two keys.");session!.EditCamera(state=>{var keys=state.Shots.First(s=>s.Id==shot.Id).Keys;keys.RemoveAll(k=>k.Id==keyId);keys[0].Cut=false;});keyId=null;});
 void Undo(object sender,RoutedEventArgs args)=>Act(()=>{session?.UndoCamera();shotId=session?.Document.Camera.SelectedShotId??session?.Document.Camera.Shots.FirstOrDefault()?.Id;});
 void Redo(object sender,RoutedEventArgs args)=>Act(()=>{session?.RedoCamera();shotId=session?.Document.Camera.SelectedShotId??session?.Document.Camera.Shots.FirstOrDefault()?.Id;});
 void Apply(object sender,RoutedEventArgs args)=>TryCommitDraft();
 void Revert(object sender,RoutedEventArgs args){Refresh();Feedback.Text="Draft fields reverted; committed data/history unchanged.";}
 void OpenOriginalStage(object sender,RoutedEventArgs args){if(!TryCommitDraft())return;try{var shot=CurrentShot??throw new InvalidDataException("Author or select a path first.");new NativeStageWindow(shot){Owner=Window.GetWindow(this)}.Show();}catch(Exception error){Feedback.Text=error.Message;}}
 public void RefreshScene(){if(session?.Document.Scene is SceneReference scene)SceneScaleField.Text=scene.UnitScale.ToString("G",CultureInfo.InvariantCulture);UpdateButtons();}
 async Task<GltfScene> LoadSceneForEditorAsync()
 {
  if(CanMutate?.Invoke()==false)throw new InvalidDataException("Wait for the current project operation.");var project=session??throw new InvalidDataException("Open a project first.");IsEnabled=false;ExportBusyChanged?.Invoke(true);Feedback.Text="Loading imported scene...";
  try{return await project.LoadImportedSceneAsync();}finally{IsEnabled=true;ExportBusyChanged?.Invoke(false);}
 }
 async void FrameScene(object sender,RoutedEventArgs args)
 {
  if(!TryCommitDraft())return;try{var demo=session?.Document.Demos.FirstOrDefault(d=>d.Id==demoId)??throw new InvalidDataException("Select an imported replay in the library first.");var scene=await LoadSceneForEditorAsync();var shot=scene.FrameShot(demo);session!.EditCamera(state=>{state.Shots.Add(shot);state.SelectedShotId=shot.Id;});shotId=shot.Id;keyId=shot.Keys[0].Id;Refresh();Changed?.Invoke();Feedback.Text="Editable framing path created from imported bounds. This is authored camera data, not a captured game view.";}catch(Exception error){Feedback.Text=error.Message;}
 }
 internal PreviewBridge CreatePreviewBridge(string targetId)
 {
  var project=session??throw new InvalidDataException("Open a project first.");var reference=project.Document.Scene??throw new InvalidDataException("Import a scene first.");var hash=reference.Sha256;var scale=reference.UnitScale;
  void Scope(){if(!ReferenceEquals(project,session)||session.Document.Scene?.Sha256!=hash||session.Document.Scene.UnitScale!=scale)throw new InvalidDataException("Project or scene changed. Reopen the preview for the current scene.");if(!project.Document.Camera.Shots.Any(s=>s.Id==targetId))throw new InvalidDataException("This camera path was removed.");if(CanMutate?.Invoke()==false)throw new InvalidDataException("Wait for the current project operation.");if(!TryCommitDraft())throw new InvalidDataException("Correct or revert the workspace's draft fields first.");}
  CameraShot Path(){Scope();return CameraMath.CopyShot(project.Document.Camera.Shots.FirstOrDefault(s=>s.Id==targetId)??throw new InvalidDataException("This camera path was removed."));}
  return new PreviewBridge
  {
   Refresh=Path,
   Capture=(time,pose,cut)=>{Scope();var shot=project.CaptureCameraKey(targetId,time,pose,cut);shotId=shot.Id;keyId=shot.Keys.First(k=>k.TimeMs==time).Id;Refresh();Changed?.Invoke();Feedback.Text="Preview pose captured. Save project to retain this key.";return shot;},
   Save=()=>{Scope();project.Save();Changed?.Invoke();return project.ManifestPath;},
   Export=async(owner,progress,cancellation)=>{Scope();var picker=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a new PNG sequence",Multiselect=false};if(picker.ShowDialog(owner)!=true)return null;cancellation.ThrowIfCancellationRequested();Scope();return await ExportSceneToAsync(picker.FolderName,24,targetId,progress,cancellation);}
  };
 }
 async void PreviewScene(object sender,RoutedEventArgs args){if(!TryCommitDraft())return;try{var scene=await LoadSceneForEditorAsync();var shot=CurrentShot??throw new InvalidDataException("Frame or select a camera path first.");new NativeStageWindow(shot,scene,CreatePreviewBridge(shot.Id)){Owner=Window.GetWindow(this)}.Show();Feedback.Text="Imported scene opened in the local camera studio.";}catch(Exception error){Feedback.Text=error.Message;}}
 internal async Task<string> ExportSceneToAsync(string parent,int fps=24,string? targetId=null,Action<int,int>? progress=null,CancellationToken cancellation=default)
 {
  cancellation.ThrowIfCancellationRequested();if(CanMutate?.Invoke()==false)throw new InvalidDataException("Wait for the current project operation.");if(!TryCommitDraft())throw new InvalidDataException("Correct or revert draft fields first.");
  var project=session??throw new InvalidDataException("Open a project first.");var target=targetId??CurrentShot?.Id??throw new InvalidDataException("Select a camera path.");
  if(!Directory.Exists(parent))throw new DirectoryNotFoundException("Choose an existing parent folder.");
  var directory=Path.Combine(parent,"PNG frames "+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
  if(runningExport is not null)throw new InvalidDataException("Wait for the current export.");runningExport=CancellationTokenSource.CreateLinkedTokenSource(cancellation);IsEnabled=false;ExportBusyChanged?.Invoke(true);
  try{project.SelectShot(target);shotId=target;project.Save();Changed?.Invoke();await NativeStage.ExportSequenceAsync(project.ManifestPath,directory,fps,target,(done,total)=>{Feedback.Text=$"Exporting clean PNGs: {done}/{total}";progress?.Invoke(done,total);},runningExport.Token);Feedback.Text="PNG sequence saved: "+directory;return directory;}
  finally{runningExport.Dispose();runningExport=null;IsEnabled=true;ExportBusyChanged?.Invoke(false);Refresh();Changed?.Invoke();}
 }
 async void ExportScene(object sender,RoutedEventArgs args){try{var picker=new Microsoft.Win32.OpenFolderDialog{Title="Choose a parent folder for a new PNG sequence",Multiselect=false};if(picker.ShowDialog(Window.GetWindow(this))!=true)return;await ExportSceneToAsync(picker.FolderName);}catch(Exception error){Feedback.Text="Export stopped: "+error.Message;}}
 void Sample(object sender,RoutedEventArgs args){if(!TryCommitDraft())return;try{if(!long.TryParse(SampleTime.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var time))throw new InvalidDataException("Sample time must be whole milliseconds.");if(time<0||time>Timeline.Maximum)throw new InvalidDataException("Sample time must stay within the recorded replay duration.");var pose=CameraMath.Sample(CurrentShot??throw new InvalidDataException("Select a shot."),time);lastSample=time;loading=true;Timeline.Value=time;loading=false;SampleOutput.Text=FormattableString.Invariant($"t={time} ms | XYZ {pose.X:0.###}, {pose.Y:0.###}, {pose.Z:0.###}\nYaw/Pitch/Roll {pose.Yaw:0.###}, {pose.Pitch:0.###}, {pose.Roll:0.###} deg | FOV {pose.Fov:0.###} deg\nLocal calculation only. No game camera is moved.");}catch(Exception error){Feedback.Text=error.Message;}}
}
