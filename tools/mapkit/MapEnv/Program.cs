// MapEnv (mapkit): private, read-only dump of one VALORANT map's environment from the installed, unencrypted IoStore archives:
// sun, sky lights and their cubemaps, height fog, post-process volumes, reflection captures and every local light with its
// world transform. Same safety pattern as MapCensus / MapBuiltData / AgentAssetExport (whose
// provider/guard code this copies):
//  - refuses to run while any process name contains "VALORANT" (exit 3); checked again at the end
//  - refuses an existing output path (exit 2), and an output inside the game install or bundle, or through a reparse point (exit 4)
//  - mounts only the named .utoc containers; refuses any whose TOC flags (byte 80) carry the Encrypted bit, and any key
//    surface after mounting (exit 6); never registers .pak files; TOC SHA-256 + .ucas size/mtime before and after
//  - no game launch, process memory, network (OnDemandOptions=null), keys or installs; output stays private and local
// Usage: MapEnv <bundle> <paks> <usmap> <levels.json> <new-output-dir>
//  levels.json (schema mapkit-env-levels/1): {"map":"/Game/Maps/Rook/Rook","levels":["ShooterGame/Content/Maps/Rook/Rook.umap",...]}
//  With "classes":["DecalComponent"] only those are listed, each with its material, size and order; no component file is written then.
//  A "ParticleSystemComponent" is listed with its system and what the placement sets of it.
//  The mesh component classes are listed with the values the placement gives its material. "surfaces":[material packages] adds the
//  shader and the values of each (surfaces/<n>.json, Surfaces.cs); their parents are added by themselves.
// For each level L.umap, every export whose class is environment-related (see EnvClass) is written as CUE4Parse's Newtonsoft
// JSON of the cooked object, exactly as MapBuiltData writes light components (the Pearl dump of that format is byte-identical
// to the app's source-lighting files):
//  components/<L>--<owner>--<export>.json
// and listed in env.json (schema mapkit-env/1) with the owner actor's class and scalar flags and, for scene components, the
// absolute UE transform (CUE4Parse GetAbsoluteTransform over the attach chain; UE cm, left-handed Z-up, quaternion X,Y,Z,W).
// Every TextureCube a SkyLightComponent names is dumped raw (serialized mips, nothing decoded):
//  cubemaps/<package>-<export>-mip<m>.bin  and  cubemaps/<package>-<export>-mip0.json (the ibl-pass probe's exact JSON form).
// env.json also counts every export class per level, so classes this tool does not dump are visible. Nothing is interpreted
// here; mk_env.py selects and converts.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

