// MapBuiltData (mapkit): private, read-only dump of one VALORANT map's baked lighting from the installed, unencrypted IoStore archives.
// Same safety pattern as MapCensus / AgentAssetExport (whose provider/guard code this copies):
//  - refuses to run while any process name contains "VALORANT" (exit 3); checked again at the end
//  - refuses an existing output path (exit 2), and an output inside the game install or bundle, or through a reparse point (exit 4)
//  - mounts only the named .utoc containers; refuses any whose TOC flags (byte 80) carry the Encrypted bit, and any key
//    surface after mounting (exit 6); never registers .pak files; TOC SHA-256 + .ucas size/mtime before and after
//  - no game launch, process memory, network (OnDemandOptions=null), keys or installs; output stays private and local
// Usage: MapBuiltData <bundle> <paks> <usmap> <levels.json> <new-output-dir>
//  levels.json (schema mapkit-builtdata-levels/1): {"map":"/Game/Maps/Rook/Rook","levels":["ShooterGame/Content/Maps/Rook/Rook.umap",...]}
// For each level L.umap, its sibling L_BuiltData.uasset (when the package exists):
//  registry/<L>_BuiltData.json            the MapBuildDataRegistry export as CUE4Parse/Newtonsoft JSON (MeshBuildData: lightmap
//                                         textures, CoordinateScale/Bias, HQ Scale/AddVectors, per-instance UV bias, shadow
//                                         channels; LevelPrecomputedLightVolumeBuildData; LightBuildData), as the Pearl pass read it
//  textures/<L>_BuiltData-<export>-mip<m>.bin   every texture export's serialized mips, raw bytes (nothing decoded or re-encoded)
//  textures/<L>_BuiltData-<export>.json   format, size, flags and per-mip size/SHA-256, plus the export's own Newtonsoft JSON
// and, from L.umap itself, every light component (class name ending in LightComponent) as Newtonsoft JSON:
//  lights/<L>--<owner>--<component>.json  (Mobility, Intensity, LightColor, ... exactly as cooked; nothing inferred here)
// builtdata.json (schema mapkit-builtdata/1) lists every level, file, size and SHA-256, export classes and errors, plus archive
// identity before/after the run. Nothing here builds an atlas or interprets lighting; mk_lighting.py does that.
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
using CUE4Parse.UE4.Versions;

