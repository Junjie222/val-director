using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using SharpGLTF.Schema2;
namespace ValorantMvm;

// Native ability VFX exported from the local install (source-vfx/native-vfx.json): recorded-actor blueprint components, Cascade
// particle systems with their authored module properties, material-instance parameters/textures and static meshes. The evaluator is
// a seekable, stateless translation of Cascade: every particle derives from (effect start, spawn index, seed), so scrubbing either way
// gives the same frame. Native random state and material graphs are reconstructed; unsupported emitter types are counted, not drawn.
internal sealed partial class NativeVfx
{
 // MVM_NATIVE_VFX_DIR (checks only): load another hash-checked bundle folder instead of the bundled one, e.g. an earlier tag for before/after.
 // Otherwise the best effect set for the active match (EffectSets), else the app's own folder.
 internal static string DataDirectory=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_DIR") is {Length:>0} dir?dir:EffectSets.Current.Sources is {Count:>0} sources?sources[0].Folder:EffectSets.AppFolder;
 internal static bool BundleAvailable=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1"&&(AbilityPatchCompatible||File.Exists(Path.Combine(DataDirectory,"native-vfx.json")));
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1"&&AbilityPatchCompatible;
 internal const string Evidence="Native exported blueprint components, Cascade modules, material-instance parameters, textures and meshes from the local install; particle random state, blueprint script and material graphs are reconstructed (parameter-level translation).";
 // VertexColor/VertexAlpha: the material's StaticMeshColor_aToggle/StaticMeshAlpha_aToggle static switches (generic VFX parent
 // 0_GenericA01_MAT, default false). That they multiply colour/opacity by the mesh vertex colour is inferred from their names.
 // Fades: the material exposes both FadeIn and FadeOut scalars (Iso's SEQ_X_1P_transition_MAT), which the owning FXC's fade timelines drive.
 internal sealed record Surface(string Key,string Material,string Blend,string Shading,int Width,int Height,byte[] Bgra,double Emissive,double Opacity,Vector3D Tint,bool LuminanceAlpha,string TextureParameter,bool VertexColor=false,bool VertexAlpha=false,bool Fades=false,int FlipColumns=0,int FlipRows=0,string? TintParameter=null,MaterialFlipbook? Flipbook=null,string? TintVector=null,double RimPower=0,double RimMultiply=0,double NearOffset=0,double NearFade=0)
 {
  byte[]? bgra=Bgra;
  internal Func<byte[]>? PixelLoader {get;init;}
  public byte[] Bgra {get=>Volatile.Read(ref bgra)??LoadPixels();init=>bgra=value;}
  byte[] LoadPixels()
  {
   var loaded=PixelLoader?.Invoke()??[];
   return Interlocked.CompareExchange(ref bgra,loaded,null)??loaded;
  }
  internal void ReleaseCpuPixels(){if(PixelLoader is not null)Volatile.Write(ref bgra,null);}
  internal bool Additive=>Blend.Contains("Additive",StringComparison.Ordinal);internal bool Opaque=>Blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)||Blend.EndsWith("BLEND_Masked",StringComparison.Ordinal);internal bool Unlit=>Shading.EndsWith("MSM_Unlit",StringComparison.Ordinal);internal bool PinnedTexture{get;init;}
 }
 // NamedMaterials: the required module's NamedMaterialOverrides resolved through the system's NamedMaterialSlots (mesh section i uses
 // entry i; a sprite uses entry 0). Generates: the (CustomName, event type) pairs of its ParticleModuleEventGenerator; Receives: its
 // ParticleModuleEventReceiverSpawn (event name, type, module properties).
 internal sealed record EventReceiver(string Name,string Type,VfxNode Properties);
 internal sealed record Emitter(int Index,string Name,VfxNode Required,VfxNode Spawn,VfxNode TypeData,VfxNode[] Modules,string? Material,string? Mesh,string Kind,double Duration,int Loops,double Delay,bool DelayFirstLoopOnly,double MaxLife,bool LocalSpace,bool KillOnCompleted,Vector3D Origin,Vector3D RotationDeg,string?[]? NamedMaterials=null,(string Name,string Type)[]? Generates=null,EventReceiver? Receives=null,bool KillOnDeactivate=false,string[]? DynamicNames=null)
 {internal bool Decal{get;init;}internal int DynamicIndex(string name)=>DynamicNames is null?-1:Array.FindIndex(DynamicNames,n=>n.Equals(name,StringComparison.OrdinalIgnoreCase));}
 internal sealed record MaterialFlipbook(int Slot,int Columns,int Rows,bool GridFromParameters);
 internal sealed record ParticleSystemData(string Path,Emitter[] Emitters,int Disabled);
 internal sealed record Component(string Name,string Type,string? Parent,string? Socket,Vector3D Location,Vector3D RotationDeg,Vector3D Scale,bool Visible,string? Particle,string? Mesh,string?[] Materials,bool AutoActivate=true,string? Binding=null);
 // Perspective: HUD (camera-attached), 1P/3P (character-attached at AttachPoint with the perspective's emitter offset/rotation/scale),
 // team-enemy/team-ally (Comp_FXC_SpawnParticle_Team at the effect location) or component (a ParticleSystemComponent template).
 // Duration: the HUD component's ParticleDuration (seconds), when set.
 // StartActive false = started later by the container's script; CosmeticMesh: AttachToCosmeticMesh.
 internal sealed record Hud(string Component,string Particle,Vector3D Offset,string? Socket,bool Camera,string? Perspective=null,string? Key=null,string? AttachPoint=null,Vector3D EmitterOffset=default,Vector3D EmitterRotation=default,Vector3D? EmitterScale=null,double? Duration=null,bool StartActive=true,bool CosmeticMesh=false)
 {internal bool ExplicitActivation{get;init;}}
 // Recorded effect-container RPCs (bundle recorded-effects.json, staged from the corrected parser export): Path is recorded where
 // Basis is "recorded", otherwise inferred (Basis says how). Times are replay milliseconds; LocationUe/YawDeg only for at-location effects.
 internal sealed record RecordedEffect(long TimeMs,int CharacterGuid,int Player,string Kind,int? EffectId,string? Path,string Basis,long? StopMs,double? TimedStateDuration,double? BuffDuration,int? Context,Point3D? LocationUe,double YawDeg,string? DeathMontage=null)
 {
  internal int SourceRowIndex{get;init;}=-1;
  internal RecordedPawnSpan? OwnerPawn{get;init;}
  internal bool OwnerActiveAt(long time)=>OwnerPawn?.Contains(time)??true;
  internal long LimitOwnerEnd(long endExclusive)=>OwnerPawn?.LimitEnd(endExclusive)??endExclusive;
 }
 // Flags: the class default object's boolean properties (parents merged under the class's own), e.g. TeleportingToArena.
 internal sealed record Actor(string Path,Component[] Components,IReadOnlyDictionary<string,double> Scalars,JsonElement Curves,Hud[] HudParticles,IReadOnlyDictionary<string,string> Templates,IReadOnlyDictionary<string,bool>? Flags=null,IReadOnlyDictionary<string,string>? Fxc=null,Spawner[]? Spawners=null,IReadOnlyDictionary<string,(double T,double V)[]>? CurveRefs=null)
 // States: ability state components with a timer (TimedStateComponent/ApplyBuffStateComponent), their TimerLength and the effect
 // containers they run. Alliance: blueprint functions that pick team/perspective variants of the container's particles (names only;
 // the bytecode is not exported).
 {internal OtherComponent[] Other {get;init;}=[];internal State[] States {get;init;}=[];internal string[] Alliance {get;init;}=[];
  // Wall: the class builds a long wall. Script: materials only its script names; then its particle systems and its meshes.
  internal WallShape? Wall {get;init;}internal string[] Script {get;init;}=[];internal string[] ScriptParticles {get;init;}=[];internal string[] ScriptMeshes {get;init;}=[];internal (string Effect,bool AtEnd)[] ScriptEffects {get;init;}=[];}
 internal sealed record WallShape(double Height,double MaskedSide,double MaskedTop,string? Ally,string? Enemy);
 internal sealed record State(string Name,double Timer,string[] Effects);
 // A blueprint component the app does not draw (audio, montage, death camera, state/visibility FXC components; bundle g6+): its class and
 // the asset names its properties reference.
 internal sealed record OtherComponent(string Name,string Type,string[] Assets){internal (Vector3D Half,Vector3D Middle)? Box{get;init;}}
 internal sealed record Spawner(string Component,string? Ally,string? Enemy,Vector3D Scale,bool StopOnEffectStop,string? StopBehavior)
 {internal Vector3D Offset{get;init;}internal Vector3D RotationDeg{get;init;}}
 // Colors: the mesh's COLOR_0 as stored (UNORM, no sRGB decode, as UE's VertexColor reads FColor); null when the mesh has no colour stream.
 internal sealed record MeshSection(Point3D[] Positions,Vector3D[] Normals,System.Windows.Point[] Uvs,int[] Indices,int Slot,Vector4[]? Colors=null,int[]? Joints=null,float[]? Weights=null)
 {
  // Only for the game's own shaders: tangents in UE axes as stored, and the second to fourth texture coordinates.
  internal Vector4[]? Tangents{get;init;}internal System.Windows.Point[]?[] MoreUvs{get;init;}=[];
 }
 internal sealed record MeshData(string Path,MeshSection[] Sections,string?[] Slots,Rect3D Bounds);
 // Position is emitter-local (centimetres, UE axes) without the acceleration drift; Drift is the acceleration term, in the same space.
 internal sealed record Particle(Emitter Emitter,Surface? Surface,Point3D Position,Vector3D Drift,Vector3D Velocity,Vector3D Size,double R,double G,double B,double A,double Rotation,int Columns,int Rows,int Frame,int Next,double FrameBlend,Vector3D MeshRotationDeg,string Alignment,string AxisLock,double CameraOffset,double PivotU,double PivotV,double Age,double Life,long Id,(string Name,double Value)[]? NamedDynamic=null,double[]? Dynamic=null,Vector4 Team=default,bool FlipU=false,bool FlipV=false)
 {internal double? Param(string name){if(NamedDynamic is null)return null;foreach(var (n,v) in NamedDynamic)if(n==name)return v;return null;}}
 readonly Dictionary<string,ParticleSystemData> systems=new(StringComparer.Ordinal);readonly Dictionary<string,Actor> actors=new(StringComparer.Ordinal);
 readonly Dictionary<string,JsonElement> materials=new(StringComparer.Ordinal);readonly Dictionary<string,(string File,string?[] Slots)> meshFiles=new(StringComparer.Ordinal);
 // What was read or worked out once is kept here. The drawing thread and the workers that name what a match has share one NativeVfx, so every
 // such list takes writes from more than one thread, and the first result stays.
 readonly ConcurrentDictionary<string,Surface?> surfaces=new(StringComparer.Ordinal);readonly ConcurrentDictionary<string,MeshData?> meshes=new(StringComparer.Ordinal);
 readonly string directory;readonly List<JsonDocument> documents=[];
 // A prepared set has one native-vfx.json per agent, each with its own textures/ and meshes/ folder. Files are named by their content,
 // so the first folder that has a file has the right one. The earlier (better matching) source wins where two describe the same asset.
 readonly string[] folders=[];string? sourceKey;
 static readonly object gate=new();static NativeVfx? bundled;
 internal static NativeVfx LoadBundled()
 {
  var choice=EffectSets.Current;var key=choice.Sources.Count>0?choice.Key:DataDirectory;
  lock(gate)
  {
   if(bundled is null||!string.Equals(bundled.sourceKey,key,StringComparison.OrdinalIgnoreCase))bundled=(choice.Sources.Count>0?new NativeVfx(choice.Sources):new(DataDirectory)).Keyed(key);
   return bundled;
  }
 }
 internal static void ClearBundled()
 {
  lock(gate)
  {
   if(bundled is { } held)
   {
    held.DisposeDocuments();
    held.surfaces.Clear();held.auditSurfaces.Clear();held.spriteSurfaces.Clear();held.erodedSurfaces.Clear();held.meshes.Clear();
    bundled=null;
   }
  }
 }
 internal static void ReleaseBundledCpuPixels()
 {
  NativeVfx? held;lock(gate)held=bundled;
  held?.ReleaseCpuPixels();
 }
 internal void ReleaseCpuPixels()
 {
  foreach(var surface in surfaces.Values)surface?.ReleaseCpuPixels();
  foreach(var surface in auditSurfaces.Values)surface?.ReleaseCpuPixels();
  foreach(var surface in spriteSurfaces.Values)surface?.ReleaseCpuPixels();
  foreach(var surface in erodedSurfaces.Values)surface.ReleaseCpuPixels();
 }
 void DisposeDocuments()
 {
  foreach(var doc in documents)doc.Dispose();
  documents.Clear();
 }
 NativeVfx Keyed(string key){sourceKey=key;return this;}
 internal NativeVfx(IReadOnlyList<EffectSets.Source> sources)
 {
  directory=sources[0].Folder;folders=[..sources.Select(EffectSets.AgentFolder).Distinct(StringComparer.OrdinalIgnoreCase)];
  try
  {
   foreach(var s in sources)
   {
    var path=ReplayPacks.Inside(s.Folder,s.File);if(new FileInfo(path).Length>128<<20)throw new InvalidDataException("Native VFX data is too large.");var bytes=File.ReadAllBytes(path);
    using var manifest=s.Sha256 is null?JsonDocument.Parse(File.ReadAllBytes(Path.Combine(s.Folder,"manifest.json"))):null;
    if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=(s.Sha256??Text(manifest!.RootElement,"native-vfx.json")))throw new InvalidDataException("Native VFX bundle changed after packaging.");
    Read(bytes,s.Folder,null,manifest);
   }
   LoadWorldFx();
  }
  finally{DisposeDocuments();}
 }
 IReadOnlyList<RecordedEffect> recordedEffects=[];
 internal IReadOnlyList<RecordedEffect> RecordedEffects=>RecordedEffectsFor(ReplayPacks.Active);
 internal IReadOnlyList<RecordedEffect> RecordedEffectsFor(ReplayPack pack)=>pack.BuiltIn?recordedEffects:RecordedAbilityEffects.ForPresentation(pack);
 readonly Dictionary<string,JsonElement> componentClasses=new(StringComparer.Ordinal);
 // Class default properties of an FXC component class (bundle component_classes, e.g. Comp_FXC_HUD_Particle), when exported.
 internal JsonElement? ComponentClass(string path)=>componentClasses.TryGetValue(path,out var c)?c:null;
 // Skeleton sockets (bundle skeleton_sockets: SkeletalMeshSocket exports of the listed skeletons): parent bone and the relative
 // transform in UE bone space (cm, degrees). FXC particle components attach to sockets by name.
 internal sealed record SkeletonSocket(string Bone,Vector3D Location,Vector3D RotationDeg,Vector3D Scale);
 readonly Dictionary<string,Dictionary<string,SkeletonSocket>> skeletonSockets=new(StringComparer.Ordinal);
 internal SkeletonSocket? Socket(string skeleton,string name)=>skeletonSockets.TryGetValue(skeleton,out var s)&&s.TryGetValue(name,out var socket)?socket:null;
 internal static bool Flag(JsonElement? e,string name,bool fallback)=>e is { } x&&Bool(x,name,fallback);internal string? RecordedEffectsSha256 {get;private set;}
 internal int SystemCount=>systems.Count;internal int ActorCount=>actors.Count;internal int EmitterCount=>systems.Values.Sum(s=>s.Emitters.Length);internal int UnsupportedEmitters=>systems.Values.Sum(s=>s.Emitters.Count(e=>e.Kind=="unsupported"));internal int MeshCount=>meshFiles.Count;
 internal IReadOnlyCollection<string> ActorPaths=>actors.Keys;internal IReadOnlyCollection<string> SystemPaths=>systems.Keys;internal IReadOnlyCollection<string> MeshPaths=>meshFiles.Keys;internal bool HasMesh(string? path)=>path is not null&&meshFiles.ContainsKey(path);internal string?[] MeshSlots(string? path)=>path is not null&&meshFiles.TryGetValue(path,out var m)?m.Slots:[];internal IReadOnlyCollection<string> MaterialPaths=>materials.Keys;
 internal static string? Text(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 internal static double Num(JsonElement e,string n,double fallback=0)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():fallback;
 static bool Bool(JsonElement e,string n,bool fallback=false)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind is JsonValueKind.True or JsonValueKind.False?p.GetBoolean():fallback;
 internal static JsonElement Field(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)?p:default;
 static JsonElement Props(JsonElement module)=>Field(module,"properties");
 // The same for the settings of an emitter, which are kept as they were read (VfxNode).
 internal static string? Text(VfxNode e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 internal static double Num(VfxNode e,string n,double fallback=0)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():fallback;
 static bool Bool(VfxNode e,string n,bool fallback=false)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind is JsonValueKind.True or JsonValueKind.False?p.GetBoolean():fallback;
 internal static VfxNode Field(VfxNode e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)?p:default;
 static VfxNode Props(VfxNode module)=>Field(module,"properties");
 static string? ModuleKind(VfxNode module)=>Text(module,"type") is null?null:module.ModuleType;
 static Vector3D Vec(VfxNode e,double x=0,double y=0,double z=0)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"X",x),Num(e,"Y",y),Num(e,"Z",z)):new(x,y,z);
 static Vector3D Rot(VfxNode e)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"Pitch"),Num(e,"Yaw"),Num(e,"Roll")):default;
 // A *_Seeded module is the same module with a fixed per-emitter random seed; the seeded stream is not recorded, so it evaluates as its
 // unseeded counterpart on the reconstructed stream.
 static string? ModuleKind(JsonElement module){var t=Text(module,"type");return t is not null&&t.EndsWith("_Seeded",StringComparison.Ordinal)?t[..^7]:t;}
 static Vector3D Vec(JsonElement e,double x=0,double y=0,double z=0)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"X",x),Num(e,"Y",y),Num(e,"Z",z)):new(x,y,z);
 static Vector3D Rot(JsonElement e)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"Pitch"),Num(e,"Yaw"),Num(e,"Roll")):default;
 NativeVfx()=>directory="";
 // Verification only: an evaluator without any assets, for made-up systems.
 internal static NativeVfx EmptyForChecks()=>new();
 internal NativeVfx(string dir):this(dir,(PinnedAssets?)null){}
 internal NativeVfx(string dir,string manifestSha256):this(dir,new PinnedAssets(dir,manifestSha256)){}
 NativeVfx(string dir,PinnedAssets? pins)
 {
  pinnedAssets=pins;directory=pins?.Root??dir;
  var bytes=pins is null?File.ReadAllBytes(Path.Combine(directory,"native-vfx.json")):pins.Read("native-vfx.json",128<<20);
  using var manifest=pins is null?JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"manifest.json"))):null;
  if(pins is null&&Convert.ToHexStringLower(SHA256.HashData(bytes))!=Text(manifest!.RootElement,"native-vfx.json"))throw new InvalidDataException("Native VFX bundle changed after packaging.");
  try{Read(bytes,directory,pins,manifest);LoadWorldFx();}
  finally{DisposeDocuments();}
 }
 void Read(byte[] bytes,string at,PinnedAssets? pins,JsonDocument? manifest)
 {
  var document=JsonDocument.Parse(bytes);documents.Add(document);var root=document.RootElement;if(Text(root,"schema")!="mvm-native-vfx-1")throw new InvalidDataException("Native VFX schema changed.");
  foreach(var m in root.GetProperty("materials").EnumerateObject())if(!materials.ContainsKey(m.Name))materials.Add(m.Name,m.Value.Clone());
  foreach(var m in root.GetProperty("meshes").EnumerateObject())if(Text(m.Value,"file") is { } f)meshFiles.TryAdd(m.Name,(f,Field(m.Value,"slots").ValueKind==JsonValueKind.Array?m.Value.GetProperty("slots").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToArray():[]));
  if(Field(root,"looks").ValueKind==JsonValueKind.Object)try{looks.Read(root.GetProperty("looks"),LookFile);}catch(Exception e)when(LayerRows.Unreadable(e)){/* These materials keep the older translation. */}
  foreach(var s in root.GetProperty("particles").EnumerateObject())if(!systems.ContainsKey(s.Name)&&!Misassigned(s.Value.GetProperty("emitters")))systems[s.Name]=ParseSystem(s.Name,s.Value.GetProperty("emitters").Clone(),meshFiles.ContainsKey,Field(s.Value,"named_slots"),looks);
  foreach(var a in root.GetProperty("actors").EnumerateObject())
  {
   if(actors.ContainsKey(a.Name))continue;var comps=new List<Component>();
   if(Field(a.Value,"components").ValueKind==JsonValueKind.Array)foreach(var c in a.Value.GetProperty("components").EnumerateArray())
   {
    var mats=Field(c,"materials").ValueKind==JsonValueKind.Array?c.GetProperty("materials").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToArray():[];
    comps.Add(new(Text(c,"name")??"",Text(c,"type")??"",Text(c,"parent"),Text(c,"socket"),Vec(Field(c,"location")),Rot(Field(c,"rotation")),Vec(Field(c,"scale"),1,1,1),Bool(c,"visible",true)&&!Bool(c,"hidden"),Text(c,"particle"),Text(c,"mesh"),mats,Bool(c,"auto_activate",true),Text(c,"binding")));
   }
   var scalars=new Dictionary<string,double>(StringComparer.Ordinal);if(Field(a.Value,"scalars").ValueKind==JsonValueKind.Object)foreach(var s in a.Value.GetProperty("scalars").EnumerateObject())if(s.Value.ValueKind==JsonValueKind.Number)scalars[s.Name]=s.Value.GetDouble();
   var hud=Field(a.Value,"hud").ValueKind==JsonValueKind.Array?a.Value.GetProperty("hud").EnumerateArray().Where(h=>Text(h,"particle") is not null).Select(h=>new Hud(Text(h,"component")??"",Text(h,"particle")!,Vec(Field(h,"offset")),Text(h,"socket"),Bool(h,"attach_camera"),
    Text(h,"perspective"),Text(h,"key"),Text(h,"attach_point"),Vec(Field(h,"emitter_offset")),Rot(Field(h,"emitter_rotation")),Field(h,"emitter_scale").ValueKind==JsonValueKind.Object?Vec(Field(h,"emitter_scale"),1,1,1):null,Field(h,"duration").ValueKind==JsonValueKind.Number?h.GetProperty("duration").GetDouble():null,Bool(h,"start_active",true),Bool(h,"cosmetic_mesh"))
    {ExplicitActivation=Field(h,"start_active").ValueKind is JsonValueKind.True or JsonValueKind.False}).ToArray():[];
   var templates=new Dictionary<string,string>(StringComparer.Ordinal);if(Field(a.Value,"templates").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("templates").EnumerateObject())if(x.Value.ValueKind==JsonValueKind.String)templates[x.Name]=x.Value.GetString()!;
   var flags=new Dictionary<string,bool>(StringComparer.Ordinal);if(Field(a.Value,"flags").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("flags").EnumerateObject())if(x.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)flags[x.Name]=x.Value.GetBoolean();
   var other=Field(a.Value,"other_components").ValueKind==JsonValueKind.Array?a.Value.GetProperty("other_components").EnumerateArray().Select(o=>new OtherComponent(Text(o,"name")??"",Text(o,"type")??"",Field(o,"assets").ValueKind==JsonValueKind.Array?o.GetProperty("assets").EnumerateArray().Select(x=>x.GetString()??"").ToArray():[]){Box=Field(o,"box").ValueKind==JsonValueKind.Object?(Vec(Field(Field(o,"box"),"half")),Vec(Field(Field(o,"box"),"middle"))):null}).ToArray():[];
   var states=Field(a.Value,"states").ValueKind==JsonValueKind.Array?a.Value.GetProperty("states").EnumerateArray().Select(x=>new State(Text(x,"name")??"",Num(x,"timer"),Field(x,"effects").ValueKind==JsonValueKind.Array?x.GetProperty("effects").EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!).ToArray():[])).ToArray():[];
   var fxc=new Dictionary<string,string>(StringComparer.Ordinal);if(Field(a.Value,"fxc").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("fxc").EnumerateObject())if(x.Value.ValueKind==JsonValueKind.String)fxc[x.Name]=x.Value.GetString()!;
   if(fxc.Remove("FXC_SmokeLoop",out var smokeLoop))fxc.TryAdd("FXC_SmokeIntroLoop",smokeLoop);// the smoke parent class renamed it (13.08 to 13.11)
   var spawners=Field(a.Value,"spawners").ValueKind==JsonValueKind.Array?a.Value.GetProperty("spawners").EnumerateArray().Select(x=>new Spawner(Text(x,"component")??"",Text(x,"ally"),Text(x,"enemy"),Grown(Vec(Field(x,"scale"),1,1,1)),Bool(x,"stop_on_effect_stop"),Text(x,"stop_behavior")){Offset=Vec(Field(x,"offset")),RotationDeg=Rot(Field(x,"rotation"))}).ToArray():[];
   var curveRefs=new Dictionary<string,(double T,double V)[]>(StringComparer.Ordinal);if(Field(a.Value,"curve_refs").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("curve_refs").EnumerateObject())if(Field(x.Value,"keys").ValueKind==JsonValueKind.Array)curveRefs[x.Name]=x.Value.GetProperty("keys").EnumerateArray().Select(k=>(Num(k,"time"),Num(k,"value"))).OrderBy(k=>k.Item1).ToArray();
   actors[a.Name]=new(a.Name,[..comps],scalars,Field(a.Value,"curves") is {ValueKind:JsonValueKind.Object} actorCurves?actorCurves.Clone():default,hud,templates,flags,fxc,spawners,curveRefs){Other=other,States=states,Alliance=Field(a.Value,"alliance").ValueKind==JsonValueKind.Array?a.Value.GetProperty("alliance").EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!).ToArray():[],
    Wall=Field(a.Value,"wall") is {ValueKind:JsonValueKind.Object} w&&Num(w,"height") is >1 and <1e5 and var height?new(height,Math.Max(0,Num(w,"masked_side")),Math.Max(0,Num(w,"masked_top")),Text(w,"ally"),Text(w,"enemy")):null,
    Script=Said("materials"),ScriptParticles=Said("particles"),ScriptMeshes=Said("meshes"),ScriptEffects=ScriptStarts(a.Name,Said("effects"))};
   string[] Said(string what)=>Field(Field(a.Value,"script"),what) is {ValueKind:JsonValueKind.Array} said?[..said.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!)]:[];
  }
  if(Field(root,"skeleton_sockets").ValueKind==JsonValueKind.Object)foreach(var k in root.GetProperty("skeleton_sockets").EnumerateObject())
  {var map=new Dictionary<string,SkeletonSocket>(StringComparer.Ordinal);foreach(var x in k.Value.EnumerateObject())if(Text(x.Value,"bone") is { } bone)map[x.Name]=new(bone,Vec(Field(x.Value,"location")),Rot(Field(x.Value,"rotation")),Vec(Field(x.Value,"scale"),1,1,1));skeletonSockets.TryAdd(k.Name,map);}
  if(Field(root,"component_classes").ValueKind==JsonValueKind.Object)foreach(var c in root.GetProperty("component_classes").EnumerateObject())if(!componentClasses.ContainsKey(c.Name))componentClasses.Add(c.Name,c.Value.Clone());
  // Recorded effect timeline (optional) of the app's own match: hash-pinned by both the bundle and its manifest file list. Every other
  // match brings its own list (RecordedAbilityEffects), so a prepared agent file has none, and a list of any other match is not used.
  if(manifest is null&&pins is null)return;
  const string effectsFile="recorded-effects.json";
  if(Text(root,"recorded_effects_sha256") is { } effectsHash&&(pins is not null||File.Exists(Path.Combine(at,effectsFile))))
  {
   var effectBytes=pins is null?File.ReadAllBytes(Path.Combine(at,effectsFile)):pins.Read(effectsFile,16<<20);
   var listed=pins is not null?pins.Matches(effectsFile,effectsHash):Field(manifest!.RootElement,"files").ValueKind==JsonValueKind.Array&&
    manifest.RootElement.GetProperty("files").EnumerateArray().Any(f=>Text(f,"file")==effectsFile&&Text(f,"sha256")==effectsHash);
   if(!listed||pins is null&&Convert.ToHexStringLower(SHA256.HashData(effectBytes))!=effectsHash)throw new InvalidDataException("Native VFX recorded effects changed after packaging.");
   using var effects=JsonDocument.Parse(effectBytes);var er=effects.RootElement;if(Text(er,"schema")!="mvm-iso-ult-effects-1"||Text(er,"source_replay_sha256")!=ReplayClip.ExpectedReplaySha256)return;
   recordedEffects=er.GetProperty("recorded_effects").EnumerateArray().Select(x=>{var l=Field(x,"location_ue");Point3D? loc=l.ValueKind==JsonValueKind.Array&&l.GetArrayLength()==3&&l.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.Number)?new(l[0].GetDouble(),l[1].GetDouble(),l[2].GetDouble()):null;
    long? Long(string n)=>Field(x,n).ValueKind==JsonValueKind.Number?x.GetProperty(n).GetInt64():null;double? Dbl(string n)=>Field(x,n).ValueKind==JsonValueKind.Number?x.GetProperty(n).GetDouble():null;
    return new RecordedEffect(x.GetProperty("t_ms").GetInt64(),x.GetProperty("character_guid").GetInt32(),x.GetProperty("player").GetInt32(),Text(x,"kind")??"",(int?)Long("effect_id"),Text(x,"container_path"),Text(x,"path_basis")??"",Long("stop_ms"),Dbl("timed_state_duration"),Dbl("buff_duration"),(int?)Long("ctx"),loc,Num(Field(x,"rotation_ue"),"yaw"),Text(x,"death_anim_montage"));}).ToArray();
   RecordedEffectsSha256=effectsHash;
  }
 }
 // A blueprint timeline track (TimelineTemplate FloatTracks entry by TrackName) resolved to its CurveFloat keys: (time, value, interp
 // mode, arrive tangent, leave tangent). Empty when the bundle lacks the template or the curve.
 internal static (double T,double V,string Mode,double Arrive,double Leave)[] TimelineTrack(Actor actor,string track)
 {
  if(actor.Curves.ValueKind!=JsonValueKind.Object)return [];
  foreach(var template in actor.Curves.EnumerateObject())
  {
   var tracks=Field(template.Value,"FloatTracks");if(tracks.ValueKind!=JsonValueKind.Array)continue;
   foreach(var t in tracks.EnumerateArray())
   {
    if(Text(t,"TrackName")!=track||Text(Field(t,"CurveFloat"),"ObjectName") is not { } name)continue;var inner=name.Split(':')[^1].TrimEnd('\'');
    var keys=Field(Field(Field(actor.Curves,inner),"FloatCurve"),"Keys");if(keys.ValueKind!=JsonValueKind.Array)continue;
    return keys.EnumerateArray().Select(k=>(Num(k,"Time"),Num(k,"Value"),Text(k,"InterpMode")??"RCIM_Linear",Num(k,"ArriveTangent"),Num(k,"LeaveTangent"))).OrderBy(k=>k.Item1).ToArray();
   }
  }
  return [];
 }
 // A blueprint timeline event track (TimelineTemplate EventTracks entry by TrackName): the time of its first key, when bundled.
 internal static double? TimelineEvent(Actor actor,string track)
 {
  if(actor.Curves.ValueKind!=JsonValueKind.Object)return null;
  foreach(var template in actor.Curves.EnumerateObject())
  {
   var tracks=Field(template.Value,"EventTracks");if(tracks.ValueKind!=JsonValueKind.Array)continue;
   foreach(var t in tracks.EnumerateArray())
   {
    if(Text(t,"TrackName")!=track||Text(Field(t,"CurveKeys"),"ObjectName") is not { } name)continue;var inner=name.Split(':')[^1].TrimEnd('\'');
    var keys=Field(Field(Field(actor.Curves,inner),"FloatCurve"),"Keys");if(keys.ValueKind==JsonValueKind.Array&&keys.GetArrayLength()>0)return keys.EnumerateArray().Min(k=>Num(k,"Time"));
   }
  }
  return null;
 }
 // A blueprint timeline's TimelineLength (seconds) by its variable name (the <Name>_Template export), when bundled.
 internal static double? TimelineLength(Actor actor,string timeline)=>actor.Curves.ValueKind==JsonValueKind.Object&&actor.Curves.TryGetProperty(timeline+"_Template",out var t)&&Field(t,"TimelineLength").ValueKind==JsonValueKind.Number?t.GetProperty("TimelineLength").GetDouble():null;
 // FRichCurve evaluation (non-weighted tangents): constant, linear or cubic Hermite per segment; clamped at both ends.
 internal static double EvalCurve((double T,double V,string Mode,double Arrive,double Leave)[] keys,double x,double fallback=0)
 {
  if(keys.Length==0)return fallback;if(x<=keys[0].T)return keys[0].V;if(x>=keys[^1].T)return keys[^1].V;
  for(var i=1;i<keys.Length;i++)if(x<=keys[i].T)
  {
   var a=keys[i-1];var b=keys[i];var dt=Math.Max(1e-9,b.T-a.T);var u=(x-a.T)/dt;
   if(a.Mode.EndsWith("RCIM_Constant",StringComparison.Ordinal))return a.V;if(!a.Mode.EndsWith("RCIM_Cubic",StringComparison.Ordinal))return a.V+(b.V-a.V)*u;
   var u2=u*u;var u3=u2*u;return(2*u3-3*u2+1)*a.V+(u3-2*u2+u)*a.Leave*dt+(-2*u3+3*u2)*b.V+(u3-u2)*b.Arrive*dt;
  }
  return keys[^1].V;
 }
 internal static bool RequiredGate=>Environment.GetEnvironmentVariable("MVM_VFX_REQUIRED_GATE")=="1";
 internal static bool KillOnDeactivateOn=>Environment.GetEnvironmentVariable("MVM_VFX_KILL_ON_DEACTIVATE_OFF")!="1";
 internal static bool FixedWorldMotionOn=>Environment.GetEnvironmentVariable("MVM_NATIVE_WORLD_MOTION_OFF")!="1";
 // A sprite emitter whose material feeds the particle colour into a lookup strip (it references a *_LUT texture and the emitter
 // carries ParticleModuleParameterDynamic) and whose constant ColorOverLife is not a colour: one channel of 50 or more beside one
 // below 1 (Hush's ultimate projectile trail carries 0.22, 0.54, 100). The lookup is not translated; read as a colour, those
 // sprites fill the view with one flat tint. In audited classes such an emitter is left out. MVM_LOOKUP_DRIVEN_EMITTERS=1 draws it.
 static readonly bool LookupDrivenOn=Environment.GetEnvironmentVariable("MVM_LOOKUP_DRIVEN_EMITTERS")=="1";
 // Asked for every emitter of every frame, so the answer is kept.
 readonly ConcurrentDictionary<Emitter,bool> lookupDriven=new(ReferenceEqualityComparer.Instance);
 internal bool LookupDriven(Emitter e)=>lookupDriven.TryGetValue(e,out var known)?known:lookupDriven[e]=ReadLookupDriven(e);
 bool ReadLookupDriven(Emitter e)
 {
  if(LookupDrivenOn||e.Kind!="sprite"||MaterialData(e.Material) is not { } m||Field(m,"textures") is not {ValueKind:JsonValueKind.Object} textures)return false;
  if(!textures.EnumerateObject().Any(t=>t.Name.EndsWith("_LUT",StringComparison.OrdinalIgnoreCase))||!e.Modules.Any(x=>ModuleKind(x)=="ParticleModuleParameterDynamic"))return false;
  foreach(var x in e.Modules)
  {
   if(ModuleKind(x)!="ParticleModuleColorOverLife"||Field(Field(Field(Props(x),"ColorOverLife"),"Table"),"Values") is not {ValueKind:JsonValueKind.Array} values||values.GetArrayLength()!=3)continue;
   var v=values.EnumerateArray().Select(n=>n.GetDouble()).ToArray();if(v.Max()>=50&&v.Min()<1)return true;
  }
  return false;
 }
 internal static bool AuthoredProjectedDecal(VfxNode typeData)=>Text(typeData,"type")=="ParticleModuleTypeDataMesh"&&Bool(Props(typeData),"bIsDecal");
 // A system whose emitters hold each other's parts: an export that numbered the objects of the file differently put a size module where the
 // spawn module belongs, or a LOD level or a mesh type into a module list. Drawn, Fade's thrown eye was a grey band across the view, so
 // such a system counts as not in the data; another set with the right one is used instead.
 internal static bool Misassigned(JsonElement emitters)
 {
  static bool Wrong(JsonElement part,string role)=>Text(part,"type") is { } type&&!type.Contains(role,StringComparison.Ordinal);
  return emitters.EnumerateArray().Any(e=>Wrong(Field(e,"spawn"),"Spawn")||Wrong(Field(e,"required"),"Required")||Wrong(Field(e,"typedata"),"TypeData")||
   Field(e,"modules").ValueKind==JsonValueKind.Array&&e.GetProperty("modules").EnumerateArray().Any(m=>Text(m,"type") is { } type&&(type is "ParticleLODLevel" or "ParticleModuleRequired"||type.StartsWith("ParticleModuleTypeData",StringComparison.Ordinal))));
 }
 static ParticleSystemData ParseSystem(string path,VfxNode emitters,Func<string,bool> meshKnown,VfxNode namedSlots=default,EffectLooks? looks=null)
 {
   var list=new List<Emitter>();var i=0;var disabled=0;
   foreach(var e in emitters.EnumerateArray())
   {
    // An emitter is enabled by its LOD level's enabled flag (an emitter with no enabled LOD level draws nothing); the
    // required module's own bEnabled is not consulted (engine behaviour, inferred: the smoke cores (Clove CoverLayer, Miks Exterior) carry
    // LOD enabled with RequiredModule bEnabled false). MVM_VFX_REQUIRED_GATE=1 restores the earlier RequiredModule gate.
    var index=i++;var required=Props(Field(e,"required"));if(Field(e,"enabled").ValueKind==JsonValueKind.False||RequiredGate&&!Bool(required,"bEnabled",true)){disabled++;continue;}
    var td=Field(e,"typedata");var tdType=Text(td,"type");
    var modules=Field(e,"modules").ValueKind==JsonValueKind.Array?e.GetProperty("modules").EnumerateArray().Where(m=>Bool(Props(m),"bEnabled",true)).ToArray():[];
    // Beam2 without an enabled noise module is a straight strip between its source and target (drawn only when the caller supplies the
    // target its blueprint sets); noisy beams stay unsupported.
    var kind=tdType is null||tdType=="ParticleModuleTypeDataGpu"?"sprite":tdType=="ParticleModuleTypeDataMesh"?"mesh":tdType=="ParticleModuleTypeDataRibbon"?"ribbon":tdType=="ParticleModuleTypeDataBeam2"&&!modules.Any(m=>ModuleKind(m)=="ParticleModuleBeamNoise")?"beam":"unsupported";
    var mesh=kind=="mesh"&&Field(Props(td),"Mesh") is {ValueKind:JsonValueKind.Object} meshRef?Package(Text(meshRef,"ObjectPath")):null;
    // An authored decal uses the mesh as its projection volume: only the game's own shader finds the ground inside it, so without one it
    // stays out (the volume drawn as a plain mesh would show the wrong surface).
    var decal=AuthoredProjectedDecal(td);if(kind=="mesh"&&(mesh is null||!meshKnown(mesh)))kind="unsupported";
    var lifetimes=modules.Where(m=>ModuleKind(m)=="ParticleModuleLifetime").Select(m=>Max(Props(m),"Lifetime")).ToArray();var maxLife=lifetimes.Length==0?0:lifetimes.Max();
    var material=Package(Text(Field(required,"Material"),"ObjectPath"))??Text(e,"material");
    var dynamicNames=modules.Where(m=>Text(m,"type") is "ParticleModuleParameterDynamic" or "ParticleModuleParameterDynamic_Seeded").Select(m=>Field(Props(m),"DynamicParams")).Where(a=>a.ValueKind==JsonValueKind.Array).Select(a=>a.EnumerateArray().Select(x=>Text(x,"ParamName")??"").ToArray()).FirstOrDefault();
    var named=Field(required,"NamedMaterialOverrides").ValueKind==JsonValueKind.Array?required.GetProperty("NamedMaterialOverrides").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String&&Field(namedSlots,x.GetString()!) is {ValueKind:JsonValueKind.String} slot?slot.GetString():null).ToArray():null;
    if(named is {Length:>0}&&named[0] is { } first)material=first;if(decal&&looks?.Has(material,EffectLooks.Way.Mesh)!=true)kind="unsupported";
    var generates=modules.Where(m=>ModuleKind(m)=="ParticleModuleEventGenerator"&&Field(Props(m),"Events").ValueKind==JsonValueKind.Array).SelectMany(m=>Props(m).GetProperty("Events").EnumerateArray()).Where(x=>Text(x,"CustomName") is not null).Select(x=>(Text(x,"CustomName")!,Text(x,"Type")??"")).ToArray();
    var receiver=modules.Where(m=>ModuleKind(m)=="ParticleModuleEventReceiverSpawn"&&Text(Props(m),"EventName") is not null).Select(m=>new EventReceiver(Text(Props(m),"EventName")!,Text(Props(m),"EventGeneratorType")??"",Props(m))).FirstOrDefault();
    list.Add(new(index,Text(e,"emitter")??Text(e,"name")??"emitter",required,Props(Field(e,"spawn")),td,modules,material,mesh,kind,Num(required,"EmitterDuration",1) is var duration&&duration>1e-4?duration:double.PositiveInfinity,(int)Num(required,"EmitterLoops",0),Num(required,"EmitterDelay"),Bool(required,"bDelayFirstLoopOnly"),maxLife,Bool(required,"bUseLocalSpace"),Bool(required,"bKillOnCompleted"),Vec(Field(required,"EmitterOrigin")),Rot(Field(required,"EmitterRotation")),named,generates.Length>0?generates:null,receiver,Bool(required,"bKillOnDeactivate"),dynamicNames){Decal=decal});
   }
  return new(path,[..list],disabled);
 }
 // Verification only: a system built from emitter JSON in bundle form (no assets: materials resolve to no surface; a mesh emitter
 // evaluates without its mesh being loaded).
 internal static ParticleSystemData Synthetic(string path,string emittersJson){using var doc=JsonDocument.Parse(emittersJson);return ParseSystem(path,doc.RootElement.Clone(),_=>true);}
 // Cascade module type without the _Seeded suffix: a seeded variant (its random-seed info) differs from its base module only in
 // the random stream it draws from, and every stream here is reconstructed.
 internal static string ModuleType(VfxNode module)=>module.ModuleType;
 internal static string? Package(string? objectPath){if(objectPath is null)return null;var p=objectPath.Split('\'')[0];var dot=p.LastIndexOf('.');return dot>p.LastIndexOf('/')?p[..dot]:p;}
 internal Actor? ActorFor(string classPath){var p=Package(classPath)??classPath;return actors.TryGetValue(p,out var a)?a:null;}
 internal ParticleSystemData? System(string? path)=>path is not null&&systems.TryGetValue(path,out var s)?s:null;
 internal JsonElement? MaterialData(string? path)=>path is not null&&materials.TryGetValue(path,out var m)?m:null;
 internal static double? Scalar(JsonElement material,params string[] names)
 {var s=Field(material,"scalars");if(s.ValueKind!=JsonValueKind.Object)return null;foreach(var n in names)foreach(var p in s.EnumerateObject())if(p.Name.Equals(n,StringComparison.OrdinalIgnoreCase)&&p.Value.ValueKind==JsonValueKind.Number)return p.Value.GetDouble();return null;}
 internal static Vector3D? Color(JsonElement material,string name,out double alpha)
 {alpha=1;var s=Field(Field(material,"vectors"),name);if(s.ValueKind!=JsonValueKind.Object)return null;alpha=Num(s,"A",1);return new(Num(s,"R"),Num(s,"G"),Num(s,"B"));}
 // Reyna's camera-attached screen materials (parents *_ScreenBuff): scrolling TextureA, flow-map TextureB distortion, gradient
 // masks and Color/ColorB, composited with grey transmittance. The parameters are native; the combination is a translation.
 internal sealed record ScreenBuffParameters(string TextureA,string? Flow,string? ColorGradient,string? AlphaGradient,Vector3D Color,Vector3D ColorB,double APower,double AMultiply,double DissolveAdd,double GradientColor,double GradientColorB,double[] ATile,double[] AScroll,double[] BTile,double BScrollV,double BMultiplyU);
 readonly ConcurrentDictionary<string,ScreenBuffParameters?> screenBuffs=new(StringComparer.Ordinal);
 internal ScreenBuffParameters? ScreenBuff(string? material)
 {
  if(material is null)return null;if(screenBuffs.TryGetValue(material,out var cached))return cached;ScreenBuffParameters? result=null;
  // Vampire_Q_Hud_TarGlide (the Devour/soul-orb HUD tar sprite) shares the scrolling TextureA power/multiply and Color/ColorB inputs;
  // its TextureB is T_Mask_Ramp_TopDown_Clamped, read here as the alpha ramp (no flow map). That role, and leaving its TextureC
  // (Vampire_FX x1800) unused, are inferred: the graph is not exported. Without this the generic sprite path drew it as a flat dark card.
  bool Parent(JsonElement x,string suffix)=>Field(x,"chain").ValueKind==JsonValueKind.Array&&x.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(suffix,StringComparison.Ordinal)==true);
  if(materials.TryGetValue(material,out var m)&&(Parent(m,"ScreenBuff")||Parent(m,"/Vampire_Q_Hud_TarGlide"))&&TexturePath(m,"TextureA") is { } a)
  {
   double S(string n,double f)=>Scalar(m,n)??f;var tar=!Parent(m,"ScreenBuff");
   result=new(a,tar?null:TexturePath(m,"TextureB"),TexturePath(m,"Gradient"),tar?TexturePath(m,"TextureB"):TexturePath(m,"AlphaGradient_Global")??TexturePath(m,"Gradient"),Color(m,"Color",out _)??new(.1,0,.1),Color(m,"ColorB",out _)??new(0,0,0),
    S("TextureAPwr",1),S("TextureAMultiply",1),S("AlphaDissolve_Add",0),S("GradientMultiplyColor",1),S("GradientMultiplyColor_B",1),[S("TextureAUtile",1),S("TextureAVtile",1)],[S("TextureAUScoll",0),S("TextureAVScoll",0)],[S("TextureBUtile",1),S("TextureBVtile",1)],S("TextureBVScoll",0),S("TextureBMultiplyU",0));
  }
  return screenBuffs.GetOrAdd(material,result);
 }
 // Named texture parameters (instance values, then the parent graph's parameter defaults from its description); null when absent.
 internal string? TextureParam(JsonElement material,string name){var t=Field(Field(material,"texture_params"),name);return Text(t,"file") is { } f?TextureFile(f):null;}
 // A parent-graph texture the parameters do not name (CUE4Parse ReferencedTextures), matched by asset name.
 internal string? ReferencedTexture(JsonElement material,string assetName){var t=Field(Field(material,"textures"),"__referenced__"+assetName);return Text(t,"file") is { } f?TextureFile(f):null;}
 // The Devour/soul-orb HUD tar sprite material (parent Vampire_Q_Hud_TarGlide).
 internal bool IsHudTarGlide(string? material)=>material is not null&&materials.TryGetValue(material,out var m)&&Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith("/Vampire_Q_Hud_TarGlide",StringComparison.Ordinal)==true);
 // Reyna's stamp-scroll meshes: the Dismiss HUD trails (parents Vampire_E_Trail / Vampire_E_Trail_B, dynamic AlphaScrollV) and the
 // Dismiss/Empress intro swirls (Vampire_X_Swirl / Vampire_C_Swirl, dynamic AlphaScrollU). Opacity = the TextureA and TextureB masks
 // (tile, offset, scroll, power, multiply) x the TextureC stamp (power/multiply *_Alpha when the instance sets them, else the colour
 // ones), the stamp shifted along V or U by the particle's AlphaScroll dynamic parameter (dynamic slot 0 in every bundled emitter that
 // uses these materials) and clamped; emission = Color + ColorB x TextureC^Pwr x Multiply, x particle colour. Every value is native;
 // how the graphs combine them is inferred (the swirl graph is assumed to share the trail's structure from its identical parameter
 // names), and the stamp's alpha comes from its red channel when the texture has no alpha. Tex arrays: tile U/V, offset U/V, scroll
 // U/V (C: alpha power/multiply), power, multiply.
 // Tar (parent Vampire_C_Eye_TarGlide_Radial: the soul orb's, the activated orb's and Leer's dark tar meshes) has the same parameter set
 // and is read with the same structure (inferred): its stamp scrolls with time by TextureCUScoll/VScoll (CScroll) instead of a dynamic
 // parameter and wraps, and its TextureB (T_Mask_Ramp_TopDown_Clamped / T_Mask_Gradient_Falloff) is sampled clamped. On the radial
 // mesh it is drawn on (Vampire_EyeTopCylinder: U = angle, V = radius) the ramp is the tar's soft round edge. Before, the generic
 // surface took the white TextureA and drew these discs opaque. MVM_REYNA_TAR_OFF=1 restores the generic surface.
 internal sealed record TrailParameters(string A,string B,string C,bool CAlphaFromRed,double[] ATex,double[] BTex,double[] CTex,Vector3D Color,Vector3D ColorB,bool ScrollU=false,bool Tar=false,double[]? CScroll=null);
 readonly ConcurrentDictionary<string,TrailParameters?> trails=new(StringComparer.Ordinal);
 internal static bool TarEnabled=>Environment.GetEnvironmentVariable("MVM_REYNA_TAR_OFF")!="1";
 internal TrailParameters? Trail(string? material)
 {
  if(material is null)return null;var tarOn=TarEnabled;var key=(tarOn?"":"-")+material;if(trails.TryGetValue(key,out var cached))return cached;TrailParameters? result=null;
  bool Parent(JsonElement x,string suffix)=>Field(x,"chain").ValueKind==JsonValueKind.Array&&x.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(suffix,StringComparison.Ordinal)==true);
  if(materials.TryGetValue(material,out var m)&&(tarOn&&Parent(m,"/Vampire_C_Eye_TarGlide_Radial")||Parent(m,"/Vampire_E_Trail")||Parent(m,"/Vampire_E_Trail_B")||Parent(m,"/Vampire_X_Swirl")||Parent(m,"/Vampire_C_Swirl"))
   &&TexturePath(m,"TextureA") is { } a&&TexturePath(m,"TextureB") is { } b&&TexturePath(m,"TextureC") is { } c)
  {
   double S(string n,double f)=>Scalar(m,n)??f;double[] Tex(string x)=>[S($"Texture{x}Utile",1),S($"Texture{x}Vtile",1),S($"Texture{x}UOffset",0),S($"Texture{x}VOffset",0),S($"Texture{x}UScoll",0),S($"Texture{x}VScoll",0),S($"Texture{x}Pwr",1),S($"Texture{x}Multiply",1)];
   var ct=Tex("C");ct[4]=Scalar(m,"TextureCPwr_Alpha")??ct[6];ct[5]=Scalar(m,"TextureCMultiply_Alpha")??ct[7];var swirl=m.GetProperty("chain").EnumerateArray().Any(x=>Text(x,"path")?.EndsWith("_Swirl",StringComparison.Ordinal)==true);
   bool opaque;try{using var stream=OpenTexture(c);var bmp=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);var px=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(px,bmp.PixelWidth*4,0);opaque=true;for(var i=3;i<px.Length;i+=4)if(px[i]<250){opaque=false;break;}}
   catch(Exception x) when(pinnedAssets is null&&(x is IOException or NotSupportedException or InvalidOperationException or FileFormatException)){opaque=false;}
   var tar=Parent(m,"/Vampire_C_Eye_TarGlide_Radial");
   result=new(a,b,c,opaque,Tex("A"),Tex("B"),ct,Color(m,"Color",out _)??new(0,0,0),Color(m,"ColorB",out _)??new(0,0,0),swirl,tar,tar?[S("TextureCUScoll",0),S("TextureCVScoll",0)]:null);
  }
  return trails.GetOrAdd(key,result);
 }
 internal string? TexturePath(JsonElement material,string name){var t=Field(Field(material,"textures"),name);return Text(t,"file") is { } f?TextureFile(f):null;}
 static double Max(VfxNode p,string name)
 {var d=Field(p,name);var t=Field(d,"Table");var v=Field(t,"Values");if(v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()>0)return v.EnumerateArray().Max(x=>x.GetDouble());return Num(d,"MaxValue",Num(d,"Constant",0));}
 // Hash noise in [0,1) per (seed, emitter, particle, stream). Native random state is not recorded; this is the reconstructed stream.
 internal static double Unit(int seed,int emitter,long particle,int stream)
 {unchecked{ulong v=(ulong)(uint)seed*0x9E3779B97F4A7C15UL^(ulong)(uint)emitter*0xC2B2AE3D27D4EB4FUL^(ulong)particle*0x165667B19E3779F9UL^(ulong)(uint)stream*0x27D4EB2F165667C5UL;v^=v>>33;v*=0xff51afd7ed558ccdUL;v^=v>>33;v*=0xc4ceb9fe1a85ec53UL;v^=v>>33;return(v>>11)*(1.0/9007199254740992.0);}}
 // Cooked FRawDistribution lookup tables: Op1 = value per entry, Op2 = min/max per entry (SubEntryStride), Op3 = min or max per
 // entry (RDO_Extreme: one random choice for the whole value), sampled at (t-bias)*scale. A table without layout fields is the baked
 // constant (width values) or uniform (2*width values) form. Vector lock flags (EDVLF_XY/XZ/YZ/XYZ = 1..4) make locked axes share one
 // random value; unlocked axes each take their own reconstructed random value. A distribution the cook did not bake (no values, or
 // EntryCount 0) is evaluated from its exported Distribution object (bundle field Resolved), as UE does at runtime.
 internal static double[]? Dist(VfxNode props,string name,double time,double random,int width=1)
 {
  var d=Field(props,name);if(d.ValueKind!=JsonValueKind.Object)return null;var t=d.Worked(static n=>new DistTable(n));var lockFlag=(int)(t.Lock??(width==1?4:0));
  if(t.Unbaked&&t.Resolved.ValueKind==JsonValueKind.Object)return Resolved(t.Resolved,time,width,random,lockFlag);
  if(t.Values is not { } values)
  {
   if(width==1&&d.TryGetProperty("MinValue",out var mn)&&d.TryGetProperty("MaxValue",out var mx))return[mn.GetDouble()+(mx.GetDouble()-mn.GetDouble())*random];
   if(width==3&&d.TryGetProperty("MinValueVec",out var a)&&d.TryGetProperty("MaxValueVec",out var b)){var lo=Vec(a);var hi=Vec(b);return[lo.X+(hi.X-lo.X)*Rand(0,random,lockFlag),lo.Y+(hi.Y-lo.Y)*Rand(1,random,lockFlag),lo.Z+(hi.Z-lo.Z)*Rand(2,random,lockFlag)];}
   if(width==1&&d.TryGetProperty("Constant",out var k)&&k.ValueKind==JsonValueKind.Number)return[k.GetDouble()];
   return null;
  }
  var result=new double[width];
  if(!t.HasCount)
  {
   if(values.Length>=2*width&&values.Length<3*width){for(var axis=0;axis<width;axis++)result[axis]=values[axis]+(values[width+axis]-values[axis])*Rand(axis,random,lockFlag);return result;}
   for(var axis=0;axis<width;axis++)result[axis]=values[Math.Min(axis,values.Length-1)];return result;
  }
  var count=t.Count;var stride=(int)(t.Stride??width);var op=t.Op;var sub=(int)(t.Sub??width);
  if(count<=0||stride<=0||values.Length<count*stride)return null;var index=Math.Clamp((time-t.Bias)*t.Scale,0,count-1);var i=(int)Math.Floor(index);var j=Math.Min(count-1,i+1);var f=index-i;var extreme=random>.5;
  for(var axis=0;axis<width;axis++){var ax=Math.Min(axis,stride-1);var r=Rand(axis,random,lockFlag);double S(int row){var a=values[row*stride+ax];return op==2&&sub+ax<stride?a+(values[row*stride+sub+ax]-a)*r:op==3&&sub+ax<stride?(extreme?values[row*stride+sub+ax]:a):a;}result[axis]=S(i)+(S(j)-S(i))*f;}
  return result;
 }
 // The random value of one axis: locked axes share theirs.
 static double Rand(int axis,double random,int lockFlag)=>axis==0||lockFlag==4||lockFlag==1&&axis==1||lockFlag==2&&axis==2?random:lockFlag==3&&axis==2?Rand(1,random,lockFlag):(random*(7.31+axis*3.17)+axis*.381)%1;
 // An unbaked distribution's Distribution object: constants, uniform ranges, constant/uniform InterpCurves and particle parameters.
 // A particle parameter is an instance value the blueprint sets at runtime (not recorded): its Constant fallback applies, mapped by
 // ParamMode as UDistributionFloatParameterBase does (Direct as is; Normal/Abs through the Min/Max input-to-output range).
 static double[]? Resolved(VfxNode resolved,double time,int width,double random,int lockFlag)
 {
  double rand(int axis)=>Rand(axis,random,lockFlag);
  var p=Field(resolved,"Properties");var result=new double[width];
  static double Axis(VfxNode v,int i)=>v.ValueKind==JsonValueKind.Number?v.GetDouble():Num(v,i==0?"X":i==1?"Y":"Z");
  switch(Text(resolved,"Type"))
  {
   case "DistributionFloatConstant":case "DistributionVectorConstant":{var c=Field(p,"Constant");for(var i=0;i<width;i++)result[i]=Axis(c,i);return result;}
   case "DistributionFloatUniform":case "DistributionVectorUniform":{var lo=Field(p,"Min");var hi=Field(p,"Max");for(var i=0;i<width;i++)result[i]=Axis(lo,i)+(Axis(hi,i)-Axis(lo,i))*rand(i);return result;}
   case "DistributionFloatConstantCurve":case "DistributionVectorConstantCurve":{var points=Field(Field(p,"ConstantCurve"),"Points");for(var i=0;i<width;i++){var a=i;result[i]=Curve(points,time,v=>Axis(v,a));}return result;}
   case "DistributionFloatUniformCurve":{var points=Field(Field(p,"ConstantCurve"),"Points");var lo=Curve(points,time,v=>Num(v,"X"));var hi=Curve(points,time,v=>Num(v,"Y"));for(var i=0;i<width;i++)result[i]=lo+(hi-lo)*rand(0);return result;}
   case "DistributionVectorUniformCurve":{var points=Field(Field(p,"ConstantCurve"),"Points");for(var i=0;i<width;i++){var a=i;var lo=Curve(points,time,v=>Axis(Field(v,"v2"),a));var hi=Curve(points,time,v=>Axis(Field(v,"v1"),a));result[i]=lo+(hi-lo)*rand(i);}return result;}
   case "DistributionFloatParticleParameter":
   {
    var v=Num(p,"Constant");var mode=Text(p,"ParamMode")??"";if(mode.EndsWith("DPM_Abs",StringComparison.Ordinal))v=Math.Abs(v);
    if(!mode.EndsWith("DPM_Direct",StringComparison.Ordinal)){var mi=Num(p,"MinInput");var ma=Num(p,"MaxInput",1);var mo=Num(p,"MinOutput");var mx=Num(p,"MaxOutput",1);v=mo+(Math.Clamp(v,mi,Math.Max(mi,ma))-mi)*(ma<=mi?0:(mx-mo)/(ma-mi));}
    for(var i=0;i<width;i++)result[i]=v;return result;
   }
  }
  return null;
 }
 // FInterpCurve evaluation: clamped outside the keys; within a segment the left key's mode decides (constant holds, linear lerps,
 // the curve modes are a cubic Hermite through the stored tangents, scaled by the segment length).
 internal static double Curve(VfxNode points,double x,Func<VfxNode,double> axis)
 {
  if(points.ValueKind!=JsonValueKind.Array||points.GetArrayLength()==0)return 0;var k=points.EnumerateArray();
  double In(int i)=>Num(k[i],"InVal");double Out(int i)=>axis(Field(k[i],"OutVal"));
  if(k.Length==1||x<=In(0))return Out(0);if(x>=In(k.Length-1))return Out(k.Length-1);
  var s=0;while(x>=In(s+1))s++;var diff=In(s+1)-In(s);var mode=Text(k[s],"InterpMode")??"CIM_Linear";
  if(diff<=0||mode.EndsWith("CIM_Constant",StringComparison.Ordinal))return Out(s);var a=(x-In(s))/diff;
  if(mode.EndsWith("CIM_Linear",StringComparison.Ordinal))return Out(s)+(Out(s+1)-Out(s))*a;
  var t0=axis(Field(k[s],"LeaveTangent"))*diff;var t1=axis(Field(k[s+1],"ArriveTangent"))*diff;var a2=a*a;var a3=a2*a;
  return(2*a3-3*a2+1)*Out(s)+(a3-2*a2+a)*t0+(a3-a2)*t1+(-2*a3+3*a2)*Out(s+1);
 }
 static Vector3D V3(double[]? v,Vector3D fallback)=>v is null?fallback:new(v[0],v.Length>1?v[1]:v[0],v.Length>2?v[2]:v[0]);
 // Particle births of one loop: rate curves integrated over emitter time (birth j at cumulative count j+1), plus bursts. An emitter
 // with zero duration never loops: its rate is constant (sampled at emitter time 0) and its bursts fire once.
 IEnumerable<(long Id,double Birth)> Births(Emitter e,int seed,int loop,double loopStart,double within,double lookback,int cap,bool rate)
 {
  var D=e.Duration;var count=0;var start=Math.Max(0,within-lookback);
  if(rate&&Bool(e.Spawn,"bProcessSpawnRate",true)&&Field(e.Spawn,"Rate").ValueKind==JsonValueKind.Object)
  {
   // Cascade samples the rate at the emitter time in seconds (within the loop; unbounded for a zero-duration emitter)
   const double dt=RateStep;var steps=(int)Math.Min(MostRateSteps,Math.Ceiling(within/dt));
   if(steps>0)
   {
    var rates=e.Spawn.Worked(static n=>new RateSteps(n));var known=rates.Until(steps-1);var first=Math.Clamp((int)(start/dt)-2,0,steps-1);var cumulative=known.Counted[first];var next=known.Next[first];var ra=known.Rate[first];
    for(var s=first;s<steps&&count<cap;s++)
    {
     var a=s*dt;var b=Math.Min(within,(s+1)*dt);var rb=s==steps-1?Math.Max(0,rates.At(b)):known.Rate[s+1];var seg=(ra+rb)*.5*(b-a);
     while(next+1<=cumulative+seg&&count<cap){var need=next+1-cumulative;var tt=seg<=0?a:a+(b-a)*need/seg;if(tt>within)break;if(tt>=start){yield return(loop*1_000_000L+next,loopStart+tt);count++;}next++;}
     cumulative+=seg;ra=rb;
    }
    // Past the counted steps an endless emitter (a map's own steam) goes on at the rate its curve ended with.
    if(steps==MostRateSteps&&within>steps*dt&&ra>0)
    {
     var end=steps*dt;for(var j=Math.Max(next,(long)Math.Floor(cumulative+ra*Math.Max(0,start-end))-1);count<cap;j++){var tt=end+(j+1-cumulative)/ra;if(tt>within)break;if(tt>=start){yield return(loop*1_000_000L+j,loopStart+tt);count++;}}
    }
   }
  }
  if(Field(e.Spawn,"BurstList").ValueKind==JsonValueKind.Array&&Bool(e.Spawn,"bProcessBurstList",true))
  {
   var scale=Dist(e.Spawn,"BurstScale",0,.5)?[0]??1;var b=0;
   foreach(var burst in e.Spawn.GetProperty("BurstList").EnumerateArray())
   {
    var bt=Num(burst,"Time")*(double.IsPositiveInfinity(D)?0:D);if(bt>within||bt<start-1e-9){b++;continue;}var n=(int)Num(burst,"Count");var low=(int)Num(burst,"CountLow",-1);if(low>=0&&low<n)n=low+(int)(Unit(seed,e.Index,loop*1000+b,11)*(n-low+1));n=(int)Math.Round(n*scale);
    for(var k=0;k<n&&count<cap;k++){yield return(loop*1_000_000L+500_000+b*1000+k,loopStart+bt);count++;}b++;
   }
  }
 }
 // ParticleModuleSpawnPerUnit: one particle each time the owner has moved UnitScalar/SpawnPerUnit centimetres since activation
 // (tracked across loops, as the module's distance accumulator is). Ribbons with bSpawnInitialParticle also start with one at 0.
 IEnumerable<(long Id,double Birth)> UnitBirths(Emitter e,VfxNode module,Func<double,Point3D> path,double from,double to,int cap)
 {
  var p=Props(module);var unit=Num(p,"UnitScalar",50)/Math.Max(1e-6,Dist(p,"SpawnPerUnit",0,.5)?[0]??1);var count=0;
  if(e.Kind=="ribbon"&&Bool(Props(e.TypeData),"bSpawnInitialParticle")&&from<=0){yield return(299_999,0);count++;}
  const double dt=1/240d;var steps=(int)Math.Min(40000,Math.Ceiling(to/dt));double dist=0;long k=0;var prev=path(0);var last=0.0;
  for(var i=1;i<=steps&&count<cap;i++)
  {
   var tt=Math.Min(to,i*dt);var cur=path(tt);var seg=(cur-prev).Length;
   while(seg>1e-9&&dist+seg>=(k+1)*unit&&count<cap){var bt=last+(tt-last)*((k+1)*unit-dist)/seg;if(bt>=from){yield return(300_000+k,bt);count++;}k++;}
   dist+=seg;prev=cur;last=tt;
  }
 }
 // Every live particle of a system `age` seconds after activation. Activation ends at `stopAge` (deactivation): no new spawns,
 // infinite-lifetime particles end there. Positions are emitter-local; callers place them with the owner transform at birth
 // (world-space emitters) or now (local-space emitters).
 // ally: the viewer's relation to the effect's owner (TeamColor modules; null = unknown). frame: the owner transform at a system age
 // (owner velocity for VelocityInheritParent; also gives `path` when that is not passed).
 internal List<Particle> Evaluate(ParticleSystemData system,double age,int seed,double stopAge=double.PositiveInfinity,int maxPerEmitter=400,Func<double,Point3D>? path=null,bool? ally=null,Func<double,Matrix3D>? frame=null,bool fixedWorldMotion=false)
 {
  var output=new List<Particle>();if(age<0)return output;path??=frame is null?null:s=>frame(s).Transform(new Point3D());fixedWorldMotion&=FixedWorldMotionOn;
  foreach(var e in system.Emitters)
  {
   if(e.Kind=="unsupported"||e.Decal&&LookFor(e.Material,EffectLooks.Way.Mesh) is null||InAuditContext&&LookupDriven(e)&&LookFor(e.Material,EffectLooks.WayOf(e.Kind)) is null)continue;
   // Drawn with the game's own shader, a sprite or trail needs no picture of ours, and the sheet of pictures is cut by that shader.
   var surface=e.Kind!="mesh"&&LookFor(e.Material,EffectLooks.WayOf(e.Kind)) is not null?null:TeamTint(e,e.Kind is "sprite" or "ribbon" or "beam"?SpriteSurfaceFor(e.Material):SurfaceFor(e.Material),ally);var t=age-e.Delay;if(t<0)continue;var lookback=e.MaxLife>0?e.MaxLife:double.PositiveInfinity;var count=0;var first=output.Count;
   void Add(long id,double birth,double loopStart,(Point3D Position,Vector3D Velocity)? at=null)
   {
    if(count>=maxPerEmitter)return;var p=Spawned(system,e,surface,seed,id,birth,loopStart,t,stopAge,maxPerEmitter,path,ally,frame,at,fixedWorldMotion);
    if(p is null||(e.KillOnDeactivate&&KillOnDeactivateOn||double.IsPositiveInfinity(p.Life))&&age>=stopAge)return;output.Add(p);count++;
   }
   foreach(var (id,birth,loopStart) in EmitterBirths(e,seed,t,stopAge,lookback,maxPerEmitter,path,()=>count>=maxPerEmitter))Add(id,birth,loopStart);
   foreach(var (id,sysTime,at) in EventSpawns(system,e,age,seed,stopAge,maxPerEmitter,path,ally,frame,fixedWorldMotion:fixedWorldMotion)){if(count>=maxPerEmitter)break;var (birth,loopStart)=EmitterTimeAt(e,sysTime);Add(id,birth,loopStart,at);}
   // LocationEmitterDirect: the i-th live particle sits on the i-th live particle of the named emitter (location and velocity, every
   // update). Cascade indexes its active-particle array, which a death reorders; spawn order stands in for that order (inferred).
   if(e.Modules.FirstOrDefault(m=>ModuleType(m)=="ParticleModuleLocationEmitterDirect") is {ValueKind:JsonValueKind.Object} direct&&system.Emitters.FirstOrDefault(x=>!ReferenceEquals(x,e)&&x.Name==Text(Props(direct),"EmitterName")) is { } leader)
   {
    var lead=Evaluate(new(system.Path,[leader],0),age,seed,stopAge,maxPerEmitter,path,ally,frame,fixedWorldMotion).OrderByDescending(x=>x.Age).ThenBy(x=>x.Id).ToList();
    var mine=Enumerable.Range(first,output.Count-first).OrderByDescending(i=>output[i].Age).ThenBy(i=>output[i].Id).ToList();
    for(var k=0;k<mine.Count&&k<lead.Count;k++)output[mine[k]]=output[mine[k]] with{Position=lead[k].Position,Drift=lead[k].Drift,Velocity=lead[k].Velocity};
   }
   // Beam2 MaxBeamCount: a new beam spawns only while fewer are live, so the earliest-born live beams are the ones that exist.
   if(e.Kind=="beam"){var max=Math.Max(1,(int)Num(Props(e.TypeData),"MaxBeamCount",1));var live=output.GetRange(first,output.Count-first).OrderByDescending(p=>p.Age).ThenBy(p=>p.Id).Take(max).ToList();output.RemoveRange(first,output.Count-first);output.AddRange(live);}
  }
  return output;
 }
 // An emitter's own particle births up to emitter time t (SpawnPerUnit along the owner path, then rate and bursts loop by loop), those
 // that can still be alive within `lookback` seconds; `full` stops the loop walk once the caller holds enough particles.
 IEnumerable<(long Id,double Birth,double LoopStart)> EmitterBirths(Emitter e,int seed,double t,double stopAge,double lookback,int cap,Func<double,Point3D>? path,Func<bool> full)
 {
  var once=double.IsPositiveInfinity(e.Duration);var period=once?double.PositiveInfinity:e.DelayFirstLoopOnly||e.Delay<=0?e.Duration:e.Duration+e.Delay;
  var lastLoop=once?0:(int)Math.Floor(t/period);if(e.Loops>0)lastLoop=Math.Min(lastLoop,e.Loops-1);
  var perUnit=e.Modules.FirstOrDefault(m=>Text(m,"type")=="ParticleModuleSpawnPerUnit");var unitSpawn=perUnit.ValueKind==JsonValueKind.Object&&path is not null;
  var rate=!unitSpawn||Bool(Props(perUnit),"bProcessSpawnRate",true)&&!Bool(Props(perUnit),"bIgnoreSpawnRateWhenMoving");
  if(unitSpawn){var end=Math.Min(t,stopAge-e.Delay);if(end>0)foreach(var (id,birth) in UnitBirths(e,perUnit,s=>path!(s+e.Delay),double.IsInfinity(lookback)?0:Math.Max(0,t-lookback),end,cap))yield return(id,birth,0);}
  var firstLoop=once||double.IsInfinity(lookback)?0:Math.Max(0,(int)Math.Floor((t-lookback)/period)-1);
  for(var loop=firstLoop;loop<=lastLoop&&!full();loop++)
  {
   var loopStart=once?0:loop*period;var within=Math.Min(t-loopStart,e.Duration);if(within<0)continue;var spawnEnd=Math.Min(within,stopAge-e.Delay-loopStart);if(spawnEnd<0)continue;
   foreach(var (id,birth) in Births(e,seed,loop,loopStart,spawnEnd,double.IsInfinity(lookback)?double.PositiveInfinity:lookback+(within-spawnEnd),cap,rate))yield return(id,birth,loopStart);
  }
 }
 // The emitter time (and its loop start) at a system age.
 static (double Birth,double LoopStart) EmitterTimeAt(Emitter e,double sysTime)
 {
  var et=sysTime-e.Delay;if(double.IsPositiveInfinity(e.Duration))return(et,0);var period=e.DelayFirstLoopOnly||e.Delay<=0?e.Duration:e.Duration+e.Delay;
  var loop=Math.Max(0,(int)Math.Floor(et/period));if(e.Loops>0)loop=Math.Min(loop,e.Loops-1);return(et,loop*period);
 }
 // One particle of emitter e born at emitter time `birth` (its loop starting at loopStart), as it is at emitter time t: its spawn
 // context (LocationEmitter source, owner velocity for VelocityInheritParent) and, for event spawns, the event location/velocity.
 Particle? Spawned(ParticleSystemData system,Emitter e,Surface? surface,int seed,long id,double birth,double loopStart,double t,double stopAge,int max,Func<double,Point3D>? path,bool? ally,Func<double,Matrix3D>? frame,(Point3D Position,Vector3D Velocity)? at=null,bool fixedWorldMotion=false)
 {
  var a=t-birth;if(a<0)return null;var sysBirth=birth+e.Delay;var once=double.IsPositiveInfinity(e.Duration);
  // LocationEmitter: each particle spawns at a live particle of the named emitter of the same system (Random or Sequential pick);
  // VelocityInheritParent: the owner's velocity when the particle spawns (needs the owner frame).
  var fromEmitter=e.Modules.FirstOrDefault(m=>ModuleType(m)=="ParticleModuleLocationEmitter");var source=fromEmitter.ValueKind==JsonValueKind.Object?system.Emitters.FirstOrDefault(x=>!ReferenceEquals(x,e)&&x.Name==Text(Props(fromEmitter),"EmitterName")):null;
  var inherit=frame is not null&&e.Modules.Any(m=>ModuleType(m)=="ParticleModuleVelocityInheritParent");
  var spawnSource=source is null?null:SourceParticle(system,source,fromEmitter,sysBirth,seed,stopAge,max,path,ally,frame,Unit(seed,e.Index,id,33),id,fixedWorldMotion);
  return Sample(e,surface,seed,id,a,birth-loopStart,once?t:Math.Min(e.Duration,t-loopStart),inherit?ParentVelocity(frame!,sysBirth):null,spawnSource,frame,sysBirth,at,ally,fixedWorldMotion);
 }
 // ParticleModuleEventReceiverSpawn, for spawn and death events: every event of its type (EventGeneratorType; unset = any) that an
 // EventGenerator entry of another emitter of the system reports under the receiver's EventName (the entry's CustomName) spawns
 // SpawnCount particles at the event location (bUsePSysLocation: the system origin), with the event velocity times
 // InheritVelocityScale when bInheritVelocity, as forced spawns, started before the receiver's spawn modules run. A generator
 // reports a spawn event per spawned particle and a death event per particle its lifetime kills (before deactivation), every
 // Frequency-th one when Frequency > 1. Locations pass between emitters in simulation space unconverted, as UE passes them (placed
 // through the owner transform for world space). Event-born generators report too, bounded to four generations as the Iso evaluator
 // did; SpawnCount is rounded and collision events are not simulated (no scene collision). Seekable: the events of a
 // given age are recomputed from the generator's births.
 internal IEnumerable<(long Id,double SysTime,(Point3D Position,Vector3D Velocity) At)> EventSpawns(ParticleSystemData system,Emitter receiver,double age,int seed,double stopAge,int cap,Func<double,Point3D>? path,bool? ally,Func<double,Matrix3D>? frame,int depth=0,double? since=null,bool fixedWorldMotion=false)
 {
  var results=new List<(long,double,(Point3D,Vector3D))>();if(depth>3)return results;
  var modules=receiver.Modules.Where(m=>ModuleType(m)=="ParticleModuleEventReceiverSpawn").ToArray();if(modules.Length==0)return results;
  var receiverLife=receiver.MaxLife>0?receiver.MaxLife:double.PositiveInfinity;if(since is { } firstBirth)receiverLife=Math.Max(receiverLife,age-firstBirth);
  foreach(var g in system.Emitters)
  {
   if(ReferenceEquals(g,receiver)||g.Kind=="unsupported")continue;
   var entries=g.Modules.Where(m=>ModuleType(m)=="ParticleModuleEventGenerator").SelectMany(m=>Field(Props(m),"Events") is {ValueKind:JsonValueKind.Array} list?list.EnumerateArray():Enumerable.Empty<VfxNode>()).ToArray();if(entries.Length==0)continue;
   for(var mi=0;mi<modules.Length;mi++)
   {
    var rp=Props(modules[mi]);var wanted=Text(rp,"EventGeneratorType")??"EPET_Any";var name=Text(rp,"EventName")??"None";
    foreach(var death in new[]{false,true})
    {
     var kind=death?"EPET_Death":"EPET_Spawn";if(!wanted.EndsWith("EPET_Any",StringComparison.Ordinal)&&!wanted.EndsWith(kind,StringComparison.Ordinal))continue;
     foreach(var entry in entries.Where(x=>(Text(x,"Type")??"").EndsWith(kind,StringComparison.Ordinal)&&(Text(x,"CustomName")??"None")==name))
     {
      var frequency=(int)Num(entry,"Frequency");var gLife=g.MaxLife>0?g.MaxLife:double.PositiveInfinity;
      // generator births whose events can still have live receiver particles (from activation when every Frequency-th one counts)
      var from=frequency>1||double.IsInfinity(receiverLife)||death&&double.IsInfinity(gLife)?0:Math.Max(0,age-receiverLife-(death?gLife:0));var gt=age-g.Delay;if(gt<0)continue;
      var births=EmitterBirths(g,seed,gt,stopAge,gt-(from-g.Delay),4000,path,()=>false).Select(b=>(b.Id,b.Birth,b.LoopStart,At:((Point3D Position,Vector3D Velocity)?)null)).ToList();
      foreach(var eventBirth in EventSpawns(system,g,age,seed,stopAge,cap,path,ally,frame,depth+1,from,fixedWorldMotion))
      {var et=EmitterTimeAt(g,eventBirth.SysTime);births.Add((eventBirth.Id,et.Birth,et.LoopStart,eventBirth.At));}
      births=births.Where(b=>b.Birth+g.Delay>=from-1e-9).OrderBy(b=>b.Birth).ThenBy(b=>b.Id).ToList();
      var events=new List<(long Id,double Time,Particle P,double Rel)>();
      foreach(var (id,birth,loopStart,context) in births)
      {
       var born=Spawned(system,g,null,seed,id,birth,loopStart,birth,stopAge,cap,path,ally,frame,context,fixedWorldMotion);if(born is null)continue;
       if(!death){events.Add((id,birth+g.Delay,born,0));continue;}
       if(double.IsPositiveInfinity(born.Life))continue;var dies=birth+born.Life;if(dies+g.Delay>age||dies+g.Delay>=stopAge)continue;
       var dying=Spawned(system,g,null,seed,id,birth,loopStart,dies-1e-6,stopAge,cap,path,ally,frame,context,fixedWorldMotion);if(dying is not null)events.Add((id,dies+g.Delay,dying,1));
      }
      if(death)events=events.OrderBy(x=>x.Time).ThenBy(x=>x.Id).ToList();
      for(var k=0;k<events.Count;k++)
      {
       var (gid,te,gp,rel)=events[k];if(frequency>1&&(k+1)%frequency!=0)continue;if(te>age||te<age-receiverLife||te>=stopAge)continue;
       var et=EmitterTimeAt(receiver,te);double R(int stream)=>Unit(seed,receiver.Index,gid*4+(death?2:0)+mi,stream);
       var n=(int)Math.Round(Dist(rp,"SpawnCount",Bool(rp,"bUseParticleTime")?rel:et.Birth-et.LoopStart,R(70))?[0]??0);if(n<=0)continue;
       // the event location in the generator's simulation space, then in the receiver's (world-space particles live in their birth frame)
       var at=gp.Position+gp.Drift;var v=gp.Velocity;
       if(!g.LocalSpace&&frame is not null){var b=frame(te-gp.Age);at=b.Transform(at);b.OffsetX=b.OffsetY=b.OffsetZ=0;v=b.Transform(v);}
       if(Bool(rp,"bUsePSysLocation"))at=receiver.LocalSpace||frame is null?new Point3D():frame(te).Transform(new Point3D());
       if(!receiver.LocalSpace&&frame is not null&&frame(te) is var f&&f.HasInverse){f.Invert();at=f.Transform(at);f.OffsetX=f.OffsetY=f.OffsetZ=0;v=f.Transform(v);}
       var inherit=Bool(rp,"bInheritVelocity")?V3(Dist(rp,"InheritVelocityScale",Bool(rp,"bUseParticleTime")?rel:et.Birth-et.LoopStart,R(71),3),new(1,1,1)):default;
       for(var j=0;j<n&&j<64;j++)
       {
        // Preserve first-generation IDs; mix chained IDs into a bounded range so repeated multiplication cannot overflow.
        var eventId=gid<8_000_000_000_000L?8_000_000_000_000L+(long)g.Index*100_000_000_000L+gid*256+(death?128:0)+mi*64+j:
         9_000_000_000_000L+(long)(unchecked((ulong)gid*11400714819323198485UL^(ulong)(g.Index*4096+mi*128+j+(death?64:0)))%1_000_000_000_000UL);
        results.Add((eventId,te,(at,new Vector3D(v.X*inherit.X,v.Y*inherit.Y,v.Z*inherit.Z))));
       }
       if(results.Count>=cap)return results;
      }
     }
    }
   }
  }
  return results;
 }
 // The source particle a LocationEmitter spawn copies: the named emitter's live particles at the spawn time in spawn order, picked at
 // random (ELESM_Random, the default) or sequentially (ELESM_Sequential: the next index per spawn, wrapping; the spawn ordinal is
 // taken from the particle's spawn id). Positions are used in the source's own emitter frame (both frames coincide at the owner).
 (Point3D Position,Vector3D Velocity,double Rotation)? SourceParticle(ParticleSystemData system,Emitter source,VfxNode module,double sysBirth,int seed,double stopAge,int max,Func<double,Point3D>? path,bool? ally,Func<double,Matrix3D>? frame,double random,long id,bool fixedWorldMotion)
 {
  var live=Evaluate(new(system.Path,[source],0),sysBirth,seed,stopAge,max,path,ally,frame,fixedWorldMotion).OrderByDescending(x=>x.Age).ThenBy(x=>x.Id).ToList();if(live.Count==0)return null;
  var sequential=(Text(Props(module),"SelectionMethod")??"").EndsWith("ELESM_Sequential",StringComparison.Ordinal);var ordinal=id%1000;
  var pick=live[sequential?(int)((ordinal+1)%live.Count):Math.Min(live.Count-1,(int)(random*live.Count))];return(pick.Position+pick.Drift,pick.Velocity,pick.Rotation);
 }
 // The owner's velocity at a system age (backward difference over one 60 Hz tick, as the component's per-tick velocity; zero at
 // activation), in the emitter frame at that time: local-space particles live in it, and world-space ones are kept in the frame of
 // their birth (UE adds the world velocity; placed through the birth transform it is the same).
 static Vector3D ParentVelocity(Func<double,Matrix3D> frame,double at)
 {
  const double h=1/60d;if(at<=0)return default;var m=frame(at);var v=(m.Transform(new Point3D())-frame(Math.Max(0,at-h)).Transform(new Point3D()))/Math.Min(h,at);
  m.OffsetX=m.OffsetY=m.OffsetZ=0;if(m.HasInverse){m.Invert();v=m.Transform(v);}return v;
 }
 // ParticleModuleTeamColor (VALORANT's module): writes the viewer-relation colour into the material vector parameter it names
 // (BaseColor for the owner's team, DefaultEnemyColor for enemies; the colour-blind enemy and DefenderColor variants are not used).
 // Applied where that parameter is the translated tint; an unknown relation keeps the material's default. The mapping is inferred
 // from the property names: the module's code and the material graph are not exported.
 internal static Surface? TeamTint(Emitter e,Surface? surface,bool? ally)
 {
  if(surface?.TintParameter is not { } tint||ally is null)return surface;
  foreach(var m in e.Modules)if(ModuleType(m)=="ParticleModuleTeamColor"&&Props(m) is var p&&string.Equals(Text(p,"MaterialParameter"),tint,StringComparison.OrdinalIgnoreCase)&&Field(p,ally.Value?"BaseColor":"DefaultEnemyColor") is {ValueKind:JsonValueKind.Object} c)
   return surface with{Tint=new(Num(c,"R"),Num(c,"G"),Num(c,"B"))};
  return surface;
 }
 // Update-phase motion modules without a closed form (velocity/acceleration curves over life, point attractors, direct locations,
 // source movement): an emitter using any of them has its motion stepped instead (see Step).
 static readonly HashSet<string> Stepped=["ParticleModuleVelocityOverLifetime","ParticleModuleAccelerationOverLifetime","ParticleModuleAttractorPoint","ParticleModuleLocationDirect","ParticleModuleSourceMovement"];
 // Motion modules replayed by the stepped path, in module order.
 static readonly HashSet<string> Motion=[..Stepped,"ParticleModuleAcceleration","ParticleModuleAccelerationConstant","ParticleModuleAccelerationDrag"];
 // Mesh rotation-rate modules replayed by the stepped spin (see Spin).
 static readonly HashSet<string> SpinModules=["ParticleModuleMeshRotationRateOverLife","ParticleModuleMeshRotationRateMultiplyLife"];
 // Module types the evaluator applies (seeded variants included through ModuleType).
 internal static readonly IReadOnlySet<string> EvaluatedModules=new HashSet<string>([..Motion,..SpinModules,"ParticleModuleLifetime","ParticleModuleSize","ParticleModuleSizeMultiplyLife","ParticleModuleSizeScale","ParticleModuleSizeScaleBySpeed","ParticleModuleColor","ParticleModuleColorOverLife","ParticleModuleColorScaleOverLife","ParticleModuleLocation","ParticleModuleLocationPrimitiveSphere","ParticleModuleLocationPrimitiveCylinder","ParticleModuleLocationPrimitiveTriangle","ParticleModuleLocationWorldOffset","ParticleModuleLocationEmitter","ParticleModuleLocationEmitterDirect","ParticleModuleVelocity","ParticleModuleVelocityCone","ParticleModuleVelocityInheritParent","ParticleModuleRotation","ParticleModuleRotationRate","ParticleModuleRotationRateMultiplyLife","ParticleModuleMeshRotation","ParticleModuleMeshRotationRate","ParticleModuleSubUV","ParticleModuleSubUVMovie","ParticleModuleCameraOffset","ParticleModulePivotOffset","ParticleModuleOrientationAxisLock","ParticleModuleOrbit","ParticleModuleSpawnPerUnit","ParticleModuleTeamColor","ParticleModuleMeshMaterial","ParticleModuleEventReceiverSpawn"]);
 // Module types that are known and need nothing from this evaluator, with the reason (the coverage survey reports them as such).
 internal static readonly IReadOnlyDictionary<string,string> NoEffectModules=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["ParticleModuleOutlineMode"]="VALORANT ally/enemy outline mode: no outline pass here",
  ["ParticleModulePreciseLifetime"]="VALORANT module with no properties set; lifetimes here are already exact (continuous time; inferred from the name)",
  // the source skeletal mesh is the BoneSocketActor instance parameter (blueprint script, not recorded) or a skeletal mesh on the
  // owner; without one UE leaves the spawn location unchanged, as here
  ["ParticleModuleLocationBoneSocket"]="no skeletal mesh bound: UE leaves the spawn location unchanged, as here",
 };
 // Module types the evaluator applies whose output only the material graph reads, with what of it the translated materials use.
 internal static readonly IReadOnlyDictionary<string,string> MaterialFedModules=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["ParticleModuleParameterDynamic"]="values evaluated exactly; the translated material uses only an engine FlipBook AnimPhase, the other slots feed the unexported graph",
 };
 // ParticleModuleMeshMaterial: the material a mesh emitter's MeshMaterials list gives the mesh's section-th section (it takes precedence over
 // the TypeDataMesh bOverrideMaterial emitter material and the mesh's own section material); null when the list has none for it.
 internal static string? MeshMaterialOverride(Emitter e,int section)
 {
  foreach(var m in e.Modules)if(ModuleType(m)=="ParticleModuleMeshMaterial"&&Field(Props(m),"MeshMaterials") is {ValueKind:JsonValueKind.Array} list&&section<list.GetArrayLength()&&Package(Text(list[section],"ObjectPath")) is { } material)return material;
  return null;
 }
 // The required module's draw limit (asset defaults: bUseMaxDrawCount true, MaxDrawCount 500; zero or less draws every particle).
 internal static int MaxDrawCount(Emitter e)=>!Bool(e.Required,"bUseMaxDrawCount",true)?int.MaxValue:(int)Num(e.Required,"MaxDrawCount",500) is var n&&n>0?n:int.MaxValue;
 // ef = the particle's spawn time in emitter seconds (spawn-module distributions); now = the current emitter time in seconds
 // (update modules with bEmitterTime); rel = age / lifetime (over-life modules). parentVelocity: the owner's velocity at spawn
 // (VelocityInheritParent); source: the particle a LocationEmitter spawn copies (position, velocity, rotation in radians); frame and
 // sysBirth: the owner transform by system age and the particle's birth in system seconds (world offsets, direct locations of
 // world-space emitters, source movement).
 // at: an event spawn's start (ForceSpawn's location and velocity, in simulation space): the modules' offsets turn with the emitter
 // rotation from there, in place of the emitter origin.
 Particle? Sample(Emitter e,Surface? surface,int seed,long id,double age,double ef,double now,Vector3D? parentVelocity=null,(Point3D Position,Vector3D Velocity,double Rotation)? source=null,Func<double,Matrix3D>? frame=null,double sysBirth=0,(Point3D Position,Vector3D Velocity)? at=null,bool? ally=null,bool fixedWorldMotion=false)
 {
  double R(int stream)=>Unit(seed,e.Index,id,stream);
  double life=0;Vector3D size=new(1,1,1);Vector3D loc=default,vel=default,acc=default;double drag=0;double cr=1,cg=1,cb=1,ca=1;double rot=0,rotRate=0;Vector3D meshRot=default,meshRate=default;double sub=-1;double camOffset=0;double pivotU=.5,pivotV=.5;var axisLock="";double movieFps=0;var movieStart=1;
  foreach(var m in e.Modules)if(ModuleType(m)=="ParticleModuleLifetime")life=Dist(Props(m),"Lifetime",ef,R(1))?[0]??life;
  var infinite=life<=0;if(!infinite&&age>=life)return null;var rel=infinite?0:age/life;var lifeSpan=infinite?double.PositiveInfinity:life;
  // a world vector in the emitter frame at the particle's birth (world-space particles are kept in that frame; local-space ones in the
  // owner frame, which at birth is the same); identity without the owner transform
  var birthFrame=frame?.Invoke(sysBirth);Vector3D FromWorld(Vector3D v){if(birthFrame is not { } b)return v;b.OffsetX=b.OffsetY=b.OffsetZ=0;if(!b.HasInverse)return v;b.Invert();return b.Transform(v);}
  if(e.Kind=="mesh"){var rpy=Dist(Props(e.TypeData),"RollPitchYawRange",ef,R(30),3);if(rpy is not null)meshRot+=new Vector3D(rpy[1]*360,rpy[2]*360,rpy[0]*360);}
  // BaseSize: the spawn-time Size modules (UE adds each StartSize to a zeroed size; a particle without one keeps 1 cm). Update modules
  // then act in module order on a size reset to BaseSize: SizeMultiplyLife multiplies it, SizeScale sets it to BaseSize*SizeScale(t)
  // ("the amount the BaseSize should be scaled", discarding earlier multipliers), as Cascade's per-update reset does.
  Vector3D baseSize=default;var sized=false;foreach(var m in e.Modules)if(ModuleType(m)=="ParticleModuleSize"&&Dist(Props(m),"StartSize",ef,R(2),3) is { } start){baseSize+=V3(start,default);sized=true;}
  if(sized)size=baseSize;else baseSize=size;
  if(at is { } eventStart)vel=e.RotationDeg.LengthSquared>1e-9?UnrotateUe(eventStart.Velocity,e.RotationDeg):eventStart.Velocity;
  var stepped=e.Modules.Any(m=>Stepped.Contains(ModuleType(m)));var motion=stepped?new List<(string Type,VfxNode Props,Vector3D Value)>():null;VfxNode bySpeed=default,rateLife=default,dynamicModule=default;var spin=new List<(string Type,VfxNode Props)>();
  var inverseOwner=fixedWorldMotion&&e.LocalSpace&&motion is null&&birthFrame is { } frozenOwner?FixedFrameParticleMotion.InverseLinearBasis(frozenOwner):null;
  Vector3D worldLaunch=default,worldAcceleration=default;
  foreach(var m in e.Modules)
  {
   var p=Props(m);var type=ModuleType(m);if(motion is not null&&Motion.Contains(type))
   {
    var value=type=="ParticleModuleAcceleration"?V3(Dist(p,"Acceleration",ef,R(18),3),default):type=="ParticleModuleAccelerationConstant"?Vec(Field(p,"Acceleration")):type=="ParticleModuleAccelerationDrag"?new Vector3D(Dist(p,"DragCoefficientRaw",ef,R(19))?[0]??Dist(p,"DragCoefficient",ef,R(19))?[0]??0,0,0):type=="ParticleModuleLocationDirect"?V3(Dist(p,"LocationOffset",ef,R(48),3),default):default;
    motion.Add((type,p,value));
   }
   if(SpinModules.Contains(type))spin.Add((type,p));
   switch(type)
   {
    case "ParticleModuleSizeMultiplyLife":{var s=Dist(p,"LifeMultiplier",rel,R(3),3);if(s is not null){if(Bool(p,"MultiplyX",true))size.X*=s[0];if(Bool(p,"MultiplyY",true))size.Y*=s[1];if(Bool(p,"MultiplyZ",true))size.Z*=s[2];}break;}
    case "ParticleModuleSizeScale":{var s=Dist(p,"SizeScale",rel,R(3),3);if(s is not null)size=new(baseSize.X*s[0],baseSize.Y*s[1],baseSize.Z*s[2]);break;}
    case "ParticleModuleColor":{var c=Dist(p,"StartColor",ef,R(4),3);if(c is not null){cr=c[0];cg=c[1];cb=c[2];}ca=Dist(p,"StartAlpha",ef,R(5))?[0]??ca;break;}
    case "ParticleModuleColorOverLife":{var c=Dist(p,"ColorOverLife",rel,R(4),3);if(c is not null){cr=c[0];cg=c[1];cb=c[2];}ca=Dist(p,"AlphaOverLife",rel,R(5))?[0]??ca;break;}
    case "ParticleModuleColorScaleOverLife":{var x=Bool(p,"bEmitterTime")?now:rel;var c=Dist(p,"ColorScaleOverLife",x,R(6),3);if(c is not null){cr*=c[0];cg*=c[1];cb*=c[2];}ca*=Dist(p,"AlphaScaleOverLife",x,R(7))?[0]??1;break;}
    case "ParticleModuleLocation":loc+=V3(Dist(p,"StartLocation",ef,R(8),3),default);break;
    // LocationWorldOffset: the offset is in world space, not turned with the emitter
    case "ParticleModuleLocationWorldOffset":loc+=FromWorld(V3(Dist(p,"StartLocation",ef,R(8),3),default));break;
    // LocationDirect: the location is set to Location(relative time) + LocationOffset (spawn); updates keep it there (see Step)
    case "ParticleModuleLocationDirect":loc=V3(Dist(p,"Location",0,R(47),3),default)+V3(Dist(p,"LocationOffset",ef,R(48),3),default);break;
    case "ParticleModuleLocationPrimitiveSphere":
    {
     var radius=Dist(p,"StartRadius",ef,R(9))?[0]??0;var u=R(10)*2-1;var phi=R(11)*2*Math.PI;var s=Math.Sqrt(1-u*u);var dir=new Vector3D(s*Math.Cos(phi),s*Math.Sin(phi),u);
     if(!Bool(p,"Positive_X",true)&&dir.X>0||!Bool(p,"Negative_X",true)&&dir.X<0)dir.X=-dir.X;if(!Bool(p,"Positive_Y",true)&&dir.Y>0||!Bool(p,"Negative_Y",true)&&dir.Y<0)dir.Y=-dir.Y;if(!Bool(p,"Positive_Z",true)&&dir.Z>0||!Bool(p,"Negative_Z",true)&&dir.Z<0)dir.Z=-dir.Z;
     // an axis with both its Positive and Negative flags off is excluded (DetermineUnitDirection gives it 0), then renormalised
     var zeroed=false;if(!Bool(p,"Positive_X",true)&&!Bool(p,"Negative_X",true)){dir.X=0;zeroed=true;}if(!Bool(p,"Positive_Y",true)&&!Bool(p,"Negative_Y",true)){dir.Y=0;zeroed=true;}if(!Bool(p,"Positive_Z",true)&&!Bool(p,"Negative_Z",true)){dir.Z=0;zeroed=true;}
     if(zeroed&&dir.LengthSquared>1e-12)dir.Normalize();
     var r=Bool(p,"SurfaceOnly")?radius:radius*Math.Cbrt(R(12));loc+=dir*r+V3(Dist(p,"StartLocation",ef,R(13),3),default);if(Bool(p,"Velocity"))vel+=dir*r*(Dist(p,"VelocityScale",ef,R(14))?[0]??1);break;
    }
    case "ParticleModuleLocationPrimitiveCylinder":
    {
     var radius=Dist(p,"StartRadius",ef,R(9))?[0]??0;var height=Dist(p,"StartHeight",ef,R(10))?[0]??0;var phi=R(11)*2*Math.PI;var r=Bool(p,"SurfaceOnly")?radius:radius*Math.Sqrt(R(12));var h=(R(13)-.5)*height;
     var axis=Text(p,"HeightAxis")??"PMLPC_HEIGHTAXIS_Z";var radial=axis.EndsWith("_X",StringComparison.Ordinal)?new Vector3D(0,Math.Cos(phi),Math.Sin(phi)):axis.EndsWith("_Y",StringComparison.Ordinal)?new Vector3D(Math.Cos(phi),0,Math.Sin(phi)):new Vector3D(Math.Cos(phi),Math.Sin(phi),0);
     var along=axis.EndsWith("_X",StringComparison.Ordinal)?new Vector3D(1,0,0):axis.EndsWith("_Y",StringComparison.Ordinal)?new Vector3D(0,1,0):new Vector3D(0,0,1);
     // Positive_/Negative_ axis flags pick the unit direction per axis: both off removes that axis (the
     // other radial axis then spans [-radius, radius]), one off keeps only the other sign; the height axis likewise
     var (na,nb)=axis.EndsWith("_X",StringComparison.Ordinal)?("Y","Z"):axis.EndsWith("_Y",StringComparison.Ordinal)?("X","Z"):("X","Y");
     bool Off(string a)=>!Bool(p,"Positive_"+a,true)&&!Bool(p,"Negative_"+a,true);double Sign(string a,double v)=>Bool(p,"Positive_"+a,true)&&Bool(p,"Negative_"+a,true)?v:Bool(p,"Positive_"+a,true)?Math.Abs(v):Bool(p,"Negative_"+a,true)?-Math.Abs(v):0;
     var ua=Math.Cos(phi)*r;var ub=Math.Sin(phi)*r;var line=Bool(p,"SurfaceOnly")?(R(11)<.5?-radius:radius):(R(11)*2-1)*radius;
     if(Off(na)&&Off(nb))ua=ub=0;else if(Off(na)){ua=0;ub=line;}else if(Off(nb)){ub=0;ua=line;}ua=Sign(na,ua);ub=Sign(nb,ub);h=Sign(along.X!=0?"X":along.Y!=0?"Y":"Z",h);
     Vector3D Axis(string a)=>a=="X"?new(1,0,0):a=="Y"?new(0,1,0):new(0,0,1);var radialVec=Axis(na)*ua+Axis(nb)*ub;
     loc+=radialVec+along*h+V3(Dist(p,"StartLocation",ef,R(14),3),default);if(Bool(p,"Velocity"))vel+=radialVec*(Dist(p,"VelocityScale",ef,R(15))?[0]??1);break;
    }
    // LocationPrimitiveTriangle: a point of the isosceles triangle with apex +Height/2 on X and its base (half-width Height*tan(Angle/2))
    // at -Height/2, by normalised random barycentric weights, spread over Thickness on Z, plus StartOffset
    case "ParticleModuleLocationPrimitiveTriangle":
    {
     var offset=V3(Dist(p,"StartOffset",ef,R(35),3),default);var height=Dist(p,"Height",ef,R(36))?[0]??0;var angle=Dist(p,"Angle",ef,R(37))?[0]??0;var thickness=Dist(p,"Thickness",ef,R(38))?[0]??0;var half=height*Math.Tan(.5*angle*Math.PI/180);
     var w0=R(39);var w1=R(49);var w2=R(50);var sum=Math.Max(1e-8,w0+w1+w2);var point=(new Vector3D(height*.5,0,0)*w0+new Vector3D(-height*.5,half,0)*w1+new Vector3D(-height*.5,-half,0)*w2)/sum;
     loc+=offset+new Vector3D(point.X,point.Y,R(51)*thickness-.5*thickness);break;
    }
    // LocationEmitter sets the location (modules after it add); the source velocity/rotation are inherited when asked (scale default 1)
    case "ParticleModuleLocationEmitter":if(source is { } spawnSource){loc=(Vector3D)spawnSource.Position;if(Bool(p,"InheritSourceVelocity"))vel+=spawnSource.Velocity*Num(p,"InheritSourceVelocityScale",1);if(Bool(p,"bInheritSourceRotation"))rot+=spawnSource.Rotation/(2*Math.PI)*Num(p,"InheritSourceRotationScale",1);}break;
    case "ParticleModuleVelocityInheritParent":if(parentVelocity is { } owner){var scale=V3(Dist(p,"Scale",ef,R(46),3),new(1,1,1));vel+=new Vector3D(owner.X*scale.X,owner.Y*scale.Y,owner.Z*scale.Z);}break;
    case "ParticleModuleSizeScaleBySpeed":bySpeed=p;break;
    case "ParticleModuleRotationRateMultiplyLife":rateLife=p;break;
    case "ParticleModuleVelocity":
    {
     var launch=V3(Dist(p,"StartVelocity",ef,R(16),3),default);
     if(inverseOwner is { } basis&&Bool(p,"bInWorldSpace")&&!Bool(p,"bApplyOwnerScale"))worldLaunch+=basis.Transform(launch);else vel+=launch;
     var radial=Dist(p,"StartVelocityRadial",ef,R(17))?[0]??0;if(radial!=0&&loc.LengthSquared>1e-9){var d=loc;d.Normalize();vel+=d*radial;}break;
    }
    case "ParticleModuleVelocityCone":{var angle=(Dist(p,"Angle",ef,R(16))?[0]??0)*Math.PI;var speed=Dist(p,"Velocity",ef,R(17))?[0]??0;var dir=Vec(Field(p,"Direction"),0,0,1);if(dir.LengthSquared<1e-9)dir=new(0,0,1);dir.Normalize();var side=Vector3D.CrossProduct(dir,Math.Abs(dir.Z)>.9?new(1,0,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(dir,side);var th=R(18)*angle;var ph=R(19)*2*Math.PI;vel+=(dir*Math.Cos(th)+(side*Math.Cos(ph)+up*Math.Sin(ph))*Math.Sin(th))*speed;break;}
    case "ParticleModuleAcceleration":acc+=V3(Dist(p,"Acceleration",ef,R(18),3),default);break;
    case "ParticleModuleAccelerationConstant":
    {
     var acceleration=Vec(Field(p,"Acceleration"));
     if(inverseOwner is { } basis&&Bool(p,"bAlwaysInWorldSpace"))worldAcceleration+=basis.Transform(acceleration);else acc+=acceleration;
     break;
    }
    case "ParticleModuleAccelerationDrag":drag+=Dist(p,"DragCoefficientRaw",ef,R(19))?[0]??Dist(p,"DragCoefficient",ef,R(19))?[0]??0;break;
    case "ParticleModuleRotation":rot+=Dist(p,"StartRotation",ef,R(20))?[0]??0;break;
    case "ParticleModuleRotationRate":rotRate+=Dist(p,"StartRotationRate",ef,R(21))?[0]??0;break;
    case "ParticleModuleMeshRotation":{var r=V3(Dist(p,"StartRotation",ef,R(22),3),default);meshRot+=new Vector3D(r.Y*360,r.Z*360,r.X*360);break;}
    case "ParticleModuleMeshRotationRate":{var r=V3(Dist(p,"StartRotationRate",ef,R(23),3),default);meshRate+=new Vector3D(r.Y*360,r.Z*360,r.X*360);break;}
    // ParticleModuleLocationDirect: each tick the particle is moved onto Location(relative life) + its spawn-time LocationOffset
    // (with the default ScaleFactor 1 this overwrites the velocity-driven motion), in emitter space.
    // ParticleModuleMeshRotationRateOverLife (RotRate over relative life, turns/s; bScaleRotRate scales the start rate instead of
    // adding): integrated after the module loop over the particle's age in 16 steps, so any frame stays directly seekable.
    case "ParticleModuleSubUV":sub=Dist(p,"SubImageIndex",rel,R(24))?[0]??0;break;
    case "ParticleModuleSubUVMovie":movieFps=Dist(p,"FrameRate",Bool(p,"bUseEmitterTime")?now:rel,R(24))?[0]??30;movieStart=(int)Num(p,"StartingFrame",1);break;
    case "ParticleModuleCameraOffset":camOffset+=Dist(p,"CameraOffset",rel,R(25))?[0]??0;break;
    // UE adds the module's PivotOffset to the sprite's (-0.5,-0.5) corner offset: the UV point at the particle is (0.5,0.5)-PivotOffset
    case "ParticleModulePivotOffset":{var pv=Field(p,"PivotOffset");pivotU-=Num(pv,"X");pivotV-=Num(pv,"Y");break;}
    case "ParticleModuleOrientationAxisLock":axisLock=Text(p,"LockAxisFlags")??axisLock;break;
    // one dynamic-parameter payload per particle: a later module writes over an earlier one
    case "ParticleModuleParameterDynamic":dynamicModule=p;break;
    case "ParticleModuleOrbit":
    {
     var offset=V3(Dist(p,"OffsetAmount",ef,R(26),3),default);var turns=V3(Dist(p,"RotationAmount",ef,R(27),3),default)+V3(Dist(p,"RotationRateAmount",ef,R(28),3),default)*age;
     loc+=RotateUe(offset,new Vector3D(turns.Y*360,turns.Z*360,turns.X*360));break;
    }
   }
  }
  // linear drag and constant acceleration integrate in closed form, so any frame is directly seekable
  var travel=drag>1e-6?(1-Math.Exp(-drag*age))/drag:age;var position=(Point3D)(loc+vel*travel);var drift=acc*(.5*age*age);var velocityNow=vel*(drag>1e-6?Math.Exp(-drag*age):1)+acc*age;
  if(motion is not null)(position,drift,velocityNow)=Step(motion,loc,vel,age,ef,lifeSpan,R,e.LocalSpace?null:frame,sysBirth);
  var fixedMotion=new FixedFrameParticleMotion(worldLaunch,worldAcceleration);
  if(worldLaunch!=default||worldAcceleration!=default)
  {
   drift+=fixedMotion.Drift(age);var ownerVelocity=fixedMotion.Velocity(age,drag>1e-6?Math.Exp(-drag*age):1);
   velocityNow+=e.RotationDeg.LengthSquared>1e-9?UnrotateUe(ownerVelocity,e.RotationDeg):ownerVelocity;
  }
  var meshNow=spin.Count==0?meshRot+meshRate*age:Spin(spin,meshRot,meshRate,age,lifeSpan,R);
  // RotationRateMultiplyLife: the rate is the spawn rate times LifeMultiplier(relative time) on each 60 Hz step (UE resets the rate to
  // its base every update before multiplying)
  var turned=rateLife.ValueKind!=JsonValueKind.Object?rot+rotRate*age:rot+rotRate*Integral(age,lifeSpan,x=>Dist(rateLife,"LifeMultiplier",x,R(52))?[0]??1);
  // SizeScaleBySpeed: each size axis times speed*SpeedScale, kept within [1, MaxScale] (defaults (1,1)); reconstructed from the
  // module's documented intent (its code is not available here)
  if(bySpeed.ValueKind==JsonValueKind.Object){var speed=velocityNow.Length;var ss=Field(bySpeed,"SpeedScale");var mx=Field(bySpeed,"MaxScale");size.X*=Math.Clamp(speed*Num(ss,"X",1),1,Math.Max(1,Num(mx,"X",1)));size.Y*=Math.Clamp(speed*Num(ss,"Y",1),1,Math.Max(1,Num(mx,"Y",1)));}
  if(e.RotationDeg.LengthSquared>1e-9){position=(Point3D)RotateUe((Vector3D)position,e.RotationDeg);velocityNow=RotateUe(velocityNow,e.RotationDeg);}position+=at is { } spawnedAt?(Vector3D)spawnedAt.Position:e.Origin;
  if(worldLaunch!=default)position+=fixedMotion.Travel(travel);
  var required=e.Required;var columns=Math.Max(1,(int)Num(required,"SubImages_Horizontal",1));var rows=Math.Max(1,(int)Num(required,"SubImages_Vertical",1));var interp=Text(required,"InterpolationMethod")??"PSUVIM_None";
  // SubUVMovie: StartingFrame 1 = the first image, N = image N-1, 0 = a random start; a negative frame rate plays backwards (inferred)
  var images=columns*rows;if(movieFps>0&&movieStart==1)sub=age*movieFps%images;else if(movieFps!=0){var start=movieStart==0?Math.Floor(R(34)*(images-1)):Math.Min(images-1,movieStart-1);sub=((start+age*movieFps)%images+images)%images;}else if(interp.EndsWith("PSUVIM_Random",StringComparison.Ordinal)||interp.EndsWith("PSUVIM_Random_Blend",StringComparison.Ordinal))sub=Math.Floor(R(29)*images);else if(sub<0)sub=interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)?-1:rel*images;
  if(sub<0){sub=0;if(images>1&&interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)){columns=rows=1;images=1;}}
  var frameIndex=Math.Clamp((int)Math.Floor(sub),0,images-1);var blend=interp.Contains("Blend",StringComparison.Ordinal)&&!interp.Contains("Random",StringComparison.Ordinal);var next=blend?Math.Min(frameIndex+1,images-1):frameIndex;var fb=blend?Math.Clamp(sub-Math.Floor(sub),0,1):0;
  var dynamic=dynamicModule.ValueKind==JsonValueKind.Object?DynamicValues(dynamicModule,rel,ef,now,velocityNow,R):null;
  // the material's FlipBook sheet image (sprites whose emitter declares no sub-images of its own)
  if(e.Kind=="sprite"&&surface?.Flipbook is { } book&&dynamic is not null&&Num(required,"SubImages_Horizontal",1)*Num(required,"SubImages_Vertical",1)<=1)
  {var n=book.Columns*book.Rows;columns=book.Columns;rows=book.Rows;frameIndex=next=Math.Clamp((int)Math.Floor(dynamic[book.Slot]*n),0,n-1);fb=0;}
  // UVFlippingMode (sprites): fixed flips, or a random flip per particle at spawn (U and V together, one of them, or independently)
  var flip=Text(required,"UVFlippingMode")??"";bool flipU=false,flipV=false;
  if(flip.EndsWith("::FlipUV",StringComparison.Ordinal))flipU=flipV=true;else if(flip.EndsWith("::FlipUOnly",StringComparison.Ordinal))flipU=true;else if(flip.EndsWith("::FlipVOnly",StringComparison.Ordinal))flipV=true;
  else if(flip.EndsWith("::RandomFlipUV",StringComparison.Ordinal))flipU=flipV=R(31)>.5;else if(flip.EndsWith("::RandomFlipUOnly",StringComparison.Ordinal))flipU=R(31)>.5;else if(flip.EndsWith("::RandomFlipVOnly",StringComparison.Ordinal))flipV=R(31)>.5;
  else if(flip.EndsWith("::RandomFlipUVIndependent",StringComparison.Ordinal)){flipU=R(31)>.5;flipV=R(32)>.5;}
  var namedDynamic=dynamic is null?null:e.DynamicNames?.Select((name,i)=>(Name:name,Value:i<dynamic.Length?dynamic[i]:1d)).ToArray();
  var team=default(Vector4);foreach(var module in e.Modules)if(ModuleType(module)=="ParticleModuleTeamColor"){var color=Field(Props(module),ally==false?"DefaultEnemyColor":"BaseColor");if(color.ValueKind==JsonValueKind.Object)team=new((float)Num(color,"R"),(float)Num(color,"G"),(float)Num(color,"B"),(float)Num(color,"A"));}
  // Older Iso material sheets expose Columns/Rows without cached FlipBook metadata.
  if(surface is {FlipColumns:>1,FlipRows:>0,Flipbook:null}&&namedDynamic?.FirstOrDefault(x=>x.Name=="AnimPhase") is ("AnimPhase",var phase)){columns=surface.FlipColumns;rows=surface.FlipRows;frameIndex=next=Math.Clamp((int)Math.Floor(Math.Clamp(phase,0,.9999)*columns*rows),0,columns*rows-1);fb=0;}
  return new(e,surface,position,drift,velocityNow,size,cr,cg,cb,Math.Max(0,ca),turned*2*Math.PI,columns,rows,frameIndex,next,fb,meshNow,Text(required,"ScreenAlignment")??"PSA_Square",axisLock,camOffset,pivotU,pivotV,age,lifeSpan,id,namedDynamic,dynamic,team,flipU,flipV);
 }
 // ParticleModuleParameterDynamic's four values (DynamicParams in slot order), as Cascade's spawn and update set them: UserSet evaluates
 // ParamValue at the particle's relative time (bUseEmitterTime: the emitter time), bSpawnTimeOnly holds the value from spawn (relative
 // time 0, or the emitter time at spawn); AutoSet's runtime instance value is not recorded, so its ParamValue applies (inferred);
 // VelocityX/Y/Z give that velocity component times ParamValue, VelocityMag the speed (times ParamValue with bScaleVelocityByParamValue).
 internal static double[] DynamicValues(VfxNode module,double rel,double ef,double now,Vector3D velocity,Func<int,double> random)
 {
  var values=new double[4];var slots=Field(module,"DynamicParams");if(slots.ValueKind!=JsonValueKind.Array)return values;var i=0;
  foreach(var s in slots.EnumerateArray())
  {
   if(i>=4)break;var spawnOnly=Bool(s,"bSpawnTimeOnly");var x=Bool(s,"bUseEmitterTime")?(spawnOnly?ef:now):spawnOnly?0:rel;var v=Dist(s,"ParamValue",x,random(60+i))?[0]??0;var method=Text(s,"ValueMethod")??"";
   values[i++]=method.EndsWith("EDPV_VelocityX",StringComparison.Ordinal)?v*velocity.X:method.EndsWith("EDPV_VelocityY",StringComparison.Ordinal)?v*velocity.Y:method.EndsWith("EDPV_VelocityZ",StringComparison.Ordinal)?v*velocity.Z
    :method.EndsWith("EDPV_VelocityMag",StringComparison.Ordinal)?(Bool(s,"bScaleVelocityByParamValue")?v:1)*velocity.Length:v;
  }
  return values;
 }
 // The image grid of a flipbook sheet whose material has no Rows/Columns parameters (the FlipBook inputs are then graph constants, not
 // cooked): the grid of 2 to 64 images (1-8 per axis) with the most images whose inner borders no content crosses (one of the two pixel
 // lines at each border has opacity above 10% on at most 0.2% of it; an image may touch its own border) and whose images nearly all
 // (three in four, the first included) hold content; squarer images break
 // ties. Null when no grid fits: the whole texture is drawn, as without the flipbook. Inferred from the texture, labelled so.
 internal static (int Columns,int Rows)? SheetGrid(int w,int h,byte[] bgra)
 {
  const byte on=26;var col=new int[w];var row=new int[h];for(var y=0;y<h;y++)for(var x=0;x<w;x++)if(bgra[(y*w+x)*4+3]>on){col[x]++;row[y]++;}
  static bool Clear(int[] counts,double at,int across){var b=Math.Clamp((int)Math.Round(at),1,counts.Length-1);return Math.Min(counts[b-1],counts[b])<=Math.Max(1,(int)(.002*across));}
  (int Columns,int Rows)? best=null;
  for(var c=1;c<=8;c++)for(var r=1;r<=8;r++)
  {
   var n=c*r;if(n<2||best is { } b&&(n<b.Columns*b.Rows||n==b.Columns*b.Rows&&Math.Abs(w/(double)c-h/(double)r)>=Math.Abs(w/(double)b.Columns-h/(double)b.Rows)))continue;
   if(!Enumerable.Range(1,c-1).All(k=>Clear(col,k*w/(double)c,h))||!Enumerable.Range(1,r-1).All(k=>Clear(row,k*h/(double)r,w)))continue;
   var filled=0;var firstFilled=false;
   for(var j=0;j<r;j++)for(var i=0;i<c;i++)
   {
    int x0=i*w/c,x1=(i+1)*w/c,y0=j*h/r,y1=(j+1)*h/r;var need=Math.Max(4,(x1-x0)*(y1-y0)/2000);var count=0;
    for(var y=y0;y<y1&&count<need;y++)for(var x=x0;x<x1;x++)if(bgra[(y*w+x)*4+3]>on&&++count>=need)break;
    if(count>=need){filled++;if(i==0&&j==0)firstFilled=true;}
   }
   if(firstFilled&&filled*4>=n*3)best=(c,r);
  }
  return best;
 }
 const double StepSeconds=1/60d;
 // Sum of f(relative time at the end of each 60 Hz step) * step length over a particle's age (the stepped integral of a rate curve).
 static double Integral(double age,double life,Func<double,double> f)
 {var n=(int)Math.Min(36000,Math.Floor(age/StepSeconds));var total=0.0;for(var k=0;k<=n;k++){var h=k<n?StepSeconds:age-n*StepSeconds;if(h<=1e-12)break;var tk=k*StepSeconds+h;total+=f(double.IsPositiveInfinity(life)?0:Math.Min(1,tk/life))*h;}return total;}
 // The stepped path: fixed 60 Hz steps from the particle's birth, so the same age always takes the same steps (seekable and
 // deterministic; UE ticks at the frame rate, so native motion differs slightly between frame rates). Per step, as Cascade updates a
 // particle: Velocity restarts from BaseVelocity, the motion modules apply in module order (Acceleration/AccelerationConstant add
 // A*dt to both; AccelerationDrag adds -Velocity*C*dt to both; AccelerationOverLifetime adds A(t)*dt to both; VelocityOverLifetime
 // scales Velocity or, Absolute, sets both; AttractorPoint pulls Velocity (BaseVelocity too with bAffectBaseVelocity) by Strength
 // along the unit direction to its point, the strength curve read by distance (Range-d)/Range unless StrengthByDistance is off;
 // LocationDirect aims at Location(t)+LocationOffset, ScaleFactor.X of the gap as velocity and the rest moved at once, so the
 // particle lands on it), then Location += Velocity*dt, then SourceMovement (final update) adds SourceMovementScale(t) times the
 // owner's movement over the step (world-space emitters). Vectors stay in the emitter frame; for world-space emitters (frame given)
 // a direct location is placed through the owner's current transform into the birth frame. Module semantics are this project's own
 // interpretation of the exported module properties.
 static (Point3D Position,Vector3D Drift,Vector3D Velocity) Step(List<(string Type,VfxNode Props,Vector3D Value)> motion,Vector3D loc,Vector3D vel,double age,double ef,double life,Func<int,double> R,Func<double,Matrix3D>? world,double sysBirth)
 {
  const double dt=StepSeconds;var n=(int)Math.Min(36000,Math.Floor(age/dt));var pos=loc;var baseVel=vel;var v=vel;
  Matrix3D? inverseBirth=null;if(world is not null){var b=world(sysBirth);if(b.HasInverse){b.Invert();inverseBirth=b;}}
  Vector3D Linear(Matrix3D m,Vector3D x){m.OffsetX=m.OffsetY=m.OffsetZ=0;return m.Transform(x);}
  for(var k=0;k<=n;k++)
  {
   var h=k<n?dt:age-n*dt;if(h<=1e-12)break;var tk=k*dt+h;var rel=double.IsPositiveInfinity(life)?0:Math.Min(1,tk/life);var et=ef+tk;v=baseVel;
   foreach(var (type,p,value) in motion)switch(type)
   {
    case "ParticleModuleAcceleration":case "ParticleModuleAccelerationConstant":v+=value*h;baseVel+=value*h;break;
    case "ParticleModuleAccelerationDrag":{var d=v*(value.X*h);v-=d;baseVel-=d;break;}
    case "ParticleModuleAccelerationOverLifetime":{var a=V3(Dist(p,"AccelOverLife",rel,R(40),3),default);v+=a*h;baseVel+=a*h;break;}
    case "ParticleModuleVelocityOverLifetime":{var s=V3(Dist(p,"VelOverLife",rel,R(41),3),new(1,1,1));if(Bool(p,"Absolute"))v=baseVel=s;else v=new(v.X*s.X,v.Y*s.Y,v.Z*s.Z);break;}
    case "ParticleModuleAttractorPoint":
    {
     var target=V3(Dist(p,"Position",et,R(42),3),default);var range=Dist(p,"Range",et,R(43))?[0]??0;var dir=target-pos;var d=dir.Length;if(d>range||d<1e-9)break;
     var strength=Dist(p,"Strength",Bool(p,"StrengthByDistance",true)?(range-d)/Math.Max(1e-9,range):rel,R(44))?[0]??0;dir/=d;v+=dir*(strength*h);if(Bool(p,"bAffectBaseVelocity"))baseVel+=dir*(strength*h);break;
    }
    case "ParticleModuleLocationDirect":
    {
     var target=V3(Dist(p,"Location",rel,R(47),3),default)+value;if(world is not null&&inverseBirth is { } ib)target=(Vector3D)ib.Transform(world(sysBirth+tk).Transform((Point3D)target));
     var gap=target-pos;var s=V3(Dist(p,"ScaleFactor",rel,R(53),3),new(1,1,1)).X;v=gap*(s/h);pos+=gap*(1-s);break;
    }
   }
   pos+=v*h;
   foreach(var (type,p,_) in motion)if(type=="ParticleModuleSourceMovement"&&world is not null&&inverseBirth is { } ib)
   {var moved=world(sysBirth+tk).Transform(new Point3D())-world(sysBirth+tk-h).Transform(new Point3D());var s=V3(Dist(p,"SourceMovementScale",rel,R(54),3),new(1,1,1));var d=Linear(ib,moved);pos+=new Vector3D(d.X*s.X,d.Y*s.Y,d.Z*s.Z);}
  }
  return((Point3D)pos,default,v);
 }
 // Mesh rotation (degrees; pitch, yaw, roll from the module's Y, Z, X turns) with rate modules, in fixed 60 Hz steps: the rate restarts
 // from the spawn rate each step (UE's RotationRateBase), then in module order MeshRotationRateOverLife sets it (or, bScaleRotRate,
 // scales the spawn rate) and MeshRotationRateMultiplyLife multiplies it, and the rotation advances by rate*dt.
 static Vector3D Spin(List<(string Type,VfxNode Props)> modules,Vector3D meshRot,Vector3D meshRate,double age,double life,Func<int,double> R)
 {
  const double dt=StepSeconds;var n=(int)Math.Min(36000,Math.Floor(age/dt));var turned=meshRot;
  for(var k=0;k<=n;k++)
  {
   var h=k<n?dt:age-n*dt;if(h<=1e-12)break;var tk=k*dt+h;var rel=double.IsPositiveInfinity(life)?0:Math.Min(1,tk/life);var spin=meshRate;
   foreach(var (type,p) in modules)
   {
    if(type=="ParticleModuleMeshRotationRateOverLife"){var r=V3(Dist(p,"RotRate",rel,R(45),3),default);spin=Bool(p,"bScaleRotRate")?new(meshRate.X*r.Y,meshRate.Y*r.Z,meshRate.Z*r.X):new(r.Y*360,r.Z*360,r.X*360);}
    else{var m=V3(Dist(p,"LifeMultiplier",rel,R(55),3),new(1,1,1));spin=new(spin.X*m.Y,spin.Y*m.Z,spin.Z*m.X);}
   }
   turned+=spin*h;
  }
  return turned;
 }
 // The inverse of RotateUe (the rotation is orthonormal: project onto the rotated axes).
 internal static Vector3D UnrotateUe(Vector3D v,Vector3D pitchYawRoll)=>new(Vector3D.DotProduct(v,RotateUe(new(1,0,0),pitchYawRoll)),Vector3D.DotProduct(v,RotateUe(new(0,1,0),pitchYawRoll)),Vector3D.DotProduct(v,RotateUe(new(0,0,1),pitchYawRoll)));
 // UE FRotator (Pitch, Yaw, Roll in degrees) applied to a UE-space vector.
 internal static Vector3D RotateUe(Vector3D v,Vector3D pitchYawRoll)
 {
  double P=pitchYawRoll.X*Math.PI/180,Y=pitchYawRoll.Y*Math.PI/180,Rr=pitchYawRoll.Z*Math.PI/180;double SP=Math.Sin(P),CP=Math.Cos(P),SY=Math.Sin(Y),CY=Math.Cos(Y),SR=Math.Sin(Rr),CR=Math.Cos(Rr);
  var x=new Vector3D(CP*CY,CP*SY,SP);var y=new Vector3D(SR*SP*CY-CR*SY,SR*SP*SY+CR*CY,-SR*CP);var z=new Vector3D(-(CR*SP*CY+SR*SY),CY*SR-CR*SP*SY,CR*CP);return x*v.X+y*v.Y+z*v.Z;
 }
 readonly Dictionary<string,long> unavailableKitMeshes=new(StringComparer.Ordinal);
 internal MeshData? RecordedKitMesh(string? path)
 {
  if(path is null||pinnedAssets is not null)return Mesh(path);
  lock(unavailableKitMeshes)
  {
   var retry=unavailableKitMeshes.TryGetValue(path,out var retryAfter);
   if(retry&&Environment.TickCount64<retryAfter)return null;
   try
   {
    var mesh=Mesh(path);
    if(retry)unavailableKitMeshes.Remove(path);
    return mesh;
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or SharpGLTF.Validation.ModelException)
   {
    if(!retry)global::System.Diagnostics.Trace.TraceWarning("Recorded kit mesh {0} is unavailable ({1}).",path,error.GetType().Name);
    unavailableKitMeshes[path]=Environment.TickCount64+1000;
    return null;
   }
  }
 }
 // Static/skeletal mesh sections in UE space and centimetres (glTF x,y,z = UE X,Z,Y in metres; bind pose; LOD0 as exported).
 // Skin weights are read only for creatures with their own animations (AbilityCreatures.cs). Vertex colours: an all-zero COLOR_0 is CUE4Parse's placeholder for a mesh without a colour stream (all
 // 194 exported skeletal mesh-info files agree: bHasVertexColors matches non-zero COLOR_0; for static meshes this is inferred from the
 // same exporter path); UE then binds its white null colour buffer, so the stream is treated as absent (null = white).
 internal MeshData? Mesh(string? path)
 {
  if(path is null)return null;if(meshes.TryGetValue(path,out var cached))return cached;MeshData? result=null;
  if(meshFiles.TryGetValue(path,out var entry))
  {
   ModelRoot model;
   if(pinnedAssets is { } pins)model=pins.ReadMesh(entry.File);
   else
   {
    using var stream=File.OpenRead(LegacyAssetPath(entry.File,"mesh"));
    model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Skip});
   }
   var creature=AbilityCreatures.Has(path);var sections=new List<MeshSection>();var min=new Point3D(double.MaxValue,double.MaxValue,double.MaxValue);var max=new Point3D(double.MinValue,double.MinValue,double.MinValue);
   foreach(var node in model.LogicalNodes.Where(n=>n.Mesh is not null))
   {
    var world=node.WorldMatrix;Matrix4x4.Invert(world,out var inverse);var normalMatrix=Matrix4x4.Transpose(inverse);
    foreach(var primitive in node.Mesh.Primitives)
    {
     var positions=primitive.GetVertexAccessor("POSITION")?.AsVector3Array();if(positions is null)continue;var normals=primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();var uvs=primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
     var ca=primitive.GetVertexAccessor("COLOR_0");var colors=ca is null||ca.Count!=positions.Count?null:ca.Dimensions==DimensionType.VEC3?ca.AsVector3Array().Select(c=>new Vector4(c,1)).ToArray():ca.AsVector4Array().ToArray();
     var pts=new Point3D[positions.Count];var ns=new Vector3D[positions.Count];var uv=new System.Windows.Point[positions.Count];
     for(var i=0;i<positions.Count;i++)
     {
      var p=Vector3.Transform(positions[i],world);pts[i]=new(p.X*100,p.Z*100,p.Y*100);
      var n=normals is null?Vector3.UnitY:Vector3.Normalize(Vector3.TransformNormal(normals[i],normalMatrix));ns[i]=new(n.X,n.Z,n.Y);
      if(uvs is not null)uv[i]=new(uvs[i].X,uvs[i].Y);
      min=new(Math.Min(min.X,pts[i].X),Math.Min(min.Y,pts[i].Y),Math.Min(min.Z,pts[i].Z));max=new(Math.Max(max.X,pts[i].X),Math.Max(max.Y,pts[i].Y),Math.Max(max.Z,pts[i].Z));
     }
     var indices=primitive.GetIndices()?.Select(x=>(int)x).ToArray()??Enumerable.Range(0,positions.Count).ToArray();
     var joints=creature?primitive.GetVertexAccessor("JOINTS_0")?.AsVector4Array().SelectMany(j=>new[]{(int)j.X,(int)j.Y,(int)j.Z,(int)j.W}).ToArray():null;var weights=creature?primitive.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array().SelectMany(w=>new[]{w.X,w.Y,w.Z,w.W}).ToArray():null;
     var own=looks.Count>0;var tangents=own?primitive.GetVertexAccessor("TANGENT")?.AsVector4Array().Select(v=>{var d=Vector3.TransformNormal(new(v.X,v.Y,v.Z),world);return new Vector4(d.X,d.Z,d.Y,v.W);}).ToArray():null;
     System.Windows.Point[]?[] more=own?[..new[]{"TEXCOORD_1","TEXCOORD_2","TEXCOORD_3"}.Select(k=>primitive.GetVertexAccessor(k)?.AsVector2Array().Select(v=>new System.Windows.Point(v.X,v.Y)).ToArray())]:[];
     sections.Add(new(pts,ns,uv,indices,primitive.Material?.LogicalIndex??0,colors,joints,weights){Tangents=tangents?.Length==pts.Length?tangents:null,MoreUvs=more});
    }
   }
   if(sections.All(s=>s.Colors is null||s.Colors.All(c=>c==Vector4.Zero)))sections=sections.Select(s=>s with{Colors=null}).ToList();
   if(sections.Count>0)result=new(path,[..sections],entry.Slots,new(min,(Size3D)(max-min)));
  }
  return meshes.GetOrAdd(path,result);
 }
 // A material's sprite/mesh surface, translated from the instance parameters (the material graph is not exported):
 //  colour = the instance's emissive texture for unlit materials (diffuse/albedo for lit ones), sub-UV variants and parent-default
 //           (__referenced__) textures only when nothing else is set;
 //  opacity = a separate alpha texture's luminance when set, else the colour texture's alpha, else its luminance (particle masks);
 //  a material with no texture parameter: a soft radial falloff when it has a Radius parameter (procedural sphere-mask glows),
 //  otherwise white; blend/shading from the parent; emissive/opacity/colour scalars and vectors by their native names.
 // Sprites/ribbons whose material sets no texture: the procedural sphere mask of the glow parents (Radius/Density, defaults .5/1),
 // never a solid square.
 readonly ConcurrentDictionary<string,Surface?> spriteSurfaces=new(StringComparer.Ordinal);
 static byte[] BuildRadialPixels(double radius,double density)
 {
  const int n=64;var px=new byte[n*n*4];
  for(var y=0;y<n;y++)for(var x=0;x<n;x++){var dx=(x+.5)/n-.5;var dy=(y+.5)/n-.5;var a=Math.Pow(Math.Clamp(1-Math.Sqrt(dx*dx+dy*dy)/Math.Max(.01,radius),0,1),Math.Max(.05,density));var i=(y*n+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)Math.Round(a*255);}
  return px;
 }
 internal Surface? SpriteSurfaceFor(string? material)
 {
  if(SurfaceFor(material) is not { } surface||surface.Key!="white"||surface.Opaque)return SurfaceFor(material);var spriteKey=(InAuditContext?"audit|":"")+material;if(spriteSurfaces.TryGetValue(spriteKey,out var cached))return cached;
  var m=materials[material!];var radius=Scalar(m,"Radius")??.5;var density=Scalar(m,"Density")??(InAuditContext?Scalar(m,"falloff"):null)??1;const int n=64;var px=BuildRadialPixels(radius,density);
  return spriteSurfaces.GetOrAdd(spriteKey,surface with{Key="radial:"+radius.ToString(CultureInfo.InvariantCulture)+":"+density.ToString(CultureInfo.InvariantCulture),Width=n,Height=n,Bgra=px,PixelLoader=()=>BuildRadialPixels(radius,density),LuminanceAlpha=false,TextureParameter="procedural radial falloff (parent default)"});
 }
 // Masked particle materials whose particle carries an Erode dynamic parameter (Iso's SEQ_X_1P_transitionMasked_MAT): the opacity mask
 // is the colour texture's luminance against Erode (visible where luminance >= Erode). The erosion wiring is inferred from the names; the
 // graph is not exported. Quantised to 1/32 and decoded at <= 256 px so the variants stay small.
 readonly ConcurrentDictionary<string,Surface> erodedSurfaces=new(StringComparer.Ordinal);
 static byte[] BuildErodedPixels(Surface s,double q,int w,int h,int step)
 {
  var src=s.Bgra;var px=new byte[w*h*4];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var j=((y*step)*s.Width+x*step)*4;var lum=Math.Max(src[j],Math.Max(src[j+1],src[j+2]))/255d;var i=(y*w+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)(lum>=q&&q<1?255:0);}
  return px;
 }
 internal Surface ErodedSurface(Surface s,double erode)
 {
  var q=Math.Clamp(Math.Round(erode*32)/32,0,1);var key=s.Key+"|erode:"+q.ToString("0.#####",CultureInfo.InvariantCulture);if(erodedSurfaces.TryGetValue(key,out var cached))return cached;
  var step=Math.Max(1,Math.Max(s.Width,s.Height)/256);var w=Math.Max(1,s.Width/step);var h=Math.Max(1,s.Height/step);var px=BuildErodedPixels(s,q,w,h,step);
  return erodedSurfaces.GetOrAdd(key,s with{Key=key,Width=w,Height=h,Bgra=px,PixelLoader=()=>BuildErodedPixels(s,q,w,h,step),TextureParameter=s.TextureParameter+" (Erode mask)"});
 }
 // Sova's sonar dome (ReverseDepthTest_v2): the thin vertical bar mask on the grid cylinder's per-cell UVs gives the scan grid lines.
 // Iso's arena sky motifs (SEQ_X_SkyPattern_MAT, additive): its parent defaults are the hexaflower motif SEQ_X_Gear_TFX, a vertical fade
 // mask, noise and a normal map; the motif is taken as the emissive colour (inferred from names and content; the generic rank would
 // pick the fade mask and draw solid panels).
 // Iso's loser-kill burst (SEQ_X_FlatLayers_MAT): the instance names only its dissolve inputs (DissolveMask/DissolveOverlay); the graph's
 // own default SEQ_X_FlatLayers_TFX, named after the material, is the hexaflower burst it shows (inferred from the names; the generic rank
 // drew the triangle erosion mask as a full square). Its EdgeMult dissolve is not applied.
 static readonly (string Parent,string Texture)[] TextureRoles=[("/ReverseDepthTest_v2","T_Mask_Ramp_Bar_Vertical_Thin_Middle"),("/SEQ_X_SkyPattern_MAT","SEQ_X_Gear_TFX"),("/SEQ_X_FlatLayers_MAT","SEQ_X_FlatLayers_TFX"),("/Radianite_Explosion_Dome","ball_dieoff")];
 // Materials without texture inputs drawn on meshes whose COLOR_0 alpha is an authored fade (inferred role, listed): Iso's return-marker
 // light pillar (additive, SEQ_X_MarkerLightPillar_SM: alpha 255 at the base, 0 at the top) fades along its height.
 static readonly string[] VertexAlphaRoles=["/SEQ_X_LightPillar_MAT"];
 // Parents whose bright emissive colour is not their first Color vector (that one is the dark base): Reyna's Devour beam
 // (Vampire_Q_Beam_B: Color dark violet, ColorB the bright tendril) and the Empress eye trail (Vampire_EyeTrail: colorA, colorB). The
 // role is inferred from the values and names; the graphs are not exported.
 // Iso's sky motifs expose unnamed Param/Param_01 vectors instead of Color/Tint. Param is the dark violet base,
 // Param_01 the brighter violet motif; selecting the latter is an explicit inferred graph role using its native HDR value.
 // The generic name filter otherwise returns white and erases that authored colour across the giant arena motifs.
 static readonly (string Parent,string Vector)[] TintRoles=[("/Vampire_Q_Beam_B","ColorB"),("/Vampire_EyeTrail","colorB"),("/SEQ_X_SkyPattern_MAT","Param_01")];
 // Whether SurfaceFor has a surface for this material, without reading its pictures.
 internal bool HasSurface(string? material,bool audit)=>material is not null&&materials.TryGetValue(material,out var m)&&Text(m,"blend")?.EndsWith("BLEND_ColoredTransmittanceOnly",StringComparison.Ordinal)!=true&&!(audit&&AuditSuppressed(m) is not null);
 internal static bool OwnColours(JsonElement m)=>Text(m,"blend") is { } blend&&(blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)||blend.EndsWith("BLEND_Masked",StringComparison.Ordinal))&&Field(Field(m,"textures"),"Albedo") is {ValueKind:JsonValueKind.Object} albedo&&Text(albedo,"file") is not null;
 // Whether a material shines by itself instead of being lit by the sun.
 internal bool OwnLight(string? material)=>material is not null&&materials.TryGetValue(material,out var m)&&Text(m,"shading")?.EndsWith("MSM_Unlit",StringComparison.Ordinal)==true;
 internal Surface? SurfaceFor(string? material)
 {
  if(material is null||DepthOnly(material))return null;var fullMask=Environment.GetEnvironmentVariable("MVM_VFX_FULL_MASK_OFF")!="1";var cacheKey=fullMask?material:material+"|mask-at-colour-size";
  var audit=InAuditContext;var cache=audit?auditSurfaces:surfaces;if(cache.TryGetValue(cacheKey,out var cached))return cached;
  var surface=BuildSurface(material,fullMask,audit,true);
  if(surface is null&&audit&&materials.TryGetValue(material,out var suppressed)&&AuditSuppressed(suppressed) is not null){cache[material]=null;return null;}
  return cache.GetOrAdd(cacheKey,surface);
 }
 Surface? BuildSurface(string material,bool fullMask,bool audit,bool recordAudit)
 {
  Surface? surface=null;
  // BLEND_ColoredTransmittanceOnly (only Reyna's Vampire_C_FakeLighting cards) multiplies the scene by a transmittance colour; the
  // renderer has no modulate blend, so these parts are not drawn rather than drawn as bright cards.
  if(materials.TryGetValue(material,out var m)&&Text(m,"blend")?.EndsWith("BLEND_ColoredTransmittanceOnly",StringComparison.Ordinal)!=true)
  {
   // audit: while an audited actor is placed (InAuditContext) the audit translation rules below apply; everywhere else every material
   // translates exactly as before. Graphs that need scene depth are not drawn at all (AuditSuppressed lists why).
   if(audit&&AuditSuppressed(m) is not null)return null;
   var blend=Text(m,"blend")??"EBlendMode::BLEND_Translucent";var shading=Text(m,"shading")??"";var unlit=shading.EndsWith("MSM_Unlit",StringComparison.Ordinal);var opaqueBlend=blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal);
   var textures=Field(m,"textures");var all=textures.ValueKind==JsonValueKind.Object?textures.EnumerateObject().Where(t=>Text(t.Value,"file") is not null).ToList():[];
   // Static switches named <Input>_aToggle (the generic VFX parents) turn a texture input on or off: a disabled input never contributes.
   var switches=Field(m,"switches");bool Switch(string name,bool fallback)=>switches.ValueKind==JsonValueKind.Object&&switches.TryGetProperty(name,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():fallback;
   all=all.Where(t=>Switch(t.Name.Split('_')[0]+"_aToggle",true)).ToList();var polar=Switch("Alpha_PolarCoord",false);
   // audit: a wind-vortex alpha (Jett's smoke-ball sweep cards: the generic graph's Alpha_Vortex_aToggle on 2_WindVortex_MI, or the dedicated
   // 2_WindVortex_MI_V2 graph) is sampled in polar coordinates twisted by Alpha_Vortex_Twist turns per unit radius, and the V2 graph's
   // Radial/Density fade it out at the card's inscribed circle. Drawn flat, the 7.5 m sweep card was a hard-edged band across the view.
   // The polar/twist/fade wiring is inferred from the parameter and graph names; the values are native.
   var vortex=audit&&Scalar(m,"Alpha_Vortex_Twist") is { } twist&&(Switch("Alpha_Vortex_aToggle",false)||Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Skip(1).Any(c=>Text(c,"path")?.Contains("Vortex",StringComparison.Ordinal)==true))?twist:(double?)null;
   var vortexRadial=vortex is not null?Scalar(m,"Radial"):null;var vortexDensity=Scalar(m,"Density")??1;if(vortex is not null)polar=true;
   var own=all.Where(t=>!t.Name.StartsWith("__referenced__",StringComparison.Ordinal)).ToList();var pool=own.Count>0?own:all;
   string[] prefer=unlit?["Emissive","Diffuse","Albedo","BaseColor","Base Color","Color","Texture","Tex","Glow","Shape","Mask"]:["Albedo","BaseColor","Base Color","Diffuse","Texture","Tex","Color","Emissive","Mask"];
   // audit: vertex-animation data (VAT position/normal textures, e.g. Clove's butterflies) is never a colour, and when every instance
   // texture is such data the parent graph's own defaults are ranked instead.
   // A matcap is a shading lookup and Black_* a constant input, never the colour; a parent default is ranked by its texture's name, where
   // "Tex"/"Texture" says nothing about its role (Miks' windup glow: Iris_C_Glowball_TFX, not tex_quads_02).
   // "2nd*" inputs are a secondary layer modulating the primary one (Sarge_SmokeFB_Inst in Miks' thumper destroy burst: 2ndColor/2ndAlpha
   // are dissolve noise over the FB smoke flipbook; taken as the colour and alpha the puff was a square of noise).
   string[] avoid=audit?["Normal","Nrm","_NM","Distort","Noise","Flow","Erode","Erosion","Panner","Ramp","LUT","Alpha","Opacity","Debug","VAT","_Pos_","Position","Velocity","matcap","__referenced__Black","2nd"]:["Normal","Nrm","_NM","Distort","Noise","Flow","Erode","Erosion","Panner","Ramp","LUT","Alpha","Opacity","Debug","MatCap"];
   int Rank(JsonProperty t){if(avoid.Any(x=>t.Name.Contains(x,StringComparison.OrdinalIgnoreCase)))return 500;var referenced=audit&&t.Name.StartsWith("__referenced__",StringComparison.Ordinal);var i=Array.FindIndex(prefer,o=>!(referenced&&o.StartsWith("Tex",StringComparison.Ordinal))&&t.Name.Contains(o,StringComparison.OrdinalIgnoreCase));return(i<0?100:i)+(t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?50:0);}
   if(audit&&own.Count>0&&own.All(t=>Rank(t)>=500))pool=all;
   // a material-side flipbook (Rows/Columns scalars) samples its flipbook sheet: prefer a *_FB texture there (inferred from the names)
   var flipbook=(audit?Scalar(m,"Columns","Column"):Scalar(m,"Columns")) is > 1&&Scalar(m,"Rows") is > 0;
   var color=pool.Where(t=>Rank(t)<500).OrderBy(t=>flipbook&&t.Name.EndsWith("_FB",StringComparison.Ordinal)?-1:Rank(t)).ThenBy(t=>t.Name,StringComparer.Ordinal).Select(t=>(JsonProperty?)t).FirstOrDefault();
   // Parents whose graphs sample a texture the parameters do not name: the texture role is inferred (listed, not general).
   foreach(var (parent,texture) in TextureRoles)if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(parent,StringComparison.Ordinal)==true))
    color=all.Where(t=>t.Name.EndsWith(texture,StringComparison.Ordinal)).Select(t=>(JsonProperty?)t).FirstOrDefault()??color;
   if(audit&&color is { } flat&&SheetCut(material) is { } cut&&SheetPicture(flat.Name,own.Concat(all).Select(t=>(t.Name,Text(t.Value,"path")?.Split('/')[^1]??"")),cut.Columns,cut.Rows) is { } sheetName)color=all.First(t=>t.Name==sheetName);
   // audit: a graph whose only colour candidate is a shared alpha-gradient mask (/VFX/Textures/AlphaGradient/; no instance texture
   // parameter names a colour) shapes opacity along graph-driven UVs. On a sprite or mesh particle (Sage's wall skirt Wraith_E_cacoonMask,
   // Gekko's plasma-burst rings Dome_Outter_Mask2 under polar stripe_scroll/outer_radius) drawn as the colour it was an opaque white disc
   // or card, so the scene does not draw it there. A ribbon's V runs from one side of the trail to the other: the mask is drawn across a
   // ribbon only when it falls off to both V edges, i.e. it is itself the trail's cross-section (GradientDouble: Dizzy's E/plasma-shot and
   // Jett's smoke-ball trails). A mask that stays bright across V gives no cross-section and is not drawn there either (Clove's decay trail
   // Wraith_hand_energy_mask, 512 x 128, varies only along U; drawn, its ribbon was a flat opaque band through its LUT): RibbonMask below.
   var gradientMask=audit&&own.Count==0&&color is { } gradientRef&&Text(gradientRef.Value,"path") is { } gradientPath&&gradientPath.Contains("/VFX/Textures/AlphaGradient/",StringComparison.Ordinal)?gradientPath.Split('/')[^1]:null;
   if(recordAudit&&gradientMask is not null)auditGradient[material]=$"graph-only alpha-gradient input ({gradientMask}) with no readable colour role on a sprite/mesh particle, not drawn";
   var alpha=pool.Where(t=>(t.Name.Contains("Alpha",StringComparison.OrdinalIgnoreCase)||t.Name.Contains("Opacity",StringComparison.OrdinalIgnoreCase))&&t.Name!=color?.Name&&!(audit&&t.Name.StartsWith("2nd",StringComparison.OrdinalIgnoreCase))).OrderBy(t=>t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?1:0).Select(t=>(JsonProperty?)t).FirstOrDefault();
   // An all-zero TeamColor vector is the placeholder the team-colour particle module overwrites at runtime by viewer relation (not
   // recorded): it is not taken as the tint.
   // audit: decal-only, enemy (FOE), damaged-state, specular and backface vectors are not the particle's tint (see AuditTintSkip).
   Vector3D tint=new(1,1,1);string? tintVector=null;var vectors=Field(m,"vectors");if(vectors.ValueKind==JsonValueKind.Object)foreach(var v in vectors.EnumerateObject())if((v.Name.Contains("Color",StringComparison.OrdinalIgnoreCase)||v.Name.Contains("Tint",StringComparison.OrdinalIgnoreCase))&&!(v.Name=="TeamColor"&&Num(v.Value,"R")==0&&Num(v.Value,"G")==0&&Num(v.Value,"B")==0)&&!(audit&&AuditTintSkip(v.Name))){tint=new(Num(v.Value,"R",1),Num(v.Value,"G",1),Num(v.Value,"B",1));tintVector=v.Name;break;}
   foreach(var (parent,vector) in TintRoles)if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(parent,StringComparison.Ordinal)==true)&&Field(vectors,vector) is {ValueKind:JsonValueKind.Object} role)
    {tint=new(Num(role,"R",1),Num(role,"G",1),Num(role,"B",1));tintVector=vector;}
   // A solid, lit thing with a colour picture of its own has its colours there. What else is called a colour in it belongs to something else (light
   // under the skin, a decal, the rim, the other team), and as a tint it turned Chamber's golden trap red and Tejo's drone black.
   var painted=!unlit&&OwnColours(m);if(painted){tint=new(1,1,1);tintVector=null;}
   var emissive=Scalar(m,"Emissive Mult","EmissiveMult","Emissive","Emissive Brightness","EmissiveBrightness","Emissive Intensity","EmissiveIntensity","Brightness","Intensity","Glow","Glow Intensity","Mult","ColorMultiplier")??1;var opacity=Scalar(m,"Opacity","OpacityMult","Opacity Mult")??1;
   (int W,int H,byte[] Px) Decode(string file)
   {
    var path=pinnedAssets is null?LegacyAssetPath(file,"texture"):TextureFile(file);
    using var stream=OpenTexture(path);var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var bmp=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);
    var w=bmp.PixelWidth;var h=bmp.PixelHeight;if(w>4096||h>4096)throw new InvalidDataException("Native VFX texture exceeds bounded decode.");var px=new byte[w*h*4];bmp.CopyPixels(px,w*4,0);return(w,h,px);
   }
   if(color is { } c&&Text(c.Value,"file") is { } file)
   {
    string? Named(string part)=>all.Where(t=>t.Name.Contains(part,StringComparison.OrdinalIgnoreCase)).Select(t=>Text(t.Value,"file")).FirstOrDefault();
    var (w,h,px)=Decode(file);var opaqueAlpha=true;for(var i=3;i<px.Length&&opaqueAlpha;i+=4)if(px[i]<217)opaqueAlpha=false;var key=file;
    if(recordAudit&&gradientMask is not null)auditRibbonMasks[material]=RibbonProfile(gradientMask,w,h,px);
    // audit: a coverage alpha vanishes at a sprite's border. A colour texture whose border is black yet whose alpha there is substantial
    // (mean > 0.15) carries packed data in that channel, not this colour's coverage (Clove's butterfly SMO_Butterfly_TFX: a corner
    // gradient; drawn with it each butterfly was a dark square): its opacity is the colour's luminance, as for an opaque-alpha mask.
    if(audit&&!opaqueAlpha&&AuditPackedAlpha(w,h,px)){opaqueAlpha=true;key+="+audit-lum";}
    // Both textures only parent-graph defaults (no instance parameter) and the colour texture carries its own alpha: that alpha wins
    // (the separate *Alpha* default then belongs to another graph branch, e.g. an erosion mask).
    var ownAlphaWins=!opaqueAlpha&&c.Name.StartsWith("__referenced__",StringComparison.Ordinal)&&alpha is { } aa&&aa.Name.StartsWith("__referenced__",StringComparison.Ordinal);
    // <Input>_Base_32Bit (generic VFX parents): the input texture carries its own alpha channel, which the separate alpha input then
    // multiplies (inferred from the switch name; without it the separate alpha replaces the colour texture's alpha as before).
    var ownAlpha=audit&&!opaqueAlpha&&Switch(c.Name.Split('_')[0]+"_Base_32Bit",false);
    if(!opaqueBlend&&!ownAlphaWins&&alpha is { } at&&Text(at.Value,"file") is { } alphaFile)
    {
     // Alpha_PolarCoord samples the alpha input at (angle, radius) about the UV centre: a radial gradient becomes a ring. audit: a tiny
     // (<= 4 texel) gradient lookup is sampled bilinearly as the GPU would, and when the instance clamps it (Alpha_ScaleV_Clamp) its
     // radius coordinate takes Alpha_ScaleV/Alpha_OffsetV (a static remap; unclamped remaps are left out because dynamic parameters
     // usually animate them, which the bundle does not resolve). Its key says so (+audit-tiny): textures are cached by material and key.
     var (aw,ah,apx)=Decode(alphaFile);var tiny=audit&&polar&&(aw<=4||ah<=4);
     key+="+"+alphaFile+(polar?"+polar":"")+(tiny?"+audit-tiny":"")+(ownAlpha?"+own":"")+(vortex is { } vk?"+vortex:"+vk.ToString(CultureInfo.InvariantCulture)+(vortexRadial is { } vr?":"+vr.ToString(CultureInfo.InvariantCulture)+":"+vortexDensity.ToString(CultureInfo.InvariantCulture):""):"");
     if(fullMask&&!polar&&(long)aw*ah>(long)w*h){px=Resample(px,w,h,aw,ah);w=aw;h=ah;key+="+full";}
     if(polar&&(w<64||h<64)){w=h=128;px=new byte[w*h*4];for(var i=0;i<px.Length;i++)px[i]=255;}
     var clampV=tiny&&Switch("Alpha_ScaleV_Clamp",false);var scaleV=clampV?Scalar(m,"Alpha_ScaleV")??1:1;var offsetV=clampV?Scalar(m,"Alpha_OffsetV")??0:0;
     double Lum(int ix,int iy){var j=(Math.Clamp(iy,0,ah-1)*aw+Math.Clamp(ix,0,aw-1))*4;return Math.Max(apx[j],Math.Max(apx[j+1],apx[j+2]));}
     for(var y=0;y<h;y++)for(var x=0;x<w;x++)
     {
      int ax=x*aw/w,ay=y*ah/h;double a;
      if(polar)
      {
       var dx=(x+.5)/w-.5;var dy=(y+.5)/h-.5;var u=(Math.Atan2(dy,dx)/(2*Math.PI)+1)%1;var r=Math.Min(.999,Math.Sqrt(dx*dx+dy*dy)*2)*scaleV+offsetV;if(clampV)r=Math.Clamp(r,0,.999);r=(r%1+1)%1;if(vortex is { } tw)u=((u+tw*r)%1+1)%1;
       if(tiny){var fx=u*aw-.5;var fy=r*ah-.5;var x0=(int)Math.Floor(fx);var y0=(int)Math.Floor(fy);var tx=fx-x0;var ty=fy-y0;a=(Lum(x0,y0)*(1-tx)+Lum(x0+1,y0)*tx)*(1-ty)+(Lum(x0,y0+1)*(1-tx)+Lum(x0+1,y0+1)*tx)*ty;}
       else a=Lum(Math.Min(aw-1,(int)(u*aw)),Math.Min(ah-1,(int)(r*ah)));
       if(vortexRadial is { } radial)a*=Math.Pow(Math.Clamp(1-Math.Sqrt(dx*dx+dy*dy)/Math.Max(.01,radial),0,1),Math.Max(.05,vortexDensity));
      }
      else a=Lum(ax,ay);
      var k=(y*w+x)*4+3;px[k]=(byte)Math.Round(ownAlpha?px[k]*a/255:a);
     }
    }
    // Greyscale masks with an opaque alpha channel drive translucent opacity from luminance (the usual particle-mask wiring).
    else if(opaqueAlpha&&!opaqueBlend)for(var i=0;i<px.Length;i+=4)px[i+3]=Math.Max(px[i],Math.Max(px[i+1],px[i+2]));
    // Reyna's wisp smoke parents (Vampire_Wisp_Smoke / _B) shape their noise texture with a sphere mask of their native Radius about the
    // sprite centre; a linear falloff to that radius is applied (the mask's hardness/density wiring is inferred, not reproduced).
    if(!opaqueBlend&&Scalar(m,"Radius") is { } smokeRadius&&Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(x=>Text(x,"path") is { } q&&(q.EndsWith("/Vampire_Wisp_Smoke",StringComparison.Ordinal)||q.EndsWith("/Vampire_Wisp_Smoke_B",StringComparison.Ordinal))))
    {
     key+="+sphere:"+smokeRadius.ToString(CultureInfo.InvariantCulture);
     for(var y=0;y<h;y++)for(var x=0;x<w;x++){var dx=(x+.5)/w-.5;var dy=(y+.5)/h-.5;var f=Math.Clamp(1-Math.Sqrt(dx*dx+dy*dy)/Math.Max(.01,smokeRadius),0,1);var i=(y*w+x)*4+3;px[i]=(byte)Math.Round(px[i]*f);}
    }
    // Emissive_ApplyLUT_aToggle: the grey input is remapped through the Emissive_LUT_Base gradient (a colour ramp texture sampled at
    // U = grey^Emissive_LUT_Base_Power * Emissive_LUT_ScaleU + Emissive_LUT_OffsetU, mid-V; Emissive_LUT_BaseMult tints it). The
    // gradient-map wiring is inferred from the parameter names; the LUT texture and its parameters are native.
    if(audit&&Switch("Emissive_ApplyLUT_aToggle",false)&&Text(Field(textures,"Emissive_LUT_Base"),"file") is { } lutName)
    {
     var (lw,lh,lpx)=Decode(lutName);var power=Scalar(m,"Emissive_LUT_Base_Power")??1;var lscale=Scalar(m,"Emissive_LUT_ScaleU")??1;var loffset=Scalar(m,"Emissive_LUT_OffsetU")??0;var mult=Color(m,"Emissive_LUT_BaseMult",out _)??new(1,1,1);var row=Math.Clamp(lh/2,0,lh-1);
     for(var i=0;i<px.Length;i+=4)
     {
      var grey=Math.Max(px[i],Math.Max(px[i+1],px[i+2]))/255.0;var u=Math.Clamp(Math.Pow(grey,power)*lscale+loffset,0,1);var fx=u*(lw-1);var x0=(int)Math.Floor(fx);var x1=Math.Min(lw-1,x0+1);var f=fx-x0;
      var a0=(row*lw+x0)*4;var a1=(row*lw+x1)*4;
      px[i]=(byte)Math.Clamp(Math.Round((lpx[a0]*(1-f)+lpx[a1]*f)*mult.Z),0,255);px[i+1]=(byte)Math.Clamp(Math.Round((lpx[a0+1]*(1-f)+lpx[a1+1]*f)*mult.Y),0,255);px[i+2]=(byte)Math.Clamp(Math.Round((lpx[a0+2]*(1-f)+lpx[a1+2]*f)*mult.X),0,255);
     }
     key+="+lut:"+lutName;
    }
    // audit: a material whose only colour source is a parent-default gradient LUT (no colour or tint vector besides the TeamColor
    // placeholder; Clove's decay trail) maps its greyscale mask through that LUT (U = grey, middle row). Inferred gradient-map wiring.
    else if(audit&&tintVector is null&&all.Where(t=>t.Name.Contains("LUT",StringComparison.OrdinalIgnoreCase)).Select(t=>(JsonProperty?)t).FirstOrDefault() is { } lutTex&&Text(lutTex.Value,"file") is { } lutFile&&AuditGrey(px))
    {
     var (lw,lh,lpx)=Decode(lutFile);
     if(lh<=8&&lw>=8){var row=lh/2;for(var i=0;i<px.Length;i+=4){var g=Math.Max(px[i],Math.Max(px[i+1],px[i+2]))/255.0*(lw-1);var x0=(int)g;var x1=Math.Min(lw-1,x0+1);var f=g-x0;var a0=(row*lw+x0)*4;var a1=(row*lw+x1)*4;for(var ch=0;ch<3;ch++)px[i+ch]=(byte)Math.Round(lpx[a0+ch]*(1-f)+lpx[a1+ch]*f);}key+="+audit-lut:"+lutFile;}
    }
    // A packed goo mask shaded by a matcap (Mosh Pit's burst: red the goo, green its lit part, blue the thin film): the mask gives coverage
    // and the normal map looks the matcap up. The graph is not exported; the wiring is inferred from the texture names and channels.
    else if(c.Name.EndsWith("_S",StringComparison.Ordinal)&&opaqueAlpha&&Named("matcap") is { } gooCap&&Named("Normal") is { } gooNormal)
    {
     var (mw,mh,mpx)=Decode(gooCap);var (nw,nh,npx)=Decode(gooNormal);
     for(var y=0;y<h;y++)for(var x=0;x<w;x++)
     {
      var i=(y*w+x)*4;var j=(y*nh/h*nw+x*nw/w)*4;double red=px[i+2]/255d,green=px[i+1]/255d,blue=px[i]/255d;
      var cap=mpx[(Math.Min(mh-1,npx[j+1]*mh/256)*mw+Math.Min(mw-1,npx[j+2]*mw/256))*4]/255d;
      var cover=Math.Clamp(Math.Max(red,green)+.35*blue,0,1);px[i]=px[i+1]=px[i+2]=cover<=.004?(byte)0:(byte)Math.Round(255*Math.Clamp(.45+.25*green+cap,0,1));px[i+3]=(byte)Math.Round(255*cover);
     }
     opaqueAlpha=false;key+="+goo-mask:"+gooCap;
    }
    // audit: a greyscale silhouette whose material shades it with a matcap (Gekko's goo flipbooks: *_matCap_* textures) takes the matcap's
    // mean over its sphere disc - the average shading of a rounded blob; the normal-mapped per-pixel lookup is not reproduced. Inferred from
    // the parameter names.
    else if(audit&&all.Where(t=>t.Name.Contains("matcap",StringComparison.OrdinalIgnoreCase)).Select(t=>(JsonProperty?)t).FirstOrDefault() is { } capTex&&Text(capTex.Value,"file") is { } capFile&&c.Name!=capTex.Name&&AuditGrey(px))
    {
     var (mw,mh,mpx)=Decode(capFile);double r=0,g=0,b=0;var count=0;
     for(var y=0;y<mh;y++)for(var x=0;x<mw;x++){var dx=(x+.5)/mw-.5;var dy=(y+.5)/mh-.5;if(dx*dx+dy*dy>=.25)continue;var j=(y*mw+x)*4;b+=mpx[j];g+=mpx[j+1];r+=mpx[j+2];count++;}
     if(count>0){b/=count*255;g/=count*255;r/=count*255;for(var i=0;i<px.Length;i+=4){px[i]=(byte)Math.Round(px[i]*b);px[i+1]=(byte)Math.Round(px[i+1]*g);px[i+2]=(byte)Math.Round(px[i+2]*r);}key+="+audit-matcap:"+capFile;}
    }
    surface=new(key,material,blend,shading,w,h,px,emissive,opacity,tint,opaqueAlpha,c.Name){PinnedTexture=pinnedAssets is not null,PixelLoader=recordAudit?()=>BuildSurface(material,fullMask,audit,false)!.Bgra:null};
    var expression=Field(m,"expression");var slot=Field(expression,"dynamic_parameters") is {ValueKind:JsonValueKind.Array} names?names.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToList().FindIndex(n=>n=="AnimPhase"||audit&&IsPhase(n)):-1;
    if(slot is>=0 and<4&&Field(expression,"functions") is {ValueKind:JsonValueKind.Array} functions&&functions.EnumerateArray().Any(f=>f.ValueKind==JsonValueKind.String&&f.GetString()=="/Engine/Functions/Engine_MaterialFunctions02/Texturing/FlipBook"))
    {
     var exact=Scalar(m,"Columns") is { } cs&&Scalar(m,"Rows") is { } rs?((int Columns,int Rows)?)((int)Math.Round(cs),(int)Math.Round(rs)):null;var grid=exact??SheetGrid(w,h,px);
     if(grid is { } g&&g.Columns>=1&&g.Rows>=1&&g.Columns*g.Rows>1)surface=surface with{Flipbook=new(slot,g.Columns,g.Rows,exact is not null)};
    }
   }
   else if(Scalar(m,"Radius") is { } radius&&!opaqueBlend)
   {
    // procedural sphere-mask glow: alpha = saturate(1 - r/Radius)^Density over the particle UV square (r from the centre)
    const int n=64;var px=new byte[n*n*4];var density=Scalar(m,"Density")??1;
    for(var y=0;y<n;y++)for(var x=0;x<n;x++){var dx=(x+.5)/n-.5;var dy=(y+.5)/n-.5;var r=Math.Sqrt(dx*dx+dy*dy);var a=Math.Pow(Math.Clamp(1-r/Math.Max(.01,radius),0,1),Math.Max(.05,density));var i=(y*n+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)Math.Round(a*255);}
    surface=new("radial:"+radius.ToString(CultureInfo.InvariantCulture)+":"+density.ToString(CultureInfo.InvariantCulture),material,blend,shading,n,n,px,emissive,opacity,tint,false,"procedural radial falloff"){PixelLoader=recordAudit?()=>BuildRadialPixels(radius,density):null};
   }
   else surface=new("white",material,blend,shading,1,1,[255,255,255,255],emissive,opacity,tint,true,"");
   // Mesh vertex colour switches: parent 0_GenericA01_MAT defaults both to false (its CachedExpressionData static switch values);
   // what the switch multiplies is inferred from its name, the graph is not exported.
   // audit: a "Column" scalar (Miks' IRIS_MeshFlipbook_MAT: Column 4, Rows 4) is the column count as well
   var flipbookColumns=(audit?Scalar(m,"Columns","Column"):Scalar(m,"Columns")) is > 1 and var fc?(int)Math.Round(fc):0;var flipbookRows=flipbookColumns>0&&Scalar(m,"Rows") is > 0 and var fr?(int)Math.Round(fr):0;
   var alphaRole=Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>VertexAlphaRoles.Any(r=>Text(c,"path")?.EndsWith(r,StringComparison.Ordinal)==true));
   if(surface is not null)surface=surface with{VertexColor=Switch("StaticMeshColor_aToggle",false),VertexAlpha=Switch("StaticMeshAlpha_aToggle",false)||alphaRole,Fades=Scalar(m,"FadeIn") is not null&&Scalar(m,"FadeOut") is not null,FlipColumns=flipbookColumns,FlipRows=flipbookRows,TintVector=tintVector,TintParameter=painted?null:tintVector??(Field(vectors,"TeamColor").ValueKind==JsonValueKind.Object?"TeamColor":null)};
   // audit: translucent shells with "Opacity Rim" parameters (Gekko's reclaim-orb bubble, Clove's decay bubble) take a per-vertex rim
   // opacity Multiply x (1 - |N.V|)^Power (inferred from the names: the graph's fresnel combination is not exported).
   if(audit&&surface is {Opaque:false}&&Scalar(m,"Opacity Rim Power") is > 0 and var rimPower&&Scalar(m,"Opacity Rim Multiply") is > 0 and var rimMultiply)surface=surface with{RimPower=rimPower,RimMultiply=rimMultiply,Key=surface.Key+"+rim"};
   // audit: likewise Fresnel_Exponent/Fresnel_Opacity (Miks' thumper dome Iris_C_Dome_Perf_MAT: 8 / 0.25); drawn uniformly it was an opaque
   // orange wall filling the view from inside the 5 m dome
   else if(audit&&surface is {Opaque:false}&&Scalar(m,"Fresnel_Exponent") is > 0 and var fresnelPower&&Scalar(m,"Fresnel_Opacity") is > 0 and var fresnelOpacity)surface=surface with{RimPower=fresnelPower,RimMultiply=fresnelOpacity,Key=surface.Key+"+rim"};
   // audit: "WPO Shrink when near" (Clove's circle particles): the graph shrinks the particle away within ShrinkOffset + ShrinkFadeLength
   // of the camera; translated as an opacity fade over that range (a camera-offset bloom card no longer veils the screen up close).
   if(audit&&surface is not null&&Switch("WPO Shrink when near",false))surface=surface with{NearOffset=Scalar(m,"ShrinkOffset")??100,NearFade=Scalar(m,"ShrinkFadeLength")??100};
  }
  return surface;
 }
 // Bilinear resample of a BGRA image (texel centres, clamped at the edges).
 static byte[] Resample(byte[] px,int w,int h,int nw,int nh)
 {
  var o=new byte[nw*nh*4];
  for(var y=0;y<nh;y++)
  {
   var fy=Math.Clamp((y+.5)*h/nh-.5,0,h-1);var y0=(int)fy;var y1=Math.Min(h-1,y0+1);var ty=fy-y0;
   for(var x=0;x<nw;x++)
   {
    var fx=Math.Clamp((x+.5)*w/nw-.5,0,w-1);var x0=(int)fx;var x1=Math.Min(w-1,x0+1);var tx=fx-x0;
    for(var c=0;c<4;c++){double a=px[(y0*w+x0)*4+c],b=px[(y0*w+x1)*4+c],d=px[(y1*w+x0)*4+c],e=px[(y1*w+x1)*4+c];o[(y*nw+x)*4+c]=(byte)Math.Round((a*(1-tx)+b*tx)*(1-ty)+(d*(1-tx)+e*tx)*ty);}
   }
  }
  return o;
 }
}
