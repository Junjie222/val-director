using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// One kind of files the app takes from the installed game, besides maps: which tool makes it, where it is kept and how it is told apart.
// Word: the name on the command line. Package: what stands in for a map package. Role: the script in map-tools/preparation-tools.json.
sealed record MapPreparationAssets(string Word, string Package, string Name, string Role, string Folder, string Manifest, string Schema, string Step, string Missing)
{
 internal static readonly MapPreparationAssets
  Characters = new("agents", "/Game/Characters", "Agents and guns", "characters", "characters", "characters-manifest.json", "mvm-characters-1", "Export and pack the agents and guns", "This copy of Director has no tool for agents and guns."),
  Effects = new("effects", "/Game/Effects", "Abilities", "effects", "effects", "effects-manifest.json", "mvm-effects-set-1", "Export and pack the abilities", "This copy of Director has no tool for abilities yet."),
  Skins = new("skins", "/Game/Cosmetics", "Skins of this match", "cosmetics", "cosmetics", "cosmetics-manifest.json", "mvm-cosmetics-1", "Export and pack the skins", "This copy of Director has no tool for skins yet."),
  Sounds = new("sounds", "/Game/Audio", "Sounds", "sounds", "audio", "sounds-manifest.json", "mvm-sounds-1", "Export and pack the sounds", "This copy of Director has no tool for sounds yet.");
 internal static readonly MapPreparationAssets[] All = [Characters, Effects, Skins, Sounds];
 internal static MapPreparationAssets? Find(string wordOrPackage) => All.FirstOrDefault(a => a.Word.Equals(wordOrPackage, StringComparison.OrdinalIgnoreCase) || a.Package == wordOrPackage);
 // Skins are made for the ones a match names and each is kept on its own, so the next match adds only what is new.
 internal bool ByList => this == Skins;
}

// One skin as a replay names it (asset_tuples in its cosmetic-data.json), or one gun buddy: Skin and Level are then its two names and Chroma is empty.
// ClassPath, Primary: the weapon it was recorded on. The skin's magazine, silencer, scope and most of its animations are found through them.
sealed record PreparationSkin(string Key, string Skin, string Level, string Chroma, string? ClassPath = null, string? Primary = null)
{
 // The gun or knife everyone has. The gun itself comes with the agents and guns; its silencer or scope only comes when it is prepared like a skin.
 internal bool IsDefault => Skin.EndsWith("_Standard_PrimaryAsset", StringComparison.Ordinal);
 internal bool IsPlainGun => IsDefault && !Skin.Contains("/Melee/", StringComparison.OrdinalIgnoreCase);
 internal bool IsBuddy => Chroma.Length == 0;
 internal static string List(IEnumerable<PreparationSkin> skins) => JsonSerializer.Serialize(new { schema = "mvm-cosmetic-tuples-1", tuples = skins.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new { key = s.Key, skin = s.Skin, level = s.Level, chroma = s.Chroma, class_path = s.ClassPath, primary = s.Primary }) });
 // Every skin first, then every buddy that hung on a gun, each once.
 internal static PreparationSkin[] Read(JsonElement cosmetics) =>
 [
  .. cosmetics.GetProperty("asset_tuples").EnumerateArray().Select(t => new PreparationSkin(Text(t, "key"), Text(t, "skin"), Text(t, "level"), Text(t, "chroma"), Named(t, "class_path"), Named(t, "primary"))).Where(s => IsKey(s.Key) && s.Skin.Length > 0 && s.Level.Length > 0 && s.Chroma.Length > 0),
  .. (cosmetics.TryGetProperty("weapons", out var weapons) ? weapons.EnumerateArray().SelectMany(w => w.GetProperty("appearance_states").EnumerateArray()).Select(Buddy).OfType<PreparationSkin>() : []).DistinctBy(s => s.Key, StringComparer.Ordinal)
 ];
 internal static bool IsKey(string key) => key.Length is > 0 and <= 64 && key.All(char.IsAsciiLetterOrDigit);
 internal static string BuddyKey(string charm, string level) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("buddy\n" + charm + "\n" + level)))[..20];
 // "3 skins, 2 gun buddies and 1 plain gun".
 internal static string Count(IReadOnlyCollection<PreparationSkin> skins)
 {
  int buddies = skins.Count(s => s.IsBuddy), plain = skins.Count(s => !s.IsBuddy && s.IsDefault), worn = skins.Count - buddies - plain; var parts = new[] { Of(worn, "skin", "skins"), Of(buddies, "gun buddy", "gun buddies"), Of(plain, "plain gun", "plain guns") }.OfType<string>().ToArray();
  return parts.Length < 2 ? string.Concat(parts) : string.Join(", ", parts[..^1]) + " and " + parts[^1];
  static string? Of(int n, string one, string more) => n == 0 ? null : n == 1 ? "1 " + one : n + " " + more;
 }
 static PreparationSkin? Buddy(JsonElement state) => state.TryGetProperty("fields", out var fields) && Asset(fields, "charm") is { } charm && Asset(fields, "charm_level") is { } level ? new(BuddyKey(charm, level), charm, level, "") : null;
 static string? Asset(JsonElement fields, string name) => fields.TryGetProperty(name, out var asset) && asset.ValueKind == JsonValueKind.Object ? Named(asset, "path") : null;
 static string? Named(JsonElement t, string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text ? text : null;
 static string Text(JsonElement t, string name) => t.GetProperty(name).GetString() ?? "";
}

