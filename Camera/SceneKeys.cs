using System.Text.Json;
using System.Text.Json.Serialization;
namespace ValorantMvm;

// Scene keys: Scene and Look properties keyed over replay time. Built over
// CompositionSettings. Tracks are sparse: only an animated
// property has one. Like After Effects, the first and last values hold outside the keyed span; a single key holds at all times.
// Inside the span floats and angles follow a cubic Bezier (angles wrap the shortest way unless a
// key turns the other way), colours blend in OKLab with one ease curve and Hold steps. Ease sides follow After Effects: a linear side
// stays linear and only a flat side eases (a missing side is flat once the other is active, so the Ease in and
// Ease out curves coincide). Handles sit at one third of the segment, so time stays linear inside a segment.
// Switches, choices and values that rebuild placement hold until the next key.
enum SceneKeyKind{Float,Angle,Colour,Switch,Choice,Step}
// A channel's switch in the panels: animating it turns that switch on for the project;
// a switch the user later turns off gates the keys again (Custom sun, Fog, Depth of field, manual focus).
enum SceneKeyGate{None,Sun,Fog,Lens,Focus,Clouds,Rain,AutoExposure,Flare,Blood,ColourWave}
sealed record SceneKeyChannel(string Id,string Label,string Group,SceneKeyKind Kind,double Min,double Max,SceneKeyGate Gate,string Mirrors,Func<CompositionSettings,double[]> Read,Func<CompositionSettings,double[],CompositionSettings> Write)
{
 public int Components=>Kind==SceneKeyKind.Colour?3:1;
 public bool Stepped=>Kind is SceneKeyKind.Switch or SceneKeyKind.Choice or SceneKeyKind.Step;
 public bool Same(double[] a,double[] b)=>a.Length==b.Length&&a.Zip(b).All(p=>Math.Abs(p.First-p.Second)<=1e-9*Math.Max(1,Math.Abs(p.First)));
}
static class SceneKeyEase
{
 public const string Linear="linear",Ease="ease",EaseIn="ease-in",EaseOut="ease-out",Smooth="smooth",Hold="hold",Default=Ease;
 public static readonly string[] All=[Ease,EaseIn,EaseOut,Linear,Smooth,Hold];
 public static string Label(string ease)=>ease switch{Linear=>"Linear",EaseIn=>"Ease in",EaseOut=>"Ease out",Smooth=>"Smooth (auto Bezier)",Hold=>"Hold",_=>"Ease in / out"};
 public const string Increasing="increasing",Decreasing="decreasing";
}
// One key: the value in model units (cm, EV, 0–1 colour), the ease of this key's sides, and for angles which way the segment leaving it
// turns (null = shortest; Clockwise = increasing, CounterClockwise = decreasing).
sealed class SceneKey
{
 [JsonRequired] public long TimeMs {get;set;}
 [JsonRequired] public double[] Value {get;set;}=[];
 [JsonRequired] public string Ease {get;set;}=SceneKeyEase.Default;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Turn {get;set;}
}
sealed class SceneKeyTrack
{
 [JsonRequired] public string Property {get;set;}="";
 [JsonRequired] public List<SceneKey> Keys {get;set;}=[];
}

