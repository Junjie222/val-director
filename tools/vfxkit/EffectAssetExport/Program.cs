// Offline export of effect data from an installed game's unencrypted archives. The game folder is read-only input.
// Usage: EffectAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> <output-root>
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
// Exit: 0 finished, 1 a source archive changed or the export stopped, 2 arguments or refusal, 3 the game is running.
using System.Buffers.Binary;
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
using Newtonsoft.Json.Linq;

static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        var test = args.Length == 2 && args[1] == "--self-test";
        if (args.Length != 6 && !test) { Console.Error.WriteLine("Usage: EffectAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> <output-root>"); return 2; }
        Bundle = Path.GetFullPath(args[0]);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        { var path = Path.Combine(Bundle, name.Name + ".dll"); return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null; };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, name) =>
        {
            var path = Path.Combine(Bundle, Path.GetFileName(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll"));
            return File.Exists(path) ? NativeLibrary.Load(path) : IntPtr.Zero;
        };
        try { return test ? Job.SelfTest() : Start(args); }
        catch (Exception error) { Console.Error.WriteLine("REFUSED: " + error.GetBaseException().Message); return 2; }
    }
    // Kept out of Main so the reader's types load only after the resolvers exist.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string[] args) => Exporter.Run(args);
}

/// <summary>The job file and the package names in it; nothing here touches the reader library.</summary>
sealed record Job(string[] Folders, Regex[] Exclude, string[] Roots, bool Follow)
{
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
        var job = Read("{\"schema\":\"effect-export-job/1\",\"folders\":[\"ShooterGame/Content/Characters/Test/\"],\"exclude\":[\"/Console/\"]}");
        Check(job.Follow && job.Roots.Length == 0 && job.Excluded("ShooterGame/Content/Characters/Test/Console/A.uasset") && !job.Excluded("ShooterGame/Content/Characters/Test/A.uasset"), "folders and exclusions"); Check(Draws("material") && !Draws("class") && !Draws(""), "what draws");
        foreach (var bad in new[] { "{\"schema\":\"other\"}", "{\"schema\":\"effect-export-job/1\"}", "{\"schema\":\"effect-export-job/1\",\"folders\":[\"ShooterGame/Content/../x/\"]}", "{\"schema\":\"effect-export-job/1\",\"roots\":[\"C:/x.uasset\"]}" }) Check(Refuses(bad), "refused job " + bad);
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
        Console.WriteLine("PASS: job, package names, references and picture colours (no game files read)"); return 0;
    }
}

