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
using var provider=new CopiedProvider(empty,allowed);provider.MappingsContainer=new FileUsmapTypeMappingsProvider(mapping);provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=true;provider.Initialize();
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

string? ImportTarget(FPackageIndex index,IoPackage pkg,string path)
{
 if(!index.IsImport)return null;
 var entry=pkg.ImportMap[-index.Index-1];if(!entry.IsPackageImport)return null;
 var file=(FIoStoreEntry)provider[path];var header=file.IoStoreReader.ContainerHeader!;
 var i=Array.FindIndex(header.PackageIds,id=>id.id==file.ChunkId.AsPackageId().id);
 var imports=header.StoreEntries[i].ImportedPackages;var reference=entry.AsPackageImportRef;
 return reference.ImportedPackageIndex<imports.Length&&provider.FilesById.TryGetValue(imports[reference.ImportedPackageIndex],out var target)?target.Path:null;
}
if(mode!="layout")throw new Exception("Only unmodified layout inspection is supported");
var rows=new List<object>();
foreach(var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[])
{
 var pkg=(IoPackage)provider.LoadPackage(path);
 foreach(var name in new[]{Path.GetFileNameWithoutExtension(path)+"_C","Default__"+Path.GetFileNameWithoutExtension(path)+"_C"})
 {
  var logStart=log.Rows.Count;
  var idx=pkg.GetExportIndex(name);var obj=pkg.ExportsLazy[idx].Value;
  object? layout=null;
  if(obj is UStruct s)
  {
   var mapped=new SerializedStruct(pkg.Mappings,s);var chain=new List<object>();var current=(Struct)mapped;
   while(current is not null){chain.Add(new{Name=current.Name,current.PropertyCount,Properties=current.Properties.OrderBy(p=>p.Key).Select(p=>new{Slot=p.Key,p.Value.Name,Type=p.Value.MappingType.Type,Struct=p.Value.MappingType.StructType,Inner=p.Value.MappingType.InnerType?.Type,Value=p.Value.MappingType.ValueType?.Type}).ToArray()});current=current.Super.Value;}
   var references=new List<object>();
   foreach(var field in s.ChildProperties)
   {
    if(field is FMapProperty map&&map.KeyProp is FByteProperty key)
     references.Add(new{Property=field.Name.Text,Kind="map-key-enum",Index=key.Enum.Index,ResolvedName=key.Enum.ResolvedObject?.Name.Text,Target=ImportTarget(key.Enum,pkg,path)});
    if(field is FByteProperty item)
     references.Add(new{Property=field.Name.Text,Kind="byte-enum",Index=item.Enum.Index,ResolvedName=item.Enum.ResolvedObject?.Name.Text,Target=ImportTarget(item.Enum,pkg,path)});
   }
   layout=new{SuperIndex=s.SuperStruct.Index,SuperName=s.SuperStruct.ResolvedObject?.Name.Text,SuperTarget=ImportTarget(s.SuperStruct,pkg,path),ChildCount=s.ChildProperties.Length,Total=mapped.CountProperties(true),ChildFieldDimensions=s.ChildProperties.OfType<FProperty>().Select(p=>new{Name=p.Name.Text,p.ArrayDim}).ToArray(),References=references,Chain=chain};
  }
  var json=Newtonsoft.Json.JsonConvert.SerializeObject(obj,Newtonsoft.Json.Formatting.Indented);
  if(json.Length>8*1024*1024)throw new Exception("Scoped metadata budget");
  var exportErrors=JsonSerializer.SerializeToElement(log.Rows.Skip(logStart)).EnumerateArray().Where(r=>r.GetProperty("Level").GetString()=="Error").Select(r=>r.Clone()).ToArray();
  var isDefault=name.StartsWith("Default__");var supported=exportErrors.Length==0;
  var destination=supported?output:Path.Combine(output,"unsupported-diagnostics");Directory.CreateDirectory(destination);
  var file=Path.Combine(destination,name+(supported?".json":"-partial.unsupported.json"));File.WriteAllText(file,json);
  var trace=new List<object>();
  if(name.StartsWith("Default__"))
  {
   var copied=manifest.RootElement.GetProperty("packages").EnumerateArray().Single(p=>p.GetProperty("path").GetString()==path);
   var bytes=File.ReadAllBytes(Path.Combine(root,copied.GetProperty("folder").GetString()!,"package.zen"));
   using var source=new FByteArchive(path,bytes,provider.Versions);var zen=new FZenPackageSummary(source);var export=pkg.ExportMap[idx];
   var ar=new FAssetArchive(source,pkg);ar.Position=(long)zen.HeaderSize+(long)export.CookedSerialOffset;
   var header=new FUnversionedHeader(ar);var structure=new SerializedStruct(pkg.Mappings,(UStruct)obj.Class!.Object!.Value);
   using var iterator=new FIterator(header);
   do
   {
    var (slot,nonzero)=iterator.Current;var position=ar.Position;var found=structure.TryGetValue(slot,out var info);
    try
    {
     if(!found&&nonzero)throw new Exception("Unknown nonzero property");
     if(found){var tag=new FPropertyTag(ar,info,nonzero?ReadType.NORMAL:ReadType.ZERO);trace.Add(new{Slot=slot,Nonzero=nonzero,Start=position,End=ar.Position,Name=info.Name,Type=info.MappingType.Type,Prefix=Convert.ToHexString(bytes.AsSpan((int)position,(int)Math.Min(20,bytes.Length-position)))});}
    }
    catch(Exception e){trace.Add(new{Slot=slot,Nonzero=nonzero,Start=position,End=ar.Position,Name=info?.Name,Error=e.GetBaseException().Message});break;}
   }while(iterator.MoveNext());
  }
  rows.Add(new{Path=path,ExportIndex=idx,Name=name,Layout=layout,IsDefault=isDefault,DefaultSupported=isDefault&&supported,PublishedForUse=supported,MetadataFile=file,ExportErrors=exportErrors,PropertyNames=obj.Properties.Select(p=>p.Name.Text).ToArray(),Trace=trace});
 }
}
File.WriteAllText(Path.Combine(output,"layout-evidence.json"),JsonSerializer.Serialize(new{OfflineCopiedBlocksOnly=true,UnmodifiedMappingOnly=true,PartialDefaultsWithheld=true,Rows=rows,Logs=log.Rows,Counts=log.Counts,Requested=provider.Requested.Order().ToArray()},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(new{Rows=rows.Count,Counts=log.Counts}));return 0;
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


