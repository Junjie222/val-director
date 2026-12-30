using System.Text.Json;

namespace ValorantMvm;

// Outputs: what the step leaves behind when it finishes. mapkit has none here because it goes on by itself where it stopped.
sealed record MapPreparationStep(string Name, string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, params string[] Outputs);

static class MapPreparationPlan
{
 // Public map names and their package in the game files. The run itself checks that the installed game has the map.
 internal static readonly (string Name, string Package)[] Maps =
 [
  ("Abyss", "/Game/Maps/Infinity/Infinity"), ("Ascent", "/Game/Maps/Ascent/Ascent"), ("Bind", "/Game/Maps/Duality/Duality"), ("Breeze", "/Game/Maps/Foxtrot/Foxtrot"),
  ("Corrode", "/Game/Maps/Rook/Rook"), ("Fracture", "/Game/Maps/Canyon/Canyon"), ("Haven", "/Game/Maps/Triad/Triad"), ("Icebox", "/Game/Maps/Port/Port"),
  ("Lotus", "/Game/Maps/Jam/Jam"), ("Pearl", "/Game/Maps/Pitt/Pitt"), ("Split", "/Game/Maps/Bonsai/Bonsai"), ("Summit", "/Game/Maps/Plummet/Plummet"), ("Sunset", "/Game/Maps/Juliett/Juliett")
 ];
 // Not a map: the default body, arms and guns of every agent, prepared the same way and kept under packs/characters. The other kinds are in MapPreparationAssets.
 internal static readonly string Characters = MapPreparationAssets.Characters.Package, CharactersName = MapPreparationAssets.Characters.Name;
 internal static MapPreparationStep Mappings(MapPreparationBundle bundle, string attempt) =>
  new("Read the game's data layout", bundle.Tools["mappings"], [bundle.Executable, MappingsFile(attempt), Path.Combine(attempt, "mappings-receipt.json")], attempt, MappingsFile(attempt), Path.Combine(attempt, "mappings-receipt.json"));
 internal static string MappingsFile(string attempt) => Path.Combine(attempt, "game.usmap");
 internal static string WorkFolder(string attempt) => Path.Combine(attempt, "pass");
 internal static string ListFile(string attempt) => Path.Combine(attempt, "wanted.json");
 internal static string BuildScanFile(string attempt) => Path.Combine(attempt, "build-scan.json");
 internal static IReadOnlyList<MapPreparationStep> Create(MapPreparationBundle bundle, MapPreparationSelection selection, string attempt, string? effects = null)
 {
  attempt = MapPreparationFiles.LocalPath(attempt);
  var pass = WorkFolder(attempt); var evidence = Path.Combine(attempt, "native-compatibility.json");
  var census = Path.Combine(pass, "census", "census.json"); var provenance = Path.Combine(attempt, "primary-asset", "provenance.json");
  var scan = BuildScanFile(attempt); var archive = Path.Combine(attempt, "archive-receipt.json");
  MapPreparationStep Python(string stage, string role, string? output, params string[] arguments) => new(stage, bundle.Python, ["-B", "-E", "-s", bundle.Tools[role], .. arguments], attempt, output is null ? [] : [output]);
  // First, because every later file is recorded against the installed game version it names.
  var version = Python("Read the installed game version", "build_scan", scan, "--executable", bundle.Executable, "--output", scan);
  if (selection.Assets is { } assets)
   return [version, Python(assets.Step, assets.Role, null, ["--out", pass, "--pack", PackDirectory(attempt, assets), "--build-scan", scan,
    .. (effects is null ? Array.Empty<string>() : ["--effects", effects]), .. (assets.ByList ? new[] { "--tuples", ListFile(attempt) } : selection.List is not null ? new[] { "--wanted", ListFile(attempt) } : [])])];
  return
  [
   version,
   Python("Build geometry, lighting, environment, sky and materials", "mapkit", null, "run", "--map", selection.NativePackage, "--out", pass, "--display-name", selection.DisplayName),
   Export(bundle, attempt, "Read the map's own record", Path.Combine(attempt, "primary-asset-job.json"), Path.Combine(attempt, "primary-asset")),
   Python("Check the game files against their signed list", "archive_sample", archive, "--install-root", selection.InstallRoot, "--census", census, "--provenance", provenance, "--build-scan", scan, "--output", archive),
   Python("Record which game version the map belongs to", "compatibility", evidence, "--provenance", provenance, "--census", census, "--scene-manifest", Path.Combine(pass, "scene", "scene-manifest.json"), "--build-scan", scan, "--archive-receipt", archive, "--output", evidence),
   Python("Pack the map", "package_map", PackDirectory(attempt), "--pass-dir", pass, "--name", selection.DisplayName, "--output-root", attempt, "--out", PackDirectory(attempt), "--compatibility-evidence", evidence)
  ];
 }
 static MapPreparationStep Export(MapPreparationBundle bundle, string attempt, string name, string job, string output)
 {
  // PowerShell's -File cannot receive a native string[] correctly. Single-quote every value
  // and escape embedded quotes; no user text is evaluated as PowerShell syntax.
  static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
  var nativeArgs = new[] { bundle.Environment["MVM_BUNDLE"], bundle.Environment["MVM_PAKS"], bundle.Environment["MVM_USMAP"], job, output, attempt };
  var command = "$ErrorActionPreference='Stop'; & " + Quote(bundle.Tools["guard"]) + " -Exe " + Quote(bundle.Tools["export"]) + " -Arguments @(" + string.Join(',', nativeArgs.Select(Quote)) + ") -TimeoutMinutes 30; exit $LASTEXITCODE";
  return new(name, Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"), ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command], attempt, output);
 }
 // The pictures the game shows while a map loads, one per map, for the start screen.
 internal static MapPreparationStep Pictures(MapPreparationBundle bundle, string attempt) { attempt = MapPreparationFiles.LocalPath(attempt); return Export(bundle, attempt, "Read the pictures of the maps", PicturesJobFile(attempt), PicturesFolder(attempt)); }
 internal static string PicturesJobFile(string attempt) => Path.Combine(attempt, "map-pictures-job.json");
 internal static string PicturesFolder(string attempt) => Path.Combine(attempt, "map-pictures");
 // Two maps have another view as their best picture.
 internal static string PictureAsset(string map) => $"ShooterGame/Content/UI/Textures/MapBackgrounds/TX_UI_Background_Map_{map}_{(map is "Lotus" or "Split" ? "Secondary" : "Lobby")}";
 internal static string PicturesJob() => JsonSerializer.Serialize(new { schema = "agent-asset-export-job/1", items = Maps.Select(m => new { kind = "texture", path = PictureAsset(m.Name) + ".uasset" }) });
 internal static string PackDirectory(string attempt, MapPreparationAssets? assets = null) => Path.Combine(attempt, "packs", assets?.Folder ?? "maps", "candidate");
 internal static string MetadataJob(MapPreparationSelection selection)
 {
  var code = selection.NativePackage.Split('/')[3];
  return JsonSerializer.Serialize(new { schema = "agent-asset-export-job/1", items = new[] { new { kind = "metadata", path = $"ShooterGame/Content/Maps/{code}/{code}_PrimaryAsset.uasset", materials = false, materialProperties = false, textures = false, metadata = true } } });
 }
}
