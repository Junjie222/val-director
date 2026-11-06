using System.Text.Json;
namespace ValorantMvm;

// Bounded CPU regression over the pinned Haven recording. No scene, GPU, user project or assets changed.
internal static class HavenChamberVerification
{
 const string HavenSha="bd16ef1952fa90771513dca590873197b05d03986731677dff6a3b31ca480946";
 // A candidate can retain the replay identity while carrying newly pinned layers. Its active
 // manifest, not the discovery list's older pack, must drive every acceptance check.
 static ReplayPack HavenPack()=>ReplayPacks.Active.ReplaySha256==HavenSha?ReplayPacks.Active:ReplayPacks.All.First(p=>p.ReplaySha256==HavenSha);
 internal static object Check()
 {
  var haven=HavenPack();
  var previous=ReplayPacks.Active;var checks=new List<string>();
  void Need(bool value,string message){if(!value)throw new InvalidDataException("Chamber: "+message);checks.Add(message);}
  try
  {
   ReplayPacks.Activate(haven);var match=MatchData.LoadBundled();var states=RecordedWeaponState.LoadBundled();var data=AbilityData.LoadBundled();
   var player=match.Players.Single(p=>p.AgentCodename==HavenChamber.Agent).Index;
   Need(player==9&&match.Players[player].CharacterGuid==1522,"Haven Chamber identity is recorded player 9 / GUID 1522");
   var intervals=states.EquippedIntervals(player).Where(e=>HavenChamber.GunClass(e.ClassPath) is not null).ToArray();
   Need(intervals.Count(e=>e.ClassPath==HavenChamber.HeadhunterPath)==59&&intervals.Count(e=>e.ClassPath==HavenChamber.TourDeForcePath)==15,"59 Headhunter and 15 Tour de Force exact inventory intervals survive the gun-ability bridge");
   foreach(var e in intervals)
   {
    var start=HavenChamber.GunEquipment(match,states,player,e.StartMs);var last=HavenChamber.GunEquipment(match,states,player,e.EndMsExclusive-1);
    Need(start?.ActorGuid==e.WeaponGuid&&start.StartMs==e.StartMs&&last?.ActorGuid==e.WeaponGuid&&last.EndMsExclusive==e.EndMsExclusive,"Actor "+e.WeaponGuid+" owns ["+e.StartMs+","+e.EndMsExclusive+") including its last recorded millisecond");
    Need(HavenChamber.GunEquipment(match,states,player,e.StartMs-1)?.StartMs!=e.StartMs&&HavenChamber.GunEquipment(match,states,player,e.EndMsExclusive)?.StartMs!=e.StartMs,"Gun interval "+e.StartMs+" does not leak across either equip boundary");
   }
   var shots=match.ShotTimes(player).Select(t=>(Time:t,Equipment:HavenChamber.GunEquipment(match,states,player,t))).Where(s=>s.Equipment is not null).ToArray();
   Need(shots.Count(s=>s.Equipment!.ClassName==HavenChamber.Headhunter)==21&&shots.Count(s=>s.Equipment!.ClassName==HavenChamber.TourDeForce)==4,"21 Q and 4 X shot times join to the actual owning gun");
   Need(HavenChamber.GunEquipment(match,states,player,56264) is{ActorGuid:1566,ClassName:HavenChamber.Headhunter},"56264 ms Headhunter shot resolves actor 1566");
   Need(HavenChamber.GunEquipment(match,states,player,581091) is{ActorGuid:13934,ClassName:HavenChamber.TourDeForce},"581091 ms ultimate shot resolves actor 13934");
   var fire=HavenChamber.BuildGunEffects(match,states,ShotEvents.LoadBundled());
   Need(fire.Count==25&&fire.Count(e=>e.Fxc==HavenChamber.PistolFire)==18&&fire.Count(e=>e.Fxc==HavenChamber.PistolFireZoomed)==3&&fire.Count(e=>e.Fxc==HavenChamber.SniperFireZoomed)==4,"Native gun CDO primary/alternate paths bind all 25 real shots, including 3 ADS pistol and 4 ADS sniper shots");
   Need(fire.All(e=>e.CharacterGuid==1522&&e.StopMs is null&&!e.Continuous)&&HavenChamber.FireEffect(HavenChamber.Headhunter,"unknown") is null,"Missing fire mode or stop state never fabricates a native variant or stop edge");
   Need(HavenChamber.GunEquipment(match,states,0,581091) is null,"A different roster agent never inherits Chamber's held gun");
   Need(states.AtWeapon(1566,56264) is{ClassPath:HavenChamber.HeadhunterPath,EquipmentStartMs:null,EquipmentEndMsExclusive:null},"Actor-only sampling does not invent an inventory owner or equip bounds");
   var casts=match.Events.Where(e=>e.Player==player&&e.Kind==MatchEventKind.Ultimate).ToArray();
   Need(casts.Select(e=>e.TimeMs).SequenceEqual(new long[]{553687,1013232,1652502}),"Only three recorded characterUltimateUsed events identify Tour de Force casts");
   Need(HavenChamber.UltimateCast(match,player,68,1000) is null&&HavenChamber.UltimateCast(match,player,553687,1000)?.TimeMs==553687&&HavenChamber.UltimateCast(match,player,554687,1000) is null,"Round gun spawn and subsequent equips do not create ultimate casts; cast lookup has a half-open bound");
   Need(intervals.All(e=>states.At(player,e.StartMs)?.Reload is null),"No native reload intervals are fabricated from Chamber ammo purchase or replenishment observations");
   var world=data.WorldObjects.Where(o=>o.ClassPath.StartsWith("/Game/Characters/Deadeye/",StringComparison.Ordinal)&&o.Kind!="equipment").ToArray();
   Need(world.Count(o=>o.ClassPath.EndsWith("/GameObject_Deadeye_E_Trap",StringComparison.Ordinal))==16&&world.Count(o=>o.ClassPath.EndsWith("/GameObject_Deadeye_E_Teleporter_Tether",StringComparison.Ordinal))==23,"All 16 Trademark traps and 23 Rendezvous anchors retain recorded lifecycle data");
   Need(world.Where(o=>o.ContextCharacterGuid==0).All(o=>HavenChamber.RecordedWorldOwner(o,match) is null)&&world.Count(o=>HavenChamber.RecordedWorldOwner(o,match)==player)==3,"Only three explicitly owned world objects attach to Chamber; unknown context remains unknown");
   return new{Passed=true,Checks=checks,EquipmentIntervals=intervals,ShotTimes=shots.Select(s=>new{s.Time,s.Equipment!.ActorGuid,s.Equipment.ClassName}),UltimateCastTimes=casts.Select(e=>e.TimeMs),NativeVisualAcceptance=false};
  }
  finally{ReplayPacks.Activate(previous);}
 }
 public static void Run(string output)
 {
  if(File.Exists(output))throw new IOException("New Chamber regression output required.");
  var result=Check();Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true})+Environment.NewLine);
 }
 // Run only against the candidate with Chamber's source bundle staged. This checks selectors and
 // native montage clocks without loading meshes, creating a WPF window or claiming pixel acceptance.
 internal static object CheckNativePov()
 {
  var haven=HavenPack();
  var previous=ReplayPacks.Active;var checks=new List<string>();
  void Need(bool value,string message){if(!value)throw new InvalidDataException("Chamber source POV: "+message);checks.Add(message);}
  try
  {
   ReplayPacks.Activate(haven);var match=MatchData.LoadBundled();var states=RecordedWeaponState.LoadBundled();var bundle=AbilityViewmodels.Load()??throw new InvalidDataException("Ability source bundle missing.");
   var player=match.Players.Single(p=>p.AgentCodename==HavenChamber.Agent).Index;var guid=match.Players[player].CharacterGuid;
   ReplayFrame Frame(long t)=>new(t,new(0,0,0,0,0,0,103),0,0,false,false,"recorded timestamp selector regression",match.EquipmentAt(player,t)??"none",Pov:PovKind.CameraOnly,Player:player,PovCharacterGuid:guid);
   Need(new[]{HavenChamber.Headhunter,HavenChamber.TourDeForce,"Ability_Deadeye_4_Trap","Ability_Deadeye_E_Teleporter_Tethers",HavenChamber.Teleport,HavenChamber.CardTransition}.All(bundle.Abilities.ContainsKey),"All four Chamber kit classes and the source teleport/card transition overlays are staged");
   Need(AbilityData.LoadBundled().EquippedAt(player,1129200) is{ClassName:"Ability_Deadeye_4_Trap"}&&HavenChamber.Select(Frame(1129200),player) is{LibraryWeapon:HavenChamber.CardTransition,Layered:{Layers.Count:>0}},"1129146 ms recorded Trap-to-TP transition plays while Trademark remains equipped until1130138; the montage does not wait for the inventory switch");
   var countBefore=AbilityViewmodels.EffectsForReplay(bundle).Count;var ready=HavenChamber.Select(Frame(18894),player);
   Need(ready is{State:"inferred_default_fast_equip",Layered:{Layers.Count:>0}}&&ready.Evidence.Contains("INFERRED Q readiness",StringComparison.Ordinal),"18794 ms Q equip +100 samples the native default FastEquip as a labeled inferred base-pose layer");
   Need(HavenChamber.Select(Frame(19144),player)?.State!="inferred_default_fast_equip"&&AbilityViewmodels.EffectsForReplay(bundle).Count==countBefore,"Source 0.3 s readiness end releases the base-pose reconstruction without adding any recorded FXC or cast");
   var oldReady=Environment.GetEnvironmentVariable("MVM_CHAMBER_INFERRED_EQUIP_OFF");try{Environment.SetEnvironmentVariable("MVM_CHAMBER_INFERRED_EQUIP_OFF","1");Need(HavenChamber.Select(Frame(18894),player)?.State!="inferred_default_fast_equip","Default Q equip reconstruction can be disabled without replacing its recorded inventory or native fire route");}finally{Environment.SetEnvironmentVariable("MVM_CHAMBER_INFERRED_EQUIP_OFF",oldReady);}
   foreach(var time in new long[]{56264,157581,163499,581091,594607,1685166,1687129,2005523})
   {
    var request=HavenChamber.Select(Frame(time+50),player);var gun=HavenChamber.GunEquipment(match,states,player,time);
    Need(gun is not null&&request?.LibraryWeapon==gun.ClassName&&request.Layered?.Layers.Any(l=>l.Target=="arms"&&l.Clip.Contains("Fire",StringComparison.Ordinal))==true,"Native matching gun fire hands selected at "+time+" ms +50");
   }
   var effects=AbilityViewmodels.EffectsForReplay(bundle);var teleports=effects.Where(e=>e.CharacterGuid==guid&&e.Fxc is HavenChamber.TeleportDepart or HavenChamber.TeleportArrive).ToArray();
   Need(teleports.Length==20,"Ten recorded departure/arrival pairs reach the active replay source overlay");
   foreach(var effect in teleports)
   {
    var active=HavenChamber.Select(Frame(effect.PlayMs+40),player);
    Need(active is{LibraryWeapon:HavenChamber.Teleport,Layered:{Layers.Count:>0}}&&active.Layered.Layers.All(l=>l.Target=="arms"),"Source teleport hands at "+effect.PlayMs+" ms do not equip a card or another gun");
   }
   Need(teleports.Where(e=>e.Fxc==HavenChamber.TeleportArrive).All(e=>HavenChamber.Select(Frame(e.PlayMs+5000),player)?.LibraryWeapon!=HavenChamber.Teleport),"Every source arrival montage releases the overlay and restores current inventory after its native end");
   return new{Passed=true,Checks=checks,NativeVisualAcceptance=false};
  }
  finally{ReplayPacks.Activate(previous);}
 }
 internal static object CheckNativeWorld()
 {
  var haven=HavenPack();
  var previous=ReplayPacks.Active;var checks=new List<string>();
  void Need(bool value,string message){if(!value)throw new InvalidDataException("Chamber native world: "+message+" "+HavenChamberWorld.LoadFailure);checks.Add(message);}
  try
  {
   ReplayPacks.Activate(haven);var data=AbilityData.LoadBundled();Need(HavenChamberWorld.Available,"Hash-pinned private Chamber world source manifest is staged");
   var actors=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("/GameObject_Deadeye_E_Trap",StringComparison.Ordinal)||o.ClassPath.EndsWith("/GameObject_Deadeye_E_Teleporter_Tether",StringComparison.Ordinal)).ToArray();
   Need(actors.Length==39&&actors.All(o=>o.PitchDeg==0&&o.RollDeg==0),"39 recorded trap/tether roots carry supported yaw-only actor transforms");
   foreach(var actor in actors)
   {
    var first=HavenChamberWorld.Sample(data,actor.StartMs).SingleOrDefault(i=>i.Guid==actor.ActorGuid);var last=HavenChamberWorld.Sample(data,actor.EndMsExclusive-1).SingleOrDefault(i=>i.Guid==actor.ActorGuid);
    Need(first is{BodyParts:>0}&&last is not null&&first.Root==actor.LocationCm&&first.Yaw==actor.YawDeg&&first.Parts.Sum(p=>p.Indices.Length)>0,"Native source mesh for actor "+actor.ActorGuid+" preserves recorded transform and first/last lifetime milliseconds");
    Need(!HavenChamberWorld.Sample(data,actor.StartMs-1).Any(i=>i.Guid==actor.ActorGuid)&&!HavenChamberWorld.Sample(data,actor.EndMsExclusive).Any(i=>i.Guid==actor.ActorGuid),"Native world actor "+actor.ActorGuid+" leaves no pre-spawn or post-close geometry");
   }
   return new{Passed=true,Checks=checks,Actors=actors.Length,NativeVisualAcceptance=false,Scope="native actor static geometry and base colour; no formation, eye tracking, slow material graph, beam or particles"};
  }
  finally{ReplayPacks.Activate(previous);}
 }
}
