using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// The Player camera's view: the recorded eyes, or a camera outside the body (Camera/PlayerViewCamera.cs) that the viewport, stills
// and renders all use.
sealed partial class StudioWindow
{
 readonly PlayerViewCamera outsideCamera=new();readonly Segmented playerViewChoice=new("PlayerCameraView");readonly StackPanel playerViewHost=new(){Name="PlayerViewHost",Margin=new(12,6,6,0)},playerViewRows=new();
 readonly ValueField viewDistance=new("PlayerViewDistance",.6,15,.05,2," m"),viewHeight=new("PlayerViewHeight",-1,6,.05,2," m"),viewSide=new("PlayerViewSide",-3,3,.05,2," m"),viewAngle=new("PlayerViewAngle",-180,180,1,0,"°");
 CinePlayerView PlayerViewSettings=>project.PlayerView??new();
 PlayerView PlayerCameraView=>PlayerViewSettings.View;
 bool OutsideView=>tab==1&&PlayerCameraView!=PlayerView.FirstPerson;

 // The frame an outside view shows of the selected scene actor or recorded player, null in first person. The player's body is in it.
 internal ReplayFrame? OutsideFrame(int who,double exactMs)
 {
  var settings=PlayerViewSettings;var view=settings.View;if(view==PlayerView.FirstPerson)return null;
  var t=(long)Math.Clamp(Math.Round(exactMs),0,match.DurationMs);var fov=project.PlayerCameraFov;CameraPose pose;var guid=-1;
  SceneObject? ActorAt(long ms)=>RenderSettings.CompositionAt(ms).Objects?.FirstOrDefault(o=>o.Id==project.SelectedActorId&&o.Kind=="actor"&&!o.Hidden&&o.Actor is not null);
  if(project.SelectedActorId is { } id&&ActorAt(t) is { } shown)
   pose=outsideCamera.Pose((id,(object?)RenderSettings.Composition.Objects,sceneKeys.Edits,rendering?0:changes),view,settings.Offsets(view),exactMs,fov,match.DurationMs,ms=>SceneActors.CameraFor(ActorAt(ms)??shown,editor.Shots,ms,fov),WorldRays.Current);
  else{guid=match.Players[who].CharacterGuid;pose=outsideCamera.Pose(who,view,settings.Offsets(view),exactMs,fov,match.DurationMs,ms=>match.PovCameraOrLastValid(who,ms,fov).Pose,WorldRays.Current);}
  return WithWorldSkins(clip.SeekWorld(match,t)) with{Camera=pose,FollowedGuid=guid,MotionEvidence="camera outside the player, placed from the recorded position and aim"};
 }

 void BuildPlayerView(Panel page)
 {
  playerViewChoice.Add("First person","The player's own recorded view","PlayerViewFirstPerson");playerViewChoice.Add("Follow","Behind the player, turning with their aim","PlayerViewFollow");playerViewChoice.Add("Wide","From one side of the map, following the player","PlayerViewWide");
  playerViewChoice.SelectionChanged+=i=>{if(!updating)Act(()=>SetPlayerView((PlayerView)i));};Props.Row(playerViewHost,"View",playerViewChoice,"What the Player camera shows. Stills and renders use the same view.");
  Props.Row(playerViewRows,"Distance",viewDistance,"How far from the player. The camera moves in when a wall is in the way.");Props.Row(playerViewRows,"Height",viewHeight,"Above or below the player's eyes");Props.Row(playerViewRows,"Side",viewSide,"To the player's right; negative is left");
  Props.Row(playerViewRows,"Angle",viewAngle,"Turns the camera around the player. Follow: 0° is behind them, 180° in front.");
  Props.Buttons(playerViewRows,Props.Command("Reset view","PlayerViewReset",()=>Act(()=>EditPlayerView(PlayerViewOffsets.DefaultOf(PlayerCameraView),null)),"This view's own distance, height, side and angle"));playerViewHost.Children.Add(playerViewRows);page.Children.Add(playerViewHost);
  void Wire(ValueField field,Func<PlayerViewOffsets,double,PlayerViewOffsets> change)=>field.ValueChanged+=v=>{if(!updating)Act(()=>EditPlayerView(change(PlayerViewSettings.Offsets(PlayerCameraView),v),field.DragGesture));};
  Wire(viewDistance,(o,v)=>o with{DistanceCm=Math.Round(v*100,1)});Wire(viewHeight,(o,v)=>o with{HeightCm=Math.Round(v*100,1)});Wire(viewSide,(o,v)=>o with{SideCm=Math.Round(v*100,1)});Wire(viewAngle,(o,v)=>o with{AngleDeg=Math.Round(v,1)});
  foreach(var field in new[]{viewDistance,viewHeight,viewSide,viewAngle})field.DragCancelled+=token=>{sceneKeys.CancelGesture(token);SyncPlayerView();Refresh();};
 }
 internal void SetPlayerView(PlayerView view)
 {
  if(rendering||view==PlayerCameraView)return;var next=PlayerViewSettings.With(view);
  sceneKeys.ChangeValue(project.PlayerView,CinePlayerView.Store(next),StorePlayerView,view switch{PlayerView.Follow=>"Player camera: Follow.",PlayerView.Wide=>"Player camera: Wide.",_=>"Player camera: first person."});
 }
 internal void EditPlayerView(PlayerViewOffsets offsets,object? gesture)
 {
  var view=PlayerCameraView;if(rendering||view==PlayerView.FirstPerson||!offsets.Valid)return;
  sceneKeys.ChangeValue(project.PlayerView,CinePlayerView.Store(PlayerViewSettings.With(view,offsets)),StorePlayerView,"Player camera view updated.",gesture);
 }
 void StorePlayerView(CinePlayerView? value){project.PlayerView=value;dirty=true;SyncPlayerView();Refresh();}
 // Settings that only shape the recorded eyes and the weapon in front of them are left out while the camera is outside.
 void SyncPlayerView()
 {
  var view=PlayerCameraView;var outside=view!=PlayerView.FirstPerson;var before=updating;updating=true;
  try
  {
   playerViewChoice.Selected=(int)view;playerViewHost.Visibility=tab==1?Visibility.Visible:Visibility.Collapsed;playerViewRows.Visibility=outside?Visibility.Visible:Visibility.Collapsed;
   if(outside){var o=PlayerViewSettings.Offsets(view);viewDistance.SetValue(o.DistanceCm/100);viewHeight.SetValue(o.HeightCm/100);viewSide.SetValue(o.SideCm/100);viewAngle.SetValue(o.AngleDeg);}
   var eyes=tab==1&&!outside;movementPresetHost.Visibility=effectsPanel.BlindsRow.Visibility=eyes?Visibility.Visible:Visibility.Collapsed;
   foreach(var section in Props.Logical(cameraPageRoot).OfType<Expander>())if(section.Name=="SmoothViewSection")section.Visibility=eyes?Visibility.Visible:Visibility.Collapsed;else if(section.Name is "PovMotionSection" or "PovWeaponSection" or "PovViewmodelSection")section.Visibility=eyes||tab==0&&SelectedActor is not null?Visibility.Visible:Visibility.Collapsed;
  }
  finally{updating=before;}
 }
}