static partial class SceneKeyCatalog
{
 static SceneKeyChannel F(string id,string label,string group,double min,double max,SceneKeyGate gate,string mirrors,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> write,SceneKeyKind kind=SceneKeyKind.Float)
  =>new(id,label,group,kind,min,max,gate,mirrors,s=>[read(s)],(s,v)=>write(s,v[0]));
 // Ids are stable file names. Ranges equal CompositionSettings.Validate.
 public static readonly SceneKeyChannel[] All=[
  F("sun.azimuth","Sun direction","Sun",-180,180,SceneKeyGate.Sun,"",s=>s.SunAzimuth,(s,v)=>s with{SunAzimuth=v},SceneKeyKind.Angle),
  F("sun.elevation","Sun elevation","Sun",-10,90,SceneKeyGate.Sun,"",s=>s.SunElevation,(s,v)=>s with{SunElevation=v}),
  F("sun.intensity","Sun intensity","Sun",0,8,SceneKeyGate.Sun,"",s=>s.SunIntensity,(s,v)=>s with{SunIntensity=v}),
  F("sun.warmth","Sun warmth","Sun",-1,1,SceneKeyGate.Sun,"",s=>s.SunWarmth,(s,v)=>s with{SunWarmth=v}),
  F("sun.softness","Sun softness","Sun",.1,10,SceneKeyGate.Sun,"",s=>s.SunAngularSize,(s,v)=>s with{SunAngularSize=v}),
  F("sun.bounce","Map bounce","Sun",0,1,SceneKeyGate.Sun,"",s=>s.BakedBounce,(s,v)=>s with{BakedBounce=v}),
  F("sky.fill","Sky fill light","Sky",0,4,SceneKeyGate.Sun,"",s=>s.SkyIntensity,(s,v)=>s with{SkyIntensity=v}),
  F("fog.density","Fog density","Fog",0,5,SceneKeyGate.Fog,"",s=>s.FogDensity,(s,v)=>s with{FogDensity=v}),
  new("fog.colour","Fog colour","Fog",SceneKeyKind.Colour,0,1,SceneKeyGate.Fog,"",s=>[s.FogRed,s.FogGreen,s.FogBlue],(s,v)=>s with{FogRed=v[0],FogGreen=v[1],FogBlue=v[2]}),
  F("fog.start","Fog start","Fog",0,100000,SceneKeyGate.Fog,"",s=>s.FogStartCm,(s,v)=>s with{FogStartCm=v}),
  F("fog.height","Fog height","Fog",-100000,100000,SceneKeyGate.Fog,"",s=>s.FogHeightCm,(s,v)=>s with{FogHeightCm=v}),
  F("fog.falloff","Fog falloff","Fog",0,4,SceneKeyGate.Fog,"",s=>s.FogHeightFalloff,(s,v)=>s with{FogHeightFalloff=v}),
  F("shafts.amount","Light shafts","Light shafts",0,20,SceneKeyGate.None,"",s=>s.ShaftAmount,(s,v)=>s with{ShaftAmount=v}),
  F("shafts.scatter","Shaft scattering","Light shafts",0,.95,SceneKeyGate.None,"",s=>s.ShaftScatter,(s,v)=>s with{ShaftScatter=v}),
  F("shafts.range","Shaft range","Light shafts",5,300,SceneKeyGate.None,"",s=>s.ShaftRangeM,(s,v)=>s with{ShaftRangeM=v}),
  F("dust.amount","Dust amount","Dust",0,5,SceneKeyGate.None,"",s=>s.DustAmount,(s,v)=>s with{DustAmount=v}),
  F("dust.size","Dust size","Dust",.2,10,SceneKeyGate.None,"",s=>s.DustSizeMm,(s,v)=>s with{DustSizeMm=v}),
  F("dust.brightness","Dust brightness","Dust",0,40,SceneKeyGate.None,"",s=>s.DustBrightness,(s,v)=>s with{DustBrightness=v}),
  F("dust.range","Dust range","Dust",1,40,SceneKeyGate.None,"",s=>s.DustRangeM,(s,v)=>s with{DustRangeM=v}),
  // Atmosphere pass: night, stars, the cloud layer and rain.
  F("sky.night","Night","Sky",0,1,SceneKeyGate.Sun,"",s=>s.Night,(s,v)=>s with{Night=v}),
  F("sky.stars","Stars","Sky",0,1,SceneKeyGate.None,"",s=>s.Stars,(s,v)=>s with{Stars=v}),
  F("clouds.coverage","Cloud coverage","Clouds",0,1,SceneKeyGate.Clouds,"",s=>s.CloudCoverage,(s,v)=>s with{CloudCoverage=v}),
  F("clouds.base","Cloud height","Clouds",50,5000,SceneKeyGate.Clouds,"",s=>s.CloudBaseM,(s,v)=>s with{CloudBaseM=v}),
  F("clouds.wind","Cloud wind","Clouds",0,60,SceneKeyGate.Clouds,"",s=>s.CloudWindSpeed,(s,v)=>s with{CloudWindSpeed=v}),
  F("clouds.direction","Cloud wind direction","Clouds",-180,180,SceneKeyGate.Clouds,"",s=>s.CloudWindDirection,(s,v)=>s with{CloudWindDirection=v},SceneKeyKind.Angle),
  F("clouds.softness","Cloud softness","Clouds",0,1,SceneKeyGate.Clouds,"",s=>s.CloudSoftness,(s,v)=>s with{CloudSoftness=v}),
  F("clouds.shadows","Cloud shadows","Clouds",0,1,SceneKeyGate.Clouds,"",s=>s.CloudShadows,(s,v)=>s with{CloudShadows=v}),
  F("rain.intensity","Rain intensity","Weather",0,1,SceneKeyGate.Rain,"",s=>s.RainIntensity,(s,v)=>s with{RainIntensity=v}),
  F("rain.wind","Rain wind","Weather",0,20,SceneKeyGate.Rain,"",s=>s.RainWind,(s,v)=>s with{RainWind=v}),
  F("rain.direction","Rain wind direction","Weather",-180,180,SceneKeyGate.Rain,"",s=>s.RainWindDirection,(s,v)=>s with{RainWindDirection=v},SceneKeyKind.Angle),
  F("rain.wetness","Wetness","Weather",0,1,SceneKeyGate.Rain,"",s=>s.Wetness,(s,v)=>s with{Wetness=v}),
  F("rain.puddles","Puddles","Weather",0,1,SceneKeyGate.Rain,"",s=>s.Puddles,(s,v)=>s with{Puddles=v}),
  F("rain.ripples","Ripples","Weather",0,2,SceneKeyGate.Rain,"",s=>s.Ripples,(s,v)=>s with{Ripples=v}),
  F("rain.splashes","Splashes","Weather",0,1,SceneKeyGate.Rain,"",s=>s.Splashes,(s,v)=>s with{Splashes=v}),
  F("rain.lightning","Lightning strength","Weather",0,4,SceneKeyGate.Rain,"",s=>s.LightningStrength,(s,v)=>s with{LightningStrength=v}),
  F("look.exposure","Exposure","Colour",-4,4,SceneKeyGate.None,"",s=>s.ExposureEv,(s,v)=>s with{ExposureEv=v}),
  F("look.temperature","Temperature","Colour",-1,1,SceneKeyGate.None,"",s=>s.Temperature,(s,v)=>s with{Temperature=v}),
  F("look.tint","Tint","Colour",-1,1,SceneKeyGate.None,"",s=>s.Tint,(s,v)=>s with{Tint=v}),
  F("look.contrast","Contrast","Colour",0,2,SceneKeyGate.None,"",s=>s.Contrast,(s,v)=>s with{Contrast=v}),
  F("look.saturation","Saturation","Colour",0,2,SceneKeyGate.None,"",s=>s.Saturation,(s,v)=>s with{Saturation=v}),
  F("look.white-world","White world","World style",0,1,SceneKeyGate.None,"",s=>s.WhiteWorldAmount,(s,v)=>s with{WhiteWorldAmount=v}),
  F("look.bloom","Bloom","Finish",0,2,SceneKeyGate.None,"",s=>s.Bloom,(s,v)=>s with{Bloom=v}),
  F("look.vignette","Vignette","Finish",0,1,SceneKeyGate.None,"",s=>s.Vignette,(s,v)=>s with{Vignette=v}),
  F("lens.focus","Focus distance","Depth of field",10,100000,SceneKeyGate.Focus,"",s=>s.FocusDistanceCm,(s,v)=>s with{FocusDistanceCm=v}),
  F("lens.aperture","Aperture","Depth of field",.4,32,SceneKeyGate.Lens,"",s=>s.ApertureFStop,(s,v)=>s with{ApertureFStop=v}),..ExtraChannels(),..SwitchChannels(),..MovementKeyCatalog.All,..EffectKeyCatalog.All];
 static readonly Dictionary<string,(SceneKeyChannel Channel,int Order)> byId=All.Select((c,i)=>(c,i)).ToDictionary(p=>p.c.Id,p=>(p.c,p.i),StringComparer.Ordinal);
 public static SceneKeyChannel? Find(string id)=>byId.TryGetValue(id,out var c)?c.Channel:ObjectKeyCatalog.Find(id);
 public static SceneKeyChannel Get(string id)=>Find(id)??throw new InvalidDataException($"Unknown scene key property \"{id}\".");
 public static int Order(string id)=>byId.TryGetValue(id,out var c)?c.Order:int.MaxValue;
 // Is the switch that lets this channel act on? (A channel whose switch is off keeps its keys; the panels say why nothing changes.)
 // Fog keys act only on the custom fog: without it (Scene › Reset fog) the renderers draw the map's own fog (GpuSceneEnvironment).
 public static bool GateOpen(CompositionSettings s,SceneKeyChannel c)=>c.Gate switch{SceneKeyGate.Sun=>s.CustomLighting,SceneKeyGate.Fog=>s.CustomFog&&s.FogEnabled,SceneKeyGate.Lens=>s.DepthOfField,SceneKeyGate.Focus=>s.DepthOfField&&!s.AutoFocus&&s.FocusTarget==0,SceneKeyGate.Clouds=>s.Clouds,SceneKeyGate.Rain=>s.Weather==1&&(!LightningChannel(c)||s.Lightning)&&(!LensChannel(c)||s.RainLens),SceneKeyGate.AutoExposure=>s.AutoExposure,SceneKeyGate.Flare=>s.LensFlare,SceneKeyGate.Blood=>s.Blood,SceneKeyGate.ColourWave=>s.ColourWave,_=>MovementKeyCatalog.GateOpen(s,c)};
 public static string? GateNote(CompositionSettings s,SceneKeyChannel c)=>c.Gate switch{SceneKeyGate.Sun=>"Custom sun is off: the recorded map sun is used",SceneKeyGate.Fog=>s.CustomFog?"Fog is off":"Custom fog is off: the map's own fog is used",SceneKeyGate.Lens=>"Depth of field is off",SceneKeyGate.Focus=>s.FocusTarget!=0?"Focus follows "+FocusTracking.Name(s.FocusTarget):"Continuous centre focus is on (or depth of field is off)",SceneKeyGate.Clouds=>"Clouds are off",SceneKeyGate.Rain=>s.Weather!=1?"Weather is off":LensChannel(c)?"Rain on lens is off":"Lightning is off",SceneKeyGate.AutoExposure=>"Auto exposure is off",SceneKeyGate.Flare=>"Lens flare is off",SceneKeyGate.Blood=>"Blood is off",SceneKeyGate.ColourWave=>"Colour wave is off",_=>MovementKeyCatalog.GateNote(s,c)};
 // Animating a sun or fog channel turns its switch on, as editing the same field does, but starts from what was on screen: the recorded
 // sun's direction at its own strength, the map fog's height, start and colour (its directional inscattering is not carried over).
 // A first key on a lens channel switches depth of field on (and manual focus, for the focus distance).
 // The fields OpenGate writes (both switches): a key that opened a switch is undone together with it (SceneGateChange).
 public static bool SameGates(CompositionSettings a,CompositionSettings b)=>CopyGates(a,b)==a;
 public static CompositionSettings CopyGates(CompositionSettings to,CompositionSettings from)=>MovementKeyCatalog.CopyGates(to with
 {
  CustomLighting=from.CustomLighting,SunAzimuth=from.SunAzimuth,SunElevation=from.SunElevation,SunIntensity=from.SunIntensity,SkyIntensity=from.SkyIntensity,SunWarmth=from.SunWarmth,BakedBounce=from.BakedBounce,
  CustomFog=from.CustomFog,FogEnabled=from.FogEnabled,FogDensity=from.FogDensity,FogHeightFalloff=from.FogHeightFalloff,FogHeightCm=from.FogHeightCm,FogStartCm=from.FogStartCm,FogRed=from.FogRed,FogGreen=from.FogGreen,FogBlue=from.FogBlue,
  Clouds=from.Clouds,Weather=from.Weather,Lightning=from.Lightning,RainLens=from.RainLens,AutoExposure=from.AutoExposure,LensFlare=from.LensFlare,Blood=from.Blood,ColourWave=from.ColourWave,DepthOfField=from.DepthOfField,AutoFocus=from.AutoFocus,FocusTarget=from.FocusTarget
 },from);
 public static CompositionSettings OpenGate(CompositionSettings s,SceneKeyChannel c)
 {
  switch(c.Gate)
  {
   case SceneKeyGate.Sun when !s.CustomLighting:{var sun=RecordedSun();return s with{CustomLighting=true,SunAzimuth=sun.Azimuth,SunElevation=Math.Clamp(sun.Elevation,-10,90),SunIntensity=1,SkyIntensity=1,SunWarmth=0,BakedBounce=1};}
   case SceneKeyGate.Fog when !s.CustomFog:
   {
    try{var f=SourceFog.Load(ReplayPacks.MapFor(ReplayPacks.Active)??throw new InvalidDataException("No active map."));return s with{CustomFog=true,FogEnabled=true,FogDensity=1,FogHeightFalloff=1,FogHeightCm=Math.Clamp(f.FogHeightCm,-100000,100000),FogStartCm=Math.Clamp(f.StartDistanceCm,0,100000),FogRed=Math.Clamp(f.Inscattering.R,0,1),FogGreen=Math.Clamp(f.Inscattering.G,0,1),FogBlue=Math.Clamp(f.Inscattering.B,0,1)};}
    catch(Exception){return s with{CustomFog=true,FogEnabled=true};}
   }
   case SceneKeyGate.Fog:return s with{FogEnabled=true};
   case SceneKeyGate.Clouds:return s with{Clouds=true};
   case SceneKeyGate.Rain:return s with{Weather=1,Lightning=s.Lightning||LightningChannel(c),RainLens=s.RainLens||LensChannel(c)};
   case SceneKeyGate.AutoExposure:return s with{AutoExposure=true};
   case SceneKeyGate.Flare:return s with{LensFlare=true};
   // A first key on a depth of field value switches the lens on; one on the focus distance also takes over from continuous focus.
   case SceneKeyGate.Lens:return s with{DepthOfField=true};
   case SceneKeyGate.Focus:return s with{DepthOfField=true,AutoFocus=false,FocusTarget=0};
   case SceneKeyGate.Blood:return s with{Blood=true};
   case SceneKeyGate.ColourWave:return s with{ColourWave=true};
   default:return MovementKeyCatalog.OpenGate(s,c);
  }
 }
 // Time-of-day looks, in the order of a day: exposure in EV, sun colour as warmth, fog as a multiple of the map fog.
 // The sun keeps its direction; Midday uses the recorded sun's elevation. No night look: the map's bake carries the recorded
 // daylight bounce and its lamps are not separable, so a believable night is not available.
 public static readonly string[] Looks=["Sunrise","Midday","Sunset","Twilight"];
 public static (string Id,double[] Value)[] Look(string name,double recordedElevation)
 {
  var i=Array.IndexOf(Looks,name);if(i<0)throw new ArgumentException("Unknown time-of-day look.",nameof(name));
  double[] exposure=[-.5,0,-.3,-1],elevation=[6,Math.Clamp(recordedElevation,20,85),9,1.5],warmth=[.55,0,.9,-.3],intensity=[.85,1,1.05,.5],sky=[.75,1,.8,.5],fog=[1.7,1,1.35,1.9],saturation=[1,1,1.1,.85];
  double[][] fogColour=[[226/255d,190/255d,170/255d],[184/255d,200/255d,214/255d],[226/255d,186/255d,130/255d],[150/255d,140/255d,184/255d]];
  return [("sun.elevation",[elevation[i]]),("sun.intensity",[intensity[i]]),("sun.warmth",[warmth[i]]),("sky.fill",[sky[i]]),("fog.density",[fog[i]]),("fog.colour",fogColour[i]),("look.exposure",[Math.Round(exposure[i],3)]),("look.saturation",[saturation[i]])];
 }
 // The active map's recorded sun as (azimuth, elevation) in the Scene panel's convention (GpuWorldRenderer.EnvironmentSunDirection inverted).
 static (double,double)? recordedSun;static MapPack? recordedSunMap;
 public static (double Azimuth,double Elevation) RecordedSun()
 {
  var map=ReplayPacks.MapFor(ReplayPacks.Active);if(ReferenceEquals(recordedSunMap,map)&&recordedSun is { } cached)return cached;recordedSunMap=map;
  try{var f=SourceLighting.Load(map??throw new InvalidDataException("No active map.")).SunDirectionNative;recordedSun=(CameraMath.Wrap(Math.Atan2(-f.Y,-f.X)*180/Math.PI),Math.Asin(Math.Clamp(-f.Z,-1,1))*180/Math.PI);}catch(Exception){recordedSun=(135d,45d);}
  return recordedSun.Value;
 }
}

