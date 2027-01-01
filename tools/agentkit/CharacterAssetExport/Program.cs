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

// Offline, explicit-job-only export. Inputs: bundle paks mapping job.json NEW-output [output-root].
// Reads installed unencrypted archives; every generated file stays inside the output root (default: the current directory),
// which must be outside the game installation.
static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        if (args.Length is not (5 or 6))
        {
            Console.Error.WriteLine("Usage: CharacterAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]");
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
    static Task<int> Start(string[] args) => Exporter.RunAsync(args);
}

static class Exporter
{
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
if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output already exists; never overwrite an export.");
if (Process.GetProcesses().Any(p => p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("VALORANT is running; close the game before offline asset export.");
// The approved bundle includes the managed AssetRipper decoder but no Detex DLL.
// CUE4Parse-Natives.dll is unrelated: it does not export detexDecompressTextureLinear.
// Select CUE4Parse's supported managed BC decoder so BC7 textures do not require Detex.
CUE4Parse_Conversion.Textures.TextureDecoder.UseAssetRipperTextureDecoder = true;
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
    return (Kind: kind, Path: path, UseSiblingSkeleton: useSiblingSkeleton);
}).ToArray();
if (items.Length is < 1 or > 256) throw new InvalidDataException("Job must contain 1..256 explicit items.");
var sourceHashes = new Dictionary<string, string>();
string Sha(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}
// Every unencrypted container in the folder is mounted: some skins, buddies and agents are kept in a small container of their own.
// Encrypted ones are never opened further and are listed in the results.
var encrypted = new List<string>();
foreach (var path in Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
{
    using var stream = File.OpenRead(path);
    stream.Position = 80;
    var flags = stream.ReadByte();
    if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
    if ((flags & 2) != 0) encrypted.Add(Path.GetFileName(path)); else sourceHashes[path] = Sha(path);
}
if (!sourceHashes.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("The archive folder has no readable global container.");
Directory.CreateDirectory(output);
var empty = Path.Combine(output, "empty-provider-root");
Directory.CreateDirectory(empty);
using var provider = new DefaultFileProvider(empty, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase);
provider.OnDemandOptions = null;
provider.CustomEncryption = null;
provider.UseLazyPackageSerialization = false;
provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
provider.Initialize();
foreach (var path in sourceHashes.Keys) provider.RegisterVfs(path);
var mounted = provider.Mount();
if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0 || provider.GlobalData is null)
    throw new InvalidDataException("Unexpected archive keys or missing global metadata.");
var rows = new List<object>();
var failed = false;
string Destination(string relative)
{
    var path = Path.GetFullPath(Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar)));
    if (!path.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Generated path escaped export output.");
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    return path;
}
string SafeLeaf(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
foreach (var item in items)
{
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
                    return (object)new { Index = index, Name = bone.Name.Text, bone.ParentIndex,
                        RotationUEQuat = new[] { t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W },
                        TranslationUECm = new[] { t.Translation.X, t.Translation.Y, t.Translation.Z },
                        Scale3D = new[] { t.Scale3D.X, t.Scale3D.Y, t.Scale3D.Z } };
                }).ToArray();
                var slots = ((System.Collections.IEnumerable)Get(mesh, "SkeletalMaterials")).Cast<object>().Select((slot,index) =>
                {
                    var binding = (FPackageIndex)Get(slot, "MaterialInterface", "Material");
                    return new { Index=index, Slot=Get(slot,"MaterialSlotName").ToString(), Material=binding.ResolvedObject?.GetPathName() };
                }).ToArray();
                var skeletonInfo = new { SourcePackage=skeleton.GetPathName().Split('.')[0].Replace("/Game/", "ShooterGame/Content/"), skeleton.Name,
                    BoneCount=skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length, Bones=Bones(skeleton.ReferenceSkeleton),
                    BoneTranslationRetargeting=skeleton.BoneTree.Select(mode=>mode.ToString()).ToArray(),
                    Units="UE local centimetres, left-handed Z-up; quaternion X,Y,Z,W; source metadata, no inferred retarget modes" };
                var meshInfo = new { SourcePackage=relativePackage, mesh.Name, SkeletonPath=skeleton.GetPathName(), SkeletonResolution=skeletonResolution,
                    BoneCount=refSkeleton.FinalRefBoneInfo.Length, Bones=Bones(refSkeleton), MaterialSlots=slots };
                File.WriteAllText(Destination("info/"+relativePackage+".mesh-info.json"), JsonSerializer.Serialize(meshInfo,new JsonSerializerOptions{WriteIndented=true}));
                File.WriteAllText(Destination("info/"+relativePackage+"_Skeleton.skeleton.json"), JsonSerializer.Serialize(skeletonInfo,new JsonSerializerOptions{WriteIndented=true}));
            }
            if (item.Kind == "export" && (material || hierarchy.Contains("UTexture2D") || hierarchy.Contains("UStaticMesh") || obj is USkeletalMesh))
            {
                var session = new ExportSession { MaxDegreeOfParallelism = FastPictures.AtOnce };
                FastPictures.AddTo(session, obj, Path.Combine(output, "export"));
                session.Add(obj);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var results = await session.RunAsync(Path.Combine(output, "export"), new ExportOptions(meshFormat: EMeshFormat.Gltf2, exportHdrTexturesAsHdr: false, exportMaterials: true, exportMorphTargets: false), ct: timeout.Token);
                conversion = results.Select(result => new { result.Success, result.ObjectPath, result.DiskFilePaths, Error = result.Error?.GetBaseException().Message }).ToArray();
                if (results.Any(result => !result.Success)) failed = true;
            }
            records.Add(new { Ordinal = ordinal, Name = obj.Name, Type = obj.GetType().FullName, MetadataFile = Path.GetRelativePath(output, metadata), MaterialProperties = material, Conversion = conversion });
        }
        rows.Add(new { item.Kind, item.Path, Objects = records });
        Console.WriteLine($"{item.Kind}: {item.Path}: {exports.Length} objects");
    }
    catch (Exception error)
    {
        failed = true;
        rows.Add(new { item.Kind, item.Path, Error = error.GetBaseException().Message, ExceptionType = error.GetBaseException().GetType().FullName });
        Console.WriteLine($"FAILED {item.Path}: {error.GetBaseException().Message}");
    }
}
var unchanged = sourceHashes.All(source => Sha(source.Key) == source.Value);
File.WriteAllText(Path.Combine(output, "export-results.json"), JsonSerializer.Serialize(new
{
    Schema = "mvm-bounded-job-export-1", Job = jobPath, JobSha256 = Sha(jobPath), MappingSha256 = Sha(mapping),
    MountedContainers = mounted, ContainerUtocSha256 = sourceHashes, EncryptedContainersNotRead = encrypted, ContainersUnchanged = unchanged,
    ExplicitItems = items.Length, ProviderPaths = provider.Files.Count, Results = rows, Failed = failed,
    NetworkEnabled = false, AdditionalDownloads = 0, GameLaunched = false,
    TextureDecoder = "AssetRipper (CUE4Parse UseAssetRipperTextureDecoder=true)"
}, new JsonSerializerOptions { WriteIndented = true }));
if (!unchanged) throw new IOException("Source archive metadata changed during export.");
return failed ? 1 : 0;
    }
}
