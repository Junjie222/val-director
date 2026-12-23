using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValorantMvm;

// Weapon, knife and buddy skins made on this PC from the installed game (tools/skinkit): packs/cosmetics/<key>/,
// one folder per recorded combination, each with skin.json. The key is derived from the recorded asset names, so a folder is found by what the
// replay recorded and nothing else. A skin the app already brings keeps its own files. MVM_PREPARED_COSMETICS_OFF=1 = only what the app brings.
static partial class PreparedCosmetics
{
 internal const string Record = "skin.json", Schema = "mvm-prepared-skin-1", Folder = "cosmetics";
 internal const string Rigs = "cosmetic-manifest.json", Clips = "skin-clips.json", Sights = "sight-manifest.json";
 // The same number as KIT in tools/skinkit/stage_skin.py. A folder of another kit is not read, and Prepare this match makes it again.
 internal const int Kit = 3;
 // Kind: "skin", "default" (the game itself shows the plain gun for this record) or "buddy". Hashes: the pinned lists inside the folder.
 internal sealed record Skin(string Key, string Directory, string Kind, string Weapon, CosmeticAssetTuple? Tuple, string Name, string? Level, string? Variant, bool DefaultVariant,
  bool ThirdPerson, string GameVersion, IReadOnlyList<string> LeftOut, IReadOnlyDictionary<string, string> Hashes);
 static readonly object gate = new(); static Dictionary<string, Skin>? skins, buddies; static int revision;
 // Changes whenever the folders are looked at again, so that a list made from them is made again too.
 internal static int Revision => Volatile.Read(ref revision);
 internal static void Rediscover() { lock (gate) { skins = buddies = null; revision++; } CinematicSkinCatalog.Rediscover(); }
 internal static string Key(string skin, string level, string chroma) => Short(skin + "\n" + level + "\n" + chroma);
 internal static string BuddyKey(string charm, string level) => PreparationSkin.BuddyKey(charm, level);
 static string Short(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..20];
 [GeneratedRegex(@"\A[0-9a-f]{20}\z")] private static partial Regex KeyForm();
 [GeneratedRegex(@"Lv([0-9]{1,2})_PrimaryAsset\z", RegexOptions.IgnoreCase)] private static partial Regex LevelForm();
 internal static IReadOnlyDictionary<string, Skin> All { get { lock (gate) { Read(); return skins!; } } }
 internal static Skin? Find(string? key) { if (key is null) return null; lock (gate) { Read(); return skins!.GetValueOrDefault(key); } }
 internal static Skin? Buddy(string? charm, string? level) { if (charm is null || level is null) return null; lock (gate) { Read(); return buddies!.GetValueOrDefault(BuddyKey(charm, level)); } }
 internal static Skin? FindBuddy(string? key) { if (key is null) return null; lock (gate) { Read(); return buddies!.GetValueOrDefault(key); } }
 static void Read()
 {
  if (skins is not null) return;
  if (Environment.GetEnvironmentVariable("MVM_PREPARED_COSMETICS_OFF") == "1") { skins = []; buddies = []; return; }
  (skins, buddies) = Scan(ReplayPacks.AssetRoots(AppContext.BaseDirectory).Select(root => Path.Combine(root, Folder)));
 }
 // Every finished folder under the given cosmetics folders; the first root that holds a key wins. A folder that cannot be read counts as not there.
 internal static (Dictionary<string, Skin> Skins, Dictionary<string, Skin> Buddies) Scan(IEnumerable<string> folders)
 {
  var found = new Dictionary<string, Skin>(StringComparer.Ordinal); var hung = new Dictionary<string, Skin>(StringComparer.Ordinal);
  foreach (var folder in folders) Take(folder);
  return (found, hung);
  void Take(string folder)
  {
   try
   {
    var at = new DirectoryInfo(folder); if (!at.Exists) return;
    foreach (var set in at.EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && KeyForm().IsMatch(d.Name)).OrderBy(d => d.Name, StringComparer.Ordinal))
     if (!found.ContainsKey(set.Name) && !hung.ContainsKey(set.Name) && Open(set.FullName) is { } skin) (skin.Kind == "buddy" ? hung : found).Add(set.Name, skin);
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* a pack root can disappear between scans */ }
  }
 }
 // The record of one folder, or null where it is unfinished, of another kit, or not what its name says.
 internal static Skin? Open(string directory)
 {
  try
  {
   var file = new FileInfo(Path.Combine(directory, Record)); if (!file.Exists || file.Length > 4 << 20) return null;
   using var json = JsonDocument.Parse(File.ReadAllBytes(file.FullName)); var r = json.RootElement; var key = r.GetProperty("key").GetString()!; var kind = r.GetProperty("kind").GetString()!;
   if (r.GetProperty("schema").GetString() != Schema || r.GetProperty("kit").GetInt32() != Kit || key != Path.GetFileName(directory) || kind is not ("skin" or "default" or "buddy")) return null;
   CosmeticAssetTuple? tuple = null; var standard = false; string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 160 } s && !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl) ? s.Trim() : null;
   if (kind == "buddy")
   {
    var source = r.GetProperty("source"); if (BuddyKey(source.GetProperty("charm").GetString()!, source.GetProperty("level").GetString()!) != key) return null;
   }
   else
   {
    var source = r.GetProperty("source_tuple"); tuple = new(key, source.GetProperty("skin").GetString()!, source.GetProperty("level").GetString()!, source.GetProperty("chroma").GetString()!);
    if (Key(tuple.Skin, tuple.Level, tuple.Chroma) != key) return null; standard = Text(r, "default_chroma") is { } named ? SamePackage(named, tuple.Chroma) : IsStandard(tuple.Chroma);
   }
   var weapon = kind == "buddy" ? "" : r.GetProperty("weapon_code").GetString()!; if (kind != "buddy" && GeneralPovWeapon.EquipmentCode(weapon) != weapon) return null;
   var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
   foreach (var row in r.GetProperty("files").EnumerateArray()) if (row.GetProperty("path").GetString() is Rigs or Clips or Sights) hashes[row.GetProperty("path").GetString()!] = row.GetProperty("sha256").GetString()!;
   if (kind != "default" && !hashes.ContainsKey(Rigs)) return null;
   var names = r.TryGetProperty("names", out var n) && n.ValueKind == JsonValueKind.Object ? n : default; string? Named(string part) => names.ValueKind == JsonValueKind.Object ? Text(names, part) : null;
   return new(key, directory, kind, weapon, tuple, Text(r, "name") ?? "Unnamed", Named("level"), Named("chroma"), standard, r.TryGetProperty("third_person", out var third) && third.ValueKind == JsonValueKind.True,
    Text(r, "game_version") ?? "", r.TryGetProperty("left_out", out var left) ? left.EnumerateArray().Select(p => p.GetProperty("part").GetString() ?? "").Where(p => p.Length > 0).ToArray() : [], hashes);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException) { return null; }
 }
 // One finished folder in full: every listed file is there and unchanged and nothing else is in it. Used once, when prepared skins are added.
 internal static async Task ValidateAsync(string directory, CancellationToken token)
 {
  var path = Path.Combine(directory, Record); if (Open(directory) is null) throw new InvalidDataException("A prepared skin is unfinished or of another format: " + Path.GetFileName(directory));
  using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false)); var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(path) };
  foreach (var row in json.RootElement.GetProperty("files").EnumerateArray())
  {
   var target = MapPreparationFiles.Relative(directory, row.GetProperty("path").GetString() ?? ""); await using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
   if (!named.Add(target) || stream.Length != row.GetProperty("bytes").GetInt64() || !MapPreparationFiles.SameSha(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), row.GetProperty("sha256").GetString()))
    throw new InvalidDataException("A prepared skin's file is listed twice or differs from its list: " + Path.GetFileName(target));
  }
  if (MapPreparationFiles.Tree(directory).FirstOrDefault(f => !named.Contains(f)) is { } extra) throw new InvalidDataException("A prepared skin's file is missing from its list: " + Path.GetFileName(extra));
 }
 static string Package(string path) { if (path.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)) path = path[6..]; var dot = path.LastIndexOf('.'); return dot > path.LastIndexOf('/') ? path[..dot] : path; }
 internal static bool SamePackage(string a, string b) => Package(a).Equals(Package(b), StringComparison.OrdinalIgnoreCase);
 // The game names the first colours of every skin "Standard", and the plain gun is a skin of that name too.
 static bool IsStandard(string asset) => asset.EndsWith("_Standard_PrimaryAsset", StringComparison.OrdinalIgnoreCase);
 internal static bool IsPlainGun(CosmeticAssetTuple tuple) => IsStandard(tuple.Skin);
 internal static int LevelNumber(string level) => LevelForm().Match(level) is { Success: true } m ? int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 0;
}

