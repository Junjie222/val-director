using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// Scene › Sky (Sun & Sky | Clouds) and Scene › Weather (atmosphere pass). The controls:
// a light source and time-of-day looks, a cloud layer with
// coverage, height, wind and softness, and a weather card with intensity, wind, ground wetness, puddles, ripples, splashes and lightning.
// Editing any value turns its switch on (as the sun and fog fields do); every number is keyable through the row's key toggle.
sealed partial class SceneEnvironmentPanel
{
 Segmented skyTabs=null!;readonly StackPanel skyPage=new(),cloudPage=new();static int lastSkyTab;
 internal Segmented SkyTabsForChecks=>skyTabs;internal StackPanel SkyPageForChecks=>skyPage;internal StackPanel CloudPageForChecks=>cloudPage;
 // The custom light, opened at the recorded sun when it was off (night and the moon are the custom light).
 static CompositionSettings Custom(CompositionSettings s)=>s.CustomLighting?s:SceneKeyCatalog.OpenGate(s,SceneKeyCatalog.Get("sun.elevation"));
 static CompositionSettings ResetSkyAll(CompositionSettings s)=>AtmosphereModel.ResetClouds(AtmosphereModel.ResetSkyLight(s));
 static CompositionSettings ResetWorld(CompositionSettings s)=>ResetBlood(ResetColourWave(ResetFlowers(ResetDust(ResetShafts(SceneEnvironmentEdits.ResetFog(AtmosphereModel.ResetWeather(ResetSkyAll(SceneEnvironmentEdits.ResetSun(s)))))))));
 void ChangeSkyLight(Func<CompositionSettings,CompositionSettings> edit)=>ChangeAtmosphereGroup("SkyLight",edit);
 void ChangeAtmosphereGroup(string name,Func<CompositionSettings,CompositionSettings> edit)
 {
  if(updating)return;
  selected=0;
  if(!keys.ApplyGroup(name,edit))return;
  Refresh();
  SettingsChanged?.Invoke(this,EventArgs.Empty);
 }
 void ShowSkyTab(int i){lastSkyTab=i;skyTabs.Selected=i;skyPage.Visibility=i==0?Visibility.Visible:Visibility.Collapsed;cloudPage.Visibility=i==1?Visibility.Visible:Visibility.Collapsed;}
 void BuildSky()
 {
  var sky=Props.Section(this,"Sky",false,"SceneSkySection",()=>AtmosphereModel.SkyReadout(Shown()),()=>ChangeValues(ResetSkyAll,0),()=>{var s=Capture();return ResetSkyAll(s)!=s;});
  skyTabs=new Segmented("SceneSkyTabs");skyTabs.Add("Sun & Sky","Light source, time of day, sky light, stars and moon","SceneSkyTabSun");skyTabs.Add("Clouds","Cloud layer, drift and cloud shadows","SceneSkyTabClouds");
  skyTabs.SelectionChanged+=ShowSkyTab;Props.Row(sky,"Show",skyTabs);sky.Children.Add(skyPage);sky.Children.Add(cloudPage);
  // ---- Sun & Sky (sun or night light, time of day, stars)
  var light=new Segmented("SceneLightSource");light.Add("Sun","Daylight: the custom sun","SceneLightSun");light.Add("Moon","Night: a dim, cool moon with soft shadows, a night sky and the map lamps kept","SceneLightMoon");
  light.SelectionChanged+=i=>ChangeSkyLight(s=>AtmosphereModel.LightSource(s,i==1));
  Props.KeyRow(skyPage,"Light",light,keys.AddSkyLight(light),"To animate from day to night, key the daytime light here, move the playhead, then choose Moon or Night.");
  refresh.Add(s=>light.Selected=s.NightActive&&s.Night>=.5?1:0);
  var times=new Button[AtmosphereModel.Times.Length];for(var i=0;i<times.Length;i++){var k=i;times[i]=Props.Command(AtmosphereModel.Times[i],"SceneTime"+AtmosphereModel.Times[i].Replace(" ",""),()=>ChangeSkyLight(s=>AtmosphereModel.TimeOfDay(s,k)),k switch{0=>"High sun, neutral light",1=>"Low warm sun, glowing horizon, a few clouds",3=>"A dark, moody map under a daytime sky with the sun still up",_=>"Moon light, night sky and stars"});}
  Props.Buttons(skyPage,"Time of day",times);
  Field(skyPage,"Night","SceneNight",0,1,.01,2,"",s=>s.Night,(s,v)=>Custom(s) with{Night=v},0,"From day (0) to night (1): the sky darkens to a night sky with stars, and the bake keeps its lamps while its sky share follows Map bounce","sky.night");
  Field(skyPage,"Fill light","SceneSkyBrightness",0,4,.05,2,"",s=>s.SkyIntensity,(s,v)=>s with{CustomLighting=true,SkyIntensity=v},0,"Sky light reaching shaded areas","sky.fill");
  Field(skyPage,"Stars","SceneStars",0,1,.01,2,"",s=>s.Stars,(s,v)=>s with{Stars=v},0,"Star brightness in the night sky","sky.stars");
  Field(skyPage,"Moon size","SceneMoonSize",.5,8,.1,1,"°",s=>s.MoonSize,(s,v)=>s with{MoonSize=v},0,"Angular size of the moon disc (the real moon is 0.5°)","sky.moon-size");
  // ---- Clouds (coverage, cloud base, wind; cloud shadows on the world)
  var clouds=Props.ToggleKey(cloudPage,"Clouds","SceneClouds",b=>SwitchKey("clouds.on",b),on=>Change(s=>s with{Clouds=on},0),"A cloud layer over the map, drifting with the wind; its shadows move over the world");refresh.Add(s=>clouds.IsChecked=s.Clouds);
  Field(cloudPage,"Coverage","SceneCloudCoverage",0,1,.01,2,"",s=>s.CloudCoverage,(s,v)=>s with{Clouds=true,CloudCoverage=v},0,"Share of the sky the clouds cover","clouds.coverage");
  Field(cloudPage,"Height","SceneCloudBase",50,5000,10,0,"m",s=>s.CloudBaseM,(s,v)=>s with{Clouds=true,CloudBaseM=v},0,"World height of the cloud layer; higher clouds look smaller and their shadows move slower","clouds.base");
  Field(cloudPage,"Wind","SceneCloudWind",0,60,.5,1,"m/s",s=>s.CloudWindSpeed,(s,v)=>s with{Clouds=true,CloudWindSpeed=v},0,"How fast the clouds and their shadows drift (by replay time)","clouds.wind");
  Field(cloudPage,"Wind direction","SceneCloudWindDirection",-180,180,1,0,"°",s=>s.CloudWindDirection,(s,v)=>s with{Clouds=true,CloudWindDirection=v},0,"Compass direction the clouds drift toward (the sun's convention)","clouds.direction");
  Field(cloudPage,"Softness","SceneCloudSoftness",0,1,.01,2,"",s=>s.CloudSoftness,(s,v)=>s with{Clouds=true,CloudSoftness=v},0,"Crisp cloud edges (0) to soft, hazy ones (1)","clouds.softness");
  Field(cloudPage,"Shadows","SceneCloudShadows",0,1,.01,2,"",s=>s.CloudShadows,(s,v)=>s with{Clouds=true,CloudShadows=v},0,"How much sunlight a cloud blocks on the ground below it","clouds.shadows");
  ShowSkyTab(lastSkyTab);
 }
 void BuildWeather()
 {
  var on=new CheckBox{Name="SceneWeatherEnabled",Focusable=false,ToolTip="Weather on or off (the wet ground goes with it)",VerticalAlignment=VerticalAlignment.Center};
  var body=Props.Section(this,"Weather",false,"SceneWeatherSection",()=>AtmosphereModel.WeatherReadout(Shown()),()=>ChangeValues(AtmosphereModel.ResetWeather,0),()=>{var s=Capture();return AtmosphereModel.ResetWeather(s)!=s;},on);
  on.Checked+=(s,e)=>Change(v=>v with{Weather=1},0);on.Unchecked+=(s,e)=>Change(v=>v with{Weather=0},0);refresh.Add(s=>on.IsChecked=s.Weather==1);
  var type=new Segmented("SceneWeatherType");type.Add("Off","No precipitation, dry ground","SceneWeatherOff");type.Add("Rain","Rain streaks, splashes and a wet map with puddles","SceneWeatherRain");
  type.SelectionChanged+=i=>Change(v=>v with{Weather=i},0);Props.KeyRow(body,"Weather",type,keys.Add("weather.on",type,_=>{}),"The precipitation and the ground it leaves");refresh.Add(s=>type.Selected=s.Weather);
  var looks=new Button[AtmosphereModel.WeatherLooks.Length];for(var i=0;i<looks.Length;i++){var k=i;looks[i]=Props.Command(AtmosphereModel.WeatherLooks[i],"SceneWeather"+AtmosphereModel.WeatherLooks[i],()=>ChangeAtmosphereGroup("WeatherLook",s=>AtmosphereModel.WeatherLook(s,k)),k switch{0=>"Light rain, damp ground, a few puddles",1=>"Steady rain, wet ground and puddles",_=>"Heavy wind-driven rain, standing water and lightning"});}
  var presets=new ButtonStrip(looks);
  Props.KeyRow(body,"Preset",presets,keys.AddGroup("WeatherLook","Weather look",presets,
   ["weather.on","rain.intensity","rain.wind","rain.wetness","rain.puddles","rain.ripples","rain.splashes","weather.lightning-on","rain.lightning-interval","rain.lightning","clouds.on","clouds.coverage"]));
  CompositionSettings Rain(CompositionSettings s)=>s with{Weather=1};
  Field(body,"Intensity","SceneRainIntensity",0,1,.01,2,"",s=>s.RainIntensity,(s,v)=>Rain(s) with{RainIntensity=v},0,"How hard it rains: drop count, streaks, ripples and splashes","rain.intensity");
  Field(body,"Wind","SceneRainWind",0,20,.1,1,"m/s",s=>s.RainWind,(s,v)=>Rain(s) with{RainWind=v},0,"Wind slanting the rain","rain.wind");
  Field(body,"Wind direction","SceneRainWindDirection",-180,180,1,0,"°",s=>s.RainWindDirection,(s,v)=>Rain(s) with{RainWindDirection=v},0,"Compass direction the rain is blown toward","rain.direction");
  Field(body,"Wetness","SceneWetness",0,1,.01,2,"",s=>s.Wetness,(s,v)=>Rain(s) with{Wetness=v},0,"Water film on surfaces open to the sky: darker, smoother and more reflective (dry under cover)","rain.wetness");
  Field(body,"Puddles","ScenePuddles",0,1,.01,2,"",s=>s.Puddles,(s,v)=>Rain(s) with{Puddles=v},0,"Standing water on flat open ground, with reflections","rain.puddles");
  Field(body,"Ripples","SceneRipples",0,2,.01,2,"",s=>s.Ripples,(s,v)=>Rain(s) with{Ripples=v},0,"Rain-drop rings on standing water","rain.ripples");
  Field(body,"Splashes","SceneSplashes",0,1,.01,2,"",s=>s.Splashes,(s,v)=>Rain(s) with{Splashes=v},0,"Drops bursting on the ground around the camera","rain.splashes");
  var lens=Props.ToggleKey(body,"Rain on lens","SceneRainLens",b=>SwitchKey("weather.lens-on",b),v=>Change(s=>s with{RainLens=v,Weather=v?1:s.Weather},0),"Drops land on the camera lens, refract the picture behind them, then bead, fade or run down. Heavier rain lands more; when the rain stops they dry out");refresh.Add(s=>lens.IsChecked=s.RainLens);
  Field(body,"Amount","SceneRainLensAmount",0,1,.01,2,"",s=>s.RainLensAmount,(s,v)=>Rain(s) with{RainLens=true,RainLensAmount=v},0,"How many drops reach the lens (multiplied by the rain intensity)","rain.lens-amount");
  Field(body,"Drop size","SceneRainLensDropSize",.25,3,.05,2,"×",s=>s.RainLensDropSize,(s,v)=>Rain(s) with{RainLens=true,RainLensDropSize=v},0,"Size of the drops on the lens; bigger drops run down more often","rain.lens-size");
  var bolt=Props.ToggleKey(body,"Lightning","SceneLightning",b=>SwitchKey("weather.lightning-on",b),v=>Change(s=>s with{Lightning=v,Weather=v?1:s.Weather},0),"Seeded lightning flashes that light the sky, the clouds and open ground");refresh.Add(s=>bolt.IsChecked=s.Lightning);
  Field(body,"Strength","SceneLightningStrength",0,4,.05,2,"",s=>s.LightningStrength,(s,v)=>Rain(s) with{Lightning=true,LightningStrength=v},0,"Brightness of each flash","rain.lightning");
  Field(body,"Interval","SceneLightningInterval",2,60,.5,1,"s",s=>s.LightningInterval,(s,v)=>Rain(s) with{Lightning=true,LightningInterval=v},0,"Average time between strikes","rain.lightning-interval");
  var cue=Props.Choice("SceneLightningCue",StormCues.Names,i=>Change(s=>Rain(s) with{Lightning=true,LightningCue=i},0));Props.KeyRow(body,"Cued by",cue,keys.Add("rain.lightning-cue",cue,_=>{}),"Timer strikes on the interval; the others strike on the replay's recorded kills");refresh.Add(s=>cue.SelectedIndex=s.LightningCue);
  Field(body,"Seed","SceneLightningSeed",0,99999,1,0,"",s=>s.LightningSeed,(s,v)=>Rain(s) with{Lightning=true,LightningSeed=(int)Math.Round(v)},0,"Changes when and where the strikes happen; the same seed always gives the same storm","rain.lightning-seed");
 }
}
