using System.Windows.Media.Media3D;
namespace ValorantMvm;

// --verify-native-vfx <new-dir> smokes (also part of "all"): native smoke zones (Clove, Miks, Jett). CPU: every recorded smoke class resolves to
// a native smoke zone, recorded lifetimes equal the native SmokeDelayTime + SmokeDuration + SmokeContractDuration, the phase order (start
// telegraph, intro loop, end telegraph, outro; inferred from names) at recorded times, the native dissolve DynamicParameters, the early
// destroyed instance, team variants, the graphs' DynamicParameter names, skipped floor decals and the off switch. GPU: one recorded instance
// per agent, isolated (only that smoke drawn), same-camera smoke on/off from outside (plus a wider review view) and from inside the shell,
// raster and traced, with raster/traced mean-colour and per-pixel agreement (also against the earlier display-space blend, saved as
// smokes-<agent>-outside-display-blend.png), Jett's N.V-weighted Fresnel reading against the earlier rim-weighted one (same camera,
// smokes-jett-outside-rim-reading.png); ally and enemy viewer frames from the same camera (smokes-<agent>-ally-view/enemy-view[-traced].png);
// deploy and dissipate stills for review. The "off" frames are the earlier
// presentation (no visible smoke), saved as before/after evidence. MVM_SMOKE_POSES=<earlier native-vfx-verification.json> reuses its cameras.
static partial class NativeVfxVerification
{
 static (double R,double G,double B,int N) MeanChanged(byte[] on,byte[] off,int threshold=6)
 {double r=0,g=0,b=0;var n=0;for(var i=0;i<Math.Min(on.Length,off.Length);i+=4)if(Math.Abs(on[i]-off[i])+Math.Abs(on[i+1]-off[i+1])+Math.Abs(on[i+2]-off[i+2])>threshold){r+=on[i+2];g+=on[i+1];b+=on[i];n++;}return n==0?(0,0,0,0):(r/n,g/n,b/n,n);}
 // Mean colour of raster and traced frames over the pixels both show the smoke changing (same camera and size): the smoke's own colour,
 // without the traced-only bounce light it adds to its surroundings.
 static ((double R,double G,double B) Raster,(double R,double G,double B) Traced,int N) MeanBoth(byte[] rOn,byte[] rOff,byte[] tOn,byte[] tOff,int threshold=6)
 {
  double[] a=new double[3],b=new double[3];var n=0;bool D(byte[] x,byte[] y,int i)=>Math.Abs(x[i]-y[i])+Math.Abs(x[i+1]-y[i+1])+Math.Abs(x[i+2]-y[i+2])>threshold;
  for(var i=0;i+3<Math.Min(Math.Min(rOn.Length,rOff.Length),Math.Min(tOn.Length,tOff.Length));i+=4)if(D(rOn,rOff,i)&&D(tOn,tOff,i)){for(var c=0;c<3;c++){a[c]+=rOn[i+2-c];b[c]+=tOn[i+2-c];}n++;}
  return n==0?(default,default,0):((a[0]/n,a[1]/n,a[2]/n),(b[0]/n,b[1]/n,b[2]/n),n);
 }
 // Per-pixel raster/traced agreement over the same shared smoke pixels: mean absolute channel difference and the 90th percentile of each
 // pixel's largest channel difference.
 static (double MeanAbs,int P90,int N) Agreement(byte[] rOn,byte[] rOff,byte[] tOn,byte[] tOff,int threshold=6)
 {
  var worst=new List<int>();double sum=0;bool D(byte[] x,byte[] y,int i)=>Math.Abs(x[i]-y[i])+Math.Abs(x[i+1]-y[i+1])+Math.Abs(x[i+2]-y[i+2])>threshold;
  for(var i=0;i+3<Math.Min(Math.Min(rOn.Length,rOff.Length),Math.Min(tOn.Length,tOff.Length));i+=4)if(D(rOn,rOff,i)&&D(tOn,tOff,i)){int a=Math.Abs(rOn[i]-tOn[i]),b=Math.Abs(rOn[i+1]-tOn[i+1]),c=Math.Abs(rOn[i+2]-tOn[i+2]);worst.Add(Math.Max(a,Math.Max(b,c)));sum+=(a+b+c)/3d;}
  if(worst.Count==0)return(0,0,0);worst.Sort();return(sum/worst.Count,worst[(int)(worst.Count*.9)],worst.Count);
 }
 // How much scene detail shows through a smoke: the luminance gradient energy (|dx| + |dy|) of the frame with the smoke over that of the
 // frame without it, on the pixels a mask frame pair marks as smoke. Dense smoke hides the scene's edges (low ratio).
 static double DetailThrough(byte[] on,byte[] off,byte[] maskOn,byte[] maskOff,int width)
 {
  double Lum(byte[] p,int i)=>.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];double sOn=0,sOff=0;var height=Math.Min(on.Length,off.Length)/4/width;
  for(var y=0;y+1<height;y++)for(var x=0;x+1<width;x++)
  {
   var i=(y*width+x)*4;if(Math.Abs(maskOn[i]-maskOff[i])+Math.Abs(maskOn[i+1]-maskOff[i+1])+Math.Abs(maskOn[i+2]-maskOff[i+2])<=6)continue;
   double G(byte[] p)=>Math.Abs(Lum(p,i+4)-Lum(p,i))+Math.Abs(Lum(p,i+width*4)-Lum(p,i));sOn+=G(on);sOff+=G(off);
  }
  return sOff<=0?0:sOn/sOff;
 }
 static async Task SmokesAsync(StudioWindow w,string root,Dictionary<string,object> stats,Action<bool,string> Require,Func<Task> Settle,int spp)
 {
  var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();
  var zones=data.WorldObjects.Where(o=>o.Kind=="world_object"&&vfx.ActorFor(o.ClassPath) is { } a&&NativeVfxScene.IsSmokeZone(a)).ToList();var classes=zones.Select(o=>o.ClassPath.Split('/')[^1]).Distinct().ToArray();
  Require(new[]{"GameObject_Iris_E_Smoke","GameObject_Smonk_NewSmoke","GameObject_Smonk_NewSmoke_PDS","GameObject_Wushu_4_SmokeZone"}.All(classes.Contains)&&zones.All(o=>NativeVfxScene.SmokePhases(vfx,vfx.ActorFor(o.ClassPath)!,o,null,out _).Any(p=>p.Key=="FXC_SmokeIntroLoop"&&vfx.System(p.System) is not null)),
   "Every recorded smoke class (Clove NewSmoke and _PDS, Jett SmokeZone, Miks Iris_E_Smoke) resolves to its native phase effect containers and intro-loop particle system");
  var timing=zones.Select(o=>{var s=vfx.ActorFor(o.ClassPath)!.Scalars;var total=s["SmokeDelayTime"]+s["SmokeDuration"]+s["SmokeContractDuration"];return(Object:o,Total:total,Life:(o.EndMsExclusive-o.StartMs)/1000d);}).ToList();
  var matched=timing.Count(x=>Math.Abs(x.Life-x.Total)<=.05);
  stats["SmokeTiming"]=new{Instances=timing.Count,Matched=matched,Short=timing.Where(x=>x.Life<x.Total-.05).Select(x=>new{x.Object.ActorGuid,x.Object.ClassPath,x.Life,x.Total}).ToArray()};
  Require(matched>=timing.Count-1&&matched>=40,"Recorded smoke lifetimes equal the native SmokeDelayTime + SmokeDuration + SmokeContractDuration (within 50 ms; one early-destroyed instance)");
  AbilityData.Object Zone(int guid)=>zones.First(o=>o.ActorGuid==guid);var clove=Zone(20148);var miks=Zone(20124);var jett=Zone(20176);var cut=Zone(4692);
  IReadOnlyList<NativeVfxScene.Part> At(long t,int guid){NativeVfxScene.SmokeOnly=guid;try{return NativeVfxScene.World(new ReplayFrame(t,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"smoke-check"));}finally{NativeVfxScene.SmokeOnly=0;}}
  static bool Has(IReadOnlyList<NativeVfxScene.Part> parts,string key)=>parts.Any(p=>p.Source.Contains(" / "+key+" / ",StringComparison.Ordinal));
  static IEnumerable<NativeVfxScene.Part> Emitter(IReadOnlyList<NativeVfxScene.Part> parts,string key,string emitter)=>parts.Where(p=>p.Smoke is not null&&p.Source.Contains(" / "+key+" / ",StringComparison.Ordinal)&&p.Source.EndsWith(" / "+emitter,StringComparison.Ordinal));
  static float Dissolve(NativeVfxScene.Part p)=>p.Smoke!.Params[36];
  // Clove (SmokeDelayTime 1, SmokeDuration 13.5, SmokeEndTelegraphDuration 1.5, contract 0.5)
  var c1=At(clove.StartMs+400,clove.ActorGuid);var c2=At(clove.StartMs+1500,clove.ActorGuid);var c3=At(clove.StartMs+2747,clove.ActorGuid);var c4=At(clove.StartMs+13300,clove.ActorGuid);var c5=At(clove.StartMs+14650,clove.ActorGuid);var c6=At(clove.EndMsExclusive+1600,clove.ActorGuid);
  Require(Has(c1,"FXC_SmokeStartTelegraph")&&!Has(c1,"FXC_SmokeIntroLoop"),"Clove: 0.4 s after the recorded spawn only the start telegraph (SMO_E_Smoke-10m_Telegraph_PS) plays");
  var intro=Emitter(c2,"FXC_SmokeIntroLoop","CoverLayer_Intro").ToList();
  Require(intro.Count>0&&intro.All(p=>p.Shell&&Dissolve(p)>0&&Dissolve(p)<.7),"Clove: 0.5 s into the intro loop the CoverLayer_Intro shell is dissolving in (native Dissolve between 0 and 0.7)");
  Require(Emitter(c3,"FXC_SmokeIntroLoop","CoverLayer_Idle").Any(p=>p.Shell&&Dissolve(p)==1)&&c3.Count(p=>p.Smoke?.Look.Family==2)>=2,"Clove: during the loop the CoverLayer_Idle shell (Dissolve 1) and its stripe layers draw");
  Require(Has(c4,"FXC_SmokeEndTelegraph")&&Has(c4,"FXC_SmokeIntroLoop"),"Clove: the end telegraph (PS_SmokeWarn) plays SmokeEndTelegraphDuration before the loop ends");
  Require(Has(c5,"FXC_SmokeOutro")&&!Has(c5,"FXC_SmokeIntroLoop"),"Clove: after SmokeDelayTime + SmokeDuration the outro plays and the loop's kill-on-deactivate layers are gone");
  Require(!c6.Any(p=>p.Source.StartsWith(clove.ClassPath+" / FXC_",StringComparison.Ordinal)),"Clove: nothing of the smoke remains 1.6 s after the recorded destroy");
  var t1=At(cut.EndMsExclusive-60,cut.ActorGuid);var t2=At(cut.EndMsExclusive+40,cut.ActorGuid);
  Require(Has(t1,"FXC_SmokeIntroLoop")&&!t2.Any(p=>p.Source.StartsWith(cut.ClassPath+" / FXC_",StringComparison.Ordinal)),"Clove #4692 (recorded 8.19 s of a native 15 s): the loop stops at the recorded end with no telegraph or outro (inferred)");
  // Miks (SmokeDelayTime 1, SmokeDuration 16.25)
  var m1=At(miks.StartMs+440,miks.ActorGuid);var m2=At(miks.StartMs+1540,miks.ActorGuid);var m3=At(miks.StartMs+4140,miks.ActorGuid);var m4=At(miks.StartMs+17440,miks.ActorGuid);
  Require(Has(m1,"FXC_SmokeStartTelegraph")&&!Has(m1,"FXC_SmokeIntroLoop"),"Miks: 0.44 s after spawn only the start telegraph (IRIS_E_introSmoke_PS) plays");
  Require(Emitter(m2,"FXC_SmokeIntroLoop","Exterior_Sphere").Any(p=>Dissolve(p)>-1&&Dissolve(p)<1),"Miks: 0.54 s into the loop the exterior shell is revealing (native Dissolve between -1 and 1)");
  Require(Emitter(m3,"FXC_SmokeIntroLoop","Exterior_Sphere").Any(p=>p.Shell)&&Emitter(m3,"FXC_SmokeIntroLoop","Interior_Sphere").Any(p=>p.Shell)&&m3.Count(p=>p.Smoke?.Look.Family==5)>=1,"Miks: during the loop the exterior and interior shells and the sound-line layers draw");
  Require(Has(m4,"FXC_SmokeOutro")&&!m4.Any(p=>p.Smoke is not null&&p.Source.Contains(" / FXC_SmokeIntroLoop / ",StringComparison.Ordinal)),"Miks: the outro (IRIS_E_OutroSmoke_PS) replaces the loop's shells and line layers (infinite-lifetime mesh particles end at deactivation) after SmokeDelayTime + SmokeDuration");
  // Jett (no start telegraph; SmokeDelayTime 0, SmokeDuration 2.5)
  var j1=At(jett.StartMs+155,jett.ActorGuid);var j2=At(jett.StartMs+855,jett.ActorGuid);var j3=At(jett.StartMs+2655,jett.ActorGuid);
  Require(j1.Any(p=>p.Source.EndsWith("INTRO_SphereBurst",StringComparison.Ordinal))&&!j1.Any(p=>p.Source.EndsWith(" / WispSolid",StringComparison.Ordinal)),"Jett: 0.16 s after spawn the intro sphere burst plays before the core (WispSolid delay 0.6 s)");
  Require(Emitter(j2,"FXC_SmokeIntroLoop","WispSolid").Any(p=>p.Shell)&&Emitter(j2,"FXC_SmokeIntroLoop","DYNAMidLayerNoise").Any(),"Jett: after EmitterDelay the masked core (WispSolid) and the mid layer draw");
  Require(Has(j3,"FXC_SmokeOutro")&&!Emitter(j3,"FXC_SmokeIntroLoop","WispSolid").Any(),"Jett: after SmokeDuration the decay outro (Wushu_4_SmokeBall_Outro) replaces the core");
  // re-seek determinism, team variants, off switch
  var frame=new ReplayFrame(clove.StartMs+2747,new CameraPose(clove.LocationCm.X+650,clove.LocationCm.Y-500,clove.LocationCm.Z+300,0,0,0,70),0,0,false,false,"smoke-check");
  var first=NativeVfxScene.World(frame);NativeVfxScene.World(frame with{TimeMs=jett.StartMs+100});NativeVfxScene.World(frame with{TimeMs=10});
  Require(first.Any(p=>p.Smoke is not null)&&Signature(first)==Signature(NativeVfxScene.World(frame)),"Smoke parts re-seek to byte-identical geometry");
  var jettActor=vfx.ActorFor(jett.ClassPath)!;var foe=NativeVfxScene.SmokePhases(vfx,jettActor,jett,false,out _).First(p=>p.Key=="FXC_SmokeIntroLoop").System;var mate=NativeVfxScene.SmokePhases(vfx,jettActor,jett,true,out _).First(p=>p.Key=="FXC_SmokeIntroLoop").System;
  var cover=vfx.System("/Game/Characters/Smonk/S0/VFX/E/SMO_E_Smoke-10m_PS")!;var enemy=vfx.Evaluate(cover,2,7,ally:false).First(p=>p.Emitter.Name=="CoverLayer_Idle").Team;var friend=vfx.Evaluate(cover,2,7,ally:true).First(p=>p.Emitter.Name=="CoverLayer_Idle").Team;
  Require(foe?.EndsWith("/Wushu_4_SmokeBall_FOE",StringComparison.Ordinal)==true&&mate?.EndsWith("/Wushu_4_SmokeBall_ALLY",StringComparison.Ordinal)==true&&Math.Abs(enemy.X-1)<1e-4&&Math.Abs(enemy.Y)<1e-4&&Math.Abs(enemy.Z-.20071)<1e-4&&Math.Abs(enemy.W-.9)<1e-4&&friend.W==0,
   "Team variants: enemy viewers get the FOE templates and TeamColor DefaultEnemyColor (1, 0, 0.2007, 0.9); allies the ally templates and BaseColor (weight 0)");
  Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF","1");try{Require(!NativeVfxScene.World(frame).Any(p=>p.Smoke is not null||p.Source.Contains(" / FXC_Smoke",StringComparison.Ordinal)||p.Source.Contains("CosmeticPlayEffectUntilTrigger",StringComparison.Ordinal)),"MVM_NATIVE_SMOKES_OFF=1 removes every smoke zone and projectile cosmetic part");}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
  // material DynamicParameter names (the graphs' own, bundle dynamic_names): Clove's stripes read ShadowStrength/Desaturation/Time, Jett's layers
  // AlphaDissolve, Miks's line layers none
  static float[] Prm(IEnumerable<NativeVfxScene.Part> parts)=>parts.First().Smoke!.Params;
  var outer=Emitter(c3,"FXC_SmokeIntroLoop","Stripes").Where(p=>p.Smoke!.Look.Material.EndsWith("/SMO_E_Smoke-Stripes_MAT",StringComparison.Ordinal)).ToList();var inner=Emitter(c3,"FXC_SmokeIntroLoop","Stripes_Inside").ToList();
  var lines=Emitter(m3,"FXC_SmokeIntroLoop","OuterLines").ToList();var mid=Emitter(j2,"FXC_SmokeIntroLoop","DYNAMidLayerNoise").ToList();
  stats["SmokeDynamicNames"]=new{Stripes=outer.FirstOrDefault()?.Smoke!.Look.Dynamic,StripesParams=outer.Select(p=>p.Smoke!.Params[36..40]).ToArray(),StripesInsideParams=inner.Select(p=>p.Smoke!.Params[36..40]).FirstOrDefault(),
   MiksLines=lines.FirstOrDefault()?.Smoke!.Look.Dynamic,JettMidLayer=mid.FirstOrDefault()?.Smoke!.Look.Dynamic};
  Require(outer.Count>0&&inner.Count>0&&outer[0].Smoke!.Look.Dynamic is ["Dissolve","ShadowStrength(0.4)","Desaturation","Time"]&&outer.Any(p=>Math.Abs(p.Smoke!.Params[37]-.4f)<1e-4)&&Prm(inner)[37]==0&&Math.Abs(Prm(inner)[38]+.6f)<1e-4&&outer.All(p=>p.Smoke!.Params[39]>=0),
   "Clove's stripes take the graph's DynamicParameter names: ShadowStrength 0.4 on the outer stripe layer / 0 inside, Desaturation -0.6 inside, the emitter Time clock");
  Require(lines.Count>0&&lines.All(p=>p.Smoke!.Look.Dynamic is {Length:0}&&p.Smoke!.Params[36]==1)&&mid.Count>0&&mid[0].Smoke!.Look.Dynamic is ["AlphaDissolve",..],
   "Miks's line graph reads no DynamicParameter (the emitter's Bands curve is ignored); Jett's layers read slot 0 as AlphaDissolve");
  // deferred decals (smoke floor rings on the projection cube) are not drawn as cubes
  var decalEmitters=new[]{(Parts:c3,Name:"PROXY DECAL"),(Parts:m3,Name:"Decal"),(Parts:j2,Name:"DecalRing")};
  Require(decalEmitters.All(x=>!x.Parts.Any(p=>p.Source.EndsWith(" / "+x.Name,StringComparison.Ordinal))),"Smoke floor decals (Clove PROXY DECAL, Miks Decal, Jett DecalRing) are skipped, not drawn as their projection cubes");
  // texture sampling as the game does it (exported Texture2D SRGB/CompressionSettings): which reads decode sRGB, per look
  static (bool A,bool B,bool N,bool L) Decode(NativeVfx.SmokeLook l){var z=(int)l.Params[54];return((z&32)!=0,(z&64)!=0,(z&128)!=0,(z&256)!=0);}
  var looks=c3.Concat(m3).Concat(j2).Where(p=>p.Smoke is not null).Select(p=>p.Smoke!.Look).GroupBy(l=>l.Material).ToDictionary(g=>g.Key.Split('/')[^1],g=>g.First());
  stats["SmokeLooks"]=looks.Values.Select(l=>{var d=Decode(l);return new{l.Material,Family=NativeVfx.SmokeFamilyNames[l.Family],l.Parent,l.Shell,l.TwoSided,l.Clip,l.A,l.B,Lut=l.Lut,l.Noise,Decode=new{d.A,d.B,Noise=d.N,Lut=d.L},l.Roles};}).ToArray();
  bool Is(string m,bool? a=null,bool? b=null,bool? n=null,bool? l=null)=>looks.TryGetValue(m,out var look)&&Decode(look) is var d&&(a is null||d.A==a)&&(b is null||d.B==b)&&(n is null||d.N==n)&&(l is null||d.L==l);
  Require(Is("SMO_E_Smoke-CoverLayer_Idle_MI",false,false,false,true)&&Is("Jett_C_MidLayer_Mat_Inst",false,false,false)&&Is("Iris_E_SmokeProxy5_OuterLayer_MI",a:true,b:false)&&Is("IRIS_E_SmokeProxy5_Interior_MAT",a:true)&&Is("IRIS_E_SmokeProxy5_MI",a:false,b:true),
   "Smoke textures decode sRGB exactly where the exported Texture2D metadata says the game's sampler does: Clove's smoke/noise/dissolve textures and Jett's BlurAngle textures raw (SRGB off), the LUT rows, Miks's line mask, interior ripples and SRGB flow map decoded, Miks's TC_Grayscale ripples raw");
  // GPU: same camera, this smoke only, smoke on vs off (the earlier presentation), raster and traced
  async Task<(byte[] On,byte[] Off,int W,int H,int Parts)> Pair(long t)
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);w.SeekTo(t);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();var parts=w.Gpu.LastNativeVfxParts;
   Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF","1");w.SeekTo(t+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);w.SeekTo(t);await Settle();return(on.Pixels,off.Pixels,on.Width,on.Height,parts);
  }
  async Task<(byte[] On,byte[] Off)> Traced(){var on=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF","1");try{return(on,await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp));}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}}
  var poses=new Dictionary<string,CameraPose>();var colours=new Dictionary<string,object>();
  // MVM_SMOKE_POSES=<an earlier native-vfx-verification.json>: reuse its chosen outside cameras instead of searching (look iteration only)
  CameraPose? Reuse(string name)
  {
   if(Environment.GetEnvironmentVariable("MVM_SMOKE_POSES") is not { Length:>0 } file||!File.Exists(file))return null;
   using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));if(!doc.RootElement.TryGetProperty("Stats",out var st)||!st.TryGetProperty("smokes-"+name,out var e)||!e.TryGetProperty("Pose",out var q))return null;
   double D(string k)=>q.GetProperty(k).GetDouble();return new(D("X"),D("Y"),D("Z"),D("Yaw"),D("Pitch"),D("Roll"),D("Fov"));
  }
  try
  {
   w.SelectTab(0);
   foreach(var (name,o,t) in new[]{("clove",clove,clove.StartMs+2747),("miks",miks,miks.StartMs+4140),("jett",jett,jett.StartMs+1855)})
   {
    NativeVfxScene.SmokeOnly=o.ActorGuid;var c=o.LocationCm;var target=new Point3D(c.X,c.Y,c.Z+60);var best=(Pose:ReynaKitVerification.LookAt(new Point3D(c.X+650,c.Y-500,c.Z+300),target,70),Changed:-1);
    var tried=new List<(CameraPose Pose,int Changed)>();
    if(Reuse(name) is { } reused)best=(reused,0);
    else foreach(var (dx,dy,dz) in new[]{(650.0,-500.0,300.0),(-650.0,500.0,300.0),(500.0,650.0,300.0),(-500.0,-650.0,300.0),(800.0,0.0,450.0),(0.0,-800.0,450.0)})
    {var pose=ReynaKitVerification.LookAt(new Point3D(c.X+dx,c.Y+dy,c.Z+dz),target,70);w.SetFreePoseForChecks(pose);var r=await Pair(t);var changed=Changed(r.On,r.Off);tried.Add((pose,changed));if(changed>best.Changed)best=(pose,changed);}
    poses[name]=best.Pose;w.SetFreePoseForChecks(best.Pose);var outside=await Pair(t);var tracedOut=await Traced();
    // review: the smoke in its surroundings from 1.8x the distance, along the candidate direction whose wide view shows the most smoke,
    // raster and traced
    var wide=best.Pose;(byte[] On,byte[] Off,int W,int H,int Parts) wideR=([],[],0,0,0);
    if(Reuse(name+"-wide") is { } reusedWide){wide=reusedWide;w.SetFreePoseForChecks(wide);wideR=await Pair(t);}
    else
    {
     var wideBest=-1;
     foreach(var cand in tried.Count>0?tried:[(best.Pose,0)])
     {var pose=ReynaKitVerification.LookAt(target+(new Point3D(cand.Pose.X,cand.Pose.Y,cand.Pose.Z)-target)*1.8,target,70);w.SetFreePoseForChecks(pose);var r=await Pair(t);var changed=Changed(r.On,r.Off);if(changed>wideBest){wideBest=changed;wide=pose;wideR=r;}}
     w.SetFreePoseForChecks(wide);
    }
    var wideT=await Traced();stats["smokes-"+name+"-wide"]=new{Pose=wide,Changed=Changed(wideR.On,wideR.Off)};
    Save(wideR.On,wideR.W,wideR.H,Path.Combine(root,$"smokes-{name}-wide-on.png"));Save(wideR.Off,wideR.W,wideR.H,Path.Combine(root,$"smokes-{name}-wide-off.png"));Save(wideT.On,960,540,Path.Combine(root,$"smokes-{name}-wide-traced.png"));Save(wideT.Off,960,540,Path.Combine(root,$"smokes-{name}-wide-traced-off.png"));
    w.SetFreePoseForChecks(best.Pose);
    Save(outside.On,outside.W,outside.H,Path.Combine(root,$"smokes-{name}-outside-on.png"));Save(outside.Off,outside.W,outside.H,Path.Combine(root,$"smokes-{name}-outside-off.png"));Save(tracedOut.On,960,540,Path.Combine(root,$"smokes-{name}-outside-traced.png"));Save(tracedOut.Off,960,540,Path.Combine(root,$"smokes-{name}-outside-traced-off.png"));
    var inPose=ReynaKitVerification.LookAt(new Point3D(c.X,c.Y,c.Z+60),new Point3D(c.X+300,c.Y+40,c.Z+60),70);w.SetFreePoseForChecks(inPose);var inside=await Pair(t);var tracedIn=await Traced();
    Save(inside.On,inside.W,inside.H,Path.Combine(root,$"smokes-{name}-inside-on.png"));Save(inside.Off,inside.W,inside.H,Path.Combine(root,$"smokes-{name}-inside-off.png"));Save(tracedIn.On,960,540,Path.Combine(root,$"smokes-{name}-inside-traced.png"));Save(tracedIn.Off,960,540,Path.Combine(root,$"smokes-{name}-inside-traced-off.png"));
    int ro=Changed(outside.On,outside.Off),to=Changed(tracedOut.On,tracedOut.Off),ri=Changed(inside.On,inside.Off),ti=Changed(tracedIn.On,tracedIn.Off);var pixels=outside.W*outside.H;
    var mo=MeanChanged(outside.On,outside.Off);var mi=MeanChanged(inside.On,inside.Off);var mto=MeanChanged(tracedOut.On,tracedOut.Off);
    colours[name]=new{OutsideRaster=new{mo.R,mo.G,mo.B},InsideRaster=new{mi.R,mi.G,mi.B},OutsideTraced=new{mto.R,mto.G,mto.B}};
    stats["smokes-"+name]=new{o.ActorGuid,o.ClassPath,TimeMs=t,best.Pose,Parts=outside.Parts,RasterOutsideChanged=ro,TracedOutsideChanged=to,RasterInsideChanged=ri,TracedInsideChanged=ti,RasterPixels=pixels};
    Require(ro>=50000,$"{name}: from outside the native smoke changes at least 50,000 raster pixels (same camera, smoke on vs off)");
    Require(to>=12000,$"{name}: from outside the traced frame shows the native smoke (at least 12,000 changed pixels)");
    Require(ri>=pixels*7/10&&ti>=960*540*7/10,$"{name}: from inside the shell the smoke covers at least 70% of the raster and traced frames");
    var both=MeanBoth(outside.On,outside.Off,tracedOut.On,tracedOut.Off);stats["smokes-"+name+"-agreement"]=new{Raster=new{both.Raster.R,both.Raster.G,both.Raster.B},Traced=new{both.Traced.R,both.Traced.G,both.Traced.B},Pixels=both.N};
    Require(outside.W==960&&outside.H==540&&both.N>=40000&&Math.Max(Math.Abs(both.Raster.R-both.Traced.R),Math.Max(Math.Abs(both.Raster.G-both.Traced.G),Math.Abs(both.Raster.B-both.Traced.B)))<=30,
     $"{name}: raster and traced outside views agree on the smoke's mean colour where both show it (each channel within 30/255)");
    // pixel-level: the raster composite (backdrop-exact translucent layers) against the traced frame, and the earlier display-space blend
    var agree=Agreement(outside.On,outside.Off,tracedOut.On,tracedOut.Off);w.SetFreePoseForChecks(best.Pose);
    Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF","1");(byte[] On,byte[] Off,int W,int H,int Parts) earlier;try{earlier=await Pair(t);}finally{Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF",null);}
    var before=Agreement(earlier.On,outside.Off,tracedOut.On,tracedOut.Off);Save(earlier.On,earlier.W,earlier.H,Path.Combine(root,$"smokes-{name}-outside-display-blend.png"));
    stats["smokes-"+name+"-pixel-agreement"]=new{MeanAbs=Math.Round(agree.MeanAbs,2),agree.P90,Pixels=agree.N,DisplayBlendMeanAbs=Math.Round(before.MeanAbs,2),DisplayBlendP90=before.P90};
    Require(agree.N>=40000&&agree.P90<=16&&agree.MeanAbs<=8,$"{name}: raster matches the traced composite pixel by pixel where both show the smoke (90th percentile of the largest channel difference at most 16/255, mean at most 8/255)");
    Require(agree.P90<=before.P90+1&&agree.MeanAbs<=before.MeanAbs+.5,$"{name}: the linear raster composite agrees with the traced frame at least as well as the earlier display-space blend (MVM_SMOKE_LINEAR_BLEND_OFF=1)");
    if(name=="jett")
    {
     // Fresnel_Alpha(_B) reading: N.V-weighted (dense, soft-edged 3.4 m layers) against the earlier rim-weighted reading, same camera
     Environment.SetEnvironmentVariable("MVM_JETT_FRESNEL_RIM","1");(byte[] On,byte[] Off,int W,int H,int Parts) rim;try{rim=await Pair(t);}finally{Environment.SetEnvironmentVariable("MVM_JETT_FRESNEL_RIM",null);}
     Save(rim.On,rim.W,rim.H,Path.Combine(root,"smokes-jett-outside-rim-reading.png"));
     var dense=DetailThrough(outside.On,outside.Off,outside.On,outside.Off,outside.W);var rimDetail=DetailThrough(rim.On,outside.Off,outside.On,outside.Off,outside.W);stats["smokes-jett-fresnel-reading"]=new{DenseDetailThrough=Math.Round(dense,3),RimReadingDetailThrough=Math.Round(rimDetail,3)};
     Require(dense<=.5&&dense<=rimDetail*.6,"jett: with the N.V-weighted Fresnel_Alpha reading the 3.4 m layers hide the scene behind (scene edge energy through the smoke at most half the bare scene's and at most 0.6x the earlier rim-weighted reading's, MVM_JETT_FRESNEL_RIM=1)");
    }
    // team views, same camera: the smoke as an ally and as an enemy viewer sees it (verification override of the viewer relation; the
    // recorded viewer is an ally of all three owners). The enemy view swaps in the FOE templates and DefaultEnemyColor TeamColor.
    var team=new Dictionary<bool,(byte[] On,byte[] Off,int W,int H,int Parts)>();byte[] enemyTraced;w.SetFreePoseForChecks(best.Pose);
    try{foreach(var asAlly in new[]{true,false}){NativeVfxScene.ViewerAllyOverride=asAlly;team[asAlly]=await Pair(t);}enemyTraced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);}finally{NativeVfxScene.ViewerAllyOverride=null;}
    Save(team[true].On,team[true].W,team[true].H,Path.Combine(root,$"smokes-{name}-ally-view.png"));Save(team[false].On,team[false].W,team[false].H,Path.Combine(root,$"smokes-{name}-enemy-view.png"));Save(enemyTraced,960,540,Path.Combine(root,$"smokes-{name}-enemy-view-traced.png"));
    var allyMean=MeanChanged(team[true].On,team[true].Off);var enemyMean=MeanChanged(team[false].On,team[false].Off);var enemyTracedMean=MeanChanged(enemyTraced,tracedOut.Off);static double Red((double R,double G,double B,int N) m)=>m.R-(m.G+m.B)/2;
    var teamChanged=Changed(team[true].On,team[false].On);
    stats["smokes-"+name+"-team-views"]=new{ChangedPixels=teamChanged,Ally=new{allyMean.R,allyMean.G,allyMean.B,Redness=Math.Round(Red(allyMean),2)},Enemy=new{enemyMean.R,enemyMean.G,enemyMean.B,Redness=Math.Round(Red(enemyMean),2)},EnemyTraced=new{enemyTracedMean.R,enemyTracedMean.G,enemyTracedMean.B,Redness=Math.Round(Red(enemyTracedMean),2)},AllyParts=team[true].Parts,EnemyParts=team[false].Parts};
    Require(Changed(team[true].On,outside.On)<=team[true].W*team[true].H/500,$"{name}: the recorded viewer's frame is the ally view (the override reproduces it)");
    Require(teamChanged>=2000&&Red(enemyMean)>Red(allyMean)+2&&Red(enemyTracedMean)>Red(MeanChanged(tracedOut.On,tracedOut.Off))+2,$"{name}: an enemy viewer sees the FOE variant: same camera, at least 2,000 pixels change and the smoke reads redder (raster and traced)");
   }
   stats["SmokeColours"]=colours;
   // deploy and dissipate stills (raster on/off + traced) from each agent's chosen outside camera, for review
   var stills=new List<object>();
   foreach(var (name,agent,o,offset) in new[]{("clove-telegraph","clove",clove,550L),("clove-intro","clove",clove,1200L),("clove-outro","clove",clove,15300L),("miks-intro","miks",miks,1400L),("miks-outro","miks",miks,17700L),("jett-burst","jett",jett,300L),("jett-decay","jett",jett,2900L)})
   {
    NativeVfxScene.SmokeOnly=o.ActorGuid;w.SetFreePoseForChecks(poses[agent]);var r=await Pair(o.StartMs+offset);var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);
    Save(r.On,r.W,r.H,Path.Combine(root,$"smokes-{name}-on.png"));Save(traced,960,540,Path.Combine(root,$"smokes-{name}-traced.png"));stills.Add(new{Name=name,TimeMs=o.StartMs+offset,Changed=Changed(r.On,r.Off),r.Parts});
   }
   stats["SmokeStills"]=stills;
  }
  finally{NativeVfxScene.SmokeOnly=0;Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
 }
 // --verify-native-vfx <new-dir> smoke-modes (also part of "all"): the real multi-smoke frame, 902.5 s (Miks #20124 and #20136, Clove #20148,
 // Jett #20176 and #20206 live at once; every smoke drawn, nothing isolated), from the candidate camera that shows the most of them. Lit raster,
 // the raster export path (CaptureExportFrameAsync: the per-frame renderer of PNG/MP4 exports, 2x2 supersampled target) and traced, smoke on
 // and off; then the viewport's Material, Solid and Wireframe display modes from the same camera: no backdrop copy or dual-source blend outside
 // Lit, Material composites the smoke parts as ordinary straight-alpha materials (GpuWorldRenderer.SmokeAsMaterialForChecks), Solid and
 // Wireframe smoke pixels stay inside their flat-colour range, exports are byte-identical and ignore the viewport mode, and live captures
 // (repeats, the Material reference) differ only by the 4x MSAA viewport's own repeat noise (Noise).
 // Also measures the live viewport's GPU frame time with and without the smokes and the CPU cost of building the frame's VFX parts.
 static async Task SmokeModesAsync(StudioWindow w,string root,Dictionary<string,object> stats,Action<bool,string> Require,Func<Task> Settle,int spp)
 {
  var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();const long T=902500;
  var zones=data.WorldObjects.Where(o=>o.Kind=="world_object"&&T>=o.StartMs&&T<o.EndMsExclusive&&vfx.ActorFor(o.ClassPath) is { } a&&NativeVfxScene.IsSmokeZone(a)).OrderBy(o=>o.ActorGuid).ToList();
  int SmokeParts(int only){NativeVfxScene.SmokeOnly=only;try{return NativeVfxScene.World(new ReplayFrame(T,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"smoke-modes")).Count(p=>p.Smoke is not null);}finally{NativeVfxScene.SmokeOnly=0;}}
  var zoneParts=zones.ToDictionary(o=>o.ActorGuid.ToString(System.Globalization.CultureInfo.InvariantCulture),o=>SmokeParts(o.ActorGuid));
  Require(zones.Select(o=>o.ActorGuid).SequenceEqual(new[]{20124,20136,20148,20176,20206})&&zoneParts.Values.All(n=>n>0),"902.5 s: five recorded smoke zones are live at once (Miks #20124 and #20136, Clove #20148, Jett #20176 and #20206) and each draws native smoke parts");
  async Task<(byte[] Px,int W,int H,(int Linear,int BackdropCopies,int Plain) Draws)> Shot(bool smokes,int only=0)
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",smokes?null:"1");NativeVfxScene.SmokeOnly=only;
   try{await Settle();var c=await w.Gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height,w.Gpu.LastSmokeDraws);}finally{NativeVfxScene.SmokeOnly=0;Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
  }
  async Task<byte[]> Export(bool smokes){Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",smokes?null:"1");try{return await w.Gpu.CaptureExportFrameAsync(w.Current!,1280,720,CancellationToken.None,false);}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}}
  static object Rgb((double R,double G,double B,int N) m)=>new{R=Math.Round(m.R,1),G=Math.Round(m.G,1),B=Math.Round(m.B,1),Pixels=m.N};
  static double Gap((double R,double G,double B,int N) a,(double R,double G,double B,int N) b)=>Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));
  // Repeat captures of the live viewport (4x MSAA) are not bit-exact: they differ by at most 1/255 on a few dozen pixels, with or without
  // the smokes. Noise() accepts that much (at most 1/255 on at most 0.1% of the pixels); undefined or wrong blending differs far more.
  static (int N,int Max) Delta(byte[] a,byte[] b){int n=0,max=0;for(var i=0;i+3<Math.Min(a.Length,b.Length);i+=4){var d=Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])));if(d>0){n++;max=Math.Max(max,d);}}return(n,max);}
  static bool Noise((int N,int Max) d,byte[] frame)=>d.Max<=1&&d.N<=frame.Length/4/1000;
  static object Row((int N,int Max) d)=>new{Pixels=d.N,MaxDelta=d.Max};
  try
  {
   var cx=zones.Average(o=>o.LocationCm.X);var cy=zones.Average(o=>o.LocationCm.Y);var cz=zones.Average(o=>o.LocationCm.Z);var target=new Point3D(cx,cy,cz+150);
   w.SelectTab(0);w.SeekTo(T);w.SetViewportMode(ViewportDisplayMode.Lit);
   var tried=new List<object>();(CameraPose Pose,int Visible,int Changed,Dictionary<string,int> Zones)? best=null;
   foreach(var (dx,dy,dz) in new[]{(-2600.0,0.0,1400.0),(2600.0,0.0,1400.0),(0.0,-2600.0,1400.0),(0.0,2600.0,1400.0),(-1900.0,-1900.0,1900.0),(1900.0,1900.0,1900.0),(-1900.0,1900.0,1900.0),(1900.0,-1900.0,1900.0)})
   {
    var pose=ReynaKitVerification.LookAt(new Point3D(cx+dx,cy+dy,cz+dz),target,75);w.SetFreePoseForChecks(pose);var off=await Shot(false);var all=await Shot(true);var each=new Dictionary<string,int>();
    foreach(var o in zones){var one=await Shot(true,o.ActorGuid);each[o.ActorGuid.ToString(System.Globalization.CultureInfo.InvariantCulture)]=Changed(one.Px,off.Px);}
    var visible=each.Values.Count(n=>n>=1500);var changed=Changed(all.Px,off.Px);tried.Add(new{Pose=pose,Visible=visible,Changed=changed,Zones=each});
    if(best is null||visible>best.Value.Visible||visible==best.Value.Visible&&changed>best.Value.Changed)best=(pose,visible,changed,each);
   }
   var chosen=best!.Value;w.SetFreePoseForChecks(chosen.Pose);
   // Lit raster (the recorded presentation), all smokes
   var repeats=new Dictionary<string,object>();stats["SmokeModesRepeats"]=repeats;
   var litOn=await Shot(true);var litOn2=await Shot(true);var litOff=await Shot(false);var litOff2=await Shot(false);var litChanged=Changed(litOn.Px,litOff.Px);
   var litRepeat=Delta(litOn.Px,litOn2.Px);var litOffRepeat=Delta(litOff.Px,litOff2.Px);repeats["Lit"]=new{On=Row(litRepeat),Off=Row(litOffRepeat)};
   Save(litOn.Px,litOn.W,litOn.H,Path.Combine(root,"smoke-modes-lit-on.png"));Save(litOff.Px,litOff.W,litOff.H,Path.Combine(root,"smoke-modes-lit-off.png"));
   Require(chosen.Visible>=3&&litChanged>=30000,"Multi-smoke frame (Lit raster, same camera, smoke on vs off): at least three of the five smokes each change at least 1,500 pixels on their own, and together at least 30,000");
   Require(Noise(litRepeat,litOn.Px)&&Noise(litOffRepeat,litOff.Px),"Lit: repeat captures of the multi-smoke frame differ only by the live 4x MSAA viewport's own repeat noise (at most 1/255 on at most 0.1% of the pixels, as without the smokes)");
   Require(litOn.Draws.Linear>0&&litOn.Draws.BackdropCopies>0&&litOn.Draws.Plain==0,"Lit: the smoke parts take the linear HDR composite (backdrop copies for the one-sided translucent layers)");
   // raster export path at the smoke time (exports always render Lit)
   var ex1=await Export(true);var ex2=await Export(true);var exOff=await Export(false);byte[] exMaterial;
   w.SetViewportMode(ViewportDisplayMode.Material);try{await Settle();exMaterial=await Export(true);}finally{w.SetViewportMode(ViewportDisplayMode.Lit);}
   Save(ex1,1280,720,Path.Combine(root,"smoke-modes-export-on.png"));Save(exOff,1280,720,Path.Combine(root,"smoke-modes-export-off.png"));
   var exChanged=Changed(ex1,exOff);var exMean=MeanChanged(ex1,exOff);var litMean=MeanChanged(litOn.Px,litOff.Px);
   Require(ex1.SequenceEqual(ex2)&&exChanged>=litChanged,"Export path (CaptureExportFrameAsync, 1280x720, 2x2 supersampled): the multi-smoke frame renders deterministically and shows the smokes (at least as many changed pixels as the 960x540 viewport)");
   Require(Gap(exMean,litMean)<=16,"Export path: the smokes' mean colour matches the live Lit viewport's within 16/255 per channel (same camera)");
   Require(ex1.SequenceEqual(exMaterial),"Exports render the smokes identically whatever the viewport display mode (exported while the viewport shows Material)");
   // The deep target must not re-enter display-space smoke inversion/compositing.
   var hdr=await w.Gpu.CaptureDeepFrameAsync(w.Current!,640,360,FrameDepth.SceneLinear,CancellationToken.None,false);DeepFrame hdrOld;
   Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF","1");try{hdrOld=await w.Gpu.CaptureDeepFrameAsync(w.Current!,640,360,FrameDepth.SceneLinear,CancellationToken.None,false);}finally{Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF",null);}
   var hdrDelta=hdr.Linear!.Zip(hdrOld.Linear!).Max(x=>Math.Abs(x.First-x.Second));stats["SmokeHdrDisplayBlendDelta"]=hdrDelta;
   Require(hdrDelta<.00001,"Scene-linear smoke uses the same radiance composite independently of the display-only blend approximation switch");
   Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF","1");DeepFrame hdrOff;try{hdrOff=await w.Gpu.CaptureDeepFrameAsync(w.Current!,640,360,FrameDepth.SceneLinear,CancellationToken.None,false);}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
   Require(hdr.Linear!.Zip(hdrOff.Linear!).Count(x=>Math.Abs(x.First-x.Second)>.005)>1000,"Native smoke contributes measured radiance to the scene-linear output");
   var quality=RenderSettings.Quality;RenderSettings.Quality=1;
   try
   {
    var passSettings=new RenderPassSettings().With(RenderLayer.Effects,RenderPass.Beauty,true).With(RenderLayer.Effects,RenderPass.Matte,true).With(RenderLayer.Effects,RenderPass.Depth,true).With(RenderLayer.Effects,RenderPass.Normal,true);
    var sceneSmokeParts=NativeVfxScene.World(w.Current!).Where(p=>p.Smoke is not null).ToArray();
    foreach(var shell in new[]{true,false})
    {
     var sources=sceneSmokeParts.Where(p=>p.Shell==shell).Select(p=>p.Source).ToHashSet(StringComparer.Ordinal);
     Require(sources.Count>0,"The smoke pass fixture contains "+(shell?"opaque shell":"translucent")+" native sources");
     NativeVfxScene.SourceFilter=sources.Contains;
     try
     {
      var passOn=await w.Gpu.CapturePassesAsync(w.Current!,640,360,passSettings,CancellationToken.None,false);
      var effect=passOn.Layers[RenderLayer.Effects];var colour=effect.Beauty!;var visible=0;for(var i=0;i<colour.Length;i+=4)if(colour[i]+colour[i+1]+colour[i+2]>12)visible++;
      var coverage=effect.Matte!.Count(v=>v>128);stats["SmokeTracedEffects-"+shell]=new{Visible=visible,Coverage=coverage,Sources=sources.ToArray()};
      Save(colour,640,360,Path.Combine(root,"smoke-traced-effects-"+(shell?"shell":"translucent")+".png"));
      Require(visible>1000&&(!shell||coverage>1000),"Traced Effects beauty includes native smoke "+(shell?"opaque-shell coverage":"translucent radiance")+" from isolated source components");
      var surfaces=0;var valid=0;for(var i=0;i<640*360;i++)if(effect.Surface![i]>0){surfaces++;var n=effect.Normal!;var length=Math.Sqrt(n[i*3]*n[i*3]+n[i*3+1]*n[i*3+1]+n[i*3+2]*n[i*3+2]);if(Math.Abs(length-1)<.001&&float.IsFinite(effect.Depth![i])&&effect.Depth[i]>0&&passOn.EverythingGroups![i*4+3]>0)valid++;}
      stats["SmokeTracedData-"+shell]=new{Surfaces=surfaces,ValidDepthNormalEffectsGroup=valid};
      Require(shell?surfaces>1000&&valid>=surfaces*.99:surfaces==0,"Native smoke "+(shell?"opaque-shell data has finite depth, unit normals and Effects group IDs":"translucent data deliberately omits opaque depth and normals"));
     }
     finally{NativeVfxScene.SourceFilter=null;}
    }
   }
   finally{RenderSettings.Quality=quality;}
   // traced
   var tOn=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF","1");byte[] tOff;try{tOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
   Save(tOn,960,540,Path.Combine(root,"smoke-modes-traced-on.png"));Save(tOff,960,540,Path.Combine(root,"smoke-modes-traced-off.png"));
   var tChanged=Changed(tOn,tOff);var both=MeanBoth(litOn.Px,litOff.Px,tOn,tOff);var agree=Agreement(litOn.Px,litOff.Px,tOn,tOff);
   Require(tChanged>=12000&&both.N>=10000&&Math.Max(Math.Abs(both.Raster.R-both.Traced.R),Math.Max(Math.Abs(both.Raster.G-both.Traced.G),Math.Abs(both.Raster.B-both.Traced.B)))<=30,"Multi-smoke frame traced: the smokes show (at least 12,000 changed pixels) and agree with the raster frame's mean colour where both show them (each channel within 30/255)");
   // live cost: GPU frame time of the viewport (Lit, smokes on/off; the readback query lags one frame, so the first frames are skipped) and
   // the CPU time of building the frame's native VFX parts
   async Task<double> FrameMs(bool smokes)
   {
    Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",smokes?null:"1");
    try{var ms=new List<double>();for(var i=0;i<16;i++){await w.Gpu.CaptureGpuPixelsAsync();if(i>=4&&w.Gpu.LastGpuFrameMs>0)ms.Add(w.Gpu.LastGpuFrameMs);}ms.Sort();return ms.Count==0?0:Math.Round(ms[ms.Count/2],2);}
    finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);}
   }
   var gpuOn=await FrameMs(true);var gpuOff=await FrameMs(false);double gpuDisplayBlend;Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF","1");try{gpuDisplayBlend=await FrameMs(true);}finally{Environment.SetEnvironmentVariable("MVM_SMOKE_LINEAR_BLEND_OFF",null);}
   var cpu=new List<double>();var frameParts=NativeVfxScene.World(w.Current!);
   for(var i=0;i<7;i++){var sw=System.Diagnostics.Stopwatch.StartNew();NativeVfxScene.World(w.Current!);cpu.Add(sw.Elapsed.TotalMilliseconds);}cpu.Sort();
   Require(gpuOn>0&&gpuOff>0,"The live viewport's GPU frame time is measured with and without the smokes");
   // viewport display modes, same camera
   var modeRows=new List<object>();
   foreach(var mode in new[]{ViewportDisplayMode.Material,ViewportDisplayMode.Solid,ViewportDisplayMode.Wireframe})
   {
    w.SetViewportMode(mode);var name=mode.ToString().ToLowerInvariant();var on=await Shot(true);var on2=await Shot(true);var off=await Shot(false);var off2=await Shot(false);var changed=Changed(on.Px,off.Px);var repeat=Delta(on.Px,on2.Px);var offRepeat=Delta(off.Px,off2.Px);repeats[mode.ToString()]=new{On=Row(repeat),Off=Row(offRepeat)};var least=mode==ViewportDisplayMode.Wireframe?5000:20000;
    Save(on.Px,on.W,on.H,Path.Combine(root,$"smoke-modes-{name}-on.png"));Save(off.Px,off.W,off.H,Path.Combine(root,$"smoke-modes-{name}-off.png"));
    Require(changed>=least,$"{mode}: the smokes are on screen (same camera, smoke on vs off: at least {least:N0} changed pixels)");
    Require(Noise(repeat,on.Px)&&Noise(offRepeat,off.Px),$"{mode}: repeat captures with the smokes on screen differ only by the live viewport's repeat noise (at most 1/255 on at most 0.1% of the pixels, as without the smokes)");
    Require(on.Draws.Linear==0&&on.Draws.BackdropCopies==0&&(mode==ViewportDisplayMode.Material?on.Draws.Plain>0:on.Draws.Plain==0),
     $"{mode}: no smoke part uses the backdrop copy or the dual-source blend outside Lit "+(mode==ViewportDisplayMode.Material?"(each takes the plain straight-alpha blend)":"(the mode draws geometry only)"));
    object extra;
    if(mode==ViewportDisplayMode.Material)
    {
     GpuWorldRenderer.SmokeAsMaterialForChecks=true;byte[] reference;try{reference=(await Shot(true)).Px;}finally{GpuWorldRenderer.SmokeAsMaterialForChecks=false;}
     Save(reference,on.W,on.H,Path.Combine(root,"smoke-modes-material-reference.png"));var refDelta=Delta(on.Px,reference);extra=new{Reference=Row(refDelta)};
     Require(Noise(refDelta,on.Px),"Material: the smoke parts composite as ordinary straight-alpha materials do (against drawing them as ordinary materials: only the viewport's repeat noise, at most 1/255 on at most 0.1% of the pixels)");
    }
    else
    {
     var (cr,cg,cb)=mode==ViewportDisplayMode.Solid?(159,159,159):(141,192,225);var outside=ChangedWhere(on.Px,off.Px,(r,g,b)=>r>cr||g>cg||b>cb);extra=new{Bound=new[]{cr,cg,cb},OutsideRange=outside};
     Require(outside<=Math.Max(20,changed/2000),$"{mode}: the smoke pixels stay inside the mode's flat colour range ("+(mode==ViewportDisplayMode.Solid?"grey shading at most 0.62":"the wire colour (0.55, 0.75, 0.88)")+$" over what is behind: channels at most {cr}, {cg}, {cb}; no additive build-up)");
    }
    modeRows.Add(new{Mode=mode.ToString(),Changed=changed,Draws=new{on.Draws.Linear,on.Draws.BackdropCopies,on.Draws.Plain},Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(on.Px)),Extra=extra});
   }
   w.SetViewportMode(ViewportDisplayMode.Lit);
   stats["SmokeModes"]=new{TimeMs=T,ZoneSmokeParts=zoneParts,Pose=chosen.Pose,VisibleZones=chosen.Visible,ZonePixels=chosen.Zones,Candidates=tried,
    Lit=new{litOn.W,litOn.H,Changed=litChanged,Draws=new{litOn.Draws.Linear,litOn.Draws.BackdropCopies,litOn.Draws.Plain},Mean=Rgb(litMean)},
    Export=new{Width=1280,Height=720,Changed=exChanged,Mean=Rgb(exMean),MeanGapToLive=Math.Round(Gap(exMean,litMean),1)},
    Traced=new{Spp=spp,Changed=tChanged,Raster=new{both.Raster.R,both.Raster.G,both.Raster.B},Traced=new{both.Traced.R,both.Traced.G,both.Traced.B},SharedPixels=both.N,PixelMeanAbs=Math.Round(agree.MeanAbs,2),PixelP90=agree.P90},
    Cost=new{Viewport=$"{litOn.W}x{litOn.H}",GpuFrameMsSmokesOn=gpuOn,GpuFrameMsSmokesOff=gpuOff,GpuFrameMsSmokesDisplayBlend=gpuDisplayBlend,BackdropCopiesPerFrame=litOn.Draws.BackdropCopies,LinearSmokeDraws=litOn.Draws.Linear,CpuVfxPartsMsMedian=Math.Round(cpu[cpu.Count/2],2),Parts=frameParts.Count,SmokeParts=frameParts.Count(p=>p.Smoke is not null)},
    Modes=modeRows};
  }
  finally{NativeVfxScene.SmokeOnly=0;GpuWorldRenderer.SmokeAsMaterialForChecks=false;Environment.SetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF",null);w.SetViewportMode(ViewportDisplayMode.Lit);}
 }
}
