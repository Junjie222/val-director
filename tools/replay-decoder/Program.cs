using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CliReader.JsonExport;
using Microsoft.Extensions.Logging.Abstractions;
using Replay.Encoding.Archives;
using Replay.Models.Events;
using Replay.Valorant;
using Replay.Valorant.Events;
using Replay.Valorant.Events.Movement;

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("BoundedReplayDecoder metadata|export <replay.vrf> <new-output-directory> [default]");
    Console.WriteLine("Limits: 800 MiB working set, 120 s elapsed, 1 GiB output (8 MiB reserved for manifests/audit), 256 MiB input.");
    Console.WriteLine("Export streams schema-9 events.ndjson.gz + movement.ndjson.gz (gzip Fastest); manifest.json is committed only after a completed parse.");
    return 0;
}
if (args.Length is < 3 or > 4 || args[0] is not ("metadata" or "export")) return 2;

var mode = args[0];
var source = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
var profile = args.Length == 4 ? args[3] : "default";
if (profile != "default") { Console.Error.WriteLine("Only the default profile is allowed in this bounded harness."); return 2; }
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
// Reject reparse points in the entire output ancestry, including the root.
// GetFullPath alone is lexical and cannot establish an owned write boundary.
for (var ancestor = new DirectoryInfo(output); ancestor is not null; ancestor = ancestor.Parent)
{
    if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
    {
        Console.Error.WriteLine("Output ancestors must not be junctions or symbolic links."); return 2;
    }
}
if (Directory.Exists(output) || File.Exists(output)) { Console.Error.WriteLine("Output directory must be new."); return 2; }
Directory.CreateDirectory(output);
try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception exception) { Console.Error.WriteLine("Priority request: " + exception.Message); }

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
            limits = new { working_set_bytes = BudgetGuard.MemoryLimit, elapsed_ms = BudgetGuard.TimeLimitMs, output_bytes = BudgetGuard.DiskLimit, source_bytes = BudgetGuard.InputLimit },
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

using var limits = new BudgetGuard(watch, () => { Outcome("aborted", budget?.FailureReason ?? "budget_watchdog"); Environment.Exit(124); });
budget = limits;
BudgetGuard.Active = limits;
try
{
    if (sourceBytes > BudgetGuard.InputLimit) throw new BudgetExceededException("input_size_budget");
    limits.Check();
    using var input = File.OpenRead(source);
    sourceHash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    input.Position = 0;
    limits.Check();
    using var archive = new FBinaryArchive(input);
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
            full_parse_unsupported_reason = metadata.FullParseUnsupportedReason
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
        Stream Compressed(string name) => new GZipStream(limits.Wrap(new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read)), CompressionLevel.Fastest);
        sink = new ReplayExportSink(new NdjsonWriter(Compressed("events.ndjson.gz")), new NdjsonWriter(Compressed("movement.ndjson.gz")), new ReplayEventJsonWriter(new ReplayJsonNormalizer()));
        ValorantReplayReadResult result;
        try
        {
            var selected = ExportOptions.Create(source, output, profile);
            var events = new ValorantEventEnricher(new BoundedSink(sink, limits));
            var reader = new ValorantReplayReader(NullLoggerFactory.Instance, events, selected.ParseProfile, SwiftplayCharacterStateDescriptor.CreateCatalog());
            result = reader.Read(archive);
            events.Complete();
            limits.Check();
        }
        finally { sink.Dispose(); }
        if (!string.Equals(result.Status.ToString(), "Completed", StringComparison.OrdinalIgnoreCase) || result.TotalDiagnosticCount != 0)
            throw new InvalidDataException($"Parser did not complete cleanly: {result.Status}; diagnostics={result.TotalDiagnosticCount}");
        using (var verify = File.OpenRead(source))
        {
            if (verify.Length != sourceBytes || Convert.ToHexString(SHA256.HashData(verify)).ToLowerInvariant() != sourceHash)
                throw new InvalidDataException("Replay source changed during export.");
        }
        new ReplayExportManifestWriter().Write(output, source, sourceHash, sourceBytes, profile, result, sink.Statistics);
        limits.Check();
        Outcome("completed", null, new { parse_status = result.Status.ToString(), diagnostics = result.TotalDiagnosticCount, packets = result.PacketStats.PacketCount });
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

internal sealed class BoundedSink(ReplayExportSink inner, BudgetGuard budget) : IReplayEventSink, IRemoteCharacterMovementSink
{
    public void Emit(ReplayEvent value) { budget.CheckFast(); inner.Emit(value); }
    public void EmitRemoteCharacterMovement(RemoteCharacterMovementReceived value) { budget.CheckFast(); inner.EmitRemoteCharacterMovement(value); }
}

internal sealed class BudgetExceededException(string reason) : Exception(reason);

internal sealed class BudgetGuard : IDisposable
{
    internal const long MemoryLimit = 800L * 1024 * 1024;
    internal const long DiskLimit = 1024L * 1024 * 1024;
    internal const long InputLimit = 256L * 1024 * 1024;
    internal const long TimeLimitMs = 120_000;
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
    internal BudgetGuard(Stopwatch watch, Action hardStop)
    {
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
