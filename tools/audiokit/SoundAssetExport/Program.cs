// Offline sound export from an installed game. The game folder is read-only input.
// Usage: SoundAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]
// Three job schemas:
//   sound-events-job/1  {schema, paths:["ShooterGame/Content/...uasset"], prefixes:["ShooterGame/Content/.../"], pattern:"<regular expression>", links:"<regular expression>", imports:true}
//       events.json: which sound events the objects of each package name, with the package's parent class. Packages are named, or are all
//       those below a folder whose path fits the pattern. links: also the packages that the properties whose place fits it name. imports: also every
//       sound event the package uses at all, which is where an event stands that only its functions play
//   sound-source-job/1  {schema, events:["Play_..."], banks:["Init"], starts:{"<sound id>":{file, offset, size}}, sizes:{"<group>":{all:{"<sound id>":size}, take:["<sound id>"]}},
//                        files:["<name>.wem", "<name>.bnk"]}
//       banks/<bank id>.bnk for every bank that holds one of the events or has one of the names, and sounds/<sound id>.wem for every sound whose
//       first bytes are kept in a bank, or whose exact size and place in the archive fit its group (see SizeMatch): all found among the unencrypted entries of the .pak files, which are known by their content only. "files" are read by
//       name; that needs the archive key, which is read as one line from standard input and is never written anywhere.
//   sound-render-job/1  {schema, sounds:{"<id>":{file, offset, size}}, clips:[{name, layers:[{sound, gain, delay, cents, loop}]}]}
//       clips/<name>.wav: the layers of each clip mixed to float32 at 48 kHz. A clip with a layer that loops keeps its silent end. Files are named relative to the output root.
// It never launches the game, uses the network or writes inside the installation; the game must be closed.
// Exit: 0 finished (single clips or files may be listed as failed), 1 nothing could be made, 2 arguments or refusal.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json.Linq;

static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        if (args.Length is not (5 or 6)) { Console.Error.WriteLine("Usage: SoundAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]"); return 2; }
        Bundle = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        { var path = Path.Combine(Bundle, name.Name + ".dll"); return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null; };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, name) =>
        {
            var path = Path.Combine(Bundle, Path.GetFileName(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll"));
            return File.Exists(path) ? NativeLibrary.Load(path) : IntPtr.Zero;
        };
        try { return Start(args); }
        catch (Exception error) { Console.Error.WriteLine("REFUSED: " + error.GetBaseException().Message); return 2; }
    }
    // Kept out of Main so the reader's types load only after the resolvers exist.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string[] args) => Exporter.Run(args);
}

static class Exporter
{
    const int MaxItems = 20_000;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly Regex NameRegex = new(@"\A[A-Za-z0-9_\-]+\z", RegexOptions.Compiled);
    static readonly Regex FileNameRegex = new(@"\A[A-Za-z0-9_\-]+\.(bnk|wem)\z", RegexOptions.Compiled);
    static readonly Regex NotifyRegex = new(@"[:.]([A-Za-z0-9_\-]+)'\z", RegexOptions.Compiled);
    static readonly Regex AkEventRegex = new(@"\AAkAudioEvent'(?:.*[:.])?([A-Za-z0-9_\-]+)'\z", RegexOptions.Compiled);
    static readonly Regex ImportNameRegex = new(@"\A[A-Za-z0-9_\-]{1,128}\z", RegexOptions.Compiled);
    static string Output = "", Root = "";

