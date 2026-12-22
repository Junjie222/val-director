using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace ValorantMvm;

// Speed ramps and frozen moments in the Studio: playback follows them (MovieClock.cs), the timeline's Speed lane edits them, and every
// edit is one undo step (undo source 6).
sealed partial class StudioWindow
{
 readonly List<(TimeCurvePoint[]? Curve,FreezePoint[]? Freezes)> speedUndo=[],speedRedo=[];
 MovieClock? movie;bool followRamps=true;Button? rampButton;
 internal bool FollowsRampsForChecks=>movie is not null;internal FreezePoint? HeldMomentForChecks=>movie?.Current.Freeze;
 internal void EditSpeedForChecks(TimeCurvePoint[]? curve,FreezePoint[]? freezes)=>EditSpeed(curve,freezes,"Speed changed.");
 void WireSpeedEdits()
 {
  seq.AskSpeedValue=(title,label,value)=>Prompt(title,label,value,"Set");seq.SpeedCommand+=action=>Act(action);
  seq.SpeedEdited+=(curve,freezes,note)=>Act(()=>EditSpeed(curve,freezes,note));
  seq.SpeedRampRequested+=(at,recipe)=>Act(()=>EditSpeed(TimeCurve.Ramp(RenderSettings.TimeCurve,at,recipe),RenderSettings.Freezes,TimeCurve.Recipes[recipe]+" ramp added at "+Clock(at)+"."));
  seq.FreezeRequested+=(at,recipe)=>Act(()=>EditSpeed(RenderSettings.TimeCurve,FrozenMoment.Add(RenderSettings.Freezes,at,recipe),"Frozen moment added at "+Clock(at)+"."));
  seq.TimeCurveCleared+=()=>Act(()=>EditSpeed(null,RenderSettings.Freezes,"Speed ramps cleared."));seq.FreezesCleared+=()=>Act(()=>EditSpeed(RenderSettings.TimeCurve,null,"Frozen moments cleared."));
 }
 // Slow motion around every kill of the selected player inside the work area, as one undo step.
 MenuItem SlowKillsMenu()
 {
  var menu=new MenuItem{Header="Slow motion on kills",ToolTip="Every kill of the selected player inside the work area"};
  for(var i=0;i<TimeCurve.Recipes.Length;i++){var recipe=i;var item=new MenuItem{Header=TimeCurve.Recipes[i]};item.Click+=(s,e)=>Act(()=>SlowDownKills(recipe));menu.Items.Add(item);}return menu;
 }
 internal void SlowDownKills(int recipe)
 {
  if(rendering)return;var area=seq.WorkArea;var who=sandboxFeed is not null?SelectedSandboxIndex:player;var kills=ClipSource().Kills.Where(k=>k.Player==who&&k.StartMs>=area.StartMs&&k.StartMs<area.EndMs).Select(k=>k.StartMs).ToArray();
  if(kills.Length==0){status.Text=$"{ClipPlayerName(who)} has no kills in the work area.";return;}
  EditSpeed(ClipPlanner.SlowKills(kills,recipe,RenderSettings.TimeCurve),RenderSettings.Freezes,$"{TimeCurve.Recipes[recipe]} slow motion on {Plural(kills.Length,"kill")} of {ClipPlayerName(who)}.");
 }
 // Sits beside the playback speeds while the project has a ramp or a frozen moment.
 Button RampButton()
 {
  rampButton=new Button{Name="FollowRamps",Content="Ramps",ToolTip="Playback follows the speed ramps and frozen moments, as a render does",Margin=new(6,0,0,0),Focusable=false,Style=TryFindResource("Tool") as Style};
  rampButton.Click+=(s,e)=>Act(()=>{followRamps=!followRamps;if(playing)RestartPlayClock(time);SyncRampButton();status.Text=followRamps?"Playback follows the speed ramps.":"Playback ignores the speed ramps; renders still use them.";});SyncRampButton();return rampButton;
 }
 void SyncRampButton(){if(rampButton is null)return;rampButton.Visibility=MovieClock.Wanted(RenderSettings.TimeCurve,RenderSettings.Freezes)?Visibility.Visible:Visibility.Collapsed;if(followRamps)rampButton.Background=new SolidColorBrush(Color.FromArgb(0x48,0xF0,0xA3,0x30));else rampButton.ClearValue(BackgroundProperty);}
 void EditSpeed(TimeCurvePoint[]? curve,FreezePoint[]? freezes,string note)
 {
  if(rendering)return;TimeCurve.Validate(curve);FrozenMoment.Validate(freezes);if((curve??[]).SequenceEqual(RenderSettings.TimeCurve??[])&&(freezes??[]).SequenceEqual(RenderSettings.Freezes??[]))return;
  speedUndo.Add((RenderSettings.TimeCurve,RenderSettings.Freezes));if(speedUndo.Count>UndoOrderLimit)speedUndo.RemoveAt(0);speedRedo.Clear();NoteUndoable(6);ApplySpeed(curve,freezes);Note(note);
 }
 void ApplySpeed(TimeCurvePoint[]? curve,FreezePoint[]? freezes)
 {
  RenderSettings.TimeCurve=curve;RenderSettings.Freezes=freezes;seq.TimeCurve=curve;seq.Freezes=freezes;dirty=true;if(playing)RestartPlayClock(time);SyncRampButton();SyncMusic();UpdateReadouts();
 }
 void UndoSpeed(){if(speedUndo.Count==0)return;speedRedo.Add((RenderSettings.TimeCurve,RenderSettings.Freezes));var back=speedUndo[^1];speedUndo.RemoveAt(speedUndo.Count-1);ApplySpeed(back.Curve,back.Freezes);Note("Speed edit undone.");}
 void RedoSpeed(){if(speedRedo.Count==0)return;speedUndo.Add((RenderSettings.TimeCurve,RenderSettings.Freezes));var next=speedRedo[^1];speedRedo.RemoveAt(speedRedo.Count-1);ApplySpeed(next.Curve,next.Freezes);Note("Speed edit restored.");}
 void ClearSpeedHistory(){speedUndo.Clear();speedRedo.Clear();seq.ClearSpeedSelection();SyncRampButton();}
 // Playback restarts its clock at a replay time. keepRun: only the transport speed changed, so a frozen moment goes on where it is.
 void RestartPlayClock(long from,bool keepRun=false)
 {
  playFrom=from;lastAdvance=-1;clock.Restart();if(keepRun&&movie is not null)return;
  movie=followRamps&&MovieClock.Wanted(RenderSettings.TimeCurve,RenderSettings.Freezes)?new MovieClock(RenderSettings.TimeCurve,RenderSettings.Freezes,from):null;
 }
 // During a frozen moment the camera of the campath or the player turns around it, as in the render. A free camera stays with its pilot.
 ReplayFrame HeldFrame(ReplayFrame frame)=>!playing||flying||tab==0&&!followPath||movie?.Current is not {Freeze:{ } held} stop?frame:
  frame with{Camera=FrozenMoment.HeldCamera(frame.Camera,held,stop.Hold),FirstPersonWeapon=frame.FirstPersonWeapon&&held.OrbitDeg==0};
 // Frame steps inside the work area follow the ramp: the neighbouring render frame that shows another replay time.
 (TimeCurvePoint[] Curve,VideoFrameRate Rate,ReplayWorkArea Area,long[] Times)? stepPlan;
 FrameStep.Stop? StepPlan(int direction,VideoFrameRate rate)
 {
  if(RenderSettings.TimeCurve is not { } curve||!TimeCurve.Active(curve))return null;var area=seq.WorkArea;if(time<area.StartMs||time>=area.EndMs)return null;
  if(stepPlan is not { } plan||!ReferenceEquals(plan.Curve,curve)||plan.Rate!=rate||plan.Area!=area){plan=(curve,rate,area,TimeCurve.FrameTimes(curve,rate,area.StartMs,area.EndMs));stepPlan=plan;}
  var times=plan.Times;var i=Array.BinarySearch(times,time);if(i<0)i=~i;
  if(direction>0){while(i<times.Length&&times[i]<=time)i++;}else{while(i>0&&(i>=times.Length||times[i]>=time))i--;if(times[i]>=time)return null;while(i>0&&times[i-1]==times[i])i--;}
  return i>=times.Length?null:new(times[i],i);
 }
}
