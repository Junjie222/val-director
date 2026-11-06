namespace ValorantMvm;

// The catalogue lives in the app, never in the user's preset folder. Its keys cannot be valid file names,
// so a saved preset can use the same friendly name without hiding or changing an included starting point.
static class BuiltInPresets
{
 internal sealed record Entry(PresetKind Kind,string Name,string Description,CompositionSettings Settings)
 {
  internal string Key=>"Built-in / "+Name;
 }
 static readonly Entry[] Entries=
 [
  new(PresetKind.Look,"Clean","Neutral colour and a clean lens; a useful starting point.",new()),
  new(PresetKind.Look,"White world","A white map and sky with surface depth and a softly polished floor; players, weapons and effects keep their colours. Key the White world amount to animate the fade.",new(){WhiteWorldAmount=1,WhiteWorldReflectionAmount=.35,WhiteWorldReflectionSoftness=.2}),
  new(PresetKind.Look,"Soft film","Gentle contrast, restrained colour and fine film grain.",new(){Contrast=.9,Saturation=.9,Temperature=.08,Bloom=.12,Vignette=.12,GrainAmount=.09,GrainSizePx=1,GrainSeed=2718}),
  new(PresetKind.Look,"Warm highlights","A warm, soft finish with a little glow around bright details.",new(){Temperature=.28,Tint=.02,Contrast=.96,Saturation=.96,Bloom=.18,Vignette=.1,LensFlare=true,FlareIntensity=.28,FlareThreshold=.9,FlareGhosts=2,FlareHalo=.18,FlareStreak=.2,FlareStreakLength=.3,FlareSun=.35}),
  new(PresetKind.Look,"Cool steel","Cooler colour and restrained saturation with crisp contrast.",new(){Temperature=-.22,Tint=.025,Contrast=1.07,Saturation=.82,Bloom=.06,Vignette=.16,GrainAmount=.045,GrainSizePx=1,GrainSeed=2718}),
  new(PresetKind.Look,"Punchy","Stronger colour and contrast without changing the scene lighting.",new(){Contrast=1.12,Saturation=1.14,Bloom=.06,Vignette=.1}),
  new(PresetKind.Look,"Monochrome","Black and white with a subtle grain finish.",new(){Contrast=1.07,Saturation=0,Vignette=.16,GrainAmount=.12,GrainSizePx=1.1,GrainSeed=2718}),
  new(PresetKind.Look,"Bodycam","Cool wearable-camera colour with restrained sensor grain and lens fringing. Pair with Bodycam movement.",new(){ExposureEv=-.1,Temperature=-.06,Tint=-.01,Contrast=1.02,Saturation=.84,Bloom=.025,Vignette=.2,ChromaticAberration=.12,GrainAmount=.035,GrainSizePx=1,GrainSeed=6174}),
  new(PresetKind.Scene,"Original map","Restore the map's recorded sun and fog, with added weather and dust off.",new()),
  new(PresetKind.Scene,"Soft daylight","A broad daylight sun with light haze; no weather or dust.",new(){CustomLighting=true,SunAzimuth=135,SunElevation=48,SunIntensity=1,SkyIntensity=1.1,SunWarmth=.06,SunAngularSize=3,CustomFog=true,FogEnabled=true,FogDensity=.35,FogHeightFalloff=0,FogStartCm=700,FogRed=.67,FogGreen=.75,FogBlue=.82,ShaftAmount=.5,ShaftScatter=.5,ShaftRangeM=60}),
  new(PresetKind.Scene,"Golden hour","Low warm sunlight, gentle haze and restrained sun shafts.",new(){CustomLighting=true,SunAzimuth=-45,SunElevation=16,SunIntensity=1.15,SkyIntensity=1.05,SunWarmth=.5,SunAngularSize=2.5,CustomFog=true,FogEnabled=true,FogDensity=.45,FogHeightFalloff=0,FogStartCm=400,FogRed=.78,FogGreen=.7,FogBlue=.58,ShaftAmount=1.4,ShaftScatter=.65,ShaftRangeM=60}),
  new(PresetKind.Scene,"Light rain","Light rain and wet surfaces, without lightning or extra dust.",new(){CustomFog=true,FogEnabled=true,FogDensity=.45,FogHeightFalloff=0,FogStartCm=500,FogRed=.6,FogGreen=.68,FogBlue=.76,ShaftAmount=.4,ShaftRangeM=60,Clouds=true,CloudCoverage=.65,CloudSoftness=.75,CloudShadows=.2,CloudWindSpeed=3,Weather=1,RainIntensity=.25,RainWind=1.5,Wetness=.55,Puddles=.15,Ripples=.5,Splashes=.25,Lightning=false})
 ];
 internal static IEnumerable<Entry> For(PresetKind kind)=>Entries.Where(p=>p.Kind==kind);
 internal static Entry? Find(PresetKind kind,string? key)=>Entries.FirstOrDefault(p=>p.Kind==kind&&p.Key==key);
}
