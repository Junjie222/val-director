using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Wpf;

namespace ValorantMvm;

static class GpuViewportProbe
{
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root))throw new IOException("GPU probe output must be new.");Directory.CreateDirectory(root);
  if(Process.GetProcessesByName("VALORANT-Win64-Shipping").Length>0)throw new InvalidOperationException("GPU probe skipped while VALORANT is running.");
  if(!NativePlacement.Available)throw new InvalidOperationException("GPU probe requires a secondary display.");
  var control=new GLWpfControl();var window=new Window{Title="Valorant Director isolated GPU probe - closes automatically",Content=control,Width=720,Height=480,ShowActivated=false,ShowInTaskbar=false,Topmost=true,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.ProbeTop};
  var frames=0;string? vendor=null,renderer=null,version=null;var clock=Stopwatch.StartNew();
  control.Render+=delta=>
  {
   if(vendor is null){vendor=GL.GetString(StringName.Vendor);renderer=GL.GetString(StringName.Renderer);version=GL.GetString(StringName.Version);}
   GL.ClearColor(.15f,.25f,.42f,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);frames++;
  };
  try
  {
   control.Start(new GLWpfControlSettings{MajorVersion=4,MinorVersion=1,RenderContinuously=true});window.Show();await Task.Delay(2500);
   if(frames==0)throw new InvalidOperationException("The OpenGL control created no live render callbacks.");
   File.WriteAllText(Path.Combine(root,"gpu-probe.json"),JsonSerializer.Serialize(new{Completed=true,Vendor=vendor,Renderer=renderer,Version=version,RenderCallbacks=frames,ElapsedMs=clock.Elapsed.TotalMilliseconds,WindowVisible=window.IsVisible,Width=control.ActualWidth,Height=control.ActualHeight},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
}
