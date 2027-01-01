using System.Windows;
namespace ValorantMvm;

// Opens a match for a picture run by its replay hash (or the start of it) or its pack id. A match the app prepared by itself can only be used
// after this run has checked its copy, as on the start screen; the service watches an empty folder meanwhile, so it takes up nothing new.
sealed class PreparedMatch:IDisposable
{
 DirectoryInfo? empty;IDisposable? rest;
 internal static async Task<PreparedMatch> OpenAsync(string match)
 {
  var opened=new PreparedMatch();
  try
  {
   ReplayPack? Known()=>ReplayPacks.All.FirstOrDefault(p=>p.Id==match||p.ReplaySha256.StartsWith(match,StringComparison.OrdinalIgnoreCase));
   var pack=Known();
   if(pack is null&&Prepared(match) is { } sha)
   {
    opened.empty=Directory.CreateTempSubdirectory("mvm-open-match-");AutomaticReplayImport.Start(Application.Current,opened.empty.FullName);
    if(await AutomaticReplayImport.ResolveSavedReplayAsync(sha,null,null,CancellationToken.None) is not null)pack=ReplayPacks.ForSha(sha);
    opened.rest=AutomaticReplayImport.PauseForRender();
   }
   ReplayPacks.Activate(pack??throw new InvalidDataException("No replay pack "+match));return opened;
  }
  catch{opened.Dispose();throw;}
 }
 // The one prepared match whose hash starts like this; none when two do.
 internal static string? Prepared(string start,IEnumerable<string>? roots=null)
 {
  if(start.Length<6||!start.All(Uri.IsHexDigit))return null;
  var found=(roots??PreparationStorage.RecoveryRoots(AppContext.BaseDirectory)).Select(root=>Path.Combine(root,"packs")).Where(Directory.Exists).SelectMany(packs=>Directory.EnumerateDirectories(packs,start+"*"))
   .Where(folder=>File.Exists(Path.Combine(folder,"replay-manifest.json"))).Select(folder=>Path.GetFileName(folder).ToLowerInvariant()).Distinct().Take(2).ToArray();
  return found.Length==1?found[0]:null;
 }
 public void Dispose()
 {
  rest?.Dispose();rest=null;if(empty is null)return;AutomaticReplayImport.Stop();try{empty.Delete();}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}empty=null;
 }
}
