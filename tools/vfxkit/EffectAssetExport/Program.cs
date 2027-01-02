// Offline export of effect data from an installed game's unencrypted archives. The game folder is read-only input.
// Usage: EffectAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> <output-root>
//        EffectAssetExport <bundle> <paks> <mapping> --batch <batch.json> <output-root>
//        EffectAssetExport <bundle> <paks> <mapping> --server <output-root>
//        EffectAssetExport <bundle> --self-test
// Job: effect-export-job/1 {schema, folders:[...], exclude:[regex...], roots:[package...], follow:bool}
//   folders  every blueprint class package below these folders is exported (found from the package headers, never from a replay)
//   exclude  packages whose path matches one of these are neither listed nor followed
//   roots    packages exported whatever they are (animations included)
//   follow   also export what those packages name: parent classes, effect containers, particle systems, materials with their
//            parents and textures, meshes with their materials, curves. Animations are only exported as roots. What only a class's
//            script names is found in the package's list of used assets and written under "Uses" beside its objects.
// Output: packages/<package>.json (every object of the package as the reader describes it, with its number in the package, and
//   what else is needed: material parameters, mesh bones/slots/sockets, clip facts), export/<package>.png|.glb, clips/<package>.f32
//   (float32 little-endian [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz], bone-local, centimetres, left-handed Z-up), and
//   export-results.json. A package that cannot be read is listed there with its reason; the others are still exported.
// It never launches the game, uses the network, reads keys or writes inside the installation; the game must be closed.
// Exit: 0 finished, 1 a source archive changed or the export stopped, 2 arguments or refusal, 3 the game is running, 4 path/reparse refusal.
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
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using Newtonsoft.Json.Linq;

static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        var test = args.Length == 2 && args[1] == "--self-test";
        var server = args.Length == 5 && args[3] == "--server";
        if (args.Length != 6 && !test && !server)
        {
            Console.Error.WriteLine("Usage: EffectAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> <output-root>");
            Console.Error.WriteLine("       EffectAssetExport <bundle> <paks> <mapping> --batch <batch.json> <output-root>");
            Console.Error.WriteLine("       EffectAssetExport <bundle> <paks> <mapping> --server <output-root>");
            return 2;
        }
        Bundle = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        { var path = Path.Combine(Bundle, name.Name + ".dll"); return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null; };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, name) =>
        {
            var path = Path.Combine(Bundle, Path.GetFileName(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll"));
            return File.Exists(path) ? NativeLibrary.Load(path) : IntPtr.Zero;
        };
        try { return test ? RunSelfTest() : Start(args); }
        catch (Exception error) { Console.Error.WriteLine("REFUSED: " + error.GetBaseException().Message); return 2; }
    }
    // Kept out of Main so the reader's types load only after the resolvers exist.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunSelfTest() => Job.SelfTest();
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string[] args) => args[3] == "--server" ? Exporter.RunServer(args) : args[3] == "--batch" ? Exporter.RunBatch(args) : Exporter.Run(args);
}

sealed record BatchJobEntry(string JobPath, string OutputDir);

