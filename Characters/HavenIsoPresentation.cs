namespace ValorantMvm;

// Native 1P X motion follows this replay's owner FXC identities and clocks.
// The original Haven ability layer has no realm intervals (arena rotations were
// unavailable), so older packs fall back to their recorded player teleport cuts.
// Neither path manufactures arena actors, realm lifetimes or a Blueprint playhead.
internal static class HavenIsoPresentation
{
 internal const string ReplaySha256="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 internal const string CaptureClass="Ability_X_Sequoia_ArenaLineCapture",TeleportClass="Equippable_Sequoia_X_ArenaTeleport";
 const string X="/Game/Characters/Sequoia/S0/Ability_X/";
 internal const string CastFxc=X+"FXC_Sequoia_X_Cast",CasterPre=X+"FXC_Sequoia_X_TeleportTo_Sequoia_PreTeleportAnims",CasterPost=X+"FXC_Sequoia_X_TeleportTo_Sequoia_PostTeleportAnims",VictimPre=X+"FXC_Sequoia_X_TeleportTo_NonSequoia_PreTeleportAnims",VictimPost=X+"FXC_Sequoia_X_TeleportTo_NonSequoia_PostTeleportAnims";
 // One participant's equipment edge follows the recorded root teleport by 8 ms.
 // Associate only within this explicit, inferred two-tick ordering tolerance.
 internal const long EquipOrderingToleranceMs=32;
 internal sealed record Entry(int Player,long EquipStartMs,long ArrivalMs,bool Caster);
 static readonly ReplayCache<IReadOnlyList<Entry>> entries=new();
 internal static IReadOnlyList<Entry> Entries()=>entries.Get(_=>BuildEntries(AbilityData.LoadBundled(),MatchData.LoadBundled()));
 internal static IReadOnlyList<Entry> BuildEntries(AbilityData data,MatchData match)
 {
  var result=new List<Entry>();var covers=data.WorldObjects.Where(o=>o.Kind=="iso_cover").ToArray();
  // Native arena covers provide recorded positions in the arena's own space.
  // Their unclosed lifecycle is not evidence that a player is in that arena.
  bool InArena(PlayerSample p)=>covers.Any(c=>Math.Pow(p.NativeRootCm.X-c.LocationCm.X,2)+Math.Pow(p.NativeRootCm.Y-c.LocationCm.Y,2)<4200d*4200&&p.NativeRootCm.Z>=c.LocationCm.Z-100&&p.NativeRootCm.Z<=c.LocationCm.Z+4200);
  foreach(var player in data.EquipmentIntervals.Where(e=>e.ClassName==TeleportClass).Select(e=>e.Player).Distinct())
  {
   if(player<0||player>=match.Players.Count)continue;
   var equipment=data.EquipmentIntervals.Where(e=>e.Player==player&&e.ClassName==TeleportClass).ToArray();
   foreach(var (prev,next) in match.Cuts(player))
   {
    var equip=equipment.FirstOrDefault(e=>next>=e.StartMs-EquipOrderingToleranceMs&&next<e.EndMsExclusive);
    if(next-prev>100)continue;
    if(equip is null||match.Sample(player,prev) is not {Alive:true} before||match.Sample(player,next) is not {Alive:true} after||InArena(before)||!InArena(after))continue;
    var capture=data.EquipmentIntervals.LastOrDefault(e=>e.Player==player&&e.ClassName==CaptureClass&&e.EndMsExclusive<=equip.StartMs&&equip.StartMs-e.EndMsExclusive<=EquipOrderingToleranceMs);
    var caster=match.Players[player].AgentCodename=="Sequoia"&&capture is not null&&match.Events.Any(e=>e.Player==player&&e.Kind==MatchEventKind.Ultimate&&e.TimeMs>=capture.StartMs&&e.TimeMs<capture.EndMsExclusive);
    result.Add(new(player,equip.StartMs,next,caster));
   }
  }
  return result.OrderBy(e=>e.EquipStartMs).ThenBy(e=>e.Player).ToArray();
 }
 internal static PovRigAnimation.AbilityRequest? Select(ReplayFrame frame,int player,AbilityData.Equipment equipment,AbilityData data,MatchData match)
 {
  if(ReplayPacks.Active.ReplaySha256!=ReplaySha256||frame.Pov==PovKind.None||!equipment.Active(frame.TimeMs)||equipment.Player!=player||player<0||player>=match.Players.Count)return null;
  if(match.HasPawnBoundaries(player)&&match.RecordedPawnAt(player,equipment.StartMs)?.Contains(frame.TimeMs)!=true)return null;
  if(RecordedAbilityEffects.Available)return SelectRecordedAt(frame.TimeMs,player,equipment,RecordedAbilityEffects.LoadBundled().Effects);
  return SelectAt(frame.TimeMs,player,equipment,data,match,Entries());
 }
 internal static PovRigAnimation.AbilityRequest? SelectRecordedAt(long timeMs,int player,AbilityData.Equipment equipment,IReadOnlyList<RecordedAbilityEffects.Effect> effects)
 {
  if(!equipment.Active(timeMs)||equipment.Player!=player)return null;
  const string evidence="native_source_clip; recorded_Haven_owner_FXC_identity_start_stop; native_role_named_clip_binding; animation_sampling_reconstructed";
  bool InInterval(RecordedAbilityEffects.Effect e)=>e.Player==player&&e.Kind=="play"&&e.OwnerActiveAt(equipment.StartMs)&&e.OwnerActiveAt(timeMs)&&e.TimeMs>=equipment.StartMs-EquipOrderingToleranceMs&&e.TimeMs<equipment.EndMsExclusive&&e.TimeMs<=timeMs;
  if(equipment.ClassName==CaptureClass)
  {
   var cast=effects.LastOrDefault(e=>InInterval(e)&&e.Path==CastFxc);
   // The native equip-to-idle transition remains PovRigAnimation's responsibility.
   return cast is null?new("Iso_X","equip",equipment.StartMs,false,evidence):new("Iso_X","cast",cast.TimeMs,false,evidence);
  }
  if(equipment.ClassName!=TeleportClass)return null;
  var overlay=effects.LastOrDefault(e=>InInterval(e)&&(e.StopMs is null||timeMs<e.StopMs)&&e.Path is CasterPre or CasterPost or VictimPre or VictimPost);
  if(overlay is null)return null;var caster=overlay.Path is CasterPre or CasterPost;var pre=overlay.Path is CasterPre or VictimPre;
  return new(caster?"Iso_X":"Realm_Victim",pre?caster?"confirm_hit":"hit_react":"ready",overlay.TimeMs,false,evidence);
 }
 internal static PovRigAnimation.AbilityRequest? SelectAt(long timeMs,int player,AbilityData.Equipment equipment,AbilityData data,MatchData match,IReadOnlyList<Entry> arrivals)
 {
  if(!equipment.Active(timeMs)||equipment.Player!=player||player<0||player>=match.Players.Count)return null;
  var iso=match.Players[player].AgentCodename=="Sequoia";
  if(equipment.ClassName==CaptureClass&&iso)
  {
   // Two Iso players can equip simultaneously. The recorded Ultimate event
   // carries the player; a nearby world spawn by itself does not carry ownership.
   var cast=match.Events.FirstOrDefault(e=>e.Player==player&&e.Kind==MatchEventKind.Ultimate&&e.TimeMs>=equipment.StartMs&&e.TimeMs<equipment.EndMsExclusive);
   const string evidence="native_source_clip; recorded_Haven_equipment_and_owner_Ultimate_event; selection_and_phase_reconstructed";
   if(cast is not null&&timeMs>=cast.TimeMs)return new("Iso_X","cast",cast.TimeMs,false,evidence);
   // PovRigAnimation already transitions this native equip to its idle slot.
   return new("Iso_X","equip",equipment.StartMs,false,evidence);
  }
  if(equipment.ClassName!=TeleportClass)return null;
  var entry=arrivals.FirstOrDefault(e=>e.Player==player&&e.EquipStartMs==equipment.StartMs);if(entry is null)return null;
  // In the two Iso-vs-Iso duels the wire plays different pre/post FXC IDs on
  // caster and victim. Agent codename alone incorrectly gave the victim caster
  // motion. The native named role clips are bound here by the owner's recorded
  // X cast immediately preceding teleport (the numeric FXC name mapping is not
  // decoded by this pack, so the clip-to-role binding remains explicit inference).
  var entryEvidence="native_source_clip; recorded_Haven_teleport_equipment_and_player_root_cut_into_recorded_arena_cover_space; entry_overlay_selection_and_phase_reconstructed; caster_victim_native_clip_binding_inferred_from_recorded_own_X_cast_and_role_specific_wire_FXC; realm_geometry_and_ability_FXC_not_inferred"+(entry.ArrivalMs<equipment.StartMs?"; equipment_to_cut_association_inferred_within_32ms_wire_order_tolerance":"");
  return timeMs<entry.ArrivalMs?new(entry.Caster?"Iso_X":"Realm_Victim",entry.Caster?"confirm_hit":"hit_react",equipment.StartMs,false,entryEvidence):new(entry.Caster?"Iso_X":"Realm_Victim","ready",entry.ArrivalMs,false,entryEvidence);
 }
}
