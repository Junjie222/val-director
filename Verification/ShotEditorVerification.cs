using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-shot-editor <new-dir> (Dolly pass): campath model checks. No GPU and no replay scene are loaded: the export uses a
// synthetic world and a deterministic fake renderer, so it proves frame timing, authored camera, PNG/proof writing and
// cancellation, not rendered pixels. Linear/EaseInOut equality is checked bit-for-bit against a table sampled from the base build.
static class ShotEditorVerification
{
 // Studio reference build's v1 take (final-verification/cinematic-workflow-1/camera-take.mvmshot.json), byte-for-byte.
 const string ReferenceTakeSha256="f261ae0de682b3f9b9117633c36771cb9d8da5fb6c836babb7feafeb4247d180";
 const string ReferenceTakeBase64="ew0KICAiRm9ybWF0IjogIm12bS1yZXBsYXktY2FtZXJhLXRha2UtMSIsDQogICJTb3VyY2VSZXBsYXlTaGEyNTYiOiAiYTdkMjZjMWVkMmEwMWRjYzE2MDcwYjg3MDg1YTEwYTc2ZmY0ZGUwYjJhMGM1YmU0MzY4YjdlMTU4MmJhMTQzYyIsDQogICJTb3VyY2VDbGlwU2hhMjU2IjogIjQyMWYxMzMzOTYwMTMxMzA1MTkxZjI1NWJiMTBmZDNjZmJjMGQwM2E0NWI2OWFkNWFiZTYwNTgxNGRiNzgzMDkiLA0KICAiU2NlbmVTaGEyNTYiOiAiMjIyZmU5NzEyZjBmMWI1ODIwODcwNzE0YWQ0NjA5MDkxODk5MjY1NzlhNWIwODVhMDkyZWUyODRjZDUwZDE1YyIsDQogICJTb3VyY2VXaW5kb3ciOiB7DQogICAgIlN0YXJ0TXMiOiA0NTg3NTksDQogICAgIkVuZE1zIjogNDcwMjI4DQogIH0sDQogICJTaG90Ijogew0KICAgICJJZCI6ICI3MWZiMWRjNS1iYjJhLTRmMDktOWQ1ZC1hNzcyNmU3NDgyYTciLA0KICAgICJOYW1lIjogIk93bmVkIHJlcGxheSBjYW1lcmEgdGFrZSA0NjAuMDAwLTQ2Mi4wMDAgcyIsDQogICAgIkRlbW9JZCI6ICJhN2QyNmMxZWQyYTAxZGNjMTYwNzBiODcwODVhMTBhNzZmZjRkZTBiMmEwYzViZTQzNjhiN2UxNTgyYmExNDNjIiwNCiAgICAiS2V5cyI6IFsNCiAgICAgIHsNCiAgICAgICAgIklkIjogImJmZGFjNWQ2LTZkNjEtNDI0Ni1hNzgzLTczNDUyYzhiMDVhMSIsDQogICAgICAgICJUaW1lTXMiOiA0NjAwMDAsDQogICAgICAgICJYIjogNjI0Mi4xNjI5MDY4MjQyMjQsDQogICAgICAgICJZIjogMzgxMC4xMTMzMjUwNzM0Nzc0LA0KICAgICAgICAiWiI6IDYyOC45NTQ4ODkzODU5Mjg0LA0KICAgICAgICAiWWF3IjogLTEzLjE2NzExNDI1NzgxMjUsDQogICAgICAgICJQaXRjaCI6IC04Ljg0Mzk5NDE0MDYyNSwNCiAgICAgICAgIlJvbGwiOiAwLA0KICAgICAgICAiRm92IjogMTAzLA0KICAgICAgICAiQ3V0IjogZmFsc2UNCiAgICAgIH0sDQogICAgICB7DQogICAgICAgICJJZCI6ICI1NzFlMWI5Zi1iYTk5LTQ5ODctYmIyZC1jNzkwOGZhZjQzOTAiLA0KICAgICAgICAiVGltZU1zIjogNDYyMDAwLA0KICAgICAgICAiWCI6IDYzMDIuODA4Nzg5OTg4MjA1LA0KICAgICAgICAiWSI6IDQwMTguNDAzMDc1NTQyMjQ1NSwNCiAgICAgICAgIloiOiA0MTcuNDI4NTA0MjYwMDc0NTMsDQogICAgICAgICJZYXciOiAxNjQuNzQwNzUzMTczODI4MTIsDQogICAgICAgICJQaXRjaCI6IDE2LjAwODMwMDc4MTI1LA0KICAgICAgICAiUm9sbCI6IDAsDQogICAgICAgICJGb3YiOiAxMTEsDQogICAgICAgICJDdXQiOiBmYWxzZQ0KICAgICAgfQ0KICAgIF0NCiAgfQ0KfQ==";
 const string SyntheticWorld="synthetic world for the shot editor check (no recorded state)";
 static readonly JsonSerializerOptions Indented=new(){WriteIndented=true};
 static CameraPose Pose(CameraKey k)=>new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
 static CameraKey Key(long t,double x,double y,double z,double yaw,double pitch,double roll,double fov,bool cut=false)=>
  new(){Id=Guid.NewGuid().ToString("D"),TimeMs=t,X=x,Y=y,Z=z,Yaw=yaw,Pitch=pitch,Roll=roll,Fov=fov,Cut=cut};
 static CameraShot Shot(CameraInterpolation mode,params CameraKey[] keys)=>
  new(){Id=Guid.NewGuid().ToString("D"),Name="Spline check",DemoId=ReplayClip.ExpectedReplaySha256,Keys=keys.ToList(),Interpolation=mode};
 static CameraShot Retimed(CameraShot shot,CameraInterpolation mode){var copy=CameraMath.CopyShot(shot);copy.Interpolation=mode;return copy;}
 static bool Refused(Action action){try{action();return false;}catch(InvalidDataException){return true;}}
 static string J(object value)=>JsonSerializer.Serialize(value);
 static double Norm(double x,double y,double z)=>Math.Sqrt(x*x+y*y+z*z);
 static ReplayFrame World(long time)=>new(time,new CameraPose(0,0,0,0,0,0,103),0,0,false,false,SyntheticWorld,"none (synthetic)","synthetic","synthetic");
 // Largest velocity jump at interior keys, from 1 ms differences, relative to the larger neighbouring secant speed.
 static double ContinuityJump(CameraShot shot,Func<CameraPose,CameraPose,double[]> delta,Func<CameraKey,CameraKey,double[]> secant)
 {
  double worst=0;
  for(var i=1;i<shot.Keys.Count-1;i++)
  {
   var t=shot.Keys[i].TimeMs;var left=delta(CameraMath.Sample(shot,t-1),CameraMath.Sample(shot,t));var right=delta(CameraMath.Sample(shot,t),CameraMath.Sample(shot,t+1));
   var sl=secant(shot.Keys[i-1],shot.Keys[i]).Select(v=>v/(shot.Keys[i].TimeMs-shot.Keys[i-1].TimeMs)).ToArray();var sr=secant(shot.Keys[i],shot.Keys[i+1]).Select(v=>v/(shot.Keys[i+1].TimeMs-shot.Keys[i].TimeMs)).ToArray();
   double Size(double[] v)=>Math.Sqrt(v.Sum(x=>x*x));var scale=Math.Max(Math.Max(Size(sl),Size(sr)),1e-12);
   worst=Math.Max(worst,Size(left.Zip(right,(a,b)=>b-a).ToArray())/scale);
  }
  return worst;
 }
 static byte[] FakeFrame(ReplayFrame frame,int width,int height)
 {
  var pixels=new byte[width*height*4];var seed=(int)(frame.TimeMs%997)+(int)Math.Round(frame.Camera.X)*7+(int)Math.Round(frame.Camera.Yaw*10);
  for(var y=0;y<height;y++)for(var x=0;x<width;x++){var i=(y*width+x)*4;pixels[i]=(byte)(x+seed);pixels[i+1]=(byte)(y*3+seed);pixels[i+2]=(byte)((x^y)+seed/3);pixels[i+3]=255;}
  return pixels;
 }
 static byte[] DecodePng(string file)
 {
  using var stream=File.OpenRead(file);var decoder=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
  var bitmap=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
  bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);return pixels;
 }
 // Top: X/Y path of spline (blue) vs linear (grey) through the keys (orange). Bottom: speed over time (spline continuous at keys).
 static void Plot(string file,CameraShot spline)
 {
  var linear=Retimed(spline,CameraInterpolation.Linear);var start=spline.Keys[0].TimeMs;var end=spline.Keys[^1].TimeMs;
  var points=Enumerable.Range(0,(int)(end-start)+1).Select(i=>start+i).ToArray();
  var s=points.Select(t=>CameraMath.Sample(spline,t)).ToArray();var l=points.Select(t=>CameraMath.Sample(linear,t)).ToArray();
  double minX=s.Concat(l).Min(p=>p.X),maxX=s.Concat(l).Max(p=>p.X),minY=s.Concat(l).Min(p=>p.Y),maxY=s.Concat(l).Max(p=>p.Y);
  const int W=960,H=640;var visual=new DrawingVisual();using(var g=visual.RenderOpen())
  {
   g.DrawRectangle(new SolidColorBrush(Color.FromRgb(18,20,24)),null,new Rect(0,0,W,H));
   Point Map(CameraPose p)=>new(40+(p.X-minX)/(maxX-minX)*(W-80),30+(maxY-p.Y)/(maxY-minY)*(380-60));
   void Line(CameraPose[] path,Brush brush,double width){var geometry=new StreamGeometry();using(var c=geometry.Open()){c.BeginFigure(Map(path[0]),false,false);c.PolyLineTo(path.Skip(1).Select(Map).ToList(),true,false);}g.DrawGeometry(null,new Pen(brush,width),geometry);}
   Line(l,Brushes.Gray,1.5);Line(s,new SolidColorBrush(Color.FromRgb(90,170,255)),2.5);
   foreach(var k in spline.Keys)g.DrawEllipse(Brushes.Orange,null,Map(Pose(k)),5,5);
   double Speed(CameraPose[] path,int i)=>i==0?0:Norm(path[i].X-path[i-1].X,path[i].Y-path[i-1].Y,path[i].Z-path[i-1].Z);
   var speeds=Enumerable.Range(1,points.Length-1).SelectMany(i=>new[]{Speed(s,i),Speed(l,i)}).ToArray();var top=speeds.Max()*1.1;
   Point SpeedPoint(int i,double v)=>new(40+(double)i/(points.Length-1)*(W-80),H-30-v/top*(H-430));
   void SpeedLine(CameraPose[] path,Brush brush,double width){var geometry=new StreamGeometry();using(var c=geometry.Open()){c.BeginFigure(SpeedPoint(1,Speed(path,1)),false,false);c.PolyLineTo(Enumerable.Range(2,points.Length-2).Select(i=>SpeedPoint(i,Speed(path,i))).ToList(),true,false);}g.DrawGeometry(null,new Pen(brush,width),geometry);}
   g.DrawLine(new Pen(Brushes.DimGray,1),new Point(40,H-30),new Point(W-40,H-30));
   foreach(var k in spline.Keys){var x=40+(double)(k.TimeMs-start)/(end-start)*(W-80);g.DrawLine(new Pen(Brushes.Orange,1){DashStyle=DashStyles.Dash},new Point(x,410),new Point(x,H-30));}
   SpeedLine(l,Brushes.Gray,1.5);SpeedLine(s,new SolidColorBrush(Color.FromRgb(90,170,255)),2);
   var typeface=new Typeface("Segoe UI");void Text(string t,double x,double y)=>g.DrawText(new FormattedText(t,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,typeface,13,Brushes.Gainsboro,1),new Point(x,y));
   Text("Camera path X/Y (top view): blue = Spline (centripetal Catmull-Rom), grey = Linear, orange = keys",40,6);
   Text("Speed (cm per ms) over time: Spline is continuous at keys (dashed); Linear jumps",40,388);
  }
  var bitmap=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  NativeStage.WriteAtomicFile(file,encoder.Save);
 }
 // --verify-shot-editor-gpu <new-dir>: CinematicShotEditor.ExportAsync with the real native GPU renderer (off-screen window).
 // A Linear 3-key campath inside the AK window must reproduce the existing camera-take export byte-for-byte; the Spline version
 // of the same keys must match it exactly at the key times and differ between them.
 public static async Task RunGpuAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Shot editor GPU verification output must be new.");
  if(!NativePlacement.Available)throw new InvalidOperationException("Off-screen placement (MVM_OFFSCREEN=1) is required for native GPU verification.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool okay,string label){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   for(var tries=0;tries<120&&viewer.GpuViewport?.RenderCallbacks<2;tries++)await Task.Delay(50);
   var gpu=viewer.GpuViewport;if(gpu is not {RenderCallbacks:>=2,ProfileGpuViewmodel:true})throw new InvalidOperationException("Native GPU viewport did not present: "+viewer.StatusText);
   var takePath=Path.Combine(root,"take","camera-take.mvmshot.json");var take=ReplayCinematicTake.Create(clip,460000,takePath);
   var mid=clip.Seek(461000).Camera;take.Capture(461000,mid with{X=mid.X+120,Z=mid.Z+40,Yaw=CameraMath.Wrap(mid.Yaw+35),Fov=95},false);take.Save();var shot=take.Shot;
   Check(shot.Keys.Count==3&&shot.Interpolation==CameraInterpolation.Linear&&clip.SegmentAt(460000)==clip.SegmentAt(462000),"Three-key Linear take inside the AK window (460-462 s)");
   var previous=gpu.CurrentFrame;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;
   var legacyDir=Path.Combine(root,"take-export");await ReplaySequenceExport.RunGpuCinematicAsync(clip,gpu,shot,takePath,legacyDir,12);
   var editor=new CinematicShotEditor(new List<CameraShot>{shot},ReplayClip.ExpectedReplaySha256,ReplayCinematicTake.WholeMatchMs,t=>clip.Seek(t));
   Task<byte[]> Render(ReplayFrame frame)=>gpu.CaptureExportFrameAsync(frame,w,h,CancellationToken.None,includeFirstPersonOverlay:false);
   var declared=new CampathRenderInfo("opengl_preview_renderer_offscreen","owned_replay_clip_seek_validated_window",ReplayClip.ExpectedClipSha256,CameraTakeSha256:ProjectSession.Hash(takePath),SceneSha256:gpu.SourceScene.SourceSha256);
   // The editor itself never touches the preview; it must call restorePreview after the last frame (the renderer moved the preview).
   ReplayFrame? beforeRestore=null;var restores=0;void Restore(){beforeRestore=gpu.CurrentFrame;restores++;if(previous is not null)gpu.SetReplayFrame(previous);}
   var linearDir=await editor.ExportAsync(viewer,Path.Combine(root,"campath-linear"),12,(_,_)=>{},CancellationToken.None,Render,declared,Restore)??throw new InvalidOperationException(editor.LastMessage);
   var lastLinear=beforeRestore;var restoredAfterLinear=gpu.CurrentFrame==previous;
   editor.SetInterpolation(CameraInterpolation.Spline);
   var splineDir=await editor.ExportAsync(viewer,Path.Combine(root,"campath-spline"),12,(_,_)=>{},CancellationToken.None,Render,restorePreview:Restore)??throw new InvalidOperationException(editor.LastMessage);
   var lastSpline=beforeRestore;
   Check(previous is not null&&restores==2&&lastLinear is {TimeMs:462000}&&lastLinear!=previous&&lastLinear.Camera==CameraMath.Sample(shot,462000)&&lastSpline is {TimeMs:462000}&&lastSpline.Camera==CameraMath.Sample(editor.Active,462000)&&restoredAfterLinear&&gpu.CurrentFrame==previous,
    "ExportAsync calls restorePreview once per render after its last frame: each render left the GPU preview on its last camera frame (462.000 s, last key camera) and the hook put the earlier preview frame back");
   string[] Frames(string dir)=>Directory.GetFiles(dir,"frame-*.png").OrderBy(f=>f,StringComparer.Ordinal).ToArray();
   var legacy=Frames(legacyDir);var linear=Frames(linearDir);var spline=Frames(splineDir);
   Check(legacy.Length==25&&linear.Length==25&&spline.Length==25&&legacy.All(f=>new FileInfo(f).Length>100000),"All three GPU exports wrote 25 nonempty 1280x720 PNG frames");
   Check(legacy.Zip(linear).All(z=>ProjectSession.Hash(z.First)==ProjectSession.Hash(z.Second)),"Camera export with the GPU renderer reproduces the existing camera-take export byte-for-byte (Linear)");
   var keyFrames=new[]{0,12,24};var differing=Enumerable.Range(0,25).Count(i=>ProjectSession.Hash(spline[i])!=ProjectSession.Hash(linear[i]));
   Check(keyFrames.All(i=>ProjectSession.Hash(spline[i])==ProjectSession.Hash(linear[i]))&&differing>=10,$"Spline frames equal Linear exactly at the three key times and differ between them ({differing} of 22 in-between frames differ)");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(linearDir,"proof.json"))))
    Check(proof.RootElement.GetProperty("WorldSource").GetString()==declared.WorldSource&&proof.RootElement.GetProperty("WorldSourceSha256").GetString()==ReplayClip.ExpectedClipSha256&&
     proof.RootElement.GetProperty("CameraTakeSha256").GetString()==declared.CameraTakeSha256&&!proof.RootElement.GetProperty("Overlays").GetBoolean()&&!proof.RootElement.GetProperty("FirstPersonOverlay").GetBoolean()&&
     proof.RootElement.GetProperty("SceneSha256").GetString()==ReplayClip.ExpectedSceneSha256,
     "Linear camera proof records the declared world source (clip SHA-256), the take SHA-256, the scene the GPU renderer drew, no overlays and no first-person weapon");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(splineDir,"proof.json"))))
    Check(proof.RootElement.GetProperty("Complete").GetBoolean()&&proof.RootElement.GetProperty("Renderer").GetString()==CampathRenderInfo.Default.Renderer&&proof.RootElement.GetProperty("Interpolation").GetString()=="Spline"&&
     proof.RootElement.GetProperty("WorldSource").GetString()==CampathRenderInfo.Default.WorldSource&&proof.RootElement.GetProperty("SceneSha256").ValueKind==JsonValueKind.Null&&
     proof.RootElement.GetProperty("Frames").EnumerateArray().All(f=>f.GetProperty("Equipment").GetString()!.StartsWith("AK",StringComparison.Ordinal)&&!f.TryGetProperty("RecordedEquipment",out _)),
     "Spline proof (default provenance) is complete, marks the renderer and world source undeclared, names no scene and keeps the AK equipment per frame");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Count=checks.Count,Checks=checks,TakeExport=legacyDir,LinearCampathExport=linearDir,SplineCampathExport=splineDir,
    LegacyFrameSha256=legacy.Select(f=>ProjectSession.Hash(f)),SplineFrameSha256=spline.Select(f=>ProjectSession.Hash(f)),DifferingSplineFrames=differing,
    Scope="Off-screen native GPU renderer (raster unless MVM_EXPORT_PATHTRACE=1), inside one validated AK window via ReplayClip.Seek; whole-match world frames (SeekWorld) are the match component's and were not used."},Indented));
  }
  finally{viewer.Close();}
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Shot editor verification output must be new.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool okay,string label){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var metrics=new Dictionary<string,object?>();
  // 1. Linear/EaseInOut: bit-identical to the base build's sampler.
  var cache=new Dictionary<string,CameraShot>();
  var golden=CameraGoldenTable.Compute((json,time)=>{if(!cache.TryGetValue(json,out var s))cache[json]=s=JsonSerializer.Deserialize<CameraShot>(json)!;var p=CameraMath.Sample(s,time);return [p.X,p.Y,p.Z,p.Yaw,p.Pitch,p.Roll,p.Fov];});
  File.WriteAllText(Path.Combine(root,"golden-current-table.json"),JsonSerializer.Serialize(new{golden.Sha256,golden.Rows,BaseSha256=CameraGoldenTable.BaseSha256,Table=golden.Table.Split('\n',StringSplitOptions.RemoveEmptyEntries)},Indented));
  Check(golden.Rows==CameraGoldenTable.BaseRows&&golden.Sha256==CameraGoldenTable.BaseSha256,$"Linear and EaseInOut samples (with cuts, wraps, holds and refusals) are bit-identical to the base build: {golden.Rows} rows, table {golden.Sha256[..16]}");
  metrics["GoldenTableSha256"]=golden.Sha256;metrics["GoldenRows"]=golden.Rows;
  // 2. Spline properties.
  var random=new Random(20261018);double R(double lo,double hi)=>lo+random.NextDouble()*(hi-lo);
  var keys=new List<CameraKey>();long at=5000;for(var i=0;i<12;i++){keys.Add(Key(at,R(-5000,5000),R(-5000,5000),R(-300,800),R(-180,180),R(-80,80),R(-30,30),R(20,120)));at+=random.Next(150,4000);}
  var spline=Shot(CameraInterpolation.Spline,keys.ToArray());CameraMath.ValidateDraft(spline,86_400_000);
  Check(keys.All(k=>CameraMath.Sample(spline,k.TimeMs)==Pose(k)),"Spline passes exactly through every key pose");
  Check(CameraMath.Sample(spline,0)==Pose(keys[0])&&CameraMath.Sample(spline,4999)==Pose(keys[0])&&CameraMath.Sample(spline,keys[^1].TimeMs+1)==Pose(keys[^1])&&CameraMath.Sample(spline,86_400_000)==Pose(keys[^1]),"Spline holds the first and last key pose outside the key range");
  int pitchFovOvershoot=0,arcOvershoot=0,samples=0;var segment=0;double maxAngleStep=0;CameraPose? before=null;
  for(var t=keys[0].TimeMs;t<=keys[^1].TimeMs;t++)
  {
   while(keys[segment+1].TimeMs<t)segment++;var a=keys[segment];var b=keys[segment+1];var p=CameraMath.Sample(spline,t);CameraMath.ValidatePose(p);samples++;
   if(p.Pitch<Math.Min(a.Pitch,b.Pitch)||p.Pitch>Math.Max(a.Pitch,b.Pitch)||p.Fov<Math.Min(a.Fov,b.Fov)||p.Fov>Math.Max(a.Fov,b.Fov))pitchFovOvershoot++;
   bool InArc(double from,double to,double value){var arc=CameraMath.Wrap(to-from);var d=CameraMath.Wrap(value-from);if(Math.Abs(d-arc)<1e-9||Math.Abs(d)<1e-9)return true;return arc>=0?d>=0&&d<=arc:d<=0&&d>=arc;}
   if(!InArc(a.Yaw,b.Yaw,p.Yaw)||!InArc(a.Roll,b.Roll,p.Roll))arcOvershoot++;
   if(before is not null)maxAngleStep=Math.Max(maxAngleStep,Math.Max(Math.Abs(CameraMath.Wrap(p.Yaw-before.Yaw)),Math.Abs(CameraMath.Wrap(p.Roll-before.Roll))));before=p;
  }
  Check(samples>10000&&pitchFovOvershoot==0,$"Spline pitch and FOV never leave their segment's key range ({samples} one-ms samples, monotone cubic)");
  Check(arcOvershoot==0&&maxAngleStep<5,$"Spline yaw/roll stay on each segment's shortest arc with no wrap jumps (largest 1 ms step {maxAngleStep:0.###} deg)");
  metrics["SplineSamples"]=samples;metrics["MaxAngleStepDegPerMs"]=maxAngleStep;
  var wrap=Shot(CameraInterpolation.Spline,Key(0,0,0,0,170,0,175,90),Key(1000,100,0,0,-170,10,-175,90),Key(2000,200,0,0,175,0,170,90),Key(3000,300,0,0,-160,0,-170,90));
  var nearBack=true;for(long t=0;t<=3000;t++){var p=CameraMath.Sample(wrap,t);if(Math.Abs(CameraMath.Wrap(p.Yaw-180))>20.000001||Math.Abs(CameraMath.Wrap(p.Roll-180))>10.000001)nearBack=false;}
  Check(nearBack&&CameraMath.Sample(wrap,500).Yaw is >170 or < -170,"Spline yaw/roll cross +/-180 by the short way (never swing through 0)");
  var smooth=Shot(CameraInterpolation.Spline,Key(0,0,0,0,0,-10,0,60),Key(700,350,120,10,40,5,5,70),Key(2600,900,-300,40,120,20,-5,95),Key(3100,1000,-280,45,170,-15,10,80),Key(6000,400,600,0,-150,0,0,100),Key(6900,300,650,-10,-120,8,-3,90));
  double[] PosDelta(CameraPose a,CameraPose b)=>[b.X-a.X,b.Y-a.Y,b.Z-a.Z];double[] PosSecant(CameraKey a,CameraKey b)=>[b.X-a.X,b.Y-a.Y,b.Z-a.Z];
  double[] AngDelta(CameraPose a,CameraPose b)=>[CameraMath.Wrap(b.Yaw-a.Yaw),b.Pitch-a.Pitch,b.Fov-a.Fov,CameraMath.Wrap(b.Roll-a.Roll)];double[] AngSecant(CameraKey a,CameraKey b)=>[CameraMath.Wrap(b.Yaw-a.Yaw),b.Pitch-a.Pitch,b.Fov-a.Fov,CameraMath.Wrap(b.Roll-a.Roll)];
  var splinePosJump=ContinuityJump(smooth,PosDelta,PosSecant);var splineAngJump=ContinuityJump(smooth,AngDelta,AngSecant);
  var linearPosJump=ContinuityJump(Retimed(smooth,CameraInterpolation.Linear),PosDelta,PosSecant);var linearAngJump=ContinuityJump(Retimed(smooth,CameraInterpolation.Linear),AngDelta,AngSecant);
  Check(splinePosJump<0.02&&splineAngJump<0.02&&linearPosJump>0.2,FormattableString.Invariant($"Spline velocity is continuous at keys: largest jump {splinePosJump:P2} (position) / {splineAngJump:P2} (angles, FOV) of the secant speed vs {linearPosJump:P0} for Linear"));
  metrics["Continuity"]=new{SplinePosition=splinePosJump,SplineAnglesFov=splineAngJump,LinearPosition=linearPosJump,LinearAnglesFov=linearAngJump,Method="max over interior keys of |v(t+1)-v(t-1)| from 1 ms differences / max neighbouring secant speed"};
  var two=Shot(CameraInterpolation.Spline,Key(1000,-50,20,5,-90,-20,10,40),Key(4000,950,-180,65,30,40,-20,110));var twoLinear=Retimed(two,CameraInterpolation.Linear);double twoGap=0;
  for(long t=1000;t<=4000;t++){var p=CameraMath.Sample(two,t);var q=CameraMath.Sample(twoLinear,t);twoGap=Math.Max(twoGap,new[]{p.X-q.X,p.Y-q.Y,p.Z-q.Z,CameraMath.Wrap(p.Yaw-q.Yaw),p.Pitch-q.Pitch,CameraMath.Wrap(p.Roll-q.Roll),p.Fov-q.Fov}.Max(x=>Math.Abs(x)));}
  Check(twoGap<1e-6,$"A two-key spline equals the linear path (largest difference {twoGap:E1})");
  var hold=Shot(CameraInterpolation.Spline,Key(0,10,20,30,0,0,0,90),Key(1000,10,20,30,0,0,0,90),Key(2500,500,20,30,45,0,0,90));double holdDrift=0;var holdFinite=true;
  for(long t=0;t<=2500;t++){var p=CameraMath.Sample(hold,t);if(!double.IsFinite(p.X+p.Y+p.Z))holdFinite=false;if(t<=1000)holdDrift=Math.Max(holdDrift,Norm(p.X-10,p.Y-20,p.Z-30));}
  Check(holdFinite&&holdDrift<1e-3,$"Repeated key positions hold still and stay finite (drift {holdDrift:E1} cm)");
  var cut=Shot(CameraInterpolation.Spline,Key(0,0,0,0,0,0,0,90),Key(1000,100,0,0,10,0,0,90),Key(2000,900,50,0,40,0,0,80,true),Key(3000,1000,60,0,50,0,0,70));
  Check(CameraMath.Sample(cut,1999)==Pose(cut.Keys[1])&&CameraMath.Sample(cut,2000)==Pose(cut.Keys[2])&&Refused(()=>CameraMath.ValidateDraft(cut,86_400_000)),"A cut inside a spline still holds then jumps when sampled, but new spline cameras refuse cuts");
  var order=new long[]{6900,0,3100,1234,700,2600,5999};var first=order.Select(t=>CameraMath.Sample(smooth,t)).ToArray();var second=order.Reverse().Select(t=>CameraMath.Sample(smooth,t)).Reverse().ToArray();
  Check(first.SequenceEqual(second),"Spline sampling is stateless and deterministic in any order");
  Plot(Path.Combine(root,"spline-vs-linear.png"),smooth);
  // Documented, not refused: position is not clamped per segment, so a hairpin swings past its keys (angles/FOV never do).
  var hairpin=Shot(CameraInterpolation.Spline,Key(0,0,0,0,0,0,0,90),Key(1000,1000,0,0,0,0,0,90),Key(2000,1000,500,0,0,0,0,90),Key(3000,0,500,0,0,0,0,90));
  metrics["PositionHairpin"]=new{Keys="X 0,1000,1000,0 / Y 0,0,500,500 at 0-3 s",MaxSampledX=Enumerable.Range(0,3001).Max(t=>CameraMath.Sample(hairpin,t).X),Note="centripetal Catmull-Rom position can pass a key value on sharp turns; only angles and FOV are clamped per segment"};
  // 3. ValidateDraft.
  CameraShot Draft(CameraInterpolation mode,int count,Action<CameraShot>? edit=null){var s=Shot(mode,Enumerable.Range(0,count).Select(i=>Key(i*10L,i,0,0,0,0,0,90)).ToArray());edit?.Invoke(s);return s;}
  const long Max=ReplayCinematicTake.WholeMatchMs;
  Check(!Refused(()=>CameraMath.ValidateDraft(Draft(CameraInterpolation.Spline,0),Max))&&!Refused(()=>CameraMath.ValidateDraft(Draft(CameraInterpolation.Spline,1),Max))&&!Refused(()=>CameraMath.ValidateDraft(Draft(CameraInterpolation.Spline,1000),Max))&&
   !Refused(()=>CameraMath.ValidateDraft(Draft(CameraInterpolation.Linear,3,s=>s.Keys[2].Cut=true),Max)),"ValidateDraft accepts 0, 1 and 1,000 keys and keeps loaded legacy Linear cuts");
  var refusals=new (string Label,CameraShot Shot)[]{("1,001 keys",Draft(CameraInterpolation.Spline,1001)),("duplicate key ID",Draft(CameraInterpolation.Spline,3,s=>s.Keys[2].Id=s.Keys[0].Id)),
   ("equal times",Draft(CameraInterpolation.Spline,3,s=>s.Keys[2].TimeMs=s.Keys[1].TimeMs)),("decreasing times",Draft(CameraInterpolation.Spline,3,s=>s.Keys[0].TimeMs=25)),
   ("past the match",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].TimeMs=Max+1)),("negative time",Draft(CameraInterpolation.Spline,2,s=>s.Keys[0].TimeMs=-1)),
   ("NaN position",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].X=double.NaN)),("yaw 181",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].Yaw=181)),("pitch 91",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].Pitch=91)),
   ("FOV 0",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].Fov=0)),("FOV 180",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].Fov=180)),("position 1e6+1",Draft(CameraInterpolation.Spline,2,s=>s.Keys[1].Z=1_000_001)),
   ("cut on first key",Draft(CameraInterpolation.Linear,2,s=>s.Keys[0].Cut=true)),("cut in a spline",Draft(CameraInterpolation.Spline,3,s=>s.Keys[2].Cut=true)),
   ("empty name",Draft(CameraInterpolation.Spline,1,s=>s.Name=" ")),("bad shot ID",Draft(CameraInterpolation.Spline,1,s=>s.Id="camera")),("undefined interpolation",Draft(CameraInterpolation.Spline,1,s=>s.Interpolation=(CameraInterpolation)42))};
  Check(refusals.All(r=>Refused(()=>CameraMath.ValidateDraft(r.Shot,Max))),"ValidateDraft refuses "+string.Join(", ",refusals.Select(r=>r.Label)));
  // 4. Editor operations, snapping, ordering and undo/redo.
  var list=new List<CameraShot>();var changed=0;var messages=0;var editor=new CinematicShotEditor(list,ReplayClip.ExpectedReplaySha256,Max,World);editor.Changed+=()=>changed++;editor.MessageChanged+=()=>messages++;
  Check(list.Count==1&&ReferenceEquals(editor.Shots[0],list[0])&&editor.Active.Name=="Camera 1"&&editor.Active.Keys.Count==0&&editor.Active.Interpolation==CameraInterpolation.Cinematic&&editor.PathPose(1000) is null&&!editor.CanUndo&&!editor.CanRedo,
   "A new project starts with one empty cinematic \"Camera 1\" and no camera path");
  CameraShot Old(string name)=>new(){Id=Guid.NewGuid().ToString("D"),Name=name,DemoId=ReplayClip.ExpectedReplaySha256,Keys=[]};var older=new List<CameraShot>{Old("Campath 1"),Old("Campath 1 copy"),Old("Campath 2"),Old("Camera 2"),Old("Campath to site")};var olderEditor=new CinematicShotEditor(older,ReplayClip.ExpectedReplaySha256,Max,World);
  Check(older.Select(s=>s.Name).SequenceEqual(["Camera 1","Camera 1 copy","Campath 2","Camera 2","Campath to site"])&&!olderEditor.CanUndo&&olderEditor.NewShot().Name=="Camera 3","An older project's own camera names are brought up to date; a taken or typed name stays");
  var p1=new CameraPose(100,200,300,10,5,0,90);var p2=new CameraPose(900,-200,350,-170,-10,3,70);var p3=new CameraPose(500,0,320,175,0,-2,80);
  editor.Capture(10_000,p1);Check(editor.Active.Keys.Count==1&&editor.PathPose(0)==p1&&editor.PathPose(900_000)==p1&&changed==1&&editor.CanUndo,"One key gives that view at every replay time");
  var history=new List<string>{J(list)};editor.Capture(30_000,p2);history.Add(J(list));editor.Capture(20_000,p3);history.Add(J(list));
  Check(editor.Active.Keys.Select(k=>k.TimeMs).SequenceEqual(new long[]{10_000,20_000,30_000})&&editor.Active.Keys.All(k=>!k.Cut)&&editor.PathPose(20_000)==p3&&editor.PathPose(15_000)==CameraMath.Sample(editor.Active,15_000)&&editor.PathPose(15_000)!=p1,
   "Captures insert keys in time order with no cuts and the path samples the spline between them");
  var middleId=editor.Active.Keys[1].Id;var p4=p3 with{X=520};editor.Capture(20_010,p4);history.Add(J(list));
  Check(editor.Active.Keys.Count==3&&editor.Active.Keys[1].Id==middleId&&editor.Active.Keys[1].TimeMs==20_000&&Pose(editor.Active.Keys[1])==p4&&editor.LastKeyId==middleId,"A capture within 16 ms re-poses that key in place (same time and ID)");
  editor.Capture(20_017,p4 with{Y=40});Check(editor.Active.Keys.Count==4&&editor.Active.Keys[2].TimeMs==20_017,"A capture 17 ms away inserts a new key");
  editor.Capture(20_057,p4 with{Y=60},snapMs:50);Check(editor.Active.Keys.Count==4&&editor.Active.Keys[2].TimeMs==20_017&&editor.Active.Keys[2].Y==60,"A wider snap re-poses the nearest key within range");
  var depth=editor.UndoDepth;var events=changed;var notes=messages;editor.Capture(30_000,p2);editor.Rename("Camera 1");
  Check(editor.UndoDepth==depth&&changed==events&&messages==notes+2&&editor.LastMessage=="No change.","No-op edits (same pose on a key, same name) add no undo step and raise no Changed, but raise MessageChanged with \"No change.\"");
  var deleted=editor.DeleteKeyAt(20_020);events=changed;notes=messages;var missed=editor.DeleteKeyAt(25_000);
  Check(deleted&&editor.Active.Keys.Count==3&&!missed&&changed==events&&messages==notes+1&&editor.LastMessage=="No key at this time."&&editor.UndoDepth==depth+1,"Delete removes the key within tolerance; a miss changes nothing (no Changed) and says \"No key at this time.\" through MessageChanged");
  Check(J(list)==history[^1],"After deleting the inserted key the path equals the earlier state");
  var movedId=editor.Active.Keys[0].Id;editor.MoveKey(0,30_000);var times=editor.Active.Keys.Select(k=>k.TimeMs).ToArray();
  Check(times.SequenceEqual(new long[]{20_000,30_000,30_001})&&editor.Active.Keys[2].Id==movedId&&editor.LastKeyId==movedId&&editor.LastMessage.Contains("1 ms"),"MoveKey onto another key nudges 1 ms forward, re-sorts and keeps the key ID");
  editor.MoveKey(2,5_000_000);Check(editor.Active.Keys[2].TimeMs==Max,"MoveKey clamps to the end of the match");
  editor.MoveKey(1,Max+5);Check(editor.Active.Keys.Select(k=>k.TimeMs).SequenceEqual(new long[]{20_000,Max-1,Max}),"At the end of the match a collision nudges backward instead");
  var outOfRange=false;try{editor.MoveKey(7,1);}catch(ArgumentOutOfRangeException){outOfRange=true;}
  Check(outOfRange&&Refused(()=>editor.Capture(-1,p1))&&Refused(()=>editor.Capture(Max+1,p1))&&Refused(()=>editor.Capture(500,p1 with{Fov=double.NaN})),"Bad key index, time outside the match and invalid poses are refused");
  var afterMoves=J(list);editor.Undo();editor.Undo();editor.Undo();Check(J(list)==history[^1]&&editor.CanRedo,"Undo walks back through the three moves");
  editor.Redo();editor.Redo();editor.Redo();Check(J(list)==afterMoves&&!editor.CanRedo,"Redo restores the same state exactly");
  editor.Undo();editor.Capture(40_000,p1);Check(!editor.CanRedo,"A new edit clears redo");
  while(editor.CanUndo)editor.Undo();Check(list.Count==1&&list[0].Keys.Count==0&&list[0].Name=="Camera 1","Undo all the way returns to the empty camera");
  // Campath list.
  editor.Capture(1000,p1);editor.Capture(3000,p2);var firstId=editor.Active.Id;var second2=editor.NewShot();
  Check(editor.Shots.Count==2&&second2.Name=="Camera 2"&&editor.Active.Id==second2.Id&&editor.Active.Keys.Count==0&&editor.PathPose(2000) is null,"New camera is \"Camera 2\", empty and active");
  editor.Select(firstId);editor.Duplicate();var copy=editor.Active;var original=editor.Shots.First(s=>s.Id==firstId);
  Check(editor.Shots.Count==3&&copy.Name=="Camera 1 copy"&&copy.Id!=firstId&&copy.Keys.Select(k=>k.TimeMs).SequenceEqual(original.Keys.Select(k=>k.TimeMs))&&copy.Keys.Zip(original.Keys).All(z=>z.First.Id!=z.Second.Id&&Pose(z.First)==Pose(z.Second))&&editor.ActiveIndex==1,
   "Duplicate copies the path with new IDs right after the original");
  editor.Rename("  Hero dolly ");Check(editor.Active.Name=="Hero dolly"&&Refused(()=>editor.Rename(""))&&Refused(()=>editor.Rename(new string('x',129))),"Rename trims and refuses empty or over-long names");
  Check(editor.NewShot().Name=="Camera 3"&&editor.NewShot("Wide").Name=="Wide","Names continue Camera N and accept custom names");
  editor.Select(firstId);editor.DeleteActive();Check(editor.Shots.All(s=>s.Id!=firstId)&&editor.Shots.Count==4,"Delete removes the active camera");
  while(editor.Shots.Count>1)editor.DeleteActive();var lastId=editor.Active.Id;editor.DeleteActive();Check(editor.Active.Id!=lastId&&editor.Shots.Count==1&&editor.Active.Keys.Count==0&&editor.Active.Name=="Camera 1","Deleting the last camera leaves one empty camera");
  editor.Undo();Check(editor.Shots.Count==1&&editor.Active.Id==lastId&&editor.CanUndo,"Deleting cameras is undoable");
  Check(ReferenceEquals(editor.Shots[0],list[0])&&list.Count==editor.Shots.Count,"The caller's camera list is edited in place");
  var readOnly=0;foreach(var fixedList in new IList<CameraShot>[]{Array.Empty<CameraShot>(),new List<CameraShot>().AsReadOnly()})try{_=new CinematicShotEditor(fixedList,ReplayClip.ExpectedReplaySha256,Max,World);}catch(ArgumentException){readOnly++;}
  Check(readOnly==2,"A read-only camera list is refused (the editor never silently edits a detached copy)");
  Check(Refused(()=>new CinematicShotEditor(new List<CameraShot>(),"other",Max,World))&&Refused(()=>new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256.ToUpperInvariant(),Max,World))&&
   Refused(()=>new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256[..63],Max,World)),"The replay identity must be a lowercase SHA-256 (proof.json records it as SourceReplaySha256)");
  var lone=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);var loneId=lone.Active.Id;var loneEvents=0;var loneNotes=0;lone.Changed+=()=>loneEvents++;lone.MessageChanged+=()=>loneNotes++;lone.DeleteActive();
  Check(lone.Active.Id==loneId&&!lone.CanUndo&&loneEvents==0&&loneNotes==1&&lone.LastMessage=="No change: Camera 1 is the only camera and already empty.","Deleting the only camera when it is already an empty \"Camera 1\" changes nothing, adds no undo step and says so through MessageChanged");
  lone.Undo();lone.Redo();Check(loneEvents==0&&loneNotes==3&&lone.LastMessage=="Nothing to redo.","Undo/Redo with nothing to undo or redo change nothing and say so");
  lone.Rename("Wide");lone.DeleteActive();Check(lone.Shots.Count==1&&lone.Active.Name=="Camera 1"&&lone.Active.Id!=loneId&&lone.UndoDepth==2&&loneEvents==2,"Deleting a renamed lone camera resets it to an empty \"Camera 1\" (undoable)");
  var nudge=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);nudge.Capture(100,p1);nudge.Capture(101,p2,snapMs:0);
  var nudgeState=J(nudge.Shots);var nudgeDepth=nudge.UndoDepth;var nudgeId=nudge.Active.Keys[1].Id;var nudgeEvents=0;var nudgeNotes=0;nudge.Changed+=()=>nudgeEvents++;nudge.MessageChanged+=()=>nudgeNotes++;nudge.MoveKey(1,100);
  Check(J(nudge.Shots)==nudgeState&&nudge.UndoDepth==nudgeDepth&&nudge.LastKeyId==nudgeId&&nudge.LastMessage.StartsWith("Key stays at 0.101 s",StringComparison.Ordinal)&&nudgeEvents==0&&nudgeNotes==1,
   "MoveKey onto a key 1 ms away keeps the key where it is, adds no undo step and says so through MessageChanged (no Changed)");
  nudge.MoveKey(0,101);Check(nudge.Active.Keys.Select(k=>k.TimeMs).SequenceEqual(new long[]{101,102})&&Pose(nudge.Active.Keys[1])==p1&&nudge.LastMessage.Contains("1 ms from another key"),"MoveKey past its neighbour re-sorts and nudges off the occupied time");
  var cap=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);for(var i=0;i<120;i++)cap.Capture(1000+i*100L,p1 with{X=i});
  Check(cap.UndoDepth==CinematicShotEditor.UndoLimit,"Undo keeps at most 100 steps");
  var undone=0;while(cap.CanUndo){cap.Undo();undone++;}Check(undone==100&&cap.Active.Keys.Count==20,"After 100 undos the oldest 20 captures remain");
  var full=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);
  var bulk=Shot(CameraInterpolation.Spline,Enumerable.Range(0,1000).Select(i=>Key(i*1000L,i,0,0,0,0,0,90)).ToArray());full.Add(bulk);
  var stateBefore=J(full.Shots);Check(full.Active.Keys.Count==1000&&Refused(()=>full.Capture(999_500,p1))&&J(full.Shots)==stateBefore,"The 1,001st key is refused and leaves the camera unchanged");
  full.Capture(999_000,p2);Check(full.Active.Keys.Count==1000&&Pose(full.Active.Keys[^1])==p2,"At 1,000 keys a capture can still re-pose an existing key");
  var dup=full.Add(bulk);Check(dup.Id!=bulk.Id&&dup.Keys.Select(k=>k.Id).Intersect(bulk.Keys.Select(k=>k.Id)).Count()==0&&full.Shots.Count==3,"Adding the same camera again gets fresh IDs (IDs stay unique)");
  // 5. Format 1 takes load as before; format 2 round trip.
  var clip=ReplayClip.Load(ReplayClip.DataDirectory);
  using(var clipJson=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ReplayClip.DataDirectory,"owned-replay-clip.json"))))
   Check(clipJson.RootElement.GetProperty("DurationMs").GetInt64()==ReplayCinematicTake.WholeMatchMs,"Whole-match range equals the hash-pinned clip DurationMs (1,016,006 ms)");
  var referenceBytes=Convert.FromBase64String(ReferenceTakeBase64);var referencePath=Path.Combine(root,"v1-reference","camera-take.mvmshot.json");Directory.CreateDirectory(Path.GetDirectoryName(referencePath)!);
  File.WriteAllBytes(referencePath,referenceBytes);Check(ProjectSession.Hash(referencePath)==ReferenceTakeSha256,"Reference v1 take from the Studio build is reproduced byte-for-byte");
  var fileShot=JsonSerializer.Deserialize<CameraShot>(JsonNode.Parse(referenceBytes)!["Shot"]!.ToJsonString())!;
  var loaded=ReplayCinematicTake.Load(clip,referencePath);
  Check(!loaded.IsWholeMatch&&J(loaded.Shot)==J(fileShot)&&J(ReplayCinematicTake.ImportShot(referencePath))==J(fileShot)&&J(ReplayCinematicTake.ImportShot(referencePath,clip))==J(fileShot)&&loaded.Shot.Interpolation==CameraInterpolation.Linear,
   "A Studio v1 take loads and imports with the identical shot (Linear)");
  var bridge=loaded.CreateBridge();Check(bridge.EditableRange!()==(458759,470000),"v1 editable range is unchanged (window clipped to 10 s around the keys)");
  loaded.Save();Check(File.ReadAllBytes(referencePath).AsSpan().SequenceEqual(referenceBytes),"Re-saving a loaded v1 take writes identical bytes (format 1 unchanged)");
  Check(Refused(()=>loaded.Delete(460000)),"A v1 take still keeps at least two keys");
  var tampered=Path.Combine(root,"v1-reference","tampered.mvmshot.json");File.WriteAllText(tampered,File.ReadAllText(referencePath).Replace("\"EndMs\": 470228","\"EndMs\": 470229"));
  Check(Refused(()=>ReplayCinematicTake.Load(clip,tampered))&&Refused(()=>ReplayCinematicTake.ImportShot(tampered,clip)),"A v1 take with a changed source window is refused");
  var cutPath=Path.Combine(root,"v1-cut","cut-take.mvmshot.json");var legacy=ReplayCinematicTake.Create(clip,460000,cutPath);
  var cutPose=new CameraPose(6300,3900,500,90,0,0,100);legacy.Capture(461000,cutPose,true);legacy.Save();
  var legacyShot=ReplayCinematicTake.ImportShot(cutPath,clip);
  Check(legacyShot.Keys.Count==3&&legacyShot.Keys[1].Cut&&legacyShot.Interpolation==CameraInterpolation.Linear&&J(ReplayCinematicTake.Load(clip,cutPath).Shot)==J(legacyShot),"A v1 take with a hard cut imports with the cut kept (legacy)");
  var legacyEditor=new CinematicShotEditor(new List<CameraShot>{legacyShot},ReplayClip.ExpectedReplaySha256,Max,World);
  Check(legacyEditor.PathPose(460999)==Pose(legacyShot.Keys[0])&&legacyEditor.PathPose(461000)==cutPose&&legacyEditor.PathPose(461500)==CameraMath.Sample(legacyShot,461500),"An imported legacy cut still holds then cuts exactly as before");
  legacyEditor.Capture(461500,cutPose with{X=6400});Check(legacyEditor.Active.Keys.Count==4&&legacyEditor.Active.Keys[1].Cut&&!legacyEditor.Active.Keys[2].Cut,"New keys on a legacy take never cut and the legacy cut stays");
  legacyEditor.SetInterpolation(CameraInterpolation.Spline);
  Check(legacyEditor.Active.Interpolation==CameraInterpolation.Spline&&legacyEditor.Active.Keys.All(k=>!k.Cut)&&legacyEditor.LastMessage.EndsWith("Its hard cut is now an ordinary key; Undo restores it.",StringComparison.Ordinal),"Switching a legacy take to Spline turns its cuts into ordinary keys and says so");
  legacyEditor.Undo();Check(legacyEditor.Active.Keys[1].Cut&&legacyEditor.Active.Interpolation==CameraInterpolation.Linear,"Undo restores the legacy cut");
  const string CutRemoved=" The hard cut on the new first key was removed (a first key cannot cut); Undo restores it.";
  legacyEditor.MoveKey(1,459_000);var movedCut=legacyEditor.Active.Keys[0].TimeMs==459_000&&legacyEditor.Active.Keys.All(k=>!k.Cut)&&legacyEditor.LastMessage=="Key moved to 459.000 s."+CutRemoved;legacyEditor.Undo();
  legacyEditor.DeleteKeyAt(460_000);var deletedBefore=legacyEditor.Active.Keys[0].TimeMs==461_000&&!legacyEditor.Active.Keys[0].Cut&&legacyEditor.LastMessage=="Key at 460.000 s deleted."+CutRemoved;legacyEditor.Undo();
  legacyEditor.MoveKey(2,461_200);var keptCut=legacyEditor.Active.Keys[1].Cut&&legacyEditor.LastMessage=="Key moved to 461.200 s.";legacyEditor.Undo();
  Check(movedCut&&deletedBefore&&keptCut&&legacyEditor.Active.Keys.Count==4&&legacyEditor.Active.Keys[1].Cut&&legacyEditor.Active.Keys[1].TimeMs==461_000,
   "A legacy cut that becomes the first key (moved ahead of it, or the key before it deleted) loses its cut and the message says so; other moves keep it; Undo restores it");
  var campath=Shot(CameraInterpolation.Spline,Key(0,1,2,3,4,5,6,90),Key(250_000,100,200,300,-170,-5,0,80),Key(520_000,-300,0,250,175,20,10,60),Key(800_000,0,-900,600,0,0,-10,103),Key(Max,50,50,50,90,-30,0,95));campath.Name="Whole match";
  var v2Path=Path.Combine(root,"v2","whole-match.mvmshot.json");ReplayCinematicTake.SaveShot(v2Path,campath);var v2Text=File.ReadAllText(v2Path);
  Check(v2Text.Contains("\"mvm-replay-camera-take-2\"")&&v2Text.Contains("\"Spline\"")&&J(ReplayCinematicTake.ImportShot(v2Path))==J(campath),"A v2 camera saves and imports with the identical shot");
  var take2=ReplayCinematicTake.Load(clip,v2Path);var v2Hash=ProjectSession.Hash(v2Path);
  var windowExportRefused=false;try{await take2.ExportToAsync(null!,Path.Combine(root,"v2","never-exported"),12);}catch(InvalidDataException){windowExportRefused=true;}
  Check(take2.IsWholeMatch&&J(take2.Shot)==J(campath)&&Refused(()=>take2.CreateBridge())&&windowExportRefused&&!Directory.Exists(Path.Combine(root,"v2","never-exported"))&&ProjectSession.Hash(v2Path)==v2Hash,
   "A v2 camera loads as a whole-match take; the window-bound take bridge (old take window) and window export refuse it with a clear message");
  Check(Refused(()=>take2.Capture(400_000,new CameraPose(0,0,0,0,0,0,90),true))&&J(take2.Shot)==J(campath)&&take2.Capture(400_000,new CameraPose(0,0,0,0,0,0,90),false).Keys.Count==6&&J(take2.Delete(400_000))==J(campath),
   "A whole-match take refuses a new hard cut and leaves the path unchanged; an ordinary key is still accepted");
  take2.Save();Check(ProjectSession.Hash(v2Path)==v2Hash,"Re-saving a loaded v2 camera writes identical bytes");
  var overwriteRefused=false;try{ReplayCinematicTake.SaveShot(v2Path,campath);}catch(IOException){overwriteRefused=true;}
  Check(overwriteRefused&&ReplayCinematicTake.SaveShot(v2Path,campath,overwrite:true)==Path.GetFullPath(v2Path),"SaveShot refuses to overwrite unless asked");
  foreach(var key in campath.Keys.ToList())take2.Delete(key.TimeMs);take2.Save();
  Check(ReplayCinematicTake.Load(clip,v2Path).Shot.Keys.Count==0,"A whole-match take may become empty (0 keys) and still round-trips");
  var bigPath=Path.Combine(root,"v2","thousand.mvmshot.json");ReplayCinematicTake.SaveShot(bigPath,bulk);
  Check(J(ReplayCinematicTake.ImportShot(bigPath))==J(bulk),"A 1,000-key v2 camera round-trips");
  var foreign=CameraMath.CopyShot(campath);foreign.DemoId="other";var late=CameraMath.CopyShot(campath);late.Keys[^1].TimeMs=Max+1;
  Check(Refused(()=>ReplayCinematicTake.SaveShot(Path.Combine(root,"v2","x.mvmshot.json"),Draft(CameraInterpolation.Spline,1001)))&&Refused(()=>ReplayCinematicTake.SaveShot(Path.Combine(root,"v2","y.mvmshot.json"),foreign))&&
   Refused(()=>ReplayCinematicTake.SaveShot(Path.Combine(root,"v2","z.mvmshot.json"),late))&&!File.Exists(Path.Combine(root,"v2","x.mvmshot.json")),"v2 refuses >1,000 keys, another replay and keys past the match, writing nothing");
  var tampered2=Path.Combine(root,"v2","tampered.mvmshot.json");File.WriteAllText(tampered2,File.ReadAllText(bigPath).Replace("\"EndMs\": 1016006","\"EndMs\": 1016007"));
  Check(Refused(()=>ReplayCinematicTake.Load(clip,tampered2))&&Refused(()=>ReplayCinematicTake.ImportShot(tampered2)),"A v2 file with a changed match range is refused");
  // 6. Export of a 3-key campath outside the validated windows, with a synthetic world and a fake renderer.
  var exporter=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);
  var pa=new CameraPose(6000,3500,600,-20,-5,0,90);var pb=new CameraPose(6250,3800,560,15,0,2,85);var pc=new CameraPose(6400,4200,520,60,8,0,75);
  exporter.Capture(300_000,pa);exporter.Capture(301_000,pb);exporter.Capture(302_000,pc);
  var frameTimes=ReplaySequenceExport.CampathFrameTimes(300_000,302_000,12);
  Check(frameTimes.Length==25&&frameTimes[0]==300_000&&frameTimes[^1]==302_000&&frameTimes.All(t=>clip.SegmentAt(t) is null),"The test camera (300.000-302.000 s) lies outside all 16 validated windows: 25 frames at 12 FPS");
  // Any span: strictly increasing times from the first key to the last; equal to the legacy take formula with its repeated end time dropped.
  int spans=0,takeGridRepeats=0;var timesOk=true;
  foreach(var f in new[]{12,24,25,30,48,50,60})for(long span=1;span<=20_000;span++)
  {
   const long S=300_000;var e=S+span;var ts=ReplaySequenceExport.CampathFrameTimes(S,e,f);spans++;var count=(int)Math.Ceiling(span*f/1000d)+1;var j=0;long prev=-1;var repeat=false;
   for(var i=0;i<count;i++){var t=Math.Min(e,S+(long)Math.Round(i*1000d/f));if(i>0&&t==prev){repeat=true;continue;}if(j>=ts.Length||ts[j]!=t)timesOk=false;j++;prev=t;}
   if(repeat)takeGridRepeats++;if(j!=ts.Length||ts[0]!=S||ts[^1]!=e)timesOk=false;for(var i=1;i<ts.Length;i++)if(ts[i]<=ts[i-1])timesOk=false;
  }
  Check(timesOk&&takeGridRepeats>0&&ReplaySequenceExport.CampathFrameTimes(0,167,12).SequenceEqual(new long[]{0,83,167})&&ReplaySequenceExport.CampathFrameTimes(0,17,60).SequenceEqual(new long[]{0,17}),
   $"Camera frame times are strictly increasing from the first key to the last for every span of 1-20,000 ms at 12/24/25/30/48/50/60 FPS ({spans:N0} spans); the legacy take formula repeats the end time in {takeGridRepeats:N0} of them (e.g. 167 ms at 12 FPS), which the shared grid drops");
  metrics["FrameTimes"]=new{Spans=spans,TakeFormulaRepeatedEndTimes=takeGridRepeats,Fps=new[]{12,24,25,30,48,50,60},MaxSpanMs=20_000};
  int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var owner=new Window();var parent=Path.Combine(root,"exports");var rendered=new List<ReplayFrame>();var progress=new List<(int Done,int Total)>();
  var info=new CampathRenderInfo("synthetic_test_pattern","synthetic_world_no_recorded_state");
  var restores=0;var renderedAtRestore=-1;var exportingAtRestore=true;void Restore(){restores++;renderedAtRestore=rendered.Count;exportingAtRestore=exporter.IsExporting;}
  var folder=await exporter.ExportAsync(owner,parent,12,(done,total)=>progress.Add((done,total)),CancellationToken.None,frame=>{rendered.Add(frame);return Task.FromResult(FakeFrame(frame,w,h));},info,Restore);
  var folderName=Path.GetFileName(folder!);var files=Directory.GetFiles(folder!,"frame-*.png").OrderBy(f=>f,StringComparer.Ordinal).ToArray();
  Check(Path.GetDirectoryName(folder)==Path.GetFullPath(parent)&&Regex.IsMatch(folderName,@"^Camera 1 \d{8}-\d{6}-[0-9a-f]{6}$")&&exporter.LastExportFolder==folder&&exporter.LastMessage==$"Rendered Camera 1 to {folder}.",$"Export writes a new folder \"{folderName}\"");
  Check(restores==1&&renderedAtRestore==25&&!exportingAtRestore,"restorePreview runs once, after the last of the 25 frames and after the render ends");
  static async Task<Exception?> Thrown(Task task){try{await task;return null;}catch(Exception error){return error;}}
  Check(files.Length==25&&files.Select(f=>Path.GetFileName(f)).SequenceEqual(Enumerable.Range(0,25).Select(i=>$"frame-{i:0000}.png"))&&Directory.GetFiles(folder!,"*.partial").Length==0,"Export writes 25 PNG frames and leaves no partial files");
  Check(rendered.Count==25&&rendered.Select(f=>f.TimeMs).SequenceEqual(frameTimes)&&rendered.All(f=>f.Camera==exporter.PathPose(f.TimeMs)&&f.MotionEvidence==SyntheticWorld),"Each frame is worldAt(t) with Camera = PathPose(t)");
  Check(progress.Count==25&&progress.Select(p=>p.Done).SequenceEqual(Enumerable.Range(1,25))&&progress.All(p=>p.Total==25),"Progress reports every frame");
  Check(files.Select((f,i)=>DecodePng(f).AsSpan().SequenceEqual(FakeFrame(rendered[i],w,h))).All(x=>x),"Every PNG decodes to exactly the renderer's BGRA bytes (lossless, in order)");
  var shading=RenderSettings.PathTraced?$"path_traced_{RenderSettings.Samples}spp_denoised":"raster";
  using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder!,"proof.json"))))
  {
   var r=proof.RootElement;var frames=r.GetProperty("Frames").EnumerateArray().ToArray();
   Check(r.GetProperty("Complete").GetBoolean()&&r.GetProperty("Kind").GetString()=="exported_authored_campath_over_owned_replay"&&!r.GetProperty("LiveCapture").GetBoolean()&&r.GetProperty("Shading").GetString()==shading&&
    r.GetProperty("Renderer").GetString()=="synthetic_test_pattern"&&r.GetProperty("Interpolation").GetString()=="Cinematic"&&r.GetProperty("Fps").GetInt32()==12&&r.GetProperty("Width").GetInt32()==w&&r.GetProperty("Height").GetInt32()==h&&r.GetProperty("FrameCount").GetInt32()==25,
    $"proof.json is complete, labelled as authored export (not live capture), shading \"{shading}\"");
   Check(r.GetProperty("WorldSource").GetString()=="synthetic_world_no_recorded_state"&&r.GetProperty("WorldSourceSha256").ValueKind==JsonValueKind.Null&&r.GetProperty("CameraTakeSha256").ValueKind==JsonValueKind.Null&&
    !r.GetProperty("Overlays").GetBoolean()&&r.GetProperty("OverlayLayers").GetArrayLength()==0&&!r.GetProperty("FirstPersonOverlay").GetBoolean()&&r.GetProperty("ProvenanceDeclaredByCaller").GetBoolean()&&r.GetProperty("CameraMode").GetString()=="independent_authored"&&
    r.GetProperty("SceneSha256").ValueKind==JsonValueKind.Null,
    "proof.json records the caller-declared renderer and world source, no scene (none declared), no overlay layers and no first-person weapon");
   Check(frames.Length==25&&frames.Select((f,i)=>f.GetProperty("ReplayTimeMs").GetInt64()==frameTimes[i]&&f.GetProperty("Sha256").GetString()==ProjectSession.Hash(files[i])&&f.GetProperty("WorldEvidence").GetString()==SyntheticWorld&&
    f.GetProperty("Equipment").GetString()=="none (synthetic)"&&!f.TryGetProperty("RecordedEquipment",out _)).All(x=>x),
    "proof.json lists every frame's time, world evidence label, equipment and the SHA-256 of the PNG on disk");
  }
  Check(ProjectSession.Hash(files[0])!=ProjectSession.Hash(files[12])&&ProjectSession.Hash(files[12])!=ProjectSession.Hash(files[24]),"Start, middle and end frames differ");
  var worldHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(SyntheticWorld))).ToLowerInvariant();
  var again=await exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)),info with{WorldSourceSha256=worldHash,OverlayLayers=["synthetic_overlay_declared_by_test"]},Restore);
  var againFiles=Directory.GetFiles(again!,"frame-*.png").OrderBy(f=>f,StringComparer.Ordinal).ToArray();
  Check(again!=folder&&againFiles.Length==25&&againFiles.Zip(files).All(z=>ProjectSession.Hash(z.First)==ProjectSession.Hash(z.Second)),"A repeated export makes a second folder with identical PNG bytes");
  using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(again!,"proof.json"))))
  {
   var r=proof.RootElement;
   Check(r.GetProperty("WorldSourceSha256").GetString()==worldHash&&r.GetProperty("Overlays").GetBoolean()&&r.GetProperty("OverlayLayers").EnumerateArray().Select(e=>e.GetString()).SequenceEqual(["synthetic_overlay_declared_by_test"]),
    "A declared world identity and overlay layer are written to proof.json as given");
  }
  ReplayFrame? held=null;var gate=new TaskCompletionSource<byte[]>();
  var running=exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>{if(held is null){held=frame;return gate.Task;}return Task.FromResult(FakeFrame(frame,w,h));},info,Restore);
  var restoresBefore=restores;var reentry=await Thrown(exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)),info,Restore));
  var busy=reentry is InvalidOperationException&&exporter.IsExporting&&!running.IsCompleted&&exporter.LastExportFolder is null&&restores==restoresBefore;var busyMessage=exporter.LastMessage;gate.SetResult(FakeFrame(held!,w,h));var gated=await running;
  var gatedFiles=Directory.GetFiles(gated!,"frame-*.png").OrderBy(f=>f,StringComparer.Ordinal).ToArray();
  Check(busy&&busyMessage=="A camera render is already running; wait for it or cancel it first."&&!exporter.IsExporting&&exporter.LastExportFolder==gated&&File.Exists(Path.Combine(gated!,"proof.json"))&&restores==restoresBefore+1&&
   gatedFiles.Length==25&&gatedFiles.Zip(files).All(z=>ProjectSession.Hash(z.First)==ProjectSession.Hash(z.Second)),"A second render while one runs is refused (InvalidOperationException) without restoring the preview; the running render still finishes complete with the same frames");
  var cts=new CancellationTokenSource();var calls=0;restoresBefore=restores;
  var cancelled=await Thrown(exporter.ExportAsync(owner,parent,12,(_,_)=>{},cts.Token,frame=>{if(++calls==6)cts.Cancel();return Task.FromResult(FakeFrame(frame,w,h));},info,Restore)) is OperationCanceledException;
  var partial=exporter.LastExportFolder!;var kept=Directory.GetFiles(partial,"frame-*.png").OrderBy(f=>f,StringComparer.Ordinal).ToArray();
  Check(cancelled&&!exporter.IsExporting&&restores==restoresBefore+1&&partial!=folder&&partial!=again&&partial!=gated&&kept.Length==5&&!File.Exists(Path.Combine(partial,"proof.json"))&&Directory.GetFiles(partial,"*.partial").Length==0&&kept.Zip(files).All(z=>ProjectSession.Hash(z.First)==ProjectSession.Hash(z.Second))&&
   exporter.LastMessage==$"Render cancelled; 5 finished frames kept in {partial} (no proof.json).","Cancelling during frame 6 throws OperationCanceledException, keeps the 5 finished frames, writes no completion proof and no partial file, restores the preview and says so");
  var single=new CinematicShotEditor(new List<CameraShot>(),ReplayClip.ExpectedReplaySha256,Max,World);single.Capture(300_000,pa);var exportsBefore=Directory.GetDirectories(parent).Length;
  var early=false;using(var stop=new CancellationTokenSource()){stop.Cancel();early=await Thrown(exporter.ExportAsync(owner,parent,12,(_,_)=>{},stop.Token,frame=>Task.FromResult(FakeFrame(frame,w,h)),info,Restore)) is OperationCanceledException;}
  Check(early&&restores==restoresBefore+2&&exporter.LastExportFolder is null&&exporter.LastMessage=="Render cancelled; no frames were written."&&Directory.GetDirectories(parent).Length==exportsBefore,"Cancelling before the first frame creates no folder, clears the last export folder and still restores the preview");
  var wrongSize=await Thrown(exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(new byte[16]),info,Restore)) is InvalidDataException;
  var failed=exporter.LastExportFolder;
  Check(wrongSize&&restores==restoresBefore+3&&failed is not null&&failed!=partial&&Directory.GetFiles(failed,"*").Length==0&&exporter.LastMessage.StartsWith("Render failed: The renderer returned 16 bytes",StringComparison.Ordinal)&&exporter.LastMessage.EndsWith($"(0 finished frames kept in {failed} (no proof.json)).",StringComparison.Ordinal),
   "Wrong-size renderer output fails (InvalidDataException) with no frame and no proof, names the folder it created and still restores the preview");
  var badFps=await Thrown(exporter.ExportAsync(owner,parent,0,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)))) is InvalidDataException;
  Check(badFps&&exporter.LastExportFolder is null&&exporter.LastMessage=="Render failed: Camera frame rate must be 1-60 FPS. (no frames were written).","A bad frame rate is refused before any folder exists and LastExportFolder no longer names the earlier failed folder");
  var badInfo=0;foreach(var wrong in new[]{info with{WorldSourceSha256="ABC"},info with{CameraTakeSha256=worldHash.ToUpperInvariant()},info with{Renderer=" "},info with{OverlayLayers=[""]},info with{SceneSha256="SCENE"}})
   if(await Thrown(exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)),wrong)) is InvalidDataException&&exporter.LastExportFolder is null)badInfo++;
  var oneKey=await Thrown(single.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)))) is InvalidDataException;
  Check(badInfo==5&&oneKey&&single.LastMessage.StartsWith("Render failed: Add at least two keys",StringComparison.Ordinal)&&Directory.GetDirectories(parent).Length==exportsBefore+1,
   "Export refuses malformed provenance (non-lowercase SHA-256 for world, take or scene, blank renderer or overlay) and one-key cameras without creating a folder");
  var misuse=0;try{await exporter.ExportAsync(null!,parent,12,(_,_)=>{},CancellationToken.None,frame=>Task.FromResult(FakeFrame(frame,w,h)));}catch(ArgumentNullException){misuse++;}
  try{await exporter.ExportAsync(owner,parent,12,(_,_)=>{},CancellationToken.None,null!);}catch(ArgumentNullException){misuse++;}
  Check(misuse==2&&!exporter.IsExporting&&Directory.GetDirectories(parent).Length==exportsBefore+1,"A null owner or renderer is an ArgumentNullException and creates nothing");
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{
   Passed=true,Count=checks.Count,Checks=checks,Metrics=metrics,GoldenBaseSha256=CameraGoldenTable.BaseSha256,ExportFolder=folder,RepeatExportFolder=again,GatedExportFolder=gated,CancelledExportFolder=partial,FailedExportFolder=failed,
   ExportFrames=files.Select((f,i)=>new{Time=frameTimes[i],File=Path.GetFileName(f),Sha256=ProjectSession.Hash(f)}),Plot=Path.Combine(root,"spline-vs-linear.png"),
   Spline="Centripetal Catmull-Rom (alpha 0.5, reflected phantom ends) on position, traversed with a monotone C1 time map (PCHIP over the knots); position can swing past keys on sharp turns (see Metrics.PositionHairpin) and is clamped only to +/-1e6; yaw/roll unwrapped to the shortest arc then PCHIP; pitch/FOV PCHIP; angles and FOV clamped to their segment's key range (no overshoot); endpoints held",
   Scope="Model, file format and export plumbing only. Export pixels come from a synthetic test pattern, not the GPU renderer; whole-match world state (SeekWorld) belongs to the match component and was not exercised here."
  },Indented));
 }
}
