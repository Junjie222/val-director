using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Options;

// Offline, explicit-job-only export. Inputs: bundle paks mapping job.json NEW-output [output-root]
// or: bundle paks mapping --batch batch.json [output-root]
// or: bundle paks mapping --server output-root.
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
            Console.Error.WriteLine("       CharacterAssetExport <bundle> <paks> <mapping> --server <output-root>");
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
    static Task<int> Start(string[] args) => args[3] switch
    {
        "--batch" => Exporter.RunBatchAsync(args),
        "--server" => Exporter.RunServerAsync(args),
        _ => Exporter.RunAsync(args)
    };
}

static class Exporter
{
    const int ExportChunkSize = 10;
    const int GameCheckInterval = 25;
    const long WorkingSetGcThreshold = 880L * 1024 * 1024;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    sealed record JobItem(string Kind, string Path, bool UseSiblingSkeleton);
    sealed record BatchEntry(string Job, string Out, JobItem[] Items);
    sealed record ContainerMeta(string Path, string Sha256, long Length, DateTime LastWriteUtc);
    sealed record BatchJobResult(int Index, string Job, string Out, int ExitCode, bool Passed, double Seconds, string? Error);

    sealed class LoadedExportItem
    {
        public required int ChunkIndex { get; init; }
        public required JobItem Item { get; init; }
        public UObject[]? Exports { get; set; }
        public string? LoadError { get; set; }
        public string? LoadErrorType { get; set; }
    }

    sealed class ExportTarget
    {
        public required int ChunkIndex { get; init; }
        public required int Ordinal { get; init; }
        public required string PackagePrefix { get; init; }
        public required UObject Obj { get; init; }
        public required string SelfPath { get; init; }
        public required List<string> DepPaths { get; init; }
        public List<ExportResult> ConversionResults { get; } = [];
    }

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

