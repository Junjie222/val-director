// Optional, explicit-reference diagnostic. It does not read mesh render data, follow
// streaming levels, export assets, or build a package closure. CUE4Parse's normal
// reference resolution can still lazily load imported package headers; selectors
// bound the explicit levels/components, not the total dependency-header count.
using System.Runtime.CompilerServices;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.IO.Objects;

static partial class Census
{
 sealed record BindingOwnerSelector(string Level,string Owner,string Component,string Role,string ObservedMeshPackage);
 sealed record BindingOwnerProbeSpec(string File,string Sha256,string SourceCensus,string SourceCensusSha256,string Map,BindingOwnerSelector[] Selectors,Dictionary<string,string> SourceTocPins);

 static BindingOwnerProbeSpec? ReadBindingOwnerProbe(string[] args,string map,string output)
 {
  var flag=Array.IndexOf(args,"--binding-owner-probe");if(flag<0)return null;
  if(flag+1>=args.Length||args.Count(x=>x=="--binding-owner-probe")!=1)throw new InvalidDataException("One explicit probe request is required.");
  string? root=null;for(var folder=new DirectoryInfo(Program.Bundle);folder is not null;folder=folder.Parent)if(File.Exists(Path.Combine(folder.FullName,"AGENTS.md"))&&Directory.Exists(Path.Combine(folder.FullName,".local"))){root=folder.FullName;break;}
  if(root is null||!IsUnder(output,root))throw new InvalidDataException("Probe output must stay in the current repository.");
  var file=Path.GetFullPath(args[flag+1]);if(!IsUnder(file,root)||new FileInfo(file).Length>65536)throw new InvalidDataException("Probe request must be a small repository-local file.");
  using var request=JsonDocument.Parse(File.ReadAllText(file));var doc=request.RootElement;
  if(doc.GetProperty("schema").GetString()!="mapkit-binding-owner-probe/1"||doc.GetProperty("map").GetString()!=map)throw new InvalidDataException("Probe schema/map does not match the requested map.");
  var source=doc.GetProperty("source_census");var sourceFile=Path.GetFullPath(source.GetProperty("file").GetString()??"");var sourceSha=source.GetProperty("sha256").GetString()??"";
  if(!IsUnder(sourceFile,root)||new FileInfo(sourceFile).Length>64*1024*1024||Sha(sourceFile)!=sourceSha)throw new InvalidDataException("Source census identity changed or escaped the repository.");
  var selectors=doc.GetProperty("selectors").EnumerateArray().Select(row=>new BindingOwnerSelector(row.GetProperty("level").GetString()??"",row.GetProperty("owner").GetString()??"",row.GetProperty("component").GetString()??"",row.GetProperty("role").GetString()??"",row.GetProperty("observed_mesh_package").GetString()??"")).ToArray();
  if(selectors.Length is <1 or >8||selectors.Select(x=>x.Level).Distinct(StringComparer.Ordinal).Count()>2||selectors.Select(x=>(x.Level,x.Owner,x.Component)).Distinct().Count()!=selectors.Length)throw new InvalidDataException("Probe permits at most eight unique selectors in two exact levels.");
  foreach(var row in selectors)if(!System.Text.RegularExpressions.Regex.IsMatch(row.Level,@"^ShooterGame/Content/Maps/[A-Za-z0-9_/]+\.umap$")||new[]{row.Owner,row.Component}.Any(x=>x.Length is <1 or >128||x.IndexOfAny(['*','?','/', '\\',':','\0'])>=0))throw new InvalidDataException("Probe selectors must be exact native level/owner/component names.");
  using var census=JsonDocument.Parse(File.ReadAllText(sourceFile));var native=census.RootElement;
  if(native.GetProperty("Schema").GetString()!="mapkit-census/1"||native.GetProperty("Map").GetString()!=map)throw new InvalidDataException("Source census map/schema mismatch.");
  foreach(var selector in selectors)
  {
   var matches=native.GetProperty("Components").EnumerateArray().Where(c=>c.GetProperty("Level").GetString()==selector.Level&&c.TryGetProperty("Owner",out var owner)&&owner.GetString()==selector.Owner&&c.GetProperty("Component").GetString()==selector.Component).ToArray();
   if(matches.Length!=1||matches[0].GetProperty("Mesh").GetString()!=selector.ObservedMeshPackage)throw new InvalidDataException("Selector/observed reference is not uniquely proved by the pinned source census.");
   var level=native.GetProperty("Levels").EnumerateArray().Single(x=>x.GetProperty("Package").GetString()==selector.Level);
   if(level.GetProperty("Exports").GetInt32()>20000)throw new InvalidDataException("Selected level exceeds the probe export-count budget.");
  }
  var tocs=native.GetProperty("Archives").GetProperty("Containers").EnumerateArray().ToDictionary(x=>x.GetProperty("Name").GetString()!,x=>x.GetProperty("TocSha256").GetString()!,StringComparer.Ordinal);
  return new(file,Sha(file),sourceFile,sourceSha,map,selectors,tocs);
 }