// The sampler. Immutable once built; renderers share one instance per edit.
sealed class SceneKeyAnimation
{
 public static readonly SceneKeyAnimation Empty=new([]);
 enum Side{Linear,Flat,Auto,Step}
 sealed record Track(SceneKeyChannel Channel,long[] Times,double[][] Values,Side[] Left,Side[] Right,int[] Turn,double[] Unwrapped);
 readonly Track[] tracks;
 public bool IsEmpty=>tracks.Length==0;
 public int Count=>tracks.Length;
 public SceneKeyAnimation(IReadOnlyList<SceneKeyTrack> source)
 {
  tracks=[..source.Where(t=>t.Keys.Count>0).OrderBy(t=>SceneKeyCatalog.Order(t.Property)).Select(t=>
  {
   var c=SceneKeyCatalog.Get(t.Property);var keys=t.Keys.OrderBy(k=>k.TimeMs).ToArray();
   static (Side,Side) Sides(string ease)=>ease switch{SceneKeyEase.Linear=>(Side.Linear,Side.Linear),SceneKeyEase.EaseIn=>(Side.Flat,Side.Linear),SceneKeyEase.EaseOut=>(Side.Linear,Side.Flat),SceneKeyEase.Smooth=>(Side.Auto,Side.Auto),SceneKeyEase.Hold=>(Side.Linear,Side.Step),_=>(Side.Flat,Side.Flat)};
   var sides=keys.Select(k=>c.Stepped?(Side.Linear,Side.Step):Sides(k.Ease)).ToArray();var turn=keys.Select(k=>k.Turn==SceneKeyEase.Increasing?1:k.Turn==SceneKeyEase.Decreasing?2:0).ToArray();
   var unwrapped=new double[keys.Length];for(var i=0;i<keys.Length;i++)unwrapped[i]=c.Kind==SceneKeyKind.Colour?0:i>0&&c.Kind==SceneKeyKind.Angle?unwrapped[i-1]+AngleDelta(keys[i-1].Value[0],keys[i].Value[0],turn[i-1]):keys[i].Value[0];
   return new Track(c,[..keys.Select(k=>k.TimeMs)],[..keys.Select(k=>(double[])k.Value.Clone())],[..sides.Select(s=>s.Item1)],[..sides.Select(s=>s.Item2)],turn,unwrapped);
  })];
 }
 static double Normalize(double deg)=>double.IsFinite(deg)?Math.IEEERemainder(deg,360):0;
 // The signed turn in degrees from one angle to the next: the short way round, or the way the key asks for (1 counts up,
 // 2 counts down). A key that asks for a direction and lands on the same angle makes one whole turn that way.
 internal static double AngleDelta(double from,double to,int dir)
 {
  var shortest=Normalize(Normalize(to)-Normalize(from));
  return dir switch{1=>shortest>0?shortest:shortest+360,2=>shortest<0?shortest:shortest-360,_=>shortest};
 }
 // Cubic Bernstein with handle times at 1/3 and 2/3 (x(s)=s, so no time solve is needed).
 static double Bezier(double p0,double p1,double p2,double p3,double s){var u=1-s;return u*u*u*p0+3*u*u*s*p1+3*u*s*s*p2+s*s*s*p3;}
 // The value offset of key i's outgoing (right) or incoming (left) handle, in segment units of span = next - this.
 double Handle(Track t,int i,bool right,double span)
 {
  var side=right?t.Right[i]:t.Left[i];
  switch(side)
  {
   case Side.Flat:return 0;
   case Side.Auto when t.Channel.Kind!=SceneKeyKind.Colour:
   {
    // The smooth slope at a key is the monotone one: the weighted harmonic mean of the slopes of the two segments it joins, and
    // zero where those disagree in sign, so a smooth curve never swings past its keys. An end key takes the slope of its only
    // segment. The handle carries that slope over a third of the segment. Angles use their unwrapped values; a plain number
    // never leaves the property's range.
    var n=t.Times.Length;double Secant(int k)=>t.Times[k+1]>t.Times[k]?(t.Unwrapped[k+1]-t.Unwrapped[k])/(double)(t.Times[k+1]-t.Times[k]):0;
    double slope=0;
    if(n>=2&&i==0)slope=Secant(0);else if(n>=2&&i==n-1)slope=Secant(n-2);
    else if(n>=3){double before=t.Times[i]-t.Times[i-1],after=t.Times[i+1]-t.Times[i],rise=Secant(i-1),run=Secant(i);if(rise!=0&&run!=0&&rise>0==run>0)slope=3*(before+after)/((2*after+before)/rise+(after+2*before)/run);}
    var reach=right?(i+1<n?t.Times[i+1]-t.Times[i]:0):(i>0?t.Times[i]-t.Times[i-1]:0);var dv=(right?1:-1)*slope*reach/3;
    if(t.Channel.Kind==SceneKeyKind.Float){var v=t.Values[i][0];dv=Math.Clamp(v+dv,t.Channel.Min,t.Channel.Max)-v;}
    return dv;
   }
   case Side.Auto:return 0;
   default:return (right?1:-1)*span/3;
  }
 }
 // null = invalid time. Nonempty tracks hold their nearest endpoint outside the keyed span.
 double[]? Sample(Track t,double time)
 {
  var times=t.Times;var n=times.Length;if(!double.IsFinite(time))return null;
  if(time<=times[0])return (double[])t.Values[0].Clone();
  if(time>=times[n-1])return (double[])t.Values[n-1].Clone();
  var r=Array.BinarySearch(times,(long)Math.Floor(time));r=r>=0?r+1:~r;while(r<n&&times[r]<=time)r++;
  if(r>=n)return (double[])t.Values[n-1].Clone();if(r==0)return (double[])t.Values[0].Clone();
  var i=r-1;var a=t.Values[i];var b=t.Values[r];if(t.Right[i]==Side.Step||time==times[i])return (double[])a.Clone();
  var u=Math.Clamp((time-times[i])/(times[r]-times[i]),0,1);var c=t.Channel;
  switch(c.Kind)
  {
   case SceneKeyKind.Colour:
   {
    var e=Math.Clamp(Bezier(0,Handle(t,i,true,1),1+Handle(t,r,false,1),1,u),0,1);return Oklab.Lerp(a,b,e);
   }
   case SceneKeyKind.Angle:
   {
    var delta=AngleDelta(a[0],b[0],t.Turn[i]);var v=a[0]+Bezier(0,Handle(t,i,true,delta),delta+Handle(t,r,false,delta),delta,u);
    while(v>c.Max)v-=360;while(v<c.Min)v+=360;return [v];
   }
   default:return [Math.Clamp(Bezier(a[0],a[0]+Handle(t,i,true,b[0]-a[0]),b[0]+Handle(t,r,false,b[0]-a[0]),b[0],u),c.Min,c.Max)];
  }
 }
 public CompositionSettings Sample(CompositionSettings baseline,double timeMs)
 {
  var s=baseline;foreach(var t in tracks)if(Sample(t,timeMs) is { } v)s=t.Channel.Write(s,v);return s;
 }
 public EffectSwitches? SampleEffects(EffectSwitches baseline,long timeMs)
 {
  CompositionSettings? settings=null;
  foreach(var track in tracks)
   if(EffectKeyCatalog.IsEffect(track.Channel.Id)&&Sample(track,timeMs) is { } value)
    settings=track.Channel.Write(settings??new CompositionSettings{EffectKeys=baseline},value);
  return settings?.EffectKeys;
 }
 public double[]? SampleProperty(string id,double timeMs)=>tracks.FirstOrDefault(t=>t.Channel.Id==id) is { } t?Sample(t,timeMs):null;
 public bool Has(string id)=>tracks.Any(t=>t.Channel.Id==id);
 // The key times and values of a property that holds each value until its next key.
 internal (long[] Times,double[] Values)? Steps(string id)=>tracks.FirstOrDefault(t=>t.Channel.Id==id&&t.Channel.Stepped) is { } t?(t.Times,t.Unwrapped):null;
 // The first and last key times of one property, or null while it is not animated.
 public (long First,long Last)? Span(string id)=>tracks.FirstOrDefault(t=>t.Channel.Id==id) is { } t?(t.Times[0],t.Times[^1]):null;
}

