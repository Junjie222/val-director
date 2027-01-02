// Offline adapter for mapkit. Only explicit local jobs; no keys, network, game launch or archive writes.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;

internal static class Program
{
    public static string Bundle = "";
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test") return JobSpec.SelfTest();
        if (args.Length == 2 && args[0] == "--validate-job")
        {
            try { Console.WriteLine(JsonSerializer.Serialize(JobSpec.Read(args[1]), JsonTools.Indented)); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); return 2; }
        }
        if (args.Length != 6)
        {
            Console.Error.WriteLine("Usage: AgentAssetExport <bundle> <paks> <usmap> <job.json> <NEW-output> <output-root>");
            Console.Error.WriteLine("       AgentAssetExport <bundle> <paks> <usmap> --batch <batch.json> <output-root>");
            Console.Error.WriteLine("       AgentAssetExport --validate-job <job.json> | --self-test");
            return 2;
        }
        Bundle = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(Bundle, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
        {
            var path = Path.Combine(Bundle, Path.GetFileName(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll"));
            return File.Exists(path) ? NativeLibrary.Load(path) : IntPtr.Zero;
        };
        return Start(args).GetAwaiter().GetResult();
    }

    // External dependency types are first JIT-loaded after the bundle resolvers are registered.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> Start(string[] args) => args[3] == "--batch" ? Adapter.RunBatch(args) : Adapter.Run(args);
}

internal static class JsonTools
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    public static string Sha(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); }
    public static bool Under(string path, string root) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

internal sealed record BatchJobEntry(string Job, string Out);
internal static class BatchSpec
{
    public static BatchJobEntry[] Read(string path) => Parse(File.ReadAllText(path));
    public static BatchJobEntry[] Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "mvm-exporter-batch/1")
            throw new InvalidDataException("Unknown batch schema.");
        var entries = root.GetProperty("jobs").EnumerateArray().Select(entry =>
        {
            var job = entry.GetProperty("job").GetString();
            var outDir = entry.GetProperty("out").GetString();
            if (string.IsNullOrWhiteSpace(job) || string.IsNullOrWhiteSpace(outDir))
                throw new InvalidDataException("Batch job entry requires non-empty 'job' and 'out' paths.");
            return new BatchJobEntry(Path.GetFullPath(job), Path.GetFullPath(outDir));
        }).ToArray();
        if (entries.Length is < 1 or > 512)
            throw new InvalidDataException("Batch must contain 1..512 jobs.");
        if (entries.Select(e => e.Out).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new InvalidDataException("Duplicate batch output directories are refused.");
        return entries;
    }
}

