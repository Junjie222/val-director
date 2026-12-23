using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Smoke zones: the subclasses of /Game/Characters/Global/Smoke/GameObject_NewSmokeZone_Parent (Clove GameObject_Smonk_NewSmoke and _PDS,
// Jett GameObject_Wushu_4_SmokeZone, Miks GameObject_Iris_E_Smoke). Their blueprint components draw nothing (the hollow vision blocker is
// hidden in game); the visuals are four phase effect containers on the class defaults. Recorded: spawn transform, spawn time and channel
// close. Native: SmokeDelayTime/SmokeDuration/SmokeContractDuration/SmokeEndTelegraphDuration, the FXC_SmokeStartTelegraph/IntroLoop/
// EndTelegraph/Outro classes, each FXC's Comp_FXC_SpawnParticle_Team ally/enemy template and spawn scale, its particle components and its
// InitialLifeSpan. Inferred (the ubergraph bytecode is not exported; the order comes from the function/timer names and from the recorded
// lifetimes, which equal delay + duration + contract): the start telegraph plays from spawn, the intro loop from SmokeDelayTime until
// SmokeDelayTime + SmokeDuration (its deactivation), the end telegraph SmokeEndTelegraphDuration before that and the outro from it. A recorded
// life more than 50 ms short of the native total (an early destroy) stops the loop at the recorded end with no end telegraph or outro.
// ExpandCurve/ContractCurve (SetSmokeScaleByPercentage) scale a component whose binding is not exported and are not applied to the visuals:
// the Cascade systems carry their own reveal (DynamicParameter dissolves) and outro. MVM_NATIVE_SMOKES_OFF=1 restores the earlier frames.
internal static partial class NativeVfxScene
{
 // Verification only: when non-zero, only that recorded actor's smoke zone / projectile effect is drawn (isolated same-camera on/off).
 internal static int SmokeOnly;
 internal sealed record SmokePhase(string Key,string Fxc,double Start,double Stop,double End,string? System,string Variant);
 internal static bool IsSmokeZone(NativeVfx.Actor actor)=>actor.Fxc?.ContainsKey("FXC_SmokeIntroLoop")==true&&actor.Scalars.ContainsKey("SmokeDuration");
 internal static IReadOnlyList<SmokePhase> SmokePhases(NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,bool? ally,out bool truncated)
 {
  truncated=false;var list=new List<SmokePhase>();if(!IsSmokeZone(actor))return list;
  double Sc(string n,double f)=>actor.Scalars.TryGetValue(n,out var v)?v:f;var delay=Sc("SmokeDelayTime",0);var duration=Sc("SmokeDuration",0);var contract=Sc("SmokeContractDuration",0);var endTelegraph=Sc("SmokeEndTelegraphDuration",0);
  var life=(o.EndMsExclusive-o.StartMs)/1000d;truncated=life<delay+duration+contract-.05;var loopEnd=truncated?Math.Min(delay+duration,life):delay+duration;
  foreach(var (key,start) in new[]{("FXC_SmokeStartTelegraph",0d),("FXC_SmokeIntroLoop",delay),("FXC_SmokeEndTelegraph",delay+duration-endTelegraph),("FXC_SmokeOutro",delay+duration)})
  {
   if(!actor.Fxc!.TryGetValue(key,out var path)||vfx.ActorFor(path) is not { } fxc)continue;if(truncated&&key is "FXC_SmokeEndTelegraph" or "FXC_SmokeOutro")continue;
   var span=fxc.Scalars.TryGetValue("InitialLifeSpan",out var s)&&s>0?s:double.PositiveInfinity;var loop=key=="FXC_SmokeIntroLoop";
   var spawner=fxc.Spawners?.FirstOrDefault();var system=spawner is null?fxc.Components.FirstOrDefault(c=>c.Type=="ParticleSystemComponent"&&c.Particle is not null)?.Particle:ally==false?spawner.Enemy??spawner.Ally:spawner.Ally??spawner.Enemy;
   list.Add(new(key,path,start,loop?loopEnd-start:span,loop?loopEnd+TailMs/1000d:start+span,system,spawner is null?"particle component":ally==false?"enemy template":ally==true?"ally template":"ally template (relation unknown)"));
  }
  return list;
 }
 static void AddSmokeZone(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,double age,Point3D eye,bool? ally,ICollection<string>? notes)
 {
  var phases=SmokePhases(vfx,actor,o,ally,out var truncated);if(phases.Count==0)return;var m0=Trs((Vector3D)Ue(o.LocationCm),new(o.PitchDeg,o.YawDeg,o.RollDeg),new(1,1,1));
  notes?.Add($"{o.ClassPath} #{o.ActorGuid}: smoke zone, recorded life {(o.EndMsExclusive-o.StartMs)/1000d:0.000} s{(truncated?" (shorter than the native timeline: loop stops at the recorded end)":"")}; phases "+string.Join(", ",phases.Select(p=>$"{p.Key}@{p.Start:0.##}s"))+" (order inferred)");
  var plain=PlainSmokeFor(vfx,actor,phases);
  if(plain is not null&&phases.FirstOrDefault(p=>p.Key=="FXC_SmokeIntroLoop") is { } loop)
  {
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: smoke materials not translated; plain ball of {plain.RadiusCm:0} cm ({plain.RadiusBasis})");
   AddPlainSmoke(parts,plain,m0.Transform(new Point3D()),plain.RadiusCm*PlainSmokeSize(actor,age,loop.Stop+loop.Start),eye,o.ClassPath+" / "+PlainSmokeMaterial);
  }
  for(var i=0;i<phases.Count;i++)
  {
   var ph=phases[i];var local=age-ph.Start;if(local<0||age>=ph.End||vfx.ActorFor(ph.Fxc) is not { } fxc)continue;var seed=o.ActorGuid*17+i+1;
   foreach(var s in fxc.Spawners??[])
   {
    var path=ally==false?s.Enemy??s.Ally:s.Ally??s.Enemy;if(vfx.System(path) is not { } system)continue;if(plain is not null)system=WithoutMeshes(system);var m=Trs(s.Offset,s.RotationDeg,s.Scale);m.Append(m0);
    AddSystem(parts,vfx,system,new(_=>m,local,ph.Stop,seed,o.ClassPath+" / "+ph.Key+" / "+s.Component),eye,false,ally,true);
   }
   foreach(var c in fxc.Components.Where(c=>c.Visible&&c.Type=="ParticleSystemComponent"))
   {
    if(vfx.System(c.Particle) is not { } system)continue;if(plain is not null)system=WithoutMeshes(system);var m=Trs(c.Location,c.RotationDeg,c.Scale);m.Append(m0);
    AddSystem(parts,vfx,system,new(_=>m,local,ph.Stop,seed*7919+c.Name.Length,o.ClassPath+" / "+ph.Key+" / "+c.Name),eye,false,ally,true);
   }
  }
 }
 // Projectile cosmetic effect (Comp_Projectile_CosmeticPlayEffectUntilTrigger's EffectClass, e.g. Jett's FXC_Wushu_4_SmokeProjectile): its
 // particle components ride the inferred flight from launch, deactivate at the recorded impact and stay for the FXC's EffectTailTime. Where
 // the FXC has a "Foe" component it is the enemy variant (inferred from the component names; the FXC script that picks it is not exported).
 static void AddProjectileEffects(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,Func<double,Matrix3D> at,double age,double stop,int seed,string source,Point3D eye,bool? ally)
 {
  if(actor.Fxc is null)return;
  foreach(var (key,path) in actor.Fxc.Where(x=>x.Key.StartsWith("EffectClass:",StringComparison.Ordinal)).OrderBy(x=>x.Key,StringComparer.Ordinal))
  {
   if(vfx.ActorFor(path) is not { } fxc)continue;var tail=fxc.Scalars.TryGetValue("EffectTailTime",out var tt)?tt:1.5;if(age>stop+tail)continue;
   var pscs=fxc.Components.Where(c=>c.Type=="ParticleSystemComponent"&&c.Visible&&c.Particle is not null).ToArray();var hasFoe=pscs.Any(c=>c.Name.Contains("Foe",StringComparison.OrdinalIgnoreCase));
   foreach(var c in pscs)
   {
    if(hasFoe&&c.Name.Contains("Foe",StringComparison.OrdinalIgnoreCase)!=(ally==false)||vfx.System(c.Particle) is not { } system)continue;var local=Trs(c.Location,c.RotationDeg,c.Scale);
    AddSystem(parts,vfx,system,new(s=>{var m=local;m.Append(at(s));return m;},age,stop,seed*31+c.Name.Length,source+" / "+key[12..]+" / "+c.Name),eye,false,ally,true);
   }
  }
 }
 // Deferred decals (the smoke floor rings/ripples on /Engine/EngineMeshes/ParticleCube): in the bundle only the eight decal materials carry
 // EBlendMode BLEND_Unlit (with DecalColor/DecalDynamicParameter parameters). Decals project onto the floor in game; projection is not
 // modelled, so smoke systems skip them rather than drawing the projection cube.
 static bool DeferredDecal(NativeVfx.Surface surface)=>surface.Blend.EndsWith("BLEND_Unlit",StringComparison.Ordinal);
 static double MeshRadius(NativeVfx.MeshData mesh)=>Math.Max(1e-3,Math.Max(mesh.Bounds.SizeX,Math.Max(mesh.Bounds.SizeY,mesh.Bounds.SizeZ))/2);
 // A smoke-family mesh particle. One-sided looks keep the triangles whose front faces the eye: the mesh loader swaps glTF Y/Z (a mirror), so
 // a glTF counter-clockwise front face has cross(b-a,c-a) pointing to its back in UE space. Per-part look slots: 9 the particle's dissolve
 // DynamicParameter (by its label Dissolve/AlphaDissolve/Bands/Y_Offset; Jett's unlabelled MainShape slot 0, whose other emitters label it
 // AlphaDissolve) and 1 (ScrollUV is not modelled), 10 TeamColor, 11 particle colour/alpha, 12 sphere centre (app space) and radius.
 internal static void AddSmokeMesh(List<Part> parts,NativeVfx.MeshSection section,Matrix3D world,NativeVfx.SmokeLook look,NativeVfx.Particle p,NativeVfx.Surface surface,Point3D center,double radius,Point3D eye,string source)
 {
  var n=section.Positions.Length;var normalMatrix=world;normalMatrix.OffsetX=normalMatrix.OffsetY=normalMatrix.OffsetZ=0;if(normalMatrix.HasInverse){normalMatrix.Invert();normalMatrix=Transpose(normalMatrix);}
  var pos=new Point3D[n];for(var i=0;i<n;i++)pos[i]=world.Transform(section.Positions[i]);var ix=section.Indices;var kept=new List<int>(ix.Length);
  for(var k=0;k+2<ix.Length;k+=3){var a=pos[ix[k]];if(!look.TwoSided&&Vector3D.DotProduct(Vector3D.CrossProduct(pos[ix[k+1]]-a,pos[ix[k+2]]-a),eye-a)>=0)continue;kept.Add(ix[k]);kept.Add(ix[k+1]);kept.Add(ix[k+2]);}
  if(kept.Count==0)return;var v=new float[n*12];
  for(var i=0;i<n;i++)
  {
   var nn=normalMatrix.Transform(section.Normals[i]);if(nn.LengthSquared>1e-12)nn.Normalize();var k=i*12;
   v[k]=(float)pos[i].X;v[k+1]=(float)pos[i].Y;v[k+2]=(float)pos[i].Z;v[k+3]=(float)nn.X;v[k+4]=(float)nn.Y;v[k+5]=(float)nn.Z;v[k+6]=(float)section.Uvs[i].X;v[k+7]=(float)section.Uvs[i].Y;v[k+8]=v[k+6];v[k+9]=v[k+7];v[k+10]=0;v[k+11]=-1;
  }
  // The material graph's own DynamicParameter names (bundle dynamic_names) say which particle value is which; without them the emitter's
  // labels are used. A graph with no dynamic parameters (Miks line layers) reads none, whatever the emitter writes.
  var e=p.Emitter;string[]? names=look.Dynamic??e.DynamicNames;int Index(params string[] keys)=>names is null?-1:Array.FindIndex(names,n=>keys.Any(k=>n.StartsWith(k,StringComparison.OrdinalIgnoreCase)));
  var prm=(float[])look.Params.Clone();float Dyn(int i,float fallback)=>p.Dynamic is { } dyn&&i>=0&&i<dyn.Length?(float)dyn[i]:fallback;
  prm[36]=Dyn(Index("Dissolve","AlphaDissolve","Y_Offset"),1);prm[37]=Dyn(Index("ShadowStrength"),1);prm[38]=Dyn(Index("Desaturation"),0);prm[39]=Dyn(Index("Time"),-1);prm[40]=p.Team.X;prm[41]=p.Team.Y;prm[42]=p.Team.Z;prm[43]=p.Team.W;prm[44]=(float)p.R;prm[45]=(float)p.G;prm[46]=(float)p.B;prm[47]=(float)Math.Max(0,p.A);
  prm[48]=(float)center.X;prm[49]=(float)-center.Y;prm[50]=(float)center.Z;prm[51]=(float)radius;
  var d=(center-eye).Length;var depth=look.Shell?-1:d>radius?d-radius:radius+d;
  parts.Add(new(Native(v),[..kept],surface,new((float)p.R,(float)p.G,(float)p.B),(float)Math.Clamp(p.A,0,1),false,false,"smoke",source,depth,false,new(look,prm)));
 }
 // --dump-native-vfx: every smoke zone active at timeMs with its phase table and, per live phase system, the emitters, live particles, the
 // smoke family of each mesh emitter's material and its dissolve value.
 internal static IReadOnlyList<object> SmokeReport(long timeMs)
 {
  var report=new List<object>();if(!Enabled)return report;var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var frame=new ReplayFrame(timeMs,new CameraPose(0,0,0,0,0,0,90),0,0,false,false,"dump");
  foreach(var o in data.PresentationWorldObjects.Where(o=>!o.PresentationAnchorOnly&&o.Kind=="world_object"&&timeMs>=o.StartMs&&timeMs<o.EndMsExclusive+TailMs))
  {
   if(vfx.ActorFor(o.ClassPath) is not { } actor||!IsSmokeZone(actor)&&!IsOmenSmokeZone(actor))continue;
   var ally=Ally(o,frame);bool truncated;var phases=IsOmenSmokeZone(actor)?OmenSmokePhases(actor,o,ally,out truncated):SmokePhases(vfx,actor,o,ally,out truncated);var age=(timeMs-o.StartMs)/1000d;
   report.Add(new{o.ActorGuid,o.ClassPath,o.StartMs,o.EndMsExclusive,Age=age,Truncated=truncated,Viewer=ally is null?"unknown":ally.Value?"ally":"enemy",Scalars=actor.Scalars.Where(x=>x.Key.StartsWith("Smoke",StringComparison.Ordinal)).ToDictionary(x=>x.Key,x=>x.Value),
    Curves=actor.CurveRefs?.Keys.ToArray(),Phases=phases.Select(ph=>{var live=age>=ph.Start&&age<ph.End;var system=vfx.System(ph.System);
     return new{ph.Key,ph.Fxc,ph.Start,ph.Stop,ph.End,ph.System,ph.Variant,Live=live,Emitters=live&&system is not null?vfx.Evaluate(system,age-ph.Start,o.ActorGuid,ph.Stop,ally:ally).GroupBy(x=>x.Emitter).Select(g=>{var look=vfx.SmokeLookFor(g.Key.Material);
      return new{g.Key.Index,g.Key.Name,g.Key.Kind,g.Key.Material,Family=look is null?null:NativeVfx.SmokeFamilyNames[look.Family],Live=g.Count(),Dynamic=g.First().Dynamic,Team=g.First().Team.ToString(),Size=g.First().Size.X};}).ToArray():null};}).ToArray()});
  }
  return report;
 }
}
