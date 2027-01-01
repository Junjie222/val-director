using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static partial class NativeVfxScene
{
 // Looking around a paused frame changes billboard orientation, depth ordering and near fading, but not the native particles'
 // births or simulation. Keep only that camera-independent result at one exact replay time. Parts/vertices are still rebuilt for
 // the new camera below; neither mutable render buffers nor quantized replay times enter this cache.
 const int ParticleCacheSystems=64,ParticleCacheParticles=8192;
 const int MeshCacheEntries=64,MeshCacheBytes=16*1024*1024;
 readonly record struct ParticleCacheFrame(NativeVfx Data,string ReplaySha,long Time,int Viewer,int Player,PovKind Pov,bool Required,bool Kill,bool AuditOff,bool Tar,bool FullMask,bool KitStates);
 readonly record struct ParticleCacheKey(NativeVfx.ParticleSystemData System,string Source,int Seed,double Age,double Stop,bool? Ally,bool Audit,bool Kill,Matrix3D Transform,bool FixedWorldMotion,int GameLooks);
 readonly record struct CameraMeshKey(NativeVfx.MeshSection Section,Matrix3D Transform,NativeVfx.Surface Surface,double? Scroll);
 readonly record struct CameraMesh(float[] Vertices,Vector3D Centroid);
 [ThreadStatic] static Dictionary<ParticleCacheKey,IReadOnlyList<NativeVfx.Particle>>? particleSamples;
 [ThreadStatic] static ParticleCacheFrame? particleSampleFrame;
 [ThreadStatic] static int particleSampleCount;
 [ThreadStatic] static bool particleSampleScope;
 [ThreadStatic] static Dictionary<CameraMeshKey,CameraMesh>? cameraMeshes;
 [ThreadStatic] static int cameraMeshBytes;
 internal static long ParticleSampleCacheHits {get;private set;}
 internal static long ParticleSampleCacheMisses {get;private set;}
 internal static bool ParticleSampleCacheBypassForChecks {get;set;}
 static ParticleSampleScope BeginParticleSamples(ReplayFrame frame,NativeVfx vfx,bool cache=true)
 {
  var previous=particleSampleScope;particleSampleScope=cache&&!ParticleSampleCacheBypassForChecks;
  if(particleSampleScope)
  {
   var key=new ParticleCacheFrame(vfx,ReplayPacks.Active.ReplaySha256,frame.TimeMs,frame.PovCharacterGuid,frame.Player,frame.Pov,NativeVfx.RequiredGate,NativeVfx.KillOnDeactivateOn,NativeVfx.AuditOff,NativeVfx.TarEnabled,Environment.GetEnvironmentVariable("MVM_VFX_FULL_MASK_OFF")!="1",AgentKitStates.Enabled);
   if(particleSampleFrame!=key){particleSamples?.Clear();cameraMeshes?.Clear();particleSampleCount=0;cameraMeshBytes=0;particleSampleFrame=key;}
   particleSamples??=[];cameraMeshes??=[];
  }
  return new(previous);
 }
 readonly struct ParticleSampleScope(bool previous):IDisposable{public void Dispose()=>particleSampleScope=previous;}
 static bool TryCameraMesh(CameraMeshKey key,out CameraMesh mesh)
 {mesh=default;return particleSampleScope&&cameraMeshes!.TryGetValue(key,out mesh);}
 static void KeepCameraMesh(CameraMeshKey key,float[] vertices,Vector3D centroid)
 {
  if(!particleSampleScope||cameraMeshes!.Count>=MeshCacheEntries||vertices.Length> (MeshCacheBytes-cameraMeshBytes)/sizeof(float))return;
  cameraMeshes.Add(key,new(vertices,centroid));cameraMeshBytes+=vertices.Length*sizeof(float);
 }
 static IReadOnlyList<NativeVfx.Particle> CameraParticles(NativeVfx vfx,NativeVfx.ParticleSystemData system,Owner owner,bool? ally,Matrix3D now)
 {
  var fixedWorldMotion=owner.FixedTransform&&NativeVfx.FixedWorldMotionOn;
  var key=new ParticleCacheKey(system,owner.Source,owner.Seed,owner.Age,owner.StopAge,ally,NativeVfx.InAuditContext,killOnDeactivate,now,fixedWorldMotion,EffectLooks.State);
  if(particleSampleScope&&particleSamples!.TryGetValue(key,out var found)){ParticleSampleCacheHits++;return found;}
  var live=vfx.Evaluate(system,owner.Age,owner.Seed,owner.StopAge,path:s=>owner.At(s).Transform(new Point3D()),ally:ally,frame:owner.At,fixedWorldMotion:fixedWorldMotion);ParticleSampleCacheMisses++;
  if(particleSampleScope&&particleSamples!.Count<ParticleCacheSystems&&live.Count<=ParticleCacheParticles-particleSampleCount){particleSamples.Add(key,live);particleSampleCount+=live.Count;}
  return live;
 }
}