/// <summary>The job file and the package names in it; nothing here touches the reader library.</summary>
sealed record Job(string[] Folders, Regex[] Exclude, string[] Roots, bool Follow)
{
    public static BatchJobEntry[] ReadBatch(string text)
    {
        using var document = JsonDocument.Parse(text); var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "mvm-exporter-batch/1") throw new InvalidDataException("Unknown batch schema.");
        var entries = root.GetProperty("jobs").EnumerateArray().Select(entry =>
        {
            var job = entry.GetProperty("job").GetString();
            var outDir = entry.GetProperty("out").GetString();
            if (string.IsNullOrWhiteSpace(job) || string.IsNullOrWhiteSpace(outDir))
                throw new InvalidDataException("Batch job entry requires non-empty 'job' and 'out' paths.");
            return new BatchJobEntry(Path.GetFullPath(job), Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar));
        }).ToArray();
        if (entries.Length is < 1 or > 512) throw new InvalidDataException("Batch must contain 1..512 jobs.");
        if (entries.Select(e => e.OutputDir).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new InvalidDataException("Duplicate batch output directories are refused.");
        return entries;
    }

    public static Job Read(string text)
    {
        using var document = JsonDocument.Parse(text); var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "effect-export-job/1") throw new InvalidDataException("Unknown job schema.");
        string[] List(string name) => root.TryGetProperty(name, out var value) ? value.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
        var job = new Job(List("folders"), List("exclude").Select(x => new Regex(x, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))).ToArray(),
            List("roots").Select(Package).ToArray(), !root.TryGetProperty("follow", out var follow) || follow.GetBoolean());
        if (job.Folders.Length + job.Roots.Length == 0 || job.Folders.Length > 64 || job.Roots.Length > 5000 || job.Exclude.Length > 64) throw new InvalidDataException("A job needs 1 to 64 folders or 1 to 5000 packages.");
        if (job.Folders.Any(f => !f.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !f.EndsWith('/') || f.Split('/')[..^1].Any(p => p is "" or "." or ".."))) throw new InvalidDataException("Folders must be under ShooterGame/Content/ and end with a slash.");
        return job;
    }
    public static string Package(string raw)
    {
        var path = raw.Replace('\\', '/');
        if (!path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) && !path.StartsWith("Engine/Content/", StringComparison.Ordinal) || !path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
            || path.Length > 400 || path.Split('/').Any(part => part is ".." or "." or "") || path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0) throw new InvalidDataException("Invalid package path: " + raw);
        return path;
    }
    /// <summary>"/Game/A/B.B" or "/Game/A/B.12" to the package file it lives in; null for script and unknown roots.</summary>
    public static string? PackageOf(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var slash = reference.LastIndexOf('/'); var dot = reference.IndexOf('.', slash + 1); var path = dot < 0 ? reference : reference[..dot];
        if (path.StartsWith("/Game/", StringComparison.Ordinal)) path = "ShooterGame/Content/" + path[6..];
        else if (path.StartsWith("/Engine/", StringComparison.Ordinal)) path = "Engine/Content/" + path[8..];
        else if (!path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) && !path.StartsWith("Engine/Content/", StringComparison.Ordinal)) return null;
        try { return Package(path + ".uasset"); } catch (InvalidDataException) { return null; }
    }
    public static string Game(string package)
    {
        var path = package.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) ? package[..^7] : package;
        return path.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) ? "/Game/" + path[20..] : path.StartsWith("Engine/Content/", StringComparison.Ordinal) ? "/Engine/" + path[15..] : path;
    }
    public static string Leaf(string package) { var name = package[(package.LastIndexOf('/') + 1)..]; return name.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) ? name[..^7] : name; }
    public bool Excluded(string package) => Exclude.Any(x => x.IsMatch(package));
    public static bool Draws(string kind) => kind is "particle" or "material" or "mesh";

    /// <summary>What a reference inside an object asks for: the kind of asset, or null when it is not part of an effect.</summary>
    public static string? Wanted(string className, string package) => className switch
    {
        "ParticleSystem" or "StaticMesh" or "SkeletalMesh" or "CurveFloat" or "CurveLinearColor" or "CurveVector" => className,
        "MaterialParameterCollection" => "Collection", // numbers many materials share
        _ when className.StartsWith("Material", StringComparison.Ordinal) && !className.StartsWith("MaterialParameterCollection", StringComparison.Ordinal) && !className.StartsWith("MaterialFunction", StringComparison.Ordinal) => "Material",
        _ when Leaf(package) is var leaf && (leaf.StartsWith("FXC_", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("Comp_FXC_", StringComparison.OrdinalIgnoreCase)) => "Class",
        _ => null
    };
    /// <summary>Every (class, package) an object's description names outside its own package. Parent classes count whatever they are called.</summary>
    public static IEnumerable<(string Class, string Package)> References(JToken token, string own, bool textures)
    {
        var stack = new Stack<(JToken Token, bool Parent)>(); stack.Push((token, false));
        while (stack.TryPop(out var at))
        {
            if (at.Token is JArray list) { foreach (var item in list) stack.Push((item, at.Parent)); continue; }
            if (at.Token is not JObject obj) continue;
            if (obj["ObjectName"] is JValue { Value: string name } && obj["ObjectPath"] is JValue { Value: string path } && PackageOf(path) is { } package && !package.Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                var quote = name.IndexOf('\''); var type = quote > 0 ? name[..quote] : "";
                if (at.Parent) yield return ("Class", package);
                else if (textures && type.StartsWith("Texture", StringComparison.Ordinal)) yield return ("Texture", package);
                else if (Wanted(type, package) is { } wanted) yield return (wanted, package);
            }
            else if (obj["AssetPathName"] is JValue { Value: string soft } && PackageOf(soft) is { } target && !target.Equals(own, StringComparison.OrdinalIgnoreCase)) yield return ("Soft", target);
            foreach (var property in obj.Properties()) if (property.Value is JContainer) stack.Push((property.Value, property.Name is "Super" or "SuperStruct"));
        }
    }

    /// <summary>What a class package uses of an effect by its own list of used assets. A script's names are in no object's description.</summary>
    public static (string Class, string Package)[] Uses(IEnumerable<(string? Class, string? Path)> used, string own) => used
        .Select(x => (Class: x.Class ?? "", Package: PackageOf(x.Path) ?? "")).Where(x => x.Package.Length > 0 && !x.Package.Equals(own, StringComparison.OrdinalIgnoreCase) && Wanted(x.Class, x.Package) is not null)
        .Distinct().OrderBy(x => x.Package, StringComparer.Ordinal).ThenBy(x => x.Class, StringComparer.Ordinal).ToArray();

    public static int SelfTest()
    {
        static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("self test: " + what); }
        static bool Refuses(string text) { try { Read(text); return false; } catch (Exception e) when (e is InvalidDataException or KeyNotFoundException) { return true; } }
        static bool RefusesBatch(string text) { try { ReadBatch(text); return false; } catch (Exception e) when (e is InvalidDataException or KeyNotFoundException) { return true; } }
        var job = Read("{\"schema\":\"effect-export-job/1\",\"folders\":[\"ShooterGame/Content/Characters/Test/\"],\"exclude\":[\"/Console/\"]}");
        Check(job.Follow && job.Roots.Length == 0 && job.Excluded("ShooterGame/Content/Characters/Test/Console/A.uasset") && !job.Excluded("ShooterGame/Content/Characters/Test/A.uasset"), "folders and exclusions"); Check(Draws("material") && !Draws("class") && !Draws(""), "what draws");
        foreach (var bad in new[] { "{\"schema\":\"other\"}", "{\"schema\":\"effect-export-job/1\"}", "{\"schema\":\"effect-export-job/1\",\"folders\":[\"ShooterGame/Content/../x/\"]}", "{\"schema\":\"effect-export-job/1\",\"roots\":[\"C:/x.uasset\"]}" }) Check(Refuses(bad), "refused job " + bad);
        var batch = ReadBatch("{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[{\"job\":\"a.json\",\"out\":\"out-a\"},{\"job\":\"b.json\",\"out\":\"out-b\"}]}");
        Check(batch.Length == 2, "batch manifest");
        foreach (var bad in new[] { "{\"schema\":\"other\",\"jobs\":[{\"job\":\"a\",\"out\":\"b\"}]}", "{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[]}", "{\"schema\":\"mvm-exporter-batch/1\",\"jobs\":[{\"job\":\"a\",\"out\":\"dup\"},{\"job\":\"b\",\"out\":\"dup\"}]}" }) Check(RefusesBatch(bad), "refused batch " + bad);
        Check(PackageOf("/Game/A/B.12") == "ShooterGame/Content/A/B.uasset" && PackageOf("/Engine/A/B.B") == "Engine/Content/A/B.uasset" && PackageOf("/Script/Engine.Actor") is null && PackageOf("/Game/A/../B.B") is null, "package names");
        static byte[] Halves(params float[] values) => values.SelectMany(v => BitConverter.GetBytes((Half)v)).ToArray();
        static bool Dark(byte[] data, int width) { try { Exporter.Gradients(data, width, 1); return false; } catch (InvalidDataException) { return true; } }
        Check(Exporter.Gradients(Halves(1, .5f, 0, 1, 0, 0, 1, 0), 2, 1).SequenceEqual(new byte[] { 0, 128, 255, 255, 255, 0, 0, 0 }), "gradients as a picture"); Check(Dark(Halves(1, 2, 0, 1), 1) && Dark(Halves(1, 1, 0, 1), 2) && Dark(Halves(1, float.NaN, 0, 1), 1), "gradients that are refused");
        Check(Game("ShooterGame/Content/A/B.uasset") == "/Game/A/B" && Game("Engine/Content/A/B") == "/Engine/A/B", "game names");
        var token = JToken.Parse("""{"Super":{"ObjectName":"BlueprintGeneratedClass'Parent_C'","ObjectPath":"/Game/A/Parent.1"},"Properties":{"T":{"ObjectName":"ParticleSystem'P'","ObjectPath":"/Game/A/P.0"},"Own":{"ObjectName":"SceneComponent'S'","ObjectPath":"/Game/A/Own.3"},"Other":{"ObjectName":"BlueprintGeneratedClass'Pistol_C'","ObjectPath":"/Game/A/Pistol.1"},"Fx":[{"ObjectName":"BlueprintGeneratedClass'FXC_A_C'","ObjectPath":"/Game/A/FXC_A.1"}],"Tex":{"ObjectName":"Texture2D'X'","ObjectPath":"/Game/A/X.0"},"Soft":{"AssetPathName":"/Game/A/M.M","SubPathString":""}}}""");
        var found = References(token, "ShooterGame/Content/A/Own.uasset", false).Select(x => x.Class + ":" + Leaf(x.Package)).Order(StringComparer.Ordinal).ToArray();
        Check(found.SequenceEqual(["Class:FXC_A", "Class:Parent", "ParticleSystem:P", "Soft:M"]), "references " + string.Join(",", found));
        var uses = Uses([("MaterialInstanceConstant", "/Game/A/Wall.Wall"), ("MaterialInstanceConstant", "/Game/A/Wall.Wall"), ("AkAudioEvent", "/Game/A/Play.Play"), ("BlueprintGeneratedClass", "/Game/A/Other.Other_C"),
            ("BlueprintGeneratedClass", "/Game/A/FXC_B.FXC_B_C"), ("ParticleSystem", "/Game/A/Own.Own"), ("Class", "/Script/Engine.Actor"), (null, null)], "ShooterGame/Content/A/Own.uasset");
        Check(uses.Select(x => x.Class + ":" + Leaf(x.Package)).SequenceEqual(["BlueprintGeneratedClass:FXC_B", "MaterialInstanceConstant:Wall"]), "used assets");
        Check(References(token, "", true).Any(x => x.Class == "Texture"), "texture references");
        Check(Exporter.Bc7Colours(), "BC7 colours");
        Check(CubePicture.Checks(), "round pictures");
        Check(FastPictures.SelfTest(), "fast PNG encoder pixel equality");
        Console.WriteLine("PASS: job, batch manifest, package names, references, fast PNG and picture colours (no game files read)"); return 0;
    }
}

