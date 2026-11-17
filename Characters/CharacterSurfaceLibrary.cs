using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// Optional local surface channels only. A supplement is pinned to the exact original appearance and never replaces its
// geometry, UVs, animation, base colour or native transparency. Generated private assets stay beside the owner's app.
static class CharacterSurfaceLibrary
{
 internal static string DefaultRoot=>Path.Combine(AppContext.BaseDirectory,"source-players","local-surfaces");
 static string Sha(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
 static string Hash(JsonElement entry,string key)
 {
  var value=entry.GetProperty(key).GetString();if(value is not {Length:64}||!value.All(char.IsAsciiHexDigit))throw new InvalidDataException("Character surface library has an invalid hash.");return value.ToLowerInvariant();
 }
 internal static void Merge(string appearanceFile,Dictionary<string,CharacterMaterials.Surface> surfaces,string libraryRoot)
 {
  var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));var manifest=Path.Combine(root,"manifest.json");if(!File.Exists(manifest))return;
  if(new FileInfo(manifest).Length>1024*1024)throw new InvalidDataException("Character surface library manifest is too large.");
  using var document=JsonDocument.Parse(File.ReadAllBytes(manifest));var index=document.RootElement;
  if(index.GetProperty("schema").GetString()!="mvm-character-surfaces-1")throw new InvalidDataException("Character surface library schema is unsupported.");
  var seen=new HashSet<string>(StringComparer.Ordinal);var originalSha=Sha(appearanceFile);JsonElement? selected=null;
  foreach(var entry in index.GetProperty("appearances").EnumerateArray())
  {
   var hash=Hash(entry,"appearanceSha256");if(!seen.Add(hash))throw new InvalidDataException("Character surface library repeats an appearance.");if(hash==originalSha)selected=entry;
  }
  if(selected is not { } match)return;
  var pin=match.GetProperty("surface");var relative=pin.GetProperty("file").GetString();
  if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))throw new InvalidDataException("Character surface carrier path must be relative.");
  var file=Path.GetFullPath(Path.Combine(root,relative));if(!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Character surface carrier leaves its library.");
  // Keep carrier resolution within ordinary local directories, as the native asset readers do. File hardlinks are allowed.
  for(string? at=file;at is not null;at=Path.GetDirectoryName(at))
  {
   if((File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Character surface carrier cannot use redirected paths.");if(at.Equals(root,StringComparison.OrdinalIgnoreCase))break;
  }
  if(Sha(file)!=Hash(pin,"sha256"))throw new InvalidDataException("Character surface carrier is missing or changed.");
  var supplemental=CharacterMaterials.Read(file);if(supplemental.Count==0)throw new InvalidDataException("Character surface carrier has no supported surfaces.");
  foreach(var name in supplemental.Keys)if(!surfaces.ContainsKey(name))throw new InvalidDataException("Character surface carrier names an unsupported original material: "+name);
  foreach(var (name,extra) in supplemental)
  {
   var original=surfaces[name];surfaces[name]=original with{Normal=extra.Normal??original.Normal,Mra=extra.Mra??original.Mra};
  }
 }
}
