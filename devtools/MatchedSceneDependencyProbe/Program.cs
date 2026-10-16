using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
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
using var provider=new CopiedProvider(empty,allowed);provider.MappingsContainer=new FileUsmapTypeMappingsProvider(mapping);provider.OnDemandOptions=null;provider.CustomEncryption=null;provider.UseLazyPackageSerialization=false;provider.Initialize();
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
var roots=allowed.Where(x=>x.EndsWith("GN_Compact_S0_Skelmesh.uasset")||x.EndsWith("FP_AggroBot_S0_Skelmesh.uasset")||x.EndsWith(".umap")).Order().ToArray();
if(mode=="metadata")roots=JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[];
var storeTables=new Dictionary<FIoContainerHeader,Dictionary<FPackageId,FPackageId[]>>();
FPackageId[] Imports(FIoStoreEntry file)
{
 var h=file.IoStoreReader.ContainerHeader??throw new Exception("Missing copied container header");
 if(!storeTables.TryGetValue(h,out var table)){table=new();for(var i=0;i<h.PackageIds.Length;i++)table[h.PackageIds[i]]=h.StoreEntries[i].ImportedPackages;storeTables[h]=table;}
 return table.GetValueOrDefault(file.ChunkId.AsPackageId())??[];
}
string? Binding(FPackageIndex index,IoPackage pkg,FPackageId[] imports)
{
 if(!index.IsImport||-index.Index-1>=pkg.ImportMap.Length)return null;
 var obj=pkg.ImportMap[-index.Index-1];if(!obj.IsPackageImport)return null;var r=obj.AsPackageImportRef;
 return r.ImportedPackageIndex<imports.Length&&provider.FilesById.TryGetValue(imports[r.ImportedPackageIndex],out var file)?file.Path:null;
}
var graph=new List<object>();var components=new List<object>();var exports=new List<object>();
var metadataRecords=new List<object>();
var streamingLevels=new List<object>();
JsonDocument? selection=args.Length>6?JsonDocument.Parse(File.ReadAllText(args[6])):null;
// Dependency edges are package-store metadata. They do not require asset payload reads.
var todo=new Queue<FPackageId>(roots.Select(p=>((FIoStoreEntry)provider[p]).ChunkId.AsPackageId()));var visited=new HashSet<FPackageId>();
while(todo.Count>0&&visited.Count<5000)
{
 var id=todo.Dequeue();if(!visited.Add(id)||!provider.FilesById.TryGetValue(id,out var file)||file is not FIoStoreEntry io||!io.IsPackageData)continue;
 var dependencies=Imports(io);graph.Add(new{Path=io.Path,Id=id.id.ToString("x16"),Bytes=io.Size,Dependencies=dependencies.Select(dep=>provider.FilesById.TryGetValue(dep,out var f)?f.Path:"unresolved-id:"+dep.id.ToString("x16")).ToArray()});foreach(var dep in dependencies)todo.Enqueue(dep);
}
if(mode=="inspect")
foreach(var path in roots.Where(x=>x.EndsWith(".umap")))
{
 var file=(FIoStoreEntry)provider[path];var imports=Imports(file);var pkg=(IoPackage)provider.LoadPackage(file);
 foreach(var obj in ((IPackage)pkg).GetExports())
 {
  if(obj is ULevelStreaming streaming)
  {
   var t=streaming.GetOrDefault("LevelTransform",FTransform.Identity);streamingLevels.Add(new{Owner=streaming.Name,WorldAsset=streaming.WorldAsset?.ToString(),ExplicitLevelTransform=streaming.Properties.Any(p=>p.Name.Text=="LevelTransform"),TranslationUECm=new[]{t.Translation.X,t.Translation.Y,t.Translation.Z},RotationUEQuat=new[]{t.Rotation.X,t.Rotation.Y,t.Rotation.Z,t.Rotation.W},Scale3D=new[]{t.Scale3D.X,t.Scale3D.Y,t.Scale3D.Z}});
  }
  if(obj is not UStaticMeshComponent c)continue;
  try
  {
   var transform=c.GetAbsoluteTransform();var v=transform.Translation;var q=transform.Rotation;var s=transform.Scale3D;var mesh=c.GetStaticMesh();var distance=Math.Sqrt(Math.Pow(v.X-5952.99,2)+Math.Pow(v.Y+4152.73,2));
   var overrides=c.GetOrDefault("OverrideMaterials",Array.Empty<FPackageIndex>()).Select(index=>Binding(index,pkg,imports)).ToArray();
   var basis=new[]{new FVector(0,0,0),new FVector(100,0,0),new FVector(0,100,0),new FVector(0,0,100)}.Select(point=>{var p=transform.TransformPosition(point);return new[]{p.X,p.Y,p.Z};}).ToArray();
   components.Add(new{MapPackage=path,Component=c.Name,ComponentType=c.GetType().Name,Owner=c.Outer?.Name.ToString(),MeshPackage=Binding(mesh,pkg,imports),MeshIndex=mesh.Index,OverrideMaterialPackages=overrides,TranslationUECm=new[]{v.X,v.Y,v.Z},RotationUEQuat=new[]{q.X,q.Y,q.Z,q.W},Scale3D=new[]{s.X,s.Y,s.Z},WorldBasisPointsUECm=basis,HorizontalDistanceCm=distance});
  }
  catch(Exception e){components.Add(new{MapPackage=path,Component=c.Name,Error=e.GetBaseException().Message});}
 }
}
if(mode=="export")
{
 var targets=JsonSerializer.Deserialize<string[]>(File.ReadAllText(args[5]))??[];if(targets.Length>16)throw new Exception("Scoped target budget");
 foreach(var path in targets)
 {
  try
  {
   var pkg=provider.LoadPackage(path);var objs=pkg.GetExports().Where(x=>x is USkeletalMesh||x is UStaticMesh).ToArray();var records=new List<object>();
   foreach(var obj in objs)
   {
    var slotBindings=new List<object>();
    if(obj is UStaticMesh staticMesh&&selection is not null)
    {
     var matches=selection.RootElement.GetProperty("components").EnumerateArray().Where(c=>c.GetProperty("MeshPackage").GetString()==path).ToArray();
     if(matches.Length!=1)throw new Exception("One explicit component instance required per scene target");
     var selected=matches[0];var mapPackage=(IoPackage)provider.LoadPackage(selected.GetProperty("MapPackage").GetString()!);var ownerName=selected.GetProperty("Owner").GetString();var componentName=selected.GetProperty("Component").GetString();UStaticMeshComponent? component=null;
     for(var i=0;i<mapPackage.ExportMap.Length;i++)
     {
      var entry=mapPackage.ExportMap[i];if(mapPackage.CreateFNameFromMappedName(entry.ObjectName).Text!=componentName||!entry.OuterIndex.IsExport)continue;
      var outer=mapPackage.ExportMap[(int)entry.OuterIndex.AsExport];if(mapPackage.CreateFNameFromMappedName(outer.ObjectName).Text!=ownerName)continue;
      component=mapPackage.ExportsLazy[i].Value as UStaticMeshComponent;break;
     }
     if(component is null)throw new Exception("Recorded component not found in copied map");
     var overrideMaterials=component.GetOrDefault("OverrideMaterials",Array.Empty<FPackageIndex>());var expected=selected.GetProperty("OverrideMaterialPackages").EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.Null?null:x.GetString()).ToArray();
     if(overrideMaterials.Length!=expected.Length)throw new Exception("Component material slot mismatch");
     var meshMetadata=Newtonsoft.Json.Linq.JObject.FromObject(staticMesh);
     var usedSlots=meshMetadata.SelectTokens("RenderData.LODs[*].Sections[*].MaterialIndex").Select(t=>(int)t).Distinct().ToArray();
     if(usedSlots.Length==0||usedSlots.Any(i=>i<0||i>=staticMesh.Materials.Length))throw new Exception("Mesh section material index outside physical slots");
     var imports=Imports((FIoStoreEntry)provider[selected.GetProperty("MapPackage").GetString()!]);
     for(var i=0;i<overrideMaterials.Length;i++)
     {
      var index=overrideMaterials[i];var bound=Binding(index,mapPackage,imports);if(bound!=expected[i])throw new Exception("Recorded material binding mismatch");
      if(i>=staticMesh.Materials.Length)
      {
       if(usedSlots.Contains(i))throw new Exception("Extra override is used by mesh section");
       slotBindings.Add(new{Slot=i,MaterialPackage=bound,ResolvedName="UNUSED_OVERRIDE_NO_PHYSICAL_SLOT"});continue;
      }
      if(index.IsNull)continue;staticMesh.Materials[i]=index;staticMesh.StaticMaterials[i].MaterialInterface=index;staticMesh.StaticMaterials[i].MaterialSlotName=index.Name;
      slotBindings.Add(new{Slot=i,MaterialPackage=bound,ResolvedName=index.Name});
     }
    }
    var session=new ExportSession(){MaxDegreeOfParallelism=1};session.Add(obj);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var result=await session.RunAsync(output,new ExportOptions(meshFormat:EMeshFormat.Gltf2,exportHdrTexturesAsHdr:false,exportMaterials:true,exportMorphTargets:false),ct:timeout.Token);
    records.Add(new{Name=obj.Name,Type=obj.GetType().FullName,MaterialSlotBindings=slotBindings,Results=result.Select(r=>new{r.Success,r.DiskFilePaths,Error=r.Error?.GetBaseException().Message}).ToArray()});
   }
   exports.Add(new{Path=path,Objects=records});Console.WriteLine($"Exported candidate {path}");
  }
  catch(Exception e){exports.Add(new{Path=path,Error=e.GetBaseException().Message});Console.WriteLine($"Failed {path}: {e.GetBaseException().Message}");}
 }
}
if(mode=="metadata")
foreach(var path in roots)
{
 try
 {
  var pkg=provider.LoadPackage(path);var records=new List<object>();
  foreach(var obj in pkg.GetExports())
  {
   var json=Newtonsoft.Json.JsonConvert.SerializeObject(obj,Newtonsoft.Json.Formatting.Indented);if(json.Length>8*1024*1024)throw new Exception("Metadata JSON budget");
   var leaf=Path.GetFileNameWithoutExtension(path)+"-"+obj.Name;var target=Path.Combine(output,leaf+".json");File.WriteAllText(target,json);
   object? animation=null;
   if(obj is UAnimSequence sequence)
   {
    try
    {
     var skeleton=sequence.Skeleton.Load<USkeleton>();if(skeleton is null)throw new Exception("Animation skeleton copy missing");
     var converted=AnimConverter.ConvertAnims(skeleton,sequence).Sequences.Single();if(converted.NumFrames<=0||converted.Tracks.Count!=skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length)throw new Exception("Animation frames/tracks are empty or incomplete");var samples=new List<object>();
     for(var i=0;i<converted.Tracks.Count;i++)
     {
      var transform=skeleton.ReferenceSkeleton.FinalRefBonePose[i];var q=transform.Rotation;var v=transform.Translation;var s=transform.Scale3D;
      converted.Tracks[i].GetBoneTransform(0,converted.NumFrames,ref q,ref v,ref s);
      samples.Add(new{Index=i,Name=skeleton.ReferenceSkeleton.FinalRefBoneInfo[i].Name.Text,RotationUEQuat=new[]{q.X,q.Y,q.Z,q.W},TranslationUECm=new[]{v.X,v.Y,v.Z},Scale3D=new[]{s.X,s.Y,s.Z},ParentIndex=skeleton.ReferenceSkeleton.FinalRefBoneInfo[i].ParentIndex});
     }
     var pose=new{Name=sequence.Name,Frames=converted.NumFrames,FPS=converted.FramesPerSecond,IsAdditive=converted.IsAdditive,SampleFrame=0,Tracks=samples};File.WriteAllText(Path.Combine(output,leaf+"-pose.json"),JsonSerializer.Serialize(pose,new JsonSerializerOptions{WriteIndented=true}));animation=new{Passed=true,converted.NumFrames,converted.FramesPerSecond,converted.IsAdditive,Tracks=converted.Tracks.Count};
    }
    catch(Exception e){animation=new{Passed=false,Error=e.GetBaseException().Message};}
   }
   var parentPackage=obj is UStruct structure&&pkg is IoPackage ioPackage?Binding(structure.SuperStruct,ioPackage,Imports((FIoStoreEntry)provider[path])):null;
   records.Add(new{Type=obj.GetType().FullName,Name=obj.Name,SuperclassPackage=parentPackage,PropertyNames=obj.Properties.Select(p=>p.Name.Text).ToArray(),MetadataFile=target,Animation=animation});
  }
  metadataRecords.Add(new{Path=path,Objects=records});Console.WriteLine($"Inspected {path}: {records.Count} exports");
 }
 catch(Exception e){metadataRecords.Add(new{Path=path,Error=e.GetBaseException().Message});Console.WriteLine($"Metadata failed {path}: {e.GetBaseException().Message}");}
}
File.WriteAllText(Path.Combine(output,"dependency-probe.json"),JsonSerializer.Serialize(new{Mode=mode,OfflineCopiedBlocksOnly=true,IndexPaths=provider.Files.Count,CopiedPackagePaths=allowed.Count,Graph=graph,Components=components,StreamingLevels=streamingLevels,Exports=exports,MetadataRecords=metadataRecords,RequestedDependencies=provider.Requested.Order().ToArray(),Logs=log.Rows,Counts=log.Counts},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"Complete: {components.Count} component records, {provider.Requested.Count} dependency requests");return 0;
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