    static string NormalizeObjectPath(string path) =>
        path.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
            ? "ShooterGame/Content/" + path[6..]
            : path.TrimStart('/');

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
        var utocFiles = Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var scanned = new (string Path, bool Encrypted, string? Sha, long Length, DateTime LastWriteUtc)[utocFiles.Length];
        try
        {
            Parallel.For(0, utocFiles.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 12) }, i =>
            {
                var path = utocFiles[i];
                int flags;
                using (var stream = File.OpenRead(path))
                {
                    stream.Position = 80;
                    flags = stream.ReadByte();
                }
                if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
                if ((flags & 2) != 0)
                {
                    scanned[i] = (path, true, null, 0, default);
                }
                else
                {
                    var sha = Sha(path);
                    var info = new FileInfo(path);
                    scanned[i] = (path, false, sha, info.Length, info.LastWriteTimeUtc);
                }
            });
        }
        catch (AggregateException agg) when (agg.InnerExceptions.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(agg.InnerExceptions[0]).Throw();
        }

        var sourceHashes = new Dictionary<string, string>(utocFiles.Length);
        var metas = new List<ContainerMeta>(utocFiles.Length);
        var encrypted = new List<string>();
        foreach (var entry in scanned)
        {
            if (entry.Encrypted) encrypted.Add(Path.GetFileName(entry.Path));
            else
            {
                sourceHashes[entry.Path] = entry.Sha!;
                metas.Add(new ContainerMeta(entry.Path, entry.Sha!, entry.Length, entry.LastWriteUtc));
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
            provider.UseLazyPackageSerialization = true;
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

    static bool ContainersShaUnchanged(Dictionary<string, string> sourceHashes)
    {
        if (sourceHashes.Count == 0) return false;
        var allMatch = 1;
        Parallel.ForEach(sourceHashes, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 12) }, (kv, state) =>
        {
            if (!File.Exists(kv.Key) || Sha(kv.Key) != kv.Value)
            {
                Interlocked.Exchange(ref allMatch, 0);
                state.Stop();
            }
        });
        return Volatile.Read(ref allMatch) == 1;
    }

    static string SafeLeaf(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    static void WriteSkeletalMeshInfo(DefaultFileProvider provider, USkeletalMesh mesh, string relativePackage, bool useSiblingSkeleton, Func<string, string> destination)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static object Get(object source, params string[] names)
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
        if (skeleton is null && useSiblingSkeleton)
        {
            var sibling = relativePackage + "_Skeleton.uasset";
            skeleton = provider.LoadPackage(sibling).GetExports().OfType<USkeleton>().Single();
            var skeletonBones = skeleton.ReferenceSkeleton.FinalRefBoneInfo;
            var meshBones = refSkeleton.FinalRefBoneInfo;
            static string? ParentName(int index, Func<int, string> name) => index < 0 ? null : name(index);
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
        static object[] Bones(FReferenceSkeleton reference) => reference.FinalRefBoneInfo.Select((bone, index) =>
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
        File.WriteAllText(destination("info/" + relativePackage + ".mesh-info.json"), JsonSerializer.Serialize(meshInfo, Indented));
        File.WriteAllText(destination("info/" + relativePackage + "_Skeleton.skeleton.json"), JsonSerializer.Serialize(skeletonInfo, Indented));
    }

    static List<string> CollectAndAddTextures(ExportSession session, UObject obj, string exportDir, HashSet<string> chunkSeenTextures)
    {
        var refs = new List<string>();
        void AddTexture(UTexture2D tex)
        {
            var path = tex.GetPathName();
            refs.Add(NormalizeObjectPath(path));
            if (chunkSeenTextures.Add(path))
                FastPictures.AddTo(session, tex, exportDir);
        }
        if (obj is UTexture2D picture)
        {
            AddTexture(picture);
            return refs;
        }
        IEnumerable<UMaterialInterface> mats = obj switch
        {
            UMaterialInterface own => [own],
            USkeletalMesh sm => (sm.Materials ?? []).Select(s => s?.TryLoad<UMaterialInterface>(out var m) == true ? m : null).OfType<UMaterialInterface>(),
            UStaticMesh stm => (stm.Materials ?? []).Select(s => s?.TryLoad<UMaterialInterface>(out var m) == true ? m : null).OfType<UMaterialInterface>(),
            _ => []
        };
        foreach (var mat in mats)
        {
            refs.Add(NormalizeObjectPath(mat.GetPathName()));
            var parameters = new CMaterialParams2();
            try { mat.GetParams(parameters, EMaterialDepth.TopLayerOnly); } catch (Exception) { continue; }
            foreach (var tex in parameters.Textures.Values.OfType<UTexture2D>())
                AddTexture(tex);
        }
        return refs;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<(bool Failed, bool StoppedByGame, string? FirstError)> ProcessMetadataRunAsync(
        DefaultFileProvider provider, string output, Func<string, string> destination,
        JobItem[] items, int startIndex, int count, List<object> rows, int globalStartIndex)
    {
        var runRows = new object?[count];
        var runLogs = new string?[count];
        var failedFlag = 0;
        string? firstError = null;
        var stoppedByGame = false;
        var maxParallel = FastPictures.AtOnce;
        using var gate = new SemaphoreSlim(maxParallel, maxParallel);
        var tasks = new List<Task>(count);

        for (var i = 0; i < count; i++)
        {
            var globalIdx = globalStartIndex + i;
            if (globalIdx % GameCheckInterval == 0 && GameRunning())
            {
                stoppedByGame = true;
                Volatile.Write(ref failedFlag, 1);
                Interlocked.CompareExchange(ref firstError, "REFUSED: a VALORANT process started during export", null);
                break;
            }

            var item = items[startIndex + i];
            await gate.WaitAsync();
            UObject[] exports;
            try
            {
                var package = provider.LoadPackage(item.Path);
                exports = package.GetExports().ToArray();
                var relativePackage = item.Path[..^7];
                foreach (var obj in exports)
                {
                    if (obj is USkeletalMesh mesh)
                        WriteSkeletalMeshInfo(provider, mesh, relativePackage, item.UseSiblingSkeleton, destination);
                }
            }
            catch (Exception error)
            {
                gate.Release();
                var msg = error.GetBaseException().Message;
                Volatile.Write(ref failedFlag, 1);
                Interlocked.CompareExchange(ref firstError, msg, null);
                runRows[i] = new { item.Kind, item.Path, Error = msg, ExceptionType = error.GetBaseException().GetType().FullName };
                runLogs[i] = $"FAILED {item.Path}: {msg}";
                continue;
            }

            var capturedIdx = i;
            var capturedItem = item;
            var capturedExports = exports;
            tasks.Add(Task.Run(() =>
            {
                try
                {
                    var relativePackage = capturedItem.Path[..^7];
                    var records = new List<object>(capturedExports.Length);
                    for (var ordinal = 0; ordinal < capturedExports.Length; ordinal++)
                    {
                        var obj = capturedExports[ordinal];
                        var json = Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.None);
                        if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Per-object metadata budget exceeded.");
                        var metadata = destination($"metadata/{relativePackage}--{ordinal:D4}--{SafeLeaf(obj.Name)}.json");
                        File.WriteAllText(metadata, json);
                        var material = obj is UMaterialInterface;
                        if (material) File.WriteAllText(destination($"materials/{relativePackage}.properties.json"), json);
                        records.Add(new { Ordinal = ordinal, Name = obj.Name, Type = obj.GetType().FullName, MetadataFile = Path.GetRelativePath(output, metadata), MaterialProperties = material, Conversion = (object?)null });
                    }
                    runRows[capturedIdx] = new { capturedItem.Kind, capturedItem.Path, Objects = records };
                    runLogs[capturedIdx] = $"{capturedItem.Kind}: {capturedItem.Path}: {capturedExports.Length} objects";
                }
                catch (Exception error)
                {
                    var msg = error.GetBaseException().Message;
                    Volatile.Write(ref failedFlag, 1);
                    Interlocked.CompareExchange(ref firstError, msg, null);
                    runRows[capturedIdx] = new { capturedItem.Kind, capturedItem.Path, Error = msg, ExceptionType = error.GetBaseException().GetType().FullName };
                    runLogs[capturedIdx] = $"FAILED {capturedItem.Path}: {msg}";
                }
                finally
                {
                    gate.Release();
                }
            }));
        }

        await Task.WhenAll(tasks);

        for (var i = 0; i < count; i++)
        {
            if (runRows[i] is not null) rows.Add(runRows[i]!);
            if (runLogs[i] is not null) Console.WriteLine(runLogs[i]);
        }

        return (Volatile.Read(ref failedFlag) != 0, stoppedByGame, Volatile.Read(ref firstError));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<(bool Failed, string? FirstError)> ProcessExportChunkAsync(
        DefaultFileProvider provider, string output, Func<string, string> destination,
        JobItem[] items, int startIndex, int count, List<object> rows)
    {
        var failedFlag = 0;
        string? firstError = null;
        var loaded = new LoadedExportItem[count];
        var exportables = new List<ExportTarget>();
        var exportDir = Path.Combine(output, "export");
        var exportOpts = new ExportOptions(meshFormat: EMeshFormat.Gltf2, exportHdrTexturesAsHdr: false, exportMaterials: true, exportMorphTargets: false);

        // Step 1: Single-threaded provider loads and skeletal metadata extraction.
        for (var i = 0; i < count; i++)
        {
            var item = items[startIndex + i];
            var entry = new LoadedExportItem { ChunkIndex = i, Item = item };
            loaded[i] = entry;
            try
            {
                var package = provider.LoadPackage(item.Path);
                var exports = package.GetExports().ToArray();
                var relativePackage = item.Path[..^7];
                for (var ordinal = 0; ordinal < exports.Length; ordinal++)
                {
                    var obj = exports[ordinal];
                    if (obj is USkeletalMesh mesh)
                        WriteSkeletalMeshInfo(provider, mesh, relativePackage, item.UseSiblingSkeleton, destination);
                    if (obj is UMaterialInterface or UTexture2D or UStaticMesh or USkeletalMesh)
                    {
                        exportables.Add(new ExportTarget
                        {
                            ChunkIndex = i,
                            Ordinal = ordinal,
                            PackagePrefix = relativePackage,
                            Obj = obj,
                            SelfPath = NormalizeObjectPath(obj.GetPathName()),
                            DepPaths = []
                        });
                    }
                }
                entry.Exports = exports;
            }
            catch (Exception error)
            {
                var msg = error.GetBaseException().Message;
                Volatile.Write(ref failedFlag, 1);
                Interlocked.CompareExchange(ref firstError, msg, null);
                entry.LoadError = msg;
                entry.LoadErrorType = error.GetBaseException().GetType().FullName;
            }
        }

        // Step 2: Export textures + meshes + materials for the chunk in ONE ExportSession with bounded memory concurrency.
        var conversionMap = new Dictionary<(int ChunkIndex, int Ordinal), object[]>();
        if (exportables.Count > 0)
        {
            var session = new ExportSession { MaxDegreeOfParallelism = Math.Min(8, FastPictures.AtOnce) };
            var chunkSeenTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chunkAddedObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in exportables)
            {
                target.DepPaths.AddRange(CollectAndAddTextures(session, target.Obj, exportDir, chunkSeenTextures));
                if (chunkAddedObjects.Add(target.Obj.GetPathName()))
                    session.Add(target.Obj);
            }

            IReadOnlyList<ExportResult>? results = null;
            var fallbackPerObject = false;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(45 * exportables.Count, 45, 300)));
                results = await session.RunAsync(exportDir, exportOpts, ct: timeout.Token);
                FastPictures.RecordResults(exportDir, results);
            }
            catch (Exception) when (exportables.Count > 1)
            {
                fallbackPerObject = true;
            }
            catch (Exception error)
            {
                var msg = error.GetBaseException().Message;
                Volatile.Write(ref failedFlag, 1);
                Interlocked.CompareExchange(ref firstError, msg, null);
                foreach (var target in exportables)
                {
                    conversionMap[(target.ChunkIndex, target.Ordinal)] =
                        [new { Success = false, ObjectPath = target.SelfPath, DiskFilePaths = Array.Empty<string>(), Error = msg }];
                }
            }
            finally
            {
                session.Clear();
            }

            if (results is not null)
            {
                if (results.Any(r => !r.Success))
                {
                    Volatile.Write(ref failedFlag, 1);
                    Interlocked.CompareExchange(ref firstError, results.First(r => !r.Success).Error?.GetBaseException().Message ?? "conversion failed", null);
                }

                var byPath = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                for (var rIdx = 0; rIdx < results.Count; rIdx++)
                {
                    var key = NormalizeObjectPath(results[rIdx].ObjectPath ?? "");
                    if (!byPath.TryGetValue(key, out var list))
                    {
                        list = [];
                        byPath[key] = list;
                    }
                    list.Add(rIdx);
                }

                var claimed = new bool[results.Count];
                foreach (var target in exportables)
                {
                    var seenIdx = new HashSet<int>();
                    void CollectFor(string pathKey)
                    {
                        if (!byPath.TryGetValue(pathKey, out var indices)) return;
                        foreach (var rIdx in indices)
                        {
                            if (seenIdx.Add(rIdx))
                            {
                                claimed[rIdx] = true;
                                target.ConversionResults.Add(results[rIdx]);
                            }
                        }
                    }
                    CollectFor(target.SelfPath);
                    foreach (var dep in target.DepPaths) CollectFor(dep);
                }

                // Preserve any implicit results not matched by direct path.
                for (var rIdx = 0; rIdx < results.Count; rIdx++)
                {
                    if (claimed[rIdx]) continue;
                    var norm = NormalizeObjectPath(results[rIdx].ObjectPath ?? "");
                    var owner = exportables.FirstOrDefault(t => norm.StartsWith(t.PackagePrefix + ".", StringComparison.OrdinalIgnoreCase)) ?? exportables[0];
                    owner.ConversionResults.Add(results[rIdx]);
                }

                foreach (var target in exportables)
                {
                    conversionMap[(target.ChunkIndex, target.Ordinal)] = target.ConversionResults
                        .Select(r => (object)new { r.Success, r.ObjectPath, r.DiskFilePaths, Error = r.Error?.GetBaseException().Message })
                        .ToArray();
                }
            }
            else if (fallbackPerObject)
            {
                foreach (var target in exportables)
                {
                    var single = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce };
                    try
                    {
                        FastPictures.AddTo(single, target.Obj, exportDir);
                        single.Add(target.Obj);
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                        var singleResults = await single.RunAsync(exportDir, exportOpts, ct: timeout.Token);
                        FastPictures.RecordResults(exportDir, singleResults);
                        conversionMap[(target.ChunkIndex, target.Ordinal)] = singleResults
                            .Select(r => (object)new { r.Success, r.ObjectPath, r.DiskFilePaths, Error = r.Error?.GetBaseException().Message })
                            .ToArray();
                        if (singleResults.Any(r => !r.Success))
                        {
                            Volatile.Write(ref failedFlag, 1);
                            Interlocked.CompareExchange(ref firstError, singleResults.First(r => !r.Success).Error?.GetBaseException().Message ?? "conversion failed", null);
                        }
                    }
                    catch (Exception error)
                    {
                        var msg = error.GetBaseException().Message;
                        Volatile.Write(ref failedFlag, 1);
                        Interlocked.CompareExchange(ref firstError, msg, null);
                        conversionMap[(target.ChunkIndex, target.Ordinal)] =
                            [new { Success = false, ObjectPath = target.SelfPath, DiskFilePaths = Array.Empty<string>(), Error = msg }];
                    }
                    finally
                    {
                        single.Clear();
                    }
                }
            }
        }

        // Step 3: Serialize and write metadata/material-properties JSONs in parallel across cores.
        var chunkRows = new object[count];
        var chunkLogs = new string[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = FastPictures.AtOnce }, i =>
        {
            var entry = loaded[i];
            var item = entry.Item;
            if (entry.Exports is null)
            {
                chunkRows[i] = new { item.Kind, item.Path, Error = entry.LoadError, ExceptionType = entry.LoadErrorType };
                chunkLogs[i] = $"FAILED {item.Path}: {entry.LoadError}";
                return;
            }
            try
            {
                var exports = entry.Exports;
                var relativePackage = item.Path[..^7];
                var records = new List<object>(exports.Length);
                for (var ordinal = 0; ordinal < exports.Length; ordinal++)
                {
                    var obj = exports[ordinal];
                    var json = Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.None);
                    if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Per-object metadata budget exceeded.");
                    var metadata = destination($"metadata/{relativePackage}--{ordinal:D4}--{SafeLeaf(obj.Name)}.json");
                    File.WriteAllText(metadata, json);
                    var material = obj is UMaterialInterface;
                    if (material) File.WriteAllText(destination($"materials/{relativePackage}.properties.json"), json);
                    conversionMap.TryGetValue((i, ordinal), out var conversion);
                    records.Add(new { Ordinal = ordinal, Name = obj.Name, Type = obj.GetType().FullName, MetadataFile = Path.GetRelativePath(output, metadata), MaterialProperties = material, Conversion = conversion });
                }
                chunkRows[i] = new { item.Kind, item.Path, Objects = records };
                chunkLogs[i] = $"{item.Kind}: {item.Path}: {exports.Length} objects";
            }
            catch (Exception error)
            {
                var msg = error.GetBaseException().Message;
                Volatile.Write(ref failedFlag, 1);
                Interlocked.CompareExchange(ref firstError, msg, null);
                chunkRows[i] = new { item.Kind, item.Path, Error = msg, ExceptionType = error.GetBaseException().GetType().FullName };
                chunkLogs[i] = $"FAILED {item.Path}: {msg}";
            }
        });

        for (var i = 0; i < count; i++)
        {
            rows.Add(chunkRows[i]);
            Console.WriteLine(chunkLogs[i]);
        }

        return (Volatile.Read(ref failedFlag) != 0, Volatile.Read(ref firstError));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<(bool Failed, bool StoppedByGame, string? FirstError)> ExecuteJobAsync(
        DefaultFileProvider provider, string mappingSha, string jobPath, string output, JobItem[] items,
        Dictionary<string, string> sourceHashes, List<ContainerMeta> metas, List<string> encrypted, int mounted, bool fullShaCheck)
    {
        Directory.CreateDirectory(output);
        var rows = new List<object>(items.Length);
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

        var idx = 0;
        var exportItemsSinceGc = 0;
        var itemsSinceGameCheck = GameCheckInterval; // force check at start
        while (idx < items.Length && !stoppedByGame)
        {
            if (items[idx].Kind == "metadata")
            {
                var runEnd = idx + 1;
                while (runEnd < items.Length && items[runEnd].Kind == "metadata") runEnd++;
                var (runFailed, runStopped, runError) = await ProcessMetadataRunAsync(provider, output, Destination, items, idx, runEnd - idx, rows, idx);
                if (runFailed) failed = true;
                if (runStopped) stoppedByGame = true;
                firstError ??= runError;
                idx = runEnd;
                itemsSinceGameCheck = GameCheckInterval;
            }
            else
            {
                if (itemsSinceGameCheck >= GameCheckInterval)
                {
                    itemsSinceGameCheck = 0;
                    if (GameRunning())
                    {
                        stoppedByGame = true;
                        failed = true;
                        firstError ??= "REFUSED: a VALORANT process started during export";
                        break;
                    }
                }
                var chunkEnd = idx + 1;
                while (chunkEnd < items.Length && chunkEnd - idx < ExportChunkSize && items[chunkEnd].Kind == "export") chunkEnd++;
                var chunkLen = chunkEnd - idx;
                var (chunkFailed, chunkError) = await ProcessExportChunkAsync(provider, output, Destination, items, idx, chunkLen, rows);
                if (chunkFailed) failed = true;
                firstError ??= chunkError;
                idx = chunkEnd;
                itemsSinceGameCheck += chunkLen;
                exportItemsSinceGc += chunkLen;

                if (Environment.WorkingSet >= WorkingSetGcThreshold)
                {
                    exportItemsSinceGc = 0;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                    GC.WaitForPendingFinalizers();
                    if (Environment.WorkingSet >= WorkingSetGcThreshold)
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
                }
                else if (exportItemsSinceGc >= 24 && GC.GetTotalMemory(false) >= 520L * 1024 * 1024)
                {
                    exportItemsSinceGc = 0;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                }
            }
        }

        var unchanged = fullShaCheck
            ? ContainersShaUnchanged(sourceHashes)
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
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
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

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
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

        var unchanged = ContainersShaUnchanged(sourceHashes);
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

    public static async Task<int> RunServerAsync(string[] args)
    {
        string root, paks, mapping;
        try
        {
            if (args.Length != 5)
                throw new InvalidDataException("Usage: CharacterAssetExport <bundle> <paks> <mapping> --server <output-root>");
            paks = Path.GetFullPath(args[1]);
            mapping = Path.GetFullPath(args[2]);
            root = Path.GetFullPath(args[4]);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
            if (!Directory.Exists(paks) || !File.Exists(mapping)) throw new InvalidDataException("Missing archive directory or mapping file.");
            if (!OutputAllowed(root, paks, Program.Bundle))
            { Console.Error.WriteLine("REFUSED: output root must be outside the game install and dependency bundle without reparse points"); return 4; }
            if (GameRunning())
            { Console.Error.WriteLine("REFUSED: VALORANT is running; close the game before offline asset export."); return 3; }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Invalid input: " + error.GetBaseException().Message);
            return 2;
        }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        var mappingSha = Sha(mapping);
        var emptyDir = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        Dictionary<string, string> sourceHashes = [];
        List<ContainerMeta> metas = [];
        List<string> encrypted = [];
        var mounted = 0;
        var serverExit = 0;

        static void WriteJobDone(int exitCode, double seconds, string? error)
        {
            Console.WriteLine("JOB_DONE " + JsonSerializer.Serialize(new { exit = exitCode, seconds = Math.Round(seconds, 3), error }));
            Console.Out.Flush();
        }

        try
        {
            var mountWatch = Stopwatch.StartNew();
            (provider, sourceHashes, metas, encrypted, mounted) = MountProvider(paks, mapping, emptyDir);
            var mountSeconds = mountWatch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);

            Console.WriteLine("SERVER_READY " + JsonSerializer.Serialize(new { mountSeconds = Math.Round(mountSeconds, 3) }));
            Console.Out.Flush();

            while (Console.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var jobWatch = Stopwatch.StartNew();
                string? jobStr = null;
                string? outStr = null;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var elem = doc.RootElement;
                    if (elem.TryGetProperty("cmd", out var cmdProp) && string.Equals(cmdProp.GetString(), "quit", StringComparison.OrdinalIgnoreCase))
                        break;
                    jobStr = elem.GetProperty("job").GetString();
                    outStr = elem.GetProperty("out").GetString();
                }
                catch (Exception error)
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Invalid request: " + error.GetBaseException().Message);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(jobStr) || string.IsNullOrWhiteSpace(outStr))
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Request requires non-empty 'job' and 'out' paths.");
                    continue;
                }

                string jobFull, outFull;
                try
                {
                    jobFull = Path.GetFullPath(jobStr);
                    outFull = Path.GetFullPath(outStr);
                }
                catch (Exception error)
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Invalid path: " + error.GetBaseException().Message);
                    continue;
                }

                if (!Under(outFull, root))
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Output escaped the output root: " + outFull);
                    continue;
                }
                if (!OutputAllowed(outFull, paks, Program.Bundle))
                {
                    WriteJobDone(4, jobWatch.Elapsed.TotalSeconds, "REFUSED: output must be outside the game install and dependency bundle without reparse points");
                    continue;
                }
                if (Directory.Exists(outFull) || File.Exists(outFull))
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Output already exists; never overwrite an export: " + outFull);
                    continue;
                }
                if (GameRunning())
                {
                    const string msg = "REFUSED: VALORANT is running; close the game before offline asset export.";
                    WriteJobDone(3, jobWatch.Elapsed.TotalSeconds, msg);
                    serverExit = 3;
                    break;
                }
                if (!ContainersMetadataUnchanged(metas))
                {
                    const string msg = "Source archive metadata changed during export.";
                    WriteJobDone(6, jobWatch.Elapsed.TotalSeconds, msg);
                    serverExit = 6;
                    break;
                }

                JobItem[] items;
                try
                {
                    items = ReadJob(jobFull);
                }
                catch (Exception error)
                {
                    WriteJobDone(2, jobWatch.Elapsed.TotalSeconds, "Invalid job: " + error.GetBaseException().Message);
                    continue;
                }

                int jobExit;
                string? jobError = null;
                try
                {
                    var (failed, stoppedByGame, firstError) = await ExecuteJobAsync(provider, mappingSha, jobFull, outFull, items, sourceHashes, metas, encrypted, mounted, fullShaCheck: false);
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

                WriteJobDone(jobExit, jobWatch.Elapsed.TotalSeconds, jobError);

                if (jobExit is 3 or 6)
                {
                    serverExit = jobExit;
                    break;
                }

                if (Environment.WorkingSet >= WorkingSetGcThreshold || GC.GetTotalMemory(false) >= ready + 360L * 1024 * 1024)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                }
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            serverExit = 1;
        }
        finally
        {
            provider?.Dispose();
            try { if (Directory.Exists(emptyDir)) Directory.Delete(emptyDir, true); } catch { }
        }

        if (sourceHashes.Count > 0 && !ContainersShaUnchanged(sourceHashes))
        {
            Console.Error.WriteLine("Source archive metadata changed during export.");
            serverExit = 6;
        }
        if (GameRunning())
        {
            Console.Error.WriteLine("REFUSED: VALORANT is running at completion.");
            serverExit = 3;
        }
        return serverExit;
    }
}
