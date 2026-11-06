using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ValorantMvm;

// Scene edits deliberately share the existing persisted fields. Colour grading and the viewport-look
// switch never own these values. Sun is directional; fog is a world-height layer, not a placed prop.
static class SceneEnvironmentEdits
{
 internal static CompositionSettings PreserveEnvironment(CompositionSettings source,CompositionSettings target)=>(target with
 {
  CustomLighting=source.CustomLighting,SunAzimuth=source.SunAzimuth,SunElevation=source.SunElevation,SunIntensity=source.SunIntensity,
  SkyIntensity=source.SkyIntensity,SunWarmth=source.SunWarmth,SunAngularSize=source.SunAngularSize,
  CustomFog=source.CustomFog,FogEnabled=source.FogEnabled,FogDensity=source.FogDensity,FogHeightCm=source.FogHeightCm,
  FogHeightFalloff=source.FogHeightFalloff,FogStartCm=source.FogStartCm,FogRed=source.FogRed,FogGreen=source.FogGreen,FogBlue=source.FogBlue,BakedBounce=source.BakedBounce,
  ShaftAmount=source.ShaftAmount,ShaftScatter=source.ShaftScatter,ShaftRangeM=source.ShaftRangeM,DustAmount=source.DustAmount,DustSizeMm=source.DustSizeMm,DustRangeM=source.DustRangeM,DustBrightness=source.DustBrightness,DustMotion=source.DustMotion,DustSpeed=source.DustSpeed,DustDirection=source.DustDirection
 }).WithAtmosphereOf(source);
 internal static double CameraAzimuth(CameraPose camera)=>CameraMath.Wrap(90-camera.Yaw);
 internal static CompositionSettings PlaceSun(CompositionSettings s,CameraPose camera,double relativeYaw=0,double? elevation=null)=>s with
 {CustomLighting=true,SunAzimuth=CameraMath.Wrap(CameraAzimuth(camera)-relativeYaw),SunElevation=Math.Clamp(elevation??camera.Pitch,-10,90)};
 internal static CompositionSettings SunPreset(CompositionSettings s,CameraPose camera,int preset)=>PlaceSun(s,camera,-45,preset switch{0=>18,2=>8,_=>55}) with
 {SunIntensity=preset switch{0=>1.2,2=>1.5,_=>1.4},SkyIntensity=preset==2?.65:1,SunWarmth=preset switch{0=>.45,2=>.85,_=>0},SunAngularSize=preset==1?.5357:2};
 internal static CompositionSettings FogPreset(CompositionSettings s,int preset)=>s with
 {CustomFog=true,FogEnabled=preset!=3,FogDensity=preset switch{0=>.35,1=>1.2,2=>2.5,_=>s.FogDensity},FogHeightFalloff=1,FogStartCm=preset==0?700:0,FogRed=.62,FogGreen=.72,FogBlue=.8};
 internal static CompositionSettings ResetSun(CompositionSettings s)=>(PreserveEnvironment(new CompositionSettings(),s) with
 {CustomFog=s.CustomFog,FogEnabled=s.FogEnabled,FogDensity=s.FogDensity,FogHeightCm=s.FogHeightCm,FogHeightFalloff=s.FogHeightFalloff,FogStartCm=s.FogStartCm,FogRed=s.FogRed,FogGreen=s.FogGreen,FogBlue=s.FogBlue,ShaftAmount=s.ShaftAmount,ShaftScatter=s.ShaftScatter,ShaftRangeM=s.ShaftRangeM,DustAmount=s.DustAmount,DustSizeMm=s.DustSizeMm,DustRangeM=s.DustRangeM,DustBrightness=s.DustBrightness,DustMotion=s.DustMotion,DustSpeed=s.DustSpeed,DustDirection=s.DustDirection}).WithAtmosphereOf(s) with{Night=0};
 internal static CompositionSettings ResetFog(CompositionSettings s)=>(PreserveEnvironment(new CompositionSettings(),s) with
 {CustomLighting=s.CustomLighting,SunAzimuth=s.SunAzimuth,SunElevation=s.SunElevation,SunIntensity=s.SunIntensity,SkyIntensity=s.SkyIntensity,SunWarmth=s.SunWarmth,SunAngularSize=s.SunAngularSize,BakedBounce=s.BakedBounce,ShaftAmount=s.ShaftAmount,ShaftScatter=s.ShaftScatter,ShaftRangeM=s.ShaftRangeM,DustAmount=s.DustAmount,DustSizeMm=s.DustSizeMm,DustRangeM=s.DustRangeM,DustBrightness=s.DustBrightness,DustMotion=s.DustMotion,DustSpeed=s.DustSpeed,DustDirection=s.DustDirection}).WithAtmosphereOf(s);
 internal static CompositionSettings FogAtCamera(CompositionSettings s,CameraPose camera)=>s with{CustomFog=true,FogEnabled=true,FogHeightCm=Math.Clamp(camera.Z,-100000,100000)};
}

