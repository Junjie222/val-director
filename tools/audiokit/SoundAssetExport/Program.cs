// Offline sound export from an installed game. The game folder is read-only input.
// Usage: SoundAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]
//        SoundAssetExport <bundle> <paks> <mapping> --server <output-root>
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
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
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
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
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
    static readonly SearchValues<char> SpecialPathChars = SearchValues.Create(".'\"/[]() \t\n\r\f\b\\\u0085\u2028\u2029");
    static readonly ConcurrentDictionary<Type, bool> StructRefCache = new();
    static string Output = "", Root = "";
    static string? _toolSha, _readerSha;
    static string ToolSha => _toolSha ??= Sha(typeof(Exporter).Assembly.Location);
    static string ReaderSha => _readerSha ??= Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll"));
    static DefaultFileProvider? CachedEventsProvider;
    static string[]? CachedEventUassets;
    static Dictionary<string, PakRiffCache>? CachedPakRiffs;

    static bool IsValorantRunning() =>
        Process.GetProcesses().Any(p => p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase));

    static void ValidateRootAndInstall(string paks, string root, out string prefix)
    {
        Root = Path.GetFullPath(root);
        prefix = Root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        // Nothing is ever written at or below the folder that holds ShooterGame.
        var install = Path.GetFullPath(Path.Combine(paks, "..", "..", "..")).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (prefix.StartsWith(install, StringComparison.OrdinalIgnoreCase) || install.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The output root and the game installation must be separate folders.");
    }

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

    static (int Made, List<object> Rows, string Schema) ExecuteJob(string paks, string mapping, string jobPath, string outputPath, string prefix, bool serverMode)
    {
        Output = Path.GetFullPath(outputPath);
        if (!Output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        if (Directory.Exists(Output) || File.Exists(Output)) throw new IOException("The output already exists; an export is never overwritten.");
        using var job = JsonDocument.Parse(File.ReadAllBytes(jobPath));
        var schema = job.RootElement.GetProperty("schema").GetString() ?? throw new InvalidDataException("Unknown job schema.");
        Directory.CreateDirectory(Output);
        File.Copy(jobPath, Path.Combine(Output, "job.json"));
        var (made, rows) = schema switch
        {
            "sound-events-job/1" => Events(job.RootElement, paks, mapping, serverMode),
            "sound-source-job/1" => Sources(job.RootElement, paks, mapping, serverMode),
            "sound-render-job/1" => Render(job.RootElement, serverMode),
            _ => throw new InvalidDataException("Unknown job schema."),
        };
        return (made, rows, schema);
    }

    public static int Run(string[] args)
    {
        if (args.Length == 5 && args[3] == "--server")
            return RunServer(args[1], args[2], args[4]);
        var watch = Stopwatch.StartNew();
        var paks = Path.GetFullPath(args[1]); var mapping = Path.GetFullPath(args[2]); var jobPath = Path.GetFullPath(args[3]);
        ValidateRootAndInstall(paks, args.Length == 6 ? args[5] : Directory.GetCurrentDirectory(), out var prefix);
        if (IsValorantRunning()) throw new InvalidOperationException("The game is running; close it before an offline export.");
        var (made, rows, schema) = ExecuteJob(paks, mapping, jobPath, args[4], prefix, serverMode: false);
        WriteText("export-results.json", new { Schema = "mvm-sound-export-1", JobSchema = schema, ToolSha256 = ToolSha, ReaderSha256 = ReaderSha, Made = made, Items = rows, NetworkEnabled = false, GameLaunched = false, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1) });
        Console.WriteLine($"made {made} of {rows.Count}"); return made > 0 ? 0 : 1;
    }

    static int RunServer(string paksArg, string mappingArg, string rootArg)
    {
        var paks = Path.GetFullPath(paksArg);
        var mapping = Path.GetFullPath(mappingArg);
        ValidateRootAndInstall(paks, rootArg, out var prefix);
        if (IsValorantRunning()) throw new InvalidOperationException("The game is running; close it before an offline export.");
        Console.WriteLine("SERVER_READY {\"mountSeconds\": 0}");
        Console.Out.Flush();
        try
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var watch = Stopwatch.StartNew();
                try
                {
                    using var req = JsonDocument.Parse(line);
                    var reqRoot = req.RootElement;
                    if (reqRoot.TryGetProperty("cmd", out var cmdEl) && string.Equals(cmdEl.GetString(), "quit", StringComparison.OrdinalIgnoreCase))
                        break;
                    if (IsValorantRunning())
                    {
                        EmitJobDone(3, watch.Elapsed.TotalSeconds, "The game is running; close it before an offline export.");
                        continue;
                    }
                    var jobPath = Path.GetFullPath(reqRoot.GetProperty("job").GetString() ?? throw new InvalidDataException("Missing job path."));
                    var outPath = reqRoot.GetProperty("out").GetString() ?? throw new InvalidDataException("Missing output path.");
                    var (made, rows, schema) = ExecuteJob(paks, mapping, jobPath, outPath, prefix, serverMode: true);
                    WriteText("export-results.json", new { Schema = "mvm-sound-export-1", JobSchema = schema, ToolSha256 = ToolSha, ReaderSha256 = ReaderSha, Made = made, Items = rows, NetworkEnabled = false, GameLaunched = false, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1) });
                    Console.WriteLine($"made {made} of {rows.Count}");
                    EmitJobDone(made > 0 ? 0 : 1, watch.Elapsed.TotalSeconds, null);
                }
                catch (Exception ex)
                {
                    EmitJobDone(1, watch.Elapsed.TotalSeconds, ex.GetBaseException().Message);
                }
            }
            return 0;
        }
        finally
        {
            ReleaseEventsProvider();
            ReleasePakCache();
        }
    }

    static void EmitJobDone(int exit, double seconds, string? error)
    {
        Console.WriteLine("JOB_DONE " + JsonSerializer.Serialize(new { exit, seconds = Math.Round(seconds, 3), error }));
        Console.Out.Flush();
    }

    static DefaultFileProvider Open(string mapping)
    {
        var empty = Path.Combine(Output, "empty-provider-root"); Directory.CreateDirectory(empty);
        var provider = new DefaultFileProvider(empty, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase) { OnDemandOptions = null, CustomEncryption = null, UseLazyPackageSerialization = true, MappingsContainer = new FileUsmapTypeMappingsProvider(mapping) };
        provider.Initialize(); return provider;
    }

    static DefaultFileProvider AcquireEventsProvider(string paks, string mapping, bool serverMode)
    {
        if (serverMode && CachedEventsProvider is not null) return CachedEventsProvider;
        var provider = Open(mapping);
        try
        {
            foreach (var path in Directory.GetFiles(paks, "*.utoc").Order(StringComparer.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(path);
                stream.Position = 80;
                if ((stream.ReadByte() & 2) == 0) provider.RegisterVfs(path);
            }
            provider.Mount();
            if (serverMode)
            {
                CachedEventsProvider = provider;
                CachedEventUassets = null;
            }
            return provider;
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    static string[] BuildEventUassets(DefaultFileProvider provider) =>
        [.. provider.Files.Values
            .Select(f => f.Path.Replace('\\', '/'))
            .Select(f => f.StartsWith("../../../", StringComparison.Ordinal) ? f[9..] : f)
            .Where(f => f.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)];

    static void ReleaseEventsProvider()
    {
        if (CachedEventsProvider is null && CachedEventUassets is null) return;
        CachedEventsProvider?.Dispose();
        CachedEventsProvider = null;
        CachedEventUassets = null;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    static void ReleasePakCache()
    {
        if (CachedPakRiffs is null) return;
        CachedPakRiffs = null;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    // Every sound event an object names, with the path of the property, so a fire sound can be told from an impact or a reload.
    static (int, List<object>) Events(JsonElement job, string paks, string mapping, bool serverMode)
    {
        var provider = AcquireEventsProvider(paks, mapping, serverMode);
        try
        {
            var folders = List(job, "prefixes").Select(p => p.GetString() ?? "").ToArray(); if (folders.Any(f => !f.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !f.EndsWith('/'))) throw new InvalidDataException("A folder in the job is not valid.");
            var fits = new Regex(job.TryGetProperty("pattern", out var p) ? p.GetString() ?? "" : @"\.uasset\z", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            var links = job.TryGetProperty("links", out var asked) ? new Regex(asked.GetString() ?? "", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)) : null; var imports = job.TryGetProperty("imports", out var all) && all.ValueKind == JsonValueKind.True;
            IEnumerable<string> listed;
            if (folders.Length == 0)
            {
                listed = [];
            }
            else
            {
                var allUassets = serverMode ? (CachedEventUassets ??= BuildEventUassets(provider)) : BuildEventUassets(provider);
                listed = allUassets.Where(f => folders.Any(d => f.StartsWith(d, StringComparison.OrdinalIgnoreCase)) && fits.IsMatch(f));
            }
            var targetPaths = List(job, "paths").Select(Game).Concat(listed).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxItems).ToArray();
            var results = new object[targetPaths.Length];
            var errors = new bool[targetPaths.Length];
            var made = 0;
            var workerCount = Math.Clamp(Environment.ProcessorCount, 2, 12);

            void ProcessExport(UObject export, bool wantEvents, bool wantLinks, List<object> found, List<object> marks, List<object> named)
            {
                var exportType = export.ExportType;
                if (exportType is "Function" or "BodySetup" or "SkeletalBodySetup" or "NavCollision" or "Model" or "Polys") return;
                var anim = export as UAnimSequenceBase;
                var isAnim = anim is not null;
                if (export.Properties.Count == 0 && !isAnim) return;
                if (!wantEvents && !wantLinks && !isAnim) return;

                // An animation says when each of its notifies runs; the notify, an object of its own, names the sound.
                if (anim?.Notifies is { Length: > 0 } notifies)
                {
                    foreach (var n in notifies)
                    {
                        ResolvedObject? ro;
                        try { ro = n.Notify?.ResolvedObject; }
                        catch (Exception e) when (e is not IOException) { continue; }
                        if (ro is null) continue;
                        if (NotifyRegex.Match(ro.GetFullName(false)) is { Success: true } called)
                            marks.Add(new { Object = called.Groups[1].Value, Seconds = Math.Round((double)n.LinkValue, 4) });
                    }
                }

                if (!wantEvents && !wantLinks) return;
                WalkExportProperties(export, wantEvents, links, found, named);
            }

            void ProcessPackage(int idx)
            {
                var path = targetPaths[idx];
                try
                {
                    var package = provider.LoadPackage(path);
                    var pkgImports = imports ? Imported(package) : Array.Empty<string>();
                    var hasAkImport = imports ? pkgImports.Length > 0 : HasAkEventImport(package);
                    var wantLinks = links is not null;
                    string? parent = null;
                    var found = new List<object>(); var marks = new List<object>(); var named = new List<object>();

                    if (package is IoPackage io)
                    {
                        var exportMap = io.ExportMap;
                        var exportsLazy = io.ExportsLazy;
                        for (var i = 0; i < exportMap.Length; i++)
                        {
                            string? className = null;
                            try { className = io.ResolveObjectIndex(exportMap[i].ClassIndex)?.Name.Text; }
                            catch (Exception e) when (e is not IOException) { }
                            if (className is "Function" or "BodySetup" or "SkeletalBodySetup" or "NavCollision" or "Model" or "Polys") continue;
                            var isGenClass = className is not null && className.EndsWith("GeneratedClass", StringComparison.Ordinal);
                            var isAnimClass = className is not null && className.StartsWith("Anim", StringComparison.Ordinal);
                            if (!hasAkImport && !wantLinks && !isGenClass && !isAnimClass && !string.IsNullOrEmpty(className)) continue;
                            var export = exportsLazy[i].Value;
                            if (export is UStruct type && export.ExportType.EndsWith("GeneratedClass", StringComparison.Ordinal))
                                parent = type.SuperStruct?.ResolvedObject?.GetPathName();
                            ProcessExport(export, hasAkImport, wantLinks, found, marks, named);
                        }
                    }
                    else
                    {
                        foreach (var export in package.GetExports())
                        {
                            if (export is UStruct type && export.ExportType.EndsWith("GeneratedClass", StringComparison.Ordinal))
                                parent = type.SuperStruct?.ResolvedObject?.GetPathName();
                            ProcessExport(export, hasAkImport, wantLinks, found, marks, named);
                        }
                    }

                    results[idx] = new { Path = path, Parent = parent, Events = found, Marks = marks, Links = named, Imports = pkgImports };
                    Interlocked.Increment(ref made);
                }
                catch (Exception e)
                {
                    results[idx] = new { Path = path, Error = e.GetBaseException().Message };
                    errors[idx] = true;
                }
            }

            if (targetPaths.Length <= 1)
            {
                for (var idx = 0; idx < targetPaths.Length; idx++) ProcessPackage(idx);
            }
            else
            {
                Parallel.For(0, targetPaths.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(workerCount, targetPaths.Length) }, ProcessPackage);
            }

            var rows = new List<object>(results);
            var errorRows = new List<object>();
            for (var i = 0; i < results.Length; i++)
                if (errors[i]) errorRows.Add(results[i]);
            WriteText("events.json", new { Schema = "mvm-sound-events-1", Packages = rows });
            return (made, errorRows);
        }
        finally
        {
            if (!serverMode) provider.Dispose();
        }
    }

    static string PackageOf(string target) { var dot = target.IndexOf('.', target.LastIndexOf('/') + 1); return dot < 0 ? target : target[..dot]; }

    static string AppendPath(string parent, string name)
    {
        if (name.AsSpan().IndexOfAny(SpecialPathChars) >= 0)
        {
            var escaped = name.Contains('\'') || name.Contains('\\')
                ? name.Replace("\\", "\\\\").Replace("'", "\\'")
                : name;
            return $"{parent}['{escaped}']";
        }
        return parent.Length == 0 ? name : $"{parent}.{name}";
    }

    static string? ResolvedObjectPath(ResolvedObject ro)
    {
        var outer = ro;
        while (outer.Outer is { } parent) outer = parent;
        var basePath = outer.Name.Text;
        if (string.IsNullOrEmpty(basePath)) return null;
        return ro.ExportIndex >= 0 ? $"{basePath}.{ro.ExportIndex}" : basePath;
    }

    static bool CanTagContainRef(FPropertyTagType? tag) => tag is
        ObjectProperty or SoftObjectProperty or StructProperty or ArrayProperty or MapProperty or SetProperty
        or InterfaceProperty or DelegateProperty or MulticastDelegateProperty or OptionalProperty;

    static bool StructMayContainRef(Type type) => StructRefCache.GetOrAdd(type, static t => InspectTypeForRef(t, new HashSet<Type>()));

    static bool InspectTypeForRef(Type t, HashSet<Type> visited)
    {
        if (t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid)
            || t == typeof(DateTime) || t == typeof(TimeSpan) || t == typeof(FName) || t.Name == "FText")
            return false;
        if (t == typeof(FPackageIndex) || t == typeof(FSoftObjectPath) || t == typeof(ResolvedObject)
            || typeof(FPropertyTagType).IsAssignableFrom(t) || typeof(AbstractPropertyHolder).IsAssignableFrom(t)
            || t == typeof(FScriptStruct) || t == typeof(UScriptArray) || t == typeof(UScriptMap) || t == typeof(UScriptSet)
            || t == typeof(object))
            return true;
        if (t.IsArray) return InspectTypeForRef(t.GetElementType()!, visited);
        if (t.IsInterface) return true;
        if (!visited.Add(t)) return false;
        if (t.IsGenericType)
        {
            foreach (var arg in t.GetGenericArguments())
                if (InspectTypeForRef(arg, visited)) return true;
        }
        foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (InspectTypeForRef(f.FieldType, visited)) return true;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.GetIndexParameters().Length == 0 && InspectTypeForRef(p.PropertyType, visited)) return true;
        return false;
    }

    static void WalkExportProperties(UObject export, bool wantEvents, Regex? links, List<object> found, List<object> named)
    {
        var wantLinks = links is not null;
        var linkObjectPaths = wantLinks ? new List<object>() : null;
        var linkAssetPaths = wantLinks ? new List<object>() : null;

        void VisitResolved(ResolvedObject? ro, string path)
        {
            if (ro is null) return;
            if (wantEvents && ro.Class?.Name.Text == "AkAudioEvent")
            {
                var objName = ro.GetFullName(false);
                if (AkEventRegex.Match(objName) is { Success: true } match)
                    found.Add(new { Object = export.Name, Type = export.ExportType, Property = path + ".ObjectName", Event = match.Groups[1].Value, Package = ResolvedObjectPath(ro) });
            }
            if (wantLinks)
            {
                var objPathProp = path + ".ObjectPath";
                if (links!.IsMatch(objPathProp))
                {
                    var target = ResolvedObjectPath(ro);
                    if (target is { Length: > 1 and <= 300 } && target[0] == '/')
                        linkObjectPaths!.Add(new { Object = export.Name, Property = objPathProp, Package = PackageOf(target) });
                }
            }
        }

        void VisitIndex(FPackageIndex? index, string path)
        {
            if (index is null || index.IsNull) return;
            if (!wantEvents)
            {
                var objPathProp = path + ".ObjectPath";
                if (!links!.IsMatch(objPathProp)) return;
                ResolvedObject? ro;
                try { ro = index.ResolvedObject; }
                catch (Exception e) when (e is not IOException) { return; }
                if (ro is null) return;
                var target = ResolvedObjectPath(ro);
                if (target is { Length: > 1 and <= 300 } && target[0] == '/')
                    linkObjectPaths!.Add(new { Object = export.Name, Property = objPathProp, Package = PackageOf(target) });
                return;
            }
            ResolvedObject? resolved;
            try { resolved = index.ResolvedObject; }
            catch (Exception e) when (e is not IOException) { return; }
            VisitResolved(resolved, path);
        }

        void VisitSoftPath(FSoftObjectPath sop, string path)
        {
            if (!wantLinks) return;
            var assetProp = path + ".AssetPathName";
            if (!links!.IsMatch(assetProp)) return;
            var target = sop.AssetPathName.Text;
            if (target is { Length: > 1 and <= 300 } && target[0] == '/')
                linkAssetPaths!.Add(new { Object = export.Name, Property = assetProp, Package = PackageOf(target) });
        }

        void WalkJsonFallback(object value, string prefix)
        {
            var serialized = Newtonsoft.Json.JsonConvert.SerializeObject(value);
            var hasEv = wantEvents && serialized.Contains("AkAudioEvent'", StringComparison.Ordinal);
            var hasLk = wantLinks && (serialized.Contains("\"ObjectPath\"", StringComparison.Ordinal) || serialized.Contains("\"AssetPathName\"", StringComparison.Ordinal));
            if (!hasEv && !hasLk) return;
            var json = JToken.Parse(serialized);
            static string JoinPath(string pfx, string sub) => sub.Length == 0 ? pfx : (sub[0] == '[' ? pfx + sub : pfx + "." + sub);
            if (hasEv)
                foreach (var token in json.SelectTokens("..ObjectName"))
                    if (AkEventRegex.Match(token.ToString()) is { Success: true } match)
                        found.Add(new { Object = export.Name, Type = export.ExportType, Property = JoinPath(prefix, token.Path), Event = match.Groups[1].Value, Package = ((token.Parent?.Parent as JObject)?["ObjectPath"])?.ToString() });
            if (hasLk)
            {
                foreach (var token in json.SelectTokens("..ObjectPath"))
                    if (token.ToString() is { Length: > 1 and <= 300 } target && target[0] == '/' && JoinPath(prefix, token.Path) is var full && links!.IsMatch(full))
                        linkObjectPaths!.Add(new { Object = export.Name, Property = full, Package = PackageOf(target) });
                foreach (var token in json.SelectTokens("..AssetPathName"))
                    if (token.ToString() is { Length: > 1 and <= 300 } target && target[0] == '/' && JoinPath(prefix, token.Path) is var full && links!.IsMatch(full))
                        linkAssetPaths!.Add(new { Object = export.Name, Property = full, Package = PackageOf(target) });
            }
        }

        void WalkProperties(List<FPropertyTag> props, string prefix)
        {
            for (var i = 0; i < props.Count; i++)
            {
                var tag = props[i];
                if (!CanTagContainRef(tag.Tag)) continue;
                var name = tag.Name.Text ?? "";
                if (tag.ArrayIndex > 0) name = $"{name}[{tag.ArrayIndex}]";
                WalkTag(tag.Tag, AppendPath(prefix, name));
            }
        }

        void WalkTag(FPropertyTagType? tag, string path)
        {
            switch (tag)
            {
                case ObjectProperty op:
                    VisitIndex(op.Value, path);
                    break;
                case SoftObjectProperty sop:
                    VisitSoftPath(sop.Value, path);
                    break;
                case StructProperty sp:
                    if (sp.Value?.StructType is { } st)
                    {
                        if (st is FStructFallback fb)
                        {
                            if (fb.Properties.Count > 0) WalkProperties(fb.Properties, path);
                        }
                        else if (st is FSoftObjectPath softPath)
                        {
                            VisitSoftPath(softPath, path);
                        }
                        else if (StructMayContainRef(st.GetType()))
                        {
                            WalkJsonFallback(st, path);
                        }
                    }
                    break;
                case ArrayProperty ap:
                    if (ap.Value?.Properties is { Count: > 0 } arr)
                    {
                        FPropertyTagType? sample = null;
                        for (var k = 0; k < arr.Count; k++)
                            if (arr[k] is not null) { sample = arr[k]; break; }
                        if (sample is not null && CanTagContainRef(sample))
                            for (var i = 0; i < arr.Count; i++)
                                WalkTag(arr[i], $"{path}[{i}]");
                    }
                    break;
                case MapProperty mp:
                    if (mp.Value?.Properties is { Count: > 0 } map)
                    {
                        var idx = 0;
                        foreach (var kv in map)
                        {
                            if (CanTagContainRef(kv.Key)) WalkTag(kv.Key, $"{path}[{idx}].Key");
                            if (CanTagContainRef(kv.Value)) WalkTag(kv.Value, $"{path}[{idx}].Value");
                            idx++;
                        }
                    }
                    break;
                case SetProperty setp:
                    if (setp.Value?.Properties is { Count: > 0 } set)
                    {
                        FPropertyTagType? sample = null;
                        for (var k = 0; k < set.Count; k++)
                            if (set[k] is not null) { sample = set[k]; break; }
                        if (sample is not null && CanTagContainRef(sample))
                            for (var i = 0; i < set.Count; i++)
                                WalkTag(set[i], $"{path}[{i}]");
                    }
                    break;
                case InterfaceProperty ip:
                    VisitIndex(ip.Value?.Object, path);
                    break;
                case DelegateProperty dp:
                    VisitIndex(dp.Value?.Object, path + ".Object");
                    break;
                case MulticastDelegateProperty mdp:
                    if (mdp.Value?.InvocationList is { Length: > 0 } list)
                        for (var i = 0; i < list.Length; i++)
                            VisitIndex(list[i]?.Object, $"{path}[{i}].Object");
                    break;
                case OptionalProperty opt:
                    if (opt.Value is { } inner) WalkTag(inner, path);
                    break;
            }
        }

        if (export.Properties.Count > 0) WalkProperties(export.Properties, "Properties");
        if (wantEvents)
        {
            VisitResolved(export.Super, "Super");
            VisitResolved(export.Template, "Template");
        }
        if (wantLinks)
        {
            if (linkObjectPaths!.Count > 0) named.AddRange(linkObjectPaths);
            if (linkAssetPaths!.Count > 0) named.AddRange(linkAssetPaths);
        }
    }
    // Fast O(importCount) check whether an IoPackage imports any AkAudioEvent at all.
    static bool HasAkEventImport(IPackage package)
    {
        if (package is not IoPackage io) return true;
        foreach (var index in io.ImportMap)
            try { if (io.ResolveObjectIndex(index) is { } used && (used.Class?.Name.Text == "AkAudioEvent" || used.GetPathName().Contains("/WwiseAudio/Events/", StringComparison.OrdinalIgnoreCase))) return true; }
            catch (Exception e) when (e is not IOException) { }
        return false;
    }

    // The sound events in the package's list of what it uses from others.
    static string[] Imported(IPackage package)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal); if (package is not IoPackage io) return [];
        foreach (var index in io.ImportMap)
            try { if (io.ResolveObjectIndex(index) is { } used && (used.Class?.Name.Text == "AkAudioEvent" || used.GetPathName().Contains("/WwiseAudio/Events/", StringComparison.OrdinalIgnoreCase)) && ImportNameRegex.IsMatch(used.Name.Text)) found.Add(used.Name.Text); }
            catch (Exception e) when (e is not IOException) { /* what cannot be resolved is no sound event this tool can name */ }
        return [.. found];
    }

    static (int, List<object>) Sources(JsonElement job, string paks, string mapping, bool serverMode)
    {
        if (serverMode) ReleaseEventsProvider();
        var wanted = List(job, "events").Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).GroupBy(NameId).ToDictionary(g => g.Key, g => g.First()); var named = List(job, "banks").Select(Name).Select(NameId).ToHashSet(); var found = new HashSet<uint>(); var files = List(job, "files").Select(Name2).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (serverMode && files.Length > 0) throw new InvalidOperationException("Named key extraction is not supported in --server mode.");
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
            var perPak = new (Places? Own, List<object> Rows, int Made, PakRiffCache? Cache)[pakPaths.Length];
            var claimed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var canUseCache = serverMode && wanted.Count == 0 && named.Count == 0 && CachedPakRiffs is not null;
            var innerDegree = Math.Clamp(Environment.ProcessorCount, 4, 12);
            for (var idx = 0; idx < pakPaths.Length; idx++)
            {
                var path = pakPaths[idx];
                int entries = 0, encrypted = 0, banks = 0, sounds = 0, pakMade = 0;
                string? problem = null;
                Places? own = null;
                PakRiffCache? pakCache = null;
                var pakRows = new List<object>();
                var pakSync = new object();
                try
                {
                    var file = new FileInfo(path);
                    if (canUseCache
                        && CachedPakRiffs!.TryGetValue(path, out var cached)
                        && file.Exists
                        && file.Length == cached.Length
                        && file.LastWriteTimeUtc.Ticks == cached.LastWriteTicks)
                    {
                        entries = cached.TotalEntries;
                        encrypted = cached.EncryptedCount;
                        sounds = cached.Riffs.Count;
                        own = cached.Own;
                        pakCache = cached;
                        var spots = known.Count > 0 ? new List<(int Place, long Size, PakEntry Entry)>() : null;
                        var startMatches = starts.Count > 0 ? new List<(PakEntry Entry, byte[] Start, string Id)>() : null;
                        foreach (var riff in cached.Riffs)
                        {
                            if (spots is not null && known.Contains(riff.Entry.Unpacked))
                                spots.Add((riff.Place, riff.Entry.Unpacked, riff.Entry));
                            if (startMatches is not null && starts.TryGetValue(riff.Head64Hex, out var start) && riff.Entry.Unpacked >= start.Start.Length && !claimed.ContainsKey(start.Id))
                                startMatches.Add((riff.Entry, start.Start, start.Id));
                        }
                        List<(string GroupName, string Id, PakEntry Entry)>? groupMatches = null;
                        if (spots is { Count: > 0 } && groups.Count > 0)
                        {
                            var spotPairs = spots.Select(s => (s.Place, s.Size)).ToArray();
                            var seenGroupIds = new HashSet<string>(StringComparer.Ordinal);
                            foreach (var (name, all, take) in groups)
                            {
                                foreach (var (id, spot) in SizeMatch.Find(all, spotPairs, entries))
                                {
                                    if (!take.Contains(id) || claimed.ContainsKey(id) || !seenGroupIds.Add(id)) continue;
                                    (groupMatches ??= []).Add((name, id, spots[spot].Entry));
                                }
                            }
                        }
                        if ((startMatches is { Count: > 0 }) || (groupMatches is { Count: > 0 }))
                        {
                            using var pak = new PakEntries(path);
                            if (startMatches is { Count: > 0 })
                            {
                                void ExtractStart((PakEntry Entry, byte[] Start, string Id) item)
                                {
                                    if (claimed.ContainsKey(item.Id)) return;
                                    var sound = pak.ContentDirect(item.Entry, Unpack);
                                    if (!sound.AsSpan(0, item.Start.Length).SequenceEqual(item.Start)) return;
                                    if (!claimed.TryAdd(item.Id, 0)) return;
                                    Write($"sounds/{item.Id}.wem", sound);
                                    Interlocked.Increment(ref pakMade);
                                    var row = new { Sound = item.Id, Archive = pak.Name, Bytes = sound.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(sound)) };
                                    lock (pakSync) pakRows.Add(row);
                                }
                                if (startMatches.Count >= 2)
                                    Parallel.ForEach(startMatches, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(innerDegree, startMatches.Count) }, ExtractStart);
                                else
                                    ExtractStart(startMatches[0]);
                            }
                            if (groupMatches is { Count: > 0 })
                            {
                                void ExtractGroup((string GroupName, string Id, PakEntry Entry) item)
                                {
                                    if (claimed.ContainsKey(item.Id)) return;
                                    var sound = pak.ContentDirect(item.Entry, Unpack);
                                    if (!claimed.TryAdd(item.Id, 0)) return;
                                    Write($"sounds/{item.Id}.wem", sound);
                                    Interlocked.Increment(ref pakMade);
                                    var row = new { Sound = item.Id, Archive = pak.Name, Group = item.GroupName, Bytes = sound.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(sound)) };
                                    lock (pakSync) pakRows.Add(row);
                                }
                                if (groupMatches.Count >= 2)
                                    Parallel.ForEach(groupMatches, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(innerDegree, groupMatches.Count) }, ExtractGroup);
                                else
                                    ExtractGroup(groupMatches[0]);
                            }
                        }
                    }
                    else
                    {
                        var spots = new List<(int Place, long Size, PakEntry Entry)>();
                        var riffs = serverMode ? new List<CachedRiff>() : null;
                        using var pak = new PakEntries(path); var current = new Places(file.Length, file.LastWriteTimeUtc.Ticks, []);
                        var hasKnownOffsets = before.TryGetValue(pak.Name, out var known_) && known_.Bytes == current.Bytes && known_.Written == current.Written;
                        var sliceCount = hasKnownOffsets
                            ? (known_!.At.Count >= 256 ? Math.Min(innerDegree, known_.At.Count / 128) : 1)
                            : (pak.End >= (32L << 20) ? Math.Clamp((int)(pak.End / (48L << 20)), 2, innerDegree) : 1);

                        SliceResult RunSlice(Func<PakEntries.SliceReader, IEnumerable<(PakEntry Entry, byte[]? Head)>> walk)
                        {
                            var res = new SliceResult(serverMode);
                            using var reader = pak.CreateSliceReader(sliceCount > 1 ? 256 << 10 : 1 << 20);
                            var localPlace = 0;
                            foreach (var (entry, knownHead) in walk(reader))
                            {
                                if (res.FirstOffset < 0) res.FirstOffset = entry.Offset;
                                res.LastEnd = entry.Data + entry.Size;
                                res.At.Add(entry.Offset);
                                localPlace++;
                                if (entry.Encrypted) { res.Encrypted++; continue; }
                                if (entry.Unpacked < Known || entry.Method > 0 && !pak.Method(entry).Equals("Oodle", StringComparison.OrdinalIgnoreCase)) continue;
                                byte[] head;
                                if (knownHead is not null)
                                {
                                    head = knownHead;
                                }
                                else
                                {
                                    try { head = reader.Head(entry, Unpack, Known); }
                                    catch (Exception e) when (e is not IOException) { continue; }
                                }
                                if (head.Length < Known) continue;
                                if (head.AsSpan(0, 4).SequenceEqual("RIFF"u8))
                                {
                                    res.Sounds++;
                                    string? headHex = null;
                                    if (res.Riffs is not null)
                                    {
                                        headHex = Convert.ToHexString(head.AsSpan(0, Known));
                                        res.Riffs.Add(new CachedRiff(localPlace, entry, headHex));
                                    }
                                    if (known.Contains(entry.Unpacked)) res.Spots.Add((localPlace, entry.Unpacked, entry));
                                    if (starts.Count == 0 || !starts.TryGetValue(headHex ?? Convert.ToHexString(head.AsSpan(0, Known)), out var start) || entry.Unpacked < start.Start.Length || claimed.ContainsKey(start.Id)) continue;
                                    var sound = reader.Content(entry, Unpack);
                                    if (!sound.AsSpan(0, start.Start.Length).SequenceEqual(start.Start)) continue;
                                    res.MatchedStarts.Add((start.Id, sound));
                                }
                                else if (wanted.Count + named.Count > 0 && head.AsSpan(0, 4).SequenceEqual("BKHD"u8))
                                {
                                    res.Banks++;
                                    var bytes = reader.ContentFromHead(entry, head, Unpack);
                                    var id = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12));
                                    var held = SoundMix.EventIds(bytes).Where(wanted.ContainsKey).ToArray();
                                    if (held.Length == 0 && !named.Contains(id) || claimed.ContainsKey("bank " + id)) continue;
                                    res.MatchedBanks.Add((id, held, bytes));
                                }
                            }
                            return res;
                        }

                        var slices = new SliceResult[sliceCount];
                        if (hasKnownOffsets)
                        {
                            var totalOff = known_!.At.Count;
                            if (sliceCount == 1)
                            {
                                slices[0] = RunSlice(r => r.WalkOffsets(known_.At, 0, totalOff).Select(e => (e, (byte[]?)null)));
                            }
                            else
                            {
                                Parallel.For(0, sliceCount, new ParallelOptions { MaxDegreeOfParallelism = sliceCount }, s =>
                                {
                                    var from = (int)((long)s * totalOff / sliceCount);
                                    var to = (int)((long)(s + 1) * totalOff / sliceCount);
                                    slices[s] = RunSlice(r => r.WalkOffsets(known_.At, from, to).Select(e => (e, (byte[]?)null)));
                                });
                            }
                        }
                        else if (sliceCount == 1)
                        {
                            slices[0] = RunSlice(r => r.WalkRangeWithHeads(0, pak.End));
                        }
                        else
                        {
                            var startsAt = new long[sliceCount];
                            var endsAt = new long[sliceCount];
                            for (var s = 0; s < sliceCount; s++)
                            {
                                startsAt[s] = s * (pak.End / sliceCount);
                                endsAt[s] = s == sliceCount - 1 ? pak.End : (s + 1) * (pak.End / sliceCount);
                            }
                            Parallel.For(0, sliceCount, new ParallelOptions { MaxDegreeOfParallelism = sliceCount }, s =>
                                slices[s] = RunSlice(r => r.WalkRangeWithHeads(startsAt[s], endsAt[s])));
                            // Stitch boundary guarantee: if any spanning entry pushed past the next slice's first offset, re-walk that slice cleanly.
                            long cursor = 0;
                            for (var s = 0; s < sliceCount; s++)
                            {
                                if (slices[s].FirstOffset >= 0 && slices[s].FirstOffset < cursor)
                                    slices[s] = cursor < endsAt[s] ? RunSlice(r => r.WalkRangeWithHeads(cursor, endsAt[s])) : new SliceResult(serverMode);
                                if (slices[s].LastEnd > cursor) cursor = slices[s].LastEnd;
                            }
                        }

                        var basePlace = 0;
                        var winningStarts = new List<(string Id, byte[] Bytes)>();
                        var winningBanks = new List<(uint Id, uint[] Held, byte[] Bytes)>();
                        foreach (var slice in slices)
                        {
                            current.At.AddRange(slice.At);
                            encrypted += slice.Encrypted;
                            banks += slice.Banks;
                            sounds += slice.Sounds;
                            foreach (var (id, soundBytes) in slice.MatchedStarts)
                                if (claimed.TryAdd(id, 0)) winningStarts.Add((id, soundBytes));
                            foreach (var (id, held, bankBytes) in slice.MatchedBanks)
                                if (claimed.TryAdd("bank " + id, 0))
                                {
                                    found.UnionWith(held);
                                    winningBanks.Add((id, held, bankBytes));
                                }
                            if (riffs is not null && slice.Riffs is not null)
                                foreach (var r in slice.Riffs)
                                    riffs.Add(basePlace == 0 ? r : new CachedRiff(basePlace + r.Place, r.Entry, r.Head64Hex));
                            foreach (var sp in slice.Spots)
                                spots.Add((basePlace + sp.Place, sp.Size, sp.Entry));
                            basePlace += slice.At.Count;
                        }
                        if (winningStarts.Count > 0)
                        {
                            Directory.CreateDirectory(Inside(Output, "sounds"));
                            var startRows = new object[winningStarts.Count];
                            Parallel.For(0, winningStarts.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(innerDegree, winningStarts.Count) }, i =>
                            {
                                var (id, soundBytes) = winningStarts[i];
                                Write($"sounds/{id}.wem", soundBytes);
                                startRows[i] = new { Sound = id, Archive = pak.Name, Bytes = soundBytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(soundBytes)) };
                            });
                            pakMade += winningStarts.Count;
                            pakRows.AddRange(startRows);
                        }
                        if (winningBanks.Count > 0)
                        {
                            Directory.CreateDirectory(Inside(Output, "banks"));
                            var bankRows = new object[winningBanks.Count];
                            Parallel.For(0, winningBanks.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(innerDegree, winningBanks.Count) }, i =>
                            {
                                var (id, held, bankBytes) = winningBanks[i];
                                Write($"banks/{id}.bnk", bankBytes);
                                bankRows[i] = new { Bank = id, Events = held.Select(e => wanted[e]).Order(StringComparer.Ordinal).ToArray(), Archive = pak.Name, Bytes = bankBytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bankBytes)) };
                            });
                            pakMade += winningBanks.Count;
                            pakRows.AddRange(bankRows);
                        }
                        entries = basePlace;
                        own = current;
                        if (riffs is not null)
                            pakCache = new PakRiffCache(path, pak.Name, current.Bytes, current.Written, entries, encrypted, current, riffs);
                        if (spots.Count > 0 && groups.Count > 0)
                        {
                            var spotPairs = spots.Select(s => (s.Place, s.Size)).ToArray();
                            var groupMatches = new List<(string GroupName, string Id, PakEntry Entry)>();
                            var seenGroupIds = new HashSet<string>(StringComparer.Ordinal);
                            foreach (var (name, all, take) in groups)
                                foreach (var (id, spot) in SizeMatch.Find(all, spotPairs, entries))
                                    if (take.Contains(id) && !claimed.ContainsKey(id) && seenGroupIds.Add(id))
                                        groupMatches.Add((name, id, spots[spot].Entry));
                            void ExtractGroup((string GroupName, string Id, PakEntry Entry) item)
                            {
                                if (claimed.ContainsKey(item.Id)) return;
                                var sound = pak.ContentDirect(item.Entry, Unpack);
                                if (!claimed.TryAdd(item.Id, 0)) return;
                                Write($"sounds/{item.Id}.wem", sound);
                                Interlocked.Increment(ref pakMade);
                                var row = new { Sound = item.Id, Archive = pak.Name, Group = item.GroupName, Bytes = sound.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(sound)) };
                                lock (pakSync) pakRows.Add(row);
                            }
                            if (groupMatches.Count >= 2)
                                Parallel.ForEach(groupMatches, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(innerDegree, groupMatches.Count) }, ExtractGroup);
                            else if (groupMatches.Count == 1)
                                ExtractGroup(groupMatches[0]);
                        }
                    }
                }
                catch (Exception e) { problem = e.GetBaseException().Message; }
                pakRows.Add(new { Archive = Path.GetFileName(path), Entries = entries, Encrypted = encrypted, Banks = banks, Sounds = sounds, Error = problem });
                perPak[idx] = (own, pakRows, pakMade, pakCache);
            }
            foreach (var key in claimed.Keys) written.Add(key);
            var nextCache = serverMode ? new Dictionary<string, PakRiffCache>(StringComparer.OrdinalIgnoreCase) : null;
            for (var i = 0; i < pakPaths.Length; i++)
            {
                if (perPak[i].Own is { } own) places[Path.GetFileName(pakPaths[i])] = own;
                if (nextCache is not null && perPak[i].Cache is { } c) nextCache[c.PakPath] = c;
                made += perPak[i].Made;
                rows.AddRange(perPak[i].Rows);
            }
            if (nextCache is not null) CachedPakRiffs = nextCache;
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
    sealed record CachedRiff(int Place, PakEntry Entry, string Head64Hex);
    sealed record PakRiffCache(string PakPath, string PakName, long Length, long LastWriteTicks, int TotalEntries, int EncryptedCount, Places Own, List<CachedRiff> Riffs);
    sealed class SliceResult(bool keepRiffs)
    {
        public long FirstOffset = -1, LastEnd;
        public int Encrypted, Banks, Sounds;
        public readonly List<long> At = [];
        public readonly List<CachedRiff>? Riffs = keepRiffs ? [] : null;
        public readonly List<(int Place, long Size, PakEntry Entry)> Spots = [];
        public readonly List<(string Id, byte[] Bytes)> MatchedStarts = [];
        public readonly List<(uint Id, uint[] Held, byte[] Bytes)> MatchedBanks = [];
    }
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
    static readonly int RenderThreads = int.TryParse(Environment.GetEnvironmentVariable("MVM_SOUND_THREADS"), out var set) ? Math.Clamp(set, 1, 16) : Math.Clamp(Environment.ProcessorCount, 2, 16);
    // Clips are rendered in parallel with a shared reference-counted decode cache so each Wwise sound is decoded once and evicted as soon as its last clip finishes.
    static (int, List<object>) Render(JsonElement job, bool serverMode)
    {
        if (serverMode) { ReleaseEventsProvider(); ReleasePakCache(); }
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
