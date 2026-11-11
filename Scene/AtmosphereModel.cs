using System.Globalization;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Atmosphere (atmosphere pass): the per-frame values every renderer shares, computed once from the Scene settings and the replay time.
// Everything moves with absolute replay time and fixed seeds (no accumulated state): seeking to a frame renders exactly what playback
// reaches there.
readonly record struct AtmosphereFrame(bool Sky,float Coverage,float CloudBaseCm,float Softness,float CloudShadow,float CloudOffsetX,float CloudOffsetY,float RainDark,
 float Night,float Stars,float MoonCos,Vector3D LightToward,(float R,float G,float B) LightColour,Vector3D FlashToward,float Flash,
 float Wetness,float Puddles,float Ripples,float Rain,float TimeS,float RainFallX,float RainFallY,float RainFallZ,float Splashes,bool Wet,bool RainOn)
{
 public static readonly AtmosphereFrame Off=new(false,0,60000,.5f,0,0,0,0,0,0,.9994f,new(0,0,1),(1,1,1),new(0,0,1),0,0,0,0,0,0,0,0,-900,0,false,false);
 public bool Active=>Sky||Wet||RainOn||CloudShadow>0;
}

static class AtmosphereModel
{
 // Native wet-surface translation: Corrode's stone bricks are authored dry and wet (Ground_M0_StoneBricks vs Ground_M0_StoneBricks_Wet,
 // Rook WorldMaterials, exported locally). Mean linear albedo of the wet set over the dry set and the mean MRA roughness ratio give the
 // full-wetness film: albedo x (0.865, 0.910, 0.963), roughness x 0.565. Measured from the two texture sets (no material graph).
 public static readonly (float R,float G,float B) WetAlbedo=(.865f,.910f,.963f);public const float WetRoughness=.565f;
 // Standing water colour: Pearl's puddle props (Puddle_1_M0_MI, parent BaseOpacitySpecEnv_MAT) multiply their grey Puddle_0_M0_DF
 // (mean linear 0.124) by "Color mult" (0.123, 0.178, 0.234). Puddle roughness is authored (0.04) for clear reflections.
 public static readonly (float R,float G,float B) PuddleWater=(.0153f,.0221f,.0290f);public const float PuddleRoughness=.04f;
 public const double RainFallCmPerS=850;
 static Vector3D Compass(double degrees){var a=degrees*Math.PI/180;return new(Math.Cos(a),Math.Sin(a),0);}
 // The world direction toward the sun or moon (the custom light, or the recorded sun).
 public static Vector3D LightToward(CompositionSettings s,Vector3D nativeSunDirection){var d=-GpuWorldRenderer.EnvironmentSunDirection(s,nativeSunDirection);d.Normalize();return d;}
 // The sky's light colour (display-linear) for cloud tops and the dusk glow: white by day, warm toward the horizon, a dim cool moon at night.
 public static (float R,float G,float B) SkyLightColour(CompositionSettings s,Vector3D toward)
 {
  var tint=GpuWorldRenderer.EnvironmentSunTint(s);var e=Math.Asin(Math.Clamp(toward.Z,-1,1))*180/Math.PI;var day=Smooth(1,22,e);
  double r=.92*tint.R,g=.90*tint.G,b=.86*tint.B;r*=1;g*=.62+.38*day;b*=.40+.60*day;var strength=Math.Clamp(s.CustomLighting?s.SunIntensity:1,0,2.5)*(.35+.65*Smooth(-4,6,e));
  var n=s.NightActive?s.Night:0;var moon=Math.Clamp(s.SunIntensity,0,2)*.6;
  return ((float)((r*strength)*(1-n)+.16*moon*n),(float)((g*strength)*(1-n)+.19*moon*n),(float)((b*strength)*(1-n)+.26*moon*n));
 }
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 public static AtmosphereFrame Frame(CompositionSettings s,long timeMs,Vector3D nativeSunDirection,bool inRealm)
 {
  if(inRealm||!s.AtmosphereActive)return AtmosphereFrame.Off;
  var t=timeMs/1000d;var toward=LightToward(s,nativeSunDirection);
  var wind=Compass(s.CloudWindDirection)*(s.CloudWindSpeed*100*t);
  var rain=s.Raining?s.RainIntensity:0;var fall=Compass(s.RainWindDirection)*(s.RainWind*100);
  var (flash,flashDir)=s.LightningActive?Lightning(s,t):(0,new Vector3D(0,0,1));
  var moonCos=Math.Cos(s.MoonSize*.5*Math.PI/180);
  return new(s.AtmosphereSky,s.Clouds?(float)s.CloudCoverage:0,(float)(s.CloudBaseM*100),(float)s.CloudSoftness,s.CloudShadowsActive?(float)s.CloudShadows:0,(float)wind.X,(float)wind.Y,(float)rain,
   s.NightActive?(float)s.Night:0,(float)s.Stars,(float)moonCos,toward,SkyLightColour(s,toward),flashDir,(float)flash,
   s.WetActive?(float)s.Wetness:0,s.WetActive?(float)s.Puddles:0,(float)s.Ripples,(float)rain,(float)(t%100000),(float)fall.X,(float)fall.Y,(float)-RainFallCmPerS,(float)s.Splashes,s.WetActive,s.Raining);
 }
 // Lightning. Replay time is cut into slots one interval long and each slot holds one strike, placed by a hash of the slot
 // between 20 % and 80 % of the way through it, so any moment can be evaluated on its own. A strike is two to four strokes 40 to
 // 110 ms apart, each weaker than the one before; a stroke rises in 8 ms and falls off as 1/(1+(x/45 ms)^2), cut at 0.35 s.
 // The flash arrives from a hashed bearing, 15 to 50 degrees up (uniform over that band of sky).
 // Returns (intensity, direction toward the flash).
 const double StrokeRise=.008,StrokeFall=.045,StrokeEnd=.35;
 public static (double Flash,Vector3D Toward) Lightning(CompositionSettings s,double t)
 {
  var none=(0d,new Vector3D(0,0,1));if(!double.IsFinite(t)||t<0)return none;var interval=Math.Max(1,s.LightningInterval);var seed=(uint)s.LightningSeed;double age;uint strike;
  if(s.LightningCue>0)
  {
   // Storm cues: a strike starts 60 ms after the most recent cued kill (recorded times), keyed by that kill.
   var cues=StormCues.Times(s.LightningCue);var i=Array.BinarySearch(cues,(long)Math.Floor(t*1000)-60);if(i<0)i=~i-1;if(i<0)return none;
   age=t-(cues[i]+60)/1000d;strike=Mix((uint)(cues[i]%1_000_003),seed);
  }
  else
  {
   double Begin(uint k)=>(k+.2+.6*Random(Mix(k,seed)))*interval;var slot=(uint)Math.Floor(t/interval);
   if(t<Begin(slot)){if(slot==0)return none;slot--;}   // ahead of this slot's strike: the one before may still be fading
   age=t-Begin(slot);strike=Mix(slot,seed);
  }
  if(age<0||age>1.5)return none;
  var strokes=2+(int)(Random(strike+11)*3);double flash=0,at=0,gain=1;
  for(var i=0;i<strokes;i++)
  {
   var x=age-at;if(x>=0&&x<StrokeEnd){var fall=(x-StrokeRise)/StrokeFall;flash+=gain*(x<StrokeRise?x/StrokeRise:1/(1+fall*fall));}
   at+=.04+.07*Random(strike+20+(uint)i);gain*=.45+.3*Random(strike+30+(uint)i);
  }
  double low=Math.Sin(15*Math.PI/180),high=Math.Sin(50*Math.PI/180);var bearing=Random(strike+1)*2*Math.PI;var up=Math.Asin(low+Random(strike+2)*(high-low));
  return (s.LightningStrength*flash,new(Math.Cos(up)*Math.Cos(bearing),Math.Cos(up)*Math.Sin(bearing),Math.Sin(up)));
 }
 static uint Mix(uint a,uint b)=>unchecked(a*2654435761u+b*40503u+0x9E3779B9u);
// CPU copy of atmCloudDensity / atmCloudShadow (float arithmetic in the GLSL order): the first-person weapon's light and the checks.
 static float Fract(float v)=>v-MathF.Floor(v);
 static float Hash(float x,float y){float qx=Fract(x*.1031f),qy=Fract(y*.1031f),qz=Fract(x*.1031f);var d=qx*(qy+33.33f)+qy*(qz+33.33f)+qz*(qx+33.33f);qx+=d;qy+=d;qz+=d;return Fract((qx+qy)*qz);}
 static float Noise(float x,float y){float ix=MathF.Floor(x),iy=MathF.Floor(y),fx=x-ix,fy=y-iy;fx=fx*fx*(3-2*fx);fy=fy*fy*(3-2*fy);float a=Hash(ix,iy),b=Hash(ix+1,iy),c=Hash(ix,iy+1),d=Hash(ix+1,iy+1);var top=a+(b-a)*fx;var bottom=c+(d-c)*fx;return top+(bottom-top)*fy;}
 static float Fbm(float x,float y){float s=0,amp=.5f;for(var i=0;i<5;i++){s+=amp*Noise(x,y);var nx=1.6f*x-1.2f*y+19.1f;var ny=1.2f*x+1.6f*y+7.3f;x=nx;y=ny;amp*=.5f;}return s*1.0322581f;}
 static float SmoothF(float a,float b,float x){var t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3-2*t);}
 public static double CloudDensity(AtmosphereFrame a,double x,double y)
 {
  if(a.Coverage<=0)return 0;float qx=(float)((x-a.CloudOffsetX)/(a.CloudBaseCm*1.0)),qy=(float)((y-a.CloudOffsetY)/(a.CloudBaseCm*1.0));
  var n=Fbm(qx,qy)*.72f+Fbm(qx*3.3f+4.7f,qy*3.3f+1.3f)*.28f;var threshold=.74f+(.32f-.74f)*a.Coverage;var width=.012f+(.17f-.012f)*a.Softness;return SmoothF(threshold-width,threshold+width,n);
 }
 public static double CloudShadowAt(AtmosphereFrame a,double x,double y,double z)
 {
  if(a.Coverage<=0||a.CloudShadow<=0)return 1;var lz=Math.Max(a.LightToward.Z,.06);var t=Math.Max(a.CloudBaseCm-z,0)/lz;
  return 1-a.CloudShadow*CloudDensity(a,x+a.LightToward.X*t,y+a.LightToward.Y*t)*SmoothF(-.02f,.08f,(float)a.LightToward.Z);
 }
 public static double Random(uint n){n^=n>>16;n*=0x7feb352du;n^=n>>15;n*=0x846ca68bu;n^=n>>16;return (n&0xffffffu)/16777216d;}
 // ---- Scene panel readouts and one-click looks
 static string N(double v,string f)=>v.ToString(f,CultureInfo.InvariantCulture);
 public static string LightReadout(CompositionSettings s)=>!s.CustomLighting?"Map sun":s.NightActive&&s.Night>=.5?"Moon "+N(s.SunElevation,"0")+"° · night":"Sun "+N(s.SunElevation,"0")+"°"+(s.NightActive?" · twilight":"");
 public static string SkyReadout(CompositionSettings s)=>LightReadout(s)+(s.Clouds?" · clouds "+N(s.CloudCoverage*100,"0")+"%":"");
 public static string RainWord(double v)=>v<.3?"light":v<.7?"moderate":"heavy";
 public static string WeatherReadout(CompositionSettings s)=>s.Weather==0?"Clear":"Rain · "+RainWord(s.RainIntensity)+(s.LightningActive?" · lightning":"")+(s.RainLens?" · lens drops":"");
 // Sun | Moon: the moon is the custom directional light with a night sky, dim cool light, soft shadows and a night relight (the bake's sky
 // share at "Map bounce", the map lamps kept). Choosing a light applies its starting values; every value stays editable and keyable.
 public static CompositionSettings LightSource(CompositionSettings s,bool moon)
 {
  var open=s;if(!s.CustomLighting){var sun=SceneKeyCatalog.RecordedSun();open=s with{CustomLighting=true,SunAzimuth=sun.Azimuth,SunElevation=Math.Clamp(sun.Elevation,-10,90)};}
  return moon?open with{Night=1,SunIntensity=.32,SunWarmth=-.7,SunAngularSize=2.5,SkyIntensity=.45,BakedBounce=.1,SunElevation=Math.Max(open.SunElevation,25)}
   :open with{Night=0,SunIntensity=1,SunWarmth=0,SunAngularSize=.5357,SkyIntensity=1,BakedBounce=1};
 }
 // The looks set light, sky and clouds only; exposure (manual or auto) stays as the user left it.
 public static readonly string[] Times=["Day","Dusk","Night","Dark day"];
 public static CompositionSettings TimeOfDay(CompositionSettings s,int which)=>which switch
 {
  0=>LightSource(s,false) with{SunElevation=Math.Max(SceneKeyCatalog.RecordedSun().Elevation,40),SunWarmth=.05},
  1=>LightSource(s,false) with{SunElevation=3,SunWarmth=.85,SunIntensity=.9,SunAngularSize=1.2,SkyIntensity=.6,BakedBounce=.55,Night=.15,Clouds=true,CloudCoverage=Math.Max(s.Clouds?s.CloudCoverage:0,.42)},
  // Dark day: the night light on a daytime sky, so the map stays dark and moody under a bright sky with the sun still visible.
  3=>LightSource(s,true) with{Night=0,SkyIntensity=1,SunElevation=38},
  _=>LightSource(s,true) with{SunElevation=38,Stars=Math.Max(s.Stars,.6)}
 };
 public static readonly string[] WeatherLooks=["Drizzle","Rain","Storm"];
 public static CompositionSettings WeatherLook(CompositionSettings s,int which)=>which switch
 {
  0=>s with{Weather=1,RainIntensity=.25,RainWind=1,Wetness=.55,Puddles=.25,Ripples=.6,Splashes=.35,Lightning=false,Clouds=true,CloudCoverage=Math.Max(s.Clouds?s.CloudCoverage:0,.7)},
  1=>s with{Weather=1,RainIntensity=.6,RainWind=2,Wetness=.85,Puddles=.55,Ripples=1,Splashes=.6,Lightning=false,Clouds=true,CloudCoverage=Math.Max(s.Clouds?s.CloudCoverage:0,.85)},
  _=>s with{Weather=1,RainIntensity=1,RainWind=7,Wetness=1,Puddles=.8,Ripples=1.5,Splashes=1,Lightning=true,LightningInterval=9,LightningStrength=1.5,Clouds=true,CloudCoverage=.95}
 };
 internal static CompositionSettings ResetClouds(CompositionSettings s){var d=new CompositionSettings();return s with{Clouds=false,CloudCoverage=d.CloudCoverage,CloudBaseM=d.CloudBaseM,CloudWindSpeed=d.CloudWindSpeed,CloudWindDirection=d.CloudWindDirection,CloudSoftness=d.CloudSoftness,CloudShadows=d.CloudShadows};}
 internal static CompositionSettings ResetWeather(CompositionSettings s){var d=new CompositionSettings();return s with{Weather=0,RainIntensity=d.RainIntensity,RainWind=d.RainWind,RainWindDirection=d.RainWindDirection,Wetness=d.Wetness,Puddles=d.Puddles,Ripples=d.Ripples,Splashes=d.Splashes,Lightning=false,LightningInterval=d.LightningInterval,LightningStrength=d.LightningStrength,LightningSeed=d.LightningSeed,LightningCue=d.LightningCue,RainLens=false,RainLensAmount=d.RainLensAmount,RainLensDropSize=d.RainLensDropSize};}
 internal static CompositionSettings ResetSkyLight(CompositionSettings s){var d=new CompositionSettings();return s with{SkyIntensity=d.SkyIntensity,Night=0,Stars=d.Stars,MoonSize=d.MoonSize};}
}

