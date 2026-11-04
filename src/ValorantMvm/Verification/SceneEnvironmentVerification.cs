using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// CPU/WPF authoring contract; no window or GPU. Root's native suite separately exercises save/reopen
// and GPU pixels. No application, scene, preference or user project is loaded by this helper.
static class SceneEnvironmentVerification
{
 internal static void Run(string outputPath)
 {
  if(File.Exists(outputPath)||Directory.Exists(outputPath))throw new IOException("Scene authoring verification needs a new output file.");
  var checks=new List<object>();void Check(bool passed,string name){if(!passed)throw new InvalidDataException("Scene authoring: "+name);checks.Add(new{Name=name,Passed=true});}
  static bool Close(double a,double b)=>Math.Abs(a-b)<1e-8;
  var s=new CompositionSettings{PreviewEnabled=false,ExposureEv=1.25,DepthOfField=true,CustomLighting=true,SunAzimuth=-124,SunElevation=33.5,SunIntensity=2.2,SkyIntensity=.8,SunWarmth=.35,SunAngularSize=2.6,CustomFog=true,FogEnabled=true,FogDensity=1.23,FogHeightCm=236,FogHeightFalloff=.7,FogStartCm=345,FogRed=.12,FogGreen=.34,FogBlue=.56};
  s.Validate();var neutral=new CompositionSettings();var camera=new CameraPose(12,34,345,63,27,19,103);
  var resetLook=SceneEnvironmentEdits.PreserveEnvironment(s,neutral);
  Check(resetLook.ExposureEv==0&&!resetLook.DepthOfField,"Reset look resets the grade and lens");
  Check(SceneEnvironmentEdits.PreserveEnvironment(s,resetLook)==resetLook,"Reset look preserves every authored sun and fog field");
  Check(resetLook.CustomLighting&&resetLook.SunAzimuth==s.SunAzimuth&&resetLook.SunElevation==s.SunElevation&&resetLook.SunAngularSize==s.SunAngularSize&&resetLook.FogRed==s.FogRed&&resetLook.FogStartCm==s.FogStartCm,"Look reset retains the environment values");
  var sunReset=SceneEnvironmentEdits.ResetSun(s);sunReset.Validate();
  Check(!sunReset.CustomLighting&&sunReset.SunAzimuth==neutral.SunAzimuth&&sunReset.SunElevation==neutral.SunElevation&&sunReset.SunIntensity==neutral.SunIntensity&&sunReset.SunWarmth==neutral.SunWarmth,"Reset sun restores map-lighting defaults");
  Check(sunReset==s with{CustomLighting=neutral.CustomLighting,SunAzimuth=neutral.SunAzimuth,SunElevation=neutral.SunElevation,SunIntensity=neutral.SunIntensity,SkyIntensity=neutral.SkyIntensity,SunWarmth=neutral.SunWarmth,SunAngularSize=neutral.SunAngularSize},"Reset sun changes no fog, grade, lens or preview fields");
  var fogReset=SceneEnvironmentEdits.ResetFog(s);fogReset.Validate();
  Check(!fogReset.CustomFog&&fogReset.FogDensity==neutral.FogDensity&&fogReset.FogRed==neutral.FogRed,"Reset fog restores original map atmosphere");
  Check(fogReset==s with{CustomFog=neutral.CustomFog,FogEnabled=neutral.FogEnabled,FogDensity=neutral.FogDensity,FogHeightCm=neutral.FogHeightCm,FogHeightFalloff=neutral.FogHeightFalloff,FogStartCm=neutral.FogStartCm,FogRed=neutral.FogRed,FogGreen=neutral.FogGreen,FogBlue=neutral.FogBlue},"Reset fog changes no sun, grade, lens or preview fields");
  foreach(var yaw in new[]{-180d,-91,0,45,90,179})
  {
   var pose=camera with{Yaw=yaw,Pitch=27,Roll=0};var placed=SceneEnvironmentEdits.PlaceSun(s,pose);placed.Validate();var direction=-GpuWorldRenderer.EnvironmentSunDirection(placed,new Vector3D());var forward=NativeStage.CameraBasis(pose).Forward;
   Check((direction-forward).Length<1e-8,"Camera placement uses native camera coordinates at yaw "+yaw);
   Check(!placed.PreviewEnabled&&placed.FogDensity==s.FogDensity&&placed.ExposureEv==s.ExposureEv,"Camera placement preserves look-off, fog and grade at yaw "+yaw);
   foreach(var offset in new[]{-70d,0,70})
   {var relative=SceneEnvironmentEdits.PlaceSun(s,pose,offset,40);relative.Validate();Check(Close(CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(pose)-relative.SunAzimuth),offset),"Relative sun placement matches camera side at yaw "+yaw+" offset "+offset);}
  }
  Check(SceneEnvironmentEdits.PlaceSun(s,camera with{Pitch=-85}).SunElevation==-10,"Sun placement clamps a downward camera to its supported horizon range");
  Check(SceneEnvironmentEdits.PlaceSun(s,camera with{Pitch=90}).SunElevation==90,"Sun placement accepts an overhead camera");
  foreach(var i in Enumerable.Range(0,3)){var preset=SceneEnvironmentEdits.SunPreset(s,camera,i);preset.Validate();Check(preset.CustomLighting&&!preset.PreviewEnabled&&preset.ExposureEv==s.ExposureEv&&preset.FogHeightCm==s.FogHeightCm,"Sun preset "+i+" enables environment independently of grade preview");}
  foreach(var i in Enumerable.Range(0,4)){var preset=SceneEnvironmentEdits.FogPreset(s,i);preset.Validate();Check(preset.CustomFog&&preset.FogEnabled==(i!=3)&&!preset.PreviewEnabled&&preset.SunAzimuth==s.SunAzimuth&&preset.ExposureEv==s.ExposureEv,"Fog preset "+i+" preserves sun and look-off and has explicit enabled state");}
  var layer=SceneEnvironmentEdits.FogAtCamera(s,camera);Check(layer.FogHeightCm==camera.Z&&layer.CustomFog&&layer.FogEnabled,"Fog layer adopts the camera's world height");
  var arenaFog=SceneEnvironmentEdits.FogAtCamera(s,camera with{Z=-49832});arenaFog.Validate();Check(arenaFog.FogHeightCm==-49832,"Fog layer retains the exact deep Iso arena camera height rather than clamping it to map height");
  var upperFog=SceneEnvironmentEdits.FogAtCamera(s,camera with{Z=1000000});var lowerFog=SceneEnvironmentEdits.FogAtCamera(s,camera with{Z=-1000000});upperFog.Validate();lowerFog.Validate();Check(upperFog.FogHeightCm==100000&&lowerFog.FogHeightCm==-100000,"Far camera heights clamp to the supported plus or minus 1000 metre scene layer range");
  foreach(var point in new[]{(0d,0d),(100d,0d),(200d,0d),(0d,100d),(100d,100d),(200d,100d),(100d,90d)})
  {var angles=SunPlacementMap.FromPoint(point.Item1,point.Item2,200,100,camera);var edited=s with{SunAzimuth=angles.Azimuth,SunElevation=angles.Elevation};edited.Validate();Check(true,"Sky map point "+point+" produces valid persisted angles");}
  var ahead=SunPlacementMap.FromPoint(100,90,200,100,camera);Check(Close(ahead.Azimuth,SceneEnvironmentEdits.CameraAzimuth(camera))&&Close(ahead.Elevation,0),"Sky map centre horizon is ahead at zero elevation");
  var left=SunPlacementMap.FromPoint(50,45,200,100,camera);var right=SunPlacementMap.FromPoint(150,45,200,100,camera);Check(Close(CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-left.Azimuth),-90)&&Close(CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-right.Azimuth),90),"Sky map left/right directions match camera-relative placement");
  var state=CompositionState.Merge(null,s);var restored=CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(state)));Check(restored==s,"Existing CompositionSettings project persistence round-trips scene elements without schema changes");
  // Reproduce two invalid drafts in one project, then switch the model exactly as ApplyProject does, through the real fields.
  var panelModel=s;var panel=new SceneEnvironmentPanel(()=>camera,()=>panelModel,value=>panelModel=value);
  IEnumerable<DependencyObject> Walk(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Walk(child))yield return nested;}
  T Control<T>(string name)where T:FrameworkElement=>Walk(panel).OfType<T>().Single(control=>control.Name==name);
  var sunField=panel.FieldForChecks("SceneSunBrightness");var fogField=panel.FieldForChecks("SceneFogAmount");
  Check(!sunField.TypeForChecks("old project invalid sun")&&!fogField.TypeForChecks("99")&&!panel.CommitPendingEdits(),"Real Sun and Fog value fields reject text and out-of-range drafts");
  panel.Refresh();panel.RefreshCamera();Check(sunField.IsEditing&&fogField.IsEditing&&sunField.Error is not null&&fogField.Error is not null,"Same-project playback and camera refresh keep incomplete or invalid drafts open");
  var nextProject=new CompositionSettings{SunIntensity=1.7,FogDensity=.4,PreviewEnabled=false};panelModel=nextProject;panel.RestoreProjectSettings();
  Check(!sunField.IsEditing&&!fogField.IsEditing&&sunField.Value==1.7&&fogField.Value==.4,"Project load discards both previous-project drafts and shows the new project's settings");
  Check(panel.CommitPendingEdits()&&panel.Capture()==nextProject,"Discarded drafts never block Save or Render and never write old values into the new project");
  Check(sunField.TypeForChecks("2.25")&&panel.Capture().SunIntensity==2.25,"A typed valid value commits its exact number");
  var height=panel.FieldForChecks("SceneFogHeight");Check(height.Minimum==-1000&&height.Maximum==1000,"Fog height supports deep scene locations within plus or minus 1000 metres");
  Check(height.TypeForChecks("-498.32")&&Close(panel.Capture().FogHeightCm,-49832),"Fog height commits the exact Iso arena height in metres without snapping or map-height clamping");
  var colour=Control<ColorField>("SceneFogColour");Check(colour.TypeForChecks("#FF8040")&&Close(panel.Capture().FogRed,1)&&Close(panel.Capture().FogGreen,128/255d)&&Close(panel.Capture().FogBlue,64/255d)&&panel.Capture().CustomFog,"Fog colour accepts any custom hex colour");
  Check(!colour.TypeForChecks("blue")&&Close(panel.Capture().FogRed,1),"An invalid hex entry is refused without changing the fog");
  colour.SetFromUser(ColorField.FromHsv(200,.5,.8));Check(Close(panel.Capture().FogBlue,ColorField.FromHsv(200,.5,.8).B/255d),"The colour picker writes its HSV choice to the fog");
  foreach(var section in new[]{"SceneSunSection","SceneSkySection","SceneFogSection","SceneShaftSection","SceneDustSection"})Check(Walk(panel).OfType<Expander>().Any(e=>e.Name==section),"Scene offers the "+section.Replace("Scene","").Replace("Section","")+" section");
  Control<Button>("SceneVolumePreset").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));var beams=panel.Capture();Check(beams.ShaftAmount>1&&beams.DustAmount>0&&beams.FogRed==panel.Capture().FogRed,"The sunbeam preset enables shafts and dust without touching fog colour");
  var relit=SceneEnvironmentEdits.ResetSun(beams with{CustomLighting=true,BakedBounce=.4});Check(!relit.CustomLighting&&relit.BakedBounce==1&&relit.DustAmount==beams.DustAmount&&relit.ShaftAmount==beams.ShaftAmount,"Reset sun restores map bounce and keeps the air settings");
  var fogOnly=SceneEnvironmentEdits.ResetFog(beams);Check(!fogOnly.CustomFog&&fogOnly.DustAmount==beams.DustAmount,"Reset fog keeps the air settings");
  var withAir=CompositionState.Merge(null,beams);Check(CompositionState.Read(JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(withAir)))==beams,"Shaft, dust and map-bounce settings round-trip through project persistence");
  var report=new{Complete=true,Passed=true,Scope="CPU/WPF scene-authoring coordinates, value-field draft project boundaries, custom fog colour, air presets, reset isolation and project persistence; native UI and GPU acceptance are separate",Checks=checks};Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);NativeStage.WriteAtomicFile(outputPath,stream=>JsonSerializer.Serialize(stream,report,new JsonSerializerOptions{WriteIndented=true}));
 }
}
