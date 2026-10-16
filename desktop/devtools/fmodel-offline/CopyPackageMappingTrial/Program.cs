using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;
if(args.Length!=3||Directory.Exists(args[2]))return 2;
Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
var bundle=Path.GetFullPath(args[0]);var root=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
AssemblyLoadContext.Default.Resolving+=(context,name)=>{var path=Path.Combine(bundle,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;};
AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(assembly,name)=>{var path=Path.Combine(bundle,Path.GetFileName(name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?name:name+".dll"));return File.Exists(path)?NativeLibrary.Load(path):IntPtr.Zero;};
string Sha(string p){using var stream=File.OpenRead(p);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
var log=new TrialLogSink();Log.Logger=new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(log).CreateLogger();
object originalResult;
try{var original=new UsmapParser(Path.Combine(root,"VALORANT_13.06_zs.usmap"));originalResult=new{Loaded=true,Types=original.Mappings?.Types.Count};}
catch(Exception e){originalResult=new{Loaded=false,Error=e.GetBaseException().Message,ExceptionType=e.GetBaseException().GetType().FullName};}
var mappingPath=Path.Combine(root,"VALORANT_13.06_format4_no_version_metadata.usmap");var map=new FileUsmapTypeMappingsProvider(mappingPath);
var mapping=new UsmapParser(mappingPath);
Console.WriteLine($"Original mapping result: {JsonSerializer.Serialize(originalResult)}; adapted schemas: {mapping.Mappings?.Types.Count}");
var empty=Path.Combine(output,"empty-provider-root");Directory.CreateDirectory(empty);
using var provider=new DefaultFileProvider(empty,SearchOption.TopDirectoryOnly,new VersionContainer(EGame.GAME_Valorant),StringComparer.OrdinalIgnoreCase);
provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=false;provider.MappingsContainer=map;provider.Initialize();
var global=Path.Combine(root,"global-metadata-copy","global.utoc");var globals=new Dictionary<string,string>();
foreach(var name in new[]{"global.utoc","global.ucas"}){var p=Path.Combine(root,"global-metadata-copy",name);globals[p]=Sha(p);}
using(var stream=File.OpenRead(global)){stream.Position=80;var flags=stream.ReadByte();if(flags<0||(flags&2)!=0)throw new Exception("Encrypted metadata refused");}
provider.RegisterVfs(global);provider.Mount();
if(provider.GlobalData is null||provider.Keys.Count!=0||provider.RequiredKeys.Count!=0||provider.Files.Count!=0)throw new Exception("Copy-only global metadata provider guard failed");
var results=new List<object>();var packages=new Dictionary<string,string>();
foreach(var target in new[]{("compact-first-person","ShooterGame/Content/Equippables/Guns/Sidearms/Compact/S0/1P/Models/GN_Compact_S0_Skelmesh.uasset"),("aggrobot-first-person","ShooterGame/Content/Characters/AggroBot/S0/1P/Models/FP_AggroBot_S0_Skelmesh.uasset"),("pitt-root","ShooterGame/Content/Maps/Pitt/Pitt.umap"),("pitt-art-patch","ShooterGame/Content/Maps/Pitt/Pitt_Art_DefPathA.umap")})
{
 var path=Path.Combine(root,"package-copies",target.Item1,"package.zen");packages[path]=Sha(path);log.BeginTarget(target.Item1);
 try
 {
  using var ar=new FByteArchive(target.Item2,File.ReadAllBytes(path),provider.Versions);
  var package=new IoPackage(ar,null,(FArchive?)null,(FArchive?)null,provider);
  var exports=((IPackage)package).GetExports().ToArray();var selected=exports.Where(o=>o is USkeletalMesh||o is UWorld).ToArray();
  var records=new List<object>();
  foreach(var obj in selected)
  {
   try
   {
    var session=new ExportSession(){MaxDegreeOfParallelism=1};session.Add(obj);
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var exported=await session.RunAsync(Path.Combine(output,target.Item1),new ExportOptions(meshFormat:obj is UWorld?EMeshFormat.USD:EMeshFormat.Gltf2,exportHdrTexturesAsHdr:false,exportMorphTargets:false),ct:timeout.Token);
    records.Add(new{Type=obj.GetType().FullName,Name=obj.Name,Results=exported.Select(r=>new{r.Success,r.ObjectPath,r.DiskFilePaths,Error=r.Error?.GetBaseException().Message}).ToArray()});
   }
   catch(Exception error){records.Add(new{Type=obj.GetType().FullName,Name=obj.Name,Error=error.GetBaseException().Message});}
  }
  results.Add(new{Target=target.Item1,PackageSha256=packages[path],DeclaredExports=package.ExportMapLength,DecodedExports=exports.Length,DecodedObjects=exports.Select(o=>new{Type=o.GetType().FullName,Name=o.Name,PropertyCount=o.Properties.Count,PropertyNames=o.Properties.Select(p=>p.Name.Text).ToArray()}).ToArray(),ExportAttempts=records});
  Console.WriteLine($"{target.Item1}: decoded {exports.Length} exports; {selected.Length} mesh/world export candidates");
 }
 catch(Exception error){results.Add(new{Target=target.Item1,PackageSha256=packages[path],Error=error.GetBaseException().Message,ExceptionType=error.GetBaseException().GetType().FullName});Console.WriteLine($"{target.Item1}: {error.GetBaseException().Message}");}
}
foreach(var source in packages.Concat(globals))if(Sha(source.Key)!=source.Value)throw new Exception("Trial copy changed");
var needed=new[]{"SkeletalMesh","Material","MaterialInstanceConstant","World","Level","StaticMesh","SceneComponent","SkeletalMeshComponent"};
var schemas=needed.Select(name=>new{Name=name,Present=mapping.Mappings?.Types.ContainsKey(name),Properties=mapping.Mappings?.Types.GetValueOrDefault(name)?.CountProperties(true)}).ToArray();
File.WriteAllText(Path.Combine(output,"mapping-copy-trial.json"),JsonSerializer.Serialize(new{OriginalMapping=originalResult,OriginalMappingSha256=Sha(Path.Combine(root,"VALORANT_13.06_zs.usmap")),AdaptedMappingSha256=Sha(mappingPath),Schemas=mapping.Mappings?.Types.Count,EnumSchemas=mapping.Mappings?.Enums.Count,RequiredSchemaCoverage=schemas,GlobalNameCount=provider.GlobalData.GlobalNameMap.Length,ScriptObjectCount=provider.GlobalData.ScriptObjectEntriesMap.Count,AssetProviderPaths=provider.Files.Count,CopyOnly=true,PackageCopies=packages,GlobalMetadataCopies=globals,Results=results,Logs=log.Rows,LogCounts=log.Counts,AdditionalDownloads=0,FirstPersonFrameRendered=false},new JsonSerializerOptions{WriteIndented=true}));
return 0;
sealed class TrialLogSink:ILogEventSink
{
 public List<object> Rows {get;}=[];public Dictionary<string,int> Counts {get;}=[];private string target="mapping/global";
 public void BeginTarget(string value){target=value;}
 public void Emit(LogEvent e){var key=target+"/"+e.Level;Counts[key]=Counts.GetValueOrDefault(key)+1;if(Rows.Count<1000)Rows.Add(new{Target=target,Level=e.Level.ToString(),Message=e.RenderMessage(),Exception=e.Exception?.GetBaseException().Message});}
}
