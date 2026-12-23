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

// One skin as a replay names it (asset_tuples in its cosmetic-data.json).
sealed record PreparationSkin(string Key, string Skin, string Level, string Chroma)
{
 // The gun or knife everyone has; it comes with the agents and guns.
 internal bool IsDefault => Skin.EndsWith("_Standard_PrimaryAsset", StringComparison.Ordinal);
 internal static string List(IEnumerable<PreparationSkin> skins) => JsonSerializer.Serialize(new { schema = "mvm-cosmetic-tuples-1", tuples = skins.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new { key = s.Key, skin = s.Skin, level = s.Level, chroma = s.Chroma }) });
 internal static PreparationSkin[] Read(JsonElement cosmetics) => [.. cosmetics.GetProperty("asset_tuples").EnumerateArray().Select(t => new PreparationSkin(Text(t, "key"), Text(t, "skin"), Text(t, "level"), Text(t, "chroma"))).Where(s => IsKey(s.Key))];
 internal static bool IsKey(string key) => key.Length is > 0 and <= 64 && key.All(char.IsAsciiLetterOrDigit);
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
  var made = m.GetProperty("made").EnumerateArray().Select(v => v.GetString() ?? "").ToArray(); if (made.Length == 0) throw new InvalidDataException("Nothing could be prepared.");
  if (assets.ByList && !made.Order(StringComparer.Ordinal).SequenceEqual(Keys(root).Order(StringComparer.Ordinal))) throw new InvalidDataException("The prepared skins differ from their list.");
  var missing = m.TryGetProperty("left_out", out var left) ? left.GetArrayLength() : 0;
  return (assets.ByList ? made.Length + (made.Length == 1 ? " skin" : " skins") : assets.Name) + (missing == 0 ? "" : missing == 1 ? " (1 part left out)" : $" ({missing} parts left out)");
 }
 internal static IEnumerable<string> Keys(string folder) => !Directory.Exists(folder) ? [] : new DirectoryInfo(folder).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && PreparationSkin.IsKey(d.Name) && File.Exists(Path.Combine(d.FullName, "cosmetic-manifest.json"))).Select(d => d.Name);
 // The skins earlier runs could not make from this game version.
 internal static HashSet<string> LeftOut(string cosmetics, string? build)
 {
  var keys = new HashSet<string>(StringComparer.Ordinal); if (build is null || !Directory.Exists(cosmetics)) return keys;
  foreach (var file in Directory.EnumerateFiles(cosmetics, "list-*.json"))
   try
   {
    if (new FileInfo(file).Length > Limit) continue;
    using var document = JsonDocument.Parse(File.ReadAllBytes(file)); var m = document.RootElement;
    if (m.GetProperty("schema").GetString() == MapPreparationAssets.Skins.Schema && m.GetProperty("game_version").GetString() == build && m.TryGetProperty("left_out", out var left)) foreach (var row in left.EnumerateArray()) keys.Add(row.GetProperty("part").GetString() ?? "");
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
  return keys;
 }
 // The game versions the sets in <pack root>/<folder>/generated-* were made for.
 internal static IEnumerable<string> Versions(MapPreparationAssets assets, IEnumerable<string> packRoots)
 {
  foreach (var root in packRoots)
  {
   DirectoryInfo[] sets; try { var folder = new DirectoryInfo(Path.Combine(root, assets.Folder)); sets = folder.Exists ? folder.GetDirectories() : []; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
   foreach (var set in sets)
   {
    string? version = null;
    try
    {
     var file = new FileInfo(Path.Combine(set.FullName, assets.Manifest)); if (!file.Exists || file.Length > Limit) continue;
     using var document = JsonDocument.Parse(File.ReadAllBytes(file.FullName)); if (document.RootElement.GetProperty("schema").GetString() == assets.Schema) version = document.RootElement.GetProperty("game_version").GetString();
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
    if (version is not null) yield return version;
   }
  }
 }
 // Which of the tools this copy has, from its own list; the run itself checks every byte.
 internal static HashSet<string> Tools(string appRoot)
 {
  try { using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(appRoot, "map-tools", "preparation-tools.json"))); return [.. json.RootElement.GetProperty("tools").EnumerateObject().Select(p => p.Name)]; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
 }
}
