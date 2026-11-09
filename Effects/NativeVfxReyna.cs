using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Reyna's owner effect containers (FXC) on her recorded ability windows (AgentKitStates). Native: each container's templates, attach
// bones, offsets, rotations, StartActive flags, tail times and lifespans, and the Cascade systems they spawn. Recorded: equipment
// intervals, replay-scoped owner FXC play/stop/context edges when available, soul-orb spawn/close times and positions, the owner's root
// and view yaw. Inferred and labelled: fallback container windows where FXC edges are absent, bone placement on the Core-graph
// locomotion pose (unless a native third-person ability overlay is available),
// the Devour beam's character endpoint (her recorded capsule centre), the delayed start of StartActive=false screen particles
// (ScreenVFXDelay), the pool-consume activation, and where Vampire_Q_Buff_onCharacter attaches (Spine4).
// Team variants: an enemy viewer gets a 3P template's bundled "_FOE" sibling when the container declares an alliance/perspective
// setup function (inferred from the names; the selection bytecode is not exported).
// Not drawn: the Devour 1P beam (its endpoint is a first-person socket lerp in unexported blueprint code), 1P arm-socket particles
// while no first-person arms are posed for the ability, systems whose emitters are all disabled natively (Vampire_E_1P_birth on Root,
// Vampire_E_WsipOnArm, Vampire_E_bubble_1P, Vampire_E_Spark, Vampire_E_EyeTrail, Vampire_X_Wisp_Shoulder, Vampire_Q_3p_Cast,
// Vampire_Q_EnergySpring), FXC_Vampire_Q_Heal_Cast (audio, VO and cast montages only), the Empress post-process blendable and body
// material swap (unexported bytecode/script).
internal static partial class NativeVfxScene
{
 // MVM_REYNA_KIT_VFX_OFF=1 removes this owner-effect layer (review/before captures).
 internal static bool KitEnabled=>Environment.GetEnvironmentVariable("MVM_REYNA_KIT_VFX_OFF")!="1";
 // Verification only (--verify-reyna): the viewer whose team picks ally/FOE variants, in place of the POV / recording player.
 internal static int? CheckViewer;
 internal const string VampireE="/Game/Characters/Vampire/S0/Ability_E/",VampireX="/Game/Characters/Vampire/S0/Ability_X/",VampireQ="/Game/Characters/Vampire/S0/Ability_Q/";
 // Anchor: "character" (the owner's bones / camera) or "orb" (the recorded soul orb).
 internal static IEnumerable<string> OwnerEffectContainers=>OwnerEffects().Select(x=>x.Container).Distinct();
 internal sealed record OwnerEffect(int Player,string Container,long StartMs,long StopMs,string Anchor,AbilityData.Object? Orb,string Basis,int Seed)
 {
  internal long HardEndMs{get;init;}=long.MaxValue;
  internal RecordedPawnSpan? OwnerPawn{get;init;}
  internal bool OwnerActiveAt(long timeMs)=>OwnerPawn?.Contains(timeMs)??true;
 }
 static readonly ReplayCache<IReadOnlyList<OwnerEffect>> ownerEffects=new();
 internal static IReadOnlyList<OwnerEffect> OwnerEffects()=>OwnerEffectsFor(ReplayPacks.Active);
 static IReadOnlyList<OwnerEffect> OwnerEffectsFor(ReplayPack pack)=>ownerEffects.GetFor(pack,BuildOwnerEffects);
 static IReadOnlyList<OwnerEffect> BuildOwnerEffects(ReplayPack pack)
 {
  var list=new List<OwnerEffect>();var data=AbilityData.LoadForPack(pack);var states=AgentKitStates.AllForPack(pack);
  foreach(var w in states)
  {
   var seed=unchecked(w.Player*7919+(int)(w.StartMs%1_000_003));
   switch(w.Kind)
   {
    case "dismiss":
    {
     var split=w.ActiveEndMs??Math.Max(w.StartMs,w.EndMs-AgentKitStates.DismissUnequipMs);var invis=w.Variant=="invis";
     list.Add(new(w.Player,VampireE+(invis?"FXC_Vampire_E_Escape_Active":"FXC_Vampire_E_Escape_Active_InvulnOnly"),w.StartMs,split,"character",null,w.Basis,seed){OwnerPawn=w.OwnerPawn});
     if(w.Orb is { } orb)list.Add(new(w.Player,VampireE+"FXC_Vampire_E_Escaped_PoolConsume",w.StartMs,w.StartMs+1000,"orb",orb,"soul orb recorded closing at the E start; this container's activation is inferred from its name; native InitialLifeSpan 1.0 s",seed+1));
     break;
    }
    case "dismiss_end":list.Add(new(w.Player,VampireE+(w.Variant=="invis"?"FXC_Vampire_X_Escape_DeactivateUlt":"FXC_Vampire_X_Escape_Deactivate"),w.StartMs,w.EndMs,"character",null,w.Basis,seed+2){OwnerPawn=w.OwnerPawn});break;
    case "empress_cast":list.Add(new(w.Player,VampireX+"FXC_Vampire_X_Frenzy_Cast",w.StartMs,w.EndMs,"character",null,w.Basis,seed+3){OwnerPawn=w.OwnerPawn});break;
    case "empress":list.Add(new(w.Player,VampireX+"FXC_Vampire_X_Frenzy_WorldPostProcess",w.StartMs,w.EndMs,"character",null,w.Basis,seed+4){OwnerPawn=w.OwnerPawn});break;
    case "devour":
    {
     var cast=data.EquipmentIntervals.FirstOrDefault(e=>e.Player==w.Player&&e.ClassName=="Ability_Vampire_Q_Heal"&&e.StartMs==w.StartMs);
     list.Add(new(w.Player,VampireQ+"FXC_Vampire_Q_Heal_Cast",w.StartMs,w.StartMs+2000,"character",null,"recorded Q activation; native InitialLifeSpan 2.0 s; the container holds audio, VO and the 1P/3P cast montages only (no particle components)",seed+7){OwnerPawn=w.OwnerPawn});
     if(w.Orb is not { } orb)break;var inUse=w.Recorded?w.StartMs:Math.Min(orb.EndMsExclusive,cast?.EndMsExclusive??w.StartMs+AgentKitStates.DevourUnequipMs);
     if(w.OwnerActiveAt(inUse))list.Add(new(w.Player,VampireQ+"FXC_Vampire_Q_BloodPoolInUse",inUse,w.EndMs,"orb",orb,w.Recorded?w.Basis:"FXC_InUse: recorded Q unequip to the recorded close of the consumed orb (linkage inferred)",seed+5){OwnerPawn=w.OwnerPawn});
     list.Add(new(w.Player,VampireQ+"FXC_Vampire_Heal_OrbConsumed",orb.EndMsExclusive,orb.EndMsExclusive+500,"orb",orb,"FXC_HealComplete at the recorded orb close; native InitialLifeSpan 0.5 s",seed+6));
     break;
    }
    case "devour_auto":list.Add(new(w.Player,VampireQ+"FXC_Vampire_Q_Heal_BloodPoolInUse_AutoActivate",w.StartMs,w.EndMs,"orb",w.Orb,w.Basis,seed+8){OwnerPawn=w.OwnerPawn});break;
   }
  }
  foreach(var orb in AgentKitStates.TimedOutOrbs(data,states))list.Add(new(-1,VampireQ+"FXC_Vampire_HealPoolTimeExpire",orb.EndMsExclusive,orb.EndMsExclusive+1000,"orb",orb,"FXC_TimeOut: recorded orb close 3.0 s after its spawn (native OrbLifetimeDuration); native InitialLifeSpan 1.0 s",unchecked(orb.ActorGuid*31)));
  var match=MatchData.LoadForPack(pack);return list.Select(fx=>
  {
   var end=AgentKitStates.OwnerEndMs(match,fx.Player,fx.StartMs,long.MaxValue);
   if(fx.Anchor=="character")end=fx.OwnerPawn?.LimitEnd(end)??end;
   return fx with{HardEndMs=end};
  }).OrderBy(x=>x.StartMs).ThenBy(x=>x.Container,StringComparer.Ordinal).ToArray();
 }
 // How long a stopped container keeps evaluating: EffectTailTime when the container sets one; a container with InitialLifeSpan is
 // destroyed at the end of its window (no tail); otherwise 2 s (inferred).
 internal static double TailOf(NativeVfx.Actor actor)=>actor.Scalars.TryGetValue("EffectTailTime",out var tail)?tail:actor.Scalars.ContainsKey("InitialLifeSpan")?0:2;
 internal static IEnumerable<(OwnerEffect Effect,NativeVfx.Actor Actor,double Age,double Stop)> OwnerEffectsAt(NativeVfx vfx,long timeMs)
 {
  foreach(var fx in OwnerEffects())
  {
   if(timeMs<fx.StartMs||timeMs>=fx.HardEndMs||vfx.ActorFor(fx.Container) is not { } actor)continue;var age=(timeMs-fx.StartMs)/1000d;var stop=(Math.Min(fx.StopMs,fx.HardEndMs)-fx.StartMs)/1000d;
   if(age<stop+TailOf(actor))yield return(fx,actor,age,stop);
  }
 }
 // A container component's emitter transform relative to its attach point: the perspective's EmitterOffset/Rotation/Scale (1P/3P
 // templates; a component ParticleOffset wins when set) or the HUD component's ParticleOffset.
 static Matrix3D EmitterLocal(NativeVfx.Hud h)=>h.Key is "EmitterTemplate1P" or "EmitterTemplate3P"?Trs(h.Offset.LengthSquared>0?h.Offset:h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1)):Trs(h.Offset,default,new(1,1,1));
 // A bone of the owner's drawn body as an emitter frame (UE space), after the component's emitter transform. Times other than now are
 // sampled every 20 ms (world-space particle birth frames). Null when she has no living body now.
 static Func<double,Matrix3D>? BoneOwner(int player,long startMs,long nowMs,string bone,Matrix3D local,RecordedPawnSpan? pawn=null)
 {
  if(pawn?.Contains(nowMs)==false||!RecordedPlayers.Available||RecordedPlayers.LoadBundled().BoneFrameUe(player,nowMs,bone) is not { } now)return null;var players=RecordedPlayers.LoadBundled();var cache=new Dictionary<long,Matrix3D>();
  Matrix3D With(Matrix3D m){if(local.IsIdentity)return m;var r=local;r.Append(m);return r;}
  var current=With(now);
  return s=>
  {
   var ms=startMs+(long)Math.Round(s*1000);if(ms==nowMs||pawn?.Contains(ms)==false)return current;
   var quantized=ms/20*20;if(pawn?.Contains(quantized)!=false)ms=quantized;
   if(!cache.TryGetValue(ms,out var m))cache[ms]=m=players.BoneFrameUe(player,ms,bone) is { } f?With(f):current;
   return m;
  };
 }
 internal static Point3D? BoneUe(int player,long timeMs,string bone)=>RecordedPlayers.Available&&RecordedPlayers.LoadBundled().BoneFrameUe(player,timeMs,bone) is { } m?new Point3D(m.OffsetX,m.OffsetY,m.OffsetZ):null;
 static int Stable(string text){unchecked{var h=(int)2166136261;foreach(var c in text)h=(h^c)*16777619;return h&0xffff;}}
 static bool Placeholder(string path)=>path.EndsWith("/NewParticleSystem",StringComparison.Ordinal);
 // World pass: 3P templates on her bones (not for her own eyes), container particle components at the recorded orb, and the perspective
 // templates the containers' blueprints select (1P for her own view, 3P / _FOE by the viewer's team for everyone else).
 static void AddOwnerEffects(List<Part> parts,NativeVfx vfx,ReplayFrame frame,Point3D eye,ICollection<string>? notes)
 {
  if(!KitEnabled)return;
  var t=frame.TimeMs;var match=MatchData.LoadBundled();var viewer=CheckViewer??(frame.PovCharacterGuid>0?match.IndexOfGuid(frame.PovCharacterGuid):match.RecordingPlayer);var physicalPov=frame.Pov!=PovKind.None&&frame.PovBodyGuid>0;
  foreach(var (fx,actor,age,stop) in OwnerEffectsAt(vfx,t))
  {
   if(frame.HidesPlayer(fx.Player))continue;
   if(actor.HudParticles.Length==0&&actor.Templates.Count==0){notes?.Add($"{fx.Container}: no particle components ({fx.Basis})");continue;}
   var own=fx.Player>=0&&physicalPov&&viewer==fx.Player;var foe=match.SameTeam(viewer,fx.Player) is false;
   Matrix3D? orbFrame=fx.Orb is { } orb?Trs((Vector3D)Ue(orb.LocationCm),new(orb.PitchDeg,orb.YawDeg,orb.RollDeg),new(1,1,1)):null;
   void Spawn(string path,Func<double,Matrix3D> at,string label,int salt,Func<double,Point3D>? target=null)
   {
    if(vfx.System(path) is not { } system||Placeholder(path))return;if(system.Emitters.Length==0){notes?.Add($"{label}: {path.Split('/')[^1]} has no natively enabled emitters");return;}
    AddSystem(parts,vfx,system,new(at,age,stop,unchecked(fx.Seed*31+salt),label,target),eye,false);
   }
   // Enemy viewers get the bundled "<template>_FOE" sibling of a third-person template when the container declares an alliance /
   // perspective setup function (SetupAllianceParticles, UpdateParticlePerspective, ...): the function names are exported, the
   // selection inside them is blueprint bytecode that is not, so the sibling rule is inferred from the names.
   string Side(string path)=>foe&&actor.Alliance.Length>0&&vfx.System(path+"_FOE") is not null?path+"_FOE":path;
   foreach(var h in actor.HudParticles)
   {
    var label=$"{fx.Container} / {h.Component}";var salt=Stable(h.Component);
    if(h.Key=="EmitterTemplate3P"&&!own&&fx.Player>=0&&(h.Socket??h.AttachPoint) is { } bone)
    {
     if(BoneOwner(fx.Player,fx.StartMs,t,bone,EmitterLocal(h),fx.OwnerPawn) is not { } at){notes?.Add($"{label}: bone {bone} unavailable (no living body)");continue;}
     var path=Side(h.Particle);notes?.Add($"{label}: {path.Split('/')[^1]} on bone {bone} ({fx.Basis}; bone from the inferred Core locomotion pose{(path!=h.Particle?"; FOE sibling for an enemy viewer, inferred":"")})");Spawn(path,at,label,salt);
    }
    else if(h.Key=="Template"&&h.Component.StartsWith("OnVampire",StringComparison.Ordinal))
    {
     // OnVampireParticle3P: third person only; attached to her chest bone (inferred from the Vampire_Q_Chest mesh and its small offsets)
     if(own||fx.Player<0||BoneOwner(fx.Player,fx.StartMs,t,"Spine4",Matrix3D.Identity,fx.OwnerPawn) is not { } at)continue;var path=Side(h.Particle);notes?.Add($"{label}: {path.Split('/')[^1]} on Spine4 (attachment inferred{(path!=h.Particle?"; FOE sibling for an enemy viewer, inferred":"")})");Spawn(path,at,label,salt);
    }
    else if(h.Key=="Template"&&!h.Component.StartsWith("Beam",StringComparison.Ordinal)&&orbFrame is { } m){notes?.Add($"{label}: at the recorded soul orb #{fx.Orb!.ActorGuid} ({fx.Basis})");Spawn(h.Particle,_=>m,label,salt);}
   }
   // Empress-variant Dismiss: its smoke-puff template (ally or FOE by the viewer's team) at her recorded root at the E start; the
   // spawn point inside the blueprint is not executed. InvulnOnly's template is the engine placeholder NewParticleSystem.
   if(!own&&fx.Player>=0&&actor.Templates.TryGetValue(foe?"SmokePuffTemplate_FOE":"SmokePuffTemplate",out var puff)&&!Placeholder(puff)&&match.Sample(fx.Player,fx.StartMs) is {Alive:true} sample)
   {var m=Trs((Vector3D)Ue(sample.NativeRootCm),new(0,sample.ViewYawDeg,0),new(1,1,1));notes?.Add($"{fx.Container} {(foe?"SmokePuffTemplate_FOE":"SmokePuffTemplate")}: recorded root at the E start");Spawn(puff,_=>m,fx.Container+" / smoke puff",1);}
   // Devour in use: the activated-orb template at the orb, and for third person the beam from the orb (its user-set source) to her
   // recorded capsule centre (the blueprint's character endpoint is not exported: inferred).
   if(orbFrame is { } of&&fx.Player>=0&&actor.Templates.ContainsKey("3P_ActivatedParticleTemplate"))
   {
    var key=own?"1P_ActivatedParticleTemplate":foe?"3P_ActivatedParticleTemplate_Foe":"3P_ActivatedParticleTemplate";
    if(actor.Templates.TryGetValue(key,out var activated)){notes?.Add($"{fx.Container} {key}: at the recorded soul orb #{fx.Orb!.ActorGuid}");Spawn(activated,_=>of,fx.Container+" / "+key,2);}
    var beamKey=foe?"3P_BeamTemplate_Foe":"3P_BeamTemplate";
    if(!own&&fx.OwnerActiveAt(t)&&actor.Templates.TryGetValue(beamKey,out var beam))
    {
     Point3D? Centre(double s)
     {
      var time=fx.StartMs+(long)Math.Round(s*1000);
      return fx.OwnerActiveAt(time)&&match.Sample(fx.Player,time) is {Alive:true} x?Ue(x.NativeRootCm):null;
     }
     if(Centre(age) is { } now){var last=now;notes?.Add($"{fx.Container} {beamKey}: orb #{fx.Orb!.ActorGuid} to her recorded capsule centre (endpoint inferred)");Spawn(beam,_=>of,fx.Container+" / "+beamKey,3,s=>last=Centre(s)??last);}
    }
    else if(own)notes?.Add($"{fx.Container} 1P_BeamTemplate: not drawn (first-person endpoint is an unexported socket lerp)");
   }
  }
 }
 // Her own view: camera-attached HUD templates at their native offsets (StartActive=false ones after the container's ScreenVFXDelay,
 // inferred) and 1P arm-socket templates on the posed first-person arms when the ability has them.
 static void AddPovOwnerEffects(List<Part> parts,NativeVfx vfx,ReplayFrame frame,int player,ICollection<string>? notes)
 {
  if(!KitEnabled)return;
  var t=frame.TimeMs;Model3D? arms=null;var armsLoaded=false;
  foreach(var (fx,actor,age,stop) in OwnerEffectsAt(vfx,t))
  {
   if(fx.Player!=player||!fx.OwnerActiveAt(t))continue;var delay=actor.Scalars.TryGetValue("ScreenVFXDelay",out var d)?d:0;
   foreach(var h in actor.HudParticles.Where(h=>h.Camera&&h.Key is "HUD_Particle_Template" or "EmitterTemplate1P"))
   {
    var label=$"{fx.Container} / {h.Component}";if(vfx.System(h.Particle) is not { } system)continue;if(system.Emitters.Length==0){notes?.Add($"{label}: {h.Particle.Split('/')[^1]} has no natively enabled emitters");continue;}
    var start=h.StartActive?0:delay;if(age<start)continue;
    var m=EmitterLocal(h);
    if((h.Socket??h.AttachPoint) is { } socket)
    {
     // the arm bone of the drawn first-person model (PovRigAnimation.ArmBoneUe: UE camera space, the drawn arms' pose)
     if(!armsLoaded){arms=GeneralPovWeapon.Sample(frame);armsLoaded=true;}
     if(arms is null||!PovRigAnimation.Available||PovRigAnimation.LoadBundled().ArmBoneUe(arms,socket) is not { } bone){notes?.Add($"{label}: 1P socket {socket} unavailable (no posed first-person arms for this ability); not drawn");continue;}
     m.Append(bone);notes?.Add($"{label}: on 1P arm bone {socket}");
    }
    AddSystem(parts,vfx,system,new(_=>m,age-start,stop-start,unchecked(fx.Seed*31+(Stable(h.Component))),label),new Point3D(0,0,0),true);
   }
  }
 }
}
