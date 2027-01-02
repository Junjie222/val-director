using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
using NVector3=System.Numerics.Vector3;
using NQuaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Recorded roots, life intervals and equipment remain authoritative. Core animation selection,
// phase, body yaw, attachment and default cosmetics are presentation estimates.
sealed partial class RecordedPlayers
{
 internal sealed record Part(float[] Vertices,int[] Indices,Material Material,bool DoubleSided,bool Blend,bool OpaqueAlpha);
 internal sealed record Instance(int Guid,int Player,Point3D Root,double Yaw,IReadOnlyList<Part> Parts,int BodyParts,int GunParts,string Equipment,string Pose,float Opacity=1,bool IsDead=false,long DeathAgeMs=0,string? CosmeticKey=null,string CosmeticStatus="",string? Effect=null);
 // BodyBone returns the same posed body-local glTF-metre frame used for skinning.
 // A provider emits body-local native-cm parts; the existing instance renderer
 // applies the authoritative recorded root/yaw once to body and held ability.
 internal sealed record AbilityAttachmentContext(int Player,long TimeMs,string Agent,int CharacterGuid,Func<string,Matrix4x4?> BodyBone);
 internal static Func<AbilityAttachmentContext,IReadOnlyList<Part>>? AbilityPartsSelector;
 internal static Func<AbilityAttachmentContext,bool>? AbilityReplacesWeaponSelector;
 // Clips of this library laid over a recorded player's locomotion while it holds the spike, the defuser or a totem (SpikePresentation).
 internal readonly record struct HeldLayer(string Clip,double Seconds,double Weight,bool Upper,bool Loop);
 internal static Func<int,long,IReadOnlyList<HeldLayer>>? HeldPoseSelector;
 sealed record Clip(string Name,int Offset,int Frames,float Length,float Rate,string Keyed,bool Additive,string AdditiveType,int Reference,int ReferenceFrame,string Unsafe);
  internal sealed record AnimationState(int Player,long TimeMs,PlayerSample Sample,string Weapon,BodyMotion.State Motion,bool IsDead,long DeathTimeMs,long DeathAgeMs,string DeathClip,float Opacity)
  {
   internal Vector3D CorpseOffset {get;init;}internal string DeathEvidence {get;init;}="";internal string? DeathMontagePath {get;init;}internal NativeDeathMontage.Phase? NativeDeathPhase {get;init;}
   // An authored actor (RecordedActors.cs): Player is then no roster index and every recorded lookup is skipped.
   internal AuthoredActor? Actor {get;init;}
   internal bool HideWeapon {get;init;}internal bool HideEquippable=>HideWeapon||NativeDeathPhase?.HideEquippable==true;
   internal double DeathSequenceSeconds=>NativeDeathPhase?.SequenceSeconds??DeathAgeMs/1000d;
   internal double DeathBlendWeight=>NativeDeathPhase?.BlendWeight??BodyMotion.Smooth(0,110,DeathAgeMs);
  }
 readonly record struct Trs(NQuaternion Rotation,NVector3 Translation,NVector3 Scale)
 {internal Matrix4x4 Matrix=>Matrix4x4.CreateScale(Scale)*Matrix4x4.CreateFromQuaternion(Rotation)*Matrix4x4.CreateTranslation(Translation);}
 sealed record Primitive(NVector3[] Positions,NVector3[] Normals,NVector3[] Uv,int[] Joints,float[] Weights,int[] Indices,Appearance Appearance);
 sealed record Appearance(Material Material,bool DoubleSided,bool Blend,bool OpaqueAlpha);
 sealed class PoseRing
 {
  internal const int Size=3;
  internal readonly float[][][] Buffers=new float[Size][][];
  internal readonly string?[] Keys=new string?[Size];
  internal Matrix4x4[]? Skin;
  internal int Next;
 }
 sealed class Rig
 {
  internal required string Code;internal required string[] Names;internal required int[] Parents,Joints,Core;internal required Trs[] Bind;
  internal required Matrix4x4[] InverseBind;internal required string[] Modes;internal required bool[] Face;internal required Primitive[] Primitives;
  internal required Matrix4x4[] BindMatrices;internal required TwistBinding[] Twists;internal required int[] TwistOrder;
  internal readonly Dictionary<string,(Part[] Parts,Matrix4x4 Socket)> Cache=new();internal readonly Queue<string> Order=new();
  internal readonly Dictionary<(string ActorId,int Player),PoseRing> Rings=new();
 }
 readonly MatchData match;readonly Dictionary<string,Rig> rigs=new(StringComparer.Ordinal);readonly Dictionary<string,Part[]> weapons=new(StringComparer.Ordinal);readonly Dictionary<string,NVector3> weaponMuzzles=new(StringComparer.Ordinal);
  readonly NativeDeathData nativeDeaths;readonly Dictionary<string,NativeDeathMontage> deathMontages;
  readonly Dictionary<string,string> weaponClasses=new(StringComparer.Ordinal);readonly DroppedWeaponData? droppedWeapons;
 readonly RecordedWeaponState? weaponStates;readonly CosmeticData? cosmetics;readonly Dictionary<string,Part[]> cosmeticWeapons=new(StringComparer.Ordinal);readonly Queue<string> cosmeticOrder=new();
 readonly Dictionary<string,Clip> clips=new(StringComparer.Ordinal);readonly Dictionary<string,bool[]> defaultScaleFaults=new(StringComparer.Ordinal);readonly Dictionary<(string Family,bool Crouched,bool Positive),Clip> aimClips=[];readonly Clip[] clipIndex;readonly string[] coreNames;readonly int[] coreParents;readonly bool[] upperBones;readonly Trs[] coreBind;readonly float[] clipData;readonly BodyMotion motion;readonly MatchKill[][] deaths;readonly ShotEvents shots;
 static readonly ReplayCache<RecordedPlayers> bundled=new();
 static readonly ReplayCache<IReadOnlyList<RecordedAbilityEffects.Effect>> chamberBodyEffects=new();
 // A playing match never comes back to a past moment, and one posed body is over two MB: only what one frame and its neighbours need is kept.
 internal const int PoseCacheLimitPerAgent=4;
 internal const int ActionGunCacheLimit=24;
 internal const int CosmeticCacheLimit=12;
 internal const double CrouchCapsuleReductionCm=20;
 internal const long DeathLifetimeMs=8000,DeathFadeMs=2000;
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_PLAYERS_OFF")!="1"&&(File.Exists(Path.Combine(AppContext.BaseDirectory,"source-players","players-manifest.json"))||PreparedCharacters.Body is not null);
 internal static RecordedPlayers LoadBundled()=>bundled.Get(_=>new(Path.Combine(AppContext.BaseDirectory,"source-players"),MatchData.LoadBundled()));
 internal int AgentCount=>rigs.Count;internal int WeaponCount=>weapons.Count;internal int CachedPoses=>rigs.Values.Sum(x=>x.Cache.Count);
 internal int CorrectedDefaultScaleBones=>defaultScaleFaults.Values.Sum(x=>x.Count(v=>v));
 internal int TwistBindingCount=>rigs.Values.Sum(r=>r.Twists.Length);
 internal int CachedCosmeticWeapons=>cosmeticWeapons.Count;
 internal int LastCosmeticWeaponsDrawn {get;private set;}
 internal int LastDefaultWeaponFallbacks {get;private set;}
 internal IReadOnlyList<string> LastCosmeticKeys {get;private set;}=[];
  internal string Evidence=>"Recorded player roots, life, equipment, raw movement modes, native weapon-state edges, view pitch, shot times, carried cosmetics and available fatal-RPC native death montage identities/segment/notify/serialized blend metadata; inferred Core graph/phase, UE base-mode candidate interpretation (VALORANT packing unvalidated), distance phase/additives and any absent native blend curve; missing native death/assets explicitly fall back; corpse tail holds without native physics";
 static string Pin(string root,JsonElement item)
 {
  var relative=item.GetProperty("file").GetString()!;var path=Path.GetFullPath(Path.Combine(root,relative));
  if(!path.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||ProjectSession.Hash(path)!=item.GetProperty("sha256").GetString())throw new InvalidDataException("Player asset is missing or changed: "+relative);
  return path;
 }
 internal RecordedPlayers(string root,MatchData source)
 {
   var replay=ReplayPacks.Active;
   match=source;motion=new(source);deaths=source.Players.Select(p=>source.Deaths.Where(k=>k.Victim==p.Index).ToArray()).ToArray();shots=ShotEvents.LoadBundled();nativeDeaths=NativeDeathData.Load(replay,source);droppedWeapons=DroppedWeaponData.Available?DroppedWeaponData.LoadBundled():null;weaponStates=RecordedWeaponState.Available?RecordedWeaponState.LoadBundled():null;cosmetics=CosmeticData.Available?CosmeticData.LoadBundled():null;
   var manifestPath=Path.Combine(root,"players-manifest.json");
   // A copy without bodies of its own takes everything from what was prepared on this PC: the agents as packs, the clips from PreparedCharacters.
   var hasBundled=File.Exists(manifestPath);
   var (manifestDocument,manifestSha)=!hasBundled?(JsonDocument.Parse("""{"schema":"mvm-player-assets-1","agents":[]}"""),""):replay.AgentSelection is null
    ?(JsonDocument.Parse(File.ReadAllBytes(manifestPath)),""):AutomaticReplayInventory.ReadManifest(manifestPath);
   using var manifest=manifestDocument;var m=manifest.RootElement;
  if(m.GetProperty("schema").GetString()!="mvm-player-assets-1")throw new InvalidDataException("Player asset schema is unsupported.");
   // A body library built on this machine (tools/animkit) sits in source-players/library with its own small manifest and takes the
   // bundled one's place, so the bundled manifest that prepared replays pin stays byte-identical. MVM_BODY_LIBRARY_BUNDLED=1 = the bundled library.
   var libraryRoot=hasBundled?Path.Combine(root,"library"):PreparedCharacters.Body??throw new FileNotFoundException("This copy of Director has no agent bodies. Prepare agents and guns first.");var localLibrary=Path.Combine(libraryRoot,"library-manifest.json");
   using var local=File.Exists(localLibrary)&&(!hasBundled||Environment.GetEnvironmentVariable("MVM_BODY_LIBRARY_BUNDLED")!="1")?JsonDocument.Parse(File.ReadAllBytes(localLibrary)):null;
   if(local is not null&&local.RootElement.GetProperty("schema").GetString()!="mvm-body-library-1")throw new InvalidDataException("Body library manifest schema is unsupported.");
   var clipSource=local?.RootElement??m;if(local is null)libraryRoot=root;
   using var library=JsonDocument.Parse(File.ReadAllBytes(Pin(libraryRoot,clipSource.GetProperty("clips_json"))));var lib=library.RootElement;deathMontages=NativeDeathMontage.ReadLibrary(lib);
  var bones=lib.GetProperty("skeleton").GetProperty("bones").EnumerateArray().ToArray();coreNames=bones.Select(x=>x.GetProperty("name").GetString()!).ToArray();
  coreBind=bones.Select(UeTrs).ToArray();coreParents=bones.Select(x=>x.GetProperty("parent").GetInt32()).ToArray();upperBones=coreNames.Select((_,i)=>{for(var b=i;b>=0;b=coreParents[b])if(coreNames[b] is "Spine1" or "MasterWeaponAim")return true;return false;}).ToArray();
  var binary=File.ReadAllBytes(Pin(libraryRoot,clipSource.GetProperty("clips_bin")));
  if(!binary.AsSpan(0,8).SequenceEqual("MVMCLIPS"u8)||BinaryPrimitives.ReadInt32LittleEndian(binary.AsSpan(8))!=1||coreNames.Length!=121)throw new InvalidDataException("Player animation library header is unsupported.");
  clipData=new float[binary.Length/4];Buffer.BlockCopy(binary,0,clipData,0,binary.Length);
  var indexed=new List<Clip>();foreach(var c in lib.GetProperty("clips").EnumerateArray())
  {
   var unsafeBones=c.GetProperty("additiveUnreliableBones").GetString()??new string('0',coreNames.Length);var degenerate=c.GetProperty("degenerateBones").GetString()??new string('0',coreNames.Length);unsafeBones=new string(unsafeBones.Select((x,i)=>x=='1'||degenerate[i]=='1'?'1':'0').ToArray());
   var reference=c.TryGetProperty("refPoseClipIndex",out var referenceValue)&&referenceValue.ValueKind==JsonValueKind.Number?referenceValue.GetInt32():-1;
   var clip=new Clip(c.GetProperty("name").GetString()!,checked((int)c.GetProperty("byteOffset").GetInt64()/4),c.GetProperty("frameCount").GetInt32(),c.GetProperty("sequenceLengthSeconds").GetSingle(),c.GetProperty("keyRateHz").GetSingle(),c.GetProperty("keyedBones").GetString()!,c.GetProperty("isAdditive").GetBoolean(),c.GetProperty("additiveAnimType").GetString()!,reference,c.GetProperty("refFrameIndex").GetInt32(),unsafeBones);clips.Add(clip.Name,clip);indexed.Add(clip);
  }
  clipIndex=indexed.ToArray();
  IdentifyDefaultScaleFaults();
  // Some blendspace parameter labels swap Pitch/Yaw. Decoded weapon-master rotation
  // checks establish N/S as vertical aim across all recovered gun families.
  foreach(var clip in clipIndex)
  {
   var name=clip.Name;if(name.Contains("Alt",StringComparison.Ordinal)||!name.EndsWith("AimN_UB",StringComparison.Ordinal)&&!name.EndsWith("AimS_UB",StringComparison.Ordinal))continue;
   var fields=name.Split('_');var family=fields.Length>4&&fields[3]=="S0"?fields[2]:"";aimClips.TryAdd((family,name.Contains("Crouch",StringComparison.Ordinal),name.EndsWith("AimN_UB",StringComparison.Ordinal)),clip);
  }
  var textureShare=new GltfScene.TextureShare();
  var bundledBodies=m.GetProperty("agents").EnumerateArray().ToArray();
  if(hasBundled&&(bundledBodies.Length!=8||bundledBodies.Select(a=>a.GetProperty("code").GetString()).Distinct(StringComparer.Ordinal).Count()!=8))
   throw new InvalidDataException("The bundled body pack changed.");
  void AddBody(string directory,JsonElement entry)
  {
   var code=entry.GetProperty("code").GetString()!;
   bodyRoots[code]=directory;rigs.Add(code,ReadRig(code,Pin(directory,entry.GetProperty("rig")),Pin(directory,entry.GetProperty("appearance")),Pin(directory,entry.GetProperty("skeleton")),textureShare));
  }
  if(replay.AgentSelection is { } prepared)
  {
   foreach(var row in prepared.Resolve(replay,match.Players,PreparedRigRole.Body,manifestPath,m,manifestSha))AddBody(row.Root,row.Entry);
  }
  else
  {
   var supplemental=ReplayPacks.AgentsForBuild(replay.Build).ToArray();
   void AddSupplemental(bool patchSpecific)
   {
    foreach(var pack in supplemental.Where(pack=>(pack.ReplayBuilds is not null)==patchSpecific))foreach(var a in pack.Players)
    {
     var code=a.GetProperty("code").GetString()!;if(rigs.ContainsKey(code)||!match.Players.Any(p=>p.AgentCodename==code))continue;
     if(replay.StandIns is null)AddBody(pack.Root,a);else TryBody(pack.Root,a);
    }
   }
   bool TryBody(string directory,JsonElement entry)
   {try{AddBody(directory,entry);return true;}catch(Exception error)when(ReplayStandInRig.Unusable(error)){return false;}}
   // An explicit matching patch may override a bundled rig. Unversioned packs only fill missing roster entries.
   AddSupplemental(true);
   foreach(var a in bundledBodies)
   {var code=a.GetProperty("code").GetString()!;if(!rigs.ContainsKey(code))AddBody(root,a);}
   AddSupplemental(false);
   // Agents the preparation named as missing: their look from another game version, or a plain grey body.
   if(replay.StandIns is not null)foreach(var code in match.Players.Select(p=>p.AgentCodename).Distinct(StringComparer.Ordinal).Where(c=>!rigs.ContainsKey(c)).ToArray())
    if(!ReplayPacks.AgentsForOtherBuilds(replay.Build).Any(pack=>pack.Players.Any(a=>a.GetProperty("code").GetString()==code&&TryBody(pack.Root,a))))
    {
     if(rigs.ContainsKey(code))continue;
     var like=rigs.GetValueOrDefault(ReplayStandInRig.Code)??ReplayStandInRig.Shapes(replay.Build,pack=>pack.Players).Where(s=>rigs.ContainsKey(s.Code)||TryBody(s.Root,s.Entry)).Select(s=>rigs[s.Code]).FirstOrDefault()??throw new InvalidDataException(ReplayStandInRig.None);
     if(rigs.ContainsKey(code))continue;
     rigs.Add(code,new(){Code=code,Names=like.Names,Parents=like.Parents,Joints=like.Joints,Core=like.Core,Bind=like.Bind,BindMatrices=like.BindMatrices,InverseBind=like.InverseBind,Modes=like.Modes,Face=like.Face,Twists=like.Twists,TwistOrder=like.TwistOrder,
      Primitives=like.Primitives.Where(p=>!p.Appearance.Blend||p.Appearance.OpaqueAlpha).Select(p=>p with{Appearance=new(ReplayStandInRig.Grey,p.Appearance.DoubleSided,false,false)}).ToArray()});
    }
  }
  if(match.Players.Any(p=>!rigs.ContainsKey(p.AgentCodename)))throw new InvalidDataException("The recorded player roster has no matching body asset: "+string.Join(", ",match.Players.Select(p=>p.AgentCodename).Where(c=>!rigs.ContainsKey(c)).Distinct())+".");
  var weaponRoot=Path.Combine(root,"weapons");
  var weaponManifest=Path.Combine(weaponRoot,"weapons-manifest.json");
  // Without static weapon meshes every weapon comes from the first-person library's rigs below.
  using var weaponIndex=hasBundled||File.Exists(weaponManifest)?JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(weaponManifest,GeneralPovWeapon.ManifestSha256,1<<20)):null;
  if(weaponIndex is not null)foreach(var weaponEntry in weaponIndex.RootElement.GetProperty("weapons").EnumerateArray())
  {
    if(weaponEntry.TryGetProperty("class_path",out var weaponClass)&&weaponClass.GetString() is {Length:>0} classPath&&!weaponClasses.TryAdd(WeaponClassPackage(classPath),Path.GetFileNameWithoutExtension(weaponEntry.GetProperty("file").GetString()!)))throw new InvalidDataException("Native third-person weapon class is ambiguous.");
   var file=Pin(weaponRoot,weaponEntry);var weapon=GltfScene.Load(file,100,Path.GetFileNameWithoutExtension(file),textureShare);var parts=new List<Part>();
   foreach(var model in weapon.Model.Children.OfType<GeometryModel3D>())
   {if(model.Geometry is not MeshGeometry3D geometry||model.Material is null)continue;var v=new float[geometry.Positions.Count*12];for(var i=0;i<geometry.Positions.Count;i++){var p=geometry.Positions[i];var n=geometry.Normals[i];var uv=geometry.TextureCoordinates.Count>i?geometry.TextureCoordinates[i]:default;var k=i*12;v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;v[k+6]=(float)uv.X;v[k+7]=(float)uv.Y;v[k+11]=-1;}parts.Add(new(v,geometry.TriangleIndices.ToArray(),model.Material,model.BackMaterial is not null,weapon.GpuBlendMaterials.Contains(model.Material),weapon.GpuOpaqueAlphaMaterials.Contains(model.Material)));}
   weapons.Add(Path.GetFileNameWithoutExtension(file),parts.ToArray());
   var vertices=parts.SelectMany(p=>Enumerable.Range(0,p.Vertices.Length/12).Select(i=>new NVector3(p.Vertices[i*12],p.Vertices[i*12+1],p.Vertices[i*12+2]))).ToArray();var maxX=vertices.Max(v=>v.X);var tip=vertices.Where(v=>v.X>=maxX-.7f).ToArray();var middle=tip.Aggregate(NVector3.Zero,(a,b)=>a+b)/tip.Length;weaponMuzzles.Add(Path.GetFileNameWithoutExtension(file),new NVector3(middle.X,middle.Z,-middle.Y)*.01f);
  }
  // The first-person library's weapon rigs carry what the static meshes lack: the magazine and the other parts on their sockets,
  // and the weapons the static set does not hold. MVM_TP_STATIC_GUNS=1 = the static meshes alone.
  if(!StaticGunsOnly&&PovRigAnimation.Available)
  {
   var rigs=PovRigAnimation.LoadBundled();foreach(var (classPath,code) in rigs.DefaultWeaponClasses)weaponClasses.TryAdd(WeaponClassPackage(classPath),code);
   foreach(var code in rigs.DefaultWeaponCodes)
   {
    if(code=="Melee"&&weapons.ContainsKey(code)||rigs.ThirdPersonDefault(code) is not { } model||NativeWeaponParts(model) is not {Length:>0} rigged)continue;
    weapons[code]=rigged;var points=rigged.SelectMany(p=>Enumerable.Range(0,p.Vertices.Length/12).Select(i=>new NVector3(p.Vertices[i*12],p.Vertices[i*12+1],p.Vertices[i*12+2]))).ToArray();var far=points.Max(v=>v.X);var end=points.Where(v=>v.X>=far-.7f).ToArray();var centre=end.Aggregate(NVector3.Zero,(a,b)=>a+b)/end.Length;weaponMuzzles[code]=new NVector3(centre.X,centre.Z,-centre.Y)*.01f;
   }
  }
 }
 // The gun's side view as a white picture (kill feed); null for a weapon this app has no model of.
 internal System.Windows.Media.Imaging.BitmapSource? GunOutline(string code)=>weapons.TryGetValue(code,out var parts)?GunSilhouette.Build([..parts.Where(p=>!p.Blend||p.OpaqueAlpha).Select(p=>(p.Vertices,p.Indices))]):null;
 internal static bool StaticGunsOnly=>Environment.GetEnvironmentVariable("MVM_TP_STATIC_GUNS")=="1";
 // The weapon's own third-person clip while it is reloaded or drawn: the magazine leaves with the hand and the new one comes in.
 // Null where the weapon is a carried skin, has no such clip, or the action is over.
 readonly Dictionary<(string Weapon,string State,int Frame),Part[]> actionGuns=new();readonly Queue<(string Weapon,string State,int Frame)> actionGunOrder=new();
 Part[]? ActionGun(AnimationState state,string status)
 {
  if(StaticGunsOnly||status=="native carried cosmetic"||state.IsDead||state.Weapon is "" or "Melee"||!PovRigAnimation.Available||ActionAt(state) is not { } action)return null;
  var name=action.State=="Reload"?"tp_reload":"tp_equip";var seconds=Math.Max(0,(state.TimeMs-action.Start)/1000d);var key=(state.Weapon,name,(int)Math.Round(seconds*60));
  lock(actionGuns)
  {
   if(actionGuns.TryGetValue(key,out var cached))return cached.Length>0?cached:null;
   var parts=PovRigAnimation.LoadBundled().ThirdPersonDefault(state.Weapon,name,seconds) is { } model?NativeWeaponParts(model):[];
   actionGuns[key]=parts;actionGunOrder.Enqueue(key);while(actionGunOrder.Count>ActionGunCacheLimit)actionGuns.Remove(actionGunOrder.Dequeue());return parts.Length>0?parts:null;
  }
 }
 static float[] Floats(JsonElement a)=>a.EnumerateArray().Select(x=>x.GetSingle()).ToArray();
 static NVector3 V(JsonElement a){var f=Floats(a);return new(f[0],f[1],f[2]);}
 static Trs UeTrs(JsonElement b)
 {
  var q=Floats(b.GetProperty("bindRotationUEQuat"));var t=V(b.GetProperty("bindTranslationUECm"));var s=V(b.GetProperty("bindScale"));return new(NQuaternion.Normalize(new(q[0],q[2],q[1],-q[3])),new NVector3(t.X,t.Z,t.Y)*.01f,new(s.X,s.Z,s.Y));
 }
 static Trs NodeTrs(JsonElement b)
 {var q=b.TryGetProperty("rotation",out var r)?Floats(r):[0f,0f,0f,1f];return new(NQuaternion.Normalize(new(q[0],q[1],q[2],q[3])),b.TryGetProperty("translation",out var t)?V(t):NVector3.Zero,b.TryGetProperty("scale",out var s)?V(s):NVector3.One);}
 sealed class Glb:IDisposable
 {
  internal readonly JsonDocument Json;internal readonly byte[] Bytes;readonly int binaryStart;
  internal JsonElement Root=>Json.RootElement;
  internal Glb(string path){Bytes=File.ReadAllBytes(path);if(Bytes.Length<28||!Bytes.AsSpan(0,4).SequenceEqual("glTF"u8))throw new InvalidDataException("Body GLB is invalid.");var n=BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(12));Json=JsonDocument.Parse(Bytes.AsMemory(20,n));binaryStart=28+n;}
  internal float[][] Access(int index)
  {
   var a=Root.GetProperty("accessors")[index];var view=Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];var type=a.GetProperty("componentType").GetInt32();var size=type switch{5121=>1,5123=>2,5125 or 5126=>4,_=>throw new InvalidDataException("Unsupported body accessor type.")};
   var width=a.GetProperty("type").GetString() switch{"SCALAR"=>1,"VEC2"=>2,"VEC3"=>3,"VEC4"=>4,"MAT4"=>16,_=>throw new InvalidDataException("Unsupported body accessor width.")};var count=a.GetProperty("count").GetInt32();var offset=binaryStart+(view.TryGetProperty("byteOffset",out var o)?o.GetInt32():0)+(a.TryGetProperty("byteOffset",out var ao)?ao.GetInt32():0);var stride=view.TryGetProperty("byteStride",out var bs)?bs.GetInt32():width*size;var normalized=a.TryGetProperty("normalized",out var norm)&&norm.GetBoolean();var result=new float[count][];
   for(var i=0;i<count;i++){var row=result[i]=new float[width];for(var j=0;j<width;j++){var at=offset+i*stride+j*size;row[j]=type switch{5121=>Bytes[at]/(normalized?255f:1f),5123=>BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan(at))/(normalized?65535f:1f),5125=>BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(at)),_=>BitConverter.ToSingle(Bytes,at)};}}return result;
  }
  public void Dispose()=>Json.Dispose();
 }
 Rig ReadRig(string code,string file,string appearanceFile,string skeletonFile,GltfScene.TextureShare share)
 {
  using var raw=new Glb(file);using var baked=new Glb(appearanceFile);var doc=raw.Root;var nodes=doc.GetProperty("nodes").EnumerateArray().ToArray();var names=nodes.Select(n=>n.TryGetProperty("name",out var name)?name.GetString()!:"").ToArray();var parents=Enumerable.Repeat(-1,nodes.Length).ToArray();
  for(var i=0;i<nodes.Length;i++)if(nodes[i].TryGetProperty("children",out var children))foreach(var c in children.EnumerateArray())parents[c.GetInt32()]=i;
  var joints=doc.GetProperty("skins")[0].GetProperty("joints").EnumerateArray().Select(x=>x.GetInt32()).ToArray();var bind=nodes.Select(NodeTrs).ToArray();var ib=raw.Access(doc.GetProperty("skins")[0].GetProperty("inverseBindMatrices").GetInt32()).Select(x=>new Matrix4x4(x[0],x[1],x[2],x[3],x[4],x[5],x[6],x[7],x[8],x[9],x[10],x[11],x[12],x[13],x[14],x[15])).ToArray();
  using var sk=JsonDocument.Parse(File.ReadAllBytes(skeletonFile));var sn=sk.RootElement.GetProperty("Bones").EnumerateArray().Select(x=>x.GetProperty("Name").GetString()!).ToArray();var sm=sk.RootElement.GetProperty("BoneTranslationRetargeting").EnumerateArray().Select(x=>x.GetString()!).ToArray();var modes=names.Select(n=>{var i=Array.IndexOf(sn,n);return i>=0?sm[i]:"Animation";}).ToArray();
  var appearance=GltfScene.Load(appearanceFile,100,code,share);CharacterMaterials.Register(appearance,appearanceFile);var models=appearance.Model.Children.OfType<GeometryModel3D>().ToArray();var bakedPrims=baked.Root.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray().ToArray();if(models.Length!=bakedPrims.Length)throw new InvalidDataException("Body appearance primitive mapping changed: "+code);
  var map=new Dictionary<string,Appearance>(StringComparer.Ordinal);for(var i=0;i<models.Length;i++){var mat=models[i].Material!;var name=baked.Root.GetProperty("materials")[bakedPrims[i].GetProperty("material").GetInt32()].GetProperty("name").GetString()!;map[name]=new(mat,models[i].BackMaterial is not null,appearance.GpuBlendMaterials.Contains(mat),appearance.GpuOpaqueAlphaMaterials.Contains(mat));}
  NVector3[] Vec(float[][] values)=>values.Select(v=>new NVector3(v[0],v[1],v.Length>2?v[2]:0)).ToArray();var primitives=new List<Primitive>();
  foreach(var p in doc.GetProperty("meshes")[0].GetProperty("primitives").EnumerateArray())
  {
   var material=doc.GetProperty("materials")[p.GetProperty("material").GetInt32()].GetProperty("name").GetString()!;if(!map.TryGetValue(material,out var app))continue;// cooked disabled cloth section (Thorne) is absent from the appearance
   var a=p.GetProperty("attributes");var positions=Vec(raw.Access(a.GetProperty("POSITION").GetInt32()));var normals=Vec(raw.Access(a.GetProperty("NORMAL").GetInt32()));var uv=Vec(raw.Access(a.GetProperty("TEXCOORD_0").GetInt32()));var j=raw.Access(a.GetProperty("JOINTS_0").GetInt32()).SelectMany(v=>v.Select(x=>(int)x)).ToArray();var w=raw.Access(a.GetProperty("WEIGHTS_0").GetInt32()).SelectMany(v=>v).ToArray();var indices=raw.Access(p.GetProperty("indices").GetInt32()).Select(v=>(int)v[0]).ToArray();
   if(positions.Length*4!=j.Length||j.Any(x=>x<0||x>=joints.Length)||positions.Length!=normals.Length)throw new InvalidDataException("Body skin weights are invalid: "+code);primitives.Add(new(positions,normals,uv,j,w,indices,app));
  }
  var face=new bool[nodes.Length];var head=Array.IndexOf(names,"Head");for(var i=0;i<nodes.Length;i++){var at=parents[i];while(at>=0){if(at==head){face[i]=true;break;}at=parents[at];}}
  var (twists,twistOrder)=BuildTwists(names,parents,bind);
  return new(){Code=code,Names=names,Parents=parents,Joints=joints,Core=names.Select(n=>Array.IndexOf(coreNames,n)).ToArray(),Bind=bind,BindMatrices=bind.Select(t=>t.Matrix).ToArray(),InverseBind=ib,Modes=modes,Face=face,Primitives=primitives.ToArray(),Twists=twists,TwistOrder=twistOrder};
 }
 void IdentifyDefaultScaleFaults()
 {
  // Same ACL default-scale artifact signature as the independently checked 1P sampler:
  // only an ALL-frame constant 2x-reference track is corrected. Varying scale is retained.
  foreach(var c in clipIndex.Where(x=>x.Additive&&x.Reference>=0))
  {
   var reference=clipIndex[c.Reference];var faults=new bool[coreNames.Length];
   for(var bone=0;bone<faults.Length;bone++)
   {
    var at=reference.Offset+(Math.Clamp(c.ReferenceFrame,0,reference.Frames-1)*coreNames.Length+bone)*10;var exact=true;
    for(var frame=0;frame<c.Frames&&exact;frame++){var k=c.Offset+(frame*coreNames.Length+bone)*10;for(var axis=7;axis<10;axis++)if(Math.Abs(clipData[at+axis])<1e-6||Math.Abs(clipData[k+axis]-2*clipData[at+axis])>2e-5){exact=false;break;}}faults[bone]=exact;
   }
   if(faults.Any(x=>x))defaultScaleFaults.Add(c.Name,faults);
  }
 }
 Trs Sample(Clip c,int bone,float seconds,bool loop=true)
 {
  var t=c.Length>0?(loop?Math.Max(0,seconds)%c.Length:Math.Clamp(seconds,0,c.Length)):0;var at=Math.Clamp(t*c.Rate,0,c.Frames-1);var a=(int)at;var b=Math.Min(a+1,c.Frames-1);var alpha=at-a;
  Trs Read(int frame){var k=c.Offset+(frame*121+bone)*10;var q=NQuaternion.Normalize(new(clipData[k],clipData[k+2],clipData[k+1],-clipData[k+3]));var scale=new NVector3(clipData[k+7],clipData[k+9],clipData[k+8]);if(defaultScaleFaults.TryGetValue(c.Name,out var faults)&&faults[bone])scale*=.5f;return new(q,new NVector3(clipData[k+4],clipData[k+6],clipData[k+5])*.01f,scale);}
  var x=Read(a);var y=Read(b);return new(NQuaternion.Normalize(NQuaternion.Slerp(x.Rotation,y.Rotation,alpha)),NVector3.Lerp(x.Translation,y.Translation,alpha),NVector3.Lerp(x.Scale,y.Scale,alpha));
 }
 static NVector3 Native(NVector3 v,float scale)=>new(v.X*scale,-v.Z*scale,v.Y*scale);
 static void Write(float[] output,int i,NVector3 p,NVector3 n,NVector3 uv){var k=i*12;output[k]=p.X;output[k+1]=p.Y;output[k+2]=p.Z;output[k+3]=n.X;output[k+4]=n.Y;output[k+5]=n.Z;output[k+6]=uv.X;output[k+7]=uv.Y;output[k+11]=-1;}
 static Trs Mix(Trs a,Trs b,float w)=>new(NQuaternion.Normalize(NQuaternion.Slerp(a.Rotation,b.Rotation,w)),NVector3.Lerp(a.Translation,b.Translation,w),NVector3.Lerp(a.Scale,b.Scale,w));
 // A weapon plays its own third-person clips when the body library holds them. A library without a weapon's clips falls back
 // to a similar weapon's hold (the Odin to the Ares, the Outlaw to the Marshal): an inferred stand-in, not native animation.
 // The Frenzy, Stinger, Bucky and Judge likewise fall back to the Ghost, Spectre and Phantom holds.
 string Family(string weapon){var own=weapon switch{"DMR"=>"Dmr","DoubleSniper"=>"Doublesniper",_=>weapon};return clips.ContainsKey($"TP_Core_{own}_S0_IdlePose_UB")?own:weapon switch{"Compact"=>"BasePistol","HMG"=>"LMG","DoubleSniper"=>"Leversniper","AutoPistol"=>"Luger","Vector"=>"MP5","PumpShotgun" or "AutoShotgun"=>"Carbine",_=>own};}
 Clip? FireClip(string weapon)
 {
  var prefix=$"TP_Core_{Family(weapon)}_S0_";
  // Cooked FXC_BattleRifle_Fire binds 3P_Animation to the AK FireAdd montage.
  return weapon=="BattleRifle"?clips.GetValueOrDefault("TP_Core_AK_S0_FireAdd"):clips.GetValueOrDefault(prefix+"FireAdd_UB")??clips.GetValueOrDefault(prefix+"FireAdd")??clips.GetValueOrDefault(prefix+"Fire_UB");
 }
 (ShotEvents.Shot Shot,float Seconds,float Weight)[] FireLayers(AnimationState state,Clip fire)
 {
  if(state.Actor is { } actor)return AuthoredFireLayers(state,actor,fire);
  var lower=Math.Max(state.Motion.SegmentStartMs,match.EquipmentStartAt(state.Player,state.TimeMs));var current=weaponStates?.At(state.Player,state.TimeMs);var layers=new List<(ShotEvents.Shot Shot,float Seconds,float Weight)>();
  foreach(var shot in shots.ForPlayer(state.Player))
  {
   if(shot.TimeMs>state.TimeMs)break;if(shot.TimeMs<lower||state.TimeMs-shot.TimeMs>=fire.Length*1000||GeneralPovWeapon.EquipmentCode(shot.Weapon)!=state.Weapon||!match.IsAlive(state.Player,shot.TimeMs)||current is not null&&shot.WeaponGuid!=current.WeaponGuid)continue;
   var weight=(float)BodyMotion.FireImpulseWeight(state.TimeMs-shot.TimeMs,fire.Length);if(weight>0)layers.Add((shot,(state.TimeMs-shot.TimeMs)/1000f,weight));
  }
  var total=layers.Sum(x=>x.Weight);if(total>1)for(var i=0;i<layers.Count;i++){var layer=layers[i];layers[i]=(layer.Shot,layer.Seconds,layer.Weight/total);}return layers.ToArray();
 }
 internal (string Clip,int Count,double TotalWeight,long[] ShotTimes) FireLayersForChecks(int player,long time)
 {if(AnimationAt(player,time) is not {IsDead:false} state||FireClip(state.Weapon) is not { } fire)return("",0,0,[]);var layers=FireLayers(state,fire);return(fire.Name,layers.Length,layers.Sum(x=>(double)x.Weight),layers.Select(x=>x.Shot.TimeMs).ToArray());}
 sealed record WeaponAction(string State,Clip Clip,long Start,long End);
 WeaponAction? ActionAt(AnimationState state)
 {
  if(state.Actor is { } actor)return AuthoredAction(state,actor);
  if(state.IsDead||weaponStates?.At(state.Player,state.TimeMs) is not { } observed)return null;string? action=null;long start=0,end=0;
  if(observed.Reload is { } reload){action="Reload";start=reload.StartMs;end=reload.EndMsExclusive;}
  else if(observed.MainState is {Name:"ReadyingState" or "EquipState"} main){action="Equip";start=main.StartMs;end=main.EndMsExclusive;}
  if(action is null||start<state.Motion.SegmentStartMs)return null;var family=state.Weapon=="Compact"?"Compact":Family(state.Weapon);var clip=clips.GetValueOrDefault($"TP_Core_{family}_S0_{action}_UB");return clip is null?null:new(action,clip,start,end);
 }
 static float ActionWeight(WeaponAction action,long time)=>(float)(BodyMotion.Smooth(0,60,time-action.Start)*(1-BodyMotion.Smooth(Math.Max(action.Start,action.End-90),action.End,time)));
 internal (string State,string Clip,long StartMs,long EndMsExclusive,double Weight) WeaponActionForChecks(int player,long time)
 {if(AnimationAt(player,time) is not { } state||ActionAt(state) is not { } action)return("","",0,0,0);return(action.State,action.Clip.Name,action.Start,action.End,ActionWeight(action,time));}
 bool Valid(Clip c,int bone)=>c.Keyed[bone]=='1'&&c.Unsafe[bone]!='1';
 Trs[] ClipPose(Clip c,float seconds,bool loop=true)
 {var result=(Trs[])coreBind.Clone();for(var i=0;i<result.Length;i++)if(Valid(c,i))result[i]=Sample(c,i,seconds,loop);return result;}
 Matrix4x4[] Rotations(Trs[] pose)
 {var global=new Matrix4x4[pose.Length];for(var i=0;i<global.Length;i++){var local=Matrix4x4.CreateFromQuaternion(pose[i].Rotation);global[i]=coreParents[i]<0?local:local*global[coreParents[i]];}return global;}
 void Replace(Trs[] pose,Clip? clip,float seconds,float weight,bool upper,bool loop=true)
 {if(clip is null||weight<=0)return;for(var i=0;i<pose.Length;i++)if(upperBones[i]==upper&&Valid(clip,i))pose[i]=Mix(pose[i],Sample(clip,i,seconds,loop),weight);}
 sealed record AdditiveReference(Trs[] Pose,Matrix4x4[] Inverse);
 Dictionary<Clip,AdditiveReference>? additiveReferences;
 AdditiveReference ReferenceFor(Clip clip)
 {
  // Reference frames and the corrected source tracks are immutable after loading.
  // Keep their sampled pose and exact inverse matrices, rather than decoding and
  // inverting the same 121 bones for every additive layer of every playback frame.
  var cache=additiveReferences;
  if(cache is null){Interlocked.CompareExchange(ref additiveReferences,new(ReferenceEqualityComparer.Instance),null);cache=additiveReferences!;}
  lock(cache)
  {
   if(cache.TryGetValue(clip,out var found))return found;
   var reference=clipIndex[clip.Reference];var seconds=reference.Rate>0?clip.ReferenceFrame/reference.Rate:0;var basis=ClipPose(reference,seconds,false);
   var rotations=clip.AdditiveType=="AAT_RotationOffsetMeshSpace"?Rotations(basis):basis.Select(p=>Matrix4x4.CreateFromQuaternion(p.Rotation)).ToArray();
   var inverse=new Matrix4x4[rotations.Length];for(var i=0;i<inverse.Length;i++)Matrix4x4.Invert(rotations[i],out inverse[i]);
   var result=new AdditiveReference(basis,inverse);cache.Add(clip,result);return result;
  }
 }
 void Add(Trs[] pose,Clip? clip,float seconds,float weight,bool loop=true)
 {
  if(clip is null||!clip.Additive||clip.Reference<0||weight<=0)return;
  var reference=ReferenceFor(clip);var basis=reference.Pose;var target=(Trs[])basis.Clone();
  for(var i=0;i<target.Length;i++)if(Valid(clip,i))target[i]=Sample(clip,i,seconds,loop);
  var mesh=clip.AdditiveType=="AAT_RotationOffsetMeshSpace";var original=mesh?Rotations(pose):null;var targetMesh=mesh?Rotations(target):null;var global=mesh?new Matrix4x4[pose.Length]:null;
  // The converter stores reference-accumulated absolute additives. Recovering the delta
  // against that exact reference (including mesh-space parent rotations) is inferred.
  for(var i=0;i<pose.Length;i++)
  {
   var current=pose[i];if(upperBones[i]&&Valid(clip,i))
   {
    var b=mesh?targetMesh![i]:Matrix4x4.CreateFromQuaternion(target[i].Rotation);var inverse=reference.Inverse[i];
    var wanted=(mesh?original![i]:Matrix4x4.CreateFromQuaternion(current.Rotation))*inverse*b;
    if(mesh)
    {
     var blended=NQuaternion.Slerp(NQuaternion.CreateFromRotationMatrix(original![i]),NQuaternion.CreateFromRotationMatrix(wanted),weight);wanted=Matrix4x4.CreateFromQuaternion(NQuaternion.Normalize(blended));
     if(coreParents[i]>=0){Matrix4x4.Invert(global![coreParents[i]],out var parentInverse);wanted*=parentInverse;}
    }
    var scale=new NVector3(basis[i].Scale.X!=0?target[i].Scale.X/basis[i].Scale.X:1,basis[i].Scale.Y!=0?target[i].Scale.Y/basis[i].Scale.Y:1,basis[i].Scale.Z!=0?target[i].Scale.Z/basis[i].Scale.Z:1);
    var changed=new Trs(NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(wanted)),current.Translation+target[i].Translation-basis[i].Translation,current.Scale*scale);pose[i]=Mix(current,changed,weight);if(mesh)pose[i]=pose[i] with{Rotation=changed.Rotation};
   }
   if(mesh){var local=Matrix4x4.CreateFromQuaternion(pose[i].Rotation);global![i]=coreParents[i]<0?local:local*global[coreParents[i]];}
  }
 }
 static readonly string[] directions=["N","NE","E","SE","S","SW","W","NW"];
 (string A,string B,float Weight) Direction(double degrees)
 {var value=(degrees%360+360)%360/45;var index=(int)Math.Floor(value);return(directions[index],directions[(index+1)%8],(float)(value-index));}
 void Directional(Trs[] pose,string stem,string suffix,double direction,double cycles,float weight,bool additive)
 {
  if(weight<=0)return;var (a,b,alpha)=Direction(direction);Clip? Find(string d)=>clips.GetValueOrDefault(stem+d+suffix)??(stem=="TP_Core_CrouchWalkAdd"&&d=="E"?clips.GetValueOrDefault("TP_Core_CrouchWalkE_UB"):null);
  var ca=Find(a);var cb=Find(b);if(ca is null&&cb is null)return;ca??=cb;cb??=ca;var left=(Trs[])pose.Clone();var right=(Trs[])pose.Clone();
  if(additive){Add(left,ca,(float)cycles*ca!.Length,weight);Add(right,cb,(float)cycles*cb!.Length,weight);}else{Replace(left,ca,(float)cycles*ca!.Length,weight,false);Replace(right,cb,(float)cycles*cb!.Length,weight,false);}
  for(var i=0;i<pose.Length;i++)pose[i]=Mix(left[i],right[i],alpha);
 }
 internal AnimationState? AnimationAt(int player,long time)
 {
  if(time<0||time>match.DurationMs)return null;
  if(match.Sample(player,time) is {Alive:true} alive)return new(player,time,alive,GeneralPovWeapon.EquipmentCode(match.EquipmentAt(player,time))??"",motion.At(player,time,alive),false,0,0,"",1);
  // A corpse is anchored to the last supported alive sample; continued dead rows are not motion.
  var death=deaths[player].LastOrDefault(k=>k.TimeMs<=time);if(death is null)return null;var age=time-death.TimeMs;if(age>=DeathLifetimeMs||match.RoundAt(time)?.Number!=match.RoundAt(death.TimeMs)?.Number||match.AliveIntervals(player).Any(a=>a.Start>death.TimeMs&&a.Start<=time))return null;
  var at=death.TimeMs-1;if(match.Sample(player,at) is not {Alive:true} sample)return null;
   var selection=DeathClip(death,sample);var nativePhase=selection.Montage?.At((time-selection.StartMs)/1000d);var name=nativePhase?.Sequence??selection.Clip;var evidence=selection.Evidence;var poseAge=age;var motionSample=sample;
  // A recorded corpse relocation (AgentKitStates.CorpseReturn) moves the corpse root and replaces its death clip and phase.
   if(AgentKitStates.CorpseReturn(player,time,death.TimeMs) is { } moved&&clips.ContainsKey(moved.Clip)){sample=sample with{NativeRootCm=moved.NativeRootCm,ViewYawDeg=moved.YawDeg};name=moved.Clip;poseAge=moved.PoseAgeMs;nativePhase=null;evidence="recorded corpse-return relocation and native final pose; native physics unavailable";}
   return new(player,at,sample,GeneralPovWeapon.EquipmentCode(match.EquipmentAt(player,at))??"",motion.At(player,at,motionSample),true,death.TimeMs,poseAge,name,(float)Math.Clamp((DeathLifetimeMs-age)/(double)DeathFadeMs,0,1)){NativeDeathPhase=nativePhase,DeathEvidence=evidence,DeathMontagePath=selection.Montage?.ObjectPath??nativeDeaths.AtDeath(player,death.TimeMs)?.MontageObjectPath,CorpseOffset=sample.NativeRootCm==motionSample.NativeRootCm?CorpseOffsetAt(player,death.TimeMs,age,clips[name].Length):default};
 }
 // Presentation only (CorpseContact): solved once per death from the body's final pose, then eased in over the fall.
 readonly Dictionary<(int,long),Vector3D> corpseOffsets=[];bool solvingCorpse;
 Vector3D CorpseOffsetAt(int player,long deathMs,long age,double clipSeconds)
 {
  if(solvingCorpse||!CorpseContact.Enabled||WorldRays.Current is not { } rays)return default;
  Vector3D target;lock(corpseOffsets)
  {
   if(!corpseOffsets.TryGetValue((player,deathMs),out target))
   {
    solvingCorpse=true;try{target=SolveCorpse(rays,player,deathMs);}finally{solvingCorpse=false;}corpseOffsets[(player,deathMs)]=target;
   }
  }
  return target*BodyMotion.Smooth(0,Math.Clamp(clipSeconds*1000,300,1400),age);
 }
 Vector3D SolveCorpse(WorldRays rays,int player,long deathMs)
 {
  foreach(var after in new long[]{3000,1800,1000,500,150})
  {
   if(AnimationAt(player,deathMs+after) is not {IsDead:true} state||state.DeathTimeMs!=deathMs||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig))continue;
   return CorpseTarget(rays,rig,state);
  }
  return default;
 }
  (string Clip,NativeDeathMontage? Montage,string Evidence,long StartMs) DeathClip(MatchKill death,PlayerSample victim)
 {
   var native=nativeDeaths.AtDeath(death.Victim,death.TimeMs);
   if(native is {MontageGuid:>0,MontageObjectPath:{ } path}&&deathMontages.TryGetValue(path,out var montage)&&montage.Segments.All(s=>clips.ContainsKey(s.Sequence)))return(montage.Segments[0].Sequence,montage,"recorded native montage / "+montage.BlendEvidence+"; "+montage.At(0).TailPolicy,native.FatalRpcTimeMs);
   if(native is null&&NativeVfxScene.RecordedDeathAnimation(death.Victim,death.TimeMs) is { } recorded&&clips.ContainsKey(recorded))return(recorded,null,"recorded native VFX montage name / inferred 110 ms blend; held tail without native physics",death.TimeMs);
  var side="Front";if(death.Killer>=0&&match.Sample(death.Killer,death.TimeMs-1) is {Alive:true} killer)
  {var v=killer.NativeRootCm-victim.NativeRootCm;var radians=victim.ViewYawDeg*Math.PI/180;var forward=v.X*Math.Cos(radians)-v.Y*Math.Sin(radians);var right=-v.X*Math.Sin(radians)-v.Y*Math.Cos(radians);side=Math.Abs(forward)>=Math.Abs(right)?forward>=0?"Front":"Back":right>=0?"Right":"Left";}
   var name=$"TP_Core_Death_{(death.Headshot?"Head":"Body")}_{side}_SM";return(clips.ContainsKey(name)?name:"TP_Core_Death_BodyN_Small",null,native is null?"inferred fallback: no recorded native death montage":"inferred fallback: recorded montage unavailable "+(native.MontageObjectPath??"GUID "+native.MontageGuid),death.TimeMs);
 }
 Trs[] AlivePose(AnimationState state,bool fireEnabled=true)
 {
  var pose=ClipPose(clips["TP_Core_IdlePose"],0);var family=Family(state.Weapon);var prefix=$"TP_Core_{family}_S0_";var seconds=(float)(state.TimeMs-state.Motion.SegmentStartMs)/1000;var crouch=(float)state.Motion.CrouchWeight;
  var move=(float)BodyMotion.Smooth(12,65,state.Motion.SpeedCmPerSecond);var run=(float)BodyMotion.Smooth(255,440,state.Motion.SpeedCmPerSecond);var cycle=state.Motion.GaitCycles;
  Replace(pose,clips.GetValueOrDefault("TP_Core_Idle_LB"),seconds,1,false);Replace(pose,clips.GetValueOrDefault("TP_Core_CrouchIdle_LB"),seconds,crouch,false);
  var standing=(Trs[])pose.Clone();Directional(standing,"TP_Core_Walk","_LB",state.Motion.DirectionDegrees,cycle,move,false);var running=(Trs[])pose.Clone();Directional(running,"TP_Core_Run","_LB",state.Motion.DirectionDegrees,cycle,move,false);
  for(var i=0;i<pose.Length;i++)pose[i]=Mix(standing[i],running[i],run);Directional(pose,"TP_Core_CrouchWalk","_LB",state.Motion.DirectionDegrees,cycle,crouch*move,false);
  // Raw mode 3 is only a UE-base falling candidate. Require observed root-height motion
  // and a continuous source segment; stairs with walking mode never select these clips.
  var air=state.Motion.AirKind;var airAge=state.TimeMs-state.Motion.AirStartMs;var airWeight=(float)BodyMotion.Smooth(0,50,airAge);
  if(air is "Jump" or "Falling")
  {var jumping=(Trs[])pose.Clone();var falling=(Trs[])pose.Clone();Replace(jumping,clips.GetValueOrDefault(crouch>.5?"TP_Core_Crouch_Jump_LB":"TP_Core_Jump_LB"),airAge/1000f,airWeight,false,false);Replace(falling,clips.GetValueOrDefault(crouch>.5?"TP_Core_CrouchFalling_LB":"TP_Core_Falling_LB"),airAge/1000f,airWeight,false,false);var rise=(float)BodyMotion.Smooth(-60,60,state.Motion.VerticalCmPerSecond);for(var i=0;i<pose.Length;i++)pose[i]=Mix(falling[i],jumping[i],rise);}
  if(air=="Landing")Replace(pose,clips.GetValueOrDefault("TP_Core_JumpLand_LB"),(state.TimeMs-state.Motion.LandStartMs)/1000f,(float)(BodyMotion.Smooth(0,35,state.TimeMs-state.Motion.LandStartMs)*(1-BodyMotion.Smooth(520,667,state.TimeMs-state.Motion.LandStartMs))),false,false);
  Replace(pose,clips.GetValueOrDefault(prefix+"IdlePose_UB")??clips.GetValueOrDefault("TP_Core_IdlePose_UB"),seconds,1,true);
  Replace(pose,clips.GetValueOrDefault(prefix+"Crouch_UB")??clips.GetValueOrDefault(prefix+"CrouchPose_UB")??clips.GetValueOrDefault(prefix+"CrouchIdlePose")??clips.GetValueOrDefault("TP_Core_CrouchPose_UB"),seconds,crouch,true);
  // Aiming down sights: the weapon's raised hold and its own aim offsets take over by the Ads weight, an authored actor's own or a
  // recorded player's from its recorded zoom state (RecordedAds).
  var ads=state.Actor is { } staged?(float)staged.Ads:RecordedAds(state);if(ads>0){Replace(pose,clips.GetValueOrDefault(prefix+"AltIdlePose_UB"),seconds,ads*(1-crouch),true);Replace(pose,clips.GetValueOrDefault(prefix+"AltCrouchPose_UB"),seconds,ads*crouch,true);}
  Add(pose,clips.GetValueOrDefault("TP_Core_Idle_UB"),seconds,1-move);
  var grounded=air is "Jump" or "Falling"?1-airWeight:1;Directional(pose,"TP_Core_WalkAdd","_UB",state.Motion.DirectionDegrees,cycle,move*(1-run)*(1-crouch)*grounded,true);Directional(pose,"TP_Core_RunAdd","_UB",state.Motion.DirectionDegrees,cycle,move*run*(1-crouch)*grounded,true);Directional(pose,"TP_Core_CrouchWalkAdd","_UB",state.Motion.DirectionDegrees,cycle,move*crouch*grounded,true);
  if(air is "Jump" or "Falling")Add(pose,clips.GetValueOrDefault(state.Weapon=="Melee"?"TP_Core_Melee_S0_Jump_UB":crouch>.5?"TP_Core_Crouch_JumpAdd_UB":"TP_Core_JumpAdd_UB"),airAge/1000f,airWeight,false);
  if(air=="Landing")Add(pose,clips.GetValueOrDefault(crouch>.5?"TP_Core_Crouch_JumpLandAdd":"TP_Core_JumpLandAdd_UB"),(state.TimeMs-state.Motion.LandStartMs)/1000f,(float)(BodyMotion.Smooth(0,35,state.TimeMs-state.Motion.LandStartMs)*(1-BodyMotion.Smooth(520,667,state.TimeMs-state.Motion.LandStartMs))),false);
  var action=ActionAt(state);var actionWeight=action is null?0:ActionWeight(action,state.TimeMs);if(action is not null)Replace(pose,action.Clip,(state.TimeMs-action.Start)/1000f,actionWeight,true,false);
  if(state.Actor is { } performer&&AuthoredPlay(state,performer) is { } play)ApplyPreset(pose,play,1-move);
  if(state.Actor is null&&state.Weapon.Length==0&&HeldPoseSelector?.Invoke(state.Player,state.TimeMs) is {Count:>0} held)foreach(var layer in held)if(clips.GetValueOrDefault(layer.Clip) is { } laid)
  {if(laid.Additive)Add(pose,laid,(float)layer.Seconds,(float)layer.Weight,layer.Loop);else Replace(pose,laid,(float)layer.Seconds,(float)layer.Weight,layer.Upper,layer.Loop);}
  var pitch=Math.Clamp(state.Sample.ViewPitchDeg,-89,89);aimClips.TryGetValue((family,false,pitch>=0),out var aim);aim??=aimClips.GetValueOrDefault(("",false,pitch>=0));var crouchAim=aimClips.GetValueOrDefault((family,true,pitch>=0))??aim;
  if(ads>0&&clips.GetValueOrDefault(prefix+(pitch>=0?"AltAimN_UB":"AltAimS_UB")) is { } sighted)
  {
   var sightedCrouch=clips.GetValueOrDefault(prefix+(pitch>=0?"AltCrouchAimN_UB":"AltCrouchAimS_UB"))??sighted;var tilt=(float)Math.Abs(pitch)/89;
   Add(pose,aim,0,tilt*(1-crouch)*(1-ads));Add(pose,sighted,0,tilt*(1-crouch)*ads);Add(pose,crouchAim,0,tilt*crouch*(1-ads));Add(pose,sightedCrouch,0,tilt*crouch*ads);
  }
  else{Add(pose,aim,0,(float)Math.Abs(pitch)/89*(1-crouch));Add(pose,crouchAim,0,(float)Math.Abs(pitch)/89*crouch);}
  if(fireEnabled&&((ads>.5f?clips.GetValueOrDefault(prefix+"FireZoomed_UB"):null)??FireClip(state.Weapon)) is { } fire)foreach(var layer in FireLayers(state,fire))Add(pose,fire,layer.Seconds,layer.Weight*(1-actionWeight),false);
  return pose;
 }
 Trs[] CorePose(AnimationState state,bool fireEnabled=true)
 {
   var pose=AlivePose(state,!state.IsDead&&fireEnabled);if(state.IsDead&&state.NativeDeathPhase?.SegmentStarted!=false)
   {var death=clips[state.DeathClip];var target=ClipPose(death,(float)state.DeathSequenceSeconds,false);var weight=(float)state.DeathBlendWeight;for(var i=0;i<pose.Length;i++)if(Valid(death,i))pose[i]=Mix(pose[i],target[i],weight);}
  pose[0]=pose[0] with{Translation=coreBind[0].Translation};pose[1]=pose[1] with{Translation=coreBind[1].Translation};return pose;
 }
 internal float[] CorePoseForChecks(int player,long time,bool fireEnabled=true,double? pitch=null)
 {if(AnimationAt(player,time) is not { } state)return [];if(pitch is { } angle)state=state with{Sample=state.Sample with{ViewPitchDeg=angle}};return CorePose(state,fireEnabled).SelectMany(x=>new[]{x.Rotation.X,x.Rotation.Y,x.Rotation.Z,x.Rotation.W,x.Translation.X,x.Translation.Y,x.Translation.Z,x.Scale.X,x.Scale.Y,x.Scale.Z}).ToArray();}
 internal double PitchVerticalForChecks(int player,long time,double pitch,string bone="R_WeaponMaster")
 {
  if(AnimationAt(player,time) is not {IsDead:false} state)return double.NaN;var index=Array.IndexOf(coreNames,bone);if(index<0)throw new ArgumentOutOfRangeException(nameof(bone));var neutral=state with{Sample=state.Sample with{ViewPitchDeg=0}};var aimed=state with{Sample=state.Sample with{ViewPitchDeg=pitch}};var basis=Rotations(CorePose(neutral,false))[index];var target=Rotations(CorePose(aimed,false))[index];Matrix4x4.Invert(basis,out var inverse);return NVector3.TransformNormal(NVector3.UnitX,inverse*target).Y;
 }
 internal double JointScaleForChecks(int player,long time,string bone)
 {
  if(AnimationAt(player,time) is not { } state)return double.NaN;var index=Array.IndexOf(coreNames,bone);if(index<0)throw new ArgumentOutOfRangeException(nameof(bone));var pose=CorePose(state);var global=new Matrix4x4[pose.Length];for(var i=0;i<pose.Length;i++)global[i]=coreParents[i]<0?pose[i].Matrix:pose[i].Matrix*global[coreParents[i]];var m=global[index];return Math.Max(NVector3.TransformNormal(NVector3.UnitX,m).Length(),Math.Max(NVector3.TransformNormal(NVector3.UnitY,m).Length(),NVector3.TransformNormal(NVector3.UnitZ,m).Length()));
 }
 internal static Point3D PresentationRoot(AnimationState state)
 {var root=state.Sample.NativeRootCm;return new(root.X+state.CorpseOffset.X,root.Y+state.CorpseOffset.Y,root.Z-RecordedSecondActor.CapsuleHalfHeightCm+CrouchCapsuleReductionCm*state.Motion.CapsuleWeight+state.CorpseOffset.Z);}
 // The forward-most recovered gun vertices approximate its barrel tip; the socket and
 // world root are the same ones used by the visible third-person gun.
 internal Point3D? MuzzleAt(int guid,long time)
 {
  var player=match.IndexOfGuid(guid);if(player<0||AnimationAt(player,time) is not {IsDead:false} state||!weaponMuzzles.TryGetValue(state.Weapon,out var tip))return null;
  if(cosmetics?.At(player,time)?.AssetTuple is { } tuple&&PovRigAnimation.Available&&PovRigAnimation.LoadBundled().ThirdPersonCosmetic(PresentationBindings.ShownKey(tuple)) is { } nativeModel&&GeneralPovWeapon.MuzzleFor(nativeModel,state.Weapon is "Luger" or "Carbine" or "MP5") is { } sourceTip)
   tip=new NVector3((float)sourceTip.X,(float)sourceTip.Z,(float)-sourceTip.Y)*.01f;
  var rig=rigs[match.Players[player].AgentCodename];var socket=HeldWeaponSocket(rig,state,GlobalsAt(rig,state));var local=Native(NVector3.Transform(tip,socket),100);var radians=-state.Sample.ViewYawDeg*Math.PI/180;var c=Math.Cos(radians);var s=Math.Sin(radians);var root=state.Sample.NativeRootCm;
  return new(root.X+c*local.X-s*local.Y,root.Y+s*local.X+c*local.Y,PresentationRoot(state).Z+local.Z);
 }
  string PoseKey(AnimationState state){if(state.Actor is { } actor)return $"actor:{actor.Signature}:{state.TimeMs}:{(state.IsDead?state.DeathClip+":"+Math.Min(state.DeathAgeMs,(long)Math.Ceiling(clips[state.DeathClip].Length*1000)):"")}";var poseAge=state.IsDead?Math.Min(state.DeathAgeMs,(long)Math.Ceiling(clips[state.DeathClip].Length*1000)):0;return $"{state.Player}:{state.TimeMs}:{state.DeathTimeMs}:{poseAge}:{state.DeathClip}:{state.NativeDeathPhase?.SequenceSeconds:R}:{state.DeathBlendWeight:R}:tp{ThirdPersonAbilityAnimations.Enabled}{(ThirdPersonAdsOff?":hip":"")}";}
 // Native death clips split their fall between Skeleton travel and counter-motion in the
 // pelvis. Stripping only Skeleton makes a front fall travel backwards and plants the
 // limbs in mid-air. Keep the recorded death anchor, then add the clip's relative travel.
 // This is authored presentation motion, not recorded ragdoll physics or map collision.
 // Forced corpse-return clips already have an authoritative relocation and stay in place.
 NVector3 DeathRootMotion(AnimationState state)
 {
   if(!state.IsDead||state.NativeDeathPhase?.SegmentStarted==false||!(state.NativeDeathPhase?.ApplyRootMotion??(state.DeathClip.StartsWith("TP_Core_Death_",StringComparison.Ordinal)&&(state.DeathClip.EndsWith("_SM",StringComparison.Ordinal)||state.DeathClip.EndsWith("_LG",StringComparison.Ordinal)))))return NVector3.Zero;
  var clip=clips[state.DeathClip];if(!Valid(clip,0))return NVector3.Zero;
   return(Sample(clip,0,(float)state.DeathSequenceSeconds,false).Translation-Sample(clip,0,(float)(state.NativeDeathPhase?.SequenceStartSeconds??0),false).Translation)*(float)state.DeathBlendWeight;
 }
 // Bone global transforms (glTF metres, Y up) of the posed body rig, as skinned by Pose().
 Matrix4x4[] Globals(Rig rig,AnimationState state)
 {
  var corePose=CorePose(state);var deathTravel=DeathRootMotion(state);var local=new Matrix4x4[rig.Names.Length];var global=new Matrix4x4[local.Length];var visited=new bool[local.Length];
  for(var i=0;i<local.Length;i++)
  {
   var core=rig.Core[i];var bind=rig.Bind[i];if(core<0||rig.Face[i]){local[i]=bind.Matrix;continue;}
   var t=corePose[core];
   if(rig.Modes[i]=="Skeleton")t=t with{Translation=bind.Translation};
   // Preserve each agent's neutral face. Jett's recovered AnimationRelative presentation also preserves her authored proportions.
   if(rig.Code=="Wushu"){var reference=coreBind[core];var r=Matrix4x4.CreateFromQuaternion(bind.Rotation)*Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(reference.Rotation))*Matrix4x4.CreateFromQuaternion(t.Rotation);t=new(NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(r)),t.Translation+bind.Translation-reference.Translation,t.Scale*bind.Scale/reference.Scale);}
   if(rig.Names[i] is "Skeleton" or "Root")t=t with{Translation=bind.Translation+(rig.Names[i]=="Skeleton"?deathTravel:NVector3.Zero)};local[i]=t.Matrix;
  }
  // Apply actual native TP channels after Core-to-agent adaptation, once, before
  // skinning and attachment sockets share the same global bone matrices. Missing
  // native body assets keep the established gait and held-Ghost registration.
  (double Pitch,double Direction) AbilityVariant(long time)
  {
   if(match.Sample(state.Player,time) is not {Alive:true} sample)return(double.NaN,double.NaN);
   var observed=motion.At(state.Player,time,sample);var direction=observed.SpeedCmPerSecond>=12?observed.DirectionDegrees:double.NaN;
   // Dash FXC can precede its first movement packet. Use a short, continuous
   // recorded displacement for that event's direction, without inventing travel.
   if(!double.IsFinite(direction))
   {
    var pawn=match.HasPawnBoundaries(state.Player)?match.RecordedPawnAt(state.Player,time):null;
    foreach(var delay in new[]{100,160,50})
    {
     var laterTime=time+delay;if(pawn is{ } owner&&!owner.Contains(laterTime))continue;
     if(match.Sample(state.Player,laterTime) is not {Alive:true} later)continue;var laterMotion=motion.At(state.Player,laterTime,later);if(laterMotion.SegmentStartMs!=observed.SegmentStartMs)continue;
     var dx=later.NativeRootCm.X-sample.NativeRootCm.X;var dy=later.NativeRootCm.Y-sample.NativeRootCm.Y;var distance=Math.Sqrt(dx*dx+dy*dy);if(distance<5||distance>1000)continue;
     direction=BodyMotion.Direction(dx,dy,sample.ViewYawDeg);break;
    }
   }
   return(sample.ViewPitchDeg,direction);
  }
  // A native montage is chosen at its recorded play edge. Re-selecting a pitch
  // or dash montage every frame would switch clips without another native play.
  var equipped=state.Actor is null&&AbilityData.Available?AbilityData.LoadBundled().EquippedAt(state.Player,state.TimeMs):null;
  IReadOnlyList<RecordedAbilityEffects.Effect>? abilityEffects=null;
  if(rig.Code==HavenChamber.Agent&&weaponStates is not null&&state.Actor is null)
  {
   // A recorded card/ability equip takes precedence over a gun-state fallback,
   // matching the held-model provider's inventory selection.
   equipped??=HavenChamber.GunEquipment(match,weaponStates,state.Player,state.TimeMs);
   // Chamber's fire RPCs are separate from EffectManager. The adapter joins the
   // recorded owner/actor/fire-mode to the native gun CDO's effect identity; it
   // supplies shot starts only, without manufacturing a cast or stop edge.
   abilityEffects=chamberBodyEffects.Get(_=>(RecordedAbilityEffects.Available?RecordedAbilityEffects.LoadBundled().Effects:[]).Concat(HavenChamber.GunEffects().Select(e=>new RecordedAbilityEffects.Effect(e.PlayMs,e.CharacterGuid,match.IndexOfGuid(e.CharacterGuid),e.Continuous?"play":"oneshot",null,e.Fxc,"recorded_gunfire_with_native_CDO_binding",e.StopMs,null,null,null,null){OwnerPawn=e.OwnerPawn})).OrderBy(e=>e.TimeMs).ToArray());
  }
  var held=equipped is null?null:new ThirdPersonAbilityAnimations.Held(equipped.ClassName,equipped.StartMs);
  var ability=state.Actor is not null?new ThirdPersonAbilityAnimations.Result(false,false,[],"authored actor: no ability animation"):ThirdPersonAbilityAnimations.Apply(state.Player,rig.Code,state.TimeMs,state.Sample.ViewPitchDeg,state.Motion.SpeedCmPerSecond>=12?state.Motion.DirectionDegrees:double.NaN,rig.Names,rig.Parents,rig.BindMatrices,rig.Modes,local,state.IsDead,AbilityVariant,new(state.Motion.SpeedCmPerSecond,state.Motion.CrouchWeight,state.Motion.GaitCycles),held,abilityEffects);
  Matrix4x4 World(int i){if(visited[i])return global[i];visited[i]=true;return global[i]=rig.Parents[i]<0?local[i]:local[i]*World(rig.Parents[i]);}
  for(var i=0;i<local.Length;i++)World(i);
  // Native TP_Core_AnimGraph_v2 enables hand-target IK for Luger. Montage Alpha is
  // not recorded, so keep reload/equip and non-held/death poses on their source clips.
  var handAction=HeldWeaponAction(state);
  // The hold as the weapon's own third-person clips author it (HoldRelationFor): the gun keeps its place in the right hand and the
  // support hand is solved to its target on the gun, as every gun's class asks (LeftHandIKEnabled). During a reload or equip the
  // support hand instead follows the action clip's own hand, kept in the gun's frame, so it meets the magazine the gun's clip
  // moves. MVM_TP_NATIVE_HOLD_OFF=1 = the earlier first-person grip relation.
  if(!ability.Arms&&NativeHold(state)&&HoldRelationFor(state.Weapon) is { } hold&&Array.IndexOf(rig.Names,"R_Hand") is >=0 and var grip)
  {
   var gunFrame=hold.GunInRightHand*global[grip];var relation=hold.LeftInGun;
   if(ActionAt(state) is { } doing&&ActionWeight(doing,state.TimeMs) is >0 and var busy&&ActionLeftInGun(doing,(state.TimeMs-doing.Start)/1000f) is { } moving)relation=BlendFrames(relation,moving,busy);
   RecordedHandIk.ApplyLeft(rig.Names,rig.Parents,global,relation*gunFrame,4);
  }
  else if(!ability.Arms&&RecordedHandIk.Eligible(state.Weapon,state.IsDead,state.HideEquippable,handAction))RecordedHandIk.Apply(rig.Names,rig.Parents,global);
  // The support hand of every other held gun. The gun follows the right hand's first-person grip (HeldWeaponSocket) while the body clip
  // put the left hand wherever its generic pose had it, so on some agents (Hush with a Vandal) the hand cut through the handguard. It is
  // moved along the gun toward its place in the same first-person grip. Equip and reload keep their clips. MVM_TP_LEFT_HAND_OFF=1 = the clip's hand.
  else if(!ability.Arms&&!handAction&&!RecordedHandIk.LeftOnGunOff&&HeldGripSocket(rig,state,global) is { } gunSocket
   &&CachedHeldGrip(heldLeftHandRegistrations,rig.Code,state.Weapon,()=>PovRigAnimation.LoadBundled().HeldLeftHandInGun(rig.Code,state.Weapon)) is { } leftInGun)
  {
   // The hand slides along the gun's length (the axis to its muzzle) to where the first-person support hand sits, clear of the
   // magazine the body clip leaves it in on a rifle. Its height on the gun and its turn stay the clip's: the first-person hand hangs
   // lower and is turned for the camera, which reads wrong from outside.
   var lh=Array.IndexOf(rig.Names,"L_Hand");
   if(lh>=0&&weaponMuzzles.TryGetValue(state.Weapon,out var tip)&&Matrix4x4.Invert(gunSocket,out var toGun))
   {
    var axis=MathF.Abs(tip.X)>=MathF.Abs(tip.Y)&&MathF.Abs(tip.X)>=MathF.Abs(tip.Z)?NVector3.UnitX:MathF.Abs(tip.Y)>=MathF.Abs(tip.Z)?NVector3.UnitY:NVector3.UnitZ;
    var clip=NVector3.Transform(global[lh].Translation,toGun);var target=global[lh];target.Translation=NVector3.Transform(clip+axis*NVector3.Dot(leftInGun.Translation-clip,axis),gunSocket);
    RecordedHandIk.ApplyLeft(rig.Names,rig.Parents,global,target);
   }
  }
  ApplyTwists(rig,local,global);
  return global;
 }
 readonly Dictionary<string,Matrix4x4[]> boneGlobals=new(StringComparer.Ordinal);readonly Queue<string> boneGlobalOrder=new();
 // Attachments and body skinning share the same exact-time skeleton. Asking for a muzzle
 // or an ability bone must not skin every body vertex just to read one socket.
 Matrix4x4[] GlobalsAt(Rig rig,AnimationState state)
 {
  lock(boneGlobals){var key=rig.Code+":"+PoseKey(state);if(boneGlobals.TryGetValue(key,out var found))return found;var global=Globals(rig,state);boneGlobals[key]=global;boneGlobalOrder.Enqueue(key);while(boneGlobalOrder.Count>64)boneGlobals.Remove(boneGlobalOrder.Dequeue());return global;}
 }
 // A body bone's world frame in native space (cm), exactly as the visible body is drawn: the posed rig bone through Native(), turned
 // by the recorded view yaw and placed at the presentation root (as MuzzleAt). X/Y/Z are the bone's glTF axes in native space (glTF
 // bone-local = UE bone-local (X, Z, Y) / 100). Null when the player has no drawn body then (corpses included while drawn).
 internal IReadOnlyList<string> BoneNames(int player)=>player>=0&&player<match.Players.Count&&rigs.TryGetValue(match.Players[player].AgentCodename,out var rig)?Array.AsReadOnly(rig.Names):Array.Empty<string>();
 internal (Point3D Origin,Vector3D X,Vector3D Y,Vector3D Z)? BoneFrameAt(int player,long time,string bone)
 {
  if(player<0||player>=match.Players.Count||AnimationAt(player,time) is not { } state||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig))return null;var index=Array.IndexOf(rig.Names,bone);if(index<0)return null;
  var global=GlobalsAt(rig,state);
  var root=PresentationRoot(state);return BoneWorldFrame(global[index],root,root.Z,state.Sample.ViewYawDeg);
 }
 internal static (Point3D Origin,Vector3D X,Vector3D Y,Vector3D Z) BoneWorldFrame(Matrix4x4 g,Point3D root,double z,double viewYaw)
 {
  var radians=-viewYaw*Math.PI/180;var c=Math.Cos(radians);var s=Math.Sin(radians);
  Vector3D Turn(NVector3 v)=>new(c*v.X-s*v.Y,s*v.X+c*v.Y,v.Z);var o=Native(NVector3.Transform(NVector3.Zero,g),100);
  return(new(root.X+c*o.X-s*o.Y,root.Y+s*o.X+c*o.Y,z+o.Z),Turn(Native(NVector3.TransformNormal(NVector3.UnitX,g),1)),Turn(Native(NVector3.TransformNormal(NVector3.UnitY,g),1)),Turn(Native(NVector3.TransformNormal(NVector3.UnitZ,g),1)));
 }
 // A living player's drawn bone as a UE-space frame (rows: the bone's UE X, Y, Z axes, then its origin in cm): BoneFrameAt through the
 // glTF/UE bone-local swap (X, Z, Y) and the native->UE Y flip. Effect containers name bones case-insensitively (FXC "root" = Root); the
 // pose is Core-graph locomotion with available native TP ability overlays; unsupported
 // source clips keep the existing locomotion. Null without a living body.
 internal Matrix3D? BoneFrameUe(int player,long time,string bone)
 {
  if(player<0||player>=match.Players.Count||AnimationAt(player,time) is not {IsDead:false}||!rigs.TryGetValue(match.Players[player].AgentCodename,out var rig)||rig.Names.FirstOrDefault(n=>n.Equals(bone,StringComparison.OrdinalIgnoreCase)) is not { } name||BoneFrameAt(player,time,name) is not { } f)return null;
  static Vector3D U(Vector3D v){if(v.LengthSquared>1e-12)v.Normalize();return new(v.X,-v.Y,v.Z);}var x=U(f.X);var y=U(f.Z);var z=U(f.Y);
  return new Matrix3D(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,f.Origin.X,-f.Origin.Y,f.Origin.Z,1);
 }
 // Linear-blend skinning of one primitive. Large primitives skin in parallel vertex ranges: each vertex is computed exactly as the serial
 // loop computes it and written only to its own slots, so the result is bit-identical (MVM_SKIN_SERIAL=1 = the single-thread loop).
 static readonly bool skinSerial=Environment.GetEnvironmentVariable("MVM_SKIN_SERIAL")=="1";
 static void SkinPrimitive(Primitive p,Matrix4x4[] skin,float[] v)
 {
  void Range(int start,int end)
  {
   for(var i=start;i<end;i++){var point=NVector3.Zero;var normal=NVector3.Zero;for(var j=0;j<4;j++){var at=i*4+j;var w=p.Weights[at];if(w<=0)continue;var matrix=skin[p.Joints[at]];point+=NVector3.Transform(p.Positions[i],matrix)*w;normal+=NVector3.TransformNormal(p.Normals[i],matrix)*w;}normal=normal.LengthSquared()>1e-12f?NVector3.Normalize(normal):NVector3.UnitY;Write(v,i,Native(point,100),Native(normal,1),p.Uv[i]);}
  }
  const int Chunk=2048;var n=p.Positions.Length;
  if(skinSerial||n<Chunk*2){Range(0,n);return;}
  Parallel.For(0,(n+Chunk-1)/Chunk,c=>Range(c*Chunk,Math.Min(n,(c+1)*Chunk)));
 }
 (Part[] Parts,Matrix4x4 Socket) Pose(Rig rig,AnimationState state)
 {
  var key=PoseKey(state);
  lock(rig.Cache)
  {
   if(rig.Cache.TryGetValue(key,out var cached))return cached;
   var measureClock=FreecamMeasure.Active?System.Diagnostics.Stopwatch.StartNew():null;var global=GlobalsAt(rig,state);if(measureClock is not null){FreecamMeasure.PoseMisses++;FreecamMeasure.GlobalsMs+=measureClock.Elapsed.TotalMilliseconds;}
   var slotKey=(state.Actor is null?"":"actor",state.Player);
   if(!rig.Rings.TryGetValue(slotKey,out var ring))rig.Rings[slotKey]=ring=new();
   var slotIndex=ring.Next;ring.Next=(slotIndex+1)%PoseRing.Size;
   if(ring.Keys[slotIndex] is { } evicted)rig.Cache.Remove(evicted);
   var skin=ring.Skin??=new Matrix4x4[rig.Joints.Length];for(var i=0;i<skin.Length;i++)skin[i]=rig.InverseBind[i]*global[rig.Joints[i]];
   var primBuffers=ring.Buffers[slotIndex]??=new float[rig.Primitives.Length][];
   var parts=new Part[rig.Primitives.Length];
   for(var i=0;i<rig.Primitives.Length;i++)
   {
    var p=rig.Primitives[i];
    var v=primBuffers[i]??=new float[p.Positions.Length*12];
    SkinPrimitive(p,skin,v);
    parts[i]=new(v,p.Indices,p.Appearance.Material,p.Appearance.DoubleSided,p.Appearance.Blend,p.Appearance.OpaqueAlpha);
   }
   var socket=HeldWeaponSocket(rig,state,global);
   cached=(parts,socket);rig.Cache[key]=cached;ring.Keys[slotIndex]=key;
   return cached;
  }
 }
 readonly Dictionary<(string Agent,string Weapon),Matrix4x4?> heldGunRegistrations=new();
 internal static Matrix4x4? CachedHeldGrip(Dictionary<(string Agent,string Weapon),Matrix4x4?> cache,string agent,string weapon,Func<Matrix4x4?> load)
 {
  var key=(agent,weapon);if(cache.TryGetValue(key,out var existing))return existing;
  var value=load();cache.Add(key,value);return value;
 }
 bool HeldWeaponAction(AnimationState state)
 {
  if(state.Actor is not null)return ActionAt(state) is not null;
  var recorded=weaponStates?.At(state.Player,state.TimeMs);return recorded?.Reload is not null||recorded?.MainState is {Name:"ReadyingState" or "EquipState"};
 }
 readonly Dictionary<(string Agent,string Weapon),Matrix4x4?> heldLeftHandRegistrations=new();
 Matrix4x4 HeldWeaponSocket(Rig rig,AnimationState state,Matrix4x4[] global)
 {
  if(state.Weapon=="Melee"&&WeaponFor(state).Parts is {} held&&mountedWeapons.TryGetValue(held,out var mount)&&
     mount.PrimaryBone is {} bone&&Array.IndexOf(rig.Names,bone) is >=0 and var index)return mount.PrimaryOffset*global[index];
  return HeldGripSocket(rig,state,global)??WeaponSocket(rig,state.Weapon,global);
 }
 // The gun's frame from the right hand's first-person grip, or null where the generic skeleton socket is used instead.
 // A gun's place in the hands, measured in its own third-person hold clip on the shared skeleton: the gun's frame (the skeleton's
 // WeaponPoint socket on R_WeaponMaster, where the game attaches it) against the right hand, and the support hand as the clip
 // poses it (L_Hand) against the gun. They are carried on the posed right hand because the weapon bones keep the shared
 // skeleton's proportions while each agent's arms keep its own, and the layers added over the hold (aim, gait, recoil) move those
 // bones apart. The clips also key L_Weapon_HandOffset, but its meaning is not known: as the hand's target it puts the hand on the
 // Vandal's magazine and inside the Operator's stock (seen in close-up frames), so it is only used with MVM_TP_HOLD_OFFSET_BONE=1.
 sealed record HoldRelation(Matrix4x4 GunInRightHand,Matrix4x4 LeftInGun);
 readonly Dictionary<string,HoldRelation?> holdRelations=new(StringComparer.Ordinal);
 static readonly Matrix4x4 SocketTurn=Matrix4x4.CreateFromQuaternion(new NQuaternion(.5f,.5f,-.5f,-.5f));
 Matrix4x4[] CoreGlobals(Trs[] pose){var g=new Matrix4x4[pose.Length];for(var i=0;i<g.Length;i++)g[i]=coreParents[i]<0?pose[i].Matrix:pose[i].Matrix*g[coreParents[i]];return g;}
 HoldRelation? HoldRelationFor(string weapon)
 {
  lock(holdRelations)
  {
   if(holdRelations.TryGetValue(weapon,out var found))return found;HoldRelation? result=null;
   var hand=Array.IndexOf(coreNames,"R_Hand");var master=Array.IndexOf(coreNames,"R_WeaponMaster");var left=Array.IndexOf(coreNames,HoldOffsetBone?"L_Weapon_HandOffset":"L_Hand");
   if(hand>=0&&master>=0&&left>=0&&clips.GetValueOrDefault($"TP_Core_{Family(weapon)}_S0_IdlePose_UB") is { } clip&&Valid(clip,master)&&Valid(clip,left)&&Valid(clip,hand))
   {
    var pose=ClipPose(clips["TP_Core_IdlePose"],0);Replace(pose,clip,0,1,true);var g=CoreGlobals(pose);var gun=SocketTurn*g[master];
    if(Matrix4x4.Invert(g[hand],out var inverseHand)&&Matrix4x4.Invert(gun,out var inverseGun))result=new(gun*inverseHand,g[left]*inverseGun);
   }
   holdRelations[weapon]=result;return result;
  }
 }
 // The support hand against the gun at `seconds` into a reload or equip clip, on the shared skeleton.
 Matrix4x4? ActionLeftInGun(WeaponAction action,float seconds)
 {
  var master=Array.IndexOf(coreNames,"R_WeaponMaster");var left=Array.IndexOf(coreNames,"L_Hand");if(master<0||left<0||!Valid(action.Clip,master)||!Valid(action.Clip,left))return null;
  var pose=ClipPose(clips["TP_Core_IdlePose"],0);Replace(pose,action.Clip,seconds,1,true,false);var g=CoreGlobals(pose);return Matrix4x4.Invert(SocketTurn*g[master],out var inverseGun)?g[left]*inverseGun:null;
 }
 static Matrix4x4 BlendFrames(Matrix4x4 a,Matrix4x4 b,float weight)
 {
  if(!Matrix4x4.Decompose(a,out _,out var fromTurn,out var fromPlace)||!Matrix4x4.Decompose(b,out _,out var toTurn,out var toPlace))return weight<.5f?a:b;
  var blended=Matrix4x4.CreateFromQuaternion(NQuaternion.Slerp(fromTurn,toTurn,weight));blended.Translation=NVector3.Lerp(fromPlace,toPlace,weight);return blended;
 }
 internal static bool HoldOffsetBone=>Environment.GetEnvironmentVariable("MVM_TP_HOLD_OFFSET_BONE")=="1";
 internal static bool NativeHoldOff=>Environment.GetEnvironmentVariable("MVM_TP_NATIVE_HOLD_OFF")=="1";
 static bool NativeHold(AnimationState state)=>!NativeHoldOff&&state.Weapon is not ("" or "Melee")&&!state.IsDead&&!state.HideEquippable;
 Matrix4x4? HeldGripSocket(Rig rig,AnimationState state,Matrix4x4[] global)
 {
  if(NativeHold(state)&&HoldRelationFor(state.Weapon) is { } hold&&Array.IndexOf(rig.Names,"R_Hand") is >=0 and var grip)return hold.GunInRightHand*global[grip];
  var action=HeldWeaponAction(state);
  if(!RecordedWeaponAttachment.Eligible(state.Weapon,state.IsDead,state.HideEquippable,action)||WeaponFor(state).Status=="native carried cosmetic")return null;
  // The Odin's own third-person hold carries it at the hip with the wrist turned under the grip, where the first-person grip relation
  // points the gun at the floor. With those clips the gun follows the skeleton's weapon socket, which the clips animate.
  if(state.Weapon=="HMG"&&Family("HMG")=="HMG")return null;
  var hand=Array.IndexOf(rig.Names,"R_Hand");if(hand<0||!PovRigAnimation.Available)return null;
  // The generic Core_Skeleton socket is not an owning-agent grip reference. Match
  // the native default gun's neutral relation to its corresponding agent's wrist.
  // The native animated primary hand also anchors equip/reload so their state
  // edges cannot pop between registrations. Death/cosmetic sockets
  // retain their existing native/presentation path. Raster, trace and muzzle share it.
  var reference=CachedHeldGrip(heldGunRegistrations,rig.Code,state.Weapon,()=>PovRigAnimation.LoadBundled().HeldGunInRightHand(rig.Code,state.Weapon));
  return RecordedWeaponAttachment.TrySocket(state.Weapon,state.IsDead,state.HideEquippable,action,reference,global[hand],out var attached)?attached:null;
 }
 static Matrix4x4 WeaponSocket(Rig rig,string weapon,Matrix4x4[] global)
 {
  var socketIndex=Array.IndexOf(rig.Names,weapon=="Melee"?"R_WeaponPoint":"R_WeaponMaster");if(socketIndex<0)socketIndex=Array.IndexOf(rig.Names,"R_WeaponPoint");
  // Recovered Core_Skeleton WeaponPoint socket: R_WeaponMaster, UE Pitch 90 / Roll -90, zero translation.
  return(weapon=="Melee"?Matrix4x4.Identity:Matrix4x4.CreateFromQuaternion(new NQuaternion(.5f,.5f,-.5f,-.5f)))*(socketIndex>=0?global[socketIndex]:Matrix4x4.Identity);
 }
 // Playback stalled 200-500 ms each time a carried weapon skin first appeared: its native model loaded and converted on the UI thread
 // (measured 50-180 ms) before its materials were built. This converts up to PrewarmWeaponLimit recorded carried cosmetics on a worker
 // thread while free physical RAM stays above MinPrewarmFreeRamBytes; WeaponParts then takes the ready parts. MVM_PREWARM_OFF=1 = on demand only.
 internal const int PrewarmWeaponLimit=16;
 const ulong MinPrewarmFreeRamBytes=3UL<<30;
 readonly System.Collections.Concurrent.ConcurrentDictionary<string,Part[]> prewarmedWeapons=new(StringComparer.Ordinal);
 readonly Queue<string> prewarmedOrder=new();readonly object prewarmGate=new();
 static bool LowAvailableMemory()
 {
  try{if(HostMemory.Read() is { } mem)return mem.Available<MinPrewarmFreeRamBytes;}
  catch(Exception error)when(error is DllNotFoundException or EntryPointNotFoundException){}
  var info=GC.GetGCMemoryInfo();
  return info.TotalAvailableMemoryBytes>0&&info.TotalAvailableMemoryBytes-info.MemoryLoadBytes<(long)MinPrewarmFreeRamBytes;
 }
 // `busy` pauses the worker between models while the user plays or flies: a load holds the native rig library's lock, which the UI
 // thread also takes while posing players.
 internal Task PrewarmWeaponCosmeticsAsync(CancellationToken token,Func<bool> busy)
 {
  if(cosmetics is not { } data||!PovRigAnimation.Available||Environment.GetEnvironmentVariable("MVM_PREWARM_OFF")=="1"||LowAvailableMemory())return Task.CompletedTask;
  return Task.Run(()=>
  {
   var library=PovRigAnimation.LoadBundled();
   foreach(var key in data.TuplesByFirstUse().Select(PresentationBindings.ShownKey).Distinct(StringComparer.Ordinal))
   {
    while(busy()&&!token.IsCancellationRequested)Thread.Sleep(100);
    if(token.IsCancellationRequested||LowAvailableMemory()||prewarmedWeapons.Count>=PrewarmWeaponLimit)return;
    if(prewarmedWeapons.ContainsKey(key))continue;
    try
    {
     if(library.ThirdPersonCosmetic(key) is { } model&&NativeWeaponParts(model) is {} parts&&HasGeometry(parts))
     {
      PreparedPictures.ReadAhead(parts.SelectMany(p=>PreparedPictures.For(p.Material)),token,busy);
      lock(prewarmGate)
      {
       if(prewarmedWeapons.TryAdd(key,parts))
       {
        prewarmedOrder.Enqueue(key);
        while(prewarmedOrder.Count>PrewarmWeaponLimit)prewarmedWeapons.TryRemove(prewarmedOrder.Dequeue(),out _);
       }
      }
     }
    }
    catch(Exception error)when(error is InvalidDataException or IOException or InvalidOperationException or NotSupportedException){}// the on-demand path loads and reports it
   }
  },token);
 }
 internal IEnumerable<Part> PrewarmedWeaponParts()=>prewarmedWeapons.Values.SelectMany(p=>p);
 internal int PrewarmedWeaponCount=>prewarmedWeapons.Count;
 sealed record BodyWeaponPiece(string Bone,Part[] Parts);
 sealed record MountedWeapon(string? PrimaryBone,Matrix4x4 PrimaryOffset,BodyWeaponPiece[] Pieces);
 static readonly ConditionalWeakTable<Part[],MountedWeapon> mountedWeapons=new();
 static bool HasGeometry(Part[] parts)=>parts.Length>0||mountedWeapons.TryGetValue(parts,out var mount)&&mount.Pieces.Length>0;
 // A pose of a gun shares its triangle list with every other pose (PovRigAnimation.Skin), so the plain copy of it is shared too and the renderer uploads it once.
 static readonly ConditionalWeakTable<System.Windows.Media.Int32Collection,int[]> sharedIndices=new();
 static int[] IndicesOf(MeshGeometry3D geometry)=>geometry.TriangleIndices is { } list&&list.IsFrozen?sharedIndices.GetValue(list,l=>l.ToArray()):geometry.TriangleIndices.ToArray();
 static Part[] NativeWeaponParts(Model3D root)
 {
  var parts=new List<Part>();
  void Visit(Model3D node,IReadOnlyList<Transform3D> outer)
  {
   var transforms=new List<Transform3D>{node.Transform};transforms.AddRange(outer);if(node is Model3DGroup group){foreach(var child in group.Children)Visit(child,transforms);return;}if(node is not GeometryModel3D model||model.Geometry is not MeshGeometry3D geometry||model.Material is null)return;
   var positions=geometry.Positions;var normals=geometry.Normals;var coordinates=geometry.TextureCoordinates;var matrices=transforms.Select(t=>t.Value).Where(m=>!m.IsIdentity).ToArray();
   var vertices=new float[positions.Count*12];var finite=true;for(var i=0;i<positions.Count;i++)
   {
    var point=positions[i];var normal=normals.Count>i?normals[i]:new Vector3D(0,0,1);foreach(var matrix in matrices){point=matrix.Transform(point);normal=matrix.Transform(normal);}if(normal.LengthSquared>1e-12)normal.Normalize();var uv=coordinates.Count>i?coordinates[i]:default;var at=i*12;
    vertices[at]=(float)point.X;vertices[at+1]=(float)point.Y;vertices[at+2]=(float)point.Z;vertices[at+3]=(float)normal.X;vertices[at+4]=(float)normal.Y;vertices[at+5]=(float)normal.Z;vertices[at+6]=(float)uv.X;vertices[at+7]=(float)uv.Y;vertices[at+11]=-1;
   }
   foreach(var v in vertices)finite&=float.IsFinite(v);if(!finite)throw new InvalidDataException("Native third-person cosmetic has nonfinite vertices.");
   SourceMeleeMaterials.TryGet(model.Material,out var melee);
   parts.Add(new(vertices,IndicesOf(geometry),model.Material,model.BackMaterial is not null,melee?.Blend==true,melee is {Blend:false,MaskClip:0}));
  }
  Visit(root,[]);
  var result=parts.ToArray();
  if(PovRigAnimation.BodyMountsOf(root) is {} mounts)
  {
   if(result.Length==0)result=new Part[parts.Count]; // An arm-only model still needs its own cache identity.
   var pieces=mounts.Pieces.Select(p=>new BodyWeaponPiece(p.Bone,NativeWeaponParts(p.Model))).ToArray();
   mountedWeapons.Add(result,new(mounts.PrimaryBone,mounts.PrimaryOffset,pieces));
  }
  if(result.Length>0&&PovRigAnimation.BuddySocketOf(root) is {} hook)buddySockets.AddOrUpdate(result,hook);
  return result;
 }
 // The buddy a gun wears in the recording, in the gun's own space. Empty where it wears none, or it was not prepared on this PC.
 static readonly ConditionalWeakTable<Part[],PovRigAnimation.BuddySocket> buddySockets=new();readonly ConditionalWeakTable<Part[],Dictionary<string,Part[]>> buddiesWorn=new();
 Part[] BuddyOn(Part[] gun,string? buddy)
 {
  if(buddy is null||!buddySockets.TryGetValue(gun,out var socket)||PreparedCosmetics.FindBuddy(buddy) is null)return [];
  lock(buddiesWorn)
  {
   var worn=buddiesWorn.GetOrCreateValue(gun);if(!worn.TryGetValue(buddy,out var parts))worn[buddy]=parts=PovRigAnimation.LoadBundled().ThirdPersonBuddy(buddy,socket) is { } model?NativeWeaponParts(model):[];return parts;
  }
 }
 internal Part[] WithBuddy(int weaponGuid,long time,Part[] gun)=>cosmetics?.CharmAt(weaponGuid,time) is { } worn&&BuddyOn(gun,PreparedCosmetics.BuddyKey(worn.Charm,worn.Level)) is {Length:>0} buddy?[..gun,..buddy]:gun;
 int AddHeldMeshes(List<Part> output,Rig rig,AnimationState state,Matrix4x4 socket,Part[] weapon,bool drawBodyMounts)
 {
  var start=output.Count;
  foreach(var part in weapon)output.Add(Held(part,socket));
  if(drawBodyMounts&&mountedWeapons.TryGetValue(weapon,out var mount)&&mount.Pieces.Length>0)
   AddBodyPieces(output,mount,rig.Names,GlobalsAt(rig,state));
  return output.Count-start;
 }
 void AddBodyPieces(List<Part> output,MountedWeapon mount,string[] names,Matrix4x4[] bones)
 {
  foreach(var piece in mount.Pieces)
   if(Array.IndexOf(names,piece.Bone) is >=0 and var index)
    foreach(var part in piece.Parts)output.Add(Held(part,bones[index]));
 }
 IReadOnlyList<CineSkinOverride>? authoredSkins;
 (Part[]? Parts,string? Key,string Status) WeaponFor(AnimationState state)
 {
   if(state.Actor is { } actor)return WeaponParts(state.Weapon,actor.Skin,"authored actor: default weapon");
   // An authored skin without a native third-person model keeps the recorded look. Dropped weapons use WeaponPartsFor and stay recorded.
   if(CinematicSkins.Resolve(authoredSkins,state.Player,state.Weapon) is { } authored){var native=WeaponParts(state.Weapon,authored,"");if(native.Status=="native carried cosmetic")return native;}
   var binding=cosmetics?.At(state.Player,state.TimeMs);return WeaponParts(state.Weapon,binding?.AssetTuple is { } tuple?PresentationBindings.ShownKey(tuple):null,binding is null?"default fallback: no recorded cosmetic binding":"default fallback: recorded appearance tuple unresolved");
  }
  static string WeaponClassPackage(string classPath){var dot=classPath.IndexOf('.',StringComparison.Ordinal);var package=dot>=0?classPath[..dot]:classPath;return package.EndsWith("_C",StringComparison.Ordinal)?package[..^2]:package;}
  internal (Part[]? Parts,string? Key,string Status) WeaponPartsFor(string equipmentClassPath,string? cosmeticKey)
  {
   // The gun of a recorded class: from the libraries' lists, or from the class name where a library made on this PC does not list it.
   var package=WeaponClassPackage(equipmentClassPath);if(!weaponClasses.TryGetValue(package,out var code))code=GeneralPovWeapon.EquipmentCode(package[(package.LastIndexOf('/')+1)..]);
   if(code is null)return(null,cosmeticKey,"no verified native third-person weapon class");return WeaponParts(code,cosmetics?.Tuple(cosmeticKey) is { } tuple?PresentationBindings.ShownKey(tuple):cosmeticKey,"default fallback: no recorded cosmetic tuple");
  }
  (Part[]? Parts,string? Key,string Status) WeaponParts(string code,string? key,string missingBinding)
  {
   if(code.Length==0)return(null,null,"no supported recorded weapon class");weapons.TryGetValue(code,out var fallback);// a skin is drawn also where the plain gun was not prepared
  if(key is not null)
  {
   if(cosmeticWeapons.TryGetValue(key,out var cached))return(cached,key,"native carried cosmetic");
   if(prewarmedWeapons.TryGetValue(key,out var warm)){cosmeticWeapons.Add(key,warm);cosmeticOrder.Enqueue(key);while(cosmeticWeapons.Count>CosmeticCacheLimit)cosmeticWeapons.Remove(cosmeticOrder.Dequeue());return(warm,key,"native carried cosmetic");}
   var loadClock=FreecamMeasure.Active?System.Diagnostics.Stopwatch.StartNew():null;
   if(PovRigAnimation.Available&&PovRigAnimation.LoadBundled().ThirdPersonCosmetic(key) is { } model)
   {
    var modelMs=loadClock?.Elapsed.TotalMilliseconds??0;var parts=NativeWeaponParts(model);if(loadClock is not null){FreecamMeasure.WeaponLoads++;FreecamMeasure.WeaponModelMs+=modelMs;FreecamMeasure.WeaponPartsMs+=loadClock.Elapsed.TotalMilliseconds-modelMs;}if(HasGeometry(parts)){cosmeticWeapons.Add(key,parts);cosmeticOrder.Enqueue(key);while(cosmeticWeapons.Count>CosmeticCacheLimit)cosmeticWeapons.Remove(cosmeticOrder.Dequeue());return(parts,key,"native carried cosmetic");}
   }
   return fallback is null?(null,null,"no supported recorded weapon class"):(fallback,key,"default fallback: exact carried tuple has no native third-person entry");
  }
   return fallback is null?(null,null,"no supported recorded weapon class"):(fallback,null,missingBinding);
 }
  internal bool GunRecordedDropped(int player,long time)=>AnimationAt(player,time) is {IsDead:true} state&&HiddenAfterRecordedDrop(state,time);
  bool HiddenAfterRecordedDrop(AnimationState state,long time)
  {
   if(!state.IsDead||droppedWeapons is null)return false;
   var heldAt=state.DeathTimeMs-1;var cosmeticGuid=cosmetics?.EquipmentGuidAt(state.Player,heldAt);var guid=cosmeticGuid is >0?cosmeticGuid:weaponStates?.At(state.Player,heldAt)?.WeaponGuid;if(guid is not int equippableGuid||equippableGuid<=0)return false;
   var owner=match.Players[state.Player].CharacterGuid;
   return droppedWeapons.HasObservedDrop(equippableGuid,owner,state.DeathTimeMs,time)||droppedWeapons.HasObservedDropFromHeldInventory(equippableGuid,owner,state.DeathTimeMs,time,new DroppedWeaponData.HeldInventoryProof(equippableGuid,owner,heldAt));
  }
 internal (string? Key,string Status,int Parts) CosmeticForChecks(int player,long time)
 {if(AnimationAt(player,time) is not { } state)return(null,"no body",0);var selected=WeaponFor(state);return(selected.Key,selected.Status,selected.Parts?.Length??0);}
 internal IReadOnlyList<Instance> Sample(long time,int excludeGuid=-1,IReadOnlyList<CineSkinOverride>? skins=null,IReadOnlySet<int>? hiddenPlayers=null)
 {
  // Cached poses hold a socket chosen for the selected cosmetic.
  if(!ReferenceEquals(authoredSkins,skins)){authoredSkins=skins;foreach(var r in rigs.Values){lock(r.Cache){r.Cache.Clear();r.Order.Clear();foreach(var ring in r.Rings.Values)Array.Clear(ring.Keys);}}}
  LastCosmeticWeaponsDrawn=LastDefaultWeaponFallbacks=0;var keys=new HashSet<string>(StringComparer.Ordinal);var list=new List<Instance>();FreecamMeasure.Lap("players-before-sample");foreach(var player in match.Players)
  {
   if(player.CharacterGuid==excludeGuid||hiddenPlayers?.Contains(player.Index)==true||AnimationAt(player.Index,time) is not { } state)continue;var sample=state.Sample;FreecamMeasure.Lap("players/animation-state");
   var rig=rigs[player.AgentCodename];var weapon=state.Weapon;
   var (body,socket)=Pose(rig,state);FreecamMeasure.Lap("players/pose-skin");var parts=new List<Part>(body);var guns=0;var selected=WeaponFor(state);
   AbilityAttachmentContext? abilityContext=null;
   if(!state.IsDead&&(AbilityPartsSelector is not null||AbilityReplacesWeaponSelector is not null))
   {
    var global=GlobalsAt(rig,state);Matrix4x4? Bone(string name){var i=Array.FindIndex(rig.Names,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));return i>=0?global[i]:null;}
    abilityContext=new(player.Index,time,player.AgentCodename,player.CharacterGuid,Bone);
   }
   FreecamMeasure.Lap("players/ability-globals");var replacesWeapon=abilityContext is{ } context&&AbilityReplacesWeaponSelector?.Invoke(context)==true;
    if(!replacesWeapon&&!state.HideEquippable&&!HiddenAfterRecordedDrop(state,time)&&selected.Parts is { } gun)
    {
     var drawn=ActionGun(state,selected.Status)??gun;guns+=AddHeldMeshes(parts,rig,state,socket,drawn,true);
     if(state.Actor is null&&state.Weapon!="Melee"&&cosmetics?.At(state.Player,state.TimeMs) is { } wearing)foreach(var part in BuddyOn(drawn,PresentationBindings.BuddyKey(wearing))){parts.Add(Held(part,socket));guns++;}
    }
   FreecamMeasure.Lap("players/gun");if(guns>0){if(selected.Status=="native carried cosmetic"){LastCosmeticWeaponsDrawn++;if(selected.Key is { } key)keys.Add(key);}else LastDefaultWeaponFallbacks++;}
   if(abilityContext is{ } heldContext&&AbilityPartsSelector is { } heldAbility)
   {
    var held=heldAbility(heldContext);parts.AddRange(held);guns+=held.Count;
   }
    FreecamMeasure.Lap("players/held-ability");var action=ActionAt(state);var label=state.IsDead?$"{state.DeathClip} / {state.DeathEvidence} / {state.DeathAgeMs} ms":$"{(state.Motion.CrouchWeight>.5?"crouch ":"")}{(state.Motion.AirKind.Length>0?state.Motion.AirKind+" (raw-mode candidate)":state.Motion.SpeedCmPerSecond<12?"idle":state.Motion.SpeedCmPerSecond<255?"walk":"walk/run blend")} / {(action is null?"locomotion":action.State+" from recorded weapon state")} / inferred Core graph, phase and additive blending";
   var effect=state.IsDead?AgentKitStates.CorpseEffect(player.Index,time,state.DeathTimeMs):AgentKitStates.BodyEffect(player.Index,time);if(effect is not null)label+=" / "+effect+" (recorded ability window)";
   list.Add(new(player.CharacterGuid,player.Index,PresentationRoot(state),sample.ViewYawDeg,parts,body.Length,guns,weapon,label,state.Opacity,state.IsDead,state.DeathAgeMs,selected.Key,selected.Status,effect));
  }
  LastCosmeticKeys=keys.Order(StringComparer.Ordinal).ToArray();FreecamMeasure.Lap("players/labels");return list;
 }
}