 static string? EnclosingPackageStoreCandidate(FPackageIndex? index,IPackage context,FPackageId[] imports)
 {
  if(index is null||index.IsNull||context is not IoPackage io||!index.IsImport)return null;
  var slot=-index.Index-1;if(slot<0||slot>=io.ImportMap.Length)return null;
  var obj=io.ImportMap[slot];if(!obj.IsPackageImport)return null;var reference=obj.AsPackageImportRef;
  return reference.ImportedPackageIndex<imports.Length&&Provider.FilesById.TryGetValue(imports[reference.ImportedPackageIndex],out var file)?file.Path:null;
 }

 static object? ImportSlot(FPackageIndex? index,IPackage? context)
 {
  if(index is null||index.IsNull||!index.IsImport||context is not IoPackage io)return null;
  var slot=-index.Index-1;if(slot<0||slot>=io.ImportMap.Length)return new{Slot=slot,ImportCount=io.ImportMap.Length,InRange=false};
  var entry=io.ImportMap[slot];return new{Slot=slot,ImportCount=io.ImportMap.Length,InRange=true,PackageImport=entry.IsPackageImport,ImportedPackageIndex=entry.IsPackageImport?(long?)entry.AsPackageImportRef.ImportedPackageIndex:null};
 }

 static object DescribeReference(FPackageIndex? index,IPackage level,FPackageId[] imports)
 {
  string? path=null,target=null,resolutionError=null,current=null,currentKind=null;
  try{current=Binding(index,level,imports);currentKind=LastBindingKind;}catch(Exception e){resolutionError=e.GetBaseException().Message;}
  try{var resolved=index?.ResolvedObject;path=resolved?.GetPathName();target=resolved?.Package.Name;}catch(Exception e){resolutionError=e.GetBaseException().Message;}
  return new{Index=index?.Index,IsNull=index is null||index.IsNull,IsImport=index?.IsImport,IsExport=index?.IsExport,
   ReferenceOwner=index?.Owner?.Name,ReferenceOwnerType=index?.Owner?.GetType().FullName,ReferenceOwnerIdentity=index?.Owner is { } owner?RuntimeHelpers.GetHashCode(owner):(int?)null,
   EnclosingLevel=level.Name,EnclosingIdentity=RuntimeHelpers.GetHashCode(level),ReferenceOwnerIsEnclosing=ReferenceEquals(index?.Owner,level),
   ReferenceOwnerImportSlot=ImportSlot(index,index?.Owner),EnclosingImportSlot=ImportSlot(index,level),
   EnclosingPackageStoreCandidate=EnclosingPackageStoreCandidate(index,level,imports),CurrentBinding=current,CurrentBindingKind=currentKind,
   ResolvedObjectPath=path,ResolvedObjectPackage=target,ResolvedPackagePath=path is null?null:PackageOf(path,".uasset"),ResolutionError=resolutionError};
 }

 static object[] TemplateReferenceChain(UStaticMeshComponent component,IPackage level,FPackageId[] imports)
 {
  var rows=new List<object>();var seen=new HashSet<UStaticMeshComponent>(ReferenceEqualityComparer.Instance);UStaticMeshComponent? current=component;
  while(current is not null)
  {
   if(rows.Count>=12)throw new InvalidDataException("Template-reference depth budget exceeded.");
   if(!seen.Add(current))throw new InvalidDataException("Template-reference cycle detected.");
   var direct=current.GetOrDefault<FPackageIndex?>("StaticMesh");
   rows.Add(new{Depth=rows.Count,Component=current.Name,Package=(Member(current,"Owner") as IPackage)?.Name,HasDirectStaticMeshProperty=current.Properties.Any(p=>p.Name.Text=="StaticMesh"),DirectReference=DescribeReference(direct,level,imports),TemplatePath=current.Template?.GetPathName()});
   if(direct is {IsNull:false}||current.Template is null)break;
   current=current.Template.Load<UStaticMeshComponent>();
  }
  return rows.ToArray();
 }

