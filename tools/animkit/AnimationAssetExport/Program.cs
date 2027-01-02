// Offline animation export from an installed game's unencrypted archives. The game folder is read-only input.
// Usage: AnimationAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]
//        AnimationAssetExport <bundle> <paks> <mapping> --server <output-root>
// Two job schemas:
//   animation-listing-job/1  {schema, prefixes:[...]}               writes listing.json: the package paths under those folders
//   animation-export-job/1   {schema, skeleton:"<package>", items:[{path, tag?}]}
//       writes the skeleton's bone table, and for every item that is an animation sequence, montage or blend space on that
//       skeleton: its summary and each referenced sequence as <rel>.json (facts) + <rel>.f32 (float32 little-endian
//       [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz], bone-local, centimetres, left-handed Z-up). Items on another skeleton or
//       without an animation asset are recorded as skipped, so a job may name whole folders.
// It never launches the game, uses the network, reads keys or writes inside the installation; the game must be closed.
// Exit: 0 finished, 1 an item failed or a source archive changed, 2 arguments or refusal, 3 game running, 4 unsafe path, 6 archive changed.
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
        if (args.Length is not (5 or 6))
        {
            Console.Error.WriteLine("Usage: AnimationAssetExport <bundle> <paks> <mapping> <job.json> <NEW-output> [output-root]");
            Console.Error.WriteLine("       AnimationAssetExport <bundle> <paks> <mapping> --server <output-root>");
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
        try { return Start(args); }
        catch (Exception error) { Console.Error.WriteLine("REFUSED: " + error.GetBaseException().Message); return 2; }
    }
    // Kept out of Main so the reader's types load only after the resolvers exist.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Start(string[] args) => args[3] == "--server" ? Exporter.RunServer(args) : Exporter.Run(args);
}

static class Exporter
{
    const int GameCheckInterval = 25;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    static readonly UTF8Encoding Utf8NoBom = new(false);
    static readonly int MaxParallel = Math.Clamp(Environment.ProcessorCount, 4, 12);

    static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> ReservedPaths = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, (long Bytes, string Sha256)> WrittenHashes = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<(Dictionary<string, object?> Record, Task Task)> PendingWrites = [];
    static SemaphoreSlim? WriteGate;
    static string Output = "";
    static DefaultFileProvider Provider = null!;
    static USkeleton Skeleton = null!;
    static string SkeletonObject = "";

    sealed record ContainerMeta(string Path, string Sha256, long Length, DateTime LastWriteUtc);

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

