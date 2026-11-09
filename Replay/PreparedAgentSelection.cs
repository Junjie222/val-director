using System.Text.Json;

namespace ValorantMvm;

internal enum PreparedRigRole { Body, Pov }

internal sealed record PreparedAgentPin(
 PreparedRigRole Role, string Code, bool Bundled, string ManifestPath, string ManifestSha256, int RowIndex);

internal sealed record PreparedAgentRow(string Root, JsonElement Entry);

// The worker pins role winners, including bundled rigs loaded outside the replay's roster.
// A recorded path is a constraint, never authority to open a file outside the current asset roots.
internal sealed class PreparedAgentSelection
{
 internal IReadOnlyList<PreparedAgentPin> Pins { get; }

 PreparedAgentSelection(PreparedAgentPin[] pins) => Pins = Array.AsReadOnly(pins);

 internal static PreparedAgentSelection? Read(JsonElement replayManifest)
 {
  if (!replayManifest.TryGetProperty("preparation", out var preparation) ||
      !preparation.TryGetProperty("agent_inventory", out var selection)) return null;
  Need(Text(selection, "schema") == "mvm-prepared-agent-selection-1", "unsupported receipt schema");
  Need(selection.TryGetProperty("roles", out var rows) && rows.ValueKind == JsonValueKind.Array &&
       rows.GetArrayLength() is > 0 and <= 64, "role list is invalid");
  var pins = new List<PreparedAgentPin>();
  var identities = new HashSet<(PreparedRigRole, string)>();
  foreach (var row in rows.EnumerateArray())
  {
   var role = Text(row, "role") switch
   {
    "body" => PreparedRigRole.Body,
    "pov" => PreparedRigRole.Pov,
    _ => throw new InvalidDataException("Prepared agent role is invalid."),
   };
   var scope = Text(row, "scope");
   var code = Text(row, "code");
   var digest = Text(row, "manifest_sha256");
   Need(scope is "bundled" or "supplemental", "manifest scope is invalid");
   Need(code.Length is > 0 and <= 64 && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        identities.Add((role, code)), "role code is invalid or duplicated");
   Need(digest.Length == 64 && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), "manifest SHA-256 is invalid");
   Need(row.TryGetProperty("row_index", out var index) && index.ValueKind == JsonValueKind.Number &&
        index.TryGetInt32(out var ordinal) && ordinal is >= 0 and <= 4095, "manifest row index is invalid");
   var path = Text(row, "manifest_path");
   Need(path.Length is > 0 and <= 4096 && !path.Any(char.IsControl) && Path.IsPathFullyQualified(path), "manifest path is invalid");
   try
   {
    var full = Path.GetFullPath(path);
    Need(string.Equals(path, full, StringComparison.OrdinalIgnoreCase), "manifest path is not normalized");
    pins.Add(new(role, code, scope == "bundled", full, digest, index.GetInt32()));
   }
   catch (ArgumentException error) { throw new InvalidDataException("Prepared agent manifest path is invalid.", error); }
  }
  return new(pins.ToArray());
 }

 internal void ValidateRoster(IReadOnlyList<MatchPlayer> roster)
 {
  var codes = roster.Select(p => p.AgentCodename).ToHashSet(StringComparer.Ordinal);
  Need(Pins.All(pin => pin.Bundled || codes.Contains(pin.Code)), "supplemental role is outside the replay roster");
  foreach (var role in new[] { PreparedRigRole.Body, PreparedRigRole.Pov })
   Need(codes.IsSubsetOf(Pins.Where(pin => pin.Role == role).Select(pin => pin.Code)), "replay roster roles are incomplete");
 }

 internal IReadOnlyList<PreparedAgentRow> Resolve(
  ReplayPack pack, IReadOnlyList<MatchPlayer> roster, PreparedRigRole role,
  string bundledManifestPath, JsonElement bundledManifest, string bundledManifestSha256, string? appRoot = null)
 {
  ValidateRoster(roster);
  appRoot ??= AppContext.BaseDirectory;
  var body = role == PreparedRigRole.Body;
  var bundledPath = Path.GetFullPath(Path.Combine(appRoot,
   body ? "source-players" : "source-pov", body ? "players-manifest.json" : "pov-manifest.json"));
  Need(string.Equals(Path.GetFullPath(bundledManifestPath), bundledPath, StringComparison.OrdinalIgnoreCase) &&
       Text(bundledManifest, "schema") == (body ? "mvm-player-assets-1" : "mvm-pov-rigs-1"), "bundled rig manifest is incompatible");
  var bundledRows = Rows(bundledManifest, "agents");
  var required = roster.Select(p => p.AgentCodename).Concat(bundledRows.Select(row => Text(row, "code")))
   .ToHashSet(StringComparer.Ordinal);
  var selected = Pins.Where(pin => pin.Role == role).ToArray();
  Need(required.SetEquals(selected.Select(pin => pin.Code)), "selected roles do not cover the bundled rigs and replay roster");
  var allowed = selected.Any(pin => !pin.Bundled)
   ? AutomaticReplayInventory.AgentManifests(appRoot).ToHashSet(StringComparer.OrdinalIgnoreCase)
   : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var snapshots = new Dictionary<string, (string Sha256, JsonElement[] Rows)>(StringComparer.OrdinalIgnoreCase);
  var result = new List<PreparedAgentRow>(selected.Length);
  foreach (var pin in selected)
  {
   if (pin.Bundled)
   {
    Need(string.Equals(pin.ManifestPath, bundledPath, StringComparison.OrdinalIgnoreCase) &&
         pin.ManifestSha256 == bundledManifestSha256, $"bundled manifest changed for {pin.Code}");
    result.Add(ResolveRow(pin, bundledRows));
    continue;
   }
   Need(allowed.Contains(pin.ManifestPath), $"verified manifest location is unavailable for {pin.Code}");
   if (!snapshots.TryGetValue(pin.ManifestPath, out var snapshot))
   {
    var (document, sha) = AutomaticReplayInventory.ReadAgentManifest(pin.ManifestPath);
    using (document)
    {
     Need(sha == pin.ManifestSha256, $"manifest changed for {pin.Code}");
     var manifest = document.RootElement;
     Need(Text(manifest, "schema") == "mvm-agent-pack-1", $"manifest schema changed for {pin.Code}");
     var builds = AutomaticReplayInventory.AgentReplayBuilds(manifest);
     Need(builds is null || builds.Contains(pack.Build, StringComparer.Ordinal), $"manifest does not support replay build for {pin.Code}");
     ReplayPacks.ValidateAgentEntries(manifest, Path.GetDirectoryName(pin.ManifestPath)!);
     snapshots.Add(pin.ManifestPath, snapshot = (sha, Rows(manifest, body ? "players" : "pov")));
    }
   }
   Need(snapshot.Sha256 == pin.ManifestSha256, $"manifest changed for {pin.Code}");
   result.Add(ResolveRow(pin, snapshot.Rows));
  }
  return result;
 }

 static PreparedAgentRow ResolveRow(PreparedAgentPin pin, JsonElement[] rows)
 {
  Need(Array.FindIndex(rows, row => Text(row, "code") == pin.Code) == pin.RowIndex,
   $"manifest row changed for {pin.Code}");
  return new(Path.GetDirectoryName(pin.ManifestPath)!, rows[pin.RowIndex]);
 }

 static JsonElement[] Rows(JsonElement manifest, string property) =>
  manifest.GetProperty(property).EnumerateArray().Select(row => row.Clone()).ToArray();

 static string Text(JsonElement value, string property) =>
  value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String
   ? item.GetString() ?? "" : "";

 static void Need(bool condition, string message)
 {
  if (!condition) throw new InvalidDataException("Prepared agent selection is inconsistent: " + message + ".");
 }
}
