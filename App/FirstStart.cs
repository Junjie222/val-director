using System.IO;
namespace ValorantMvm;

// The first start on a PC opens Setup, once. A PC that already has projects or a finished Setup check is not a first start.
static class FirstStart
{
 // Off-screen checks leave the user's own folder alone.
 internal static string? Folder {get;set;}=NativePlacement.Offscreen?null:Path.Combine(LinkPaths.Local,"VALORANT Movie Maker");
 internal const string Mark="setup-shown.txt";
 // True once: the answer is written down before Setup is shown. A folder that cannot be written keeps the normal start.
 internal static bool Take()
 {
  if(Folder is not { } folder)return false;
  try
  {
   if(new[]{Mark,"setup-checks.json","recent-projects.json"}.Any(name=>File.Exists(Path.Combine(folder,name))))return false;
   Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,Mark),"Setup was shown on the first start.");return true;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){return false;}
 }
}