// What is shown for a recorded skin. Exact: the recorded skin, level and colours. PlainGun: the game shows the plain gun for it. The others are
// said in plain words wherever the weapon is named, because they are not what the player carried.
// DefaultKnife: the recorded knife is there, but not how it is held; the hands show the default one and the other players see the recorded one.
enum SkinMatch { Exact, PlainGun, StandardColours, OtherColours, OtherLevel, DefaultKnife, Missing }
sealed record ShownSkin(string? Key, SkinMatch Match)
{
 internal string? Note => Match switch
 {
  SkinMatch.StandardColours => "shown in the skin's standard colours", SkinMatch.OtherColours => "shown in other colours of the skin", SkinMatch.OtherLevel => "shown at another upgrade level of the skin", SkinMatch.DefaultKnife => "its animations are not prepared, default knife shown in the hands", SkinMatch.Missing => "skin not prepared, plain gun shown", _ => null
 };
}
static class SkinChoice
{
 // What the details of a match say about its weapon skins; null where every gun was a plain one.
 internal static string? Told(IReadOnlyCollection<ShownSkin> skins)
 {
  int Count(params SkinMatch[] kinds) => skins.Count(s => kinds.Contains(s.Match)); string Skins(int n) => n == 1 ? "1 weapon skin" : n + " weapon skins";
  int exact = Count(SkinMatch.Exact), near = Count(SkinMatch.StandardColours, SkinMatch.OtherColours, SkinMatch.OtherLevel), knives = Count(SkinMatch.DefaultKnife), missing = Count(SkinMatch.Missing); if (exact + near + knives + missing == 0) return null;
  var parts = new List<string>(); if (exact > 0) parts.Add(exact + " shown as recorded"); if (near > 0) parts.Add(near + " in another version of the same skin"); if (knives > 0) parts.Add(knives + " as the default knife in the hands, because " + (knives == 1 ? "its" : "their") + " animations are not prepared"); if (missing > 0) parts.Add(missing + " as the plain gun, because " + (missing == 1 ? "it is" : "they are") + " not prepared on this PC");
  return $"{Skins(exact + near + knives + missing)} in this match: {string.Join(", ", parts)}.";
 }
 // The recorded look itself is there. The plain gun can be prepared like a skin (its silencer or scope comes with it) and stays a plain gun.
 internal static ShownSkin Itself(CosmeticAssetTuple wanted) => new(wanted.Key, PreparedCosmetics.IsPlainGun(wanted) ? SkinMatch.PlainGun : SkinMatch.Exact);
 internal sealed record Candidate(string Key, CosmeticAssetTuple Tuple, bool StandardColours);
 // What a prepared skin lacks that is seen at once: its colours, or how a knife is held. Anything smaller stays in the skin's own record.
 internal static ShownSkin Honest(ShownSkin shown, PreparedCosmetics.Skin made, bool animationsFailed)
 {
  if (shown.Match == SkinMatch.PlainGun) return shown;
  if (made.Weapon == "Melee" && (animationsFailed || !made.Hashes.ContainsKey(PreparedCosmetics.Clips) || made.LeftOut.Contains("animation: idle (arms)"))) return shown with { Match = SkinMatch.DefaultKnife };
  return shown.Match == SkinMatch.Exact && !made.DefaultVariant && made.LeftOut.Contains("variant colours") ? shown with { Match = SkinMatch.StandardColours } : shown;
 }
 // The recorded combination, else the same skin and level in its standard colours, else the highest level of the same skin that is there
 // (standard colours first), else the plain gun. Never another skin, and never another colour while the standard one is there.
 internal static ShownSkin Choose(CosmeticAssetTuple wanted, bool plain, IReadOnlyCollection<Candidate> sameSkin)
 {
  if (sameSkin.Any(c => c.Key == wanted.Key)) return Itself(wanted);
  if (plain || PreparedCosmetics.IsPlainGun(wanted)) return new(null, SkinMatch.PlainGun);
  var family = sameSkin.Where(c => PreparedCosmetics.SamePackage(c.Tuple.Skin, wanted.Skin)).ToArray();
  if (family.Where(c => c.StandardColours && PreparedCosmetics.SamePackage(c.Tuple.Level, wanted.Level)).OrderBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault() is { } standard) return new(standard.Key, SkinMatch.StandardColours);
  var other = family.OrderByDescending(c => PreparedCosmetics.LevelNumber(c.Tuple.Level)).ThenByDescending(c => c.StandardColours).ThenByDescending(c => PreparedCosmetics.SamePackage(c.Tuple.Chroma, wanted.Chroma)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
  return other is null ? new(null, SkinMatch.Missing) : new(other.Key, PreparedCosmetics.SamePackage(other.Tuple.Level, wanted.Level) ? SkinMatch.OtherColours : SkinMatch.OtherLevel);
 }
}
