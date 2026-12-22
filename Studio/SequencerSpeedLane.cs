using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// The timeline's Speed lane: the speed ramps as a curve and the frozen moments as posts, shown while a project has either. Points drag
// sideways to retime and up or down for speed, posts drag sideways; a right-click has the exact values. The lane only shows and previews:
// every finished edit goes out as one SpeedEdited, and the studio keeps the undo history.
sealed partial class SequencerTimeline
{
 internal const double SpeedHeight=46;const double SpeedPad=7,SpeedLow=.05,SpeedHigh=4;
 internal event Action<TimeCurvePoint[]?,FreezePoint[]?,string>? SpeedEdited;internal Func<string,string,string,string?>? AskSpeedValue {get;set;}
 // Kind 1 is a speed point, 2 a frozen moment, 0 nothing.
 readonly record struct SpeedPick(int Kind,int Index);
 SpeedPick speedPick,speedDown;TimeCurvePoint[]? speedShown;FreezePoint[]? freezeShown;int speedAxis;ModifierKeys speedModifiers;
 TimeCurvePoint[]? ShownCurve=>speedShown??timeCurve;FreezePoint[]? ShownFreezes=>freezeShown??freezes;
 internal bool SpeedLaneShown=>timeCurve is {Length:>0}||freezes is {Length:>0};
 internal bool SpeedSelected=>speedPick.Kind==1&&speedPick.Index<(timeCurve?.Length??0)||speedPick.Kind==2&&speedPick.Index<(freezes?.Length??0);
 static double SpeedUnit(double speed)=>Math.Clamp((Math.Log(speed)-Math.Log(SpeedLow))/(Math.Log(SpeedHigh)-Math.Log(SpeedLow)),0,1);
 static double SpeedY(Row row,double speed)=>row.Top+row.Height-SpeedPad-SpeedUnit(speed)*(row.Height-2*SpeedPad);
 static double SpeedOf(Row row,double y)=>Math.Exp(Math.Log(SpeedLow)+Math.Clamp((row.Top+row.Height-SpeedPad-y)/(row.Height-2*SpeedPad),0,1)*(Math.Log(SpeedHigh)-Math.Log(SpeedLow)));
 static string Seconds(double s)=>s.ToString("0.##",CultureInfo.InvariantCulture)+" s";
 SpeedPick SpeedAt(Point p)
 {
  if(p.X<HeaderWidth||RowAt(p.Y) is not {Kind:Lane.Speed} row)return default;var best=default(SpeedPick);var bd=8.0;
  if(ShownCurve is { } c)for(var i=0;i<c.Length;i++){var d=(new Point(X(c[i].TimeMs),SpeedY(row,c[i].Speed))-p).Length;if(d<=bd){bd=d;best=new(1,i);}}
  if(best.Kind==0&&ShownFreezes is { } f)for(var i=0;i<f.Length;i++){var d=Math.Abs(X(f[i].TimeMs)-p.X);if(d<=Math.Min(bd,6)){bd=d;best=new(2,i);}}
  return best;
 }
 void DrawSpeed(DrawingContext dc,Row row,double w)
 {
  var one=Math.Round(SpeedY(row,1))+.5;dc.DrawLine(P(B(0x50A0A0A0),1),new Point(HeaderWidth,one),new Point(w,one));
  if(ShownCurve is { } c&&c.Length>0)
  {
   // The curve is filled towards the 1x line: amber below it (slow), teal above it (fast).
   Point? last=null;var line=P(B(0xFFE8E8E8),1.5);var from=Math.Max(HeaderWidth,0d);
   for(var x=from;x<=w;x+=2)
   {
    var s=ValorantMvm.TimeCurve.SpeedAt(c,Ms(x));var y=SpeedY(row,s);if(Math.Abs(s-1)>.005)dc.DrawRectangle(B(s<1?0x60F0A330u:0x6045C8B8u),null,new Rect(x,Math.Min(y,one),2,Math.Abs(y-one)));
    var at=new Point(x,y);if(last is { } l)dc.DrawLine(line,l,at);last=at;
   }
  }
  if(ShownFreezes is { } f)for(var i=0;i<f.Length;i++)
  {
   var x=X(f[i].TimeMs);if(x<HeaderWidth-60||x>w+6)continue;var on=speedPick==new SpeedPick(2,i);dc.DrawRoundedRectangle(on?KeySelected:B(0xFFF4F7FA),P(B(0xFF15283B),1),new Rect(x-2.5,row.Top+4,5,row.Height-8),1.5,1.5);
   var t=T(Seconds(f[i].Seconds)+(f[i].OrbitDeg==0?"":$" · {f[i].OrbitDeg.ToString("0",CultureInfo.InvariantCulture)}°"),10,on?KeySelected:Text);if(i==f.Length-1||X(f[i+1].TimeMs)-x>t.Width+12)dc.DrawText(t,new Point(x+6,row.Top+3));
  }
  if(ShownCurve is { } points)for(var i=0;i<points.Length;i++)
  {
   var x=X(points[i].TimeMs);if(x<HeaderWidth-6||x>w+6)continue;var on=speedPick==new SpeedPick(1,i);dc.DrawEllipse(on?KeySelected:B(points[i].Speed<1?0xFFF0A330u:points[i].Speed>1?0xFF45C8B8u:0xFFD4D4D4u),P(B(0xFF101010),1),new Point(x,SpeedY(row,points[i].Speed)),on?4.5:3.5,on?4.5:3.5);
  }
 }
 void DrawSpeedHeader(DrawingContext dc,Row row)
 {
  var mid=row.Top+row.Height/2;Mid(dc,Icon("\uEC4A",11,Label),10,mid);Mid(dc,T("Speed",12,Text),30,mid);
  foreach(var s in new[]{4d,1,.05}){var t=T(ReplaySpeed.Display(s),9,Label);Mid(dc,t,HeaderWidth-8-t.Width,SpeedY(row,s));}
 }
 string[]? DescribeSpeed(Point p)
 {
  if(p.X<HeaderWidth)return ["Speed","Ramps and frozen moments, in playback and in renders","Right-click the lane to add one"];
  switch(SpeedAt(p))
  {
   case{Kind:1} pick when ShownCurve is { } c:return [$"{ReplaySpeed.Display(c[pick.Index].Speed)} · {TimelineInk.Clock(c[pick.Index].TimeMs)}","Drag up or down for speed, sideways to retime","Shift-drag moves the whole ramp"];
   case{Kind:2} pick when ShownFreezes is { } f:return [$"Frozen for {Seconds(f[pick.Index].Seconds)} · {TimelineInk.Clock(f[pick.Index].TimeMs)}",f[pick.Index].OrbitDeg==0?"The camera stays":$"The camera turns {f[pick.Index].OrbitDeg.ToString("0",CultureInfo.InvariantCulture)}°","Drag sideways to move it"];
  }
  var ms=Clamp(Ms(p.X));return [$"{ReplaySpeed.Display(Math.Round(ShownCurve is {Length:>0} curve?ValorantMvm.TimeCurve.SpeedAt(curve,ms):1,2))} at {TimelineInk.Clock(ms)}","Double-click to add a point"];
 }
 bool SpeedDown(Point p,int clicks)
 {
  if(RowAt(p.Y) is not {Kind:Lane.Speed} row||p.X<HeaderWidth)return false;var hit=SpeedAt(p);
  if(clicks==2&&hit.Kind==0){var at=Clamp(Ms(p.X));CommitSpeed(()=>(SpeedEdits.Add(timeCurve,at,timeCurve is {Length:>0} c?Math.Round(ValorantMvm.TimeCurve.SpeedAt(c,at),3):1),freezes),"Speed point added.");SelectSpeed(at);return true;}
  if(clicks==2&&hit.Kind!=0){if(hit.Kind==1)AskPointSpeed(hit.Index);else AskHold(hit.Index);return true;}
  if(hit.Kind==0){if(speedPick!=default){speedPick=default;InvalidateVisual();}return false;}
  ClearKeySelection();ClearSceneSelection();speedPick=speedDown=hit;speedModifiers=SelectionModifiers;speedAxis=0;downAt=p;gesture=Gesture.PendingSpeed;if(PointerForChecks is null)CaptureMouse();InvalidateVisual();return true;
 }
 void SelectSpeed(long at){var i=Array.FindIndex(timeCurve??[],x=>x.TimeMs==at);speedPick=i<0?default:new(1,i);InvalidateVisual();}
 // The first few pixels choose the direction: a drag changes the time or the speed, never both by accident.
 void DragSpeed(Point p)
 {
  if(gesture==Gesture.PendingSpeed)
  {
   var dx=Math.Abs(p.X-downAt.X);var dy=Math.Abs(p.Y-downAt.Y);if(Math.Max(dx,dy)<=ClickSlop)return;
   gesture=Gesture.DragSpeed;speedAxis=speedDown.Kind==1&&dy>dx&&(speedModifiers&ModifierKeys.Shift)==0?2:1;BeginCancellable();Cursor=speedAxis==2?Cursors.SizeNS:Cursors.SizeWE;
  }
  var delta=(long)Math.Round((p.X-downAt.X)/Width2*(ViewEnd-ViewStart));
  if(speedDown.Kind==2&&freezes is { } f)freezeShown=SpeedEdits.MoveFreeze(f,speedDown.Index,NearPlayhead(f[speedDown.Index].TimeMs+delta),Max);
  else if(speedDown.Kind==1&&timeCurve is { } c)
  {
   if(speedAxis==2){if(Rows().FirstOrDefault(r=>r.Kind==Lane.Speed) is {Height:>0} row)speedShown=SpeedEdits.SetSpeed(c,speedDown.Index,SpeedEdits.Snap(SpeedOf(row,p.Y)));}
   else{var (a,b)=(speedModifiers&ModifierKeys.Shift)!=0?SpeedEdits.Ramp(c,speedDown.Index):(speedDown.Index,speedDown.Index);speedShown=SpeedEdits.Shift(c,a,b,NearPlayhead(c[speedDown.Index].TimeMs+delta)-c[speedDown.Index].TimeMs,Max);}
  }
  hover=null;InvalidateVisual();RenderOverlay();
 }
 long NearPlayhead(long ms)=>Math.Abs(X(ms)-X(playhead))<=5&&playhead>=Min&&playhead<=Max?playhead:ms;
 void DropSpeed(){speedShown=null;freezeShown=null;speedAxis=0;}
 void FinishSpeedDrag(TimeCurvePoint[]? curve,FreezePoint[]? held)
 {
  if(curve is not null&&!curve.SequenceEqual(timeCurve??[]))SpeedEdited?.Invoke(curve,freezes,"Speed ramp changed.");else if(held is not null&&!held.SequenceEqual(freezes??[]))SpeedEdited?.Invoke(timeCurve,held,"Frozen moment moved.");
 }
 void CommitSpeed(Func<(TimeCurvePoint[]? Curve,FreezePoint[]? Freezes)> edit,string note){var (curve,held)=edit();SpeedEdited?.Invoke(curve,held,note);}
 internal bool DeleteSelectedSpeed()
 {
  if(!SpeedSelected)return false;var pick=speedPick;speedPick=default;
  if(pick.Kind==1)CommitSpeed(()=>(SpeedEdits.Delete(timeCurve!,pick.Index,pick.Index),freezes),"Speed point deleted.");else CommitSpeed(()=>(timeCurve,SpeedEdits.DeleteFreeze(freezes!,pick.Index)),"Frozen moment deleted.");
  return true;
 }
 internal void ClearSpeedSelection(){if(speedPick==default)return;speedPick=default;InvalidateVisual();}
 void AskPointSpeed(int index)
 {
  if(timeCurve is not { } c||index>=c.Length||AskSpeedValue?.Invoke("Speed","Speed at this point, 0.01 to 4 (1 is normal)",ReplaySpeed.Number(c[index].Speed)) is not { } typed)return;
  if(!ReplaySpeed.TryParse(typed,out var speed))throw new InvalidDataException(ReplaySpeed.Range);CommitSpeed(()=>(SpeedEdits.SetSpeed(c,index,speed),freezes),"Speed set to "+ReplaySpeed.Display(speed)+".");
 }
 void AskHold(int index)
 {
  if(freezes is not { } f||index>=f.Length||AskSpeedValue?.Invoke("Frozen moment","Seconds to hold, 0.1 to 20",f[index].Seconds.ToString("0.###",CultureInfo.InvariantCulture)) is not { } typed)return;
  if(!double.TryParse(typed.Trim().TrimEnd('s').Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var seconds)||seconds<FrozenMoment.MinSeconds||seconds>FrozenMoment.MaxSeconds)throw new InvalidDataException("Hold a frozen moment for 0.1 to 20 seconds.");
  CommitSpeed(()=>(timeCurve,SpeedEdits.SetFreeze(f,index,seconds,f[index].OrbitDeg)),"Hold set to "+Seconds(seconds)+".");
 }
 internal event Action<Action>? SpeedCommand;// the studio runs menu commands inside its own error handling
 ContextMenu? SpeedMenu(Point p)
 {
  if(RowAt(p.Y) is not {Kind:Lane.Speed}||p.X<HeaderWidth)return null;var menu=new ContextMenu{PlacementTarget=this};var hit=SpeedAt(p);var at=Clamp(Ms(p.X));
  void Add(ItemsControl to,string title,Action action,bool check=false){var item=new MenuItem{Header=title,IsChecked=check};item.Click+=(s,e)=>{if(SpeedCommand is { } run)run(action);else action();};to.Items.Add(item);}
  if(hit.Kind!=0&&speedPick!=hit){speedPick=hit;InvalidateVisual();}
  if(hit.Kind==1&&timeCurve is { } c)
  {
   var i=hit.Index;var speed=new MenuItem{Header="Speed"};foreach(var s in new[]{.1,.2,.25,.35,.5,1,1.5,2,4}){var v=s;Add(speed,ReplaySpeed.Display(v),()=>CommitSpeed(()=>(SpeedEdits.SetSpeed(c,i,v),freezes),"Speed set to "+ReplaySpeed.Display(v)+"."),c[i].Speed==v);}
   speed.Items.Add(new Separator());Add(speed,"Other…",()=>AskPointSpeed(i));menu.Items.Add(speed);Add(menu,"Delete point",()=>DeleteSelectedSpeed());var (a,b)=SpeedEdits.Ramp(c,i);if(b>a)Add(menu,"Delete ramp",()=>CommitSpeed(()=>(SpeedEdits.Delete(c,a,b),freezes),"Speed ramp deleted."));
  }
  else if(hit.Kind==2&&freezes is { } f)
  {
   var i=hit.Index;var hold=new MenuItem{Header="Hold"};foreach(var s in new[]{.5,1,1.5,2,3,5}){var v=s;Add(hold,Seconds(v),()=>CommitSpeed(()=>(timeCurve,SpeedEdits.SetFreeze(f,i,v,f[i].OrbitDeg)),"Hold set to "+Seconds(v)+"."),f[i].Seconds==v);}
   hold.Items.Add(new Separator());Add(hold,"Other…",()=>AskHold(i));menu.Items.Add(hold);var orbit=new MenuItem{Header="Camera"};
   foreach(var (name,d) in new[]{("Stays",0d),("Turns 90°",90),("Turns 180°",180),("Turns 360°",360),("Turns −90°",-90),("Turns −180°",-180),("Turns −360°",-360)}){var v=d;Add(orbit,name,()=>CommitSpeed(()=>(timeCurve,SpeedEdits.SetFreeze(f,i,f[i].Seconds,v)),"Frozen moment changed."),f[i].OrbitDeg==v);}
   menu.Items.Add(orbit);Add(menu,"Delete frozen moment",()=>DeleteSelectedSpeed());
  }
  else Add(menu,"Add speed point",()=>{CommitSpeed(()=>(SpeedEdits.Add(timeCurve,at,timeCurve is {Length:>0} k?Math.Round(ValorantMvm.TimeCurve.SpeedAt(k,at),3):1),freezes),"Speed point added.");SelectSpeed(at);});
  menu.Items.Add(new Separator());AddSpeedCommands(menu,at);return menu;
 }
 // The ramp and freeze commands, shared by the speed lane and the work-area menu.
 void AddSpeedCommands(ContextMenu menu,long at)
 {
  var ramp=new MenuItem{Header=$"Speed ramp at {TimelineInk.Clock(at)}"};
  foreach(var (name,i,tip) in new[]{("Snap",0,"Quick dip to 0.2x and straight back"),("Slam",1,"Near freeze at 0.08x, then a fast burst out"),("Drift",2,"A long, gentle glide at 0.35x")}){var item=new MenuItem{Header=name,ToolTip=tip};item.Click+=(s,e)=>SpeedRampRequested?.Invoke(at,i);ramp.Items.Add(item);}
  var freeze=new MenuItem{Header=$"Freeze at {TimelineInk.Clock(at)}"};
  for(var r=0;r<FrozenMoment.Recipes.Length;r++){var recipe=r;var item=new MenuItem{Header=FrozenMoment.Recipes[r].Name,ToolTip=FrozenMoment.Recipes[r].Tip};item.Click+=(s,e)=>FreezeRequested?.Invoke(at,recipe);freeze.Items.Add(item);}
  void Add(string title,Action action,bool enabled,string tip){var item=new MenuItem{Header=title,IsEnabled=enabled,ToolTip=tip};item.Click+=(s,e)=>action();menu.Items.Add(item);}
  menu.Items.Add(ramp);menu.Items.Add(freeze);Add("Clear frozen moments",()=>FreezesCleared?.Invoke(),freezes is {Length:>0},"Render without held moments");Add("Clear speed ramps",()=>TimeCurveCleared?.Invoke(),timeCurve is {Length:>0},"Back to the plain playback and render speed");
 }
 // Checks: a press at one point and a release at another, with the modifiers held, through the mouse path.
 internal void DragSpeedForChecks(Point from,Point to){var saved=PointerForChecks;PointerForChecks=()=>from;try{LeftDown(from,1);PointerForChecks=()=>to;DragSpeed(to);LeftUp(to);}finally{PointerForChecks=saved;}}
 internal Point? SpeedPointForChecks(int kind,int index)=>Rows().FirstOrDefault(r=>r.Kind==Lane.Speed) is {Height:>0} row?kind==1?new Point(X(timeCurve![index].TimeMs),SpeedY(row,timeCurve[index].Speed)):new Point(X(freezes![index].TimeMs),row.Top+8):null;
 internal ContextMenu? SpeedMenuForChecks(Point p)=>SpeedMenu(p);
}
