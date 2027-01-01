using System.Text.Json;
using System.Text.Json.Serialization;

namespace ValorantMvm;

enum ReplayPreparationState { WaitingForFile, Queued, Preparing, WaitingForResources, Ready, NeedsMapAssets, NeedsAgentAssets, UnsupportedVersion, Failed, Cancelled }
sealed record ReplayPreparationItem(string SourcePath, string? Sha256, ReplayPreparationState State, string Stage, string Message, string? ManifestPath = null, IReadOnlyList<string>? UnavailableLayers = null, IReadOnlyList<string>? LogPaths = null, string? DetailsDirectory = null, bool MatchPrepared = false, string? ErrorDetail = null);
sealed record ReplayPreparationSnapshot(IReadOnlyList<ReplayPreparationItem> Items, string Status);
// How far one replay is and how long the line is, for the start screen. Active = this replay is being read now.
// Position is 1-based among the waiting replays (0 while active). Remaining is this replay's own time left or, while
// waiting, how long it will take once it starts. StartsIn is zero while active. TotalLeft covers everything queued.
sealed record ReplayPreparationEstimate(bool Active, double Done, string Step, TimeSpan Remaining, TimeSpan StartsIn, int Position, int Waiting, TimeSpan TotalLeft);
sealed record ReplayPreparationResources(bool CanRun, string Reason = "");
sealed record ReplayPreparationMap(string Codename, string ManifestPath, string ManifestSha256, bool Placeholder = false, string? NativePackage = null, IReadOnlyList<string>? ReplayBuilds = null, string? CompatibilityBasis = null)
{
 [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
 public string? AssetRoot { get; init; }
}
sealed record ReplayPreparationAgent(string ManifestPath, string ManifestSha256, IReadOnlyList<string> Codes)
{
 [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
 public IReadOnlyList<string>? BodyCodes { get; init; }
 [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
 public IReadOnlyList<string>? PovCodes { get; init; }
}
sealed record ReplayPreparationInventory(IReadOnlyList<ReplayPreparationMap> Maps, IReadOnlyList<ReplayPreparationAgent> Agents)
{
 [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
 public string? AgentSelection { get; init; }
 // Lets the worker finish a match whose map or agents are not on this PC (flat map, named stand-in agents). Absent = the strict behaviour.
 [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
 public bool? StandIns { get; init; }
 // The scheduler watches local dependency stamps; the worker still receives only pinned manifests.
 [JsonIgnore]
 internal string AssetRevision { get; init; } = "";
 [JsonIgnore] internal IEnumerable<string> ReadOnlyRoots => Maps.Select(map => map.AssetRoot ?? Path.GetDirectoryName(map.ManifestPath)!).Concat(Agents.Select(agent => Path.GetDirectoryName(agent.ManifestPath)!));
}
sealed class ReplayPreparationOptions
{
 internal required string AppRoot { get; init; }
 internal string? WorkspaceRoot { get; init; }
 internal required string SourceFolder { get; init; }
 internal required string CacheRoot { get; init; }
 internal required string BundleManifestPath { get; init; }
 internal string? InstalledPythonPath { get; init; }
 internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
 internal TimeSpan StableFor { get; init; } = TimeSpan.FromSeconds(2);
 // When false, unread files in SourceFolder are not queued until explicitly requested (e.g. "Read replay").
 internal bool AutoQueueNewFiles { get; init; } = true;
 // A long match on a slow PC is still valid. This outer limit stays above the worker's own total (Runner.follow in tools/replaykit/prepare_replay.py).
 internal Func<long, TimeSpan> JobTimeout { get; init; } = bytes =>
  TimeSpan.FromSeconds(2 * (600 + 30 * Math.Ceiling(bytes / 1048576d)) + 5400 * Math.Max(1, bytes / 16777216d) + 600);
 internal Func<ReplayPreparationInventory> InventoryProvider { get; init; } = () => new([], []);
 internal Func<ReplayPreparationResources> ResourceGate { get; init; } = () => new(true);
 // Asked while a match is being read. Reading uses memory itself, and a stop starts the match over, so this one is more patient than the start.
 internal Func<ReplayPreparationResources>? RunningGate { get; init; }
 // Host may recognize an already validated installed exact-SHA pack and avoid replacing richer manual layers.
 internal Func<string, bool> IsInstalledReplaySha { get; init; } = _ => false;
 internal Func<string, byte[], Task> ValidatePublishedPackAsync { get; init; } = (_, _) => Task.CompletedTask;
 internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
}
sealed record ReplayPreparationRequest(string Schema, string SourceFile, string SourceSha256, long SourceBytes, long SourceModifiedUtcTicks,
 string ToolVersion, string AttemptRoot, string PublishRoot, string AppRoot, ReplayPreparationInventory Inventory)
{
 public string? WorkspaceRoot { get; init; }
 public IReadOnlyList<string> ReadOnlyRoots { get; init; } = [];
 [JsonIgnore] internal string OutputRoot => WorkspaceRoot ?? AppRoot;
}
sealed record ReplayPreparationWorkerResult
{
 public string Schema { get; init; } = "mvm-replay-preparation-result-1";
 public string Status { get; init; } = "failed";
 public string SourceSha256 { get; init; } = "";
 public long SourceBytes { get; init; }
 public string ToolVersion { get; init; } = "";
 public bool ParserCompleted { get; init; }
 public int? ParserDiagnostics { get; init; }
 public string? PublishedManifestPath { get; init; }
 public string? PublishedManifestSha256 { get; init; }
 public string? MapCodename { get; init; }
 public bool MatchPrepared { get; init; }
 public bool PreparedMatchReused { get; init; }
 public string? PreparedManifestPath { get; init; }
 public string? PreparedManifestSha256 { get; init; }
 public string Stage { get; init; } = "";
 public string Message { get; init; } = "";
 public string? ErrorDetail { get; init; }
 public JsonElement UnavailableLayers { get; init; } = JsonSerializer.SerializeToElement(new Dictionary<string, string>());
 public string[] LogPaths { get; init; } = [];
}
interface IReplayPreparationWorker
{
 Task<ReplayPreparationWorkerResult> RunAsync(ReplayPreparationRequest request, Action<string, string> status, CancellationToken cancellationToken);
}
static class ReplayPreparationJson
{
 internal static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = false, WriteIndented = true };
}
