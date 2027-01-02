using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CliReader.JsonExport;
using Microsoft.Extensions.Logging.Abstractions;
using Replay.Encoding.Archives;
using Replay.Encoding.PayloadEncryption;
using Replay.Models.Events;
using Replay.Valorant;
using Replay.Valorant.Descriptors;
using Replay.Valorant.Events;
using Replay.Valorant.Events.Movement;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("BoundedReplayDecoder metadata|export <replay.vrf> <new-output-directory> [default] [as=<registered version>]");
    Console.WriteLine("as= tries a registered version's payload transform on a replay whose own version has none; metadata lists the versions worth trying.");
    Console.WriteLine("Limits scale with the replay: 800 MiB + 2x input working set, 10 min + 30 s per MiB elapsed, 1 GiB or 24x input output (8 MiB reserved for manifests/audit), 1 GiB input.");
    Console.WriteLine("Export prints \"progress <0-100>\" lines while it reads the replay timeline.");
    Console.WriteLine("Export streams schema-9 events.ndjson.gz + movement.ndjson.gz (gzip Fastest); manifest.json is committed only after a completed parse.");
    return 0;
}
if (args.Length is < 3 or > 5 || args[0] is not ("metadata" or "export")) return 2;

var mode = args[0];
var source = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var profile = args.Length > 3 ? args[3] : "default";
var standIn = args.Length == 5 ? args[4] : null;
if (profile != "default") { Console.Error.WriteLine("Only the default profile is allowed in this bounded harness."); return 2; }
if (standIn is not null && (mode != "export" || !standIn.StartsWith("as=", StringComparison.Ordinal) || !UntestedVersions.Known.Contains(standIn = standIn[3..])))
{ Console.Error.WriteLine("Only an export can use as=, with a registered version."); return 2; }
if (!File.Exists(source)) { Console.Error.WriteLine("Replay input does not exist."); return 2; }
var rootValue = Environment.GetEnvironmentVariable("MVM_PREPARATION_APP_ROOT");
if (string.IsNullOrWhiteSpace(rootValue))
{
    Console.Error.WriteLine("Set MVM_PREPARATION_APP_ROOT to an existing owned output directory."); return 2;
}
var workspace = new DirectoryInfo(Path.GetFullPath(rootValue));
if (!workspace.Exists || workspace.Parent is null ||
    !output.StartsWith(workspace.FullName.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Output must stay inside the explicit preparation root."); return 2;
}
// Reject links (not OneDrive folders, which carry the same attribute) in the entire output ancestry, including the root.
// GetFullPath alone is lexical and cannot establish an owned write boundary.
for (var ancestor = new DirectoryInfo(output); ancestor is not null; ancestor = ancestor.Parent)
{
    if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0 && ancestor.LinkTarget is not null)
    {
        Console.Error.WriteLine("Output ancestors must not be junctions or symbolic links."); return 2;
    }
}
if (Directory.Exists(output) || File.Exists(output)) { Console.Error.WriteLine("Output directory must be new."); return 2; }
Directory.CreateDirectory(output);
try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal; } catch (Exception exception) { Console.Error.WriteLine("Priority request: " + exception.Message); }

