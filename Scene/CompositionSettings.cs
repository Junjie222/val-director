using System.Text.Json.Serialization;

namespace ValorantMvm;

// A frame's grading is shared by the live GPU pass and traced resolve. The lens is physically sampled by the path tracer;
// raster uses the same signed circle of confusion with a depth-layered colour filter.
sealed record CompositionSettings
{
 // Per-frame object snapshot; persisted once as CineProject.SceneObjects, never inside Look/Scene presets.
 [JsonIgnore] public IReadOnlyList<SceneObject>? Objects {get;init;}
 // Flower bloom (moment effects): AUTHORED flowers grown from each recorded death, off by default (FlowerBloom.cs).
 public bool Flowers {get;init;}
 public int FlowerSpecies {get;init;}
 public double FlowerReachM {get;init;}=1.6;
 public double FlowerGrowSpeed {get;init;}=1.1;
 public double FlowerDensity {get;init;}=1;
 public double FlowerSize {get;init;}=1;
 public double FlowerHoldS {get;init;}=14;
 public bool FlowerClimbWalls {get;init;}=true;
 public int FlowerSeed {get;init;}
 // Colour wave (moment effects): the picture drains to grey on a kill and colour spreads back from the body, off by default (ColourWaves.cs).
 public bool ColourWave {get;init;}
 public int ColourWaveMode {get;init;}
 public double ColourWaveRest {get;init;}
 public double ColourWaveSpeed {get;init;}=5;
 public double ColourWaveReachM {get;init;}=30;
 public double ColourWaveSoftnessM {get;init;}=1.5;
 public double ColourWaveHoldS {get;init;}
 public double ColourWaveGlow {get;init;}
 // Blood (moment effects): a floor pool under each fallen body and splatter on the surface behind the victim, off by default (BloodFx.cs).
 public bool Blood {get;init;}
 // Look > World style: spray paint bleaches with White world like the map (off by default: paint whose own setting says so keeps its colours).
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool PaintBleached {get;init;}
 // Look > World style: while White world is active the map never covers a player (bodies and their guns draw over it), in both renderers.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool PlayerOverlap {get;init;}
 public double BloodAmount {get;init;}=1;
 public double BloodHoldS {get;init;}=20;
 // Blood look. Pool and splatter sizes multiply Blood amount (0 removes that part); density is how much of the splatter's area is
 // covered; droplet size scales the blotches; reach is how far behind the victim a surface may be to catch the splatter; the seed
 // changes the pattern. The colour is the stain the blood multiplies into the lit surface. Defaults draw the original blood.
 public double BloodPoolSize {get;init;}=1;
 public double BloodSplatterSize {get;init;}=1;
 public double BloodSplatterDensity {get;init;}=.5;
 public double BloodDropletSize {get;init;}=1;
 public double BloodSplatterReachM {get;init;}=3.2;
 public int BloodSeed {get;init;}
 public double BloodRed {get;init;}=.42;public double BloodGreen {get;init;}=.035;public double BloodBlue {get;init;}=.04;
 // Storm cues: 0 = lightning on its timer; 1-3 = strikes on recorded kills (every kill, headshots, multi-kills). See StormCues.
 public int LightningCue {get;init;}
 [JsonIgnore] internal MovementKeyState? MovementKeys {get;init;}
 [JsonIgnore] internal EffectSwitches? EffectKeys {get;init;}
 public double ExposureEv {get;init;}
 public double Temperature {get;init;}
 public double Tint {get;init;}
 public double Contrast {get;init;}=1;
 public double Saturation {get;init;}=1;
 // Authored world material fade. Zero keeps the original surfaces and adds no project/preset field.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double WhiteWorldAmount {get;init;}
 // Stored as an offset so existing project/preset bytes retain their default shading without an added field.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double WhiteWorldShadowDepthOffset {get;init;}
 // Optional glossy coat on upward-facing white-world surfaces; scene reflections are path traced.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double WhiteWorldReflectionAmount {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double WhiteWorldReflectionSoftness {get;init;}
 public double Bloom {get;init;}
 public double Vignette {get;init;}
 public double LetterboxAspect {get;init;}
 public bool DepthOfField {get;init;}
 public bool AutoFocus {get;init;}=true;
 public double FocusDistanceCm {get;init;}=1000;
 // Focus that follows a player or a scene actor (FocusTracking.cs); 0 = the two settings above. The pull is the time a change of target takes.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int FocusTarget {get;init;}
 public const double DefaultFocusPull=.5;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public double? FocusPull {get;init;}
 [JsonIgnore] internal double FocusPullSeconds=>FocusPull??DefaultFocusPull;
 public double ApertureFStop {get;init;}=2.8;
 // Explicit artistic multiplier, kept separate from physical aperture and focus. Old projects deserialize to the physical 1x lens.
 public double BlurStrength {get;init;}=1;
 public bool PreviewEnabled {get;init;}=true;
 public bool TracedPreview {get;init;}// Legacy preference retained for project round trips. Rendering a preview is an explicit command.
 public int PreviewSamples {get;init;}=16;
 public bool CustomLighting {get;init;}
 public double SunAzimuth {get;init;}=135;
 public double SunElevation {get;init;}=45;
 public double SunIntensity {get;init;}=1;
 public double SkyIntensity {get;init;}=1;
 public double SunWarmth {get;init;}
 public double SunAngularSize {get;init;}=.5357;
 public bool CustomFog {get;init;}
 public bool FogEnabled {get;init;}=true;
 public double FogDensity {get;init;}=1;
 public double FogHeightCm {get;init;}
 public double FogHeightFalloff {get;init;}=1;
 public double FogStartCm {get;init;}
 public double FogRed {get;init;}=.5;
 public double FogGreen {get;init;}=.6;
 public double FogBlue {get;init;}=.7;
 // Relight: share of the map's baked light (bounce, sky, lamps) kept when the user's sun replaces the recorded sun.
 public double BakedBounce {get;init;}=1;
 // Volumetric sun shafts (path traced): density multiplier, forward scattering and range from the camera.
 public double ShaftAmount {get;init;}=1;
 public double ShaftScatter {get;init;}=.6;
 public double ShaftRangeM {get;init;}=80;
 // Sunlit dust motes (path traced): a procedural, seeded particle field around the camera. 0 = off.
 public double DustAmount {get;init;}
 public double DustSizeMm {get;init;}=1.2;
 public double DustRangeM {get;init;}=10;
 public double DustBrightness {get;init;}=6;
 // Dust motion: 0 float (the original gentle sway), 1 wind, 2 rise, 3 fall, 4 swirl. Speed in cm/s; Direction is the wind heading in degrees.
 public int DustMotion {get;init;}
 public double DustSpeed {get;init;}=40;
 public double DustDirection {get;init;}
 public bool AdaptiveSampling {get;init;}=true;
 public double NoiseThreshold {get;init;}=.02;
 public int MinimumSamples {get;init;}=16;
 // Low-noise sampling: stratified (Owen-scrambled Sobol) samples for the camera-visible dimensions. Off renders exactly as before.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool LowNoiseSampling {get;init;}
 // Motion blur of the live picture only (LiveMotion.cs): 0 = off, 1 = a shutter open for a sixtieth of a second. Renders have their own.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public double LiveMotionBlur {get;init;}
 // Auto exposure (eye adaptation). Off by default: Pearl and Corrode pin exposure (post-process
 // AutoExposureMin = Max brightness 1). While on, the metered exposure plus compensation replaces the manual Exposure value.
 public bool AutoExposure {get;init;}
 public double AutoExposureSpeed {get;init;}=2.5;
 public double AutoExposureCompensation {get;init;}
 // Finish: film grain (applied last, on the output pixel grid) and lateral chromatic aberration.
 public double GrainAmount {get;init;}
 public double GrainSizePx {get;init;}=1.5;
 public bool GrainColour {get;init;}
 public int GrainSeed {get;init;}
 public double ChromaticAberration {get;init;}
 // Lens flare (ghosts, halo, anamorphic streak, sun). Authored: the map records LensFlareIntensity 0 without its override.
 public bool LensFlare {get;init;}
 // 0 preserves the existing graded-light response; 1 is the exposure-independent Classic response.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int FlareModel {get;init;}
 public double FlareIntensity {get;init;}=1;
 public double FlareThreshold {get;init;}=.88;
 public int FlareGhosts {get;init;}=4;
 public double FlareHalo {get;init;}=.4;
 public double FlareStreak {get;init;}=.6;
 public double FlareStreakLength {get;init;}=.5;
 public double FlareStreakThickness {get;init;}=1;
 public double FlareSun {get;init;}=1;
 public int FlareTint {get;init;}
 public int FlareStreakTint {get;init;}
 // Flare anchor: 0 the sun, 1 a fixed point on screen (X/Y 0-1 from the top left), 2 a pinned world point (cm). An anchored flare replaces the sun source.
 public int FlareAnchor {get;init;}
 public double FlareAnchorX {get;init;}=.5;
 public double FlareAnchorY {get;init;}=.5;
 public double FlareAnchorWorldX {get;init;}
 public double FlareAnchorWorldY {get;init;}
 public double FlareAnchorWorldZ {get;init;}
 // Atmosphere (atmosphere pass): an authored sky with a procedural cloud layer and moving cloud shadows, night (moon light, stars, a
 // night relight that keeps the map lamps) and rain with a wet-surface water shader. Every default is "off" or unused while off: a
 // project that leaves them alone saves and renders exactly as before.
 public bool Clouds {get;init;}
 public double CloudCoverage {get;init;}=.5;
 public double CloudBaseM {get;init;}=600;
 public double CloudWindSpeed {get;init;}=6;
 public double CloudWindDirection {get;init;}=60;
 public double CloudSoftness {get;init;}=.5;
 public double CloudShadows {get;init;}=.8;
 public double Night {get;init;}
 public double Stars {get;init;}=.6;
 public double MoonSize {get;init;}=2;
 public int Weather {get;init;}
 public double RainIntensity {get;init;}=.6;
 public double RainWind {get;init;}=2;
 public double RainWindDirection {get;init;}=60;
 public double Wetness {get;init;}=.8;
 public double Puddles {get;init;}=.5;
 public double Ripples {get;init;}=1;
 public double Splashes {get;init;}=.6;
 public bool Lightning {get;init;}
 public double LightningInterval {get;init;}=12;
 public double LightningStrength {get;init;}=1;
 public int LightningSeed {get;init;}
 // Rain on lens (LensRain.cs): drops on the camera lens while it rains, a final screen-space pass. Off by default and unsaved while off.
 public bool RainLens {get;init;}
 public double RainLensAmount {get;init;}=.5;
 public double RainLensDropSize {get;init;}=1;
 [JsonIgnore] public bool RainLensActive=>RainLens&&Weather==1;
 // Screen-space finish on the output grid: rain on the lens, then film grain.
 [JsonIgnore] public bool HasFinishEffects=>HasFilmEffects||RainLensActive;
 // Night needs the custom light (the moon is the user's directional light); clouds, night and weather each switch the authored sky on.
 [JsonIgnore] public bool NightActive=>CustomLighting&&Night>0;
 [JsonIgnore] public bool Raining=>Weather==1&&RainIntensity>0;
 [JsonIgnore] public bool WetActive=>Weather==1&&(Wetness>0||Puddles>0);
 [JsonIgnore] public bool LightningActive=>Weather==1&&Lightning&&LightningStrength>0;
 [JsonIgnore] public bool AtmosphereSky=>Clouds||NightActive||Weather==1;
 [JsonIgnore] public bool CloudShadowsActive=>Clouds&&CloudShadows>0&&CloudCoverage>0;
 [JsonIgnore] public bool AtmosphereActive=>AtmosphereSky;
 [JsonIgnore] public bool HasImageEffects=>ExposureEv!=0||Temperature!=0||Tint!=0||Contrast!=1||Saturation!=1||Bloom!=0||Vignette!=0||LetterboxAspect!=0||HasLensEffects;
 // Lens effects (auto exposure, aberration, flare): when none is active the composition is exactly the one without lens effects.
 [JsonIgnore] public bool HasLensEffects=>AutoExposure||ChromaticAberration>0||FlareActive;
 internal static readonly string[] DustMotions=["Float","Wind","Rise","Fall","Swirl"];
 // The whole dust field slides by this much (cm) at a replay time, so motes keep their places relative to each other and scrubbing stays exact.
 internal (double X,double Y,double Z) DustFlowAt(double seconds)
 {
  var d=DustSpeed*seconds;switch(DustMotion){case 1:{var a=DustDirection*Math.PI/180;return(Math.Cos(a)*d,Math.Sin(a)*d,0);}case 2:return(0,0,d);case 3:return(0,0,-d);default:return(0,0,0);}
 }
 internal double DustSwayRate=>DustMotion==4?1+DustSpeed/10:1;
 [JsonIgnore] public bool FlareActive=>LensFlare&&FlareIntensity>0&&FlareThreshold<1;
 [JsonIgnore] internal bool ClassicFlare=>FlareModel==1;
 [JsonIgnore] public bool HasFilmEffects=>GrainAmount>0;
 public void Validate()
 {
  static void Range(double v,double min,double max,string name){if(!double.IsFinite(v)||v<min||v>max)throw new InvalidDataException("Invalid composition "+name+".");}
  Range(ExposureEv,-4,4,nameof(ExposureEv));Range(Temperature,-1,1,nameof(Temperature));Range(Tint,-1,1,nameof(Tint));Range(Contrast,0,2,nameof(Contrast));Range(Saturation,0,2,nameof(Saturation));Range(Bloom,0,2,nameof(Bloom));Range(Vignette,0,1,nameof(Vignette));
  Range(WhiteWorldAmount,0,1,nameof(WhiteWorldAmount));Range(LiveMotionBlur,0,1.5,nameof(LiveMotionBlur));
  Range(WhiteWorldShadowDepthOffset,-1,1,nameof(WhiteWorldShadowDepthOffset));
  Range(WhiteWorldReflectionAmount,0,1,nameof(WhiteWorldReflectionAmount));Range(WhiteWorldReflectionSoftness,0,1,nameof(WhiteWorldReflectionSoftness));
  if(LetterboxAspect!=0)Range(LetterboxAspect,1,3,nameof(LetterboxAspect));Range(FocusDistanceCm,10,100000,nameof(FocusDistanceCm));if(FocusTarget<0)throw new InvalidDataException("Invalid composition "+nameof(FocusTarget)+".");Range(FocusPullSeconds,0,5,nameof(FocusPull));Range(ApertureFStop,.4,32,nameof(ApertureFStop));Range(BlurStrength,1,100,nameof(BlurStrength));if(PreviewSamples is <4 or >64)throw new InvalidDataException("Invalid composition preview samples.");
  Range(SunAzimuth,-180,180,nameof(SunAzimuth));Range(SunElevation,-10,90,nameof(SunElevation));Range(SunIntensity,0,8,nameof(SunIntensity));Range(SkyIntensity,0,4,nameof(SkyIntensity));Range(SunWarmth,-1,1,nameof(SunWarmth));Range(SunAngularSize,.1,10,nameof(SunAngularSize));
  Range(FogDensity,0,5,nameof(FogDensity));Range(FogHeightCm,-100000,100000,nameof(FogHeightCm));Range(FogHeightFalloff,0,4,nameof(FogHeightFalloff));Range(FogStartCm,0,100000,nameof(FogStartCm));Range(FogRed,0,1,nameof(FogRed));Range(FogGreen,0,1,nameof(FogGreen));Range(FogBlue,0,1,nameof(FogBlue));
  Range(BakedBounce,0,1,nameof(BakedBounce));Range(ShaftAmount,0,20,nameof(ShaftAmount));Range(ShaftScatter,0,.95,nameof(ShaftScatter));Range(ShaftRangeM,5,300,nameof(ShaftRangeM));
  if(DustMotion is <0 or >=4+1)throw new InvalidDataException("Invalid composition DustMotion.");Range(DustSpeed,0,500,nameof(DustSpeed));Range(DustDirection,-180,180,nameof(DustDirection));
  if(FlareAnchor is <0 or >2)throw new InvalidDataException("Invalid composition FlareAnchor.");Range(FlareAnchorX,0,1,nameof(FlareAnchorX));Range(FlareAnchorY,0,1,nameof(FlareAnchorY));Range(FlareAnchorWorldX,-1e6,1e6,nameof(FlareAnchorWorldX));Range(FlareAnchorWorldY,-1e6,1e6,nameof(FlareAnchorWorldY));Range(FlareAnchorWorldZ,-1e6,1e6,nameof(FlareAnchorWorldZ));
  Range(BloodAmount,0,3,nameof(BloodAmount));Range(BloodHoldS,0,600,nameof(BloodHoldS));Range(BloodPoolSize,0,3,nameof(BloodPoolSize));Range(BloodSplatterSize,0,3,nameof(BloodSplatterSize));Range(BloodSplatterDensity,0,1,nameof(BloodSplatterDensity));Range(BloodDropletSize,.25,4,nameof(BloodDropletSize));Range(BloodSplatterReachM,.5,BloodFx.MaxReachM,nameof(BloodSplatterReachM));
  if(BloodSeed is <0 or >99999)throw new InvalidDataException("Invalid composition BloodSeed.");Range(BloodRed,0,1,nameof(BloodRed));Range(BloodGreen,0,1,nameof(BloodGreen));Range(BloodBlue,0,1,nameof(BloodBlue));
  if(LightningCue is <0 or >3)throw new InvalidDataException("Invalid composition lightning cue.");
  if(ColourWaveMode is <0 or >1)throw new InvalidDataException("Invalid composition colour wave mode.");Range(ColourWaveRest,0,1,nameof(ColourWaveRest));Range(ColourWaveSpeed,.5,60,nameof(ColourWaveSpeed));Range(ColourWaveReachM,1,200,nameof(ColourWaveReachM));Range(ColourWaveSoftnessM,.1,20,nameof(ColourWaveSoftnessM));Range(ColourWaveHoldS,0,600,nameof(ColourWaveHoldS));Range(ColourWaveGlow,0,4,nameof(ColourWaveGlow));
  if(FlowerSpecies is <0 or >4||FlowerSeed is <0 or >99999)throw new InvalidDataException("Invalid composition flower bloom.");Range(FlowerReachM,.3,8,nameof(FlowerReachM));Range(FlowerGrowSpeed,.1,5,nameof(FlowerGrowSpeed));Range(FlowerDensity,0,1,nameof(FlowerDensity));Range(FlowerSize,.3,3,nameof(FlowerSize));Range(FlowerHoldS,0,600,nameof(FlowerHoldS));
  Range(DustAmount,0,5,nameof(DustAmount));Range(DustSizeMm,.2,10,nameof(DustSizeMm));Range(DustRangeM,1,40,nameof(DustRangeM));Range(DustBrightness,0,40,nameof(DustBrightness));
  Range(NoiseThreshold,.001,.1,nameof(NoiseThreshold));if(MinimumSamples is <8 or >128)throw new InvalidDataException("Minimum samples must be 8–128.");
  Range(AutoExposureSpeed,.05,30,nameof(AutoExposureSpeed));Range(AutoExposureCompensation,-4,4,nameof(AutoExposureCompensation));
  Range(GrainAmount,0,1,nameof(GrainAmount));Range(GrainSizePx,.5,6,nameof(GrainSizePx));if(GrainSeed is <0 or >99999)throw new InvalidDataException("Invalid composition GrainSeed.");Range(ChromaticAberration,0,1,nameof(ChromaticAberration));
  Range(FlareIntensity,0,2,nameof(FlareIntensity));Range(FlareThreshold,.5,1,nameof(FlareThreshold));if(FlareGhosts is <0 or >LensFlareMath.MaxGhosts)throw new InvalidDataException("Invalid composition FlareGhosts.");
  if(FlareModel is <0 or >1)throw new InvalidDataException("Invalid composition FlareModel.");
  Range(FlareHalo,0,2,nameof(FlareHalo));Range(FlareStreak,0,4,nameof(FlareStreak));Range(FlareStreakLength,.05,1.5,nameof(FlareStreakLength));Range(FlareStreakThickness,.1,8,nameof(FlareStreakThickness));Range(FlareSun,0,2,nameof(FlareSun));
  if(FlareTint<0||FlareTint>=LensFlareMath.Tints.Length)throw new InvalidDataException("Invalid composition FlareTint.");if(FlareStreakTint<0||FlareStreakTint>=LensFlareMath.StreakTints.Length)throw new InvalidDataException("Invalid composition FlareStreakTint.");
  Range(CloudCoverage,0,1,nameof(CloudCoverage));Range(CloudBaseM,50,5000,nameof(CloudBaseM));Range(CloudWindSpeed,0,60,nameof(CloudWindSpeed));Range(CloudWindDirection,-180,180,nameof(CloudWindDirection));Range(CloudSoftness,0,1,nameof(CloudSoftness));Range(CloudShadows,0,1,nameof(CloudShadows));
  Range(Night,0,1,nameof(Night));Range(Stars,0,1,nameof(Stars));Range(MoonSize,.5,8,nameof(MoonSize));if(Weather is <0 or >1)throw new InvalidDataException("Invalid composition Weather.");
  Range(RainIntensity,0,1,nameof(RainIntensity));Range(RainWind,0,20,nameof(RainWind));Range(RainWindDirection,-180,180,nameof(RainWindDirection));Range(Wetness,0,1,nameof(Wetness));Range(Puddles,0,1,nameof(Puddles));Range(Ripples,0,2,nameof(Ripples));Range(Splashes,0,1,nameof(Splashes));
  Range(LightningInterval,2,60,nameof(LightningInterval));Range(LightningStrength,0,4,nameof(LightningStrength));if(LightningSeed is <0 or >99999)throw new InvalidDataException("Invalid composition LightningSeed.");
  Range(RainLensAmount,0,1,nameof(RainLensAmount));Range(RainLensDropSize,.25,3,nameof(RainLensDropSize));
 }
 // Fields added by the look-tools pass. A project or preset that leaves them at their defaults is written exactly as before.
 internal static readonly string[] LookToolFields=[nameof(AutoExposure),nameof(AutoExposureSpeed),nameof(AutoExposureCompensation),nameof(GrainAmount),nameof(GrainSizePx),nameof(GrainColour),nameof(GrainSeed),nameof(ChromaticAberration),
  nameof(LensFlare),nameof(FlareModel),nameof(FlareIntensity),nameof(FlareThreshold),nameof(FlareGhosts),nameof(FlareHalo),nameof(FlareStreak),nameof(FlareStreakLength),nameof(FlareStreakThickness),nameof(FlareSun),nameof(FlareTint),nameof(FlareStreakTint),nameof(FlareAnchor),nameof(FlareAnchorX),nameof(FlareAnchorY),nameof(FlareAnchorWorldX),nameof(FlareAnchorWorldY),nameof(FlareAnchorWorldZ)];
 // Fields added by the atmosphere pass; like the look-tool fields they are written only when they differ from their defaults.
 internal static readonly string[] AtmosphereFields=[nameof(Clouds),nameof(CloudCoverage),nameof(CloudBaseM),nameof(CloudWindSpeed),nameof(CloudWindDirection),nameof(CloudSoftness),nameof(CloudShadows),nameof(Night),nameof(Stars),nameof(MoonSize),
  nameof(Weather),nameof(RainIntensity),nameof(RainWind),nameof(RainWindDirection),nameof(Wetness),nameof(Puddles),nameof(Ripples),nameof(Splashes),nameof(Lightning),nameof(LightningInterval),nameof(LightningStrength),nameof(LightningSeed),nameof(DustMotion),nameof(DustSpeed),nameof(DustDirection),nameof(RainLens),nameof(RainLensAmount),nameof(RainLensDropSize)];
 internal static readonly string[] BloodLookFields=[nameof(BloodPoolSize),nameof(BloodSplatterSize),nameof(BloodSplatterDensity),nameof(BloodDropletSize),nameof(BloodSplatterReachM),nameof(BloodSeed),nameof(BloodRed),nameof(BloodGreen),nameof(BloodBlue)];
 internal static readonly string[] OptionalFields=[nameof(Blood),nameof(PaintBleached),nameof(PlayerOverlap),nameof(BloodAmount),nameof(BloodHoldS),..BloodLookFields,nameof(LightningCue),nameof(ColourWave),nameof(ColourWaveMode),nameof(ColourWaveRest),nameof(ColourWaveSpeed),nameof(ColourWaveReachM),nameof(ColourWaveSoftnessM),nameof(ColourWaveHoldS),nameof(ColourWaveGlow),nameof(Flowers),nameof(FlowerSpecies),nameof(FlowerReachM),nameof(FlowerGrowSpeed),nameof(FlowerDensity),nameof(FlowerSize),nameof(FlowerHoldS),nameof(FlowerClimbWalls),nameof(FlowerSeed),nameof(LowNoiseSampling),nameof(LiveMotionBlur),nameof(WhiteWorldAmount),nameof(WhiteWorldShadowDepthOffset),nameof(WhiteWorldReflectionAmount),nameof(WhiteWorldReflectionSoftness),nameof(BlurStrength),..LookToolFields,..AtmosphereFields];
}