// OKLab blend of sRGB 0–1 colours (Björn Ottosson).
static class Oklab
{
 static double ToLinear(double c)=>c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);
 static double ToSrgb(double c)=>Math.Clamp(c<=.0031308?12.92*c:1.055*Math.Pow(Math.Max(0,c),1/2.4)-.055,0,1);
 static (double L,double A,double B) From(double r,double g,double b)
 {
  r=ToLinear(r);g=ToLinear(g);b=ToLinear(b);var l=Math.Cbrt(.4122214708*r+.5363325363*g+.0514459929*b);var m=Math.Cbrt(.2119034982*r+.6806995451*g+.1073969566*b);var s=Math.Cbrt(.0883024619*r+.2817188376*g+.6299787005*b);
  return(.2104542553*l+.7936177850*m-.0040720468*s,1.9779984951*l-2.4285922050*m+.4505937099*s,.0259040371*l+.7827717662*m-.8086757660*s);
 }
 public static double[] Lerp(double[] a,double[] b,double t)
 {
  var p=From(a[0],a[1],a[2]);var q=From(b[0],b[1],b[2]);double L=p.L+(q.L-p.L)*t,A=p.A+(q.A-p.A)*t,B=p.B+(q.B-p.B)*t;
  var l=L+.3963377774*A+.2158037573*B;var m=L-.1055613458*A-.0638541728*B;var s=L-.0894841775*A-1.2914855480*B;l=l*l*l;m=m*m*m;s=s*s*s;
  return [ToSrgb(4.0767416621*l-3.3077115913*m+.2309699292*s),ToSrgb(-1.2684380046*l+2.6097574011*m-.3413193965*s),ToSrgb(-.0041960863*l-.7034186147*m+1.7076147010*s)];
 }
}

