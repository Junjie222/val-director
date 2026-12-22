using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// CPU-only WPF input checks: no Studio window, renderer, replay data or installed preview.
static class TimelineSelectionVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static CameraKey Key(long ms,bool cut=false)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=ms,Fov=90,Cut=cut};
  var keys=new List<CameraKey>{Key(1000),Key(2000),Key(3000),Key(4000)};
  Point pointer=new();var seq=new SequencerTimeline{PointerForChecks=()=>pointer,ModifiersForChecks=ModifierKeys.None};
  seq.SetRange(0,6000,true);seq.SetScopedKeys(keys,"Campath",-1,"shot-a");
  seq.SetSceneKeys([new SceneLane("lens.focus","Focus",[new SceneLaneKey(2000,"linear","100")],false)]);
  seq.Measure(new Size(1000,240));seq.Arrange(new Rect(0,0,1000,240));seq.UpdateLayout();
  var row=seq.LaneForChecks("Keys")!.Value;var y=row.Top+row.Height/2;
  var sceneRow=seq.LaneForChecks("Scene")!.Value;var sy=sceneRow.Top+sceneRow.Height/2;
  var seeks=new List<long>();var moves=new List<(int,long)>();var clicks=new List<int>();var notifications=0;
  seq.Scrub+=seeks.Add;seq.KeyMoved+=(i,t)=>moves.Add((i,t));var together=new List<(HashSet<string> Ids,long Delta)>();seq.KeysMoved+=(ids,delta)=>together.Add(([..ids],delta));seq.KeyClicked+=clicks.Add;seq.KeySelectionChanged+=()=>notifications++;
  Point At(long ms,double? height=null)=>new(seq.XForChecks(ms),height??y);
  void Down(long ms,double? height=null,ModifierKeys mods=ModifierKeys.None){seq.ModifiersForChecks=mods;pointer=At(ms,height);seq.PressForChecks(pointer);}
  void Move(long ms,double? height=null){pointer=At(ms,height);seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});}
  void Up(long ms,double? height=null){pointer=At(ms,height);seq.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent});seq.ModifiersForChecks=ModifierKeys.None;}
  void Box(long a,long b,ModifierKeys mods=ModifierKeys.None){Down(a,mods:mods);Move(b);Up(b);}
  void Click(long ms,ModifierKeys mods=ModifierKeys.None){Down(ms,mods:mods);Up(ms);}
  bool Chosen(params int[] indices)=>seq.KeySelection.ToHashSet().SetEquals(indices.Select(i=>keys[i].Id));
  try
  {
   Box(500,2500);Require(Chosen(0,1)&&seeks.Count==0&&moves.Count==0,"Dragging blank campath space selects multiple keys without scrubbing or retiming");
   Require(notifications==1,"A marquee publishes its selection once on release");
   seq.UpdateLayout();var bitmap=new RenderTargetBitmap(1000,240,96,96,PixelFormats.Pbgra32);bitmap.Render(seq);var pixels=new byte[1000*240*4];bitmap.CopyPixels(pixels,4000,0);
   var offset=((int)y*1000+(int)Math.Round(seq.XForChecks(1000)))*4;
   Require(pixels[offset]>245&&pixels[offset+1]>245&&pixels[offset+2]>245,"Selected campath diamonds have a visible white highlight");
   Box(2500,500);Require(Chosen(0,1),"Right-to-left highlighting selects the same campath keys");
   Click(2000,ModifierKeys.Control);Require(Chosen(0),"Ctrl-click removes a selected key without reselecting it on release");
   Click(4000,ModifierKeys.Shift);Require(Chosen(0,3),"Shift-click adds a separated campath key");
   Click(3000);Require(Chosen(2)&&clicks[^1]==2&&seeks.Count==0,"An ordinary key click replaces the selection and never seeks");
   Box(500,2500,ModifierKeys.Shift);Require(Chosen(0,1,2),"Shift-marquee adds its highlighted keys to the selection");
   Box(4500,5500);Require(Chosen()&&seeks.Count==0,"An empty marquee clears the selection without scrubbing");
   Box(500,2500);var before=seq.KeySelection.ToArray();var beforeNotify=notifications;
   Down(3500);Move(4500);Require(DragCancel.Active,"A selection drag reserves editing shortcuts until release or cancellation");
   Require(DragCancel.CancelActive()&&!seq.DraggingForChecks&&seq.KeySelection.ToHashSet().SetEquals(before)&&notifications==beforeNotify,"Escape cancellation keeps the previous selection without creating an edit");
   Up(4500);Require(seq.KeySelection.ToHashSet().SetEquals(before),"Releasing after a cancelled highlight cannot commit it");
   Down(3500);Move(4500);seq.RightClickForChecks(At(4500));Up(4500);
   Require(seq.KeySelection.ToHashSet().SetEquals(before)&&!seq.DraggingForChecks,"Right-click cancels a marquee and retains the previous selection");
   Down(3500);Move(4500);seq.PointerForChecks=null;seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.LostMouseCaptureEvent});seq.PointerForChecks=()=>pointer;
   Require(seq.KeySelection.ToHashSet().SetEquals(before)&&!DragCancel.Active,"Lost capture dismisses the highlight without changing the selection");
   Down(500);Move(2500,sy);Up(2500,sy);Require(Chosen(0,1)&&seq.SceneSelection.Count==0,"A campath marquee crossing scene rows remains scoped to campath keys");
   Down(2000,sy);Up(2000,sy);Require(Chosen()&&seq.SceneSelection.Count==1,"Selecting a scene key clears camera selection so Delete targets only the visible selection");
   Box(500,2500);Require(Chosen(0,1)&&seq.SceneSelection.Count==0,"Selecting campath keys clears an earlier scene selection");
   Click(5500);Require(Chosen()&&seeks.SequenceEqual(new[]{5500L}),"An empty click clears selected keys and retains click-to-scrub");
   seeks.Clear();Down(500,8);Move(2500,8);Up(2500,8);Require(seeks.Count>=2&&seeks[^1]==2500&&!seq.IsScrubbing,"Dragging the ruler retains ordinary scrubbing");
   seeks.Clear();Box(500,2500);Down(1000);Move(1500);Up(1500);
   Require(moves.Count==0&&together.Count==1&&together[0].Delta==500&&together[0].Ids.SetEquals([keys[0].Id,keys[1].Id])&&seeks.Count==0&&Chosen(0,1),"Dragging a selected diamond retimes the whole selection by the same time and keeps it");
   Down(3000);Move(3500);Up(3500);Require(moves.Count==1&&moves[0]==(2,3500L)&&together.Count==1&&seeks.Count==0&&Chosen(2),"Dragging a diamond outside the selection retains single-key retiming and clears unrelated selection");
   moves.Clear();Box(500,2500);seq.SetScopedKeys(keys,"Renamed campath",0,"shot-a");Require(Chosen(0,1),"Renaming or refreshing a campath preserves its selected key IDs");
   var removed=keys[0];keys.RemoveAt(0);seq.SetScopedKeys(keys,"Renamed campath",-1,"shot-a");Require(Chosen(0),"Removing a key prunes only its stale ID, never selecting the replacement index");
   keys.Insert(0,removed);seq.SetScopedKeys(keys,"Renamed campath",-1,"shot-a");Require(Chosen(1),"Restoring a removed key does not silently add it to the current selection");
   Down(500);Move(2500);seq.SetScopedKeys(keys,"Renamed campath",-1,"shot-b");Up(2500);
   Require(Chosen()&&!seq.DraggingForChecks&&!DragCancel.Active,"Switching campath scope clears selection and cancels a pending marquee even when names match");
   seq.SetScopedKeys([],"Empty",-1,"empty");Box(500,2500);Require(seq.KeySelection.Count==0,"Highlighting an empty campath is harmless");
  }
  finally{seq.CancelDrag();seq.PointerForChecks=null;}

  var demo=new string('a',64);var first=Key(1000);var second=Key(2000,true);var third=Key(3000);var fourth=Key(4000);
  CameraShot Shot(string name,params CameraKey[] source)=>new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=demo,Interpolation=CameraInterpolation.Linear,Keys=[..source]};
  var otherKey=Key(1500);var shots=new List<CameraShot>{Shot("Edited",first,second,third,fourth),Shot("Other",otherKey)};
  var editor=new CinematicShotEditor(shots,demo,6000,_=>throw new InvalidOperationException("The selection checks never sample a replay."));
  var original=JsonSerializer.Serialize(editor.Shots);var count=editor.DeleteKeys([first.Id,third.Id,third.Id,otherKey.Id,"missing"]);
  Require(count==2&&editor.Active.Keys.Select(k=>k.Id).SequenceEqual(new[]{second.Id,fourth.Id})&&editor.Shots[1].Keys.Single().Id==otherKey.Id,"Batch deletion uses exact active-campath IDs, ignoring duplicates, stale IDs and other campaths");
  Require(editor.UndoDepth==1&&editor.Edits==1&&!editor.Active.Keys[0].Cut,"Multiple deletions and first-key cut normalization form one validated undo step");
  editor.Undo();Require(JsonSerializer.Serialize(editor.Shots)==original,"One Undo restores every removed key, its original pose, order and hard cut");
  editor.Redo();Require(editor.Active.Keys.Count==2&&editor.Active.Keys.All(k=>k.Id==second.Id||k.Id==fourth.Id),"One Redo reapplies the complete selection deletion");
  var depth=editor.UndoDepth;var edits=editor.Edits;Require(editor.DeleteKeys(["missing",first.Id,otherKey.Id])==0&&editor.UndoDepth==depth&&editor.Edits==edits,"A stale or empty batch is a no-op with no history pollution");
  Require(editor.DeleteKeys(editor.Active.Keys.Select(k=>k.Id))==2&&editor.Active.Keys.Count==0&&editor.Shots.Count==2,"Deleting every selected key leaves the campath intact and editable");
  editor.Undo();Require(editor.Active.Keys.Count==2,"Undo recovers an emptied campath in one step");
  return checks;
 }
}
