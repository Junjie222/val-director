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
}
