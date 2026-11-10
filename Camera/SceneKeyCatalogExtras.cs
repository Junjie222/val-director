namespace ValorantMvm;

// Continuous Look/Scene fields share the persisted tracks, curves and undo history of the original channels.
static partial class SceneKeyCatalog
{
 static SceneKeyChannel[] ExtraChannels()=>[
  F("look.white-world-shadow-depth","White world shadow depth","World style",0,2,SceneKeyGate.None,"authored white-map shading",s=>1+s.WhiteWorldShadowDepthOffset,(s,v)=>s with{WhiteWorldShadowDepthOffset=v-1}),
  F("look.white-world-reflections","White world floor reflections","World style",0,1,SceneKeyGate.None,"floor reflection",s=>s.WhiteWorldReflectionAmount,(s,v)=>s with{WhiteWorldReflectionAmount=v}),
  F("look.white-world-reflection-softness","White world reflection softness","World style",0,1,SceneKeyGate.None,"floor reflection roughness",s=>s.WhiteWorldReflectionSoftness,(s,v)=>s with{WhiteWorldReflectionSoftness=v}),
  F("look.auto-compensation","Auto exposure compensation","Exposure",-4,4,SceneKeyGate.AutoExposure,"",s=>s.AutoExposureCompensation,(s,v)=>s with{AutoExposureCompensation=v}),
  F("look.auto-speed","Auto exposure adapt speed","Exposure",.1,20,SceneKeyGate.AutoExposure,"",s=>s.AutoExposureSpeed,(s,v)=>s with{AutoExposureSpeed=v}),
  F("look.aberration","Chromatic aberration","Finish",0,1,SceneKeyGate.None,"",s=>s.ChromaticAberration,(s,v)=>s with{ChromaticAberration=v}),
  F("look.grain","Grain amount","Finish",0,1,SceneKeyGate.None,"",s=>s.GrainAmount,(s,v)=>s with{GrainAmount=v}),
  F("look.grain-size","Grain size","Finish",.5,6,SceneKeyGate.None,"",s=>s.GrainSizePx,(s,v)=>s with{GrainSizePx=v}),
  F("lens.flare-intensity","Flare intensity","Lens flare",0,2,SceneKeyGate.Flare,"",s=>s.FlareIntensity,(s,v)=>s with{FlareIntensity=v}),
  F("lens.flare-threshold","Flare threshold","Lens flare",.75,1,SceneKeyGate.Flare,"",s=>s.FlareThreshold,(s,v)=>s with{FlareThreshold=v}),
  F("lens.flare-sun","Sun flare","Lens flare",0,2,SceneKeyGate.Flare,"",s=>s.FlareSun,(s,v)=>s with{FlareSun=v}),
  F("lens.flare-anchor-x","Flare anchor X","Lens flare",0,1,SceneKeyGate.Flare,"",s=>s.FlareAnchorX,(s,v)=>s with{FlareAnchorX=v}),
  F("lens.flare-anchor-y","Flare anchor Y","Lens flare",0,1,SceneKeyGate.Flare,"",s=>s.FlareAnchorY,(s,v)=>s with{FlareAnchorY=v}),
  F("lens.flare-halo","Flare halo","Lens flare",0,2,SceneKeyGate.Flare,"",s=>s.FlareHalo,(s,v)=>s with{FlareHalo=v}),
  F("lens.flare-streak","Flare streak","Lens flare",0,3,SceneKeyGate.Flare,"",s=>s.FlareStreak,(s,v)=>s with{FlareStreak=v}),
  F("lens.flare-length","Flare streak length","Lens flare",.05,1,SceneKeyGate.Flare,"",s=>s.FlareStreakLength,(s,v)=>s with{FlareStreakLength=v}),
  F("lens.flare-thickness","Flare streak thickness","Lens flare",.1,8,SceneKeyGate.Flare,"vertical spread",s=>s.FlareStreakThickness,(s,v)=>s with{FlareStreakThickness=v}),
  F("lens.blur-strength","Blur strength","Depth of field",1,100,SceneKeyGate.Lens,"",s=>s.BlurStrength,(s,v)=>s with{BlurStrength=v}),
  F("sky.moon-size","Moon size","Sky",.5,8,SceneKeyGate.None,"",s=>s.MoonSize,(s,v)=>s with{MoonSize=v}),
  F("rain.lightning-interval","Lightning interval","Weather",2,60,SceneKeyGate.Rain,"",s=>s.LightningInterval,(s,v)=>s with{LightningInterval=v}),
  F("rain.lens-amount","Lens drop amount","Weather",0,1,SceneKeyGate.Rain,"",s=>s.RainLensAmount,(s,v)=>s with{RainLensAmount=v}),
  F("rain.lens-size","Lens drop size","Weather",.25,3,SceneKeyGate.Rain,"",s=>s.RainLensDropSize,(s,v)=>s with{RainLensDropSize=v}),
  // Moment effects. Blood and the colour wave are pure functions of replay time and these values, so every number animates. Flower
  // bloom is not here: its flowers are placed once per setting (FlowerBloom.Baked), so a keyed value would re-place them every frame.
  F("blood.amount","Blood amount","Blood",0,3,SceneKeyGate.Blood,"",s=>s.BloodAmount,(s,v)=>s with{BloodAmount=v}),
  F("blood.pool","Blood pool size","Blood",0,3,SceneKeyGate.Blood,"",s=>s.BloodPoolSize,(s,v)=>s with{BloodPoolSize=v}),
  F("blood.splatter","Blood splatter size","Blood",0,3,SceneKeyGate.Blood,"",s=>s.BloodSplatterSize,(s,v)=>s with{BloodSplatterSize=v}),
  F("blood.density","Blood splatter density","Blood",0,1,SceneKeyGate.Blood,"",s=>s.BloodSplatterDensity,(s,v)=>s with{BloodSplatterDensity=v}),
  F("blood.droplets","Blood droplet size","Blood",.25,4,SceneKeyGate.Blood,"",s=>s.BloodDropletSize,(s,v)=>s with{BloodDropletSize=v}),
  F("blood.hold","Blood hold","Blood",0,600,SceneKeyGate.Blood,"",s=>s.BloodHoldS,(s,v)=>s with{BloodHoldS=v}),
  new("blood.colour","Blood colour","Blood",SceneKeyKind.Colour,0,1,SceneKeyGate.Blood,"",s=>[s.BloodRed,s.BloodGreen,s.BloodBlue],(s,v)=>s with{BloodRed=v[0],BloodGreen=v[1],BloodBlue=v[2]}),
  F("wave.rest","Colour wave rest saturation","Colour wave",0,1,SceneKeyGate.ColourWave,"",s=>s.ColourWaveRest,(s,v)=>s with{ColourWaveRest=v}),
  F("wave.speed","Colour wave speed","Colour wave",.5,60,SceneKeyGate.ColourWave,"",s=>s.ColourWaveSpeed,(s,v)=>s with{ColourWaveSpeed=v}),
  F("wave.reach","Colour wave reach","Colour wave",1,200,SceneKeyGate.ColourWave,"",s=>s.ColourWaveReachM,(s,v)=>s with{ColourWaveReachM=v}),
  F("wave.softness","Colour wave edge softness","Colour wave",.1,20,SceneKeyGate.ColourWave,"",s=>s.ColourWaveSoftnessM,(s,v)=>s with{ColourWaveSoftnessM=v}),
  F("wave.glow","Colour wave edge glow","Colour wave",0,4,SceneKeyGate.ColourWave,"",s=>s.ColourWaveGlow,(s,v)=>s with{ColourWaveGlow=v}),
  F("wave.hold","Colour wave hold","Colour wave",0,600,SceneKeyGate.ColourWave,"",s=>s.ColourWaveHoldS,(s,v)=>s with{ColourWaveHoldS=v})];
 static bool LightningChannel(SceneKeyChannel c)=>c.Id is "rain.lightning" or "rain.lightning-interval";
 static bool LensChannel(SceneKeyChannel c)=>c.Id is "rain.lens-amount" or "rain.lens-size";
}
