using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
namespace ValorantMvm;
// The Sky (Sun & Sky | Clouds) and Weather panels in the real studio: layout, readouts, header switch, resets, the one-click looks, keys
// through the rows, save and reopen, and studio screenshots of each panel with its look in the viewport.
static partial class AtmosphereVerification
{
 static async Task PanelChecks(StudioWindow w,Func<Task> settle,CineProjectStore store,CineProjectSession session,Action<bool,string> require,JsonObject stats,JsonArray shots,string shotsDir,string root)
 {
  var scene=w.SceneEnvironment;w.Properties.Select("scene");await settle();var d=new CompositionSettings();
  Expander Section(string name)=>Find<Expander>(scene).First(e=>e.Name==name);void Click(string name)=>Find<ButtonBase>(scene).First(b=>b.Name==name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
  var sky=Section("SceneSkySection");var weather=Section("SceneWeatherSection");var order=Find<Expander>(scene).Select(e=>e.Name).ToList();
  require(scene.SkyTabsForChecks.Children.Count==2&&order.IndexOf("SceneSunSection")<order.IndexOf("SceneSkySection")&&order.IndexOf("SceneSkySection")<order.IndexOf("SceneWeatherSection")&&order.IndexOf("SceneWeatherSection")<order.IndexOf("SceneFogSection"),
   "Scene shows Sun, then Sky (with Sun & Sky | Clouds tabs), then Weather, then Fog");
  string[] ids=["sky.night","sky.stars","clouds.coverage","clouds.base","clouds.wind","clouds.direction","clouds.softness","clouds.shadows","rain.intensity","rain.wind","rain.direction","rain.wetness","rain.puddles","rain.ripples","rain.splashes","rain.lightning"];
  var toggles=Find<KeyToggle>(scene).ToArray();require(ids.All(id=>toggles.Any(t=>t.Name=="Key_"+id.Replace('.','_')&&t.Parent is Grid g&&Grid.GetColumn(t)==2)),"Every keyable atmosphere row has its key toggle in the key column");
  require(!Find<TextBlock>(scene).Any(t=>t.Text.Length>140),"No help-text blocks: explanations live in tooltips");
  var weatherHeader=(SectionHeader)weather.Header;var skyHeader=(SectionHeader)sky.Header;require(weatherHeader.Toggle is not null&&skyHeader.Toggle is null,"Weather has an on/off switch in its header");
  // ---- tabs
  scene.SkyTabsForChecks.ClickForChecks(1);var cloudsShown=scene.CloudPageForChecks.Visibility==Visibility.Visible&&scene.SkyPageForChecks.Visibility==Visibility.Collapsed;scene.SkyTabsForChecks.ClickForChecks(0);
  require(cloudsShown&&scene.SkyPageForChecks.Visibility==Visibility.Visible,"The Sky tabs switch between the Sun & Sky and Clouds pages");
  // ---- one-click looks, light source, readouts
  w.SetCompositionForChecks(d);Click("SceneTimeNight");var nightSet=RenderSettings.Composition;sky.IsExpanded=false;Props.RefreshHeaders(scene);var nightReadout=skyHeader.Readout;
  require(nightSet is {NightActive:true,Night:1,CustomLighting:true}&&nightSet.AutoExposure==d.AutoExposure&&nightSet.AutoExposureCompensation==d.AutoExposureCompensation&&nightReadout.StartsWith("Moon ",StringComparison.Ordinal)&&nightReadout.EndsWith("° · night",StringComparison.Ordinal),$"Night turns the moon on with a night sky and leaves exposure alone; the Sky readout says \"{nightReadout}\"");
  Find<Segmented>(scene).First(s=>s.Name=="SceneLightSource").ClickForChecks(0);require(RenderSettings.Composition is {Night:0,SunIntensity:1,BakedBounce:1,CustomLighting:true},"Light › Sun returns to daylight");
  Props.RefreshHeaders(scene);require(skyHeader.Readout.StartsWith("Sun ",StringComparison.Ordinal),$"The Sky readout says \"{skyHeader.Readout}\" by day");
  Click("SceneTimeDusk");require(RenderSettings.Composition is {Clouds:true,Night:>0 and <.5}&&RenderSettings.Composition.SunElevation<5&&RenderSettings.Composition.SunWarmth>.5,"Dusk: a low warm sun, a little twilight and a few clouds");
  w.SetCompositionForChecks(d);Click("SceneWeatherStorm");weather.IsExpanded=false;Props.RefreshHeaders(scene);var stormReadout=weatherHeader.Readout;
  require(RenderSettings.Composition is {Weather:1,RainIntensity:1,Lightning:true,Clouds:true}&&stormReadout=="Rain · heavy · lightning",$"Storm starts heavy rain, lightning and clouds; the Weather readout says \"{stormReadout}\"");
  weatherHeader.Toggle!.IsChecked=false;var offByHeader=RenderSettings.Composition.Weather==0;weatherHeader.Toggle.IsChecked=true;require(offByHeader&&RenderSettings.Composition.Weather==1,"The Weather header switch turns the rain off and on again (the values stay)");
  Props.RefreshHeaders(scene);var resetShown=weatherHeader.ResetButton!.Visibility==Visibility.Visible;weatherHeader.ResetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Props.RefreshHeaders(scene);
  require(resetShown&&RenderSettings.Composition.Weather==0&&RenderSettings.Composition.RainIntensity==d.RainIntensity&&!RenderSettings.Composition.Lightning&&weatherHeader.ResetButton.Visibility==Visibility.Collapsed&&RenderSettings.Composition.Clouds,"Reset weather puts every weather value back (the clouds stay) and hides itself");
  require(weatherHeader.Readout=="Clear","The Weather readout says Clear when it is off");
  w.SetCompositionForChecks(d);var coverage=scene.FieldForChecks("SceneCloudCoverage");require(coverage.TypeForChecks("0.4")&&RenderSettings.Composition is {Clouds:true,CloudCoverage:.4},"Editing cloud coverage turns the clouds on");
  var puddles=scene.FieldForChecks("ScenePuddles");require(puddles.TypeForChecks("0.6")&&RenderSettings.Composition is {Weather:1,Puddles:.6},"Editing puddles turns the weather on");
  // ---- keys through the rows: coverage animated from 0.2 to 0.9 over four seconds
  var t0=300000L;var t1=t0+4000;w.SeekTo(t0);w.SetCompositionForChecks(d with{Clouds=true,CloudCoverage=.2});scene.Keys.ToggleForChecks("clouds.coverage").ClickForChecks();
  w.SeekTo(t1);require(coverage.TypeForChecks("0.9"),"A typed value on an animated row keys it");var midCoverage=RenderSettings.CompositionAt((t0+t1)/2).CloudCoverage;
  require(w.SceneKeys.Track("clouds.coverage") is {Keys.Count:2}&&Math.Abs(RenderSettings.CompositionAt(t0).CloudCoverage-.2)<1e-9&&Math.Abs(RenderSettings.CompositionAt(t1).CloudCoverage-.9)<1e-9&&midCoverage>.2&&midCoverage<.9&&RenderSettings.Composition.CloudCoverage==.2,
   "Cloud coverage keyed at two moments animates between them; the Scene value itself stays");
  scene.Keys.ToggleForChecks("rain.puddles").ClickForChecks();require(w.SceneKeys.IsAnimated("rain.puddles")&&RenderSettings.Composition.Weather==1,"Keying puddles turns the weather on");
  require(w.SaveProject(),"Project saves");var saved=CineProjectStore.Read(session.PathName);var savedComposition=CompositionState.Read(saved.Composition)!;
  require(saved.SceneKeys!.Any(t=>t.Property=="clouds.coverage")&&savedComposition.Clouds&&savedComposition.Weather==1,"The saved project carries the atmosphere settings and keys");
  w.SwitchTo(store.Open(session.PathName,CineProjectStore.MaxTimeMs));await settle();
  require(w.SceneKeys.IsAnimated("clouds.coverage")&&w.SceneKeys.IsAnimated("rain.puddles")&&RenderSettings.Composition.Clouds&&RenderSettings.Composition.Weather==1&&Math.Abs(RenderSettings.CompositionAt((t0+t1)/2).CloudCoverage-midCoverage)<1e-9,"Reopening restores the atmosphere and its keys");
  w.SceneKeys.RemoveAll();w.SetCompositionForChecks(d);
  w.SeekTo(t0);Click("SceneTimeDay");
  var lightKey=Find<KeyToggle>(scene).Single(k=>k.Name=="Key_SkyLight");lightKey.ClickForChecks();
  var day=RenderSettings.CompositionAt(t0);
  w.SeekTo(t1);Find<Segmented>(scene).Single(s=>s.Name=="SceneLightSource").ClickForChecks(1);
  var moon=RenderSettings.CompositionAt(t1);var twilight=RenderSettings.CompositionAt((t0+t1)/2);
  require(day.Night==0&&moon.Night==1&&twilight.Night is >0 and <1&&moon.SunIntensity<twilight.SunIntensity&&twilight.SunIntensity<day.SunIntensity&&moon.SkyIntensity<twilight.SkyIntensity&&twilight.SkyIntensity<day.SkyIntensity&&RenderSettings.CompositionAt(t0)==day,
   "The Light diamond and Moon choice animate the sky, direct light and fill together while preserving the earlier day");
  w.SeekTo(t1+4000);Click("SceneTimeDay");
  require(RenderSettings.CompositionAt(t1+4000).Night==0&&RenderSettings.CompositionAt(t1)==moon,"A later Day preset adds an endpoint and preserves the moon key");
  require(w.SaveProject(),"The daylight transition saves");w.SwitchTo(store.Open(session.PathName,CineProjectStore.MaxTimeMs));
  require(RenderSettings.CompositionAt((t0+t1)/2).Night==twilight.Night&&RenderSettings.CompositionAt(t1).SunIntensity==moon.SunIntensity,"Reopening restores the lighting transition");
  w.SceneKeys.RemoveAll();w.SetCompositionForChecks(d);
  // ---- studio screenshots: each panel with its look in the viewport
  async Task Capture(string name,string what){await settle();await Task.Delay(400);var path=Path.Combine(shotsDir,name+".png");await DollyVerification.CaptureAsync(w,path);shots.Add(new JsonObject{["File"]=Path.GetRelativePath(root,path),["What"]=what});}
  foreach(var n in new[]{"SceneKeysSection","SceneSunSection","SceneFogSection"})if(Find<Expander>(scene).FirstOrDefault(e=>e.Name==n) is { } e)e.IsExpanded=false;
  async Task Pose(long t,double pitch){w.SelectTab(1);w.SeekTo(t);await settle();var p=w.Current!.Camera with{Pitch=pitch};w.SelectTab(0);w.SetFreePoseForChecks(p);w.SeekTo(t);}
  await Pose(190000,12);w.SetCompositionForChecks(d with{Clouds=true,CloudCoverage=.55,CloudShadows=.9});sky.IsExpanded=true;weather.IsExpanded=false;scene.SkyTabsForChecks.ClickForChecks(1);await Capture("ui-sky-clouds","Scene › Sky › Clouds with the cloud layer in the viewport");
  await Pose(470000,10);var moonPose=w.Current!.Camera;w.SetCompositionForChecks(AtmosphereModel.TimeOfDay(d,2) with{SunAzimuth=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(moonPose)-18),SunElevation=24});scene.SkyTabsForChecks.ClickForChecks(0);
  await Capture("ui-sky-night","Scene › Sky › Sun & Sky on Moon (Night look) with the moonlit map in the viewport");
  await Pose(710000,-14);w.SetCompositionForChecks(AtmosphereModel.WeatherLook(d,1));sky.IsExpanded=false;weather.IsExpanded=true;await Capture("ui-weather-rain","Scene › Weather on Rain with the wet street in the viewport");
  w.SetCompositionForChecks(d);stats["Panel"]=new JsonObject{["NightReadout"]=nightReadout,["StormReadout"]=stormReadout,["MidCoverage"]=Round(midCoverage)};
 }
}
