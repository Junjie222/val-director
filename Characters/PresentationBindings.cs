using System.IO;
namespace ValorantMvm;

// Wires independently hash-checked observed data to the POV sampler. Recorded equipment
// and realm transitions select source-authored clips; montage phase remains reconstructed.
internal static class PresentationBindings
{
 internal const string ProjectionEvidence="Recorded source/target world and 1P FOV, zoom level and native transition duration; linear transition curve reconstructed because the native curve is unavailable; authored lens scaled by tangent ratio from native 103 degrees.";
 internal sealed record Projection(double? NativeWorldFov,double? FirstPersonFov,double? AdsFraction);
 static bool configured;
 internal const string CosmeticManifestSha256="22fef15d844a1730de916fd4f0267169e964672c6c949044ce1dcf3999b63713";
 // Replay switch (ReplayPacks.Activate): drop every replay-bound selector so Configure binds the new replay's recorded data.
 // MaterialFactory/MaterialObserver are content-level and stay.
 internal static void Reset()
 {
  GeneralPovWeapon.AbilitySelector=null;GeneralPovWeapon.CosmeticKeySelector=null;GeneralPovWeapon.CosmeticIdentitySelector=null;GeneralPovWeapon.BuddySelector=null;GeneralPovWeapon.RecordedReloadStartSelector=null;GeneralPovWeapon.RecordedReloadSelector=null;
  GeneralPovWeapon.WeaponStateSelector=null;GeneralPovWeapon.ViewmodelFovSelector=null;GeneralPovWeapon.AdsSelector=null;GeneralPovWeapon.WorldFovSelector=null;configured=false;
  RecordedPlayers.AbilityPartsSelector=null;
  RecordedPlayers.AbilityReplacesWeaponSelector=null;
  RecordedPlayers.HeldPoseSelector=null;
 }
 internal static void Configure()
 {
  if(configured)return;
  GeneralPovWeapon.MaterialFactory=NativeCosmeticMaterials.Create;
  GeneralPovWeapon.MaterialObserver=NativeCosmeticMaterials.Observe;
  // A copy without the bundled match has nothing to bind until a replay is opened, also when agents and guns were prepared on this PC.
  if(ReplayPacks.Active is {BuiltIn:true,SourceMatch:null} bundled&&!File.Exists(Path.Combine(bundled.MatchDirectory,"match-data.json")))return;
  if(AbilityData.Available)GeneralPovWeapon.AbilitySelector=SelectAbility;
  if(AbilityData.Available)RecordedPlayers.AbilityPartsSelector=ThirdPersonAbilityAttachments.Select;
  if(AbilityData.Available)RecordedPlayers.AbilityReplacesWeaponSelector=ThirdPersonAbilityAttachments.ReplacesWeapon;
  if(SpikeLibrary.Available)
  {
   // The spike, the defuser and empty hands, where no ability claims the hands.
   var hands=GeneralPovWeapon.AbilitySelector;GeneralPovWeapon.AbilitySelector=hands is null?SpikePresentation.Hands:frame=>hands(frame)??SpikePresentation.Hands(frame);
   var held=RecordedPlayers.AbilityPartsSelector;RecordedPlayers.AbilityPartsSelector=held is null?SpikePresentation.BodyParts:context=>[..held(context),..SpikePresentation.BodyParts(context)];
   RecordedPlayers.HeldPoseSelector=SpikePresentation.BodyPose;
  }
  if(CosmeticData.Available)
  {
   var cosmetics=CosmeticData.LoadBundled();
   GeneralPovWeapon.CosmeticKeySelector=frame=>Player(frame) is var p&&p>=0&&cosmetics.At(p,frame.TimeMs) is {HasResolvedAppearance:true} c?ShownKey(c.AssetTuple!):null;
   GeneralPovWeapon.CosmeticIdentitySelector=frame=>Player(frame) is var p&&p>=0?cosmetics.At(p,frame.TimeMs)?.IdentityKey:null;
   GeneralPovWeapon.BuddySelector=frame=>Player(frame) is var p&&p>=0&&cosmetics.At(p,frame.TimeMs) is { } c?BuddyKey(c):null;
  }
  if(PovRigAnimation.Available)
  {
   if(File.Exists(Path.Combine(CosmeticData.DataDirectory,"cosmetic-manifest.json")))GeneralPovWeapon.ConfigureCosmetics(CosmeticData.DataDirectory,CosmeticManifestSha256);
   if(CinematicSkinCatalog.CustomPack is { } pack)PovRigAnimation.LoadBundled().ConfigureCosmetics(pack.Directory,pack.Manifest.GetProperty("sha256").GetString()!,pack.Manifest.GetProperty("file").GetString()!,append:true);
   PovRigAnimation.LoadBundled().ConfigureSourceMelees();
  }
  if(RecordedWeaponState.Available)
  {
   var states=RecordedWeaponState.LoadBundled();
   RecordedWeaponState.Sample? At(ReplayFrame frame){var p=Player(frame);return p>=0?states.At(p,frame.TimeMs):null;}
   GeneralPovWeapon.RecordedReloadStartSelector=frame=>At(frame)?.Reload?.StartMs;
   GeneralPovWeapon.RecordedReloadSelector=frame=>At(frame)?.Reload is { } r?new("reload",r.StartMs,r.EndMsExclusive,r.Source+"; exact recorded end/cancel bound; native montage phase remains reconstructed"):null;
   GeneralPovWeapon.WeaponStateSelector=frame=>At(frame)?.MainState is {Name:{ } name} s?new(name,s.StartMs,s.EndMsExclusive,"Recorded native owning-weapon state edge; world clock and montage phase remain separate"):null;
   double? Aim(ReplayFrame frame)=>RecordedAim.Fraction(states,Player(frame),frame.TimeMs);
   string? Code(ReplayFrame frame)=>GeneralPovWeapon.EquipmentCode(frame.Equipment)??HavenChamber.GunClass(At(frame)?.ClassPath);
   (RecordedAim.Lens Lens,double Aim)? Lens(ReplayFrame frame)=>PovRigAnimation.Available&&Code(frame) is { } code&&(PovRigAnimation.LoadBundled().ZoomLevels(code) is {Length:>0} own?own:RecordedAim.Usual(code)) is {Length:>0} levels&&
    Aim(frame) is >0 and var aim&&RecordedAim.Level(t=>states.At(Player(frame),t),frame.TimeMs) is >0 and var level?(levels[Math.Min(level,levels.Length)-1],aim):null;
   if(states.HasProjection)
   {
    GeneralPovWeapon.ViewmodelFovSelector=frame=>At(frame)?.Projection is { } z&&ProjectionAt(z,frame.TimeMs).FirstPersonFov is { } fp?fp:Lens(frame) is {Lens.FirstPersonFov:{ } hands} l?RecordedAim.Toward(70,hands,l.Aim):null;
    GeneralPovWeapon.AdsSelector=frame=>At(frame)?.Projection is { } z&&ProjectionAt(z,frame.TimeMs).AdsFraction is { } ads?ads:Aim(frame);
    GeneralPovWeapon.WorldFovSelector=frame=>At(frame)?.Projection is { } z&&ProjectionAt(z,frame.TimeMs).NativeWorldFov is { } native?MapLens((frame.RecordedPovCamera??frame.Camera).Fov,native):Lens(frame) is { } l?MapLens((frame.RecordedPovCamera??frame.Camera).Fov,RecordedAim.Toward(103,l.Lens.WorldFov,l.Aim)):null;
   }
   else
   {
    // This replay names the zoom steps but not the lens: the sights open with the recorded steps, and the view zooms by the prepared gun's
    // own steps, else by the ones the gun has in replays that hold them.
    GeneralPovWeapon.AdsSelector=Aim;
    GeneralPovWeapon.ViewmodelFovSelector=frame=>Lens(frame) is {Lens.FirstPersonFov:{ } hands} l?RecordedAim.Toward(70,hands,l.Aim):null;
    GeneralPovWeapon.WorldFovSelector=frame=>Lens(frame) is { } l?MapLens((frame.RecordedPovCamera??frame.Camera).Fov,RecordedAim.Toward(103,l.Lens.WorldFov,l.Aim)):null;
   }
  }
  configured=true;
 }
 // The key whose files are drawn for a recorded skin: its own, or the nearest prepared one (PovRigAnimation.Shown). The recorded key where there is none.
 internal static string ShownKey(CosmeticAssetTuple tuple)=>(PovRigAnimation.Available?PovRigAnimation.LoadBundled().Shown(tuple).Key:null)??tuple.Key;
 // The key of the buddy a recorded gun wears; null without one.
 internal static string? BuddyKey(CosmeticBinding binding)=>binding is{Charm.Path:{ } charm,CharmLevel.Path:{ } level}?PreparedCosmetics.BuddyKey(charm,level):null;
 // One sentence about the skins of the opened match, for its details.
 internal static string? SkinsTold()=>CosmeticData.Available&&PovRigAnimation.Available&&PovRigAnimation.LoadBundled() is var library?SkinChoice.Told([..CosmeticData.LoadBundled().TuplesByFirstUse().Select(library.Shown)]):null;
 // For the replay information: what aiming cannot show here. Null = nothing is missing.
 internal static string? AimNote()=>RecordedWeaponState.Available&&RecordedWeaponState.LoadBundled() is {HasProjection:false} states?RecordedAim.Note(RecordedAim.AimedGuns(states,MatchData.LoadBundled()),code=>PovRigAnimation.Available?PovRigAnimation.LoadBundled().ZoomLevels(code):[]):null;
 internal static double MapLens(double authoredFov,double nativeFov)
 {
  if(!double.IsFinite(authoredFov)||!double.IsFinite(nativeFov)||authoredFov<=0||authoredFov>=180||nativeFov<=0||nativeFov>=180)throw new InvalidDataException("Native zoom lens is outside its projection bounds.");
  return Math.Clamp(360/Math.PI*Math.Atan(Math.Tan(authoredFov*Math.PI/360)*Math.Tan(nativeFov*Math.PI/360)/Math.Tan(103*Math.PI/360)),1,175);
 }
 internal static Projection ProjectionAt(RecordedWeaponState.Zoom zoom,long timeMs)
 {
  // When duration is 0 or omitted, the replicated target state takes effect immediately (including instant unzoom).
  var duration=zoom.DurationSeconds;var alpha=zoom.TransitionStateRaw is 1 or 2?1d:duration is >0?Math.Clamp((timeMs-zoom.TransitionStartMs)/(duration.Value*1000),0,1):1d;
  double? Blend(double? source,double? target,double? endpoint)
  {if(source is { } a&&target is { } b)return a==b?b:a+(b-a)*alpha;return endpoint;}
  // A match import records the world lens only; the lens for hands and gun is then the one that goes with it.
  var hands=zoom.SourceFov1P is null&&zoom.TargetFov1P is null&&zoom.FirstPersonFov is null;
  var world=Blend(zoom.SourceFov,zoom.TargetFov,zoom.WorldFov);var fp=hands?Blend(RecordedAim.HandsFov(zoom.SourceFov),RecordedAim.HandsFov(zoom.TargetFov),null):Blend(zoom.SourceFov1P,zoom.TargetFov1P,zoom.FirstPersonFov);
  // Native observed zoom -1 is unzoomed; 0 is the first ADS level, not hip fire.
  // UE delta replication often omits SourceZoomLevel on the first ADS (default -1), replicating only TargetZoomLevel.
  double? ads=null;
  if(zoom.TargetZoomLevel is { } targetLevel)
  {var sourceLevel=zoom.SourceZoomLevel??-1;var source=sourceLevel>=0?1d:0;var target=targetLevel>=0?1d:0;ads=source+(target-source)*alpha;}
  return new(world,fp,ads);
 }
 internal static int Player(ReplayFrame frame)
 {
  if(frame.ActorView is not null)return -1;var match=MatchData.LoadBundled();return frame.PovCharacterGuid>0?match.IndexOfGuid(frame.PovCharacterGuid):frame.Player>=0?frame.Player:match.RecordingPlayer;
 }
 internal static string EquipmentLabel(ReplayFrame frame)
 {
  var label=frame.Equipment;var key=GeneralPovWeapon.CosmeticKey(frame);if(!PovRigAnimation.Available)return label;var library=PovRigAnimation.LoadBundled();
  if(key is not null&&library.HasCosmetic(key))label=label.Replace(" (cosmetic unverified)","",StringComparison.Ordinal);
  if(frame.AuthoredCosmeticKey is not null||!CosmeticData.Available||Player(frame) is not (>=0 and var player)||CosmeticData.LoadBundled().At(player,frame.TimeMs)?.AssetTuple is not { } tuple)return label;
  return library.Shown(tuple).Note is { } note?label.Replace(" (cosmetic unverified)","",StringComparison.Ordinal)+" · "+note:label;
 }
 // Iso (codename Sequoia) is identified by the recorded roster, not by the first replay's pawn #1204 (the same player there).
 static bool IsIso(int characterGuid){var match=MatchData.LoadBundled();var i=match.IndexOfGuid(characterGuid);return i>=0&&match.Players[i].AgentCodename=="Sequoia";}
 internal static PovRigAnimation.AbilityRequest? SelectAbility(ReplayFrame frame)
 {
  if(frame.Pov==PovKind.None||HavenSovaMotion.IsDronePov(frame)||!AbilityData.Available)return null;var player=Player(frame);if(player<0)return null;
  if(HavenChamber.Select(frame,player) is { } chamber)return chamber;
  var data=AbilityData.LoadBundled();var equipment=data.EquippedAt(player,frame.TimeMs);if(equipment is null)return null;
  // Native ability viewmodels (Sova's bow, Reyna's hands) bound to recorded owner FXC edges; MVM_ABILITY_POV_OFF=1 restores the previous presentation.
  if(AbilityViewmodels.Select(frame,player,equipment) is { } viewmodel)return viewmodel;
  if(HavenIsoPresentation.Select(frame,player,equipment,data,MatchData.LoadBundled()) is { } isoView)return isoView;
  const string basis="native_source_clip; recorded_equipment/actor/realm_anchors; animation_selection_and_phase_reconstructed";
  if(IsIso(equipment.CharacterGuid)&&equipment.ClassName=="Ability_X_Sequoia_ArenaLineCapture")
  {
   var cast=data.WorldObjects.FirstOrDefault(x=>x.ClassPath.EndsWith("/GameObject_Sequoia_X_LineCapture",StringComparison.Ordinal)&&x.StartMs>=equipment.StartMs&&x.StartMs<equipment.EndMsExclusive);
   return cast is not null&&frame.TimeMs>=cast.StartMs?new("Iso_X","cast",cast.StartMs,false,basis):new("Iso_X","equip",equipment.StartMs,false,basis);
  }
  if(equipment.ClassName=="Equippable_Sequoia_X_ArenaTeleport")
  {
   var realm=data.RealmIntervals.FirstOrDefault(x=>x.Player==player&&x.StartMs>=equipment.StartMs&&x.StartMs<equipment.EndMsExclusive);
   // The equippable's native base slot is explicitly Arena_noHands. Its pre/post
   // teleport FXCs overlay ConfirmHit/HitReact and Ready only on entry. Do not
   // manufacture a visible ready pose during an unbound exit overlay.
   if(realm is null)return null;var iso=IsIso(equipment.CharacterGuid);var library=iso?"Iso_X":"Realm_Victim";
   return frame.TimeMs<realm.StartMs?new(library,iso?"confirm_hit":"hit_react",equipment.StartMs,false,basis):new(library,"ready",realm.StartMs,false,basis);
  }
  return null;
 }
}
