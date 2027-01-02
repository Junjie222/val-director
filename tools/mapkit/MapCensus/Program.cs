// MapCensus (mapkit): private, read-only census of one VALORANT map from the user's installed, unencrypted IoStore archives.
// Same safety pattern as AgentAssetExport (whose provider/guard code this copies):
//  - refuses to run while any process name contains "VALORANT" (exit 3); checked again at the end
//  - refuses an existing output path (exit 2), and an output inside the game install or bundle, or through a reparse point (exit 4)
//  - mounts only the named .utoc containers; refuses any whose TOC flags (byte 80) carry the Encrypted bit, and any key
//    surface after mounting (exit 6); never registers .pak files; TOC SHA-256 + .ucas size/mtime before and after
//  - no game launch, process memory, network (OnDemandOptions=null), keys or installs; output stays private and local
// Usage: MapCensus <bundle> <paks> <usmap> <map e.g. /Game/Maps/Rook/Rook> <new-output-dir> [--no-meshes] [--no-closure]
//        optional --binding-owner-probe <explicit selector JSON> reads selected component reference contexts only.
// Writes census.json (schema mapkit-census/1):
//  Levels     the persistent level and every LevelStreaming reference (class, WorldAsset, transform, scalar flags) with
//             export-class counts per level and whether the level is a lighting scenario (its light data then serves every level);
//  Components every UStaticMeshComponent / ISM / HISM: owner actor + class + scalar flags, component scalar flags, mesh
//             package (+ MeshBinding: package-store import or resolved-path fallback), override material packages, absolute UE transform (+4 basis points), per-instance local matrices
//             (row-major UE FMatrix, as MatchedSceneDependencyProbe), LOD MapBuildDataIds (lightmap join key);
//  Meshes     every referenced UStaticMesh: LightMapCoordinateIndex/Resolution, UV channel count, material slots, LOD0
//             sections (material index, first index, triangles), LOD count and bounds;
//  Closure    package-store import closure of those meshes and materials (decoded bytes, bulk siblings).
// Units: UE centimetres, left-handed Z-up, quaternions X,Y,Z,W. Nothing here renders or exports geometry.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.Meshes;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