    static string Sha(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
    static string ShaBytes(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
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
        if (!ReservedPaths.Add(path) || File.Exists(path)) throw new IOException("Refusing to overwrite " + Rel(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
    static string WriteJson(string folder, string relStem, string suffix, object value, bool indented)
    {
        var path = Destination(folder, relStem, suffix);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, indented ? Indented : JsonSerializerOptions.Default);
        File.WriteAllBytes(path, bytes);
        WrittenHashes[path] = (bytes.LongLength, ShaBytes(bytes));
        return Rel(path);
    }
    static string WriteRaw(string folder, string relStem, string suffix, UObject obj)
    {
        var text = Newtonsoft.Json.JsonConvert.SerializeObject(obj, Newtonsoft.Json.Formatting.None);
        if (text.Length > 32 * 1024 * 1024) throw new IOException("Metadata budget exceeded: " + obj.Name);
        var path = Destination(folder, relStem, suffix);
        var bytes = Utf8NoBom.GetBytes(text);
        File.WriteAllBytes(path, bytes);
        WrittenHashes[path] = (bytes.LongLength, ShaBytes(bytes));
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

    static Dictionary<string, object?> Sequence(UAnimSequence sequence, string fallback, bool includeRefPose, List<object> extra, Dictionary<string, object?> itemRecord)
    {
        var rel = PackageRel(sequence, fallback);
        if (!Done.Add(rel)) return new() { ["Sequence"] = rel, ["Duplicate"] = true };
        var skeletonPath = PathOf(sequence.Skeleton);
        if (!string.Equals(skeletonPath, SkeletonObject, StringComparison.OrdinalIgnoreCase)) return new() { ["Sequence"] = rel, ["Skipped"] = "other skeleton", ["SkeletonPath"] = skeletonPath };
        var converted = AnimConverter.ConvertAnims(Skeleton, sequence).Sequences.Single();
        var info = Skeleton.ReferenceSkeleton.FinalRefBoneInfo;
        var bind = Skeleton.ReferenceSkeleton.FinalRefBonePose;
        var boneCount = info.Length;
        if (converted.NumFrames <= 0 || converted.NumFrames > 8192 || converted.Tracks.Count != boneCount)
            throw new InvalidDataException($"Animation has empty, oversized or incomplete bone tracks ({converted.NumFrames} frames, {converted.Tracks.Count}/{boneCount} tracks)");
        var bones = info.Select((bone, i) =>
        {
            bool? present; try { present = sequence.FindTrackForBoneIndex(i) >= 0; } catch { present = null; }
            return new { Index = i, Name = bone.Name.Text, bone.ParentIndex, SourceTrackPresent = present };
        }).ToArray();
        var framePath = Destination("anims", rel, ".f32");
        var jsonPath = Destination("anims", rel, ".json");
        var relFramePath = Rel(framePath);
        var relJsonPath = Rel(jsonPath);

        bool rootMotion = false; try { rootMotion = sequence.GetOrDefault<bool>("bEnableRootMotion"); } catch { }
        var notifies = (sequence.Notifies ?? Array.Empty<FAnimNotifyEvent>()).Select(n => new { Name = n.NotifyName?.Text, TimeSeconds = n.LinkValue, n.Duration,
            n.TriggerTimeOffset, Notify = PathOf(n.Notify), NotifyState = PathOf(n.NotifyStateClass) }).ToArray();
        var refPose = sequence.RefPoseSeq?.GetPathName();
        var seqName = sequence.Name;
        var additiveAnimType = sequence.AdditiveAnimType.ToString();
        var refPoseType = sequence.RefPoseType.ToString();
        var refFrameIndex = sequence.RefFrameIndex;
        var rateScale = sequence.RateScale;
        var sequenceLength = sequence.SequenceLength;
        var interpolation = sequence.Interpolation.ToString();
        var retargetSource = sequence.RetargetSource.Text;
        var numFrames = converted.NumFrames;
        var fps = converted.FramesPerSecond;
        var isAdditive = converted.IsAdditive;
        var tracksWithSourceKeys = bones.Count(b => b.SourceTrackPresent == true);

        var gate = WriteGate!;
        gate.Wait();
        var writeTask = Task.Run(() =>
        {
            try
            {
                var rowBytes = boneCount * 40;
                var totalBytes = (long)numFrames * rowBytes;
                string f32Sha;
                if (totalBytes <= 64L * 1024 * 1024)
                {
                    var allBytes = new byte[totalBytes];
                    for (var frame = 0; frame < numFrames; frame++)
                    {
                        var frameOffset = frame * rowBytes;
                        for (var i = 0; i < boneCount; i++)
                        {
                            var q = bind[i].Rotation; var v = bind[i].Translation; var s = bind[i].Scale3D;
                            converted.Tracks[i].GetBoneTransform(frame, numFrames, ref q, ref v, ref s);
                            var at = allBytes.AsSpan(frameOffset + i * 40, 40);
                            BinaryPrimitives.WriteSingleLittleEndian(at[0..4], q.X);
                            BinaryPrimitives.WriteSingleLittleEndian(at[4..8], q.Y);
                            BinaryPrimitives.WriteSingleLittleEndian(at[8..12], q.Z);
                            BinaryPrimitives.WriteSingleLittleEndian(at[12..16], q.W);
                            BinaryPrimitives.WriteSingleLittleEndian(at[16..20], v.X);
                            BinaryPrimitives.WriteSingleLittleEndian(at[20..24], v.Y);
                            BinaryPrimitives.WriteSingleLittleEndian(at[24..28], v.Z);
                            BinaryPrimitives.WriteSingleLittleEndian(at[28..32], s.X);
                            BinaryPrimitives.WriteSingleLittleEndian(at[32..36], s.Y);
                            BinaryPrimitives.WriteSingleLittleEndian(at[36..40], s.Z);
                        }
                    }
                    File.WriteAllBytes(framePath, allBytes);
                    f32Sha = ShaBytes(allBytes);
                }
                else
                {
                    var row = new byte[rowBytes];
                    using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    using (var stream = new FileStream(framePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                    {
                        for (var frame = 0; frame < numFrames; frame++)
                        {
                            for (var i = 0; i < boneCount; i++)
                            {
                                var q = bind[i].Rotation; var v = bind[i].Translation; var s = bind[i].Scale3D;
                                converted.Tracks[i].GetBoneTransform(frame, numFrames, ref q, ref v, ref s);
                                var at = row.AsSpan(i * 40, 40);
                                BinaryPrimitives.WriteSingleLittleEndian(at[0..4], q.X);
                                BinaryPrimitives.WriteSingleLittleEndian(at[4..8], q.Y);
                                BinaryPrimitives.WriteSingleLittleEndian(at[8..12], q.Z);
                                BinaryPrimitives.WriteSingleLittleEndian(at[12..16], q.W);
                                BinaryPrimitives.WriteSingleLittleEndian(at[16..20], v.X);
                                BinaryPrimitives.WriteSingleLittleEndian(at[20..24], v.Y);
                                BinaryPrimitives.WriteSingleLittleEndian(at[24..28], v.Z);
                                BinaryPrimitives.WriteSingleLittleEndian(at[28..32], s.X);
                                BinaryPrimitives.WriteSingleLittleEndian(at[32..36], s.Y);
                                BinaryPrimitives.WriteSingleLittleEndian(at[36..40], s.Z);
                            }
                            hasher.AppendData(row);
                            stream.Write(row);
                        }
                        f32Sha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                    }
                }
                WrittenHashes[framePath] = (totalBytes, f32Sha);

                var document = new
                {
                    SourcePath = rel + ".uasset", Name = seqName, NumFrames = numFrames, FramesPerSecond = fps, IsAdditive = isAdditive,
                    AdditiveAnimType = additiveAnimType, RefPoseType = refPoseType, RefPoseSeq = refPose, RefFrameIndex = refFrameIndex,
                    RateScale = rateScale, SequenceLength = sequenceLength, Interpolation = interpolation, RetargetSource = retargetSource,
                    EnableRootMotion = rootMotion, SkeletonPath = skeletonPath, SkeletonBones = boneCount, Notifies = notifies,
                    Values = "Converted local poses; additive sequences are accumulated onto their base pose (absolute, not deltas); bones without source keys keep the converter's value",
                    Bones = bones, Frames = new { File = relFramePath, Bytes = totalBytes, Sha256 = f32Sha, Layout = "float32 LE [frame][bone][qx,qy,qz,qw,tx,ty,tz,sx,sy,sz]" },
                };
                var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonSerializerOptions.Default);
                File.WriteAllBytes(jsonPath, jsonBytes);
                WrittenHashes[jsonPath] = (jsonBytes.LongLength, ShaBytes(jsonBytes));
            }
            finally
            {
                gate.Release();
            }
        });
        PendingWrites.Add((itemRecord, writeTask));

        var result = new Dictionary<string, object?> { ["Sequence"] = rel, ["File"] = relJsonPath, ["NumFrames"] = numFrames,
            ["IsAdditive"] = isAdditive, ["AdditiveAnimType"] = additiveAnimType, ["RefPoseSeq"] = refPose, ["TracksWithSourceKeys"] = tracksWithSourceKeys };
        if (includeRefPose && isAdditive && sequence.RefPoseSeq != null)
        {
            try { if (sequence.RefPoseSeq.TryLoad<UAnimSequence>(out var basePose) && basePose != null) extra.Add(new { RefPoseOf = rel, Export = Sequence(basePose, "", false, extra, itemRecord) }); }
            catch (Exception e) { extra.Add(new { RefPoseOf = rel, Error = e.GetBaseException().Message }); }
        }
        return result;
    }

    static Dictionary<string, object?> Animation(string path, Dictionary<string, object?> itemRecord)
    {
        var exports = Provider.LoadPackage(path).GetExports().ToArray();
        var stem = Path.GetFileNameWithoutExtension(path); var typed = exports.OfType<UAnimationAsset>().ToArray();
        var asset = typed.FirstOrDefault(x => string.Equals(x.Name, stem, StringComparison.OrdinalIgnoreCase)) ?? typed.FirstOrDefault();
        if (asset == null) return new() { ["Skipped"] = "no animation asset", ["Decoded"] = exports.Select(x => x.GetType().Name).Distinct().ToArray() };
        var r = new Dictionary<string, object?>(); var extra = new List<object>(); var rel = PackageRel(asset, path);
        object Expand(FPackageIndex? index)
        {
            try { return index != null && index.TryLoad<UAnimSequence>(out var s) && s != null ? Sequence(s, "", true, extra, itemRecord) : new { Unresolved = PathOf(index) }; }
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
                r["AssetType"] = "AnimSequence"; var one = Sequence(sequence, path, true, extra, itemRecord);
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

    static (DefaultFileProvider Provider, Dictionary<string, string> Sources, List<ContainerMeta> Metas, List<string> Encrypted, int Mounted)
        MountProvider(string paks, string mapping, string emptyDir)
    {
        // Every unencrypted container in the folder is mounted, so a package is read from wherever this build keeps it;
        // encrypted containers are never opened further and are listed in the results.
        var utocFiles = Directory.GetFiles(paks, "*.utoc").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var scanned = new (string Path, bool Encrypted, string? Sha, long Length, DateTime LastWriteUtc)[utocFiles.Length];
        try
        {
            Parallel.For(0, utocFiles.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 12) }, i =>
            {
                var path = utocFiles[i];
                int flags;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { stream.Position = 80; flags = stream.ReadByte(); }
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

        var sources = new Dictionary<string, string>(utocFiles.Length);
        var metas = new List<ContainerMeta>(utocFiles.Length);
        var encrypted = new List<string>();
        foreach (var entry in scanned)
        {
            if (entry.Encrypted) encrypted.Add(Path.GetFileName(entry.Path));
            else
            {
                sources[entry.Path] = entry.Sha!;
                metas.Add(new ContainerMeta(entry.Path, entry.Sha!, entry.Length, entry.LastWriteUtc));
            }
        }
        if (!sources.Keys.Any(p => Path.GetFileName(p).Equals("global.utoc", StringComparison.OrdinalIgnoreCase)))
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
            foreach (var path in sources.Keys) provider.RegisterVfs(path);
            var mounted = provider.Mount();
            if (provider.Keys.Count != 0 || provider.RequiredKeys.Count != 0)
                throw new InvalidDataException("Unexpected archive keys.");
            return (provider, sources, metas, encrypted, mounted);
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
        var allMatch = 1;
        Parallel.ForEach(sources, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 12) }, (kv, state) =>
        {
            if (!File.Exists(kv.Key) || Sha(kv.Key) != kv.Value)
            {
                Interlocked.Exchange(ref allMatch, 0);
                state.Stop();
            }
        });
        return Volatile.Read(ref allMatch) == 1;
    }

    static (string Schema, string[] Prefixes, string SkeletonPath, List<(string Path, string? Tag)> Items) ReadJob(string jobPath)
    {
        using var job = JsonDocument.Parse(File.ReadAllBytes(jobPath));
        var schema = job.RootElement.GetProperty("schema").GetString() ?? "";
        string[] prefixes = Array.Empty<string>();
        string skeletonPath = "";
        var items = new List<(string Path, string? Tag)>();
        if (schema == "animation-listing-job/1")
        {
            prefixes = job.RootElement.GetProperty("prefixes").EnumerateArray().Select(p => p.GetString() ?? "").ToArray();
            if (prefixes.Length is < 1 or > 64 || prefixes.Any(p => !p.StartsWith("ShooterGame/Content/", StringComparison.Ordinal) || !p.EndsWith('/') || p.Contains("..")))
                throw new InvalidDataException("Listing prefixes must be 1 to 64 folders under ShooterGame/Content/ that end with a slash.");
        }
        else if (schema == "animation-export-job/1")
        {
            skeletonPath = PackagePath(job.RootElement.GetProperty("skeleton").GetString());
            foreach (var item in job.RootElement.GetProperty("items").EnumerateArray())
                items.Add((PackagePath(item.GetProperty("path").GetString()), item.TryGetProperty("tag", out var tag) ? tag.GetString() : null));
            if (items.Count is < 1 or > 5000 || items.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
                throw new InvalidDataException("A job needs 1 to 5000 distinct items.");
        }
        else throw new InvalidDataException("Unknown job schema.");
        return (schema, prefixes, skeletonPath, items);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (bool Failed, bool StoppedByGame, bool Unchanged, string? FirstError) ExecuteJob(
        DefaultFileProvider provider, string mappingSha, string toolSha, string readerSha, string converterSha,
        string jobPath, string output, string schema, string[] prefixes, string skeletonPath, List<(string Path, string? Tag)> items,
        Dictionary<string, string> sources, List<ContainerMeta> metas, List<string> encrypted, int mounted, bool fullShaCheck)
    {
        var watch = Stopwatch.StartNew();
        Done.Clear();
        ReservedPaths.Clear();
        WrittenHashes.Clear();
        PendingWrites.Clear();
        Output = output;
        Provider = provider;
        Skeleton = null!;
        SkeletonObject = "";

        Directory.CreateDirectory(Output);
        var jobCopyPath = Path.Combine(Output, "job.json");
        var jobBytes = File.ReadAllBytes(jobPath);
        File.WriteAllBytes(jobCopyPath, jobBytes);
        var jobSha = ShaBytes(jobBytes);
        WrittenHashes[jobCopyPath] = (jobBytes.LongLength, jobSha);

        var rows = new List<Dictionary<string, object?>>();
        var failed = false;
        var stoppedByGame = false;
        string? firstError = null;
        object? skeletonRow = null;
        string[]? listing = null;

        using var writeGate = new SemaphoreSlim(MaxParallel, MaxParallel);
        WriteGate = writeGate;
        try
        {
            if (prefixes.Length > 0)
            {
                if (GameRunning())
                {
                    stoppedByGame = true;
                    failed = true;
                    firstError = "REFUSED: a VALORANT process started during export";
                }
                else
                {
                    listing = provider.Files.Values.Select(f => f.Path.Replace('\\', '/')).Select(p => p.StartsWith("../../../") ? p[9..] : p)
                        .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && prefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                    var listingPath = Path.Combine(Output, "listing.json");
                    var listingBytes = JsonSerializer.SerializeToUtf8Bytes(new { Schema = "mvm-package-listing-1", Prefixes = prefixes, Paths = listing }, Indented);
                    File.WriteAllBytes(listingPath, listingBytes);
                    WrittenHashes[listingPath] = (listingBytes.LongLength, ShaBytes(listingBytes));
                    Console.WriteLine($"listed {listing.Length} packages");
                }
            }
            else
            {
                var skeletons = provider.LoadPackage(skeletonPath).GetExports().OfType<USkeleton>().ToArray();
                if (skeletons.Length != 1) throw new InvalidDataException("The job's skeleton package must hold exactly one skeleton.");
                Skeleton = skeletons[0];
                SkeletonObject = Skeleton.GetPathName();
                skeletonRow = SkeletonInfo(skeletonPath);

                for (var itemIdx = 0; itemIdx < items.Count; itemIdx++)
                {
                    if (itemIdx % GameCheckInterval == 0 && GameRunning())
                    {
                        stoppedByGame = true;
                        failed = true;
                        firstError ??= "REFUSED: a VALORANT process started during export";
                        break;
                    }
                    var (path, tag) = items[itemIdx];
                    var record = new Dictionary<string, object?> { ["Path"] = path, ["Tag"] = tag };
                    try
                    {
                        foreach (var pair in Animation(path, record)) record[pair.Key] = pair.Value;
                        record["Passed"] = true;
                    }
                    catch (Exception e)
                    {
                        var msg = e.GetBaseException().Message;
                        record["Passed"] = false;
                        record["Error"] = msg;
                        record["ExceptionType"] = e.GetBaseException().GetType().FullName;
                        failed = true;
                        firstError ??= msg;
                    }
                    rows.Add(record);
                }

                // Wait for all background .f32/.json sampling & writes to complete before hashing outputs.
                foreach (var (record, task) in PendingWrites)
                {
                    try
                    {
                        task.GetAwaiter().GetResult();
                    }
                    catch (Exception e)
                    {
                        var msg = e.GetBaseException().Message;
                        record["Passed"] = false;
                        record["Error"] = msg;
                        record["ExceptionType"] = e.GetBaseException().GetType().FullName;
                        failed = true;
                        firstError ??= msg;
                    }
                }

                foreach (var record in rows)
                {
                    var path = (string)record["Path"]!;
                    Console.WriteLine($"{((bool)record["Passed"]! ? record.ContainsKey("Skipped") ? "skip" : "ok  " : "FAIL")} {path}{(record.TryGetValue("Error", out var err) ? " : " + err : "")}");
                }
            }
        }
        finally
        {
            // Ensure any in-flight tasks finish even on exception before WriteGate is disposed.
            foreach (var (_, task) in PendingWrites)
            {
                try { task.GetAwaiter().GetResult(); } catch { }
            }
            PendingWrites.Clear();
            WriteGate = null;
        }

        var unchanged = fullShaCheck ? ContainersShaUnchanged(sources) : ContainersMetadataUnchanged(metas);
        var fileList = Directory.EnumerateFiles(Output, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var outputs = new object[fileList.Length];
        Parallel.For(0, fileList.Length, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel }, i =>
        {
            var f = fileList[i];
            if (WrittenHashes.TryGetValue(f, out var cached))
            {
                outputs[i] = new { Path = Rel(f), Bytes = cached.Bytes, Sha256 = cached.Sha256 };
            }
            else
            {
                outputs[i] = new { Path = Rel(f), Bytes = new FileInfo(f).Length, Sha256 = Sha(f) };
            }
        });

        File.WriteAllText(Path.Combine(Output, "export-results.json"), JsonSerializer.Serialize(new
        {
            Schema = "mvm-animation-export-1", JobSchema = schema, JobSha256 = jobSha, MappingSha256 = mappingSha, ToolSha256 = toolSha,
            ReaderSha256 = readerSha, ConverterSha256 = converterSha,
            MountedContainers = mounted, Containers = sources.Select(s => new { Name = Path.GetFileName(s.Key), TocSha256 = s.Value }).ToArray(), ContainersUnchanged = unchanged, EncryptedContainersLeftClosed = encrypted,
            IndexedPaths = provider.Files.Count, Listed = listing?.Length, Skeleton = skeletonRow, Items = rows, ItemCount = rows.Count,
            ItemsExported = rows.Count(r => (bool)r["Passed"]! && !r.ContainsKey("Skipped")), ItemsSkipped = rows.Count(r => r.ContainsKey("Skipped")), ItemsFailed = rows.Count(r => !(bool)r["Passed"]!),
            Failed = failed || !unchanged, Outputs = outputs, NetworkEnabled = false, GameLaunched = false, KeysUsed = 0, Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
        }, Indented), Utf8NoBom);
        Console.WriteLine($"{rows.Count} items, {outputs.Length} files, {(failed || !unchanged ? "FAILED" : "ok")}");

        Done.Clear();
        ReservedPaths.Clear();
        WrittenHashes.Clear();
        Skeleton = null!;
        SkeletonObject = "";
        Output = "";

        return (failed, stoppedByGame, unchanged, firstError);
    }

    public static int Run(string[] args)
    {
        var root = Path.GetFullPath(args.Length == 6 ? args[5] : Directory.GetCurrentDirectory());
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
        var paks = Path.GetFullPath(args[1]);
        var mapping = Path.GetFullPath(args[2]);
        var jobPath = Path.GetFullPath(args[3]);
        var output = Path.GetFullPath(args[4]);
        if (!output.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The output must be inside the output root.");
        // Nothing is ever written at or below the folder that holds ShooterGame.
        var install = Path.GetFullPath(Path.Combine(paks, "..", "..", "..")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (rootPrefix.StartsWith(install, StringComparison.OrdinalIgnoreCase) || install.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The output root and the game installation must be separate folders.");
        if (!OutputAllowed(output, paks, Program.Bundle))
            throw new InvalidDataException("The output must be outside the game install and dependency bundle without reparse points.");
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("The output already exists; an export is never overwritten.");
        if (GameRunning()) throw new InvalidOperationException("The game is running; close it before an offline export.");

        var (schema, prefixes, skeletonPath, items) = ReadJob(jobPath);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        Directory.CreateDirectory(output);
        var (provider, sources, metas, encrypted, mounted) = MountProvider(paks, mapping, Path.Combine(output, "empty-provider-root"));
        using (provider)
        {
            var self = typeof(Exporter).Assembly.Location;
            var (failed, stoppedByGame, unchanged, _) = ExecuteJob(
                provider, Sha(mapping), Sha(self), Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll")), Sha(Path.Combine(Program.Bundle, "CUE4Parse-Conversion.dll")),
                jobPath, output, schema, prefixes, skeletonPath, items, sources, metas, encrypted, mounted, fullShaCheck: true);
            if (stoppedByGame || GameRunning()) return 3;
            return failed || !unchanged ? 1 : 0;
        }
    }

    public static int RunServer(string[] args)
    {
        string root, paks, mapping;
        try
        {
            if (args.Length != 5)
                throw new InvalidDataException("Usage: AnimationAssetExport <bundle> <paks> <mapping> --server <output-root>");
            paks = Path.GetFullPath(args[1]);
            mapping = Path.GetFullPath(args[2]);
            root = Path.GetFullPath(args[4]);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("The output root must be an existing directory.");
            if (!Directory.Exists(paks) || !File.Exists(mapping)) throw new InvalidDataException("Missing archive directory or mapping file.");
            if (!OutputAllowed(root, paks, Program.Bundle))
            { Console.Error.WriteLine("REFUSED: output root must be outside the game install and dependency bundle without reparse points"); return 4; }
            if (GameRunning())
            { Console.Error.WriteLine("REFUSED: VALORANT is running; close the game before offline animation export."); return 3; }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Invalid input: " + error.GetBaseException().Message);
            return 2;
        }

        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        var mappingSha = Sha(mapping);
        var toolSha = Sha(typeof(Exporter).Assembly.Location);
        var readerSha = Sha(Path.Combine(Program.Bundle, "CUE4Parse.dll"));
        var converterSha = Sha(Path.Combine(Program.Bundle, "CUE4Parse-Conversion.dll"));
        var emptyDir = Path.Combine(root, ".mvm-empty-provider-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N"));
        DefaultFileProvider? provider = null;
        Dictionary<string, string> sources = [];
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
            (provider, sources, metas, encrypted, mounted) = MountProvider(paks, mapping, emptyDir);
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
                    const string msg = "REFUSED: VALORANT is running; close the game before offline animation export.";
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

                string schema, skeletonPath;
                string[] prefixes;
                List<(string Path, string? Tag)> items;
                try
                {
                    (schema, prefixes, skeletonPath, items) = ReadJob(jobFull);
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
                    var (failed, stoppedByGame, unchanged, firstError) = ExecuteJob(
                        provider, mappingSha, toolSha, readerSha, converterSha,
                        jobFull, outFull, schema, prefixes, skeletonPath, items, sources, metas, encrypted, mounted, fullShaCheck: false);
                    if (stoppedByGame) { jobExit = 3; jobError = firstError ?? "REFUSED: a VALORANT process started during export"; }
                    else if (!unchanged) { jobExit = 6; jobError = "Source archive metadata changed during export."; }
                    else { jobExit = failed ? 1 : 0; jobError = firstError; }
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

                if (GC.GetTotalMemory(false) >= ready + 220L * 1024 * 1024)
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
            Done.Clear();
            ReservedPaths.Clear();
            WrittenHashes.Clear();
            Skeleton = null!;
            SkeletonObject = "";
            Output = "";
            Provider = null!;
            provider?.Dispose();
            try { if (Directory.Exists(emptyDir)) Directory.Delete(emptyDir, true); } catch { }
        }

        if (sources.Count > 0 && !ContainersShaUnchanged(sources))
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
