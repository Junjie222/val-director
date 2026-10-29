using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// --measure-playback <new.json>: plays the bundled replay viewer for 3 s (off-screen allowed) and reports replay-time
// advances per second, GPU render callbacks per second and CPU draw-submission times. Measurement only.
static class PlaybackMeasure
{
 public static async Task RunAsync(string output)
 {
  if(File.Exists(output))throw new IOException("Measurement output must be new.");
  var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;var size=(Environment.GetEnvironmentVariable("MVM_MEASURE_SIZE")??"1280x840").Split("x");viewer.MinWidth=200;viewer.MinHeight=150;viewer.Width=double.Parse(size[0]);viewer.Height=double.Parse(size[1]);viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU viewport missing.");
   for(var i=0;i<200&&gpu.RenderCallbacks<2;i++)await Task.Delay(50);
   ((Slider)viewer.FindName("SceneTimeline")).Value=460000;await Task.Delay(500);
   var renders0=gpu.RenderCallbacks;var time0=viewer.CurrentReplayFrame!.TimeMs;var advances=new List<long>();var draws=new List<double>();var gpuMs=new List<double>();var gaps2=new List<double>();
   void OnRendering(object? s,EventArgs e){var t=viewer.CurrentReplayFrame?.TimeMs??0;if(advances.Count==0||advances[^1]!=t)advances.Add(t);draws.Add(gpu.LastCpuDrawSubmissionMs);if(gpu.LastGpuFrameMs>0)gpuMs.Add(gpu.LastGpuFrameMs);gaps2.Add(gpu.LastCallbackGapMs);}
   System.Windows.Media.CompositionTarget.Rendering+=OnRendering;
   var watch=Stopwatch.StartNew();((System.Windows.Controls.Primitives.ButtonBase)viewer.FindName("PlayPath")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   await Task.Delay(3000);watch.Stop();System.Windows.Media.CompositionTarget.Rendering-=OnRendering;
   ((System.Windows.Controls.Primitives.ButtonBase)viewer.FindName("PausePath")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
   var seconds=watch.Elapsed.TotalSeconds;var renders=gpu.RenderCallbacks-renders0;var gaps=advances.Zip(advances.Skip(1),(a,b)=>b-a).ToArray();
   File.WriteAllText(output,JsonSerializer.Serialize(new{Offscreen=NativePlacement.Offscreen,TimerIntervalMs=viewer.DiagnosticTimerIntervalMs,RenderClock=viewer.ProfileRenderingClock,Seconds=seconds,
    ReplayAdvancesPerSecond=Math.Round(advances.Count/seconds,1),GpuRenderCallbacksPerSecond=Math.Round(renders/seconds,1),
    MedianAdvanceMs=gaps.Length==0?0:gaps.Order().ElementAt(gaps.Length/2),MaxAdvanceMs=gaps.Length==0?0:gaps.Max(),
    MedianCpuDrawMs=draws.Count==0?0:Math.Round(draws.Order().ElementAt(draws.Count/2),2),MaxCpuDrawMs=draws.Count==0?0:Math.Round(draws.Max(),2),ReplayStartMs=time0,Gpu=gpu.GpuName,MedianGpuFrameMs=gpuMs.Count==0?0:Math.Round(gpuMs.Order().ElementAt(gpuMs.Count/2),2),ViewportPixels=gpu.ActualWidth*gpu.ActualHeight,DrawItems=gpu.DrawItems,TrianglesLastFrame=gpu.LastTrianglesDrawn,WorldMeshesLastFrame=gpu.LastWorldDrawn,ShadowCastersLastFrame=gpu.LastShadowCasters,MedianCallbackGapMs=gaps2.Count==0?0:Math.Round(gaps2.Order().ElementAt(gaps2.Count/2),1)},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{viewer.Close();}
 }
}
