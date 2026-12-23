namespace ValorantMvm;

// Chamber's Q/X are native gun actors, not AbilityData ability-equipment entries. Resolve the
// already pinned weapon-state inventory join before selecting their source viewmodels. The
// adapter is roster/class based: no Haven actor GUID, replay hash, timestamp or ammo heuristic.
internal static class HavenChamber
{
 internal const string Agent="Deadeye";
 internal const string Headhunter="Gun_Deadeye_Q_Pistol";
 internal const string TourDeForce="Gun_Deadeye_X_Giantslayer_Prototype_FIreRatePrototype";
 internal const string Teleport="Chamber_E_Teleport";
 internal const string CardTransition="Chamber_Card_Transition";
 internal const string TeleportDepart="/Game/Characters/Deadeye/S0/Ability_E/FXC_Deadeye_E_Teleport_Depart";
 internal const string TeleportArrive="/Game/Characters/Deadeye/S0/Ability_E/FXC_Deadeye_E_Teleport_Arrive";
 internal const string TrapToTeleport="/Game/Characters/Deadeye/S0/Ability_E/FXC_Deadeye_E_TraptoTP";
 internal const string TeleportToTrap="/Game/Characters/Deadeye/S0/Ability_E/FXC_Deadeye_E_TPtoTrap";
 internal const string HeadhunterPath="/Game/Characters/Deadeye/S0/Ability_Q/Gun/"+Headhunter;
 internal const string TourDeForcePath="/Game/Characters/Deadeye/S0/Ability_X/Gun_Giantslayer/"+TourDeForce;
 internal const string PistolFire="/Game/Characters/Deadeye/S0/Ability_Q/Gun/FXC/FXC_Deadeye_S0_SlowPistolFire";
 internal const string PistolFireZoomed=PistolFire+"_Zoomed";
 internal const string PistolFastEquip="/Game/Characters/Deadeye/S0/Ability_Q/Gun/FXC/FXC_Deadeye_S0_SlowPistol_FastEquip";
 internal const string SniperFire="/Game/Characters/Deadeye/S0/Ability_X/Gun_Giantslayer/FXC/FXC_Deadeye_S0_Sniper_Fire";
 internal const string SniperFireZoomed="/Game/Characters/Deadeye/S0/Ability_X/Gun_Giantslayer/FXC/FXC_Deadeye_S0_Sniper_Child_FireZoomed";
 static readonly ReplayCache<IReadOnlyList<AbilityViewmodels.Effect>> gunEffects=new();
 static readonly ReplayCache<IReadOnlyList<AbilityViewmodels.Effect>> combinedEffects=new();
 internal static bool InferredReadyEnabled=>Environment.GetEnvironmentVariable("MVM_CHAMBER_INFERRED_EQUIP_OFF")!="1";
 internal static string? GunClass(string? path)=>path switch{HeadhunterPath=>Headhunter,TourDeForcePath=>TourDeForce,_=>null};
 // Every one of his own guns that somebody holds in this match.
 internal static IEnumerable<string> Held(MatchData match,RecordedWeaponState states)
 {
  for(var player=0;player<match.Players.Count;player++)if(match.Players[player].AgentCodename==Agent)foreach(var held in states.EquippedIntervals(player))if(GunClass(held.ClassPath) is { } gun)yield return gun;
 }
 internal static AbilityData.Equipment? GunEquipment(MatchData match,RecordedWeaponState states,int player,long timeMs)
 {
  if(player<0||player>=match.Players.Count||match.Players[player].AgentCodename!=Agent)return null;
  var sample=states.At(player,timeMs);
  if(sample is not{ClassPath:{ } path,EquipmentStartMs:{ } start,EquipmentEndMsExclusive:{ } end}||GunClass(path) is not{ } code)return null;
  if(match.HasPawnBoundaries(player))
  {
   if(match.RecordedPawnAt(player,timeMs) is not{ } pawn||start<pawn.StartMs)return null;
   end=pawn.LimitEnd(end);
  }
  return new(player,match.Players[player].CharacterGuid,sample.WeaponGuid,code,start,end);
 }
 internal static PovRigAnimation.AbilityRequest? Select(ReplayFrame frame,int player)
 {
  if(!RecordedWeaponState.Available)return null;
  var match=MatchData.LoadBundled();if(player<0||player>=match.Players.Count||match.Players[player].AgentCodename!=Agent)return null;
  if(AbilityViewmodels.Load() is not{ } data)return null;
  var effects=combinedEffects.Get(_=>AbilityViewmodels.EffectsForReplay(data).Concat(GunEffects()).OrderBy(e=>e.PlayMs).ToArray());
  // Rendezvous is activated while another gun is held. Its native departure/arrival hand montage
  // is an owner FXC overlay, not a new E inventory interval or a fresh card equip.
  if(TeleportEquipment(data,match,player,frame.TimeMs,effects) is{ } teleport&&AbilityViewmodels.Select(frame,player,teleport,effects) is{ } overlay)
   return overlay with{Evidence=overlay.Evidence+"; recorded Rendezvous owner FXC overlay while current inventory remains unchanged; native montage ends restore the held weapon"};
  if(AbilityData.Available&&CardTransitionEquipment(data,match,AbilityData.LoadBundled(),player,frame.TimeMs,effects) is{ } transition&&AbilityViewmodels.Select(frame,player,transition,effects) is{ } card)
   return card with{Evidence=card.Evidence+"; recorded card transition FXC crosses the 4/E inventory boundary; source montage clock retained rather than restarted at the inventory switch"};
  var equipment=GunEquipment(match,RecordedWeaponState.LoadBundled(),player,frame.TimeMs);if(equipment is null)return null;
  var request=AbilityViewmodels.Select(frame,player,equipment,effects);if(request is null)return null;
  var inferredReady=false;
  if(equipment.ClassName==Headhunter&&InferredReadyEnabled&&frame.TimeMs>=equipment.StartMs&&frame.TimeMs<Math.Min(equipment.EndMsExclusive,equipment.StartMs+300)&&request.Layered is{ } basePose&&data.Abilities.TryGetValue(Headhunter,out var pistol))
  {
   var nativeState=RecordedWeaponState.LoadBundled().At(player,frame.TimeMs)?.MainState;
   var observedReady=effects.Any(e=>e.CharacterGuid==equipment.CharacterGuid&&e.PlayMs>=equipment.StartMs&&e.PlayMs<=frame.TimeMs&&e.OwnerActiveAt(frame.TimeMs)&&e.Fxc is PistolFastEquip or "/Game/Characters/Deadeye/S0/Ability_Q/Gun/FXC/FXC_Deadeye_S0_SlowPistol_InstantEquip");
   var fired=effects.Any(e=>e.CharacterGuid==equipment.CharacterGuid&&e.PlayMs>=equipment.StartMs&&e.PlayMs<=frame.TimeMs&&e.OwnerActiveAt(frame.TimeMs)&&e.Fxc is PistolFire or PistolFireZoomed);
   if(!observedReady&&!fired&&(nativeState is null||nativeState.Name is "ReadyingState" or "EquipState"))
   {
    var layers=AbilityViewmodels.SampleMontageLayers(pistol,PistolFastEquip,(frame.TimeMs-equipment.StartMs)/1000d);
    if(layers.Count>0){inferredReady=true;request=request with{State="inferred_default_fast_equip",Layered=basePose with{Layers=layers.Concat(basePose.Layers).ToArray(),Phase="inferred_default_fast_equip"}};}
   }
  }
  var gunBasis="; Chamber fire montage starts use recorded gunfire owner/actor/fire-mode joined to native gun FiringState CDO effects; stop clocks and owning state transitions are unavailable";
  if(inferredReady)gunBasis+="; INFERRED Q readiness: default native FastEquip sampled directly as a base-pose layer at the recorded inventory equip start (native ReadyingTimes 0.3 s, bounded by unequip); no readiness FXC or native variant edge is available, and no effect/cast event is created; MVM_CHAMBER_INFERRED_EQUIP_OFF=1 disables this reconstruction";
  return request with{Evidence=request.Evidence+gunBasis,Layered=request.Layered is{ } pose?pose with{Evidence=pose.Evidence+gunBasis}:null};
 }
 internal static AbilityData.Equipment? TeleportEquipment(AbilityViewmodels.Data data,MatchData match,int player,long timeMs,IReadOnlyList<AbilityViewmodels.Effect> effects)
 {
  if(player<0||player>=match.Players.Count||match.Players[player].AgentCodename!=Agent||!data.Abilities.TryGetValue(Teleport,out var ability))return null;
  var guid=match.Players[player].CharacterGuid;
  var effect=effects.LastOrDefault(e=>e.CharacterGuid==guid&&e.PlayMs<=timeMs&&e.OwnerActiveAt(timeMs)&&e.Fxc is TeleportDepart or TeleportArrive);if(effect is null)return null;
  var equipment=new AbilityData.Equipment(player,guid,0,Teleport,effect.PlayMs,effect.LimitOwnerEnd(match.DurationMs+1));
  return AbilityViewmodels.Instances(data,ability,equipment,timeMs,effects).Any(i=>i.Target=="arms"&&!i.Ended&&i.Weight>0)?equipment:null;
 }
 internal static AbilityData.Equipment? CardTransitionEquipment(AbilityViewmodels.Data data,MatchData match,AbilityData inventory,int player,long timeMs,IReadOnlyList<AbilityViewmodels.Effect> effects)
 {
  if(player<0||player>=match.Players.Count||match.Players[player].AgentCodename!=Agent||!data.Abilities.TryGetValue(CardTransition,out var ability)||inventory.EquippedAt(player,timeMs) is not{ClassName:"Ability_Deadeye_4_Trap" or "Ability_Deadeye_E_Teleporter_Tethers"})return null;
  var guid=match.Players[player].CharacterGuid;var effect=effects.LastOrDefault(e=>e.CharacterGuid==guid&&e.PlayMs<=timeMs&&e.OwnerActiveAt(timeMs)&&e.Fxc is TrapToTeleport or TeleportToTrap);if(effect is null)return null;
  var equipment=new AbilityData.Equipment(player,guid,0,CardTransition,effect.PlayMs,effect.LimitOwnerEnd(match.DurationMs+1));
  return AbilityViewmodels.Instances(data,ability,equipment,timeMs,effects).Any(i=>i.Target=="arms"&&!i.Ended&&i.Weight>0)?equipment:null;
 }
 // Gunfire RPCs are separate from EffectManager RPCs. The recorded owner/actor/fire-mode join selects
 // the native FiringState/ZoomedFiringState CDO's StateEffects class, not a manufactured owner FXC edge.
 // Stop time and animation state duration are absent, so only the recorded shot start is supplied.
 internal static string? FireEffect(string equipmentClass,string fireMode)=>(equipmentClass,fireMode) switch
 {
  (Headhunter,"primary")=>PistolFire,(Headhunter,"alternate")=>PistolFireZoomed,
  (TourDeForce,"primary")=>SniperFire,(TourDeForce,"alternate")=>SniperFireZoomed,_=>null
 };
 internal static IReadOnlyList<AbilityViewmodels.Effect> GunEffects()=>gunEffects.Get(_=>BuildGunEffects(MatchData.LoadBundled(),RecordedWeaponState.LoadBundled(),ShotEvents.LoadBundled()));
 internal static IReadOnlyList<AbilityViewmodels.Effect> BuildGunEffects(MatchData match,RecordedWeaponState states,ShotEvents shots)
 {
  var effects=new List<AbilityViewmodels.Effect>();
  foreach(var shot in shots.All)
  {
   var equipment=GunEquipment(match,states,shot.Shooter,shot.TimeMs);
   if(equipment is null||equipment.ActorGuid!=shot.WeaponGuid||equipment.CharacterGuid!=shot.ShooterGuid||FireEffect(equipment.ClassName,shot.FireMode) is not{ } fxc)continue;
   var pawn=match.HasPawnBoundaries(shot.Shooter)?match.RecordedPawnAt(shot.Shooter,shot.TimeMs):null;
   effects.Add(new(shot.ShooterGuid,fxc,shot.TimeMs,null,false){OwnerPawn=pawn});
  }
  return effects;
 }
 // A re-equip is not a fresh ultimate cast, and the unused X gun still spawns in every round.
 // Keep the recorded characterUltimateUsed anchor separate for source cast montages.
 internal static MatchEvent? UltimateCast(MatchData match,int player,long timeMs,long durationMs)
  =>player>=0&&player<match.Players.Count&&match.Players[player].AgentCodename==Agent
   ?match.Events.LastOrDefault(e=>e.Player==player&&e.Kind==MatchEventKind.Ultimate&&e.TimeMs<=timeMs&&timeMs-e.TimeMs<durationMs):null;
 // Never attach a world trap/slow/teleport effect to an owner solely because only one Chamber
 // is in the roster. Context 0 remains unknown; the recorded object still keeps its world pose.
 internal static int? RecordedWorldOwner(AbilityData.Object actor,MatchData match)
 {
  if(!actor.ClassPath.StartsWith("/Game/Characters/Deadeye/",StringComparison.Ordinal)||actor.ContextCharacterGuid<=0)return null;
  var player=match.IndexOfGuid(actor.ContextCharacterGuid);
  return player>=0&&match.Players[player].AgentCodename==Agent?player:null;
 }
}