static class Program
{
 public static string Bundle="";
 public static readonly List<string> NativeLoads=new();
 static int Main(string[] args)
 {
  if(args.Length<5){Console.Error.WriteLine("usage: MapCensus <bundle> <paks> <usmap> </Game/Maps/X/X> <new-output-dir> [--no-meshes] [--no-closure]");return 2;}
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
 static int Start(string[] args)=>Census.Run(args);
}

sealed class RefusedException(string message):Exception(message);

static partial class Census
{
 const BindingFlags Any=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 static DefaultFileProvider Provider=null!;
 static readonly Dictionary<FIoContainerHeader,Dictionary<FPackageId,FPackageId[]>> StoreTables=new();
 static string Sha(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
 static bool ValorantRunning()=>NativeSafety.GameRunning();
 static bool IsUnder(string path,string root){var r=Path.GetFullPath(root).TrimEnd('\\')+"\\";return(Path.GetFullPath(path).TrimEnd('\\')+"\\").StartsWith(r,StringComparison.OrdinalIgnoreCase);}
 static float[] V(FVector v)=>[v.X,v.Y,v.Z];
 static float[] Q(FQuat q)=>[q.X,q.Y,q.Z,q.W];
 // "/Game/Maps/Rook/Rook_Art_Mid.Rook_Art_Mid" or "/Game/Maps/Rook/Rook" -> "ShooterGame/Content/Maps/Rook/Rook_Art_Mid.umap"
 public static string? PackageOf(string? objectPath,string extension)
 {
  if(string.IsNullOrWhiteSpace(objectPath))return null;var p=objectPath.Trim();var slash=p.LastIndexOf('/');var dot=p.LastIndexOf('.');if(dot>slash)p=p[..dot];
  if(p.StartsWith("/Game/"))p="ShooterGame/Content/"+p[6..];else if(p.StartsWith("/Engine/"))p="Engine/Content/"+p[8..];else if(p.StartsWith("/"))return null;
  return p.EndsWith(extension,StringComparison.OrdinalIgnoreCase)?p:p+extension;
 }
 static FPackageId[] Imports(FIoStoreEntry file)
 {
  var h=file.IoStoreReader.ContainerHeader??throw new InvalidDataException("Missing container header");
  if(!StoreTables.TryGetValue(h,out var table)){table=new();for(var i=0;i<h.PackageIds.Length;i++)table[h.PackageIds[i]]=h.StoreEntries[i].ImportedPackages;StoreTables[h]=table;}
  return table.GetValueOrDefault(file.ChunkId.AsPackageId())??[];
 }
 // Package-store binding uses the import's own package context only. An inherited
 // blueprint-template index must not be interpreted against its enclosing level.
 // Foreign contexts fall back to CUE4Parse's owner-based resolved path name.
 // How the last Binding resolved: "package-store" (import -> container header store entry, as the probe) or "resolved-path"
 // (fallback through the resolved object's path name, e.g. a blueprint-template or export reference).
 static string? LastBindingKind;
 static string? Binding(FPackageIndex? index,IPackage pkg,FPackageId[] imports)
 {
  LastBindingKind=null;if(index is null||index.IsNull)return null;
  if(BindingContextPolicy.CanUseEnclosingImportTable(index.Owner,pkg)&&pkg is IoPackage io&&index.IsImport&&-index.Index-1<io.ImportMap.Length)
  {
   var obj=io.ImportMap[-index.Index-1];
   if(obj.IsPackageImport){var r=obj.AsPackageImportRef;if(r.ImportedPackageIndex<imports.Length&&Provider.FilesById.TryGetValue(imports[r.ImportedPackageIndex],out var file)){LastBindingKind="package-store";return file.Path;}}
  }
  LastBindingKind="resolved-path";try{return PackageOf(index.ResolvedObject?.GetPathName(),".uasset");}catch{return "unresolved:"+index.Name;}
 }
 // Inline UMaterialInstanceDynamic overrides (such as SpawnBarrier_C's DMI_Barrier on SM_Barrier) live inside
 // the level or blueprint package; unwrap their Parent chain to the underlying material asset package.
 static string? UnwrapDynamicMaterial(UObject? obj,IPackage pkg,FPackageId[] imports)
 {
  var current=obj;
  for(var depth=0;current is UMaterialInstanceDynamic mid&&depth<8;depth++)
  {
   if(mid.GetOrDefault<FPackageIndex?>("Parent") is {IsNull:false} parentIndex)
   {
    if(!parentIndex.IsExport)
    {
     var resolved=Binding(parentIndex,pkg,imports);
     if(resolved is null||!resolved.Contains(':'))return resolved;
    }
    current=parentIndex.Load();continue;
   }
   if(mid.Parent is { } parent){current=parent;continue;}
   if(mid.Template?.Load() is { } template&&!ReferenceEquals(template,current)){current=template;continue;}
   return null;
  }
  if(current is UMaterialInstanceDynamic||current is null)return null;
  LastBindingKind="resolved-path";return PackageOf(current.GetPathName(),".uasset");
 }
 static string? MaterialBinding(FPackageIndex? index,IPackage pkg,FPackageId[] imports)
 {
  if(index is null||index.IsNull)return null;
  if(index.IsExport)
  {
   try{if(index.Load() is UMaterialInstanceDynamic mid)return UnwrapDynamicMaterial(mid,pkg,imports);}catch{}
  }
  var resolved=Binding(index,pkg,imports);
  if(resolved is not null&&resolved.Contains(':'))
  {
   try{if(index.Load() is UMaterialInstanceDynamic mid)return UnwrapDynamicMaterial(mid,pkg,imports);}catch{}
  }
  return resolved;
 }
 // Navigation and AI data of a level takes gigabytes once read. An export that is neither a static mesh component nor a streamed
 // level (nor the level itself) by the class of the game's code it derives from is counted by name only; one that cannot be told is read.
 static readonly Dictionary<string,bool> CountedOnly=new(StringComparer.Ordinal);
 static bool CountOnly(IPackage pkg,int index,out string type)
 {
  type=PackageExports.ClassName(pkg,index)??"";if(type.Length==0)return false;
  var native=PackageExports.Native(pkg,index);var key=native?type:PackageExports.ClassPath(pkg,index);if(CountedOnly.TryGetValue(key,out var known))return known;
  var name=native?type:PackageExports.NativeBase(pkg,index);var types=Provider.MappingsForGame?.Types;var count=name is not null&&types?.ContainsKey(name)==true;
  for(var depth=0;count&&name is not null&&depth<64&&types!.TryGetValue(name,out var row);depth++,name=row.SuperType)count=name is not("StaticMeshComponent" or "LevelStreaming" or "Level");
  return CountedOnly[key]=count;
 }
 static object? Scalar(FPropertyTagType? tag)
 {
  var v=tag?.GenericValue;
  return v switch{null=>null,bool b=>b,byte n=>n,sbyte n=>n,short n=>n,ushort n=>n,int n=>n,uint n=>n,long n=>n,ulong n=>n,float f=>float.IsFinite(f)?f:f.ToString(),double d=>double.IsFinite(d)?d:d.ToString(),string s=>s.Length<=256?s:s[..256],FName name=>name.Text,_=>null};
 }
 // Every tagged scalar property (bool, number, name, enum, short string) plus short name arrays (Tags, ComponentTags);
 // other property names are listed in "_other". Cooked tagged properties are the non-default values only.
 static Dictionary<string,object?> Scalars(UObject? obj)
 {
  var result=new Dictionary<string,object?>();if(obj is null)return result;var other=new List<string>();
  foreach(var p in obj.Properties)
  {
   var name=p.Name.Text;var value=Scalar(p.Tag);
   if(value is not null){result[name]=value;continue;}
   if(p.Tag?.GenericValue is UScriptArray array&&array.Properties.Count<=32&&array.Properties.All(x=>x.GenericValue is FName or string)){result[name]=array.Properties.Select(x=>x.GenericValue is FName n?n.Text:(string)x.GenericValue!).ToArray();continue;}
   other.Add(name);
  }
  if(other.Count>0)result["_other"]=other.Distinct().ToArray();return result;
 }
 static float[][] MatrixRows(object value)
 {
  var type=value.GetType();
  return Enumerable.Range(0,4).Select(row=>Enumerable.Range(0,4).Select(col=>(float)(type.GetField($"M{row}{col}",Any)?.GetValue(value)??throw new InvalidDataException("Instance matrix field missing"))).ToArray()).ToArray();
 }
 static object? Member(object? o,string name)=>o is null?null:o.GetType().GetField(name,Any)?.GetValue(o)??o.GetType().GetProperty(name,Any)?.GetValue(o);
 static string[] BuildDataIds(UStaticMeshComponent c)
 {
  if(Member(c,"LODData") is System.Collections.IEnumerable lods)return lods.Cast<object?>().Select(x=>Member(x,"MapBuildDataId")?.ToString()??"").ToArray();
  var j=Newtonsoft.Json.Linq.JObject.FromObject(c,Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings{ReferenceLoopHandling=Newtonsoft.Json.ReferenceLoopHandling.Ignore}));
  return (j["LODData"] as Newtonsoft.Json.Linq.JArray)?.Select(x=>x["MapBuildDataId"]?.ToString()??"").ToArray()??[];
 }