static class Exporter
{
    const int MaxPackages = 12000;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static string Output = "";
    static DefaultFileProvider Provider = null!;
    static Job Work = null!;
    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase); // package -> kind, "" = not wanted (safe to share across batch)
    static readonly Queue<(string Package, string Via)> Queue = new();
    static readonly HashSet<string> Queued = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<PackageRow> Rows = [];
    static List<ShaderText.Library>? Shaders; // shader archive index (safe to share across batch/server)
    static readonly HashSet<string> Kept = [];
    static readonly ConcurrentDictionary<string, string> BatchKeptShaders = new(StringComparer.OrdinalIgnoreCase); // shader hash name -> first written disk path
    static readonly Dictionary<string, (bool HasDrawn, string? DrawnJson, string? NotDrawn, string[] ShaderFiles)> BatchMaterialShaders = new(StringComparer.OrdinalIgnoreCase);

    sealed class PackageRow
    {
        public string Package { get; init; } = "";
        public string Kind { get; init; } = "";
        public string? Via { get; init; }
        public string? File { get; set; }
        public List<string> Files { get; init; } = [];
        public string? Error { get; set; }
        public double Seconds { get; set; }
    }

    sealed record ContainerMeta(string Path, string Sha256, long Length, DateTime LastWriteUtc);
    sealed record BatchJobResult(int Index, string Job, string Out, int ExitCode, bool Passed, double Seconds, string? Error);

    /// <summary>One compiled program as text; many materials share one, so it is stored once under its hash (and hardlinked across batch jobs).</summary>
    static string Keep(object program)
    {
        var bytes = Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(program)); var name = "shaders/" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..32] + ".json";
        if (Kept.Add(name))
        {
            var dest = Path.Combine(Output, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.Combine(Output, "shaders"));
            if (BatchKeptShaders.TryGetValue(name, out var existing) && File.Exists(existing))
                FastPictures.LinkOrCopy(existing, dest);
            else
            {
                File.WriteAllBytes(dest, bytes);
                BatchKeptShaders[name] = dest;
            }
        }
        return name;
    }

    static string Sha(string path) { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
    static string Rel(string full) => Path.GetRelativePath(Output, full).Replace('\\', '/');
    static float[] Q(FQuat q) => [q.X, q.Y, q.Z, q.W];
    static float[] V(FVector v) => [v.X, v.Y, v.Z];
    static string? PathOf(FPackageIndex? index)
    {
        if (index == null || index.IsNull) return null;
        try { return index.ResolvedObject?.GetPathName(); } catch { return index.Name; }
    }
    static string Destination(string folder, string package, string suffix)
    {
        var path = Path.GetFullPath(Path.Combine(Output, folder, (package.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) ? package[..^7] : package).Replace('/', Path.DirectorySeparatorChar) + suffix));
        if (!path.StartsWith(Output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A generated path left the output folder.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); return path;
    }

    /// <summary>The kind of a package from its export table alone; no object is read for this.</summary>
    static string Kind(IPackage package)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (package is IoPackage io) foreach (var export in io.ExportMap) names.Add(io.ResolveObjectIndex(export.ClassIndex)?.Name.Text ?? "");
        else foreach (var export in package.GetExports()) names.Add(export.ExportType);
        if (names.Contains("BlueprintGeneratedClass")) return "class";
        if (names.Contains("ParticleSystem")) return "particle";
        if (names.Contains("Material") || names.Contains("MaterialInstanceConstant")) return "material";
        if (names.Contains("MaterialParameterCollection")) return "collection";
        if (names.Contains("StaticMesh") || names.Contains("SkeletalMesh")) return "mesh";
        if (names.Contains("Texture2D") || names.Contains("TextureCube") || names.Contains("CurveLinearColorAtlas")) return "texture";
        if (names.Contains("CurveFloat") || names.Contains("CurveLinearColor") || names.Contains("CurveVector")) return "curve";
        if (names.Contains("AnimSequence") || names.Contains("AnimMontage") || names.Any(n => n.StartsWith("BlendSpace", StringComparison.Ordinal))) return "animation";
        if (names.Contains("Skeleton")) return "skeleton";
        return names.Contains("AnimBlueprintGeneratedClass") ? "animgraph" : "";
    }
    static string KindOf(string package)
    {
        if (Known.TryGetValue(package, out var kind)) return kind;
        try { kind = Provider.Files.ContainsKey(package) ? Kind(Provider.LoadPackage(package)) : "missing"; } catch { kind = "unreadable"; }
        return Known[package] = kind;
    }
    // What an effect, a material or a mesh draws with is read wherever it lies; the exclusions are about classes and what they name.
    static void Ask(string package, string via) { if ((Job.Draws(via.Length > 0 ? KindOf(via) : "") || !Work.Excluded(package)) && Queued.Add(package)) Queue.Enqueue((package, via)); }

    static object[] Bones(FReferenceSkeleton reference) => reference.FinalRefBoneInfo.Select((bone, i) =>
    { var pose = reference.FinalRefBonePose[i]; return (object)new { Index = i, Name = bone.Name.Text, bone.ParentIndex, RotationUEQuat = Q(pose.Rotation), TranslationUECm = V(pose.Translation), Scale3D = V(pose.Scale3D) }; }).ToArray();
    static object[] Sockets(FPackageIndex[]? sockets) => (sockets ?? []).Select(index =>
    {
        try
        {
            if (index.TryLoad<USkeletalMeshSocket>(out var s) && s != null)
                return (object)new { Name = s.SocketName.Text, Bone = s.BoneName.Text, RelativeLocationUECm = V(s.RelativeLocation), RelativeRotationUEDeg = new { s.RelativeRotation.Pitch, s.RelativeRotation.Yaw, s.RelativeRotation.Roll }, RelativeScale = V(s.RelativeScale) };
        }
        catch (Exception) { /* listed as unresolved below */ }
        return new { Unresolved = PathOf(index) };
    }).ToArray();
    // Only what the picture itself says: the reading library gives "nearest" for every picture that says nothing, which the engine smooths.
    static string? SetFilter(UObject texture) => texture.Properties.FirstOrDefault(p => p.Name.Text == "Filter")?.Tag?.GenericValue?.ToString();
    static object SkeletonInfo(USkeleton skeleton) => new { Object = skeleton.GetPathName(), BoneCount = skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length, Bones = Bones(skeleton.ReferenceSkeleton),
        BoneTranslationRetargeting = skeleton.BoneTree?.Select(x => x.ToString()).ToArray(), Sockets = Sockets(skeleton.Sockets) };

    static readonly ConcurrentDictionary<string, (string RelUnderExport, string DiskPath)[]> BatchKeptMeshes = new(StringComparer.OrdinalIgnoreCase);

    static async Task<string[]> Convert_(UObject obj, string? outputDir = null)
    {
        var outRoot = outputDir ?? Output;
        var exportDir = Path.Combine(outRoot, "export");
        var objPath = obj.GetPathName();
        if (obj is UStaticMesh or USkeletalMesh && BatchKeptMeshes.TryGetValue(objPath, out var cached) && cached.Length > 0 && cached.All(c => File.Exists(c.DiskPath)))
        {
            var linked = new string[cached.Length];
            for (var i = 0; i < cached.Length; i++)
            {
                var dest = Path.GetFullPath(Path.Combine(exportDir, cached[i].RelUnderExport.Replace('/', Path.DirectorySeparatorChar)));
                FastPictures.LinkOrCopy(cached[i].DiskPath, dest);
                linked[i] = Path.GetRelativePath(outRoot, dest).Replace('\\', '/');
            }
            return linked;
        }
        var session = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce }; if (obj is UTexture2D) FastPictures.AddTo(session, obj, exportDir); session.Add(obj);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var results = await session.RunAsync(exportDir, new ExportOptions(meshFormat: EMeshFormat.Gltf2, textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false, exportMaterials: false, exportMorphTargets: false), ct: timeout.Token);
        FastPictures.RecordResults(exportDir, results);
        session.Clear();
        if (results.Count == 0) throw new InvalidDataException("the converter wrote nothing for " + obj.Name);
        if (results.FirstOrDefault(r => !r.Success) is { } bad) throw new InvalidDataException(bad.Error?.GetBaseException().Message ?? "conversion failed");
        var diskPaths = results.SelectMany(r => r.DiskFilePaths ?? []).Select(Path.GetFullPath).ToArray();
        if (obj is UStaticMesh or USkeletalMesh && diskPaths.Length > 0)
        {
            var fullExport = Path.GetFullPath(exportDir);
            BatchKeptMeshes[objPath] = diskPaths.Select(p => (Path.GetRelativePath(fullExport, p).Replace('\\', '/'), p)).ToArray();
        }
        return diskPaths.Select(p => Path.GetRelativePath(outRoot, p).Replace('\\', '/')).ToArray();
    }

    /// <summary>A BC7 picture as it is stored. The reader's own conversion with the managed decoder writes red and blue the wrong way round.</summary>
    static byte[]? Bc7(byte[]? data, int width, int height)
    {
        if (data is null || width is < 1 or > 16384 || height is < 1 or > 16384 || data.Length < (width + 3) / 4 * ((height + 3) / 4) * 16) return null;
        AssetRipper.TextureDecoder.Bc.Bc7.Decompress<AssetRipper.TextureDecoder.Rgb.Formats.ColorBGRA<byte>, byte>(data, width, height, out byte[] bgra); return bgra;
    }
    /// <summary>Gradients stored as half numbers, as an ordinary picture. Refused when one is brighter than such a picture can be.</summary>
    public static byte[] Gradients(byte[]? data, int width, int height)
    {
        if (data is null || width is < 1 or > 4096 || height is < 1 or > 4096 || data.Length != width * height * 8) throw new InvalidDataException("the gradients have an unexpected size");
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < bgra.Length; i++)
        {
            var value = (float)BitConverter.ToHalf(data, i * 2); if (!(value is >= -.002f and <= 1.002f)) throw new InvalidDataException("the gradients are brighter than a picture file holds");
            bgra[(i & ~3) + (i & 3) switch { 0 => 2, 2 => 0, var same => same }] = (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);
        }
        return bgra;
    }
    static void WritePng(string path, byte[] bgra, int width, int height) => FastPictures.WritePngBgra(path, bgra, width, height);
    public static bool Bc7Colours()
    {
        var block = new byte[16]; BitConverter.GetBytes(0x40UL | 0x3FFFUL << 7 | 0x3FFFUL << 49).CopyTo(block, 0); // one opaque red block (mode 6)
        return Bc7(block, 4, 4) is { } pixels && pixels[0] == 0 && pixels[1] == 0 && pixels[2] == 254 && pixels[3] == 254 && Bc7(block, 8, 4) is null;
    }

    /// <summary>One sequence as facts plus sampled poses on its own skeleton; additive clips are accumulated onto their base pose.</summary>
    static object Clip(UAnimSequence sequence, string package, List<Action> pkgWork)
    {
        if (!sequence.Skeleton.TryLoad<USkeleton>(out var skeleton) || skeleton is null) throw new InvalidDataException("the clip's skeleton is not readable");
        Ask(Job.PackageOf(skeleton.GetPathName()) ?? "", package);
        var converted = AnimConverter.ConvertAnims(skeleton, sequence).Sequences.Single(); var info = skeleton.ReferenceSkeleton.FinalRefBoneInfo; var bind = skeleton.ReferenceSkeleton.FinalRefBonePose;
        if (converted.NumFrames is <= 0 or > 8192 || converted.Tracks.Count != info.Length) throw new InvalidDataException($"the clip has {converted.NumFrames} frames and {converted.Tracks.Count} of {info.Length} bone tracks");
        var path = Destination("clips", package, ".f32");
        var boneCount = info.Length;
        var numFrames = converted.NumFrames;
        var expectedBytes = (long)numFrames * boneCount * 40L;
        pkgWork.Add(() =>
        {
            var row = new byte[boneCount * 40];
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            for (var frame = 0; frame < numFrames; frame++)
            {
                for (var i = 0; i < boneCount; i++)
                {
                    var q = bind[i].Rotation; var v = bind[i].Translation; var s = bind[i].Scale3D;
                    converted.Tracks[i].GetBoneTransform(frame, numFrames, ref q, ref v, ref s);
                    var at = row.AsSpan(i * 40);
                    BinaryPrimitives.WriteSingleLittleEndian(at[0..], q.X);
                    BinaryPrimitives.WriteSingleLittleEndian(at[4..], q.Y);
                    BinaryPrimitives.WriteSingleLittleEndian(at[8..], q.Z);
                    BinaryPrimitives.WriteSingleLittleEndian(at[12..], q.W);
                    BinaryPrimitives.WriteSingleLittleEndian(at[16..], v.X);
                    BinaryPrimitives.WriteSingleLittleEndian(at[20..], v.Y);
                    BinaryPrimitives.WriteSingleLittleEndian(at[24..], v.Z);
                    BinaryPrimitives.WriteSingleLittleEndian(at[28..], s.X);
                    BinaryPrimitives.WriteSingleLittleEndian(at[32..], s.Y);
                    BinaryPrimitives.WriteSingleLittleEndian(at[36..], s.Z);
                }
                stream.Write(row);
            }
        });
        var reference = sequence.RefPoseSeq?.GetPathName(); if (Job.PackageOf(reference) is { } basePose) Ask(basePose, package);
        bool Keyed(int bone) { try { return sequence.FindTrackForBoneIndex(bone) >= 0; } catch { return false; } }
        return new { sequence.Name, converted.NumFrames, converted.FramesPerSecond, converted.IsAdditive, AdditiveAnimType = sequence.AdditiveAnimType.ToString(), RefPoseType = sequence.RefPoseType.ToString(), RefPoseSeq = reference,
            sequence.RefFrameIndex, sequence.RateScale, sequence.SequenceLength, SkeletonPath = skeleton.GetPathName(), SkeletonBones = info.Length, Keyed = string.Concat(info.Select((_, i) => Keyed(i) ? '1' : '0')),
            Frames = Rel(path), Bytes = expectedBytes };
    }
    static object Montage(UAnimMontage montage, string package)
    {
        foreach (var track in montage.SlotAnimTracks ?? []) foreach (var segment in track.AnimTrack?.AnimSegments ?? []) if (Job.PackageOf(PathOf(segment.AnimReference)) is { } clip) Ask(clip, package);
        float length = 0; try { length = montage.CalculateSequenceLength(); } catch { }
        return new { montage.Name, LengthSeconds = length, montage.RateScale, SkeletonPath = PathOf(montage.Skeleton),
            Slots = (montage.SlotAnimTracks ?? []).Select(t => new { Slot = t.SlotName.Text, Segments = (t.AnimTrack?.AnimSegments ?? []).Select(s => new { Animation = PathOf(s.AnimReference), s.StartPos, s.AnimStartTime, s.AnimEndTime, s.AnimPlayRate, s.LoopingCount }).ToArray() }).ToArray(),
            CompositeSections = (montage.CompositeSections ?? []).Select(c => new { Name = c.SectionName.Text, Next = c.NextSectionName.Text, TimeSeconds = c.LinkValue, c.SlotIndex, c.SegmentIndex }).ToArray() };
    }
    static object Blend(UBlendSpaceBase blend, string package)
    {
        foreach (var sample in blend.SampleData ?? []) if (Job.PackageOf(PathOf(sample.Animation)) is { } clip) Ask(clip, package);
        return new { blend.Name, SkeletonPath = PathOf(blend.Skeleton), Samples = (blend.SampleData ?? []).Select(s => new { Animation = PathOf(s.Animation), SampleValue = V(s.SampleValue), s.RateScale }).ToArray() };
    }

    static IEnumerable<(string?, string?)> Imported(IPackage package)
    {
        if (package is not IoPackage io) yield break;
        foreach (var index in io.ImportMap)
        {
            (string?, string?) found; try { var used = io.ResolveObjectIndex(index); found = (used?.Class?.Name.Text, used?.GetPathName()); } catch (Exception e) when (e is not (IOException or OutOfMemoryException)) { continue; }
            yield return found;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<Task?> Export(string package, string via)
    {
        var watch = Stopwatch.StartNew(); var kind = KindOf(package); var files = new List<string>(); var pkgWork = new List<Action>();
        try
        {
            if (kind == "missing") throw new FileNotFoundException("not in the game's readable archives");
            var loaded = Provider.LoadPackage(package); var rows = new JArray(); object? facts = null; JToken? description = null; var follow = Work.Follow;
            var ioPkg = loaded as IoPackage;
            for (var ordinal = 0; ordinal < loaded.ExportsLazy.Length; ordinal++)
            {
                if (ioPkg is not null && ordinal < ioPkg.ExportMap.Length)
                {
                    var rawExport = ioPkg.ExportMap[ordinal];
                    var rawType = ioPkg.ResolveObjectIndex(rawExport.ClassIndex)?.Name.Text ?? "";
                    if (rawType is "Function" or "SkeletalBodySetup" or "BodySetup" or "NavCollision")
                    {
                        var rawName = new FName(rawExport.ObjectName, ioPkg.NameMap).Text;
                        rows.Add(new JObject { ["Ordinal"] = ordinal, ["Name"] = rawName, ["Type"] = rawType });
                        continue;
                    }
                    Provider.ReadShaderMaps = kind == "material" && rawType is "Material" or "MaterialInstanceConstant";
                }
                else
                {
                    Provider.ReadShaderMaps = kind == "material";
                }
                var obj = loaded.ExportsLazy[ordinal].Value; Provider.ReadShaderMaps = false; var type = obj.ExportType; var entry = new JObject { ["Ordinal"] = ordinal, ["Name"] = obj.Name, ["Type"] = type }; rows.Add(entry);
                switch (obj)
                {
                    case UStaticMesh mesh when kind == "mesh":
                    {
                        var slots = (mesh.StaticMaterials ?? []).Select((slot, i) => new { Index = i, Slot = slot.MaterialSlotName.Text, Material = PathOf(slot.MaterialInterface) }).ToArray();
                        facts = new { mesh.Name, MaterialSlots = slots }; if (follow) foreach (var slot in slots) if (Job.PackageOf(slot.Material) is { } m) Ask(m, package);
                        var capturedMesh = mesh;
                        var capturedOutput = Output;
                        pkgWork.Add(() => files.AddRange(Convert_(capturedMesh, capturedOutput).GetAwaiter().GetResult()));
                        continue;
                    }
                    case USkeletalMesh mesh when kind == "mesh":
                    {
                        var slots = (mesh.SkeletalMaterials ?? []).Select((slot, i) => new { Index = i, Slot = slot.MaterialSlotName.Text, Material = PathOf(slot.Material) }).ToArray();
                        USkeleton? skeleton = null; try { if (mesh.Skeleton is { IsNull: false } bound && bound.TryLoad<USkeleton>(out var loadedSkeleton)) skeleton = loadedSkeleton; } catch { }
                        facts = new { mesh.Name, SkeletonPath = PathOf(mesh.Skeleton), BoneCount = mesh.ReferenceSkeleton.FinalRefBoneInfo.Length, Bones = Bones(mesh.ReferenceSkeleton), MaterialSlots = slots, Sockets = Sockets(mesh.Sockets).Concat(skeleton is null ? [] : Sockets(skeleton.Sockets)).ToArray() };
                        if (follow) foreach (var slot in slots) if (Job.PackageOf(slot.Material) is { } m) Ask(m, package);
                        var capturedMesh = mesh;
                        var capturedOutput = Output;
                        pkgWork.Add(() => files.AddRange(Convert_(capturedMesh, capturedOutput).GetAwaiter().GetResult()));
                        continue;
                    }
                    case UCurveLinearColorAtlas gradients when kind == "texture":
                    {
                        // Colour gradients as rows of one picture. They are kept as an ordinary picture file, which holds 0 to 1 in 255 steps.
                        if (gradients.Format != EPixelFormat.PF_FloatRGBA || gradients.GetFirstMip() is not { } kept) throw new InvalidDataException("the gradients are not stored as expected");
                        var place = Path.GetFullPath(Path.Combine(Output, "export", package.TrimStart('/') + ".png"));
                        var gradData = kept.BulkData?.Data; var gradW = kept.SizeX; var gradH = kept.SizeY;
                        files.Add(Rel(place));
                        pkgWork.Add(() => WritePng(place, Gradients(gradData, gradW, gradH), gradW, gradH));
                        facts = new { gradients.Name, SRGB = false, Compression = "TC_VectorDisplacementmap", AddressX = "TA_Clamp", AddressY = "TA_Clamp", SetFilter = SetFilter(gradients), Format = "PF_B8G8R8A8", Gradients = true };
                        continue;
                    }
                    case UTexture2D texture when kind == "texture":
                    {
                        var exportDir = Path.Combine(Output, "export");
                        var objPath = texture.GetPathName();
                        if (FastPictures.TryLinkCached(objPath, exportDir, out var linkedPng))
                        {
                            files.Add(Rel(linkedPng));
                        }
                        else if (texture.Format == EPixelFormat.PF_BC7 && texture.GetFirstMip() is { } bc7Mip)
                        {
                            // Direct BC7 decode + fast PNG write offloaded to worker pool.
                            var savePath = FastPictures.SavePathOf(texture);
                            var place = Path.GetFullPath(Path.Combine(exportDir, savePath.Replace('/', Path.DirectorySeparatorChar) + ".png"));
                            if (!place.StartsWith(Output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A generated path left the output folder.");
                            var bc7Data = bc7Mip.BulkData?.Data; var bc7W = bc7Mip.SizeX; var bc7H = bc7Mip.SizeY;
                            var relPng = savePath + ".png";
                            files.Add(Rel(place));
                            pkgWork.Add(() =>
                            {
                                var bgra = Bc7(bc7Data, bc7W, bc7H) ?? throw new InvalidDataException("the BC7 picture has an unexpected size");
                                WritePng(place, bgra, bc7W, bc7H);
                                FastPictures.RecordWritten(objPath, relPng, place);
                            });
                        }
                        else
                        {
                            var savePath = FastPictures.SavePathOf(texture);
                            var place = Path.GetFullPath(Path.Combine(exportDir, savePath.Replace('/', Path.DirectorySeparatorChar) + ".png"));
                            if (!place.StartsWith(Output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A generated path left the output folder.");
                            var decoded = texture.DecodeMip(texture.GetFirstMipIndex(), ETexturePlatform.DesktopMobile);
                            if (decoded is not null)
                            {
                                var relPng = savePath + ".png";
                                files.Add(Rel(place));
                                pkgWork.Add(() =>
                                {
                                    using var bitmap = decoded.ToSkBitmap();
                                    using var pixels = bitmap.PeekPixels();
                                    var pngBytes = FastPictures.EncodePng(pixels);
                                    var dir = Path.GetDirectoryName(place);
                                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                                    File.WriteAllBytes(place, pngBytes);
                                    FastPictures.RecordWritten(objPath, relPng, place);
                                });
                            }
                            else
                            {
                                var exported = await Convert_(texture);
                                files.AddRange(exported);
                                if (exported.SingleOrDefault(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) is { } picture)
                                {
                                    var fullPic = Path.GetFullPath(Path.Combine(Output, picture));
                                    FastPictures.RecordWritten(objPath, Path.GetRelativePath(exportDir, fullPic), fullPic);
                                }
                            }
                        }
                        // One that holds more light than an ordinary picture file can is kept as the game has it, beside the ordinary one.
                        if (texture.Format is EPixelFormat.PF_FloatRGBA or EPixelFormat.PF_BC6H)
                        {
                            var place = Path.GetFullPath(Path.Combine(Output, "export", package.TrimStart('/') + ".dds"));
                            var hdrFormat = texture.Format.ToString();
                            var hdrMips = (texture.PlatformData?.Mips ?? []).Select(m => new CubePicture.Mip(m.SizeX, m.SizeY, m.BulkData?.Data ?? [])).ToArray();
                            files.Add(Rel(place));
                            pkgWork.Add(() =>
                            {
                                var dir = Path.GetDirectoryName(place);
                                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                                File.WriteAllBytes(place, CubePicture.Flat(hdrFormat, hdrMips));
                            });
                        }
                        facts = new { texture.Name, texture.SRGB, Compression = texture.CompressionSettings.ToString(), AddressX = texture.GetTextureAddressX().ToString(), AddressY = texture.GetTextureAddressY().ToString(), SetFilter = SetFilter(texture), Format = texture.Format.ToString() };
                        continue;
                    }
                    case UTextureCube around when kind == "texture":
                    {
                        // Six faces, kept exactly as the game stores them.
                        var place = Path.GetFullPath(Path.Combine(Output, "export", package.TrimStart('/') + ".dds"));
                        var faces = (around.PlatformData?.Mips ?? []).Select(m => new CubePicture.Mip(m.SizeX, m.SizeY, m.BulkData?.Data ?? [])).ToArray();
                        var side = faces[0].Width;
                        var cubeFormat = around.Format.ToString();
                        files.Add(Rel(place));
                        pkgWork.Add(() =>
                        {
                            var dir = Path.GetDirectoryName(place);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            File.WriteAllBytes(place, CubePicture.File(cubeFormat, faces));
                        });
                        facts = new { around.Name, around.SRGB, Compression = around.CompressionSettings.ToString(), SetFilter = SetFilter(around), Format = cubeFormat, Cube = true, Side = side, Sizes = faces.Length };
                        continue;
                    }
                    case USkeleton skeleton: facts = SkeletonInfo(skeleton); continue;
                    case UAnimSequence sequence: facts = Clip(sequence, package, pkgWork); break;
                    case UAnimMontage montage: facts = Montage(montage, package); break;
                    case UBlendSpaceBase blend: facts = Blend(blend, package); break;
                    case UMaterialInterface material when kind == "material":
                    {
                        // The values the parent graph supplies for parameters no instance sets.
                        var parameters = new CMaterialParams2(); material.GetParams(parameters, EMaterialDepth.TopLayerOnly);
                        var textures = parameters.Textures.ToDictionary(pair => pair.Key, pair => pair.Value.GetPathName());
                        description = new JObject { ["Textures"] = JObject.FromObject(textures), ["Parameters"] = JObject.FromObject(parameters) };
                        if (follow) foreach (var texture in textures.Values) if (Job.PackageOf(texture) is { } t) Ask(t, package);
                        // What the game itself draws this material with; cached across agents in batch/server mode so shared shaders are decoded once.
                        var matPath = material.GetPathName();
                        if (BatchMaterialShaders.TryGetValue(matPath, out var cachedShader))
                        {
                            foreach (var shaderName in cachedShader.ShaderFiles)
                            {
                                if (Kept.Add(shaderName) && BatchKeptShaders.TryGetValue(shaderName, out var existing) && File.Exists(existing))
                                {
                                    Directory.CreateDirectory(Path.Combine(Output, "shaders"));
                                    FastPictures.LinkOrCopy(existing, Path.Combine(Output, shaderName.Replace('/', Path.DirectorySeparatorChar)));
                                }
                            }
                            if (cachedShader.HasDrawn && cachedShader.DrawnJson is not null) description["Drawn"] = JToken.Parse(cachedShader.DrawnJson);
                            else if (cachedShader.NotDrawn is not null) description["NotDrawn"] = cachedShader.NotDrawn;
                        }
                        else
                        {
                            var shaderFiles = new List<string>();
                            string KeepTracked(object program) { var n = Keep(program); shaderFiles.Add(n); return n; }
                            try
                            {
                                if (ShaderText.Effect(Shaders ??= ShaderText.Libraries(Provider), material, KeepTracked) is { } drawn)
                                {
                                    var drawnJson = Newtonsoft.Json.JsonConvert.SerializeObject(drawn);
                                    BatchMaterialShaders[matPath] = (true, drawnJson, null, shaderFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                                    description["Drawn"] = JToken.Parse(drawnJson);
                                }
                                else
                                {
                                    BatchMaterialShaders[matPath] = (false, null, null, []);
                                }
                            }
                            catch (Exception e) when (e is not OutOfMemoryException)
                            {
                                var errMsg = e.GetBaseException().Message;
                                BatchMaterialShaders[matPath] = (false, null, errMsg, []);
                                description["NotDrawn"] = errMsg;
                            }
                        }
                        break;
                    }
                }
                if (type is "Function" or "AnimSequence" or "SkeletalBodySetup" or "BodySetup" or "NavCollision") continue; // names are enough
                var data = JObject.FromObject(obj); entry["Data"] = data;
                if (follow) foreach (var (wanted, target) in Job.References(data, package, kind == "material"))
                {
                    if (wanted == "Soft" && KindOf(target) is not ("particle" or "material" or "mesh" or "curve")) { if (KindOf(target) != "class" || Job.Wanted("", target) != "Class") continue; }
                    Ask(target, package);
                }
            }
            var document = new JObject { ["Package"] = Job.Game(package), ["Kind"] = kind, ["Objects"] = rows };
            if (kind == "class" && Job.Uses(Imported(loaded), package) is { Length: > 0 } uses)
            {
                document["Uses"] = new JArray(uses.Select(x => new JObject { ["Class"] = x.Class, ["Package"] = Job.Game(x.Package) }));
                if (follow) foreach (var use in uses) Ask(use.Package, package);
            }
            if (facts is not null) document["Facts"] = JToken.Parse(JsonSerializer.Serialize(facts));
            if (description is not null) document["Description"] = description;
            var pkgPath = Destination("packages", package, ".json");
            var row = new PackageRow { Package = Job.Game(package), Kind = kind, Via = via.Length == 0 ? null : Job.Game(via), File = Rel(pkgPath), Files = files, Error = null, Seconds = 0 };
            Rows.Add(row);
            return Task.Run(() =>
            {
                try
                {
                    foreach (var act in pkgWork) act();
                    using var writer = new Newtonsoft.Json.JsonTextWriter(new StreamWriter(new FileStream(pkgPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16), new UTF8Encoding(false))) { Formatting = Newtonsoft.Json.Formatting.None };
                    document.WriteTo(writer);
                }
                catch (Exception e)
                {
                    var msg = e.GetBaseException().GetType().Name + ": " + e.GetBaseException().Message.ReplaceLineEndings(" ");
                    if (msg.Length > 300) msg = msg[..300];
                    row.Error = msg;
                    row.File = null;
                    try { if (File.Exists(pkgPath)) File.Delete(pkgPath); } catch { }
                }
                finally
                {
                    row.Seconds = Math.Round(watch.Elapsed.TotalSeconds, 2);
                }
            });
        }
        catch (Exception e)
        {
            var error = e.GetBaseException().GetType().Name + ": " + e.GetBaseException().Message.ReplaceLineEndings(" ");
            if (error.Length > 300) error = error[..300];
            Rows.Add(new PackageRow { Package = Job.Game(package), Kind = kind, Via = via.Length == 0 ? null : Job.Game(via), File = null, Files = files, Error = error, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 2) });
            return null;
        }
    }

    static (DefaultFileProvider Provider, Dictionary<string, string> Sources, List<ContainerMeta> Metas, List<string> Encrypted, int Mounted, string[] AllUassets, Dictionary<string, Dictionary<string, string>> Enums)
        MountProvider(string paks, string mapping, string emptyDir)
    {
        // Every unencrypted container in the folder is mounted, so a package is read from wherever this build keeps it;
        // encrypted containers are never opened further and are listed in the results.
        var utocPaths = Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var unencryptedPaths = new List<string>(utocPaths.Length);
        var encrypted = new List<string>();
        foreach (var path in utocPaths)
        {
            int flags; using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { stream.Position = 80; flags = stream.ReadByte(); }
            if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
            if ((flags & 2) != 0) encrypted.Add(Path.GetFileName(path));
            else unencryptedPaths.Add(path);
        }
        var hashed = new ContainerMeta[unencryptedPaths.Count];
        Parallel.For(0, unencryptedPaths.Count, new ParallelOptions { MaxDegreeOfParallelism = FastPictures.AtOnce }, i =>
        {
            var path = unencryptedPaths[i];
            var sha = Sha(path);
            var info = new FileInfo(path);
            hashed[i] = new ContainerMeta(path, sha, info.Length, info.LastWriteTimeUtc);
        });
        var sources = new Dictionary<string, string>(unencryptedPaths.Count);
        var metas = new List<ContainerMeta>(unencryptedPaths.Count);
        foreach (var m in hashed)
        {
            sources[m.Path] = m.Sha256;
            metas.Add(m);
        }
        if (!sources.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The archive folder has no readable global container.");

        Directory.CreateDirectory(emptyDir);
        // The managed texture decoder: the reader folder has no native one.
        CUE4Parse_Conversion.Textures.TextureDecoder.UseAssetRipperTextureDecoder = true;
        var provider = new DefaultFileProvider(emptyDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase);
        try
        {
            provider.OnDemandOptions = null; provider.CustomEncryption = null; provider.UseLazyPackageSerialization = true; provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
            provider.Initialize(); foreach (var path in sources.Keys) provider.RegisterVfs(path);
            var mounted = provider.Mount();
            if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0) throw new InvalidDataException("Unexpected archive keys.");

            var allUassets = provider.Files.Values.Select(f => f.Path.Replace('\\', '/'))
                .Select(p => p.StartsWith("../../../") ? p[9..] : p)
                .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();

            // The names behind the surface numbers of physical materials; impact tables use the names.
            var enums = new Dictionary<string, Dictionary<string, string>>();
            foreach (var name in new[] { "EAresSurfaceType" })
                if (provider.MappingsContainer.MappingsForGame?.Enums.TryGetValue(name, out var values) == true) enums[name] = values.ToDictionary(v => v.Key.ToString()!, v => v.Value.ToString());

            return (provider, sources, metas, encrypted, mounted, allUassets, enums);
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

    static bool ContainersShaUnchanged(Dictionary<string, string> sources)
    {
        if (sources.Count == 0) return false;
        var ok = 1;
        Parallel.ForEach(sources, new ParallelOptions { MaxDegreeOfParallelism = FastPictures.AtOnce }, (source, state) =>
        {
            try
            {
                if (Sha(source.Key) != source.Value)
                {
                    Interlocked.Exchange(ref ok, 0);
                    state.Stop();
                }
            }
            catch
            {
                Interlocked.Exchange(ref ok, 0);
                state.Stop();
            }
        });
        return Volatile.Read(ref ok) == 1;
    }

    static async Task<(int ExitCode, string? Fatal)> ExecuteJobAsync(
        string jobPath, string outputDir, Job work, string mappingSha, string toolSha, string readerSha,
        Dictionary<string, string> sources, List<ContainerMeta> metas, List<string> encrypted, int mounted,
        string[] allUassets, Dictionary<string, Dictionary<string, string>> enums, double mountSeconds, long ready, bool fullShaCheck)
    {
        var watch = Stopwatch.StartNew();
        Output = outputDir;
        Work = work;
        Queue.Clear();
        Queued.Clear();
        Rows.Clear();
        Kept.Clear();

        Directory.CreateDirectory(Output);
        File.Copy(jobPath, Path.Combine(Output, "job.json"));

        string? fatal = null;
        var exitCode = 0;
        var classes = new List<string>();
        var unreadable = new List<string>();
        var listed = 0;

        void Collect()
        {
            var mem = GC.GetTotalMemory(false);
            if (mem < ready + 420L * 1024 * 1024) return;
            if (mem >= ready + 600L * 1024 * 1024)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            }
            else
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false, false);
            }
        }

        if (Work.Folders.Length > 0)
        {
            foreach (var package in allUassets)
            {
                if (!Work.Folders.Any(f => package.StartsWith(f, StringComparison.OrdinalIgnoreCase)) || Work.Excluded(package)) continue;
                var kind = KindOf(package); listed++;
                if (kind == "unreadable") unreadable.Add(Job.Game(package)); else if (kind == "class") { classes.Add(Job.Game(package)); Ask(package, ""); }
                if (listed % 200 == 0) Collect();
            }
            Console.WriteLine($"classes {classes.Count} of {listed} packages");
        }
        foreach (var package in Work.Roots) if (Queued.Add(package)) Queue.Enqueue((package, ""));

        var maxPending = Math.Clamp(Environment.ProcessorCount, 4, 12);
        var pending = new List<Task>(maxPending);
        async Task WaitPendingSlotAsync()
        {
            if (pending.Count < maxPending) return;
            var finished = await Task.WhenAny(pending);
            pending.Remove(finished);
            await finished;
        }

        long peak = 0; var processed = 0;
        try
        {
            while (Queue.TryDequeue(out var next))
            {
                if (Rows.Count >= MaxPackages) { fatal = $"more than {MaxPackages} packages were asked for"; exitCode = 1; break; }
                if (Rows.Count % 50 == 0 && NativeSafety.GameRunning()) { fatal = "REFUSED: the game was started during the export"; exitCode = 3; break; }
                // Package objects belong to a no-inline method; heavy CPU/IO work runs on the bounded worker pool.
                var bg = await Export(next.Package, next.Via);
                if (bg is not null)
                {
                    pending.Add(bg);
                    await WaitPendingSlotAsync();
                }
                if (++processed % 20 == 0) Collect();
                if (Rows.Count % 25 == 0) { using var self = Process.GetCurrentProcess(); peak = Math.Max(peak, self.WorkingSet64); Console.WriteLine($"packages {Rows.Count}, waiting {Queue.Count}, {self.WorkingSet64 >> 20} MB"); }
            }
        }
        finally
        {
            if (pending.Count > 0)
            {
                await Task.WhenAll(pending);
                pending.Clear();
            }
        }
        var unchanged = fullShaCheck
            ? ContainersShaUnchanged(sources)
            : ContainersMetadataUnchanged(metas);
        if (!unchanged) { fatal ??= "a source archive changed during the export"; if (exitCode == 0) exitCode = 1; }
        using (var self = Process.GetCurrentProcess()) peak = Math.Max(peak, self.PeakWorkingSet64);
        File.WriteAllText(Path.Combine(Output, "export-results.json"), JsonSerializer.Serialize(new
        {
            Schema = "mvm-effect-export-1", JobSha256 = Sha(jobPath), MappingSha256 = mappingSha, ToolSha256 = toolSha, ReaderSha256 = readerSha,
            MountedContainers = mounted, Containers = sources.Select(s => new { Name = Path.GetFileName(s.Key), TocSha256 = s.Value }).ToArray(), ContainersUnchanged = unchanged, EncryptedContainersLeftClosed = encrypted,
            IndexedPaths = Provider.Files.Count, PackagesListed = listed, Enums = enums, Classes = classes, Unreadable = unreadable, Packages = Rows, Failed = fatal is not null, Fatal = fatal,
            NetworkEnabled = false, GameLaunched = false, KeysUsed = 0, MountSeconds = Math.Round(mountSeconds, 1), Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1), PeakWorkingSetMB = peak >> 20,
        }, Indented), new UTF8Encoding(false));
        Console.WriteLine($"{Rows.Count} packages, {classes.Count} classes, {watch.Elapsed.TotalSeconds:0} s, peak {peak >> 20} MB, {(fatal is null ? "ok" : "FAILED: " + fatal)}");
        return (exitCode, fatal);
    }

    public static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();
    static async Task<int> RunAsync(string[] args)
    {
        var watch = Stopwatch.StartNew();
        var paks = Path.GetFullPath(args[1]); var mapping = Path.GetFullPath(args[2]); var jobPath = Path.GetFullPath(args[3]); var outputDir = Path.GetFullPath(args[4]).TrimEnd(Path.DirectorySeparatorChar); var root = Path.GetFullPath(args[5]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        if (!outputDir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        if (!NativeSafety.OutputAllowed(outputDir, paks, Program.Bundle)) { Console.Error.WriteLine("REFUSED: the output, the game installation and the reader folder must be separate folders without links."); return 4; }
        if (Directory.Exists(outputDir) || File.Exists(outputDir)) throw new IOException("The output already exists; an export is never overwritten.");
        if (NativeSafety.GameRunning()) { Console.Error.WriteLine("REFUSED: the game is running; close it before an offline export."); return 3; }
        var work = Job.Read(File.ReadAllText(jobPath));
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        Directory.CreateDirectory(outputDir);
        var (provider, sources, metas, encrypted, mounted, allUassets, enums) = MountProvider(paks, mapping, Path.Combine(outputDir, "empty-provider-root"));
        using (provider)
        {
            Provider = provider;
            var mountSeconds = watch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);
            var (exitCode, _) = await ExecuteJobAsync(jobPath, outputDir, work, Sha(mapping), Sha(typeof(Program).Assembly.Location), Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll")),
                sources, metas, encrypted, mounted, allUassets, enums, mountSeconds, ready, fullShaCheck: true);
            if (exitCode == 3 || NativeSafety.GameRunning()) return 3;
            return exitCode;
        }
    }

    public static int RunBatch(string[] args) => RunBatchAsync(args).GetAwaiter().GetResult();
    static async Task<int> RunBatchAsync(string[] args)
    {
        var batchWatch = Stopwatch.StartNew();
        var paks = Path.GetFullPath(args[1]);
        var mapping = Path.GetFullPath(args[2]);
        var batchPath = Path.GetFullPath(args[4]);
        var root = Path.GetFullPath(args[5]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        if (!File.Exists(batchPath)) throw new FileNotFoundException("The batch manifest does not exist.", batchPath);
        if (NativeSafety.GameRunning()) { Console.Error.WriteLine("REFUSED: the game is running; close it before an offline export."); return 3; }

        var entries = Job.ReadBatch(File.ReadAllText(batchPath));
        var parsed = new Job[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var outDir = entries[i].OutputDir;
            if (!outDir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root: " + outDir);
            if (!NativeSafety.OutputAllowed(outDir, paks, Program.Bundle)) { Console.Error.WriteLine("REFUSED: the output, the game installation and the reader folder must be separate folders without links."); return 4; }
            if (Directory.Exists(outDir) || File.Exists(outDir)) throw new IOException("The output already exists; an export is never overwritten: " + outDir);
            parsed[i] = Job.Read(File.ReadAllText(entries[i].JobPath));
        }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        var mappingSha = Sha(mapping);
        var toolSha = Sha(typeof(Program).Assembly.Location);
        var readerSha = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll"));
        var emptyDir = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        Dictionary<string, string> sources = [];
        List<ContainerMeta> metas = [];
        List<string> encrypted = [];
        var mounted = 0;
        string[] allUassets = [];
        Dictionary<string, Dictionary<string, string>> enums = [];
        double mountSeconds = 0;
        var jobResults = new List<BatchJobResult>(entries.Length);
        string? batchFatal = null;
        var batchExit = 0;
        var anyJobFailed = false;

        try
        {
            var mountWatch = Stopwatch.StartNew();
            (provider, sources, metas, encrypted, mounted, allUassets, enums) = MountProvider(paks, mapping, emptyDir);
            Provider = provider;
            mountSeconds = mountWatch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);

            for (var i = 0; i < entries.Length; i++)
            {
                if (NativeSafety.GameRunning())
                {
                    batchFatal = "REFUSED: the game was started during the batch export";
                    batchExit = 3;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }
                if (!ContainersMetadataUnchanged(metas))
                {
                    batchFatal = "a source archive changed during the batch export";
                    batchExit = 1;
                    Console.Error.WriteLine(batchFatal);
                    break;
                }

                var entry = entries[i];
                var jobWatch = Stopwatch.StartNew();
                int jobExit;
                string? jobFatal;
                try
                {
                    (jobExit, jobFatal) = await ExecuteJobAsync(entry.JobPath, entry.OutputDir, parsed[i], mappingSha, toolSha, readerSha,
                        sources, metas, encrypted, mounted, allUassets, enums, i == 0 ? mountSeconds : 0.0, ready, fullShaCheck: false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    jobExit = 1;
                    jobFatal = ex.GetBaseException().Message;
                }

                jobResults.Add(new BatchJobResult(i + 1, entry.JobPath, entry.OutputDir, jobExit, jobExit == 0, Math.Round(jobWatch.Elapsed.TotalSeconds, 3), jobFatal));
                Console.WriteLine($"BATCH_DONE {i + 1}/{entries.Length} {entry.OutputDir}");
                Console.Out.Flush();

                if (jobExit == 3)
                {
                    batchExit = 3;
                    batchFatal = jobFatal ?? "REFUSED: the game was started during the export";
                    break;
                }
                if (jobExit != 0) anyJobFailed = true;

                // Release per-job managed memory between agents if heap grew significantly.
                Queue.Clear();
                Queued.Clear();
                Rows.Clear();
                Kept.Clear();
                if (GC.GetTotalMemory(false) >= ready + 360L * 1024 * 1024)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, true, false);
                    if (GC.GetTotalMemory(false) >= ready + 520L * 1024 * 1024)
                    {
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                        GC.WaitForPendingFinalizers();
                    }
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

        var unchanged = sources.Count > 0 && ContainersShaUnchanged(sources);
        if (!unchanged)
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "a source archive changed during the export";
            if (batchExit == 0) batchExit = 1;
        }
        if (NativeSafety.GameRunning())
        {
            batchFatal = (batchFatal is null ? "" : batchFatal + "; ") + "REFUSED: the game is running at completion";
            batchExit = 3;
        }
        if (batchExit == 0 && anyJobFailed) batchExit = 1;

        for (var i = jobResults.Count; i < entries.Length; i++)
            jobResults.Add(new BatchJobResult(i + 1, entries[i].JobPath, entries[i].OutputDir, batchExit, false, 0, batchFatal ?? "Not processed after fatal batch error."));

        var resultsPath = batchPath + ".results.json";
        if (resultsPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(resultsPath) == Path.GetDirectoryName(batchPath))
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
            }, Indented), new UTF8Encoding(false));
        }
        return batchExit;
    }

    public static int RunServer(string[] args) => RunServerAsync(args).GetAwaiter().GetResult();
    static async Task<int> RunServerAsync(string[] args)
    {
        var paks = Path.GetFullPath(args[1]);
        var mapping = Path.GetFullPath(args[2]);
        var root = Path.GetFullPath(args[4]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        if (NativeSafety.GameRunning()) { Console.Error.WriteLine("REFUSED: the game is running; close it before an offline export."); return 3; }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        var mappingSha = Sha(mapping);
        var toolSha = Sha(typeof(Program).Assembly.Location);
        var readerSha = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll"));
        var emptyDir = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        Dictionary<string, string> sources = [];
        List<ContainerMeta> metas = [];
        List<string> encrypted = [];
        var mounted = 0;
        string[] allUassets = [];
        Dictionary<string, Dictionary<string, string>> enums = [];
        var serverExit = 0;

        static void EmitJobDone(int exit, double seconds, string? error)
        {
            Console.WriteLine("JOB_DONE " + JsonSerializer.Serialize(new { exit, seconds = Math.Round(seconds, 3), error }));
            Console.Out.Flush();
        }

        try
        {
            var mountWatch = Stopwatch.StartNew();
            (provider, sources, metas, encrypted, mounted, allUassets, enums) = MountProvider(paks, mapping, emptyDir);
            Provider = provider;
            var mountSeconds = mountWatch.Elapsed.TotalSeconds;
            var ready = GC.GetTotalMemory(true);
            var firstJob = true;

            Console.WriteLine("SERVER_READY " + JsonSerializer.Serialize(new { mountSeconds = Math.Round(mountSeconds, 3) }));
            Console.Out.Flush();

            string? line;
            while ((line = Console.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var jobWatch = Stopwatch.StartNew();
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (Exception ex) { EmitJobDone(2, jobWatch.Elapsed.TotalSeconds, "Invalid request JSON: " + ex.GetBaseException().Message); continue; }

                using (doc)
                {
                    var req = doc.RootElement;
                    var cmd = req.TryGetProperty("cmd", out var cmdProp) ? cmdProp.GetString() : null;
                    if (string.Equals(cmd, "quit", StringComparison.OrdinalIgnoreCase)) break;

                    if (NativeSafety.GameRunning())
                    {
                        var msg = "REFUSED: the game was started during the export";
                        EmitJobDone(3, jobWatch.Elapsed.TotalSeconds, msg);
                        serverExit = 3;
                        break;
                    }
                    if (!ContainersMetadataUnchanged(metas))
                    {
                        var msg = "a source archive changed during the export";
                        EmitJobDone(1, jobWatch.Elapsed.TotalSeconds, msg);
                        serverExit = 1;
                        break;
                    }

                    if (string.Equals(cmd, "listing", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var prefixes = req.GetProperty("prefixes").EnumerateArray().Select(p => p.GetString() ?? "").ToArray();
                            if (prefixes.Length is < 1 or > 64 || prefixes.Any(p => !p.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !p.EndsWith('/') || p.Contains("..")))
                                throw new InvalidDataException("Listing prefixes must be 1 to 64 folders under ShooterGame/Content/ that end with a slash.");
                            var outRaw = req.GetProperty("out").GetString();
                            if (string.IsNullOrWhiteSpace(outRaw)) throw new InvalidDataException("Listing request requires a non-empty 'out' path.");
                            var outDir = Path.GetFullPath(outRaw).TrimEnd(Path.DirectorySeparatorChar);
                            if (!outDir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root: " + outDir);
                            if (!NativeSafety.OutputAllowed(outDir, paks, Program.Bundle))
                            {
                                EmitJobDone(4, jobWatch.Elapsed.TotalSeconds, "REFUSED: the output, the game installation and the reader folder must be separate folders without links.");
                                continue;
                            }
                            if (Directory.Exists(outDir) || File.Exists(outDir)) throw new IOException("The output already exists; an export is never overwritten: " + outDir);

                            var listedPaths = allUassets
                                .Where(p => prefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                                .ToArray();
                            Directory.CreateDirectory(outDir);
                            File.WriteAllText(Path.Combine(outDir, "listing.json"),
                                JsonSerializer.Serialize(new { Schema = "mvm-package-listing-1", Prefixes = prefixes, Paths = listedPaths }, Indented),
                                new UTF8Encoding(false));
                            File.WriteAllText(Path.Combine(outDir, "export-results.json"),
                                JsonSerializer.Serialize(new
                                {
                                    Schema = "mvm-animation-export-1",
                                    JobSchema = "animation-listing-job/1",
                                    MappingSha256 = mappingSha,
                                    ToolSha256 = toolSha,
                                    ReaderSha256 = readerSha,
                                    MountedContainers = mounted,
                                    Containers = sources.Select(s => new { Name = Path.GetFileName(s.Key), TocSha256 = s.Value }).ToArray(),
                                    ContainersUnchanged = true,
                                    EncryptedContainersLeftClosed = encrypted,
                                    IndexedPaths = provider.Files.Count,
                                    Listed = listedPaths.Length,
                                    Failed = false,
                                    NetworkEnabled = false,
                                    GameLaunched = false,
                                    KeysUsed = 0,
                                    Seconds = Math.Round(jobWatch.Elapsed.TotalSeconds, 3),
                                }, Indented),
                                new UTF8Encoding(false));
                            Console.WriteLine($"listed {listedPaths.Length} packages");
                            EmitJobDone(0, jobWatch.Elapsed.TotalSeconds, null);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            var code = ex is InvalidDataException or IOException or KeyNotFoundException ? 2 : 1;
                            EmitJobDone(code, jobWatch.Elapsed.TotalSeconds, ex.GetBaseException().Message);
                        }
                        continue;
                    }

                    // Standard effect export job request: {"job": "<job.json>", "out": "<NEW-out-dir>"}
                    try
                    {
                        var jobRaw = req.GetProperty("job").GetString();
                        var outRaw = req.GetProperty("out").GetString();
                        if (string.IsNullOrWhiteSpace(jobRaw) || string.IsNullOrWhiteSpace(outRaw))
                            throw new InvalidDataException("Job request requires non-empty 'job' and 'out' paths.");
                        var jobPath = Path.GetFullPath(jobRaw);
                        var outDir = Path.GetFullPath(outRaw).TrimEnd(Path.DirectorySeparatorChar);
                        if (!outDir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root: " + outDir);
                        if (!NativeSafety.OutputAllowed(outDir, paks, Program.Bundle))
                        {
                            EmitJobDone(4, jobWatch.Elapsed.TotalSeconds, "REFUSED: the output, the game installation and the reader folder must be separate folders without links.");
                            continue;
                        }
                        if (Directory.Exists(outDir) || File.Exists(outDir)) throw new IOException("The output already exists; an export is never overwritten: " + outDir);
                        var work = Job.Read(File.ReadAllText(jobPath));

                        var (jobExit, jobFatal) = await ExecuteJobAsync(jobPath, outDir, work, mappingSha, toolSha, readerSha,
                            sources, metas, encrypted, mounted, allUassets, enums, firstJob ? mountSeconds : 0.0, ready, fullShaCheck: false);
                        firstJob = false;

                        Queue.Clear();
                        Queued.Clear();
                        Rows.Clear();
                        Kept.Clear();
                        if (GC.GetTotalMemory(false) >= ready + 360L * 1024 * 1024)
                        {
                            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, true, false);
                            if (GC.GetTotalMemory(false) >= ready + 520L * 1024 * 1024)
                            {
                                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                                GC.WaitForPendingFinalizers();
                            }
                        }

                        EmitJobDone(jobExit, jobWatch.Elapsed.TotalSeconds, jobFatal);
                        if (jobExit == 3) { serverExit = 3; break; }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        var code = ex is InvalidDataException or IOException or KeyNotFoundException ? 2 : 1;
                        EmitJobDone(code, jobWatch.Elapsed.TotalSeconds, ex.GetBaseException().Message);
                    }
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

        var unchanged = sources.Count > 0 && ContainersShaUnchanged(sources);
        if (!unchanged && serverExit == 0) serverExit = 1;
        if (NativeSafety.GameRunning()) serverExit = 3;
        return serverExit;
    }
}
