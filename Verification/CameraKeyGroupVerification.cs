using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace ValorantMvm;

// Several campath keys at once (drag, copy, paste), what a drag catches on, and the ranking behind "Find a command". No replay, renderer or Studio window.
static class CameraKeyGroupVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static CameraKey Key(long ms,double x=0,bool cut=false)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=ms,Fov=90,X=x,Cut=cut};
  var demo=new string('a',64);CameraShot Shot(string name,params CameraKey[] source)=>new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=demo,Interpolation=CameraInterpolation.Linear,Keys=[..source]};
  CinematicShotEditor Editor(params CameraShot[] shots)=>new([..shots],demo,10000,_=>throw new InvalidOperationException("These checks never sample a replay."));
  long[] Times(CinematicShotEditor e)=>[..e.Active.Keys.Select(k=>k.TimeMs)];

  var a=Key(1000,1);var b=Key(2000,2);var c=Key(3000,3);var d=Key(4000,4);var editor=Editor(Shot("One",a,b,c,d),Shot("Two",Key(500,9)));
  Require(editor.MoveKeys([a.Id,b.Id],250)&&Times(editor).SequenceEqual([1250L,2250,3000,4000])&&editor.UndoDepth==1,"Several keys move by the same time in one undo step");
  editor.Undo();Require(Times(editor).SequenceEqual([1000L,2000,3000,4000]),"One Undo puts every moved key back");
  Require(editor.MoveKeys([a.Id,b.Id],2500)&&editor.Active.Keys.Select(k=>k.X).SequenceEqual([3d,1,4,2])&&Times(editor).SequenceEqual([3000L,3500,4000,4500]),"Moved keys can pass the ones that stay, and keep their views");
  editor.Undo();Require(editor.MoveKeys([a.Id,b.Id],1000)&&Times(editor).Distinct().Count()==4&&Math.Abs(editor.Active.Keys.First(k=>k.Id==b.Id).TimeMs-3000)==1&&editor.Active.Keys.First(k=>k.Id==b.Id).TimeMs-editor.Active.Keys.First(k=>k.Id==a.Id).TimeMs==1000,"A block that would land on another key steps aside by a millisecond and keeps its spacing");
  editor.Undo();Require(editor.MoveKeys([c.Id,d.Id],90000)&&Times(editor).SequenceEqual([1000L,2000,9000,10000]),"A block stops at the end of the match without squeezing together");
  Require(editor.MoveKeys([a.Id,b.Id],-90000)&&Times(editor).SequenceEqual([0L,1000,9000,10000]),"A block stops at the start of the match");
  editor.Undo();editor.Undo();var depth=editor.UndoDepth;Require(!editor.MoveKeys([a.Id],0)&&!editor.MoveKeys(["missing"],500)&&editor.UndoDepth==depth,"Moving nothing leaves no undo step");

  var copied=editor.CopyKeys([d.Id,b.Id]);Require(copied.Select(k=>k.TimeMs).SequenceEqual([2000L,4000])&&!ReferenceEquals(copied[0],editor.Active.Keys[1]),"Copied keys come in time order and are separate from the originals");
  copied[0].X=77;Require(editor.Active.Keys[1].X==2,"Changing a copy does not change the campath");copied[0].X=2;
  var added=editor.PasteKeys(copied,6000);Require(added.Length==2&&Times(editor).SequenceEqual([1000L,2000,3000,4000,6000,8000])&&editor.UndoDepth==depth+1,"Pasted keys start at the time asked for, keep their spacing and form one undo step");
  Require(editor.Active.Keys.Select(k=>k.Id).Distinct().Count()==6&&editor.Active.Keys.Where(k=>added.Contains(k.Id)).Select(k=>k.X).SequenceEqual([2d,4]),"Pasted keys have their own IDs and the copied views");
  editor.Undo();Require(Times(editor).SequenceEqual([1000L,2000,3000,4000]),"One Undo removes everything that was pasted");
  editor.PasteKeys(copied,2000);Require(Times(editor).Distinct().Count()==6&&Times(editor).Contains(2001)&&Times(editor).Contains(4001),"Pasting on top of existing keys steps aside as a block");
  editor.Undo();editor.PasteKeys(copied,9500);Require(Times(editor)[^1]==10000&&Times(editor)[^2]==8000,"Pasting near the end of the match moves the whole block back so that it fits");
  editor.Select(editor.Shots[1].Id);editor.PasteKeys(copied,1000);Require(Times(editor).SequenceEqual([500L,1000,3000])&&editor.Shots[0].Keys.Count==6,"Keys copied from one campath paste into another");
  Require(editor.PasteKeys([],1000).Length==0,"An empty clipboard pastes nothing");
  editor.PasteKeys([Key(0,1,true),Key(100,2)],0);Require(!editor.Active.Keys[0].Cut,"A pasted key that becomes the first one of a campath is never a cut");

  // Dragging one key of a selection moves the selection; a drag catches on marks within a few pixels.
  var keys=new List<CameraKey>{Key(1000),Key(2000),Key(3000),Key(4000)};Point pointer=new();var seq=new SequencerTimeline{PointerForChecks=()=>pointer,ModifiersForChecks=ModifierKeys.None};
  seq.SetRange(0,10000,true);seq.SetScopedKeys(keys,"Campath",-1,"shot-a");seq.Measure(new Size(1200,240));seq.Arrange(new Rect(0,0,1200,240));seq.UpdateLayout();
  var row=seq.LaneForChecks("Keys")!.Value;var y=row.Top+row.Height/2;var single=new List<(int,long)>();var group=new List<(string[] Ids,long Delta)>();seq.KeyMoved+=(i,t)=>single.Add((i,t));seq.KeysMoved+=(ids,delta)=>group.Add(([..ids],delta));
  void Drag(double from,double to){pointer=new(from,y);seq.PressForChecks(pointer);foreach(var x in new[]{(from+to)/2,to}){pointer=new(x,y);seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});}seq.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent});}
  double X(long ms)=>seq.XForChecks(ms);
  try
  {
   seq.SelectCameraKeys([keys[0].Id,keys[1].Id]);Drag(X(1000),X(1500));
   Require(single.Count==0&&group.Count==1&&group[0].Ids.ToHashSet().SetEquals([keys[0].Id,keys[1].Id])&&Math.Abs(group[0].Delta-500)<15,"Dragging one key of a selection moves the whole selection by the same time");
   Require(seq.KeySelection.Count==2,"The selection is still there after it was dragged");
   group.Clear();Drag(X(4000),X(5000));Require(group.Count==0&&single.Count==1&&single[0].Item1==3&&Math.Abs(single[0].Item2-5000)<15&&seq.KeySelection.SequenceEqual([keys[3].Id]),"Dragging a key outside the selection moves only that key and selects it");
   single.Clear();seq.Playhead=6000;Drag(X(4000),X(6000)+3);Require(single.Count==1&&single[0].Item2==6000,"A dragged key catches on the playhead");
   single.Clear();seq.SetWorkArea(new ReplayWorkArea(7000,9000));Drag(X(4000),X(7000)-4);Require(single.Count==1&&single[0].Item2==7000,"A dragged key catches on the edge of the work area");
   single.Clear();Drag(X(4000),X(7000)-20);Require(single.Count==1&&single[0].Item2<6900,"Further away nothing catches");
   single.Clear();seq.SelectCameraKeys([]);Drag(X(2000),X(3000)+2);Require(single.Count==0||single[0].Item2==3000,"A key dragged onto another one asks for that key's time; the editor then steps aside");
  }
  finally{seq.CancelDrag();seq.PointerForChecks=null;}

  static CommandSearch.Entry E(string label,string path="")=>new(label,path,"",()=>{});int Rank(CommandSearch.Entry e,string typed)=>CommandSearch.Rank(e,typed.Split(' ',StringSplitOptions.RemoveEmptyEntries));
  Require(Rank(E("Save project"),"save")==0&&Rank(E("Save project"),"proj")==1&&Rank(E("Save project"),"ject")==2&&Rank(E("Strength","Look › Bloom"),"bloom str")==3&&Rank(E("Save project"),"bloom")==-1,"Search ranks a name that starts with the words before one that only contains them, and finds a property through its section");
  Require(Rank(E("Save project"),"SAVE PRO")==0,"Search ignores upper and lower case");
  var ran=new List<string>();var closed=0;var search=new CommandSearch(()=>new[]{"Undo","Render video","Render still","Round 3"}.Select(n=>new CommandSearch.Entry(n,"","",()=>ran.Add(n))),()=>closed++);
  search.Open();search.Type("render");Require(search.IsOpen&&search.Results.Select(r=>r.Label).SequenceEqual(["Render video","Render still"]),"Typing lists the matching commands");
  search.RunFirst();Require(ran.SequenceEqual(["Render video"])&&!search.IsOpen&&closed==1,"Enter closes the box and runs the first result");
  search.Open();Require(search.Results.Select(r=>r.Label).FirstOrDefault()=="Render video","An empty box offers what was used last");search.Close();
  return checks;
 }
}