static class AtmosphereEdits
{
 // Copies the atmosphere fields (Reset look, Reset sun and Reset fog keep them).
 internal static CompositionSettings WithAtmosphereOf(this CompositionSettings to,CompositionSettings from)=>to with
 {
  Clouds=from.Clouds,CloudCoverage=from.CloudCoverage,CloudBaseM=from.CloudBaseM,CloudWindSpeed=from.CloudWindSpeed,CloudWindDirection=from.CloudWindDirection,CloudSoftness=from.CloudSoftness,CloudShadows=from.CloudShadows,
  Night=from.Night,Stars=from.Stars,MoonSize=from.MoonSize,Weather=from.Weather,RainIntensity=from.RainIntensity,RainWind=from.RainWind,RainWindDirection=from.RainWindDirection,Wetness=from.Wetness,Puddles=from.Puddles,
  Ripples=from.Ripples,Splashes=from.Splashes,Lightning=from.Lightning,LightningInterval=from.LightningInterval,LightningStrength=from.LightningStrength,LightningSeed=from.LightningSeed,LightningCue=from.LightningCue,RainLens=from.RainLens,RainLensAmount=from.RainLensAmount,RainLensDropSize=from.RainLensDropSize,
  // Flower bloom is scene content, so the same resets keep it.
  Flowers=from.Flowers,FlowerSpecies=from.FlowerSpecies,FlowerReachM=from.FlowerReachM,FlowerGrowSpeed=from.FlowerGrowSpeed,FlowerDensity=from.FlowerDensity,FlowerSize=from.FlowerSize,FlowerHoldS=from.FlowerHoldS,FlowerClimbWalls=from.FlowerClimbWalls,FlowerSeed=from.FlowerSeed,
  ColourWave=from.ColourWave,ColourWaveMode=from.ColourWaveMode,ColourWaveRest=from.ColourWaveRest,ColourWaveSpeed=from.ColourWaveSpeed,ColourWaveReachM=from.ColourWaveReachM,ColourWaveSoftnessM=from.ColourWaveSoftnessM,ColourWaveHoldS=from.ColourWaveHoldS,ColourWaveGlow=from.ColourWaveGlow,Blood=from.Blood,BloodAmount=from.BloodAmount,BloodHoldS=from.BloodHoldS,BloodPoolSize=from.BloodPoolSize,BloodSplatterSize=from.BloodSplatterSize,BloodSplatterDensity=from.BloodSplatterDensity,BloodDropletSize=from.BloodDropletSize,BloodSplatterReachM=from.BloodSplatterReachM,BloodSeed=from.BloodSeed,BloodRed=from.BloodRed,BloodGreen=from.BloodGreen,BloodBlue=from.BloodBlue
 };
}

// Kill times that cue lightning (recorded): every kill, headshots, or each killer's 2nd and later kill within 3 s. Cached per active pack.
static class StormCues
{
 internal static readonly string[] Names=["Timer","Every kill","Headshots","Multi-kills"];
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MatchData,long[][]> cache=new();
 internal static long[] Times(int cue)
 {
  MatchData match;try{match=MatchData.LoadBundled();}catch(InvalidDataException){return [];}
  return cache.GetValue(match,m=>
  {
   var kills=m.Kills.OrderBy(k=>k.TimeMs).ToArray();
   long[] Multi()=>[..kills.Where(k=>kills.Any(o=>o.Killer==k.Killer&&o.TimeMs<k.TimeMs&&k.TimeMs-o.TimeMs<=3000)).Select(k=>k.TimeMs).Distinct()];
   return [[],[..kills.Select(k=>k.TimeMs).Distinct()],[..kills.Where(k=>k.Headshot).Select(k=>k.TimeMs).Distinct()],Multi()];
  })[Math.Clamp(cue,0,3)];
 }
}