static class Program
{
 public static string Bundle="";
 public static readonly List<string> NativeLoads=new();
 static int Main(string[] args)
 {
  if(args.Length!=5){Console.Error.WriteLine("usage: MapBuiltData <bundle> <paks> <usmap> <levels.json> <new-output-dir>");return 2;}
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
 static int Start(string[] args)=>Dump.Run(args);
}

sealed class RefusedException(string message):Exception(message);

static class Dump
{
 const BindingFlags Any=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 const long ByteBudget=3L<<30;// all written files together (Corrode's BuiltData bulk is about 242 MiB)
 static long written;
 static string Output="";
 static string Sha(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
 static string Sha(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
 static bool ValorantRunning()=>NativeSafety.GameRunning();
 static bool IsUnder(string path,string root){var r=Path.GetFullPath(root).TrimEnd('\\')+"\\";return(Path.GetFullPath(path).TrimEnd('\\')+"\\").StartsWith(r,StringComparison.OrdinalIgnoreCase);}
 static object? Member(object? o,string name)=>o is null?null:o.GetType().GetProperty(name,Any)?.GetValue(o)??o.GetType().GetField(name,Any)?.GetValue(o);
 static string Safe(string s)=>Regex.Replace(s,@"[^A-Za-z0-9_\-.]","_");
 static string Rel(string full)=>Path.GetRelativePath(Output,full).Replace('\\','/');
 static object Write(string rel,byte[] data)
 {
  var path=Path.Combine(Output,rel.Replace('/',Path.DirectorySeparatorChar));if(File.Exists(path))throw new IOException("Refusing to overwrite "+rel);
  written+=data.Length;if(written>ByteBudget)throw new IOException("Output byte budget exceeded");
  Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,data);return new{File=rel,Bytes=data.LongLength,Sha256=Sha(data)};
 }
 static object WriteText(string rel,string text)=>Write(rel,new UTF8Encoding(false).GetBytes(text));
 // A registry can be hundreds of MB as text: written and read back as a stream.
 static object WriteJson(string rel,object obj)
 {
  var path=Path.Combine(Output,rel.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(path)!);
  using(var writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false)))
   Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings{ReferenceLoopHandling=Newtonsoft.Json.ReferenceLoopHandling.Ignore}).Serialize(writer,obj);
  var bytes=new FileInfo(path).Length;written+=bytes;if(written>ByteBudget)throw new IOException("Output byte budget exceeded");return new{File=rel,Bytes=bytes,Sha256=Sha(path)};
 }
 // Entries of every top-level object of a registry file, in file order, and the light volume samples.
 static(Dictionary<string,int> Counts,int Samples)Shape(string rel)
 {
  var counts=new Dictionary<string,int>(StringComparer.Ordinal);var samples=0;string top="",field="";
  using var reader=new Newtonsoft.Json.JsonTextReader(new StreamReader(Path.Combine(Output,rel.Replace('/',Path.DirectorySeparatorChar)))){DateParseHandling=Newtonsoft.Json.DateParseHandling.None};
  while(reader.Read())
   if(reader.TokenType==Newtonsoft.Json.JsonToken.PropertyName){if(reader.Depth==1)counts[top=(string)reader.Value!]=0;else if(reader.Depth==2)counts[top]++;else if(reader.Depth==3)field=(string)reader.Value!;}
   else if(reader.Depth==4&&top=="LevelPrecomputedLightVolumeBuildData"&&field=="HighQualitySamples"&&reader.TokenType==Newtonsoft.Json.JsonToken.StartObject)samples++;
  return(counts,samples);
 }
 static string Json(object obj)=>Newtonsoft.Json.JsonConvert.SerializeObject(obj,Newtonsoft.Json.Formatting.None,new Newtonsoft.Json.JsonSerializerSettings{ReferenceLoopHandling=Newtonsoft.Json.ReferenceLoopHandling.Ignore});
 // Raw serialized mips of a texture export (UTexture2D / LightMapTexture2D / ShadowMapTexture2D): PlatformData.Mips[m].BulkData.Data.
 static object? Texture(UObject obj,string stem)
 {
  var platform=Member(obj,"PlatformData");if(platform is null)return null;
  var mips=Member(platform,"Mips") as System.Collections.IList;if(mips is null||mips.Count==0)return null;
  var rows=new List<object>();
  for(var m=0;m<mips.Count;m++)
  {
   var data=Member(Member(mips[m],"BulkData"),"Data") as byte[]??throw new InvalidDataException($"Mip {m} has no payload");
   rows.Add(new{Mip=m,SizeX=Member(mips[m],"SizeX"),SizeY=Member(mips[m],"SizeY"),SizeZ=Member(mips[m],"SizeZ"),Written=Write($"textures/{stem}-mip{m}.bin",data)});
  }
  var info=new{Export=obj.Name,Type=obj.ExportType,PixelFormat=Member(platform,"PixelFormat")?.ToString(),SizeX=Member(platform,"SizeX"),SizeY=Member(platform,"SizeY"),
   Mips=rows,Object=Newtonsoft.Json.Linq.JToken.Parse(Json(obj))};
  return new{Export=obj.Name,Type=obj.ExportType,PixelFormat=info.PixelFormat,info.SizeX,info.SizeY,MipCount=rows.Count,Info=WriteText($"textures/{stem}.json",Newtonsoft.Json.JsonConvert.SerializeObject(info,Newtonsoft.Json.Formatting.Indented)),Mips=rows};
 }

 public static int Run(string[] args)
 {
  var started=DateTime.UtcNow;var watch=Stopwatch.StartNew();
  var paks=Path.GetFullPath(args[1]);var mappingPath=Path.GetFullPath(args[2]);var levelsPath=Path.GetFullPath(args[3]);Output=Path.GetFullPath(args[4]);
  if(Directory.Exists(Output)||File.Exists(Output)){Console.Error.WriteLine("Output exists; refusing");return 2;}
  if(ValorantRunning()){Console.Error.WriteLine("REFUSED: a VALORANT process is running");return 3;}
  if(!NativeSafety.OutputAllowed(Output,paks,Program.Bundle))
  {Console.Error.WriteLine("REFUSED: output must be outside the game install and tool bundle, without reparse points");return 4;}
  string map;string[] levels;
  try
  {
   using var doc=JsonDocument.Parse(File.ReadAllText(levelsPath));var root=doc.RootElement;
   if(root.GetProperty("schema").GetString()!="mapkit-builtdata-levels/1")throw new InvalidDataException("schema must be mapkit-builtdata-levels/1");
   map=root.GetProperty("map").GetString()??"";levels=root.GetProperty("levels").EnumerateArray().Select(x=>x.GetString()??"").ToArray();
   if(!Regex.IsMatch(map,@"^/Game/[A-Za-z0-9_/]+$")||levels.Length==0||levels.Length>256||levels.Any(l=>!Regex.IsMatch(l,@"^ShooterGame/Content/[A-Za-z0-9_/]+\.umap$")))throw new InvalidDataException("bad map or level list");
  }
  catch(Exception e){Console.Error.WriteLine("Invalid levels file: "+e.Message);return 2;}
  if(!Directory.Exists(paks)||!File.Exists(mappingPath)){Console.Error.WriteLine("Missing input");return 2;}
  Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
  Directory.CreateDirectory(Output);var empty=Path.Combine(Output,"empty-provider-root");Directory.CreateDirectory(empty);
  var containers=new List<Dictionary<string,object?>>();var encrypted=new List<string>();string? refused=null,fatal=null;var exit=0;int mounted=-1,indexed=-1;
  var rows=new List<object>();var errors=new List<object>();int registries=0,textures=0,lights=0;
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
    var level=levels[li];var levelStem=Path.GetFileNameWithoutExtension(level);var built=level[..^5]+"_BuiltData.uasset";var levelWatch=Stopwatch.StartNew();PackageExports.Trim();
    object? registry=null;var textureRows=new List<object>();var lightRows=new List<object>();var exportTypes=new SortedDictionary<string,int>(StringComparer.Ordinal);string? builtError=null,levelError=null;bool builtExists=provider.TryGetGameFile(built,out var builtFile);
    if(builtExists)
    {
     try
     {
      var pkg=provider.LoadPackage(builtFile!);
      for(var index=0;index<pkg.ExportMapLength;index++,PackageExports.Release(pkg,index-1))// one registry can hold hundreds of textures
      {
       if(index%16==0)PackageExports.Trim();var obj=PackageExports.Read(pkg,index);exportTypes[obj.ExportType]=exportTypes.GetValueOrDefault(obj.ExportType)+1;
       if(obj.ExportType=="MapBuildDataRegistry")
       {
        if(registry is not null)throw new InvalidDataException("Two MapBuildDataRegistry exports");
        var file=$"registry/{levelStem}_BuiltData.json";var saved=WriteJson(file,obj);var(counts,samples)=Shape(file);
        registry=new{Export=obj.Name,MeshBuildData=counts.GetValueOrDefault("MeshBuildData"),LevelPrecomputedLightVolumeBuildData=counts.GetValueOrDefault("LevelPrecomputedLightVolumeBuildData"),HighQualityVolumeSamples=samples,LightBuildData=counts.GetValueOrDefault("LightBuildData"),
         Keys=counts.Keys.ToArray(),Written=saved};registries++;
        continue;
       }
       var t=Texture(obj,$"{levelStem}_BuiltData-{Safe(obj.Name)}");if(t is not null){textureRows.Add(t);textures++;}
      }
     }
     catch(Exception e){builtError=e.GetBaseException().Message;errors.Add(new{Level=level,BuiltData=built,Error=builtError});}
    }
    // light components of the level itself (static/stationary/movable is in Mobility; absent = the class default)
    if(provider.TryGetGameFile(level,out var levelFile))
    {
     try
     {
      var pkg=provider.LoadPackage(levelFile);
      for(var index=0;index<pkg.ExportMapLength;index++)
      {
       if(PackageExports.ClassName(pkg,index)?.EndsWith("LightComponent",StringComparison.Ordinal)==false)continue;
       var obj=PackageExports.Read(pkg,index);if(!obj.ExportType.EndsWith("LightComponent",StringComparison.Ordinal))continue;
       string? owner=null;try{owner=obj.Outer?.Name.ToString();}catch{}
       var w=WriteText($"lights/{levelStem}--{Safe(owner??"none")}--{Safe(obj.Name)}.json",Newtonsoft.Json.JsonConvert.SerializeObject(obj,Newtonsoft.Json.Formatting.Indented));
       lightRows.Add(new{Class=obj.ExportType,Owner=owner,Component=obj.Name,Written=w});lights++;
      }
     }
     catch(Exception e){levelError=e.GetBaseException().Message;errors.Add(new{Level=level,Error=levelError});}
    }
    else{levelError="level package not in mounted containers";errors.Add(new{Level=level,Error=levelError});}
    rows.Add(new{Level=level,BuiltData=built,BuiltDataExists=builtExists,BuiltDataExportClasses=exportTypes,Registry=registry,Textures=textureRows,Lights=lightRows,BuiltDataError=builtError,LevelError=levelError,Seconds=Math.Round(levelWatch.Elapsed.TotalSeconds,2)});
    Console.WriteLine($"level {li+1}/{levels.Length} {levelStem}: builtdata {(builtExists?"yes":"no")}, {textureRows.Count} textures, {lightRows.Count} lights, {Environment.WorkingSet>>20} MB in use{(builtError is null?"":" ERROR "+builtError)}");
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
   Schema="mapkit-builtdata/1",Map=map,LevelsFile=new{Path=levelsPath,Sha256=Sha(levelsPath)},
   Tool=new{Name="MapBuiltData",Dll=self,DllSha256=Sha(self),Runtime=RuntimeInformation.FrameworkDescription},
   Bundle=new{Path=Program.Bundle,Cue4ParseSha256=Sha(Path.Combine(Program.Bundle,"CUE4Parse.dll")),LoadedNativeLibraries=Program.NativeLoads.Distinct().ToArray()},
   Mapping=new{Path=mappingPath,Sha256=Sha(mappingPath)},
   Archives=new{Folder=paks,Containers=containers,EncryptedContainersLeftClosed=encrypted,MountedContainers=mounted,IndexedPaths=indexed,PakFilesRegistered=0,UnencryptedOnly=refused==null,Refused=refused,Fatal=fatal},
   Note="Registry JSON is CUE4Parse's Newtonsoft serialization of MapBuildDataRegistry; texture mips are the raw serialized bulk bytes (no decode); light JSON is the cooked component as serialized",
   Counts=new{Levels=levels.Length,Registries=registries,Textures=textures,Lights=lights,Errors=errors.Count,BytesWritten=written},
   Levels=rows,Errors=errors,
   Safety=new{GameProcessAbsentAtStart=true,GameProcessAbsentAtEnd=!ValorantRunning(),NetworkCalls="none in code; IoStore on-demand disabled",KeysUsed=0,OriginalsOpenedReadOnly=true,PrivateLocalUseOnly=true},
   StartedUtc=started,FinishedUtc=DateTime.UtcNow,Seconds=Math.Round(watch.Elapsed.TotalSeconds,1),ExitCode=exit,
  };
  using(var stream=new FileStream(Path.Combine(Output,"builtdata.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(stream,document,new JsonSerializerOptions{WriteIndented=true});
  Console.WriteLine($"builtdata: {levels.Length} levels, {registries} registries, {textures} textures, {lights} lights, {written>>20} MiB, {errors.Count} errors; exit {exit}");
  return exit;
 }
}
