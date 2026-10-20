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
internal sealed class NativeVfx
{
 internal static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"source-vfx");
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF")!="1"&&File.Exists(Path.Combine(DataDirectory,"native-vfx.json"));
 internal const string Evidence="Native exported blueprint components, Cascade modules, material-instance parameters, textures and meshes from the local install; particle random state, blueprint script and material graphs are reconstructed (parameter-level translation).";
 // VertexColor/VertexAlpha: the material's StaticMeshColor_aToggle/StaticMeshAlpha_aToggle static switches (generic VFX parent
 // 0_GenericA01_MAT, default false). That they multiply colour/opacity by the mesh vertex colour is inferred from their names.
 internal sealed record Surface(string Key,string Material,string Blend,string Shading,int Width,int Height,byte[] Bgra,double Emissive,double Opacity,Vector3D Tint,bool LuminanceAlpha,string TextureParameter,bool VertexColor=false,bool VertexAlpha=false)
 {internal bool Additive=>Blend.Contains("Additive",StringComparison.Ordinal);internal bool Opaque=>Blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)||Blend.EndsWith("BLEND_Masked",StringComparison.Ordinal);internal bool Unlit=>Shading.EndsWith("MSM_Unlit",StringComparison.Ordinal);}
 internal sealed record Emitter(int Index,string Name,JsonElement Required,JsonElement Spawn,JsonElement TypeData,JsonElement[] Modules,string? Material,string? Mesh,string Kind,double Duration,int Loops,double Delay,bool DelayFirstLoopOnly,double MaxLife,bool LocalSpace,bool KillOnCompleted,Vector3D Origin,Vector3D RotationDeg);
 internal sealed record ParticleSystemData(string Path,Emitter[] Emitters,int Disabled);
 internal sealed record Component(string Name,string Type,string? Parent,string? Socket,Vector3D Location,Vector3D RotationDeg,Vector3D Scale,bool Visible,string? Particle,string? Mesh,string?[] Materials,bool AutoActivate=true,string? Binding=null);
 // Key: the FXC property that holds the template (HUD_Particle_Template, EmitterTemplate1P/3P, Template); Socket: AttachSocket or the
 // side's AttachPoint1P/3P; StartActive false = started later by the container's script; RotationDeg: EmitterRotation1P/3P.
 internal sealed record Hud(string Component,string Particle,Vector3D Offset,string? Socket,bool Camera,string Key="",bool StartActive=true,Vector3D RotationDeg=default,bool CosmeticMesh=false);
 // Ability state components with a timer (TimedStateComponent/ApplyBuffStateComponent): TimerLength and the effect containers they run.
 internal sealed record State(string Name,double Timer,string[] Effects);
 internal sealed record Actor(string Path,Component[] Components,IReadOnlyDictionary<string,double> Scalars,JsonElement Curves,Hud[] HudParticles,IReadOnlyDictionary<string,string> Templates)
 // Alliance: blueprint functions that pick team/perspective variants of the container's particles (names only; the bytecode is not exported).
 {internal State[] States {get;init;}=[];internal string[] Alliance {get;init;}=[];internal IReadOnlyDictionary<string,(double Length,IReadOnlyDictionary<string,(double T,double V)[]> Tracks)> Timelines {get;init;}=new Dictionary<string,(double,IReadOnlyDictionary<string,(double,double)[]>)>();}
 // Colors: the mesh's COLOR_0 as stored (UNORM, no sRGB decode, as UE's VertexColor reads FColor); null when the mesh has no colour stream.
 internal sealed record MeshSection(Point3D[] Positions,Vector3D[] Normals,System.Windows.Point[] Uvs,int[] Indices,int Slot,Vector4[]? Colors=null);
 internal sealed record MeshData(string Path,MeshSection[] Sections,string?[] Slots,Rect3D Bounds);
 // Position is emitter-local (centimetres, UE axes) without the acceleration drift; Drift is the acceleration term, in the same space.
 internal sealed record Particle(Emitter Emitter,Surface? Surface,Point3D Position,Vector3D Drift,Vector3D Velocity,Vector3D Size,double R,double G,double B,double A,double Rotation,int Columns,int Rows,int Frame,int Next,double FrameBlend,Vector3D MeshRotationDeg,string Alignment,string AxisLock,double CameraOffset,double PivotU,double PivotV,double Age,double Life,long Id)
 {internal double[] Dynamic {get;init;}=[];}
 readonly Dictionary<string,ParticleSystemData> systems=new(StringComparer.Ordinal);readonly Dictionary<string,Actor> actors=new(StringComparer.Ordinal);
 readonly Dictionary<string,JsonElement> materials=new(StringComparer.Ordinal);readonly Dictionary<string,(string File,string?[] Slots)> meshFiles=new(StringComparer.Ordinal);readonly Dictionary<string,Surface?> surfaces=new(StringComparer.Ordinal);readonly Dictionary<string,MeshData?> meshes=new(StringComparer.Ordinal);
 readonly string directory;readonly JsonDocument document;
 static readonly object gate=new();static NativeVfx? bundled;
 internal static NativeVfx LoadBundled(){lock(gate)return bundled??=new(DataDirectory);}
 internal int SystemCount=>systems.Count;internal int ActorCount=>actors.Count;internal int EmitterCount=>systems.Values.Sum(s=>s.Emitters.Length);internal int UnsupportedEmitters=>systems.Values.Sum(s=>s.Emitters.Count(e=>e.Kind=="unsupported"));internal int MeshCount=>meshFiles.Count;
 internal IReadOnlyCollection<string> ActorPaths=>actors.Keys;internal IReadOnlyCollection<string> SystemPaths=>systems.Keys;internal IReadOnlyCollection<string> MeshPaths=>meshFiles.Keys;internal IReadOnlyCollection<string> MaterialPaths=>materials.Keys;
 internal static string? Text(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
 internal static double Num(JsonElement e,string n,double fallback=0)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind==JsonValueKind.Number?p.GetDouble():fallback;
 static bool Bool(JsonElement e,string n,bool fallback=false)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)&&p.ValueKind is JsonValueKind.True or JsonValueKind.False?p.GetBoolean():fallback;
 internal static JsonElement Field(JsonElement e,string n)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(n,out var p)?p:default;
 static JsonElement Props(JsonElement module)=>Field(module,"properties");
 // Cascade's *_Seeded modules are their base module with a fixed random seed; native random state is reconstructed anyway, so they
 // evaluate as the base module.
 internal static string? Type(JsonElement module){var t=Text(module,"type");return t is not null&&t.EndsWith("_Seeded",StringComparison.Ordinal)?t[..^7]:t;}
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
    var modules=Field(e,"modules").ValueKind==JsonValueKind.Array?e.GetProperty("modules").EnumerateArray().Where(m=>Bool(Props(m),"bEnabled",true)).ToArray():[];
    // Beam2 without an enabled noise module is a straight strip between its source and target (drawn only when the caller supplies the
    // target its blueprint sets); noisy beams stay unsupported.
    var kind=tdType is null||tdType=="ParticleModuleTypeDataGpu"?"sprite":tdType=="ParticleModuleTypeDataMesh"?"mesh":tdType=="ParticleModuleTypeDataRibbon"?"ribbon":tdType=="ParticleModuleTypeDataBeam2"&&!modules.Any(m=>Type(m)=="ParticleModuleBeamNoise")?"beam":"unsupported";
    var mesh=kind=="mesh"&&Field(Props(td),"Mesh") is {ValueKind:JsonValueKind.Object} meshRef?Package(Text(meshRef,"ObjectPath")):null;if(kind=="mesh"&&(mesh is null||!meshFiles.ContainsKey(mesh)))kind="unsupported";
    var lifetimes=modules.Where(m=>Type(m)=="ParticleModuleLifetime").Select(m=>Max(Props(m),"Lifetime")).ToArray();var maxLife=lifetimes.Length==0?0:lifetimes.Max();
    var material=Package(Text(Field(required,"Material"),"ObjectPath"))??Text(e,"material");
    list.Add(new(index,Text(e,"emitter")??Text(e,"name")??"emitter",required,Props(Field(e,"spawn")),td,modules,material,mesh,kind,Num(required,"EmitterDuration",1) is var duration&&duration>1e-4?duration:double.PositiveInfinity,(int)Num(required,"EmitterLoops",0),Num(required,"EmitterDelay"),Bool(required,"bDelayFirstLoopOnly"),maxLife,Bool(required,"bUseLocalSpace"),Bool(required,"bKillOnCompleted"),Vec(Field(required,"EmitterOrigin")),Rot(Field(required,"EmitterRotation"))));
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
   var hud=Field(a.Value,"hud").ValueKind==JsonValueKind.Array?a.Value.GetProperty("hud").EnumerateArray().Where(h=>Text(h,"particle") is not null).Select(h=>new Hud(Text(h,"component")??"",Text(h,"particle")!,Vec(Field(h,"offset")),Text(h,"socket"),Bool(h,"attach_camera"),Text(h,"key")??"",Bool(h,"start_active",true),Rot(Field(h,"rotation")),Bool(h,"cosmetic_mesh"))).ToArray():[];
   var templates=new Dictionary<string,string>(StringComparer.Ordinal);if(Field(a.Value,"templates").ValueKind==JsonValueKind.Object)foreach(var x in a.Value.GetProperty("templates").EnumerateObject())if(x.Value.ValueKind==JsonValueKind.String)templates[x.Name]=x.Value.GetString()!;
   var states=Field(a.Value,"states").ValueKind==JsonValueKind.Array?a.Value.GetProperty("states").EnumerateArray().Select(x=>new State(Text(x,"name")??"",Num(x,"timer"),Field(x,"effects").ValueKind==JsonValueKind.Array?x.GetProperty("effects").EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!).ToArray():[])).ToArray():[];
   var timelines=new Dictionary<string,(double,IReadOnlyDictionary<string,(double,double)[]>)>(StringComparer.Ordinal);
   if(Field(a.Value,"timelines").ValueKind==JsonValueKind.Object)foreach(var tl in a.Value.GetProperty("timelines").EnumerateObject())
   {var tracks=new Dictionary<string,(double,double)[]>(StringComparer.Ordinal);if(Field(tl.Value,"tracks").ValueKind==JsonValueKind.Object)foreach(var tr in tl.Value.GetProperty("tracks").EnumerateObject())tracks[tr.Name]=tr.Value.EnumerateArray().Select(k=>(k[0].GetDouble(),k[1].GetDouble())).ToArray();timelines[tl.Name]=(Num(tl.Value,"length",1),tracks);}
   actors[a.Name]=new(a.Name,[..comps],scalars,Field(a.Value,"curves"),hud,templates){States=states,Timelines=timelines,Alliance=Field(a.Value,"alliance").ValueKind==JsonValueKind.Array?a.Value.GetProperty("alliance").EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()!).ToArray():[]};
  }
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
  screenBuffs[material]=result;return result;
 }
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
 internal sealed record TrailParameters(string A,string B,string C,bool CAlphaFromRed,double[] ATex,double[] BTex,double[] CTex,Vector3D Color,Vector3D ColorB,bool ScrollU=false);
 readonly Dictionary<string,TrailParameters?> trails=new(StringComparer.Ordinal);
 internal TrailParameters? Trail(string? material)
 {
  if(material is null)return null;if(trails.TryGetValue(material,out var cached))return cached;TrailParameters? result=null;
  if(materials.TryGetValue(material,out var m)&&Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path") is { } p&&(p.EndsWith("/Vampire_E_Trail",StringComparison.Ordinal)||p.EndsWith("/Vampire_E_Trail_B",StringComparison.Ordinal)||p.EndsWith("/Vampire_X_Swirl",StringComparison.Ordinal)||p.EndsWith("/Vampire_C_Swirl",StringComparison.Ordinal)))
   &&TexturePath(m,"TextureA") is { } a&&TexturePath(m,"TextureB") is { } b&&TexturePath(m,"TextureC") is { } c)
  {
   double S(string n,double f)=>Scalar(m,n)??f;double[] Tex(string x)=>[S($"Texture{x}Utile",1),S($"Texture{x}Vtile",1),S($"Texture{x}UOffset",0),S($"Texture{x}VOffset",0),S($"Texture{x}UScoll",0),S($"Texture{x}VScoll",0),S($"Texture{x}Pwr",1),S($"Texture{x}Multiply",1)];
   var ct=Tex("C");ct[4]=Scalar(m,"TextureCPwr_Alpha")??ct[6];ct[5]=Scalar(m,"TextureCMultiply_Alpha")??ct[7];var swirl=m.GetProperty("chain").EnumerateArray().Any(x=>Text(x,"path")?.EndsWith("_Swirl",StringComparison.Ordinal)==true);
   bool opaque;try{using var stream=File.OpenRead(c);var bmp=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);var px=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(px,bmp.PixelWidth*4,0);opaque=true;for(var i=3;i<px.Length;i+=4)if(px[i]<250){opaque=false;break;}}
   catch(Exception x) when(x is IOException or NotSupportedException or InvalidOperationException or FileFormatException){opaque=false;}
   result=new(a,b,c,opaque,Tex("A"),Tex("B"),ct,Color(m,"Color",out _)??new(0,0,0),Color(m,"ColorB",out _)??new(0,0,0),swirl);
  }
  trails[material]=result;return result;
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
   if(e.Kind=="unsupported")continue;var surface=e.Kind is "sprite" or "ribbon" or "beam"?SpriteSurfaceFor(e.Material):SurfaceFor(e.Material);var first=output.Count;var t=age-e.Delay;if(t<0)continue;var lookback=e.MaxLife>0?e.MaxLife:double.PositiveInfinity;var count=0;
   var once=double.IsPositiveInfinity(e.Duration);var period=once?double.PositiveInfinity:e.DelayFirstLoopOnly||e.Delay<=0?e.Duration:e.Duration+e.Delay;
   var lastLoop=once?0:(int)Math.Floor(t/period);if(e.Loops>0)lastLoop=Math.Min(lastLoop,e.Loops-1);
   var completeAt=!once&&e.Loops>0?e.Delay+e.Loops*period-(e.DelayFirstLoopOnly||e.Delay<=0?0:e.Delay):double.PositiveInfinity;_=completeAt;
   var perUnit=e.Modules.FirstOrDefault(m=>Type(m)=="ParticleModuleSpawnPerUnit");var unitSpawn=perUnit.ValueKind==JsonValueKind.Object&&path is not null;
   var rate=!unitSpawn||Bool(Props(perUnit),"bProcessSpawnRate",true)&&!Bool(Props(perUnit),"bIgnoreSpawnRateWhenMoving");
   void Add(long id,double birth,double loopStart){if(count>=maxPerEmitter)return;var a=t-birth;if(a<0)return;var p=Sample(e,surface,seed,id,a,birth-loopStart,once?t:Math.Min(e.Duration,t-loopStart));if(p is null||double.IsPositiveInfinity(p.Life)&&age>=stopAge)return;output.Add(p);count++;}
   if(unitSpawn){var end=Math.Min(t,stopAge-e.Delay);if(end>0)foreach(var (id,birth) in UnitBirths(e,perUnit,s=>path!(s+e.Delay),double.IsInfinity(lookback)?0:Math.Max(0,t-lookback),end,maxPerEmitter))Add(id,birth,0);}
   var firstLoop=once||double.IsInfinity(lookback)?0:Math.Max(0,(int)Math.Floor((t-lookback)/period)-1);
   for(var loop=firstLoop;loop<=lastLoop&&count<maxPerEmitter;loop++)
   {
    var loopStart=once?0:loop*period;var within=Math.Min(t-loopStart,e.Duration);if(within<0)continue;var spawnEnd=Math.Min(within,stopAge-e.Delay-loopStart);if(spawnEnd<0)continue;
    foreach(var (id,birth) in Births(e,seed,loop,loopStart,spawnEnd,double.IsInfinity(lookback)?double.PositiveInfinity:lookback+(within-spawnEnd),maxPerEmitter,rate))Add(id,birth,loopStart);
   }
   // Beam2 MaxBeamCount: a new beam spawns only while fewer are live, so the earliest-born live beams are the ones that exist.
   if(e.Kind=="beam"){var max=Math.Max(1,(int)Num(Props(e.TypeData),"MaxBeamCount",1));var live=output.GetRange(first,output.Count-first).OrderByDescending(p=>p.Age).ThenBy(p=>p.Id).Take(max).ToList();output.RemoveRange(first,output.Count-first);output.AddRange(live);}
  }
  return output;
 }
 // ef = the particle's spawn time in emitter seconds (spawn-module distributions); now = the current emitter time in seconds
 // (update modules with bEmitterTime); rel = age / lifetime (over-life modules).
 Particle? Sample(Emitter e,Surface? surface,int seed,long id,double age,double ef,double now)
 {
  double R(int stream)=>Unit(seed,e.Index,id,stream);
  double life=0;Vector3D size=new(1,1,1);Vector3D loc=default,vel=default,acc=default;double drag=0;double cr=1,cg=1,cb=1,ca=1;double rot=0,rotRate=0;Vector3D meshRot=default,meshRate=default;double sub=-1;double camOffset=0;double pivotU=.5,pivotV=.5;var axisLock="";double movieFps=0;
  foreach(var m in e.Modules)if(Type(m)=="ParticleModuleLifetime")life=Dist(Props(m),"Lifetime",ef,R(1))?[0]??life;
  var infinite=life<=0;if(!infinite&&age>=life)return null;var rel=infinite?0:age/life;
  if(e.Kind=="mesh"){var rpy=Dist(Props(e.TypeData),"RollPitchYawRange",ef,R(30),3);if(rpy is not null)meshRot+=new Vector3D(rpy[1]*360,rpy[2]*360,rpy[0]*360);}
  foreach(var m in e.Modules)
  {
   var p=Props(m);switch(Type(m))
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
     var r=Bool(p,"SurfaceOnly")?radius:radius*Math.Cbrt(R(12));loc+=dir*r+V3(Dist(p,"StartLocation",ef,R(13),3),default);if(Bool(p,"Velocity"))vel+=dir*r*(Dist(p,"VelocityScale",ef,R(14))?[0]??1);break;
    }
    case "ParticleModuleLocationPrimitiveCylinder":
    {
     var radius=Dist(p,"StartRadius",ef,R(9))?[0]??0;var height=Dist(p,"StartHeight",ef,R(10))?[0]??0;var phi=R(11)*2*Math.PI;var r=Bool(p,"SurfaceOnly")?radius:radius*Math.Sqrt(R(12));var h=(R(13)-.5)*height;
     var axis=Text(p,"HeightAxis")??"PMLPC_HEIGHTAXIS_Z";var radial=axis.EndsWith("_X",StringComparison.Ordinal)?new Vector3D(0,Math.Cos(phi),Math.Sin(phi)):axis.EndsWith("_Y",StringComparison.Ordinal)?new Vector3D(Math.Cos(phi),0,Math.Sin(phi)):new Vector3D(Math.Cos(phi),Math.Sin(phi),0);
     var along=axis.EndsWith("_X",StringComparison.Ordinal)?new Vector3D(1,0,0):axis.EndsWith("_Y",StringComparison.Ordinal)?new Vector3D(0,1,0):new Vector3D(0,0,1);loc+=radial*r+along*h+V3(Dist(p,"StartLocation",ef,R(14),3),default);if(Bool(p,"Velocity"))vel+=radial*r*(Dist(p,"VelocityScale",ef,R(15))?[0]??1);break;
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
    case "ParticleModuleSubUV":sub=Dist(p,"SubImageIndex",rel,R(24))?[0]??0;break;
    case "ParticleModuleSubUVMovie":movieFps=Dist(p,"FrameRate",rel,R(24))?[0]??30;break;
    case "ParticleModuleCameraOffset":camOffset+=Dist(p,"CameraOffset",rel,R(25))?[0]??0;break;
    case "ParticleModulePivotOffset":{var pv=Field(p,"PivotOffset");pivotU=.5+Num(pv,"X");pivotV=.5+Num(pv,"Y");break;}
    case "ParticleModuleOrientationAxisLock":axisLock=Text(p,"LockAxisFlags")??axisLock;break;
    case "ParticleModuleOrbit":
    {
     var offset=V3(Dist(p,"OffsetAmount",ef,R(26),3),default);var turns=V3(Dist(p,"RotationAmount",ef,R(27),3),default)+V3(Dist(p,"RotationRateAmount",ef,R(28),3),default)*age;
     loc+=RotateUe(offset,new Vector3D(turns.Y*360,turns.Z*360,turns.X*360));break;
    }
   }
  }
  // linear drag and constant acceleration integrate in closed form, so any frame is directly seekable
  var travel=drag>1e-6?(1-Math.Exp(-drag*age))/drag:age;var position=(Point3D)(loc+vel*travel);var drift=acc*(.5*age*age);var velocityNow=vel*(drag>1e-6?Math.Exp(-drag*age):1)+acc*age;
  if(e.RotationDeg.LengthSquared>1e-9){position=(Point3D)RotateUe((Vector3D)position,e.RotationDeg);velocityNow=RotateUe(velocityNow,e.RotationDeg);}position+=e.Origin;
  var required=e.Required;var columns=Math.Max(1,(int)Num(required,"SubImages_Horizontal",1));var rows=Math.Max(1,(int)Num(required,"SubImages_Vertical",1));var interp=Text(required,"InterpolationMethod")??"PSUVIM_None";
  var images=columns*rows;if(movieFps>0)sub=age*movieFps%images;else if(interp.EndsWith("PSUVIM_Random",StringComparison.Ordinal)||interp.EndsWith("PSUVIM_Random_Blend",StringComparison.Ordinal))sub=Math.Floor(R(29)*images);else if(sub<0)sub=interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)?-1:rel*images;
  if(sub<0){sub=0;if(images>1&&interp.EndsWith("PSUVIM_None",StringComparison.Ordinal)){columns=rows=1;images=1;}}
  var frame=Math.Clamp((int)Math.Floor(sub),0,images-1);var blend=interp.Contains("Blend",StringComparison.Ordinal)&&!interp.Contains("Random",StringComparison.Ordinal);var next=blend?Math.Min(frame+1,images-1):frame;var fb=blend?Math.Clamp(sub-Math.Floor(sub),0,1):0;
  // ParticleModuleParameterDynamic (EDPV_UserSet: the module's own distribution) over relative life, or emitter time when flagged;
  // the material's DynamicParameter node reads them (e.g. Reyna's trail AlphaScrollV).
  double[] dynamic=[];foreach(var m in e.Modules)if(Type(m)=="ParticleModuleParameterDynamic"&&Field(Props(m),"DynamicParams") is {ValueKind:JsonValueKind.Array} list)
   dynamic=list.EnumerateArray().Select((x,i)=>Text(x,"ValueMethod")?.EndsWith("EDPV_UserSet",StringComparison.Ordinal)!=false?Dist(x,"ParamValue",Bool(x,"bUseEmitterTime")?now:rel,R(40+i))?[0]??0:0).ToArray();
  return new(e,surface,position,drift,velocityNow,size,cr,cg,cb,Math.Max(0,ca),(rot+rotRate*age)*2*Math.PI,columns,rows,frame,next,fb,meshRot+meshRate*age,Text(required,"ScreenAlignment")??"PSA_Square",axisLock,camOffset,pivotU,pivotV,age,infinite?double.PositiveInfinity:life,id){Dynamic=dynamic};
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
  if(SurfaceFor(material) is not { } surface||surface.Key!="white"||surface.Opaque)return SurfaceFor(material);if(spriteSurfaces.TryGetValue(material!,out var cached))return cached;
  var m=materials[material!];var radius=Scalar(m,"Radius")??.5;var density=Scalar(m,"Density")??1;const int n=64;var px=new byte[n*n*4];
  for(var y=0;y<n;y++)for(var x=0;x<n;x++){var dx=(x+.5)/n-.5;var dy=(y+.5)/n-.5;var a=Math.Pow(Math.Clamp(1-Math.Sqrt(dx*dx+dy*dy)/Math.Max(.01,radius),0,1),Math.Max(.05,density));var i=(y*n+x)*4;px[i]=px[i+1]=px[i+2]=255;px[i+3]=(byte)Math.Round(a*255);}
  return spriteSurfaces[material!]=surface with{Key="radial:"+radius.ToString(CultureInfo.InvariantCulture)+":"+density.ToString(CultureInfo.InvariantCulture),Width=n,Height=n,Bgra=px,LuminanceAlpha=false,TextureParameter="procedural radial falloff (parent default)"};
 }
 // Sova's sonar dome (ReverseDepthTest_v2): the thin vertical bar mask on the grid cylinder's per-cell UVs gives the scan grid lines.
 static readonly (string Parent,string Texture)[] TextureRoles=[("/ReverseDepthTest_v2","T_Mask_Ramp_Bar_Vertical_Thin_Middle")];
 // Parents whose bright emissive colour is not their first Color vector (that one is the dark base): Reyna's Devour beam
 // (Vampire_Q_Beam_B: Color dark violet, ColorB the bright tendril) and the Empress eye trail (Vampire_EyeTrail: colorA, colorB). The
 // role is inferred from the values and names; the graphs are not exported.
 static readonly (string Parent,string Vector)[] TintRoles=[("/Vampire_Q_Beam_B","ColorB"),("/Vampire_EyeTrail","colorB")];
 internal Surface? SurfaceFor(string? material)
 {
  if(material is null)return null;if(surfaces.TryGetValue(material,out var cached))return cached;Surface? surface=null;
  // BLEND_ColoredTransmittanceOnly (only Reyna's Vampire_C_FakeLighting cards) multiplies the scene by a transmittance colour; the
  // renderer has no modulate blend, so these parts are not drawn rather than drawn as bright cards.
  if(materials.TryGetValue(material,out var m)&&Text(m,"blend")?.EndsWith("BLEND_ColoredTransmittanceOnly",StringComparison.Ordinal)!=true)
  {
   var blend=Text(m,"blend")??"EBlendMode::BLEND_Translucent";var shading=Text(m,"shading")??"";var unlit=shading.EndsWith("MSM_Unlit",StringComparison.Ordinal);var opaqueBlend=blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal);
   var textures=Field(m,"textures");var all=textures.ValueKind==JsonValueKind.Object?textures.EnumerateObject().Where(t=>Text(t.Value,"file") is not null).ToList():[];
   // Static switches named <Input>_aToggle (the generic VFX parents) turn a texture input on or off: a disabled input never contributes.
   var switches=Field(m,"switches");bool Switch(string name,bool fallback)=>switches.ValueKind==JsonValueKind.Object&&switches.TryGetProperty(name,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():fallback;
   all=all.Where(t=>Switch(t.Name.Split('_')[0]+"_aToggle",true)).ToList();var polar=Switch("Alpha_PolarCoord",false);
   var own=all.Where(t=>!t.Name.StartsWith("__referenced__",StringComparison.Ordinal)).ToList();var pool=own.Count>0?own:all;
   string[] prefer=unlit?["Emissive","Diffuse","Albedo","BaseColor","Base Color","Color","Texture","Tex","Glow","Shape","Mask"]:["Albedo","BaseColor","Base Color","Diffuse","Texture","Tex","Color","Emissive","Mask"];
   string[] avoid=["Normal","Nrm","_NM","Distort","Noise","Flow","Erode","Erosion","Panner","Ramp","LUT","Alpha","Opacity","Debug"];
   int Rank(JsonProperty t){if(avoid.Any(x=>t.Name.Contains(x,StringComparison.OrdinalIgnoreCase)))return 500;var i=Array.FindIndex(prefer,o=>t.Name.Contains(o,StringComparison.OrdinalIgnoreCase));return(i<0?100:i)+(t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?50:0);}
   var color=pool.Where(t=>Rank(t)<500).OrderBy(Rank).ThenBy(t=>t.Name,StringComparer.Ordinal).Select(t=>(JsonProperty?)t).FirstOrDefault();
   // Parents whose graphs sample a texture the parameters do not name: the texture role is inferred (listed, not general).
   foreach(var (parent,texture) in TextureRoles)if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(parent,StringComparison.Ordinal)==true))
    color=all.Where(t=>t.Name.EndsWith(texture,StringComparison.Ordinal)).Select(t=>(JsonProperty?)t).FirstOrDefault()??color;
   var alpha=pool.Where(t=>(t.Name.Contains("Alpha",StringComparison.OrdinalIgnoreCase)||t.Name.Contains("Opacity",StringComparison.OrdinalIgnoreCase))&&t.Name!=color?.Name).OrderBy(t=>t.Name.Contains("SubUV",StringComparison.OrdinalIgnoreCase)?1:0).Select(t=>(JsonProperty?)t).FirstOrDefault();
   Vector3D tint=new(1,1,1);var vectors=Field(m,"vectors");if(vectors.ValueKind==JsonValueKind.Object)foreach(var v in vectors.EnumerateObject())if(v.Name.Contains("Color",StringComparison.OrdinalIgnoreCase)||v.Name.Contains("Tint",StringComparison.OrdinalIgnoreCase)){tint=new(Num(v.Value,"R",1),Num(v.Value,"G",1),Num(v.Value,"B",1));break;}
   foreach(var (parent,vector) in TintRoles)if(Field(m,"chain").ValueKind==JsonValueKind.Array&&m.GetProperty("chain").EnumerateArray().Any(c=>Text(c,"path")?.EndsWith(parent,StringComparison.Ordinal)==true)&&Field(vectors,vector) is {ValueKind:JsonValueKind.Object} role)
    tint=new(Num(role,"R",1),Num(role,"G",1),Num(role,"B",1));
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
    if(!opaqueBlend&&alpha is { } at&&Text(at.Value,"file") is { } alphaFile)
    {
     var (aw,ah,apx)=Decode(alphaFile);key+="+"+alphaFile+(polar?"+polar":"");
     // Alpha_PolarCoord samples the alpha input at (angle, radius) about the UV centre: a radial gradient becomes a ring.
     if(polar&&(w<64||h<64)){w=h=128;px=new byte[w*h*4];for(var i=0;i<px.Length;i++)px[i]=255;}
     for(var y=0;y<h;y++)for(var x=0;x<w;x++)
     {
      int ax=x*aw/w,ay=y*ah/h;
      if(polar){var dx=(x+.5)/w-.5;var dy=(y+.5)/h-.5;var u=(Math.Atan2(dy,dx)/(2*Math.PI)+1)%1;var r=Math.Min(.999,Math.Sqrt(dx*dx+dy*dy)*2);ax=Math.Min(aw-1,(int)(u*aw));ay=Math.Min(ah-1,(int)(r*ah));}
      var j=(ay*aw+ax)*4;px[(y*w+x)*4+3]=Math.Max(apx[j],Math.Max(apx[j+1],apx[j+2]));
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
   if(surface is not null)surface=surface with{VertexColor=Switch("StaticMeshColor_aToggle",false),VertexAlpha=Switch("StaticMeshAlpha_aToggle",false)};
  }
  surfaces[material]=surface;return surface;
 }
}