 static void RunBindingOwnerProbe(BindingOwnerProbeSpec spec,List<object> rows,List<object> errors)
 {
  foreach(var group in spec.Selectors.GroupBy(x=>x.Level,StringComparer.Ordinal))
  {
   if(ValorantRunning())throw new RefusedException("A VALORANT process started during the binding probe.");
   if(!Provider.TryGetGameFile(group.Key,out var file)||file is not FIoStoreEntry io)throw new InvalidDataException("Selected source level is not in the mounted containers.");
   var imports=Imports(io);var package=Provider.LoadPackage(file);var selected=group.ToArray();var matches=new int[selected.Length];
   foreach(var obj in package.GetExports().Take(20001))
   {
    if(obj is not UStaticMeshComponent component)continue;
    for(var i=0;i<selected.Length;i++)
    {
     var selector=selected[i];if(component.Name!=selector.Component||component.Outer?.Name.Text!=selector.Owner)continue;matches[i]++;
     try
     {
      // Native GetStaticMesh has its own template lookup; the following custom chain
      // budget describes inspection only. The external process deadline bounds both.
      var mesh=component.GetStaticMesh();var currentBinding=Binding(mesh,package,imports);
      rows.Add(new{selector.Level,selector.Owner,selector.Component,selector.Role,selector.ObservedMeshPackage,
       CurrentBindingMatchesSourceObservation=currentBinding==selector.ObservedMeshPackage,EnclosingCandidateMatchesSourceObservation=EnclosingPackageStoreCandidate(mesh,package,imports)==selector.ObservedMeshPackage,
       SelectedReference=DescribeReference(mesh,package,imports),TemplateChain=TemplateReferenceChain(component,package,imports)});
     }
     catch(Exception e){errors.Add(new{selector.Level,selector.Owner,selector.Component,Error=e.GetBaseException().Message});}
    }
   }
   for(var i=0;i<selected.Length;i++)if(matches[i]!=1)errors.Add(new{selected[i].Level,selected[i].Owner,selected[i].Component,Error=$"Expected exactly one native component; found {matches[i]}"});
   Console.WriteLine($"binding owner probe: {group.Key}; selectors {selected.Length}");
  }
 }

 static void WriteBindingOwnerProbe(string output,BindingOwnerProbeSpec spec,List<object> rows,List<object> errors,List<Dictionary<string,object?>> containers,int mounted,int indexed,string? refused,string? fatal,DateTime started,double seconds,int exit)
 {
  var sourceTocsMatch=containers.Count==spec.SourceTocPins.Count&&containers.All(c=>c.TryGetValue("Name",out var name)&&name is string n&&spec.SourceTocPins.TryGetValue(n,out var hash)&&c.TryGetValue("TocSha256",out var actual)&&Equals(actual,hash));
  var document=new{Schema="mapkit-binding-owner-probe-result/1",Map=spec.Map,Request=spec.File,RequestSha256=spec.Sha256,SourceCensus=spec.SourceCensus,SourceCensusSha256=spec.SourceCensusSha256,
   Tool=new{Dll=System.Reflection.Assembly.GetExecutingAssembly().Location,DllSha256=Sha(System.Reflection.Assembly.GetExecutingAssembly().Location)},
   Counts=new{SelectedLevels=spec.Selectors.Select(x=>x.Level).Distinct().Count(),Selectors=spec.Selectors.Length,Rows=rows.Count,Errors=errors.Count},Rows=rows,Errors=errors,
   Archives=new{Containers=containers,MountedContainers=mounted,IndexedPaths=indexed,SourceCensusTocPinsMatch=sourceTocsMatch,Refused=refused,Fatal=fatal},
   Safety=new{GameProcessAbsentAtStart=true,GameProcessAbsentAtEnd=!ValorantRunning(),KeysUsed=0,OriginalsOpenedReadOnly=true,NetworkCalls="none in code; IoStore on-demand disabled",MeshGeometryInspected=false,MeshRenderDataRequested=false,GeometryExported=false,TexturesDecoded=false,ClosureWalked=false,ImportedPackageHeadersMayLoad=true},
   StartedUtc=started,FinishedUtc=DateTime.UtcNow,Seconds=Math.Round(seconds,3),ExitCode=exit};
  using var stream=new FileStream(Path.Combine(output,"binding-owner-probe.json"),FileMode.CreateNew,FileAccess.Write);
  JsonSerializer.Serialize(stream,document,new JsonSerializerOptions{WriteIndented=true});
 }
}