var started = DateTimeOffset.UtcNow;
var watch = Stopwatch.StartNew();
var sourceBytes = new FileInfo(source).Length;
string? sourceHash = null;
ReplayExportSink? sink = null;
var outcomeLock = new object();
var wroteOutcome = false;
BudgetGuard? budget = null;
void Outcome(string status, string? reason, object? detail = null)
{
    lock (outcomeLock)
    {
        if (wroteOutcome) return;
        var document = new
        {
            schema = "bounded-replay-run-1", status, mode, reason,
            invocation = Environment.GetCommandLineArgs(), working_directory = Environment.CurrentDirectory,
            partial = mode == "export" && status != "completed", traversal_completed = status == "completed",
            source_file = Path.GetFileName(source), source_sha256 = sourceHash, source_size_bytes = sourceBytes,
            started_utc = started, elapsed_ms = watch.ElapsedMilliseconds,
            limits = new { working_set_bytes = budget?.MemoryLimit, elapsed_ms = budget?.TimeLimitMs, output_bytes = budget?.DiskLimit, source_bytes = BudgetGuard.InputLimit },
            peak_observed_working_set_bytes = budget?.PeakWorkingSet ?? Environment.WorkingSet,
            compressed_output_bytes = budget?.OutputBytes ?? 0,
            counts = sink is null ? null : new { events = sink.Statistics.EventCount, movement = sink.Statistics.MovementCount },
            manifest_written = File.Exists(Path.Combine(output, "manifest.json")),
            detail,
            scope = "Offline bounded traversal. Completed does not establish full gameplay semantics or native rendering parity. Budget checks are cooperative with a watchdog hard stop after a 2-second grace period."
        };
        File.WriteAllText(Path.Combine(output, "run-result.json"), JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(JsonSerializer.Serialize(new { status, reason, elapsed_ms = watch.ElapsedMilliseconds, output }));
        wroteOutcome = true;
    }
}

using var limits = new BudgetGuard(sourceBytes, watch, () => { Outcome("aborted", budget?.FailureReason ?? "budget_watchdog"); Environment.Exit(124); });
budget = limits;
BudgetGuard.Active = limits;
try
{
    if (sourceBytes > BudgetGuard.InputLimit) throw new BudgetExceededException("input_size_budget");
    limits.Check();
    // One shared copy of the replay: the header pass and the full traversal read the same buffer.
    var bytes = File.ReadAllBytes(source);
    if (bytes.LongLength != sourceBytes) throw new InvalidDataException("Replay source changed while it was read.");
    sourceHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    limits.Check();
    using var archive = new FBinaryArchive((ReadOnlyMemory<byte>)bytes);
    limits.Check();
    if (mode == "metadata")
    {
        var metadata = new ValorantReplayReader(loggerFactory: NullLoggerFactory.Instance).ReadMetadata(archive);
        limits.Check();
        var value = new
        {
            source_file = Path.GetFileName(source), source_sha256 = sourceHash, source_size_bytes = sourceBytes,
            duration_ms = metadata.ReplayInfo.LengthInMs,
            replay_build = metadata.ReplayVersion.Branch,
            replay_version = $"{metadata.ReplayVersion.Major}.{metadata.ReplayVersion.Minor}.{metadata.ReplayVersion.Patch}",
            replay_changelist = metadata.ReplayVersion.Changelist,
            timestamp_ticks = metadata.ReplayInfo.Timestamp,
            timestamp_utc = metadata.ReplayInfo.Timestamp > 0 ? new DateTime(metadata.ReplayInfo.Timestamp, DateTimeKind.Utc).ToString("O") : null,
            levels = metadata.ReplayHeader.LevelNamesAndTimes.Select(level => new { package = level.LevelName, time_ms = level.TimeInMs }).ToArray(),
            game_protocol = metadata.ReplayHeader.GameNetworkProtocolVersion,
            ue4_version = metadata.UEVersion.UE4Version, ue5_version = metadata.UEVersion.UE5Version,
            full_parse_support_status = metadata.FullParseSupportStatus.ToString(),
            full_parse_unsupported_reason = metadata.FullParseUnsupportedReason,
            untested_candidates = metadata.FullParseSupportStatus == ValorantReplaySupportStatus.Supported ? [] : UntestedVersions.Candidates(metadata.ReplayVersion.Branch, bytes),
            newest_version = UntestedVersions.Newest
        };
        File.WriteAllText(Path.Combine(output, "metadata.json"), JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        Outcome("completed", null, value);
    }
    else
    {
        File.WriteAllText(Path.Combine(output, "compression.json"), JsonSerializer.Serialize(new
        {
            format = "gzip", compression_level = "Fastest", parse_profile = profile, schema_version = 9,
            events = "events.ndjson.gz", movement = "movement.ndjson.gz",
            note = "Decompressed lines retain the copied schema-9 JSON writers unchanged. Ordinary replaykit tools require plain filenames; this bounded diagnostic bundle must be streamed through gzip readers or deliberately decompressed within a separate approved disk budget."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Stream Compressed(string name) => new AsyncGZipWriteStream(new GZipStream(limits.Wrap(new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 131072)), CompressionLevel.Fastest));
        sink = new ReplayExportSink(new NdjsonWriter(Compressed("events.ndjson.gz")), new NdjsonWriter(Compressed("movement.ndjson.gz")), new ReplayEventJsonWriter(new ReplayJsonNormalizer()));
        ValorantReplayReadResult result;
        PayloadTransformRegistry.StandInVersion = standIn;
        var usesStandIn = false;
        try
        {
            var selected = ExportOptions.Create(source, output, profile);
            uint durationMs;
            using (var header = new FBinaryArchive((ReadOnlyMemory<byte>)bytes))
            {
                var info = new ValorantReplayReader(loggerFactory: NullLoggerFactory.Instance).ReadMetadata(header);
                durationMs = (uint)Math.Max(0, info.ReplayInfo.LengthInMs);
                usesStandIn = standIn is not null && !UntestedVersions.Known.Contains(info.ReplayVersion.Branch);
            }
            var events = new ValorantEventEnricher(new BoundedSink(sink, limits, durationMs));
            var reader = new ValorantReplayReader(NullLoggerFactory.Instance, events, selected.ParseProfile, ValorantDescriptors.CreateCatalog());
            result = reader.Read(archive);
            events.Complete();
            limits.Check();
        }
        finally { sink.Dispose(); }
        if (!string.Equals(result.Status.ToString(), "Completed", StringComparison.OrdinalIgnoreCase) || result.TotalDiagnosticCount != 0)
            throw new InvalidDataException($"Parser did not complete cleanly: {result.Status}; diagnostics={result.TotalDiagnosticCount}");
        // A stand-in transform is only accepted when nothing at all speaks against it.
        if (usesStandIn && result.DroppedFields.Count != 0)
            throw new InvalidDataException($"The stand-in version left {result.DroppedFields.Count} optional fields unreadable");
        using (var verify = File.OpenRead(source))
        {
            if (verify.Length != sourceBytes || Convert.ToHexString(SHA256.HashData(verify)).ToLowerInvariant() != sourceHash)
                throw new InvalidDataException("Replay source changed during export.");
        }
        new ReplayExportManifestWriter().Write(output, source, sourceHash, sourceBytes, profile, result, sink.Statistics);
        limits.Check();
        Outcome("completed", null, new { parse_status = result.Status.ToString(), diagnostics = result.TotalDiagnosticCount, packets = result.PacketStats.PacketCount, stand_in_version = usesStandIn ? standIn : null });
    }
    return 0;
}
catch (Exception exception)
{
    // Any rows emitted before failure remain diagnostic partial output, never a schema-9 completed bundle.
    var manifest = Path.Combine(output, "manifest.json");
    if (File.Exists(manifest)) File.Delete(manifest);
    Outcome(exception is BudgetExceededException ? "budget_exceeded" : "failed", exception.Message, new { exception_type = exception.GetType().FullName });
    return exception is BudgetExceededException ? 124 : 1;
}
finally { BudgetGuard.Active = null; }

// A new patch usually changes the payload transform, and sometimes it does not. Only a replay with the known file format is worth
// a try: the newest version before it, then the first one after it. The caller accepts nothing but a complete clean read.
internal static class UntestedVersions
{
    internal static readonly IReadOnlySet<string> Known = PayloadTransformRegistry.CreateDefault().Versions.ToHashSet(StringComparer.Ordinal);
    private static readonly (int Major, int Minor, string Branch)[] Ordered =
        [.. Known.Select(Parse).OfType<(int, int, string)>().OrderBy(v => v.Item1).ThenBy(v => v.Item2)];
    internal static string Newest => Ordered[^1].Branch;
    private static (int, int, string)? Parse(string branch)
    {
        var match = System.Text.RegularExpressions.Regex.Match(branch, @"\A\+\+Ares-Core\+release-(\d{1,3})\.(\d{1,3})\z");
        return match.Success ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), branch) : null;
    }
    internal static string[] Candidates(string branch, byte[] replay)
    {
        if (Known.Contains(branch) || Parse(branch) is not var (major, minor, _)) return [];
        var before = Ordered.LastOrDefault(v => (v.Major, v.Minor).CompareTo((major, minor)) < 0).Branch;
        if (before is null) return [];
        var after = Ordered.FirstOrDefault(v => (v.Major, v.Minor).CompareTo((major, minor)) > 0).Branch;
        var previous = PayloadTransformRegistry.StandInVersion;
        try
        {
            // With a transform in place the reader still refuses an unknown replay, network or engine format.
            PayloadTransformRegistry.StandInVersion = before;
            using var header = new FBinaryArchive((ReadOnlyMemory<byte>)replay);
            var support = new ValorantReplayReader(loggerFactory: NullLoggerFactory.Instance).ReadMetadata(header).FullParseSupportStatus;
            return support == ValorantReplaySupportStatus.Supported ? [.. new[] { before, after }.OfType<string>()] : [];
        }
        finally { PayloadTransformRegistry.StandInVersion = previous; }
    }
}

internal sealed class BoundedSink(ReplayExportSink inner, BudgetGuard budget, uint durationMs) : IReplayEventSink, IRemoteCharacterMovementSink
{
    private int _percent = -1;
    public void Emit(ReplayEvent value) { budget.CheckFast(); Report(value.TimeSeconds); inner.Emit(ReplayEventTime.Within(value, durationMs)); }
    public void EmitRemoteCharacterMovement(RemoteCharacterMovementReceived value) { budget.CheckFast(); Report(value.TimeSeconds); inner.EmitRemoteCharacterMovement(ReplayEventTime.Within(value, durationMs)); }
    private void Report(float timeSeconds)
    {
        if (durationMs == 0 || !float.IsFinite(timeSeconds)) return;
        var percent = (int)Math.Clamp(timeSeconds * 100_000d / durationMs, 0, 100);
        if (percent <= _percent) return;
        _percent = percent;
        Console.WriteLine($"progress {percent}");
    }
}

internal sealed class BudgetExceededException(string reason) : Exception(reason);

internal sealed class BudgetGuard : IDisposable
{
    // A fixed deadline refused ordinary long matches on slower PCs, so every limit follows the replay size.
    // tools/replaykit/prepare_match.py keeps the same formulas for the worker's own checks.
    internal const long InputLimit = 1024L * 1024 * 1024;
    internal long MemoryLimit { get; }
    internal long DiskLimit { get; }
    internal long TimeLimitMs { get; }
    private const long AuditReserve = 8L * 1024 * 1024;
    internal static BudgetGuard? Active;
    private readonly Stopwatch _watch;
    private readonly Timer _timer;
    private readonly Action _hardStop;
    private string? _failure;
    private long _failureAt;
    private long _outputBytes;
    private long _peakWorkingSet;
    private int _calls;
    internal string? FailureReason => Volatile.Read(ref _failure);
    internal long OutputBytes => Interlocked.Read(ref _outputBytes);
    internal long PeakWorkingSet => Interlocked.Read(ref _peakWorkingSet);
    internal BudgetGuard(long sourceBytes, Stopwatch watch, Action hardStop)
    {
        MemoryLimit = (800L << 20) + 2 * sourceBytes;
        DiskLimit = Math.Max(1L << 30, 24 * sourceBytes);
        TimeLimitMs = 600_000 + 30_000 * ((sourceBytes + (1 << 20) - 1) >> 20);
        _watch = watch; _hardStop = hardStop;
        _timer = new Timer(_ => Watchdog(), null, 250, 250);
    }
    internal void CheckFast() { if (FailureReason is not null || (++_calls & 127) == 0) Check(); }
    internal void Check()
    {
        Observe();
        if (FailureReason is { } failure) throw new BudgetExceededException(failure);
    }
    private void Observe()
    {
        var memory = Environment.WorkingSet;
        if (memory > PeakWorkingSet) Interlocked.Exchange(ref _peakWorkingSet, memory);
        if (memory > MemoryLimit) Fail("working_set_budget");
        if (_watch.ElapsedMilliseconds > TimeLimitMs) Fail("elapsed_time_budget");
    }
    private void Fail(string reason)
    {
        if (Interlocked.CompareExchange(ref _failure, reason, null) is null) Interlocked.Exchange(ref _failureAt, _watch.ElapsedMilliseconds);
    }
    private void Watchdog()
    {
        Observe();
        if (FailureReason is not null && _watch.ElapsedMilliseconds - Interlocked.Read(ref _failureAt) > 2000) _hardStop();
    }
    internal void ReserveOutput(int bytes)
    {
        CheckFast();
        if (Interlocked.Add(ref _outputBytes, bytes) > DiskLimit - AuditReserve)
        {
            Interlocked.Add(ref _outputBytes, -bytes); Fail("disk_output_budget"); Check();
        }
    }
    internal Stream Wrap(Stream stream) => new CappedStream(stream, this);
    public void Dispose() => _timer.Dispose();
}

internal sealed class AsyncGZipWriteStream : Stream
{
    private const int ChunkSize = 262144;
    private readonly Stream _inner;
    private readonly BlockingCollection<(byte[] Buffer, int Count)> _queue = new(boundedCapacity: 32);
    private readonly CancellationTokenSource _cancel = new();
    private readonly Thread _worker;
    private byte[] _current;
    private int _offset;
    private ExceptionDispatchInfo? _error;
    private bool _disposed;

    public AsyncGZipWriteStream(Stream inner)
    {
        _inner = inner;
        _current = ArrayPool<byte>.Shared.Rent(ChunkSize);
        _worker = new Thread(Pump) { IsBackground = true, Name = "ReplayGZipWriter" };
        _worker.Start();
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private void ThrowIfFaulted()
    {
        Volatile.Read(ref _error)?.Throw();
    }

    private void FlushBuffer()
    {
        if (_offset == 0) return;
        var buffer = _current;
        var count = _offset;
        _current = ArrayPool<byte>.Shared.Rent(ChunkSize);
        _offset = 0;
        try
        {
            _queue.Add((buffer, count), _cancel.Token);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            ThrowIfFaulted();
            throw;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfFaulted();
        while (!buffer.IsEmpty)
        {
            var space = ChunkSize - _offset;
            if (space == 0)
            {
                FlushBuffer();
                space = ChunkSize;
            }
            var take = Math.Min(space, buffer.Length);
            buffer[..take].CopyTo(_current.AsSpan(_offset));
            _offset += take;
            buffer = buffer[take..];
        }
    }

    public override void WriteByte(byte value)
    {
        ThrowIfFaulted();
        if (_offset == ChunkSize) FlushBuffer();
        _current[_offset++] = value;
    }

    public override void Flush()
    {
        ThrowIfFaulted();
    }

    private void Pump()
    {
        try
        {
            foreach (var (buffer, count) in _queue.GetConsumingEnumerable())
            {
                try
                {
                    _inner.Write(buffer, 0, count);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
            _inner.Dispose();
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _error, ExceptionDispatchInfo.Capture(ex));
            try { _cancel.Cancel(); } catch { }
            while (_queue.TryTake(out var leftover))
                ArrayPool<byte>.Shared.Return(leftover.Buffer);
            try { _inner.Dispose(); } catch { }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        if (disposing)
        {
            try
            {
                if (Volatile.Read(ref _error) is null)
                {
                    FlushBuffer();
                }
            }
            catch { }
            finally
            {
                _queue.CompleteAdding();
                _worker.Join();
                ArrayPool<byte>.Shared.Return(_current);
                _queue.Dispose();
                _cancel.Dispose();
            }
            ThrowIfFaulted();
        }
        base.Dispose(disposing);
    }
}

internal sealed class CappedStream(Stream inner, BudgetGuard budget) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) { budget.ReserveOutput(count); inner.Write(buffer, offset, count); }
    public override void Write(ReadOnlySpan<byte> buffer) { budget.ReserveOutput(buffer.Length); inner.Write(buffer); }
    public override void WriteByte(byte value) { budget.ReserveOutput(1); inner.WriteByte(value); }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
