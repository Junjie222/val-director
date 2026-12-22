using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace ValorantMvm;

// WPF/CPU only. Synthetic pointer events operate on the real timeline; no replay scene or graphics context is loaded.
static class ReplayWorkAreaVerification
{
 internal static Task RunAsync(string outputFolder)
 {
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var root=Path.GetFullPath(outputFolder);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Use a new work area verification folder.");Directory.CreateDirectory(root);
  var checks=new List<object>();var failed=0;void Check(string name,bool ok,object? detail=null){checks.Add(new{Name=name,Passed=ok,Detail=detail});if(!ok)failed++;}
  static bool Invalid(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
  var full=ReplayWorkArea.Full(0,10000);Check("whole_replay_default",full.StartMs==0&&full.EndMs==10000&&full.DurationMs==10000);
  Check("end_exclusive",full.Contains(0)&&full.Contains(9999)&&!full.Contains(10000));
  Check("invalid_bounds_rejected",Invalid(()=>ReplayWorkArea.Full(-1,1000))&&Invalid(()=>ReplayWorkArea.Full(0,0))&&Invalid(()=>new ReplayWorkArea(5000,4000).Validate(0,10000))&&Invalid(()=>new ReplayWorkArea(0,10001).Validate(0,10000)));
  var area=new ReplayWorkArea(1000,8000);Check("start_and_end_do_not_cross",area.WithStart(9000,0,10000)==new ReplayWorkArea(7999,8000)&&area.WithEnd(500,0,10000)==new ReplayWorkArea(1000,1001));
  Check("markers_clamped_to_replay",area.WithStart(-100,0,10000)==new ReplayWorkArea(0,8000)&&area.WithEnd(12000,0,10000)==new ReplayWorkArea(1000,10000)&&new ReplayWorkArea(-400,12000).ClampTo(0,10000)==full);
  Check("work_area_json_round_trip",JsonSerializer.Deserialize<ReplayWorkArea>(JsonSerializer.Serialize(area))==area);
  Check("frame_clock_matches_markers",VideoFrameRate.Parse("24").FrameTimes(1000,2000).Length==24&&VideoFrameRate.Parse("24").FrameTimes(1000,2000)[^1]<2000);
  var seq=new SequencerTimeline{PointerForChecks=()=>TimelineVerification.cursor};seq.SetRange(0,10000,true);seq.Playhead=5000;TimelineVerification.Lay(seq,1000);
  Check("timeline_defaults_to_whole_replay",seq.WorkArea==full&&seq.LaneForChecks("WorkArea") is {Top:SequencerTimeline.WorkBarTop,Height:SequencerTimeline.WorkBarHeight}&&seq.LaneForChecks("Rounds") is null);
  var changed=new List<ReplayWorkArea>();var scrubs=new List<long>();seq.WorkAreaChanged+=a=>changed.Add(a);seq.Scrub+=scrubs.Add;seq.SetWorkArea(area);TimelineVerification.Lay(seq,1000);
  Check("restore_does_not_emit_edit",seq.WorkArea==area&&changed.Count==0);
  var row=seq.LaneForChecks("WorkArea")!.Value;var y=row.Top+row.Height/2;
  TimelineVerification.Down(seq,MouseButton.Left,new Point(seq.XForChecks(1000),y));TimelineVerification.Move(seq,new Point(seq.XForChecks(3000),y));TimelineVerification.Up(seq,MouseButton.Left,new Point(seq.XForChecks(3000),y));
  Check("start_handle_drag_edits_without_scrub",seq.WorkArea==new ReplayWorkArea(3000,8000)&&changed.Count==1&&scrubs.Count==0);
  TimelineVerification.Down(seq,MouseButton.Left,new Point(seq.XForChecks(8000),y));TimelineVerification.Move(seq,new Point(seq.XForChecks(7000),y));TimelineVerification.Up(seq,MouseButton.Left,new Point(seq.XForChecks(7000),y));
  Check("end_handle_drag_edits_without_scrub",seq.WorkArea==new ReplayWorkArea(3000,7000)&&changed.Count==2&&scrubs.Count==0);
  Check("work_area_handle_resize_cursor",seq.CursorAtForChecks(new Point(seq.XForChecks(3000),y))==Cursors.SizeWE&&seq.CursorAtForChecks(new Point(seq.XForChecks(7000),y))==Cursors.SizeWE);
  var middle=new Point(seq.XForChecks(5000),y);TimelineVerification.Click(seq,middle);
  Check("work_area_bar_is_a_slide_grip",scrubs.Count==0&&seq.WorkArea==new ReplayWorkArea(3000,7000)&&seq.CursorAtForChecks(middle)==Cursors.SizeAll);
  TimelineVerification.Click(seq,new Point(seq.XForChecks(5000),10));Check("ruler_above_the_bar_scrubs",scrubs.SequenceEqual(new long[]{5000})&&seq.WorkArea==new ReplayWorkArea(3000,7000));
  Check("scrub_cursor_is_arrow",seq.Cursor==Cursors.Arrow&&seq.ForceCursor&&seq.CursorAtForChecks(new Point(seq.XForChecks(5000),10))==Cursors.Arrow);
  seq.SetWorkAreaStart(2000);seq.SetWorkAreaEnd(6000);Check("playhead_commands_edit_both_markers",seq.WorkArea==new ReplayWorkArea(2000,6000));seq.ResetWorkArea();Check("reset_returns_whole_replay",seq.WorkArea==full&&changed[^1]==full);
  seq.SetWorkArea(new ReplayWorkArea(7000,9900));seq.SetRange(0,5000,true);Check("replay_range_change_clamps_area",seq.WorkArea==new ReplayWorkArea(4999,5000));
  seq.SetWorkArea(null);seq.SetRange(0,10000,true);Check("automatic_whole_replay_follows_range",seq.WorkArea==full);
  var storeBefore=Keybinds.StorageFolder;var mapBefore=Keybinds.Snapshot();
  try
  {
   Keybinds.StorageFolder=Path.Combine(root,"keybind-store");Keybinds.Load();
   Check("pause_binding_not_fly_mode_dependent",Keybinds.Fired(Key.N,ModifierKeys.None,false).Contains(KeyAction.PlayPause)&&Keybinds.Fired(Key.N,ModifierKeys.None,true).Contains(KeyAction.PlayPause)&&Keybinds.IsGlobalCommand(KeyAction.PlayPause)&&!Keybinds.IsGlobalCommand(KeyAction.MoveForward));
   Check("custom_pause_binding_global",Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[KeyAction.PlayPause]=[new("Y",false,false,false)]}) is null&&Keybinds.Fired(Key.Y,ModifierKeys.None,false).Contains(KeyAction.PlayPause)&&!Keybinds.Fired(Key.N,ModifierKeys.None,false).Contains(KeyAction.PlayPause));
   Check("work_area_bindings_configurable",Keybinds.Fired(Key.OemOpenBrackets,ModifierKeys.None).Contains(KeyAction.SetWorkAreaStart)&&Keybinds.Fired(Key.OemCloseBrackets,ModifierKeys.None).Contains(KeyAction.SetWorkAreaEnd)&&Keybinds.Validate(Keybinds.Defaults) is null);
  }
  finally{Keybinds.StorageFolder=storeBefore;var error=Keybinds.Apply(mapBefore);if(error is not null)throw new InvalidOperationException(error);}
  seq.SetWorkArea(new ReplayWorkArea(2000,6000));seq.Playhead=4000;TimelineVerification.Png(seq,1000,Path.Combine(root,"work-area.png"));
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=failed==0,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));
  if(failed>0)throw new InvalidOperationException($"{failed} work area checks failed.");return Task.CompletedTask;
 }
}
