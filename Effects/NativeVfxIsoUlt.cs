using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Iso's ultimate (Kill Contract, codename Sequoia X) from native assets, on top of the static native arena/cover subset
// (AbilityPresentation/IsoCoverPresentation stay the base; MVM_NATIVE_VFX_OFF=1 restores the static-only look and
// MVM_ISO_ULT_NATIVE_OFF=1 disables only these additions).
// Recorded (bundle recorded-effects.json, corrected parser export): which effect containers played on the caster and the captured
// player and when (equip hands, screen transitions, suppression, teleport FXCs, winner/corpse FXCs, their stops), the return-marker
// locations and yaws, the loser-kill death override the kill RPC names (parser-r2 probe), plus the ability data's arena/cover actors
// and realm intervals. Native: the containers' components, HUD/team particle
// templates, lifespans, fade durations and timelines, the arena blueprint's particle components and the Cascade systems/materials.
// Inferred and labelled: the dome intro/outro timing (no RPC on the arena), the cover timeline anchor, the marker end times, the fade
// triggers, the marker class (the at-location RPC does not decode its container) and the HUD ParticleDuration cut.
static partial class NativeVfxScene
{
 internal static bool IsoUltEnabled=>Environment.GetEnvironmentVariable("MVM_ISO_ULT_NATIVE_OFF")!="1";
 const string IsoX="/Game/Characters/Sequoia/S0/Ability_X/";
 internal const string IsoArenaIntro=IsoX+"FXC_Sequoia_X_ArenaIntro",IsoArenaOutro=IsoX+"FXC_Sequoia_X_ArenaOutro",IsoWallVfx=IsoX+"FXC_Sequoia_X_ArenaWallVFX",IsoMarker=IsoX+"FXC_Sequoia_X_TeleportMarker",
  IsoMarkerFinish=IsoX+"FXC_Sequoia_X_TeleportMarkerFinish",IsoSuppressed=IsoX+"FXC_Sequoia_Player_Suppressed",IsoWhileInArena=IsoX+"FXC_Sequoia_X_WhileInArena",IsoFromArena=IsoX+"FXC_Sequoia_X_TeleportFromArena",
  IsoForceCorpse=IsoX+"FXC_Sequoia_X_ForceCorpseAnim",IsoCorpseTimeout=IsoX+"FXC_Sequoia_X_TimeoutCorpseTeleport",IsoCover=IsoX+"GameObject_Sequoia_X_ArenaCover",
  IsoEquippedIdle=IsoX+"FXC_Sequoia_X_Equipped_Idle",IsoLoserKill=IsoX+"FXC_Sequoia_X_LoserKillEffect",IsoCast=IsoX+"FXC_Sequoia_X_Cast",IsoWinner=IsoX+"FXC_Sequoia_X_SequoiaWinnerCelebration";
 // The core 1P skeleton whose sockets (L_Palm_VFX, R_Palm_VFX, ...) the agent arms follow; inferred linkage: the agent's own 1P skeleton
 // carries no sockets and the FXC attach points name sockets that exist only there, on bones every agent arm rig has.
 const string FpCoreSkeleton="/Game/Characters/_Core/1P/Models/FP_Core_Skeleton";
 // Live particles of the hand templates after the recorded stop (Cascade deactivation keeps them until their lifetimes end).
 const double HandTailS=2;
 // Cover timeline (native GameObject_Sequoia_X_ArenaCover): 'Activate Wall Particle System' event key at 0.8 s and the self-destruct
 // timer 4.3 s, both relative to the cover activation. The activation itself is not recorded; it is anchored at the first recorded realm
 // sample, as the static cover is (inferred).
 const double CoverWallEventS=.8,CoverSelfDestructS=4.3;
 internal sealed record IsoUltTimes(int Caster,int Victim,int ArenaGuid,long ArrivalMs,long DepartureMs,string ArrivalBasis,string DepartureBasis)
 {internal bool HasDeparture{get;init;}=true;internal long RealmStartMs{get;init;}}
 // Every recorded ult of the match, by arrival: arrival = the recorded WhileInArena play on the caster (the teleport); departure = the
 // caster's recorded TeleportFromArena one-shot (the return windup). RealmStartMs = the first recorded sample in the arena of this ult.
 internal static IReadOnlyList<IsoUltTimes> IsoUlts(NativeVfx vfx,AbilityData data,MatchData match)=>IsoUltsForEffects(vfx.RecordedEffects,data,match);
 // The first one, for checks and samples that need any ult. Null without a recorded ult.
 internal static IsoUltTimes? IsoUlt(NativeVfx vfx,AbilityData data,MatchData match)=>IsoUlts(vfx,data,match).FirstOrDefault();
 static readonly object isoUltGate=new();static (object Effects,object Data,object Match,IReadOnlyList<IsoUltTimes> Ults)? isoUlts;
 internal static IReadOnlyList<IsoUltTimes> IsoUltsForEffects(IReadOnlyList<NativeVfx.RecordedEffect> effects,AbilityData data,MatchData match)
 {
  lock(isoUltGate)
  {
   if(isoUlts is { } kept&&ReferenceEquals(kept.Effects,effects)&&ReferenceEquals(kept.Data,data)&&ReferenceEquals(kept.Match,match))return kept.Ults;
   var found=FindIsoUlts(effects,data,match);isoUlts=(effects,data,match,found);return found;
  }
 }
 static IReadOnlyList<IsoUltTimes> FindIsoUlts(IReadOnlyList<NativeVfx.RecordedEffect> effects,AbilityData data,MatchData match)
 {
  var ults=new List<IsoUltTimes>();if(data.RealmIntervals.Count==0)return ults;
  var inside=effects.Where(r=>r.Path==IsoWhileInArena&&r.Player>=0&&r.Player<match.Players.Count).OrderBy(r=>r.TimeMs).ToArray();var arrivals=inside.Where(r=>r.Basis=="recorded"&&match.Players[r.Player].AgentCodename=="Sequoia").ToArray();
  static bool Together(NativeVfx.RecordedEffect a,NativeVfx.RecordedEffect b)=>a.Player!=b.Player&&a.OwnerActiveAt(b.TimeMs)&&b.OwnerActiveAt(a.TimeMs)&&Math.Abs(a.TimeMs-b.TimeMs)<50;
  // An Iso captured by the other team's Iso arrives with him: the caster is the one who held the ult last (inferred).
  long Held(NativeVfx.RecordedEffect a)=>effects.Where(r=>r.Path==IsoEquippedIdle&&r.Kind=="play"&&r.Player==a.Player&&r.OwnerPawn==a.OwnerPawn&&r.TimeMs<=a.TimeMs).Select(r=>r.TimeMs).DefaultIfEmpty(-1).Max();
  for(var i=0;i<arrivals.Length;i++)
  {
   var arrival=arrivals[i];var caster=arrival.Player;var other=Array.FindIndex(arrivals,r=>Together(r,arrival));
   if(other>=0){var later=Held(arrivals[other]).CompareTo(Held(arrival));if(later>0||later==0&&other<i)continue;}
   var realm=data.RealmIntervals.FirstOrDefault(r=>r.Player==caster&&arrival.OwnerActiveAt(r.StartMs)&&r.StartMs>=arrival.TimeMs-100&&r.StartMs<=arrival.TimeMs+1000);if(realm is null)continue;
   var started=data.RealmIntervals.Where(r=>r.ArenaGuid==realm.ArenaGuid&&r.StartMs>=arrival.TimeMs-100&&r.StartMs<=arrival.TimeMs+1000).Min(r=>r.StartMs);if(ults.Any(u=>u.Caster==caster&&u.RealmStartMs==started))continue;
   var victim=inside.Where(r=>Together(r,arrival)).Select(r=>r.Player).DefaultIfEmpty(-1).First();
   var next=arrivals.Where(r=>r.Player==caster&&r.TimeMs>realm.StartMs+1000).Select(r=>r.TimeMs).DefaultIfEmpty(long.MaxValue).Min();
   var windup=effects.FirstOrDefault(r=>r.Path==IsoFromArena&&r.Player==caster&&r.OwnerPawn==arrival.OwnerPawn&&r.TimeMs>arrival.TimeMs&&r.TimeMs<next);
   var hasDeparture=windup is not null||arrival.OwnerActiveAt(realm.EndMsInclusive);
   var departure=windup?.TimeMs??arrival.LimitOwnerEnd(realm.EndMsInclusive);
   ults.Add(new(caster,victim,realm.ArenaGuid,arrival.TimeMs,departure,"recorded FXC_Sequoia_X_WhileInArena play on the caster",hasDeparture?"recorded FXC_Sequoia_X_TeleportFromArena one-shot on the caster":"caster pawn ended without a same-pawn departure"){HasDeparture=hasDeparture,RealmStartMs=started});
  }
  return ults;
 }
 static Matrix3D IsoAt(Point3D native,double yawDeg)=>Trs((Vector3D)Ue(native),new(0,yawDeg,0),new(1,1,1));
 static bool? AllyOf(MatchData match,int owner,ReplayFrame frame)
 {
  return ViewerSide.Ally(match,frame,owner);
 }
 static NativeVfx.Actor? Particles(NativeVfx.Actor? actor)=>actor is null?null:actor with{Components=actor.Components.Where(c=>c.Type=="ParticleSystemComponent"&&c.Visible).ToArray()};
 // Cover layers drawn natively: the radianite fleck bursts (instance texture Emissive_Base on the generic parent). Not drawn: Wall2/Wall3
 // (Wall Background Transparent, Wall Exoflower) and the BaseContact/MainDecal layers sample only packed-channel/LUT/noise textures
 // that their unexported graphs combine, so no texture role can be read from the parameters.
 internal static readonly string[] IsoCoverNativeLayers=["Particle Spawn High","Particle Spawn Low"];
 // Particle materials whose whole look is built by an unexported graph: no instance parameter names a texture role, so the generic
 // name-ranked translation drew a placeholder. Their emitters are omitted on every path (AddSystem), with these reasons; the rest of the
 // system is unchanged. MVM_VFX_UNTRANSLATED_ON=1 draws them again (comparison only). Both are ps_suppressed_3P's (the shared 3P
 // suppression template of FXC_Sequoia_Player_Suppressed, -98 cm, i.e. at the feet), drawn on Haven by the recorded-kit dispatcher.
 internal static readonly IReadOnlyDictionary<string,string> UntranslatedParticleMaterials=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["/Game/Characters/Grenadier/S0/VFX/Materials/3P_SuppressionParticles_MAT"]="base material without instance parameters; its unexported graph combines pixel, noise, tech-pattern and LUT defaults with distance scaling (StartDistance/EndDistance/MaxSize), so no colour role is readable; name-ranked, tex_pixelsE_01 drew a grey checker column at the feet",
  ["/Game/Characters/Grenadier/S0/VFX/Materials/Suppression_V2_MAT"]="procedural triangle graph (Side/OuterTriRadius/CoreTriRadius scalars, no shape texture); without the graph it is a plain square with a white centre",
 };
 internal static bool UntranslatedParticlesOn=>Environment.GetEnvironmentVariable("MVM_VFX_UNTRANSLATED_ON")=="1";
 internal static string? UntranslatedParticle(NativeVfx.Emitter e)=>e.Material is { } m&&UntranslatedParticleMaterials.TryGetValue(m,out var why)?why:null;
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeVfx.ParticleSystemData,System.Runtime.CompilerServices.StrongBox<NativeVfx.ParticleSystemData?>> translatable=new();
 // The system without its untranslated emitters (the same instance when it has none, null when none remain); memoised per system so the
 // particle sample cache keeps hitting.
 internal static NativeVfx.ParticleSystemData? Translatable(NativeVfx.ParticleSystemData system)=>UntranslatedParticlesOn?system:translatable.GetValue(system,s=>
 {var kept=s.Emitters.Where(e=>UntranslatedParticle(e) is null).ToArray();return new(kept.Length==s.Emitters.Length?s:kept.Length==0?null:s with{Emitters=kept});}).Value;
 static void IsoUltWorld(List<Part> parts,NativeVfx vfx,AbilityData data,MatchData match,ReplayFrame frame,Point3D eye,ICollection<string>? notes)
 {
  if(vfx.RecordedEffects.Count==0)return;var t=frame.TimeMs;var ults=IsoUlts(vfx,data,match);var cameraArena=data.ArenaForCamera(frame.Camera);
  // (a) the arena blueprint's own particle components (Waves, YellowThreads; the reference dome components are bHiddenInGame), running
  // from the recorded arena actor spawn; drawn only for a camera inside that arena, like the static realm. Static meshes stay static.
  // Player visibility: the arena and its dome/covers leave with the hidden caster; per-player layers with their player.
  if(cameraArena is { } arena&&!frame.HidesPlayer(PlayerVisibility.OwnerOf(arena))&&Particles(vfx.ActorFor(arena.ClassPath)) is {Components.Length:>0} arenaParticles)
  {
   var m=IsoAt(arena.LocationCm,arena.YawDeg);AddActor(parts,vfx,arenaParticles,new(_=>m,(t-arena.StartMs)/1000d,double.PositiveInfinity,arena.ActorGuid,arena.ClassPath),true,eye,false);
   notes?.Add($"{arena.ClassPath} #{arena.ActorGuid}: native particle components from the recorded actor spawn (camera inside the arena)");
  }
  // Without any recorded stay in an arena the general recorded kit draws the ult's containers instead (AddRecordedKitEffects).
  if(ults.Count==0)return;
  if(cameraArena is { } arenaObject&&ults.LastOrDefault(u=>u.ArenaGuid==arenaObject.ActorGuid&&u.ArrivalMs<=t) is { } ult&&!frame.HidesPlayer(ult.Caster))
  {
   var at=IsoAt(arenaObject.LocationCm,arenaObject.YawDeg);
   // (b) dome intro: FXC_Sequoia_X_ArenaIntro's Dome_Intro (SEQ_X_Map_Intro_PS, +19 cm), started at the recorded arrival and kept until
   // the recorded departure windup. Inferred: the intro has no recorded RPC, and its 1 s InitialLifeSpan is not applied (the dome's
   // event-spawned shield/motif particles live 500 s, so the component must outlive the container).
   if(t>=ult.ArrivalMs&&t<ult.DepartureMs&&Particles(vfx.ActorFor(IsoArenaIntro)) is { } intro)
   {AddActor(parts,vfx,intro,new(_=>at,(t-ult.ArrivalMs)/1000d,(ult.DepartureMs-ult.ArrivalMs)/1000d,ult.ArenaGuid*17+1,IsoArenaIntro),true,eye,false);notes?.Add("Iso arena intro dome: inferred start at the recorded arrival "+ult.ArrivalMs);}
   // (c) dome outro: FXC_Sequoia_X_ArenaOutro's Dome_outro (SEQ_X_Map_Outro_PS) from the recorded departure windup for the container's
   // InitialLifeSpan (inferred link: the outro has no recorded RPC).
   if(ult.HasDeparture&&vfx.ActorFor(IsoArenaOutro) is { } outroActor&&Particles(outroActor) is { } outro)
   {
    var life=outroActor.Scalars.TryGetValue("InitialLifeSpan",out var l)?l:5;
    if(t>=ult.DepartureMs&&t<ult.DepartureMs+life*1000){AddActor(parts,vfx,outro,new(_=>at,(t-ult.DepartureMs)/1000d,life,ult.ArenaGuid*17+2,IsoArenaOutro),true,eye,false);notes?.Add("Iso arena outro: inferred start at the recorded departure windup "+ult.DepartureMs);}
   }
   // (d) covers: FXC_Sequoia_X_ArenaWallVFX (SEQ_X_Wave_Idle_PS) at each recorded cover actor of this arena, from the native cover
   // timeline's wall event (0.8 s) to its self-destruct timer (4.3 s) after the inferred activation anchor. 'Wall Background' (Wall1) stays
   // with the static cover's dedicated translation unless MVM_ISO_NATIVE_COVER_WALL=1; the natively drawn layers are listed above.
   var anchor=ult.RealmStartMs;var coverAge=(t-anchor)/1000d-CoverWallEventS;
   if(Environment.GetEnvironmentVariable("MVM_ABILITY_COVERS_OFF")!="1"&&coverAge>=0&&(t-anchor)/1000d<CoverSelfDestructS&&vfx.ActorFor(IsoWallVfx) is { } wallActor)
   {
    var layers=Environment.GetEnvironmentVariable("MVM_ISO_NATIVE_COVER_WALL")=="1"?[..IsoCoverNativeLayers,"Wall Background"]:IsoCoverNativeLayers;
    foreach(var c in wallActor.Components.Where(c=>c.Type=="ParticleSystemComponent"&&c.Visible))
    {
     if(vfx.System(c.Particle) is not { } wall)continue;var system=wall with{Emitters=wall.Emitters.Where(e=>layers.Contains(e.Name)).ToArray()};
     foreach(var cover in data.WorldObjects.Where(x=>x.Kind=="iso_cover"&&Math.Abs(x.LocationCm.Z-arenaObject.LocationCm.Z)<.01&&Math.Pow(x.LocationCm.X-arenaObject.LocationCm.X,2)+Math.Pow(x.LocationCm.Y-arenaObject.LocationCm.Y,2)<1000d*1000))
     {var cm=IsoAt(cover.LocationCm,cover.YawDeg);AddSystem(parts,vfx,system,new(_=>cm,coverAge,CoverSelfDestructS-CoverWallEventS,cover.ActorGuid,IsoWallVfx+" / "+c.Name+" / cover "+cover.ActorGuid),eye,false);}
    }
   }
  }
  var viewer=match.IndexOfGuid(frame.PovCharacterGuid);
  // (g) ult hands, third person: FXC_Sequoia_X_Equipped_Idle's 3P templates (VFX_Idle_bone, VFX_equip_LHand/RHAND) from the recorded play
  // (the equip) to its recorded stop (the teleport), at the drawn body rig's R_Hand/L_Hand bones with the components' native
  // EmitterOffset3P/Rotation3P/Scale3P. Inferred: the TP ult equip/cast montages are not drawn, so the particles follow the hands of the
  // app's displayed 3P pose; the HandsVFXIntro (X_Equip) timeline's target is not exported and is not applied.
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Path==IsoEquippedIdle&&r.Kind=="play"&&t>=r.TimeMs&&r.OwnerActiveAt(t)))
  {
   if(viewer==r.Player&&frame.Pov!=PovKind.None||frame.HidesPlayer(r.Player)||vfx.ActorFor(IsoEquippedIdle) is not { } hands)continue;var stop=((r.StopMs??t)-r.TimeMs)/1000d;var age=(t-r.TimeMs)/1000d;if(age>=stop+HandTailS)continue;
   foreach(var h in hands.HudParticles.Where(h=>h.Perspective=="3P"&&h.AttachPoint is not null))
   {
    if(vfx.System(h.Particle) is not { } system||BodyBoneUe(r.Player,t,h.AttachPoint!) is not { } now)continue;var local=Trs(h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1));var player=r.Player;var bone=h.AttachPoint!;var start=r.TimeMs;
    Matrix3D At(double s){var m=local;m.Append(BodyBoneUe(player,start+(long)Math.Round(s*1000),bone,true,r.OwnerPawn)??now);return m;}
    AddSystem(parts,vfx,system,new(At,age,stop,(r.EffectId??0)*13+h.Component.Length+h.Key!.Length,IsoEquippedIdle+" / "+h.Component+" / "+h.Key+" / player "+player),eye,false);
   }
  }
  // (h) loser kill: the recorded death override FXC_Sequoia_X_LoserKillEffect (the kill RPC's DeathMontageEffectOverride for the captured
  // player). Its 3P template SEQ_X_Killshot_PS at the corpse's Root bone + EmitterOffset3P (0, 0, 175), from the recorded death, bounded by
  // the container's DissolveTimeline length (inferred: the 1 s InitialLifeSpan would cut the timelines the finisher base keeps playing).
  // The corpse's hex dissolve on the same timeline is applied by the player renderer (AgentKitStates.CorpseEffect).
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Kind=="death_override"&&r.Path==IsoLoserKill&&t>=r.TimeMs&&r.OwnerActiveAt(t)))
  {
   if(frame.HidesPlayer(r.Player)||frame.HidesPlayer(ults.LastOrDefault(u=>u.ArrivalMs<=r.TimeMs&&(u.Victim==r.Player||u.Victim<0))?.Caster??-1)||vfx.ActorFor(IsoLoserKill) is not { } loser)continue;var life=NativeVfx.TimelineLength(loser,"DissolveTimeline")??4;var age=(t-r.TimeMs)/1000d;if(age>=life)continue;
   foreach(var h in loser.HudParticles.Where(h=>h.Perspective=="3P"&&h.AttachPoint is not null))
   {
    var bone=BodyBoneUe(r.Player,t,h.AttachPoint!)??(r.OwnerActiveAt(r.TimeMs-1)?CorpseRootUe(match,r.Player,r.TimeMs):null);if(bone is not { } b||vfx.System(h.Particle) is not { } system)continue;var m=Trs(h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1));m.Append(b);
    AddSystem(parts,vfx,system,new(_=>m,age,life,(int)(r.TimeMs%100000)*17+h.Component.Length,IsoLoserKill+" / "+h.Component+" / player "+r.Player),eye,false);notes?.Add($"Iso loser kill player {r.Player}: recorded death override at {r.TimeMs}");
   }
  }
  // (e) return markers (recorded at-location RPCs at the teleport, class inferred: FXC_Sequoia_X_TeleportMarker's team template). End
  // (inferred): the caster's at her recorded realm end (she returns there); the captured player's at the recorded corpse-return FXC
  // (ForceCorpseAnim / TimeoutCorpseTeleport), else the realm end. Then FXC_Sequoia_X_TeleportMarkerFinish for its InitialLifeSpan.
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Kind=="at_location"&&r.Path==IsoMarker&&r.LocationUe is not null&&t>=r.TimeMs))
  {
   if(frame.HidesPlayer(r.Player))continue;
   var again=vfx.RecordedEffects.Where(x=>x.Player==r.Player&&x.Kind=="at_location"&&x.Path==IsoMarker&&x.TimeMs>r.TimeMs+1000).Select(x=>(long?)x.TimeMs).Min()??long.MaxValue;// the player's next ult
   var realmEnd=data.RealmIntervals.Where(x=>x.Player==r.Player&&r.OwnerActiveAt(x.StartMs)&&x.StartMs>=r.TimeMs-100&&x.StartMs<again-100).Select(x=>(long?)x.EndMsInclusive).Min();
   var returned=vfx.RecordedEffects.Where(x=>x.Player==r.Player&&x.OwnerPawn==r.OwnerPawn&&x.TimeMs>r.TimeMs&&x.TimeMs<again&&(x.Path==IsoForceCorpse||x.Path==IsoCorpseTimeout)).Select(x=>(long?)x.TimeMs).Min();
   var end=r.LimitOwnerEnd(returned??realmEnd??r.TimeMs);var hasReturn=r.OwnerPawn is null||returned is not null||realmEnd is { } re&&r.OwnerActiveAt(re);
   var ally=AllyOf(match,r.Player,frame);var key=ally==true?"AllyTemplate":"EnemyTemplate";var m=Trs((Vector3D)r.LocationUe!.Value,new(0,r.YawDeg,0),new(1,1,1));
   if(t<end&&vfx.ActorFor(IsoMarker)?.HudParticles.FirstOrDefault(h=>h.Key==key) is { } marker&&vfx.System(marker.Particle) is { } markerSystem)
   {AddSystem(parts,vfx,markerSystem,new(_=>m,(t-r.TimeMs)/1000d,(end-r.TimeMs)/1000d,(r.EffectId??0)*7+1,IsoMarker+" / "+key+" / player "+r.Player),eye,false);notes?.Add($"Iso return marker player {r.Player}: recorded location, class inferred, inferred end {end}");}
   var finishActor=vfx.ActorFor(IsoMarkerFinish);var finishLife=finishActor?.Scalars.TryGetValue("InitialLifeSpan",out var fl)==true?fl:1;
   if(hasReturn&&t>=end&&t<end+finishLife*1000&&finishActor?.HudParticles.FirstOrDefault(h=>h.Key==key) is { } finish&&vfx.System(finish.Particle) is { } finishSystem)
    AddSystem(parts,vfx,finishSystem,new(_=>m,(t-end)/1000d,finishLife,(r.EffectId??0)*7+2,IsoMarkerFinish+" / "+key+" / player "+r.Player),eye,false);
  }
  // (f) 3P suppression: FXC_Sequoia_Player_Suppressed's ParticleSystem component (ps_suppressed_3P, -98 cm) on each recorded play, following
  // the player's recorded root, from the recorded play to the recorded stop plus the container's EffectTailTime. Not over the
  // player's own first-person view (inferred: a 3P component).
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Path==IsoSuppressed&&r.Kind=="play"&&t>=r.TimeMs&&r.OwnerActiveAt(t)))
  {
   if(viewer==r.Player&&frame.Pov!=PovKind.None||frame.HidesPlayer(r.Player)||vfx.ActorFor(IsoSuppressed) is not { } actor||Particles(actor) is not {Components.Length:>0} comps)continue;
   var stop=r.LimitOwnerEnd(r.StopMs??RealmStop(data,r));var tail=actor.Scalars.TryGetValue("EffectTailTime",out var tt)?tt:0;if(t>=stop+tail*1000)continue;
   PlayerSample? Sample(long time)=>r.OwnerActiveAt(time)?match.Sample(r.Player,time):null;
   var first=Sample(r.TimeMs)??Sample(r.TimeMs+50);if(first is null)continue;var player=r.Player;var start=r.TimeMs;
   Matrix3D Follow(double s){var x=Sample(start+(long)Math.Round(s*1000)) is {Alive:true} p?p:first.Value;return IsoAt(x.NativeRootCm,x.ViewYawDeg);}
   // TriangleCore_V2's Suppression_V2_MAT draws its triangle procedurally (Side/OuterTriRadius/CoreTriRadius scalars, no shape texture):
   // with the graph unexported it would be a plain quad, so that emitter is left out. Rectangles_V2's 3P_SuppressionParticles_MAT has no
   // readable colour role either: AddSystem omits both (UntranslatedParticleMaterials); this filter remains for MVM_VFX_UNTRANSLATED_ON=1.
   var list=new List<Part>();
   AddActor(list,vfx,comps,new(Follow,(t-start)/1000d,(stop-start)/1000d,(r.EffectId??0)*11+3,IsoSuppressed+" / player "+player),true,eye,false);
   parts.AddRange(list.Where(p=>!p.Source.EndsWith("/ TriangleCore_V2",StringComparison.Ordinal)));
  }
 }
 // End of the player's stay in the arena that belongs to this effect: the first one that ends after it, not one of a later ult.
 internal static long RealmStop(AbilityData data,NativeVfx.RecordedEffect r)
 {var own=data.RealmIntervals.Where(x=>x.Player==r.Player&&r.OwnerActiveAt(x.StartMs)&&x.StartMs<=r.TimeMs+30000).ToArray();return own.Where(x=>x.EndMsInclusive>=r.TimeMs).Select(x=>(long?)x.EndMsInclusive).Min()??own.Select(x=>x.EndMsInclusive).DefaultIfEmpty(r.TimeMs).Max();}
 // Camera-attached HUD particles of the recorded containers on the POV player (screen transitions, suppression). End: the recorded stop
 // (continuous), else the container's InitialLifeSpan (one-shot); the HUD component's ParticleDuration bounds activation (inferred
 // meaning). Comp_FXC_HUD_Particle's class defaults DestroyHUD_OnFXC_Stop/End (native, true) remove the HUD particles at that end;
 // otherwise the container's EffectTailTime keeps live particles after it. Containers with FadeInDuration/FadeOutDuration (the teleport screens)
 // scale the opacity of parts whose material exposes FadeIn/FadeOut by (1 - FadeIn track) x (1 - FadeOut track), the native timeline
 // curves played over those durations - a translation of the timeline-to-material binding, which the cooked blueprint holds. FadeOut
 // starts (inferred, from TeleportingToArena and IsCharacterInArena): at the player's recorded arrival for the to-arena screen, at the
 // player's recorded realm end for the from-arena screen.
 // These newly recovered kit systems require material-graph translations that the generic particle path does not implement.
 // Native frame review showed a hard rectangular ink card and two faceted strips. Keep the recorded states, assets and 3P data;
 // do not present the raw packed fields as an accepted first-person game effect.
 internal static string? RecordedHudUnsupported(string? container)=>container switch
 {
  "/Game/Characters/AggroBot/S0/Ability_E/FXC_Aggrobot_GoopFlash_Buff"=>"Native ink Cpack/Alpha Erode/Bulge and grey transmittance graph are not translated; raw fields form a rectangular screen card.",
  "/Game/Characters/Sequoia/S0/Ability_E/WreckingBall/FXC_Sequoia_E_AbsorberActive"=>"Native shield HUD packed masks, dissolve and camera graph are not translated; the generic surface forms faceted strips.",
  _=>null
 };
 // Common camera-attached 1P HUD overlays (concuss, decay/vulnerable buffs, reveal feedback, Harmonize, Omen teleport) that render cleanly
 // with smooth translucent fade-in/fade-out and capped screen opacity instead of being dropped as opaque flat cards.
 internal static bool DrawsTranslucentHudScreen(string container)
 {
  if(RecordedHudUnsupported(container) is not null)return false;
  var name=container[(container.LastIndexOf('/')+1)..];
  return name is "FXC_Global_ConcussedWavy_Prototype" or "FXC_Buff_Decay" or "FXC_Buff_Vulnerable" or "FXC_BountyHunter_E_LoSReveal" or "FXC_BountyHunter_WhileTrailed" or "FXC_Wraith_X_GlobalTeleport_Equip"
   ||(name.StartsWith("FXC_BountyHunter_",StringComparison.Ordinal)&&name.EndsWith("_ReactivatedFeedbackVisual",StringComparison.Ordinal))
   ||(name.StartsWith("FXC_Gumshoe_",StringComparison.Ordinal)&&name.Contains("Reveal",StringComparison.Ordinal))
   ||name.StartsWith("FXC_Iris_Harmonize_",StringComparison.Ordinal);
 }
 // The game puts these effects on the player's own screen, and their masks, colours and wipes are worked out inside the material. Without
 // them a card that takes up a good part of the view is a flat picture hanging in the air (the bars of a rewind, a boost or a teleport,
 // the rings of a second life). Drawn are the reviewed screens, materials with a look of their own, translucent HUD overlays, and small sparks; the rest is named.
 internal const double ScreenCardShare=.25;// of its distance: about a tenth of the width of the view
 internal static bool FlatScreenCard(NativeVfx vfx,string container,Part p)=>!UntranslatedParticlesOn&&!DrawsOwnerCameraEffects(container)&&!DrawsTranslucentHudScreen(container)&&!Fading(vfx,p)&&vfx.ScreenBuff(p.Surface.Material) is null&&vfx.Trail(p.Surface.Material) is null&&(p.Game is{Way:EffectLooks.Way.Sprite} g?Math.Max(Math.Abs(g.Particle[24]),Math.Abs(g.Particle[25]))>ScreenCardShare*Math.Max(g.Particle[20],1e-3):LargeOnScreen(p.Vertices));
 // Whether the material has the two numbers a screen effect is faded in and out by.
 static bool Fading(NativeVfx vfx,Part p)=>p.Game is null?p.Surface.Fades:(vfx.SpriteSurfaceFor(p.Surface.Material)??vfx.SurfaceFor(p.Surface.Material))?.Fades==true;
 static bool MaterialFades(NativeVfx vfx,string? material)=>material is not null&&(vfx.SpriteSurfaceFor(material)??vfx.SurfaceFor(material))?.Fades==true;
 // Vertices in the camera's own space: x forward, y and z across, twelve numbers each.
 internal static bool LargeOnScreen(float[] v)
 {
  if(v.Length<12)return false;double far=0,y0=double.MaxValue,y1=double.MinValue,z0=double.MaxValue,z1=double.MinValue;
  for(var i=0;i+11<v.Length;i+=12){far+=v[i];y0=Math.Min(y0,v[i+1]);y1=Math.Max(y1,v[i+1]);z0=Math.Min(z0,v[i+2]);z1=Math.Max(z1,v[i+2]);}
  return Math.Max(y1-y0,z1-z0)>ScreenCardShare*Math.Max(far/(v.Length/12),1e-3);
 }
 // The recorded effects of this kind that are left out, for the match's list: how many times, by container.
 // Checks whether any HUD emitter is actually suppressed (untranslated or dropped by FlatScreenCard) rather than flagging every camera-attached HUD container.
 internal static IReadOnlyDictionary<string,int> ScreenEffectsLeftOut(NativeVfx vfx,IEnumerable<NativeVfx.RecordedEffect> effects)
 {
  var known=new Dictionary<string,bool>(StringComparer.Ordinal);var left=new Dictionary<string,int>(StringComparer.Ordinal);
  bool Left(string path)
  {
   if(RecordedHudUnsupported(path) is not null)return true;
   if(DrawsOwnerCameraEffects(path)||DrawsTranslucentHudScreen(path)||vfx.ActorFor(path) is not { } actor)return false;
   var huds=actor.HudParticles.Where(h=>h.Perspective=="HUD"&&h.Camera&&h.Socket is null).ToArray();if(huds.Length==0)return false;
   var life=actor.Scalars.TryGetValue("InitialLifeSpan",out var l)&&l>0?l:double.NaN;
   foreach(var hud in huds)
   {
    if(vfx.System(hud.Particle) is not { } system)continue;
    if(!UntranslatedParticlesOn&&system.Emitters.Any(e=>UntranslatedParticle(e) is not null&&vfx.HasSurface(e.Material,false)))return true;
    var bound=hud.Duration is >0 and var d?d:life;
    double[] ages=double.IsFinite(bound)&&bound<.1?[bound*.5]:[.1,.5,1.0];
    var m=Trs(hud.Offset,default,new(1,1,1));
    foreach(var age in ages)
    {
     if(double.IsFinite(bound)&&age>bound&&ages.Length>1)continue;
     var list=new List<Part>();AddSystem(list,vfx,system,new(_=>m,age,double.PositiveInfinity,1,path+" / "+hud.Component),View.Pov,true);
     if(list.Count>0)
     {
      if(list.Any(p=>p.Alpha>.001f&&p.Game is not{Strength:<=.001f}&&FlatScreenCard(vfx,path,p)))return true;
      continue;
     }
     // Particles spawned directly at camera origin (0,0,0) produce no sprite quad in AddSystem; evaluate raw sizes so large origin cards are still caught.
     if(!UntranslatedParticlesOn&&vfx.Evaluate(system,age,1,double.PositiveInfinity).Any(p=>
     {
      var mat=p.Emitter.Material;if(mat is null||p.Surface is null&&GameLook(vfx,p.Emitter,mat,null) is null)return false;
      if(MaterialFades(vfx,mat)||vfx.ScreenBuff(mat) is not null||vfx.Trail(mat) is not null)return false;
      var c=m.Transform(p.Position)+(p.Emitter.LocalSpace?m.Transform(p.Drift):p.Drift);
      return Math.Max(Math.Abs(p.Size.X),Math.Abs(p.Size.Y))>ScreenCardShare*Math.Max(c.X,1e-3);
     }))return true;
    }
   }
   return false;
  }
  foreach(var fx in effects)
  {
   if(fx.Path is not { } path||fx.Kind is not("play" or "oneshot"))continue;if(!known.TryGetValue(path,out var gone))known[path]=gone=Left(path);
   if(gone)left[path]=left.GetValueOrDefault(path)+1;
  }
  return left;
 }
 static double TranslucentHudFade(NativeVfx.Actor actor,double age,double stop,double tail)
 {
  var fadeIn=actor.Scalars.TryGetValue("FadeInDuration",out var fi)&&fi>0?fi:actor.Scalars.TryGetValue("FadeTime",out var ft)&&ft>0?ft:.15;
  var fadeOut=actor.Scalars.TryGetValue("FadeOutDuration",out var fo)&&fo>0?fo:actor.Scalars.TryGetValue("FadeTime",out var ft2)&&ft2>0?ft2:Math.Max(.2,tail);
  var a=Math.Clamp(age/Math.Max(.01,fadeIn),0,1);
  var total=double.IsFinite(stop)?stop+tail:double.PositiveInfinity;
  var b=double.IsFinite(total)&&total>age?Math.Clamp((total-age)/Math.Max(.01,fadeOut),0,1):1;
  var cap=actor.Scalars.TryGetValue("MaxOpacity",out var mo)&&mo is >0 and <=1?mo:.45;
  return Math.Clamp(a*b,0,1)*cap;
 }
 static void IsoUltPov(List<Part> parts,NativeVfx vfx,AbilityData data,MatchData match,ReplayFrame frame,int player)
 {
  var t=frame.TimeMs;
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Player==player&&r.Kind is "play" or "oneshot"&&r.Path is not null&&t>=r.TimeMs&&r.TimeMs>=t-60000&&r.OwnerActiveAt(t)))
  {
   if(RecordedHudUnsupported(r.Path) is not null)continue;
   if(vfx.ActorFor(r.Path!) is not { } actor)continue;var huds=actor.HudParticles.Where(h=>h.Perspective=="HUD"&&h.Camera&&h.Socket is null).ToArray();if(huds.Length==0)continue;
   var isIso=r.Path!.StartsWith(IsoX,StringComparison.Ordinal)||r.Path==IsoSuppressed;
   var life=actor.Scalars.TryGetValue("InitialLifeSpan",out var l)&&l>0?l:double.NaN;
   if(double.IsNaN(life)&&!isIso)
   {
    if(r.TimedStateDuration is >0 and var td)life=td;
    else if(r.BuffDuration is >0 and var bd)life=bd;
    else if(huds.Select(h=>h.Duration).OfType<double>().Where(d=>d>0).DefaultIfEmpty(0).Max() is >0 and var hd)life=hd;
   }
   double end=r.Kind=="play"
    ?r.LimitOwnerEnd(r.StopMs??(isIso?RealmStop(data,r):!double.IsNaN(life)?r.TimeMs+(long)Math.Round(life*1000):t+1))
    :double.IsNaN(life)?r.TimeMs:r.TimeMs+life*1000;
   var hudClass=vfx.ComponentClass("/Game/Characters/Components/Comp_FXC_HUD_Particle");var destroy=NativeVfx.Flag(hudClass,r.Kind=="play"?"DestroyHUD_OnFXC_Stop":"DestroyHUD_OnFXC_End",false);
   var tail=destroy?0:actor.Scalars.TryGetValue("EffectTailTime",out var tt)?tt:0;var age=(t-r.TimeMs)/1000d;if(t>=end+tail*1000)continue;
   var fade=IsoScreenFade(vfx,data,actor,r,t);var translucentHud=DrawsTranslucentHudScreen(r.Path!);
   foreach(var hud in huds)
   {
    if(vfx.System(hud.Particle) is not { } system)continue;var stop=(end-r.TimeMs)/1000d;if(hud.Duration is > 0 and var d)stop=Math.Min(stop,d);if(age>=stop+tail&&!double.IsNaN(stop))continue;
    var m=Trs(hud.Offset,default,new(1,1,1));var list=new List<Part>();AddSystem(list,vfx,system,new(_=>m,age,stop,(r.EffectId??(int)(r.TimeMs%100000))*31+hud.Component.Length,r.Path+" / "+hud.Component),new Point3D(0,0,0),true);
    var hudScale=translucentHud?TranslucentHudFade(actor,age,stop,tail):1;
    parts.AddRange(list.Select(p=>
    {
     var hasNativeLook=Fading(vfx,p)||vfx.ScreenBuff(p.Surface.Material) is not null||vfx.Trail(p.Surface.Material) is not null;
     var scale=fade<1&&Fading(vfx,p)?fade:translucentHud&&!hasNativeLook?hudScale:1;
     return scale>=1?p:p.Game is null?p with{Alpha=(float)(p.Alpha*scale)}:AtStrength(p,(float)scale);
    }).Where(p=>p.Alpha>.001f&&p.Game is not{Strength:<=.001f}&&!FlatScreenCard(vfx,r.Path!,p)));
   }
  }
 }
 // Teleport dissolve (Comp_FXC_Sequoia_X_3PTeleportDissolve in FXC_Sequoia_X_TeleportToArena, one-shot recorded on both participants):
 // the container's DissolveTimeline (1.2 s; its HexaFade track ends at 1.25 s) is taken to start at the recorded one-shot (inferred). The
 // HexaFade track reaches 0 at 0.5 s, the recorded teleport.
 // Return dissolve (the same component in FXC_Sequoia_X_TeleportFromArena, one-shot recorded on the caster at her return windup): its
 // DissolveTimeline's HexaFade starts at 0 (body fully dissolved) and rebuilds the body by 0.25 s; its RemoveDissolveMaterials event key
 // (0.2 s) restores the normal materials. Inferred start: the caster's recorded realm end, the teleport back to her return marker (a
 // timeline that begins fully dissolved cannot start while she is still drawn in the arena; the one-shot's recorded TimedStateDuration,
 // 0.5 s, is exactly windup -> realm end here). The 2 s emissive/opacity tail past the event is not drawn (materials removed).
 internal const string IsoToArena=IsoX+"FXC_Sequoia_X_TeleportToArena",IsoDissolveComponent=IsoX+"Comp_FXC_Sequoia_X_3PTeleportDissolve";
 // The kill RPC names this montage explicitly. Do not replace ordinary deaths with an inferred ability-specific clip.
 // The caller still verifies that the native clip exists; a pack without this recorded field keeps its existing fallback.
 internal static string? RecordedDeathAnimation(int player,long deathMs)
 {
  if(!System.IO.File.Exists(System.IO.Path.Combine(NativeVfx.DataDirectory,"native-vfx.json")))return null;
  var name=NativeVfx.LoadBundled().RecordedEffects.FirstOrDefault(r=>r.Player==player&&r.Kind=="death_override"&&r.Basis=="recorded"&&r.OwnerActiveAt(deathMs)&&Math.Abs(r.TimeMs-deathMs)<=100)?.DeathMontage;
  return name?.EndsWith("_Montage",StringComparison.Ordinal)==true?name[..^8]:null;
 }
 internal static (string Container,double Age)? IsoBodyDissolve(int player,long timeMs)
 {
  if(!Enabled||!IsoUltEnabled)return null;var vfx=NativeVfx.LoadBundled();
  foreach(var r in vfx.RecordedEffects)if(r.Player==player&&r.Path==IsoToArena&&r.Kind=="oneshot"&&r.OwnerActiveAt(timeMs)&&timeMs>=r.TimeMs&&timeMs<r.TimeMs+DissolveLengthMs(vfx,IsoToArena))return(IsoToArena,(timeMs-r.TimeMs)/1000d);
  foreach(var r in vfx.RecordedEffects)if(r.Player==player&&r.Path==IsoFromArena&&r.Kind=="oneshot"&&r.OwnerActiveAt(timeMs)&&IsoReturnMs(r) is { } start&&timeMs>=start&&timeMs<start+ReturnDissolveMs(vfx))return(IsoFromArena,(timeMs-start)/1000d);
  return null;
 }
 // The caster's recorded realm end after the from-arena windup one-shot (the inferred start of the return dissolve).
 internal static long? IsoReturnMs(NativeVfx.RecordedEffect windup)=>AbilityData.LoadBundled().RealmIntervals.Where(x=>x.Player==windup.Player&&x.Active(windup.TimeMs)&&windup.OwnerActiveAt(x.StartMs)&&windup.OwnerActiveAt(x.EndMsInclusive)).Select(x=>(long?)x.EndMsInclusive).FirstOrDefault();
 internal static long ReturnDissolveMs(NativeVfx vfx)=>vfx.ActorFor(IsoFromArena) is { } a&&NativeVfx.TimelineEvent(a,"RemoveDissolveMaterials") is > 0 and var e?(long)Math.Round(e*1000):0;
 // Body/corpse effect strings (AgentKitStates) -> the dissolve container and its timeline age.
 internal static (string Container,float Age)? IsoDissolveEffect(string? effect)
 {
  if(effect is null||!effect.StartsWith("iso_",StringComparison.Ordinal))return null;var at=effect.IndexOf('@');if(at<0)return null;
  var container=effect[..at] switch{"iso_teleport_dissolve"=>IsoToArena,"iso_return_dissolve"=>IsoFromArena,"iso_loser_dissolve"=>IsoLoserKill,_=>null};
  return container is not null&&float.TryParse(effect[(at+1)..],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var age)?(container,age):null;
 }
 static long DissolveLengthMs(NativeVfx vfx,string container)=>vfx.ActorFor(container) is { } a&&NativeVfx.TimelineTrack(a,"HexaFade") is {Length:>0} k?(long)Math.Ceiling(k[^1].T*1000):0;
 // Native SEQ_X_TP_MI parameters and the timeline tracks by their exact names (HexaFade, TextureScale, OpacityTP/EmissiveTP To UltWorld).
 internal sealed record IsoDissolveParameters(Vector3D ColorBG,Vector3D Edge,Vector3D Rim,Vector3D Highlight,double EmissiveBrightness,double EdgeThickness,double RimExp,double RimFade,double ScaleU,double ScaleV,string? Mask,string? Ripple,
  (double T,double V,string Mode,double Arrive,double Leave)[] HexaFade,(double T,double V,string Mode,double Arrive,double Leave)[] TextureScale,(double T,double V,string Mode,double Arrive,double Leave)[] Opacity,(double T,double V,string Mode,double Arrive,double Leave)[] Emissive);
 // Per container: TeleportToArena's DissolveTimeline names its tracks "OpacityTP/EmissiveTP To UltWorld"; LoserKillEffect's names them
 // Brightness/EmissiveTP/RimFade (Brightness and RimFade drive graph inputs whose wiring is not exported and are not applied).
 static readonly Dictionary<string,IsoDissolveParameters?> isoDissolves=new(StringComparer.Ordinal);
 internal static IsoDissolveParameters? IsoDissolve(string? container=null)
 {
  if(!NativeVfx.AbilityPatchCompatible)return null;
  container??=IsoToArena;lock(isoDissolves)if(isoDissolves.TryGetValue(container,out var cached))return cached;IsoDissolveParameters? result=null;
  if(NativeVfx.BundleAvailable&&NativeVfx.LoadBundled() is var vfx&&vfx.ActorFor(container) is { } fxc&&vfx.ActorFor(IsoDissolveComponent) is not null&&vfx.MaterialData("/Game/Characters/Sequoia/S0/VFX/X/Materials/SEQ_X_TP_MI") is { } m)
  {
   Vector3D C(string n)=>NativeVfx.Color(m,n,out _)??new(0,0,0);double S(string n,double f)=>NativeVfx.Scalar(m,n)??f;(double T,double V,string Mode,double Arrive,double Leave)[] Track(params string[] names){foreach(var n in names)if(NativeVfx.TimelineTrack(fxc,n) is {Length:>0} k)return k;return [];}
   result=new(C("ColorBG"),C("EdgeColor"),C("RimColor"),C("HighlightColor"),S("Emissive Brightness",10),S("EdgeThicknes",3),S("RimExp",1.2),S("RimFade",7),S("DM_ScaleU",.7),S("DM_ScaleV",.7),vfx.TexturePath(m,"DissolveMask"),vfx.TexturePath(m,"Emissive Color"),
    Track("HexaFade"),Track("TextureScale"),Track("OpacityTP To UltWorld"),Track("EmissiveTP To UltWorld","EmissiveTP"));
  }
  lock(isoDissolves)isoDissolves[container]=result;return result;
 }
 // A drawn body bone as a UE-space frame (rows = the bone's UE-local axes; glTF bone-local = UE (X, Z, Y)), from RecordedPlayers' posed rig
 // (corpses included while drawn). Past times (`quantised`) step at 1/30 s so world-space particles reuse cached poses.
 static Matrix3D? BodyBoneUe(int player,long time,string bone,bool quantised=false,RecordedPawnSpan? pawn=null)
 {
  if(!RecordedPlayers.Available||pawn?.Contains(time)==false)return null;
  if(quantised){var step=(long)(Math.Round(time*30/1000d)*1000/30);if(pawn?.Contains(step)!=false)time=step;}
  if(RecordedPlayers.LoadBundled().BoneFrameAt(player,time,bone) is not { } f)return null;
  var x=Ue(f.X);var y=Ue(f.Z);var z=Ue(f.Y);var o=Ue(f.Origin);return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,o.X,o.Y,o.Z,1);
 }
 // Without drawn bodies (MVM_PLAYERS_OFF): the corpse root from the last alive recorded sample (capsule centre minus its half height).
 static Matrix3D? CorpseRootUe(MatchData match,int player,long deathMs)
 {if(match.Sample(player,deathMs-1) is not {Alive:true} s)return null;var r=s.NativeRootCm;return IsoAt(new(r.X,r.Y,r.Z-RecordedSecondActor.CapsuleHalfHeightCm),s.ViewYawDeg);}
 // Ult hands, first person: FXC_Sequoia_X_Equipped_Idle's 1P templates on the POV caster's drawn arms, in the viewmodel's camera space
 // (x forward, y left, z up, cm), drawn with the viewmodel projection. Attach points resolve as sockets of the core 1P skeleton
 // (L_Palm_VFX, R_Palm_VFX: parent bone + native relative transform) or as arm bones (R_WeaponPoint), then the components' native
 // EmitterOffset1P/Rotation1P/Scale1P. Recorded: the play (equip) and stop (teleport). The 1P arms play the native Iso_X equip/cast
 // clips; their selection/phase is reconstructed (PresentationBindings.SelectAbility). Inferred: world-space emitters spawn relative to
 // the current hand pose (past viewmodel poses are not kept), and the HandsVFXIntro timeline is not applied.
 internal static IReadOnlyList<Part> PovHands(ReplayFrame frame,Func<string,Matrix3D?> armBone)
 {
  var parts=new List<Part>();if(!Enabled||!IsoUltEnabled||frame.PovCharacterGuid<=0||frame.Pov==PovKind.None)return parts;var vfx=NativeVfx.LoadBundled();var match=MatchData.LoadBundled();
  var player=match.IndexOfGuid(frame.PovCharacterGuid);if(player<0||vfx.ActorFor(IsoEquippedIdle) is not { } hands)return parts;var t=frame.TimeMs;activeVfxView=View.Pov;
  foreach(var r in vfx.RecordedEffects.Where(r=>r.Player==player&&r.Path==IsoEquippedIdle&&r.Kind=="play"&&t>=r.TimeMs&&r.OwnerActiveAt(t)))
  {
   var stop=((r.StopMs??t)-r.TimeMs)/1000d;var age=(t-r.TimeMs)/1000d;if(age>=stop+HandTailS)continue;
   foreach(var h in hands.HudParticles.Where(h=>h.Perspective=="1P"&&h.AttachPoint is not null))
   {
    if(vfx.System(h.Particle) is not { } system)continue;var socket=vfx.Socket(FpCoreSkeleton,h.AttachPoint!);if(armBone(socket?.Bone??h.AttachPoint!) is not { } bone)continue;
    var m=Trs(h.EmitterOffset,h.EmitterRotation,h.EmitterScale??new(1,1,1));if(socket is not null)m.Append(Trs(socket.Location,socket.RotationDeg,socket.Scale));m.Append(bone);
    AddSystem(parts,vfx,system,new(_=>m,age,stop,(r.EffectId??0)*13+h.Component.Length+h.Key!.Length,IsoEquippedIdle+" / "+h.Component+" / "+h.Key),new Point3D(0,0,0),true);
   }
  }
  return parts.OrderByDescending(p=>p.Depth).ToList();
 }
 // The captured player's corpse dissolve: the recorded loser-kill death override drives the container's DissolveTimeline (HexaFade,
 // EmissiveTP by their exact track names) on SEQ_X_TP_MI through the dissolve component it carries, from the recorded death (inferred:
 // the timeline starts with the container) to the end of its HexaFade track (3.5 s): the body wipes out by 2.2 s, stays hidden through
 // 2.8 s and is restored at 3.4-3.5 s.
 internal static double? IsoLoserDissolveAge(int player,long timeMs,long deathMs)
 {
  if(!Enabled||!IsoUltEnabled)return null;var vfx=NativeVfx.LoadBundled();
  foreach(var r in vfx.RecordedEffects)if(r.Player==player&&r.Kind=="death_override"&&r.Path==IsoLoserKill&&r.OwnerActiveAt(deathMs)&&r.OwnerActiveAt(timeMs)&&Math.Abs(r.TimeMs-deathMs)<=100&&timeMs>=r.TimeMs&&timeMs<r.TimeMs+DissolveLengthMs(vfx,IsoLoserKill))return(timeMs-r.TimeMs)/1000d;
  return null;
 }
 // FXC_Sequoia_X_ForceCorpseAnim (recorded play on the captured player after the duel) returns the loser's corpse: its native
 // Comp_FXC_PlayAnimation_ShooterCharacter plays 3P_Animation TP_Core_Death_BigN_Montage at StartTime 10.0 (values transcribed from the
 // exported component; past the clip's end, i.e. its final pose). Placed at the player's recorded return marker (location, floor height
 // and yaw of the at-location RPC whose class is inferred). Only for a death with the recorded loser-kill override.
 internal static (Point3D NativeRootCm,double YawDeg,string Clip,long PoseAgeMs)? IsoCorpseReturn(int player,long timeMs,long deathMs)
 {
  if(!Enabled||!IsoUltEnabled)return null;var vfx=NativeVfx.LoadBundled();
  var death=vfx.RecordedEffects.FirstOrDefault(r=>r.Player==player&&r.Kind=="death_override"&&r.Path==IsoLoserKill&&r.OwnerActiveAt(deathMs)&&r.OwnerActiveAt(timeMs)&&Math.Abs(r.TimeMs-deathMs)<=100);if(death is null)return null;
  var force=vfx.RecordedEffects.FirstOrDefault(r=>r.Player==player&&r.OwnerPawn==death.OwnerPawn&&r.Path==IsoForceCorpse&&r.TimeMs>deathMs);if(force is null||timeMs<force.TimeMs)return null;
  var marker=vfx.RecordedEffects.LastOrDefault(r=>r.Player==player&&r.OwnerPawn==death.OwnerPawn&&r.Kind=="at_location"&&r.Path==IsoMarker&&r.LocationUe is not null&&r.TimeMs<deathMs);if(marker is null)return null;
  var m=marker.LocationUe!.Value;return(new(m.X,-m.Y,m.Z+RecordedSecondActor.CapsuleHalfHeightCm),marker.YawDeg,"TP_Core_Death_BigN",10000+(timeMs-force.TimeMs));
 }
 internal static double IsoScreenFade(NativeVfx vfx,AbilityData data,NativeVfx.Actor actor,NativeVfx.RecordedEffect r,long t)
 {
  if(!actor.Scalars.TryGetValue("FadeInDuration",out var fadeIn)||!actor.Scalars.TryGetValue("FadeOutDuration",out var fadeOut))return 1;
  var inKeys=NativeVfx.TimelineTrack(actor,"FadeIn");var outKeys=NativeVfx.TimelineTrack(actor,"FadeOut");var x=(t-r.TimeMs)/1000d;
  var a=1-Math.Clamp(NativeVfx.EvalCurve(inKeys,x/Math.Max(1e-3,fadeIn),0),0,1);
  var toArena=actor.Flags?.TryGetValue("TeleportingToArena",out var to)!=true||to;
  var realm=data.RealmIntervals.FirstOrDefault(z=>z.Player==r.Player&&r.OwnerActiveAt(z.StartMs)&&r.OwnerActiveAt(z.EndMsInclusive)&&z.EndMsInclusive>=r.TimeMs-100);
  var arrival=vfx.RecordedEffects.Where(z=>z.Player==r.Player&&z.OwnerPawn==r.OwnerPawn&&z.Path==IsoWhileInArena&&z.TimeMs>=r.TimeMs).Select(z=>(long?)z.TimeMs).FirstOrDefault();
  long? outStart=toArena?arrival:realm?.EndMsInclusive;
  var b=outStart is { } o&&t>=o?1-Math.Clamp(NativeVfx.EvalCurve(outKeys,(t-o)/1000d/Math.Max(1e-3,fadeOut),0),0,1):1;
  return Math.Clamp(a*b,0,1);
 }
}
