using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

namespace ValorantMvm;

internal sealed partial class NativeVfx
{
 readonly PinnedAssets? pinnedAssets;

 // Path consumers must open the asset through the same bundle instance that supplied it.
 internal Stream OpenTexture(string path)=>pinnedAssets is { } pins?pins.OpenTexture(path):File.OpenRead(path);
 string TextureFile(string relative)=>pinnedAssets is { } pins?pins.TexturePath(relative):Path.Combine(FolderOf(relative),relative);
 string LookFile(string relative)=>pinnedAssets is { } pins?pins.LookPath(relative):Path.Combine(FolderOf(relative),relative);
 string LegacyAssetPath(string relative,string kind)
 {
  var folder=FolderOf(relative);var path=Path.GetFullPath(Path.Combine(folder,relative));
  if(!path.StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!InSetFolder(path))
   throw new InvalidDataException("Native VFX "+kind+" escaped its directory.");
  return path;
 }
 // The source folder that has this file. An agent's file may point at a folder the whole set shares ("../textures/<sha>.png").
 readonly Dictionary<string,string> assetFolders=new(StringComparer.Ordinal);
 string FolderOf(string relative)
 {
  if(folders.Length<2)return folders.Length==1?folders[0]:directory;
  lock(assetFolders)
  {
   if(assetFolders.TryGetValue(relative,out var known))return known;
   return assetFolders[relative]=folders.FirstOrDefault(f=>File.Exists(Path.Combine(f,relative)))??folders[0];
  }
 }
 bool InSetFolder(string path)=>folders.Length>0&&path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

 internal static object ValidateRecordedAssets(string directory,string manifestSha256,string replayBuild)
 {
  var bundle=LoadRecordedAssets(directory,manifestSha256,replayBuild,out var files);
  return new{Status="passed",ReplayBuild=replayBuild,ManifestSha256=manifestSha256.ToLowerInvariant(),
   Files=files,Actors=bundle.ActorCount,Systems=bundle.SystemCount,Emitters=bundle.EmitterCount,
   Meshes=bundle.MeshCount,Materials=bundle.MaterialPaths.Count};
 }

 internal static NativeVfx LoadRecordedAssets(string directory,string manifestSha256,string replayBuild,out int files)
 {
  var pins=new PinnedAssets(directory,manifestSha256,replayBuild);
  var bundle=new NativeVfx(directory,pins);
  if(bundle.RecordedEffectsSha256 is not null)
   throw new InvalidDataException("Recorded VFX assets must use the active replay's timeline.");
  files=pins.VerifyRecordedFiles(bundle);
  return bundle;
 }

 sealed class PinnedAssets
 {
  const int MaxRecordedBytes=256<<20;
  internal string Root{get;}
  readonly Dictionary<string,string> files=new(StringComparer.OrdinalIgnoreCase);
  readonly Dictionary<string,long>? recordedFileLengths;

  internal PinnedAssets(string root,string manifestSha256):this(root,manifestSha256,null){}
  internal PinnedAssets(string root,string manifestSha256,string? replayBuild)
  {
   if(!ReplayPreparationPaths.IsSha(manifestSha256))throw new InvalidDataException("Native VFX manifest SHA-256 is malformed.");
   Root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
   using var stream=OpenVerified(Path.Combine(Root,"manifest.json"),manifestSha256,4<<20);
   using var json=JsonDocument.Parse(stream,new(){MaxDepth=48});
   var manifest=json.RootElement;
   if(manifest.ValueKind!=JsonValueKind.Object||!UniqueProperties(manifest)||
      !manifest.TryGetProperty("files",out var listed)||listed.ValueKind!=JsonValueKind.Array||listed.GetArrayLength() is <1 or >8192)
    throw new InvalidDataException("Native VFX manifest files are invalid.");
   foreach(var item in listed.EnumerateArray())
   {
    if(item.ValueKind!=JsonValueKind.Object||!UniqueProperties(item)||Text(item,"file") is not { } relative||
       Text(item,"sha256") is not { } sha||!ReplayPreparationPaths.IsSha(sha)||!files.TryAdd(Relative(relative),sha))
     throw new InvalidDataException("Native VFX file pins are malformed or duplicated.");
   }
   if(!Matches("native-vfx.json",Text(manifest,"native-vfx.json")))
    throw new InvalidDataException("Native VFX data pin does not match the file list.");
   if(replayBuild is not null)
   {
    if(AutomaticReplayInventory.OptionalReplayBuilds(manifest,"Recorded VFX assets")?.Contains(replayBuild,StringComparer.Ordinal)!=true)
     throw new InvalidDataException("Recorded VFX assets do not declare this replay build.");
    recordedFileLengths=new(StringComparer.OrdinalIgnoreCase);
    long remaining=MaxRecordedBytes;
    foreach(var file in files.Keys)
    {
     var path=Path.Combine(Root,file);
     ReplayPreparationPaths.NoReparse(path);
     var length=new FileInfo(path).Length;
     if(length>remaining)throw new InvalidDataException("Recorded VFX assets exceed the 256 MiB total byte limit.");
     recordedFileLengths.Add(file,length);
     remaining-=length;
    }
   }
  }