// Editable text is a draft until commit. Refreshes may update the model without discarding a partial or invalid entry.
sealed class NumericSettingDraft(double min,double max)
{
 public string Text {get;private set;}="";
 public bool IsDirty {get;private set;}
 public string? Error {get;private set;}
 public void Edit(string text){Text=text;IsDirty=true;Error=null;}
 public void Refresh(double modelValue,bool force=false)
 {if(!force&&IsDirty)return;Text=modelValue.ToString("R",System.Globalization.CultureInfo.InvariantCulture);IsDirty=false;Error=null;}
 public bool TryCommit(out double value)
 {
  if(!double.TryParse(Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)||!double.IsFinite(value)||value<min||value>max)
  {Error=string.Create(System.Globalization.CultureInfo.InvariantCulture,$"Enter a number from {min} to {max}.");return false;}
  Text=value.ToString("R",System.Globalization.CultureInfo.InvariantCulture);IsDirty=false;Error=null;return true;
 }
}

static class CompositionProcessor
{
 static readonly double[] Linear=Enumerable.Range(0,256).Select(i=>{var c=i/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}).ToArray();
 static byte Srgb(double c){c=Math.Clamp(c,0,1);return (byte)Math.Clamp((int)Math.Round(255*(c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055)),0,255);}
 internal static (double R,double G,double B) Grade(byte r,byte g,byte b,CompositionSettings s)
 {
  var exposure=Math.Pow(2,s.ExposureEv);var red=Linear[r]*exposure*Math.Pow(2,s.Temperature*.45+s.Tint*.2);var green=Linear[g]*exposure*Math.Pow(2,-s.Tint*.35);var blue=Linear[b]*exposure*Math.Pow(2,-s.Temperature*.45+s.Tint*.2);
  red=Math.Max(0,(red-.18)*s.Contrast+.18);green=Math.Max(0,(green-.18)*s.Contrast+.18);blue=Math.Max(0,(blue-.18)*s.Contrast+.18);var l=.2126*red+.7152*green+.0722*blue;
  return (Math.Max(0,l+(red-l)*s.Saturation),Math.Max(0,l+(green-l)*s.Saturation),Math.Max(0,l+(blue-l)*s.Saturation));
 }
 // Render-pass layers: premultiplied top-down BGRA graded as straight colour (unpremultiply, grade, premultiply), with colour above
 // alpha treated as additive light (grade(light) - grade(black)). Vignette and letterbox as ApplyBgra (bars become transparent);
 // bloom is a whole-frame effect and stays on the Everything and World passes only.
 internal static byte[] ApplyPremultipliedBgra(byte[] pixels,int width,int height,CompositionSettings settings)
 {
  ArgumentNullException.ThrowIfNull(pixels);settings.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Composition needs one complete BGRA frame.");
  var output=(byte[])pixels.Clone();if(!settings.HasImageEffects)return output;var barHalf=settings.LetterboxAspect>0?Math.Min(1,width/(settings.LetterboxAspect*height)):1;var black=Grade(0,0,0,settings);
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=output[i+3]=0;continue;}
    var nx=(x+.5)*2/width-1;var shade=Math.Clamp(1-settings.Vignette*(nx*nx+ny*ny)*.6,0,1);int a=pixels[i+3];var result=new double[3];
    if(a>0)
    {
     static byte Straight(byte c,int a)=>(byte)Math.Min(255,(Math.Min((int)c,a)*255+a/2)/a);
     var g=Grade(Straight(pixels[i+2],a),Straight(pixels[i+1],a),Straight(pixels[i],a),settings);result[0]=Encode(g.R*shade)*a/255d;result[1]=Encode(g.G*shade)*a/255d;result[2]=Encode(g.B*shade)*a/255d;
    }
    // light above the alpha (glows): graded as light over black
    int er=Math.Max(0,pixels[i+2]-a),eg=Math.Max(0,pixels[i+1]-a),eb=Math.Max(0,pixels[i]-a);
    if(er+eg+eb>0){var g=Grade((byte)er,(byte)eg,(byte)eb,settings);result[0]+=Math.Max(0,Encode(g.R*shade)-Encode(black.R*shade));result[1]+=Math.Max(0,Encode(g.G*shade)-Encode(black.G*shade));result[2]+=Math.Max(0,Encode(g.B*shade)-Encode(black.B*shade));}
    output[i+2]=(byte)Math.Clamp(Math.Round(result[0]),0,255);output[i+1]=(byte)Math.Clamp(Math.Round(result[1]),0,255);output[i]=(byte)Math.Clamp(Math.Round(result[2]),0,255);
   }
  });return output;
 }
 static double Encode(double c){c=Math.Clamp(c,0,1);return 255*(c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055);}
 // Top-down BGRA; the input remains untouched. A neutral grade is byte-identical, including alpha.
 public static byte[] ApplyBgra(byte[] pixels,int width,int height,CompositionSettings settings,LookFrame? frame=null)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(settings);settings.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Composition needs one complete BGRA frame.");
  var output=(byte[])pixels.Clone();if(!settings.HasImageEffects)return output;if(settings.HasLensEffects){ApplyLens(pixels,output,width,height,settings,frame??LookFrame.None);return output;}var bloomStep=Math.Max(1,(int)Math.Floor(Math.Min(width,height)*.006));var barHalf=settings.LetterboxAspect>0?Math.Min(1,width/(settings.LetterboxAspect*height)):1;
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=0;output[i+3]=255;continue;}
    var c=Grade(pixels[i+2],pixels[i+1],pixels[i],settings);var red=c.R;var green=c.G;var blue=c.B;
    if(settings.Bloom>0)
    {
     double br=0,bg=0,bb=0;
     for(var oy=-1;oy<=1;oy++)for(var ox=-1;ox<=1;ox++)
     {
      var xx=Math.Clamp(x+ox*bloomStep,0,width-1);var yy=Math.Clamp(y+oy*bloomStep,0,height-1);var j=(yy*width+xx)*4;var t=Grade(pixels[j+2],pixels[j+1],pixels[j],settings);var weight=(ox==0?2:1)*(oy==0?2:1)/16d;var l=.2126*t.R+.7152*t.G+.0722*t.B;var bright=Math.Max(0,l-.65)/Math.Max(l,.00001);br+=t.R*bright*weight;bg+=t.G*bright*weight;bb+=t.B*bright*weight;
     }
     red+=br*settings.Bloom*.8;green+=bg*settings.Bloom*.8;blue+=bb*settings.Bloom*.8;
    }
    var nx=(x+.5)*2/width-1;var shade=Math.Clamp(1-settings.Vignette*(nx*nx+ny*ny)*.6,0,1);output[i+2]=Srgb(red*shade);output[i+1]=Srgb(green*shade);output[i]=Srgb(blue*shade);
   }
  });return output;
 }
 // ---- the look-tools path (auto exposure, chromatic aberration, lens flare). Float arithmetic in the order of the GLSL in GpuLookFx.cs.
 internal static readonly float[] LinearF=Enumerable.Range(0,256).Select(i=>(float)Linear[i]).ToArray();
 internal readonly record struct GradeParams(float GainR,float GainG,float GainB,float Contrast,float Saturation);
 internal static double ExposureFor(CompositionSettings s,LookFrame frame,Func<double> meter)=>s.AutoExposure?frame.AutoExposureEv??AutoExposureMath.TargetEv(meter(),s.AutoExposureCompensation):s.ExposureEv;
 internal static GradeParams Params(CompositionSettings s,double exposureEv){var e=Math.Pow(2,exposureEv);return new((float)(e*Math.Pow(2,s.Temperature*.45+s.Tint*.2)),(float)(e*Math.Pow(2,-s.Tint*.35)),(float)(e*Math.Pow(2,-s.Temperature*.45+s.Tint*.2)),(float)s.Contrast,(float)s.Saturation);}
 internal static (float R,float G,float B) GradeF(float r,float g,float b,in GradeParams p)
 {
  r*=p.GainR;g*=p.GainG;b*=p.GainB;r=Math.Max(0f,(r-.18f)*p.Contrast+.18f);g=Math.Max(0f,(g-.18f)*p.Contrast+.18f);b=Math.Max(0f,(b-.18f)*p.Contrast+.18f);var l=.2126f*r+.7152f*g+.0722f*b;
  return(Math.Max(0f,l+(r-l)*p.Saturation),Math.Max(0f,l+(g-l)*p.Saturation),Math.Max(0f,l+(b-l)*p.Saturation));
 }
 internal static float EncodeF(float c){c=Math.Clamp(c,0f,1f);return c<=.0031308f?c*12.92f:1.055f*MathF.Pow(c,1f/2.4f)-.055f;}
 internal static float RequireFiniteDisplayColour(float v)
 {
  if(!float.IsFinite(v))throw new InvalidDataException("The final image effects produced an invalid colour. This frame was not completed.");
  return v;
 }
 static byte Quantize(float v)=>(byte)Math.Clamp((int)Math.Round(Math.Clamp(RequireFiniteDisplayColour(v),0f,1f)*255f),0,255);
 internal static float AberrationScale(CompositionSettings s)=>(float)(s.ChromaticAberration*.006);
 static void ApplyLens(byte[] pixels,byte[] output,int width,int height,CompositionSettings s,LookFrame frame)
 {
  var p=Params(s,ExposureFor(s,frame,()=>AutoExposureMath.MeteredLog2(AutoExposureMath.MeterGrid(pixels,width,height))));
  (float R,float G,float B) Lin(int x,int y){var k=(Math.Clamp(y,0,height-1)*width+Math.Clamp(x,0,width-1))*4;return(LinearF[pixels[k+2]],LinearF[pixels[k+1]],LinearF[pixels[k]]);}
  // Bilinear linear-light sample at texel coordinates (pixel centres at integers), clamped at the frame edge.
  float Sample(float tx,float ty,int channel)
  {
   var fx0=MathF.Floor(tx);var fy0=MathF.Floor(ty);var fx=tx-fx0;var fy=ty-fy0;var x=(int)Math.Clamp(fx0,-2f,width+1f);var y=(int)Math.Clamp(fy0,-2f,height+1f);var c=2-channel;
   float At(int xx,int yy)=>LinearF[pixels[(Math.Clamp(yy,0,height-1)*width+Math.Clamp(xx,0,width-1))*4+c]];
   var a=At(x,y);var b=At(x+1,y);var d=At(x,y+1);var e=At(x+1,y+1);var top=a+(b-a)*fx;var bottom=d+(e-d)*fx;return top+(bottom-top)*fy;
  }
  var maps=s.FlareActive?LensFlareMath.Compute(width,height,(x,y)=>{var c=Lin(x,y);return s.ClassicFlare?c:GradeF(c.R,c.G,c.B,p);},s,frame.Sun,Lin):null;
  var bloomStep=Math.Max(1,(int)Math.Floor(Math.Min(width,height)*.006));var barHalf=s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1;var k=AberrationScale(s);var cx=width*.5f;var cy=height*.5f;
  var bloom=(float)s.Bloom;var vignette=(float)s.Vignette;
  Parallel.For(0,height,y=>
  {
   Span<float> scratch=stackalloc float[4];var ny=(y+.5)*2/height-1;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;if(Math.Abs(ny)>barHalf){output[i]=output[i+1]=output[i+2]=0;output[i+3]=255;continue;}
    var own=Lin(x,y);float lr=own.R,lg=own.G,lb=own.B;
    if(k>0){var dx=x+.5f-cx;var dy=y+.5f-cy;lr=Sample(cx+dx*(1f+k)-.5f,cy+dy*(1f+k)-.5f,0);lb=Sample(cx+dx*(1f-k)-.5f,cy+dy*(1f-k)-.5f,2);}
    var c=GradeF(lr,lg,lb,p);var red=c.R;var green=c.G;var blue=c.B;
    if(bloom>0)
    {
     float br=0,bg=0,bb=0;
     for(var oy=-1;oy<=1;oy++)for(var ox=-1;ox<=1;ox++){var t=Lin(x+ox*bloomStep,y+oy*bloomStep);var q=GradeF(t.R,t.G,t.B,p);var weight=(ox==0?2f:1f)*(oy==0?2f:1f)/16f;var l=.2126f*q.R+.7152f*q.G+.0722f*q.B;var bright=Math.Max(0f,l-.65f)/Math.Max(l,.00001f);br+=q.R*bright*weight;bg+=q.G*bright*weight;bb+=q.B*bright*weight;}
     red+=br*bloom*.8f;green+=bg*bloom*.8f;blue+=bb*bloom*.8f;
    }
    var nx=(x+.5f)*2f/width-1f;var nyf=(y+.5f)*2f/height-1f;var shade=Math.Clamp(1f-vignette*(nx*nx+nyf*nyf)*.6f,0f,1f);
    float dr=EncodeF(red*shade),dg=EncodeF(green*shade),db=EncodeF(blue*shade);
    if(maps is not null){var f=LensFlareMath.Composite(maps,(x+.5f)/width,(y+.5f)/height,dr,dg,db,s,scratch);dr=f.R;dg=f.G;db=f.B;}
    output[i+2]=Quantize(dr);output[i+1]=Quantize(dg);output[i]=Quantize(db);
   }
  });
 }
 // The finish on the final output grid (after any supersampling and screen effects): rain on the lens, then film grain last. The frame key is
 // the frame's replay time in ms. With rain on the lens off this is exactly the grain alone.
 public static byte[] ApplyFilm(byte[] pixels,int width,int height,CompositionSettings settings,long frameKey)=>FilmGrain.Apply(LensRain.Apply(pixels,width,height,settings,frameKey),width,height,settings,frameKey);
 public static ushort[] ApplyFilm(ushort[] pixels,int width,int height,CompositionSettings settings,long frameKey)=>FilmGrain.Apply(LensRain.Apply(pixels,width,height,settings,frameKey),width,height,settings,frameKey);
}
