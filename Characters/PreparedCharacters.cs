using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// The bodies' animation library, the first-person weapons and the agents made on this PC from the installed game ("Agents and guns" in the
// Prepare window): packs/characters/generated-<id>/ with characters-manifest.json, body/, guns/ and agents/<Code>/. The agents are ordinary agent
// packs. The other two are used from here only where the app's own source-players and source-pov folders hold none. The newest set wins.
static class PreparedCharacters
{
 internal const string Manifest = "characters-manifest.json", Schema = "mvm-characters-1", Folder = "characters";
 static readonly object gate = new(); static (string? Root, bool Read) newest;
 // MVM_PREPARED_CHARACTERS_OFF=1 = only what the app brings.
 static string? Root
 {
  get
  {
   if (Environment.GetEnvironmentVariable("MVM_PREPARED_CHARACTERS_OFF") == "1") return null;
   lock (gate) { if (!newest.Read) newest = (Find(ReplayPacks.AssetRoots(AppContext.BaseDirectory)), true); return newest.Root; }
  }
 }
 // The folder with the body library (library-manifest.json) and with the first-person weapon library (pov-manifest.json); null = none made here.
 internal static string? Body => Part("body", "library-manifest.json");
 internal static string? Guns => Part("guns", "pov-manifest.json");
 // The spike, the defuser and what empty hands do (spike-manifest.json); null = this set was made without them.
 internal static string? Spike => Part("spike", SpikeLibrary.ManifestFile);
 static string? Part(string name, string file) => Root is { } root && File.Exists(Path.Combine(root, name, file)) ? Path.Combine(root, name) : null;
 internal static void Rediscover() { lock (gate) newest = default; }
 internal static string? Find(IEnumerable<string> packRoots)
 {
  string? best = null; var time = DateTime.MinValue;
  foreach (var root in packRoots)
   try
   {
    var folder = new DirectoryInfo(Path.Combine(root, Folder)); if (!folder.Exists) continue;
    foreach (var set in folder.EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
    {
     var manifest = new FileInfo(Path.Combine(set.FullName, Manifest));
     if (manifest.Exists && manifest.LastWriteTimeUtc > time) { best = set.FullName; time = manifest.LastWriteTimeUtc; }
    }
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* a pack root can disappear between scans */ }
  return best;
 }
 // Before a finished set is added: every file it names is there and unchanged, nothing else is in the folder, and the app's own readers accept
 // each agent pack. Returns the agents it holds and the ones the run left out.
 internal static async Task<(int Agents, string[] Missing)> ValidateAsync(string root, string build, CancellationToken token)
 {
  var path = Path.Combine(root, Manifest); if (new FileInfo(path).Length > 16 << 20) throw new InvalidDataException("The list of prepared agents and guns is too large.");
  using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false)); var m = document.RootElement;
  if (m.GetProperty("schema").GetString() != Schema || m.GetProperty("game_version").GetString() != build) throw new InvalidDataException("The prepared agents and guns belong to another game version or format.");
  var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(path) };
  foreach (var file in m.GetProperty("files").EnumerateArray())
  {
   var target = MapPreparationFiles.Relative(root, file.GetProperty("path").GetString() ?? "");
   await using var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
   if (!named.Add(target) || stream.Length != file.GetProperty("bytes").GetInt64() || !MapPreparationFiles.SameSha(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), file.GetProperty("sha256").GetString()))
    throw new InvalidDataException("A prepared file is listed twice or differs from its list: " + Path.GetFileName(target));
  }
  if (MapPreparationFiles.Tree(root).FirstOrDefault(f => !named.Contains(f)) is { } extra) throw new InvalidDataException("A prepared file is missing from its list: " + Path.GetFileName(extra));
  Check(Path.Combine(root, "body", "library-manifest.json"), "mvm-body-library-1").Dispose(); Check(Path.Combine(root, "guns", "pov-manifest.json"), "mvm-pov-rigs-1").Dispose();
  // The weapon sight is optional; a set without it names it under guns_left_out.
  var sights = Path.Combine(root, "guns", "sights", "sight-manifest.json"); if (File.Exists(sights)) Check(sights, "mvm-pov-sights-1").Dispose();
  // So is the spike: a set without it names it in the same list.
  if (Directory.Exists(Path.Combine(root, "spike"))) { Check(Path.Combine(root, "spike", SpikeLibrary.ManifestFile), SpikeLibrary.Schema).Dispose(); SpikeLibrary.Read(Path.Combine(root, "spike")).Document.Dispose(); }
  var agents = m.GetProperty("agents").EnumerateArray().Select(a => a.GetString() ?? "").ToArray(); if (agents.Length == 0) throw new InvalidDataException("No agent was prepared.");
  foreach (var agent in agents)
  {
   var folder = MapPreparationFiles.Relative(root, "agents/" + agent); using var pack = Check(Path.Combine(folder, "agents-manifest.json"), "mvm-agent-pack-1");
   ReplayPacks.ValidateAgentEntries(pack.RootElement, folder);
   if (pack.RootElement.GetProperty("players").GetArrayLength() != 1 || pack.RootElement.GetProperty("pov").GetArrayLength() != 1) throw new InvalidDataException("A prepared agent lacks its body or its arms: " + agent);
  }
  var parts = m.TryGetProperty("guns_left_out", out var left) ? left.EnumerateArray().Select(p => p.GetProperty("part").GetString() ?? "").ToArray() : [];
  return (agents.Length, [.. m.GetProperty("left_out").EnumerateArray().Select(a => a.GetProperty("code").GetString() ?? ""), .. parts]);
  static JsonDocument Check(string file, string schema)
  {
   var read = JsonDocument.Parse(File.ReadAllBytes(file)); if (read.RootElement.GetProperty("schema").GetString() == schema) return read;
   read.Dispose(); throw new InvalidDataException("A prepared library has an unknown format: " + Path.GetFileName(file));
  }
 }
}
