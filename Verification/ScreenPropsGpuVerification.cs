using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Screen props in the real Studio (offscreen GPU, bundled replay at 462000 ms): added through Scene objects, media chosen and copied
// next to the project, saved and reopened; Fast raster, path-traced and Lit viewport captures of the CRT TV, flat screen, panel and an
// own .glb with test videos made here by ffmpeg; frame-accurate video at render times; traced light from the glass; the raster screen
// light; power off, hidden, missing media; pick-in-viewport; and an MP4 work-area render with and without the screen's sound.
// --verify-screen-props-gpu <new-dir>
static partial class ScreenPropsVerification
{
 static readonly JsonObject gpuStats=[];
 static int Changed(byte[] a,byte[] b,Int32Rect? inside=null,bool outside=false,int w=0,int tol=6)
 {
  var n=0;for(var i=0;i<a.Length;i+=4){if(inside is { } r){var p=i/4;var x=p%w;var y=p/w;var hit=x>=r.X&&x<r.X+r.Width&&y>=r.Y&&y<r.Y+r.Height;if(hit==outside)continue;}if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>tol)n++;}return n;
 }
 static double Luma(byte[] a,int w,Int32Rect r,bool outside=false){double s=0;var n=0;for(var i=0;i<a.Length;i+=4){var p=i/4;var x=p%w;var y=p/w;var hit=x>=r.X&&x<r.X+r.Width&&y>=r.Y&&y<r.Y+r.Height;if(hit==outside)continue;s+=.0722*a[i]+.7152*a[i+1]+.2126*a[i+2];n++;}return s/Math.Max(1,n);}
 // The screen's glass on the output, from its model corners (expanded a few pixels).
 static Int32Rect ScreenRect(SceneObject o,CameraPose c,int w,int h)
 {
  var m=ScreenModels.For(o.Screen!).Model;var t=SceneObjects.Local(o);var pts=m.ScreenParts.SelectMany(i=>Enumerable.Range(0,m.Parts[i].Vertices.Length/12).Select(k=>new Point3D(m.Parts[i].Vertices[k*12],m.Parts[i].Vertices[k*12+1],m.Parts[i].Vertices[k*12+2]))).Select(p=>PlayerTagsOverlay.Project(c,w,h,t.Transform(p))).OfType<Point>().ToArray();
  if(pts.Length==0)return new(0,0,0,0);int x0=(int)Math.Max(0,pts.Min(p=>p.X)-4),y0=(int)Math.Max(0,pts.Min(p=>p.Y)-4),x1=(int)Math.Min(w,pts.Max(p=>p.X)+4),y1=(int)Math.Min(h,pts.Max(p=>p.Y)+4);return new(x0,y0,Math.Max(0,x1-x0),Math.Max(0,y1-y0));
 }
 static string Ffmpeg(params string[] args)
 {
  var info=new ProcessStartInfo(VideoExport.FindEncoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(var a in args)info.ArgumentList.Add(a);
  using var p=Process.Start(info)!;var o=p.StandardOutput.ReadToEndAsync();var e=p.StandardError.ReadToEnd();p.WaitForExit();return e+o.Result;
 }
 internal static async Task RunGpuAsync(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var media=Path.Combine(root,"media-sources");Directory.CreateDirectory(media);ScreenMedia.CacheFolder=Path.Combine(root,"cache");
  // Test media: ffmpeg's testsrc pattern with a tone, a coded video (frame index in blocks), a white and a black still.
  var testsrc=Path.Combine(media,"testsrc.mp4");var log=Ffmpeg("-hide_banner","-loglevel","error","-f","lavfi","-i","testsrc=size=640x480:rate=30","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","6","-c:v","libx264","-preset","veryfast","-pix_fmt","yuv420p","-c:a","aac","-shortest",testsrc);
  if(!File.Exists(testsrc))throw new InvalidDataException("ffmpeg testsrc failed: "+log);
  var tone=Path.Combine(media,"tone.wav");WriteTone(tone,3.2,440,.5);var coded=Path.Combine(media,"coded.mp4");WriteCodedVideo(coded,96,"30",tone);
  var white=Path.Combine(media,"white.png");var black=Path.Combine(media,"black.png");var wpx=new byte[64*48*4];Array.Fill(wpx,(byte)255);WritePng(white,wpx,64,48);var bpx=new byte[64*48*4];for(var i=3;i<bpx.Length;i+=4)bpx[i]=255;WritePng(black,bpx,64,48);
  var glb=Path.Combine(media,"monitor.glb");File.WriteAllBytes(glb,TestGlb());
  var store=new CineProjectStore(Path.Combine(root,"projects"),Path.Combine(root,"recent.json"));Keybinds.StorageFolder=Path.Combine(root,"keys");LookPresets.Folder=Path.Combine(root,"presets");
  RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.OutputFolder=Path.Combine(root,"renders");
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Screens",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var frames=new JsonObject();var passed=false;
  void Save(string name,byte[] px,int wd,int ht){WritePng(Path.Combine(root,name+".png"),px,wd,ht);frames[name]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(px));}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("GPU studio not ready");
   Check(ScreenMedia.ProjectFolder==Path.GetDirectoryName(session.PathName),"The Studio keeps screen media next to the open project");
   w.SelectTab(0);const long T=462000;w.SeekTo(T);var frame=w.Current!;var c=frame.Camera;var basis=NativeStage.CameraBasis(c);
   // ---- added through the panel: Scene objects > CRT TV, then Choose media
   var panel=w.ObjectPanel;var menu=w.ObjectAddMenu(new System.Windows.Controls.Button());var screenMenu=menu.Items.OfType<System.Windows.Controls.MenuItem>().First(m=>Equals(m.Header,"Screen"));
   Check(screenMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m=>(string)m.Header).SequenceEqual(["CRT TV","Flat screen","Floating panel","From your model (.glb)…"]),"Outliner > Scene objects > + > Screen offers CRT TV, flat screen, floating panel and your own model");
   screenMenu.Items.OfType<System.Windows.Controls.MenuItem>().First().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));var crt=panel.Selected!;Check(crt is {Kind:"screen",Name:"CRT TV",Screen.Model:ScreenSettings.Crt}&&panel.SelectedId==crt.Id&&RenderSettings.Composition.Objects is {Count:1},"Scene objects > CRT TV adds a selected screen object");
   var facing=SceneObjects.Local(crt).Transform(new Vector3D(1,0,0));Check(Vector3D.DotProduct(facing,basis.Forward)<-.9,"The new screen faces the camera");
   Check(panel.SetScreenMedia(testsrc),"Choose media… takes a video");var chosen=panel.Selected!.Screen!;var copied=Path.Combine(store.ProjectsFolder,chosen.Media!.Replace('/',Path.DirectorySeparatorChar));
   Check(File.Exists(copied)&&ProjectSession.Hash(copied)==chosen.MediaSha256&&chosen.MediaName=="testsrc.mp4"&&chosen.StartMs==T,"The video is copied next to the project under its hash and starts at the playhead");
   Check(SceneObjectsPanel.Describe(chosen).Contains("640×480",StringComparison.Ordinal)&&SceneObjectsPanel.Describe(chosen).Contains("30 fps",StringComparison.Ordinal),"Properties show the media's size and rate");
   Check(w.SaveProject()&&store.Open(session.PathName).Project.SceneObjects is {Count:1} saved&&saved[0].Screen==chosen,"The screen saves with the project and reopens");
   // ---- captures: a CRT 260 cm ahead, its screen at eye level, facing the camera
   var flat=new Vector3D(basis.Forward.X,basis.Forward.Y,0);flat.Normalize();var at=new Point3D(c.X,c.Y,c.Z)+flat*260;
   SceneObject Place(SceneObject o,double z)=>o with{X=at.X,Y=at.Y,Z=c.Z+z,Yaw=CameraMath.Wrap(270-c.Yaw),Pitch=0};
   var tv=Place(crt with{Screen=chosen},-30);var day=new CompositionSettings{AdaptiveSampling=false};var night=new CompositionSettings{CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.15,BakedBounce=.04,ExposureEv=-1,CustomFog=true,FogEnabled=false,AdaptiveSampling=false};
   const int W=960,H=540,TW=640,TH=360;
   async Task<byte[]> Fast(string name,CompositionSettings s,ReplayFrame? f=null){var p=await w.Gpu.CaptureExportFrameAsync(f??frame,W,H,CancellationToken.None,false,null,s).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,W,H);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings s,int spp=64){var p=await w.Gpu.CapturePathTracedFrameAsync(frame,TW,TH,spp,null,false,s).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,TW,TH);return p;}
   var rect=ScreenRect(tv,c,W,H);var trect=ScreenRect(tv,c,TW,TH);gpuStats["ScreenRect"]=$"{rect.X},{rect.Y} {rect.Width}x{rect.Height}";Check(rect.Width>80&&rect.Height>60,"The test screen is in view");
   var none=await Fast("fast-no-screen",day);var withTv=await Fast("fast-crt-testsrc",day with{Objects=[tv]});var again=await Fast("fast-crt-testsrc-again",day with{Objects=[tv]});
   var state=w.Gpu.ScreenStatesForChecks.Single().State;var expect=ScreenTiming.FrameAt(tv.Screen!,T,30,1,180);
   Check(Changed(none,withTv,rect,false,W)>rect.Width*rect.Height/3&&Luma(withTv,W,rect)>Luma(none,W,rect)+20,"Fast: the CRT TV shows the bright test pattern");
   Check(again.SequenceEqual(withTv),"Fast: the same frame renders byte for byte");
   Check(state is {Pending:false,Picture.Width:ScreenRuntime.RenderWidth}&&state.MediaFrame==expect,"Fast: renders use the exact media frame at render width");
   Check(Changed(none,withTv,rect,true,W)<W*H/4,"Fast: outside the screen only the set and its light change the frame");
   // Frame accuracy with the coded video: the render at T shows the frame ScreenTiming names, moving the start moves it.
   var (cRel,cSha)=ScreenMedia.ImportMedia(coded,store.ProjectsFolder);var codedTv=tv with{Screen=tv.Screen! with{Media=cRel,MediaSha256=cSha,MediaName="coded.mp4",Scanlines=0,Curvature=0,Glow=0,Flicker=0,Fit=ScreenSettings.StretchMode}};
   foreach(var shift in new[]{0,33,34,1000,2500})
   {
    var o=codedTv with{Screen=codedTv.Screen! with{StartMs=T-shift}};await Fast($"fast-coded-shift-{shift}",day with{Objects=[o]});var st=w.Gpu.ScreenStatesForChecks.Single().State;var n=ScreenTiming.FrameAt(o.Screen!,T,30,1,96);
    Check(st.MediaFrame==n&&st.Picture is { } pic&&ReadCode(pic.Bgra,pic.Width,pic.Height)==n,$"Fast at {T} ms with the media started {shift} ms earlier shows coded frame {n}");
   }
   var s33=await Fast("fast-coded-33-again",day with{Objects=[codedTv with{Screen=codedTv.Screen! with{StartMs=T-33}}]});var s0=await Fast("fast-coded-0-again",day with{Objects=[codedTv with{Screen=codedTv.Screen! with{StartMs=T}}]});var s34=await Fast("fast-coded-34-again",day with{Objects=[codedTv with{Screen=codedTv.Screen! with{StartMs=T-34}}]});
   Check(s33.SequenceEqual(s0)&&Changed(s0,s34,rect,false,W)>50,"Fast: 33 ms into the media is still frame 0 (identical render); 34 ms is frame 1");
   // ---- path traced: the screen shows and its glass lights the scene
   var tNone=await Traced("traced-no-screen",day);var tTv=await Traced("traced-crt-testsrc",day with{Objects=[tv]});
   var tOff=await Traced("traced-crt-off",day with{Objects=[tv with{Screen=tv.Screen! with{On=false}}]});
   Check(Changed(tNone,tTv,trect,false,TW)>trect.Width*trect.Height/3&&Luma(tTv,TW,trect)>Luma(tOff,TW,trect)+20,"Traced: the CRT TV shows the test pattern (brighter than its glass switched off)");
   var (wRel,wSha)=ScreenMedia.ImportMedia(white,store.ProjectsFolder);var (bRel,bSha)=ScreenMedia.ImportMedia(black,store.ProjectsFolder);
   var panelAt=Place(new SceneObject{Kind="screen",Name="Panel",Screen=ScreenSettings.For(ScreenSettings.Panel)},-10);
   SceneObject Lit(SceneObject o,string rel,string sha,double light=1)=>o with{Screen=o.Screen! with{Media=rel,MediaSha256=sha,MediaName=Path.GetFileName(rel),Brightness=6,Light=light,Flicker=0}};
   var whiteTv=Lit(panelAt,wRel,wSha);var blackTv=Lit(panelAt,bRel,bSha);var prect=ScreenRect(whiteTv,c,TW,TH);var prectFast=ScreenRect(whiteTv,c,W,H);
   var tWhite=await Traced("traced-night-panel-white",night with{Objects=[whiteTv]},128);var tBlack=await Traced("traced-night-panel-black",night with{Objects=[blackTv]},128);
   var lift=Luma(tWhite,TW,prect,true)-Luma(tBlack,TW,prect,true);gpuStats["TracedLightOutsideScreen"]=lift;gpuStats["TracedChangedOutsideScreen"]=Changed(tBlack,tWhite,prect,true,TW);
   Check(lift>1&&Changed(tBlack,tWhite,prect,true,TW)>2000,"Traced: a bright screen lights the scene around it (area light over the glass, with shadows)");
   var tNoLight=await Traced("traced-night-panel-white-light0",night with{Objects=[Lit(panelAt,wRel,wSha,0)]},128);Check(Luma(tNoLight,TW,prect,true)<Luma(tWhite,TW,prect,true)-1,"Traced: Light 0 takes the screen's light off the scene");
   // ---- raster screen light
   var fLight=await Fast("fast-night-panel-white",night with{Objects=[whiteTv]});var fDark=await Fast("fast-night-panel-white-light0",night with{Objects=[Lit(panelAt,wRel,wSha,0)]});
   gpuStats["RasterLightChangedOutside"]=Changed(fDark,fLight,prectFast,true,W);Check(Changed(fDark,fLight,prectFast,true,W)>2000&&Luma(fLight,W,prectFast,true)>Luma(fDark,W,prectFast,true),"Raster: the screen's light brightens the scene around it");
   // ---- power, brightness, hidden, missing media, CRT look
   var off=await Fast("fast-crt-off",day with{Objects=[tv with{Screen=tv.Screen! with{On=false}}]});Check(Luma(off,W,rect)<Luma(withTv,W,rect)-30,"Power off: the glass goes dark");
   var dim=await Fast("fast-crt-brightness-03",day with{Objects=[tv with{Screen=tv.Screen! with{Brightness=.3}}]});Check(Luma(dim,W,rect)<Luma(withTv,W,rect)-10,"Brightness dims the picture");
   var hidden=await Fast("fast-crt-hidden",day with{Objects=[tv with{Hidden=true}]});Check(hidden.SequenceEqual(none),"Fast: a hidden screen leaves the frame byte-identical to no screen");
   var tHidden=await Traced("traced-crt-hidden",day with{Objects=[tv with{Hidden=true}]});Check(tHidden.SequenceEqual(tNone),"Traced: a hidden screen leaves the frame byte-identical to no screen");
   var lost=tv with{Screen=tv.Screen! with{Media="screen-media/"+new string('e',64)+".mp4",MediaSha256=new string('e',64),MediaName="gone.mp4"}};var missing=await Fast("fast-crt-media-missing",day with{Objects=[lost]});
   Check(w.Gpu.ScreenStatesForChecks.Single().State.Key.StartsWith("missing",StringComparison.Ordinal)&&Luma(missing,W,rect)>Luma(off,W,rect)+20,"Missing media shows the bright 'media missing' card");
   var plainLook=await Fast("fast-crt-no-look",day with{Objects=[tv with{Screen=tv.Screen! with{Scanlines=0,Curvature=0,Glow=0,Flicker=0}}]});Check(Changed(plainLook,withTv,rect,false,W)>500,"The CRT look (scanlines, curvature, glow, flicker) changes the picture");
   // ---- the other models
   var flatTv=Place(new SceneObject{Kind="screen",Name="Flat",Screen=ScreenSettings.For(ScreenSettings.Flat) with{Media=chosen.Media,MediaSha256=chosen.MediaSha256,MediaName=chosen.MediaName,StartMs=T}},-80);
   var panelTv=panelAt with{Screen=panelAt.Screen! with{Media=chosen.Media,MediaSha256=chosen.MediaSha256,MediaName=chosen.MediaName,StartMs=T}};
   var (mRel,mSha)=ScreenMedia.ImportModel(glb,store.ProjectsFolder);var own=Place(new SceneObject{Kind="screen",Name="Monitor",Screen=ScreenSettings.For(ScreenSettings.Custom) with{ModelFile=mRel,ModelSha256=mSha,ScreenPart="material:Display",Media=chosen.Media,MediaSha256=chosen.MediaSha256,MediaName=chosen.MediaName,StartMs=T},ScaleX=.6,ScaleY=.6,ScaleZ=.6},-40);own=own with{Yaw=SceneObjectsPanel.FacingYaw(c,ScreenModels.For(own.Screen!).Model.Normal)};
   foreach(var (name,o) in new[]{("flat",flatTv),("panel",panelTv),("own-glb",own)})
   {
    var r=ScreenRect(o,c,W,H);var f=await Fast("fast-"+name+"-testsrc",day with{Objects=[o]});var fo=await Fast("fast-"+name+"-off",day with{Objects=[o with{Screen=o.Screen! with{On=false}}]});Check(r.Width>40&&Changed(none,f,r,false,W)>r.Width*r.Height/4&&Luma(f,W,r)>Luma(fo,W,r)+15,$"Fast: the {name} screen shows the test pattern");
    var tr=ScreenRect(o,c,TW,TH);var t=await Traced("traced-"+name+"-testsrc",day with{Objects=[o]});Check(Changed(tNone,t,tr,false,TW)>tr.Width*tr.Height/4,$"Traced: the {name} screen shows the test pattern");
   }
   // ---- close-ups to look at: 150 cm in front of each screen, Fast 1280x720 and traced 960x540
   ReplayFrame Facing(SceneObject o){var m=ScreenModels.For(o.Screen!).Model;var t=SceneObjects.Local(o);var centre=t.Transform(m.Centre);var n=t.Transform(m.Normal);n.Normalize();var eye=centre+n*Math.Max(110,Math.Max(m.WidthCm*o.ScaleY,m.HeightCm*o.ScaleZ)*1.3);var d=centre-eye;
    return frame with{Camera=new CameraPose(eye.X,eye.Y,eye.Z,Math.Atan2(d.X,d.Y)*180/Math.PI,Math.Atan2(d.Z,Math.Sqrt(d.X*d.X+d.Y*d.Y))*180/Math.PI,0,70)};}
   foreach(var (name,o) in new[]{("crt",tv),("crt-coded",codedTv),("flat",flatTv),("panel",panelTv),("own-glb",own),("crt-media-missing",lost),("crt-off",tv with{Screen=tv.Screen! with{On=false}})})
   {
    var f=Facing(o);var p=await w.Gpu.CaptureExportFrameAsync(f,1280,720,CancellationToken.None,false,null,day with{Objects=[o]}).WaitAsync(TimeSpan.FromMinutes(5));Save("look-fast-"+name,p,1280,720);
    if(name is "crt" or "flat" or "own-glb"){var q=await w.Gpu.CapturePathTracedFrameAsync(f,960,540,128,null,false,day with{Objects=[o]}).WaitAsync(TimeSpan.FromMinutes(10));Save("look-traced-"+name,q,960,540);}
   }
   // Orientation on the output: the coded frame 77 (0b01001101; mirrored it would read 178) read left to right across the glass of a close-up, raster and traced.
   foreach(var (name,o) in new[]{("crt",codedTv),("own-glb",own with{Screen=codedTv.Screen! with{Model=ScreenSettings.Custom,ModelFile=own.Screen!.ModelFile,ModelSha256=own.Screen.ModelSha256,ScreenPart=own.Screen.ScreenPart}})})
   {
    var shown=o with{Screen=o.Screen! with{StartMs=T-2580}};var f=Facing(shown);var px=await w.Gpu.CaptureExportFrameAsync(f,1280,720,CancellationToken.None,false,null,day with{Objects=[shown]}).WaitAsync(TimeSpan.FromMinutes(5));Save("look-fast-"+name+"-coded77",px,1280,720);
    var tx=await w.Gpu.CapturePathTracedFrameAsync(f,960,540,32,null,false,day with{Objects=[shown]}).WaitAsync(TimeSpan.FromMinutes(10));Save("look-traced-"+name+"-coded77",tx,960,540);
    int Read(byte[] p,int wd,int ht){var r=ScreenRect(shown,f.Camera,wd,ht);var l=Enumerable.Range(0,8).Select(b=>{var x=(int)(r.X+4+(b+.5)/8*(r.Width-8));var y=(int)(r.Y+4+(r.Height-8)/6.0);var i=(y*wd+x)*4;return(p[i]+p[i+1]+p[i+2])/3.0;}).ToArray();var mid=(l.Min()+l.Max())/2;return l.Aggregate(0,(n,v)=>n<<1|(v>mid?1:0));}
    var rf=Read(px,1280,720);var rt=Read(tx,960,540);gpuStats["Orientation_"+name]=$"fast {rf}, traced {rt}";Check(rf==77&&rt==77,$"{name}: media reads left to right on the output (coded frame 77 reads 77, not mirrored), raster and traced");
   }
   // ---- Lit viewport (live): background decode at preview size, then the picture shows
   w.SetCompositionForChecks(day with{Objects=[tv]});byte[]? live=null;var vw=0;var vh=0;for(var i=0;i<100;i++){var shot=await w.Gpu.CaptureGpuPixelsAsync();live=shot.Pixels;vw=shot.Width;vh=shot.Height;if(w.Gpu.LiveScreenStatesForChecks is {Count:1} ls&&ls[0].State is {Pending:false,Picture:not null})break;await Task.Delay(100);}
   var liveState=w.Gpu.LiveScreenStatesForChecks.Single().State;Save("lit-crt-testsrc",live!,vw,vh);
   w.SetCompositionForChecks(day with{Objects=[]});var liveNone=(await w.Gpu.CaptureGpuPixelsAsync()).Pixels;liveNone=(await w.Gpu.CaptureGpuPixelsAsync()).Pixels;Save("lit-no-screen",liveNone,vw,vh);
   var lrect=ScreenRect(tv,frame.Camera,vw,vh);Check(liveState is {Pending:false,Picture.Width:ScreenRuntime.LiveWidth}&&Changed(liveNone,live!,lrect,false,vw)>lrect.Width*lrect.Height/3,"Lit viewport: the screen shows the video (preview-size decode)");
   // ---- the Studio with a screen selected (Outliner entry, Properties > Scene > Scene objects rows), to look at
   async Task Studio(string name){w.Refresh();var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(300);await DollyVerification.CaptureAsync(w,Path.Combine(root,name+".png"));}
   T2? Find<T2>(string name) where T2:FrameworkElement=>Props.Logical(panel).OfType<T2>().FirstOrDefault(e=>e.Name==name);
   w.SetCompositionForChecks(day with{Objects=[tv,own with{X=own.X+basis.Forward.Y*120,Y=own.Y-basis.Forward.X*120}]});panel.ProjectChanged();panel.Select(tv.Id);panel.OpenEditor();await Studio("studio-crt-selected");
   Find<System.Windows.Controls.TextBlock>("ScreenMediaStatus")?.BringIntoView();await Studio("studio-crt-screen-rows");
   Check(Find<System.Windows.Controls.TextBlock>("ScreenMediaStatus")?.Text.Contains("testsrc.mp4",StringComparison.Ordinal)==true&&Find<System.Windows.Controls.ComboBox>("ScreenModel") is {SelectedIndex:0}&&Find<System.Windows.Controls.CheckBox>("ScreenOn") is {IsChecked:true}&&Find<ValueField>("Object_screen_brightness") is not null,"Properties show the selected screen's model, media, power and brightness rows");
   panel.Select(own.Id);panel.OpenEditor();Find<System.Windows.Controls.ComboBox>("ScreenPart")?.BringIntoView();await Studio("studio-own-model-selected");
   Check(Find<System.Windows.Controls.ComboBox>("ScreenPart") is {Items.Count:4} part&&(string)part.SelectedItem=="Material: Display","Your model's screen part picker lists its materials and parts, Display chosen");
   // ---- pick in viewport (own model)
   w.SetCompositionForChecks(day with{Objects=[own with{Screen=own.Screen! with{ScreenPart="part:0"}}]});panel.Select(own.Id);var centre=ScreenModels.For(own.Screen!).Model;var world=SceneObjects.Local(own).Transform(centre.Centre);
   var vp=PlayerTagsOverlay.Project(frame.Camera,vw,vh,world)!.Value;Check(panel.PickScreenPart(new(frame.Camera.X,frame.Camera.Y,frame.Camera.Z),SceneObjectGizmo.Ray(frame.Camera,vp,vw,vh))&&panel.Selected!.Screen!.ScreenPart=="part:1","Pick in viewport: clicking the display chooses it as the screen part");
   // ---- MP4 work-area renders without and with the screen's sound
   RenderSettings.Format=ExportFormat.H264;var sounding=tv with{Screen=tv.Screen! with{StartMs=T,Audio=false}};w.SetCompositionForChecks(day with{Objects=[sounding]});w.Timeline.SetWorkArea(new ReplayWorkArea(T,T+1500),true);
   var quiet=await w.RenderSequenceAsync(true,false).WaitAsync(TimeSpan.FromMinutes(5));w.SetCompositionForChecks(day with{Objects=[sounding with{Screen=sounding.Screen! with{Audio=true}}]});var loud=await w.RenderSequenceAsync(true,false).WaitAsync(TimeSpan.FromMinutes(5));
   Check(quiet is not null&&loud is not null&&File.Exists(quiet)&&File.Exists(loud),"Movie renders complete with screens in the scene");
   double Volume(string mp4){var text=Ffmpeg("-hide_banner","-nostats","-i",mp4,"-map","0:a:0?","-af","volumedetect","-f","null","-");var m=System.Text.RegularExpressions.Regex.Match(text,@"mean_volume: (-?[\d.]+) dB");return m.Success?double.Parse(m.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture):-200;}
   var vq=Volume(quiet!);var vl=Volume(loud!);gpuStats["MovieMeanVolumeMutedDb"]=vq;gpuStats["MovieMeanVolumeWithScreenDb"]=vl;var renderLog=JsonNode.Parse(File.ReadAllText(loud!+".render.json"))!.ToJsonString();
   Check(vl>-30&&vl>vq+6&&renderLog.Contains("screen_media_mixed",StringComparison.Ordinal),"MP4: the screen's sound is in the movie only when Include sound is on");
   Check(Directory.GetFiles(RenderSettings.OutputFolder,".*.screens.wav").Length==0,"The temporary screen sound mix is removed after the render");
   passed=true;
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"frames.json"),frames.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,Count=checks.Count,Checks=checks,Stats=gpuStats,Gpu=w.Gpu.GpuName,Scope="Bundled replay at 462000 ms, Studio free camera; Fast 960x540, path tracer 640x360 at 64/128 samples, Lit viewport at the window size."},new JsonSerializerOptions{WriteIndented=true}));
   w.Close();
  }
 }
}