internal sealed record JobItem(string Kind, string Path, bool Materials, bool MaterialProperties, bool Textures, bool Metadata, bool RebaseGeometry, bool Inherited = false);
internal static class JobSpec
{
    public static string? EngineTextureObject(string package) => package switch
    {
        "Engine/Content/EngineMaterials/BaseFlattenNormalMap.uasset" => "/Engine/EngineMaterials/BaseFlattenNormalMap.BaseFlattenNormalMap",
        "Engine/Content/EngineMaterials/DefaultDiffuse.uasset" => "/Engine/EngineMaterials/DefaultDiffuse.DefaultDiffuse",
        _ => null
    };
    public static JobItem[] Read(string path) => Parse(File.ReadAllText(path));
    public static JobItem[] Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "agent-asset-export-job/1") throw new InvalidDataException("Unknown job schema.");
        var result = root.GetProperty("items").EnumerateArray().Select(item =>
        {
            var kind = item.GetProperty("kind").GetString() ?? "";
            if (kind is not ("metadata" or "export" or "static_mesh" or "material_instance" or "material" or "texture"))
                throw new InvalidDataException("Unsupported explicit item kind: " + kind);
            var path = ValidatePackage(item.GetProperty("path").GetString() ?? "", kind == "static_mesh", kind == "texture");
            bool Flag(string name, bool fallback)
            {
                if (!item.TryGetProperty(name, out var value)) return fallback;
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException(name + " must be a boolean.");
                return value.GetBoolean();
            }
            var spec = new JobItem(kind, path, Flag("materials", true), Flag("materialProperties", true), Flag("textures", true),
                Flag("metadata", kind == "metadata"), Flag("rebaseGeometry", false), Flag("inherited", false));
            if (spec.RebaseGeometry && (spec.Kind != "static_mesh" || !path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) ||
                spec.Materials || spec.MaterialProperties || spec.Metadata))
                throw new InvalidDataException("Geometry rebasing requires a geometry-only game static mesh.");
            return spec;
        }).ToArray();
        if (result.Length is < 1 or > 256) throw new InvalidDataException("Job must contain 1..256 explicit items.");
        if (result.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length) throw new InvalidDataException("Duplicate explicit package paths are refused.");
        if (result.Any(i => EngineTextureObject(i.Path) is not null) && result.Any(i => EngineTextureObject(i.Path) is null || !i.Metadata))
            throw new InvalidDataException("An engine texture job must contain only the explicit textures with metadata.");
        return result;
    }

    public static string ValidatePackage(string path, bool allowBasicShape = false, bool allowEngineTexture = false)
    {
        path = path.Replace('\\', '/');
        var basicShape = allowBasicShape && System.Text.RegularExpressions.Regex.IsMatch(path, @"^Engine/Content/BasicShapes/(Plane|Cube|Sphere|Cylinder|Cone)\.uasset$");
        if ((!path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) && !basicShape && !(allowEngineTexture && EngineTextureObject(path) is not null)) || !path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
            || path.Split('/').Any(segment => segment is ".." or "." or "") || path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new InvalidDataException("Invalid explicit package path: " + path);
        return path;
    }

    public static string? PackageOf(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var path = reference.Split('.')[0];
        if (path.StartsWith("/Game/", StringComparison.Ordinal)) path = "ShooterGame/Content/" + path[6..];
        if (!path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal)) return null;
        return ValidatePackage(path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) ? path : path + ".uasset");
    }

    public static int SelfTest()
    {
        const string mesh = "ShooterGame/Content/Maps/Test/SM_Test.uasset";
        var explicitMesh = Parse("{\"schema\":\"agent-asset-export-job/1\",\"items\":[{\"kind\":\"static_mesh\",\"path\":\"" + mesh + "\",\"materials\":false,\"materialProperties\":false}]}")[0];
        if (explicitMesh.Materials || explicitMesh.MaterialProperties || !explicitMesh.Textures || explicitMesh.RebaseGeometry) throw new Exception("Geometry-only option parse failed.");
        var rebasedMesh = Parse("{\"schema\":\"agent-asset-export-job/1\",\"items\":[{\"kind\":\"static_mesh\",\"path\":\"" + mesh + "\",\"materials\":false,\"materialProperties\":false,\"rebaseGeometry\":true}]}")[0];
        var instance = Parse("{\"schema\":\"agent-asset-export-job/1\",\"items\":[{\"kind\":\"material_instance\",\"path\":\"" + mesh + "\",\"inherited\":true}]}")[0];
        if (!instance.Inherited || rebasedMesh.Inherited) throw new Exception("Inherited values option parse failed.");
        if (!rebasedMesh.RebaseGeometry) throw new Exception("Geometry rebase option parse failed.");
        foreach (var kind in new[] { "metadata", "export", "static_mesh", "material_instance", "material", "texture" })
            if (Parse("{\"schema\":\"agent-asset-export-job/1\",\"items\":[{\"kind\":\"" + kind + "\",\"path\":\"" + mesh + "\"}]}")[0].Kind != kind) throw new Exception("Kind parse failed.");
        foreach (var invalid in new[] { "/Game/Maps/Test", "ShooterGame/Content/../Secret.uasset", "Engine/Content/Foo.uasset", "ShooterGame/Content/A:bad.uasset" })
        {
            try { ValidatePackage(invalid); throw new Exception("Accepted invalid package path: " + invalid); }
            catch (InvalidDataException) { }
        }
        if (PackageOf("/Game/Maps/Test/MI_Test.3") != "ShooterGame/Content/Maps/Test/MI_Test.uasset" || PackageOf("/Engine/BasicShapes/Cube.Cube") is not null)
            throw new Exception("Parent reference conversion failed.");
        foreach (var shape in new[] { "Plane", "Cube", "Sphere", "Cylinder", "Cone" }) ValidatePackage("Engine/Content/BasicShapes/" + shape + ".uasset", true);
        try { ValidatePackage("Engine/Content/BasicShapes/Other.uasset", true); throw new Exception("Accepted arbitrary engine asset."); } catch (InvalidDataException) { }
        ValidatePackage("Engine/Content/EngineMaterials/BaseFlattenNormalMap.uasset", allowEngineTexture: true);
        ValidatePackage("Engine/Content/EngineMaterials/DefaultDiffuse.uasset", allowEngineTexture: true);
        try { ValidatePackage("Engine/Content/EngineMaterials/DefaultDiffuse.uasset"); throw new Exception("Accepted unapproved engine diffuse."); } catch (InvalidDataException) { }
        try { ValidatePackage("Engine/Content/EngineMaterials/OtherNormal.uasset", allowEngineTexture: true); throw new Exception("Accepted arbitrary engine texture."); } catch (InvalidDataException) { }
        // Batch manifest schema validation
        var batch = BatchSpec.Parse("{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[{\"job\":\"a.json\",\"out\":\"out-a\"},{\"job\":\"b.json\",\"out\":\"out-b\"}]}");
        if (batch.Length != 2) throw new Exception("Batch parse failed.");
        foreach (var badBatch in new[] {
            "{\"schema\":\"other\",\"jobs\":[{\"job\":\"a.json\",\"out\":\"out-a\"}]}",
            "{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[]}",
            "{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[{\"job\":\"a.json\",\"out\":\"out-a\"},{\"job\":\"b.json\",\"out\":\"out-a\"}]}"
        })
        {
            try { BatchSpec.Parse(badBatch); throw new Exception("Accepted invalid batch: " + badBatch); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS: job kinds, geometry-only flags, explicit game/engine-shape boundary, batch manifest and parent reference conversion (no game assets read).");
        return 0;
    }
}

internal sealed record OutputRow(string Path, string Sha256, long Bytes);
internal sealed record ContainerStamp(string Name, string Path, string TocSha256, long TocBytes, DateTime TocLastWriteUtc, int TocVersion, int TocFlags, long? UcasBytes, DateTime? UcasLastWriteUtc);
internal sealed class ItemRow
{
    public required string Kind { get; init; }
    public required string Path { get; init; }
    public bool Passed { get; set; }
    public string? Error { get; set; }
    public double Seconds { get; set; }
    public int Objects { get; set; }
    public List<string> MaterialChains { get; } = [];
    public List<string> Warnings { get; } = [];
}

internal sealed record BatchJobResult(int Index, string Job, string Out, int ExitCode, bool Passed, double Seconds, string? Error);

internal static class Adapter
{
    private static readonly Dictionary<string, string> BatchPropertiesCache = new(StringComparer.OrdinalIgnoreCase);
    private static bool ValorantRunning() => NativeSafety.GameRunning();

    private static (DefaultFileProvider Provider, List<ContainerStamp> Stamps, List<string> Encrypted, int Mounted, int Indexed) MountProvider(string paks, string mapping, string emptyRoot)
    {
        var stamps = new List<ContainerStamp>();
        var encrypted = new List<string>();
        // Every unencrypted IoStore container in the folder is checked and mounted; encrypted ones are left closed and recorded. No .pak files or encryption-key APIs are used.
        foreach (var path in Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (TryReadStamp(path, out var stamp) && stamp is not null) stamps.Add(stamp);
            else encrypted.Add(Path.GetFileName(path));
        }
        if (!stamps.Any(s => s.Name.Equals("global.utoc", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("REFUSED: missing readable global.utoc container.");
        Directory.CreateDirectory(emptyRoot);
        var provider = new DefaultFileProvider(emptyRoot, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase);
        try
        {
            provider.OnDemandOptions = null;
            provider.CustomEncryption = null;
            provider.UseLazyPackageSerialization = false;
            provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
            provider.Initialize();
            foreach (var stamp in stamps) provider.RegisterVfs(stamp.Path);
            var mounted = provider.Mount();
            if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0 || provider.GlobalData is null)
                throw new InvalidDataException("REFUSED: unexpected encryption keys or missing global metadata.");
            CUE4Parse_Conversion.Textures.TextureDecoder.UseAssetRipperTextureDecoder = true;
            return (provider, stamps, encrypted, mounted, provider.Files.Count);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    private static bool ContainersMetadataUnchanged(List<ContainerStamp> stamps)
    {
        if (stamps.Count == 0) return false;
        foreach (var before in stamps)
        {
            var info = new FileInfo(before.Path);
            var ucas = new FileInfo(Path.ChangeExtension(before.Path, ".ucas"));
            if (!info.Exists || !ucas.Exists || info.Length != before.TocBytes || info.LastWriteTimeUtc != before.TocLastWriteUtc
                || ucas.Length != before.UcasBytes || ucas.LastWriteTimeUtc != before.UcasLastWriteUtc)
                return false;
        }
        return true;
    }

    private static bool ContainersShaUnchanged(List<ContainerStamp> stamps) =>
        stamps.Count > 0 && stamps.All(before => TryReadStamp(before.Path, out var after) && before == after);

    public static async Task<int> Run(string[] args)
    {
        var started = DateTime.UtcNow;
        var watch = Stopwatch.StartNew();
        string root, paks, mapping, jobPath, output;
        JobItem[] items;
        try
        {
            root = Path.GetFullPath(args[5]);
            paks = Path.GetFullPath(args[1]); mapping = Path.GetFullPath(args[2]); jobPath = Path.GetFullPath(args[3]); output = Path.GetFullPath(args[4]);
            if (!Directory.Exists(root)) throw new InvalidDataException("Expected an existing explicit output root.");
            if (!JsonTools.Under(output, root)) throw new InvalidDataException("Local path escaped repository: " + output);
            if (Directory.Exists(output) || File.Exists(output)) { Console.Error.WriteLine("Output exists; refusing"); return 2; }
            if (ValorantRunning()) { Console.Error.WriteLine("REFUSED: a VALORANT process is running"); return 3; }
            if (!NativeSafety.OutputAllowed(output, paks, Program.Bundle))
            { Console.Error.WriteLine("REFUSED: output must be outside the game install and dependency bundle without reparse points"); return 4; }
            if (!Directory.Exists(paks) || !File.Exists(mapping)) throw new InvalidDataException("Missing archive directory or mapping file.");
            items = JobSpec.Read(jobPath);
        }
        catch (Exception error) { Console.Error.WriteLine("Invalid input: " + error.GetBaseException().Message); return 2; }
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        Directory.CreateDirectory(output);
        var mappingSha = JsonTools.Sha(mapping);
        DefaultFileProvider? provider = null;
        var stamps = new List<ContainerStamp>();
        var encrypted = new List<string>();
        var mounted = -1;
        var indexed = -1;
        var enumerated = false;
        try
        {
            (provider, stamps, encrypted, mounted, indexed) = MountProvider(paks, mapping, Path.Combine(output, "empty-provider-root"));
            enumerated = true;
            var ready = GC.GetTotalMemory(true);
            return await ExecuteJob(provider, root, mappingSha, jobPath, output, items, stamps, encrypted, mounted, indexed, ready, started, watch, fullShaCheck: true);
        }
        catch (Exception error)
        {
            var fatal = error.GetBaseException().Message;
            var exitCode = fatal.Contains("REFUSED", StringComparison.Ordinal) || fatal.Contains("Encrypted", StringComparison.Ordinal) ? 6 : 1;
            Console.Error.WriteLine(fatal);
            var unchanged = enumerated && ContainersShaUnchanged(stamps);
            if (!unchanged) { fatal += "; Source archive metadata changed or was not fully verified."; exitCode = 6; }
            if (ValorantRunning()) { fatal += "; REFUSED: a VALORANT process is running at completion."; exitCode = 3; }
            var rows = items.Select(item => new ItemRow { Kind = item.Kind, Path = item.Path, Passed = false, Error = fatal }).ToList();
            WriteProvenance(output, root, mappingSha, jobPath, items, rows, stamps, encrypted, mounted, indexed, unchanged, started, watch.Elapsed.TotalSeconds, exitCode, fatal);
            return exitCode;
        }
        finally
        {
            provider?.Dispose();
        }
    }

    public static async Task<int> RunBatch(string[] args)
    {
        var batchWatch = Stopwatch.StartNew();
        string root, paks, mapping, batchPath;
        BatchJobEntry[] entries;
        JobItem[][] parsedJobs;
        try
        {
            root = Path.GetFullPath(args[5]);
            paks = Path.GetFullPath(args[1]);
            mapping = Path.GetFullPath(args[2]);
            batchPath = Path.GetFullPath(args[4]);
            if (!Directory.Exists(root)) throw new InvalidDataException("Expected an existing explicit output root.");
            if (!Directory.Exists(paks) || !File.Exists(mapping)) throw new InvalidDataException("Missing archive directory or mapping file.");
            if (!File.Exists(batchPath)) throw new InvalidDataException("Batch manifest file does not exist: " + batchPath);
            if (ValorantRunning()) { Console.Error.WriteLine("REFUSED: a VALORANT process is running"); return 3; }
            entries = BatchSpec.Read(batchPath);
            foreach (var entry in entries)
            {
                if (!JsonTools.Under(entry.Out, root)) throw new InvalidDataException("Local path escaped repository: " + entry.Out);
                if (Directory.Exists(entry.Out) || File.Exists(entry.Out)) { Console.Error.WriteLine("Output exists; refusing: " + entry.Out); return 2; }
                if (!NativeSafety.OutputAllowed(entry.Out, paks, Program.Bundle))
                { Console.Error.WriteLine("REFUSED: output must be outside the game install and dependency bundle without reparse points"); return 4; }
            }
            parsedJobs = entries.Select(e => JobSpec.Read(e.Job)).ToArray();
        }
        catch (Exception error) { Console.Error.WriteLine("Invalid input: " + error.GetBaseException().Message); return 2; }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        var mappingSha = JsonTools.Sha(mapping);
        var emptyRoot = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        var stamps = new List<ContainerStamp>();
        var encrypted = new List<string>();
        var mounted = -1;
        var indexed = -1;
        var enumerated = false;
        double mountSeconds = 0;
        var jobResults = new List<BatchJobResult>(entries.Length);
        string? batchFatal = null;
        int batchExit = 0;
        bool anyJobFailed = false;

        try
        {
            var mountWatch = Stopwatch.StartNew();
            (provider, stamps, encrypted, mounted, indexed) = MountProvider(paks, mapping, emptyRoot);
            enumerated = true;
            mountSeconds = mountWatch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);

            for (var i = 0; i < entries.Length; i++)
            {
                if (ValorantRunning())
                {
                    batchFatal = "REFUSED: a VALORANT process started during batch export";
                    batchExit = 3;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }
                if (!ContainersMetadataUnchanged(stamps))
                {
                    batchFatal = "Source archive metadata changed during batch export.";
                    batchExit = 6;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }
                var entry = entries[i];
                var jobStarted = DateTime.UtcNow;
                var jobWatch = Stopwatch.StartNew();
                Directory.CreateDirectory(entry.Out);
                var jobExit = await ExecuteJob(provider, root, mappingSha, entry.Job, entry.Out, parsedJobs[i], stamps, encrypted, mounted, indexed, ready, jobStarted, jobWatch, fullShaCheck: false);
                var jobError = jobExit == 0 ? null : $"job exited with code {jobExit}";
                jobResults.Add(new BatchJobResult(i + 1, entry.Job, entry.Out, jobExit, jobExit == 0, Math.Round(jobWatch.Elapsed.TotalSeconds, 3), jobError));
                Console.WriteLine($"BATCH_DONE {i + 1}/{entries.Length} {entry.Out}");
                Console.Out.Flush();

                if (jobExit is 3 or 6)
                {
                    batchExit = jobExit;
                    batchFatal = jobExit == 3 ? "REFUSED: a VALORANT process started during export" : "Source archive metadata changed during export.";
                    break;
                }
                if (jobExit != 0) anyJobFailed = true;

                if (GC.GetTotalMemory(false) >= ready + 128L * 1024 * 1024)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                }
            }
        }
        catch (Exception error)
        {
            batchFatal = error.GetBaseException().Message;
            batchExit = batchFatal.Contains("REFUSED", StringComparison.Ordinal) || batchFatal.Contains("Encrypted", StringComparison.Ordinal) ? 6 : 1;
            Console.Error.WriteLine(batchFatal);
        }
        finally
        {
            provider?.Dispose();
            try { if (Directory.Exists(emptyRoot)) Directory.Delete(emptyRoot, true); } catch { }
        }

        var unchanged = false;
        try
        {
            unchanged = enumerated && ContainersShaUnchanged(stamps);
            if (!unchanged)
            {
                batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "Source archive metadata changed or was not fully verified.";
                batchExit = 6;
            }
        }
        catch (Exception error)
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + error.GetBaseException().Message;
            batchExit = 6;
        }
        if (ValorantRunning())
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "REFUSED: a VALORANT process is running at completion.";
            batchExit = 3;
        }
        if (batchExit == 0 && anyJobFailed) batchExit = 1;

        for (var i = jobResults.Count; i < entries.Length; i++)
            jobResults.Add(new BatchJobResult(i + 1, entries[i].Job, entries[i].Out, batchExit, false, 0, batchFatal ?? "Not processed after fatal batch error."));

        var resultsPath = batchPath + ".results.json";
        if (JsonTools.Under(resultsPath, root) || Path.GetDirectoryName(resultsPath) == Path.GetDirectoryName(batchPath))
        {
            File.WriteAllText(resultsPath, JsonSerializer.Serialize(new
            {
                schema = "mvm-exporter-batch-results/1",
                batch = batchPath,
                mountSeconds = Math.Round(mountSeconds, 3),
                totalSeconds = Math.Round(batchWatch.Elapsed.TotalSeconds, 3),
                containersUnchanged = unchanged,
                exitCode = batchExit,
                fatalError = batchFatal,
                jobs = jobResults.Select(r => new { index = r.Index, job = r.Job, @out = r.Out, exitCode = r.ExitCode, passed = r.Passed, seconds = r.Seconds, error = r.Error }).ToArray()
            }, JsonTools.Indented));
        }
        return batchExit;
    }

    private static async Task<int> ExecuteJob(DefaultFileProvider provider, string root, string mappingSha, string jobPath, string output, JobItem[] items,
        List<ContainerStamp> stamps, List<string> encrypted, int mounted, int indexed, long ready, DateTime started, Stopwatch watch, bool fullShaCheck)
    {
        var rows = new List<ItemRow>();
        string? fatal = null;
        var exitCode = 0;
        var unchanged = false;
        try
        {
            foreach (var item in items)
            {
                if (ValorantRunning()) { fatal = "REFUSED: a VALORANT process started during export"; exitCode = 3; break; }
                var row = await ProcessItem(provider, item, output);
                rows.Add(row);
                Console.WriteLine($"{(row.Passed ? "items" : "FAIL")} {rows.Count}/{items.Length}: {item.Path}{(row.Error is null ? "" : ": " + row.Error)}");
                if (!row.Passed) exitCode = 1;
                // Package/conversion locals belong to a no-inline method, so collection here releases every completed item. It takes longer than a small item, so it waits until they add up.
                if (GC.GetTotalMemory(false) < ready + 160L * 1024 * 1024) continue;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            }
        }
        catch (Exception error)
        {
            fatal = error.GetBaseException().Message;
            exitCode = fatal.Contains("REFUSED", StringComparison.Ordinal) || fatal.Contains("Encrypted", StringComparison.Ordinal) ? 6 : 1;
            Console.Error.WriteLine(fatal);
        }
        try
        {
            unchanged = fullShaCheck ? ContainersShaUnchanged(stamps) : ContainersMetadataUnchanged(stamps);
            if (!unchanged) { fatal = (fatal is null ? "" : fatal + "; ") + "Source archive metadata changed or was not fully verified."; exitCode = 6; }
        }
        catch (Exception error) { fatal = (fatal is null ? "" : fatal + "; ") + error.GetBaseException().Message; exitCode = 6; }
        if (ValorantRunning()) { fatal = (fatal is null ? "" : fatal + "; ") + "REFUSED: a VALORANT process is running at completion."; exitCode = 3; }
        foreach (var item in items.Skip(rows.Count)) rows.Add(new ItemRow { Kind = item.Kind, Path = item.Path, Passed = false, Error = fatal ?? "Not processed after a fatal error." });
        WriteProvenance(output, root, mappingSha, jobPath, items, rows, stamps, encrypted, mounted, indexed, unchanged, started, watch.Elapsed.TotalSeconds, exitCode, fatal);
        return exitCode;
    }

    private static void WriteProvenance(string output, string root, string mappingSha, string jobPath, JobItem[] items, List<ItemRow> rows,
        List<ContainerStamp> stamps, List<string> encrypted, int mounted, int indexed, bool unchanged, DateTime started, double seconds, int exitCode, string? fatal)
    {
        var outputs = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
            .Select(path => new OutputRow(Path.GetRelativePath(output, path).Replace('\\', '/'), JsonTools.Sha(path), new FileInfo(path).Length))
            .OrderBy(row => row.Path, StringComparer.Ordinal).ToArray();
        var provenance = new
        {
            Schema = "agent-asset-export-provenance/1", Adapter = "mapkit-local-offline-20261023", StartedUtc = started, FinishedUtc = DateTime.UtcNow,
            Seconds = seconds, ExitCode = exitCode, FatalError = fatal, ItemCount = items.Length, ItemsPassed = rows.Count(row => row.Passed),
            OutputBytes = outputs.Sum(row => row.Bytes), OutputCount = outputs.Length, Job = jobPath, JobSha256 = JsonTools.Sha(jobPath), MappingSha256 = mappingSha,
            RepositoryRoot = root, Bundle = Program.Bundle, MountedContainers = mounted, ProviderPaths = indexed, Containers = stamps, EncryptedContainersLeftClosed = encrypted, ContainersUnchanged = unchanged,
            Items = rows, Outputs = outputs, NetworkEnabled = false, AdditionalDownloads = 0, GameLaunched = false, EncryptionKeysUsed = 0,
            MaxDegreeOfParallelism = FastPictures.AtOnce, PerObjectTimeoutSeconds = 90, GarbageCollectionBetweenItems = "every 160 MB",
            TextureDecoder = "AssetRipper (UseAssetRipperTextureDecoder=true)"
        };
        File.WriteAllText(Path.Combine(output, "provenance.json"), JsonSerializer.Serialize(provenance, JsonTools.Indented));
        Console.WriteLine($"items {provenance.ItemsPassed}/{items.Length}; output {provenance.OutputBytes} bytes; exit {exitCode}");
    }

    private static bool TryReadStamp(string path, out ContainerStamp? stamp)
    {
        stamp = null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var magic = new byte[16];
        if (stream.Read(magic, 0, 16) != 16 || Encoding.ASCII.GetString(magic) != "-==--==--==--==-") throw new InvalidDataException("REFUSED: not an IoStore TOC: " + Path.GetFileName(path));
        var version = stream.ReadByte(); stream.Position = 80; var flags = stream.ReadByte();
        if (flags < 0) throw new InvalidDataException("REFUSED: invalid archive header: " + Path.GetFileName(path));
        if ((flags & 2) != 0) return false;
        var info = new FileInfo(path);
        var ucas = new FileInfo(Path.ChangeExtension(path, ".ucas"));
        if (!ucas.Exists) throw new InvalidDataException("Missing archive data: " + ucas.FullName);
        stamp = new ContainerStamp(info.Name, path, JsonTools.Sha(path), info.Length, info.LastWriteTimeUtc, version, flags, ucas.Length, ucas.LastWriteTimeUtc);
        return true;
    }

    private static string Destination(string output, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!JsonTools.Under(path, output)) throw new InvalidDataException("Generated path escaped output.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static string PropertiesJson(UObject obj) => Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.Indented);
    private static string WriteProperties(string output, string packagePath, UObject obj)
    {
        var path = Destination(output, "materials/" + packagePath[..^7] + ".properties.json");
        if (!File.Exists(path))
        {
            if (BatchPropertiesCache.TryGetValue(packagePath, out var cached) && File.Exists(cached))
            {
                FastPictures.LinkOrCopy(cached, path);
            }
            else
            {
                var json = PropertiesJson(obj);
                if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Per-object property metadata budget exceeded.");
                File.WriteAllText(path, json);
                BatchPropertiesCache[packagePath] = path;
            }
        }
        return path;
    }

    private static void WriteParentChain(DefaultFileProvider provider, string output, string packagePath, UMaterialInterface material, ItemRow row)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var depth = 0; depth < 12; depth++)
        {
            if (!seen.Add(packagePath)) throw new InvalidDataException("Material parent chain contains a cycle: " + packagePath);
            var path = WriteProperties(output, packagePath, material);
            row.MaterialChains.Add(packagePath);
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("Type", out var type) && type.GetString() == "Material") return;
            if (!root.TryGetProperty("Properties", out var props) || !props.TryGetProperty("Parent", out var parent) || parent.ValueKind == JsonValueKind.Null || !parent.TryGetProperty("ObjectPath", out var reference)) return;
            var next = JobSpec.PackageOf(reference.GetString());
            if (next is null) { row.Warnings.Add("Material parent outside approved game content: " + reference.GetString()); return; }
            material = provider.LoadPackage(next).GetExports().OfType<UMaterialInterface>().FirstOrDefault() ?? throw new InvalidDataException("Material parent failed to resolve: " + next);
            packagePath = next;
        }
        throw new InvalidDataException("Material parent chain exceeds 12 packages.");
    }

    private static Task ConvertObject(UObject obj, string output, bool materials, bool rebaseGeometry = false) => ConvertObjects([obj], output, materials, rebaseGeometry);
    private static async Task ConvertObjects(IReadOnlyList<UObject> objects, string output, bool materials, bool rebaseGeometry = false)
    {
        var exportDir = Path.Combine(output, "export");
        var session = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce };
        foreach (var obj in objects) { if (materials || obj is UTexture) FastPictures.AddTo(session, obj, exportDir); session.Add(obj); }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90 * objects.Count));
        var results = await session.RunAsync(exportDir, new ExportOptions(meshFormat: EMeshFormat.Gltf2, meshQuality: EMeshQuality.Highest,
            naniteMeshFormat: rebaseGeometry ? ENaniteMeshFormat.NoNanite : DefaultNaniteFormat,
            textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false, exportMaterials: materials, exportMorphTargets: false), ct: timeout.Token);
        if (results.Count == 0) throw new InvalidDataException("Converter produced no result for " + objects[0].Name);
        var failed = results.Where(result => !result.Success).ToArray();
        if (failed.Length != 0) throw new InvalidDataException(string.Join("; ", failed.Select(result => result.Error?.GetBaseException().Message ?? "conversion failed: " + result.ObjectPath)));
        FastPictures.RecordResults(exportDir, results);
        session.Clear();
    }

    private static readonly ENaniteMeshFormat DefaultNaniteFormat = new ExportOptions().NaniteMeshFormat;

    /// <summary>What a material instance leaves unset comes from the instances it is made from, the nearest one first. The base material's own values are read with the instance on it.</summary>
    private static void AddInherited(CMaterialParams2 parameters, UMaterialInterface material)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { material.GetPathName() };
        for (var parent = (material as UMaterialInstance)?.Parent as UMaterialInstance; parent is not null && seen.Add(parent.GetPathName()); parent = parent.Parent as UMaterialInstance)
        {
            var above = new CMaterialParams2();
            parent.GetParams(above, EMaterialDepth.TopLayerOnly);
            foreach (var (name, value) in above.Textures) parameters.Textures.TryAdd(name, value);
            foreach (var (name, value) in above.Colors) parameters.Colors.TryAdd(name, value);
            foreach (var (name, value) in above.Scalars) parameters.Scalars.TryAdd(name, value);
            foreach (var (name, value) in above.Switches) parameters.Switches.TryAdd(name, value);
        }
    }

    private static async Task ExportMaterial(DefaultFileProvider provider, UMaterialInterface material, JobItem item, string output, ItemRow row)
    {
        if (item.MaterialProperties) WriteParentChain(provider, output, item.Path, material, row);
        var parameters = new CMaterialParams2();
        material.GetParams(parameters, EMaterialDepth.TopLayerOnly);
        if (item.Inherited) AddInherited(parameters, material);
        var textures = parameters.Textures.ToDictionary(pair => pair.Key, pair => pair.Value.GetPathName());
        // Whether the game reads a picture's colours as sRGB: a mask read that way covers less than its stored numbers say.
        var srgb = parameters.Textures.Where(pair => pair.Value is UTexture).ToDictionary(pair => pair.Key, pair => ((UTexture)pair.Value).SRGB);
        // The payload shape of the bundle's JsonMaterialFormat and that list, without its automatic texture fan-out.
        File.WriteAllText(Destination(output, "export/" + item.Path[..^7] + ".json"), Newtonsoft.Json.JsonConvert.SerializeObject(new { Textures = textures, Parameters = parameters, TextureSrgb = srgb }, Newtonsoft.Json.Formatting.Indented));
        if (!item.Textures) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var wanted = new List<UObject>();
        foreach (var texture in parameters.Textures.Values.OfType<UTexture>())
        {
            if (!seen.Add(texture.GetPathName())) continue;
            if (JobSpec.PackageOf(texture.GetPathName()) is null) { row.Warnings.Add("Texture outside approved game content: " + texture.GetPathName()); continue; }
            wanted.Add(texture);
        }
        if (wanted.Count > 0) await ConvertObjects(wanted, output, false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<ItemRow> ProcessItem(DefaultFileProvider provider, JobItem item, string output)
    {
        var watch = Stopwatch.StartNew();
        var row = new ItemRow { Kind = item.Kind, Path = item.Path };
        try
        {
            var exports = provider.LoadPackage(item.Path).GetExports();
            var selected = 0;
            foreach (var obj in exports)
            {
                if (item.Kind == "static_mesh" && obj is not UStaticMesh || item.Kind is "material_instance" or "material" && obj is not UMaterialInterface || item.Kind == "texture" && obj is not UTexture) continue;
                selected++;
                if (item.Metadata)
                {
                    var safe = string.Concat(obj.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    var json = PropertiesJson(obj);
                    if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Per-object metadata budget exceeded.");
                    File.WriteAllText(Destination(output, $"metadata/{item.Path[..^7]}--{selected:D4}--{safe}.json"), json);
                }
                if (item.Kind == "metadata") { if (item.MaterialProperties && obj is UMaterialInterface metadataMaterial) WriteParentChain(provider, output, item.Path, metadataMaterial, row); continue; }
                switch (obj)
                {
                    case UMaterialInterface material: await ExportMaterial(provider, material, item, output, row); break;
                    case UStaticMesh mesh:
                        if (item.MaterialProperties)
                        {
                            var materialRefs = (mesh.Materials ?? []).Concat((mesh.StaticMaterials ?? []).Select(slot => slot.MaterialInterface));
                            var seenMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var materialRef in materialRefs)
                            {
                                if (materialRef is null || materialRef.IsNull || !materialRef.TryLoad<UMaterialInterface>(out var meshMaterial)) continue;
                                var package = JobSpec.PackageOf(meshMaterial.GetPathName());
                                if (package is not null && seenMaterials.Add(package)) WriteParentChain(provider, output, package, meshMaterial, row);
                            }
                        }
                        if (item.RebaseGeometry)
                        {
                            var path = Destination(output, "export/" + item.Path[..^7] + ".glb");
                            await MeshPrecision.Export(mesh, path, () => ConvertObject(mesh, output, false, rebaseGeometry: true));
                        }
                        else await ConvertObject(mesh, output, item.Materials);
                        break;
                    case UTexture texture:
                        var expectedTexture = JobSpec.EngineTextureObject(item.Path);
                        if (expectedTexture is not null && (texture is not UTexture2D || texture.GetPathName() != expectedTexture))
                            throw new InvalidDataException("The engine texture package did not resolve to the exact Texture2D object.");
                        await ConvertObject(texture, output, false);
                        break;
                    default: if (item.Kind != "export") throw new InvalidDataException("Unsupported export type: " + obj.GetType().Name); break;
                }
            }
            if (selected == 0) throw new InvalidDataException("No objects matching requested kind " + item.Kind);
            row.Objects = selected;
            row.Passed = true;
        }
        catch (Exception error) { row.Error = error.GetBaseException().Message; }
        row.Seconds = watch.Elapsed.TotalSeconds;
        return row;
    }
}
