// Offline animation export from an installed game's unencrypted archives. The game folder is read-only input.
// Usage: AnimationAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]
// Two job schemas:
//   animation-listing-job/1  {schema, prefixes:[...]}               writes listing.json: the package paths under those folders
//   animation-export-job/1   {schema, skeleton:"<package>", items:[{path, tag?}]}
//       writes the skeleton's bone table, and for every item that is an animation sequence, montage or blend space on that
//       skeleton: its summary and each referenced sequence as <rel>.json (facts) + <rel>.f32 (float32 little-endian
//       [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz], bone-local, centimetres, left-handed Z-up). Items on another skeleton or
//       without an animation asset are recorded as skipped, so a job may name whole folders.
// It never launches the game, uses the network, reads keys or writes inside the installation; the game must be closed.
// Exit: 0 finished, 1 an item failed or a source archive changed, 2 arguments or refusal.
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
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine.Animation;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Animations;

static class Program
{
    public static string Bundle = "";
    static int Main(string[] args)
    {
        if (args.Length is not (5 or 6)) { Console.Error.WriteLine("Usage: AnimationAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]"); return 2; }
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
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);
    static string Output = "";
    static DefaultFileProvider Provider = null!;
    static USkeleton Skeleton = null!;
    static string SkeletonObject = "";

