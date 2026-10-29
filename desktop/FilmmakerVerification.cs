using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
static class FilmmakerVerification
{
 static void Click(NativeStageWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static byte[] Pixels(BitmapSource image){var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);return pixels;}
 static void Screenshot(FrameworkElement element,string path,int width,int height){element.Measure(new Size(width,height));element.Arrange(new Rect(0,0,width,height));element.UpdateLayout();var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(element);SavePng(image,path);}
 static void SavePng(BitmapSource image,string path){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);encoder.Save(output);}
 static string PngHash(BitmapSource image){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var output=new MemoryStream();encoder.Save(output);return Convert.ToHexString(SHA256.HashData(output.ToArray())).ToLowerInvariant();}
 static CameraPose Pose(JsonElement element)=>new(element.GetProperty("X").GetDouble(),element.GetProperty("Y").GetDouble(),element.GetProperty("Z").GetDouble(),element.GetProperty("Yaw").GetDouble(),element.GetProperty("Pitch").GetDouble(),element.GetProperty("Roll").GetDouble(),element.GetProperty("Fov").GetDouble());
 public static async Task RunAsync(ProjectSession fixtures,string root,Action<bool,string> check)
 {
  var assets=Path.Combine(AppContext.BaseDirectory,"scene-fixtures");var source=Path.Combine(assets,"synthetic-offset-checker.glb");var beforeSource=ProjectSession.Hash(source);
  var scene=GltfScene.Load(source,100);check(Math.Abs(scene.Bounds.X-3700)<.01&&Math.Abs(scene.Bounds.Y-2500)<.01&&Math.Abs(scene.Bounds.Z-600)<.01&&Math.Abs(scene.Bounds.SizeX-600)<.01&&Math.Abs(scene.Bounds.SizeZ-300)<.01,"Nonzero glTF node origin and scale survive native scene import");
  var unlit=GltfScene.Load(Path.Combine(assets,"synthetic-required-unlit.glb"),100);check(unlit.Model.Children.OfType<GeometryModel3D>().All(model=>model.Material is EmissiveMaterial),"Required KHR_materials_unlit uses the implemented native unlit material path");
  var demo=fixtures.Document.Demos.First(d=>d.Metadata.FileName=="harbor.vrf");var shot=scene.FrameShot(demo);
  bool CornersFit(CameraPose pose)
  {
   var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);var eye=new Point3D(pose.X,pose.Y,pose.Z);var vertical=Math.Atan(Math.Tan(pose.Fov*Math.PI/360)/(16d/9));
   foreach(var x in new[]{scene.Bounds.X,scene.Bounds.X+scene.Bounds.SizeX})foreach(var y in new[]{scene.Bounds.Y,scene.Bounds.Y+scene.Bounds.SizeY})foreach(var z in new[]{scene.Bounds.Z,scene.Bounds.Z+scene.Bounds.SizeZ}){var delta=new Point3D(x,y,z)-eye;var distance=Vector3D.DotProduct(delta,basis.Forward);if(distance<=1||Math.Abs(Math.Atan2(Vector3D.DotProduct(delta,right),distance))>=pose.Fov*Math.PI/360||Math.Abs(Math.Atan2(Vector3D.DotProduct(delta,basis.Up),distance))>=vertical)return false;}return true;
  }
  check(shot.Keys.All(k=>CornersFit(new(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov)))&&shot.Keys.All(k=>k.X>3700&&k.Z>600),"Framing keeps every transformed bounding-box corner inside the 16:9 camera");
  var basisPose=new CameraPose(4000,2000,800,90,0,0,60);var moved=CameraNavigation.Move(basisPose,1,1,1,20);
  check(Math.Abs(moved.X-4020)<1e-9&&Math.Abs(moved.Y-1980)<1e-9&&Math.Abs(moved.Z-820)<1e-9,"Navigation forward/right/world-up agrees with independently derived nonzero coordinates");
  var looked=CameraNavigation.Look(basisPose,30,-20);check(looked.X==4000&&looked.Yaw==96&&looked.Pitch==4&&looked.Fov==60,"Mouse-look math changes yaw/pitch without changing position or lens");
  var project=ProjectSession.Create(Path.Combine(root,"filmmaker","Synthetic camera workflow.mvmproject"));project.Document.Demos.Add(demo);project.Document.SelectedDemoId=demo.Id;project.Save();await project.ImportSceneAsync(source,100);project.EditCamera(state=>{state.Shots.Add(shot);state.SelectedShotId=shot.Id;});project.Save();
  scene=project.LoadImportedScene();var editor=new ShotEditor();editor.Attach(project,demo.Id);var window=new NativeStageWindow(shot,scene,editor.CreatePreviewBridge(shot.Id));
  try
  {
   check(window.FindName("MoveForward") is Button,"Actual native preview provides visual camera navigation");var initial=window.Stage.CurrentPose;var initialPixels=Pixels(window.Stage.RenderCleanFrame(640,360));
   Click(window,"MoveForward");var navigated=window.Stage.CurrentPose;
   check(navigated!=initial&&window.Stage.TimeMs==0&&window.HasUncapturedView&&!initialPixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Actual movement button changes rendered camera pixels without changing timeline time");
   check(!((Button)window.FindName("SaveCapturedProject")).IsEnabled&&!((Button)window.FindName("ExportFrames")).IsEnabled,"Uncaptured preview poses cannot silently replace a saved or exported path");
   ((Slider)window.FindName("PreviewFov")).Value=75;var firstPose=window.Stage.CurrentPose;
   var viewport=((Grid)((System.Windows.Controls.Viewbox)((Border)window.Stage.NavigationSurface).Child).Child).Children.OfType<Viewport3D>().Single();
   check(firstPose.Fov==75&&((PerspectiveCamera)viewport.Camera).FieldOfView==75,"Actual FOV control and native projection agree");
   Click(window,"CaptureKey");var current=project.Document.Camera.Shots.Single();
   check(current.Keys.Count==2&&current.Keys[0].Id==shot.Keys[0].Id&&CameraMath.Sample(current,0)==firstPose&&!window.HasUncapturedView,"Capture updates the existing key identity with the exact visible pose and lens");
   check(double.Parse(((TextBox)editor.FindName("XField")).Text,System.Globalization.CultureInfo.InvariantCulture)==firstPose.X&&((TextBox)editor.FindName("FovField")).Text=="75","Workspace selected-key fields reflect the captured native pose");
   var timeline=(Slider)window.FindName("SceneTimeline");timeline.Value=5000;Click(window,"MoveRight");Click(window,"MoveUp");window.LookCamera(30,-15);((Slider)window.FindName("PreviewFov")).Value=45;var lastPose=window.Stage.CurrentPose;Click(window,"CaptureKey");
   current=project.Document.Camera.Shots.Single();check(CameraMath.Sample(current,5000)==lastPose&&lastPose.Fov==45,"Moved, looked and lensed endpoint is captured without coordinate typing");
   timeline.Value=2500;var midpoint=window.Stage.CurrentPose;check(midpoint.X==(firstPose.X+lastPose.X)/2&&midpoint.Y==(firstPose.Y+lastPose.Y)/2&&midpoint.Z==(firstPose.Z+lastPose.Z)/2&&midpoint.Fov==60,"Actual timeline interpolation matches hand-derived position and FOV midpoint");
   Click(window,"PlayPath");await Task.Delay(90);Click(window,"PausePath");var paused=window.Stage.TimeMs;
   check(paused>2500&&paused<5000&&window.Stage.CurrentPose==CameraMath.Sample(current,paused),"Actual native playback advances along the same deterministic sampler");
   await Task.Delay(65);check(window.Stage.TimeMs==paused,"Actual Pause freezes the sampled camera time");
   timeline.Value=2500;var randomA=Pixels(window.Stage.RenderCleanFrame(640,360));timeline.Value=0;timeline.Value=4000;timeline.Value=2500;check(randomA.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(640,360))),"Visual forward/backward random seeks reproduce identical clean viewport pixels");
   Click(window,"MoveUp");((Slider)window.FindName("PreviewFov")).Value=100;((CheckBox)window.FindName("CaptureCut")).IsChecked=true;var cutPose=window.Stage.CurrentPose;Click(window,"CaptureKey");current=project.Document.Camera.Shots.Single();
   check(current.Keys.Count==3&&current.Keys[1].TimeMs==2500&&current.Keys[1].Cut,"Capture inserts and sorts an interior key with an explicit incoming cut");
   timeline.Value=2499;check(window.Stage.CurrentPose==firstPose,"Native preview holds the prior pose and FOV immediately before a cut");timeline.Value=2500;check(window.Stage.CurrentPose==cutPose,"Native preview jumps to the captured pose and FOV at the exact cut time");
   timeline.Value=3750;check(window.Stage.CurrentPose.X==(cutPose.X+lastPose.X)/2&&window.Stage.CurrentPose.Fov==72.5,"Continuous position and FOV interpolation resumes after the cut");
   ((Button)editor.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Click(window,"PlayPath");Click(window,"PausePath");check(project.Document.Camera.Shots.Single().Keys.Count==2,"Captured-key insertion participates in existing undo history");
   ((Button)editor.FindName("RedoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Click(window,"PlayPath");Click(window,"PausePath");check(project.Document.Camera.Shots.Single().Keys.Count==3,"Captured-key insertion participates in existing redo history");
   Click(window,"SaveCapturedProject");var loaded=ProjectSession.Open(project.ManifestPath);var stored=loaded.Document.Camera.Shots.Single();check(!project.Dirty&&stored.Keys[1].Cut&&stored.Keys[0].Id==shot.Keys[0].Id&&stored.Keys[^1].Id==shot.Keys[^1].Id,"Actual preview Save retains captured identities, cuts and lens values");
   foreach(var time in new long[]{0,1249,2499,2500,3000,5000}){timeline.Value=time;check(window.Stage.CurrentPose==CameraMath.Sample(stored,time),"Preview and reloaded project agree at "+time+" ms");}
   var unchanged=JsonSerializer.Serialize(project.Document.Camera);var refused=false;try{project.CaptureCameraKey(shot.Id,0,firstPose,true);}catch(InvalidDataException){refused=true;}check(refused&&JsonSerializer.Serialize(project.Document.Camera)==unchanged,"Invalid first-key cut is refused without changing captured data");
   refused=false;try{project.CaptureCameraKey(shot.Id,demo.Metadata.DurationMs+1,firstPose,false);}catch(InvalidDataException){refused=true;}check(refused&&JsonSerializer.Serialize(project.Document.Camera)==unchanged,"Out-of-duration capture is refused without changing captured data");
   project.Document.Scene!.UnitScale=200;Click(window,"MoveUp");Click(window,"CaptureKey");check(JsonSerializer.Serialize(project.Document.Camera)==unchanged,"Preview cannot capture into a scene whose unit scale changed");project.Document.Scene.UnitScale=100;Click(window,"ResetView");
   var other=ProjectSession.Create(Path.Combine(root,"other-preview-project","Other.mvmproject"));editor.Attach(other,null);Click(window,"MoveForward");Click(window,"CaptureKey");check(JsonSerializer.Serialize(project.Document.Camera)==unchanged&&other.Document.Camera.Shots.Count==0,"Stale preview cannot capture into a different active project");editor.Attach(project,demo.Id);Click(window,"ResetView");
   var exportRoot=Path.Combine(root,"filmmaker-export");Directory.CreateDirectory(exportRoot);var output=await editor.ExportSceneToAsync(exportRoot,4,shot.Id);
   using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"proof.json")));var p=proof.RootElement;var frames=p.GetProperty("Frames").EnumerateArray().ToArray();
   check(p.GetProperty("Complete").GetBoolean()&&!p.GetProperty("Overlays").GetBoolean()&&p.GetProperty("Width").GetInt32()==1280&&p.GetProperty("Height").GetInt32()==720&&frames.Length==21,"Workspace export writes a complete clean 1280x720 PNG sequence without an encoder");
   check(p.GetProperty("ProjectSha256").GetString()==ProjectSession.Hash(project.ManifestPath)&&p.GetProperty("SceneSha256").GetString()==project.Document.Scene.Sha256,"PNG sequence records the exact saved project and verified scene identities");
   check(frames.All(f=>Pose(f.GetProperty("Pose"))==CameraMath.Sample(stored,f.GetProperty("TimeMs").GetInt64())),"Every exported frame pose/FOV agrees with the saved camera sampler");
   check(frames[0].GetProperty("Sha256").GetString()==frames[9].GetProperty("Sha256").GetString()&&frames[9].GetProperty("Sha256").GetString()!=frames[10].GetProperty("Sha256").GetString(),"Clean PNG pixels hold before the cut and change at its exact frame");
   var reloadedStage=new NativeStage(stored,loaded.LoadImportedScene());reloadedStage.SetTime(2500);check(PngHash(reloadedStage.RenderCleanFrame(1280,720))==frames[10].GetProperty("Sha256").GetString(),"Reloaded native camera produces byte-identical cut-frame PNG output");
   var repeated=Path.Combine(root,"filmmaker-repeat");await NativeStage.ExportSequenceAsync(project.ManifestPath,repeated,4,shot.Id);check(Directory.GetFiles(output,"frame-*.png").All(file=>ProjectSession.Hash(file)==ProjectSession.Hash(Path.Combine(repeated,Path.GetFileName(file)))),"Two complete saved-path exports produce identical PNG bytes");
   var existingHash=ProjectSession.Hash(Path.Combine(output,"frame-0000.png"));refused=false;try{await NativeStage.ExportSequenceAsync(project.ManifestPath,output,4,shot.Id);}catch(IOException){refused=true;}check(refused&&ProjectSession.Hash(Path.Combine(output,"frame-0000.png"))==existingHash,"Existing sequence output is refused and its frames are preserved");
   var snapshotHash=ProjectSession.Hash(project.ManifestPath);var modifiedDuringExport=false;var snapshotDirectory=Path.Combine(root,"filmmaker-snapshot");await NativeStage.ExportSequenceAsync(project.ManifestPath,snapshotDirectory,1,shot.Id,(done,total)=>{if(done==1){project.CaptureCameraKey(shot.Id,5000,lastPose with{X=lastPose.X+10,Fov=80},false);project.Save();modifiedDuringExport=true;}});
   using(var snapshotProof=JsonDocument.Parse(File.ReadAllText(Path.Combine(snapshotDirectory,"proof.json")))){var snapshotFrames=snapshotProof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();check(modifiedDuringExport&&snapshotProof.RootElement.GetProperty("ProjectSha256").GetString()==snapshotHash&&Pose(snapshotFrames[^1].GetProperty("Pose"))==lastPose,"Export remains bound to its saved snapshot when the project changes during rendering");}project.UndoCamera();project.Save();check(ProjectSession.Hash(project.ManifestPath)==snapshotHash,"Restoring authored camera values restores the exact saved snapshot bytes");
   timeline.Value=2500;Screenshot((FrameworkElement)window.Content,Path.Combine(root,"filmmaker-studio.png"),1280,840);Screenshot((FrameworkElement)window.Content,Path.Combine(root,"filmmaker-studio-minimum.png"),900,640);SavePng(window.Stage.RenderCleanFrame(1280,720),Path.Combine(root,"filmmaker-clean-cut.png"));
   File.WriteAllText(Path.Combine(root,"filmmaker-project.txt"),project.ManifestPath);File.WriteAllText(Path.Combine(root,"filmmaker-sequence.txt"),output);
  }finally{window.Close();}
  check(ProjectSession.Hash(source)==beforeSource,"Visual camera authoring and export preserve the original scene file");
  var benchmarkClock=System.Diagnostics.Stopwatch.StartNew();var benchmark=GltfScene.Load(Path.Combine(assets,"synthetic-size-143300-67.glb"),100);benchmarkClock.Stop();
  check(benchmark.TriangleCount==143300&&benchmark.Model.Children.Count==67&&benchmark.TexturedMaterials==0,"Original synthetic 143300-triangle, 67-material, no-image target loads within importer limits");
  var benchmarkShot=benchmark.FrameShot(demo);var benchmarkStage=new NativeStage(benchmarkShot,benchmark);var benchmarkPixels=Pixels(benchmarkStage.RenderCleanFrame(640,360));var colored=0;for(var i=0;i<benchmarkPixels.Length;i+=4)if(benchmarkPixels[i]!=0xd0||benchmarkPixels[i+1]!=0xcb||benchmarkPixels[i+2]!=0xbf)colored++;
  check(colored>1000,"Native renderer displays colored geometry for the synthetic mesh/material-size target");SavePng(benchmarkStage.RenderCleanFrame(1280,720),Path.Combine(root,"synthetic-size-target.png"));
  File.WriteAllText(Path.Combine(root,"synthetic-size-target.json"),JsonSerializer.Serialize(new{OriginalSynthetic=true,NotHavenOrValorant=true,InputVertices=82447,Triangles=benchmark.TriangleCount,Materials=benchmark.Model.Children.Count,Textures=0,LoadMilliseconds=benchmarkClock.ElapsedMilliseconds}));
 }
}

