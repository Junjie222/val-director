using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// A smoke zone whose native smoke materials have no translation here (any agent whose smoke was not looked at yet): one plain grey ball of
// the smoke's own size, so that a smoke never becomes a bare card, a white ball or nothing. Native: the radius (the widest mesh the smoke's
// own loop effect draws, else the radius of its end warning), the delay, growing, holding and closing times and the team colour its
// particles carry. Everything about its surface is a stand-in. The smoke's sprites still draw; its untranslated meshes do not.
internal static partial class NativeVfxScene
{
 internal const string PlainSmokeMaterial="plain smoke";internal const double PlainSmokeRadiusCm=410;
 internal sealed record PlainSmoke(double RadiusCm,string RadiusBasis,System.Numerics.Vector4 Team);
 static readonly ConditionalWeakTable<NativeVfx,Dictionary<string,PlainSmoke?>> plainSmokes=new();static readonly ConditionalWeakTable<NativeVfx.ParticleSystemData,NativeVfx.ParticleSystemData> withoutMeshes=new();
 // MVM_PLAIN_SMOKES=1: every smoke zone as the plain ball, for comparing its size with a translated smoke.
 static readonly bool plainSmokesOnly=Environment.GetEnvironmentVariable("MVM_PLAIN_SMOKES")=="1";
 internal static NativeVfx.ParticleSystemData WithoutMeshes(NativeVfx.ParticleSystemData system)=>withoutMeshes.GetValue(system,s=>s with{Emitters=[..s.Emitters.Where(e=>e.Kind!="mesh")]});
 static IEnumerable<string?> MeshMaterials(NativeVfx vfx,NativeVfx.Emitter e)=>[..e.NamedMaterials??[],e.Material,..vfx.MeshSlots(e.Mesh)];
 // null = the smoke's own materials are translated.
 internal static PlainSmoke? PlainSmokeFor(NativeVfx vfx,NativeVfx.Actor actor,IReadOnlyList<SmokePhase> phases)
 {
  var known=plainSmokes.GetOrCreateValue(vfx);lock(known)if(known.TryGetValue(actor.Path,out var cached))return cached;
  var loop=phases.FirstOrDefault(p=>p.Key=="FXC_SmokeIntroLoop");var system=vfx.System(loop?.System);PlainSmoke? plain=null;
  if(plainSmokesOnly||system is null||!system.Emitters.Any(e=>e.Kind=="mesh"&&MeshMaterials(vfx,e).Any(m=>vfx.SmokeLookFor(m) is not null)))
  {
   double radius=0;var team=default(System.Numerics.Vector4);var scale=loop is not null&&vfx.ActorFor(loop.Fxc)?.Spawners?.FirstOrDefault() is { } s?Math.Max(s.Scale.X,Math.Max(s.Scale.Y,s.Scale.Z)):1;
   if(system is not null)foreach(var age in new[]{.5,1.5,3})foreach(var p in vfx.Evaluate(system,age,1,double.PositiveInfinity))
   {
    if(p.Team.W>0)team=p.Team;if(p.Emitter.Kind!="mesh"||vfx.Mesh(p.Emitter.Mesh) is not { } mesh)continue;var r=Math.Max(p.Size.X,Math.Max(p.Size.Y,p.Size.Z))*scale*MeshRadius(mesh);if(r is >100 and <2000)radius=Math.Max(radius,r);
   }
   var basis="widest mesh of the smoke's own effect";
   if(radius==0){radius=phases.Select(p=>vfx.ActorFor(p.Fxc)?.Scalars.GetValueOrDefault("Extra Triangle Radius")??0).Max();basis="radius of the smoke's end warning";}
   if(radius is not(>100 and <2000)){radius=PlainSmokeRadiusCm;basis="usual smoke radius, none in the data";}
   plain=new(radius,basis,team);
  }
  lock(known)return known[actor.Path]=plain;
 }
 // Grows after the zone's delay, holds, and closes when the zone ends.
 internal static double PlainSmokeSize(NativeVfx.Actor actor,double age,double loopEnd)
 {
  double Time(string name,double fallback)=>actor.Scalars.TryGetValue(name,out var v)&&v>0?v:fallback;return PlainSmokeSize(actor.Scalars.GetValueOrDefault("SmokeDelayTime"),Time("SmokeExpandDuration",.5),Time("SmokeContractDuration",.5),age,loopEnd);
 }
 static double PlainSmokeSize(double delay,double expand,double contract,double age,double loopEnd)
 {var open=Math.Clamp((age-delay)/expand,0,1);var shut=Math.Clamp((age-loopEnd)/contract,0,1);return (1-(1-open)*(1-open)*(1-open))*(1-shut*shut);}
 // A smoke no effect set of this match carries, told by its class name (GameObject_Sarge_4_Smoke_ProductionNEW; not its manager, warnings or
 // projectile). It is drawn from the recorded place and life alone, because without it the picture shows a view the players did not have.
 // The same for a class the data has but whose own look cannot be drawn from it (NeedsBall).
 // Best guess: the size, and that it opens and closes within half a second, a smoke called on the map one second after it was called.
 internal static bool IsSmokeByName(AbilityData.Object o)
 {
  if(o.Kind!="world_object"||EffectSets.CodeOf(o.ClassPath) is null or "Global" or "_Core")return false;var leaf=o.ClassPath[(o.ClassPath.LastIndexOf('/')+1)..];var dot=leaf.IndexOf('.');return (dot<0?leaf:leaf[..dot]).Split('_').Any(w=>w is "Smoke" or "NewSmoke" or "SmokeZone");
 }
 static readonly ConditionalWeakTable<NativeVfx,Dictionary<string,bool>> ballsByName=new();
 // Not one of the smoke zones (AddSmokeZone gives those their ball), and nothing it draws has a translated smoke material.
 internal static bool NeedsBall(NativeVfx? vfx,AbilityData.Object o)
 {
  if(!IsSmokeByName(o))return false;if(vfx?.ActorFor(o.ClassPath) is not { } actor)return true;if(IsSmokeZone(actor))return false;
  var known=ballsByName.GetOrCreateValue(vfx);lock(known)if(known.TryGetValue(actor.Path,out var cached))return cached;
  var needs=IsOmenSmokeZone(actor)?!OmenSmokeTemplatesReady(actor,null,path=>vfx.System(path) is not null)
   :!actor.Components.Any(c=>c.Visible&&vfx.System(c.Particle)?.Emitters.Any(e=>MeshMaterials(vfx,e).Any(m=>vfx.SmokeLookFor(m) is not null))==true);
  lock(known)return known[actor.Path]=needs;
 }
 internal static double SmokeSizeByName(AbilityData.Object o,double age)=>PlainSmokeSize(o.ClassPath.Contains("MapTarget",StringComparison.Ordinal)?1:0,.5,.5,age,(o.EndMsExclusive-o.StartMs)/1000d-.5);
 internal static bool SmokesByNameOn=>AbilityData.Available&&NativeVfx.SmokesOn&&Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1";
 static void AddSmokesByName(List<Part> parts,ReplayFrame frame,ICollection<string>? notes,NativeVfx? shared,NativeVfx? pinned)
 {
  if(!SmokesByNameOn)return;var t=frame.TimeMs;var eye=View.Of(frame.Camera).Eye;
  foreach(var o in AbilityData.LoadBundled().PresentationWorldObjects)
  {
   if(t<o.StartMs||t>=o.EndMsExclusive||o.PresentationAnchorOnly||!NeedsBall(pinned?.ActorFor(o.ClassPath) is not null?pinned:shared,o)||frame.Hidden is not null&&frame.HidesPlayer(PlayerVisibility.OwnerOf(o)))continue;
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: smoke not in the prepared effects or not translated; plain ball of {PlainSmokeRadiusCm:0} cm for its recorded life");
   AddPlainSmoke(parts,new(PlainSmokeRadiusCm,"usual smoke radius, none in the data",default),Ue(o.LocationCm),PlainSmokeRadiusCm*SmokeSizeByName(o,(t-o.StartMs)/1000d),eye,o.ClassPath+" / "+PlainSmokeMaterial);
  }
 }
 // True when this smoke is shown as the plain ball.
 internal static bool ShownPlain(NativeVfx vfx,AbilityData.Object o)=>NativeVfx.SmokesOn&&(NeedsBall(vfx,o)||vfx.ActorFor(o.ClassPath) is { } actor&&IsSmokeZone(actor)&&PlainSmokeFor(vfx,actor,SmokePhases(vfx,actor,o,null,out _)) is not null);
 static readonly NativeVfx.SmokeLook plainLook=PlainLook();
 static NativeVfx.SmokeLook PlainLook()
 {
  var p=new float[64];p[12]=.2f;p[13]=.21f;p[14]=.225f;p[36]=p[37]=1;p[44]=p[45]=p[46]=p[47]=1;p[52]=NativeVfx.PlainSmokeFamily;p[54]=1;p[55]=1;return new(PlainSmokeMaterial,NativeVfx.PlainSmokeFamily,PlainSmokeMaterial,true,false,0,null,null,[],null,p,"plain grey ball");
 }
 static readonly NativeVfx.Surface plainSurface=new(PlainSmokeMaterial,PlainSmokeMaterial,"BLEND_Opaque","MSM_Unlit",1,1,[90,86,84,255],0,1,new(1,1,1),false,"");
 static readonly Lazy<(Vector3D[] Points,int[] Triangles)> ball=new(()=>
 {
  const int Rings=32,Sides=64;var points=new Vector3D[(Rings+1)*(Sides+1)];var triangles=new List<int>();
  for(var i=0;i<=Rings;i++)for(var j=0;j<=Sides;j++){var a=Math.PI*i/Rings;var b=2*Math.PI*j/Sides;points[i*(Sides+1)+j]=new(Math.Sin(a)*Math.Cos(b),Math.Sin(a)*Math.Sin(b),Math.Cos(a));}
  for(var i=0;i<Rings;i++)for(var j=0;j<Sides;j++){var a=i*(Sides+1)+j;var b=a+Sides+1;if(i>0)triangles.AddRange([a,b,a+1]);if(i<Rings-1)triangles.AddRange([a+1,b,b+1]);}
  return(points,[..triangles]);
 });
 static void AddPlainSmoke(List<Part> parts,PlainSmoke smoke,Point3D center,double radius,Point3D eye,string source)
 {
  if(radius<1)return;var (points,triangles)=ball.Value;var v=new float[points.Length*12];
  for(var i=0;i<points.Length;i++)
  {
   var n=points[i];var k=i*12;v[k]=(float)(center.X+n.X*radius);v[k+1]=(float)(center.Y+n.Y*radius);v[k+2]=(float)(center.Z+n.Z*radius);v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;
   v[k+6]=v[k+8]=i%65/64f;v[k+7]=v[k+9]=i/65/32f;v[k+11]=-1;
  }
  var prm=(float[])plainLook.Params.Clone();prm[40]=smoke.Team.X;prm[41]=smoke.Team.Y;prm[42]=smoke.Team.Z;prm[43]=smoke.Team.W;prm[48]=(float)center.X;prm[49]=(float)-center.Y;prm[50]=(float)center.Z;prm[51]=(float)radius;
  parts.Add(new(Native(v),triangles,plainSurface,new(1,1,1),1,false,false,"smoke",source,-1,false,new(plainLook,prm)));
 }
}
