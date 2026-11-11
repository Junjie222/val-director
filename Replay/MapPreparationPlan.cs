using System.Text.Json;

namespace ValorantMvm;

sealed record MapPreparationStep(string Name, string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory);

static class MapPreparationPlan
{
 internal static IReadOnlyList<MapPreparationStep> Create(MapPreparationBundle bundle, MapPreparationSelection selection, string attempt)
 {
  attempt = MapPreparationFiles.LocalPath(attempt);
  var pass = Path.Combine(attempt, "pass"); var evidence = Path.Combine(attempt, "native-compatibility.json");
  var census = Path.Combine(pass, "census", "census.json"); var provenance = Path.Combine(attempt, "primary-asset", "provenance.json");
  var scan = Path.Combine(attempt, "build-scan.json"); var archive = Path.Combine(attempt, "archive-receipt.json");
  MapPreparationStep Python(string stage, string role, params string[] arguments) => new(stage, bundle.Python, ["-B", "-E", "-s", bundle.Tools[role], .. arguments], attempt);
  // PowerShell's -File cannot receive a native string[] correctly. Single-quote every value
  // and escape embedded quotes; no user text is evaluated as PowerShell syntax.
  static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
  var nativeArgs = new[] { bundle.Environment["MVM_BUNDLE"], bundle.Environment["MVM_PAKS"], bundle.Environment["MVM_USMAP"], Path.Combine(attempt, "primary-asset-job.json"), Path.Combine(attempt, "primary-asset"), attempt };
  var command = "$ErrorActionPreference='Stop'; & " + Quote(bundle.Tools["guard"]) + " -Exe " + Quote(bundle.Tools["export"]) + " -Arguments @(" + string.Join(',', nativeArgs.Select(Quote)) + ") -TimeoutMinutes 30; exit $LASTEXITCODE";
  return
  [
   Python("Generate geometry, lighting, environment, sky and materials", "mapkit", "run", "--map", selection.NativePackage, "--out", pass, "--display-name", selection.DisplayName),
   new("Read native map identity", Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"), ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command], attempt),
   Python("Verify installed build", "build_scan", "--executable", Path.Combine(selection.InstallRoot, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe"), "--output", scan),
   Python("Verify signed archive samples", "archive_sample", "--install-root", selection.InstallRoot, "--census", census, "--provenance", provenance, "--build-scan", scan, "--output", archive),
   Python("Record exact map and build compatibility", "compatibility", "--provenance", provenance, "--census", census, "--scene-manifest", Path.Combine(pass, "scene", "scene-manifest.json"), "--build-scan", scan, "--archive-receipt", archive, "--output", evidence),
   Python("Package every verified layer", "package_map", "--pass-dir", pass, "--name", selection.DisplayName, "--output-root", attempt, "--out", PackDirectory(attempt), "--compatibility-evidence", evidence)
  ];
 }
 internal static string PackDirectory(string attempt) => Path.Combine(attempt, "packs", "maps", "candidate");
 internal static string MetadataJob(MapPreparationSelection selection)
 {
  var code = selection.NativePackage.Split('/')[3];
  return JsonSerializer.Serialize(new { schema = "agent-asset-export-job/1", items = new[] { new { kind = "metadata", path = $"ShooterGame/Content/Maps/{code}/{code}_PrimaryAsset.uasset", materials = false, materialProperties = false, textures = false, metadata = true } } });
 }
}
