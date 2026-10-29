namespace ValorantMvm;
static class SceneImportVerification
{
 public static async Task RunAsync(ProjectSession fixture,string root,Action<bool,string> check)
 {
  var assets=Path.Combine(AppContext.BaseDirectory,"scene-fixtures");var source=Path.Combine(assets,"original-checker.glb");var hash=ProjectSession.Hash(source);
  var loaded=GltfScene.Load(source,100);check(loaded.TriangleCount==2&&loaded.TexturedMaterials==1,"Self-contained original GLB loads two triangles and embedded base-color texture");
  check(Math.Abs(loaded.Bounds.SizeX-400)<.001&&Math.Abs(loaded.Bounds.SizeZ-400)<.001,"glTF Y-up metres map to declared Z-up scene units with persisted scale");
  foreach(var name in new[]{"traversal.glb","network.glb","compressed.glb","truncated.glb"}){var rejected=false;try{GltfScene.Load(Path.Combine(assets,name),100);}catch(InvalidDataException){rejected=true;}check(rejected,"Unsupported or unsafe GLB refused: "+name);}
  var project=ProjectSession.Create(Path.Combine(root,"imported-scene","Imported.mvmproject"));project.Document.Demos=fixture.Document.Demos;project.Document.SelectedDemoId=fixture.Document.SelectedDemoId;project.Save();await project.ImportSceneAsync(source,100);project.Save();
  check(ProjectSession.Hash(source)==hash&&ProjectSession.Hash(project.ResolveScene())==hash,"Scene import verifies its project copy and preserves source bytes");
  var reopened=ProjectSession.Open(project.ManifestPath);check(reopened.Document.Scene?.Sha256==hash&&reopened.Document.Scene.UnitScale==100,"Scene identity and unit scale survive project round trip");
  var badScale=false;try{GltfScene.Load(source,double.NaN);}catch(InvalidDataException){badScale=true;}check(badScale,"Nonfinite scene scale is refused before loading");
  var oldIdentity=reopened.Document.Scene!.Sha256;var failed=false;try{await reopened.ImportSceneAsync(Path.Combine(assets,"network.glb"),100);}catch(InvalidDataException){failed=true;}check(failed&&reopened.Document.Scene.Sha256==oldIdentity,"Failed scene import retains the previously committed scene reference");
  var badPath=reopened.Document.Scene.RelativePath;reopened.Document.Scene.RelativePath="../outside.glb";failed=false;try{reopened.Save();}catch(InvalidDataException){failed=true;}check(failed,"Scene traversal cannot be saved into a project");reopened.Document.Scene.RelativePath=badPath;
  var scenePath=reopened.ResolveScene();File.AppendAllText(scenePath,"synthetic tamper");failed=false;try{reopened.LoadImportedScene();}catch(InvalidDataException){failed=true;}check(failed,"Scene integrity check detects modified project copy");File.WriteAllBytes(scenePath,File.ReadAllBytes(source));
  var scene=reopened.LoadImportedScene();var demo=reopened.Document.Demos.First(d=>d.Id==reopened.Document.SelectedDemoId);var shot=scene.FrameShot(demo);reopened.EditCamera(state=>{state.Shots.Add(shot);state.SelectedShotId=shot.Id;});reopened.Save();
  var stage=new NativeStage(shot,scene);stage.SetTime(0);var first=stage.RenderFrame(640,360);stage.SetTime(2500);var middle=stage.RenderFrame(640,360);var a=new byte[640*296*4];var b=new byte[a.Length];first.CopyPixels(new System.Windows.Int32Rect(0,32,640,296),a,640*4,0);middle.CopyPixels(new System.Windows.Int32Rect(0,32,640,296),b,640*4,0);check(!a.SequenceEqual(b),"Actual imported-scene viewport changes along the stored camera path without text overlays");
  var colors=0;for(var i=0;i<a.Length;i+=4)if(a[i+2]>a[i+1]*1.2||a[i+1]>a[i+2]*1.2)colors++;check(colors>1000,"Embedded texture contributes visible chromatic pixels to native render");
  var preview=new NativeStageWindow(shot,scene);try
  {
   var timeline=preview.FindName("SceneTimeline") as System.Windows.Controls.Slider;
   check(timeline is not null&&timeline.Minimum==shot.Keys[0].TimeMs&&timeline.Maximum==shot.Keys[^1].TimeMs,"Actual scene preview exposes the authored path's scrub range");
   var previewStage=preview.Stage;
   timeline!.Value=4000;check(previewStage.TimeMs==4000,"Actual preview slider seeks native scene without starting playback");
   timeline.Value=2500;var seekA=previewStage.RenderFrame(640,360);timeline.Value=0;timeline.Value=2500;var seekB=previewStage.RenderFrame(640,360);
   seekA.CopyPixels(new System.Windows.Int32Rect(0,32,640,296),a,640*4,0);seekB.CopyPixels(new System.Windows.Int32Rect(0,32,640,296),b,640*4,0);
   check(a.SequenceEqual(b)&&previewStage.TimeMs==2500,"Actual preview forward/backward scrub returns identical native viewport pixels");
   var content=(System.Windows.FrameworkElement)preview.Content;content.Measure(new System.Windows.Size(1100,720));content.Arrange(new System.Windows.Rect(0,0,1100,720));content.UpdateLayout();
   var image=new System.Windows.Media.Imaging.RenderTargetBitmap(1100,720,96,96,System.Windows.Media.PixelFormats.Pbgra32);image.Render(content);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using var output=new FileStream(Path.Combine(root,"scene-preview-scrub.png"),FileMode.CreateNew,FileAccess.Write);encoder.Save(output);
  }finally{preview.Close();}
  File.WriteAllText(Path.Combine(root,"imported-scene-project.txt"),reopened.ManifestPath);
 }
}
