using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ValorantMvm;

// Headless WPF interaction checks. They exercise the real dispatcher and routed input paths;
// no Window, GPU, user project or installed preview is created.
static class TimelineInteractionVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool value,string name){if(!value)throw new InvalidOperationException("Failed: "+name);checks.Add(name);}
  Point pointer=new(600,8);var seq=new SequencerTimeline{PointerForChecks=()=>pointer};
  seq.SetRange(0,120000,true);seq.Measure(new Size(1000,300));seq.Arrange(new Rect(0,0,1000,300));seq.UpdateLayout();
  var seeks=new List<long>();seq.Scrub+=ms=>{seeks.Add(ms);seq.Playhead=ms;};
  void Move(double x){pointer=new(x,8);seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});}
  void Release(){seq.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent});}
  void Start(){pointer=new(600,8);seq.PressForChecks(pointer);}
  void Wait(){var frame=new DispatcherFrame();var stop=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(160)};stop.Tick+=(_,_)=>{stop.Stop();frame.Continue=false;};stop.Start();Dispatcher.PushFrame(frame);}
  void Window(){seq.Fit(40000,60000);}
  try
  {
   Window();Start();var first=seq.ViewStart;Move(1000);var seek=seeks[^1];Wait();
   Require(seq.ViewStart>first&&seeks[^1]>seek&&seq.ViewEnd-seq.ViewStart<22000,"Holding a scrubber at the right edge continuously pans and seeks without changing zoom");
   var progressed=seq.ViewStart;var seekCount=seeks.Count;Wait();
   Require(seq.ViewStart>progressed&&seeks.Count>seekCount,"A stationary pointer keeps panning on later dispatcher ticks");
   Move(600);progressed=seq.ViewStart;Wait();Require(seq.ViewStart==progressed,"Moving the scrubber away from the edge stops panning immediately");
   Move(1000);Wait();Release();progressed=seq.ViewStart;seekCount=seeks.Count;Wait();
   Require(!seq.IsScrubbing&&seq.ViewStart==progressed&&seeks.Count==seekCount,"Releasing the scrubber stops both edge panning and repeated seeks");
   Window();Start();Move(SequencerTimeline.HeaderWidth-80);first=seq.ViewStart;seek=seeks[^1];Wait();
   Require(seq.ViewStart<first&&seeks[^1]<seek&&seeks[^1]>=seq.ViewStart-1,"Holding over the left header pans left and keeps the scrubber at the visible track edge");Release();
   seq.Fit(110000,120000);Start();Move(1200);Wait();
   Require(seq.ViewEnd==120000&&seeks[^1]==120000,"Right edge panning stops at the replay end and never seeks beyond it");Release();
   seq.Fit(0,10000);Start();Move(-200);Wait();
   Require(seq.ViewStart==0&&seeks[^1]==0,"Left edge panning stops at the replay start and never seeks before it");Release();
   Window();Start();Move(1000);seq.PointerForChecks=null;
   seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.LostMouseCaptureEvent});seq.PointerForChecks=()=>pointer;
   progressed=seq.ViewStart;seekCount=seeks.Count;Wait();
   Require(!seq.IsScrubbing&&seq.ViewStart==progressed&&seeks.Count==seekCount,"Losing mouse capture ends the scrub gesture and its edge timer");
   Window();Start();Move(1000);seq.PointerForChecks=null;progressed=seq.ViewStart;seekCount=seeks.Count;Wait();seq.PointerForChecks=()=>pointer;
   Require(!seq.IsScrubbing&&seq.ViewStart==progressed&&seeks.Count==seekCount,"A timer tick with no captured left button ends scrubbing even without a release event");
  }
  finally{Release();seq.PointerForChecks=null;}
  CheckStickyRuler(Require);return checks;
 }
 static void CheckStickyRuler(Action<bool,string> require)
 {
  Point pointer=new();var seq=new SequencerTimeline{PointerForChecks=()=>pointer};seq.SetRange(0,120000,true);seq.Fit(40000,60000);seq.Playhead=50000;
  seq.SetKeys([new CameraKey{Id="camera",TimeMs=50000}],"Campath",-1);
  seq.SetSceneKeys([..Enumerable.Range(0,20).Select(i=>new SceneLane("p"+i,"Property "+i,[new SceneLaneKey(50000,"linear","1")],false))]);
  var scroller=new ScrollViewer{Content=seq,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
  scroller.ScrollChanged+=(_,_)=>seq.VerticalViewOffset=scroller.VerticalOffset;
  scroller.Measure(new Size(1000,180));scroller.Arrange(new Rect(0,0,1000,180));scroller.UpdateLayout();scroller.ScrollToVerticalOffset(160);scroller.UpdateLayout();
  require(scroller.VerticalOffset==160,"Expanded scene lanes can scroll inside a compact timeline panel");
  var bitmap=new RenderTargetBitmap(1000,180,96,96,PixelFormats.Pbgra32);bitmap.Render(scroller);var pixels=new byte[1000*180*4];bitmap.CopyPixels(pixels,4000,0);var at=(8*1000+(int)seq.XForChecks(50000)-4)*4;
  require(pixels[at]==0x2C&&pixels[at+1]==0x62&&pixels[at+2]==0xE8,"The playback handle remains visible on the pinned ruler after vertical scrolling");
  var seeks=new List<long>();seq.Scrub+=seeks.Add;
  void Down(double x,double y){pointer=new(x,y);seq.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseDownEvent});}
  void Up(){seq.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent});}
  Down(seq.XForChecks(50000),scroller.VerticalOffset+8);Up();
  require(seeks.SequenceEqual(new[]{50000L})&&seq.SceneSelection.Count==0,"Clicking the pinned ruler scrubs instead of selecting a scene key behind it");
  seeks.Clear();var p9=seq.RowsForChecks.First(r=>r.Lane=="SceneProperty"&&r.Index==9);Down(seq.XForChecks(50000),p9.Top+p9.Height/2);Up();
  require(p9.Top>scroller.VerticalOffset+SequencerTimeline.RulerHeight&&seeks.Count==0&&seq.SceneSelection.SequenceEqual(new[]{("p9",50000L)}),"A scene key below the pinned ruler keeps its original row hit coordinates");
  seq.SetWorkArea(new ReplayWorkArea(45000,55000));Down(seq.XForChecks(45000),scroller.VerticalOffset+SequencerTimeline.WorkBarTop+4);
  pointer=new(seq.XForChecks(46000),pointer.Y);seq.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=Mouse.MouseMoveEvent});Up();
  require(seq.WorkArea.StartMs==46000&&seq.WorkArea.EndMs==55000,"Work-area handles on the pinned ruler retain their trim hit coordinates");
 }
}