 // Mean colour of the painted vertices each section uses, 0..1 as stored (linear); null for a section without any.
 static float[]?[]? SectionColours(FColorVertexBuffer? buffer,(int Min,int Max)[] sections)
 {
  if(buffer?.Data is not {Length:>0} data)return null;
  return sections.Select(s=>
  {
   if(s.Min<0||s.Max<s.Min||s.Max>=data.Length)return null;
   double r=0,g=0,b=0,a=0;for(var i=s.Min;i<=s.Max;i++){r+=data[i].R;g+=data[i].G;b+=data[i].B;a+=data[i].A;}
   var n=255d*(s.Max-s.Min+1);return new[]{r/n,g/n,b/n,a/n}.Select(v=>(float)Math.Round(v,4)).ToArray();
  }).ToArray();
 }

 static FPackageIndex[] MaterialOverrides(UStaticMeshComponent component)
 {
  UStaticMeshComponent? current=component;
  // An explicit array, including an empty one, replaces the inherited array.
  for(var depth=0;current is not null&&depth<12;depth++)
  {
   if(current.Properties.Any(property=>property.Name.Text=="OverrideMaterials"))
    return current.GetOrDefault("OverrideMaterials",Array.Empty<FPackageIndex>());
   current=current.Template?.Load<UStaticMeshComponent>();
  }
  if(current is not null)throw new InvalidDataException("Material template depth budget exceeded.");
  return [];
 }