sealed partial class SceneEnvironmentPanel : StackPanel
{
 readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> set;readonly Func<CameraPose> camera;
 readonly List<Action<CompositionSettings>> refresh=[];readonly List<ValueField> fields=[];readonly SunPlacementMap sky;readonly TextBlock position,keyStatus;
 readonly Expander sunSection,fogSection;readonly SceneKeyRows keys;bool updating;int selected;
 public event EventHandler? SettingsChanged;public event Action<string>? Message;
 internal event Action<CompositionSettings,CompositionSettings>? PresetApplied;
 readonly PresetBar presets;internal PresetBar Presets=>presets;
 internal Func<string,string,string?> PresetPrompt {get;set;}=(title,value)=>null;internal Func<string,bool> PresetConfirm {get;set;}=_=>true;
 static readonly CompositionSettings Defaults=new();
 internal static CompositionSettings ResetSky(CompositionSettings s)=>s with{SkyIntensity=Defaults.SkyIntensity};
 internal static CompositionSettings ResetShafts(CompositionSettings s)=>s with{ShaftAmount=Defaults.ShaftAmount,ShaftScatter=Defaults.ShaftScatter,ShaftRangeM=Defaults.ShaftRangeM};
 // Keeps the on/off state; everything else returns to its default.
 internal static CompositionSettings ResetFlowers(CompositionSettings s){var d=new CompositionSettings();return s with{FlowerSpecies=d.FlowerSpecies,FlowerReachM=d.FlowerReachM,FlowerGrowSpeed=d.FlowerGrowSpeed,FlowerDensity=d.FlowerDensity,FlowerSize=d.FlowerSize,FlowerHoldS=d.FlowerHoldS,FlowerClimbWalls=d.FlowerClimbWalls,FlowerSeed=d.FlowerSeed};}
 internal static CompositionSettings ResetColourWave(CompositionSettings s){var d=new CompositionSettings();return s with{ColourWaveMode=d.ColourWaveMode,ColourWaveRest=d.ColourWaveRest,ColourWaveSpeed=d.ColourWaveSpeed,ColourWaveReachM=d.ColourWaveReachM,ColourWaveSoftnessM=d.ColourWaveSoftnessM,ColourWaveHoldS=d.ColourWaveHoldS,ColourWaveGlow=d.ColourWaveGlow};}
 internal static CompositionSettings ResetBlood(CompositionSettings s){var d=new CompositionSettings();return s with{BloodAmount=d.BloodAmount,BloodHoldS=d.BloodHoldS};}
 internal static CompositionSettings ResetMoments(CompositionSettings s)=>ResetBlood(ResetColourWave(ResetFlowers(s)));
 internal static CompositionSettings ResetDust(CompositionSettings s)=>s with{DustMotion=0,DustSpeed=40,DustDirection=0,DustAmount=Defaults.DustAmount,DustSizeMm=Defaults.DustSizeMm,DustRangeM=Defaults.DustRangeM,DustBrightness=Defaults.DustBrightness};
 static string N(double v,string format)=>v.ToString(format,CultureInfo.InvariantCulture);
 // Section readouts show the values at the playhead (scene keys applied).
 CompositionSettings Shown()=>keys.Shown();
 internal CompositionSettings Capture()=>get() with{};
 internal int SelectedElement=>selected;
 internal SceneKeyRows Keys=>keys;
 internal SceneEnvironmentPanel(Func<CameraPose> camera,Func<CompositionSettings>? get=null,Action<CompositionSettings>? set=null)
 {
  if((get is null)!=(set is null))throw new ArgumentException("Scene editing needs both a reader and writer.");this.get=get??(()=>RenderSettings.CaptureComposition());this.set=set??(s=>RenderSettings.Composition=s);this.camera=camera;
  Name="SceneEnvironment";Margin=new(0,0,0,8);keys=new(this.get,this.set);keys.Edited+=()=>{Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);};
  var top=new StackPanel{Margin=new(0,6,8,4)};presets=new PresetBar(PresetKind.Scene,"ScenePreset",Capture,ApplyPresetValues,(t,v)=>PresetPrompt(t,v),m=>PresetConfirm(m));presets.Message+=m=>Message?.Invoke(m);Props.Row(top,"Preset",presets,"Load an environment or save your own: sun, sky, fog, air and weather. Existing animation keys stay in place.");Children.Add(top);
  // ---- Scene keys. Every row's ◇ animates that property; the timeline shows the keys.
  var animation=Props.Section(this,"Scene keys",true,"SceneKeysSection",()=>keys.Summary());
  keyStatus=Props.Label("",true,11);keyStatus.Name="SceneKeysStatus";Props.Row(animation,"Animated",keyStatus);
  Props.Buttons(animation,Props.Command("Key all","SceneKeysKeyAll",()=>{if(!keys.KeyAll())NoteNothingAnimated();},"Key every animated Scene and Look property at the playhead"),Props.Command("Remove all","SceneKeysRemoveAll",RemoveAllKeys,"Stop animating every property (undo restores them)"));
  var looks=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};foreach(var look in SceneKeyCatalog.Looks){var name=look;var b=Props.Command(name,"SceneKeysLook"+name,()=>keys.KeyLook(name),$"Key a {name.ToLowerInvariant()} look at the playhead: sun, sky, fog, exposure and saturation");b.Margin=new(0,0,3,0);b.Padding=new(0,3,0,3);b.FontSize=11;looks.Children.Add(b);}
  Props.Row(animation,"Time of day",looks,"Key a time-of-day look at the playhead. The keys are ordinary keys: retime or edit them afterwards.");
  // ---- Sun
  var sun=Props.Section(this,"Sun",true,"SceneSunSection",()=>{var s=Shown();return !s.CustomLighting?"Map sun":N(s.SunElevation,"0.#")+"° high · intensity "+N(s.SunIntensity,"0.00");},()=>ChangeValues(SceneEnvironmentEdits.ResetSun,0),()=>{var s=Capture();return SceneEnvironmentEdits.ResetSun(s)!=s;});sunSection=(Expander)Children[^1];
  var useSun=Props.Toggle(sun,"Custom sun direction","SceneSunEnabled",on=>Change(v=>v with{CustomLighting=on},0),"Move the sun. The map's baked bounce light, sky and lamps are kept (see Map bounce).");refresh.Add(s=>useSun.IsChecked=s.CustomLighting);
  sky=new SunPlacementMap{Name="SceneSunSky",Height=104,ToolTip="Drag to place the sun around your current view; up is higher. Arrow keys move 5°, Shift 1°."};Props.KeyRow(sun,"Direction",sky,keys.Add("sun.azimuth",sky,m=>sky.KeyState=m));sky.Placed+=(azimuth,elevation)=>Change(v=>v with{CustomLighting=true,SunAzimuth=azimuth,SunElevation=elevation},0,sky.Gesture);sky.DragCancelled+=CancelGesture;
  position=Props.Note("");sun.Children.Add(position);
  Props.Buttons(sun,Props.Command("Left","SceneSunFromLeft",()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera(),-70,Math.Max(15,v.SunElevation)),0),"Sun from your left"),Props.Command("Front","SceneSunFromFront",()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera(),0,Math.Max(15,v.SunElevation)),0),"Sun ahead of the camera (backlight)"),Props.Command("Right","SceneSunFromRight",()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera(),70,Math.Max(15,v.SunElevation)),0),"Sun from your right"),Props.Command("Aim","SceneSunFromCamera",()=>Change(v=>SceneEnvironmentEdits.PlaceSun(v,camera()),0),"Put the sun exactly where the camera looks"));
  Props.Buttons(sun,Props.Command("Morning","SceneSunPreset0",()=>Change(v=>SceneEnvironmentEdits.SunPreset(v,camera(),0),0)),Props.Command("Daylight","SceneSunPreset1",()=>Change(v=>SceneEnvironmentEdits.SunPreset(v,camera(),1),0)),Props.Command("Sunset","SceneSunPreset2",()=>Change(v=>SceneEnvironmentEdits.SunPreset(v,camera(),2),0)));
  Field(sun,"Elevation","SceneSunElevation",-10,90,1,0,"°",s=>s.SunElevation,(s,v)=>s with{CustomLighting=true,SunElevation=v},0,"Degrees above the horizon","sun.elevation");
  Field(sun,"Intensity","SceneSunBrightness",0,8,.05,2,"",s=>s.SunIntensity,(s,v)=>s with{CustomLighting=true,SunIntensity=v},0,"Direct sunlight; 1 = the map's own sun","sun.intensity");
  Field(sun,"Warmth","SceneSunWarmth",-1,1,.05,2,"",s=>s.SunWarmth,(s,v)=>s with{CustomLighting=true,SunWarmth=v},0,"Cool blue ↔ warm gold","sun.warmth");
  Field(sun,"Softness","SceneSunSoftness",.1,10,.1,1,"°",s=>s.SunAngularSize,(s,v)=>s with{CustomLighting=true,SunAngularSize=v},0,"Sun size: larger gives softer shadows (path traced)","sun.softness");
  Field(sun,"Map bounce","SceneSunBakedBounce",0,1,.05,2,"",s=>s.BakedBounce,(s,v)=>s with{CustomLighting=true,BakedBounce=v},0,"How much of the map's baked indirect light, sky and lamps stays with your sun. 1 keeps the original shading.","sun.bounce");
  Props.Buttons(sun,Props.Command("Reset sun","SceneSunReset",()=>ChangeValues(SceneEnvironmentEdits.ResetSun,0),"Back to the recorded map sun"));
  // ---- Sky
  BuildSky();BuildWeather();
  // ---- Fog
  var useFog=new CheckBox{Name="SceneFogEnabled",Focusable=false,ToolTip="Enable fog. Off removes the map fog too."};
  useFog.Checked+=(s,e)=>Change(v=>v with{CustomFog=true,FogEnabled=true},1);useFog.Unchecked+=(s,e)=>Change(v=>v with{CustomFog=true,FogEnabled=false},1);
  var fog=Props.Section(this,"Fog",true,"SceneFogSection",()=>{var s=Shown();return !s.CustomFog?"Map fog":!s.FogEnabled?"Off":"density "+N(s.FogDensity,"0.00")+$" · #{(int)Math.Round(s.FogRed*255):X2}{(int)Math.Round(s.FogGreen*255):X2}{(int)Math.Round(s.FogBlue*255):X2}";},()=>ChangeValues(SceneEnvironmentEdits.ResetFog,1),()=>{var s=Capture();return SceneEnvironmentEdits.ResetFog(s)!=s;},useFog);fogSection=(Expander)Children[^1];
  refresh.Add(s=>useFog.IsChecked=!s.CustomFog||s.FogEnabled);
  Props.Buttons(fog,Props.Command("Haze","SceneFogPreset0",()=>Change(v=>SceneEnvironmentEdits.FogPreset(v,0),1)),Props.Command("Mist","SceneFogPreset1",()=>Change(v=>SceneEnvironmentEdits.FogPreset(v,1),1)),Props.Command("Heavy","SceneFogPreset2",()=>Change(v=>SceneEnvironmentEdits.FogPreset(v,2),1)),Props.Command("Clear","SceneFogPreset3",()=>Change(v=>SceneEnvironmentEdits.FogPreset(v,3),1)));
  (string,Color)[] palette=[("Pearl",Color.FromRgb(184,193,195)),("Blue",Color.FromRgb(138,176,207)),("Warm",Color.FromRgb(218,191,150)),("White",Color.FromRgb(226,230,229)),("Teal",Color.FromRgb(124,180,181)),("Violet",Color.FromRgb(164,156,192))];
  var colour=new ColorField("SceneFogColour",palette);Props.KeyRow(fog,"Colour",colour,keys.Add("fog.colour",colour,m=>colour.KeyState=m),"Fog colour: pick any colour or type a hex value");colour.ColorChanged+=c=>Change(s=>s with{CustomFog=true,FogEnabled=true,FogRed=c.R/255d,FogGreen=c.G/255d,FogBlue=c.B/255d},1,colour.Gesture);colour.DragCancelled+=CancelGesture;
  refresh.Add(s=>colour.SetValue(Color.FromRgb((byte)Math.Round(s.FogRed*255),(byte)Math.Round(s.FogGreen*255),(byte)Math.Round(s.FogBlue*255))));
  Field(fog,"Density","SceneFogAmount",0,5,.05,2,"",s=>s.FogDensity,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogDensity=v},1,"Thickness relative to the map fog","fog.density");
  Field(fog,"Start","SceneFogStart",0,1000,.1,1,"m",s=>s.FogStartCm/100,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogStartCm=v*100},1,"Clear distance in front of the camera. Drag in 0.1 m steps; click to type up to 1000 m.","fog.start").DragUnitsPerPixel=.1;
  Field(fog,"Height","SceneFogHeight",-1000,1000,.5,1,"m",s=>s.FogHeightCm/100,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogHeightCm=v*100},1,"World height of the fog layer","fog.height");
  Field(fog,"Falloff","SceneFogFalloff",0,4,.05,2,"",s=>s.FogHeightFalloff,(s,v)=>s with{CustomFog=true,FogEnabled=true,FogHeightFalloff=v},1,"Higher keeps fog close to its layer","fog.falloff");
  Props.Buttons(fog,Props.Command("Layer at camera","SceneFogAtCamera",()=>Change(v=>SceneEnvironmentEdits.FogAtCamera(v,camera()),1),"Move the fog layer to the camera's height"),Props.Command("Reset fog","SceneFogReset",()=>ChangeValues(SceneEnvironmentEdits.ResetFog,1),"Back to the map's own fog"));
  // ---- Air: quick depth-based Lit preview and sampled final tracing.
  var shafts=Props.Section(this,"Light shafts",false,"SceneShaftSection",()=>{var s=Shown();return s.ShaftAmount==0?"Off":N(s.ShaftAmount,"0.0")+"× · "+N(s.ShaftRangeM,"0")+" m";},()=>ChangeValues(ResetShafts,2),()=>{var s=Capture();return ResetShafts(s)!=s;});
  Field(shafts,"Amount","SceneShaftAmount",0,20,.1,1,"×",s=>s.ShaftAmount,(s,v)=>s with{ShaftAmount=v},2,"Sunbeams through the air. Fast approximation in Lit; sampled lighting in Rendered and traced renders.","shafts.amount");
  Field(shafts,"Scattering","SceneShaftScatter",0,.95,.01,2,"",s=>s.ShaftScatter,(s,v)=>s with{ShaftScatter=v},2,"Higher = beams glow brighter when looking toward the sun","shafts.scatter");
  Field(shafts,"Range","SceneShaftRange",5,300,1,0,"m",s=>s.ShaftRangeM,(s,v)=>s with{ShaftRangeM=v},2,"Distance from the camera that scatters light","shafts.range");
  var dust=Props.Section(this,"Dust",false,"SceneDustSection",()=>{var s=Shown();return s.DustAmount==0?"Off":N(s.DustAmount,"0.00")+" · "+N(s.DustSizeMm,"0.0")+" mm";},()=>ChangeValues(ResetDust,2),()=>{var s=Capture();return ResetDust(s)!=s;});
  Field(dust,"Amount","SceneDustAmount",0,5,.05,2,"",s=>s.DustAmount,(s,v)=>s with{DustAmount=v},2,"Floating dust specks lit by the sun. 0 = off. Fast approximation in Lit; sampled particles in Rendered and traced renders.","dust.amount");
  Field(dust,"Size","SceneDustSize",.2,10,.1,1,"mm",s=>s.DustSizeMm,(s,v)=>s with{DustSizeMm=v},2,"Speck diameter","dust.size");
  Field(dust,"Brightness","SceneDustBrightness",0,40,.5,1,"",s=>s.DustBrightness,(s,v)=>s with{DustBrightness=v},2,"How strongly sunlit specks glint","dust.brightness");
  var dustMotion=Props.Choice("SceneDustMotion",CompositionSettings.DustMotions,i=>Change(v=>v with{DustMotion=i},2));Props.KeyRow(dust,"Motion",dustMotion,null,"How the specks move: a gentle float, wind, rising, falling or a faster swirl");refresh.Add(s=>dustMotion.SelectedIndex=s.DustMotion);
  Field(dust,"Speed","SceneDustSpeed",0,500,1,0,"cm/s",s=>s.DustSpeed,(s,v)=>s with{DustSpeed=v},2,"How fast the specks move in Wind, Rise, Fall and Swirl",null);
  Field(dust,"Direction","SceneDustDirection",-180,180,1,0,"°",s=>s.DustDirection,(s,v)=>s with{DustDirection=v},2,"Which way the wind carries the specks",null);
  Field(dust,"Range","SceneDustRange",1,40,.5,1,"m",s=>s.DustRangeM,(s,v)=>s with{DustRangeM=v},2,"Specks are placed up to this far from the camera","dust.range");
  Props.Buttons(dust,Props.Command("Sunbeams","SceneVolumePreset",()=>Change(v=>v with{ShaftAmount=3,ShaftScatter=.8,ShaftRangeM=60,DustAmount=1.5,DustSizeMm=1.2,DustBrightness=8,DustRangeM=8},2),"Strong light shafts with visible dust"),Props.Command("Clear air","SceneVolumeClear",()=>Change(v=>v with{ShaftAmount=1,ShaftScatter=.6,ShaftRangeM=80,DustAmount=0},2),"Default shafts, no dust"));
  // ---- Moment effects: authored art grown from recorded moments (FlowerBloom.cs). Placement on bodies and surfaces is inferred.
  var useFlowers=new CheckBox{Name="SceneFlowersEnabled",Focusable=false,ToolTip="Grow flowers from every death"};
  useFlowers.Checked+=(s,e)=>Change(v=>v with{Flowers=true},2);useFlowers.Unchecked+=(s,e)=>Change(v=>v with{Flowers=false},2);
  var flowers=Props.Section(this,"Moment effects",false,"SceneMomentSection",()=>{var s=Shown();return !s.Flowers&&!s.ColourWave&&!s.Blood?"Off":string.Join(" · ",new[]{s.Flowers?"Flower bloom":null,s.ColourWave?"Colour wave":null,s.Blood?"Blood":null}.OfType<string>());},()=>ChangeValues(ResetMoments,2),()=>{var s=Capture();return ResetMoments(s)!=s;},useFlowers);
  refresh.Add(s=>useFlowers.IsChecked=s.Flowers);
  var species=Props.Choice("SceneFlowerSpecies",FlowerBloom.SpeciesNames,i=>Change(v=>v with{FlowerSpecies=i},2));Props.KeyRow(flowers,"Flowers",species,null,"Mixed blends daisies, poppies, lilies and cosmos");refresh.Add(s=>species.SelectedIndex=s.FlowerSpecies);
  Field(flowers,"Reach","SceneFlowerReach",.3,8,.1,1,"m",s=>s.FlowerReachM,(s,v)=>s with{FlowerReachM=v},2,"How far the flowers spread from the body",null);
  Field(flowers,"Grow speed","SceneFlowerGrowSpeed",.1,5,.05,2,"m/s",s=>s.FlowerGrowSpeed,(s,v)=>s with{FlowerGrowSpeed=v},2,"How fast the growing edge moves across the floor and up walls",null);
  Field(flowers,"Density","SceneFlowerDensity",0,1,.05,2,"",s=>s.FlowerDensity,(s,v)=>s with{FlowerDensity=v},2,"Share of flowers kept",null);
  Field(flowers,"Size","SceneFlowerSize",.3,3,.05,2,"×",s=>s.FlowerSize,(s,v)=>s with{FlowerSize=v},2,"Flower size",null);
  Field(flowers,"Hold","SceneFlowerHold",0,600,1,0,"s",s=>s.FlowerHoldS,(s,v)=>s with{FlowerHoldS=v},2,"How long the flowers stay before they wither",null);
  var climb=Props.Toggle(flowers,"Climb walls","SceneFlowerClimb",on=>Change(v=>v with{FlowerClimbWalls=on},2),"Let the flowers grow up nearby walls");refresh.Add(s=>climb.IsChecked=s.FlowerClimbWalls);
  Field(flowers,"Seed","SceneFlowerSeed",0,99999,1,0,"",s=>s.FlowerSeed,(s,v)=>s with{FlowerSeed=(int)Math.Round(v)},2,"Changes the pattern",null);
  var wave=Props.Toggle(flowers,"Colour wave","SceneColourWave",on=>Change(v=>v with{ColourWave=on},2),"On each kill the picture drains to grey and colour spreads back from the body");refresh.Add(s=>wave.IsChecked=s.ColourWave);
  var waveMode=Props.Choice("SceneColourWaveMode",ColourWaves.Modes,i=>Change(v=>v with{ColourWaveMode=i},2));Props.KeyRow(flowers,"Wave",waveMode,null,"Colour returns from the body, or grey spreads out from it and recedes");refresh.Add(s=>waveMode.SelectedIndex=s.ColourWaveMode);
  Field(flowers,"Rest saturation","SceneColourWaveRest",0,1,.05,2,"",s=>s.ColourWaveRest,(s,v)=>s with{ColourWaveRest=v},2,"How much colour the grey part keeps",null);
  Field(flowers,"Wave speed","SceneColourWaveSpeed",.5,60,.5,1,"m/s",s=>s.ColourWaveSpeed,(s,v)=>s with{ColourWaveSpeed=v},2,"How fast the wave front travels",null);
  Field(flowers,"Wave reach","SceneColourWaveReach",1,200,1,0,"m",s=>s.ColourWaveReachM,(s,v)=>s with{ColourWaveReachM=v},2,"How far the wave travels (straight-line, so it passes through walls)",null);
  Field(flowers,"Edge softness","SceneColourWaveSoftness",.1,20,.1,1,"m",s=>s.ColourWaveSoftnessM,(s,v)=>s with{ColourWaveSoftnessM=v},2,"Width of the wave front",null);
  Field(flowers,"Edge glow","SceneColourWaveGlow",0,4,.05,2,"",s=>s.ColourWaveGlow,(s,v)=>s with{ColourWaveGlow=v},2,"Warm light along the wave front",null);
  var bloodOn=Props.Toggle(flowers,"Blood","SceneBlood",on=>Change(v=>v with{Blood=on},2),"A pool spreads under each fallen body and splatter lands on the wall behind the victim");refresh.Add(s=>bloodOn.IsChecked=s.Blood);
  Field(flowers,"Blood amount","SceneBloodAmount",.2,3,.05,2,"×",s=>s.BloodAmount,(s,v)=>s with{BloodAmount=v},2,"Size of the pool and the splatter",null);
  Field(flowers,"Blood hold","SceneBloodHold",0,600,1,0,"s",s=>s.BloodHoldS,(s,v)=>s with{BloodHoldS=v},2,"How long the blood stays before it fades",null);
  Field(flowers,"Wave hold","SceneColourWaveHold",0,600,1,0,"s",s=>s.ColourWaveHoldS,(s,v)=>s with{ColourWaveHoldS=v},2,"How long the wave holds at full reach before the picture returns to normal",null);
  Refresh();
 }
 ValueField Field(Panel parent,string label,string name,double min,double max,double step,int decimals,string unit,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,int element,string tip,string? key)
 {var f=new ValueField(name,min,max,step,decimals,unit);Props.KeyRow(parent,label,f,key is null?null:keys.Add(key,f,m=>f.KeyState=m),tip);fields.Add(f);f.ValueChanged+=v=>Change(s=>edit(s,v),element,f.DragGesture);f.DragCancelled+=CancelGesture;refresh.Add(s=>f.SetValue(read(s)));return f;}
 internal ValueField FieldForChecks(string name)=>fields.First(f=>f.Name==name);
 // 0 = sun, 1 = fog: opens that section (other sections keep their state).
 internal void SelectElement(int index){selected=index==1?1:0;var section=selected==0?sunSection:fogSection;section.IsExpanded=true;section.BringIntoView();}
 internal void Refresh(){updating=true;try{var s=keys.Shown();foreach(var action in refresh)action(s);keys.Refresh();keyStatus.Text=keys.Summary();RefreshCamera();presets.Refresh();Props.RefreshHeaders(this);}finally{updating=false;}}
 // A project boundary discards the previous project's typed drafts.
 internal void RestoreProjectSettings(){foreach(var f in fields)f.Cancel();presets.ForgetActive();Refresh();}
 internal void RefreshCamera(){var s=keys.Shown();sky.Update(s,camera());var relative=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera())-s.SunAzimuth);position.Text=(s.CustomLighting?"":"Recorded map sun in use · ")+$"{s.SunElevation:0.#}° high, {(Math.Abs(relative)<15?"ahead":Math.Abs(relative)>165?"behind":relative<0?"to your left":"to your right")}";}
 internal bool CommitPendingEdits(){var valid=true;foreach(var f in fields)if(!f.CommitPending()){valid=false;SelectElement(fogSection.IsAncestorOf(f)?1:0);}return valid;}
 void Change(Func<CompositionSettings,CompositionSettings> edit,int element,object? gesture=null){if(updating)return;selected=element;if(!keys.Apply(edit,gesture))return;Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 void ChangeValues(Func<CompositionSettings,CompositionSettings> edit,int element){if(updating)return;selected=element;if(!keys.ApplyToValues(edit))return;Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 void ApplyPresetValues(CompositionSettings value){var before=Capture();ChangeValues(_=>value,0);var after=Capture();if(after!=before)PresetApplied?.Invoke(before,after);}
 // A cancelled drag puts back the Scene values and scene keys from before it (SceneKeyRows.CancelGesture), then redraws the field.
 void CancelGesture(object token){keys.CancelGesture(token);Refresh();}
 void NoteNothingAnimated(){keyStatus.Text="Nothing animated yet: click ◇ beside a property first";}
 void RemoveAllKeys()
 {
  if(keys.Binding is not { } b||b.Editor.Tracks.Count==0)return;
  if(!NativePlacement.Offscreen&&MessageBox.Show(Window.GetWindow(this),$"Stop animating every Scene and Look property? This removes {b.Editor.KeyCount} keys. Edit › Undo restores them.","Remove all scene keys",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
  b.Editor.RemoveAll();Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);
 }
}

// A camera-relative sky, not a cosmetic illustration: pointer/keyboard position authors the exact
// world-space angles consumed by both renderers. Horizon stays at zero degrees, even when looking down.
sealed class SunPlacementMap : FrameworkElement
{
 CompositionSettings settings=new();CameraPose camera=new(0,0,0,0,0,0,90);int drags;bool placing;KeyMark keyState;
 // One drag is one undo step for scene keys; keyboard nudges are separate steps.
 internal object? Gesture=>placing?(object)("SunPlacementMap",drags):null;
 // Right-click or Esc during a drag cancels it; the token is the drag's Gesture.
 internal event Action<object>? DragCancelled;
 void BeginDrag(){drags++;placing=true;DragCancel.Begin(this,Cancel);}
 void EndDrag(){placing=false;DragCancel.End(this);}
 bool Cancel(){if(!placing)return false;var token=Gesture!;EndDrag();if(IsMouseCaptured)ReleaseMouseCapture();DragCancelled?.Invoke(token);return true;}
 // Simulates a drag through these (azimuth, elevation) placements, then releases it or cancels it.
 internal void DragForChecks(IEnumerable<(double Azimuth,double Elevation)> points,bool cancel){BeginDrag();foreach(var (a,e) in points)Placed?.Invoke(a,e);if(cancel)Cancel();else EndDrag();}
 internal KeyMark KeyState{get=>keyState;set{if(keyState==value)return;keyState=value;InvalidateVisual();}}
 internal event Action<double,double>? Placed;
 internal SunPlacementMap(){Focusable=true;Cursor=Cursors.Cross;AutomationProperties.SetName(this,"Sun position in sky");AutomationProperties.SetHelpText(this,"Drag to move the sun. Left and right turn around your current view; up raises the sun. Arrow keys move five degrees, Shift moves one degree.");}
 internal void Update(CompositionSettings s,CameraPose pose){if(settings==s&&camera==pose)return;settings=s;camera=pose;InvalidateVisual();}
 internal static (double Azimuth,double Elevation) FromPoint(double x,double y,double width,double height,CameraPose camera)
 {var relative=Math.Clamp(x/Math.Max(1,width),0,1)*360-180;return(CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-relative),Math.Clamp(90-Math.Clamp(y/Math.Max(1,height),0,1)*100,-10,90));}
 protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);Focus();CaptureMouse();BeginDrag();Place(e.GetPosition(this));e.Handled=true;}
 protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(placing&&IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed){Place(e.GetPosition(this));e.Handled=true;}}
 protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){base.OnMouseLeftButtonUp(e);EndDrag();if(IsMouseCaptured){ReleaseMouseCapture();e.Handled=true;}}
 protected override void OnMouseRightButtonDown(MouseButtonEventArgs e){base.OnMouseRightButtonDown(e);if(Cancel())e.Handled=true;}
 protected override void OnLostMouseCapture(MouseEventArgs e){base.OnLostMouseCapture(e);EndDrag();}
 void Place(Point point){var p=FromPoint(point.X,point.Y,ActualWidth,ActualHeight,camera);Placed?.Invoke(p.Azimuth,p.Elevation);}
 protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);var step=(Keyboard.Modifiers&ModifierKeys.Shift)!=0?1:5;var az=settings.SunAzimuth;var el=settings.SunElevation;switch(e.Key){case Key.Left:az+=step;break;case Key.Right:az-=step;break;case Key.Up:el+=step;break;case Key.Down:el-=step;break;default:return;}Placed?.Invoke(CameraMath.Wrap(az),Math.Clamp(el,-10,90));e.Handled=true;}
 protected override void OnRender(DrawingContext dc)
 {
  base.OnRender(dc);var w=ActualWidth;var h=ActualHeight;if(w<=0||h<=0)return;var horizon=h*.9;
  dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(41,68,91),Color.FromRgb(108,137,148),90),new Pen(IsKeyboardFocused?Brushes.White:keyState==KeyMark.OnKey?TimelineInk.B(0xFFF0A330):keyState==KeyMark.Between?TimelineInk.B(0xFF3F9A5A):new SolidColorBrush(Color.FromRgb(105,130,146)),keyState is KeyMark.OnKey or KeyMark.Between?1.5:1),new Rect(0,0,w,h),4,4);
  dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(47,55,59)),null,new Rect(0,horizon,w,h-horizon));var grid=new Pen(new SolidColorBrush(Color.FromArgb(85,211,225,233)),1);
  for(var i=1;i<4;i++)dc.DrawLine(grid,new Point(w*i/4,0),new Point(w*i/4,horizon));dc.DrawLine(grid,new Point(0,horizon),new Point(w,horizon));
  void Label(string value,double x,double y){var text=new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),10,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);dc.DrawText(text,new Point(Math.Clamp(x-text.Width/2,4,Math.Max(4,w-text.Width-4)),y));}
  Label("Left",w*.25,h-15);Label("Ahead",w*.5,h-15);Label("Right",w*.75,h-15);Label("High",w*.5,4);
  var relative=CameraMath.Wrap(SceneEnvironmentEdits.CameraAzimuth(camera)-settings.SunAzimuth);var p=new Point((relative+180)/360*w,(90-settings.SunElevation)/100*h);p.X=Math.Clamp(p.X,10,w-10);p.Y=Math.Clamp(p.Y,10,h-10);
  dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(130,255,218,131)),1),new Point(w/2,horizon),p);var sun=new SolidColorBrush(Color.FromRgb(255,219,135));for(var i=0;i<8;i++){var a=i*Math.PI/4;dc.DrawLine(new Pen(sun,1.5),new Point(p.X+Math.Cos(a)*10,p.Y+Math.Sin(a)*10),new Point(p.X+Math.Cos(a)*14,p.Y+Math.Sin(a)*14));}dc.DrawEllipse(sun,new Pen(Brushes.White,1),p,6,6);
 }
}
