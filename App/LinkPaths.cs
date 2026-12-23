using System.IO;

namespace ValorantMvm;

// Junctions and symbolic links lead somewhere else, so files behind them are not taken as the app's own. OneDrive folders and mounted
// drives carry the same file attribute but stay where they are: Documents and the Desktop are OneDrive folders on many PCs.
static class LinkPaths
{
 internal static bool IsLink(string path)
 {
  FileAttributes attributes;try{attributes=File.GetAttributes(path);}catch(Exception e)when(e is FileNotFoundException or DirectoryNotFoundException){return false;}
  return (attributes&FileAttributes.ReparsePoint)!=0&&Target((attributes&FileAttributes.Directory)!=0?new DirectoryInfo(path):new FileInfo(path)) is not null;
 }
 // A link on the way from path up to root, the root itself not included; without a root every parent folder counts.
 internal static bool HasLink(string path,string? root=null)
 {
  var stop=root is null?null:Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
  for(var at=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));!string.IsNullOrEmpty(at)&&!at.Equals(stop,StringComparison.OrdinalIgnoreCase);at=Path.GetDirectoryName(at))if(IsLink(at))return true;
  return false;
 }
 // The same folder without links. The app's own folder and the user's folders may be reached through one (a moved profile, a second drive).
 internal static string Real(string path)
 {
  if(string.IsNullOrWhiteSpace(path))return path;
  var full=Path.GetFullPath(path);
  for(var step=0;step<32;step++)
  {
   string? at=full,rest=null,next=null;
   for(;!string.IsNullOrEmpty(at);rest=rest is null?Path.GetFileName(at):Path.Combine(Path.GetFileName(at),rest),at=Path.GetDirectoryName(at))
   {
    try{if(IsLink(at)&&Target(Directory.Exists(at)?new DirectoryInfo(at):new FileInfo(at)) is { } target){next=Path.GetFullPath(target,Path.GetDirectoryName(at)??at);break;}}
    catch(Exception e)when(e is IOException or UnauthorizedAccessException){return full;}
   }
   if(next is null)return full;
   full=rest is null?next:Path.Combine(next,rest);
  }
  return Path.GetFullPath(path);
 }
 // Windows gives no path for a Documents folder that is not there (a new or damaged profile). The usual place is used then, never a relative one.
 internal static string Documents {get;}=Real(Known(Environment.SpecialFolder.MyDocuments) is {Length:>0} documents?documents:Path.Combine(Known(Environment.SpecialFolder.UserProfile),"Documents"));
 static string Known(Environment.SpecialFolder folder)=>Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
 internal static string Local {get;}=Real(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
 // Everything the app reads is found from its own folder, so this runs before anything else.
 internal static void ResolveAppFolder()
 {
  var folder=AppContext.BaseDirectory;var real=Real(Path.TrimEndingDirectorySeparator(folder));
  if(!real.Equals(Path.TrimEndingDirectorySeparator(folder),StringComparison.OrdinalIgnoreCase))AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",real+Path.DirectorySeparatorChar);
 }
 static string? Target(FileSystemInfo item)=>item.LinkTarget is { } target&&!target.Contains("Volume{",StringComparison.OrdinalIgnoreCase)?target:null;
}
