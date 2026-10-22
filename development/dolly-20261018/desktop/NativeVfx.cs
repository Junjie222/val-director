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
 internal static string DataDirectory=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_DIR") is {Length:>0} dir?dir:Path.Combine(AppContext.BaseDirectory,"source-vfx");
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1"&&File.Exists(Path.Combine(DataDirectory,"native-vfx.json"));
 internal const string Evidence="Native exported blueprint components, Cascade modules, material-instance parameters, textures and meshes from the local install; particle random state, blueprint script and material graphs are reconstructed (parameter-level translation).";
 // VertexColor/VertexAlpha: the material's StaticMeshColor_aToggle/StaticMeshAlpha_aToggle static switches (generic VFX parent
 // 0_GenericA01_MAT, default false). That they multiply colour/opacity by the mesh vertex colour is inferred from their names.
 // Fades: the material exposes both FadeIn and FadeOut scalars (Iso's SEQ_X_1P_transition_MAT), which the owning FXC's fade timelines drive.
 // TintVector: the material vector taken as the tint (null: none). RimPower/RimMultiply: the audited materials' "Opacity Rim" parameters
 // (bubble shells: opacity = Multiply x (1 - |N.V|)^Power per mesh vertex; 0 = off).
 internal sealed record Surface(string Key,string Material,string Blend,string Shading,int Width,int Height,byte[] Bgra,double Emissive,double Opacity,Vector3D Tint,bool LuminanceAlpha,string TextureParameter,bool VertexColor=false,bool VertexAlpha=false,bool Fades=false,int FlipColumns=0,int FlipRows=0,string? TintVector=null,double RimPower=0,double RimMultiply=0,double NearOffset=0,double NearFade=0)
 {internal bool Additive=>Blend.Contains("Additive",StringComparison.Ordinal);internal bool Opaque=>Blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)||Blend.EndsWith("BLEND_Masked",StringComparison.Ordinal);internal bool Unlit=>Shading.EndsWith("MSM_Unlit",StringComparison.Ordinal);}
 // NamedMaterials: the required module's NamedMaterialOverrides resolved through the system's NamedMaterialSlots (mesh section i uses
 // entry i; a sprite uses entry 0). Generates: the (CustomName, event type) pairs of its ParticleModuleEventGenerator; Receives: its
 // ParticleModuleEventReceiverSpawn (event name, type, module properties).
 internal sealed record EventReceiver(string Name,string Type,JsonElement Properties);
 internal sealed record Emitter(int Index,string Name,JsonElement Required,JsonElement Spawn,JsonElement TypeData,JsonElement[] Modules,string? Material,string? Mesh,string Kind,double Duration,int Loops,double Delay,bool DelayFirstLoopOnly,double MaxLife,bool LocalSpace,bool KillOnCompleted,Vector3D Origin,Vector3D RotationDeg,string?[]? NamedMaterials=null,(string Name,string Type)[]? Generates=null,EventReceiver? Receives=null);
 internal sealed record ParticleSystemData(string Path,Emitter[] Emitters,int Disabled);
 internal sealed record Component(string Name,string Type,string? Parent,string? Socket,Vector3D Location,Vector3D RotationDeg,Vector3D Scale,bool Visible,string? Particle,string? Mesh,string?[] Materials,bool AutoActivate=true,string? Binding=null);
 // Perspective: HUD (camera-attached), 1P/3P (character-attached at AttachPoint with the perspective's emitter offset/rotation/scale),
 // team-enemy/team-ally (Comp_FXC_SpawnParticle_Team at the effect location) or component (a ParticleSystemComponent template).
 // Duration: the HUD component's ParticleDuration (seconds), when set.
 internal sealed record Hud(string Component,string Particle,Vector3D Offset,string? Socket,bool Camera,string? Perspective=null,string? Key=null,string? AttachPoint=null,Vector3D EmitterOffset=default,Vector3D EmitterRotation=default,Vector3D? EmitterScale=null,double? Duration=null);
 // Recorded effect-container RPCs (bundle recorded-effects.json, staged from the corrected parser export): Path is recorded where
 // Basis is "recorded", otherwise inferred (Basis says how). Times are replay milliseconds; LocationUe/YawDeg only for at-location effects.
 internal sealed record RecordedEffect(long TimeMs,int CharacterGuid,int Player,string Kind,int? EffectId,string? Path,string Basis,long? StopMs,double? TimedStateDuration,double? BuffDuration,int? Context,Point3D? LocationUe,double YawDeg);
 // Flags: the class default object's boolean properties (parents merged under the class's own), e.g. TeleportingToArena.
 internal sealed record Actor(string Path,Component[] Components,IReadOnlyDictionary<string,double> Scalars,JsonElement Curves,Hud[] HudParticles,IReadOnlyDictionary<string,string> Templates,IReadOnlyDictionary<string,bool>? Flags=null)
 {internal OtherComponent[] Other {get;init;}=[];}
 // A blueprint component the app does not draw (audio, montage, death camera, state/visibility FXC components; bundle g6+): its class and
 // the asset names its properties reference.
 internal sealed record OtherComponent(string Name,string Type,string[] Assets);
 // Colors: the mesh's COLOR_0 as stored (UNORM, no sRGB decode, as UE's VertexColor reads FColor); null when the mesh has no colour stream.
 internal sealed record MeshSection(Point3D[] Positions,Vector3D[] Normals,System.Windows.Point[] Uvs,int[] Indices,int Slot,Vector4[]? Colors=null);
 internal sealed record MeshData(string Path,MeshSection[] Sections,string?[] Slots,Rect3D Bounds);
 // Position is emitter-local (centimetres, UE axes) without the acceleration drift; Drift is the acceleration term, in the same space.
 internal sealed record Particle(Emitter Emitter,Surface? Surface,Point3D Position,Vector3D Drift,Vector3D Velocity,Vector3D Size,double R,double G,double B,double A,double Rotation,int Columns,int Rows,int Frame,int Next,double FrameBlend,Vector3D MeshRotationDeg,string Alignment,string AxisLock,double CameraOffset,double PivotU,double PivotV,double Age,double Life,long Id,(string Name,double Value)[]? Dynamic=null)
 {internal double? Param(string name){if(Dynamic is null)return null;foreach(var (n,v) in Dynamic)if(n==name)return v;return null;}}
 readonly Dictionary<string,ParticleSystemData> systems=new(StringComparer.Ordinal);readonly Dictionary<string,Actor> actors=new(StringComparer.Ordinal);
 readonly Dictionary<string,JsonElement> materials=new(StringComparer.Ordinal);readonly Dictionary<string,(string File,string?[] Slots)> meshFiles=new(StringComparer.Ordinal);readonly Dictionary<string,Surface?> surfaces=new(StringComparer.Ordinal);readonly Dictionary<string,MeshData?> meshes=new(StringComparer.Ordinal);
 readonly string directory;readonly JsonDocument document;
 static readonly object gate=new();static NativeVfx? bundled;
 internal static NativeVfx LoadBundled(){lock(gate)return bundled??=new(DataDirectory);}
 internal IReadOnlyList<RecordedEffect> RecordedEffects {get;private set;}=[];readonly Dictionary<string,JsonElement> componentClasses=new(StringComparer.Ordinal);
 // Class default properties of an FXC component class (bundle component_classes, e.g. Comp_FXC_HUD_Particle), when exported.
 internal JsonElement? ComponentClass(string path)=>componentClasses.TryGetValue(path,out var c)?c:null;
 // Skeleton sockets (bundle skeleton_sockets: SkeletalMeshSocket exports of the listed skeletons): parent bone and the relative
 // transform in UE bone space (cm, degrees). FXC particle components attach to sockets by name.
 internal sealed record SkeletonSocket(string Bone,Vector3D Location,Vector3D RotationDeg,Vector3D Scale);
 readonly Dictionary<string,Dictionary<string,SkeletonSocket>> skeletonSockets=new(StringComparer.Ordinal);
 internal SkeletonSocket? Socket(string skeleton,string name)=>skeletonSockets.TryGetValue(skeleton,out var s)&&s.TryGetValue(name,out var socket)?socket:null;
 internal static bool Flag(JsonElement? e,string name,bool fallback)=>e is { } x&&Bool(x,name,fallback);internal string? RecordedEffectsSha256 {get;private set;}
 internal int SystemCount=>systems.Count;internal int ActorCount=>actors.Count;internal int EmitterCount=>systems.Values.Sum(s=>s.Emitters.Length);internal int UnsupportedEmitters=>systems.Values.Sum(s=>s.Emitters.Count(e=>e.Kind=="unsupported"));internal int MeshCount=>meshFiles.Count;
 internal IReadOnlyCollection<string> ActorPaths=>actors.Keys;internal IReadOnlyCollection<string> SystemPaths=>systems.Keys;internal IReadOnlyCollection<string> MeshPaths=>meshFiles.Keys;internal IReadOnlyCollection<string> MaterialPaths=>materials.Keys;
 internal static string? Text(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 internal static double Num(JsonElement e,string n,double fallback=0)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():fallback;
 static bool Bool(JsonElement e,string n,bool fallback=false)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind is JsonValueKind.True or JsonValueKind.False?p.GetBoolean():fallback;
 internal static JsonElement Field(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)?p:default;
 static JsonElement Props(JsonElement module)=>Field(module,"properties");
 // A *_Seeded module is the same module with a fixed per-emitter random seed; the seeded stream is not recorded, so it evaluates as its
 // unseeded counterpart on the reconstructed stream.
 static string? ModuleKind(JsonElement module){var t=Text(module,"type");return t is not null&&t.EndsWith("_Seeded",StringComparison.Ordinal)?t[..^7]:t;}
 static Vector3D Vec(JsonElement e,double x=0,double y=0,double z=0)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"X",x),Num(e,"Y",y),Num(e,"Z",z)):new(x,y,z);
 static Vector3D Rot(JsonElement e)=>e.ValueKind==JsonValueKind.Object?new(Num(e,"Pitch"),Num(e,"Yaw"),Num(e,"Roll")):default;
 internal NativeVfx(string dir)
 {
  directory=dir;var bytes=File.ReadAllBytes(Path.Combine(dir,"native-vfx.json"));using(var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,"manifest.json"))))
  if(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=Text(manifest.RootElement,"native-vfx.json"))throw new InvalidDataException("Native VFX bundle changed after packaging.");
  document=JsonDocument.Parse(bytes);var root=document.RootElement;if(Text(root,"schema")!="mvm-native-vfx-1")throw new InvalidDataException("Native VFX schema changed.");
  foreach(var m in root.GetProperty("materials").EnumerateObject())materials[m.Name]=m.Value;
  foreach(var m in root.GetProperty("meshes").EnumerateObject())if(Text(m.Value,"file") is { } f)meshFiles[m.Name]=(f,Field(m.Value,"slots").ValueKind==JsonValueKind.Array?m.Value.GetProperty("slots").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToArray():[]);
  foreach(var s in root.GetProperty("particles").EnumerateObject())
  {
   var list=new List<Emitter>();var i=0;var disabled=0;
   foreach(var e in s.Value.GetProperty("emitters").EnumerateArray())
   {
    var index=i++;var required=Props(Field(e,"required"));if(Field(e,"enabled").ValueKind==JsonValueKind.False||!Bool(required,"bEnabled",true)){disabled++;continue;}
    var td=Field(e,"typedata");var tdType=Text(td,"type");
    var kind=tdType is null||tdType=="ParticleModuleTypeDataGpu"?"sprite":tdType=="ParticleModuleTypeDataMesh"?"mesh":tdType=="ParticleModuleTypeDataRibbon"?"ribbon":"unsupported";
    var mesh=kind=="mesh"&&Field(Props(td),"Mesh") is {ValueKind:JsonValueKind.Object} meshRef?Package(Text(meshRef,"ObjectPath")):null;if(kind=="mesh"&&(mesh is null||!meshFiles.ContainsKey(mesh)))kind="unsupported";
    var modules=Field(e,"modules").ValueKind==JsonValueKind.Array?e.GetProperty("modules").EnumerateArray().Where(m=>Bool(Props(m),"bEnabled",true)).ToArray():[];
    var lifetimes=modules.Where(m=>ModuleKind(m)=="ParticleModuleLifetime").Select(m=>Max(Props(m),"Lifetime")).ToArray();var maxLife=lifetimes.Length==0?0:lifetimes.Max();
    var material=Package(Text(Field(required,"Material"),"ObjectPath"))??Text(e,"material");
    var named=Field(required,"NamedMaterialOverrides").ValueKind==JsonValueKind.Array?required.GetProperty("NamedMaterialOverrides").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String&&Field(Field(s.Value,"named_slots"),x.GetString()!) is {ValueKind:JsonValueKind.String} slot?slot.GetString():null).ToArray():null;
    if(named is {Length:>0}&&named[0] is { } first)material=first;
    var generates=modules.Where(m=>ModuleKind(m)=="ParticleModuleEventGenerator"&&Field(Props(m),"Events").ValueKind==JsonValueKind.Array).SelectMany(m=>Props(m).GetProperty("Events").EnumerateArray()).Where(x=>Text(x,"CustomName") is not null).Select(x=>(Text(x,"CustomName")!,Text(x,"Type")??"")).ToArray();
    var receiver=modules.Where(m=>ModuleKind(m)=="ParticleModuleEventReceiverSpawn"&&Text(Props(m),"EventName") is not null).Select(m=>new EventReceiver(Text(Props(m),"EventName")!,Text(Props(m),"EventGeneratorType")??"",Props(m))).FirstOrDefault();
    list.Add(new(index,Text(e,"emitter")??Text(e,"name")??"emitter",required,Props(Field(e,"spawn")),td,modules,material,mesh,kind,Num(required,"EmitterDuration",1) is var duration&&duration>1e-4?duration:double.PositiveInfinity,(int)Num(required,"EmitterLoops",0),Num(required,"EmitterDelay"),Bool(required,"bDelayFirstLoopOnly"),maxLife,Bool(required,"bUseLocalSpace"),Bool(required,"bKillOnCompleted"),Vec(Field(required,"EmitterOrigin")),Rot(Field(required,"EmitterRotation")),named,generates.Length>0?generates:null,receiver));
   }
   systems[s.Name]=new(s.Name,[..list],disabled);
  }
  foreach(var a in root.GetProperty("actors").EnumerateObject())
  {
   var comps=new List<Component>();
   if(Field(a.Value,"components").ValueKind==JsonValueKind.Array)foreach(var c in a.Value.GetProperty("components").EnumerateArray())
   {
    var mats=Field(c,"materials").ValueKind==JsonValueKind.Array?c.GetProperty("materials").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():null).ToArray():[];
    comps.Add(new(Text(c,"name")??"",Text(c,"type")??"",Text(c,"parent"),Text(c,"socket"),Vec(Field(c,"location")),Rot(Field(c,"rotation")),Vec(Field(c,"scale"),1,1,1),Bool(c,"visible",true)&&!Bool(c,"hidden"),Text(c,"particle"),Text(c,"mesh"),mats,Bool(c,"auto_activate",true),Text(c,"binding")));
   }
   var scalars=new Dictionary<string,double>(StringComparer.Ordinal);if(Field(a.Value,"scalars").ValueKind==JsonValueKind.Object)foreach(var s in a.Value.GetProperty("scalars").EnumerateObject())if(s.Value.ValueKind==JsonValueKind.Number)scalars[s.Name]=s.Value.GetDouble();
   var hud=Field(a.Value,"hud").ValueKind==JsonValueKind.Array?a.Value.GetProperty("hud").EnumerateArray().Where(h=>Text(h,"particle") is not null).Select(h=>new Hud(Text(h,"component")??"",Text(h,"particle")!,Vec(Field(h,"offset")),Text(h,"socket"),Bool(h,"attach_camera"),
    Text(h,"perspective"),Text(h,"key"),Text(h,"attach_point"),Vec(Field(h,"emitter_offset")),Rot(Field(h,"emitter_rotation")),Field(h,"emitter_scale").ValueKind==JsonValueKind.Object?Vec(Field(h,"emitter_scale"),1,1,1):null,Field(h,"duration").ValueKind==JsonValueKind.Number?h.GetProperty("duration").GetDouble():null)).ToArray():[];
   var templates=new Dictionary<string,string>(StringComparer.Ordinal);if(Field(a.Value,"templates").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("templates").EnumerateObject())if(x.Value.ValueKind==JsonValueKind.String)templates[x.Name]=x.Value.GetString()!;
   var flags=new Dictionary<string,bool>(StringComparer.Ordinal);if(Field(a.Value,"flags").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("flags").EnumerateObject())if(x.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)flags[x.Name]=x.Value.GetBoolean();
   var other=Field(a.Value,"other_components").ValueKind==JsonValueKind.Array?a.Value.GetProperty("other_components").EnumerateArray().Select(o=>new OtherComponent(Text(o,"name")??"",Text(o,"type")??"",Field(o,"assets").ValueKind==JsonValueKind.Array?o.GetProperty("assets").EnumerateArray().Select(x=>x.GetString()??"").ToArray():[])).ToArray():[];
   actors[a.Name]=new(a.Name,[..comps],scalars,Field(a.Value,"curves"),hud,templates,flags){Other=other};
  }
  if(Field(root,"skeleton_sockets").ValueKind==JsonValueKind.Object)foreach(var k in root.GetProperty("skeleton_sockets").EnumerateObject())
  {var map=new Dictionary<string,SkeletonSocket>(StringComparer.Ordinal);foreach(var x in k.Value.EnumerateObject())if(Text(x.Value,"bone") is { } bone)map[x.Name]=new(bone,Vec(Field(x.Value,"location")),Rot(Field(x.Value,"rotation")),Vec(Field(x.Value,"scale"),1,1,1));skeletonSockets[k.Name]=map;}
  if(Field(root,"component_classes").ValueKind==JsonValueKind.Object)foreach(var c in root.GetProperty("component_classes").EnumerateObject())componentClasses[c.Name]=c.Value;
  // Recorded effect timeline (optional): hash-pinned by both the bundle and its manifest file list.
  if(Text(root,"recorded_effects_sha256") is { } effectsHash)
  {
   var file=Path.Combine(dir,"recorded-effects.json");var effectBytes=File.ReadAllBytes(file);using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,"manifest.json")));
   var listed=Field(manifest.RootElement,"files").ValueKind==JsonValueKind.Array&&manifest.RootElement.GetProperty("files").EnumerateArray().Any(f=>Text(f,"file")=="recorded-effects.json"&&Text(f,"sha256")==effectsHash);
   if(!listed||Convert.ToHexString(SHA256.HashData(effectBytes)).ToLowerInvariant()!=effectsHash)throw new InvalidDataException("Native VFX recorded effects changed after packaging.");
   using var effects=JsonDocument.Parse(effectBytes);var er=effects.RootElement;if(Text(er,"schema")!="mvm-iso-ult-effects-1"||Text(er,"source_replay_sha256")!=ReplayClip.ExpectedReplaySha256)throw new InvalidDataException("Native VFX recorded effects identity changed.");
   RecordedEffects=er.GetProperty("recorded_effects").EnumerateArray().Select(x=>{var l=Field(x,"location_ue");Point3D? loc=l.ValueKind==JsonValueKind.Array&&l.GetArrayLength()==3&&l.EnumerateArray().All(v=>v.ValueKind==JsonValueKind.Number)?new(l[0].GetDouble(),l[1].GetDouble(),l[2].GetDouble()):null;
    long? Long(string n)=>Field(x,n).ValueKind==JsonValueKind.Number?x.GetProperty(n).GetInt64():null;double? Dbl(string n)=>Field(x,n).ValueKind==JsonValueKind.Number?x.GetProperty(n).GetDouble():null;
    return new RecordedEffect(x.GetProperty("t_ms").GetInt64(),x.GetProperty("character_guid").GetInt32(),x.GetProperty("player").GetInt32(),Text(x,"kind")??"",(int?)Long("effect_id"),Text(x,"container_path"),Text(x,"path_basis")??"",Long("stop_ms"),Dbl("timed_state_duration"),Dbl("buff_duration"),(int?)Long("ctx"),loc,Num(Field(x,"rotation_ue"),"yaw"));}).ToArray();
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
 readonly Dictionary<string,ScreenBuffParameters?> screenBuffs=new(StringComparer.Ordinal);
 internal ScreenBuffParameters? ScreenBuff(string? material)
 {
  if(material is null)return null;if(screenBuffs.TryGetValue(material,out var cached))return cached;ScreenBuffParameters? result=null;
  if(materials.TryGetValue(material,out var m)&&Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith("ScreenBuff",StringComparison.Ordinal)==true)&&TexturePath(m,"TextureA") is { } a)
  {
   double S(string n,double f)=>Scalar(m,n)??f;
   result=new(a,TexturePath(m,"TextureB"),TexturePath(m,"Gradient"),TexturePath(m,"AlphaGradient_Global")??TexturePath(m,"Gradient"),Color(m,"Color",out _)??new(.1,0,.1),Color(m,"ColorB",out _)??new(0,0,0),
    S("TextureAPwr",1),S("TextureAMultiply",1),S("AlphaDissolve_Add",0),S("GradientMultiplyColor",1),S("GradientMultiplyColor_B",1),[S("TextureAUtile",1),S("TextureAVtile",1)],[S("TextureAUScoll",0),S("TextureAVScoll",0)],[S("TextureBUtile",1),S("TextureBVtile",1)],S("TextureBVScoll",0),S("TextureBMultiplyU",0));
  }
  screenBuffs[material]=result;return result;
 }
 internal string? TexturePath(JsonElement material,string name){var t=Field(Field(material,"textures"),name);return Text(t,"file") is { } f?Path.Combine(directory,f):null;}
 static double Max(JsonElement p,string name)
 {var d=Field(p,name);var t=Field(d,"Table");var v=Field(t,"Values");if(v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()>0)return v.EnumerateArray().Max(x=>x.GetDouble());return Num(d,"MaxValue",Num(d,"Constant",0));}
 // Hash noise in [0,1) per (seed, emitter, particle, stream). Native random state is not recorded; this is the reconstructed stream.
 internal static double Unit(int seed,int emitter,long particle,int stream)
 {unchecked{ulong v=(ulong)(uint)seed*0x9E3779B97F4A7C15UL^(ulong)(uint)emitter*0xC2B2AE3D27D4EB4FUL^(ulong)particle*0x165667B19E3779F9UL^(ulong)(uint)stream*0x27D4EB2F165667C5UL;v^=v>>33;v*=0xff51afd7ed558ccdUL;v^=v>>33;v*=0xc4ceb9fe1a85ec53UL;v^=v>>33;return(v>>11)*(1.0/9007199254740992.0);}}
 // Cooked FRawDistribution lookup tables: Op1 = value per entry, Op2 = min/max per entry (SubEntryStride), sampled at (t-bias)*scale.
 // A table without layout fields is the baked constant (width values) or uniform (2*width values) form. Unlocked vector axes each
 // take their own reconstructed random value.
 internal static double[]? Dist(JsonElement props,string name,double time,double random,int width=1)
 {
  var d=Field(props,name);if(d.ValueKind!=JsonValueKind.Object)return null;var t=Field(d,"Table");var raw=Field(t,"Values");
  var locked=(int)Num(t,"LockFlag",width==1?4:0)!=0;double Rand(int axis)=>locked||axis==0?random:(random*(7.31+axis*3.17)+axis*.381)%1;
  if(raw.ValueKind!=JsonValueKind.Array||raw.GetArrayLength()==0)
  {
   if(width==1&&d.TryGetProperty("MinValue",out var mn)&&d.TryGetProperty("MaxValue",out var mx))return[mn.GetDouble()+(mx.GetDouble()-mn.GetDouble())*random];
   if(width==3&&d.TryGetProperty("MinValueVec",out var a)&&d.TryGetProperty("MaxValueVec",out var b)){var lo=Vec(a);var hi=Vec(b);return[lo.X+(hi.X-lo.X)*Rand(0),lo.Y+(hi.Y-lo.Y)*Rand(1),lo.Z+(hi.Z-lo.Z)*Rand(2)];}
   if(width==1&&d.TryGetProperty("Constant",out var k)&&k.ValueKind==JsonValueKind.Number)return[k.GetDouble()];
   return null;
  }
  var values=raw.EnumerateArray().Select(v=>v.GetDouble()).ToArray();var result=new double[width];
  if(!t.TryGetProperty("EntryCount",out _))
  {
   if(values.Length>=2*width&&values.Length<3*width){for(var axis=0;axis<width;axis++)result[axis]=values[axis]+(values[width+axis]-values[axis])*Rand(axis);return result;}
   for(var axis=0;axis<width;axis++)result[axis]=values[Math.Min(axis,values.Length-1)];return result;
  }
  var count=(int)Num(t,"EntryCount",1);var stride=(int)Num(t,"EntryStride",width);var op=(int)Num(t,"Op",1);var sub=(int)Num(t,"SubEntryStride",width);
  if(count<=0||stride<=0||values.Length<count*stride)return null;var index=Math.Clamp((time-Num(t,"TimeBias"))*Num(t,"TimeScale",0),0,count-1);var i=(int)Math.Floor(index);var j=Math.Min(count-1,i+1);var f=index-i;
  for(var axis=0;axis<width;axis++){var ax=Math.Min(axis,stride-1);var r=Rand(axis);double S(int row){var a=values[row*stride+ax];return op==2&&sub+ax<stride?a+(values[row*stride+sub+ax]-a)*r:a;}result[axis]=S(i)+(S(j)-S(i))*f;}
  return result;
 }
 static Vector3D V3(double[]? v,Vector3D fallback)=>v is null?fallback:new(v[0],v.Length>1?v[1]:v[0],v.Length>2?v[2]:v[0]);
 // Particle births of one loop: rate curves integrated over emitter time (birth j at cumulative count j+1), plus bursts. An emitter
 // with zero duration never loops: its rate is constant (sampled at emitter time 0) and its bursts fire once.
 IEnumerable<(long Id,double Birth)> Births(Emitter e,int seed,int loop,double loopStart,double within,double lookback,int cap,bool rate)
 {
  var D=e.Duration;var count=0;var start=Math.Max(0,within-lookback);
  double R(double f)=>(Dist(e.Spawn,"Rate",f,.5)?[0]??0)*(Dist(e.Spawn,"RateScale",f,.5)?[0]??1);
  if(rate&&Bool(e.Spawn,"bProcessSpawnRate",true)&&Field(e.Spawn,"Rate").ValueKind==JsonValueKind.Object)
  {
   // Cascade samples the rate at the emitter time in seconds (within the loop; unbounded for a zero-duration emitter)
   const double dt=1/120d;var steps=(int)Math.Min(20000,Math.Ceiling(within/dt));double cumulative=0;long next=0;var ra=Math.Max(0,R(0));
   for(var s=0;s<steps&&count<cap;s++)
   {
    var a=s*dt;var b=Math.Min(within,(s+1)*dt);var rb=Math.Max(0,R(b));var seg=(ra+rb)*.5*(b-a);
    while(next+1<=cumulative+seg&&count<cap){var need=next+1-cumulative;var tt=seg<=0?a:a+(b-a)*need/seg;if(tt>within)break;if(tt>=start){yield return(loop*1_000_000L+next,loopStart+tt);count++;}next++;}
    cumulative+=seg;ra=rb;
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
 IEnumerable<(long Id,double Birth)> UnitBirths(Emitter e,JsonElement module,Func<double,Point3D> path,double from,double to,int cap)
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
 internal List<Particle> Evaluate(ParticleSystemData system,double age,int seed,double stopAge=double.PositiveInfinity,int maxPerEmitter=400,Func<double,Point3D>? path=null)
 {
  var output=new List<Particle>();if(age<0)return output;
  foreach(var e in system.Emitters)
  {
   if(e.Kind=="unsupported")continue;var surface=e.Kind is "sprite" or "ribbon"?SpriteSurfaceFor(e.Material):SurfaceFor(e.Material);var t=age-e.Delay;if(t<0)continue;var lookback=e.MaxLife>0?e.MaxLife:double.PositiveInfinity;var count=0;
   var once=double.IsPositiveInfinity(e.Duration);var period=once?double.PositiveInfinity:e.DelayFirstLoopOnly||e.Delay<=0?e.Duration:e.Duration+e.Delay;
   var lastLoop=once?0:(int)Math.Floor(t/period);if(e.Loops>0)lastLoop=Math.Min(lastLoop,e.Loops-1);
   var completeAt=!once&&e.Loops>0?e.Delay+e.Loops*period-(e.DelayFirstLoopOnly||e.Delay<=0?0:e.Delay):double.PositiveInfinity;_=completeAt;
   var perUnit=e.Modules.FirstOrDefault(m=>ModuleKind(m)=="ParticleModuleSpawnPerUnit");var unitSpawn=perUnit.ValueKind==JsonValueKind.Object&&path is not null;
   var rate=!unitSpawn||Bool(Props(perUnit),"bProcessSpawnRate",true)&&!Bool(Props(perUnit),"bIgnoreSpawnRateWhenMoving");
   void Add(long id,double birth,double loopStart,Vector3D offset=default,Vector3D inherit=default){if(count>=maxPerEmitter)return;var a=t-birth;if(a<0)return;var p=Sample(e,surface,seed,id,a,birth-loopStart,once?t:Math.Min(e.Duration,t-loopStart),offset,inherit);if(p is null||double.IsPositiveInfinity(p.Life)&&age>=stopAge)return;output.Add(p);count++;}
   if(e.Receives is not null)foreach(var x in EventBirths(system,e,seed,age,stopAge,0,maxPerEmitter))Add(x.Id,x.BirthSystem-e.Delay,0,x.Offset,x.Velocity);
   if(unitSpawn){var end=Math.Min(t,stopAge-e.Delay);if(end>0)foreach(var (id,birth) in UnitBirths(e,perUnit,s=>path!(s+e.Delay),double.IsInfinity(lookback)?0:Math.Max(0,t-lookback),end,maxPerEmitter))Add(id,birth,0);}
   var firstLoop=once||double.IsInfinity(lookback)?0:Math.Max(0,(int)Math.Floor((t-lookback)/period)-1);
   for(var loop=firstLoop;loop<=lastLoop&&count<maxPerEmitter;loop++)
   {
    var loopStart=once?0:loop*period;var within=Math.Min(t-loopStart,e.Duration);if(within<0)continue;var spawnEnd=Math.Min(within,stopAge-e.Delay-loopStart);if(spawnEnd<0)continue;
    foreach(var (id,birth) in Births(e,seed,loop,loopStart,spawnEnd,double.IsInfinity(lookback)?double.PositiveInfinity:lookback+(within-spawnEnd),maxPerEmitter,rate))Add(id,birth,loopStart);
   }
  }
  return output;
 }
 // Cascade events, statelessly (translation of ParticleModuleEventGenerator -> ParticleModuleEventReceiverSpawn): every particle of a
 // generator emitter in the same system whose generator lists (receiver EventName, EventGeneratorType) fires once - a spawn event at its
 // birth, a death event at birth + lifetime (never for infinite lifetimes); collision/burst/Kismet events are not evaluated. Each firing
 // spawns SpawnCount receiver particles at the generator particle's position at that moment (the system origin with bUsePSysLocation),
 // with its velocity times InheritVelocityScale. Generators may themselves be receivers (chains, depth <= 3). Ids derive from the
 // generator emitter, generator particle id and spawn index, so any frame is directly seekable. BirthSystem is in system seconds.
 internal IEnumerable<(long Id,double BirthSystem,Vector3D Offset,Vector3D Velocity)> EventBirths(ParticleSystemData system,Emitter receiver,int seed,double age,double stopAge,int depth,int cap)
 {
  if(receiver.Receives is not { } rx||depth>3)yield break;var count=0;var usePsys=Bool(rx.Properties,"bUsePSysLocation");
  foreach(var g in system.Emitters.Where(g=>g!=receiver&&g.Kind!="unsupported"&&g.Generates?.Any(x=>x.Name==rx.Name&&x.Type==rx.Type)==true))
  {
   var death=rx.Type.EndsWith("EPET_Death",StringComparison.Ordinal);if(!death&&!rx.Type.EndsWith("EPET_Spawn",StringComparison.Ordinal))continue;
   foreach(var b in GeneratorBirths(system,g,seed,age,stopAge,depth))
   {
    if(count>=cap)yield break;var ef=Math.Max(0,b.BirthSystem-g.Delay-b.LoopStart);double life=0;foreach(var m in g.Modules)if(ModuleKind(m)=="ParticleModuleLifetime")life=Dist(Props(m),"Lifetime",ef,Unit(seed,g.Index,b.Id,1))?[0]??life;
    if(death&&life<=0)continue;var at=death?life:0;var eventTime=b.BirthSystem+at;if(eventTime>age)continue;
    var gp=Sample(g,null,seed,b.Id,Math.Max(0,at-1e-4),ef,eventTime-g.Delay-b.LoopStart,b.Offset,b.Velocity);if(gp is null)continue;
    var n=(int)Math.Round(Dist(rx.Properties,"SpawnCount",eventTime,Unit(seed,receiver.Index,b.Id,40))?[0]??1);var inherit=V3(Dist(rx.Properties,"InheritVelocityScale",eventTime,.5,3),new(1,1,1));
    var velocity=new Vector3D(gp.Velocity.X*inherit.X,gp.Velocity.Y*inherit.Y,gp.Velocity.Z*inherit.Z);var offset=usePsys?default:(Vector3D)gp.Position+gp.Drift;
    for(var k=0;k<n&&count<cap;k++){yield return(9_000_000_000L+g.Index*100_000_000L+b.Id*16+k,eventTime,offset,velocity);count++;}
   }
  }
 }
 // Every birth of a generator emitter from activation up to `age` (system seconds), including its own event births.
 IEnumerable<(long Id,double BirthSystem,double LoopStart,Vector3D Offset,Vector3D Velocity)> GeneratorBirths(ParticleSystemData system,Emitter g,int seed,double age,double stopAge,int depth)
 {
  var t=age-g.Delay;if(t>=0)
  {
   var once=double.IsPositiveInfinity(g.Duration);var period=once?double.PositiveInfinity:g.DelayFirstLoopOnly||g.Delay<=0?g.Duration:g.Duration+g.Delay;var lastLoop=once?0:(int)Math.Floor(t/period);if(g.Loops>0)lastLoop=Math.Min(lastLoop,g.Loops-1);
   for(var loop=0;loop<=lastLoop&&loop<64;loop++)
   {
    var loopStart=once?0:loop*period;var within=Math.Min(t-loopStart,g.Duration);var spawnEnd=Math.Min(within,stopAge-g.Delay-loopStart);if(within<0||spawnEnd<0)continue;
    foreach(var (id,birth) in Births(g,seed,loop,loopStart,spawnEnd,double.PositiveInfinity,512,true))yield return(id,birth+g.Delay,loopStart,default,default);
   }
  }
  if(g.Receives is not null)foreach(var x in EventBirths(system,g,seed,age,stopAge,depth+1,512))yield return(x.Id,x.BirthSystem,0,x.Offset,x.Velocity);
 }
 // ef = the particle's spawn time in emitter seconds (spawn-module distributions); now = the current emitter time in seconds
 // (update modules with bEmitterTime); rel = age / lifetime (over-life modules).
 Particle? Sample(Emitter e,Surface? surface,int seed,long id,double age,double ef,double now,Vector3D spawnOffset=default,Vector3D inheritVelocity=default)
 {
  double R(int stream)=>Unit(seed,e.Index,id,stream);
  List<(string,double)>? dynamic=null;Vector3D? direct=null;JsonElement? rateOverLife=null;double life=0;Vector3D size=new(1,1,1);Vector3D loc=default,vel=default,acc=default;double drag=0;double cr=1,cg=1,cb=1,ca=1;double rot=0,rotRate=0;Vector3D meshRot=default,meshRate=default;double sub=-1;double camOffset=0;double pivotU=.5,pivotV=.5;var axisLock="";double movieFps=0;
  foreach(var m in e.Modules)if(ModuleKind(m)=="ParticleModuleLifetime")life=Dist(Props(m),"Lifetime",ef,R(1))?[0]??life;
  var infinite=life<=0;if(!infinite&&age>=life)return null;var rel=infinite?0:age/life;
  if(e.Kind=="mesh"){var rpy=Dist(Props(e.TypeData),"RollPitchYawRange",ef,R(30),3);if(rpy is not null)meshRot+=new Vector3D(rpy[1]*360,rpy[2]*360,rpy[0]*360);}
  foreach(var m in e.Modules)
  {
   var p=Props(m);switch(ModuleKind(m))
   {
    case "ParticleModuleSize":size=V3(Dist(p,"StartSize",ef,R(2),3),size);break;
    case "ParticleModuleSizeMultiplyLife":{var s=Dist(p,"LifeMultiplier",rel,R(3),3);if(s is not null){if(Bool(p,"MultiplyX",true))size.X*=s[0];if(Bool(p,"MultiplyY",true))size.Y*=s[1];if(Bool(p,"MultiplyZ",true))size.Z*=s[2];}break;}
    case "ParticleModuleSizeScale":{var s=Dist(p,"SizeScale",rel,R(3),3);if(s is not null){size.X*=s[0];size.Y*=s[1];size.Z*=s[2];}break;}
    case "ParticleModuleColor":{var c=Dist(p,"StartColor",ef,R(4),3);if(c is not null){cr=c[0];cg=c[1];cb=c[2];}ca=Dist(p,"StartAlpha",ef,R(5))?[0]??ca;break;}
    case "ParticleModuleColorOverLife":{var c=Dist(p,"ColorOverLife",rel,R(4),3);if(c is not null){cr=c[0];cg=c[1];cb=c[2];}ca=Dist(p,"AlphaOverLife",rel,R(5))?[0]??ca;break;}
    case "ParticleModuleColorScaleOverLife":{var x=Bool(p,"bEmitterTime")?now:rel;var c=Dist(p,"ColorScaleOverLife",x,R(6),3);if(c is not null){cr*=c[0];cg*=c[1];cb*=c[2];}ca*=Dist(p,"AlphaScaleOverLife",x,R(7))?[0]??1;break;}
    case "ParticleModuleLocation":loc+=V3(Dist(p,"StartLocation",ef,R(8),3),default);break;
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
     // Positive_/Negative_ axis flags (UParticleModuleLocationPrimitiveBase::DetermineUnitDirection): both off removes that axis (the
     // other radial axis then spans [-radius, radius]), one off keeps only the other sign; the height axis likewise
     var (na,nb)=axis.EndsWith("_X",StringComparison.Ordinal)?("Y","Z"):axis.EndsWith("_Y",StringComparison.Ordinal)?("X","Z"):("X","Y");
     bool Off(string a)=>!Bool(p,"Positive_"+a,true)&&!Bool(p,"Negative_"+a,true);double Sign(string a,double v)=>Bool(p,"Positive_"+a,true)&&Bool(p,"Negative_"+a,true)?v:Bool(p,"Positive_"+a,true)?Math.Abs(v):Bool(p,"Negative_"+a,true)?-Math.Abs(v):0;
     var ua=Math.Cos(phi)*r;var ub=Math.Sin(phi)*r;var line=Bool(p,"SurfaceOnly")?(R(11)<.5?-radius:radius):(R(11)*2-1)*radius;
     if(Off(na)&&Off(nb))ua=ub=0;else if(Off(na)){ua=0;ub=line;}else if(Off(nb)){ub=0;ua=line;}ua=Sign(na,ua);ub=Sign(nb,ub);h=Sign(along.X!=0?"X":along.Y!=0?"Y":"Z",h);
     Vector3D Axis(string a)=>a=="X"?new(1,0,0):a=="Y"?new(0,1,0):new(0,0,1);var radialVec=Axis(na)*ua+Axis(nb)*ub;
     loc+=radialVec+along*h+V3(Dist(p,"StartLocation",ef,R(14),3),default);if(Bool(p,"Velocity"))vel+=radialVec*(Dist(p,"VelocityScale",ef,R(15))?[0]??1);break;
    }
    case "ParticleModuleVelocity":case "ParticleModuleVelocity_Seeded":{vel+=V3(Dist(p,"StartVelocity",ef,R(16),3),default);var radial=Dist(p,"StartVelocityRadial",ef,R(17))?[0]??0;if(radial!=0&&loc.LengthSquared>1e-9){var d=loc;d.Normalize();vel+=d*radial;}break;}
    case "ParticleModuleVelocityCone":{var angle=(Dist(p,"Angle",ef,R(16))?[0]??0)*Math.PI;var speed=Dist(p,"Velocity",ef,R(17))?[0]??0;var dir=Vec(Field(p,"Direction"),0,0,1);if(dir.LengthSquared<1e-9)dir=new(0,0,1);dir.Normalize();var side=Vector3D.CrossProduct(dir,Math.Abs(dir.Z)>.9?new(1,0,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(dir,side);var th=R(18)*angle;var ph=R(19)*2*Math.PI;vel+=(dir*Math.Cos(th)+(side*Math.Cos(ph)+up*Math.Sin(ph))*Math.Sin(th))*speed;break;}
    case "ParticleModuleAcceleration":acc+=V3(Dist(p,"Acceleration",ef,R(18),3),default);break;
    case "ParticleModuleAccelerationConstant":acc+=Vec(Field(p,"Acceleration"));break;
    case "ParticleModuleAccelerationDrag":drag+=Dist(p,"DragCoefficientRaw",ef,R(19))?[0]??Dist(p,"DragCoefficient",ef,R(19))?[0]??0;break;
    case "ParticleModuleRotation":rot+=Dist(p,"StartRotation",ef,R(20))?[0]??0;break;
    case "ParticleModuleRotationRate":rotRate+=Dist(p,"StartRotationRate",ef,R(21))?[0]??0;break;
    case "ParticleModuleMeshRotation":{var r=V3(Dist(p,"StartRotation",ef,R(22),3),default);meshRot+=new Vector3D(r.Y*360,r.Z*360,r.X*360);break;}
    case "ParticleModuleMeshRotationRate":{var r=V3(Dist(p,"StartRotationRate",ef,R(23),3),default);meshRate+=new Vector3D(r.Y*360,r.Z*360,r.X*360);break;}
    // ParticleModuleLocationDirect: each tick the particle is moved onto Location(relative life) + its spawn-time LocationOffset
    // (UParticleModuleLocationDirect::Update with the default ScaleFactor 1 overwrites the velocity-driven motion), in emitter space.
    case "ParticleModuleLocationDirect":direct=(direct??default)+V3(Dist(p,"Location",rel,R(33),3),default)+V3(Dist(p,"LocationOffset",ef,R(34),3),default);break;
    // ParticleModuleMeshRotationRateOverLife (RotRate over relative life, turns/s; bScaleRotRate scales the start rate instead of
    // adding): integrated after the module loop over the particle's age in 16 steps, so any frame stays directly seekable.
    case "ParticleModuleMeshRotationRateOverLife":rateOverLife=p;break;
    case "ParticleModuleSubUV":sub=Dist(p,"SubImageIndex",rel,R(24))?[0]??0;break;
    case "ParticleModuleSubUVMovie":movieFps=Dist(p,"FrameRate",rel,R(24))?[0]??30;break;
    case "ParticleModuleCameraOffset":camOffset+=Dist(p,"CameraOffset",rel,R(25))?[0]??0;break;
    case "ParticleModulePivotOffset":{var pv=Field(p,"PivotOffset");pivotU=.5+Num(pv,"X");pivotV=.5+Num(pv,"Y");break;}
    case "ParticleModuleOrientationAxisLock":axisLock=Text(p,"LockAxisFlags")??axisLock;break;
    // ParticleModuleParameterDynamic (user-set values only): the material's per-particle dynamic parameters by name, evaluated over the
    // particle's relative life (or emitter time with bUseEmitterTime). Which material inputs they drive is not exported; consumers
    // translate only named roles (Erode, AnimPhase) and say so.
    case "ParticleModuleParameterDynamic":
    {
     if(Field(p,"DynamicParams").ValueKind!=JsonValueKind.Array)break;var k=0;
     foreach(var d in p.GetProperty("DynamicParams").EnumerateArray())
     {
      var name=Text(d,"ParamName");var method=Text(d,"ValueMethod")??"EDPV_UserSet";k++;if(name is null||!method.EndsWith("EDPV_UserSet",StringComparison.Ordinal))continue;
      if(Dist(d,"ParamValue",Bool(d,"bUseEmitterTime")?now:rel,R(50+k))?[0] is { } value)(dynamic??=[]).Add((name,value));
     }
     break;
    }
    case "ParticleModuleOrbit":
    {
     var offset=V3(Dist(p,"OffsetAmount",ef,R(26),3),default);var turns=V3(Dist(p,"RotationAmount",ef,R(27),3),default)+V3(Dist(p,"RotationRateAmount",ef,R(28),3),default)*age;
     loc+=RotateUe(offset,new Vector3D(turns.Y*360,turns.Z*360,turns.X*360));break;
    }
   }
  }
  // linear drag and constant acceleration integrate in closed form, so any frame is directly seekable
  if(rateOverLife is { } rol&&!infinite&&age>0)
  {
   Vector3D sum=default;const int n=16;for(var k=0;k<n;k++){var r=V3(Dist(rol,"RotRate",(k+.5)/n*age/life,R(35),3),default);sum+=new Vector3D(r.Y,r.Z,r.X);}sum*=age/n;
   if(Bool(rol,"bScaleRotRate"))meshRate=new(meshRate.X*sum.X/age,meshRate.Y*sum.Y/age,meshRate.Z*sum.Z/age);else meshRot+=sum*360;
  }
  vel+=inheritVelocity;var travel=drag>1e-6?(1-Math.Exp(-drag*age))/drag:age;var position=(Point3D)(loc+vel*travel);var drift=acc*(.5*age*age);var velocityNow=vel*(drag>1e-6?Math.Exp(-drag*age):1)+acc*age;
  if(direct is { } directLocation){position=(Point3D)directLocation;drift=default;}
  if(e.RotationDeg.LengthSquared>1e-9){position=(Point3D)RotateUe((Vector3D)position,e.RotationDeg);velocityNow=RotateUe(velocityNow,e.RotationDeg);}position+=e.Origin+spawnOffset;
  var required=e.Required;var columns=Math.Max(1,(int)Num(required,"SubImages_Horizontal",1));var rows=Math.Max(1,(int)Num(required,"SubImages_Vertical",1));var interp=Text(required,"InterpolationMethod")??"PSUVIM_None";
  // Material-side flipbooks (Rows/Columns material scalars, no Cascade sub-images): the frame follows the particle's AnimPhase dynamic
  // parameter (phase x frames, row-major) - inferred from the parameter names, the material graph is not exported.
  if(columns*rows==1&&surface is {FlipColumns:>1,FlipRows:>0}&&dynamic?.FirstOrDefault(x=>x.Item1=="AnimPhase") is ("AnimPhase",var phase))
  {columns=surface.FlipColumns;rows=surface.FlipRows;var fi=Math.Clamp((int)Math.Floor(Math.Clamp(phase,0,.9999)*columns*rows),0,columns*rows-1);return new(e,surface,position,drift,velocityNow,size,cr,cg,cb,Math.Max(0,ca),(rot+rotRate*age)*2*Math.PI,columns,rows,fi,fi,0,meshRot+meshRate*age,Text(required,"ScreenAlignment")??"PSA_Square",axisLock,camOffset,pivotU,pivotV,age,infinite?double.PositiveInfinity:life,id,dynamic?.ToArray());}
  var images=columns*rows;if(movieFps>0)sub=age*movieFps%images;else if(interp.EndsWith("PSUVIM_Random",StringComparison.Ordinal)||interp.EndsWith("PSUVIM_Random_Blend",StringComparison.Ordinal))sub=Math.Floor(R(29)*images);else if(sub<0)sub=interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)?-1:rel*images;
  if(sub<0){sub=0;if(images>1&&interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)){columns=rows=1;images=1;}}
  var frame=Math.Clamp((int)Math.Floor(sub),0,images-1);var blend=interp.Contains("Blend",StringComparison.Ordinal)&&!interp.Contains("Random",StringComparison.Ordinal);var next=blend?Math.Min(frame+1,images-1):frame;var fb=blend?Math.Clamp(sub-Math.Floor(sub),0,1):0;
  return new(e,surface,position,drift,velocityNow,size,cr,cg,cb,Math.Max(0,ca),(rot+rotRate*age)*2*Math.PI,columns,rows,frame,next,fb,meshRot+meshRate*age,Text(required,"ScreenAlignment")??"PSA_Square",axisLock,camOffset,pivotU,pivotV,age,infinite?double.PositiveInfinity:life,id,dynamic?.ToArray());
 }
 // UE FRotator (Pitch, Yaw, Roll in degrees) applied to a UE-space vector.
 internal static Vector3D RotateUe(Vector3D v,Vector3D pitchYawRoll)
 {
  double P=pitchYawRoll.X*Math.PI/180,Y=pitchYawRoll.Y*Math.PI/180,Rr=pitchYawRoll.Z*Math.PI/180;double SP=Math.Sin(P),CP=Math.Cos(P),SY=Math.Sin(Y),CY=Math.Cos(Y),SR=Math.Sin(Rr),CR=Math.Cos(Rr);
  var x=new Vector3D(CP*CY,CP*SY,SP);var y=new Vector3D(SR*SP*CY-CR*SY,SR*SP*SY+CR*CY,-SR*CP);var z=new Vector3D(-(CR*SP*CY+SR*SY),CY*SR-CR*SP*SY,CR*CP);return x*v.X+y*v.Y+z*v.Z;
 }
 // Static/skeletal mesh sections in UE space and centimetres (glTF x,y,z = UE X,Z,Y in metres; bind pose; LOD0 as exported).
 // Skin weights are not used. Vertex colours: an all-zero COLOR_0 is CUE4Parse's placeholder for a mesh without a colour stream (all
 // 194 exported skeletal mesh-info files agree: bHasVertexColors matches non-zero COLOR_0; for static meshes this is inferred from the
 // same exporter path); UE then binds its white null colour buffer, so the stream is treated as absent (null = white).
 internal MeshData? Mesh(string? path)
 {
  if(path is null)return null;if(meshes.TryGetValue(path,out var cached))return cached;MeshData? result=null;
  if(meshFiles.TryGetValue(path,out var entry))
  {
   var file=Path.GetFullPath(Path.Combine(directory,entry.File));if(!file.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native VFX mesh escaped its directory.");
   using var stream=File.OpenRead(file);var model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.Skip});var sections=new List<MeshSection>();var min=new Point3D(double.MaxValue,double.MaxValue,double.MaxValue);var max=new Point3D(double.MinValue,double.MinValue,double.MinValue);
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
     sections.Add(new(pts,ns,uv,indices,primitive.Material?.LogicalIndex??0,colors));
    }
   }
   if(sections.All(s=>s.Colors is null||s.Colors.All(c=>c==Vector4.Zero)))sections=sections.Select(s=>s with{Colors=null}).ToList();
   if(sections.Count>0)result=new(path,[..sections],entry.Slots,new(min,(Size3D)(max-min)));
  }
  meshes[path]=result;return result;
 }
 // A material's sprite/mesh surface, translated from the instance parameters (the material graph is not exported):
 //  colour = the instance's emissive texture for unlit materials (diffuse/albedo for lit ones), sub-UV variants and parent-default
 //           (__referenced__) textures only when nothing else is set;
 //  opacity = a separate alpha texture's luminance when set, else the colour texture's alpha, else its luminance (particle masks);
 //  a material with no texture parameter: a soft radial falloff when it has a Radius parameter (procedural sphere-mask glows),
 //  otherwise white; blend/shading from the parent; emissive/opacity/colour scalars and vectors by their native names.
 // Sprites/ribbons whose material sets no texture: the procedural sphere mask of the glow parents (Radius/Density, defaults .5/1),
 // never a solid square.
 readonly Dictionary<string,Surface?> spriteSurfaces=new(StringComparer.Ordinal);
 internal Surface? SpriteSurfaceFor(string? material)
 {
  if(SurfaceFor(material) is not { } surface||surface.Key!="white"||surface.Opaque)return SurfaceFor(material);var spriteKey=(InAuditContext?"audit|":"")+material;if(spriteSurfaces.TryGetValue(spriteKey,out var cached))return cached;
  var m=materials[material!];var radius=Scalar(m,"Radius")??.5;var density=Scalar(m,"Density")??(InAuditContext?Scalar(m,"falloff"):null)??1;const int n=64;var px=new byte[n*n*4];
  for(var y=0;y<n;y++)for(var x=0;x<n;x++){var dx=(x+.5)/n-.5;var dy=(y+.5)/n-.5;var a=Math.Pow(Math.Clamp(1-Math.Sqrt(dx*dx+dy*dy)/Math.Max(.01,radius),0,1),Math.Max(.05,density));var i=(y*n+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)Math.Round(a*255);}
  return spriteSurfaces[spriteKey]=surface with{Key="radial:"+radius.ToString(CultureInfo.InvariantCulture)+":"+density.ToString(CultureInfo.InvariantCulture),Width=n,Height=n,Bgra=px,LuminanceAlpha=false,TextureParameter="procedural radial falloff (parent default)"};
 }
 // Masked particle materials whose particle carries an Erode dynamic parameter (Iso's SEQ_X_1P_transitionMasked_MAT): the opacity mask
 // is the colour texture's luminance against Erode (visible where luminance >= Erode). The erosion wiring is inferred from the names; the
 // graph is not exported. Quantised to 1/32 and decoded at <= 256 px so the variants stay small.
 readonly Dictionary<string,Surface> erodedSurfaces=new(StringComparer.Ordinal);
 internal Surface ErodedSurface(Surface s,double erode)
 {
  var q=Math.Clamp(Math.Round(erode*32)/32,0,1);var key=s.Key+"|erode:"+q.ToString("0.#####",CultureInfo.InvariantCulture);if(erodedSurfaces.TryGetValue(key,out var cached))return cached;
  var step=Math.Max(1,Math.Max(s.Width,s.Height)/256);var w=Math.Max(1,s.Width/step);var h=Math.Max(1,s.Height/step);var px=new byte[w*h*4];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var j=((y*step)*s.Width+x*step)*4;var lum=Math.Max(s.Bgra[j],Math.Max(s.Bgra[j+1],s.Bgra[j+2]))/255d;var i=(y*w+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)(lum>=q&&q<1?255:0);}
  return erodedSurfaces[key]=s with{Key=key,Width=w,Height=h,Bgra=px,TextureParameter=s.TextureParameter+" (Erode mask)"};
 }
 // Sova's sonar dome (ReverseDepthTest_v2): the thin vertical bar mask on the grid cylinder's per-cell UVs gives the scan grid lines.
 // Iso's arena sky motifs (SEQ_X_SkyPattern_MAT, additive): its parent defaults are the hexaflower motif SEQ_X_Gear_TFX, a vertical fade
 // mask, noise and a normal map; the motif is taken as the emissive colour (inferred from names and content; the generic rank would
 // pick the fade mask and draw solid panels).
 // Iso's loser-kill burst (SEQ_X_FlatLayers_MAT): the instance names only its dissolve inputs (DissolveMask/DissolveOverlay); the graph's
 // own default SEQ_X_FlatLayers_TFX, named after the material, is the hexaflower burst it shows (inferred from the names; the generic rank
 // drew the triangle erosion mask as a full square). Its EdgeMult dissolve is not applied.
 static readonly (string Parent,string Texture)[] TextureRoles=[("/ReverseDepthTest_v2","T_Mask_Ramp_Bar_Vertical_Thin_Middle"),("/SEQ_X_SkyPattern_MAT","SEQ_X_Gear_TFX"),("/SEQ_X_FlatLayers_MAT","SEQ_X_FlatLayers_TFX")];
 // Materials without texture inputs drawn on meshes whose COLOR_0 alpha is an authored fade (inferred role, listed): Iso's return-marker
 // light pillar (additive, SEQ_X_MarkerLightPillar_SM: alpha 255 at the base, 0 at the top) fades along its height.
 static readonly string[] VertexAlphaRoles=["/SEQ_X_LightPillar_MAT"];
 internal Surface? SurfaceFor(string? material)
 {
  // the audit context (an audited actor being placed) has its own cache: its rules never leak into any other actor's translation
  if(material is null)return null;var audit=InAuditContext;var cache=audit?auditSurfaces:surfaces;if(cache.TryGetValue(material,out var cached))return cached;Surface? surface=null;
  if(materials.TryGetValue(material,out var m))
  {
   // audit: while an audited actor is placed (InAuditContext) the audit translation rules below apply; everywhere else every material
   // translates exactly as before. Graphs that need scene depth are not drawn at all (AuditSuppressed lists why).
   if(audit&&AuditSuppressed(m) is not null){cache[material]=null;return null;}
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
   string[] avoid=audit?["Normal","Nrm","_NM","Distort","Noise","Flow","Erode","Erosion","Panner","Ramp","LUT","Alpha","Opacity","Debug","VAT","_Pos_","Position","Velocity","matcap","__referenced__Black","2nd"]:["Normal","Nrm","_NM","Distort","Noise","Flow","Erode","Erosion","Panner","Ramp","LUT","Alpha","Opacity","Debug"];
   int Rank(JsonProperty t){if(avoid.Any(x=>t.Name.Contains(x,StringComparison.OrdinalIgnoreCase)))return 500;var referenced=audit&&t.Name.StartsWith("__referenced__",StringComparison.Ordinal);var i=Array.FindIndex(prefer,o=>!(referenced&&o.StartsWith("Tex",StringComparison.Ordinal))&&t.Name.Contains(o,StringComparison.OrdinalIgnoreCase));return(i<0?100:i)+(t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?50:0);}
   if(audit&&own.Count>0&&own.All(t=>Rank(t)>=500))pool=all;
   // a material-side flipbook (Rows/Columns scalars) samples its flipbook sheet: prefer a *_FB texture there (inferred from the names)
   var flipbook=(audit?Scalar(m,"Columns","Column"):Scalar(m,"Columns")) is > 1&&Scalar(m,"Rows") is > 0;
   var color=pool.Where(t=>Rank(t)<500).OrderBy(t=>flipbook&&t.Name.EndsWith("_FB",StringComparison.Ordinal)?-1:Rank(t)).ThenBy(t=>t.Name,StringComparer.Ordinal).Select(t=>(JsonProperty?)t).FirstOrDefault();
   // Parents whose graphs sample a texture the parameters do not name: the texture role is inferred (listed, not general).
   foreach(var (parent,texture) in TextureRoles)if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(parent,StringComparison.Ordinal)==true))
    color=all.Where(t=>t.Name.EndsWith(texture,StringComparison.Ordinal)).Select(t=>(JsonProperty?)t).FirstOrDefault()??color;
   // audit: a graph whose only colour candidate is a shared alpha-gradient mask (/VFX/Textures/AlphaGradient/; no instance texture
   // parameter names a colour) shapes opacity along graph-driven UVs. On a sprite or mesh particle (Sage's wall skirt Wraith_E_cacoonMask,
   // Gekko's plasma-burst rings Dome_Outter_Mask2 under polar stripe_scroll/outer_radius) drawn as the colour it was an opaque white disc
   // or card, so the scene does not draw it there. A ribbon's V runs from one side of the trail to the other: the mask is drawn across a
   // ribbon only when it falls off to both V edges, i.e. it is itself the trail's cross-section (GradientDouble: Dizzy's E/plasma-shot and
   // Jett's smoke-ball trails). A mask that stays bright across V gives no cross-section and is not drawn there either (Clove's decay trail
   // Wraith_hand_energy_mask, 512 x 128, varies only along U; drawn, its ribbon was a flat opaque band through its LUT): RibbonMask below.
   var gradientMask=audit&&own.Count==0&&color is { } gradientRef&&Text(gradientRef.Value,"path") is { } gradientPath&&gradientPath.Contains("/VFX/Textures/AlphaGradient/",StringComparison.Ordinal)?gradientPath.Split('/')[^1]:null;
   if(gradientMask is not null)auditGradient[material]=$"graph-only alpha-gradient input ({gradientMask}) with no readable colour role on a sprite/mesh particle, not drawn";
   var alpha=pool.Where(t=>(t.Name.Contains("Alpha",StringComparison.OrdinalIgnoreCase)||t.Name.Contains("Opacity",StringComparison.OrdinalIgnoreCase))&&t.Name!=color?.Name&&!(audit&&t.Name.StartsWith("2nd",StringComparison.OrdinalIgnoreCase))).OrderBy(t=>t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?1:0).Select(t=>(JsonProperty?)t).FirstOrDefault();
   // An all-zero TeamColor vector is the placeholder the team-colour particle module overwrites at runtime by viewer relation (not
   // recorded): it is not taken as the tint.
   // audit: decal-only, enemy (FOE), damaged-state, specular and backface vectors are not the particle's tint (see AuditTintSkip).
   Vector3D tint=new(1,1,1);string? tintVector=null;var vectors=Field(m,"vectors");if(vectors.ValueKind==JsonValueKind.Object)foreach(var v in vectors.EnumerateObject())if((v.Name.Contains("Color",StringComparison.OrdinalIgnoreCase)||v.Name.Contains("Tint",StringComparison.OrdinalIgnoreCase))&&!(v.Name=="TeamColor"&&Num(v.Value,"R")==0&&Num(v.Value,"G")==0&&Num(v.Value,"B")==0)&&!(audit&&AuditTintSkip(v.Name))){tint=new(Num(v.Value,"R",1),Num(v.Value,"G",1),Num(v.Value,"B",1));tintVector=v.Name;break;}
   var emissive=Scalar(m,"Emissive Mult","EmissiveMult","Emissive","Emissive Brightness","EmissiveBrightness","Emissive Intensity","EmissiveIntensity","Brightness","Intensity","Glow","Glow Intensity","Mult","ColorMultiplier")??1;var opacity=Scalar(m,"Opacity","OpacityMult","Opacity Mult")??1;
   (int W,int H,byte[] Px) Decode(string file)
   {
    var path=Path.GetFullPath(Path.Combine(directory,file));if(!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native VFX texture escaped its directory.");
    using var stream=File.OpenRead(path);var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var bmp=new FormatConvertedBitmap(decoder.Frames[0],PixelFormats.Bgra32,null,0);
    var w=bmp.PixelWidth;var h=bmp.PixelHeight;if(w>4096||h>4096)throw new InvalidDataException("Native VFX texture exceeds bounded decode.");var px=new byte[w*h*4];bmp.CopyPixels(px,w*4,0);return(w,h,px);
   }
   if(color is { } c&&Text(c.Value,"file") is { } file)
   {
    var (w,h,px)=Decode(file);var opaqueAlpha=true;for(var i=3;i<px.Length&&opaqueAlpha;i+=4)if(px[i]<250)opaqueAlpha=false;var key=file;
    if(gradientMask is not null)auditRibbonMasks[material]=RibbonProfile(gradientMask,w,h,px);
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
    // audit: a greyscale silhouette whose material shades it with a matcap (Gekko's goo flipbooks: *_matCap_* textures) takes the matcap's
    // mean over its sphere disc - the average shading of a rounded blob; the normal-mapped per-pixel lookup is not reproduced. Inferred from
    // the parameter names.
    else if(audit&&all.Where(t=>t.Name.Contains("matcap",StringComparison.OrdinalIgnoreCase)).Select(t=>(JsonProperty?)t).FirstOrDefault() is { } capTex&&Text(capTex.Value,"file") is { } capFile&&c.Name!=capTex.Name&&AuditGrey(px))
    {
     var (mw,mh,mpx)=Decode(capFile);double r=0,g=0,b=0;var count=0;
     for(var y=0;y<mh;y++)for(var x=0;x<mw;x++){var dx=(x+.5)/mw-.5;var dy=(y+.5)/mh-.5;if(dx*dx+dy*dy>=.25)continue;var j=(y*mw+x)*4;b+=mpx[j];g+=mpx[j+1];r+=mpx[j+2];count++;}
     if(count>0){b/=count*255;g/=count*255;r/=count*255;for(var i=0;i<px.Length;i+=4){px[i]=(byte)Math.Round(px[i]*b);px[i+1]=(byte)Math.Round(px[i+1]*g);px[i+2]=(byte)Math.Round(px[i+2]*r);}key+="+audit-matcap:"+capFile;}
    }
    surface=new(key,material,blend,shading,w,h,px,emissive,opacity,tint,opaqueAlpha,c.Name);
   }
   else if(Scalar(m,"Radius") is { } radius&&!opaqueBlend)
   {
    // procedural sphere-mask glow: alpha = saturate(1 - r/Radius)^Density over the particle UV square (r from the centre)
    const int n=64;var px=new byte[n*n*4];var density=Scalar(m,"Density")??1;
    for(var y=0;y<n;y++)for(var x=0;x<n;x++){var dx=(x+.5)/n-.5;var dy=(y+.5)/n-.5;var r=Math.Sqrt(dx*dx+dy*dy);var a=Math.Pow(Math.Clamp(1-r/Math.Max(.01,radius),0,1),Math.Max(.05,density));var i=(y*n+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)Math.Round(a*255);}
    surface=new("radial:"+radius.ToString(CultureInfo.InvariantCulture)+":"+density.ToString(CultureInfo.InvariantCulture),material,blend,shading,n,n,px,emissive,opacity,tint,false,"procedural radial falloff");
   }
   else surface=new("white",material,blend,shading,1,1,[255,255,255,255],emissive,opacity,tint,true,"");
   // Mesh vertex colour switches: parent 0_GenericA01_MAT defaults both to false (its CachedExpressionData static switch values);
   // what the switch multiplies is inferred from its name, the graph is not exported.
   // audit: a "Column" scalar (Miks' IRIS_MeshFlipbook_MAT: Column 4, Rows 4) is the column count as well
   var flipbookColumns=(audit?Scalar(m,"Columns","Column"):Scalar(m,"Columns")) is > 1 and var fc?(int)Math.Round(fc):0;var flipbookRows=flipbookColumns>0&&Scalar(m,"Rows") is > 0 and var fr?(int)Math.Round(fr):0;
   var alphaRole=Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>VertexAlphaRoles.Any(r=>Text(c,"path")?.EndsWith(r,StringComparison.Ordinal)==true));
   if(surface is not null)surface=surface with{VertexColor=Switch("StaticMeshColor_aToggle",false),VertexAlpha=Switch("StaticMeshAlpha_aToggle",false)||alphaRole,Fades=Scalar(m,"FadeIn") is not null&&Scalar(m,"FadeOut") is not null,FlipColumns=flipbookColumns,FlipRows=flipbookRows,TintVector=tintVector};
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
  cache[material]=surface;return surface;
 }
}
