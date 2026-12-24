namespace ValorantMvm;

sealed partial class StudioWindow
{
 CinematicSkinPanel? skinPanel;
 readonly List<List<CineSkinOverride>?> skinUndo=[],skinRedo=[];
 internal void ChooseSkin(string weapon,string? key)
 {
  if(rendering)return;
  if(key is not null&&CinematicSkinCatalog.ResolveKey(weapon,key) is null)throw new InvalidDataException("This skin is not available for that weapon.");
  if(SelectedActor is {Actor:{ } actor} target)
  {
   EditActorSkins(target,CinematicSkins.Set(actor.SkinOverrides,0,weapon,key));
   return;
  }
  EditSkins(CinematicSkins.Set(project.SkinOverrides,player,weapon,key));
  Note(key is null?"Recorded skin restored.":CinematicSkins.WeaponName(weapon)+" skin set for "+match.Players[player].Label+".");
 }
 void EditActorSkins(SceneObject target,List<CineSkinOverride>? choices)
 {
  var before=RenderSettings.Composition;
  var updated=target with{Actor=target.Actor! with{SkinOverrides=choices}};
  var objects=before.Objects!.Select(o=>o.Id==target.Id?updated:o).ToArray();
  if(sceneKeys.EditObjects(before,before with{Objects=objects},"Changed weapon skins for "+target.Name+".")){dirty=true;skinPanel?.Sync();Refresh();}
 }
 // The take shows the picture and the properties; the campath list is not part of it.
 internal void HideOutlinerForTour(){outlinerShown=outlinerInPlayer=false;SyncPanelSizes();UpdateLayout();}
 // The picture's place in the window as x, y, width and height, each as a part of the window's width.
 internal double[] ViewportForTour(){var root=(System.Windows.FrameworkElement)Content;var s=gpu.RenderSurface;var r=s.TransformToAncestor(root).TransformBounds(new System.Windows.Rect(0,0,s.ActualWidth,s.ActualHeight));return [r.X/root.ActualWidth,r.Y/root.ActualWidth,r.Width/root.ActualWidth,r.Height/root.ActualWidth];}
 // The replay's own sounds as this player hears them, for the take's sound track.
 internal async Task<object?> SoundForTour(string file,int who,long start,long end)
 {
  if(nativeAudioSession is not { } native)return new{Problem=nativeAudioProblem??gunSoundText??"No replay sounds for this replay."};
  long Frame(long ms)=>ms*native.TimelineSampleRate/1000;
  var plan=new NativeAudioRenderPlan(Frame(start),Math.Min(native.DurationFrames,Frame(end)),48_000,(end-start)*48){Listener=NativeListenerForCamera(false,who,_=>null,"tour"),Mix=AudioMix.Default};
  var made=await NativeAudioWaveRenderer.RenderAsync(native,plan,file);return new{made.DurationSeconds,made.PeakAmplitude,made.AudibleFrames,Events=made.ContributingEventIds.Count};
 }
 internal void ResetTourSkins()=>ResetPlayerSkins();internal void HideTourTags()=>ChangeTags(false);internal bool CrosshairForTour(byte[] px,int w,int h,ReplayFrame f)=>DrawCrosshair(px,w,h,f);internal ReplayFrame ExactForTour(int who,double ms)=>PovFrameExact(who,ms);
 void ResetPlayerSkins()
 {
  if(rendering)return;
  if(SelectedActor is { } actor){EditActorSkins(actor,null);return;}
  var remaining=project.SkinOverrides?.Where(s=>s.Player!=player).ToList();EditSkins(remaining is {Count:>0}?remaining:null);Note("Recorded skins restored for this player.");
 }
 static List<CineSkinOverride>? CopySkins(List<CineSkinOverride>? list)=>list is null?null:[..list];
 void EditSkins(List<CineSkinOverride>? next)
 {
  if((project.SkinOverrides??[]).SequenceEqual(next??[]))return;
  skinUndo.Add(CopySkins(project.SkinOverrides));if(skinUndo.Count>UndoOrderLimit)skinUndo.RemoveAt(0);skinRedo.Clear();NoteUndoable(4);
  project.SkinOverrides=next;dirty=true;skinPanel?.Sync();Refresh();
 }
 void UndoSkins()
 {
  if(skinUndo.Count==0)return;skinRedo.Add(CopySkins(project.SkinOverrides));project.SkinOverrides=skinUndo[^1];skinUndo.RemoveAt(skinUndo.Count-1);dirty=true;skinPanel?.Sync();Refresh();Note("Weapon skin choice undone.");
 }
 void RedoSkins()
 {
  if(skinRedo.Count==0)return;skinUndo.Add(CopySkins(project.SkinOverrides));project.SkinOverrides=skinRedo[^1];skinRedo.RemoveAt(skinRedo.Count-1);dirty=true;skinPanel?.Sync();Refresh();Note("Weapon skin choice restored.");
 }
 ReplayFrame WithCinematicSkin(ReplayFrame frame,int who)=>WithWorldSkins(CinematicSkins.Apply(frame,who,project.SkinOverrides));
 // Every frame the studio draws carries the choices for held third-person weapons and the hidden players (StudioPlayerVisibility.cs).
 // No choices leaves the frame untouched.
 ReplayFrame WithWorldSkins(ReplayFrame frame)=>ReferenceEquals(frame.WorldSkins,project.SkinOverrides)&&ReferenceEquals(frame.Hidden,hiddenPlayers)?frame:frame with{WorldSkins=project.SkinOverrides,Hidden=hiddenPlayers};
}
