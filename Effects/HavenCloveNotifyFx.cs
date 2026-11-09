using System.Windows.Media.Media3D;
namespace ValorantMvm;

// FP_Smonk_S0_4_Fast_Cast_Montage.PlayParticle_Notify_C_0, source exported in
// clove/export-native-closure-r4b: LinkValue .10762381, VFX_Camera, offset (63,-16,-2).
// These are native notify/placement values, not a new gameplay activation event.
static class HavenCloveNotifyClock
{
 internal const string ReplaySha256="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 internal const double DelaySeconds=.10762381,CastSeconds=.78333336;
 internal static double AgeSeconds(long recordedPlayMs,long timeMs)=>(timeMs-recordedPlayMs)/1000d-DelaySeconds;
 internal static Vector3D OffsetUe=>new(63,-16,-2);
 internal static double? NaturalEndSeconds(double duration,int loops,double delay,bool firstDelayOnly,double maxLife,bool burstOnly)
 {
  if(!double.IsFinite(delay)||delay<0||!double.IsFinite(maxLife)||maxLife<=0)return null;
  // NativeVfx treats zero native duration as one unbounded-duration loop. It is
  // bounded naturally only when its rate is proved zero: its bursts fire at zero.
  if(double.IsPositiveInfinity(duration))return burstOnly?delay+maxLife:null;
  if(!double.IsFinite(duration)||duration<0||loops<=0)return null;
  var end=delay+duration*loops+(firstDelayOnly?0:delay*(loops-1))+maxLife;return double.IsFinite(end)?end:null;
 }
 internal static bool TryNaturalEnd(NativeVfx.ParticleSystemData system,out double end)
 {
  static bool ZeroDistribution(System.Text.Json.JsonElement value)
  {
   var table=NativeVfx.Field(value,"Table");var values=NativeVfx.Field(table,"Values");
   return values.ValueKind==System.Text.Json.JsonValueKind.Array&&values.GetArrayLength()>0&&NativeVfx.Num(table,"EntryCount",1)>0&&values.EnumerateArray().All(v=>v.GetDouble()<=0);
  }
  end=0;foreach(var e in system.Emitters)
  {
   if(e.Kind=="unsupported")continue;
   // Event-born particles need their source event's lifetime; no guessed cutoff.
   if(e.Receives is not null)return false;
   var rate=NativeVfx.Field(e.Spawn,"Rate");var scale=NativeVfx.Field(e.Spawn,"RateScale");
   var rateOff=NativeVfx.Field(e.Spawn,"bProcessSpawnRate").ValueKind==System.Text.Json.JsonValueKind.False||rate.ValueKind!=System.Text.Json.JsonValueKind.Object||ZeroDistribution(rate)||ZeroDistribution(scale);
   if(NaturalEndSeconds(e.Duration,e.Loops,e.Delay,e.DelayFirstLoopOnly,e.MaxLife,rateOff) is not { } limit)return false;
   end=Math.Max(end,limit);
  }
  return end>0;
 }
}

internal static partial class NativeVfxScene
{
 const string CloveCastOutro="/Game/Characters/Smonk/S0/Ability_4/ReactiveArmor/FXC_Smonk_C_Reactive_CastOutro";
 const string CloveBoop="/Game/Characters/Smonk/S0/VFX/C/SMO_C_1P_Boop_PS";
 static readonly ReplayCache<IReadOnlyList<NativeVfx.RecordedEffect>> cloveNotifyCasts=new();
 // Called in the viewmodel projection (GpuNativeVfx.PovHandParts), not the world/HUD lens.
 // Missing native systems/materials stay absent; this never substitutes a texture or glow.
 internal static IReadOnlyList<Part> HavenCloveNotifyHands(ReplayFrame frame)
 {
  var parts=new List<Part>();if(!Enabled||!AbilityViewmodels.FxEnabled||frame.Pov==PovKind.None||frame.PovCharacterGuid<=0||ReplayPacks.Active.ReplaySha256!=HavenCloveNotifyClock.ReplaySha256)return parts;
  var vfx=NativeVfx.LoadBundled();if(vfx.System(CloveBoop) is not { } system)return parts;
  // A future native viewmodel descriptor may own this exact notify. Do not emit a
  // second copy alongside it. A preload field alone never passes this guard.
  if(AbilityViewmodels.Load() is { } library&&library.Abilities.TryGetValue("Ability_Smonk_BFArmor_Reactive",out var ability)&&ability.Particles.Any(p=>p.Fxc==CloveCastOutro&&p.System==CloveBoop))return parts;
  if(!HavenCloveNotifyClock.TryNaturalEnd(system,out var end))return parts;
  var m=Trs(HavenCloveNotifyClock.OffsetUe,default,new(1,1,1));
  foreach(var effect in cloveNotifyCasts.Get(_=>vfx.RecordedEffects.Where(e=>e.Kind=="play"&&e.Path==CloveCastOutro).GroupBy(e=>(e.CharacterGuid,e.TimeMs,e.EffectId)).Select(g=>g.First()).ToArray()))
  {
   if(effect.CharacterGuid!=frame.PovCharacterGuid||!effect.OwnerActiveAt(frame.TimeMs))continue;
   var age=HavenCloveNotifyClock.AgeSeconds(effect.TimeMs,frame.TimeMs);if(age<0||age>=end)continue;
   // The native notify kills on montage interruption. No independent montage-interrupt
   // packet is decoded here: natural native emitter loops/lifetimes are preserved.
   // FXC stop and the montage's natural end are not misreported as an interruption.
   var source=CloveCastOutro+" / native PlayParticle_Notify_C_0 / "+CloveBoop;
   AddSystem(parts,vfx,system,new(_=>m,age,double.PositiveInfinity,unchecked((int)effect.TimeMs*31+effect.CharacterGuid),source),new Point3D(),true);
  }
  return Sorted(parts.Where(p=>p.Lit||p.Surface.Width*p.Surface.Height>1).ToList());
 }
}