static class Exporter
{
    const int MaxPackages = 12000;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static string Output = "";
    static DefaultFileProvider Provider = null!;
    static Job Work = null!;
    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase); // package -> kind, "" = not wanted
    static readonly Queue<(string Package, string Via)> Queue = new();
    static readonly HashSet<string> Queued = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<object> Rows = [];
    static List<ShaderText.Library>? Shaders;
    static readonly HashSet<string> Kept = [];

    /// <summary>One compiled program as text; many materials share one, so it is stored once under its hash.</summary>
    static string Keep(object program)
    {
        var bytes = Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(program)); var name = "shaders/" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..32] + ".json";
        if (Kept.Add(name)) { Directory.CreateDirectory(Path.Combine(Output, "shaders")); File.WriteAllBytes(Path.Combine(Output, name.Replace('/', Path.DirectorySeparatorChar)), bytes); }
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

    static async Task<string[]> Convert_(UObject obj)
    {
        var session = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce }; if (obj is UTexture2D) FastPictures.AddTo(session, obj, Path.Combine(Output, "export")); session.Add(obj);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var results = await session.RunAsync(Path.Combine(Output, "export"), new ExportOptions(meshFormat: EMeshFormat.Gltf2, textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false, exportMaterials: false, exportMorphTargets: false), ct: timeout.Token);
        session.Clear();
        if (results.Count == 0) throw new InvalidDataException("the converter wrote nothing for " + obj.Name);
        if (results.FirstOrDefault(r => !r.Success) is { } bad) throw new InvalidDataException(bad.Error?.GetBaseException().Message ?? "conversion failed");
        return results.SelectMany(r => r.DiskFilePaths ?? []).Select(p => Rel(Path.GetFullPath(p))).ToArray();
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
    static void WritePng(string path, byte[] bgra, int width, int height)
    {
        using var image = SkiaSharp.SKImage.FromPixelCopy(new SkiaSharp.SKImageInfo(width, height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Unpremul), bgra); using var pixels = image.PeekPixels(); using var png = pixels.Encode(FastPictures.Packing);
        File.WriteAllBytes(path, png.ToArray());
    }
    public static bool Bc7Colours()
    {
        var block = new byte[16]; BitConverter.GetBytes(0x40UL | 0x3FFFUL << 7 | 0x3FFFUL << 49).CopyTo(block, 0); // one opaque red block (mode 6)
        return Bc7(block, 4, 4) is { } pixels && pixels[0] == 0 && pixels[1] == 0 && pixels[2] == 254 && pixels[3] == 254 && Bc7(block, 8, 4) is null;
    }

    /// <summary>One sequence as facts plus sampled poses on its own skeleton; additive clips are accumulated onto their base pose.</summary>
    static object Clip(UAnimSequence sequence, string package)
    {
        if (!sequence.Skeleton.TryLoad<USkeleton>(out var skeleton) || skeleton is null) throw new InvalidDataException("the clip's skeleton is not readable");
        Ask(Job.PackageOf(skeleton.GetPathName()) ?? "", package);
        var converted = AnimConverter.ConvertAnims(skeleton, sequence).Sequences.Single(); var info = skeleton.ReferenceSkeleton.FinalRefBoneInfo; var bind = skeleton.ReferenceSkeleton.FinalRefBonePose;
        if (converted.NumFrames is <= 0 or > 8192 || converted.Tracks.Count != info.Length) throw new InvalidDataException($"the clip has {converted.NumFrames} frames and {converted.Tracks.Count} of {info.Length} bone tracks");
        var path = Destination("clips", package, ".f32"); var row = new byte[info.Length * 40];
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            for (var frame = 0; frame < converted.NumFrames; frame++)
            {
                for (var i = 0; i < info.Length; i++)
                {
                    var q = bind[i].Rotation; var v = bind[i].Translation; var s = bind[i].Scale3D; converted.Tracks[i].GetBoneTransform(frame, converted.NumFrames, ref q, ref v, ref s);
                    var at = row.AsSpan(i * 40); ReadOnlySpan<float> values = [q.X, q.Y, q.Z, q.W, v.X, v.Y, v.Z, s.X, s.Y, s.Z];
                    for (var k = 0; k < 10; k++) BinaryPrimitives.WriteSingleLittleEndian(at[(k * 4)..], values[k]);
                }
                stream.Write(row);
            }
        var reference = sequence.RefPoseSeq?.GetPathName(); if (Job.PackageOf(reference) is { } basePose) Ask(basePose, package);
        bool Keyed(int bone) { try { return sequence.FindTrackForBoneIndex(bone) >= 0; } catch { return false; } }
        return new { sequence.Name, converted.NumFrames, converted.FramesPerSecond, converted.IsAdditive, AdditiveAnimType = sequence.AdditiveAnimType.ToString(), RefPoseType = sequence.RefPoseType.ToString(), RefPoseSeq = reference,
            sequence.RefFrameIndex, sequence.RateScale, sequence.SequenceLength, SkeletonPath = skeleton.GetPathName(), SkeletonBones = info.Length, Keyed = string.Concat(info.Select((_, i) => Keyed(i) ? '1' : '0')),
            Frames = Rel(path), Bytes = new FileInfo(path).Length };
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
    static async Task<bool> Export(string package, string via)
    {
        var watch = Stopwatch.StartNew(); var kind = KindOf(package); var files = new List<string>(); string? file = null; string? error = null; var heavy = false;
        try
        {
            if (kind == "missing") throw new FileNotFoundException("not in the game's readable archives");
            var loaded = Provider.LoadPackage(package); var rows = new JArray(); object? facts = null; JToken? description = null; var follow = Work.Follow;
            for (var ordinal = 0; ordinal < loaded.ExportsLazy.Length; ordinal++)
            {
                Provider.ReadShaderMaps = kind == "material"; var obj = loaded.ExportsLazy[ordinal].Value; Provider.ReadShaderMaps = false; var type = obj.ExportType; var entry = new JObject { ["Ordinal"] = ordinal, ["Name"] = obj.Name, ["Type"] = type }; rows.Add(entry);
                switch (obj)
                {
                    case UStaticMesh mesh when kind == "mesh":
                    {
                        heavy = true; files.AddRange(await Convert_(mesh)); var slots = (mesh.StaticMaterials ?? []).Select((slot, i) => new { Index = i, Slot = slot.MaterialSlotName.Text, Material = PathOf(slot.MaterialInterface) }).ToArray();
                        facts = new { mesh.Name, MaterialSlots = slots }; if (follow) foreach (var slot in slots) if (Job.PackageOf(slot.Material) is { } m) Ask(m, package);
                        continue;
                    }
                    case USkeletalMesh mesh when kind == "mesh":
                    {
                        heavy = true; files.AddRange(await Convert_(mesh)); var slots = (mesh.SkeletalMaterials ?? []).Select((slot, i) => new { Index = i, Slot = slot.MaterialSlotName.Text, Material = PathOf(slot.Material) }).ToArray();
                        USkeleton? skeleton = null; try { if (mesh.Skeleton is { IsNull: false } bound && bound.TryLoad<USkeleton>(out var loadedSkeleton)) skeleton = loadedSkeleton; } catch { }
                        facts = new { mesh.Name, SkeletonPath = PathOf(mesh.Skeleton), BoneCount = mesh.ReferenceSkeleton.FinalRefBoneInfo.Length, Bones = Bones(mesh.ReferenceSkeleton), MaterialSlots = slots, Sockets = Sockets(mesh.Sockets).Concat(skeleton is null ? [] : Sockets(skeleton.Sockets)).ToArray() };
                        if (follow) foreach (var slot in slots) if (Job.PackageOf(slot.Material) is { } m) Ask(m, package);
                        continue;
                    }
                    case UCurveLinearColorAtlas gradients when kind == "texture":
                    {
                        // Colour gradients as rows of one picture. They are kept as an ordinary picture file, which holds 0 to 1 in 255 steps.
                        if (gradients.Format != EPixelFormat.PF_FloatRGBA || gradients.GetFirstMip() is not { } kept) throw new InvalidDataException("the gradients are not stored as expected");
                        heavy = true; var place = Path.Combine(Output, "export", package.TrimStart('/') + ".png"); Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                        WritePng(place, Gradients(kept.BulkData?.Data, kept.SizeX, kept.SizeY), kept.SizeX, kept.SizeY); files.Add(Rel(Path.GetFullPath(place)));
                        facts = new { gradients.Name, SRGB = false, Compression = "TC_VectorDisplacementmap", AddressX = "TA_Clamp", AddressY = "TA_Clamp", SetFilter = SetFilter(gradients), Format = "PF_B8G8R8A8", Gradients = true };
                        continue;
                    }
                    case UTexture2D texture when kind == "texture":
                        heavy = true; files.AddRange(await Convert_(texture));
                        if (texture.Format == EPixelFormat.PF_BC7 && files.SingleOrDefault(file => file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) is { } picture && texture.GetFirstMip() is { } mip)
                            WritePng(Path.Combine(Output, picture), Bc7(mip.BulkData?.Data, mip.SizeX, mip.SizeY) ?? throw new InvalidDataException("the BC7 picture has an unexpected size"), mip.SizeX, mip.SizeY);
                        // One that holds more light than an ordinary picture file can is kept as the game has it, beside the ordinary one.
                        if (texture.Format is EPixelFormat.PF_FloatRGBA or EPixelFormat.PF_BC6H)
                        {
                            var place = Path.Combine(Output, "export", package.TrimStart('/') + ".dds"); Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                            File.WriteAllBytes(place, CubePicture.Flat(texture.Format.ToString(), (texture.PlatformData?.Mips ?? []).Select(m => new CubePicture.Mip(m.SizeX, m.SizeY, m.BulkData?.Data ?? [])).ToArray())); files.Add(Rel(Path.GetFullPath(place)));
                        }
                        facts = new { texture.Name, texture.SRGB, Compression = texture.CompressionSettings.ToString(), AddressX = texture.GetTextureAddressX().ToString(), AddressY = texture.GetTextureAddressY().ToString(), SetFilter = SetFilter(texture), Format = texture.Format.ToString() };
                        continue;
                    case UTextureCube around when kind == "texture":
                    {
                        // Six faces, kept exactly as the game stores them.
                        heavy = true; var place = Path.Combine(Output, "export", package.TrimStart('/') + ".dds"); Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                        var faces = (around.PlatformData?.Mips ?? []).Select(m => new CubePicture.Mip(m.SizeX, m.SizeY, m.BulkData?.Data ?? [])).ToArray();
                        File.WriteAllBytes(place, CubePicture.File(around.Format.ToString(), faces)); files.Add(Rel(Path.GetFullPath(place)));
                        facts = new { around.Name, around.SRGB, Compression = around.CompressionSettings.ToString(), SetFilter = SetFilter(around), Format = around.Format.ToString(), Cube = true, Side = faces[0].Width, Sizes = faces.Length };
                        continue;
                    }
                    case USkeleton skeleton: facts = SkeletonInfo(skeleton); continue;
                    case UAnimSequence sequence: heavy = true; facts = Clip(sequence, package); break;
                    case UAnimMontage montage: facts = Montage(montage, package); break;
                    case UBlendSpaceBase blend: facts = Blend(blend, package); break;
                    case UMaterialInterface material when kind == "material":
                    {
                        // The values the parent graph supplies for parameters no instance sets.
                        var parameters = new CMaterialParams2(); material.GetParams(parameters, EMaterialDepth.TopLayerOnly);
                        var textures = parameters.Textures.ToDictionary(pair => pair.Key, pair => pair.Value.GetPathName());
                        description = new JObject { ["Textures"] = JObject.FromObject(textures), ["Parameters"] = JObject.FromObject(parameters) };
                        if (follow) foreach (var texture in textures.Values) if (Job.PackageOf(texture) is { } t) Ask(t, package);
                        // What the game itself draws this material with; the material is described without it when it cannot be read.
                        try { if (ShaderText.Effect(Shaders ??= ShaderText.Libraries(Provider), material, Keep) is { } drawn) description["Drawn"] = JToken.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(drawn)); }
                        catch (Exception e) when (e is not OutOfMemoryException) { description["NotDrawn"] = e.GetBaseException().Message; }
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
            var path = Destination("packages", package, ".json"); file = Rel(path);
            using var writer = new Newtonsoft.Json.JsonTextWriter(new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16), new UTF8Encoding(false))) { Formatting = Newtonsoft.Json.Formatting.None };
            document.WriteTo(writer);
        }
        catch (Exception e) { error = e.GetBaseException().GetType().Name + ": " + e.GetBaseException().Message.ReplaceLineEndings(" "); if (error.Length > 300) error = error[..300]; }
        Rows.Add(new { Package = Job.Game(package), Kind = kind, Via = via.Length == 0 ? null : Job.Game(via), File = error is null ? file : null, Files = files, Error = error, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 2) });
        return heavy;
    }

    public static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();
    static async Task<int> RunAsync(string[] args)
    {
        var watch = Stopwatch.StartNew();
        var paks = Path.GetFullPath(args[1]); var mapping = Path.GetFullPath(args[2]); var jobPath = Path.GetFullPath(args[3]); Output = Path.GetFullPath(args[4]).TrimEnd(Path.DirectorySeparatorChar); var root = Path.GetFullPath(args[5]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        if (!Output.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        if (!NativeSafety.OutputAllowed(Output, paks, Program.Bundle)) throw new InvalidDataException("The output, the game installation and the reader folder must be separate folders without links.");
        if (Directory.Exists(Output) || File.Exists(Output)) throw new IOException("The output already exists; an export is never overwritten.");
        if (NativeSafety.GameRunning()) { Console.Error.WriteLine("REFUSED: the game is running; close it before an offline export."); return 3; }
        Work = Job.Read(File.ReadAllText(jobPath));
        // Every unencrypted container in the folder is mounted, so a package is read from wherever this build keeps it;
        // encrypted containers are never opened further and are listed in the results.
        var sources = new Dictionary<string, string>(); var encrypted = new List<string>();
        foreach (var path in Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            int flags; using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { stream.Position = 80; flags = stream.ReadByte(); }
            if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
            if ((flags & 2) != 0) encrypted.Add(Path.GetFileName(path)); else sources[path] = Sha(path);
        }
        if (!sources.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("The archive folder has no readable global container.");
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        Directory.CreateDirectory(Output); File.Copy(jobPath, Path.Combine(Output, "job.json"));
        var empty = Path.Combine(Output, "empty-provider-root"); Directory.CreateDirectory(empty);
        // The managed texture decoder: the reader folder has no native one.
        CUE4Parse_Conversion.Textures.TextureDecoder.UseAssetRipperTextureDecoder = true;
        using var provider = new DefaultFileProvider(empty, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase); Provider = provider;
        provider.OnDemandOptions = null; provider.CustomEncryption = null; provider.UseLazyPackageSerialization = false; provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
        provider.Initialize(); foreach (var path in sources.Keys) provider.RegisterVfs(path);
        var mounted = provider.Mount();
        if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0) throw new InvalidDataException("Unexpected archive keys.");
        var mountSeconds = watch.Elapsed.TotalSeconds; string? fatal = null; var classes = new List<string>(); var unreadable = new List<string>(); var listed = 0;
        var ready = GC.GetTotalMemory(true); // what the opened archives hold; a clean-up takes longer than a small package, so it waits until they add up
        void Collect() { if (GC.GetTotalMemory(false) < ready + 160L * 1024 * 1024) return; GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); }
        if (Work.Folders.Length > 0)
        {
            foreach (var package in provider.Files.Values.Select(f => f.Path.Replace('\\', '/')).Select(p => p.StartsWith("../../../") ? p[9..] : p)
                .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && Work.Folders.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase)) && !Work.Excluded(p)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray())
            {
                var kind = KindOf(package); listed++;
                if (kind == "unreadable") unreadable.Add(Job.Game(package)); else if (kind == "class") { classes.Add(Job.Game(package)); Ask(package, ""); }
                if (listed % 200 == 0) Collect();
            }
            Console.WriteLine($"classes {classes.Count} of {listed} packages");
        }
        foreach (var package in Work.Roots) if (Queued.Add(package)) Queue.Enqueue((package, ""));
        // The names behind the surface numbers of physical materials; impact tables use the names.
        var enums = new Dictionary<string, Dictionary<string, string>>();
        foreach (var name in new[] { "EAresSurfaceType" })
            if (provider.MappingsContainer.MappingsForGame?.Enums.TryGetValue(name, out var values) == true) enums[name] = values.ToDictionary(v => v.Key.ToString()!, v => v.Value.ToString());
        long peak = 0; var light = 0;
        while (Queue.TryDequeue(out var next))
        {
            if (Rows.Count >= MaxPackages) { fatal = $"more than {MaxPackages} packages were asked for"; break; }
            if (Rows.Count % 50 == 0 && NativeSafety.GameRunning()) { fatal = "the game was started during the export"; break; }
            // Package objects belong to a no-inline method, so collecting here releases every finished package.
            if (await Export(next.Package, next.Via) || ++light % 12 == 0) Collect();
            if (Rows.Count % 25 == 0) { using var self = Process.GetCurrentProcess(); peak = Math.Max(peak, self.WorkingSet64); Console.WriteLine($"packages {Rows.Count}, waiting {Queue.Count}, {self.WorkingSet64 >> 20} MB"); }
        }
        var unchanged = sources.All(source => Sha(source.Key) == source.Value); if (!unchanged) fatal ??= "a source archive changed during the export";
        using (var self = Process.GetCurrentProcess()) peak = Math.Max(peak, self.PeakWorkingSet64);
        File.WriteAllText(Path.Combine(Output, "export-results.json"), JsonSerializer.Serialize(new
        {
            Schema = "mvm-effect-export-1", JobSha256 = Sha(jobPath), MappingSha256 = Sha(mapping), ToolSha256 = Sha(typeof(Program).Assembly.Location), ReaderSha256 = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll")),
            MountedContainers = mounted, Containers = sources.Select(s => new { Name = Path.GetFileName(s.Key), TocSha256 = s.Value }).ToArray(), ContainersUnchanged = unchanged, EncryptedContainersLeftClosed = encrypted,
            IndexedPaths = provider.Files.Count, PackagesListed = listed, Enums = enums, Classes = classes, Unreadable = unreadable, Packages = Rows, Failed = fatal is not null, Fatal = fatal,
            NetworkEnabled = false, GameLaunched = false, KeysUsed = 0, MountSeconds = Math.Round(mountSeconds, 1), Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1), PeakWorkingSetMB = peak >> 20,
        }, Indented), new UTF8Encoding(false));
        Console.WriteLine($"{Rows.Count} packages, {classes.Count} classes, {watch.Elapsed.TotalSeconds:0} s, peak {peak >> 20} MB, {(fatal is null ? "ok" : "FAILED: " + fatal)}");
        return fatal is null ? 0 : 1;
    }
}
