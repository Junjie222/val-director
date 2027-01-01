using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// Camera graph: the active campath's channels as curves over the timeline's own time view. Each channel is drawn to its own
// vertical scale (they have different units); the active channel's values label the grid. Click a channel in the list to make
// it active, click its swatch to show or hide it. Drag a key up or down to change that channel's value and sideways to retime it
// (Shift keeps the drag to one direction); the curve follows while dragging and the edit is committed on release as one undo step.
// Click empty space to scrub, wheel to zoom around the cursor, double-click a key to go to it, double-click empty space to fit
// the campath, Esc cancels a drag.
sealed class CampathGraph : FrameworkElement
{
 const double RulerHeight=20,PadTop=8,PadBottom=10,LegendRow=19,HitRadius=8;
 static readonly uint[] Ink=[0xFFE0565B,0xFF6CC56E,0xFF5B9BE8,0xFFE8A04C,0xFFB58AE8,0xFF4CC3C7,0xFFE3D45A,0xFF9AA4AD];
 static readonly Brush Back=TimelineInk.B(0xFF161616),HeaderBack=TimelineInk.B(0xFF1E1E1E),RulerBack=TimelineInk.B(0xFF232323),Label=TimelineInk.B(0xFF8C8C8C),Text=TimelineInk.B(0xFFD4D4D4),
  PlayheadFill=TimelineInk.B(0xFFE8622C),ActiveRow=TimelineInk.B(0xFF1C2734),KeyFill=TimelineInk.B(0xFFF0A330),Card=TimelineInk.B(0xF41F1F1F);
 static readonly Pen GridPen=TimelineInk.P(0x18FFFFFF,1),TickPen=TimelineInk.P(0xFF3A3A3A,1),PlayheadPen=TimelineInk.P(0xFFE8622C,1.5),KeyPen=TimelineInk.P(0xFF101010,1),SelectedPen=TimelineInk.P(0xFFFFFFFF,1.5),
  RowLine=TimelineInk.P(0xFF101010,1),CardPen=TimelineInk.P(0xFF3E3E3E,1),KeyLine=TimelineInk.P(0x30F0A330,1);
 CameraShot? shot;CampathCurves.Series? series;double viewStart,viewEnd=1;long playhead,duration=1;string? selectedKey;CampathChannel active=CampathChannel.X;
 readonly bool[] shown=[true,true,true,true,true,false,true,true];
 // An in-progress key drag: the key, the channel, where the pointer and the key started, and the channel's scale frozen at the
 // start so the grid does not slide under the pointer while the curve changes.
 sealed record Drag(string KeyId,CampathChannel Channel,Point Start,long Time,double Value,double Min,double Max){public long NewTime=Time;public double NewValue=Value;public bool Moved;}
 Drag? drag;bool scrubbing;(string KeyId,CampathChannel Channel)? hover;Point? pointer;
 public event Action<long>? Scrub;public event Action<string,long,CameraPose>? KeyEdited;public event Action<string>? KeySelected,KeyActivated;public event Action<double,double>? ViewRequested;
 public CampathGraph(){ClipToBounds=true;Focusable=true;FocusVisualStyle=null;Cursor=Cursors.Arrow;SnapsToDevicePixels=true;}
 public CampathChannel ActiveChannel{get=>active;set{if(active==value)return;active=value;shown[(int)value]=true;InvalidateVisual();}}
 public bool IsShown(CampathChannel c)=>shown[(int)c];
 public void Show(CampathChannel c,bool on){if(shown[(int)c]==on)return;shown[(int)c]=on;if(!on&&active==c)active=CampathCurves.All.FirstOrDefault(x=>shown[(int)x]&&CampathCurves.Editable(x),active);InvalidateVisual();}
 public long Playhead{get=>playhead;set{if(playhead==value)return;playhead=value;InvalidateVisual();}}
 public string? SelectedKeyId{get=>selectedKey;set{if(selectedKey==value)return;selectedKey=value;InvalidateVisual();}}
 public bool IsDragging=>drag is not null;
 // The live campath object (re-read after every edit) and the match length that bounds key times.
 public void SetShot(CameraShot? campath,long durationMs){shot=campath;duration=Math.Max(1,durationMs);drag=null;hover=null;Resample();}
 public void SetView(double start,double end){if(!(end>start))end=start+1;if(viewStart==start&&viewEnd==end)return;viewStart=start;viewEnd=end;Resample();}
 internal CampathCurves.Series? SeriesForChecks=>series;internal (double Left,double Top,double Width,double Height) PlotForChecks=>(PlotLeft,PlotTop,PlotWidth,PlotHeight);
 internal Point? KeyPointForChecks(string keyId,CampathChannel c)=>KeyPoint(Current,series,keyId,c,null);
 internal void DragForChecks(string keyId,CampathChannel c,Vector delta,bool shift=false){if(KeyPoint(Current,series,keyId,c,null) is not { } p)return;Begin(keyId,c,p);Move(p+delta,shift);Finish(true);}
 double PlotLeft=>SequencerTimeline.HeaderWidth;double PlotTop=>RulerHeight+PadTop;double PlotWidth=>Math.Max(10,ActualWidth-PlotLeft-10);double PlotHeight=>Math.Max(10,ActualHeight-PlotTop-PadBottom);
 double X(double ms)=>PlotLeft+(ms-viewStart)/(viewEnd-viewStart)*PlotWidth;double Ms(double x)=>viewStart+(x-PlotLeft)/PlotWidth*(viewEnd-viewStart);
 static double Y(double value,(double Min,double Max) range,double top,double height)=>top+height-(value-range.Min)/(range.Max-range.Min)*height;
 CameraShot? Current=>shot is { Keys.Count: >=1 }?shot:null;
 CameraShot? Drafted=>drag is { Moved: true } d&&shot is not null?CampathCurves.Draft(shot,d.KeyId,d.NewTime,d.Channel,d.NewValue,duration):Current;
 void Resample()
 {
  var source=Drafted;series=source is null?null:CampathCurves.Sample(source,(long)Math.Floor(Math.Max(0,viewStart)),(long)Math.Ceiling(Math.Min(duration,Math.Max(viewStart+1,viewEnd))),(int)Math.Clamp(PlotWidth/2,64,1200));
  InvalidateVisual();
 }
 protected override void OnRenderSizeChanged(SizeChangedInfo info){base.OnRenderSizeChanged(info);Resample();}
 (double Min,double Max) RangeOf(CampathChannel c)=>drag is { } d&&d.Channel==c?(d.Min,d.Max):series!.Range(c);
 Point? KeyPoint(CameraShot? source,CampathCurves.Series? data,string keyId,CampathChannel c,(double Min,double Max)? range)
 {
  if(source is null||data is null||!CampathCurves.Editable(c))return null;var index=source.Keys.FindIndex(k=>k.Id==keyId);if(index<0||index>=data.KeyIndex.Length||data.KeyIndex[index]<0)return null;
  var i=data.KeyIndex[index];return new(X(data.Times[i]),Y(data.Values[(int)c][i],range??RangeOf(c),PlotTop,PlotHeight));
 }
 FormattedText Ft(string text,double size,Brush brush,bool bold=false)=>new(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,bold?TimelineInk.UiBold:TimelineInk.Ui,size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip);
 protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi){base.OnDpiChanged(oldDpi,newDpi);InvalidateVisual();}
 protected override void OnRender(DrawingContext dc)
 {
  double w=ActualWidth,h=ActualHeight;if(w<=0||h<=0)return;
  dc.DrawRectangle(Back,null,new Rect(0,0,w,h));dc.DrawRectangle(RulerBack,null,new Rect(0,0,w,RulerHeight));dc.DrawRectangle(HeaderBack,null,new Rect(0,RulerHeight,PlotLeft,h-RulerHeight));
  dc.DrawLine(RowLine,new(PlotLeft,0),new(PlotLeft,h));dc.DrawLine(RowLine,new(0,RulerHeight),new(w,RulerHeight));
  // ---- channel list: swatch (shown or hidden), name and the value at the playhead
  var source=Drafted;CameraPose? now=source is { Keys.Count: >=2 }?CameraMath.SampleUnattached(source,Math.Clamp(playhead,0,86_400_000)):source is { Keys.Count: 1 }?CampathCurves.Pose(source.Keys[0]):null;
  dc.DrawText(Ft(shot?.Name??"Camera",11,Label),new(10,3));
  foreach(var c in CampathCurves.All)
  {
   var row=LegendRect(c);if(c==active)dc.DrawRectangle(ActiveRow,null,row);var ink=TimelineInk.B(Ink[(int)c]);var on=shown[(int)c];
   var swatch=new Rect(row.X+10,row.Y+5,9,9);if(on)dc.DrawRoundedRectangle(ink,null,swatch,2,2);else dc.DrawRoundedRectangle(null,TimelineInk.P(Ink[(int)c],1),swatch,2,2);
   dc.DrawText(Ft(CampathCurves.Label(c),11.5,on?Text:Label,c==active),new(row.X+26,row.Y+2));
   var value=c==CampathChannel.Speed?(series is { } s&&s.Times.Length>0?CampathCurves.Format(c,s.Values[7][Nearest(s.Times,playhead)]):null):now is { } p?CampathCurves.Format(c,CampathCurves.Value(p,c)):null;
   if(value is not null){var text=Ft(value,11,on?Label:TimelineInk.B(0xFF5A5A5A));dc.DrawText(text,new(row.Right-8-text.Width,row.Y+2.5));}
  }
  dc.PushClip(new RectangleGeometry(new Rect(PlotLeft,0,w-PlotLeft,h)));
  // ---- time ruler (same steps as the timeline would pick for this zoom)
  var span=viewEnd-viewStart;double[] steps=[10,20,50,100,200,500,1000,2000,5000,10000,15000,30000,60000,120000,300000,600000];var step=steps.FirstOrDefault(v=>v/span*PlotWidth>=70,steps[^1]);
  for(var t=Math.Floor(viewStart/step)*step;t<=viewEnd;t+=step){var x=X(t);if(x<PlotLeft-1)continue;dc.DrawLine(TickPen,new(x,RulerHeight-6),new(x,RulerHeight));dc.DrawLine(GridPen,new(x,RulerHeight),new(x,h));dc.DrawText(Ft(TimelineInk.Clock((long)t,step<1000),10,Label),new(x+3,3));}
  if(series is null||source is null||source.Keys.Count<2)
  {
   var hint=Ft(source is null?"This camera has no keys yet.":"Add a second key to draw its curves.",12,Label);dc.DrawText(hint,new(PlotLeft+(PlotWidth-hint.Width)/2,PlotTop+(PlotHeight-hint.Height)/2));
   DrawPlayhead(dc,h);dc.Pop();return;
  }
  // ---- value grid of the active channel
  var activeRange=RangeOf(active);var activeInk=TimelineInk.B(TimelineInk.Alpha(Ink[(int)active],0xB0));
  for(var i=0;i<=4;i++){var v=activeRange.Min+(activeRange.Max-activeRange.Min)*i/4;var y=Y(v,activeRange,PlotTop,PlotHeight);dc.DrawLine(GridPen,new(PlotLeft,y),new(w,y));if(shown[(int)active])dc.DrawText(Ft(CampathCurves.Format(active,v),10,activeInk),new(PlotLeft+4,y-13));}
  // ---- key times, then curves (the active one last, on top)
  foreach(var i in series.KeyIndex)if(i>=0){var x=X(series.Times[i]);dc.DrawLine(KeyLine,new(x,RulerHeight),new(x,h));}
  foreach(var c in CampathCurves.All.OrderBy(c=>c==active?1:0))
  {
   if(!shown[(int)c])continue;var range=RangeOf(c);var values=series.Values[(int)c];var dim=c!=active;
   var geometry=new StreamGeometry();using(var g=geometry.Open())
   {
    g.BeginFigure(new(X(series.Times[0]),Y(values[0],range,PlotTop,PlotHeight)),c==CampathChannel.Speed,false);
    for(var i=1;i<values.Length;i++)g.LineTo(new(X(series.Times[i]),Y(values[i],range,PlotTop,PlotHeight)),true,true);
    if(c==CampathChannel.Speed){g.LineTo(new(X(series.Times[^1]),PlotTop+PlotHeight),false,false);g.LineTo(new(X(series.Times[0]),PlotTop+PlotHeight),false,false);}
   }
   geometry.Freeze();
   if(c==CampathChannel.Speed)dc.DrawGeometry(TimelineInk.B(TimelineInk.Alpha(Ink[7],dim?(byte)0x1C:(byte)0x34)),TimelineInk.P(TimelineInk.Alpha(Ink[7],dim?(byte)0x70:(byte)0xD0),1),geometry);
   else dc.DrawGeometry(null,TimelineInk.P(TimelineInk.Alpha(Ink[(int)c],dim?(byte)0x8C:(byte)0xFF),dim?1.2:1.8,true),geometry);
   if(!CampathCurves.Editable(c))continue;
   for(var k=0;k<source.Keys.Count;k++)
   {
    if(k>=series.KeyIndex.Length||series.KeyIndex[k]<0)continue;var i=series.KeyIndex[k];var p=new Point(X(series.Times[i]),Y(values[i],range,PlotTop,PlotHeight));var id=source.Keys[k].Id;
    var hot=hover is { } hv&&hv.KeyId==id&&hv.Channel==c||drag is { } d&&d.KeyId==id&&d.Channel==c;var size=hot?5.2:dim?3:4.2;
    var shape=new StreamGeometry();using(var g=shape.Open()){g.BeginFigure(new(p.X,p.Y-size),true,true);g.LineTo(new(p.X+size,p.Y),true,false);g.LineTo(new(p.X,p.Y+size),true,false);g.LineTo(new(p.X-size,p.Y),true,false);}shape.Freeze();
    dc.DrawGeometry(dim?TimelineInk.B(TimelineInk.Alpha(Ink[(int)c],0xC0)):id==selectedKey?Brushes.White:KeyFill,id==selectedKey&&!dim?SelectedPen:KeyPen,shape);
   }
  }
  DrawPlayhead(dc,h);
  // ---- read-out card for the key under the pointer or being dragged
  var target=drag is { } dg?(dg.KeyId,dg.Channel):hover;
  if(target is { } tg&&KeyPoint(source,series,tg.KeyId,tg.Channel,null) is { } at)
  {
   var index=source.Keys.FindIndex(k=>k.Id==tg.KeyId);var key=source.Keys[index];var text=Ft($"Key {index+1}  ·  {CampathCurves.Label(tg.Channel)} {CampathCurves.Format(tg.Channel,CampathCurves.Value(CampathCurves.Pose(key),tg.Channel))}  ·  {TimelineInk.Clock(key.TimeMs)}",11,Text);
   var card=new Rect(Math.Min(w-text.Width-22,Math.Max(PlotLeft+4,at.X+12)),Math.Max(RulerHeight+4,at.Y-30),text.Width+14,text.Height+8);dc.DrawRoundedRectangle(Card,CardPen,card,3,3);dc.DrawText(text,new(card.X+7,card.Y+4));
  }
  dc.Pop();
 }
 void DrawPlayhead(DrawingContext dc,double h){var x=X(playhead);if(x<PlotLeft-1||x>ActualWidth+1)return;dc.DrawLine(PlayheadPen,new(x,0),new(x,h));dc.DrawGeometry(PlayheadFill,null,TimelineInk.Poly(new(x-5,0),new(x+5,0),new(x+5,7),new(x,12),new(x-5,7)));}
 static int Nearest(long[] times,long t){var i=Array.BinarySearch(times,t);if(i>=0)return i;i=~i;if(i<=0)return 0;if(i>=times.Length)return times.Length-1;return t-times[i-1]<=times[i]-t?i-1:i;}
 Rect LegendRect(CampathChannel c)=>new(0,RulerHeight+6+(int)c*LegendRow,PlotLeft-1,LegendRow);
 CampathChannel? LegendAt(Point p){foreach(var c in CampathCurves.All)if(LegendRect(c).Contains(p))return c;return null;}
 (string KeyId,CampathChannel Channel)? KeyAt(Point p)
 {
  var source=Current;if(source is null||series is null||source.Keys.Count<2||p.X<PlotLeft)return null;(string,CampathChannel)? best=null;var bestDistance=HitRadius*HitRadius;
  // The active channel wins a tie so overlapping dots stay predictable.
  foreach(var c in CampathCurves.All.OrderBy(c=>c==active?0:1))
  {
   if(!shown[(int)c]||!CampathCurves.Editable(c))continue;
   foreach(var key in source.Keys){if(KeyPoint(source,series,key.Id,c,null) is not { } at)continue;var d=(at-p).LengthSquared;if(d<bestDistance-(c==active?0:.01)){bestDistance=d;best=(key.Id,c);}}
  }
  return best;
 }
 // The campath's key range with a margin on each side, for a fit.
 internal (double Start,double End)? FitRange(){if(shot is not { Keys.Count: >=2 } s)return null;double a=s.Keys[0].TimeMs,b=s.Keys[^1].TimeMs;var margin=Math.Max(250,(b-a)*.06);return (Math.Max(0,a-margin),Math.Min(duration,b+margin));}
 void Begin(string keyId,CampathChannel c,Point at)
 {
  var key=shot!.Keys.First(k=>k.Id==keyId);var range=series!.Range(c);var index=shot.Keys.IndexOf(key);var i=series.KeyIndex[index];
  drag=new(keyId,c,at,key.TimeMs,series.Values[(int)c][i],range.Min,range.Max);active=c;selectedKey=keyId;
 }
 void Move(Point p,bool constrain)
 {
  if(drag is not { } d)return;var delta=p-d.Start;if(!d.Moved&&delta.Length<3)return;d.Moved=true;
  if(constrain){if(Math.Abs(delta.X)>=Math.Abs(delta.Y))delta.Y=0;else delta.X=0;}
  d.NewTime=Math.Clamp(d.Time+(long)Math.Round(delta.X/PlotWidth*(viewEnd-viewStart)),0,duration);d.NewValue=d.Value-delta.Y/PlotHeight*(d.Max-d.Min);Resample();
 }
 void Finish(bool commit)
 {
  if(drag is not { } d)return;drag=null;
  if(commit&&d.Moved&&shot is not null)
  {
   var edited=CampathCurves.Draft(shot,d.KeyId,d.NewTime,d.Channel,d.NewValue,duration).Keys.First(k=>k.Id==d.KeyId);
   KeyEdited?.Invoke(d.KeyId,edited.TimeMs,CampathCurves.Pose(edited));
  }
  Resample();
 }
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
 {
  base.OnMouseLeftButtonDown(e);Focus();var p=e.GetPosition(this);
  if(LegendAt(p) is { } c)
  {
   if(p.X<24)Show(c,!shown[(int)c]);else if(CampathCurves.Editable(c))ActiveChannel=c;else Show(c,!shown[(int)c]);
   e.Handled=true;return;
  }
  if(KeyAt(p) is { } hit)
  {
   if(e.ClickCount==2){KeyActivated?.Invoke(hit.KeyId);e.Handled=true;return;}
   Begin(hit.KeyId,hit.Channel,p);KeySelected?.Invoke(hit.KeyId);CaptureMouse();InvalidateVisual();e.Handled=true;return;
  }
  if(p.X>=PlotLeft&&e.ClickCount==2&&FitRange() is { } fit){ViewRequested?.Invoke(fit.Start,fit.End);e.Handled=true;return;}
  if(p.X>=PlotLeft){scrubbing=true;CaptureMouse();Scrub?.Invoke((long)Math.Clamp(Math.Round(Ms(p.X)),0,duration));e.Handled=true;}
 }
 protected override void OnMouseMove(MouseEventArgs e)
 {
  base.OnMouseMove(e);var p=e.GetPosition(this);pointer=p;
  if(drag is not null){Move(p,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));return;}
  if(scrubbing){Scrub?.Invoke((long)Math.Clamp(Math.Round(Ms(p.X)),0,duration));return;}
  var next=KeyAt(p);if(next!=hover){hover=next;Cursor=next is null?Cursors.Arrow:Cursors.SizeAll;InvalidateVisual();}
 }
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);if(drag is not null)Finish(true);scrubbing=false;if(IsMouseCaptured)ReleaseMouseCapture();}
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);if(drag is not null)Finish(false);scrubbing=false;}
 protected override void OnMouseLeave(MouseEventArgs e){base.OnMouseLeave(e);pointer=null;if(hover is not null){hover=null;Cursor=Cursors.Arrow;InvalidateVisual();}}
 protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.Key==Key.Escape&&drag is not null){Finish(false);if(IsMouseCaptured)ReleaseMouseCapture();e.Handled=true;}}
 protected override void OnMouseWheel(MouseWheelEventArgs e)
 {
  base.OnMouseWheel(e);var p=e.GetPosition(this);if(p.X<PlotLeft)return;var pivot=Ms(p.X);var factor=e.Delta>0?1/1.25:1.25;var span=Math.Clamp((viewEnd-viewStart)*factor,50,duration);
  var start=pivot-(pivot-viewStart)/(viewEnd-viewStart)*span;ViewRequested?.Invoke(start,start+span);e.Handled=true;
 }
}
