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


if(mode!="audit"&&mode!="candidate"&&mode!="observed-overlay")throw new Exception("Only read-only native layout audit is supported");
if(mode=="candidate"||mode=="observed-overlay")
{
 var mappingHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(mapping))).ToLowerInvariant();
 if(mappingHash!="2c30a0582e7e014745c56064f30d9e8a1929d7c56a0b7802198bae3e7289f5e1")throw new InvalidDataException("Diagnostic overlay requires the exact tested mapping input");
 var selected=JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[];
 var allowedHashes=new HashSet<string>(JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(output)!,"unmodified/native-layout-audit.json"))).RootElement.GetProperty("Records").EnumerateArray().Select(r=>r.GetProperty("PackageSha256").GetString()!));
 foreach(var path in selected){var input=manifest.RootElement.GetProperty("packages").EnumerateArray().Single(p=>p.GetProperty("path").GetString()==path);if(!allowedHashes.Contains(input.GetProperty("sha256").GetString()!))throw new Exception("Candidate scope excludes unknown package");}
 var native=provider.MappingsContainer!.MappingsForGame!.Types["ShooterCharacter"];
 if(mode=="candidate"){
  native.Properties=native.Properties.Where(p=>p.Key!=54&&p.Key!=55).ToDictionary(p=>p.Key<54?p.Key+1:p.Key-1,p=>p.Value);native.PropertyCount--;
 }else{
  native.Properties=native.Properties.ToDictionary(p=>p.Key<54?p.Key+1:p.Key+2,p=>p.Value);
  native.Properties[55]=new PropertyInfo(0,"UNRESOLVED_NATIVE_55_ComponentReference",new PropertyType("ObjectProperty"),1);native.PropertyCount+=2;
 }
}
var records=new List<object>();
foreach(var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[])
{
 var pkg=(IoPackage)provider.LoadPackage(path);var name=Path.GetFileNameWithoutExtension(path);var cls=(UStruct)pkg.ExportsLazy[pkg.GetExportIndex(name+"_C")].Value;
 var schema=new SerializedStruct(pkg.Mappings,cls);var cursor=(Struct)schema;var nativeOffset=0;
 while(cursor is SerializedStruct){nativeOffset+=cursor.PropertyCount;cursor=cursor.Super.Value??throw new Exception("Missing native superclass");}
 var exportIndex=pkg.GetExportIndex("Default__"+name+"_C");var export=pkg.ExportMap[exportIndex];
 var input=manifest.RootElement.GetProperty("packages").EnumerateArray().Single(p=>p.GetProperty("path").GetString()==path);
 var bytes=File.ReadAllBytes(Path.Combine(root,input.GetProperty("folder").GetString()!,"package.zen"));
 var actualHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
 if(actualHash!=input.GetProperty("sha256").GetString())throw new InvalidDataException("Copied package hash does not match its recorded original input");
 using var source=new FByteArchive(path,bytes,provider.Versions);var zen=new FZenPackageSummary(source);
 var ar=new FAssetArchive(source,pkg);var start=(long)zen.HeaderSize+(long)export.CookedSerialOffset;ar.Position=start;
 var header=new FUnversionedHeader(ar);var payloadStart=ar.Position;var activeSlots=new List<object>();var slots=new List<(int Slot,bool Nonzero)>();
 using(var iterator=new FIterator(header))do{var(s,n)=iterator.Current;slots.Add((s,n));activeSlots.Add(new{Slot=s,Nonzero=n});}while(iterator.MoveNext());
 var traces=new List<object>();var invalidReferences=new List<object>();
 foreach(var(slot,nonzero)in slots)
 {
  var position=ar.Position;var found=schema.TryGetValue(slot,out var info);
  try
  {
   if(!found&&nonzero)throw new Exception("Unknown nonzero schema slot");if(!found)continue;
   var tag=new FPropertyTag(ar,info,nonzero?ReadType.NORMAL:ReadType.ZERO);object? reference=null;object? scalar=null;
   if(tag.Tag?.GenericValue is FPackageIndex index)
   {
    var inBounds=index.IsNull||(index.IsExport&&index.Index<=pkg.ExportMapLength)||(index.IsImport&&-1L-index.Index<pkg.ImportMapLength);
    var target=inBounds?pkg.ResolvePackageIndex(index):null;
    reference=new{Index=index.Index,InBounds=inBounds,Target=target?.Name.Text,DeclaredClass=target?.Class?.Name.Text};
    if(!inBounds)invalidReferences.Add(new{Slot=slot,NativeSlot=slot-nativeOffset,Start=position,Name=info.Name,Index=index.Index,Prefix=Convert.ToHexString(bytes.AsSpan((int)position,4))});
   }
   else if(tag.Tag?.GenericValue is float||tag.Tag?.GenericValue is double||tag.Tag?.GenericValue is bool||tag.Tag?.GenericValue is byte)scalar=tag.Tag.GenericValue;
   traces.Add(new{Slot=slot,NativeSlot=slot-nativeOffset,Nonzero=nonzero,Start=position,End=ar.Position,Name=info.Name,Type=info.MappingType.Type,Struct=info.MappingType.StructType,Reference=reference,Scalar=scalar,Prefix=Convert.ToHexString(bytes.AsSpan((int)position,(int)Math.Min(24,bytes.Length-position)))});
  }
  catch(Exception e){traces.Add(new{Slot=slot,NativeSlot=slot-nativeOffset,Nonzero=nonzero,Start=position,End=ar.Position,Name=info?.Name,Type=info?.MappingType.Type,Error=e.GetBaseException().Message,Prefix=Convert.ToHexString(bytes.AsSpan((int)position,(int)Math.Min(24,bytes.Length-position)))});break;}
 }
 if(mode!="audit"&&slots.Any(s=>s.Slot>=nativeOffset&&s.Slot<nativeOffset+22))throw new Exception("Early native prefix is unresolved; diagnostic overlay must not guess serialized early fields");
 records.Add(new{Path=path,PackageSha256=input.GetProperty("sha256").GetString(),ExportName="Default__"+name+"_C",ExportIndex=exportIndex,ExportStart=start,ExportEnd=start+(long)export.CookedSerialSize,HeaderStart=start,HeaderEnd=payloadStart,HeaderHex=Convert.ToHexString(bytes.AsSpan((int)start,(int)(payloadStart-start))),Fragments=header.Fragments.Select(f=>new{f.SkipNum,f.ValueNum,f.HasAnyZeroes,f.IsLast}),ActiveSlots=activeSlots,NativeSchema=cursor.Name,NativeOffset=nativeOffset,NativePropertyCount=cursor.PropertyCount,TotalPropertyCount=schema.CountProperties(true),MaxSerializedSlot=slots.Max(s=>s.Slot),ExportCount=pkg.ExportMapLength,ImportCount=pkg.ImportMapLength,InvalidReferences=invalidReferences,Trace=traces});
}
File.WriteAllText(Path.Combine(output,"native-layout-audit.json"),JsonSerializer.Serialize(new{ReadOnlyCopiedBlocks=true,MappingUnmodified=mode=="audit",MappingFileUnmodified=true,CandidateNativeLayout=mode=="candidate",ObservedPartialOverlay=mode=="observed-overlay",NativeSchemaComplete=false,DefaultsPublished=false,Records=records,Logs=log.Rows,Counts=log.Counts},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine(JsonSerializer.Serialize(new{Packages=records.Count,Counts=log.Counts}));return 0;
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