static class MapPreparationAssetFiles
{
 const int Limit = 16 << 20;
 // What a finished set must be before it is added: every file it names is there and unchanged, and nothing else is in the folder.
 internal static async Task<JsonDocument> OpenAsync(string root, string name, string schema, string build, CancellationToken token)
 {
  var path = Path.Combine(root, name); if (new FileInfo(path).Length > Limit) throw new InvalidDataException("The list of prepared files is too large.");
  var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
  try
  {
   var m = document.RootElement;
   if (m.GetProperty("schema").GetString() != schema || m.GetProperty("game_version").GetString() != build) throw new InvalidDataException("The prepared files belong to another game version or format.");
   var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(path) };
   foreach (var file in m.GetProperty("files").EnumerateArray())
   {
    var target = MapPreparationFiles.Relative(root, file.GetProperty("path").GetString() ?? "");
    await using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
    if (!named.Add(target) || stream.Length != file.GetProperty("bytes").GetInt64() || !MapPreparationFiles.SameSha(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), file.GetProperty("sha256").GetString()))
     throw new InvalidDataException("A prepared file is listed twice or differs from its list: " + Path.GetFileName(target));
   }
   if (MapPreparationFiles.Tree(root).FirstOrDefault(f => !named.Contains(f)) is { } extra) throw new InvalidDataException("A prepared file is missing from its list: " + Path.GetFileName(extra));
   return document;
  }
  catch { document.Dispose(); throw; }
 }
 // The check for sets without readers of their own here. Returns the start of the result's sentence. Its manifest lists what was made ("made") and
 // what was not, with the reason ("left_out": part, reason).
 internal static async Task<string> ValidateAsync(MapPreparationAssets assets, string root, string build, CancellationToken token)
 {
  using var document = await OpenAsync(root, assets.Manifest, assets.Schema, build, token).ConfigureAwait(false); var m = document.RootElement;
  var made = m.GetProperty("made").EnumerateArray().Select(v => v.GetString() ?? "").ToArray(); var missing = m.TryGetProperty("left_out", out var left) ? left.GetArrayLength() : 0;
  // A list of skins of which none could be made is still kept: it holds the reasons.
  if (made.Length == 0 && !(assets.ByList && missing > 0)) throw new InvalidDataException("Nothing could be prepared.");
  if (assets.ByList && !made.Order(StringComparer.Ordinal).SequenceEqual(Keys(root).Order(StringComparer.Ordinal))) throw new InvalidDataException("The prepared skins differ from their list.");
  return (assets.ByList ? made.Length + (made.Length == 1 ? " skin" : " skins") : assets.Name) + (missing == 0 ? "" : missing == 1 ? " (1 part left out)" : $" ({missing} parts left out)");
 }
 // "Ready", and how many small pieces the installed game could not give. The full sentence stays in the receipt.
 internal static string Short(MapPreparationAssets? assets, string made) => System.Text.RegularExpressions.Regex.Match(made, @"\((\d+) parts? left out\)$") is { Success: true } left && assets?.ByList != true ? "Ready. " + (left.Groups[1].Value == "1" ? "1 small piece" : left.Groups[1].Value + " small pieces") + " could not be read." : "Ready";
 internal static IEnumerable<string> Keys(string folder) => !Directory.Exists(folder) ? [] : new DirectoryInfo(folder).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && PreparationSkin.IsKey(d.Name) && File.Exists(Path.Combine(d.FullName, "cosmetic-manifest.json"))).Select(d => d.Name);
 // The skins that runs of this kit could not make from this game version, each with the reason the last run gave. A list of an older kit says nothing about this one.
 internal static Dictionary<string, string> LeftOut(string cosmetics, string? build, int kit)
 {
  var reasons = new Dictionary<string, string>(StringComparer.Ordinal); if (build is null || !Directory.Exists(cosmetics)) return reasons;
  foreach (var file in new DirectoryInfo(cosmetics).EnumerateFiles("list-*.json").OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal))
   try
   {
    if (file.Length > Limit) continue;
    using var document = JsonDocument.Parse(File.ReadAllBytes(file.FullName)); var m = document.RootElement;
    if (m.GetProperty("schema").GetString() != MapPreparationAssets.Skins.Schema || m.GetProperty("game_version").GetString() != build || !m.TryGetProperty("kit", out var made) || made.ValueKind != JsonValueKind.Number || made.GetInt32() != kit || !m.TryGetProperty("left_out", out var left)) continue;
    foreach (var row in left.EnumerateArray()) reasons[row.GetProperty("part").GetString() ?? ""] = Reason(row);
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
  return reasons;
 }
 internal static string FirstReason(string list) { using var document = JsonDocument.Parse(File.ReadAllBytes(list)); return Reason(document.RootElement.GetProperty("left_out")[0]); }
 static string Reason(JsonElement row) => row.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() is { Length: > 0 } said ? said : "it could not be made";
 // One finished set of agents and guns or of abilities. Made: the agents in it. Unmade: the agents and shared parts this run could not make, with
 // the reason; a class of an agent that is missing alone is not one of them. Whole = false: made for the agents of one match, so it says nothing about
 // the others.
 internal sealed record PreparedSet(string Version, DateTime Written, IReadOnlySet<string> Made, IReadOnlyDictionary<string, string> Unmade, int Kit = 0, bool Whole = true);
 // The sets in <pack root>/<folder>/generated-*, the newest first. One that cannot be read counts as not there.
 internal static IReadOnlyList<PreparedSet> Sets(MapPreparationAssets assets, IEnumerable<string> packRoots)
 {
  var found = new List<PreparedSet>();
  foreach (var root in packRoots)
  {
   DirectoryInfo[] sets; try { var folder = new DirectoryInfo(Path.Combine(root, assets.Folder)); sets = folder.Exists ? folder.GetDirectories() : []; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
   foreach (var set in sets)
    try
    {
     var file = new FileInfo(Path.Combine(set.FullName, assets.Manifest)); if (!file.Exists || file.Length > Limit) continue;
     using var document = JsonDocument.Parse(File.ReadAllBytes(file.FullName)); var m = document.RootElement; if (m.GetProperty("schema").GetString() != assets.Schema || m.GetProperty("game_version").GetString() is not { } version) continue;
     var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var unmade = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
     foreach (var agent in Rows(m, "agents")) if ((agent.ValueKind == JsonValueKind.String ? agent.GetString() : Word(agent, "code")) is { } code) made.Add(code);
     foreach (var row in Rows(m, "left_out")) if (!(row.TryGetProperty("class", out var part) && part.ValueKind == JsonValueKind.String) && (Word(row, "code") ?? Word(row, "agent")) is { } code) unmade[code] = Reason(row);
     // An agent whose animations are missing is not finished: another try can still make them.
     foreach (var row in Rows(m, "left_out")) if (Word(row, "class") == "animations" && Word(row, "agent") is { } still) { made.Remove(still); unmade[still] = Reason(row); }
     foreach (var row in Rows(m, "guns_left_out")) if (Word(row, "part") is { } part) unmade[part] = Reason(row);
     found.Add(new(version, file.LastWriteTimeUtc, made, unmade, m.TryGetProperty("kit", out var kit) && kit.ValueKind == JsonValueKind.Number ? kit.GetInt32() : 0, !m.TryGetProperty("asked", out _)));
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
  }
  return [.. found.OrderByDescending(s => s.Written)];
  static IEnumerable<JsonElement> Rows(JsonElement m, string name) => m.TryGetProperty(name, out var rows) && rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().AsEnumerable() : [];
  static string? Word(JsonElement row, string name) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
 }
 // Which of the tools this copy has, from its own list; the run itself checks every byte.
 internal static HashSet<string> Tools(string appRoot)
 {
  try { using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(appRoot, "map-tools", "preparation-tools.json"))); return [.. json.RootElement.GetProperty("tools").EnumerateObject().Select(p => p.Name)]; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
 }
}
