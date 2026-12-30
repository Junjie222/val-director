using System.IO;
namespace ValorantMvm;

// Looks only: what every installed match still lacks on this PC, in the words of "Prepare this match". MVM_DATA_ROOTS names the packs. Matches are told apart by map and game version.
public static class MatchNeedsReport
{
 public static IReadOnlyList<string> Run()
 {
  // The app folder to look in; without it the folder of the program that runs this.
  if(Environment.GetEnvironmentVariable("MVM_REPORT_APP") is {Length:>0} app)AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY",Path.TrimEndingDirectorySeparator(app)+Path.DirectorySeparatorChar);
  var lines=new List<string>();var game=GameInstallFinder.Find();var build=game is null?null:MatchReadiness.BuildOf(game.Executable);lines.Add("installed "+build);
  foreach(var pack in ReplayPacks.All.Where(p=>!p.BuiltIn))
  {
   var map=ReplayPacks.MapFor(pack);var f=MatchNeeds.Of(pack,null,false,game?.Folder??"",build,game is not null);
   lines.Add($"{pack.MapName} {pack.Build}: map {f.MapReady} ({(map is null?"none":map.Placeholder?"placeholder":map.Flat?"flat":"real")}), agents {f.AgentsReady}, abilities {f.EffectsReady}, sounds {f.SoundsReady}, skins to make {f.Skins?.Count.ToString()??"not read"}, skins the game lacks {f.Unmade.Count}; "+string.Join(" | ",f.Obstacles.Select(o=>o.Key+": "+o.Value.Text+(o.Value.CanTryAgain?"":" (final)"))));
  }
  foreach(var map in ReplayPacks.Maps)lines.Add($"map {map.Codename}: built in {map.BuiltIn}, placeholder {map.Placeholder}, flat {map.Flat}");lines.AddRange(ReplayPacks.DiscoveryErrors.Select(e=>"error "+e));
  return lines;
 }
}
