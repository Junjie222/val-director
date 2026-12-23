using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Colour wave (moment effects): on each recorded kill the picture drains to Rest saturation, then a sphere of colour spreads from the
// fallen body (Colour returns), or a sphere of grey spreads and recedes (Colour drains), with a soft glow at the
// front. AUTHORED art: only the kill time and the recorded position are replay data. Distance is straight-line, so a wave passes through
// walls. Pure function of replay time and settings, so scrubbing is exact. MVM_MOMENT_EFFECTS_OFF=1 removes it.
static class ColourWaves
{
 internal const int MaxWaves=8;internal const double DrainS=.25,FadeS=1;
 internal static readonly string[] Modes=["Colour returns","Colour drains"];
 internal readonly record struct Wave(Point3D Centre,double RadiusCm,double WidthCm,double Strength,int Mode,double Glow);
 internal static bool TestOnly=>Environment.GetEnvironmentVariable("MVM_COLOUR_WAVE")=="1";
 internal static double LifeS(CompositionSettings c)=>DrainS+c.ColourWaveReachM/c.ColourWaveSpeed+c.ColourWaveHoldS+FadeS;
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 internal static Wave? At(CompositionSettings c,Point3D centre,double seconds)
 {
  var life=LifeS(c);if(seconds<0||seconds>=life)return null;var envelope=Smooth(0,DrainS,seconds)*(1-Smooth(life-FadeS,life,seconds));if(envelope<=0)return null;
  var reach=c.ColourWaveReachM*100;var radius=Math.Min(reach,c.ColourWaveSpeed*100*Math.Max(0,seconds-DrainS));var glow=c.ColourWaveGlow*envelope*(1-Smooth(.8*reach,reach,radius));
  return new(centre,radius,Math.Max(10,c.ColourWaveSoftnessM*100),(1-c.ColourWaveRest)*envelope,c.ColourWaveMode,glow);
 }
 internal static IReadOnlyList<Wave> Active(CompositionSettings c,long timeMs)
 {
  if(!(c.ColourWave||TestOnly)||FlowerBloom.Disabled||!RecordedPlayers.Available)return [];var cfg=c.ColourWave?c:c with{ColourWave=true};
  MatchData match;RecordedPlayers players;try{match=MatchData.LoadBundled();players=RecordedPlayers.LoadBundled();}catch(InvalidDataException){return [];}
  var life=(long)Math.Ceiling(LifeS(cfg)*1000);var result=new List<Wave>();
  foreach(var k in match.Deaths.Where(k=>k.TimeMs<=timeMs&&timeMs<k.TimeMs+life).OrderByDescending(k=>k.TimeMs).ThenBy(k=>k.Victim))
  {
   // Centred on the fallen body (presentation pelvis after it settles, as flower bloom), else the last recorded position.
   Point3D? centre=players.BoneFrameAt(k.Victim,k.TimeMs+900,"Pelvis")?.Origin??match.Sample(k.Victim,k.TimeMs-50)?.NativeRootCm;if(centre is not { } c0)continue;
   if(At(cfg,c0,(timeMs-k.TimeMs)/1000d) is { } w)result.Add(w);if(result.Count==MaxWaves)break;
  }
  return result;
 }
 // Shader layout: A = centre xyz, radius cm; B = edge width cm, desaturation strength, mode (0 returns, 1 drains), glow.
 internal static (int Count,float[] A,float[] B) Uniforms(IReadOnlyList<Wave> waves)
 {
  var a=new float[MaxWaves*4];var b=new float[MaxWaves*4];
  for(var i=0;i<Math.Min(MaxWaves,waves.Count);i++){var w=waves[i];a[i*4]=(float)w.Centre.X;a[i*4+1]=(float)w.Centre.Y;a[i*4+2]=(float)w.Centre.Z;a[i*4+3]=(float)w.RadiusCm;b[i*4]=(float)w.WidthCm;b[i*4+1]=(float)w.Strength;b[i*4+2]=w.Mode;b[i*4+3]=(float)w.Glow;}
  return (Math.Min(MaxWaves,waves.Count),a,b);
 }
 internal static readonly float[] GlowColor=[1f,.72f,.42f];
}
