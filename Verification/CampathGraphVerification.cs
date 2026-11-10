using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// CPU-only checks of the camera graph: curve sampling, key edits through the shot editor and the control's drag handling.
// No Studio window, renderer, replay data or installed preview. An optional PNG of the control is written for review.
static class CampathGraphVerification
{
 public static IReadOnlyList<string> Run(string? picture=null)
 {
  var checks=new List<string>();
  void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static CameraKey Key(long ms,double x,double y,double z,double yaw,double pitch=0,double fov=90)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=ms,X=x,Y=y,Z=z,Yaw=yaw,Pitch=pitch,Fov=fov};
  var demo=new string('a',64);const long duration=60_000;
  foreach(var mode in Enum.GetValues<CameraInterpolation>())
  {
   var shot=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Turn",DemoId=demo,Interpolation=mode,Keys=[Key(1000,0,0,100,150),Key(3000,400,0,100,170),Key(5000,400,300,180,-170),Key(7000,0,300,100,-120,-20,60)]};
   var s=CampathCurves.Sample(shot,0,8000,400);var yaw=s.Values[(int)CampathChannel.Yaw];
   var largest=0d;for(var i=1;i<yaw.Length;i++)largest=Math.Max(largest,Math.Abs(yaw[i]-yaw[i-1]));
   Require(largest<40&&Math.Abs(yaw[^1]-240)<1e-6,$"{mode}: yaw through 180 degrees draws as one continuous line");
   Require(s.KeyIndex.Length==4&&s.KeyIndex.All(i=>i>=0)&&Enumerable.Range(0,4).All(k=>s.Times[s.KeyIndex[k]]==shot.Keys[k].TimeMs&&Math.Abs(s.Values[(int)CampathChannel.X][s.KeyIndex[k]]-shot.Keys[k].X)<1e-6),$"{mode}: every key sits on its own curve");
   var speed=s.Values[(int)CampathChannel.Speed];
   Require(speed.All(v=>double.IsFinite(v)&&v>=0)&&speed[0]==0&&speed[^1]==0&&speed.Max()>1,$"{mode}: speed is zero while the camera holds and positive along the path");
   var late=CampathCurves.Sample(shot,4000,8000,200);
   Require(Math.Abs(late.Values[(int)CampathChannel.Yaw][^1]-240)<1e-6,$"{mode}: unwrapped angles do not depend on where the view starts");
  }
  var pose=new CameraPose(1,2,3,170,80,-170,90);
  Require(CampathCurves.With(pose,CampathChannel.Yaw,190).Yaw==-170&&CampathCurves.With(pose,CampathChannel.Pitch,120).Pitch==90&&CampathCurves.With(pose,CampathChannel.Fov,500).Fov==179&&CampathCurves.With(pose,CampathChannel.Z,double.NaN)==pose,
   "A channel edit wraps yaw, stops pitch and FOV at their bounds and ignores a non-finite value");

  var shots=new List<CameraShot>();var editor=new CinematicShotEditor(shots,demo,duration,_=>throw new InvalidOperationException("No replay in this check."));
  editor.Capture(1000,new(0,0,100,10,0,0,90));editor.Capture(3000,new(400,0,100,40,0,0,90));editor.Capture(5000,new(400,300,180,80,-10,0,70));
  var middle=editor.Active.Keys[1].Id;var depth=editor.UndoDepth;
  Require(editor.EditKey(middle,3500,new(400,0,250,40,0,0,90))&&editor.UndoDepth==depth+1&&editor.Active.Keys[1].Id==middle&&editor.Active.Keys[1].TimeMs==3500&&editor.Active.Keys[1].Z==250,
   "A graph edit changes a key's time and value in one undo step");
  editor.Undo();Require(editor.Active.Keys[1].TimeMs==3000&&editor.Active.Keys[1].Z==100,"Undo restores the key's time and value together");
  editor.Redo();Require(!editor.EditKey(middle,3500,new(400,0,250,40,0,0,90))&&editor.UndoDepth==depth+1,"An edit that changes nothing records no undo step");
  Require(editor.EditKey(middle,5000,new(400,0,250,40,0,0,90))&&editor.Active.Keys.Select(k=>k.TimeMs).SequenceEqual([1000L,5000,5001])&&editor.Active.Keys[2].Id==middle,
   "A key dropped on another key's time lands a millisecond after it and the order follows");
  editor.Undo();
  Require(!editor.EditKey("missing",1,new(0,0,0,0,0,0,90)),"An unknown key is refused");

