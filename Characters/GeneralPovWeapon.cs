using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Presentation reconstruction over the recorded equipment timeline. It never changes the source POV bands or ammo.
// Default class meshes and camera/hand placement are inferred; this is not recorded first-person bone motion.
internal static class GeneralPovWeapon
{
 internal const string ManifestSha256="36b09144dadda03a138cfe6fa7b8878c9ebe4cc2f08f1fdaf4a06ec2fb98f666";
 internal const string Rule="reconstructed_pov_weapon";
 internal static Func<ReplayFrame,PovRigAnimation.AbilityRequest?>? AbilitySelector{get;set;}
 internal static Func<ReplayFrame,string?>? CosmeticKeySelector{get;set;}
 internal static Func<ReplayFrame,string?>? CosmeticIdentitySelector{get;set;}
 internal static Func<ReplayFrame,string?>? BuddySelector{get;set;}// the recorded buddy on the held gun (PreparedCosmetics.BuddyKey)
 internal static string? CosmeticKey(ReplayFrame frame)
 {
  var key=frame.AuthoredCosmeticKey??CosmeticKeySelector?.Invoke(frame);
  return key is not null && EquipmentCode(frame.Equipment)=="Melee"?CinematicSkinCatalog.CanonicalKey(key):key;
 }
 internal static string? CosmeticIdentity(ReplayFrame frame)=>frame.AuthoredCosmeticKey is { } key?"cinematic:"+key:CosmeticIdentitySelector?.Invoke(frame);
 internal static Func<ReplayFrame,long?>? RecordedReloadStartSelector{get;set;}
 internal static Func<ReplayFrame,PovRigAnimation.WeaponStateRequest?>? RecordedReloadSelector{get;set;}
 internal static Func<ReplayFrame,PovRigAnimation.WeaponStateRequest?>? WeaponStateSelector{get;set;}
 internal static Func<ReplayFrame,double?>? ViewmodelFovSelector{get;set;}
 internal static Func<ReplayFrame,double?>? WorldFovSelector{get;set;}
 internal static Func<ReplayFrame,double?>? AdsSelector{get;set;}
 internal static bool CosmeticRecoilEnabled{get;set;}=true;
 internal static Action<System.Windows.Media.Media3D.Material,System.Text.Json.JsonElement,string>? MaterialObserver{get;set;}
 internal static Func<System.Text.Json.JsonElement,string,System.Windows.Media.Media3D.Material?>? MaterialFactory{get;set;}
 internal static void ConfigureCosmetics(string directory,string manifestHash)=>PovRigAnimation.LoadBundled().ConfigureCosmetics(directory,manifestHash);
 internal static double ViewmodelFov(ReplayFrame frame)=>CameraScaledViewmodelFov(frame,frame.Feel?.ViewmodelFov??NativeViewmodelFov(frame));
 // RecordedPovCamera retains the authored Player lens before native ADS maps the world camera. The native 1P lens already
 // includes its own recorded ADS, so only the authored camera ratio belongs here; using the zoomed world lens would apply ADS twice.
 internal static double CameraScaledViewmodelFov(ReplayFrame frame,double independentFov)
 {
  var weapon=Math.Clamp(independentFov,1,175);var camera=Math.Clamp((frame.RecordedPovCamera??frame.Camera).Fov,1,175);
  return camera==103?weapon:Math.Clamp(360/Math.PI*Math.Atan(Math.Tan(weapon*Math.PI/360)*Math.Tan(camera*Math.PI/360)/Math.Tan(103*Math.PI/360)),1,175);
 }
 // The recorded / native viewmodel lens (POV feel's weapon FOV scales it; ViewmodelFov above is what renderers draw with).
 internal static double NativeViewmodelFov(ReplayFrame frame)=>Math.Clamp(ViewmodelFovSelector?.Invoke(frame)??70,1,175);
 sealed record Asset(string Code,string Path,string Sha256);
 static readonly object gate=new();
 static readonly Dictionary<string,Model3DGroup> models=new(StringComparer.Ordinal);
 static readonly Lazy<IReadOnlyDictionary<string,Asset>> assets=new(LoadAssets,true);
 internal static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-players","weapons");
 // MVM_RESTORED_GUNS_OFF=1 leaves the Odin, Outlaw, Frenzy, Stinger, Bucky and Judge undrawn, as before their native assets were added.
 static readonly bool restoredGunsOff=Environment.GetEnvironmentVariable("MVM_RESTORED_GUNS_OFF")=="1";
 internal static string? EquipmentCode(string? equipment)
 {
  if(equipment is null)return null;var end=equipment.IndexOf(" (",StringComparison.Ordinal);if(end>=0)equipment=equipment[..end];
  var code=EquipmentClass(equipment);return restoredGunsOff&&code is "HMG" or "DoubleSniper" or "AutoPistol" or "Vector" or "PumpShotgun" or "AutoShotgun"?null:code;
 }
 // This app's spelling of a gun code in a prepared set, which older sets take from the game's folder names (Doublesniper = DoubleSniper).
 internal static string SetCode(string code)=>EquipmentClass(code) is { } own&&own.Equals(code,StringComparison.OrdinalIgnoreCase)?own:code;
 static string? EquipmentClass(string equipment)
 {
  return equipment switch
  {
   "Vandal" or "AK" or "AssaultRifle_AK"=>"AK","Classic" or "BasePistol"=>"BasePistol","Bandit" or "Compact Pistol" or "Compact" or "CompactRogue" or "CompactPistol"=>"Compact",
   "Phantom" or "Carbine" or "AssaultRifle_ACR"=>"Carbine","Bulldog" or "Burst" or "AssaultRifle_Burst"=>"Burst","Warden" or "BattleRifle"=>"BattleRifle",
   "Ares" or "LightMachineGun" or "LMG"=>"LMG","Odin" or "HMG" or "HeavyMachineGun"=>"HMG",
   "Outlaw" or "DS_Gun" or "Doublesniper" or "DoubleSniper"=>"DoubleSniper",
   "Frenzy" or "AutoPistol" or "AutomaticPistol"=>"AutoPistol","Stinger" or "Vector"=>"Vector",
   "Bucky" or "PumpShotgun"=>"PumpShotgun","Judge" or "AutoShotgun" or "AutomaticShotgun"=>"AutoShotgun",
   "DMR" or "Guardian"=>"DMR","Ghost" or "Luger" or "LugerPistol"=>"Luger","Sheriff" or "Revolver" or "RevolverPistol"=>"Revolver",
   "Shorty" or "Slim" or "SawedOffShotgun"=>"Slim","Operator" or "Boltsniper" or "BoltSniper"=>"Boltsniper","Marshal" or "Leversniper" or "LeverSniperRifle"=>"Leversniper",
   "Spectre" or "MP5" or "SubMachineGun_MP5"=>"MP5","Ability_Melee_Base" or "Melee"=>"Melee",_=>standInGuns.GetValueOrDefault(equipment)
  };
 }
 // A gun this app does not know (a newer patch) is drawn as the default gun of its recorded class folder; its recorded name stays as it is.
 static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> standInGuns=new(StringComparer.Ordinal);internal static IReadOnlyDictionary<string,string> StandInGuns=>standInGuns;
 internal static void RegisterGun(string name,string classPath)
 {
  const string guns="/Game/Equippables/Guns/";if(!classPath.StartsWith(guns,StringComparison.Ordinal)||name.Length==0||EquipmentClass(name) is not null)return;
  var family=classPath[guns.Length..].Split('/')[0];
  var code=family switch{"Rifles"=>"AK","Sidearms"=>"BasePistol","SubMachineGuns"=>"MP5","Shotguns"=>"PumpShotgun","SniperRifles"=>"Boltsniper","HvyMachineGuns"=>"LMG",_=>null};
  if(code is not null)standInGuns.TryAdd(name,code);
 }
 static IReadOnlyDictionary<string,Asset> LoadAssets()
 {
  var result=new Dictionary<string,Asset>(StringComparer.Ordinal);var manifest=Path.Combine(DataDirectory,"weapons-manifest.json");
  if(!File.Exists(manifest))return result;
  var bytes=ActorFixtureCatalog.ReadVerified(manifest,ManifestSha256,1<<20);using var json=JsonDocument.Parse(bytes);var root=json.RootElement;
  if(root.GetProperty("schema").GetString()!="mvm-static-weapons-1")throw new InvalidDataException("Reconstructed weapon manifest schema changed.");
  foreach(var w in root.GetProperty("weapons").EnumerateArray())
  {
   var code=w.GetProperty("code").GetString()!;var file=w.GetProperty("file").GetString()!;var hash=w.GetProperty("sha256").GetString()!;
   if(EquipmentClass(code)!=code||file!=code+".glb"||hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new InvalidDataException("Reconstructed weapon identity or path changed.");
   var path=Path.Combine(DataDirectory,file);if(File.Exists(path))result.Add(code,new(code,path,hash));
  }
  return result;
 }
 // A weapon is drawn when its static mesh is listed or the first-person library holds its rig (the weapons a machine-built library adds).
 internal static bool Supports(string? equipment)=>EquipmentCode(equipment) is { } code&&(assets.Value.ContainsKey(code)||PovRigAnimation.Available&&PovRigAnimation.LoadBundled().HasDefaultWeapon(code));
 internal static bool UsesOriginalRecorderRig(ReplayFrame frame)
 {
  // Source-pose files contain AggroBot's arms only. A selected player's identity always wins over those files.
  // Only the first replay has them (its owned first-person clip); every other replay uses the reconstructed rig for everyone.
  if(!ReplayPacks.Active.HasFirstPersonClip)return false;
  if(frame.PovCharacterGuid>0)return frame.PovCharacterGuid==MatchData.RecordingCharacterGuid;
  return frame.Player<0||frame.Player==MatchData.LoadBundled().RecordingPlayer;
 }
 // Kept separate from ReplayClip.SeekPov: source camera-only bands stay honest, while the editor draws matching inferred equipment.
 internal static ReplayFrame ForPresentation(ReplayFrame frame)
 {
   if(frame.Pov==PovKind.None||HavenSovaMotion.IsDronePov(frame))return frame;
   if(ReplayPacks.Active.AbilityMotion is not null)
   {
    var player=PresentationBindings.Player(frame);var match=MatchData.LoadBundled();
    if(player>=0&&player<match.Players.Count)
    {
     var drone=HavenSovaMotion.Present(frame,match.PossessedPawnAt(player,frame.TimeMs));
     if(HavenSovaMotion.IsDronePov(drone))return drone;
    }
   }
   var recorded=frame.RecordedPovCamera??frame.Camera;frame=frame with{RecordedPovCamera=recorded,Camera=ApplyCameraMotion(frame,recorded)};if(WorldFovSelector?.Invoke(frame) is{} fov)frame=frame with{Camera=frame.Camera with{Fov=Math.Clamp(fov,1,175)}};
   var ability=AbilitySelector?.Invoke(frame);var hasCosmetic=PovRigAnimation.Available&&PovRigAnimation.LoadBundled().HasCosmetic(CosmeticKey(frame));if(ability is null&&!Supports(frame.Equipment)||ability is null&&!hasCosmetic&&frame.FirstPersonWeapon&&UsesOriginalRecorderRig(frame)&&frame.AnimationRule!=Rule)return frame;
  if(!PovRigAnimation.Available)return frame with{FirstPersonWeapon=false};
   var rig=PovRigAnimation.LoadBundled();var agent=rig.ResolveAgent(frame);var code=EquipmentCode(frame.Equipment);if(agent is null||ability is null&&(code is null||!rig.Supports(agent,code)||RecordedAim.ThroughScope(NativeViewmodelFov(frame))))return frame with{FirstPersonWeapon=false};
   return frame with{FirstPersonWeapon=true,AnimationRule=Rule,AnimationConfidence="source_rig_inferred_phase",
    MotionEvidence=frame.AnimationRule==Rule?frame.MotionEvidence:frame.MotionEvidence+"; reconstructed matching-agent 1P arms and matching recorded weapon class; decoded asset animation, inferred selection/phase and resolved cosmetic provenance"};
 }
 // Shared local weapon-space geometry for third-person attachment. Only manifest classes stay resident.
 internal static Model3DGroup? GetModel(string code)
 {
  if(!assets.Value.TryGetValue(code,out var asset))return null;
  lock(gate)
  {
   if(models.TryGetValue(code,out var found))return found;
   var scene=GltfScene.Load(asset.Path,100,code,null,(asset.Sha256,"Reconstructed weapon source changed."));
   if(scene.Model.Children.Count==0||scene.TriangleCount<=0)throw new InvalidDataException("Reconstructed weapon has no geometry.");
   models.Add(code,scene.Model);return scene.Model;
  }
 }
 internal static string? SequenceName(ReplayFrame frame)=>PoseInfo(frame) is { } info?info.ArmClip+" / inferred phase":null;
 internal static PovRigAnimation.PoseInfo? PoseInfo(ReplayFrame frame)=>!HavenSovaMotion.IsDronePov(frame)&&PovRigAnimation.Available?PovRigAnimation.LoadBundled().Sample(frame)?.Info:null;
 internal static Point3D? MuzzleFor(Model3D model,bool silenced=false)=>PovRigAnimation.Available?PovRigAnimation.LoadBundled().MuzzleFor(model,silenced):null;
 internal static Point3D? MuzzleFor(Model3D model,string socket)=>PovRigAnimation.Available?PovRigAnimation.LoadBundled().MuzzleFor(model,socket):null;
 internal static PovRigAnimation.MuzzleFrame? MuzzleFrameFor(Model3D model,string socket)=>PovRigAnimation.Available?PovRigAnimation.LoadBundled().MuzzleFrameFor(model,socket):null;
 internal static CameraPose ApplyCameraMotion(ReplayFrame frame,CameraPose recorded)=>CosmeticRecoilEnabled&&PovRigAnimation.Available?PovRigAnimation.LoadBundled().ApplyCameraMotion(frame,recorded):recorded;
 internal static Model3DGroup? Sample(ReplayFrame frame,GltfScene? original=null)
 {
   if(HavenSovaMotion.IsDronePov(frame))return null;
   var ability=AbilitySelector?.Invoke(frame);var code=EquipmentCode(frame.Equipment);if(ability is null&&(code is null||!Supports(frame.Equipment)))return null;
  // The private library binds the selected agent's own skin and animates the matching gun. Missing data omits the
  // layer; it must never substitute another agent's hands or a floating third-person weapon.
  // An ability viewmodel that cannot be posed (e.g. a skinned bound exceeded) omits the layer for that frame and is recorded; it never fails the viewport.
  try{return PovRigAnimation.Available?PovRigAnimation.LoadBundled().Sample(frame)?.Model:null;}
  catch(InvalidDataException error)when(ability?.Layered is not null){AbilityViewmodels.NoteFailure(frame.TimeMs,ability.LibraryWeapon,error.Message);return null;}
 }
 // The model renderers draw: Sample plus the frame's POV feel transform (PovFeelModels), identical to Sample at the native defaults.
 internal static Model3DGroup? SampleShown(ReplayFrame frame)=>PovFeelModels.For(frame,Sample(frame));
}
