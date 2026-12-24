using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Blood (moment effects): on each recorded kill a dark pool spreads on the floor under the fallen body, and a splatter lands on the first
// surface behind the victim along the shot (killer eye to victim chest). AUTHORED art drawn onto the real map surfaces by both renderers,
// like flower bloom's grass ground. Only the kill time, killer and victim come from the replay; the shot line uses recorded positions and
// the surfaces are render-geometry rays (INFERRED). Pure function of replay time and settings. MVM_MOMENT_EFFECTS_OFF=1 removes it.
static class BloodFx
{
 internal const int MaxDecals=16;internal const double GrowS=1.6,FadeS=1.5,PoolCm=60,SplatterCm=42,MaxReachM=20;
 internal static bool TestOnly=>Environment.GetEnvironmentVariable("MVM_BLOOD")=="1";
 // Over Look > White world, blood keeps its red (raster and tracer stain the white map); =1 restores the bleached look. Read every frame.
 internal static bool WhiteWorldOff=>Environment.GetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF")=="1";
 internal readonly record struct Decal(Point3D Centre,Vector3D Normal,double RadiusCm,int Kind,double Strength);
 sealed record Placed(Point3D? Pool,Vector3D PoolNormal,Point3D? Splat,Vector3D SplatNormal,double SplatDistance);
 static readonly object gate=new();static readonly Dictionary<(int,long),Placed> placed=[];static object? boundRays,boundPack;
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 internal static double LifeS(CompositionSettings c)=>GrowS+c.BloodHoldS+FadeS;
 static Placed Place(WorldRays rays,MatchData match,RecordedPlayers players,MatchKill k)
 {
  Point3D? pool=null;Vector3D poolN=new(0,0,1);
  var pelvis=players.BoneFrameAt(k.Victim,k.TimeMs+900,"Pelvis")?.Origin??match.Sample(k.Victim,k.TimeMs)?.NativeRootCm;
  if(pelvis is { } p&&rays.Hit(p+new Vector3D(0,0,40),new(0,0,-1),260) is { } floor&&floor.Normal.Z>.6){pool=p+new Vector3D(0,0,40-floor.Distance);poolN=floor.Normal;}
  Point3D? splat=null;Vector3D splatN=default;var distance=double.PositiveInfinity;
  if(k.Killer>=0&&match.Sample(k.Killer,k.TimeMs) is { } killer&&match.Sample(k.Victim,k.TimeMs-30) is { } victim)
  {
   var eye=killer.NativeRootCm+new Vector3D(0,0,60);var chest=victim.NativeRootCm+new Vector3D(0,0,35);var dir=chest-eye;
   if(dir.Length>1){dir.Normalize();if(rays.Hit(chest,dir,MaxReachM*100) is { } wall){distance=wall.Distance;splat=chest+dir*distance;splatN=wall.Normal;}}
  }
  return new(pool,poolN,splat,splatN,distance);
 }
 internal static IReadOnlyList<Decal> Active(CompositionSettings c,long timeMs)
 {
  if(!(c.Blood||TestOnly)||FlowerBloom.Disabled||!RecordedPlayers.Available||WorldRays.Current is not { } rays)return [];var cfg=c.Blood?c:c with{Blood=true};
  MatchData match;RecordedPlayers players;try{match=MatchData.LoadBundled();players=RecordedPlayers.LoadBundled();}catch(InvalidDataException){return [];}
  var life=(long)Math.Ceiling(LifeS(cfg)*1000);var result=new List<Decal>();
  lock(gate)
  {
   var reach=cfg.BloodSplatterReachM*100;
   if(!ReferenceEquals(boundRays,rays)||!ReferenceEquals(boundPack,ReplayPacks.Active)){placed.Clear();boundRays=rays;boundPack=ReplayPacks.Active;}
   foreach(var k in match.Deaths.Where(k=>k.TimeMs<=timeMs&&timeMs<k.TimeMs+life).OrderByDescending(k=>k.TimeMs).ThenBy(k=>k.Victim))
   {
    if(!placed.TryGetValue((k.Victim,k.TimeMs),out var at))placed[(k.Victim,k.TimeMs)]=at=Place(rays,match,players,k);
    var s=(timeMs-k.TimeMs)/1000d;var fade=1-Smooth(LifeS(cfg)-FadeS,LifeS(cfg),s);var amount=cfg.BloodAmount;
    // Pools spread as the body settles (slow, easing out); splatter lands with the shot.
    // A reach key gates the cached nearest hit instead of casting rays again at each frame.
    if(at.SplatDistance<=reach&&at.Splat is { } w)result.Add(new(w,at.SplatNormal,Math.Round(SplatterCm*cfg.BloodSplatterSize*Math.Sqrt(amount)*Smooth(0,.12,s)),1,fade));
    if(at.Pool is { } p)result.Add(new(p,at.PoolNormal,Math.Round(PoolCm*cfg.BloodPoolSize*Math.Sqrt(amount)*(1-Math.Exp(-Math.Max(0,s-.5)/.7))),0,fade));
    if(result.Count>=MaxDecals)break;
   }
  }
  return result.Where(d=>d.RadiusCm>=1&&d.Strength>0).Take(MaxDecals).ToList();
 }
 // Shader uBloodLook: x, y = pattern offset from the seed (0 for seed 0), z = splatter density (0.5 = the original), w = droplet scale.
 internal static float[] Look(CompositionSettings c)=>[(float)(c.BloodSeed*12.9898%4096),(float)(c.BloodSeed*78.233%4096),(float)c.BloodSplatterDensity,(float)c.BloodDropletSize];
 // The stain multiplied into a lit surface (raster, and both renderers over White world).
 internal static float[] Stain(CompositionSettings c)=>[(float)c.BloodRed,(float)c.BloodGreen,(float)c.BloodBlue];
 // The path tracer's blood base colour: the original dark red for the default stain, else the stain at the same depth.
 internal static float[] TracedBase(CompositionSettings c)=>Math.Abs(c.BloodRed-.42)<.003&&Math.Abs(c.BloodGreen-.035)<.003&&Math.Abs(c.BloodBlue-.04)<.003?[.09f,.004f,.005f]:[(float)(c.BloodRed*.09/.42),(float)(c.BloodGreen*.09/.42),(float)(c.BloodBlue*.09/.42)];
 // Shader layout: A = centre xyz, radius cm; B = surface normal xyz, kind*10 + strength (0..1).
 internal static (int Count,float[] A,float[] B) Uniforms(IReadOnlyList<Decal> decals)
 {
  var a=new float[MaxDecals*4];var b=new float[MaxDecals*4];var n=Math.Min(MaxDecals,decals.Count);
  for(var i=0;i<n;i++){var d=decals[i];a[i*4]=(float)d.Centre.X;a[i*4+1]=(float)d.Centre.Y;a[i*4+2]=(float)d.Centre.Z;a[i*4+3]=(float)d.RadiusCm;b[i*4]=(float)d.Normal.X;b[i*4+1]=(float)d.Normal.Y;b[i*4+2]=(float)d.Normal.Z;b[i*4+3]=(float)(d.Kind*10+Math.Clamp(d.Strength,0,1));}
  return (n,a,b);
 }
}