  internal int VerifyRecordedFiles(NativeVfx bundle)
  {
   foreach(var mesh in bundle.meshFiles.Values)RequireMeshPin(mesh.File);
   foreach(var material in bundle.materials.Values)
   foreach(var field in new[]{"textures","texture_params"})
    if(Field(material,field) is {ValueKind:JsonValueKind.Object} textures)
     foreach(var texture in textures.EnumerateObject())
      if(Text(texture.Value,"file") is { } file)_=TexturePath(file);
   foreach(var file in files.Keys)
   {
    if(file.Equals("native-vfx.json",StringComparison.OrdinalIgnoreCase))continue;
    if(file.EndsWith(".glb",StringComparison.OrdinalIgnoreCase))
    {
     _=ReadMesh(file);
     continue;
    }
    using var stream=Path.GetExtension(file).ToLowerInvariant() switch
    {
     ".png"=>OpenTexture(TexturePath(file)),
     ".json"=>Open(file,16<<20),
     ".vert" or ".frag"=>Open(file,4<<20),
     ".dds"=>Open(file,LayerRows.MaxBytes),
     _=>throw new InvalidDataException("Recorded VFX assets contain an unsupported file type.")
    };
   }
   return files.Count;
  }

  static bool UniqueProperties(JsonElement value)
  {
   var names=new HashSet<string>(StringComparer.Ordinal);
   return value.EnumerateObject().All(property=>names.Add(property.Name));
  }

  static string Relative(string relative)
  {
   if(relative.Length is <1 or >512||relative.Split('/').Any(part=>
    part.Length==0||part.EndsWith('.')||
    part.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('_' or '-' or '.'))||
    IsDeviceName(part.Split('.')[0])))
    throw new InvalidDataException("Native VFX asset path is not canonical and pack-relative.");
   return relative;
  }

  static bool IsDeviceName(string name)
  {
   var upper=name.ToUpperInvariant();
   return upper is "CON" or "PRN" or "AUX" or "NUL"||
    upper.Length==4&&upper[3] is >= '0' and <= '9'&&(upper.StartsWith("COM",StringComparison.Ordinal)||upper.StartsWith("LPT",StringComparison.Ordinal));
  }

  internal bool Matches(string relative,string? sha)=>files.TryGetValue(relative,out var pin)&&pin.Equals(sha,StringComparison.OrdinalIgnoreCase);

