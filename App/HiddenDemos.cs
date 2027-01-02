using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValorantMvm;

// Remembers replays the user hid from the Demos menu without touching the .vrf files on disk.
static class HiddenDemos
{
 static readonly object gate=new();
 static string? loadedPath;
 static HashSet<string> paths=new(StringComparer.OrdinalIgnoreCase);
 static HashSet<string> shas=new(StringComparer.OrdinalIgnoreCase);

 internal static string? OverrideFile {get;set;}
 static string StoreFile=>OverrideFile??Path.Combine(LinkPaths.Local,"Valorant Director","hidden-demos.json");

 static string NormalizePath(string path)
 {
  try{return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));}
  catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return path.Trim();}
 }

 static void EnsureLoaded()
 {
  var file=StoreFile;
  if(string.Equals(loadedPath,file,StringComparison.OrdinalIgnoreCase))return;
  loadedPath=file;
  paths=new(StringComparer.OrdinalIgnoreCase);
  shas=new(StringComparer.OrdinalIgnoreCase);
  try
  {
   if(!File.Exists(file))return;
   using var doc=JsonDocument.Parse(File.ReadAllText(file));
   if(doc.RootElement.TryGetProperty("paths",out var p)&&p.ValueKind==JsonValueKind.Array)
    foreach(var e in p.EnumerateArray())if(e.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(e.GetString()))paths.Add(NormalizePath(e.GetString()!));
   if(doc.RootElement.TryGetProperty("shas",out var s)&&s.ValueKind==JsonValueKind.Array)
    foreach(var e in s.EnumerateArray())if(e.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(e.GetString()))shas.Add(e.GetString()!.Trim());
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){}
 }

 static void SaveLocked()
 {
  try
  {
   var file=StoreFile;
   var dir=Path.GetDirectoryName(file);
   if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
   var pArr=new JsonArray();foreach(var p in paths.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))pArr.Add(p);
   var sArr=new JsonArray();foreach(var s in shas.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))sArr.Add(s);
   var node=new JsonObject{["paths"]=pArr,["shas"]=sArr};
   var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
   File.WriteAllText(tmp,node.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
   File.Move(tmp,file,true);
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
 }

 internal static bool IsHidden(string path,string? sha)
 {
  lock(gate)
  {
   EnsureLoaded();
   if(paths.Contains(NormalizePath(path)))return true;
   if(sha is {Length:>0}&&shas.Contains(sha.Trim()))return true;
   return false;
  }
 }

 internal static void Hide(string path,string? sha)
 {
  lock(gate)
  {
   EnsureLoaded();
   var changed=paths.Add(NormalizePath(path));
   if(sha is {Length:>0})changed|=shas.Add(sha.Trim());
   if(changed)SaveLocked();
  }
 }

 internal static void Unhide(string path,string? sha)
 {
  lock(gate)
  {
   EnsureLoaded();
   var changed=paths.Remove(NormalizePath(path));
   if(sha is {Length:>0})changed|=shas.Remove(sha.Trim());
   if(changed)SaveLocked();
  }
 }

 internal static void UnhideAll()
 {
  lock(gate)
  {
   EnsureLoaded();
   if(paths.Count==0&&shas.Count==0)return;
   paths.Clear();
   shas.Clear();
   SaveLocked();
  }
 }
}