    static string Sha(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
    static uint NameId(string name) { var id = 2166136261u; foreach (var b in Encoding.UTF8.GetBytes(name.ToLowerInvariant())) id = unchecked(id * 16777619) ^ b; return id; }
    static string Inside(string folder, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(folder, relative));
        return !Path.IsPathRooted(relative) && path.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : throw new InvalidDataException("A file in the job lies outside its folder.");
    }
    static string Name(JsonElement value) => value.GetString() is { Length: > 0 and <= 128 } name && NameRegex.IsMatch(name) ? name : throw new InvalidDataException("A name in the job is not valid.");
    static string Game(JsonElement value)
    {
        var path = value.GetString() ?? ""; return path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) && path.Length <= 400 && !path.Contains('\\') && !path.Split('/').Any(p => p is "" or "." or "..") ? path : throw new InvalidDataException("A game path in the job is not valid.");
    }
    static JsonElement[] List(JsonElement job, string name) { if (!job.TryGetProperty(name, out var list)) return []; var rows = list.EnumerateArray().ToArray(); return rows.Length <= MaxItems ? rows : throw new InvalidDataException("The job is too long."); }
    static byte[] Unpack(byte[] packed, int size, string method) => method.Equals("Oodle", StringComparison.OrdinalIgnoreCase) ? Compression.Decompress(packed, size, CompressionMethod.Oodle) : throw new InvalidDataException("The archive uses another compression: " + method);
    static void Write(string relative, byte[] bytes) { var path = Inside(Output, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write); file.Write(bytes); }
    static void WriteText(string relative, object value) => Write(relative, new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(value, Indented)));

    public static int Run(string[] args)
    {
        var watch = Stopwatch.StartNew(); Root = Path.GetFullPath(args.Length == 6 ? args[5] : Directory.GetCurrentDirectory()); var prefix = Root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        var paks = Path.GetFullPath(args[1]); var mapping = Path.GetFullPath(args[2]); var jobPath = Path.GetFullPath(args[3]); Output = Path.GetFullPath(args[4]);
        if (!Output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        // Nothing is ever written at or below the folder that holds ShooterGame.
        var install = Path.GetFullPath(Path.Combine(paks, "..", "..", "..")).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (prefix.StartsWith(install, StringComparison.OrdinalIgnoreCase) || install.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output root and the game installation must be separate folders.");
        if (Directory.Exists(Output) || File.Exists(Output)) throw new IOException("The output already exists; an export is never overwritten.");
        if (Process.GetProcesses().Any(p => p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("The game is running; close it before an offline export.");
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        using var job = JsonDocument.Parse(File.ReadAllBytes(jobPath)); var schema = job.RootElement.GetProperty("schema").GetString(); Directory.CreateDirectory(Output); File.Copy(jobPath, Path.Combine(Output, "job.json"));
        var (made, rows) = schema switch
        {
            "sound-events-job/1" => Events(job.RootElement, paks, mapping),
            "sound-source-job/1" => Sources(job.RootElement, paks, mapping),
            "sound-render-job/1" => Render(job.RootElement),
            _ => throw new InvalidDataException("Unknown job schema."),
        };
        WriteText("export-results.json", new { Schema = "mvm-sound-export-1", JobSchema = schema, ToolSha256 = Sha(typeof(Exporter).Assembly.Location), ReaderSha256 = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll")), Made = made, Items = rows, NetworkEnabled = false, GameLaunched = false, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1) });
        Console.WriteLine($"made {made} of {rows.Count}"); return made > 0 ? 0 : 1;
    }

    static DefaultFileProvider Open(string mapping)
    {
        var empty = Path.Combine(Output, "empty-provider-root"); Directory.CreateDirectory(empty);
        var provider = new DefaultFileProvider(empty, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase) { OnDemandOptions = null, CustomEncryption = null, UseLazyPackageSerialization = false, MappingsContainer = new FileUsmapTypeMappingsProvider(mapping) };
        provider.Initialize(); return provider;
    }

    // Every sound event an object names, with the path of the property, so a fire sound can be told from an impact or a reload.
    static (int, List<object>) Events(JsonElement job, string paks, string mapping)
    {
        using var provider = Open(mapping);
        foreach (var path in Directory.GetFiles(paks, "*.utoc").Order(StringComparer.OrdinalIgnoreCase)) { using var stream = File.OpenRead(path); stream.Position = 80; if ((stream.ReadByte() & 2) == 0) provider.RegisterVfs(path); }
        provider.Mount(); var rows = new List<object>(); var made = 0;
        var folders = List(job, "prefixes").Select(p => p.GetString() ?? "").ToArray(); if (folders.Any(f => !f.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !f.EndsWith('/'))) throw new InvalidDataException("A folder in the job is not valid.");
        var fits = new Regex(job.TryGetProperty("pattern", out var p) ? p.GetString() ?? "" : @"\.uasset\z", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        var links = job.TryGetProperty("links", out var asked) ? new Regex(asked.GetString() ?? "", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)) : null; var imports = job.TryGetProperty("imports", out var all) && all.ValueKind == JsonValueKind.True;
        IEnumerable<string> listed = folders.Length == 0 ? [] : provider.Files.Values.Select(f => f.Path.Replace('\\', '/')).Select(f => f.StartsWith("../../../") ? f[9..] : f).Where(f => f.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && folders.Any(d => f.StartsWith(d, StringComparison.OrdinalIgnoreCase)) && fits.IsMatch(f)).Order(StringComparer.Ordinal);
        foreach (var path in List(job, "paths").Select(Game).Concat(listed).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxItems))
        {
            try
            {
                var package = provider.LoadPackage(path); var exports = package.GetExports().ToArray(); var found = new List<object>(); var marks = new List<object>(); var named = new List<object>(); string? parent = null;
                foreach (var export in exports)
                {
                    if (export is UStruct type && export.ExportType.EndsWith("GeneratedClass", StringComparison.Ordinal)) parent = type.SuperStruct?.ResolvedObject?.GetPathName();
                    var serialized = Newtonsoft.Json.JsonConvert.SerializeObject(export);
                    var hasEvent = serialized.Contains("AkAudioEvent'", StringComparison.Ordinal);
                    var hasNotifies = serialized.Contains("\"Notifies\"", StringComparison.Ordinal);
                    var hasLinks = links is not null && (serialized.Contains("\"ObjectPath\"", StringComparison.Ordinal) || serialized.Contains("\"AssetPathName\"", StringComparison.Ordinal));
                    if (!hasEvent && !hasNotifies && !hasLinks) continue;
                    var json = JToken.Parse(serialized);
                    // An animation says when each of its notifies runs; the notify, an object of its own, names the sound.
                    if (hasNotifies && json.SelectToken("Properties.Notifies") is JArray notifies)
                        foreach (var n in notifies) if (NotifyRegex.Match(n.SelectToken("Notify.ObjectName")?.ToString() ?? "") is { Success: true } called) marks.Add(new { Object = called.Groups[1].Value, Seconds = Math.Round(n.Value<double?>("LinkValue") ?? 0, 4) });
                    if (hasEvent)
                        foreach (var token in json.SelectTokens("..ObjectName"))
                            if (AkEventRegex.Match(token.ToString()) is { Success: true } match) found.Add(new { Object = export.Name, Type = export.ExportType, Property = token.Path, Event = match.Groups[1].Value, Package = ((token.Parent?.Parent as JObject)?["ObjectPath"])?.ToString() });
                    if (hasLinks)
                        foreach (var token in json.SelectTokens("..ObjectPath").Concat(json.SelectTokens("..AssetPathName")))
                            if (token.ToString() is { Length: > 1 and <= 300 } target && target[0] == '/' && links!.IsMatch(token.Path)) named.Add(new { Object = export.Name, Property = token.Path, Package = PackageOf(target) });
                }
                rows.Add(new { Path = path, Parent = parent, Events = found, Marks = marks, Links = named, Imports = imports ? Imported(package) : Array.Empty<string>() }); made++;
            }
            catch (Exception e) { rows.Add(new { Path = path, Error = e.GetBaseException().Message }); }
        }
        WriteText("events.json", new { Schema = "mvm-sound-events-1", Packages = rows }); return (made, [.. rows.Where(r => r.GetType().GetProperty("Error") is not null)]);
    }

    static string PackageOf(string target) { var dot = target.IndexOf('.', target.LastIndexOf('/') + 1); return dot < 0 ? target : target[..dot]; }
    // The sound events in the package's list of what it uses from others.
    static string[] Imported(IPackage package)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal); if (package is not IoPackage io) return [];
        foreach (var index in io.ImportMap)
            try { if (io.ResolveObjectIndex(index) is { } used && (used.Class?.Name.Text == "AkAudioEvent" || used.GetPathName().Contains("/WwiseAudio/Events/", StringComparison.OrdinalIgnoreCase)) && ImportNameRegex.IsMatch(used.Name.Text)) found.Add(used.Name.Text); }
            catch (Exception e) when (e is not IOException) { /* what cannot be resolved is no sound event this tool can name */ }
        return [.. found];
    }

    static (int, List<object>) Sources(JsonElement job, string paks, string mapping)
    {
        var wanted = List(job, "events").Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).GroupBy(NameId).ToDictionary(g => g.Key, g => g.First()); var named = List(job, "banks").Select(Name).Select(NameId).ToHashSet(); var found = new HashSet<uint>(); var files = List(job, "files").Select(Name2).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var starts = new Dictionary<string, (byte[] Start, string Id)>(); if (job.TryGetProperty("starts", out var list))
            foreach (var start in list.EnumerateObject())
            {
                using var from = File.OpenRead(Inside(Root, start.Value.GetProperty("file").GetString()!)); from.Position = start.Value.GetProperty("offset").GetInt64(); var bytes = new byte[Math.Clamp(start.Value.GetProperty("size").GetInt32(), 0, 1 << 22)]; from.ReadExactly(bytes);
                if (bytes.Length >= Known) starts.TryAdd(Convert.ToHexString(bytes.AsSpan(0, Known)), (bytes, uint.Parse(start.Name).ToString()));
            }
        var groups = new List<(string Name, Dictionary<string, long> All, HashSet<string> Take)>(); if (job.TryGetProperty("sizes", out var sizes))
            foreach (var group in sizes.EnumerateObject())
            {
                var all = group.Value.GetProperty("all").EnumerateObject().ToDictionary(s => uint.Parse(s.Name).ToString(), s => s.Value.GetInt64()); if (all.Count > MaxItems) throw new InvalidDataException("The job is too long.");
                groups.Add((group.Name, all, group.Value.GetProperty("take").EnumerateArray().Select(s => uint.Parse(s.GetString()!).ToString()).Where(all.ContainsKey).ToHashSet()));
            }
        var known = groups.SelectMany(g => g.All.Values).ToHashSet();
        var rows = new List<object>(); var made = 0; var written = new HashSet<string>(); var places = new Dictionary<string, Places>(); var before = job.TryGetProperty("entries", out var listed) ? JsonSerializer.Deserialize<Dictionary<string, Places>>(File.ReadAllBytes(Inside(Root, listed.GetString()!)))! : [];
        if (wanted.Count > 0 || starts.Count > 0 || named.Count > 0 || groups.Count > 0)
        {
            var pakPaths = Directory.GetFiles(paks, "*.pak").Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var perPak = new (Places? Own, List<object> Rows, int Made)[pakPaths.Length];
            var sync = new object();
            var claimed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var degree = Math.Clamp(Environment.ProcessorCount, 2, 8);
            Parallel.For(0, pakPaths.Length, new ParallelOptions { MaxDegreeOfParallelism = degree }, idx =>
            {
                var path = pakPaths[idx];
                int entries = 0, encrypted = 0, banks = 0, sounds = 0, pakMade = 0;
                string? problem = null;
                Places? own = null;
                var pakRows = new List<object>();
                var spots = new List<(int Place, long Size, PakEntry Entry)>();
                try
                {
                    using var pak = new PakEntries(path); var file = new FileInfo(path); var current = new Places(file.Length, file.LastWriteTimeUtc.Ticks, []);
                    foreach (var entry in before.TryGetValue(pak.Name, out var known_) && known_.Bytes == current.Bytes && known_.Written == current.Written ? pak.Walk(known_.At) : pak.Walk())
                    {
                        current.At.Add(entry.Offset); entries++; if (entry.Encrypted) { encrypted++; continue; } if (entry.Unpacked < Known || entry.Method > 0 && !pak.Method(entry).Equals("Oodle", StringComparison.OrdinalIgnoreCase)) continue;
                        byte[] head; try { head = pak.Head(entry, Unpack, Known); } catch (Exception e) when (e is not IOException) { continue; }
                        if (head.Length < Known) continue;
                        if (head.AsSpan(0, 4).SequenceEqual("RIFF"u8))
                        {
                            sounds++; if (known.Contains(entry.Unpacked)) spots.Add((entries, entry.Unpacked, entry)); if (starts.Count == 0 || !starts.TryGetValue(Convert.ToHexString(head.AsSpan(0, Known)), out var start) || entry.Unpacked < start.Start.Length || claimed.ContainsKey(start.Id)) continue;
                            var sound = pak.Content(entry, Unpack); if (!sound.AsSpan(0, start.Start.Length).SequenceEqual(start.Start)) continue;
                            if (!claimed.TryAdd(start.Id, 0)) continue;
                            Write($"sounds/{start.Id}.wem", sound); pakMade++; pakRows.Add(new { Sound = start.Id, Archive = pak.Name, Bytes = sound.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(sound)) });
                        }
                        else if (wanted.Count + named.Count > 0 && head.AsSpan(0, 4).SequenceEqual("BKHD"u8))
                        {
                            banks++; var bytes = pak.Content(entry, Unpack); var id = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)); var held = SoundMix.EventIds(bytes).Where(wanted.ContainsKey).ToArray(); if (held.Length == 0 && !named.Contains(id) || !claimed.TryAdd("bank " + id, 0)) continue;
                            lock (sync) found.UnionWith(held);
                            Write($"banks/{id}.bnk", bytes); pakMade++; pakRows.Add(new { Bank = id, Events = held.Select(e => wanted[e]).Order(StringComparer.Ordinal).ToArray(), Archive = pak.Name, Bytes = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
                        }
                    }
                    own = current;
                    foreach (var (name, all, take) in groups)
                        foreach (var (id, spot) in SizeMatch.Find(all, [.. spots.Select(s => (s.Place, s.Size))], entries).Where(f => take.Contains(f.Key) && !claimed.ContainsKey(f.Key)))
                        {
                            var sound = pak.Content(spots[spot].Entry, Unpack);
                            if (!claimed.TryAdd(id, 0)) continue;
                            Write($"sounds/{id}.wem", sound); pakMade++; pakRows.Add(new { Sound = id, Archive = pak.Name, Group = name, Bytes = sound.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(sound)) });
                        }
                }
                catch (Exception e) { problem = e.GetBaseException().Message; }
                pakRows.Add(new { Archive = Path.GetFileName(path), Entries = entries, Encrypted = encrypted, Banks = banks, Sounds = sounds, Error = problem });
                perPak[idx] = (own, pakRows, pakMade);
            });
            foreach (var key in claimed.Keys) written.Add(key);
            for (var i = 0; i < pakPaths.Length; i++)
            {
                if (perPak[i].Own is { } own) places[Path.GetFileName(pakPaths[i])] = own;
                made += perPak[i].Made;
                rows.AddRange(perPak[i].Rows);
            }
        }
        if (places.Count > 0) WriteText("entries.json", places);
        foreach (var name in wanted.Where(w => !found.Contains(w.Key)).Select(w => w.Value).Order(StringComparer.Ordinal)) rows.Add(new { Event = name, Error = "No readable sound bank holds this event." });
        foreach (var start in starts.Values.Where(v => !written.Contains(v.Id))) rows.Add(new { Sound = start.Id, Error = "The rest of this sound is not among the readable entries." });
        foreach (var id in groups.SelectMany(g => g.Take).Distinct().Where(i => !written.Contains(i))) rows.Add(new { Sound = id, Error = "No readable entry fits this sound." });
        if (files.Length > 0) made += Named(files, paks, mapping, rows);
        return (made, rows);
    }
    const int Known = 64;
    // Where the entries of an archive begin, for the next job that reads the same file.
    sealed record Places(long Bytes, long Written, List<long> At);
    static string Name2(JsonElement value) => value.GetString() is { Length: > 0 and <= 128 } name && FileNameRegex.IsMatch(name) ? name : throw new InvalidDataException("A file name in the job is not valid.");

    // Files by name: the archive's list is encrypted, so the person's own key opens it. The key stays in this function.
    static int Named(string[] files, string paks, string mapping, List<object> rows)
    {
        FAesKey key;
        try { var line = (Console.In.ReadLine() ?? "").Trim(); key = new FAesKey(line.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? "0x" + line[2..] : line); }
        catch (Exception) { throw new InvalidDataException("The archive key must be 64 hexadecimal digits."); }
        using var provider = Open(mapping); foreach (var path in Directory.GetFiles(paks, "*.pak").Order(StringComparer.OrdinalIgnoreCase)) provider.RegisterVfs(path);
        var opened = 0; try { provider.Mount(); opened = provider.SubmitKey(new FGuid(), key); } catch (Exception) { /* the message could repeat what was typed */ }
        if (opened == 0) throw new InvalidDataException("This archive key does not open the installed game's sound archives.");
        var made = 0; var places = provider.Files.Values.Select(f => f.Path).Where(p => p.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)).GroupBy(p => p[(p.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Order(StringComparer.OrdinalIgnoreCase).First(), StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            if (!places.TryGetValue(path, out var place) || !provider.TrySaveAsset(place, out var bytes) || bytes is null) { rows.Add(new { File = path, Error = "The game has no readable file of this name." }); continue; }
            Write("files/" + path, bytes); made++; rows.Add(new { File = path, Bytes = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
        }
        return made;
    }

    sealed class RefCount { public int Remaining; }
    static readonly int RenderThreads = int.TryParse(Environment.GetEnvironmentVariable("MVM_SOUND_THREADS"), out var set) ? Math.Clamp(set, 1, 16) : Math.Clamp(Environment.ProcessorCount, 2, 12);
    // Clips are rendered in parallel with a shared reference-counted decode cache so each Wwise sound is decoded once and evicted as soon as its last clip finishes.
    static (int, List<object>) Render(JsonElement job)
    {
        var clips = List(job, "clips"); var sounds = job.GetProperty("sounds");
        if (clips.Length == 0) return (0, []);
        var names = new string[clips.Length];
        var clipLayers = new JsonElement[clips.Length][];
        var clipSoundIds = new string[clips.Length][];
        var refCounts = new Dictionary<string, RefCount>(StringComparer.Ordinal);
        for (var i = 0; i < clips.Length; i++)
        {
            names[i] = Name(clips[i].GetProperty("name"));
            var layers = clips[i].GetProperty("layers").EnumerateArray().ToArray();
            clipLayers[i] = layers;
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var layer in layers)
            {
                var id = layer.GetProperty("sound").GetString()!;
                if (unique.Add(id))
                {
                    if (!refCounts.TryGetValue(id, out var box)) refCounts[id] = box = new RefCount();
                    box.Remaining++;
                }
            }
            clipSoundIds[i] = [.. unique];
        }
        var clipsDir = Inside(Output, "clips");
        Directory.CreateDirectory(clipsDir);
        var files = new ConcurrentDictionary<string, Lazy<byte[]>>(StringComparer.OrdinalIgnoreCase);
        var decoded = new ConcurrentDictionary<string, Lazy<(Sound? Sound, string? Problem)>>(StringComparer.Ordinal);
        var rows = new object[clips.Length];
        var made = 0;
        var degree = Math.Clamp(RenderThreads, 1, Math.Max(1, clips.Length));
        Parallel.For(0, clips.Length, new ParallelOptions { MaxDegreeOfParallelism = degree }, i =>
        {
            var name = names[i];
            var layers = clipLayers[i];
            try
            {
                if (layers.Length is < 1 or > 64) throw new InvalidDataException("A clip has no layers or too many.");
                var inputs = new (Sound Sound, double Gain, double Delay, double Cents)[layers.Length];
                var whole = false;
                for (var k = 0; k < layers.Length; k++)
                {
                    var l = layers[k];
                    inputs[k] = (Load(l.GetProperty("sound").GetString()!), l.GetProperty("gain").GetDouble(), l.GetProperty("delay").GetDouble(), l.GetProperty("cents").GetDouble());
                    if (l.TryGetProperty("loop", out var loop) && loop.ValueKind == JsonValueKind.True) whole = true;
                }
                var mix = SoundMix.Mix(inputs, whole);
                var peak = 0f;
                var samples = mix.Samples;
                for (var s = 0; s < samples.Length; s++) { var a = Math.Abs(samples[s]); if (a > peak) peak = a; }
                var path = Inside(Output, $"clips/{name}.wav");
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65_536)) SoundMix.WriteWave(file, mix);
                Interlocked.Increment(ref made);
                rows[i] = new { Clip = name, mix.Channels, mix.Frames, Peak = Math.Round(peak, 6), Layers = layers.Length };
            }
            catch (Exception e) { rows[i] = new { Clip = name, Error = e.GetBaseException().Message }; }
            finally
            {
                foreach (var id in clipSoundIds[i])
                    if (Interlocked.Decrement(ref refCounts[id].Remaining) == 0) decoded.TryRemove(id, out _);
            }
        });
        return (made, [.. rows]);

        Sound Load(string id)
        {
            var known = decoded.GetOrAdd(id, key => new Lazy<(Sound? Sound, string? Problem)>(() =>
            {
                try
                {
                    if (!sounds.TryGetProperty(key, out var place)) throw new InvalidDataException("the job does not say where it is");
                    var file = place.GetProperty("file").GetString()!;
                    var bytes = files.GetOrAdd(file, f => new(() => File.ReadAllBytes(Inside(Root, f)), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
                    return (WwiseSound.Decode(bytes.AsMemory(place.GetProperty("offset").GetInt32(), place.GetProperty("size").GetInt32())), null);
                }
                catch (Exception e) { return (null, e.GetBaseException().Message); }
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            return known.Sound ?? throw new InvalidDataException($"Sound {id}: {known.Problem}");
        }
    }
}