  static FileStream OpenVerified(string path,string sha,int maximum,long? expectedLength=null)
  {
   ReplayPreparationPaths.NoReparse(path);
   var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,64<<10,FileOptions.SequentialScan);
   try
   {
    var length=stream.Length;
    if(length<2||length>maximum)throw new InvalidDataException("Native VFX asset exceeds its byte limit: "+Path.GetFileName(path));
    if(expectedLength is not null&&length!=expectedLength)throw new InvalidDataException("Native VFX asset size changed after preflight: "+Path.GetFileName(path));
    if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(sha,StringComparison.OrdinalIgnoreCase))
     throw new InvalidDataException("Native VFX asset changed after packaging: "+Path.GetFileName(path));
    stream.Position=0;
    return stream;
   }
   catch { stream.Dispose(); throw; }
  }

  string Pin(string relative)
  {
   if(!files.TryGetValue(Relative(relative),out var pin))throw new InvalidDataException("Native VFX asset is absent from the file pins.");
   return pin;
  }

  FileStream Open(string relative,int maximum)=>OpenVerified(Path.Combine(Root,relative),Pin(relative),maximum,recordedFileLengths?[relative]);

  internal byte[] Read(string relative,int maximum)
  {
   using var stream=Open(relative,maximum);
   var bytes=GC.AllocateUninitializedArray<byte>((int)stream.Length);
   stream.ReadExactly(bytes);
   return bytes;
  }

  internal string TexturePath(string relative)
  {
   if(!relative.EndsWith(".png",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native VFX texture must be PNG.");
   _=Pin(relative);
   return Path.Combine(Root,relative);
  }

  internal string LookPath(string relative)
  {
   if(Path.GetExtension(relative) is not (".vert" or ".frag" or ".dds"))return TexturePath(relative);
   _=Pin(relative);
   return Path.Combine(Root,relative);
  }

  internal Stream OpenTexture(string path)
  {
   if(!Path.IsPathFullyQualified(path))throw new InvalidDataException("Native VFX texture path must identify a pinned bundle file.");
   var relative=Path.GetRelativePath(Root,path).Replace('\\','/');
   _=TexturePath(relative);
   var stream=Open(relative,32<<20);
   try
   {
    Span<byte> header=stackalloc byte[24];stream.ReadExactly(header);
    if(BinaryPrimitives.ReadUInt64BigEndian(header)!=0x89504e470d0a1a0aUL||
       BinaryPrimitives.ReadUInt32BigEndian(header[8..])!=13||!header[12..16].SequenceEqual("IHDR"u8)||
       BinaryPrimitives.ReadUInt32BigEndian(header[16..]) is <1 or >4096||
       BinaryPrimitives.ReadUInt32BigEndian(header[20..]) is <1 or >4096)
     throw new InvalidDataException("Native VFX PNG header or dimensions are invalid.");
    stream.Position=0;
    return stream;
   }
   catch { stream.Dispose(); throw; }
  }

  void RequireMeshPin(string relative)
  {
   if(!relative.EndsWith(".glb",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native VFX mesh must be GLB.");
   _=Pin(relative);
  }

  internal ModelRoot ReadMesh(string relative)
  {
   using var stream=OpenMesh(relative);
   try { return ModelRoot.ReadGLB(stream,new ReadSettings{Validation=ValidationMode.Strict}); }
   catch(ModelException error)
   {
    throw new InvalidDataException("Native VFX GLB failed validation: "+relative+". "+error.Message,error);
   }
  }

  Stream OpenMesh(string relative)
  {
   RequireMeshPin(relative);
   var stream=Open(relative,64<<20);
   try
   {
    Span<byte> header=stackalloc byte[20];stream.ReadExactly(header);
    var length=BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    if(!header[..4].SequenceEqual("glTF"u8)||BinaryPrimitives.ReadUInt32LittleEndian(header[4..])!=2||
       BinaryPrimitives.ReadUInt32LittleEndian(header[8..])!=stream.Length||
       length<2||length>(4<<20)||length>stream.Length-header.Length||!header[16..].SequenceEqual("JSON"u8))
     throw new InvalidDataException("Native VFX GLB header is invalid.");
    var bytes=GC.AllocateUninitializedArray<byte>((int)length);stream.ReadExactly(bytes);
    using var json=JsonDocument.Parse(bytes,new(){MaxDepth=48});
    var root=json.RootElement;
    if(root.ValueKind!=JsonValueKind.Object||!UniqueProperties(root)||HasUri(root,"buffers")||HasUri(root,"images"))
     throw new InvalidDataException("Native VFX GLB must be self-contained.");
    stream.Position=0;
    return stream;
   }
   catch { stream.Dispose(); throw; }
  }

  static bool HasUri(JsonElement root,string name)=>root.TryGetProperty(name,out var items)&&
   (items.ValueKind!=JsonValueKind.Array||items.EnumerateArray().Any(item=>item.ValueKind!=JsonValueKind.Object||!UniqueProperties(item)||item.TryGetProperty("uri",out _)));
 }
}