static class Program
{
 public static string Bundle="";
 public static readonly List<string> NativeLoads=new();
 static int Main(string[] args)
 {
  if(args.Length!=5){Console.Error.WriteLine("usage: MapEnv <bundle> <paks> <usmap> <levels.json> <new-output-dir>");return 2;}
  Bundle=Path.GetFullPath(args[0]);
  AssemblyLoadContext.Default.Resolving+=(context,name)=>{var path=Path.Combine(Bundle,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;};
  AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(assembly,name)=>
  {
   var path=Path.Combine(Bundle,Path.GetFileName(name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?name:name+".dll"));
   if(!File.Exists(path))return IntPtr.Zero;lock(NativeLoads)NativeLoads.Add(path);return NativeLibrary.Load(path);
  };
  return Start(args);
 }
 // Kept out of Main so the JIT loads CUE4Parse types only after the bundle resolvers exist.
 [MethodImpl(MethodImplOptions.NoInlining)]
 static int Start(string[] args)=>Env.Run(args);
}

sealed class RefusedException(string message):Exception(message);

static class Env
{
 const BindingFlags Any=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 const long ByteBudget=256L<<20;// all written files together (Pearl: about 4 MiB of JSON plus a 192 KiB cubemap)
 static long written;
 static string Output="";
 // Environment-related export classes: every light component (sun, sky, point, spot, rect), fog, atmosphere, clouds, post-process
 // and reflection captures. Anything else is only counted.
 static bool EnvClass(string type)=>type.EndsWith("LightComponent",StringComparison.Ordinal)||type is "ExponentialHeightFogComponent" or "AtmosphericFogComponent" or
  "SkyAtmosphereComponent" or "VolumetricCloudComponent" or "PostProcessVolume" or "PostProcessComponent" or "SphereReflectionCaptureComponent" or
  "BoxReflectionCaptureComponent" or "PlaneReflectionCaptureComponent" or "LightmassImportanceVolume" or "PrecomputedVisibilityVolume";
 // A request may name the classes it wants instead; a decal then carries what draws it, with what its template sets where it sets nothing.
 static readonly string[] Askable=["DecalComponent","StaticMeshComponent","InstancedStaticMeshComponent","HierarchicalInstancedStaticMeshComponent","ParticleSystemComponent"];
 static T? Set<T>(UObject obj,string name) where T:class
 {
  UObject? at=obj;for(var depth=0;at!=null&&depth<8;depth++){if(at.Properties.FirstOrDefault(p=>p.Name.Text==name)?.Tag?.GenericValue is T value)return value;try{at=at.Template?.Load();}catch{return null;}}
  return null;
 }
 static object? Set(UObject obj,string name)
 {
  UObject? at=obj;for(var depth=0;at!=null&&depth<8;depth++){if(Scalar(at.Properties.FirstOrDefault(p=>p.Name.Text==name)?.Tag) is { } value)return value;try{at=at.Template?.Load();}catch{return null;}}
  return null;
 }
 static object Decal(UObject obj)
 {
  var size=Set<FScriptStruct>(obj,"DecalSize")?.StructType is FVector v?v:new FVector(128,256,256);var colour=Set<FScriptStruct>(obj,"DecalColor")?.StructType is FLinearColor c?new[]{c.R,c.G,c.B,c.A}:null;
  return new{Material=PackageOf(Set<FPackageIndex>(obj,"DecalMaterial")?.ResolvedObject?.GetPathName()),SizeUECm=new[]{size.X,size.Y,size.Z},Colour=colour,
   SortOrder=Set(obj,"SortOrder"),FadeScreenSize=Set(obj,"FadeScreenSize"),FadeDuration=Set(obj,"FadeDuration"),Visible=Set(obj,"bVisible"),HiddenInGame=Set(obj,"bHiddenInGame"),DetailMode=Set(obj,"DetailMode")};
 }
 // A particle system that a level places: which one, whether it runs by itself, and the values and materials this placement gives it.
 static object Particles(UObject obj)
 {
  var given=new List<object>();
  foreach(var row in Set<UScriptArray>(obj,"InstanceParameters")?.Properties??[])if(row.GenericValue is FScriptStruct{StructType:FStructFallback p})
  {
   object? Value(string name)=>p.Properties.FirstOrDefault(x=>x.Name.Text==name)?.Tag?.GenericValue switch{FScriptStruct{StructType:FVector v}=>new[]{v.X,v.Y,v.Z},FScriptStruct{StructType:FColor c}=>new int[]{c.R,c.G,c.B,c.A},FPackageIndex i=>PackageOf(i.ResolvedObject?.GetPathName()),FName n=>n.Text,float f=>f,string s=>s,_=>null};
   given.Add(new{Name=Value("Name"),Type=Value("ParamType"),Scalar=Value("Scalar"),ScalarLow=Value("Scalar_Low"),Vector=Value("Vector"),VectorLow=Value("Vector_Low"),Color=Value("Color"),Material=Value("Material")});
  }
  var materials=(Set<UScriptArray>(obj,"EmitterMaterials")?.Properties??[]).Select(m=>PackageOf((m.GenericValue as FPackageIndex)?.ResolvedObject?.GetPathName())).ToArray();
  return new{Template=PackageOf(Set<FPackageIndex>(obj,"Template")?.ResolvedObject?.GetPathName()),AutoActivate=Set(obj,"bAutoActivate"),Visible=Set(obj,"bVisible"),HiddenInGame=Set(obj,"bHiddenInGame"),Parameters=given,Materials=materials,
   Farthest=Set(obj,"LDMaxDrawDistance"),SortPriority=Set(obj,"TranslucencySortPriority"),CustomTimeDilation=Set(obj,"CustomTimeDilation")};
 }
 static string Sha(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
 static string Sha(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
 static bool ValorantRunning()=>NativeSafety.GameRunning();
 static bool IsUnder(string path,string root){var r=Path.GetFullPath(root).TrimEnd('\\')+"\\";return(Path.GetFullPath(path).TrimEnd('\\')+"\\").StartsWith(r,StringComparison.OrdinalIgnoreCase);}
 static object? Member(object? o,string name)=>o is null?null:o.GetType().GetProperty(name,Any)?.GetValue(o)??o.GetType().GetField(name,Any)?.GetValue(o);
 static string Safe(string s)=>Regex.Replace(s,@"[^A-Za-z0-9_\-.]","_");
 static object Write(string rel,byte[] data)
 {
  var path=Path.Combine(Output,rel.Replace('/',Path.DirectorySeparatorChar));if(File.Exists(path))throw new IOException("Refusing to overwrite "+rel);
  written+=data.Length;if(written>ByteBudget)throw new IOException("Output byte budget exceeded");
  Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,data);return new{File=rel,Bytes=data.LongLength,Sha256=Sha(data)};
 }
 static object WriteText(string rel,string text)=>Write(rel,new UTF8Encoding(false).GetBytes(text));
 static object? Scalar(FPropertyTagType? tag)
 {
  var v=tag?.GenericValue;
  return v switch{null=>null,bool b=>b,byte n=>n,sbyte n=>n,short n=>n,ushort n=>n,int n=>n,uint n=>n,long n=>n,ulong n=>n,float f=>float.IsFinite(f)?f:f.ToString(),double d=>double.IsFinite(d)?d:d.ToString(),string s=>s.Length<=256?s:s[..256],FName name=>name.Text,_=>null};
 }
 // Tagged scalar properties of an object (bool, number, name, enum, short string); cooked tagged properties are the non-default values only.
 static Dictionary<string,object?> Scalars(UObject? obj)
 {
  var result=new Dictionary<string,object?>();if(obj is null)return result;
  foreach(var p in obj.Properties){var value=Scalar(p.Tag);if(value is not null)result[p.Name.Text]=value;}
  return result;
 }
 // "/Game/Environment/Duality/Textures/X.0" or "/Game/A/X.X" -> "ShooterGame/Content/Environment/Duality/Textures/X.uasset"
 static string? PackageOf(string? objectPath)
 {
  if(string.IsNullOrWhiteSpace(objectPath))return null;var p=objectPath.Trim();var slash=p.LastIndexOf('/');var dot=p.LastIndexOf('.');if(dot>slash)p=p[..dot];
  if(p.StartsWith("/Game/"))p="ShooterGame/Content/"+p[6..];else if(p.StartsWith("/Engine/"))p="Engine/Content/"+p[8..];else return null;
  return p+".uasset";
 }
 // Raw serialized mips of a texture export; mip 0 also gets the ibl-pass probe's JSON (Path, Export, Type, PixelFormat, SizeX, SizeY, Bytes, Sha256).
 static object? Cubemap(string package,UObject obj)
 {
  var platform=Member(obj,"PlatformData");if(platform is null)return null;
  var mips=Member(platform,"Mips") as System.Collections.IList;if(mips is null||mips.Count==0)return null;
  var stem=Path.GetFileNameWithoutExtension(package)+"-"+Safe(obj.Name);var rows=new List<object>();byte[]? first=null;
  for(var m=0;m<mips.Count;m++)
  {
   var data=Member(Member(mips[m],"BulkData"),"Data") as byte[]??throw new InvalidDataException($"Mip {m} has no payload");first??=data;
   rows.Add(new{Mip=m,SizeX=Member(mips[m],"SizeX"),SizeY=Member(mips[m],"SizeY"),Written=Write($"cubemaps/{stem}-mip{m}.bin",data)});
  }
  var probe=JsonSerializer.Serialize(new{Path=package,Export=obj.Name,Type=obj.GetType().Name,PixelFormat=Member(platform,"PixelFormat")?.ToString(),SizeX=Member(mips[0],"SizeX"),SizeY=Member(mips[0],"SizeY"),Bytes=first!.Length,Sha256=Sha(first)});
  return new{Package=package,Export=obj.Name,Type=obj.GetType().Name,ExportType=obj.ExportType,PixelFormat=Member(platform,"PixelFormat")?.ToString(),SizeX=Member(platform,"SizeX"),SizeY=Member(platform,"SizeY"),MipCount=rows.Count,Mip0Json=WriteText($"cubemaps/{stem}-mip0.json",probe),Mips=rows};
 }

 public static int Run(string[] args)
 {
  var started=DateTime.UtcNow;var watch=Stopwatch.StartNew();
  var paks=Path.GetFullPath(args[1]);var mappingPath=Path.GetFullPath(args[2]);var levelsPath=Path.GetFullPath(args[3]);Output=Path.GetFullPath(args[4]);
  if(Directory.Exists(Output)||File.Exists(Output)){Console.Error.WriteLine("Output exists; refusing");return 2;}
  if(ValorantRunning()){Console.Error.WriteLine("REFUSED: a VALORANT process is running");return 3;}
  if(!NativeSafety.OutputAllowed(Output,paks,Program.Bundle))
  {Console.Error.WriteLine("REFUSED: output must be outside the game install and tool bundle, without reparse points");return 4;}
  string map;string[] levels;string[]? only=null;string[] surfaces=[];object[] drawn=[];
  try
  {
   using var doc=JsonDocument.Parse(File.ReadAllText(levelsPath));var root=doc.RootElement;
   if(root.GetProperty("schema").GetString()!="mapkit-env-levels/1")throw new InvalidDataException("schema must be mapkit-env-levels/1");
   map=root.GetProperty("map").GetString()??"";levels=root.GetProperty("levels").EnumerateArray().Select(x=>x.GetString()??"").ToArray();
   if(!Regex.IsMatch(map,@"^/Game/[A-Za-z0-9_/]+$")||levels.Length==0||levels.Length>256||levels.Any(l=>!Regex.IsMatch(l,@"^ShooterGame/Content/[A-Za-z0-9_/]+\.umap$")))throw new InvalidDataException("bad map or level list");
   if(root.TryGetProperty("classes",out var asked)){only=asked.EnumerateArray().Select(x=>x.GetString()??"").ToArray();if(only.Length==0||only.Any(c=>!Askable.Contains(c)))throw new InvalidDataException("bad class list");}
   if(root.TryGetProperty("surfaces",out var wanted)){surfaces=wanted.EnumerateArray().Select(x=>x.GetString()??"").ToArray();if(surfaces.Length>4096||surfaces.Any(l=>l.Contains("..")||!Regex.IsMatch(l,@"^ShooterGame/Content/[A-Za-z0-9_/.\-]+\.uasset$")))throw new InvalidDataException("bad surface list");}
  }
  catch(Exception e){Console.Error.WriteLine("Invalid levels file: "+e.Message);return 2;}
  if(!Directory.Exists(paks)||!File.Exists(mappingPath)){Console.Error.WriteLine("Missing input");return 2;}
  Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
  Directory.CreateDirectory(Output);var empty=Path.Combine(Output,"empty-provider-root");Directory.CreateDirectory(empty);
  var containers=new List<Dictionary<string,object?>>();var encrypted=new List<string>();string? refused=null,fatal=null;var exit=0;int mounted=-1,indexed=-1;
  var rows=new List<object>();var errors=new List<object>();var cubemaps=new List<object>();int components=0;
  var cubemapRefs=new SortedDictionary<string,List<string>>(StringComparer.Ordinal);
  try
  {
   using var provider=new DefaultFileProvider(empty,SearchOption.TopDirectoryOnly,new VersionContainer(EGame.GAME_Valorant),StringComparer.OrdinalIgnoreCase);
   provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=false;
   provider.MappingsContainer=new FileUsmapTypeMappingsProvider(mappingPath);provider.Initialize();
   foreach(var path in Directory.GetFiles(paks,"*.utoc").OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
   {
    var name=Path.GetFileName(path);int flags,version;var magic=new byte[16];
    using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
    {
     if(stream.Read(magic,0,16)!=16||Encoding.ASCII.GetString(magic)!="-==--==--==--==-")throw new RefusedException("Not an IoStore TOC: "+name);
     version=stream.ReadByte();stream.Position=80;flags=stream.ReadByte();
    }
    if(flags<0)throw new RefusedException("Invalid archive header: "+name);
    if((flags&2)!=0){encrypted.Add(name);continue;}
    var info=new FileInfo(path);var ucas=new FileInfo(Path.ChangeExtension(path,".ucas"));
    containers.Add(new Dictionary<string,object?>{["Name"]=name,["Path"]=path,["TocSha256"]=Sha(path),["TocBytes"]=info.Length,["TocLastWriteUtc"]=info.LastWriteTimeUtc,
     ["TocVersion"]=version,["TocFlags"]=flags,["EncryptedFlag"]=false,["UcasBytes"]=ucas.Exists?ucas.Length:null,["UcasLastWriteUtc"]=ucas.Exists?ucas.LastWriteTimeUtc:null});
    provider.RegisterVfs(path);
   }
   if(!containers.Any(c=>string.Equals(c["Name"] as string,"global.utoc",StringComparison.OrdinalIgnoreCase)))throw new RefusedException("Missing readable global.utoc container");
   mounted=provider.Mount();
   if(provider.Keys.Count!=0||provider.RequiredKeys.Count!=0)throw new RefusedException("Unexpected encryption key surface");
   indexed=provider.Files.Count;
   for(var li=0;li<levels.Length;li++)
   {
    var level=levels[li];var levelStem=Path.GetFileNameWithoutExtension(level);var levelWatch=Stopwatch.StartNew();PackageExports.Trim();
    var found=new List<object>();var classes=new SortedDictionary<string,int>(StringComparer.Ordinal);string? levelError=null;
    if(provider.TryGetGameFile(level,out var levelFile))
    {
     try
     {
      var pkg=provider.LoadPackage(levelFile);
      for(var exportIndex=0;exportIndex<pkg.ExportMapLength;exportIndex++)
      {
       var type=PackageExports.ClassName(pkg,exportIndex)??PackageExports.Read(pkg,exportIndex).ExportType;classes[type]=classes.GetValueOrDefault(type)+1;
       if(only is null?!EnvClass(type):!only.Contains(type))continue;
       var obj=PackageExports.Read(pkg,exportIndex);
       string? owner=null;UObject? ownerObj=null;try{owner=obj.Outer?.Name.ToString();ownerObj=obj.Outer?.Load();}catch{}
       object? transform=null;string? transformError=null;
       if(obj is USceneComponent sc)
       {
        try{var t=sc.GetAbsoluteTransform();transform=new{TranslationUECm=new[]{t.Translation.X,t.Translation.Y,t.Translation.Z},RotationUEQuat=new[]{t.Rotation.X,t.Rotation.Y,t.Rotation.Z,t.Rotation.W},Scale3D=new[]{t.Scale3D.X,t.Scale3D.Y,t.Scale3D.Z}};}
        catch(Exception e){transformError=e.GetBaseException().Message;}
       }
       else transformError="not a scene component: "+obj.GetType().Name;
       if(only!=null){found.Add(new{Class=type,ExportIndex=exportIndex,Owner=owner,OwnerClass=ownerObj?.ExportType,OwnerFlags=Scalars(ownerObj),Export=obj.Name,Transform=transform,TransformError=transformError,Decal=type=="DecalComponent"?Decal(obj):null,Paint=type is "DecalComponent" or "ParticleSystemComponent"?null:Surfaces.Placement(obj,Set),Particles=type=="ParticleSystemComponent"?Particles(obj):null});components++;continue;}
       var w=WriteText($"components/{levelStem}--{Safe(owner??"none")}--{Safe(obj.Name)}.json",Newtonsoft.Json.JsonConvert.SerializeObject(obj,Newtonsoft.Json.Formatting.Indented));
       if(type=="SkyLightComponent"&&PackageOf(obj.GetOrDefault<FPackageIndex?>("Cubemap")?.ResolvedObject?.GetPathName()) is { } cube)
       {if(!cubemapRefs.TryGetValue(cube,out var list))cubemapRefs[cube]=list=[];list.Add($"{levelStem}:{owner}");}
       found.Add(new{Class=type,DotNetType=obj.GetType().Name,ExportIndex=exportIndex,Owner=owner,OwnerClass=ownerObj?.ExportType,OwnerFlags=Scalars(ownerObj),Export=obj.Name,Transform=transform,TransformError=transformError,Written=w});
       components++;
      }
     }
     catch(Exception e){levelError=e.GetBaseException().Message;errors.Add(new{Level=level,Error=levelError});}
    }
    else{levelError="level package not in mounted containers";errors.Add(new{Level=level,Error=levelError});}
    rows.Add(new{Level=level,ExportClasses=classes,Components=found,LevelError=levelError,Seconds=Math.Round(levelWatch.Elapsed.TotalSeconds,2)});
    Console.WriteLine($"level {li+1}/{levels.Length} {levelStem}: {found.Count} environment exports{(levelError is null?"":" ERROR "+levelError)}");
   }
   if(surfaces.Length>0)drawn=Surfaces.Write(provider,surfaces,WriteText,PackageOf,errors);
   foreach(var (package,users) in cubemapRefs)
   {
    try
    {
     if(!provider.TryGetGameFile(package,out var file))throw new InvalidDataException("cubemap package not in mounted containers");
     var any=false;foreach(var obj in provider.LoadPackage(file).GetExports()){var c=Cubemap(package,obj);if(c is null)continue;cubemaps.Add(new{UsedBy=users,Dump=c});any=true;}
     if(!any)throw new InvalidDataException("no texture export with platform data");
     Console.WriteLine($"cubemap {package}: dumped");
    }
    catch(Exception e){errors.Add(new{Cubemap=package,Error=e.GetBaseException().Message});Console.WriteLine($"cubemap {package} FAILED: {e.GetBaseException().Message}");}
   }
  }
  catch(RefusedException e){refused=e.Message;exit=6;Console.Error.WriteLine("REFUSED: "+e.Message);}
  catch(Exception e){fatal=e.GetBaseException().GetType().Name+": "+e.GetBaseException().Message;exit=7;Console.Error.WriteLine("FATAL: "+fatal);}
  foreach(var c in containers)
  {
   var path=(string)c["Path"]!;var info=new FileInfo(path);var ucas=new FileInfo(Path.ChangeExtension(path,".ucas"));
   var unchanged=Sha(path)==(string)c["TocSha256"]!&&info.Length==(long)c["TocBytes"]!&&info.LastWriteTimeUtc==(DateTime)c["TocLastWriteUtc"]!&&(!ucas.Exists||(ucas.Length==(long?)c["UcasBytes"]&&ucas.LastWriteTimeUtc==(DateTime?)c["UcasLastWriteUtc"]));
   c["UnchangedAfterRun"]=unchanged;if(!unchanged){exit=1;Console.Error.WriteLine("Source container changed during run: "+path);}
  }
  if(exit==0&&errors.Count>0)exit=1;
  var self=Assembly.GetExecutingAssembly().Location;
  var document=new
  {
   Schema="mapkit-env/1",Map=map,LevelsFile=new{Path=levelsPath,Sha256=Sha(levelsPath)},
   Tool=new{Name="MapEnv",Dll=self,DllSha256=Sha(self),Runtime=RuntimeInformation.FrameworkDescription},
   Bundle=new{Path=Program.Bundle,Cue4ParseSha256=Sha(Path.Combine(Program.Bundle,"CUE4Parse.dll")),LoadedNativeLibraries=Program.NativeLoads.Distinct().ToArray()},
   Mapping=new{Path=mappingPath,Sha256=Sha(mappingPath)},
   Archives=new{Folder=paks,Containers=containers,EncryptedContainersLeftClosed=encrypted,MountedContainers=mounted,IndexedPaths=indexed,PakFilesRegistered=0,UnencryptedOnly=refused==null,Refused=refused,Fatal=fatal},
   Note="Component JSON is CUE4Parse's Newtonsoft serialization of the cooked export (properties equal to the archetype are absent); transforms are CUE4Parse GetAbsoluteTransform; cubemap mips are the raw serialized bulk bytes (no decode)",
   Counts=new{Levels=levels.Length,Components=components,Cubemaps=cubemaps.Count,Errors=errors.Count,BytesWritten=written},
   Levels=rows,Surfaces=drawn,Cubemaps=cubemaps,Errors=errors,
   Safety=new{GameProcessAbsentAtStart=true,GameProcessAbsentAtEnd=!ValorantRunning(),NetworkCalls="none in code; IoStore on-demand disabled",KeysUsed=0,OriginalsOpenedReadOnly=true,PrivateLocalUseOnly=true},
   StartedUtc=started,FinishedUtc=DateTime.UtcNow,Seconds=Math.Round(watch.Elapsed.TotalSeconds,1),ExitCode=exit,
  };
  using(var stream=new FileStream(Path.Combine(Output,"env.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(stream,document,new JsonSerializerOptions{WriteIndented=true});
  Console.WriteLine($"env: {levels.Length} levels, {components} environment exports, {cubemaps.Count} cubemap exports, {written>>10} KiB, {errors.Count} errors; exit {exit}");
  return exit;
 }
}
