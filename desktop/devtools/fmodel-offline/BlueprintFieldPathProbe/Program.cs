using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Assets.Objects.Unversioned;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;
using CUE4Parse_Conversion.Animations;
using Serilog;
using Serilog.Core;
using Serilog.Events;
if(args.Length<5||Directory.Exists(args[4]))return 2;
Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
var bundle=Path.GetFullPath(args[0]);var root=Path.GetFullPath(args[1]);var mapping=Path.GetFullPath(args[2]);var mode=args[3];var output=Path.GetFullPath(args[4]);Directory.CreateDirectory(output);
AssemblyLoadContext.Default.Resolving+=(c,n)=>{var p=Path.Combine(bundle,n.Name+".dll");return File.Exists(p)?c.LoadFromAssemblyPath(p):null;};
AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(a,n)=>{var p=Path.Combine(bundle,Path.GetFileName(n.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?n:n+".dll"));return File.Exists(p)?NativeLibrary.Load(p):IntPtr.Zero;};
var log=new ProbeLog();Log.Logger=new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(log).CreateLogger();
using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"manifest.json")));
var empty=Path.Combine(output,"empty");Directory.CreateDirectory(empty);
var allowed=manifest.RootElement.GetProperty("packages").EnumerateArray().Select(x=>x.GetProperty("path").GetString()!).Where(x=>!x.Contains("::")).ToHashSet(StringComparer.OrdinalIgnoreCase);
using var provider=new CopiedProvider(empty,allowed);provider.MappingsContainer=new FileUsmapTypeMappingsProvider(mapping);provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.ReadScriptData=true;provider.UseLazyPackageSerialization=true;provider.Initialize();
foreach(var name in Directory.GetFiles(root,"*.utoc").Select(Path.GetFileName).Order())
{
 var p=Path.Combine(root,name!);var bytes=File.ReadAllBytes(p);if((bytes[80]&2)!=0)throw new Exception("Encrypted input refused");
 provider.RegisterVfs(new FByteArchive(p,bytes,provider.Versions),null,file=>
 {
  var leaf=Path.GetFileName(file);var local=Path.Combine(root,leaf);
  if(leaf=="global.ucas")return new FStreamArchive(file,File.OpenRead(local),provider.Versions);
  var table=manifest.RootElement.GetProperty("archives").GetProperty(leaf);return new FStreamArchive(file,new CopiedBlocks(root,table),provider.Versions);
 });
}
provider.Mount();if(provider.GlobalData is null||provider.Keys.Count!=0||provider.RequiredKeys.Count!=0)throw new Exception("Offline provider guard failed");



if(mode!="fields")throw new Exception("Read-only stored Blueprint AST inspection only");
var rows=new List<object>();
foreach(var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[])
{
 var pkg=(IoPackage)provider.LoadPackage(path);var functionCount=0;
 for(var i=0;i<pkg.ExportMap.Length;i++)
 {
  var entry=pkg.ExportMap[i];if(pkg.ResolveObjectIndex(entry.ClassIndex)?.Name.Text!="Function")continue;
  if(++functionCount>100)throw new Exception("Function inspection budget");
  var obj=(UStruct)pkg.ExportsLazy[i].Value;var ast=Newtonsoft.Json.JsonConvert.SerializeObject(obj.ScriptBytecode,Newtonsoft.Json.Formatting.Indented);
  if(ast.Length>1024*1024)throw new Exception("Stored AST budget");
  var file=Path.GetFileNameWithoutExtension(path)+"-"+i+"-ast.json";File.WriteAllText(Path.Combine(output,file),ast);
  rows.Add(new{Path=path,ExportIndex=i,Name=obj.Name,Expressions=obj.ScriptBytecode?.Length??0,MetadataFile=file});
 }
}
File.WriteAllText(Path.Combine(output,"field-path-inspection.json"),JsonSerializer.Serialize(new{OfflineCopiedBlocksOnly=true,BlueprintBytecodeExecuted=false,Rows=rows,Logs=log.Rows,Counts=log.Counts},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(new{Functions=rows.Count,Counts=log.Counts}));return 0;
sealed class CopiedProvider(string empty,HashSet<string> allowed):DefaultFileProvider(empty,SearchOption.TopDirectoryOnly,new VersionContainer(EGame.GAME_Valorant),StringComparer.OrdinalIgnoreCase)
{
 public HashSet<string> Requested {get;}=[];private Dictionary<string,IPackage> cache=new(StringComparer.OrdinalIgnoreCase);
 public override IPackage LoadPackage(GameFile file){Requested.Add(file.Path);if(!allowed.Contains(file.Path))throw new IOException("Dependency not copied: "+file.Path);if(cache.TryGetValue(file.Path,out var p))return p;p=base.LoadPackage(file);cache[file.Path]=p;return p;}
}
sealed class CopiedBlocks:Stream,ICloneable
{
 readonly string root;readonly JsonElement table;readonly long length;long position;
 public CopiedBlocks(string r,JsonElement t){root=r;table=t;length=t.GetProperty("length").GetInt64();}
 public override int Read(byte[] buffer,int offset,int count)
 {
  if(count>16*1024*1024||position<0||position+count>length)throw new IOException("Read budget/bounds");var wanted=count;
  while(count>0)
  {
   JsonElement? match=null;foreach(var b in table.GetProperty("blocks").EnumerateArray()){var start=b.GetProperty("offset").GetInt64();if(start<=position&&position<start+b.GetProperty("bytes").GetInt32()){match=b;break;}}
   if(match is null)throw new IOException($"Uncopied compressed range {position}, count {count}");var block=match.Value;var bytes=File.ReadAllBytes(Path.Combine(root,block.GetProperty("path").GetString()!));var left=(int)(position-block.GetProperty("offset").GetInt64());var n=Math.Min(count,bytes.Length-left);Array.Copy(bytes,left,buffer,offset,n);position+=n;offset+=n;count-=n;
  }
  return wanted;
 }
 public override long Seek(long off,SeekOrigin origin){position=origin switch{SeekOrigin.Begin=>off,SeekOrigin.Current=>position+off,SeekOrigin.End=>length+off,_=>throw new IOException()};return position;}
 public object Clone()=>new CopiedBlocks(root,table){position=position};public override long Length=>length;public override long Position{get=>position;set=>position=value;}
 public override bool CanRead=>true;public override bool CanSeek=>true;public override bool CanWrite=>false;public override void Flush(){}public override void SetLength(long v)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int n)=>throw new NotSupportedException();
}
sealed class ProbeLog:ILogEventSink
{
 public List<object> Rows {get;}=[];public Dictionary<string,int> Counts {get;}=[];
 public void Emit(LogEvent e){var k=e.Level.ToString();Counts[k]=Counts.GetValueOrDefault(k)+1;if(Rows.Count<1000)Rows.Add(new{Level=k,Message=e.RenderMessage(),Exception=e.Exception?.GetBaseException().Message});}
}




