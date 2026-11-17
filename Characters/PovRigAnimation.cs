using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// The meshes and local bone samples are decoded owned assets. Replay equipment, movement and shot times
// select them deterministically; animation state, cycle phase and default cosmetics remain inferred.
internal sealed class PovRigAnimation
{
 internal const string ManifestSha256="a93b92cfb222801b99e176f086772ed6b9762a2f355a12b45e2e09a687549f18";
 internal const int PoseCacheLimit=64;
 internal sealed record PoseInfo(string Agent,string Weapon,string State,string ArmClip,string? GunClip,int ArmFrame,int GunFrame,int ArmParts,int GunParts,Point3D Muzzle,string Evidence)
 {internal double ArmSubframe{get;init;}internal double GunSubframe{get;init;}internal double SpeedCmPerSecond{get;init;}internal double GaitCycle{get;init;}internal int ActiveFireImpulses{get;init;}internal string? CosmeticKey{get;init;}internal bool NativeClipRoute{get;init;}internal bool NativeGunClipRoute{get;init;}internal bool HasNativeRouteLibrary{get;init;}internal string? GunCoreClip{get;init;}internal double GunCoreSubframe{get;init;}internal bool NativeGunCoreClipRoute{get;init;}internal bool NativeHandheldExpected{get;init;}internal int GunMainParts{get;init;}internal int GunCoreParts{get;init;}internal int GunMainVertices{get;init;}internal int GunCoreVertices{get;init;}internal int[] NativeHandheldPartIndices{get;init;}=[];internal int NativeHandheldVertices{get;init;}internal int OmittedMaterialSlots{get;init;}internal string[] ParkedAttachmentSockets{get;init;}=[];internal long? InspectionEffectId{get;init;}internal string? InspectionPackage{get;init;}internal bool InspectionManualPhaseInferred{get;init;}internal long? InspectionPhaseStartMs{get;init;}internal long[] InspectionOutgoingEffectIds{get;init;}=[];internal string? CosmeticPostActionClip{get;init;}internal bool SightCompatibilityApplied{get;init;}internal int SightCompatibilityOmittedTriangles{get;init;}internal int SightAccessoryParts{get;init;}internal int SightCompatibilityRigidTriangles{get;init;}}
 internal sealed record AbilityRequest(string LibraryWeapon,string State,long StartMs,bool Loop,string Evidence){internal AbilityViewmodels.Pose? Layered{get;init;}}
 internal sealed record WeaponStateRequest(string Name,long StartMs,long EndMsExclusive,string Evidence);
 readonly record struct Trs(NQuaternion Q,NVector3 T,NVector3 S){internal Matrix4x4 Matrix=>Matrix4x4.CreateScale(S)*Matrix4x4.CreateFromQuaternion(Q)*Matrix4x4.CreateTranslation(T);}
 sealed record Primitive(NVector3[] P,NVector3[] N,Point[] Uv,int[] J,float[] W,int[] Indices,Material Material,bool DoubleSided);
 sealed class Rig
 {
  internal required string Name;internal required string[] Names;internal required int[] Parents,Joints;internal required Trs[] Bind;
  internal required Matrix4x4[] InverseBind;internal required Primitive[] Parts;internal Attachment[] Attachments=[];internal Rig? CoreRig;internal HashSet<string>? CopyPoseBones;internal IReadOnlySet<int>? HipSightTriangles;internal string[] OmittedMaterialSlots=[];internal string[] SourceDisabledAttachments=[];
  // Native equippable attach point (ability viewmodels): component space = arms socket, no gun-root registration.
  internal string? AttachBone;internal Matrix4x4 AttachSocket=Matrix4x4.Identity;
 }
 sealed record Attachment(string Socket,string? RootBone,Rig Rig,bool ToArms,Matrix4x4 SocketTransform,string? Component);
 sealed record Clip(string Name,string Target,string Weapon,string State,int Offset,int Frames,double Length,double Rate,string[] Bones,string Keyed,string Reliable,bool Additive,string? Reference,int ReferenceFrame,string? Slot,string? AdditiveType);
 readonly string root;readonly MatchData match;readonly long[][] continuityCuts;readonly PovMotion motion;readonly PovRecoil recoil;readonly Dictionary<string,Rig> agents=new(StringComparer.Ordinal),guns=new(StringComparer.Ordinal),abilityRigs=new(StringComparer.Ordinal);
 readonly List<Clip> clips=new();readonly float[] data;readonly Dictionary<string,bool[]> defaultScaleFaults=new(StringComparer.Ordinal);readonly Dictionary<string,(Model3DGroup Model,PoseInfo Info)> cache=new();readonly Queue<string> order=new();
 readonly Dictionary<string,(string Weapon,JsonElement Entry,string Directory,string Evidence)> cosmeticGuns=new(StringComparer.Ordinal);readonly Dictionary<string,Rig> cosmeticRigCache=new(StringComparer.Ordinal);readonly Dictionary<string,Model3DGroup> thirdPersonCache=new(StringComparer.Ordinal);
 readonly HashSet<string> nativeNullSpeedLoaders=new(StringComparer.Ordinal);internal readonly Dictionary<string,string> AbilityRigFailures=new(StringComparer.Ordinal);
 readonly Dictionary<string,(string Weapon,JsonElement States,string Evidence)> nativeClipRoutes=new(StringComparer.Ordinal);
 readonly Dictionary<string,Dictionary<string,PovInspectionMotion.Target>> inspectionRoutes=new(StringComparer.Ordinal);readonly Dictionary<string,JsonElement> cosmeticLayers=new(StringComparer.Ordinal);
 readonly HashSet<string> nativeStandaloneGunClips=new(StringComparer.Ordinal);
 readonly Dictionary<string,JsonElement> sightEntries=new(StringComparer.Ordinal);readonly Dictionary<string,Rig> sightRigs=new(StringComparer.Ordinal);
 readonly Dictionary<string,WeakReference<BitmapImage>> imageCache=new(StringComparer.Ordinal);
 internal sealed record MuzzleFrame(Point3D Position,Vector3D Forward,Vector3D Right,Vector3D Up);
 sealed record MuzzleSockets(Point3D? Standard,Point3D? Silencer,IReadOnlyDictionary<string,MuzzleFrame> Named);
 readonly ConditionalWeakTable<Model3D,MuzzleSockets> muzzleSockets=new();
 // The posed arm rig behind each drawn 1P model (bone globals and the outer camera/procedural transform), for effects attached to arm bones.
 sealed record ArmPose(Rig Rig,Matrix4x4[] Pose,Matrix4x4 Outer);readonly ConditionalWeakTable<Model3D,ArmPose> armPoses=new();
 string? cosmeticManifestPath,cosmeticManifestHash;
 static readonly object gate=new();static readonly ReplayCache<PovRigAnimation> bundled=new();
 internal static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-pov");
 // A first-person library built on this machine (tools/povkit) sits in source-pov/local. Without the bundled library it is the
 // library; beside it, it adds the weapons and weapon states the bundled one lacks and changes nothing the bundled one holds.
 // MVM_POV_LIBRARY_BUNDLED=1 = the bundled library alone.
 static bool LocalEnabled=>Environment.GetEnvironmentVariable("MVM_POV_LIBRARY_BUNDLED")!="1";
 internal static bool Available=>File.Exists(Path.Combine(DataDirectory,"pov-manifest.json"))||LocalEnabled&&File.Exists(Path.Combine(DataDirectory,"local","pov-manifest.json"));
 internal static PovRigAnimation LoadBundled()=>bundled.Get(_=>new(DataDirectory,MatchData.LoadBundled()));
 internal int InspectionRouteCount=>inspectionRoutes.Count;
 internal int AgentCount=>agents.Count;internal int WeaponCount=>guns.Count;internal int ClipCount=>clips.Count;internal int CachedPoses=>cache.Count;
 internal int CachedCosmeticRigs=>cosmeticRigCache.Count;internal int CachedThirdPersonCosmetics=>thirdPersonCache.Count;internal int ConfiguredCosmeticCount=>cosmeticGuns.Count;
 readonly Dictionary<(string Agent,string Weapon),Matrix4x4?> heldGunReferences=new();
 // Reconstructed third-person registration from a matching native first-person neutral grip.
 // Both rigs use glTF metres. Camera/procedural transforms cancel; no measured screenshot offset is stored.
 internal Matrix4x4? HeldGunInRightHand(string agent,string weapon)
 {
  lock(gate)
  {
   var key=(agent,weapon);if(heldGunReferences.TryGetValue(key,out var cached))return cached;
   Matrix4x4? result=null;
   if(agents.TryGetValue(agent,out var arm)&&guns.TryGetValue(weapon,out var gun))
   {
    var basis=NativeRestClip(FindNative(null,weapon,"arms","idle"));
    if(basis is not null&&Array.IndexOf(arm.Names,"R_Hand")>=0&&Array.IndexOf(arm.Names,"R_WeaponPoint")>=0)
    {
     var armGlobal=Pose(arm,basis,basis,0);var gunIdle=NativeRestClip(FindNative(null,weapon,"gun","idle"));var reference=Pose(gun,gunIdle,gunIdle,0);
     var attach=gun.AttachBone is { } bone?gun.AttachSocket*Bone(arm,armGlobal,bone):Inverse(Bone(gun,reference,"Root"))*Bone(arm,armGlobal,"R_WeaponPoint");
     if(Matrix4x4.Invert(Bone(arm,armGlobal,"R_Hand"),out var inverseHand))
     {
      var registration=attach*inverseHand;
      if(Matrix4x4.Decompose(registration,out var scale,out _,out var position)&&float.IsFinite(position.X)&&float.IsFinite(position.Y)&&float.IsFinite(position.Z)&&position.Length()<2&&scale.X is >.5f and <2&&scale.Y is >.5f and <2&&scale.Z is >.5f and <2)result=registration;
     }
    }
   }
   heldGunReferences.Add(key,result);return result;
  }
 }
 readonly Dictionary<(string Agent,string Weapon),Matrix4x4?> heldLeftHandReferences=new();
 // The support hand's place on the gun in the same neutral first-person grip: L_Hand in the gun's frame (glTF metres). Null when the
 // rig has no left hand, or the hand rests away from the gun (more than 60 cm from the gun's origin) as on one-handed weapons.
 internal Matrix4x4? HeldLeftHandInGun(string agent,string weapon)
 {
  lock(gate)
  {
   var key=(agent,weapon);if(heldLeftHandReferences.TryGetValue(key,out var cached))return cached;
   Matrix4x4? result=null;
   if(agents.TryGetValue(agent,out var arm)&&guns.TryGetValue(weapon,out var gun))
   {
    var basis=NativeRestClip(FindNative(null,weapon,"arms","idle"));
    if(basis is not null&&Array.IndexOf(arm.Names,"L_Hand")>=0&&Array.IndexOf(arm.Names,"R_WeaponPoint")>=0)
    {
     var armGlobal=Pose(arm,basis,basis,0);var gunIdle=NativeRestClip(FindNative(null,weapon,"gun","idle"));var reference=Pose(gun,gunIdle,gunIdle,0);
     var attach=gun.AttachBone is { } bone?gun.AttachSocket*Bone(arm,armGlobal,bone):Inverse(Bone(gun,reference,"Root"))*Bone(arm,armGlobal,"R_WeaponPoint");
     if(Matrix4x4.Invert(attach,out var inverseGun))
     {
      var relation=Bone(arm,armGlobal,"L_Hand")*inverseGun;
      if(Matrix4x4.Decompose(relation,out var scale,out _,out var position)&&float.IsFinite(position.X)&&float.IsFinite(position.Y)&&float.IsFinite(position.Z)&&position.Length()<.6f&&scale.X is >.5f and <2&&scale.Y is >.5f and <2&&scale.Z is >.5f and <2)result=relation;
     }
    }
   }
   heldLeftHandReferences.Add(key,result);return result;
  }
 }
 internal int CorrectedDefaultScaleBones=>defaultScaleFaults.Where(x=>!x.Key.EndsWith("_Frame0",StringComparison.Ordinal)).Sum(x=>x.Value.Count(v=>v));
 internal IEnumerable<string> AgentCodes=>agents.Keys;internal IEnumerable<string> WeaponCodes=>guns.Keys;
 internal string? CosmeticManifestPath=>cosmeticManifestPath;internal string? CosmeticManifestHash=>cosmeticManifestHash;
 internal IReadOnlyDictionary<string,JsonElement> CosmeticEntries=>cosmeticGuns.ToDictionary(p=>p.Key,p=>p.Value.Entry,StringComparer.Ordinal);
 internal void ClearPoseCacheForChecks(){lock(gate){cache.Clear();order.Clear();}}
  string Pin(JsonElement x,string? directory=null)
 {
   directory??=root;var relative=x.GetProperty("file").GetString()!;var path=Path.GetFullPath(Path.Combine(directory,relative));
   if(Path.IsPathRooted(relative)||!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||ProjectSession.Hash(path)!=x.GetProperty("sha256").GetString())throw new InvalidDataException("First-person asset changed: "+relative);return path;
 }
 internal PovRigAnimation(string directory,MatchData source)
 {
   var replay=ReplayPacks.Active;
   match=source;motion=new(source);recoil=new(directory,source);continuityCuts=match.Players.Select(p=>match.Cuts(p.Index).Select(c=>c.Next).ToArray()).ToArray();
   var localRoot=Path.Combine(directory,"local");var localPath=Path.Combine(localRoot,"pov-manifest.json");var hasLocal=LocalEnabled&&File.Exists(localPath);
   var hasBundled=File.Exists(Path.Combine(directory,"pov-manifest.json"))||!hasLocal;root=hasBundled?directory:localRoot;
   byte[] ReadLocal(){var bytes=File.ReadAllBytes(localPath);if(bytes.Length>16<<20)throw new InvalidDataException("Local first-person library manifest is too large.");return bytes;}
   var manifestPath=Path.Combine(root,"pov-manifest.json");
   var manifest=hasBundled?ActorFixtureCatalog.ReadVerified(manifestPath,ManifestSha256,16<<20):ReadLocal();var manifestHash=hasBundled?ManifestSha256:Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifest));
   using var json=JsonDocument.Parse(manifest);var m=json.RootElement;using JsonDocument? added=hasBundled&&hasLocal?JsonDocument.Parse(ReadLocal()):null;
   if(added is not null&&added.RootElement.GetProperty("schema").GetString()!="mvm-pov-rigs-1")throw new InvalidDataException("Local first-person rig schema is unsupported.");
  if(m.GetProperty("schema").GetString()!="mvm-pov-rigs-1")throw new InvalidDataException("First-person rig schema is unsupported.");
  var raw=File.ReadAllBytes(Pin(m.GetProperty("animation_binary")));if(raw.Length<16||!raw.AsSpan(0,8).SequenceEqual("MVMPOV01"u8)||raw.Length%4!=0)throw new InvalidDataException("First-person clip binary is invalid.");
  // Ability viewmodel clips (source-vfx/ability-pov, hash-pinned by the bundle manifest) append after the main library's floats.
  var ability=AbilityViewmodels.Available?AbilityViewmodels.Load():null;if(AbilityViewmodels.LoadFailure is { } loadFailure)AbilityRigFailures["ability-pov"]=loadFailure;using JsonDocument? customDocument=CinematicSkinCatalog.CustomPack is {Clips:{ } descriptor} customPack?JsonDocument.Parse(CinematicSkinCatalog.ReadPinned(customPack.Directory,descriptor)):null;
  var customManifest=customDocument?.RootElement;var customBytes=customManifest is { } customRoot?CinematicSkinCatalog.ReadPinned(CinematicSkinCatalog.CustomDirectory,customRoot.GetProperty("animation_binary"),128<<20):Array.Empty<byte>();
  if(customManifest is { } schema&&schema.GetProperty("schema").GetString()!="mvm-pov-clips-1"||customBytes.Length>0&&(customBytes.Length<16||customBytes.Length%4!=0||!customBytes.AsSpan(0,8).SequenceEqual("MVMPOV01"u8)))throw new InvalidDataException("Custom skin animation library is invalid.");
  var addedBytes=added is null?Array.Empty<byte>():File.ReadAllBytes(Pin(added.RootElement.GetProperty("animation_binary"),localRoot));if(added is not null&&(addedBytes.Length<16||addedBytes.Length%4!=0||!addedBytes.AsSpan(0,8).SequenceEqual("MVMPOV01"u8)))throw new InvalidDataException("Local first-person clip binary is invalid.");
  var customStart=raw.Length+(ability?.Animation.Length??0);var addedStart=customStart+customBytes.Length;data=new float[(addedStart+addedBytes.Length)/4];Buffer.BlockCopy(raw,0,data,0,raw.Length);if(ability is not null)Buffer.BlockCopy(ability.Animation,0,data,raw.Length,ability.Animation.Length);if(customBytes.Length>0)Buffer.BlockCopy(customBytes,0,data,customStart,customBytes.Length);if(addedBytes.Length>0)Buffer.BlockCopy(addedBytes,0,data,addedStart,addedBytes.Length);
  void AddClip(JsonElement c,int start,int end)
  {
    var boneNames=c.GetProperty("bones").EnumerateArray().Select(x=>x.GetString()!).ToArray();var clip=new Clip(c.GetProperty("name").GetString()!,c.GetProperty("target").GetString()!,c.GetProperty("weapon").GetString()!,c.GetProperty("state").GetString()!,start+c.GetProperty("byte_offset").GetInt32()/4,c.GetProperty("frames").GetInt32(),c.GetProperty("length").GetDouble(),c.GetProperty("rate").GetDouble(),boneNames,c.GetProperty("keyed").GetString()!,c.GetProperty("reliable").GetString()!,c.TryGetProperty("additive",out var ad)&&ad.GetBoolean(),c.TryGetProperty("reference",out var re)&&re.ValueKind==JsonValueKind.String?re.GetString():null,c.TryGetProperty("reference_frame",out var rf)?rf.GetInt32():0,c.TryGetProperty("slot",out var sl)?sl.GetString():null,c.TryGetProperty("additive_type",out var at)?at.GetString():null);
   if(clip.Frames<1||clip.Frames>8192||boneNames.Length<1||boneNames.Length>1024||clip.Keyed.Length!=boneNames.Length||clip.Reliable.Length!=boneNames.Length||clip.Offset<start+4||clip.Offset+(long)clip.Frames*boneNames.Length*10>end||!double.IsFinite(clip.Rate)||clip.Rate<0||clip.Rate>1000)throw new InvalidDataException("First-person clip bounds are invalid.");clips.Add(clip);
  }
  foreach(var c in m.GetProperty("clips").EnumerateArray())AddClip(c,0,raw.Length/4);
  if(ability is not null)foreach(var c in AbilityViewmodels.Clips(ability))AddClip(c,raw.Length/4,customStart/4);
  if(customManifest is { } extra)foreach(var c in extra.GetProperty("clips").EnumerateArray())AddClip(c,customStart/4,addedStart/4);
  if(added is not null)
  {
   // Only what the bundled library lacks: a weapon state it has no clip for, and reference poses that no clip of that target carries.
   var held=clips.Select(c=>(c.Weapon,c.Target,c.State,c.Slot)).ToHashSet();var names=clips.Select(c=>(c.Target,c.Name)).ToHashSet();
   foreach(var c in added.RootElement.GetProperty("clips").EnumerateArray())
   {
    var state=c.GetProperty("state").GetString()!;var target=c.GetProperty("target").GetString()!;var slot=c.TryGetProperty("slot",out var named)?named.GetString():null;
    if(state=="reference"?!names.Contains((target,c.GetProperty("name").GetString()!)):!held.Contains((c.GetProperty("weapon").GetString()!,target,state,slot)))AddClip(c,addedStart/4,data.Length);
   }
  }
  foreach(var library in customManifest is { } customLibrary?new[]{m,customLibrary}:new[]{m})
  {
  if(library.TryGetProperty("native_clip_routes",out var routes))foreach(var route in routes.EnumerateArray())
  {
   var key=route.GetProperty("variant_key").GetString()!;var weapon=route.GetProperty("weapon_code").GetString()!;var states=route.GetProperty("states");
   foreach(var state in states.EnumerateObject())foreach(var target in new[]{"arms","gun","gun_core"})if(state.Value.TryGetProperty(target,out var name)&&name.ValueKind==JsonValueKind.String&&!clips.Any(c=>c.Name==name.GetString()&&c.Target==target))throw new InvalidDataException("Native cosmetic clip route references a missing sequence: "+key+" / "+state.Name+" / "+target);
   nativeClipRoutes.Add(key,(weapon,states.Clone(),"Native source CDO/FXC tuple-specific clip bindings; "+(route.TryGetProperty("animation_family",out var family)?family.GetString():"unknown family")));foreach(var state in states.EnumerateObject())if(state.Value.TryGetProperty("gun",out var direct)&&direct.ValueKind==JsonValueKind.String)nativeStandaloneGunClips.Add(direct.GetString()!);
  }
  if(library.TryGetProperty("native_inspect_routes",out var inspectRoutes))foreach(var route in inspectRoutes.EnumerateArray())
  {
   var targets=new Dictionary<string,PovInspectionMotion.Target>(StringComparer.Ordinal);foreach(var target in new[]{"arms","gun_core","gun"})if(route.TryGetProperty(target,out var value)&&value.ValueKind==JsonValueKind.Object)targets.Add(target,PovInspectionMotion.Read(value,name=>clips.FirstOrDefault(c=>c.Target==target&&c.Name==name)?.Length));inspectionRoutes.Add(route.GetProperty("effect_package").GetString()!,targets);if(targets.TryGetValue("gun",out var direct))foreach(var segment in direct.Segments)nativeStandaloneGunClips.Add(segment.Clip);
  }
  if(library.TryGetProperty("native_cosmetic_layers",out var layers))foreach(var layer in layers.EnumerateArray()){cosmeticLayers.Add(layer.GetProperty("variant_key").GetString()!,layer.Clone());if(layer.TryGetProperty("post_action_additive_gun",out var direct))nativeStandaloneGunClips.Add(direct.GetString()!);}
  // A native standalone layer's reference pose belongs to the same graph too.
  // Preserve its skin-only transforms rather than replacing them with mesh bind.
  // Only gun-target references reachable from explicit native seeds are admitted.
  var references=new Queue<string>(nativeStandaloneGunClips);while(references.Count>0)
  {
   var name=references.Dequeue();foreach(var clip in clips.Where(c=>c.Target=="gun"&&c.Name==name&&c.Reference is not null))
   {
    if(!clips.Any(c=>c.Target=="gun"&&c.Name==clip.Reference))throw new InvalidDataException("Native gun reference is absent from its target: "+clip.Reference);
    if(nativeStandaloneGunClips.Add(clip.Reference!))references.Enqueue(clip.Reference!);
   }
  }
  if(library.TryGetProperty("native_sight_accessories",out var sights))foreach(var sight in sights.EnumerateArray())sightEntries.Add(sight.GetProperty("variant_key").GetString()!,sight.Clone());
  }
  IdentifyDefaultScaleFaults();
  if(replay.AgentSelection is { } prepared)
  {
   foreach(var row in prepared.Resolve(replay,match.Players,PreparedRigRole.Pov,manifestPath,m,manifestHash))
   {
    var code=row.Entry.GetProperty("code").GetString()!;agents.Add(code,ReadRig(code,row.Entry,row.Root));
   }
  }
  else
  {
   var supplemental=ReplayPacks.AgentsForBuild(replay.Build).ToArray();
   void AddSupplemental(bool patchSpecific)
   {
    foreach(var pack in supplemental.Where(pack=>(pack.ReplayBuilds is not null)==patchSpecific))foreach(var a in pack.Pov)
    {
     var code=a.GetProperty("code").GetString()!;if(!agents.ContainsKey(code)&&match.Players.Any(p=>p.AgentCodename==code))agents.Add(code,ReadRig(code,a,pack.Root));
    }
   }
   // Patch-specific arms take priority. All supplemental arms still use the bundled Core clips.
   AddSupplemental(true);
   foreach(var a in m.GetProperty("agents").EnumerateArray())
   {var code=a.GetProperty("code").GetString()!;if(!agents.ContainsKey(code))agents.Add(code,ReadRig(code,a));}
   AddSupplemental(false);
  }
  foreach(var g in m.GetProperty("weapons").EnumerateArray()){var code=g.GetProperty("code").GetString()!;guns.Add(code,ReadRig(code,g));}
  if(added is not null)foreach(var g in added.RootElement.GetProperty("weapons").EnumerateArray()){var code=g.GetProperty("code").GetString()!;if(!guns.ContainsKey(code))guns.Add(code,ReadRig(code,g,localRoot));}
  // An ability rig whose geometry or materials cannot be read is left out (its ability keeps arms-only montages) instead of failing the library.
  if(ability is not null)foreach(var g in AbilityViewmodels.Rigs(ability)){var code=g.GetProperty("code").GetString()!;try{abilityRigs.Add(code,ReadRig(code,g,AbilityViewmodels.DataDirectory,true));}catch(Exception error)when(error is InvalidDataException or IOException or FormatException or KeyNotFoundException or NotSupportedException){AbilityRigFailures[code]=error.Message;}}
  if(match.Players.Any(p=>!agents.ContainsKey(p.AgentCodename)))throw new InvalidDataException("A replay player has no matching first-person arms.");
 }
 static float[] F(JsonElement e)=>e.EnumerateArray().Select(x=>x.GetSingle()).ToArray();
 static Trs Node(JsonElement e){var q=e.TryGetProperty("rotation",out var a)?F(a):[0,0,0,1];var t=e.TryGetProperty("translation",out a)?F(a):[0,0,0];var s=e.TryGetProperty("scale",out a)?F(a):[1,1,1];return new(NQuaternion.Normalize(new(q[0],q[1],q[2],q[3])),new(t[0],t[1],t[2]),new(s[0],s[1],s[2]));}
 sealed class Glb:IDisposable
 {
  readonly byte[] bytes;readonly int binary;internal readonly JsonDocument Json;internal JsonElement Root=>Json.RootElement;
  internal Glb(string path){bytes=File.ReadAllBytes(path);if(bytes.Length<28||bytes.Length>64<<20||!bytes.AsSpan(0,4).SequenceEqual("glTF"u8))throw new InvalidDataException("First-person GLB is invalid.");var n=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));Json=JsonDocument.Parse(bytes.AsMemory(20,n));binary=28+n;}
  internal float[][] Access(int index)
  {
   var a=Root.GetProperty("accessors")[index];var v=Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];var type=a.GetProperty("componentType").GetInt32();var size=type switch{5121=>1,5123=>2,5125 or 5126=>4,_=>throw new InvalidDataException("Unsupported POV accessor.")};var width=a.GetProperty("type").GetString() switch{"SCALAR"=>1,"VEC2"=>2,"VEC3"=>3,"VEC4"=>4,"MAT4"=>16,_=>throw new InvalidDataException("Unsupported POV accessor width.")};var count=a.GetProperty("count").GetInt32();var offset=binary+(v.TryGetProperty("byteOffset",out var x)?x.GetInt32():0)+(a.TryGetProperty("byteOffset",out x)?x.GetInt32():0);var stride=v.TryGetProperty("byteStride",out x)?x.GetInt32():width*size;var norm=a.TryGetProperty("normalized",out x)&&x.GetBoolean();
   if(count<0||count>1000000||offset<binary||offset+(long)Math.Max(0,count-1)*stride+width*size>bytes.Length)throw new InvalidDataException("POV accessor exceeds bounds.");var result=new float[count][];
   for(var i=0;i<count;i++){var row=result[i]=new float[width];for(var j=0;j<width;j++){var at=offset+i*stride+j*size;row[j]=type switch{5121=>bytes[at]/(norm?255f:1f),5123=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at))/(norm?65535f:1f),5125=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)),_=>BitConverter.ToSingle(bytes,at)};if(!float.IsFinite(row[j]))throw new InvalidDataException("POV accessor contains nonfinite data.");}}return result;
  }
  public void Dispose()=>Json.Dispose();
 }
  Rig ReadRig(string code,JsonElement entry,string? directory=null,bool allowEmpty=false)
 {
   using var file=new Glb(Pin(entry.GetProperty("rig"),directory));var d=file.Root;var nodes=d.GetProperty("nodes").EnumerateArray().ToArray();var names=nodes.Select(n=>n.TryGetProperty("name",out var name)?name.GetString()!:"").ToArray();var parents=Enumerable.Repeat(-1,nodes.Length).ToArray();for(var i=0;i<nodes.Length;i++)if(nodes[i].TryGetProperty("children",out var children))foreach(var c in children.EnumerateArray())parents[c.GetInt32()]=i;
  var skinned=d.TryGetProperty("skins",out var skins)&&skins.GetArrayLength()>0;var skin=skinned?skins[0]:default;var joints=skinned?skin.GetProperty("joints").EnumerateArray().Select(x=>x.GetInt32()).ToArray():[0];var ib=skinned?file.Access(skin.GetProperty("inverseBindMatrices").GetInt32()).Select(x=>new Matrix4x4(x[0],x[1],x[2],x[3],x[4],x[5],x[6],x[7],x[8],x[9],x[10],x[11],x[12],x[13],x[14],x[15])).ToArray():[Matrix4x4.Identity];
  var materials=new Dictionary<string,(Material Material,bool Double)>(StringComparer.Ordinal);
  foreach(var m in entry.GetProperty("materials").EnumerateArray())
  {
    Material? material=GeneralPovWeapon.MaterialFactory?.Invoke(m,directory??root)??AbilityViewmodels.Material(m,directory??root);
    if(material is null&&!m.TryGetProperty("native_parameters",out _)&&m.TryGetProperty("base_color",out var descriptor)&&descriptor.ValueKind==JsonValueKind.Object)
    {
     var path=Pin(descriptor,directory);var hash=descriptor.GetProperty("sha256").GetString()!;if(!imageCache.TryGetValue(hash,out var weak)||!weak.TryGetTarget(out var image)){image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;using(var stream=File.OpenRead(path)){image.StreamSource=stream;image.EndInit();}image.Freeze();imageCache[hash]=new(image);}var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();material=new DiffuseMaterial(brush);material.Freeze();
    }
    // Null/invisible and unsupported source shader slots are omitted individually. The factory
    // owns their explicit diagnostic; never invent a flat texture or borrow another skin.
    if(material is null)continue;if(!material.IsFrozen)material.Freeze();GltfScene.RememberSourceName(material,m.GetProperty("name").GetString()!);GeneralPovWeapon.MaterialObserver?.Invoke(material,m,directory??root);materials.Add(m.GetProperty("name").GetString()!,(material,m.TryGetProperty("double_sided",out var ds)&&ds.GetBoolean()));
  }
  var parts=new List<Primitive>();NVector3[] Vec(float[][] v)=>v.Select(x=>new NVector3(x[0],x[1],x.Length>2?x[2]:0)).ToArray();
  foreach(var mesh in d.GetProperty("meshes").EnumerateArray())foreach(var p in mesh.GetProperty("primitives").EnumerateArray())
  {
   var name=d.GetProperty("materials")[p.GetProperty("material").GetInt32()].GetProperty("name").GetString()!;if(!materials.TryGetValue(name,out var appearance))continue;var a=p.GetProperty("attributes");var positions=Vec(file.Access(a.GetProperty("POSITION").GetInt32()));var normals=Vec(file.Access(a.GetProperty("NORMAL").GetInt32()));var uv=file.Access(a.GetProperty("TEXCOORD_0").GetInt32()).Select(x=>new Point(x[0],x[1])).ToArray();var js=skinned?file.Access(a.GetProperty("JOINTS_0").GetInt32()).SelectMany(x=>x.Select(y=>(int)y)).ToArray():new int[positions.Length*4];var weights=skinned?file.Access(a.GetProperty("WEIGHTS_0").GetInt32()).SelectMany(x=>x).ToArray():Enumerable.Range(0,positions.Length*4).Select(i=>i%4==0?1f:0f).ToArray();var indices=file.Access(p.GetProperty("indices").GetInt32()).Select(x=>(int)x[0]).ToArray();
   if(positions.Length*4!=js.Length||weights.Length!=js.Length||normals.Length!=positions.Length||uv.Length!=positions.Length||js.Any(x=>x<0||x>=joints.Length)||indices.Any(x=>x<0||x>=positions.Length))throw new InvalidDataException("First-person skin topology is invalid.");parts.Add(new(positions,normals,uv,js,weights,indices,appearance.Material,appearance.Double));
  }
   if(parts.Count==0&&!allowEmpty||joints.Length!=ib.Length)throw new InvalidDataException("First-person rig has no supported geometry: "+code);var omitted=d.GetProperty("materials").EnumerateArray().Select(m=>m.GetProperty("name").GetString()!).Where(name=>!materials.ContainsKey(name)).ToArray();var result=new Rig{Name=code,Names=names,Parents=parents,Joints=joints,Bind=nodes.Select(Node).ToArray(),InverseBind=ib,Parts=parts.ToArray(),OmittedMaterialSlots=omitted};
   if(entry.TryGetProperty("core_rig",out var core)&&core.ValueKind==JsonValueKind.Object)result.CoreRig=ReadRig(code+" native core",core,directory,true);
   if(entry.TryGetProperty("attach_socket",out var socketEntry)&&socketEntry.ValueKind==JsonValueKind.Object){result.AttachBone=socketEntry.GetProperty("bone").GetString();result.AttachSocket=SocketTransform(socketEntry);}
   if(entry.TryGetProperty("component_relative",out var componentRelative)&&componentRelative.ValueKind==JsonValueKind.Object)result.AttachSocket=SocketTransform(componentRelative)*result.AttachSocket;
   if(entry.TryGetProperty("attachments",out var attachments))result.Attachments=attachments.EnumerateArray().Where(a=>a.TryGetProperty("rig",out _)).Select((a,i)=>new Attachment(a.TryGetProperty("reference_socket_bone",out var sb)?sb.GetString()!:a.TryGetProperty("socket_bone",out sb)?sb.GetString()!:a.GetProperty("socket").GetString()!,a.TryGetProperty("root_bone",out var rb)?rb.GetString():null,ReadRig(code+" attachment "+i,a,directory,true),a.TryGetProperty("attach_to",out var to)&&to.GetString()=="arms",(a.TryGetProperty("component_relative",out var relative)?SocketTransform(relative):Matrix4x4.Identity)*SocketTransform(a),a.TryGetProperty("component",out var component)?component.GetString():null)).ToArray();return result;
 }
 // A UE relative transform (quaternion X,Y,Z,W; centimetres; scale) in this rig space (glTF metres): the SocketTransform rule.
 internal static Matrix4x4 UeTransform(double[] q,double[] t,double[] s)=>new Trs(NQuaternion.Normalize(new((float)q[0],(float)q[2],(float)q[1],-(float)q[3])),new NVector3((float)t[0],(float)t[2],(float)t[1])*.01f,new((float)s[0],(float)s[2],(float)s[1])).Matrix;
 static Matrix4x4 SocketTransform(JsonElement entry)
 {
  if(entry.TryGetProperty("socket_transform",out var node))return Node(node).Matrix;
  var hasReference=entry.TryGetProperty("reference_socket_rotation_ue_quat",out var rotation);if(!hasReference&&!entry.TryGetProperty("rotation_ue_quat",out rotation))return Matrix4x4.Identity;
  var q=F(rotation);var t=entry.TryGetProperty(hasReference?"reference_socket_translation_ue_cm":"translation_ue_cm",out var translation)?F(translation):[0,0,0];var s=entry.TryGetProperty(hasReference?"reference_socket_scale":"scale",out var scale)?F(scale):[1,1,1];return new Trs(NQuaternion.Normalize(new(q[0],q[2],q[1],-q[3])),new NVector3(t[0],t[2],t[1])*.01f,new(s[0],s[2],s[1])).Matrix;
 }
 internal void ConfigureCosmetics(string directory,string manifestHash,string manifestName="cosmetic-manifest.json",bool append=false)
 {
  lock(gate)
  {
   if(Path.GetFileName(manifestName)!=manifestName)throw new InvalidDataException("Invalid cosmetic manifest name.");using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(directory,manifestName),manifestHash,16<<20));if(json.RootElement.GetProperty("schema").GetString()!="mvm-cosmetic-rigs-1")throw new InvalidDataException("Unsupported cosmetic rig schema.");if(!append){cosmeticGuns.Clear();nativeNullSpeedLoaders.Clear();}cosmeticRigCache.Clear();thirdPersonCache.Clear();cache.Clear();order.Clear();
   if(!append){cosmeticManifestPath=Path.GetFullPath(Path.Combine(directory,manifestName));cosmeticManifestHash=manifestHash;}
   if(json.RootElement.TryGetProperty("native_contexts",out var contextDescriptor))
   {
    using var contexts=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Pin(contextDescriptor,directory),contextDescriptor.GetProperty("sha256").GetString()!,16<<20));
    foreach(var native in contexts.RootElement.GetProperty("variants").EnumerateArray())if(native.GetProperty("weapon_code").GetString()=="Revolver"&&native.TryGetProperty("contexts",out var context)&&context.TryGetProperty("skin",out var skin)&&skin.TryGetProperty("properties",out var properties)&&properties.TryGetProperty("SpeedLoader",out var speedLoader)&&speedLoader.ValueKind==JsonValueKind.Null)nativeNullSpeedLoaders.Add(native.GetProperty("key").GetString()!);
   }
   foreach(var entry in json.RootElement.GetProperty("variants").EnumerateArray())
   {
    if(!entry.TryGetProperty("rig",out var rig)||rig.ValueKind!=JsonValueKind.Object)continue;var key=entry.GetProperty("key").GetString()!;var weapon=entry.GetProperty("weapon_code").GetString()!;var evidence=entry.TryGetProperty("animation_compatibility",out var compatibility)?compatibility.GetRawText():"Native cosmetic rig; phase compatibility not established";cosmeticGuns.Add(key,(weapon,entry.Clone(),directory,evidence));
   }
  }
 }
 internal bool HasCosmetic(string? key)=>key is not null&&cosmeticGuns.ContainsKey(key);
 internal sealed record CopyPoseProof(string Key,string SourceClip,int CopiedTracks,string[] ExcludedBones,bool ExcludedStayAtBind,bool CoreTracksMatch,int NativeStandaloneExtraTracks,bool NativeStandaloneTracksPreserved);
 internal CopyPoseProof VerifyCopiedCoreBinding(string key)
 {
  lock(gate)
  {
   var rig=CosmeticRig(key);var weapon=cosmeticGuns[key].Weapon;var clip=Find(weapon,"gun","idle")??Find(weapon,"gun","fire")??throw new InvalidDataException("No source core pose for "+key);var pose=Absolute(rig,clip);var core=rig.CoreRig??throw new InvalidDataException("No native core rig for "+key);var sourcePose=Absolute(core,clip);var tracks=0;var matching=true;
   for(var i=0;i<clip.Bones.Length;i++){if(clip.Reliable[i]!='1'||clip.Keyed[i]!='1')continue;var target=Array.IndexOf(rig.Names,clip.Bones[i]);var source=Array.IndexOf(core.Names,clip.Bones[i]);if(target<0||source<0)continue;tracks++;matching&=pose[target]==sourcePose[source];}
   var excluded=rig.Joints.Select(i=>rig.Names[i]).Where(n=>!core.Names.Contains(n,StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();var preserved=excluded.All(n=>pose[Array.IndexOf(rig.Names,n)]==rig.Bind[Array.IndexOf(rig.Names,n)]);
   var nativeTracks=0;var nativePreserved=true;foreach(var native in clips.Where(c=>c.Target=="gun"&&c.Weapon==weapon&&nativeStandaloneGunClips.Contains(c.Name)))
   {
    var actual=Absolute(rig,native,Math.Min(9,native.Frames-1));for(var i=0;i<native.Bones.Length;i++){if(native.Keyed[i]!='1'||native.Reliable[i]!='1'||!excluded.Contains(native.Bones[i],StringComparer.Ordinal))continue;var index=Array.IndexOf(rig.Names,native.Bones[i]);if(index<0)continue;nativeTracks++;nativePreserved&=actual[index]==Value(native,i,(double)Math.Min(9,native.Frames-1));}
   }
   return new(key,clip.Name,tracks,excluded,preserved,matching,nativeTracks,nativePreserved);
  }
 }
 internal sealed record AdditiveReferenceProof(string Target,string Selected,string Reference,int ReferenceFrame,string Bone,double ReferenceVsBindDegrees,bool ReferenceInNativeClosure,int ComparedTracks,double MaximumRotationError,double MaximumTranslationError,double MaximumScaleError);
 internal AdditiveReferenceProof VerifyNativeAdditiveReference()
 {
  lock(gate)
  {
   var rig=CosmeticRig("3edcba769f808f6c4dd9");var selected=clips.First(c=>c.Target=="gun"&&c.Name=="GN_Core_AK_Circle_IdleAdd_Cosmetic");var reference=clips.First(c=>c.Target==selected.Target&&c.Name==selected.Reference);var frame=Math.Clamp(selected.ReferenceFrame,0,reference.Frames-1);
   // Build the independent expected native reference directly from decoded data.
   // Using Absolute here would repeat the very filter under test.
   var target=rig.Bind.ToArray();for(var i=0;i<reference.Bones.Length;i++){if(reference.Reliable[i]!='1')continue;var index=Array.IndexOf(rig.Names,reference.Bones[i]);if(index>=0)target[index]=Value(reference,i,(double)frame);}
   const string bone="Main_L_Ring03";var node=Array.IndexOf(rig.Names,bone);var refQ=target[node].Q;var dot=Math.Clamp(Math.Abs(NQuaternion.Dot(refQ,rig.Bind[node].Q)),0,1);var degrees=2*Math.Acos(dot)*180/Math.PI;
   Delta(rig,target,reference,selected,0,1);var rotations=0d;var translations=0d;var scales=0d;var count=0;
   for(var i=0;i<selected.Bones.Length;i++)
   {
    if(selected.Keyed[i]!='1'||selected.Reliable[i]!='1')continue;var index=Array.IndexOf(rig.Names,selected.Bones[i]);if(index<0)continue;var expected=Value(selected,i,0d);var actual=target[index];var difference=new NQuaternion(actual.Q.X-expected.Q.X,actual.Q.Y-expected.Q.Y,actual.Q.Z-expected.Q.Z,actual.Q.W-expected.Q.W);var opposite=new NQuaternion(actual.Q.X+expected.Q.X,actual.Q.Y+expected.Q.Y,actual.Q.Z+expected.Q.Z,actual.Q.W+expected.Q.W);rotations=Math.Max(rotations,Math.Sqrt(Math.Min(difference.LengthSquared(),opposite.LengthSquared())));translations=Math.Max(translations,NVector3.Distance(actual.T,expected.T));scales=Math.Max(scales,NVector3.Distance(actual.S,expected.S));count++;
   }
   return new(selected.Target,selected.Name,reference.Name,frame,bone,degrees,nativeStandaloneGunClips.Contains(reference.Name),count,rotations,translations,scales);
  }
 }
 internal void CopyPresentationAssetsTo(PovRigAnimation target)
 {
  lock(gate){target.cosmeticManifestPath=cosmeticManifestPath;target.cosmeticManifestHash=cosmeticManifestHash;target.cosmeticGuns.Clear();target.cosmeticRigCache.Clear();target.thirdPersonCache.Clear();target.cache.Clear();target.order.Clear();target.nativeNullSpeedLoaders.Clear();foreach(var key in nativeNullSpeedLoaders)target.nativeNullSpeedLoaders.Add(key);foreach(var row in cosmeticGuns)target.cosmeticGuns.Add(row.Key,row.Value);}
 }
 Rig CosmeticRig(string key)
 {
  if(cosmeticRigCache.TryGetValue(key,out var existing))return existing;var source=cosmeticGuns[key];var rig=ReadRig(key,source.Entry,source.Directory,true);if(rig.CoreRig is{} nativeCore)rig.CopyPoseBones=nativeCore.Names.ToHashSet(StringComparer.Ordinal);
  if(nativeNullSpeedLoaders.Contains(key))
  {
   var disabled=rig.Attachments.Where(a=>!a.ToArms&&a.Socket=="Magazine_Extra"&&a.Component=="SecondaryMagazine_1P_GEN_VARIABLE").ToArray();rig.SourceDisabledAttachments=disabled.Select(a=>a.Component+": native effective SpeedLoader=null").ToArray();rig.Attachments=rig.Attachments.Except(disabled).ToArray();
  }
  if(key==CircleHipSightCompatibility.Key){var p=rig.Parts[0];rig.HipSightTriangles=CircleHipSightCompatibility.Validate(source.Entry.GetProperty("rig").GetProperty("sha256").GetString()!,p.P,p.Indices,p.J,p.W,rig.Joints,rig.Names);}
  cosmeticRigCache[key]=rig;return rig;
 }
 internal IReadOnlyList<string> DefaultWeaponCodes{get{lock(gate)return guns.Keys.ToArray();}}
 internal bool HasDefaultWeapon(string code){lock(gate)return guns.ContainsKey(code);}
 // Seconds a default weapon's own third-person clip for a state ("tp_reload", "tp_equip") lasts, or 0 where the library has none.
 internal double ThirdPersonClipSeconds(string code,string state){lock(gate)return Find(code,"gun",state) is {Additive:false} clip?clip.Length:0;}
 readonly Dictionary<string,Model3DGroup> thirdPersonDefaults=new(StringComparer.Ordinal);
 // A default weapon as it is seen from outside: its own mesh with the magazine and the other parts on their sockets, in the mesh's
 // reference pose or `seconds` into its own third-person clip for a state. The spare magazine is drawn only while a clip brings it in.
 // Null where the library has no such weapon or clip.
 internal Model3DGroup? ThirdPersonDefault(string code,string? state=null,double seconds=0)
 {
  lock(gate)
  {
   if(!guns.TryGetValue(code,out var rig))return null;Clip? clip=null;if(state is not null&&(clip=Find(code,"gun",state)) is not {Additive:false})return null;
   if(clip is null&&thirdPersonDefaults.TryGetValue(code,out var cached))return cached;
   var model=new Model3DGroup();var pose=clip is null?World(rig,rig.Bind):Pose(rig,null,clip,Frame(clip,seconds,false));Skin(model,rig,pose,Matrix4x4.Identity);
   foreach(var child in rig.Attachments)
   {
    if(child.ToArms||(clip is null?child.Socket=="Magazine_Extra":SourceParksAttachment(clip,child.Socket)))continue;var socket=Array.IndexOf(rig.Names,child.Socket);if(socket<0)continue;
    var childPose=World(child.Rig,child.Rig.Bind);var reference=child.RootBone is not null&&Array.IndexOf(child.Rig.Names,child.RootBone)>=0?Bone(child.Rig,childPose,child.RootBone):child.Rig.Joints.Length>0?childPose[child.Rig.Joints[0]]:Matrix4x4.Identity;
    Skin(model,child.Rig,childPose,Inverse(reference)*child.SocketTransform*pose[socket]);
   }
   if(model.Children.Count==0)return null;model.Freeze();if(clip is null)thirdPersonDefaults[code]=model;return model;
  }
 }
 internal Model3DGroup? ThirdPersonCosmetic(string? key)
 {
  lock(gate)
  {
   if(key is null||!cosmeticGuns.TryGetValue(key,out var source)||!source.Entry.TryGetProperty("third_person",out var entry)||entry.ValueKind!=JsonValueKind.Object||!entry.TryGetProperty("rig",out _))return null;if(thirdPersonCache.TryGetValue(key,out var cached))return cached;
   var rig=ReadRig(key+" native third person",entry,source.Directory,true);var model=new Model3DGroup();var pose=World(rig,rig.Bind);Skin(model,rig,pose,Matrix4x4.Identity);if(rig.CoreRig is{} core)Skin(model,core,World(core,core.Bind),Matrix4x4.Identity);
   foreach(var child in rig.Attachments){if(child.ToArms)continue;var socket=Array.IndexOf(rig.Names,child.Socket);if(socket<0)continue;var childPose=World(child.Rig,child.Rig.Bind);var reference=child.RootBone is not null&&Array.IndexOf(child.Rig.Names,child.RootBone)>=0?Bone(child.Rig,childPose,child.RootBone):childPose[child.Rig.Joints[0]];Skin(model,child.Rig,childPose,Inverse(reference)*child.SocketTransform*pose[socket]);}
   if(model.Children.Count==0)return null;model.Freeze();RegisterMuzzles(model,rig,pose,Matrix4x4.Identity);thirdPersonCache[key]=model;return model;
  }
 }
 Clip? Find(string weapon,string target,string state)=>clips.FirstOrDefault(c=>c.Weapon==weapon&&c.Target==target&&c.State==state);
 Clip? FindNative(string? key,string weapon,string target,string state)
 {
  if(key is null||!nativeClipRoutes.TryGetValue(key,out var route)||route.Weapon!=weapon)return Find(weapon,target,state);
  if(route.States.TryGetProperty(state,out var value)&&value.TryGetProperty(target,out var name))return name.ValueKind==JsonValueKind.String?clips.First(c=>c.Target==target&&c.Name==name.GetString()):null;
  // A custom melee's fingers, sockets and action graph can differ from the default knife.
  // An unexported route stays absent rather than overriding its native grip with the default knife pose.
  return weapon=="Melee"?null:Find(weapon,target,state);
 }
 internal bool HasNativeClipRoute(string? key,string state,string target="arms")=>key is not null&&nativeClipRoutes.TryGetValue(key,out var route)&&route.States.TryGetProperty(state,out var value)&&value.TryGetProperty(target,out var name)&&name.ValueKind==JsonValueKind.String;
 internal double NativeStateLength(string key,string weapon,string state)
 {
  if(!nativeClipRoutes.TryGetValue(key,out var route)||route.Weapon!=weapon||!route.States.TryGetProperty(state,out var value))return 0;
  return new[]{"arms","gun","gun_core"}.Where(t=>value.TryGetProperty(t,out var name)&&name.ValueKind==JsonValueKind.String).Select(t=>clips.First(c=>c.Target==t&&c.Name==value.GetProperty(t).GetString()).Length).DefaultIfEmpty(0).Max();
 }
 internal IReadOnlyList<string> NativeStates(string key)=>nativeClipRoutes.TryGetValue(key,out var route)?route.States.EnumerateObject().Where(s=>new[]{"arms","gun","gun_core"}.Any(t=>s.Value.TryGetProperty(t,out var name)&&name.ValueKind==JsonValueKind.String)).Select(s=>s.Name).ToArray():[];
 internal bool Supports(string agent,string weapon)=>agents.ContainsKey(agent)&&guns.ContainsKey(weapon)&&Find(weapon,"arms","idle") is not null;
 internal int ResolvePlayer(ReplayFrame frame)=>frame.Player>=0&&frame.Player<match.Players.Count&& (frame.PovCharacterGuid<=0||match.Players[frame.Player].CharacterGuid==frame.PovCharacterGuid)?frame.Player:frame.PovCharacterGuid>0?match.IndexOfGuid(frame.PovCharacterGuid):match.RecordingPlayer;
 internal string? ResolveAgent(ReplayFrame frame){var player=ResolvePlayer(frame);return player>=0?match.Players[player].AgentCodename:null;}
  static double Frame(Clip c,double seconds,bool loop){var frame=Math.Max(0,seconds)*c.Rate;var end=Math.Min(c.Frames-1,c.Length*c.Rate);return loop?end<=0?0:frame%end:Math.Min(end,frame);}
 void IdentifyDefaultScaleFaults()
 {
  // The asset converter documents VALORANT's ACL default scale as 1 instead of additive 0. Some
  // decoded clips retain that default and accumulate a constant 2x scale on every keyed ancestor.
  // Recognise only the exact constant 2x-reference signature; authored varying scale is untouched.
  foreach(var c in clips.Where(x=>x.Additive))
  {
   if(defaultScaleFaults.ContainsKey(c.Name))continue;var r=clips.FirstOrDefault(x=>x.Target==c.Target&&x.Name==c.Reference);if(r is null)continue;var faults=new bool[c.Bones.Length];
   for(var b=0;b<c.Bones.Length;b++)
   {
    var ri=Array.IndexOf(r.Bones,c.Bones[b]);if(ri<0)continue;var at=r.Offset+(Math.Clamp(c.ReferenceFrame,0,r.Frames-1)*r.Bones.Length+ri)*10;var exact=true;
    for(var f=0;f<c.Frames&&exact;f++){var k=c.Offset+(f*c.Bones.Length+b)*10;for(var axis=7;axis<10;axis++)if(Math.Abs(data[at+axis])<1e-6||Math.Abs(data[k+axis]-2*data[at+axis])>2e-5){exact=false;break;}}faults[b]=exact;
   }
   if(faults.Any(x=>x))defaultScaleFaults.Add(c.Name,faults);
  }
  foreach(var c in clips.Where(x=>x.Name.EndsWith("_Frame0",StringComparison.Ordinal)))if(defaultScaleFaults.TryGetValue(c.Name[..^7],out var faults))defaultScaleFaults.TryAdd(c.Name,faults);
 }
 Trs Value(Clip c,int bone,int frame){var i=c.Offset+(frame*c.Bones.Length+bone)*10;var q=new NQuaternion(data[i],data[i+2],data[i+1],-data[i+3]);var t=new NVector3(data[i+4],data[i+6],data[i+5])*.01f;var s=new NVector3(data[i+7],data[i+9],data[i+8]);if(defaultScaleFaults.TryGetValue(c.Name,out var faults)&&faults[bone])s*=.5f;return new(q.LengthSquared()>1e-12f?NQuaternion.Normalize(q):NQuaternion.Identity,t,s);}
  static double Smooth(double value){value=Math.Clamp(value,0,1);return value*value*(3-2*value);}
  static Trs Mix(Trs a,Trs b,double weight){var w=(float)Math.Clamp(weight,0,1);return new(NQuaternion.Normalize(NQuaternion.Slerp(a.Q,b.Q,w)),NVector3.Lerp(a.T,b.T,w),NVector3.Lerp(a.S,b.S,w));}
  Trs Value(Clip c,int bone,double frame){var first=Math.Clamp((int)Math.Floor(frame),0,c.Frames-1);var next=Math.Min(c.Frames-1,first+1);return Mix(Value(c,bone,first),Value(c,bone,next),frame-first);}
  bool CopiesBone(Rig rig,Clip clip,string name)=>rig.CopyPoseBones is null||clip.Target=="gun"&&nativeStandaloneGunClips.Contains(clip.Name)||rig.CopyPoseBones.Contains(name);
  // A generated first firing frame is already recoil (the Ghost slide is 6.55 cm back),
  // not a recorded idle. Keep the actual mesh bind pose until an authored state animates it.
  static Clip? NativeRestClip(Clip? clip)=>clip is{Target:"gun" or "gun_core",State:"idle",Frames:1}&&
   (clip.Name.EndsWith("_Fire_Frame0",StringComparison.Ordinal)||clip.Name.EndsWith("_FireAdd_Frame0",StringComparison.Ordinal))?null:clip;
  Trs[] Absolute(Rig rig,Clip? clip,double frame=0)
  {
   var result=rig.Bind.ToArray();if(clip is null)return result;
   // A source animation USkeleton is a superset of the core mesh's required bones.
   // CopyPoseFromMesh can copy only actual source-mesh bones. Skin-only bones retain
   // their own bind pose until a native standalone cosmetic sequence animates them.
   // Gun animations share a superset USkeleton. Its unkeyed defaults can belong to
   // another weapon; they must not replace this mesh's native barrel/attachment rest.
   for(var i=0;i<clip.Bones.Length;i++){if(clip.Reliable[i]!='1'||(clip.Target is "gun" or "gun_core")&&clip.Keyed[i]!='1'||!CopiesBone(rig,clip,clip.Bones[i]))continue;var index=Array.IndexOf(rig.Names,clip.Bones[i]);if(index>=0)result[index]=Value(clip,i,frame);}return result;
  }
  static Matrix4x4[] World(Rig rig,Trs[] local,bool rotationsOnly=false)
  {
   var world=new Matrix4x4[local.Length];var state=new byte[local.Length];Matrix4x4 At(int i){if(state[i]==2)return world[i];if(state[i]==1)throw new InvalidDataException("POV skeleton contains a cycle.");state[i]=1;var value=rotationsOnly?Matrix4x4.CreateFromQuaternion(local[i].Q):local[i].Matrix;world[i]=rig.Parents[i]<0?value:value*At(rig.Parents[i]);state[i]=2;return world[i];}for(var i=0;i<local.Length;i++)At(i);return world;
  }
  void Delta(Rig rig,Trs[] target,Clip basis,Clip selected,double frame,double weight)
  {
   // Every staged additive reference is target-qualified. A missing pair is an
   // invalid library, not permission to borrow a same-named arms/core alias.
   if(weight<=1e-8)return;weight=Math.Clamp(weight,0,1);var reference=selected.Additive?clips.FirstOrDefault(c=>c.Target==selected.Target&&c.Name==selected.Reference)??throw new InvalidDataException("Additive reference is absent from target "+selected.Target+": "+selected.Reference):basis;var referenceFrame=selected.Additive?Math.Clamp(selected.ReferenceFrame,0,reference.Frames-1):0;
   var sourceReference=Absolute(rig,reference,referenceFrame);var sourceSample=Absolute(rig,selected,frame);var meshSpace=selected.AdditiveType?.Contains("RotationOffsetMeshSpace",StringComparison.Ordinal)==true;
   var before=meshSpace?World(rig,target,true):null;var refWorld=meshSpace?World(rig,sourceReference,true):null;var sampleWorld=meshSpace?World(rig,sourceSample,true):null;
   var indices=rig.Names.Select(name=>Array.IndexOf(selected.Bones,name)).ToArray();var parentWorld=new Matrix4x4[target.Length];var done=new bool[target.Length];
   Matrix4x4 Apply(int index)
   {
    if(done[index])return parentWorld[index];var parent=rig.Parents[index];var p=parent<0?Matrix4x4.Identity:Apply(parent);var i=indices[index];
    if(i>=0&&selected.Keyed[i]=='1'&&selected.Reliable[i]=='1'&&CopiesBone(rig,selected,rig.Names[index]))
    {
     var a=target[index];var r=sourceReference[index];var s=sourceSample[index];var rotation=a.Q;
     if(meshSpace)
     {
      var delta=Matrix4x4.Transpose(refWorld![index])*sampleWorld![index];var q=NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(delta));var scaled=Matrix4x4.CreateFromQuaternion(NQuaternion.Slerp(NQuaternion.Identity,q,(float)weight));var desired=before![index]*scaled;rotation=NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(desired*Matrix4x4.Transpose(p)));
     }
     else
     {
      var delta=Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(r.Q))*Matrix4x4.CreateFromQuaternion(s.Q);var q=NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(delta));rotation=NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(a.Q)*Matrix4x4.CreateFromQuaternion(NQuaternion.Slerp(NQuaternion.Identity,q,(float)weight))));
     }
     var ratio=new NVector3(Math.Abs(r.S.X)>1e-8f?s.S.X/r.S.X:1,Math.Abs(r.S.Y)>1e-8f?s.S.Y/r.S.Y:1,Math.Abs(r.S.Z)>1e-8f?s.S.Z/r.S.Z:1);target[index]=new(rotation,a.T+(s.T-r.T)*(float)weight,a.S*NVector3.Lerp(NVector3.One,ratio,(float)weight));
    }
    done[index]=true;return parentWorld[index]=Matrix4x4.CreateFromQuaternion(target[index].Q)*p;
   }
   for(var i=0;i<target.Length;i++)Apply(i);
  }
  Matrix4x4[] Pose(Rig rig,Clip? basis,Clip? selected,double frame)
  {
  var local=Absolute(rig,basis,selected==basis?frame:0);if(selected is not null&&selected!=basis){if(basis is not null)Delta(rig,local,basis,selected,frame,1);else local=Absolute(rig,selected,frame);}return World(rig,local);
  }
  void BlendPose(Rig rig,Trs[] target,Clip? basis,Clip selected,double frame,double weight,bool registerGunRoot=false,string[]? branches=null)
  {
   var other=basis is null?Absolute(rig,selected,frame):Absolute(rig,basis,selected==basis?frame:0);if(basis is not null&&selected!=basis)Delta(rig,other,basis,selected,frame,1);
   // A standalone native gun sequence carries its own authoring origin. Register each
   // absolute sample before layering, so constant origin offsets do not move the gun
   // away from the arms socket and genuine animated root deltas remain unchanged.
   if(registerGunRoot&&!selected.Additive)
   {
    var root=Array.IndexOf(rig.Names,"Root");var source=Array.IndexOf(selected.Bones,"Root");
    if(root>=0&&source>=0&&selected.Keyed[source]=='1'&&selected.Reliable[source]=='1')
    {
     var sourceStart=World(rig,Absolute(rig,selected,0));var sourceSample=World(rig,Absolute(rig,selected,frame));var basisWorld=World(rig,Absolute(rig,basis));var parent=rig.Parents[root];var parentWorld=parent<0?Matrix4x4.Identity:World(rig,other)[parent];
     var registered=sourceSample[root]*Inverse(sourceStart[root])*basisWorld[root]*Inverse(parentWorld);
     if(!Matrix4x4.Decompose(registered,out var scale,out var rotation,out var translation))throw new InvalidDataException("Native gun root registration is singular: "+selected.Name);
     other[root]=new(NQuaternion.Normalize(rotation),translation,scale);
    }
   }
   // A layered-bone-blend branch filter poses only the listed bones and their descendants.
   bool InBranch(int i){if(branches is not{Length:>0})return true;for(var at=i;at>=0;at=rig.Parents[at])if(Array.IndexOf(branches,rig.Names[at])>=0)return true;return false;}
   for(var i=0;i<target.Length;i++)if(InBranch(i))target[i]=Mix(target[i],other[i],weight);
  }
  bool SourceParksAttachment(Clip? clip,string socket)
  {
   if(clip is null||clip.Additive)return false;var bone=Array.IndexOf(clip.Bones,socket);if(bone<0||clip.Keyed[bone]!='1'||clip.Reliable[bone]!='1')return false;
   var first=Value(clip,bone,0);if(first.T.Length()<=10)return false;
   // Only an exactly static, source-keyed offstage attachment is omitted. Receivers,
   // animated bones and all skinning bounds remain subject to the original guard.
   for(var f=1;f<clip.Frames;f++)if(Value(clip,bone,f)!=first)return false;return true;
  }
 static Matrix4x4 Bone(Rig rig,Matrix4x4[] pose,string name){var i=Array.IndexOf(rig.Names,name);return i>=0?pose[i]:throw new InvalidDataException("POV rig lacks required bone "+name+": "+rig.Name);}
 static Matrix4x4 Inverse(Matrix4x4 m){if(!Matrix4x4.Invert(m,out var result))throw new InvalidDataException("POV pose transform is singular.");return result;}
 static Point3D Native(NVector3 p)=>new(p.X*100,-p.Z*100,p.Y*100);
 void RegisterMuzzles(Model3D model,Rig rig,Matrix4x4[] pose,Matrix4x4 outer)
 {
  Point3D? At(params string[] names){foreach(var name in names){var index=Array.FindIndex(rig.Names,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));if(index>=0)return Native(NVector3.Transform(NVector3.Zero,pose[index]*outer));}return null;}
  MuzzleFrame Basis(int index){var matrix=pose[index]*outer;Vector3D Axis(NVector3 value){var axis=Normal(NVector3.TransformNormal(value,matrix));if(axis.LengthSquared>1e-12)axis.Normalize();return axis;}return new(Native(NVector3.Transform(NVector3.Zero,matrix)),Axis(NVector3.UnitX),Axis(NVector3.UnitZ),Axis(NVector3.UnitY));}
  var standard=At("MuzzlePoint","Muzzle","MuzzlePoint_Silencer");var silencer=At("MuzzlePoint_Silencer");var named=rig.Names.Select((name,index)=>(name,index)).Where(x=>x.name.Contains("Muzzle",StringComparison.OrdinalIgnoreCase)).GroupBy(x=>x.name,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>Basis(g.First().index),StringComparer.OrdinalIgnoreCase);if(standard is not null||silencer is not null||named.Count>0)muzzleSockets.Add(model,new(standard,silencer,named));
 }
 static Vector3D Normal(NVector3 p)=>new(p.X,-p.Z,p.Y);
 static int Skin(Model3DGroup output,Rig rig,Matrix4x4[] world,Matrix4x4 outer,string[]? hiddenSubtrees=null,IReadOnlySet<int>? hiddenFirstPartTriangles=null)
 {
  var hidden=new bool[rig.Names.Length];if(hiddenSubtrees is not null)for(var n=0;n<hidden.Length;n++){var at=n;while(at>=0){if(hiddenSubtrees.Contains(rig.Names[at],StringComparer.Ordinal)){hidden[n]=true;break;}at=rig.Parents[at];}}var omitted=0;
  var transforms=new Matrix4x4[rig.Joints.Length];for(var i=0;i<transforms.Length;i++)transforms[i]=rig.InverseBind[i]*world[rig.Joints[i]]*outer;
  var partIndex=0;foreach(var p in rig.Parts){var mesh=new MeshGeometry3D();var suppressed=new bool[p.P.Length];for(var i=0;i<p.P.Length;i++){var point=NVector3.Zero;var normal=NVector3.Zero;var hiddenWeight=0f;for(var j=0;j<4;j++){var k=i*4+j;var w=p.W[k];if(w<=0)continue;var m=transforms[p.J[k]];point+=NVector3.Transform(p.P[i],m)*w;normal+=NVector3.TransformNormal(p.N[i],m)*w;if(hidden[rig.Joints[p.J[k]]])hiddenWeight+=w;}suppressed[i]=hiddenWeight>=.999f;if(!float.IsFinite(point.X)||!float.IsFinite(point.Y)||!float.IsFinite(point.Z)||point.Length()>10)throw new InvalidDataException($"POV skinned position exceeds bounds: rig={rig.Name}, vertex={i}, source={p.P[i]}, skinned={point}, outer={outer}.");mesh.Positions.Add(Native(point));mesh.Normals.Add(Normal(normal.LengthSquared()>1e-12f?NVector3.Normalize(normal):NVector3.UnitY));mesh.TextureCoordinates.Add(p.Uv[i]);}for(var k=0;k<p.Indices.Length;k+=3){if(partIndex==0&&hiddenFirstPartTriangles?.Contains(k/3)==true||suppressed[p.Indices[k]]&&suppressed[p.Indices[k+1]]&&suppressed[p.Indices[k+2]]){omitted++;continue;}mesh.TriangleIndices.Add(p.Indices[k]);mesh.TriangleIndices.Add(p.Indices[k+1]);mesh.TriangleIndices.Add(p.Indices[k+2]);}mesh.Freeze();var part=new GeometryModel3D(mesh,p.Material){BackMaterial=p.DoubleSided?p.Material:null};part.Freeze();output.Children.Add(part);partIndex++;}return omitted;
 }
 long EquipStart(int player,long time,string weapon)
 {
  return match.EquipmentStartAt(player,time);
 }
 internal static bool UseBaseMeleeForMissingIdle(string weapon,string cosmeticWeapon,bool hasCompatibleArmsIdle)
  =>weapon=="Melee"&&cosmeticWeapon==weapon&&!hasCompatibleArmsIdle;
 internal (Model3DGroup Model,PoseInfo Info)? Sample(ReplayFrame frame,string? forceState=null,double? forceSeconds=null,bool useRecordedCosmetic=false)
 {
  if(HavenSovaMotion.IsDronePov(frame))return null;
  var player=ResolvePlayer(frame);var ability=forceState is null?GeneralPovWeapon.AbilitySelector?.Invoke(frame):null;var code=ability?.LibraryWeapon??GeneralPovWeapon.EquipmentCode(frame.Equipment);if(player<0||code is null||frame.Pov==PovKind.None)return null;var agent=match.Players[player].AgentCodename;if(!agents.ContainsKey(agent)||ability is null&&!Supports(agent,code))return null;
  lock(gate)
  {
   var arm=agents[agent];if(!guns.TryGetValue(code,out var gun))abilityRigs.TryGetValue(code,out gun);var layered=ability?.Layered;var cosmetic=layered is null&&(forceState is null||useRecordedCosmetic)?GeneralPovWeapon.CosmeticKey(frame):null;var cosmeticEvidence=cosmetic is null?"Default source appearance (no resolved recorded tuple)":"Recorded tuple lacks a compatible staged native rig";
   if(ability is null&&cosmetic is not null&&cosmeticGuns.TryGetValue(cosmetic,out var variant)&&variant.Weapon==code)
   {
    // Validate the native rig first. A malformed rig still fails its original guards.
    var nativeGun=CosmeticRig(cosmetic);
    if(UseBaseMeleeForMissingIdle(code,variant.Weapon,NativeRestClip(FindNative(cosmetic,code,"arms","idle")) is not null))
    {
     // Keep the matching base melee and its base clip routing together. Applying the
     // base grip to a different cosmetic blade/handle would be an incompatible pose.
     gun=guns[code];cosmetic=null;
     cosmeticEvidence="Same base melee rig and idle fallback: native cosmetic arms idle unavailable; cosmetic appearance unverified";
    }
    else{gun=nativeGun;cosmeticEvidence=(frame.AuthoredCosmeticKey is null?"Recorded tuple native cosmetic rig; ":"Authored cinematic skin using native cosmetic rig; ")+variant.Evidence;}
   }
   Clip? Select(string target,string name)=>NativeRestClip(ability is null?FindNative(cosmetic,code,target,name):Find(code,target,name));
   Clip? Gait(string slot){var state=slot switch{"WalkAnimSlot1P"=>"walk","RunAnimSlot1P"=>"run","CrouchWalkAnimSlot1P"=>"crouch_walk",_=>"move"};if(cosmetic is not null&&nativeClipRoutes.TryGetValue(cosmetic,out var route)&&route.Weapon==code){var selected=Select("arms",state);if(route.States.TryGetProperty(state,out var nativeState)&&nativeState.TryGetProperty("arms",out _)||selected is not null||code=="Melee")return selected;}return clips.FirstOrDefault(c=>c.Weapon==code&&c.Target=="arms"&&c.State=="move"&&c.Slot==slot)??Select("arms","move");}
   var basis=layered is not null?clips.FirstOrDefault(c=>c.Target=="arms"&&c.Name==layered.ArmsReference):(ability is null?Select("arms","idle"):Find(code,"arms","reference"))??Select("arms","idle")??Select("arms",ability?.State??"idle");if(basis is null)return null;
   bool NativeSpecified(string target,string name)=>cosmetic is not null&&nativeClipRoutes.TryGetValue(cosmetic,out var route)&&route.Weapon==code&&route.States.TryGetProperty(name,out var value)&&value.TryGetProperty(target,out _);
   Clip? MainClip(string name)
   {
    if(NativeSpecified("gun",name)&&Select("gun",name) is{} native)return native;
    if(NativeSpecified("gun_core",name))return Select("gun_core",name);
    return NativeSpecified("gun",name)?null:Select("gun",name);
   }
   Clip? CoreClip(string name)=>NativeRestClip(NativeSpecified("gun_core",name)?Select("gun_core",name):Find(code,"gun",name)??(gun?.CoreRig is null?MainClip(name):null));
   var gunIdle=MainClip("idle");var gunBasis=gunIdle;
   var coreIdle=CoreClip("idle");var coreBasis=coreIdle;
   var plan=motion.Sample(player,frame.TimeMs);var equipStart=EquipStart(player,frame.TimeMs,code);var sourceState=GeneralPovWeapon.WeaponStateSelector?.Invoke(frame);var ads=forceState is null?Math.Clamp(GeneralPovWeapon.AdsSelector?.Invoke(frame)??0,0,1):0;var state="idle";var seconds=plan.IdleSeconds;var loop=true;var selected=Select("arms","idle_loop")??basis;Clip? gunSelected=MainClip("idle_loop")??gunBasis;Clip? coreSelected=CoreClip("idle_loop")??coreBasis;
   var fireAction=FireActionAt(frame);var active=new List<(ShotEvents.Shot Shot,double Age,double Weight)>();var fire=Select("arms",fireAction);var fireDuration=new[]{fire?.Length??0,MainClip(fireAction)?.Length??0,CoreClip(fireAction)?.Length??0}.Max();var reload=Select("arms","reload");var equip=Select("arms","equip");var shot=ShotEvents.LoadBundled().LastForPlayer(player,frame.TimeMs,6000);var reloadState=GeneralPovWeapon.RecordedReloadSelector?.Invoke(frame)??GeneralPovWeapon.RecordedReloadSelector?.Invoke(frame with{TimeMs=Math.Max(0,frame.TimeMs-100)});
   bool Valid(ShotEvents.Shot s)=>s.TimeMs>=Math.Max(equipStart,plan.SegmentStartMs)&&GeneralPovWeapon.EquipmentCode(s.Weapon)==code&&match.Sample(player,frame.TimeMs) is{Alive:true}&&match.AliveIntervals(player).Any(l=>l.Start<=s.TimeMs&&l.End>=frame.TimeMs)&&!continuityCuts[player].Any(t=>t>s.TimeMs&&t<=frame.TimeMs);
   if(ability is null&&fireDuration>0)foreach(var item in ShotEvents.LoadBundled().ForPlayer(player))
   {
    if(item.TimeMs>frame.TimeMs)break;var age=(frame.TimeMs-item.TimeMs)/1000d;if(age>=fireDuration||!Valid(item))continue;var weight=Smooth(age/.008)*(1-Smooth((age-Math.Max(.01,fireDuration-.1))/.1));if(reloadState is not null&&item.TimeMs<reloadState.StartMs)weight*=1-Smooth((frame.TimeMs-reloadState.StartMs)/100d);if(weight>1e-8)active.Add((item,age,weight));
   }
   var recordedReflex=cosmetic=="3edcba769f808f6c4dd9"&&CosmeticData.LoadBundled().At(player,frame.TimeMs) is{} sightBinding&&sightBinding.Attachments.Any(a=>a.Asset.Path?.EndsWith("/Attachment_AK_ReflexPrimaryAsset",StringComparison.Ordinal)==true);var sightCompat=recordedReflex&&ads<=.25&&Environment.GetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF")!="1";
   var rigidSightEnabled=Environment.GetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF")!="1";var inspectionEnabled=Environment.GetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF")!="1";var kick=frame.Feel?.ViewmodelKick??1;var identity=GeneralPovWeapon.CosmeticIdentity(frame);var key=$"{player}:{agent}:{code}:{frame.TimeMs}:{forceState}:{forceSeconds:R}:{ability}:{cosmetic}:{identity}:{GeneralPovWeapon.CosmeticRecoilEnabled}:{sourceState}:{ads:R}:{sightCompat}:{rigidSightEnabled}:{inspectionEnabled}"+(kick!=1?":kick"+kick.ToString("R",System.Globalization.CultureInfo.InvariantCulture):"");if(cache.TryGetValue(key,out var cached))return cached;
   var armLocal=Absolute(arm,basis);if(ads>0&&Select("arms","ads_idle") is{} alt){var alternate=Absolute(arm,alt);for(var i=0;i<armLocal.Length;i++)armLocal[i]=Mix(armLocal[i],alternate[i],ads);}var sampledGunFrame=gunIdle is null?0:Frame(gunIdle,plan.IdleSeconds,true);var sampledCoreFrame=coreIdle is null?0:Frame(coreIdle,plan.IdleSeconds,true);var gunLocal=gun is null?null:Absolute(gun,gunBasis,sampledGunFrame);var coreRig=gun?.CoreRig;var coreLocal=coreRig is null?null:Absolute(coreRig,coreBasis,sampledCoreFrame);
   void GunBlend(string action,double age,bool cycle,double weight)
   {
    var clip=MainClip(action);if(clip is not null&&gun is not null&&gunLocal is not null){sampledGunFrame=Frame(clip,age,cycle);BlendPose(gun,gunLocal,gunBasis,clip,sampledGunFrame,weight,cosmetic is not null&&nativeClipRoutes.ContainsKey(cosmetic));gunSelected=clip;}
    var coreClip=CoreClip(action);if(coreClip is not null&&coreRig is not null&&coreLocal is not null){sampledCoreFrame=Frame(coreClip,age,cycle);BlendPose(coreRig,coreLocal,coreBasis,coreClip,sampledCoreFrame,weight,cosmetic is not null&&nativeClipRoutes.ContainsKey(cosmetic));coreSelected=coreClip;}
   }
   var procedural=forceState is null&&ability is null&&GeneralPovWeapon.CosmeticRecoilEnabled?recoil.Sample(player,frame.TimeMs,code,plan.SegmentStartMs,equipStart,ads,kick):new PovRecoil.State(Matrix4x4.Identity,0,0,PovRecoil.Evidence);
   if(layered is not null)
   {
    // Ability viewmodel: CDO idle base + additive idle + gait, then each recorded montage instance blended by its native weight.
    Clip? C(string target,string? name)=>name is null?null:clips.FirstOrDefault(c=>c.Target==target&&c.Name==name);
    state=layered.Phase;loop=true;var idleClip=C("arms",layered.ArmsIdle);armLocal=Absolute(arm,basis,basis.Frames>2?Frame(basis,layered.BaseSeconds,true):0);if(idleClip is not null)Delta(arm,armLocal,basis,idleClip,Frame(idleClip,layered.IdleSeconds,true),1);selected=idleClip??basis;seconds=layered.IdleSeconds;
    foreach(var (name,weight) in new[]{(layered.ArmsWalk,plan.WalkWeight),(layered.ArmsRun,plan.RunWeight),(layered.ArmsCrouchWalk,plan.CrouchWeight)})if(weight>1e-8&&C("arms",name) is{} gait)Delta(arm,armLocal,basis,gait,Frame(gait,plan.Cycle*gait.Length,true),weight);
    if(gun is not null){var baseClip=C("gun",layered.GunBase);gunBasis=gunIdle=baseClip;sampledGunFrame=baseClip is null?0:Frame(baseClip,layered.GunBaseSeconds,layered.GunBaseLoops);gunLocal=Absolute(gun,baseClip,sampledGunFrame);gunSelected=baseClip;if(plan.RunWeight>1e-8&&C("gun",layered.GunRun) is{} gunRun)BlendPose(gun,gunLocal,null,gunRun,Frame(gunRun,plan.Cycle*gunRun.Length,true),plan.RunWeight);}
    foreach(var layer in layered.Layers)
    {
     var clip=C(layer.Target,layer.Clip);if(clip is null)continue;var f=Frame(clip,layer.Seconds,false);
     if(layer.Target=="arms"){BlendPose(arm,armLocal,basis,clip,f,layer.Weight);if(layer.Weight>=.5){selected=clip;seconds=layer.Seconds;loop=false;}}
     else if(gun is not null&&gunLocal is not null){BlendPose(gun,gunLocal,null,clip,f,layer.Weight,false,layer.BoneFilter);if(layer.Weight>=.5&&layer.BoneFilter.Length==0){gunSelected=clip;sampledGunFrame=f;}}
    }
   }
   else if(forceState is not null||ability is not null)
   {
    state=forceState??ability!.State;seconds=forceSeconds??Math.Max(0,(frame.TimeMs-ability!.StartMs)/1000d);loop=forceState is not null?state is "idle" or "move":ability!.Loop;selected=(state=="idle"?Select("arms","idle_loop"):null)??Select("arms",state)??basis;gunSelected=(state=="idle"?MainClip("idle_loop"):null)??MainClip(state)??gunBasis;
    if(ability is not null&&state=="equip"&&seconds>=selected.Length&&Select("arms","idle") is{} held){seconds-=selected.Length;state="idle";loop=true;selected=held;}
    armLocal=Absolute(arm,basis,selected==basis?Frame(selected,seconds,loop):0);if(selected!=basis)Delta(arm,armLocal,basis,selected,Frame(selected,seconds,loop),1);GunBlend(state=="idle"&&MainClip("idle_loop") is not null?"idle_loop":state,seconds,loop,1);
    if(ability is not null&&state=="idle")foreach(var (slot,weight) in new[]{("WalkAnimSlot1P",plan.WalkWeight),("RunAnimSlot1P",plan.RunWeight),("CrouchWalkAnimSlot1P",plan.CrouchWeight)}){var gait=Gait(slot);if(gait is not null)Delta(arm,armLocal,basis,gait,Frame(gait,plan.Cycle*gait.Length,true),weight);}
   }
   else
   {
    if(selected!=basis)Delta(arm,armLocal,basis,selected,Frame(selected,plan.IdleSeconds,true),plan.IdleWeight);
    GunBlend("idle_loop",plan.IdleSeconds,true,1);
    if(ads>0)GunBlend("ads_idle",plan.IdleSeconds,true,ads);
    var gait=new[]{("WalkAnimSlot1P",plan.WalkWeight),("RunAnimSlot1P",plan.RunWeight),("CrouchWalkAnimSlot1P",plan.CrouchWeight)};
    foreach(var (slot,weight) in gait){var clip=Gait(slot);if(clip is null||weight<=1e-8)continue;Delta(arm,armLocal,basis,clip,Frame(clip,plan.Cycle*clip.Length,true),weight);if(weight>=gait.Max(g=>g.Item2)){selected=clip;seconds=plan.Cycle*clip.Length;state="move";}}
    var ready=sourceState is {Name:"ReadyingState" or "EquipState"}?sourceState:null;
    if(ready is null&&sourceState is not null&&sourceState.Name!="InactiveState"&&frame.TimeMs-sourceState.StartMs<100)
    {
     var previous=GeneralPovWeapon.WeaponStateSelector?.Invoke(frame with{TimeMs=sourceState.StartMs-1});if(previous is {Name:"ReadyingState" or "EquipState"}&&previous.StartMs>=equipStart)ready=previous;
    }
    // Equipment deltas can repeat an already-ready gun. Authoritative native state
    // suppresses that heuristic; only a missing state adapter uses inventory timing.
    var equipAge=(frame.TimeMs-(ready?.StartMs??equipStart))/1000d;if(equip is not null&&(sourceState is null||ready is not null)&&equipAge>=0&&equipAge<equip.Length)
    {
     var weight=1-Smooth((equipAge-Math.Max(0,equip.Length-.15))/.15);if(ready is not null&&frame.TimeMs>=ready.EndMsExclusive)weight*=1-Smooth((frame.TimeMs-ready.EndMsExclusive)/100d);if(shot is not null&&Valid(shot))weight*=1-Smooth((frame.TimeMs-shot.TimeMs)/60d);BlendPose(arm,armLocal,basis,equip,Frame(equip,equipAge,false),weight);GunBlend("equip",equipAge,false,weight);state="equip";selected=equip;seconds=equipAge;loop=false;
    }
    var recordedReloadStart=reloadState?.StartMs??GeneralPovWeapon.RecordedReloadStartSelector?.Invoke(frame);
    if(reload is not null&&recordedReloadStart is{} reloadStart&&reloadStart>=Math.Max(equipStart,plan.SegmentStartMs))
    {
     var age=(frame.TimeMs-reloadStart)/1000d;var end=reloadState?.EndMsExclusive??reloadStart+(long)(reload.Length*1000);if(age>=0&&frame.TimeMs<end+100&&(shot is null||shot.TimeMs<reloadStart)){var weight=Smooth(age/.1)*(1-Smooth((frame.TimeMs-end)/100d));BlendPose(arm,armLocal,basis,reload,Frame(reload,age,false),weight);GunBlend("reload",age,false,weight);state="reload";selected=reload;seconds=age;loop=false;}
    }
    if(active.Count>0)
    {
     double ArmWeight((ShotEvents.Shot Shot,double Age,double Weight) impulse)=>fire is null||impulse.Age>=fire.Length?0:impulse.Weight*(fireDuration>fire.Length+1e-6?1-Smooth((impulse.Age-Math.Max(.01,fire.Length-.1))/.1):1);
     var normalization=Math.Max(1,active.Sum(ArmWeight)/1.8);if(fire is not null)foreach(var impulse in active)Delta(arm,armLocal,basis,fire,Frame(fire,impulse.Age,false),ArmWeight(impulse)/normalization);var latest=active[^1];if(state!="reload")state="fire";if(fire is not null&&latest.Age<fire.Length){selected=fire;seconds=latest.Age;loop=false;}
     if(active.Count>1&&latest.Age<.008){var previous=active[^2];GunBlend(fireAction,previous.Age,false,previous.Weight);}GunBlend(fireAction,latest.Age,false,latest.Weight);
    }
    if(code=="Melee")
    {
     var attack=sourceState;var horizon=new[]{"attack1","attack2","attack3","attack4","attack5","attack6","attack_alt"}.Select(a=>Select("arms",a)?.Length??0).DefaultIfEmpty(0).Max();
     // Native trigger components keep their effect on normal state exit and stop it on
     // interruption. Walk recorded state edges back to the latest trigger, rather than
     // truncating its montage at a gameplay-state boundary or guessing with t-minus-100.
     for(var prior=0;attack is not null&&!attack.Name.StartsWith("AnimTriggeredState",StringComparison.Ordinal)&&prior<64;prior++)
     {
      if(attack.StartMs<=Math.Max(equipStart,plan.SegmentStartMs)||frame.TimeMs-attack.StartMs>horizon*1000||attack.Name is "EquipState" or "ReadyingState" or "InactiveState"){attack=null;break;}
      var previous=GeneralPovWeapon.WeaponStateSelector?.Invoke(frame with{TimeMs=attack.StartMs-1});if(previous is null||previous.StartMs>=attack.StartMs){attack=null;break;}attack=previous;
     }
     var action=attack?.Name switch{"AnimTriggeredState1"=>"attack1","AnimTriggeredState2"=>"attack2","AnimTriggeredState3"=>"attack3","AnimTriggeredState4"=>"attack4","AnimTriggeredState5"=>"attack5","AnimTriggeredState6"=>"attack6","AnimTriggeredState_Alt"=>"attack_alt",_=>null};
     if(action is not null&&attack is not null&&attack.StartMs>=Math.Max(equipStart,plan.SegmentStartMs)&&attack.StartMs<=frame.TimeMs&&match.Sample(player,frame.TimeMs) is{Alive:true}&&Select("arms",action) is{} melee&&frame.TimeMs-attack.StartMs<melee.Length*1000&&!continuityCuts[player].Any(t=>t>attack.StartMs&&t<=frame.TimeMs))
     {
      var age=(frame.TimeMs-attack.StartMs)/1000d;var weight=Smooth(age/.008)*(1-Smooth((age-Math.Max(0,melee.Length-.1))/.1));BlendPose(arm,armLocal,basis,melee,Frame(melee,age,false),weight);GunBlend(action,age,false,weight);state=action;selected=melee;seconds=age;loop=false;
     }
    }
   }
   RecordedInspections.Inspection? inspection=null;long? inspectionPhaseStart=null;var inspectionInterrupted=false;var outgoingEffectIds=new HashSet<long>();var inspectionSamples=new Dictionary<string,PovInspectionMotion.Pose>(StringComparer.Ordinal);var outgoingSamples=new Dictionary<string,PovInspectionMotion.Pose>(StringComparer.Ordinal);
   if(inspectionEnabled&&forceState is null&&ability is null&&inspectionRoutes.Count>0&&RecordedWeaponState.Available&&match.Sample(player,frame.TimeMs) is{Alive:true})
   {
    var carried=CosmeticData.Available?CosmeticData.LoadBundled().At(player,frame.TimeMs):null;var candidates=(frame.AuthoredCosmeticKey is null?RecordedWeaponState.LoadBundled().RecentInspectionsAt(player,frame.TimeMs,long.MaxValue):[]).Where(e=>e.StartMs>=plan.SegmentStartMs&&e.StartMs>=(carried?.EquipStartMs??equipStart)&&inspectionRoutes.TryGetValue(e.Package,out var targets)&&targets.Count>0).OrderByDescending(e=>e.StartMs).ThenByDescending(e=>e.EffectId).ToArray();
    inspection=candidates.FirstOrDefault();
    if(inspection is not null)
    {
     var interruption=ShotEvents.LoadBundled().ForPlayer(player).Where(s=>s.TimeMs>inspection.StartMs&&s.TimeMs<=frame.TimeMs).Select(s=>s.TimeMs).DefaultIfEmpty(long.MaxValue).Min();
     if(reloadState is not null&&reloadState.StartMs>inspection.StartMs)interruption=Math.Min(interruption,reloadState.StartMs);
     if(RecordedWeaponState.LoadBundled().InspectionInterruptionAt(player,inspection.StartMs,frame.TimeMs) is{} recordedInterruption)interruption=Math.Min(interruption,recordedInterruption);
     if(sourceState is not null&&sourceState.StartMs>inspection.StartMs&&(sourceState.Name.StartsWith("AnimTriggeredState",StringComparison.Ordinal)||sourceState.Name is "ReloadState" or "ReadyingState" or "EquipState" or "InactiveState"))interruption=Math.Min(interruption,sourceState.StartMs);
     inspectionInterrupted=interruption<=frame.TimeMs;foreach(var target in inspectionRoutes[inspection.Package])
     {
      var phaseStart=inspection.StartMs;var historyInferred=false;
      if(target.Value.ManualStart)
      {
       // Repeated native Fan effects preserve local montage position/speed. Those
       // local bytes were not replicated. Reconstruct a continuous same-actor
       // edge chain at its source default rate instead of resetting every tap.
       var cursor=inspection;foreach(var prior in candidates.Where(e=>e.Package==inspection.Package&&e.StartMs<inspection.StartMs))
       {if(cursor.StartMs-prior.EndMsExclusive>125||RecordedWeaponState.LoadBundled().InspectionInterruptionAt(player,prior.StartMs,cursor.StartMs) is not null||ShotEvents.LoadBundled().ForPlayer(player).Any(s=>s.TimeMs>prior.StartMs&&s.TimeMs<cursor.StartMs))break;phaseStart=prior.StartMs;cursor=prior;historyInferred=true;}
      }
      if(target.Key=="arms")inspectionPhaseStart=phaseStart;var sample=target.Value.At((frame.TimeMs-phaseStart)/1000d,(inspection.EndMsExclusive-phaseStart)/1000d);if(sample is not null)
      {
       var weight=sample.Weight;if(interruption<=frame.TimeMs)weight*=target.Value.StopBlendOut>0?1-Math.Clamp((frame.TimeMs-interruption)/(target.Value.StopBlendOut*1000),0,1):0;
       if(weight>1e-8)inspectionSamples.Add(target.Key,sample with{Weight=weight,Evidence=sample.Evidence+(historyInferred?"; INFERRED manual Fan continuous observed-edge chain at native default speed1; gap<=125ms continuity rule inferred; persisted montage position/queued loops/speed/stop byte unavailable":"")});
      }
      var age=(frame.TimeMs-inspection.StartMs)/1000d;
      if(interruption>frame.TimeMs&&target.Value.BlendIn>0&&age<target.Value.BlendIn)
      {
       var previous=candidates.FirstOrDefault(e=>e.StartMs<inspection.StartMs&&inspectionRoutes[e.Package].ContainsKey(target.Key));
       if(previous is not null&&RecordedWeaponState.LoadBundled().InspectionInterruptionAt(player,previous.StartMs,inspection.StartMs) is null&&!ShotEvents.LoadBundled().ForPlayer(player).Any(s=>s.TimeMs>previous.StartMs&&s.TimeMs<inspection.StartMs)&&inspectionRoutes[previous.Package][target.Key].At((frame.TimeMs-previous.StartMs)/1000d,(previous.EndMsExclusive-previous.StartMs)/1000d) is{} outgoing)
        {outgoingSamples.Add(target.Key,outgoing with{Weight=outgoing.Weight,Evidence=outgoing.Evidence+"; outgoing native montage retained during incoming source blend"});outgoingEffectIds.Add(previous.EffectId);}
      }
     }
    }
   }
   bool Overwrite(string target)=>inspection is not null&&inspectionRoutes[inspection.Package].TryGetValue(target,out var route)&&route.Slot=="OverwriteSlot";
   void InspectTarget(string target,Rig rig,Trs[] local,Clip? targetBasis,Dictionary<string,PovInspectionMotion.Pose>? samples=null)
   {
    samples??=inspectionSamples;if(!samples.TryGetValue(target,out var sampled))return;var clip=clips.First(c=>c.Target==target&&c.Name==sampled.Clip);var sampleFrame=Frame(clip,sampled.Seconds,false);BlendPose(rig,local,targetBasis,clip,sampleFrame,sampled.Weight,target!="arms");
    if(!inspectionInterrupted)state="inspect";if(target=="arms"){selected=clip;seconds=sampled.Seconds;loop=false;}else if(target=="gun"){gunSelected=clip;sampledGunFrame=sampleFrame;}else{coreSelected=clip;sampledCoreFrame=sampleFrame;}
   }
   foreach(var samples in new[]{outgoingSamples,inspectionSamples})if(samples.Count>0)
   {
    InspectTarget("arms",arm,armLocal,basis,samples);
    if(coreRig is not null&&coreLocal is not null)InspectTarget("gun_core",coreRig,coreLocal,coreBasis,samples);
    if(gun is not null&&gunLocal is not null&&!Overwrite("gun")){if(samples.ContainsKey("gun"))InspectTarget("gun",gun,gunLocal,gunBasis,samples);else if(samples.TryGetValue("gun_core",out var inherited)){var clip=clips.First(c=>c.Target=="gun_core"&&c.Name==inherited.Clip);BlendPose(gun,gunLocal,gunBasis,clip,Frame(clip,inherited.Seconds,false),inherited.Weight,true);gunSelected=clip;sampledGunFrame=Frame(clip,inherited.Seconds,false);}}
   }
   string? postActionClip=null;
   if(gun is not null&&gunLocal is not null&&gunBasis is not null&&cosmetic is not null&&cosmeticLayers.TryGetValue(cosmetic,out var nativeLayer)&&nativeLayer.TryGetProperty("post_action_additive_gun",out var layerName)&&clips.FirstOrDefault(c=>c.Target=="gun"&&c.Name==layerName.GetString()) is{} layerClip)
   {
    // Native ordering is after DefaultSlot and before OverwriteSlot. The source
    // VFX-state clock is not recorded, so only its sampling phase is reconstructed.
    Delta(gun,gunLocal,gunBasis,layerClip,Frame(layerClip,nativeLayer.TryGetProperty("clock_policy",out var clock)&&clock.GetString()=="freeze_without_native_state_bytes"?0:plan.IdleSeconds,true),nativeLayer.TryGetProperty("alpha",out var alpha)?alpha.GetDouble():1);postActionClip=layerClip.Name;
   }
   if(gun is not null&&gunLocal is not null&&Overwrite("gun"))foreach(var samples in new[]{outgoingSamples,inspectionSamples})InspectTarget("gun",gun,gunLocal,gunBasis,samples);
   var af=Frame(selected,seconds,loop);var gf=sampledGunFrame;var armPose=World(arm,armLocal);var invCamera=Inverse(Bone(arm,armPose,"Camera"));var model=new Model3DGroup();Matrix4x4[]? heldPose=null;var heldOuter=Matrix4x4.Identity;Skin(model,arm,armPose,invCamera*procedural.Weapon);var sightOmitted=0;var sightRigidOmitted=0;var sightAccessoryParts=0;var attachmentParts=0;var parkedAttachments=new List<string>();var handheldParts=new List<int>();var handheldVertices=0;Point3D muzzle=new();var gunParts=0;
   if(gun is not null&&gunLocal is not null)
   {
   var gunPose=World(gun,gunLocal);var gunReference=Pose(gun,gunBasis,gunBasis,0);var attach=gun.AttachBone is{} attachBone?gun.AttachSocket*Bone(arm,armPose,attachBone)*invCamera*procedural.Weapon:Inverse(Bone(gun,gunReference,"Root"))*Bone(arm,armPose,"R_WeaponPoint")*invCamera*procedural.Weapon;heldPose=gunPose;heldOuter=attach;var rigidSight=sightCompat&&rigidSightEnabled&&inspectionSamples.Count+outgoingSamples.Count==0?gun.HipSightTriangles:null;sightRigidOmitted=rigidSight?.Count??0;sightOmitted=Skin(model,gun,gunPose,attach,sightCompat?["Ironsight_L","Ironsight_R","Reflex"]:null,rigidSight);gunParts=gun.Parts.Length;
   if(gun.CoreRig is{} core&&coreLocal is not null){var corePose=World(core,coreLocal);var coreReference=Pose(core,coreBasis,coreBasis,0);var coreAttach=Inverse(Bone(core,coreReference,"Root"))*Bone(arm,armPose,"R_WeaponPoint")*invCamera*procedural.Weapon;Skin(model,core,corePose,coreAttach);gunParts+=core.Parts.Length;}
   foreach(var child in gun.Attachments)
   {
    if(!child.ToArms&&SourceParksAttachment(gunSelected,child.Socket)){parkedAttachments.Add(child.Socket);continue;}
    if(child.Component is not null&&layered?.HiddenComponents.Contains(child.Component,StringComparer.Ordinal)==true){parkedAttachments.Add(child.Component);continue;}
    var parent=child.ToArms?arm:gun;var socket=Array.IndexOf(parent.Names,child.Socket);if(socket<0)continue;var parentPose=child.ToArms?armPose:gunPose;var parentAttach=child.ToArms?invCamera*procedural.Weapon:attach;var childPose=Pose(child.Rig,null,null,0);var childRoot=child.RootBone is not null&&Array.IndexOf(child.Rig.Names,child.RootBone)>=0?Bone(child.Rig,childPose,child.RootBone):child.Rig.Joints.Length>0?childPose[child.Rig.Joints[0]]:Matrix4x4.Identity;
    if(code=="Melee"&&child.ToArms){handheldParts.AddRange(Enumerable.Range(model.Children.Count,child.Rig.Parts.Length));handheldVertices+=child.Rig.Parts.Sum(p=>p.P.Length);}Skin(model,child.Rig,childPose,Inverse(childRoot)*child.SocketTransform*parentPose[socket]*parentAttach);attachmentParts+=child.Rig.Parts.Length;
   }
   if(recordedReflex&&cosmetic is not null&&sightEntries.TryGetValue(cosmetic,out var sightEntry)&&ads>sightEntry.GetProperty("visibility_threshold").GetDouble())
   {
    if(!sightRigs.TryGetValue(cosmetic,out var sight)){sight=ReadRig(cosmetic+" native Reflex",sightEntry,root,true);sightRigs.Add(cosmetic,sight);}var socket=Array.IndexOf(gun.Names,sightEntry.GetProperty("socket").GetString());var name=sightEntry.GetProperty("open_idle_clip").GetString();var sightClip=clips.FirstOrDefault(c=>c.Target=="sight"&&c.Name==name);
    if(socket>=0&&sightClip is not null){var sightLocal=Absolute(sight,sightClip,Frame(sightClip,0,false));var sightPose=World(sight,sightLocal);Skin(model,sight,sightPose,Inverse(Bone(sight,sightPose,sightEntry.GetProperty("root_bone").GetString()!))*gunPose[socket]*attach);sightAccessoryParts=sight.Parts.Length;attachmentParts+=sightAccessoryParts;}
   }
   var muzzleIndex=Array.FindIndex(gun.Names,x=>x.Contains("Muzzle",StringComparison.OrdinalIgnoreCase));muzzle=muzzleIndex>=0?Native(NVector3.Transform(NVector3.Zero,gunPose[muzzleIndex]*attach)):new Point3D(model.Bounds.X+model.Bounds.SizeX,-8,-8);
   }
   // 1P particle components of an ability viewmodel ride their socket (arms, 1P mesh or camera) in this camera space; registered on the model.
   if(layered is{Effects.Count:>0})
   {
    var sockets=new List<AbilityViewmodels.HandSocket>();
    foreach(var e in layered.Effects)
    {
     var p=e.Spec;var rel=UeTransform(p.RelQ,p.RelT,p.RelS);Matrix4x4 at;
     if(p.Target=="camera")at=Matrix4x4.Identity;
     else if(p.Target=="gun"){var bone=heldPose is null||gun is null?-1:Array.FindIndex(gun.Names,n=>n.Equals(p.Bone,StringComparison.OrdinalIgnoreCase));if(bone<0)continue;at=UeTransform(p.SocketQ,p.SocketT,p.SocketS)*heldPose![bone]*heldOuter;}
     else{var bone=Array.FindIndex(arm.Names,n=>n.Equals(p.Bone,StringComparison.OrdinalIgnoreCase));if(bone<0)continue;at=UeTransform(p.SocketQ,p.SocketT,p.SocketS)*armPose[bone]*invCamera*procedural.Weapon;}
     sockets.Add(new(e,rel*at));
    }
    AbilityViewmodels.Register(model,sockets);
   }
   model.Freeze();armPoses.AddOrUpdate(model,new(arm,armPose,invCamera*procedural.Weapon));if(gun is not null&&gunLocal is not null&&gunParts>0){var gp=World(gun,gunLocal);var reference=Pose(gun,gunBasis,gunBasis,0);RegisterMuzzles(model,gun,gp,gun.AttachBone is{} socketBone?gun.AttachSocket*Bone(arm,armPose,socketBone)*invCamera*procedural.Weapon:Inverse(Bone(gun,reference,"Root"))*Bone(arm,armPose,"R_WeaponPoint")*invCamera*procedural.Weapon);}
   var omitted=gun is null?0:gun.OmittedMaterialSlots.Length+(gun.CoreRig?.OmittedMaterialSlots.Length??0)+gun.Attachments.Sum(a=>a.Rig.OmittedMaterialSlots.Length);var hasNativeRoute=ability is null&&cosmetic is not null&&nativeClipRoutes.TryGetValue(cosmetic,out var routeForInfo)&&routeForInfo.Weapon==code;bool Routed(Clip? clip,string target)=>clip is not null&&hasNativeRoute&&nativeClipRoutes[cosmetic!].States.EnumerateObject().Any(s=>s.Value.TryGetProperty(target,out var name)&&name.ValueKind==JsonValueKind.String&&name.GetString()==clip.Name);var nativeRoute=Routed(selected,"arms");var nativeGunRoute=Routed(gunSelected,"gun")||Routed(gunSelected,"gun_core");var nativeCoreRoute=coreRig is not null&&Routed(coreSelected,"gun_core");var info=new PoseInfo(agent,code,state,selected.Name,gunSelected?.Name,(int)af,(int)gf,arm.Parts.Length,gunParts+attachmentParts,muzzle,"Decoded matching-agent arms and source clips; fractional TRS and mesh-space additive evaluation; recorded equipment/shot/aim; distance stride, gait weights and transitions inferred; reload requires a recorded-event adapter; "+cosmeticEvidence+"; "+(hasNativeRoute?nativeClipRoutes[cosmetic!].Evidence+"; selected arm route="+nativeRoute+", selected gun route="+nativeGunRoute+"; absent bespoke cosmetic animation copies only actual native core-mesh bones, never unrelated USkeleton-superset defaults; skin-only bones keep native bind until standalone cosmetic clips animate them; proprietary layer mixing remains inferred":"Class clip binding; skin-specific phase compatibility remains unproven")+"; action phase uses the recorded observation edge rather than a recovered native montage playhead; inspection="+string.Join(" | ",outgoingSamples.Values.Concat(inspectionSamples.Values).Select(v=>v.Evidence))+"; Circle sight compatibility="+(sightCompat?"INFERRED compatibility mask, exact recorded Circle tuple+Reflex, hip-only omission of fully weighted Ironsight_L/R/Reflex triangles plus exact source-bounded rigid upright-post topology outside inspections; native visibility/fold rule unresolved":"inactive")+"; separate native Reflex parts="+sightAccessoryParts+"; native Scope .25 visibility gate, socket attachment; proprietary target alignment remains unverified; post-action cosmetic clock="+(postActionClip is null?"none":"source VFX state bytes unavailable; frozen source frame0")+"; omitted native-null/unhandled shader material slots="+omitted+"; nonadditive native gun roots registered per source frame-zero basis; source-keyed static offstage attachments omitted="+string.Join(",",parkedAttachments)+"; source-disabled independent attachments="+string.Join(",",gun?.SourceDisabledAttachments??[])+"; "+(ability?.Evidence??procedural.Evidence)){ArmSubframe=af,GunSubframe=gf,SpeedCmPerSecond=plan.SpeedCmPerSecond,GaitCycle=plan.Cycle,ActiveFireImpulses=active.Count,CosmeticKey=cosmetic,NativeClipRoute=nativeRoute,NativeGunClipRoute=nativeGunRoute,HasNativeRouteLibrary=hasNativeRoute,GunCoreClip=coreRig is null?null:coreSelected?.Name,GunCoreSubframe=sampledCoreFrame,NativeGunCoreClipRoute=nativeCoreRoute,NativeHandheldExpected=code=="Melee"&&gun is not null&&gun.Attachments.Any(a=>a.ToArms),NativeHandheldPartIndices=handheldParts.ToArray(),NativeHandheldVertices=handheldVertices,GunMainParts=gun?.Parts.Length??0,GunCoreParts=gun?.CoreRig?.Parts.Length??0,GunMainVertices=gun?.Parts.Sum(p=>p.P.Length)??0,GunCoreVertices=gun?.CoreRig?.Parts.Sum(p=>p.P.Length)??0,OmittedMaterialSlots=omitted,ParkedAttachmentSockets=parkedAttachments.ToArray(),InspectionEffectId=inspectionSamples.Count+outgoingSamples.Count>0?inspection?.EffectId:null,InspectionPackage=inspectionSamples.Count+outgoingSamples.Count>0?inspection?.Package:null,InspectionManualPhaseInferred=inspectionSamples.Values.Concat(outgoingSamples.Values).Any(v=>v.ManualStartInferred),InspectionPhaseStartMs=inspectionPhaseStart,InspectionOutgoingEffectIds=outgoingEffectIds.Order().ToArray(),CosmeticPostActionClip=postActionClip,SightCompatibilityApplied=sightCompat,SightCompatibilityOmittedTriangles=sightOmitted,SightAccessoryParts=sightAccessoryParts,SightCompatibilityRigidTriangles=sightRigidOmitted};cached=(model,info);cache.Add(key,cached);order.Enqueue(key);while(order.Count>PoseCacheLimit)cache.Remove(order.Dequeue());return cached;
  }
 }
 internal CameraPose ApplyCameraMotion(ReplayFrame frame,CameraPose recorded)
 {
  var player=ResolvePlayer(frame);var code=GeneralPovWeapon.EquipmentCode(frame.Equipment);if(player<0||code is null||frame.Pov==PovKind.None||GeneralPovWeapon.AbilitySelector?.Invoke(frame) is not null)return recorded;var plan=motion.Sample(player,frame.TimeMs);var value=recoil.Sample(player,frame.TimeMs,code,plan.SegmentStartMs,EquipStart(player,frame.TimeMs,code));return recorded with{Pitch=Math.Clamp(recorded.Pitch+value.PitchDeg,-89.9,89.9)};
 }
 internal IReadOnlyList<string> States(string weapon)=>clips.Where(c=>c.Target=="arms"&&c.Weapon==weapon).Select(c=>c.State).Distinct().ToArray();
 internal double StateLength(string weapon,string state)=>Find(weapon,"arms",state)?.Length??0;
 string FireActionAt(ReplayFrame frame)
 {
  var key=GeneralPovWeapon.CosmeticKey(frame);if(key is null||!nativeClipRoutes.TryGetValue(key,out var route)||!route.States.TryGetProperty("fire_ads",out _))return "fire";
  var player=ResolvePlayer(frame);var shot=player<0?null:ShotEvents.LoadBundled().LastForPlayer(player,frame.TimeMs,6000);var at=shot is null?frame:frame with{TimeMs=shot.TimeMs};
  // Keep the firing mode anchored to the shot rather than changing an in-flight
  // recovery clip when the player releases ADS. The transition threshold is reconstructed.
  return (GeneralPovWeapon.AdsSelector?.Invoke(at)??0)>=.5?"fire_ads":"fire";
 }
 internal double FireDurationAt(ReplayFrame frame)
 {
  var weapon=GeneralPovWeapon.EquipmentCode(frame.Equipment);if(weapon is null)return 0;var key=GeneralPovWeapon.CosmeticKey(frame);var action=FireActionAt(frame);
  var core=FindNative(key,weapon,"gun_core",action);if(core is null&&!(key is not null&&nativeClipRoutes.TryGetValue(key,out var route)&&route.States.TryGetProperty(action,out var state)&&state.TryGetProperty("gun_core",out _)))core=Find(weapon,"gun",action);
  return new[]{FindNative(key,weapon,"arms",action)?.Length??0,FindNative(key,weapon,"gun",action)?.Length??0,core?.Length??0}.Max();
 }
 // A POV feel wrapper (PovFeelModels) resolves to its native model; the native result is mapped through the authored transform.
 internal Point3D? MuzzleFor(Model3D model,bool silenced=false){if(PovFeelModels.TryUnwrap(model,out var native,out var feel))return MuzzleFor(native,silenced) is { } p?feel.Apply(p):null;lock(gate){if(muzzleSockets.TryGetValue(model,out var sockets))return silenced?sockets.Silencer??sockets.Standard:sockets.Standard;foreach(var item in cache.Values)if(ReferenceEquals(item.Model,model))return item.Info.GunMainVertices+item.Info.GunCoreVertices>0?item.Info.Muzzle:null;return null;}}
 internal Point3D? MuzzleFor(Model3D model,string socket)=>MuzzleFrameFor(model,socket)?.Position;
 // A 1P arm bone of the drawn model as a UE-convention camera-space frame (x forward, y right, z up, cm; rows = the bone's UE-local
 // axes): the same pose and outer transform as the drawn arms, through Native() and the UE->glTF bone-local axis swap (X, Z, Y).
 internal System.Windows.Media.Media3D.Matrix3D? ArmBoneUe(Model3D model,string bone)
 {
  if(PovFeelModels.TryUnwrap(model,out var native,out var feel))return ArmBoneUe(native,bone) is { } frame?PovFeelModels.MapUe(frame,feel):null;
  ArmPose? arm;lock(gate)if(!armPoses.TryGetValue(model,out arm))return null;var i=Array.IndexOf(arm.Rig.Names,bone);if(i<0)return null;var m=arm.Pose[i]*arm.Outer;
  var o=Native(NVector3.Transform(NVector3.Zero,m));System.Windows.Media.Media3D.Vector3D Axis(NVector3 u){var v=NVector3.TransformNormal(u,m);return new(v.X,v.Z,v.Y);}
  // native (x, -z_gltf, y_gltf) then UE camera space flips native y: the glTF axis (x,y,z) maps to (x, z, y) in UE camera space
  var x=Axis(NVector3.UnitX);var y=Axis(NVector3.UnitZ);var z=Axis(NVector3.UnitY);return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,o.X,-o.Y,o.Z,1);
 }
 internal MuzzleFrame? MuzzleFrameFor(Model3D model,string socket){if(PovFeelModels.TryUnwrap(model,out var native,out var feel))return MuzzleFrameFor(native,socket) is { } f?new(feel.Apply(f.Position),feel.Apply(f.Forward),feel.Apply(f.Right),feel.Apply(f.Up)):null;lock(gate)return muzzleSockets.TryGetValue(model,out var sockets)&&sockets.Named.TryGetValue(socket,out var frame)?frame:null;}
}