static class SceneKeyTracks
{
 public const int MaxKeys=1000;
 // Strict, like the rest of the project file: unknown properties, duplicates, unordered or out-of-range keys are refused, never repaired.
 public static void Validate(List<SceneKeyTrack>? tracks,long maxTimeMs)
 {
  if(tracks is null)return;if(tracks.Count==0)throw new InvalidDataException("SceneKeys must list at least one animated property (omit it when nothing is animated).");
  var seen=new HashSet<string>(StringComparer.Ordinal);
  foreach(var t in tracks)
  {
   if(t?.Keys is null||t.Property is null)throw new InvalidDataException("A scene key track is incomplete.");
   var c=SceneKeyCatalog.Find(t.Property)??throw new InvalidDataException($"Unknown scene key property \"{t.Property}\"; it may come from a newer build.");
   if(!seen.Add(t.Property))throw new InvalidDataException($"Scene key property \"{c.Label}\" is listed twice.");
   if(t.Keys.Count is <1 or >MaxKeys)throw new InvalidDataException($"{c.Label}: a scene key track holds 1–{MaxKeys} keys.");
   long previous=-1;
   foreach(var k in t.Keys)
   {
    if(k is null||k.TimeMs<0||k.TimeMs>maxTimeMs)throw new InvalidDataException($"{c.Label}: a key is outside the match.");
    if(k.TimeMs<=previous)throw new InvalidDataException($"{c.Label}: keys must be in time order, one per moment.");previous=k.TimeMs;
    if(k.Value is null||k.Value.Length!=c.Components)throw new InvalidDataException($"{c.Label}: a key value needs {c.Components} number{(c.Components==1?"":"s")}.");
    if(k.Value.Any(v=>!double.IsFinite(v)||v<c.Min||v>c.Max))throw new InvalidDataException($"{c.Label}: a key value is out of range ({c.Min}–{c.Max}).");
    if(c.Kind==SceneKeyKind.Choice&&k.Value[0]!=Math.Truncate(k.Value[0]))throw new InvalidDataException($"{c.Label}: a choice key needs a whole number.");
    if(!SceneKeyEase.All.Contains(k.Ease))throw new InvalidDataException($"{c.Label}: unknown ease \"{k.Ease}\".");
    if(k.Turn is not null&&(c.Kind!=SceneKeyKind.Angle||k.Turn is not (SceneKeyEase.Increasing or SceneKeyEase.Decreasing)))throw new InvalidDataException($"{c.Label}: Turn is only \"increasing\" or \"decreasing\" on the sun direction.");
   }
  }
 }
 static readonly JsonSerializerOptions Plain=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
 public static List<SceneKeyTrack> Copy(IEnumerable<SceneKeyTrack>? source)=>source is null?[]:JsonSerializer.Deserialize<List<SceneKeyTrack>>(JsonSerializer.Serialize(source,Plain),Plain)!;
 public static string Signature(IEnumerable<SceneKeyTrack> source)=>JsonSerializer.Serialize(source,Plain);
}