  var graph=new CampathGraph();graph.SetView(0,8000);graph.SetShot(editor.Active,duration);graph.Playhead=2600;graph.SelectedKeyId=middle;
  graph.Measure(new Size(1100,300));graph.Arrange(new Rect(0,0,1100,300));graph.UpdateLayout();
  var plot=graph.PlotForChecks;var edits=new List<(string Id,long Time,CameraPose Pose)>();graph.KeyEdited+=(id,t,p)=>edits.Add((id,t,p));
  var dot=graph.KeyPointForChecks(middle,CampathChannel.Z);
  Require(dot is { } d0&&d0.X>plot.Left&&d0.X<plot.Left+plot.Width&&d0.Y>=plot.Top&&d0.Y<=plot.Top+plot.Height,"A key in view has a dot inside the plot");
  var before=editor.Active.Keys[1];
  graph.DragForChecks(middle,CampathChannel.Z,new Vector(0,-60));
  Require(edits.Count==1&&edits[0].Id==middle&&edits[0].Time==before.TimeMs&&edits[0].Pose.Z>before.Z+1&&edits[0].Pose.X==before.X&&edits[0].Pose.Yaw==before.Yaw,
   "Dragging a key upward raises only that channel and keeps its time");
  edits.Clear();graph.DragForChecks(middle,CampathChannel.Z,new Vector(80,10),shift:true);
  Require(edits.Count==1&&edits[0].Time>before.TimeMs&&edits[0].Pose.Z==before.Z,"A Shift drag sideways retimes the key without changing its value");
  edits.Clear();graph.DragForChecks(middle,CampathChannel.Z,new Vector(1,1));
  Require(edits.Count==0,"A click without movement edits nothing");
  edits.Clear();graph.DragForChecks(middle,CampathChannel.Yaw,new Vector(0,-5000));
  Require(edits.Count==1&&edits[0].Pose.Yaw is >=-180 and <180,"A yaw drag past the top of the scale stays a valid angle");
  Require(graph.FitRange() is { } fit&&fit.Start<editor.Active.Keys[0].TimeMs&&fit.Start>=0&&fit.End>editor.Active.Keys[^1].TimeMs&&fit.End<=duration,"A fit frames the campath with a margin inside the match");
  graph.Show(CampathChannel.Roll,true);graph.ActiveChannel=CampathChannel.Fov;
  Require(graph.ActiveChannel==CampathChannel.Fov&&graph.IsShown(CampathChannel.Roll),"Channels can be shown and made active");
  graph.InvalidateVisual();graph.UpdateLayout();var bitmap=new RenderTargetBitmap(1100,300,96,96,PixelFormats.Pbgra32);bitmap.Render(graph);var pixels=new byte[1100*300*4];bitmap.CopyPixels(pixels,4400,0);
  var distinct=new HashSet<int>();for(var i=0;i<pixels.Length;i+=4)distinct.Add(pixels[i]|pixels[i+1]<<8|pixels[i+2]<<16);
  Require(distinct.Count>40,"The graph draws curves, keys and labels");
  if(picture is not null){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=new FileStream(picture,FileMode.CreateNew);encoder.Save(stream);}
  var empty=new CampathGraph();empty.SetView(0,8000);empty.SetShot(new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Empty",DemoId=demo,Keys=[]},duration);
  empty.Measure(new Size(600,200));empty.Arrange(new Rect(0,0,600,200));empty.UpdateLayout();var blank=new RenderTargetBitmap(600,200,96,96,PixelFormats.Pbgra32);blank.Render(empty);
  Require(empty.SeriesForChecks is null,"A campath without keys draws an empty graph without failing");
  return checks;
 }
}