    static string Sha(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
    static string Rel(string full) => Path.GetRelativePath(Output, full).Replace('\\', '/');
    static float[] Q(FQuat q) => new[] { q.X, q.Y, q.Z, q.W };
    static float[] V(FVector v) => new[] { v.X, v.Y, v.Z };
    static string? PathOf(FPackageIndex? index)
    {
        if (index == null || index.IsNull) return null;
        try { return index.ResolvedObject?.GetPathName(); } catch { return index.Name; }
    }
    static string PackagePath(string? raw)
    {
        var p = (raw ?? "").Replace('\\', '/');
        if (!p.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || p.Length > 400 || p.Split('/').Any(part => part is ".." or "." or ""))
            throw new InvalidDataException("Invalid package path: " + raw);
        return p;
    }
    static string PackageRel(UObject obj, string fallback)
    {
        var name = (obj.Owner?.Name ?? fallback).TrimStart('/');
        if (name.StartsWith("Game/")) name = "ShooterGame/Content/" + name[5..];
        if (name.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) name = name[..^7];
        return Regex.Replace(name, @"[^A-Za-z0-9_\-/.]", "_");
    }
    static string Destination(string folder, string relStem, string suffix)
    {
        var path = Path.GetFullPath(Path.Combine(Output, folder, relStem.Replace('/', Path.DirectorySeparatorChar) + suffix));
        if (!path.StartsWith(Output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A generated path left the output folder.");
        if (File.Exists(path)) throw new IOException("Refusing to overwrite " + Rel(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
    static string WriteJson(string folder, string relStem, string suffix, object value, bool indented)
    {
        var path = Destination(folder, relStem, suffix);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) JsonSerializer.Serialize(stream, value, indented ? Indented : JsonSerializerOptions.Default);
        return Rel(path);
    }
    static string WriteRaw(string folder, string relStem, string suffix, UObject obj)
    {
        var text = Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.Indented);
        if (text.Length > 32 * 1024 * 1024) throw new IOException("Metadata budget exceeded: " + obj.Name);
        var path = Destination(folder, relStem, suffix);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return Rel(path);
    }
    static object[] Bones(FReferenceSkeleton reference) => reference.FinalRefBoneInfo.Select((bone, i) =>
    {
        var pose = reference.FinalRefBonePose[i];
        return (object)new { Index = i, Name = bone.Name.Text, bone.ParentIndex, RotationUEQuat = Q(pose.Rotation), TranslationUECm = V(pose.Translation), Scale3D = V(pose.Scale3D) };
    }).ToArray();
    static object[] Sockets(FPackageIndex[]? sockets) => (sockets ?? Array.Empty<FPackageIndex>()).Select(index =>
    {
        try
        {
            if (index.TryLoad<USkeletalMeshSocket>(out var s) && s != null)
                return (object)new { Source = "skeleton", Name = s.SocketName.Text, Bone = s.BoneName.Text, RelativeLocationUECm = V(s.RelativeLocation),
                    RelativeRotationUEDeg = new { s.RelativeRotation.Pitch, s.RelativeRotation.Yaw, s.RelativeRotation.Roll }, RelativeScale = V(s.RelativeScale), s.bForceAlwaysAnimated };
        }
        catch (Exception e) { return new { Source = "skeleton", Unresolved = PathOf(index), Error = e.GetBaseException().Message }; }
        return new { Source = "skeleton", Unresolved = PathOf(index) };
    }).ToArray();

    static object SkeletonInfo(string path)
    {
        var rel = PackageRel(Skeleton, path);
        var info = new
        {
            SourcePackage = rel, Skeleton.Name, Object = SkeletonObject, BoneCount = Skeleton.ReferenceSkeleton.FinalRefBoneInfo.Length, Guid = Skeleton.Guid.ToString(),
            Bones = Bones(Skeleton.ReferenceSkeleton), BoneTranslationRetargeting = Skeleton.BoneTree?.Select(x => x.ToString()).ToArray(), Sockets = Sockets(Skeleton.Sockets),
            Units = "Bone-local space: centimetres, left-handed Z-up; quaternion order X,Y,Z,W",
        };
        if (info.BoneCount is < 1 or > 1024 || info.BoneTranslationRetargeting?.Length != info.BoneCount) throw new InvalidDataException("The skeleton's bone table is empty, oversized or lacks its retargeting modes.");
        return new { Skeleton = rel, File = WriteJson("info", rel, ".skeleton.json", info, true), info.BoneCount, Sockets = info.Sockets.Length };
    }

    static Dictionary<string, object?> Sequence(UAnimSequence sequence, string fallback, bool includeRefPose, List<object> extra)
    {
        var rel = PackageRel(sequence, fallback);
        if (!Done.Add(rel)) return new() { ["Sequence"] = rel, ["Duplicate"] = true };
        var skeletonPath = PathOf(sequence.Skeleton);
        if (!string.Equals(skeletonPath, SkeletonObject, StringComparison.OrdinalIgnoreCase)) return new() { ["Sequence"] = rel, ["Skipped"] = "other skeleton", ["SkeletonPath"] = skeletonPath };
        var converted = AnimConverter.ConvertAnims(Skeleton, sequence).Sequences.Single();
        var info = Skeleton.ReferenceSkeleton.FinalRefBoneInfo; var bind = Skeleton.ReferenceSkeleton.FinalRefBonePose;
        if (converted.NumFrames <= 0 || converted.NumFrames > 8192 || converted.Tracks.Count != info.Length)
            throw new InvalidDataException($"Animation has empty, oversized or incomplete bone tracks ({converted.NumFrames} frames, {converted.Tracks.Count}/{info.Length} tracks)");
        var bones = info.Select((bone, i) =>
        {
            bool? present; try { present = sequence.FindTrackForBoneIndex(i) >= 0; } catch { present = null; }
            return new { Index = i, Name = bone.Name.Text, bone.ParentIndex, SourceTrackPresent = present };
        }).ToArray();
        var framePath = Destination("anims", rel, ".f32"); var row = new byte[info.Length * 40];
        using (var stream = new FileStream(framePath, FileMode.CreateNew, FileAccess.Write))
        {
            for (var frame = 0; frame < converted.NumFrames; frame++)
            {
                for (var i = 0; i < info.Length; i++)
                {
                    var q = bind[i].Rotation; var v = bind[i].Translation; var s = bind[i].Scale3D;
                    converted.Tracks[i].GetBoneTransform(frame, converted.NumFrames, ref q, ref v, ref s);
                    var at = row.AsSpan(i * 40); var values = new[] { q.X, q.Y, q.Z, q.W, v.X, v.Y, v.Z, s.X, s.Y, s.Z };
                    for (var k = 0; k < 10; k++) BinaryPrimitives.WriteSingleLittleEndian(at[(k * 4)..], values[k]);
                }
                stream.Write(row);
            }
        }
        bool rootMotion = false; try { rootMotion = sequence.GetOrDefault<bool>("bEnableRootMotion"); } catch { }
        var notifies = (sequence.Notifies ?? Array.Empty<FAnimNotifyEvent>()).Select(n => new { Name = n.NotifyName?.Text, TimeSeconds = n.LinkValue, n.Duration,
            n.TriggerTimeOffset, Notify = PathOf(n.Notify), NotifyState = PathOf(n.NotifyStateClass) }).ToArray();
        var refPose = sequence.RefPoseSeq?.GetPathName();
        var document = new
        {
            SourcePath = rel + ".uasset", sequence.Name, converted.NumFrames, converted.FramesPerSecond, converted.IsAdditive,
            AdditiveAnimType = sequence.AdditiveAnimType.ToString(), RefPoseType = sequence.RefPoseType.ToString(), RefPoseSeq = refPose, sequence.RefFrameIndex,
            sequence.RateScale, sequence.SequenceLength, Interpolation = sequence.Interpolation.ToString(), RetargetSource = sequence.RetargetSource.Text,
            EnableRootMotion = rootMotion, SkeletonPath = skeletonPath, SkeletonBones = info.Length, Notifies = notifies,
            Values = "Converted local poses; additive sequences are accumulated onto their base pose (absolute, not deltas); bones without source keys keep the converter's value",
            Bones = bones, Frames = new { File = Rel(framePath), Bytes = new FileInfo(framePath).Length, Sha256 = Sha(framePath), Layout = "float32 LE [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz]" },
        };
        var result = new Dictionary<string, object?> { ["Sequence"] = rel, ["File"] = WriteJson("anims", rel, ".json", document, false), ["NumFrames"] = converted.NumFrames,
            ["IsAdditive"] = converted.IsAdditive, ["AdditiveAnimType"] = document.AdditiveAnimType, ["RefPoseSeq"] = refPose, ["TracksWithSourceKeys"] = bones.Count(b => b.SourceTrackPresent == true) };
        if (includeRefPose && converted.IsAdditive && sequence.RefPoseSeq != null)
        {
            try { if (sequence.RefPoseSeq.TryLoad<UAnimSequence>(out var basePose) && basePose != null) extra.Add(new { RefPoseOf = rel, Export = Sequence(basePose, "", false, extra) }); }
            catch (Exception e) { extra.Add(new { RefPoseOf = rel, Error = e.GetBaseException().Message }); }
        }
        return result;
    }

    static Dictionary<string, object?> Animation(string path)
    {
        var exports = Provider.LoadPackage(path).GetExports().ToArray();
        var stem = Path.GetFileNameWithoutExtension(path); var typed = exports.OfType<UAnimationAsset>().ToArray();
        var asset = typed.FirstOrDefault(x => string.Equals(x.Name, stem, StringComparison.OrdinalIgnoreCase)) ?? typed.FirstOrDefault();
        if (asset == null) return new() { ["Skipped"] = "no animation asset", ["Decoded"] = exports.Select(x => x.GetType().Name).Distinct().ToArray() };
        var r = new Dictionary<string, object?>(); var extra = new List<object>(); var rel = PackageRel(asset, path);
        object Expand(FPackageIndex? index)
        {
            try { return index != null && index.TryLoad<UAnimSequence>(out var s) && s != null ? Sequence(s, "", true, extra) : new { Unresolved = PathOf(index) }; }
            catch (Exception e) { return new { Animation = PathOf(index), Error = e.GetBaseException().Message }; }
        }
        bool Other(FPackageIndex? skeleton)
        {
            var found = PathOf(skeleton); if (string.Equals(found, SkeletonObject, StringComparison.OrdinalIgnoreCase)) return false;
            r["Skipped"] = "other skeleton"; r["SkeletonPath"] = found; return true;
        }
        switch (asset)
        {
            case UAnimSequence sequence:
                r["AssetType"] = "AnimSequence"; var one = Sequence(sequence, path, true, extra);
                if (one.TryGetValue("Skipped", out var why)) { r["Skipped"] = why; r["SkeletonPath"] = one["SkeletonPath"]; } else r["Export"] = one;
                break;
            case UAnimMontage montage:
            {
                r["AssetType"] = "AnimMontage"; if (Other(montage.Skeleton)) break;
                var slots = (montage.SlotAnimTracks ?? Array.Empty<FSlotAnimationTrack>()).Select(t => new { Slot = t.SlotName.Text,
                    Segments = (t.AnimTrack?.AnimSegments ?? Array.Empty<FAnimSegment>()).Select(s => new { Animation = PathOf(s.AnimReference), s.StartPos, s.AnimStartTime, s.AnimEndTime, s.AnimPlayRate, s.LoopingCount }).ToArray() }).ToArray();
                var sections = (montage.CompositeSections ?? Array.Empty<FCompositeSection>()).Select(c => new { Name = c.SectionName.Text, Next = c.NextSectionName.Text, TimeSeconds = c.LinkValue, c.SlotIndex, c.SegmentIndex }).ToArray();
                float length = 0; try { length = montage.CalculateSequenceLength(); } catch { }
                var summary = new { SourcePath = rel + ".uasset", montage.Name, LengthSeconds = length, montage.RateScale, SkeletonPath = PathOf(montage.Skeleton), Slots = slots, CompositeSections = sections,
                    Notifies = (montage.Notifies ?? Array.Empty<FAnimNotifyEvent>()).Select(n => new { Name = n.NotifyName?.Text, TimeSeconds = n.LinkValue, n.Duration, Notify = PathOf(n.Notify), NotifyState = PathOf(n.NotifyStateClass) }).ToArray() };
                r["Summary"] = WriteJson("anims", rel, ".montage.json", summary, true);
                try { r["Raw"] = WriteRaw("metadata", rel, ".raw.json", montage); } catch (Exception e) { r["RawError"] = e.GetBaseException().Message; }
                r["Segments"] = (montage.SlotAnimTracks ?? Array.Empty<FSlotAnimationTrack>()).SelectMany(t => t.AnimTrack?.AnimSegments ?? Array.Empty<FAnimSegment>()).Select(s => Expand(s.AnimReference)).ToArray();
                break;
            }
            case UBlendSpaceBase blend:
            {
                r["AssetType"] = "BlendSpace"; if (Other(blend.Skeleton)) break;
                var summary = new { SourcePath = rel + ".uasset", blend.Name, Class = blend.ExportType, blend.AnimLength, SkeletonPath = PathOf(blend.Skeleton),
                    BlendParameters = (blend.BlendParameters ?? Array.Empty<FBlendParameter>()).Select(p => new { p.DisplayName, p.Min, p.Max, p.GridNum, p.bSnapToGrid, p.bWrapInput }).ToArray(),
                    Samples = (blend.SampleData ?? Array.Empty<FBlendSample>()).Select(s => new { Animation = PathOf(s.Animation), SampleValue = V(s.SampleValue), s.RateScale }).ToArray() };
                r["Summary"] = WriteJson("anims", rel, ".blendspace.json", summary, true);
                r["SampleExports"] = (blend.SampleData ?? Array.Empty<FBlendSample>()).Select(s => Expand(s.Animation)).ToArray();
                break;
            }
            default: r["Skipped"] = "unsupported animation asset " + asset.GetType().Name; break;
        }
        if (extra.Count > 0) r["RefPoseExports"] = extra;
        return r;
    }

    public static int Run(string[] args)
    {
        var watch = Stopwatch.StartNew();
        var root = Path.GetFullPath(args.Length == 6 ? args[5] : Directory.GetCurrentDirectory());
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        var paks = Path.GetFullPath(args[1]); var mapping = Path.GetFullPath(args[2]); var jobPath = Path.GetFullPath(args[3]); Output = Path.GetFullPath(args[4]);
        if (!Output.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        // Nothing is ever written at or below the folder that holds ShooterGame.
        var install = Path.GetFullPath(Path.Combine(paks, "..", "..", "..")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (rootPrefix.StartsWith(install, StringComparison.OrdinalIgnoreCase) || install.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The output root and the game installation must be separate folders.");
        if (Directory.Exists(Output) || File.Exists(Output)) throw new IOException("The output already exists; an export is never overwritten.");
        if (Process.GetProcesses().Any(p => p.ProcessName.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("The game is running; close it before an offline export.");
        using var job = JsonDocument.Parse(File.ReadAllBytes(jobPath)); var schema = job.RootElement.GetProperty("schema").GetString();
        string[] prefixes = Array.Empty<string>(); string skeletonPath = ""; var items = new List<(string Path, string? Tag)>();
        if (schema == "animation-listing-job/1")
        {
            prefixes = job.RootElement.GetProperty("prefixes").EnumerateArray().Select(p => p.GetString() ?? "").ToArray();
            if (prefixes.Length is < 1 or > 64 || prefixes.Any(p => !p.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !p.EndsWith('/') || p.Contains(".."))) throw new InvalidDataException("Listing prefixes must be 1 to 64 folders under ShooterGame/Content/ that end with a slash.");
        }
        else if (schema == "animation-export-job/1")
        {
            skeletonPath = PackagePath(job.RootElement.GetProperty("skeleton").GetString());
            foreach (var item in job.RootElement.GetProperty("items").EnumerateArray())
                items.Add((PackagePath(item.GetProperty("path").GetString()), item.TryGetProperty("tag", out var tag) ? tag.GetString() : null));
            if (items.Count is < 1 or > 5000 || items.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count) throw new InvalidDataException("A job needs 1 to 5000 distinct items.");
        }
        else throw new InvalidDataException("Unknown job schema.");
        // Every unencrypted container in the folder is mounted, so a package is read from wherever this build keeps it;
        // encrypted containers are never opened further and are listed in the results.
        var sources = new Dictionary<string, string>(); var encrypted = new List<string>();
        foreach (var path in Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            int flags;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { stream.Position = 80; flags = stream.ReadByte(); }
            if (flags < 0) throw new InvalidDataException("Invalid archive refused: " + Path.GetFileName(path));
            if ((flags & 2) != 0) encrypted.Add(Path.GetFileName(path)); else sources[path] = Sha(path);
        }
        if (!sources.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("The archive folder has no readable global container.");
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        Directory.CreateDirectory(Output); File.Copy(jobPath, Path.Combine(Output, "job.json"));
        var empty = Path.Combine(Output, "empty-provider-root"); Directory.CreateDirectory(empty);
        using var provider = new DefaultFileProvider(empty, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_Valorant), StringComparer.OrdinalIgnoreCase);
        Provider = provider;
        provider.OnDemandOptions = null; provider.CustomEncryption = null; provider.UseLazyPackageSerialization = false;
        provider.MappingsContainer = new FileUsmapTypeMappingsProvider(mapping);
        provider.Initialize();
        foreach (var path in sources.Keys) provider.RegisterVfs(path);
        var mounted = provider.Mount();
        if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0) throw new InvalidDataException("Unexpected archive keys.");
        var rows = new List<Dictionary<string, object?>>(); var failed = false; object? skeletonRow = null; string[]? listing = null;
        if (prefixes.Length > 0)
        {
            listing = provider.Files.Values.Select(f => f.Path.Replace('\\', '/')).Select(p => p.StartsWith("../../../") ? p[9..] : p)
                .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && prefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            File.WriteAllText(Path.Combine(Output, "listing.json"), JsonSerializer.Serialize(new { Schema = "mvm-package-listing-1", Prefixes = prefixes, Paths = listing }, Indented), new UTF8Encoding(false));
            Console.WriteLine($"listed {listing.Length} packages");
        }
        else
        {
            var skeletons = provider.LoadPackage(skeletonPath).GetExports().OfType<USkeleton>().ToArray();
            if (skeletons.Length != 1) throw new InvalidDataException("The job's skeleton package must hold exactly one skeleton.");
            Skeleton = skeletons[0]; SkeletonObject = Skeleton.GetPathName(); skeletonRow = SkeletonInfo(skeletonPath);
            foreach (var (path, tag) in items)
            {
                var record = new Dictionary<string, object?> { ["Path"] = path, ["Tag"] = tag };
                try { foreach (var pair in Animation(path)) record[pair.Key] = pair.Value; record["Passed"] = true; }
                catch (Exception e) { record["Passed"] = false; record["Error"] = e.GetBaseException().Message; record["ExceptionType"] = e.GetBaseException().GetType().FullName; failed = true; }
                rows.Add(record);
                Console.WriteLine($"{((bool)record["Passed"]! ? record.ContainsKey("Skipped") ? "skip" : "ok  " : "FAIL")} {path}{(record.TryGetValue("Error", out var err) ? " : " + err : "")}");
            }
        }
        var unchanged = sources.All(source => Sha(source.Key) == source.Value);
        var outputs = Directory.EnumerateFiles(Output, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new { Path = Rel(f), Bytes = new FileInfo(f).Length, Sha256 = Sha(f) }).ToArray();
        var self = typeof(Exporter).Assembly.Location;
        File.WriteAllText(Path.Combine(Output, "export-results.json"), JsonSerializer.Serialize(new
        {
            Schema = "mvm-animation-export-1", JobSchema = schema, JobSha256 = Sha(jobPath), MappingSha256 = Sha(mapping), ToolSha256 = Sha(self),
            ReaderSha256 = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll")), ConverterSha256 = Sha(Path.Combine(Program.Bundle, "CUE4Parse-Conversion.dll")),
            MountedContainers = mounted, Containers = sources.Select(s => new { Name = Path.GetFileName(s.Key), TocSha256 = s.Value }).ToArray(), ContainersUnchanged = unchanged, EncryptedContainersLeftClosed = encrypted,
            IndexedPaths = provider.Files.Count, Listed = listing?.Length, Skeleton = skeletonRow, Items = rows, ItemCount = rows.Count,
            ItemsExported = rows.Count(r => (bool)r["Passed"]! && !r.ContainsKey("Skipped")), ItemsSkipped = rows.Count(r => r.ContainsKey("Skipped")), ItemsFailed = rows.Count(r => !(bool)r["Passed"]!),
            Failed = failed || !unchanged, Outputs = outputs, NetworkEnabled = false, GameLaunched = false, KeysUsed = 0, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
        }, Indented), new UTF8Encoding(false));
        Console.WriteLine($"{rows.Count} items, {outputs.Length} files, {(failed || !unchanged ? "FAILED" : "ok")}");
        return failed || !unchanged ? 1 : 0;
    }
}
