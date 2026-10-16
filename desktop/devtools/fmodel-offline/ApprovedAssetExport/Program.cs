using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
if(args.Length!=3||Directory.Exists(args[2]))return 2;
Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
var bundle=Path.GetFullPath(args[0]);var paks=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
AssemblyLoadContext.Default.Resolving+=(context,name)=>{var path=Path.Combine(bundle,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;};
AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(assembly,name)=>{var path=Path.Combine(bundle,Path.GetFileName(name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?name:name+".dll"));return File.Exists(path)?NativeLibrary.Load(path):IntPtr.Zero;};
string Sha(string p){using var stream=File.OpenRead(p);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
var sources=new Dictionary<string,string>();var empty=Path.Combine(output,"empty-provider-root");Directory.CreateDirectory(empty);
using var provider=new DefaultFileProvider(empty,SearchOption.TopDirectoryOnly,new VersionContainer(EGame.GAME_Valorant),StringComparer.OrdinalIgnoreCase);
provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=false;
provider.Initialize();
foreach(var file in new[]{"global.utoc","pakchunk0-WindowsClient.utoc","pakchunk1-WindowsClient.utoc"})
{
 var path=Path.Combine(paks,file);using var stream=File.OpenRead(path);stream.Position=80;var flags=stream.ReadByte();if(flags<0||(flags&2)!=0)throw new Exception("Encrypted container refused");
 sources[path]=Sha(path);provider.RegisterVfs(path);
}
var mounted=provider.Mount();if(provider.Keys.Count!=0||provider.RequiredKeys.Count!=0)throw new Exception("Unexpected encrypted/key surface");
Console.WriteLine($"Mounted {mounted} unencrypted containers, {provider.Files.Count} path entries");
var results=new List<object>();
foreach(var target in new[]{("compact","ShooterGame/Content/Equippables/Guns/Sidearms/Compact/S0/1P/Models/GN_Compact_S0_Skelmesh.uasset"),("aggrobot","ShooterGame/Content/Characters/AggroBot/S0/1P/Models/FP_AggroBot_S0_Skelmesh.uasset"),("pitt-art","ShooterGame/Content/Maps/Pitt/Pitt_Art_DefPathA.umap")})
{
 try
 {
  var exports=provider.LoadPackage(target.Item2).GetExports().ToArray();var selected=exports.Where(o=>o is USkeletalMesh||o is UWorld).ToArray();
  if(selected.Length==0)throw new Exception("No skeletal mesh/world export decoded");
  var records=new List<object>();
  foreach(var obj in selected)
  {
   var session=new ExportSession(){MaxDegreeOfParallelism=1};session.Add(obj);
   using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
   var format=obj is UWorld?EMeshFormat.USD:EMeshFormat.Gltf2;
   var exported=await session.RunAsync(Path.Combine(output,target.Item1),new ExportOptions(meshFormat:format,exportHdrTexturesAsHdr:false,exportMorphTargets:false),ct:timeout.Token);
   records.Add(new{Type=obj.GetType().FullName,Name=obj.Name,Results=exported.Select(r=>new{r.Success,r.ObjectPath,r.DiskFilePaths,Error=r.Error?.GetBaseException().Message}).ToArray()});
  }
  results.Add(new{Target=target.Item1,Path=target.Item2,Exports=records,DecodedObjectTypes=exports.Select(o=>o.GetType().FullName).Distinct().ToArray()});Console.WriteLine($"Decoded/export attempt complete: {target.Item1}");
 }
 catch(Exception error){results.Add(new{Target=target.Item1,Path=target.Item2,Error=error.GetBaseException().Message,ExceptionType=error.GetBaseException().GetType().FullName});Console.WriteLine($"{target.Item1}: {error.GetBaseException().Message}");}
}
foreach(var source in sources)if(Sha(source.Key)!=source.Value)throw new Exception("Source container changed");
File.WriteAllText(Path.Combine(output,"conversion-attempt.json"),JsonSerializer.Serialize(new{ApprovedArchiveSha256="ce1995fbc876cd0d0f54d3f7af5babc0e949d87fe4c4f2fada55c6e1e062eacc",BundledParser="7afcbb323c9fd9445d5452856b18b1d732d2dccd",MountedContainers=mounted,Files=provider.Files.Count,Sources=sources,Results=results,AdditionalDownloads=0,SourceContainersUnchanged=true,TrueFirstPersonFrameRendered=false},new JsonSerializerOptions{WriteIndented=true}));return 0;
