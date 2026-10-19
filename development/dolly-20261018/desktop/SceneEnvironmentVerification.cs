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
  var oldLayout=new StudioDockState{Hosts=new(){["left"]=[],["right"]=["campaths","free","view","look"],["bottom"]=["timeline"]},Selected=new(){["right"]="look",["bottom"]="timeline"}};var normalized=StudioDockState.Normalize(oldLayout);Check(normalized.Hosts["right"].Count(id=>id=="scene")==1&&normalized.Selected["right"]=="look","Old dock layouts gain Scene once and retain the user's selected panel");
  Check(new StudioDockState().Selected["right"]=="scene","New layouts open the discoverable Scene authoring panel");
  // Reproduce two invalid drafts in one project, then switch the model exactly as ApplyProject does.
  // This must use real TextChanged/commit handlers: a pure numeric-draft test misses panel ownership.
  var panelModel=s;var panel=new SceneEnvironmentPanel(()=>camera,()=>panelModel,value=>panelModel=value);
  IEnumerable<DependencyObject> Walk(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var nested in Walk(child))yield return nested;}
  T Control<T>(string name)where T:FrameworkElement=>Walk(panel).OfType<T>().Single(control=>control.Name==name);
  var sunNumber=Control<TextBox>("SceneSunBrightnessValue");var fogNumber=Control<TextBox>("SceneFogAmountValue");sunNumber.Text="old project invalid sun";fogNumber.Text="old project invalid fog";
  Check(!panel.CommitPendingEdits(),"Real Sun and Fog numeric controls reject invalid drafts");
  panel.Refresh();panel.RefreshCamera();Check(sunNumber.Text=="old project invalid sun"&&fogNumber.Text=="old project invalid fog","Same-project playback and camera refresh preserve incomplete or invalid numeric drafts");
  var nextProject=new CompositionSettings{SunIntensity=1.7,FogDensity=.4,PreviewEnabled=false};panelModel=nextProject;panel.RestoreProjectSettings();
  Check(sunNumber.Text=="1.7"&&fogNumber.Text=="0.4","Project load replaces both previous-project invalid drafts with the new project's settings");
  Check(panel.CommitPendingEdits()&&panel.Capture()==nextProject,"Discard old draft then load a project no longer blocks Save or Render and never writes old values into the new project");
  Check(!Walk(panel).OfType<TextBlock>().Any(text=>text.Visibility==Visibility.Visible&&text.Text.StartsWith("Enter a number from",StringComparison.Ordinal)),"Project load clears prior field validation messages");
  sunNumber.Text="2.25";panel.Refresh();Check(sunNumber.Text=="2.25"&&panel.CommitPendingEdits()&&panel.Capture().SunIntensity==2.25,"Same-project valid draft survives refresh and commits its exact value");
  var heightSlider=Control<Slider>("SceneFogHeight");var heightNumber=Control<TextBox>("SceneFogHeightValue");Check(heightSlider.Minimum==-1000&&heightSlider.Maximum==1000,"Fog height slider supports deep scene locations within plus or minus 1000 metres");heightNumber.Text="-498.32";Check(panel.CommitPendingEdits()&&Close(panel.Capture().FogHeightCm,-49832),"Fog height numeric control commits the exact Iso arena height in metres without map-height clamping");
  var selectedSun=Control<ToggleButton>("SceneSunElement");var selectedFog=Control<ToggleButton>("SceneFogElement");Check(selectedSun.Template is not null&&ReferenceEquals(selectedSun.Template,selectedFog.Template),"Scene selection cards use the explicit readable dark-theme template instead of platform light ToggleButton colours");
  var report=new{Complete=true,Passed=true,Scope="CPU/WPF scene-authoring coordinates, numeric draft project boundaries, reset isolation, existing project persistence and dock migration; native UI and GPU acceptance are separate",Checks=checks};Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);NativeStage.WriteAtomicFile(outputPath,stream=>JsonSerializer.Serialize(stream,report,new JsonSerializerOptions{WriteIndented=true}));
 }
}