 public static int Run(string[] args)
 {
  var started=DateTime.UtcNow;var watch=Stopwatch.StartNew();
  var paks=Path.GetFullPath(args[1]);var mappingPath=Path.GetFullPath(args[2]);var map=args[3].Trim();var output=Path.GetFullPath(args[4]);
  var meshesOn=!args.Contains("--no-meshes");var closureOn=!args.Contains("--no-closure");
  if(Directory.Exists(output)||File.Exists(output)){Console.Error.WriteLine("Output exists; refusing");return 2;}
  if(ValorantRunning()){Console.Error.WriteLine("REFUSED: a VALORANT process is running");return 3;}
  if(!NativeSafety.OutputAllowed(output,paks,Program.Bundle))
  {Console.Error.WriteLine("REFUSED: output must be outside the game install and tool bundle, without reparse points");return 4;}
  var mapPackage=PackageOf(map,".umap");
  if(!Directory.Exists(paks)||!File.Exists(mappingPath)||mapPackage is null||!System.Text.RegularExpressions.Regex.IsMatch(map,@"^/Game/[A-Za-z0-9_/]+$")){Console.Error.WriteLine("Missing input or bad map package path (expected /Game/Maps/<Code>/<Code>)");return 2;}
  BindingOwnerProbeSpec? bindingProbe;
  try{bindingProbe=ReadBindingOwnerProbe(args,map,output);}catch(Exception e){Console.Error.WriteLine("Invalid binding owner probe: "+e.GetBaseException().Message);return 2;}
  Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
  Directory.CreateDirectory(output);var empty=Path.Combine(output,"empty-provider-root");Directory.CreateDirectory(empty);
  var containers=new List<Dictionary<string,object?>>();var encrypted=new List<string>();string? refused=null,fatal=null;var exit=0;int mounted=-1,indexed=-1;
  var levels=new List<object>();var components=new List<object>();var meshes=new SortedDictionary<string,object>(StringComparer.Ordinal);var closure=new List<object>();var errors=new List<object>();
  // Which vertices belong to which section, for the colours painted on one placement; read once per painted mesh.
  var painted=new Dictionary<string,(int Min,int Max)[]>(StringComparer.Ordinal);
  float[]?[]? Painted(DefaultFileProvider files,UStaticMeshComponent c,string? mesh)
  {
   if(mesh is null||mesh.StartsWith("unresolved:")||c.LODData is not {Length:>0} lods||lods[0].OverrideVertexColors is not {Data.Length:>0} colours)return null;
   if(!painted.TryGetValue(mesh,out var ranges))
   {
    var lod=files.TryGetGameFile(mesh,out var file)?files.LoadPackage(file).GetExports().OfType<UStaticMesh>().FirstOrDefault()?.RenderData?.LODs is {Length:>0} all?all[0]:null:null;
    painted[mesh]=ranges=(lod?.Sections??[]).Select(s=>((int)s.MinVertexIndex,(int)s.MaxVertexIndex)).ToArray();
   }
   return SectionColours(colours,ranges);
  }
  var meshPaths=new SortedSet<string>(StringComparer.Ordinal);var materialPaths=new SortedSet<string>(StringComparer.Ordinal);
  var bindingProbeRows=new List<object>();
  try
  {
   using var provider=new DefaultFileProvider(empty,SearchOption.TopDirectoryOnly,new VersionContainer(EGame.GAME_Valorant),StringComparer.OrdinalIgnoreCase);
   Provider=provider;provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=false;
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
   if(!provider.TryGetGameFile(mapPackage,out _))throw new InvalidDataException("Map package not in the mounted containers: "+mapPackage);
   if(bindingProbe is not null)
   {
    if(containers.Count!=bindingProbe.SourceTocPins.Count||containers.Any(c=>c["Name"] is not string name||!bindingProbe.SourceTocPins.TryGetValue(name,out var hash)||!Equals(c["TocSha256"],hash)))throw new InvalidDataException("Source TOC identities differ from the pinned diagnostic census.");
    RunBindingOwnerProbe(bindingProbe,bindingProbeRows,errors);
   }
   else
   {
   // ---- levels: persistent first, then every streaming reference in its declared order (sublevel streaming refs are followed too)
   var queue=new List<(string Package,string? StreamingClass,string? Owner,string? Parent,object? Streaming)>{(mapPackage,null,null,null,null)};var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){mapPackage};
   for(var li=0;li<queue.Count;li++)
   {
    var(level,streamingClass,streamingOwner,parent,streamingInfo)=queue[li];var levelWatch=Stopwatch.StartNew();
    if(!provider.TryGetGameFile(level,out var levelFile)||levelFile is not FIoStoreEntry io){levels.Add(new{Package=level,StreamingClass=streamingClass,StreamingOwner=streamingOwner,Parent=parent,Streaming=streamingInfo,Error="level package not in mounted containers"});continue;}
    try
    {
     PackageExports.Trim();var imports=Imports(io);var pkg=provider.LoadPackage(levelFile);var types=new SortedDictionary<string,int>(StringComparer.Ordinal);int meshComponents=0,instances=0;var scenario=false;
     for(var index=0;index<pkg.ExportMapLength;index++)
     {
      if(CountOnly(pkg,index,out var native)){types[native]=types.GetValueOrDefault(native)+1;continue;}
      var obj=PackageExports.Read(pkg,index);var type=obj.ExportType;types[type]=types.GetValueOrDefault(type)+1;if(type=="Level")scenario|=obj.GetOrDefault("bIsLightingScenario",false);
      if(obj is ULevelStreaming streaming)
      {
       var t=streaming.GetOrDefault("LevelTransform",FTransform.Identity);var world=streaming.WorldAsset?.ToString();var sub=PackageOf(world,".umap");
       var info=new{Class=type,Owner=streaming.Name,WorldAsset=world,ExplicitLevelTransform=streaming.Properties.Any(p=>p.Name.Text=="LevelTransform"),TranslationUECm=V(t.Translation),RotationUEQuat=Q(t.Rotation),Scale3D=V(t.Scale3D),Flags=Scalars(streaming)};
       if(sub is not null&&seen.Add(sub))queue.Add((sub,type,streaming.Name,level,info));
       continue;
      }
      if(obj is not UStaticMeshComponent c)continue;
      try
      {
       var transform=c.GetAbsoluteTransform();var meshIndex=c.GetStaticMesh();var mesh=Binding(meshIndex,pkg,imports);var meshBinding=LastBindingKind;if(mesh is not null&&!mesh.StartsWith("unresolved:"))meshPaths.Add(mesh);
       var overrides=MaterialOverrides(c).Select(x=>MaterialBinding(x,pkg,imports)).ToArray();foreach(var m in overrides)if(m is not null&&!m.StartsWith("unresolved:"))materialPaths.Add(m);
       var basis=new[]{new FVector(0,0,0),new FVector(100,0,0),new FVector(0,100,0),new FVector(0,0,100)}.Select(p=>V(transform.TransformPosition(p))).ToArray();
       List<float[][]>? matrices=null;
       if(c.GetType().Name.Contains("Instanced"))
       {
        var array=c.GetType().GetField("PerInstanceSMData",Any)?.GetValue(c) as Array;if((array?.Length??0)>65536)throw new InvalidDataException("Instance count budget exceeded");
        matrices=[];if(array is not null)foreach(var item in array){var m=item!.GetType().GetField("Transform",Any)?.GetValue(item)??throw new InvalidDataException("Instance transform absent");matrices.Add(MatrixRows(m));}
        instances+=matrices.Count;
       }
       else instances++;
       UObject? owner=null;try{owner=c.Outer?.Load();}catch{}
       components.Add(new{Level=level,Owner=owner?.Name??c.Outer?.Name.Text,OwnerClass=owner?.ExportType,OwnerFlags=Scalars(owner),Component=c.Name,ComponentType=c.GetType().Name,ComponentClass=c.ExportType,
        Mesh=mesh,MeshBinding=meshBinding,Overrides=overrides,TranslationUECm=V(transform.Translation),RotationUEQuat=Q(transform.Rotation),Scale3D=V(transform.Scale3D),WorldBasisPointsUECm=basis,
        Flags=Scalars(c),MapBuildDataIds=BuildDataIds(c),PaintedColours=Painted(provider,c,mesh),InstanceCount=matrices?.Count,InstanceMatrices=matrices});
       meshComponents++;
      }
      catch(Exception e){components.Add(new{Level=level,Owner=c.Outer?.Name.Text,Component=c.Name,ComponentType=c.GetType().Name,Error=e.GetBaseException().Message});errors.Add(new{Level=level,Component=c.Name,Error=e.GetBaseException().Message});}
     }
     levels.Add(new{Package=level,StreamingClass=streamingClass,StreamingOwner=streamingOwner,Parent=parent,Streaming=streamingInfo,Exports=types.Values.Sum(),ExportClasses=types,MeshComponents=meshComponents,Placements=instances,LightingScenario=scenario,Bytes=levelFile.Size,Seconds=Math.Round(levelWatch.Elapsed.TotalSeconds,2)});
     Console.WriteLine($"level {li+1}/{queue.Count} {level}: {meshComponents} mesh components, {instances} placements ({levelFile.Size>>20} MB, {Environment.WorkingSet>>20} MB in use)");
    }
    catch(Exception e){levels.Add(new{Package=level,StreamingClass=streamingClass,StreamingOwner=streamingOwner,Parent=parent,Streaming=streamingInfo,Error=e.GetBaseException().Message});errors.Add(new{Level=level,Error=e.GetBaseException().Message});Console.WriteLine($"level {level} FAILED: {e.GetBaseException().Message}");}
   }
   // ---- meshes: lightmap channel, UV channels, slots and LOD0 sections (the GLB export writes one primitive per section)
   if(meshesOn)
   {
    var n=0;
    foreach(var path in meshPaths)
    {
     if(++n%16==0)PackageExports.Trim();
     try
     {
      if(!provider.TryGetGameFile(path,out var file)||file is not FIoStoreEntry io)throw new InvalidDataException("mesh package not in mounted containers");
      var pkg=provider.LoadPackage(file);var imports=Imports(io);var mesh=pkg.GetExports().OfType<UStaticMesh>().FirstOrDefault()??throw new InvalidDataException("no UStaticMesh export");
      var slots=(mesh.StaticMaterials??[]).Select((m,i)=>new{Index=i,Slot=m.MaterialSlotName.Text,Material=MaterialBinding(m.MaterialInterface,pkg,imports)}).ToArray();
      foreach(var s in slots)if(s.Material is not null&&!s.Material.StartsWith("unresolved:"))materialPaths.Add(s.Material);
      var lods=mesh.RenderData?.LODs;var lod0=lods is {Length:>0}?lods[0]:null;
      var sections=(lod0?.Sections??[]).Select(s=>new{s.MaterialIndex,s.FirstIndex,s.NumTriangles,s.MinVertexIndex,s.MaxVertexIndex,s.bCastShadow,s.bEnableCollision}).ToArray();
      var bounds=mesh.RenderData?.Bounds;
      meshes[path]=new{Name=mesh.Name,LightMapCoordinateIndex=mesh.GetOrDefault("LightMapCoordinateIndex",0),LightMapResolution=mesh.GetOrDefault("LightMapResolution",4),
       NumTexCoords=(int?)lod0?.VertexBuffer?.NumTexCoords,NumVertices=(int?)lod0?.VertexBuffer?.NumVertices,Lods=lods?.Length,Slots=slots,Sections=sections,VertexColours=SectionColours(lod0?.ColorVertexBuffer,(lod0?.Sections??[]).Select(s=>((int)s.MinVertexIndex,(int)s.MaxVertexIndex)).ToArray()),Triangles=sections.Sum(s=>(long)s.NumTriangles),
       BoundsOriginUECm=bounds is null?null:V(bounds.Origin),BoundsExtentUECm=bounds is null?null:V(bounds.BoxExtent),Flags=Scalars(mesh)};
     }
     catch(Exception e){meshes[path]=new{Error=e.GetBaseException().Message};errors.Add(new{Mesh=path,Error=e.GetBaseException().Message});}
     if(n%100==0)Console.WriteLine($"meshes {n}/{meshPaths.Count}");
    }
   }
   // ---- closure: package-store imports from every mesh and material root (metadata only, no payload reads)
   if(closureOn)
   {
    var todo=new Queue<FPackageId>();var visited=new HashSet<FPackageId>();
    foreach(var root in meshPaths.Concat(materialPaths))if(provider.TryGetGameFile(root,out var f)&&f is FIoStoreEntry e)todo.Enqueue(e.ChunkId.AsPackageId());
    while(todo.Count>0&&visited.Count<40000)
    {
     var id=todo.Dequeue();if(!visited.Add(id)||!provider.FilesById.TryGetValue(id,out var file)||file is not FIoStoreEntry io||!io.IsPackageData)continue;
     var deps=Imports(io);long bulk=0;foreach(var ext in new[]{".ubulk",".uptnl",".m.ubulk"}){var bulkPath=Path.ChangeExtension(io.Path,null)+ext;if(provider.TryGetGameFile(bulkPath,out var b))bulk+=b.Size;}
     closure.Add(new{Path=io.Path,Bytes=io.Size,BulkBytes=bulk,Container=io.IoStoreReader.Name,Imports=deps.Select(d=>provider.FilesById.TryGetValue(d,out var df)?df.Path:"unresolved-id:"+d.id.ToString("x16")).ToArray()});
     foreach(var d in deps)todo.Enqueue(d);
    }
   }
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
  if(bindingProbe is not null)
  {
   WriteBindingOwnerProbe(output,bindingProbe,bindingProbeRows,errors,containers,mounted,indexed,refused,fatal,started,watch.Elapsed.TotalSeconds,exit);
   return exit;
  }
  var self=Assembly.GetExecutingAssembly().Location;
  var document=new
  {
   Schema="mapkit-census/1",Map=map,MapPackage=mapPackage,
   Tool=new{Name="MapCensus",Dll=self,DllSha256=Sha(self),Runtime=RuntimeInformation.FrameworkDescription},
   Bundle=new{Path=Program.Bundle,Cue4ParseSha256=Sha(Path.Combine(Program.Bundle,"CUE4Parse.dll")),LoadedNativeLibraries=Program.NativeLoads.Distinct().ToArray()},
   Mapping=new{Path=mappingPath,Sha256=Sha(mappingPath)},
   Archives=new{Folder=paks,Containers=containers,EncryptedContainersLeftClosed=encrypted,MountedContainers=mounted,IndexedPaths=indexed,PakFilesRegistered=0,UnencryptedOnly=refused==null,Refused=refused,Fatal=fatal},
   Units="UE centimetres, left-handed Z-up; quaternion X,Y,Z,W; InstanceMatrices are row-major UE FMatrix rows (local to the component)",
   Counts=new{Levels=levels.Count,Components=components.Count,Meshes=meshes.Count,Materials=materialPaths.Count,ClosurePackages=closure.Count,Errors=errors.Count},
   Levels=levels,Components=components,Meshes=meshes,OverrideAndSlotMaterials=materialPaths.ToArray(),Closure=closure,Errors=errors,
   Safety=new{GameProcessAbsentAtStart=true,GameProcessAbsentAtEnd=!ValorantRunning(),NetworkCalls="none in code; IoStore on-demand disabled",KeysUsed=0,OriginalsOpenedReadOnly=true,PrivateLocalUseOnly=true},
   StartedUtc=started,FinishedUtc=DateTime.UtcNow,Seconds=Math.Round(watch.Elapsed.TotalSeconds,1),ExitCode=exit,
  };
  using(var stream=new FileStream(Path.Combine(output,"census.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(stream,document,new JsonSerializerOptions{WriteIndented=false});
  Console.WriteLine($"census: {levels.Count} levels, {components.Count} components, {meshes.Count} meshes, {closure.Count} closure packages, {errors.Count} errors; exit {exit}");
  return exit;
 }
}
