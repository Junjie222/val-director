using System.Collections;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // One entry per actual depth texture. No approximate positions or stale dynamic poses: only the view's rotation/FOV
 // may differ. The bake-reference map contains static world meshes only, so its key may also cross replay times.
 // Idle views, exports and layered passes always rebuild and invalidate the entry they overwrite.
 sealed record ShadowReuseState(ReplayFrame Frame,Vector3D Sun,CompositionSettings Composition,EffectSwitches Effects,
  ReplayPack Pack,bool ActorUploaded,int CustomTexture,int NativeTexture,string Overrides,SceneObject[] Objects)
 {
  internal bool Matches(ShadowReuseState other)=>Frame==other.Frame&&Sun==other.Sun&&Composition==other.Composition
   &&Effects==other.Effects&&ReferenceEquals(Pack,other.Pack)&&ActorUploaded==other.ActorUploaded
   &&CustomTexture==other.CustomTexture&&NativeTexture==other.NativeTexture&&Overrides==other.Overrides
   &&Objects.AsSpan().SequenceEqual(other.Objects);
 }
 ShadowReuseState? customShadowReuse,nativeShadowReuse;int customShadowCasters,nativeShadowCasters;
 string? cachedMvmOverrides;long cachedMvmOverridesAt;
 internal int ShadowMapBuilds {get;private set;}
 internal int ShadowMapReuses {get;private set;}
 string ReadMvmOverrides()
 {
  var now=Environment.TickCount64;
  if(cachedMvmOverrides is not null&&now-cachedMvmOverridesAt<2000)return cachedMvmOverrides;
  cachedMvmOverridesAt=now;
  return cachedMvmOverrides=string.Join("\n",Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
   .Where(p=>p.Key is string name&&name.StartsWith("MVM_",StringComparison.OrdinalIgnoreCase))
   .OrderBy(p=>(string)p.Key,StringComparer.Ordinal).Select(p=>$"{p.Key}={p.Value}"));
 }
 ShadowReuseState? CaptureShadowReuse(ReplayFrame frame,Vector3D sun,bool native)
 {
  if(!AtmosphereInteractionActive||layerMask is not null)return null;
  var settings=sceneComposition??RenderSettings.CompositionAt(frame.TimeMs);
  var objects=settings.Objects is {Count:>0}?settings.Objects.ToArray():[];
  var overrides=ReadMvmOverrides();
  var pose=frame.Camera with{Yaw=0,Pitch=0,Roll=0,Fov=0};
  return new(frame with{Camera=pose,TimeMs=native?0:frame.TimeMs},sun,settings.Objects is null?settings:settings with{Objects=null},
   EffectSwitches.Drawn,ReplayPacks.Active,actorUploaded,shadowTexture,nativeShadowTexture,overrides,objects);
 }
 bool ReuseShadowMap(bool native,ShadowReuseState? state)
 {
  var previous=native?nativeShadowReuse:customShadowReuse;
  if(state is not null&&previous is not null&&previous.Matches(state))
  {LastShadowCastersDrawn=native?nativeShadowCasters:customShadowCasters;ShadowMapReuses++;return true;}
  // Invalidate BEFORE clearing or writing the texture, including forced full-quality/idle/export draws.
  if(native)nativeShadowReuse=null;else customShadowReuse=null;
  return false;
 }
 void RememberShadowMap(bool native,ShadowReuseState? state)
 {
  if(native){nativeShadowReuse=state;nativeShadowCasters=LastShadowCastersDrawn;}
  else{customShadowReuse=state;customShadowCasters=LastShadowCastersDrawn;}
  ShadowMapBuilds++;
 }
}