// Editing with its own undo history. Every edit is one step; a no-op is dropped.
// The first key on a sun or fog property opens its switch (SceneKeyCatalog.OpenGate). That key's undo step carries the change: Undo
// closes the switch and puts the values back, Redo opens it again, but only while those fields still hold what the step left there
// (a later edit of the sun or fog wins and is not overwritten).
sealed record SceneGateChange(CompositionSettings Before,CompositionSettings After,Func<CompositionSettings> Get,Action<CompositionSettings> Set)
{
 internal bool ObjectsChanged {get;init;}
 // A sidebar transaction can change baseline values and animation keys together. Restore only the fields this transaction owns,
 // so undoing a look never replaces unrelated object, movement or environment state.
 internal bool ValuesChanged {get;init;}
 internal Action? UndoValue {get;init;}internal Action? RedoValue {get;init;}
 internal bool ExternalChanged=>UndoValue is not null;
 static readonly System.Reflection.PropertyInfo[] ValueProperties=typeof(CompositionSettings).GetProperties(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic).Where(p=>p.CanRead&&p.CanWrite).ToArray();
 static bool SameValue(System.Reflection.PropertyInfo p,CompositionSettings a,CompositionSettings b)=>p.Name==nameof(CompositionSettings.Objects)?(a.Objects??[]).SequenceEqual(b.Objects??[]):Equals(p.GetValue(a),p.GetValue(b));
 internal static bool SameValues(CompositionSettings a,CompositionSettings b)=>ReferenceEquals(a,b)||ValueProperties.All(p=>SameValue(p,a,b));
 void SwapValues(CompositionSettings from,CompositionSettings to){var s=Get() with{};foreach(var p in ValueProperties)if(!SameValue(p,from,to))p.SetValue(s,p.GetValue(to));s.Validate();Set(s);}
 internal void Revert(){if(ExternalChanged){UndoValue!();return;}if(ValuesChanged)SwapValues(After,Before);else{Swap(After,Before);if(ObjectsChanged)SwapObjects(After,Before);}}internal void Reapply(){if(ExternalChanged){RedoValue!();return;}if(ValuesChanged)SwapValues(Before,After);else{Swap(Before,After);if(ObjectsChanged)SwapObjects(Before,After);}}
 void SwapObjects(CompositionSettings from,CompositionSettings to){var s=Get();if(JsonSerializer.Serialize(s.Objects??[])==JsonSerializer.Serialize(from.Objects??[]))Set(s with{Objects=SceneObjects.Copy(to.Objects)});}
 void Swap(CompositionSettings from,CompositionSettings to){var s=Get();if(!SceneKeyCatalog.SameGates(s,from))return;var next=SceneKeyCatalog.CopyGates(s,to);if(next==s)return;next.Validate();Set(next);}
}
sealed class SceneKeyEditor
{
 public const int UndoLimit=100;
 List<SceneKeyTrack> tracks=[];readonly List<(string Keys,SceneGateChange? Gate)> undo=[],redo=[];
 public SceneKeyAnimation Animation {get;private set;}=SceneKeyAnimation.Empty;
 public IReadOnlyList<SceneKeyTrack> Tracks=>tracks;
 public long MaxTimeMs {get;set;}=CineProjectStore.MaxTimeMs;
 public int Edits {get;private set;}
 public int KeyCount=>tracks.Sum(t=>t.Keys.Count);
 public bool CanUndo=>undo.Count>0;public bool CanRedo=>redo.Count>0;
 // Effects, audio and lens controls share the same chronological history as scene values and keys.
 public bool ChangeValue<T>(T before,T after,Action<T> set,string message,object? gesture=null)
 {
  if(EqualityComparer<T>.Default.Equals(before,after))return false;
  var s=RenderSettings.Composition;return Edit(message,_=>null,gesture,new(s,s,()=>RenderSettings.Composition,v=>RenderSettings.Composition=v){UndoValue=()=>set(before),RedoValue=()=>set(after)});
 }
 public string LastMessage {get;private set;}="";
 public event Action? Changed;
 public void Load(IEnumerable<SceneKeyTrack>? source){lastGesture=openGesture=null;tracks=SceneKeyTracks.Copy(source);undo.Clear();redo.Clear();Animation=new(tracks);Changed?.Invoke();}
 public List<SceneKeyTrack>? Export()=>tracks.Count==0?null:SceneKeyTracks.Copy(tracks);
 public SceneKeyTrack? Track(string id)=>tracks.FirstOrDefault(t=>t.Property==id);
 public bool IsAnimated(string id)=>Track(id) is not null;
 public SceneKey? KeyAt(string id,long t)=>Track(id)?.Keys.FirstOrDefault(k=>k.TimeMs==t);
 public long[] Times=>[..tracks.SelectMany(t=>t.Keys.Select(k=>k.TimeMs)).Distinct().Order()];
 static string Label(string id)=>SceneKeyCatalog.Find(id)?.Label??id;
 object? lastGesture;
 // The open drag's undo step: the state before it, the redo list it cleared and an undo entry it pushed past the limit (for CancelGesture).
 object? openGesture;string? gestureBefore;(string Keys,SceneGateChange? Gate)? gestureDropped;List<(string,SceneGateChange?)>? gestureRedo;
 // gesture: a drag's token. Consecutive edits with the same token are one undo step.
 bool Edit(string message,Func<List<SceneKeyTrack>,string?> change,object? gesture=null,SceneGateChange? gate=null)
 {
  var before=SceneKeyTracks.Signature(tracks);var next=SceneKeyTracks.Copy(tracks);var refused=change(next);if(refused is not null){LastMessage=refused;return false;}
  next.RemoveAll(t=>t.Keys.Count==0);foreach(var t in next)t.Keys.Sort((a,b)=>a.TimeMs.CompareTo(b.TimeMs));next.Sort((a,b)=>SceneKeyCatalog.Order(a.Property).CompareTo(SceneKeyCatalog.Order(b.Property)));
  SceneKeyTracks.Validate(next.Count==0?null:next,MaxTimeMs);
  if(SceneKeyTracks.Signature(next)==before&&gate?.ObjectsChanged!=true&&gate?.ValuesChanged!=true&&gate?.ExternalChanged!=true){LastMessage="No change.";return false;}
  var merge=gesture is not null&&Equals(gesture,lastGesture)&&undo.Count>0;lastGesture=gesture;
  if(!merge)
  {
   if(gesture is not null){openGesture=gesture;gestureBefore=before;gestureRedo=[..redo];}else{openGesture=null;gestureBefore=null;gestureRedo=null;}
   undo.Add((before,gate));gestureDropped=null;if(undo.Count>UndoLimit){gestureDropped=undo[0];undo.RemoveAt(0);}Edits++;
  }
  else if(gate is not null)
  {
   var original=undo[^1].Gate;
   undo[^1]=(undo[^1].Keys,original is null?gate:original with{After=gate.After,ValuesChanged=original.ValuesChanged||gate.ValuesChanged,RedoValue=gate.RedoValue??original.RedoValue});
  }
  redo.Clear();tracks=next;Animation=new(tracks);if(gate?.ObjectsChanged==true||gate?.ValuesChanged==true||gate?.ExternalChanged==true)gate.Reapply();LastMessage=message;Changed?.Invoke();return true;
 }
 // A cancelled drag (right-click or Esc): back to the keys from before it, its undo step withdrawn and the redo list it cleared restored.
 // Edits goes back down by one, so the studio's combined undo order drops the step too. False when the drag never changed a key.
 public bool CancelGesture(object token)
 {
  if(openGesture is null||!Equals(openGesture,token)||!Equals(lastGesture,token)||gestureBefore is null||gestureRedo is null||undo.Count==0)return false;
  if(undo[^1].Gate is { } valueEdit&&(valueEdit.ObjectsChanged||valueEdit.ValuesChanged||valueEdit.ExternalChanged))valueEdit.Revert();Restore(gestureBefore);undo.RemoveAt(undo.Count-1);if(gestureDropped is { } dropped)undo.Insert(0,dropped);redo.Clear();redo.AddRange(gestureRedo);Edits--;
  openGesture=null;lastGesture=null;gestureBefore=null;gestureDropped=null;gestureRedo=null;LastMessage="Drag cancelled.";Changed?.Invoke();return true;
 }
 static SceneKeyTrack Ensure(List<SceneKeyTrack> list,string id){var t=list.FirstOrDefault(x=>x.Property==id);if(t is null){t=new(){Property=id};list.Add(t);}return t;}
 public bool EditObjects(CompositionSettings before,CompositionSettings after,string message,string? removed=null,(string From,string To)? duplicate=null,object? gesture=null)
 {
  SceneObjects.Validate(after.Objects);if(JsonSerializer.Serialize(before.Objects??[])==JsonSerializer.Serialize(after.Objects??[])&&removed is null&&duplicate is null)return false;
  var gate=new SceneGateChange(before,after,()=>RenderSettings.Composition,s=>RenderSettings.Composition=s){ObjectsChanged=true};
  return Edit(message,list=>{if(removed is not null)list.RemoveAll(t=>ObjectKeyCatalog.Target(t.Property)==removed);if(duplicate is { } d)foreach(var t in SceneKeyTracks.Copy(list.Where(t=>ObjectKeyCatalog.Target(t.Property)==d.From))){t.Property=t.Property.Replace(d.From,d.To,StringComparison.Ordinal);list.Add(t);}return null;},gesture,gate);
 }
 // Writes (adds or replaces) keys at one moment; a replaced key keeps its ease and turn.
 public bool Put(IReadOnlyList<(string Id,double[] Value)> values,long timeMs,string? message=null,object? gesture=null,SceneGateChange? gate=null,string? ease=null)
 {
  if(values.Count==0&&gate?.ValuesChanged!=true)return false;
  return Edit(message??(values.Count==1?$"{Label(values[0].Id)} keyed at {TimelineInk.Clock(timeMs)}.":$"{values.Count} properties keyed at {TimelineInk.Clock(timeMs)}."),list=>
  {
   if(timeMs<0||timeMs>MaxTimeMs)return "Keys must be inside the match.";
   foreach(var (id,value) in values)
   {
    var c=SceneKeyCatalog.Get(id);var v=c.Kind==SceneKeyKind.Angle?[CameraMath.Wrap(value[0])]:c.Kind==SceneKeyKind.Switch?[value[0]>=.5?1d:0d]:c.Kind==SceneKeyKind.Choice?[Math.Clamp(Math.Round(value[0]),c.Min,c.Max)]:value.Select(x=>Math.Clamp(x,c.Min,c.Max)).ToArray();var t=Ensure(list,id);var k=t.Keys.FirstOrDefault(x=>x.TimeMs==timeMs);
    if(k is not null){k.Value=v;if(ease is not null)k.Ease=ease;}else{if(t.Keys.Count>=SceneKeyTracks.MaxKeys)return $"{c.Label} already has {SceneKeyTracks.MaxKeys} keys.";t.Keys.Add(new(){TimeMs=timeMs,Value=v,Ease=ease??SceneKeyEase.Default});}
   }
   return null;
  },gesture,gate);
 }
 public bool DeleteKey(string id,long timeMs)=>Edit($"{Label(id)} key at {TimelineInk.Clock(timeMs)} deleted.",list=>{var t=list.FirstOrDefault(x=>x.Property==id);return t is null||t.Keys.RemoveAll(k=>k.TimeMs==timeMs)==0?"No key there.":null;});
 public bool DeleteKeysAt(long timeMs)=>Edit($"Scene keys at {TimelineInk.Clock(timeMs)} deleted.",list=>list.Sum(t=>t.Keys.RemoveAll(k=>k.TimeMs==timeMs))==0?"No scene keys there.":null);
 public bool RemoveTrack(string id)=>Edit($"{Label(id)} is no longer animated; it follows its Scene/Look value.",list=>list.RemoveAll(t=>t.Property==id)==0?"Not animated.":null);
 public bool RemoveAll()=>Edit("Every scene key removed.",list=>{if(list.Count==0)return "Nothing is animated.";list.Clear();return null;});
 // id null: every property's key at that time; time null: every key of that property.
 public bool SetEase(string? id,long? timeMs,string ease)
 {
  if(!SceneKeyEase.All.Contains(ease))throw new ArgumentException("Unknown ease.",nameof(ease));
  return Edit($"{(id is null?"Scene keys":Label(id))}{(timeMs is { } at?" at "+TimelineInk.Clock(at):"")}: {SceneKeyEase.Label(ease).ToLowerInvariant()}.",list=>{var n=0;foreach(var t in list)if(id is null||t.Property==id)foreach(var k in t.Keys)if(timeMs is null||k.TimeMs==timeMs){k.Ease=ease;n++;}return n==0?"No keys to change.":null;});
 }
 public bool SetTurn(string id,long timeMs,string? turn)=>Edit("Sun turn direction set.",list=>{var k=list.FirstOrDefault(t=>t.Property==id)?.Keys.FirstOrDefault(x=>x.TimeMs==timeMs);if(k is null)return "No key there.";k.Turn=turn;return null;});
 // Retimes one property's key (id) or every key at that moment (id null). A collision with another key of the same property is refused.
 // Selections from the timeline, moved, eased, deleted or copied together as in After Effects.
 public bool MoveMany(IReadOnlyCollection<(string Id,long Time)> items,long delta)
 {
  if(delta==0||items.Count==0){LastMessage="No change.";return false;}var first=items.Min(k=>k.Time);var last=items.Max(k=>k.Time);delta=Math.Clamp(delta,-first,MaxTimeMs-last);if(delta==0){LastMessage="No change.";return false;}
  return Edit($"{items.Count} scene key{(items.Count==1?"":"s")} moved.",list=>
  {
   foreach(var t in list)
   {
    var chosen=t.Keys.Where(k=>items.Contains((t.Property,k.TimeMs))).ToArray();if(chosen.Length==0)continue;
    foreach(var k in chosen)if(t.Keys.Any(o=>!chosen.Contains(o)&&o.TimeMs==k.TimeMs+delta))return $"{Label(t.Property)} already has a key at {TimelineInk.Clock(k.TimeMs+delta)}.";
    foreach(var k in chosen)k.TimeMs+=delta;
   }
   return null;
  });
 }
 public bool SetEaseMany(IReadOnlyCollection<(string Id,long Time)> items,string ease)
 {
  if(!SceneKeyEase.All.Contains(ease))throw new ArgumentException("Unknown ease.",nameof(ease));
  return Edit($"{items.Count} scene key{(items.Count==1?"":"s")}: {SceneKeyEase.Label(ease).ToLowerInvariant()}.",list=>{var n=0;foreach(var t in list)foreach(var k in t.Keys)if(items.Contains((t.Property,k.TimeMs))){k.Ease=ease;n++;}return n==0?"No keys selected.":null;});
 }
 public bool DeleteMany(IReadOnlyCollection<(string Id,long Time)> items)=>Edit($"{items.Count} scene key{(items.Count==1?"":"s")} deleted.",list=>list.Sum(t=>t.Keys.RemoveAll(k=>items.Contains((t.Property,k.TimeMs))))==0?"No keys selected.":null);
 internal (string Id,long Offset,double[] Value,string Ease)[] CopyKeys(IReadOnlyCollection<(string Id,long Time)> items)
 {
  if(items.Count==0)return [];var first=items.Min(k=>k.Time);return [..tracks.SelectMany(t=>t.Keys.Where(k=>items.Contains((t.Property,k.TimeMs))).Select(k=>(t.Property,k.TimeMs-first,(double[])k.Value.Clone(),k.Ease)))];
 }
 public bool PasteKeys(IReadOnlyList<(string Id,long Offset,double[] Value,string Ease)> copied,long atMs)
 {
  if(copied.Count==0){LastMessage="Nothing copied.";return false;}
  return Edit($"{copied.Count} scene key{(copied.Count==1?"":"s")} pasted at {TimelineInk.Clock(atMs)}.",list=>
  {
   foreach(var c in copied)
   {
    var time=atMs+c.Offset;if(time>MaxTimeMs)return "The copied keys run past the end of the replay.";var t=list.FirstOrDefault(x=>x.Property==c.Id);if(t is null){t=new SceneKeyTrack{Property=c.Id};list.Add(t);}
    t.Keys.RemoveAll(k=>k.TimeMs==time);t.Keys.Add(new SceneKey{TimeMs=time,Value=(double[])c.Value.Clone(),Ease=c.Ease});
   }
   return null;
  });
 }
 public bool Move(string? id,long fromMs,long toMs)
 {
  toMs=Math.Clamp(toMs,0,MaxTimeMs);if(toMs==fromMs){LastMessage="No change.";return false;}
  return Edit($"Scene key{(id is null?"s":"")} moved to {TimelineInk.Clock(toMs)}.",list=>
  {
   var moved=0;
   foreach(var t in list)
   {
    if(id is not null&&t.Property!=id)continue;var k=t.Keys.FirstOrDefault(x=>x.TimeMs==fromMs);if(k is null)continue;
    if(t.Keys.Any(x=>x.TimeMs==toMs))return $"{Label(t.Property)} already has a key at {TimelineInk.Clock(toMs)}.";k.TimeMs=toMs;moved++;
   }
   return moved==0?"No key there.":null;
  });
 }
 public bool Undo(){lastGesture=openGesture=null;if(undo.Count==0){LastMessage="Nothing to undo.";return false;}var step=undo[^1];redo.Add((SceneKeyTracks.Signature(tracks),step.Gate));Restore(step.Keys);undo.RemoveAt(undo.Count-1);step.Gate?.Revert();LastMessage="Scene keys: undone.";Changed?.Invoke();return true;}
 public bool Redo(){lastGesture=openGesture=null;if(redo.Count==0){LastMessage="Nothing to redo.";return false;}var step=redo[^1];undo.Add((SceneKeyTracks.Signature(tracks),step.Gate));Restore(step.Keys);redo.RemoveAt(redo.Count-1);step.Gate?.Reapply();LastMessage="Scene keys: redone.";Changed?.Invoke();return true;}
 void Restore(string json){tracks=JsonSerializer.Deserialize<List<SceneKeyTrack>>(json)!;Animation=new(tracks);}
}
