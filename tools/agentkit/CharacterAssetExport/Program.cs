using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;

// Offline, explicit-job-only export. Inputs: bundle paks mapping job.json NEW-output [output-root]
// or: bundle paks mapping --batch batch.json [output-root].
// Reads installed unencrypted archives; every generated file stays inside the output root (default: the current directory),
// which must be outside the game installation and dependency bundle without reparse points.
static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        if (args.Length is not (5 or 6))
        {
            Console.Error.WriteLine("Usage: CharacterAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]");
            Console.Error.WriteLine("       CharacterAssetExport <bundle> <paks> <mapping> --batch <batch.json> [output-root]");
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
    static Task<int> Start(string[] args) => args[3] == "--batch" ? Exporter.RunBatchAsync(args) : Exporter.RunAsync(args);
}

static class Exporter
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    sealed record JobItem(string Kind, string Path, bool UseSiblingSkeleton);
    sealed record BatchEntry(string Job, string Out, JobItem[] Items);
    sealed record ContainerMeta(string Path, string Sha256, long Length, DateTime LastWriteUtc);
    sealed record BatchJobResult(int Index, string Job, string Out, int ExitCode, bool Passed, double Seconds, string? Error);

    static bool GameRunning()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) ||
                        p.ProcessName.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (InvalidOperationException) { }
            }
        }
        return false;
    }

    static bool Under(string path, string root) =>
        (Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)
        .StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static bool NoLinks(string path)
    {
        for (var p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if ((Directory.Exists(p) || File.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0 &&
                (Directory.Exists(p) ? (FileSystemInfo)new DirectoryInfo(p) : new FileInfo(p)).LinkTarget is not null)
                return false;
        return true;
    }

    static bool OutputAllowed(string output, string paks, string bundle)
    {
        try
        {
            output = Path.GetFullPath(output); paks = Path.GetFullPath(paks); bundle = Path.GetFullPath(bundle);
            var install = paks;
            var dir = new DirectoryInfo(paks);
            if (dir.Name.Equals("Paks", StringComparison.OrdinalIgnoreCase) &&
                dir.Parent?.Name.Equals("Content", StringComparison.OrdinalIgnoreCase) == true &&
                dir.Parent.Parent?.Name.Equals("ShooterGame", StringComparison.OrdinalIgnoreCase) == true)
                install = dir.Parent.Parent.Parent?.FullName ?? paks;
            return NoLinks(output) && NoLinks(paks) && NoLinks(bundle) &&
                   !Under(output, install) && !Under(install, output) && !Under(output, bundle) && !Under(bundle, output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    static string Sha(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    static JobItem[] ReadJob(string jobPath)
    {
        using var job = JsonDocument.Parse(File.ReadAllBytes(jobPath));
        if (job.RootElement.GetProperty("schema").GetString() != "agent-asset-export-job/1")
            throw new InvalidDataException("Unknown job schema.");
        var items = job.RootElement.GetProperty("items").EnumerateArray().Select(item =>
        {
            var kind = item.GetProperty("kind").GetString() ?? "";
            if (kind is not ("metadata" or "export")) throw new InvalidDataException("Only metadata/export job kinds are supported.");
            var path = (item.GetProperty("path").GetString() ?? "").Replace('\\', '/');
            if (!path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || path.Split('/').Any(segment => segment is ".." or "."))
                throw new InvalidDataException("Invalid explicit package path: " + path);
            var useSiblingSkeleton = item.TryGetProperty("use_sibling_skeleton", out var setting) && setting.GetBoolean();
            if (useSiblingSkeleton && !System.Text.RegularExpressions.Regex.IsMatch(path, @"\AShooterGame/Content/Characters/([A-Za-z0-9]+)/S0/(?:1P|3P)/Models/(?:FP|TP)_\1_S0_Skelmesh\.uasset\z"))
                throw new InvalidDataException("The explicit sibling skeleton option is scoped to an agent's default first- and third-person meshes.");
            return new JobItem(kind, path, useSiblingSkeleton);
        }).ToArray();
        if (items.Length is < 1 or > 256) throw new InvalidDataException("Job must contain 1..256 explicit items.");
        return items;
    }

    static (DefaultFileProvider Provider, Dictionary<string, string> SourceHashes, List<ContainerMeta> Metas, List<string> Encrypted, int Mounted)
        MountProvider(string paks, string mapping, string emptyDir)
    {
        // The approved bundle includes the managed AssetRipper decoder but no Detex DLL.
        // CUE4Parse-Natives.dll is unrelated: it does not export detexDecompressTextureLinear.
        // Select CUE4Parse's supported managed BC decoder so BC7 textures do not require Detex.
        CUE4Parse_Conversion.Textures.TextureDecoder.UseAssetRipperTextureDecoder = true;

        // Every unencrypted container in the folder is mounted: some skins, buddies and agents are kept in a small container of their own.
        // Encrypted ones are never opened further and are listed in the results.
        var sourceHashes = new Dictionary<string, string>();
        var metas = new List<ContainerMeta>();
        var encrypted = new List<string>();
        foreach (var path in Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            using var stream = File.OpenRead(path);
            stream.Position = 80;
            var flags = stream.ReadByte();
            if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
            if ((flags & 2) != 0) encrypted.Add(Path.GetFileName(path));
            else
            {
                var sha = Sha(path);
                var info = new FileInfo(path);
                sourceHashes[path] = sha;
                metas.Add(new ContainerMeta(path, sha, info.Length, info.LastWriteTimeUtc));
            }
        }
        if (!sourceHashes.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The archive folder has no readable global container.");

        Directory.CreateDirectory(emptyDir);
        var provider = new DefaultFileProvider(emptyDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase);
        try
        {
            provider.OnDemandOptions = null;
            provider.CustomEncryption = null;
            provider.UseLazyPackageSerialization = false;
            provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
            provider.Initialize();
            foreach (var path in sourceHashes.Keys) provider.RegisterVfs(path);
            var mounted = provider.Mount();
            if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0 || provider.GlobalData is null)
                throw new InvalidDataException("Unexpected archive keys or missing global metadata.");
            return (provider, sourceHashes, metas, encrypted, mounted);
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    static bool ContainersMetadataUnchanged(List<ContainerMeta> metas)
    {
        if (metas.Count == 0) return false;
        foreach (var m in metas)
        {
            var info = new FileInfo(m.Path);
            if (!info.Exists || info.Length != m.Length || info.LastWriteTimeUtc != m.LastWriteUtc) return false;
        }
        return true;
    }

    static string SafeLeaf(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<(bool Failed, bool StoppedByGame, string? FirstError)> ExecuteJobAsync(
        DefaultFileProvider provider, string mappingSha, string jobPath, string output, JobItem[] items,
        Dictionary<string, string> sourceHashes, List<ContainerMeta> metas, List<string> encrypted, int mounted, bool fullShaCheck)
    {
        Directory.CreateDirectory(output);
        var rows = new List<object>();
        var failed = false;
        var stoppedByGame = false;
        string? firstError = null;
        string Destination(string relative)
        {
            var path = Path.GetFullPath(Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Generated path escaped export output.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        foreach (var item in items)
        {
            if (GameRunning())
            {
                stoppedByGame = true;
                failed = true;
                firstError ??= "REFUSED: a VALORANT process started during export";
                break;
            }
            try
            {
                var package = provider.LoadPackage(item.Path);
                var exports = package.GetExports().ToArray();
                var records = new List<object>();
                var relativePackage = item.Path[..^7];
                for (var ordinal = 0; ordinal < exports.Length; ordinal++)
                {
                    var obj = exports[ordinal];
                    var json = Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.Indented);
                    if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Per-object metadata budget exceeded.");
                    var metadata = Destination($"metadata/{relativePackage}--{ordinal:D4}--{SafeLeaf(obj.Name)}.json");
                    File.WriteAllText(metadata, json);
                    var hierarchy = new List<string>();
                    for (var type = obj.GetType(); type is not null; type = type.BaseType) hierarchy.Add(type.Name);
                    var material = hierarchy.Contains("UMaterialInterface");
                    if (material) File.WriteAllText(Destination($"materials/{relativePackage}.properties.json"), json);
                    object? conversion = null;
                    if (obj is USkeletalMesh mesh)
                    {
                        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                        object Get(object source, params string[] names)
                        {
                            foreach (var name in names)
                            {
                                var value = source.GetType().GetField(name, flags)?.GetValue(source) ?? source.GetType().GetProperty(name, flags)?.GetValue(source);
                                if (value is not null) return value;
                            }
                            throw new InvalidDataException("Missing skeletal metadata field " + string.Join("/", names));
                        }
                        var skeletonIndex = (FPackageIndex)Get(mesh, "Skeleton");
                        var skeleton = skeletonIndex.Load<USkeleton>();
                        var refSkeleton = (FReferenceSkeleton)Get(mesh, "ReferenceSkeleton", "RefSkeleton");
                        var skeletonResolution = "Mesh property";
                        if (skeleton is null && item.UseSiblingSkeleton)
                        {
                            var sibling = relativePackage + "_Skeleton.uasset";
                            skeleton = provider.LoadPackage(sibling).GetExports().OfType<USkeleton>().Single();
                            var skeletonBones = skeleton.ReferenceSkeleton.FinalRefBoneInfo;
                            var meshBones = refSkeleton.FinalRefBoneInfo;
                            string? ParentName(int index, Func<int, string> name) => index < 0 ? null : name(index);
                            var parents = skeletonBones.ToDictionary(bone => bone.Name.Text,
                                bone => ParentName(bone.ParentIndex, i => skeletonBones[i].Name.Text), StringComparer.Ordinal);
                            foreach (var bone in meshBones)
                            {
                                if (!parents.TryGetValue(bone.Name.Text, out var parent) ||
                                    parent != ParentName(bone.ParentIndex, i => meshBones[i].Name.Text))
                                    throw new InvalidDataException("Explicit native sibling skeleton disagrees with the source mesh bone hierarchy: " + bone.Name.Text);
                            }
                            if (skeleton.BoneTree.Count() != skeletonBones.Length)
                                throw new InvalidDataException("Explicit native skeleton retarget mode count differs from its bone count.");
                            skeletonResolution = "Explicit native sibling package, all mesh bones and parent names verified: " + sibling;
                        }
                        if (skeleton is null) throw new InvalidDataException("Source skeleton unresolved.");
                        object[] Bones(FReferenceSkeleton reference) => reference.FinalRefBoneInfo.Select((bone, index) =>
                        {
                            var t = reference.FinalRefBonePose[index];
                            return (object)new
                            {
                                Index = index,
                                Name = bone.Name.Text,
                                bone.ParentIndex,
                                RotationUEQuat = new[] { t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W },
                                TranslationUECm = new[] { t.Translation.X, t.Translation.Y, t.Translation.Z },
                                Scale3D = new[] { t.Scale3D.X, t.Scale3D.Y, t.Scale3D.Z }
                            };
                        }).ToArray();
                        var slots = ((System.Collections.IEnumerable)Get(mesh, "SkeletalMaterials")).Cast<object>().Select((slot, index) =>
                        {
                            var binding = (FPackageIndex)Get(slot, "MaterialInterface", "Material");
                            return new { Index = index, Slot = Get(slot, "MaterialSlotName").ToString(), Material = binding.ResolvedObject?.GetPathName() };
                        }).ToArray();
                        var skeletonInfo = new
                        {
                            SourcePackage = skeleton.GetPathName().Split('.')[0].Replace("/Game/", "ShooterGame/Content/"),
                            skeleton.Name,
                            BoneCount = skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length,
                            Bones = Bones(skeleton.ReferenceSkeleton),
                            BoneTranslationRetargeting = skeleton.BoneTree.Select(mode => mode.ToString()).ToArray(),
                            Units = "UE local centimetres, left-handed Z-up; quaternion X,Y,Z,W; source metadata, no inferred retarget modes"
                        };
                        var meshInfo = new
                        {
                            SourcePackage = relativePackage,
                            mesh.Name,
                            SkeletonPath = skeleton.GetPathName(),
                            SkeletonResolution = skeletonResolution,
                            BoneCount = refSkeleton.FinalRefBoneInfo.Length,
                            Bones = Bones(refSkeleton),
                            MaterialSlots = slots
                        };
                        File.WriteAllText(Destination("info/" + relativePackage + ".mesh-info.json"), JsonSerializer.Serialize(meshInfo, Indented));
                        File.WriteAllText(Destination("info/" + relativePackage + "_Skeleton.skeleton.json"), JsonSerializer.Serialize(skeletonInfo, Indented));
                    }
                    if (item.Kind == "export" && (material || hierarchy.Contains("UTexture2D") || hierarchy.Contains("UStaticMesh") || obj is USkeletalMesh))
                    {
                        var exportDir = Path.Combine(output, "export");
                        var session = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce };
                        FastPictures.AddTo(session, obj, exportDir);
                        session.Add(obj);
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                        var results = await session.RunAsync(exportDir, new ExportOptions(meshFormat: EMeshFormat.Gltf2, exportHdrTexturesAsHdr: false, exportMaterials: true, exportMorphTargets: false), ct: timeout.Token);
                        FastPictures.RecordResults(exportDir, results);
                        conversion = results.Select(result => new { result.Success, result.ObjectPath, result.DiskFilePaths, Error = result.Error?.GetBaseException().Message }).ToArray();
                        if (results.Any(result => !result.Success))
                        {
                            failed = true;
                            firstError ??= results.First(r => !r.Success).Error?.GetBaseException().Message ?? "conversion failed";
                        }
                        session.Clear();
                    }
                    records.Add(new { Ordinal = ordinal, Name = obj.Name, Type = obj.GetType().FullName, MetadataFile = Path.GetRelativePath(output, metadata), MaterialProperties = material, Conversion = conversion });
                }
                rows.Add(new { item.Kind, item.Path, Objects = records });
                Console.WriteLine($"{item.Kind}: {item.Path}: {exports.Length} objects");
            }
            catch (Exception error)
            {
                failed = true;
                var msg = error.GetBaseException().Message;
                firstError ??= msg;
                rows.Add(new { item.Kind, item.Path, Error = msg, ExceptionType = error.GetBaseException().GetType().FullName });
                Console.WriteLine($"FAILED {item.Path}: {msg}");
            }
        }

        var unchanged = fullShaCheck
            ? sourceHashes.All(source => Sha(source.Key) == source.Value)
            : ContainersMetadataUnchanged(metas);
        File.WriteAllText(Path.Combine(output, "export-results.json"), JsonSerializer.Serialize(new
        {
            Schema = "mvm-bounded-job-export-1",
            Job = jobPath,
            JobSha256 = Sha(jobPath),
            MappingSha256 = mappingSha,
            MountedContainers = mounted,
            ContainerUtocSha256 = sourceHashes,
            EncryptedContainersNotRead = encrypted,
            ContainersUnchanged = unchanged,
            ExplicitItems = items.Length,
            ProviderPaths = provider.Files.Count,
            Results = rows,
            Failed = failed || !unchanged,
            NetworkEnabled = false,
            AdditionalDownloads = 0,
            GameLaunched = false,
            TextureDecoder = "AssetRipper (CUE4Parse UseAssetRipperTextureDecoder=true)"
        }, Indented));
        if (!unchanged) throw new IOException("Source archive metadata changed during export.");
        return (failed, stoppedByGame, firstError);
    }

    public static async Task<int> RunAsync(string[] args)
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        var root = Path.GetFullPath(args.Length == 6 ? args[5] : Directory.GetCurrentDirectory());
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string RootPath(string path)
        {
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Output escaped the output root: " + full);
            return full;
        }
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        var paks = Path.GetFullPath(args[1]);
        var mapping = Path.GetFullPath(args[2]);
        var jobPath = Path.GetFullPath(args[3]);
        var output = RootPath(args[4]);
        // The game folder is read-only input: nothing is ever written at or below the folder that holds ShooterGame.
        var install = Path.GetFullPath(Path.Combine(paks, "..", "..", "..")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (rootPrefix.StartsWith(install, StringComparison.OrdinalIgnoreCase) || install.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The output root and the game installation must be separate folders.");
        if (!OutputAllowed(output, paks, Program.Bundle))
        { Console.Error.WriteLine("REFUSED: output must be outside the game install and dependency bundle without reparse points"); return 4; }
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output already exists; never overwrite an export.");
        if (GameRunning())
        { Console.Error.WriteLine("REFUSED: VALORANT is running; close the game before offline asset export."); return 3; }

        var items = ReadJob(jobPath);
        Directory.CreateDirectory(output);
        var (provider, sourceHashes, metas, encrypted, mounted) = MountProvider(paks, mapping, Path.Combine(output, "empty-provider-root"));
        using (provider)
        {
            var (failed, stoppedByGame, _) = await ExecuteJobAsync(provider, Sha(mapping), jobPath, output, items, sourceHashes, metas, encrypted, mounted, fullShaCheck: true);
            if (stoppedByGame || GameRunning()) return 3;
            return failed ? 1 : 0;
        }
    }

    public static async Task<int> RunBatchAsync(string[] args)
    {
        var batchWatch = Stopwatch.StartNew();
        string root, paks, mapping, batchPath;
        List<BatchEntry> entries = [];
        try
        {
            root = Path.GetFullPath(args.Length == 6 ? args[5] : Directory.GetCurrentDirectory());
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
            paks = Path.GetFullPath(args[1]);
            mapping = Path.GetFullPath(args[2]);
            batchPath = Path.GetFullPath(args[4]);
            if (!Directory.Exists(paks) || !File.Exists(mapping)) throw new InvalidDataException("Missing archive directory or mapping file.");
            if (!File.Exists(batchPath)) throw new InvalidDataException("Batch manifest file does not exist: " + batchPath);
            if (GameRunning())
            { Console.Error.WriteLine("REFUSED: VALORANT is running; close the game before offline asset export."); return 3; }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(batchPath));
            var rootElem = doc.RootElement;
            if (rootElem.GetProperty("schema").GetString() != "mvm-exporter-batch/1")
                throw new InvalidDataException("Unknown batch schema.");
            var seenOuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var elem in rootElem.GetProperty("jobs").EnumerateArray())
            {
                var jobStr = elem.GetProperty("job").GetString();
                var outStr = elem.GetProperty("out").GetString();
                if (string.IsNullOrWhiteSpace(jobStr) || string.IsNullOrWhiteSpace(outStr))
                    throw new InvalidDataException("Batch job entry requires non-empty 'job' and 'out' paths.");
                var jobFull = Path.GetFullPath(jobStr);
                var outFull = Path.GetFullPath(outStr);
                if (!Under(outFull, root)) throw new InvalidDataException("Output escaped the output root: " + outFull);
                if (!seenOuts.Add(outFull)) throw new InvalidDataException("Duplicate batch output directories are refused: " + outFull);
                if (Directory.Exists(outFull) || File.Exists(outFull)) throw new IOException("Output already exists; never overwrite an export: " + outFull);
                if (!OutputAllowed(outFull, paks, Program.Bundle))
                { Console.Error.WriteLine("REFUSED: output must be outside the game install and dependency bundle without reparse points"); return 4; }
                entries.Add(new BatchEntry(jobFull, outFull, ReadJob(jobFull)));
            }
            if (entries.Count is < 1 or > 512) throw new InvalidDataException("Batch must contain 1..512 jobs.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Invalid input: " + error.GetBaseException().Message);
            return 2;
        }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        var mappingSha = Sha(mapping);
        var emptyDir = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        Dictionary<string, string> sourceHashes = [];
        List<ContainerMeta> metas = [];
        List<string> encrypted = [];
        var mounted = 0;
        double mountSeconds = 0;
        var jobResults = new List<BatchJobResult>(entries.Count);
        string? batchFatal = null;
        int batchExit = 0;
        bool anyJobFailed = false;

        try
        {
            var mountWatch = Stopwatch.StartNew();
            (provider, sourceHashes, metas, encrypted, mounted) = MountProvider(paks, mapping, emptyDir);
            mountSeconds = mountWatch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);

            for (var i = 0; i < entries.Count; i++)
            {
                if (GameRunning())
                {
                    batchFatal = "REFUSED: VALORANT started during batch export";
                    batchExit = 3;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }
                if (!ContainersMetadataUnchanged(metas))
                {
                    batchFatal = "Source archive metadata changed during batch export.";
                    batchExit = 6;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }

                var entry = entries[i];
                var jobWatch = Stopwatch.StartNew();
                int jobExit;
                string? jobError = null;
                try
                {
                    var (failed, stoppedByGame, firstError) = await ExecuteJobAsync(provider, mappingSha, entry.Job, entry.Out, entry.Items, sourceHashes, metas, encrypted, mounted, fullShaCheck: false);
                    jobExit = stoppedByGame ? 3 : (failed ? 1 : 0);
                    jobError = firstError;
                }
                catch (IOException ioErr) when (ioErr.Message.Contains("Source archive metadata changed", StringComparison.Ordinal))
                {
                    jobExit = 6;
                    jobError = ioErr.Message;
                }
                catch (Exception ex)
                {
                    jobExit = 1;
                    jobError = ex.GetBaseException().Message;
                }

                jobResults.Add(new BatchJobResult(i + 1, entry.Job, entry.Out, jobExit, jobExit == 0, Math.Round(jobWatch.Elapsed.TotalSeconds, 3), jobError));
                Console.WriteLine($"BATCH_DONE {i + 1}/{entries.Count} {entry.Out}");
                Console.Out.Flush();

                if (jobExit is 3 or 6)
                {
                    batchExit = jobExit;
                    batchFatal = jobError;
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
            batchExit = 1;
            Console.Error.WriteLine(batchFatal);
        }
        finally
        {
            provider?.Dispose();
            try { if (Directory.Exists(emptyDir)) Directory.Delete(emptyDir, true); } catch { }
        }

        var unchanged = sourceHashes.Count > 0 && sourceHashes.All(source => Sha(source.Key) == source.Value);
        if (!unchanged)
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "Source archive metadata changed during export.";
            batchExit = 6;
        }
        if (GameRunning())
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "REFUSED: VALORANT is running at completion.";
            batchExit = 3;
        }
        if (batchExit == 0 && anyJobFailed) batchExit = 1;

        for (var i = jobResults.Count; i < entries.Count; i++)
            jobResults.Add(new BatchJobResult(i + 1, entries[i].Job, entries[i].Out, batchExit, false, 0, batchFatal ?? "Not processed after fatal batch error."));

        var resultsPath = batchPath + ".results.json";
        if (Under(resultsPath, root) || Path.GetDirectoryName(resultsPath) == Path.GetDirectoryName(batchPath))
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
            }, Indented));
        }
        return batchExit;
    }
}
