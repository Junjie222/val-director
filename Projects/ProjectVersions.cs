using System.Globalization;
using System.IO;
using System.Text;
namespace ValorantMvm;

// Earlier saves of a project: each save first sets the file it replaces aside. The last ten stay, and the last one of each of the past
// fourteen days. They live in %LOCALAPPDATA%\VALORANT Movie Maker\Versions, so a project folder shows one file per project.
sealed class ProjectVersions(string root)
{
 internal const int Recent=10,Days=14;const string Stamp="yyyyMMdd-HHmmssfff";
 internal sealed record Version(string File,DateTime SavedUtc);
 internal static ProjectVersions? ForApplication()=>NativePlacement.Offscreen?null:new(Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","Versions"));
 string Folder(string project)=>Path.Combine(root,CineProjectStore.Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToLowerInvariant()))[..16]);
 // Runs inside a save, before the file is replaced. A copy that can't be made never stops the save.
 internal string? Keep(string project)
 {
  try
  {
   var info=new FileInfo(project);if(!info.Exists||info.Length>CineProjectStore.MaxBytes)return null;var folder=Folder(project);Directory.CreateDirectory(folder);
   var file=Path.Combine(folder,info.LastWriteTimeUtc.ToString(Stamp,CultureInfo.InvariantCulture)+CineProjectStore.Extension);if(!File.Exists(file))File.Copy(project,file,false);
   var note=Path.Combine(folder,"project.txt");if(!File.Exists(note))File.WriteAllText(note,Path.GetFullPath(project));
   var all=List(project);var kept=Kept([..all.Select(v=>v.SavedUtc)]);foreach(var old in all)if(!kept.Contains(old.SavedUtc))File.Delete(old.File);
   return null;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){return error.Message;}
 }
 // Counted back from the newest save: a project that rested for a month keeps its versions.
 internal static HashSet<DateTime> Kept(IReadOnlyList<DateTime> savedUtc)
 {
  var newestFirst=savedUtc.OrderDescending().ToArray();var keep=newestFirst.Take(Recent).ToHashSet();if(newestFirst.Length==0)return keep;var first=newestFirst[0].ToLocalTime().Date.AddDays(1-Days);
  foreach(var day in newestFirst.GroupBy(t=>t.ToLocalTime().Date))if(day.Key>=first)keep.Add(day.Max());return keep;
 }
 internal IReadOnlyList<Version> List(string project)
 {
  var folder=Folder(project);if(!Directory.Exists(folder))return [];var list=new List<Version>();
  foreach(var file in Directory.EnumerateFiles(folder,"*"+CineProjectStore.Extension))
   if(DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file),Stamp,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var saved))list.Add(new(file,saved));
  return [..list.OrderByDescending(v=>v.SavedUtc)];
 }
 // An earlier version opens as its own project beside the current one, so nothing is lost by looking at it.
 internal static string Restore(Version version,string project)
 {
  var saved=CineProjectStore.Parse(File.ReadAllBytes(version.File));var name=Path.GetFileNameWithoutExtension(project);var label=" ("+version.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH.mm.ss",CultureInfo.InvariantCulture)+")";if(name.Length+label.Length>80)name=name[..(80-label.Length)].TrimEnd();
  var path=CineProjectStore.ProjectPath(Path.GetDirectoryName(Path.GetFullPath(project))!,name+label);if(File.Exists(path))return path;
  saved.Name=name+label;var bytes=CineProjectStore.Serialize(saved);using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);output.Flush(true);}return path;
 }
}
