using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FlyKey = System.Windows.Input.Key;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Program
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    [STAThread]
    static int Main(string[] args)
    {
        var path = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output must be new.");
        Directory.CreateDirectory(output);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var candidate = Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
            return File.Exists(candidate) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate) : null;
        };
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        Type T(string name) => assembly.GetType("ValorantMvm." + name, true)!;
        var clipType = T("ReplayClip");
        var segmentType = T("ReplaySegment");
        object Clip(params (long Start, long End)[] windows)
        {
            var segments = Array.CreateInstance(segmentType, windows.Length);
            for (var i = 0; i < windows.Length; i++) segments.SetValue(Activator.CreateInstance(segmentType, windows[i].Start, windows[i].End), i);
            var constructor = clipType.GetConstructors(All).Single();
            return constructor.Invoke([
                Array.CreateInstance(clipType.GetNestedType("Motion", All)!, 0),
                Array.CreateInstance(clipType.GetNestedType("StateEvent", All)!, 0),
                segments, "fixture.vrf", "CPU timing fixture", "unused.glb", false
            ]);
        }
        long[] Times(int fps, params (long Start, long End)[] windows)
            => (long[])T("ReplaySequenceExport").GetMethod("FrameTimes", All)!.Invoke(null, [Clip(windows), fps])!;
        var results = new List<object>();
        var failed = 0;
        void Check(string name, bool passed, object? detail = null)
        {
            results.Add(new { Name = name, Passed = passed, Detail = detail });
            if (!passed) failed++;
            Console.WriteLine((passed ? "PASS " : "FAIL ") + name + (detail is null ? "" : ": " + JsonSerializer.Serialize(detail)));
        }
        SceneKeyHoldChecks.Run(T, Check);
        Check("42 ms at 24 FPS emits the final timestamp exactly once", Times(24, (0, 42)).SequenceEqual(new long[] { 0, 42 }), Times(24, (0, 42)));
        Check("Translated 42 ms segment has the same endpoint policy", Times(24, (1000, 1042)).SequenceEqual(new long[] { 1000, 1042 }), Times(24, (1000, 1042)));
        Check("Single-point supported segment remains one frame", Times(24, (7, 7)).SequenceEqual(new long[] { 7 }));
        Check("Disjoint segment endpoints are not repeated", Times(24, (0, 42), (100, 142)).SequenceEqual(new long[] { 0, 42, 100, 142 }));
        Check("Aligned whole-second segment retains the exact frame grid", Times(24, (0, 1000)).SequenceEqual(Enumerable.Range(0, 25).Select(i => (long)Math.Round(i * 1000d / 24))));
        foreach (var fps in new[] { 1, 12, 24, 25, 30, 50, 60 })
        {
            var okay = true;
            foreach (var duration in new long[] { 1, 16, 17, 33, 34, 41, 42, 43, 83, 84, 125, 999, 1000, 1001 })
            {
                var values = Times(fps, (12345, 12345 + duration));
                okay &= values[0] == 12345 && values[^1] == 12345 + duration && values.Zip(values.Skip(1)).All(pair => pair.First < pair.Second);
            }
            Check($"Endpoint uniqueness and ordering at {fps} FPS across short and normal durations", okay);
        }
        foreach (var fps in new[] { 0, 61 })
        {
            var rejected = false;
            try { Times(fps, (0, 42)); } catch (TargetInvocationException e) when (e.InnerException is InvalidDataException) { rejected = true; }
            Check($"Invalid frame rate {fps} is refused", rejected);
        }
        var studioType = T("StudioWindow");
        var keybindsType = T("Keybinds");
        var physicalKey = studioType.GetField("PhysicalKeyForChecks", All)!;
        var keybindsFolder = keybindsType.GetProperty("StorageFolder", All)!;
        var previousKeybindsFolder = keybindsType.GetField("folder", All)!.GetValue(null);
        var previousPhysicalKey = physicalKey.GetValue(null);
        var cameraType = T("CameraPose");
        var startingPose = Activator.CreateInstance(cameraType, 0d, 0d, 0d, 0d, 0d, 0d, 60d)!;
        var flyStep = studioType.GetMethod("FlyStep", All, [typeof(double)])!;
        var flyStepForPlayback = studioType.GetMethod("FlyStep", All, [typeof(double), typeof(bool)]);
        (object Window, HashSet<FlyKey> Held) FlyWindow(params FlyKey[] pressed)
        {
            var window = RuntimeHelpers.GetUninitializedObject(studioType);
            var held = new HashSet<FlyKey>(pressed);
            studioType.GetField("held", All)!.SetValue(window, held);
            studioType.GetField("flyClock", All)!.SetValue(window, new System.Diagnostics.Stopwatch());
            studioType.GetField("freePose", All)!.SetValue(window, startingPose);
            return (window, held);
        }
        object FlyPose(object window) => studioType.GetProperty("FreePose", All)!.GetValue(window)!;
        string? PlaybackFlyStep(object window)
        {
            try
            {
                // A playback tick owns presentation of its next frame. This fixture deliberately has no UI.
                if (flyStepForPlayback is null) flyStep.Invoke(window, [.05]);
                else flyStepForPlayback.Invoke(window, [.05, false]);
                return null;
            }
            catch (TargetInvocationException e) when (e.InnerException is NullReferenceException)
            {
                return e.InnerException.GetType().Name;
            }
        }
        bool MovedAlongTrack(object window, int direction)
        {
            var pose = FlyPose(window);
            return (double)cameraType.GetProperty("X")!.GetValue(pose)! == 0 &&
                (double)cameraType.GetProperty("Y")!.GetValue(pose)! * direction > 0 &&
                (double)cameraType.GetProperty("Z")!.GetValue(pose)! == 0;
        }
        try
        {
            keybindsFolder.SetValue(null, Path.Combine(output, "fly-keybinds"));
            var physical = new HashSet<FlyKey>();
            physicalKey.SetValue(null, new Func<FlyKey, bool>(physical.Contains));
            foreach (var (released, direction) in new[] { (FlyKey.S, 1), (FlyKey.W, -1) })
            {
                physical.UnionWith([FlyKey.W, FlyKey.S]);
                var (opposed, held) = FlyWindow(FlyKey.W, FlyKey.S);
                flyStep.Invoke(opposed, [.05]);
                var stopped = Equals(FlyPose(opposed), startingPose);
                var retained = held.SetEquals(physical);
                physical.Remove(released);
                var resumeError = PlaybackFlyStep(opposed);
                var moved = MovedAlongTrack(opposed, direction);
                Check($"Opposing flight keys hold position and releasing {released} resumes the other", stopped && retained && resumeError is null && moved,
                    new { Stopped = stopped, Retained = retained, Resumed = moved, Error = resumeError });
            }

            physical.Clear();
            physical.Add(FlyKey.W);
            var (playingFlight, _) = FlyWindow(FlyKey.W);
            studioType.GetField("playing", All)!.SetValue(playingFlight, true);
            var error = PlaybackFlyStep(playingFlight);
            var movedWhilePlaying = MovedAlongTrack(playingFlight, 1);
            Check("Playback flight updates the camera pose without refreshing the previous replay frame", error is null && movedWhilePlaying,
                new { Moved = movedWhilePlaying, Error = error });
        }
        finally
        {
            physicalKey.SetValue(null, previousPhysicalKey);
            keybindsFolder.SetValue(null, previousKeybindsFolder);
        }
        var matchType = T("MatchData");
        var playerType = matchType.GetNestedType("PlayerData", All)!;
        object Match(bool split)
        {
            var player = Activator.CreateInstance(playerType, nonPublic: true)!;
            playerType.GetField("EquipT", All)!.SetValue(player, new long[] { 100, 340 });
            playerType.GetField("EquipName", All)!.SetValue(player, new[] { "first", "replacement" });
            playerType.GetField("Shots", All)!.SetValue(player, new long[] { 175, 345 });
            if (split)
            {
                var pawnType = T("RecordedPawnSpan");
                var generations = Array.CreateInstance(pawnType, 2);
                generations.SetValue(Activator.CreateInstance(pawnType, 23, 90L, 200L), 0);
                generations.SetValue(Activator.CreateInstance(pawnType, 41, 300L, 600L), 1);
                playerType.GetField("Generations", All)!.SetValue(player, generations);
            }
            var players = Array.CreateInstance(playerType, 1);
            players.SetValue(player, 0);
            var match = RuntimeHelpers.GetUninitializedObject(matchType);
            matchType.GetField("data", All)!.SetValue(match, players);
            return match;
        }
        string? Equip(object match, long time)
            => (string?)matchType.GetMethod("EquipmentAt")!.Invoke(match, [0, time]);
        long EquipStart(object match, long time)
            => (long)matchType.GetMethod("EquipmentStartAt")!.Invoke(match, [0, time])!;
        bool ShotWithin(object match, long time)
            => (bool)matchType.GetMethod("ShotWithin")!.Invoke(match, [0, time, 350L])!;
        var splitMatch = Match(split: true);
        int? PawnAt(long time)
        {
            var pawn = matchType.GetMethod("RecordedPawnAt", All)!.Invoke(splitMatch, [0, time]);
            return (int?)pawn?.GetType().GetProperty("CharacterGuid")!.GetValue(pawn);
        }
        Check("Pawn lookups preserve both native identities and the exact replacement gap",
            PawnAt(89) is null && PawnAt(90) == 23 && PawnAt(200) == 23 && PawnAt(201) is null &&
            PawnAt(299) is null && PawnAt(300) == 41 && PawnAt(600) == 41 && PawnAt(601) is null);
        Check("A replacement gap clears predecessor equipment and recent fire", Equip(splitMatch, 201) is null && EquipStart(splitMatch, 201) == 201 && !ShotWithin(splitMatch, 201));
        Check("The successor starts without predecessor state and uses its own observations",
            Equip(splitMatch, 300) is null && !ShotWithin(splitMatch, 300) && Equip(splitMatch, 340) == "replacement" && EquipStart(splitMatch, 340) == 340 && ShotWithin(splitMatch, 345));
        Check("Legacy single-actor tracks still hold their recorded state", Equip(Match(split: false), 201) == "first" && ShotWithin(Match(split: false), 201));
        CheckLoaderRegistry(T, Check, output);
        var workspace = Path.Combine(output, "asset-workspace");
        var app = Path.Combine(workspace, "app");
        var configured = Path.Combine(workspace, "configured");
        var outside = Path.Combine(output, "outside-workspace");
        foreach (var folder in new[] { Path.Combine(app, "packs"), configured, outside }) Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(workspace, "AGENTS.md"), "");
        var defaultMap = Path.Combine(app, "packs", "map-manifest.json");
        var additionalMap = Path.Combine(configured, "map-manifest.json");
        var additionalAgent = Path.Combine(configured, "agents-manifest.json");
        var outsideMap = Path.Combine(outside, "map-manifest.json");
        foreach (var fixture in new[] { defaultMap, additionalMap, additionalAgent, outsideMap }) File.WriteAllText(fixture, "{}");
        var previousRoots = Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
        try
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", $"{configured};{outside};{configured}");
            var manifests = (string[])T("AutomaticReplayInventory").GetMethod("Manifests", All)!.Invoke(null, [app])!;
            Check("Automatic preparation sees default and configured map and agent packs once",
                manifests.Contains(defaultMap) && manifests.Count(p => p == additionalMap) == 1 && manifests.Count(p => p == additionalAgent) == 1);
            Check("Automatic preparation reads configured asset roots outside the workspace", manifests.Contains(outsideMap));

            string RolePack(string label, bool body, bool pov, bool malformed = false, string? parent = null, bool missing = false)
            {
                var folder = Path.Combine(parent ?? configured, label);
                Directory.CreateDirectory(folder);
                var bytes = new byte[] { 1, 2, 3 };
                if (!missing) File.WriteAllBytes(Path.Combine(folder, "asset.bin"), bytes);
                var asset = new { file = "asset.bin", sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) };
                var players = body ? new object[] { new { code = "FixtureAgent", rig = asset, appearance = asset, skeleton = asset } } : [];
                var arms = pov ? new object[] { new { code = "FixtureAgent", rig = asset, materials = new[] { new { base_color = asset } } } } : [];
                if (malformed) arms = [new { code = "FixtureAgent", rig = asset }];
                var manifest = Path.Combine(folder, "agents-manifest.json");
                File.WriteAllText(manifest, JsonSerializer.Serialize(new
                {
                    schema = "mvm-agent-pack-1", replay_builds = new[] { "++Ares-Core+release-13.09" }, players, pov = arms
                }));
                return manifest;
            }
            var bodyManifest = RolePack("body-only", body: true, pov: false);
            var armsManifest = RolePack("pov-only", body: false, pov: true);
            var completeManifest = RolePack("complete", body: true, pov: true);
            var malformedManifest = RolePack("malformed", body: true, pov: true, malformed: true);
            var inventory = T("AutomaticReplayInventory").GetMethod("Create", All)!.Invoke(null, [app, null])!;
            var candidates = (System.Collections.IEnumerable)inventory.GetType().GetProperty("Agents", All)!.GetValue(inventory)!;
            var byManifest = candidates.Cast<object>().ToDictionary(p => (string)p.GetType().GetProperty("ManifestPath", All)!.GetValue(p)!);
            bool HasCodes(string manifest, string property, params string[] codes) =>
                byManifest.TryGetValue(manifest, out var entry) &&
                entry.GetType().GetProperty(property, All)?.GetValue(entry) is IReadOnlyList<string> actual &&
                actual.SequenceEqual(codes);
            Check("Preparation advertises complete body and POV roles from separate patch packs",
                HasCodes(bodyManifest, "BodyCodes", "FixtureAgent") && HasCodes(bodyManifest, "PovCodes") &&
                HasCodes(armsManifest, "BodyCodes") && HasCodes(armsManifest, "PovCodes", "FixtureAgent"));
            Check("Split-role inventory preserves legacy codes and omits structurally invalid packs",
                HasCodes(bodyManifest, "Codes") && HasCodes(armsManifest, "Codes") &&
                HasCodes(completeManifest, "Codes", "FixtureAgent") && !byManifest.ContainsKey(malformedManifest));

            var zRoot = Path.Combine(workspace, "z-first");
            var aRoot = Path.Combine(workspace, "a-second");
            var defaultAgent = RolePack("default", true, true, parent: Path.Combine(app, "packs"));
            var zLater = RolePack("z-later", true, true, parent: zRoot);
            var zMissing = RolePack("a-missing", true, true, parent: zRoot, missing: true);
            var aAgent = RolePack("a-first", true, true, parent: aRoot);
            var outsideAgent = RolePack("outside-agent", true, true, parent: outside);
            var preparedAgent = RolePack("cache-agent", true, true, parent: Path.Combine(app, "prepared-replays", "packs"));
            var expectedOrder = new[] { defaultAgent, zMissing, zLater, aAgent, outsideAgent };
            object OrderedInventory(string roots)
            {
                Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", roots);
                return T("AutomaticReplayInventory").GetMethod("Create", All)!.Invoke(null, [app, null])!;
            }
            object[] AgentEntries(object value) =>
                ((System.Collections.IEnumerable)value.GetType().GetProperty("Agents", All)!.GetValue(value)!).Cast<object>().ToArray();
            string AgentPath(object entry) => (string)entry.GetType().GetProperty("ManifestPath", All)!.GetValue(entry)!;
            var ordered = OrderedInventory($"{zRoot};{aRoot};{outside}");
            var missingCandidate = AgentEntries(ordered).FirstOrDefault(entry => AgentPath(entry) == zMissing);
            Check("Strict inventory keeps the ordered candidate with missing assets but no available roles",
                (string?)ordered.GetType().GetProperty("AgentSelection", All)?.GetValue(ordered) == "desktop-order-1" &&
                AgentEntries(ordered).Select(AgentPath).SequenceEqual(expectedOrder) &&
                missingCandidate?.GetType().GetProperty("BodyCodes", All)?.GetValue(missingCandidate) is IReadOnlyList<string> missingBodies &&
                missingBodies.Count == 0);
            var reordered = OrderedInventory($"{aRoot};{zRoot};{outside}");
            Check("Reordering configured roots invalidates the agent inventory cache",
                AgentEntries(reordered).Select(AgentPath).SequenceEqual(new[] { defaultAgent, aAgent, zMissing, zLater, outsideAgent }));

            var repairedAsset = Path.Combine(Path.GetDirectoryName(zLater)!, "asset.bin");
            var corruptTime = DateTime.UtcNow.AddMinutes(-1);
            File.WriteAllBytes(repairedAsset, [9, 9, 9]);
            File.SetLastWriteTimeUtc(repairedAsset, corruptTime);
            var corrupt = OrderedInventory($"{aRoot};{zRoot};{outside}");
            File.WriteAllBytes(repairedAsset, [1, 2, 3]);
            File.SetLastWriteTimeUtc(repairedAsset, corruptTime.AddSeconds(2));
            var repaired = OrderedInventory($"{aRoot};{zRoot};{outside}");
            var revision = repaired.GetType().GetProperty("AssetRevision", All);
            var wireOptions = (JsonSerializerOptions)T("ReplayPreparationJson").GetField("Options", All)!.GetValue(null)!;
            Check("An in-place asset repair changes the local revision without changing the worker request",
                revision?.GetValue(corrupt) is string corruptRevision && revision.GetValue(repaired) is string repairedRevision &&
                corruptRevision != repairedRevision && JsonSerializer.Serialize(corrupt, corrupt.GetType(), wireOptions) ==
                JsonSerializer.Serialize(repaired, repaired.GetType(), wireOptions) &&
                ReferenceEquals(repaired, OrderedInventory($"{aRoot};{zRoot};{outside}")));

            const string baseDirectoryKey = "APP_CONTEXT_BASE_DIRECTORY";
            var previousBaseDirectory = AppContext.GetData(baseDirectoryKey);
            var packRegistry = T("ReplayPacks");
            var activePack = packRegistry.GetField("active", All)!;
            var previousActivePack = activePack.GetValue(null);
            var testReplay = Activator.CreateInstance(T("ReplayPack"), nonPublic: true)!;
            var mapPin = testReplay.GetType().GetProperty("MapPin", All)!;
            const string agentBuild = "++Ares-Core+release-13.09";
            string[] RuntimeAgentPaths() =>
                ((System.Collections.IEnumerable)packRegistry.GetMethod("AgentsForBuild", All)!.Invoke(null, [agentBuild])!)
                .Cast<object>().Select(p => Path.Combine((string)p.GetType().GetProperty("Root", All)!.GetValue(p)!, "agents-manifest.json")).ToArray();
            try
            {
                AppContext.SetData(baseDirectoryKey, app + Path.DirectorySeparatorChar);
                Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", $"{zRoot};{aRoot};{outside}");
                packRegistry.GetMethod("Rediscover", All)!.Invoke(null, null);
                activePack.SetValue(null, testReplay);
                mapPin.SetValue(testReplay, RuntimeHelpers.GetUninitializedObject(mapPin.PropertyType));
                var preparedPaths = RuntimeAgentPaths();
                mapPin.SetValue(testReplay, null);
                var manualPaths = RuntimeAgentPaths();
                Check("Prepared replay discovery uses the worker scope and manual discovery keeps its roots",
                    preparedPaths.SequenceEqual(expectedOrder) && manualPaths.SequenceEqual(expectedOrder.Append(preparedAgent)));

                var shadow = RolePack("a-shadow", true, true, parent: Path.Combine(app, "packs"));
                var verified = RolePack("z-verified", true, true, parent: Path.Combine(app, "packs"));
                File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(shadow)!, "asset.bin"), [9]);
                string Digest(string file) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
                var bundledPath = Path.Combine(app, "source-players", "players-manifest.json");
                var bundledPovPath = Path.Combine(app, "source-pov", "pov-manifest.json");
                Directory.CreateDirectory(Path.GetDirectoryName(bundledPath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(bundledPovPath)!);
                var bundled = JsonSerializer.SerializeToElement(new { schema = "mvm-player-assets-1", agents = new[] { new { code = "BundledOnly" } } });
                var bundledPov = JsonSerializer.SerializeToElement(new { schema = "mvm-pov-rigs-1", agents = new[] { new { code = "BundledOnly" } } });
                File.WriteAllText(bundledPath, bundled.GetRawText());
                File.WriteAllText(bundledPovPath, bundledPov.GetRawText());
                object Pin(string role, string code, string scope, string manifest, int rowIndex) => new
                {
                    role, code, scope, manifest_path = manifest, manifest_sha256 = Digest(manifest), row_index = rowIndex
                };
                JsonElement Claim(params object[] pins) => JsonSerializer.SerializeToElement(new
                {
                    preparation = new
                    {
                        agent_inventory = new
                        {
                            schema = "mvm-prepared-agent-selection-1",
                            roles = pins
                        }
                    }
                });
                mapPin.SetValue(testReplay, RuntimeHelpers.GetUninitializedObject(mapPin.PropertyType));
                testReplay.GetType().GetProperty("Build", All)!.SetValue(testReplay, agentBuild);
                var selector = T("PreparedAgentSelection");
                var readSelection = selector.GetMethod("Read", All)!;
                var roster = Array.CreateInstance(T("MatchPlayer"), 1);
                roster.SetValue(Activator.CreateInstance(T("MatchPlayer"), 0, 1, 100, "FixtureAgent", "Fixture",
                    false, 'A', false, false, 0u, "Fixture"), 0);
                var bodyPin = Pin("body", "FixtureAgent", "supplemental", verified, 0);
                var povPin = Pin("pov", "FixtureAgent", "supplemental", verified, 0);
                var selection = readSelection.Invoke(null, [Claim(bodyPin, povPin, Pin("body", "BundledOnly", "bundled", bundledPath, 0),
                    Pin("pov", "BundledOnly", "bundled", bundledPovPath, 0))])!;
                string[] ResolvePinned(object selected, string role, string path, JsonElement manifest)
                {
                    var rows = (System.Collections.IEnumerable)selector.GetMethod("Resolve", All)!.Invoke(selected,
                        [testReplay, roster, Enum.Parse(T("PreparedRigRole"), role), path, manifest, Digest(path), app])!;
                    return rows.Cast<object>().Select(r => (string)r.GetType().GetProperty("Root", All)!.GetValue(r)!).ToArray();
                }
                bool Refuses(Action act)
                {
                    try { act(); return false; }
                    catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { return true; }
                }
                string[] ResolveBody() => ResolvePinned(selection, "Body", bundledPath, bundled);
                Check("Prepared rigs use the exact verified copy for body and POV and load unshadowed bundled rows",
                    Digest(shadow) == Digest(verified) && ResolveBody().SequenceEqual(new[] { Path.GetDirectoryName(verified)!, Path.GetDirectoryName(bundledPath)! }) &&
                    ResolvePinned(selection, "Pov", bundledPovPath, bundledPov).SequenceEqual(new[] { Path.GetDirectoryName(verified)!, Path.GetDirectoryName(bundledPovPath)! }));
                Check("Prepared rig receipts reject duplicate roles and missing eager bundled rows",
                    Refuses(() => readSelection.Invoke(null, [Claim(bodyPin, bodyPin)])) &&
                    Refuses(() => ResolvePinned(readSelection.Invoke(null, [Claim(bodyPin, povPin)])!, "Body", bundledPath, bundled)));
                File.AppendAllText(verified, " ");
                Check("Prepared rig selection refuses a changed manifest at its recorded path", Refuses(() => ResolveBody()));
                File.Move(verified, verified + ".moved");
                Check("Prepared rig selection refuses a vanished path despite an identical manifest elsewhere", Refuses(() => ResolveBody()));
                Check("A legacy preparation receipt without rig selections keeps its existing route",
                    readSelection.Invoke(null, [JsonSerializer.SerializeToElement(new { preparation = new { } })]) is null);

                byte[] acceptedBytes = [7];
                var replaySha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(acceptedBytes));
                const string fixtureTool = "fixture-1";
                // Accepted publications live in the per-user workspace, never below the installation.
                var replayWorkspace = Path.Combine(output, "replay-workspace");
                var cache = Path.Combine(replayWorkspace, "prepared-replays");
                var previousWorkspace = Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");
                Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT", replayWorkspace);
                var published = Path.Combine(cache, "packs", replaySha, "replay-manifest.json");
                var ready = Path.Combine(cache, "records", $"{replaySha}-{fixtureTool}.json");
                var bundle = Path.Combine(app, "replay-tools", "preparation-tools.json");
                foreach (var file in new[] { published, ready, bundle }) Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(bundle, JsonSerializer.Serialize(new { version = fixtureTool }));
                object Layer(string file) => new { file = "source-match/" + file, sha256 = replaySha };
                void Publish(string title) => File.WriteAllText(published, JsonSerializer.Serialize(new
                {
                    schema = "mvm-replay-pack-1", id = "fixture", title, build = agentBuild, duration_ms = 1000,
                    source_sha256 = replaySha, source_bytes = 1, tool_version = fixtureTool, parser_completed = true, parser_diagnostics = 0,
                    replay_sha256 = replaySha, replay_bytes = 1, replay = new { file = "replay.vrf", sha256 = replaySha },
                    map = new { codename = "Fixture", name = "Fixture" }, recording_player = new { character_guid = 1 },
                    layers = new { match = new Dictionary<string, object> { ["manifest.json"] = Layer("manifest.json"),
                        ["match-data.json"] = Layer("match-data.json"), ["player-tracks.bin"] = Layer("player-tracks.bin"), ["gunfire.json"] = Layer("gunfire.json") } },
                    counts = new { players = 10, rounds = 1, kills = 0, self_kills = 0, track_samples = 20,
                        weapon_windows = 0, shots = 0, impacts = 0, events = new { } }
                }));
                void WriteReady() => File.WriteAllText(ready, JsonSerializer.Serialize(new
                {
                    schema = "mvm-replay-preparation-result-1", status = "ready", parser_completed = true,
                    parser_diagnostics = 0, source_sha256 = replaySha, source_bytes = 1,
                    tool_version = fixtureTool, published_manifest_path = published, published_manifest_sha256 = Digest(published)
                }));
                string? DiscoverTitle(string? roots)
                {
                    Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", roots);
                    packRegistry.GetMethod("Rediscover", All)!.Invoke(null, null);
                    var pack = packRegistry.GetMethod("ForSha", All)!.Invoke(null, [replaySha]);
                    return (string?)pack?.GetType().GetProperty("Title", All)!.GetValue(pack);
                }
                Publish("Accepted fixture");
                WriteReady();
                Check("An unaccepted cached replay stays hidden through configured root aliases",
                    DiscoverTitle(null) is null && DiscoverTitle(replayWorkspace) is null && DiscoverTitle(Path.GetDirectoryName(published)) is null);
                var accepted = (IDictionary<string, string>)T("AutomaticReplayImport").GetField("accepted", All)!.GetValue(null)!;
                accepted.Add(published, Digest(published));
                try
                {
                    var validTitle = DiscoverTitle(null);
                    var cachedReplay = Path.Combine(Path.GetDirectoryName(published)!, "replay.vrf");
                    var acceptedOriginal = Path.Combine(output, "accepted-original.vrf");
                    File.WriteAllBytes(cachedReplay, acceptedBytes);
                    File.WriteAllBytes(acceptedOriginal, acceptedBytes);
                    var savedProject = Path.Combine(output, "accepted-saved.mvmcine");
                    var project = T("CineProject").GetMethod("CreateNew", All)!.Invoke(null, ["Accepted saved replay", replaySha, acceptedOriginal, null]);
                    File.WriteAllBytes(savedProject, (byte[])T("CineProjectStore").GetMethod("Serialize", All)!.Invoke(null, [project])!);
                    var studio = T("StudioLauncher");
                    var forSha = packRegistry.GetMethod("ForSha", All)!;
                    var acceptedPack = forSha.Invoke(null, [replaySha]);
                    (string? Path, bool Refused) ReopenAccepted()
                    {
                        try
                        {
                            var task = (Task)studio.GetMethod("ResolveSavedProjectAsync", All)!.Invoke(null,
                                [savedProject, null, CancellationToken.None])!;
                            task.GetAwaiter().GetResult();
                            var result = task.GetType().GetProperty("Result", All)!.GetValue(task)!;
                            return ((string)result.GetType().GetField("Item2", All)!.GetValue(result)!, false);
                        }
                        catch (InvalidDataException) { return (null, true); }
                    }
                    Check("Saved projects use an intact accepted replay copy", ReopenAccepted() == (cachedReplay, false));
                    File.WriteAllBytes(cachedReplay, [8]);
                    var reopened = ReopenAccepted();
                    Check("A damaged accepted replay reopens with the exact original and the same prepared pack",
                        reopened == (acceptedOriginal, false) && acceptedPack is not null &&
                        ReferenceEquals(studio.GetMethod("ResolvePack", All)!.Invoke(null, [reopened.Path]), acceptedPack));
                    File.WriteAllBytes(acceptedOriginal, [9]);
                    Check("An accepted manifest cannot admit wrong cached and original replay bytes", ReopenAccepted() == (null, true));

                    var originalPin = accepted[published];
                    Publish("Replacement fixture");
                    WriteReady();
                    accepted[published] = Digest(published);
                    Check("A new accepted digest does not make an older discovered replay current",
                        forSha.Invoke(null, [replaySha]) is null && DiscoverTitle(null) == "Replacement fixture");
                    accepted[published] = originalPin;
                    Check("Cached replay discovery is bound to the current-run accepted manifest digest",
                        validTitle == "Accepted fixture" && DiscoverTitle(null) is null && DiscoverTitle(replayWorkspace) is null);
                }
                finally { accepted.Remove(published); Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT", previousWorkspace); }
            }
            finally
            {
                activePack.SetValue(null, previousActivePack);
                AppContext.SetData(baseDirectoryKey, previousBaseDirectory);
                packRegistry.GetMethod("Rediscover", All)!.Invoke(null, null);
            }
        }
        finally { Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots); }

        var recoveryApp = Path.Combine(output, "recovery-app");
        var recoveryCache = Path.Combine(recoveryApp, "prepared-replays");
        (string Sha, string Source, string Manifest, int Bytes) CachedCopy(byte[] expected, string relative, byte[]? actual = null)
        {
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(expected));
            var folder = Path.Combine(recoveryCache, "packs", digest);
            var copy = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllBytes(copy, actual ?? expected);
            return (digest, copy, Path.Combine(folder, "replay-manifest.json"), expected.Length);
        }
        var missingManifest = CachedCopy([1, 2], "replay.vrf");
        var corruptManifest = CachedCopy([2, 3], "replay.vrf");
        var wrongCopy = CachedCopy([3, 4], "replay.vrf", [3, 5]);
        var legacyCopy = CachedCopy([4, 5], Path.Combine("legacy", "saved.vrf"));
        File.WriteAllText(corruptManifest.Manifest, "{invalid");
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(legacyCopy.Manifest)!, "replay.vrf"), [4, 6]);
        File.WriteAllText(legacyCopy.Manifest, JsonSerializer.Serialize(new
        {
            schema = "mvm-replay-pack-1", source_sha256 = legacyCopy.Sha, source_bytes = legacyCopy.Bytes,
            tool_version = "legacy-1", replay_sha256 = legacyCopy.Sha, replay_bytes = legacyCopy.Bytes,
            replay = new { file = "legacy/saved.vrf", sha256 = legacyCopy.Sha, bytes = legacyCopy.Bytes }
        }));
        var recoveryType = T("ReplayPreparationRecovery");
        object? AwaitRecovery(string method, params object[] arguments)
        {
            var task = (Task)recoveryType.GetMethod(method, All)!.Invoke(null, arguments)!;
            task.GetAwaiter().GetResult();
            return task.GetType().GetProperty("Result", All)!.GetValue(task);
        }
        string? CachedPath(object? source) => (string?)source?.GetType().GetProperty("SourcePath", All)!.GetValue(source);
        string? RecoverBySha(string digest)
        {
            try { return CachedPath(AwaitRecovery("FindCachedSourceAsync", recoveryApp, recoveryCache, digest, CancellationToken.None)); }
            catch (Exception error) when (error is IOException or InvalidDataException) { return null; }
        }
        var recovered = AwaitRecovery("FindCachedSourcesAsync", recoveryApp, recoveryCache, CancellationToken.None)!;
        var recoveredSources = (System.Collections.IEnumerable)recovered.GetType().GetProperty("Sources", All)!.GetValue(recovered)!;
        var recoveredPaths = recoveredSources.Cast<object>().Select(source => CachedPath(source)!).ToHashSet(StringComparer.Ordinal);
        var recoveryErrors = (IReadOnlyDictionary<string, string>)recovered.GetType().GetProperty("Errors", All)!.GetValue(recovered)!;
        Check("Startup and saved projects recover exact cached VRFs when the manifest is missing or corrupt",
            recoveredPaths.Contains(missingManifest.Source) && recoveredPaths.Contains(corruptManifest.Source) &&
            RecoverBySha(missingManifest.Sha) == missingManifest.Source && RecoverBySha(corruptManifest.Sha) == corruptManifest.Source);
        Check("Cached source recovery refuses a canonical filename with different replay bytes",
            !recoveredPaths.Contains(wrongCopy.Source) && recoveryErrors.ContainsKey(wrongCopy.Sha) && RecoverBySha(wrongCopy.Sha) is null);
        Check("Cached source recovery preserves a verified legacy relative VRF path",
            recoveredPaths.Contains(legacyCopy.Source) && RecoverBySha(legacyCopy.Sha) == legacyCopy.Source);

        var reopenApp = Path.Combine(output, "reopen-app");
        var reopenCopy = Path.Combine(reopenApp, "prepared-replays", "packs", wrongCopy.Sha, "replay.vrf");
        var original = Path.Combine(output, "original.vrf");
        Directory.CreateDirectory(Path.GetDirectoryName(reopenCopy)!);
        File.Copy(wrongCopy.Source, reopenCopy);
        File.WriteAllBytes(original, [3, 4]);
        var importType = T("AutomaticReplayImport");
        var serviceField = importType.GetField("service", All)!;
        var resolver = importType.GetMethod("ResolveSavedReplayAsync", All)!;
        var reopenBase = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
        try
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", reopenApp + Path.DirectorySeparatorChar);
            // A startup scan with only an invalid copy queues nothing. Stop at the resolver's
            // progress callback before a selected input reaches this inert worker.
            var worker = RuntimeHelpers.GetUninitializedObject(serviceField.FieldType);
            serviceField.SetValue(null, worker);
            ((Task)importType.GetMethod("RecoverPublishedSourcesAsync", All)!
                .Invoke(null, [worker, CancellationToken.None])!).GetAwaiter().GetResult();
            (string? Source, bool Invalid) SelectSavedSource(string? hint)
            {
                string? selected = null;
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                Action<object> observe = item =>
                {
                    selected = (string?)item.GetType().GetProperty("SourcePath", All)!.GetValue(item);
                    throw new OperationCanceledException();
                };
                var report = observe.Method.CreateDelegate(resolver.GetParameters()[2].ParameterType, observe.Target);
                try
                {
                    ((Task)resolver.Invoke(null, [wrongCopy.Sha, hint, report, cancel.Token])!).GetAwaiter().GetResult();
                    return (selected, false);
                }
                catch (OperationCanceledException) { return (selected, false); }
                catch (InvalidDataException) { return (selected, true); }
            }
            Check("A corrupt cached replay cannot block the exact original saved replay",
                SelectSavedSource(original) == (original, false));
            Check("The saved replay resolver rejects wrong bytes in both locations",
                SelectSavedSource(wrongCopy.Source) == (null, true));
            File.Copy(original, reopenCopy, overwrite: true);
            Check("A saved replay can reopen after repairing its cache in the same session",
                SelectSavedSource(null) == (reopenCopy, false));
        }
        finally
        {
            serviceField.SetValue(null, null);
            importType.GetMethod("Stop", All)!.Invoke(null, null);
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", reopenBase);
        }

        var smokeCheck = T("HavenOmenSmokeVerification").GetMethod("Run", All)!;
        Check("Native smoke phase and projected decal checks", (int)smokeCheck.Invoke(null, [Path.Combine(output, "native-smoke")])! == 0);
        T("SourceLightmapLoadVerification").GetMethod("Run", All)!.Invoke(null, [Path.Combine(output, "lightmap-load")]);
        Check("Pinned lightmap atlas ranges and bytes", true);
        var mapRoot = Path.Combine(output, "map-variants");
        var sharedScene = new string('a', 64);
        string Variant(string label, string build)
        {
            var folder = Path.Combine(mapRoot, label);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "map-manifest.json"), JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "Fixture", name = label,
                scene = new { file = "scene.glb", sha256 = sharedScene },
                native_compatibility = new { native_package = "/Game/Maps/Fixture/Fixture", replay_builds = new[] { build } }
            }));
            return Path.Combine(folder, "scene.glb");
        }
        const string oldBuild = "++Ares-Core+release-13.08", newBuild = "++Ares-Core+release-13.09";
        var oldScene = Variant("older pack", oldBuild);
        var newScene = Variant("newer pack", newBuild);
        var registry = T("ReplayPacks");
        byte[] LoadSmallMra(int width, int height)
        {
            var folder = Path.Combine(output, $"mra-{width}x{height}");
            Directory.CreateDirectory(folder);
            var png = Path.Combine(folder, "mra.png");
            var pixels = Enumerable.Range(0, width * height).SelectMany(i => new byte[] { (byte)(30 + i), 90, 180 }).ToArray();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pixels, width * 3)));
            using (var stream = File.Create(png)) encoder.Save(stream);
            var material = Path.Combine(folder, "material.json");
            const string nativeMra = "/Game/Fixture/Default_MRA.Default_MRA";
            File.WriteAllText(material, JsonSerializer.Serialize(new
            {
                Textures = new { PM_SpecularMasks = nativeMra },
                Parameters = new { BlendMode = 0, HasTopSpecularMasks = true }
            }));
            string Hash(string file) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
            var bindings = Path.Combine(folder, "bindings.json");
            File.WriteAllText(bindings, JsonSerializer.Serialize(new
            {
                SceneSha256 = sharedScene,
                Bindings = new[] { new { Material = "Fixture", MaterialFile = "material.json", MaterialSha256 = Hash(material),
                    Mra = nativeMra, MraFile = "mra.png", MraSha256 = Hash(png) } }
            }));
            var manifest = Path.Combine(folder, "map-manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "Fixture", name = "Small MRA",
                scene = new { file = "scene.glb", sha256 = sharedScene },
                layers = new { mra = new { file = "bindings.json", sha256 = Hash(bindings), count = 1 } }
            }));
            var map = registry.GetMethod("ReadMap", All)!.Invoke(null, [manifest])!;
            var set = T("SourceMraBindings").GetMethod("Load", All, null, [map.GetType()], null)!.Invoke(null, [map])!;
            var textures = (System.Collections.IDictionary)set.GetType().GetProperty("Textures", All)!.GetValue(set)!;
            var texture = textures["mra.png"]!;
            if ((int)texture.GetType().GetProperty("Width", All)!.GetValue(texture)! != width ||
                (int)texture.GetType().GetProperty("Height", All)!.GetValue(texture)! != height)
                throw new InvalidDataException("MRA texture dimensions changed.");
            return (byte[])texture.GetType().GetProperty("Rgb", All)!.GetValue(texture)!;
        }
        try
        {
            Check("Native 2x2 MRA keeps its dimensions and RGB texels",
                LoadSmallMra(2, 2).SequenceEqual(new byte[] { 30, 90, 180, 31, 90, 180, 32, 90, 180, 33, 90, 180 }));
        }
        catch (TargetInvocationException error)
        {
            Check("Native 2x2 MRA keeps its dimensions and RGB texels", false, error.InnerException?.Message);
        }
        foreach (var (width, height) in new[] { (1, 2), (2, 1) })
        {
            try
            {
                LoadSmallMra(width, height);
                Check($"MRA rejects {width}x{height}", false);
            }
            catch (TargetInvocationException error)
            {
                Check($"MRA rejects {width}x{height}", error.InnerException is InvalidDataException cause &&
                    cause.Message.Contains("texture size refused", StringComparison.Ordinal), error.InnerException?.Message);
            }
        }
        var textureRoot = Path.Combine(output, "optional-source-textures");
        Directory.CreateDirectory(textureRoot);
        var missingTexturePath = Path.Combine(textureRoot, "optional.png");
        var retainedTexturePath = Path.Combine(textureRoot, "retained.png");
        File.Copy(Path.Combine(output, "mra-1x2", "mra.png"), missingTexturePath);
        File.Copy(Path.Combine(output, "mra-2x2", "mra.png"), retainedTexturePath);
        string TexturePin(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var textureBindingsPath = Path.Combine(textureRoot, "textures.json");
        File.WriteAllText(textureBindingsPath, JsonSerializer.Serialize(new
        {
            SceneSha256 = sharedScene,
            Bindings = new[]
            {
                new { Material = "Optional", File = "optional.png", Sha256 = TexturePin(missingTexturePath) },
                new { Material = "Retained", File = "retained.png", Sha256 = TexturePin(retainedTexturePath) }
            }
        }));
        var textureMapPath = Path.Combine(textureRoot, "map-manifest.json");
        File.WriteAllText(textureMapPath, JsonSerializer.Serialize(new
        {
            schema = "mvm-map-pack-1", codename = "Fixture", name = "Source texture recovery",
            scene = new { file = "scene.glb", sha256 = sharedScene },
            layers = new { textures = new { file = "textures.json", sha256 = TexturePin(textureBindingsPath), count = 2 } }
        }));
        var textureMap = registry.GetMethod("ReadMap", All)!.Invoke(null, [textureMapPath])!;
        var textureType = T("SourceTextureBindings");
        var strictTextures = textureType.GetMethod("DecodeAll", All, null, [textureMap.GetType()], null)!;
        var startupTextures = textureType.GetMethod("DecodeForStartup", All)!;
        System.Collections.IDictionary DecodeTextures(MethodInfo decode)
            => (System.Collections.IDictionary)decode.Invoke(null, [textureMap])!;
        bool RejectsTexture(MethodInfo decode, Type failure)
        {
            try { DecodeTextures(decode); return false; }
            catch (TargetInvocationException error) { return error.InnerException?.GetType() == failure; }
        }
        var validTextures = DecodeTextures(startupTextures);
        var validRetained = validTextures["retained.png"]!;
        var bgra = validRetained.GetType().GetProperty("Bgra", All)!;
        var optionalBytes = File.ReadAllBytes(missingTexturePath);
        File.Delete(missingTexturePath);
        Check("Strict source texture validation rejects a missing referenced PNG", RejectsTexture(strictTextures, typeof(FileNotFoundException)));
        bool KeepsRetainedSourceTexture()
        {
            try
            {
                var loaded = DecodeTextures(startupTextures);
                return loaded.Count == 1 && loaded["retained.png"] is { } retained &&
                    ((byte[])bgra.GetValue(retained)!).SequenceEqual((byte[])bgra.GetValue(validRetained)!);
            }
            catch (TargetInvocationException) { return false; }
        }
        Check("Imported map startup keeps the healthy native texture when another PNG is missing", KeepsRetainedSourceTexture());
        File.WriteAllBytes(missingTexturePath, [1, 2, 3]);
        Check("Strict source texture validation rejects an altered PNG", RejectsTexture(strictTextures, typeof(InvalidDataException)));
        Check("Imported map startup keeps the healthy native texture when another PNG is altered", KeepsRetainedSourceTexture());
        textureMap.GetType().GetProperty("BuiltIn", All)!.SetValue(textureMap, true);
        Check("Built-in source textures keep strict pin checks", RejectsTexture(startupTextures, typeof(InvalidDataException)));
        textureMap.GetType().GetProperty("BuiltIn", All)!.SetValue(textureMap, false);
        File.WriteAllBytes(missingTexturePath, optionalBytes);
        Check("Repairing the missing source PNG restores both bindings with the same pack", DecodeTextures(startupTextures).Count == 2);
        var uploadLinearMask = T("GpuWorldRenderer").GetMethod("UploadLinearMask", All);
        bool RefusesLinearMask(int width, int height, byte[][] levels)
        {
            if (uploadLinearMask is null) return false;
            try { uploadLinearMask.Invoke(null, [width, height, levels]); return false; }
            catch (TargetInvocationException error) { return error.InnerException is InvalidDataException; }
        }
        Check("Linear mask upload rejects invalid mip geometry before using OpenGL",
            RefusesLinearMask(0, 2, [[0, 0]]) && RefusesLinearMask(1, 1, [[0], [0]]) &&
            RefusesLinearMask(2, 2, [[0, 0, 0, 0], []]) && RefusesLinearMask(2, 2, []));
        object HardwareLightmapMap(string name, int width, int rows)
        {
            var folder = Path.Combine(output, name);
            Directory.CreateDirectory(folder);
            var bindings = Path.Combine(folder, "bindings.json");
            File.WriteAllText(bindings, JsonSerializer.Serialize(new
            {
                SceneSha256 = sharedScene,
                Atlas = new { File = "missing-atlas.bin", Sha256 = sharedScene, Width = width, Height = 8, Levels = 1,
                    LevelOffsets = new[] { 0 }, LevelBytes = new[] { width * 8 } },
                Uv = new { File = "missing-uv.bin", Sha256 = sharedScene, Floats = 0 },
                Coefficients = Enumerable.Range(0, rows).Select(_ => new float[16]),
                Meshes = new { }, Nodes = new { }, Textures = new { }
            }));
            var pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(bindings)));
            var manifest = Path.Combine(folder, "map-manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "Fixture", name,
                scene = new { file = "scene.glb", sha256 = sharedScene },
                layers = new { lightmaps = new { file = "bindings.json", sha256 = pin } }
            }));
            return registry.GetMethod("ReadMap", All)!.Invoke(null, [manifest])!;
        }
        Exception? ReadHardwareLightmaps(object map, int limit)
        {
            var lightmapType = T("SourceLightmaps");
            var capped = lightmapType.GetMethod("LoadForGpu", All, null, [map.GetType(), typeof(string), typeof(int)], null)!;
            try
            {
                capped.Invoke(null, [map, sharedScene, limit]);
                return null;
            }
            catch (TargetInvocationException error) { return error.InnerException; }
        }
        var oversizedAtlas = ReadHardwareLightmaps(HardwareLightmapMap("atlas-device-limit", 16, 1), 8);
        Check("GPU admission rejects an oversized atlas before opening its payload",
            oversizedAtlas is NotSupportedException && oversizedAtlas.Message.Contains("16x8", StringComparison.Ordinal), oversizedAtlas?.Message);
        var oversizedCoefficients = ReadHardwareLightmaps(HardwareLightmapMap("coefficient-device-limit", 8, 9), 8);
        Check("GPU admission rejects oversized coefficients before opening atlas bytes",
            oversizedCoefficients is NotSupportedException && oversizedCoefficients.Message.Contains("4x9", StringComparison.Ordinal), oversizedCoefficients?.Message);
        var optionalLighting = Path.Combine(output, "damaged-optional-lighting");
        Directory.CreateDirectory(optionalLighting);
        var optionalLightingManifest = Path.Combine(optionalLighting, "map-manifest.json");
        var expectedPin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(new byte[] { 1, 2 }));
        var skyPath = Path.Combine(optionalLighting, "sky.json");
        File.WriteAllText(skyPath, JsonSerializer.Serialize(new
        {
            Properties = new { Intensity = 1, LightColor = new { R = 255, G = 255, B = 255 } }
        }));
        var fallbackSkyPin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(skyPath)));
        var malformedFogPath = Path.Combine(optionalLighting, "fog.json");
        File.WriteAllText(malformedFogPath, JsonSerializer.Serialize(new
        {
            Type = "ExponentialHeightFogComponent", Outer = new { ObjectName = "FogFixture" },
            Properties = new
            {
                FogDensity = .01, FogHeightFalloff = .2, FogMaxOpacity = .5, StartDistance = 0,
                RelativeLocation = new { Z = 0 },
                FogInscatteringLuminance = new { Hex = (string?)null, R = 1, G = 1, B = 1 },
                DirectionalInscatteringLuminance = new { Hex = "FFFFFF", R = 1, G = 1, B = 1 }
            }
        }));
        var malformedFogPin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(malformedFogPath)));
        File.WriteAllText(optionalLightingManifest, JsonSerializer.Serialize(new
        {
            schema = "mvm-map-pack-1", codename = "Fixture", name = "Damaged optional lighting",
            scene = new { file = "scene.glb", sha256 = sharedScene }, layers = new
            {
                sun = new { sky = new { file = "sky.json", sha256 = fallbackSkyPin } },
                fog = new { file = "fog.json", sha256 = malformedFogPin, outer = "FogFixture" },
                lightmaps = new { file = "bindings.json", sha256 = expectedPin },
                mra = new { file = "mra-bindings.json", sha256 = expectedPin, count = 1 },
                volume = new { file = "volume.bin", sha256 = expectedPin },
                sky_dome = new
                {
                    mesh = new { file = "sky-dome.glb", sha256 = expectedPin, triangles = 1 },
                    texture = new { file = "sky-dome.png", sha256 = expectedPin, width = 1, height = 1 },
                    emissive_linear = new[] { 1, 1, 1 }
                }
            }
        }));
        File.WriteAllBytes(Path.Combine(optionalLighting, "bindings.json"), [3, 4]);
        var optionalMap = registry.GetMethod("ReadMap", All)!.Invoke(null, [optionalLightingManifest])!;
        var loadFog = T("SourceFog").GetMethod("Load", All, null, [optionalMap.GetType()], null)!;
        Exception? rejectedFog = null;
        try { loadFog.Invoke(null, [optionalMap]); }
        catch (TargetInvocationException error) { rejectedFog = error.InnerException; }
        Check("Pinned fog with a missing colour reports invalid data", rejectedFog is InvalidDataException, rejectedFog?.Message);
        var sourceScene = Activator.CreateInstance(T("GltfScene"))!;
        sourceScene.GetType().GetProperty("SourceSha256", All)!.SetValue(sourceScene, sharedScene);
        var rendererType = T("GpuWorldRenderer");
        (bool Skipped, Exception? Error) ReadOptionalLayer(string method, string field, bool builtIn, object? map = null)
        {
            map ??= optionalMap;
            map.GetType().GetProperty("BuiltIn", All)!.SetValue(map, builtIn);
            // A rejected input must return before this upload entry point can touch OpenGL.
            var renderer = RuntimeHelpers.GetUninitializedObject(rendererType);
            rendererType.GetField("mapPack", All)!.SetValue(renderer, map);
            rendererType.GetField("scene", All)!.SetValue(renderer, sourceScene);
            try
            {
                rendererType.GetMethod(method, All)!.Invoke(renderer, method == "UploadLightmaps" ? [16384] : null);
                return (rendererType.GetField(field, All)!.GetValue(renderer) is null, null);
            }
            catch (TargetInvocationException error) { return (false, error.InnerException); }
        }
        var damagedLightmaps = ReadOptionalLayer("UploadLightmaps", "lightmaps", false);
        Check("Raster skips damaged optional lightmaps before uploading any state", damagedLightmaps.Skipped,
            damagedLightmaps.Error?.Message);
        var missingMra = ReadOptionalLayer("UploadMra", "mraSet", false);
        Check("Raster skips missing optional MRA before uploading any state", missingMra.Skipped, missingMra.Error?.Message);
        Check("Built-in MRA retains strict pin checks",
            ReadOptionalLayer("UploadMra", "mraSet", true).Error is FileNotFoundException);
        var smallMraFolder = Path.Combine(output, "mra-2x2");
        var smallMraMap = registry.GetMethod("ReadMap", All)!.Invoke(null, [Path.Combine(smallMraFolder, "map-manifest.json")])!;
        File.Delete(Path.Combine(smallMraFolder, "mra.png"));
        var missingMraTexture = ReadOptionalLayer("UploadMra", "mraSet", false, smallMraMap);
        Check("Raster skips an MRA texture missing during parallel decoding", missingMraTexture.Skipped, missingMraTexture.Error?.Message);
        var missingVolume = ReadOptionalLayer("LoadVolume", "volume", false);
        Check("Raster skips a missing optional light volume before uploading any state", missingVolume.Skipped,
            missingVolume.Error?.Message);
        var missingDome = ReadOptionalLayer("LoadSkyDome", "skyDome", false);
        Check("Raster skips an incomplete optional sky dome before uploading any state", missingDome.Skipped,
            missingDome.Error?.Message);
        Check("Built-in raster lighting retains strict pin checks",
            ReadOptionalLayer("UploadLightmaps", "lightmaps", true).Error is InvalidDataException &&
            ReadOptionalLayer("LoadVolume", "volume", true).Error is FileNotFoundException &&
            ReadOptionalLayer("LoadSkyDome", "skyDome", true).Error is FileNotFoundException);
        var coveredLeaf = new System.Windows.Media.Media3D.GeometryModel3D();
        var shortLeaf = new System.Windows.Media.Media3D.GeometryModel3D();
        var leafSources = (IDictionary<System.Windows.Media.Media3D.GeometryModel3D, (int, int, int, int[])>)
            sourceScene.GetType().GetProperty("GpuLeafSource", All)!.GetValue(sourceScene)!;
        leafSources.Add(coveredLeaf, (0, 0, 0, [0, 1]));
        leafSources.Add(shortLeaf, (1, 1, 0, [0, 1, 2]));
        var lightmapSet = Activator.CreateInstance(T("SourceLightmaps").GetNestedType("Set", All)!, 8, 8,
            new[] { new byte[64] }, new float[16], 1, new float[4],
            new Dictionary<(int, int), (int, int)> { [(0, 0)] = (0, 2), [(1, 0)] = (0, 2) },
            new Dictionary<int, float[]> { [0] = [0, 0, 0, 8, 1, 1, 0, 0], [1] = [0, 0, 0, 8, 1, 1, 0, 0] }, 1)!;
        var leafRenderer = RuntimeHelpers.GetUninitializedObject(rendererType);
        rendererType.GetField("mapPack", All)!.SetValue(leafRenderer, optionalMap);
        rendererType.GetField("scene", All)!.SetValue(leafRenderer, sourceScene);
        rendererType.GetField("lightmaps", All)!.SetValue(leafRenderer, lightmapSet);
        var leafLighting = rendererType.GetMethod("LeafLightmap", All)!;
        (bool Bound, Exception? Error) ReadLeafLighting(System.Windows.Media.Media3D.GeometryModel3D model, bool builtIn)
        {
            optionalMap.GetType().GetProperty("BuiltIn", All)!.SetValue(optionalMap, builtIn);
            try { return (leafLighting.Invoke(leafRenderer, [model]) is not null, null); }
            catch (TargetInvocationException error) { return (false, error.InnerException); }
        }
        var skippedLeaf = ReadLeafLighting(shortLeaf, false);
        Check("Imported raster skips only a leaf with insufficient lightmap UVs",
            !skippedLeaf.Bound && skippedLeaf.Error is null && ReadLeafLighting(coveredLeaf, false).Bound,
            skippedLeaf.Error?.Message);
        Check("Built-in raster still refuses insufficient lightmap UVs",
            ReadLeafLighting(shortLeaf, true).Error is InvalidDataException);
        var resetPacks = registry.GetMethod("Rediscover", All)!;
        var replayType = T("ReplayPack");
        object? SelectMap(string build, object? pin = null, string codename = "Fixture")
        {
            var replay = Activator.CreateInstance(replayType, nonPublic: true)!;
            replayType.GetProperty("Build", All)!.SetValue(replay, build);
            replayType.GetProperty("MapCodename", All)!.SetValue(replay, codename);
            replayType.GetProperty("MapPin", All)!.SetValue(replay, pin);
            return registry.GetMethod("MapFor", All, null, [replayType], null)!.Invoke(null, [replay]);
        }
        string? ScenePath(object? map) => (string?)map?.GetType().GetProperty("ScenePath", All)!.GetValue(map);
        try
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", mapRoot);
            resetPacks.Invoke(null, null);
            var sceneLookup = registry.GetMethod("MapForScene", All)!;
            Check("Patch map packs with identical geometry remain independently selectable",
                ScenePath(SelectMap(oldBuild)) == oldScene && ScenePath(SelectMap(newBuild)) == newScene);
            Check("Standalone map lookup needs a path for shared geometry",
                sceneLookup.Invoke(null, [sharedScene, null]) is null &&
                ScenePath(sceneLookup.Invoke(null, [sharedScene, newScene])) == newScene);
            Check("An explicitly incompatible map build is not selected", SelectMap("++Ares-Core+release-13.10") is null);

            var verifiedFolder = Path.Combine(mapRoot, "verified copy");
            Directory.CreateDirectory(verifiedFolder);
            var verifiedManifest = Path.Combine(verifiedFolder, "map-manifest.json");
            File.Copy(Path.Combine(Path.GetDirectoryName(newScene)!, "map-manifest.json"), verifiedManifest);
            var verifiedScene = Path.Combine(verifiedFolder, "scene.glb");
            var mapDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(verifiedManifest)));
            var pin = Activator.CreateInstance(T("PreparedMapPin"), "/Game/Maps/Fixture/Fixture", mapDigest, verifiedManifest);
            resetPacks.Invoke(null, null);
            Check("Prepared replays use the verified location when map manifests are identical",
                ScenePath(SelectMap(newBuild, pin)) == verifiedScene && ScenePath(SelectMap(newBuild)) == newScene &&
                ScenePath(sceneLookup.Invoke(null, [sharedScene, verifiedScene])) == verifiedScene);
            File.Move(verifiedManifest, verifiedManifest + ".backup");
            resetPacks.Invoke(null, null);
            Check("A sole unverified map copy cannot replace a prepared replay's pinned location",
                SelectMap(newBuild, pin) is null);
            var updated = Activator.CreateInstance(T("PreparedMapPin"), "/Game/Maps/Fixture/Fixture", mapDigest,
                Path.Combine(Path.GetDirectoryName(newScene)!, "map-manifest.json"));
            var legacyPin = Activator.CreateInstance(T("PreparedMapPin"), "/Game/Maps/Fixture/Fixture", mapDigest, null);
            Check("A verified relocation and a legacy pathless receipt still resolve matching maps",
                ScenePath(SelectMap(newBuild, updated)) == newScene && ScenePath(SelectMap(newBuild, legacyPin)) == newScene);
            File.Move(verifiedManifest + ".backup", verifiedManifest);
            resetPacks.Invoke(null, null);
            Check("A restored prepared map location is usable again", ScenePath(SelectMap(newBuild, pin)) == verifiedScene);

            var readMapPin = registry.GetMethod("ReadMapPin", All)!;
            var mapIdentity = JsonSerializer.SerializeToElement(new { codename = "Fixture", package = "/Game/Maps/Fixture/Fixture" });
            object? ReadLocation(object? location)
            {
                var replay = JsonSerializer.SerializeToElement(new
                {
                    preparation = new
                    {
                        schema = "mvm-replay-preparation-receipt-1",
                        map_inventory = new { codename = "Fixture", native_package = "/Game/Maps/Fixture/Fixture",
                            manifest_sha256 = mapDigest, replay_builds = new[] { newBuild }, manifest_path = location }
                    }
                });
                return readMapPin.Invoke(null, [replay, mapIdentity, newBuild]);
            }
            bool RefusesLocation(object location)
            {
                try { _ = ReadLocation(location); return false; }
                catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { return true; }
            }
            Check("Malformed supplied map locations cannot fall back to legacy pathless selection",
                RefusesLocation("map-manifest.json") && RefusesLocation(123) && RefusesLocation("") && ReadLocation(null) is not null);

            const string appBaseKey = "APP_CONTEXT_BASE_DIRECTORY";
            var originalAppBase = AppContext.GetData(appBaseKey);
            var builtInApp = Path.Combine(output, "built-in-map-receipt");
            Directory.CreateDirectory(builtInApp);
            try
            {
                AppContext.SetData(appBaseKey, builtInApp + Path.DirectorySeparatorChar);
                var pitt = registry.GetProperty("Pitt", All)!.GetValue(null)!;
                var pittScene = (string)pitt.GetType().GetProperty("SceneSha256", All)!.GetValue(pitt)!;
                var builtInReceipt = Path.Combine(builtInApp, ".automatic-replay-pitt-map.json");
                File.WriteAllText(builtInReceipt, JsonSerializer.Serialize(new
                {
                    schema = "mvm-map-pack-1", codename = "Pitt", name = "Pearl",
                    scene = new { file = "scene.glb", sha256 = pittScene }
                }));
                var receiptDigest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(builtInReceipt)));
                object BuiltInPin(string? location) => Activator.CreateInstance(T("PreparedMapPin"), "/Game/Maps/Pitt/Pitt", receiptDigest, location)!;
                resetPacks.Invoke(null, null);
                Check("The built-in fallback uses its own prepared location and legacy receipt only",
                    ReferenceEquals(SelectMap(oldBuild, BuiltInPin(builtInReceipt), "Pitt"), pitt) &&
                    ReferenceEquals(SelectMap(oldBuild, BuiltInPin(null), "Pitt"), pitt) &&
                    SelectMap(oldBuild, BuiltInPin(Path.Combine(builtInApp, "other.json")), "Pitt") is null);
            }
            finally { AppContext.SetData(appBaseKey, originalAppBase); }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots);
            resetPacks.Invoke(null, null);
        }
        var agentRoot = Path.Combine(output, "agent-variants");
        string AgentVariant(string label, string[]? builds)
        {
            var folder = Path.Combine(agentRoot, label);
            Directory.CreateDirectory(folder);
            var manifest = new Dictionary<string, object>
            {
                ["schema"] = "mvm-agent-pack-1", ["players"] = Array.Empty<object>(), ["pov"] = Array.Empty<object>()
            };
            if (builds is not null) manifest["replay_builds"] = builds;
            File.WriteAllText(Path.Combine(folder, "agents-manifest.json"), JsonSerializer.Serialize(manifest));
            return folder;
        }
        var legacyAgents = AgentVariant("A legacy", null);
        var oldAgents = AgentVariant("B 13.08", [oldBuild]);
        var newAgents = AgentVariant("C 13.09", [newBuild]);
        AgentVariant("D invalid", [newBuild, newBuild]);
        AgentVariant("E empty", []);
        try
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", agentRoot);
            resetPacks.Invoke(null, null);
            string[] AgentRoots(string build)
            {
                var select = registry.GetMethod("AgentsForBuild", All);
                var packs = (System.Collections.IEnumerable)(select is null
                    ? registry.GetProperty("Agents", All)!.GetValue(null)!
                    : select.Invoke(null, [build])!);
                return packs.Cast<object>().Select(p => (string)p.GetType().GetProperty("Root", All)!.GetValue(p)!).ToArray();
            }
            Check("Supplemental agents prefer the declared replay patch, then legacy packs",
                AgentRoots(oldBuild).SequenceEqual(new[] { oldAgents, legacyAgents }) &&
                AgentRoots(newBuild).SequenceEqual(new[] { newAgents, legacyAgents }));
            Check("An unlisted replay patch sees only legacy supplemental agents",
                AgentRoots("++Ares-Core+release-13.10").SequenceEqual(new[] { legacyAgents }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots);
            resetPacks.Invoke(null, null);
        }
        var vistaRoot = Path.Combine(output, "far-vista-fixtures");
        Directory.CreateDirectory(vistaRoot);
        const string vistaLevel = "ShooterGame/Content/Maps/Fixture/Fixture_Art_Vista.umap";
        const string vistaOwner = "StaticMeshActor_FarFixture";
        const string vistaComponent = "StaticMeshComponent0";
        string VistaScene(string folder, float distance, bool duplicateSource = false, float[]? firstMatrix = null, float[]? secondaryUv = null)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "world.glb");
            var extras = new { mvmSourceMap = vistaLevel, mvmSourceOwner = vistaOwner,
                mvmSourceComponent = vistaComponent, mvmInstanceIndex = 0 };
            var nodes = new List<object>
            {
                firstMatrix is null ? new { mesh = 0 } : new { mesh = 0, matrix = firstMatrix },
                new { mesh = 0, translation = new[] { distance, 0f, 0f }, extras }
            };
            if (duplicateSource) nodes.Add(new { mesh = 0, translation = new[] { distance, 0f, 10f }, extras });
            var vertices = new List<float> { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
            var attributes = new Dictionary<string, int> { ["POSITION"] = 0 };
            var accessors = new List<object>
            {
                new { bufferView = 0, componentType = 5126, count = 3, type = "VEC3",
                    min = new[] { 0, 0, 0 }, max = new[] { 1, 1, 0 } }
            };
            var bufferViews = new List<object> { new { buffer = 0, byteLength = 36 } };
            if (secondaryUv is not null)
            {
                void AddUv(string name, float[] coordinates)
                {
                    attributes.Add(name, accessors.Count);
                    accessors.Add(new { bufferView = bufferViews.Count, componentType = 5126, count = 3, type = "VEC2" });
                    bufferViews.Add(new { buffer = 0, byteOffset = vertices.Count * 4, byteLength = coordinates.Length * 4 });
                    vertices.AddRange(coordinates);
                }
                AddUv("TEXCOORD_0", [0, 0, 1, 0, 0, 1]);
                AddUv("TEXCOORD_1", secondaryUv);
            }
            var bytes = vertices.Count * 4;
            var json = JsonSerializer.SerializeToUtf8Bytes(new
            {
                asset = new { version = "2.0" }, scene = 0,
                scenes = new[] { new { nodes = Enumerable.Range(0, nodes.Count).ToArray() } },
                nodes,
                meshes = new[] { new { primitives = new[] { new { attributes } } } },
                accessors, bufferViews, buffers = new[] { new { byteLength = bytes } }
            });
            var padded = (json.Length + 3) & ~3;
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write(0x46546c67u); writer.Write(2u); writer.Write(12 + 8 + padded + 8 + bytes);
            writer.Write(padded); writer.Write(0x4e4f534au); writer.Write(json);
            for (var i = json.Length; i < padded; i++) writer.Write((byte)32);
            writer.Write(bytes); writer.Write(0x004e4942u);
            foreach (var coordinate in vertices) writer.Write(coordinate);
            return path;
        }
        object VistaMap(string scene, string owner = vistaOwner, bool duplicateSource = false, int? leaves = null)
        {
            var manifest = Path.Combine(Path.GetDirectoryName(scene)!, "map-manifest.json");
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(scene)));
            var farVistas = Enumerable.Range(1, duplicateSource ? 2 : 1)
                .Select(node => new { node, level = vistaLevel, owner, component = vistaComponent, instance = 0 }).ToArray();
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "Fixture", name = "Far vista fixture",
                scene = new { file = "world.glb", sha256 = digest, far_vistas = farVistas, leaves }
            }));
            return registry.GetMethod("ReadMap", All)!.Invoke(null, [manifest])!;
        }
        var standaloneRoot = Path.Combine(output, "standalone-map-discovery");
        var standaloneSource = VistaScene(Path.Combine(standaloneRoot, "source"), 73);
        CheckStandaloneMapDiscovery(T, Check, standaloneRoot, standaloneSource);
        CheckInstalledDemoPolling(T, Check, output, standaloneSource);
        var vistaImporter = T("GltfScene").GetMethod("LoadForStartupCheck", All)!;
        object LoadVista(string scene, bool legacy, object? map, double scale = 100) =>
            vistaImporter.Invoke(null, [scene, scale, legacy, null, map])!;
        string? VistaError(Func<object> load)
        {
            try { _ = load(); return null; }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException data) { return data.Message; }
        }
        var vistaScene = VistaScene(Path.Combine(vistaRoot, "valid"), 12_000);
        var vistaMap = VistaMap(vistaScene);
        var wrongVista = VistaMap(VistaScene(Path.Combine(vistaRoot, "wrong-owner"), 12_000), "DifferentOwner");
        var tooFarScene = VistaScene(Path.Combine(vistaRoot, "over-limit"), 15_001);
        var tooFarMap = VistaMap(tooFarScene);
        var nearScene = VistaScene(Path.Combine(vistaRoot, "near-claim"), 100);
        var nearMap = VistaMap(nearScene);
        var duplicateScene = VistaScene(Path.Combine(vistaRoot, "duplicate-source"), 12_000, duplicateSource: true);
        var duplicateMap = VistaMap(duplicateScene);
        var duplicateDeclaration = VistaScene(Path.Combine(vistaRoot, "duplicate-declaration"), 12_000, duplicateSource: true);
        Check("A far vista manifest cannot authorize two nodes for one source placement",
            VistaError(() => VistaMap(duplicateDeclaration, duplicateSource: true))?.Contains("Duplicate", StringComparison.Ordinal) == true);
        var changedManifestScene = VistaScene(Path.Combine(vistaRoot, "changed-manifest"), 12_000);
        var changedManifestMap = VistaMap(changedManifestScene);
        File.AppendAllText(Path.Combine(Path.GetDirectoryName(changedManifestScene)!, "map-manifest.json"), "\n");
        var copiedVista = Path.Combine(vistaRoot, "copy.glb");
        File.Copy(vistaScene, copiedVista);
        var secondaryUvScene = VistaScene(Path.Combine(vistaRoot, "secondary-uv"), 12_000,
            firstMatrix: [-1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
            secondaryUv: [0.125f, 0.25f, 1.5f, -0.5f, -0.25f, 0.75f]);
        var secondaryUvMap = VistaMap(secondaryUvScene);
        bool PreservesSecondaryUvs(object scene)
        {
            var uv = scene.GetType().GetProperty("MapSecondaryUvs", All)?.GetValue(scene) as
                IDictionary<System.Windows.Media.Media3D.GeometryModel3D, System.Numerics.Vector2[]>;
            if (uv is null || uv.Count != 2) return false;
            var model = (System.Windows.Media.Media3D.Model3DGroup)scene.GetType().GetProperty("Model", All)!.GetValue(scene)!;
            var mirrored = (System.Windows.Media.Media3D.GeometryModel3D)model.Children[0];
            var translated = (System.Windows.Media.Media3D.GeometryModel3D)model.Children[1];
            var a = new System.Numerics.Vector2(0.125f, 0.25f);
            var b = new System.Numerics.Vector2(1.5f, -0.5f);
            var c = new System.Numerics.Vector2(-0.25f, 0.75f);
            return uv[mirrored].SequenceEqual([a, c, b]) && uv[translated].SequenceEqual([a, b, c]);
        }
        foreach (var legacy in new[] { false, true })
        {
            var label = legacy ? "Legacy" : "Fast";
            Check(label + " map importer preserves UV1 in emitted vertex order, including reflected geometry",
                PreservesSecondaryUvs(LoadVista(secondaryUvScene, legacy, secondaryUvMap)));
            var accepted = false;
            var importError = VistaError(() =>
            {
                var scene = LoadVista(vistaScene, legacy, vistaMap);
                var models = scene.GetType().GetProperty("FarVistaModels", All)?.GetValue(scene);
                var count = (int?)models?.GetType().GetProperty("Count", All)?.GetValue(models);
                var bounds = (System.Windows.Media.Media3D.Rect3D)scene.GetType().GetProperty("Bounds", All)!.GetValue(scene)!;
                accepted = count == 1 && bounds.X == 0 && bounds.SizeX == 100;
                return scene;
            });
            Check(label + " importer preserves the exact pinned far vista outside near bounds", accepted, importError);
            Check(label + " importer refuses the far vista on a copied GLB or altered scale",
                VistaError(() => LoadVista(copiedVista, legacy, vistaMap)) is not null &&
                VistaError(() => LoadVista(vistaScene, legacy, vistaMap, 120)) is not null);
            var wrongScene = Path.Combine(vistaRoot, "wrong-owner", "world.glb");
            Check(label + " importer refuses mismatched vista source identity and coordinates above the fixed cap",
                VistaError(() => LoadVista(wrongScene, legacy, wrongVista))?.Contains("far vista", StringComparison.OrdinalIgnoreCase) == true &&
                VistaError(() => LoadVista(tooFarScene, legacy, tooFarMap)) is not null);
            Check(label + " importer refuses a duplicate GLB placement and a near geometry claim",
                VistaError(() => LoadVista(duplicateScene, legacy, duplicateMap))?.Contains("source identity", StringComparison.Ordinal) == true &&
                VistaError(() => LoadVista(nearScene, legacy, nearMap))?.Contains("beyond ordinary world bounds", StringComparison.Ordinal) == true);
            Check(label + " importer refuses changed far vista manifest bytes at the same path",
                VistaError(() => LoadVista(changedManifestScene, legacy, changedManifestMap))?.Contains("manifest changed", StringComparison.Ordinal) == true);
        }

        var mapGeometryCheck = T("ReplayViewerLauncher").GetMethod("ValidateMapGeometryAsync", All);
        object ValidateMapGeometry(string scene) =>
            ((Task<object>)mapGeometryCheck!.Invoke(null, [Path.Combine(Path.GetDirectoryName(scene)!, "map-manifest.json")])!)
                .GetAwaiter().GetResult();
        Check("Map geometry validation uses the Studio loader and reports the exact pinned scene",
            mapGeometryCheck is not null && JsonSerializer.SerializeToElement(ValidateMapGeometry(vistaScene)) is var geometry &&
            geometry.GetProperty("Status").GetString() == "passed" && geometry.GetProperty("MapCodename").GetString() == "Fixture" &&
            geometry.GetProperty("Triangles").GetInt32() == 2 && geometry.GetProperty("Leaves").GetInt32() == 2 &&
            geometry.GetProperty("FarVistaLeaves").GetInt32() == 1 &&
            geometry.TryGetProperty("SecondaryUvLeaves", out var oldUvLeaves) && oldUvLeaves.GetInt32() == 0 &&
            geometry.GetProperty("SceneSha256").GetString() == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(vistaScene))));
        var uvGeometry = JsonSerializer.SerializeToElement(ValidateMapGeometry(secondaryUvScene));
        Check("Map geometry validation reports UV1 leaves and vertex coverage",
            uvGeometry.TryGetProperty("SecondaryUvLeaves", out var uvLeaves) && uvLeaves.GetInt32() == 2 &&
            uvGeometry.GetProperty("SecondaryUvVertices").GetInt32() == 6);
        var wrongLeafCountScene = VistaScene(Path.Combine(vistaRoot, "wrong-leaves"), 12_000);
        _ = VistaMap(wrongLeafCountScene, leaves: 3);
        bool RefusesMapGeometry(string scene, string message)
        {
            if (mapGeometryCheck is null) return false;
            try { _ = ValidateMapGeometry(scene); return false; }
            catch (InvalidDataException error) { return error.Message.Contains(message, StringComparison.Ordinal); }
        }
        Check("Map geometry validation enforces the Studio world leaf count",
            RefusesMapGeometry(wrongLeafCountScene, "3 world leaves"));
        File.AppendAllText(vistaScene, "drift");
        Check("Map geometry validation refuses changed scene bytes",
            RefusesMapGeometry(vistaScene, "map scene changed"));

        var skyScene = VistaScene(Path.Combine(vistaRoot, "extended-sky"), 2_400_000);
        var skyPin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(skyScene)));
        var skyLoader = T("GltfScene").GetMethod("LoadSkyDomeMesh", All);
        object LoadSky(string path, string pin, int triangles) => skyLoader!.Invoke(null, [path, pin, triangles])!;
        Check("An exact pinned sky mesh keeps its native coordinates beyond the world limit",
            skyLoader is not null && LoadSky(skyScene, skyPin, 2) is var authoredSky &&
            (System.Windows.Media.Media3D.Rect3D)authoredSky.GetType().GetProperty("Bounds", All)!.GetValue(authoredSky)! is var skyBounds &&
            skyBounds.X == 0 && skyBounds.SizeX == 240_000_100 &&
            VistaError(() => LoadVista(skyScene, false, null)) is not null &&
            VistaError(() => LoadVista(skyScene, true, null)) is not null);
        var excessiveSky = VistaScene(Path.Combine(vistaRoot, "excessive-sky"), 3_000_001);
        var excessivePin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(excessiveSky)));
        Check("The sky mesh loader refuses changed bytes, excess triangles and coordinates above its fixed bound",
            skyLoader is not null &&
            VistaError(() => LoadSky(skyScene, new string('a', 64), 2))?.Contains("mesh changed", StringComparison.OrdinalIgnoreCase) == true &&
            VistaError(() => LoadSky(skyScene, skyPin, 1)) is not null &&
            VistaError(() => LoadSky(excessiveSky, excessivePin, 2)) is not null);
        var skyFar = T("SourceSkyDome").GetMethod("FarDistance", All);
        var eye = new System.Windows.Media.Media3D.Point3D(-70_000, 20_000, 15_000);
        float Far(System.Windows.Media.Media3D.Rect3D bounds) => (float)skyFar!.Invoke(null, [bounds, eye])!;
        Check("Sky projection retains the legacy range and covers extended authored corners from the camera",
            skyFar is not null &&
            Far(new System.Windows.Media.Media3D.Rect3D(-900_000, -900_000, -900_000, 1_800_000, 1_800_000, 1_800_000)) == 4_000_000 &&
            Far(new System.Windows.Media.Media3D.Rect3D(-190_000_000, -190_000_000, -80_000_000, 380_000_000, 380_000_000, 320_000_000)) >
                Math.Sqrt(Math.Pow(190_070_000, 2) + Math.Pow(190_020_000, 2) + Math.Pow(239_985_000, 2)));

        string AbilityBundle(string folder, string? build)
        {
            var root = Path.Combine(output, folder);
            Directory.CreateDirectory(Path.Combine(root, "ability-pov"));
            var vfx = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = "mvm-native-vfx-1", materials = new { }, meshes = new { }, particles = new { },
                actors = new Dictionary<string, object> { [folder] = new { } }
            });
            var pov = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = "mvm-ability-pov-2", animation_binary = new { file = "animation.bin" },
                abilities = Array.Empty<object>(), recorded_effects = Array.Empty<object>(), clips = Array.Empty<object>()
            });
            var animation = new byte[16];
            "MVMPOV01"u8.CopyTo(animation);
            string Put(string file, byte[] bytes)
            {
                File.WriteAllBytes(Path.Combine(root, file), bytes);
                return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            }
            var manifest = new Dictionary<string, object>
            {
                ["native-vfx.json"] = Put("native-vfx.json", vfx),
                ["files"] = new[] { new { file = "ability-pov/ability-pov.json", sha256 = Put("ability-pov/ability-pov.json", pov) },
                    new { file = "ability-pov/animation.bin", sha256 = Put("ability-pov/animation.bin", animation) } }
            };
            if (build is not null) manifest["replay_builds"] = new[] { build };
            File.WriteAllText(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(manifest));
            return root;
        }
        var abilityRoot = AbilityBundle("ability-bundle", oldBuild);
        var nextAbilityRoot = AbilityBundle("newer-ability-bundle", newBuild);
        var legacyAbilityRoot = AbilityBundle("legacy-ability-bundle", null);
        var activeField = registry.GetField("active", All)!;
        var previousActive = activeField.GetValue(null);
        var previousVfxRoot = Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_DIR");
        var nativeType = T("NativeVfx");
        var nativeVfx = nativeType.GetProperty("Available", All)!;
        var nativeLoad = nativeType.GetMethod("LoadBundled", All)!;
        var abilityPov = T("AbilityViewmodels");
        var abilityLoad = abilityPov.GetMethod("Load", All)!;
        var abilityCache = abilityPov.GetField("bundled", All)!;
        void SelectAbilityReplay(string build)
        {
            var replay = Activator.CreateInstance(replayType, nonPublic: true)!;
            replayType.GetProperty("Build", All)!.SetValue(replay, build);
            activeField.SetValue(null, replay);
        }
        var previousNearPatch = Environment.GetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF");
        try
        {
            // The exact and scoped gates are checked with the same-release first-person allowance switched off; it has its own checks below.
            Environment.SetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF", "1");
            Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", abilityRoot);
            var initialCache = abilityCache.GetValue(null);
            SelectAbilityReplay(newBuild);
            Check("An incompatible ability bundle leaves a cold cache untouched",
                !(bool)nativeVfx.GetValue(null)! && abilityLoad.Invoke(null, null) is null && ReferenceEquals(abilityCache.GetValue(null), initialCache));

            SelectAbilityReplay(oldBuild);
            var warm = abilityLoad.Invoke(null, null);
            var originalVfx = nativeLoad.Invoke(null, null);
            var matching = (bool)nativeVfx.GetValue(null)! && warm is not null;
            SelectAbilityReplay(newBuild);
            var refused = abilityLoad.Invoke(null, null) is null;
            SelectAbilityReplay(oldBuild);
            Check("Native ability caches remain available only to a matching replay build",
                matching && refused && ReferenceEquals(abilityLoad.Invoke(null, null), warm));

            Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", nextAbilityRoot);
            SelectAbilityReplay(newBuild);
            var nextPov = abilityLoad.Invoke(null, null);
            var nextVfx = nativeLoad.Invoke(null, null);
            Check("World and first-person ability caches load the newly selected compatible bundle",
                (bool)nativeVfx.GetValue(null)! && nextPov is not null && nextVfx is not null &&
                !ReferenceEquals(warm, nextPov) && !ReferenceEquals(originalVfx, nextVfx) &&
                ReferenceEquals(nextPov, abilityLoad.Invoke(null, null)) && ReferenceEquals(nextVfx, nativeLoad.Invoke(null, null)));

            Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", legacyAbilityRoot);
            SelectAbilityReplay(oldBuild);
            var povAvailable = abilityPov.GetProperty("Available", All)!;
            Check("Legacy shared ability assets remain available on the original replay build",
                (bool)nativeVfx.GetValue(null)! && (bool)povAvailable.GetValue(null)!);
            SelectAbilityReplay(newBuild);
            Check("A newer replay requires an explicit shared ability build declaration",
                !(bool)nativeVfx.GetValue(null)! && !(bool)povAvailable.GetValue(null)! && abilityLoad.Invoke(null, null) is null);

            // Scoped claims: classes verified against a newer build's install enable only their own shared world actors.
            const string verifiedClass = "/Game/Characters/Fixture/S0/Ability_E/GameObject_Fixture_Zone";
            const string otherClass = "/Game/Characters/Other/S0/Ability_E/GameObject_Other_Zone";
            string ScopedBundle(string folder, Func<string, string, object?> claims, string? evidenceBuild = null, string[]? evidenceClasses = null, bool changeEvidence = false)
            {
                var root = AbilityBundle(folder, oldBuild);
                var manifestPath = Path.Combine(root, "manifest.json");
                var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
                var evidence = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schema = "mvm-ability-bundle-patch-evidence-1", replay_build = evidenceBuild ?? newBuild,
                    bundle = new { native_vfx_sha256 = manifest["native-vfx.json"]!.GetValue<string>() },
                    verified_classes = evidenceClasses ?? [verifiedClass]
                });
                Directory.CreateDirectory(Path.Combine(root, "compatibility"));
                File.WriteAllBytes(Path.Combine(root, "compatibility", "fixture.json"), evidence);
                var pin = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(evidence));
                if (changeEvidence) File.AppendAllText(Path.Combine(root, "compatibility", "fixture.json"), " ");
                if (claims("compatibility/fixture.json", pin) is { } value) manifest["scoped_replay_builds"] = JsonSerializer.SerializeToNode(value);
                File.WriteAllText(manifestPath, manifest.ToJsonString());
                return root;
            }
            object Claim(string file, string pin, params string[] classes) =>
                new[] { new { replay_build = newBuild, classes, evidence = new { file, sha256 = pin } } };
            var scopedActive = nativeType.GetProperty("ScopedClaimActive", All);
            var drawAvailable = nativeType.GetProperty("DrawAvailable", All);
            var classCompatible = nativeType.GetMethod("IsClassPatchCompatible", All);
            bool Scoped() => (bool)scopedActive!.GetValue(null)!;
            bool Draws() => (bool)drawAvailable!.GetValue(null)!;
            bool ClassOk(string path) => (bool)classCompatible!.Invoke(null, [path])!;
            bool Shared() => (bool)nativeVfx.GetValue(null)!;
            Check("The shared ability bundle exposes a per-class patch gate", scopedActive is not null && drawAvailable is not null && classCompatible is not null);
            if (scopedActive is not null && drawAvailable is not null && classCompatible is not null)
            {
                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", ScopedBundle("scoped-ability-bundle", (file, pin) => Claim(file, pin, verifiedClass)));
                SelectAbilityReplay(newBuild);
                Check("A scoped claim admits only its verified classes on the newer replay build",
                    !Shared() && Scoped() && Draws() && ClassOk(verifiedClass) && ClassOk(verifiedClass + ".GameObject_Fixture_Zone_C") && !ClassOk(otherClass) &&
                    !(bool)povAvailable.GetValue(null)! && abilityLoad.Invoke(null, null) is null);
                Environment.SetEnvironmentVariable("MVM_SCOPED_ABILITY_CLAIMS_OFF", "1");
                var switchedOff = !Scoped() && !Draws() && !ClassOk(verifiedClass);
                Environment.SetEnvironmentVariable("MVM_SCOPED_ABILITY_CLAIMS_OFF", null);
                Check("Scoped claims can be switched off", switchedOff && Scoped());
                SelectAbilityReplay(oldBuild);
                Check("A scoped claim leaves the bundle's own replay build whole",
                    Shared() && !Scoped() && Draws() && ClassOk(verifiedClass) && ClassOk(otherClass));

                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", ScopedBundle("scoped-changed-evidence", (file, pin) => Claim(file, pin, verifiedClass), changeEvidence: true));
                SelectAbilityReplay(newBuild);
                var changedRefused = !Shared() && !Scoped() && !ClassOk(verifiedClass);
                SelectAbilityReplay(oldBuild);
                Check("A claim whose evidence file changed is ignored without disturbing the bundle's own build", changedRefused && Shared());

                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", ScopedBundle("scoped-other-build-evidence", (file, pin) => Claim(file, pin, verifiedClass), evidenceBuild: oldBuild));
                SelectAbilityReplay(newBuild);
                var otherBuildRefused = !Scoped() && !ClassOk(verifiedClass);
                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", ScopedBundle("scoped-unlisted-class", (file, pin) => Claim(file, pin, verifiedClass, otherClass)));
                Check("A claim must match its evidence's replay build and verified classes", otherBuildRefused && !Scoped() && !ClassOk(verifiedClass) && !ClassOk(otherClass));

                var malformed = new (string Name, Func<string, string, object?> Claims)[]
                {
                    ("empty", (_, _) => Array.Empty<object>()),
                    ("not-array", (file, pin) => new { replay_build = newBuild, classes = new[] { verifiedClass }, evidence = new { file, sha256 = pin } }),
                    ("short-build", (file, pin) => new[] { new { replay_build = "13.09", classes = new[] { verifiedClass }, evidence = new { file, sha256 = pin } } }),
                    ("no-classes", (file, pin) => new[] { new { replay_build = newBuild, classes = Array.Empty<string>(), evidence = new { file, sha256 = pin } } }),
                    ("object-path", (file, pin) => new[] { new { replay_build = newBuild, classes = new[] { verifiedClass + ".Zone_C" }, evidence = new { file, sha256 = pin } } }),
                    ("outside-game", (file, pin) => new[] { new { replay_build = newBuild, classes = new[] { "/Engine/Fixture" }, evidence = new { file, sha256 = pin } } }),
                    ("escaping-evidence", (_, pin) => new[] { new { replay_build = newBuild, classes = new[] { verifiedClass }, evidence = new { file = "../fixture.json", sha256 = pin } } }),
                    ("bad-pin", (file, _) => new[] { new { replay_build = newBuild, classes = new[] { verifiedClass }, evidence = new { file, sha256 = "abc" } } }),
                    ("extra-field", (file, pin) => new object[] { new { replay_build = newBuild, classes = new[] { verifiedClass }, evidence = new { file, sha256 = pin }, note = "x" } })
                };
                var malformedRefused = new List<string>();
                foreach (var (name, claims) in malformed)
                {
                    Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", ScopedBundle("scoped-malformed-" + name, claims));
                    SelectAbilityReplay(newBuild);
                    var refusedNew = !Shared() && !Scoped() && !ClassOk(verifiedClass);
                    SelectAbilityReplay(oldBuild);
                    if (refusedNew && !Shared() && !ClassOk(verifiedClass)) malformedRefused.Add(name);
                }
                Check("A malformed scoped claim invalidates the bundle manifest for every build",
                    malformedRefused.Count == malformed.Length, malformed.Select(m => m.Name).Except(malformedRefused).ToArray());
            }

            // First-person ability viewmodels from a bundle built for another patch of the same release line.
            var nearPatch = nativeType.GetMethod("NearPatchBuild", All);
            var povUsable = abilityPov.GetProperty("Available", All)!;
            Check("The shared ability bundle exposes a same-release first-person allowance", nearPatch is not null);
            if (nearPatch is not null)
            {
                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", abilityRoot);
                SelectAbilityReplay(newBuild);
                var offRefused = abilityLoad.Invoke(null, null) is null && !(bool)povUsable.GetValue(null)! && nearPatch.Invoke(null, [abilityRoot]) is null;
                Environment.SetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF", null);
                Check("World effects and first-person ability viewmodels load from a bundle built for another patch of the same release",
                    offRefused && (string?)nearPatch.Invoke(null, [abilityRoot]) == oldBuild && (bool)povUsable.GetValue(null)! &&
                    abilityLoad.Invoke(null, null) is not null && (bool)nativeVfx.GetValue(null)! && nativeLoad.Invoke(null, null) is not null);
                SelectAbilityReplay("++Ares-Core+release-14.01");
                Check("Another release line keeps world effects and first-person ability viewmodels off",
                    nearPatch.Invoke(null, [abilityRoot]) is null && !(bool)povUsable.GetValue(null)! && abilityLoad.Invoke(null, null) is null && !(bool)nativeVfx.GetValue(null)!);
                SelectAbilityReplay(oldBuild);
                Check("The bundle's own replay build is not reported as another patch",
                    nearPatch.Invoke(null, [abilityRoot]) is null && abilityLoad.Invoke(null, null) is not null && (bool)nativeVfx.GetValue(null)!);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF", previousNearPatch);
            activeField.SetValue(null, previousActive);
            Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", previousVfxRoot);
        }

        var selectionApp = Path.Combine(output, "recorded-vfx-app");
        var selectionRoot = Path.Combine(selectionApp, "packs", "recorded-vfx", newBuild);
        Directory.CreateDirectory(selectionRoot);
        var selectionPath = Path.Combine(selectionRoot, "selection.json");
        const string selectionSchema = "mvm-recorded-vfx-selection-1";
        var selectionPin = new string('b', 64);
        void WriteSelection(string build, string pin) => File.WriteAllText(selectionPath,
            JsonSerializer.Serialize(new { schema = selectionSchema, replay_build = build, manifest_sha256 = pin }));
        var localSelection = T("NativeVfxScene").GetMethod("ReadLocalRecordedWorldSelection", All);
        object? ReadSelection(string build) => localSelection!.Invoke(null, [selectionApp, build]);
        bool RefusesSelection(string build)
        {
            if (localSelection is null) return false;
            try { _ = ReadSelection(build); return false; }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { return true; }
        }
        WriteSelection(newBuild, selectionPin.ToUpperInvariant());
        Check("Recorded effect selection uses the exact app-local build path and its independent pin",
            localSelection is not null && ReadSelection(newBuild) is ValueTuple<string, string> selected &&
            selected.Item1 == selectionRoot && selected.Item2 == selectionPin &&
            ReadSelection(oldBuild) is null && ReadSelection(@"..\..\outside") is null);
        WriteSelection(oldBuild, selectionPin);
        var wrongSelectionBuild = RefusesSelection(newBuild);
        WriteSelection(newBuild, "not-a-sha");
        var wrongSelectionPin = RefusesSelection(newBuild);
        File.WriteAllText(selectionPath, $$"""{"schema":"{{selectionSchema}}","replay_build":"{{newBuild}}","manifest_sha256":"{{selectionPin}}","manifest_sha256":"{{selectionPin}}"}""");
        var duplicateSelectionField = RefusesSelection(newBuild);
        File.WriteAllText(selectionPath, new string(' ', 4097));
        Check("Recorded effect selection refuses mismatched builds, malformed pins, duplicates and oversized receipts",
            wrongSelectionBuild && wrongSelectionPin && duplicateSelectionField && RefusesSelection(newBuild));

        var configMethod = T("NativeVfxScene").GetMethod("RecordedWorldConfiguration", All)!;
        var previousAppBase = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
        var previousRecordedDirectory = Environment.GetEnvironmentVariable("MVM_RECORDED_VFX_DIR");
        var previousRecordedPin = Environment.GetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256");
        var recordedSwitches = new[] { "MVM_NATIVE_VFX_OFF", "MVM_ABILITIES_OFF", "MVM_RECORDED_KIT_VFX_OFF", "MVM_PLAYERS_OFF" };
        var previousRecordedSwitches = recordedSwitches.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", selectionApp + Path.DirectorySeparatorChar);
            foreach (var name in recordedSwitches) Environment.SetEnvironmentVariable(name, null);
            SelectAbilityReplay(newBuild);
            object Config() => configMethod.Invoke(null, [activeField.GetValue(null)])!;
            object? Assets(object config) => config.GetType().GetProperty("Assets", All)!.GetValue(config);
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_DIR", null);
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256", null);
            WriteSelection(newBuild, selectionPin);
            var normal = Assets(Config());
            var diagnosticDirectory = Path.Combine(output, "diagnostic-recorded-vfx");
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_DIR", diagnosticDirectory);
            var incomplete = Config();
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256", new string('c', 64));
            var diagnostic = Assets(Config());
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_DIR", null);
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256", null);
            WriteSelection(newBuild, new string('d', 64));
            var cached = Assets(Config());
            resetPacks.Invoke(null, null);
            var refreshed = Assets(Config());
            Check("Recorded effect selection retries after rediscovery and diagnostic overrides require both pins",
                Equals(normal, (selectionRoot, selectionPin)) && Equals(cached, normal) &&
                Assets(incomplete) is null && (bool)incomplete.GetType().GetProperty("Invalid", All)!.GetValue(incomplete)! &&
                Equals(diagnostic, (diagnosticDirectory, new string('c', 64))) &&
                Equals(refreshed, (selectionRoot, new string('d', 64))));

            var replay = activeField.GetValue(null)!;
            var effectsPath = Path.Combine(selectionApp, "recorded-effects.json");
            var sharedAbilityPath = Path.Combine(selectionApp, "shared-abilities.json");
            File.WriteAllText(effectsPath, "{}");
            var playerDirectory = Directory.CreateDirectory(Path.Combine(selectionApp, "source-players"));
            File.WriteAllText(Path.Combine(playerDirectory.FullName, "players-manifest.json"), "{}");
            var layerType = T("PackLayer");
            replayType.GetProperty("RecordedEffects", All)!.SetValue(replay,
                Activator.CreateInstance(layerType, effectsPath, selectionPin, default(JsonElement)));
            replayType.GetProperty("Abilities", All)!.SetValue(replay,
                Activator.CreateInstance(layerType, sharedAbilityPath, selectionPin, default(JsonElement)));
            var statusMethod = T("NativeVfxScene").GetMethod("RecordedWorldStatus", All)!;
            string Status(string sharedRoot)
            {
                Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", sharedRoot);
                var result = statusMethod.Invoke(null, [replay])!;
                return result.GetType().GetField("Item1")!.GetValue(result)!.ToString()!;
            }
            var missingSharedStatus = Status(nextAbilityRoot);
            File.WriteAllText(sharedAbilityPath, "{}");
            var incompatibleSharedStatus = Status(abilityRoot);
            Check("Pinned recorded effects remain eligible with a missing or incompatible shared ability route",
                missingSharedStatus == "Pending" && incompatibleSharedStatus == "Pending", new[] { missingSharedStatus, incompatibleSharedStatus });
            Check("An available shared ability route keeps pinned recorded effects eligible", Status(nextAbilityRoot) == "Pending");
        }
        finally
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", previousAppBase);
            activeField.SetValue(null, previousActive);
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_DIR", previousRecordedDirectory);
            Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256", previousRecordedPin);
            Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_DIR", previousVfxRoot);
            foreach (var (name, value) in previousRecordedSwitches) Environment.SetEnvironmentVariable(name, value);
            resetPacks.Invoke(null, null);
        }

        CheckRecordedWorldRefresh(T, Check, output);
        var validateRecorded = nativeType.GetMethod("ValidateRecordedAssets", All)!;
        string RecordedMeshBundle(string folder, float[]? firstMatrix, string[]? extraFiles = null)
        {
            var glb = VistaScene(folder, 1, firstMatrix: firstMatrix);
            const string mesh = "/Game/Fixture/SM_RecordedMaterialFixture";
            var metadata = Path.Combine(folder, "native-vfx.json");
            File.WriteAllText(metadata, JsonSerializer.Serialize(new
            {
                schema = "mvm-native-vfx-1", actors = new { }, materials = new { }, particles = new { },
                meshes = new Dictionary<string, object> { [mesh] = new { file = Path.GetFileName(glb), slots = Array.Empty<string>() } }
            }));
            string Digest(string file) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
            var metadataPin = Digest(metadata);
            var manifest = Path.Combine(folder, "manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["replay_builds"] = new[] { newBuild }, ["native-vfx.json"] = metadataPin,
                ["files"] = new[] { new { file = Path.GetFileName(metadata), sha256 = metadataPin },
                    new { file = Path.GetFileName(glb), sha256 = Digest(glb) } }
                    .Concat((extraFiles ?? []).Select(file => new { file, sha256 = new string('0', 64) }))
            }));
            return Digest(manifest);
        }
        var validRecordedMesh = Path.Combine(output, "valid-recorded-vfx-mesh");
        var validRecordedPin = RecordedMeshBundle(validRecordedMesh, null);
        var recordedMeshReport = validateRecorded.Invoke(null, [validRecordedMesh, validRecordedPin, newBuild])!;
        Check("Recorded effect asset validation accepts a pinned valid mesh",
            (string?)recordedMeshReport.GetType().GetProperty("Status", All)!.GetValue(recordedMeshReport) == "passed" &&
            (int?)recordedMeshReport.GetType().GetProperty("Meshes", All)!.GetValue(recordedMeshReport) == 1);
        var shearedRecordedMesh = Path.Combine(output, "sheared-recorded-vfx-mesh");
        var shearedRecordedPin = RecordedMeshBundle(shearedRecordedMesh, [1, 0, 0, 0, .5f, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
        Exception? rejectedRecordedMesh = null;
        try { _ = validateRecorded.Invoke(null, [shearedRecordedMesh, shearedRecordedPin, newBuild]); }
        catch (TargetInvocationException error) { rejectedRecordedMesh = error.InnerException; }
        Check("Recorded effect asset validation rejects a pin-correct non-decomposable mesh",
            rejectedRecordedMesh is InvalidDataException && rejectedRecordedMesh.Message.Contains("world.glb", StringComparison.Ordinal),
            rejectedRecordedMesh?.Message);

        var oversizedRecordedBundle = Path.Combine(output, "oversized-recorded-vfx-bundle");
        var largeMeshFiles = Enumerable.Range(0, 4).Select(index => $"large-{index}.glb").ToArray();
        var oversizedRecordedPin = RecordedMeshBundle(oversizedRecordedBundle, null, largeMeshFiles);
        Exception? rejectedOversizedBundle = null;
        try
        {
            foreach (var file in largeMeshFiles)
            {
                using var stream = File.Create(Path.Combine(oversizedRecordedBundle, file));
                stream.SetLength(64L << 20);
            }
            _ = validateRecorded.Invoke(null, [oversizedRecordedBundle, oversizedRecordedPin, newBuild]);
        }
        catch (TargetInvocationException error) { rejectedOversizedBundle = error.InnerException; }
        finally
        {
            foreach (var file in largeMeshFiles) File.Delete(Path.Combine(oversizedRecordedBundle, file));
        }
        Check("Recorded effect admission rejects an oversized bundle before hashing its payloads",
            rejectedOversizedBundle is InvalidDataException && rejectedOversizedBundle.Message.Contains("total byte limit", StringComparison.Ordinal),
            rejectedOversizedBundle?.Message);

        // Native sequence planning reads a real tiny project, but stops before
        // PrepareSequence constructs a stage or render target.
        var media = new byte[] { 1 };
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(media)).ToLowerInvariant();
        var mediaFolder = Path.Combine(output, "media");
        Directory.CreateDirectory(mediaFolder);
        File.WriteAllBytes(Path.Combine(mediaFolder, sha + ".vrf"), media);
        var shotId = Guid.NewGuid().ToString("D");
        object Key(long time) => new { Id = Guid.NewGuid().ToString("D"), TimeMs = time, X = 0, Y = 0, Z = 0, Yaw = 0, Pitch = 0, Roll = 0, Fov = 90, Cut = false };
        var projectPath = Path.Combine(output, "timing.mvmproject");
        File.WriteAllText(projectPath, JsonSerializer.Serialize(new
        {
            SchemaVersion = 2, ProjectId = Guid.NewGuid().ToString("D"), Name = "Timing fixture", CreatedUtc = DateTimeOffset.UtcNow,
            Demos = new[] { new { Id = sha, RelativePath = "media/" + sha + ".vrf", Metadata = new { file_name = "fixture.vrf", size_bytes = 1, source_sha256 = sha, duration_ms = 1000, branch = "fixture", replay_version = "fixture", metadata_status = "readable", offline_parser_known_layout = false } } },
            SelectedDemoId = sha,
            Camera = new { Shots = new[] { new { Id = shotId, Name = "Short shot", DemoId = sha, Keys = new[] { Key(0), Key(42) } } }, SelectedShotId = shotId }
        }));
        var nativeSource = T("NativeStage").GetMethod("LoadSequence", All)!.Invoke(null, [projectPath, Path.Combine(output, "frames"), 24, false, null, CancellationToken.None])!;
        var countMember = nativeSource.GetType().GetProperty("Count", All);
        var nativeCount = (int)(countMember is null ? nativeSource.GetType().GetField("Count", All)!.GetValue(nativeSource)! : countMember.GetValue(nativeSource)!);
        Check("Native PNG sequence planning also emits the endpoint only once", nativeCount == 2, nativeCount);
        CheckReplayCacheActivationRace(T, Check, output);
        CheckRegisteredMapScenePin(T("AutomaticReplayInventory"), Check, output);
        File.WriteAllText(Path.Combine(output, "timing.json"), JsonSerializer.Serialize(new { Passed = failed == 0, Failed = failed, Checks = results.Count, Results = results, Scope = "Compiled replay frame planning, actor state, pack selection and replay cache isolation checks. No full replay or scene load, GPU, app window or encoder." }, new JsonSerializerOptions { WriteIndented = true }));
        return failed == 0 ? 0 : 1;
    }

    static void CheckRecordedWorldRefresh(Func<string, Type> type, Action<string, bool, object?> check, string output)
    {
        const string build = "++Ares-Core+release-13.09";
        const string otherBuild = "++Ares-Core+release-13.10";
        const string effect = "/Game/Characters/Fixture/FXC_Fixture";
        const string particle = "/Game/Characters/Fixture/PS_Fixture";
        const long duration = 1000;
        const int owner = 41;
        var app = Directory.CreateDirectory(Path.Combine(output, "recorded-world-refresh")).FullName;
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(app, "source-players")).FullName, "players-manifest.json"), "{}");
        var replaySha = new string('a', 64);
        var matchSha = new string('b', 64);
        string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var dependency = "{}"u8.ToArray();
        var native = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-native-vfx-1", materials = new { }, meshes = new { },
            actors = new Dictionary<string, object> { [effect] = new { hud = new[] { new { component = "Fixture3P", particle,
                perspective = "3P", key = "EmitterTemplate3P", attach_point = "root", start_active = true } } } },
            particles = new Dictionary<string, object> { [particle] = new { emitters = new[] { new { required = new
                { properties = new { bUseLocalSpace = true } } } } } }
        });
        (string Path, string ManifestPin) Stage(string targetBuild)
        {
            var directory = Directory.CreateDirectory(Path.Combine(app, "packs", "recorded-vfx", targetBuild)).FullName;
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["replay_builds"] = new[] { targetBuild }, ["native-vfx.json"] = Digest(native),
                ["files"] = new[] { new { file = "native-vfx.json", sha256 = Digest(native) },
                    new { file = "dependency.json", sha256 = Digest(dependency) } }
            });
            File.WriteAllBytes(Path.Combine(directory, "native-vfx.json"), native);
            File.WriteAllBytes(Path.Combine(directory, "dependency.json"), dependency);
            File.WriteAllBytes(Path.Combine(directory, "manifest.json"), manifest);
            return (directory, Digest(manifest));
        }
        void Select((string Path, string ManifestPin) pack, string targetBuild) => File.WriteAllText(Path.Combine(pack.Path, "selection.json"),
            JsonSerializer.Serialize(new { schema = "mvm-recorded-vfx-selection-1", replay_build = targetBuild, manifest_sha256 = pack.ManifestPin }));
        Select(Stage(otherBuild), otherBuild);
        var effects = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-recorded-ability-effects-2", source_replay_sha256 = replaySha, source_match_sha256 = matchSha,
            duration_ms = duration, participants = Enumerable.Range(0, 10).Select(i => new { character_guid = owner + i, player = i }),
            effects = new[] { new { time_ms = 100, character_guid = owner, native_character_guid = owner, player = 0,
                kind = "play", path = effect, path_basis = "recorded", stop_ms = 300 } },
            resources = Array.Empty<object>()
        });
        var effectsPath = Path.Combine(app, "recorded-effects.json");
        File.WriteAllBytes(effectsPath, effects);
        var replayType = type("ReplayPack");
        var replay = Activator.CreateInstance(replayType, nonPublic: true)!;
        replayType.GetProperty("Build", All)!.SetValue(replay, build);
        replayType.GetProperty("ReplaySha256", All)!.SetValue(replay, replaySha);
        replayType.GetProperty("MatchDataSha256", All)!.SetValue(replay, matchSha);
        replayType.GetProperty("DurationMs", All)!.SetValue(replay, duration);
        replayType.GetProperty("RecordedEffects", All)!.SetValue(replay, Activator.CreateInstance(type("PackLayer"), effectsPath,
            Digest(effects), JsonSerializer.SerializeToElement(new { effects = 1, resources = 0 })));

        var matchType = type("MatchData");
        var match = RuntimeHelpers.GetUninitializedObject(matchType);
        var playerType = type("MatchPlayer");
        var players = Array.CreateInstance(playerType, 10);
        for (var i = 0; i < players.Length; i++)
            players.SetValue(Activator.CreateInstance(playerType, i, owner + i, 100 + i, "Fixture", "Fixture",
                false, i < 5 ? 'A' : 'B', false, i == 0, 0u, $"Fixture {i}"), i);
        var playerData = matchType.GetNestedType("PlayerData", All)!;
        var tracks = Array.CreateInstance(playerData, players.Length);
        tracks.SetValue(Activator.CreateInstance(playerData, nonPublic: true), 0);
        matchType.GetField("data", All)!.SetValue(match, tracks);
        matchType.GetField("<DurationMs>k__BackingField", All)!.SetValue(match, duration);
        matchType.GetField("<Players>k__BackingField", All)!.SetValue(match, players);
        matchType.GetField("<Rounds>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchRound"), 0));
        matchType.GetField("<Kills>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchKill"), 0));
        matchType.GetField("<Deaths>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchKill"), 0));
        matchType.GetProperty("SourceMatchSha256", All)!.SetValue(match, matchSha);
        var matchCache = matchType.GetField("bundled", All)!.GetValue(null)!;
        var cacheType = matchCache.GetType();
        var cacheGate = cacheType.GetField("gate", All)!.GetValue(matchCache)!;
        var key = cacheType.GetField("pack", All)!;
        var value = cacheType.GetField("value", All)!;
        var replayPacks = type("ReplayPacks");
        var active = replayPacks.GetField("active", All)!;
        var priorActive = active.GetValue(null);
        var priorApp = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
        var switches = new[] { "MVM_RECORDED_VFX_DIR", "MVM_RECORDED_VFX_MANIFEST_SHA256", "MVM_NATIVE_VFX_OFF",
            "MVM_ABILITIES_OFF", "MVM_RECORDED_KIT_VFX_OFF", "MVM_PLAYERS_OFF" };
        var priorSwitches = switches.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var scene = type("NativeVfxScene");
        var status = scene.GetMethod("RecordedWorldStatus", All)!;
        var refresh = scene.GetMethod("RefreshRecordedWorldAsync", All);
        var reset = scene.GetMethod("RediscoverRecordedWorld", All)!;
        var raster = scene.GetMethod("RasterWorld", All)!;
        var pose = Activator.CreateInstance(type("CameraPose"), 0d, 0d, 0d, 0d, 0d, 0d, 60d)!;
        var frame = Activator.CreateInstance(type("ReplayFrame"), 0L, pose, -1, -1, false, false, "Verification",
            "CompactRogue", "strict_segmented", "source_inferred", false, false, Enum.Parse(type("PovKind"), "None"), -1, -1)!;
        (string Status, int Bindings) Status()
        {
            var result = status.Invoke(null, [replay])!;
            return (result.GetType().GetField("Item1")!.GetValue(result)!.ToString()!,
                (int)result.GetType().GetField("Item2")!.GetValue(result)!);
        }
        void Refresh(bool canPublish = true)
        {
            if (refresh is not null)
                ((Task<bool>)refresh.Invoke(null, [replay, new Func<bool>(() => canPublish)])!).GetAwaiter().GetResult();
            else if (canPublish)
                raster.Invoke(null, [frame]);
        }
        void CheckStatus(string name, string expected, int bindings = 0)
        {
            var actual = Status();
            check(name, actual == (expected, bindings), new { actual.Status, actual.Bindings });
        }
        object? priorKey, priorValue;
        lock (cacheGate)
        {
            priorKey = key.GetValue(matchCache);
            priorValue = value.GetValue(matchCache);
            key.SetValue(matchCache, replay);
            value.SetValue(matchCache, match);
        }
        try
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", app + Path.DirectorySeparatorChar);
            foreach (var name in switches) Environment.SetEnvironmentVariable(name, null);
            active.SetValue(null, replay);
            Refresh();
            CheckStatus("Recorded effect refresh ignores a neighboring bundle for another build", "Unconfigured");
            var exact = Stage(build);
            Select(exact, build);
            Refresh();
            CheckStatus("Recorded effect refresh binds an exact newly installed bundle on the active replay", "Bound", 1);
            // Establish the old route's working control separately so both lifecycle regressions run on the baseline.
            if (refresh is null) { reset.Invoke(null, [false]); Refresh(); }
            var dependencyPath = Path.Combine(exact.Path, "dependency.json");
            File.Delete(dependencyPath);
            if (refresh is not null)
            {
                Refresh(canPublish: false);
                CheckStatus("A discarded recorded effect refresh preserves the current binding", "Bound", 1);
            }
            Refresh();
            CheckStatus("Recorded effect refresh rejects a missing pinned dependency on the active replay", "Unavailable");
            if (refresh is null) { reset.Invoke(null, [false]); Refresh(); }
            File.WriteAllBytes(dependencyPath, dependency);
            Refresh();
            CheckStatus("Recorded effect refresh rebinds a repaired dependency under the unchanged manifest pin", "Bound", 1);
            if (refresh is not null)
            {
                var rediscover = replayPacks.GetMethod("RediscoverInventory", All) ?? replayPacks.GetMethod("Rediscover", All)!;
                rediscover.Invoke(null, null);
                CheckStatus("Replay inventory refresh preserves the verified recorded effect binding", "Bound", 1);
            }
        }
        finally
        {
            active.SetValue(null, priorActive);
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", priorApp);
            foreach (var (name, oldValue) in priorSwitches) Environment.SetEnvironmentVariable(name, oldValue);
            reset.Invoke(null, [false]);
            lock (cacheGate)
            {
                key.SetValue(matchCache, priorKey);
                value.SetValue(matchCache, priorValue);
            }
        }
    }

    static void CheckLoaderRegistry(Func<string, Type> type, Action<string, bool, object?> check, string output)
    {
        var demo = type("DemoInfo");
        var loader = type("LoaderWindow");
        var listType = typeof(List<>).MakeGenericType(demo);
        var refresh = loader.GetMethod("RefreshDemoList", All)!;
        var replay = Path.Combine(output, "registered-replay.vrf");
        object Card(string title, bool supported, string? path = null, char sha = 'a')
        {
            var card = Activator.CreateInstance(demo, path ?? replay, title, "Fixture", Array.Empty<(string, string)>(), supported,
                supported ? null : "Missing exact map assets")!;
            demo.GetProperty("Sha256", All)!.SetValue(card, new string(sha, 64));
            return card;
        }
        System.Collections.IList Rows(params object[] cards)
        {
            var list = (System.Collections.IList)Activator.CreateInstance(listType)!;
            foreach (var card in cards) list.Add(card);
            return list;
        }
        var requestedDemo = loader.GetField("requestedDemo", All);
        System.Collections.IList Refresh(bool live, object initial, object? current, object? requested = null, object? watched = null, object? manual = null)
        {
            // Exercise the real list refresh while leaving the WPF page uninitialized.
            var window = RuntimeHelpers.GetUninitializedObject(loader);
            loader.GetProperty("DiscoveryFolderOverride", All)!.SetValue(window, Path.Combine(output, "watched-demos"));
            loader.GetField("liveRegistry", All)!.SetValue(window, live);
            loader.GetField("bundledDemos", All)!.SetValue(window, Rows(initial));
            loader.GetField("registryDemos", All)!.SetValue(window, current is null ? Rows() : Rows(current));
            loader.GetField("actualDemos", All)!.SetValue(window, watched is null ? Rows() : Rows(watched));
            loader.GetField("manualDemos", All)!.SetValue(window, manual is null ? Rows() : Rows(manual));
            requestedDemo?.SetValue(window, requested);
            refresh.Invoke(window, null);
            return (System.Collections.IList)loader.GetField("demos", All)!.GetValue(window)!;
        }
        var initialBlocked = Card("Initial blocked replay", false);
        var freshReady = Card("Fresh ready replay", true);
        var initialReady = Card("Initial ready replay", true);
        var freshBlocked = Card("Fresh blocked replay", false);
        void CheckCard(string name, System.Collections.IList actual, object expected)
        {
            var card = actual.Count == 1 ? actual[0] : null;
            check(name, ReferenceEquals(card, expected), new
            {
                actual.Count,
                Title = card is null ? null : demo.GetProperty("Title", All)!.GetValue(card),
                Supported = card is null ? null : demo.GetProperty("Supported", All)!.GetValue(card)
            });
        }
        CheckCard("Loader refresh replaces a blocked initial registry card with its ready row", Refresh(true, initialBlocked, freshReady), freshReady);
        CheckCard("Loader refresh replaces a ready initial registry card when the replay is blocked", Refresh(true, initialReady, freshBlocked), freshBlocked);
        var disappeared = Refresh(true, initialReady, null);
        check("Loader refresh removes an initial replay missing from the current registry", disappeared.Count == 0, disappeared.Count);
        CheckCard("Loader refresh preserves the injected static inspector list", Refresh(false, initialReady, freshBlocked), initialReady);
        if (requestedDemo is not null)
        {
            var requestedPath = Path.Combine(output, "requested-replay.vrf");
            var requested = Card("Requested replay", true, requestedPath, 'b');
            var watchedOrManual = Card("Current replay inspection", false, requestedPath, 'b');
            var withRequested = Refresh(true, initialBlocked, freshReady, requested);
            var withWatched = Refresh(true, initialBlocked, freshReady, requested, watched: watchedOrManual);
            var withManual = Refresh(true, initialBlocked, freshReady, requested, manual: watchedOrManual);
            check("Loader refresh keeps a requested replay beside the registry and gives current inspections precedence",
                withRequested.Count == 2 && withRequested.Contains(requested) && withRequested.Contains(freshReady) &&
                withWatched.Count == 2 && withWatched.Contains(watchedOrManual) && withWatched.Contains(freshReady) &&
                withManual.Count == 2 && withManual.Contains(watchedOrManual) && withManual.Contains(freshReady), null);

            var blockedAlias = Card("Requested blocked alias", false, requestedPath);
            var readyAlias = Card("Requested ready alias", true, requestedPath);
            CheckCard("A fresh ready registry row takes precedence over a blocked requested path for the same replay",
                Refresh(true, initialBlocked, freshReady, blockedAlias), freshReady);
            CheckCard("A fresh blocked registry row takes precedence over a ready requested path for the same replay",
                Refresh(true, initialReady, freshBlocked, readyAlias), freshBlocked);

            var cacheRoot = (string)type("AutomaticReplayImport").GetProperty("CacheRoot", All)!.GetValue(null)!;
            var cachedPath = Path.Combine(cacheRoot, "packs", new string('c', 64), "replay.vrf");
            var unaccepted = Card("Previously ready cached request", true, cachedPath, 'c');
            CheckCard("A requested cached replay cannot keep a ready row after acceptance is revoked",
                Refresh(true, initialReady, freshReady, unaccepted), freshReady);
        }
    }

    static void CheckInstalledDemoPolling(Func<string, Type> type, Action<string, bool, object?> check, string output, string sceneSource)
    {
        const string codename = "InstalledFixture";
        const string build = "++Ares-Core+release-13.09";
        const string nativePackage = "/Game/Maps/InstalledFixture/InstalledFixture";
        var app = Directory.CreateDirectory(Path.Combine(output, "installed-demo-polling")).FullName;
        var watched = Directory.CreateDirectory(Path.Combine(app, "packs", "fixture-replay")).FullName;
        var mapRoot = Path.Combine(app, "packs", "fixture-map");
        var manifest = Path.Combine(mapRoot, "map-manifest.json");
        var world = Path.Combine(mapRoot, "world.glb");
        var replayPath = Path.Combine(watched, "replay.vrf");
        var aliasPath = Path.Combine(output, "installed-replay-alias.vrf");
        string Pin(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var replayBytes = "Installed replay card fixture"u8.ToArray();
        var replaySha = Pin(replayBytes);
        var scene = File.ReadAllBytes(sceneSource);
        var map = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-map-pack-1", codename, name = "Installed fixture", placeholder = false,
            scene = new { file = "world.glb", sha256 = Pin(scene), leaves = 2 }
        });
        var mapSha = Pin(map);
        File.WriteAllBytes(replayPath, replayBytes);
        File.WriteAllBytes(aliasPath, replayBytes);
        var match = new[] { "match-data.json", "player-tracks.bin", "gunfire.json", "manifest.json" }
            .ToDictionary(file => file, file => new { file = "match/" + file, sha256 = new string('b', 64) });
        File.WriteAllBytes(Path.Combine(watched, "replay-manifest.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-replay-pack-1", id = "installed-fixture", replay_sha256 = replaySha, replay_bytes = replayBytes.Length,
            build, duration_ms = 1000, map = new { codename, name = "Installed fixture", package = nativePackage },
            replay = new { file = "replay.vrf", sha256 = replaySha }, recording_player = new { character_guid = (int?)null },
            layers = new { match }, counts = new { players = 10, rounds = 1, kills = 0, self_kills = 0, track_samples = 0,
                weapon_windows = 0, shots = 0, impacts = 0, events = new { } },
            preparation = new { schema = "mvm-replay-preparation-receipt-1", map_inventory = new
                { codename, native_package = nativePackage, replay_builds = new[] { build }, manifest_sha256 = mapSha, manifest_path = manifest } }
        }));

        var registry = type("ReplayPacks");
        var reset = registry.GetMethod("Rediscover", All)!;
        var activeSelection = registry.GetProperty("ActiveSelection", All)!;
        var preparation = type("AutomaticReplayImport");
        var discovery = type("DemoDiscovery");
        var launcher = type("StudioLauncher");
        var demo = type("DemoInfo");
        var watchInstalled = launcher.GetMethod("WatchInstalledDemos", All);
        var refreshInstalledAlias = launcher.GetMethod("RefreshInstalledAlias", All);
        var refreshAlias = refreshInstalledAlias ?? preparation.GetMethod("Update", All)!;
        var scan = discovery.GetMethod("ScanOnceAsync", All)!;
        var inspect = launcher.GetMethod("Inspect", All)!.CreateDelegate(typeof(Func<,>).MakeGenericType(typeof(string), demo));
        var revision = preparation.GetProperty("Revision", All)!.GetMethod!.CreateDelegate<Func<long>>();
        IDisposable Watch(string folder) => (IDisposable)(watchInstalled is null
            ? discovery.GetConstructors(All).Single().Invoke([folder, inspect, TimeSpan.FromMilliseconds(40), revision])
            : watchInstalled.Invoke(null, [folder, TimeSpan.FromMilliseconds(40), null])!);
        object[] Poll(IDisposable watcher)
        {
            var task = (Task)scan.Invoke(watcher, null)!;
            task.GetAwaiter().GetResult();
            var snapshot = task.GetType().GetProperty("Result")!.GetValue(task)!;
            return ((System.Collections.IEnumerable)snapshot.GetType().GetProperty("Demos", All)!.GetValue(snapshot)!).Cast<object>().ToArray();
        }
        (bool Supported, bool Pending, string? Sha, string? Reason) ReadCard(object card) =>
            ((bool)demo.GetProperty("Supported", All)!.GetValue(card)!, (bool)demo.GetProperty("InspectionPending", All)!.GetValue(card)!,
                (string?)demo.GetProperty("Sha256", All)!.GetValue(card), (string?)demo.GetProperty("UnsupportedReason", All)!.GetValue(card));
        (bool Supported, bool Pending, string? Sha, string? Reason) Read(IDisposable watcher) => ReadCard(Poll(watcher).Single());
        bool Known((bool Supported, bool Pending, string? Sha, string? Reason) card) => card.Sha == replaySha && !card.Pending;
        bool SameAlias(object card, bool supported) => Known(ReadCard(card)) && ReadCard(card).Supported == supported &&
            (string?)demo.GetProperty("Path", All)!.GetValue(card) == aliasPath;
        object LoaderAlias(object card, bool requested)
        {
            var loader = type("LoaderWindow");
            var window = RuntimeHelpers.GetUninitializedObject(loader);
            System.Collections.IList Rows(params object[] cards)
            {
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(demo))!;
                foreach (var row in cards) list.Add(row);
                return list;
            }
            loader.GetProperty("DiscoveryFolderOverride", All)!.SetValue(window, watched);
            loader.GetField("liveRegistry", All)!.SetValue(window, true);
            foreach (var name in new[] { "bundledDemos", "registryDemos", "actualDemos" })
                loader.GetField(name, All)!.SetValue(window, Rows());
            loader.GetField("manualDemos", All)!.SetValue(window, requested ? Rows() : Rows(card));
            if (requested) loader.GetField("requestedDemo", All)!.SetValue(window, card);
            loader.GetMethod("RefreshDemoList", All)!.Invoke(window, null);
            return ((System.Collections.IList)loader.GetField("demos", All)!.GetValue(window)!)[0]!;
        }
        var previousApp = AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
        var previousRoots = Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
        IDisposable? watcher = null;
        try
        {
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", app + Path.DirectorySeparatorChar);
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", null);
            reset.Invoke(null, null);
            var before = activeSelection.GetValue(null);
            var noService = preparation.GetField("service", All)!.GetValue(null) is null;
            watcher = Watch(watched);
            Poll(watcher);
            var initial = Read(watcher);
            check("Installed replay polling initially reports missing map assets without preparation tools",
                noService && Known(initial) && !initial.Supported && initial.Reason?.Contains("is not on this PC yet", StringComparison.Ordinal) == true && !initial.Reason.Contains('('), initial.ToString());
            var alias = inspect.DynamicInvoke(aliasPath)!;
            check("The external alias initially identifies the same blocked replay", SameAlias(alias, false), ReadCard(alias).ToString());
            using var aliasLock = File.Open(aliasPath, FileMode.Open, FileAccess.Read, FileShare.None);

            using var absent = Watch(Path.Combine(app, "no-watched-folder"));
            var notifications = 0;
            var changed = new Action<object>(_ => Interlocked.Increment(ref notifications));
            discovery.GetEvent("Changed", All)!.GetAddMethod(nonPublic: true)!.Invoke(absent, [changed]);
            Poll(absent);
            var beforeInstall = notifications;
            using (File.Open(replayPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Directory.CreateDirectory(mapRoot);
                File.WriteAllBytes(world, scene);
                File.WriteAllBytes(manifest, map);
                var ready = Read(watcher);
                check("Installing the pinned map makes the same locked replay ready without rehashing", Known(ready) && ready.Supported, ready.ToString());
                check("Installed map changes notify even when the watched replay folder is absent", Poll(absent).Length == 0 && notifications > beforeInstall, notifications);
                check("The loader refreshes a browsed external alias after map installation", SameAlias(LoaderAlias(alias, false), true), null);
                check("The loader refreshes a command-line external alias after map installation", SameAlias(LoaderAlias(alias, true), true), null);
                alias = refreshAlias.Invoke(null, [alias])!;
                check("Installing the pinned map makes the locked external alias ready at its own path", SameAlias(alias, true), ReadCard(alias).ToString());
            }
            if (watchInstalled is null)
            {
                // Seed the old poller with a ready card so the scene-removal regression also runs on the baseline.
                watcher.Dispose();
                reset.Invoke(null, null);
                watcher = Watch(watched);
                Poll(watcher);
                _ = Read(watcher);
            }
            if (refreshInstalledAlias is null)
            {
                // Give the legacy updater a ready card to test the reverse transition independently.
                var pack = registry.GetMethod("ForSha", All)!.Invoke(null, [replaySha]);
                alias = launcher.GetMethod("Card", All, [type("ReplayPack"), typeof(string)])!.Invoke(null, [pack, aliasPath])!;
            }
            using (File.Open(replayPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                File.Delete(world);
                var blocked = Read(watcher);
                check("Removing the pinned scene blocks the same installed replay while its manifest remains", Known(blocked) && !blocked.Supported && Pin(File.ReadAllBytes(manifest)) == mapSha, blocked.ToString());
                check("The loader blocks a browsed external alias after scene removal", SameAlias(LoaderAlias(alias, false), false), null);
                check("The loader blocks a command-line external alias after scene removal", SameAlias(LoaderAlias(alias, true), false), null);
                alias = refreshAlias.Invoke(null, [alias])!;
                var aliasBlocked = SameAlias(alias, false);
                check("Removing the pinned scene blocks the same locked external alias", aliasBlocked, ReadCard(alias).ToString());
                File.WriteAllBytes(world, scene);
                var repaired = Read(watcher);
                check("Restoring the exact scene makes the same locked replay ready again", !blocked.Supported && Known(repaired) && repaired.Supported && Pin(File.ReadAllBytes(manifest)) == mapSha, repaired.ToString());
                alias = refreshAlias.Invoke(null, [alias])!;
                check("Restoring the exact scene makes the same locked external alias ready again", aliasBlocked && SameAlias(alias, true), ReadCard(alias).ToString());
            }
            check("Installed replay polling preserves the active replay selection and generation", Equals(before, activeSelection.GetValue(null)), null);
        }
        finally
        {
            watcher?.Dispose();
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", previousApp);
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots);
            reset.Invoke(null, null);
        }
    }

    static void CheckStandaloneMapDiscovery(Func<string, Type> type, Action<string, bool, object?> check, string root, string source)
    {
        var registry = type("ReplayPacks");
        var reset = registry.GetMethod("Rediscover", All)!;
        var lookup = registry.GetMethod("MapForScene", All)!;
        var projects = type("ProjectSession");
        var import = projects.GetMethod("ImportSceneAsync", All)!;
        var load = projects.GetMethod("LoadImportedScene", All)!;
        var loadAsync = projects.GetMethod("LoadImportedSceneAsync", All)!;
        var sourceMap = type("GltfScene").GetProperty("SourceMap", All)!;
        var manifestPin = type("MapPack").GetProperty("ManifestSha256", All)!;
        string Digest(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var sourcePin = Digest(source);
        var packs = Directory.CreateDirectory(Path.Combine(root, "packs")).FullName;
        var projectPath = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "project")).FullName, "Standalone.mvmproject");
        var project = projects.GetMethod("Create", All)!.Invoke(null, [projectPath])!;
        var save = projects.GetMethod("Save", All)!;
        void Import() => Task.Run(() => (Task)import.Invoke(project, [source, 100d])!).GetAwaiter().GetResult();
        string? MapPin(object? map) => map is null ? null : (string?)manifestPin.GetValue(map);
        string? SyncPin() => MapPin(sourceMap.GetValue(load.Invoke(project, null)));
        string? AsyncPin()
        {
            var task = (Task)loadAsync.Invoke(project, [CancellationToken.None])!;
            task.GetAwaiter().GetResult();
            return MapPin(sourceMap.GetValue(task.GetType().GetProperty("Result")!.GetValue(task)));
        }
        (string Manifest, string World, string Pin) Install(string name, string label, int triangleCap = 2)
        {
            var directory = Directory.CreateDirectory(Path.Combine(packs, name)).FullName;
            var world = Path.Combine(directory, "world.glb");
            if (!File.Exists(world)) File.Copy(source, world);
            var fog = Path.Combine(directory, "fog.json");
            File.WriteAllText(fog, JsonSerializer.Serialize(new { label }));
            var manifest = Path.Combine(directory, "map-manifest.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "StandaloneFixture", name = label,
                scene = new { file = "world.glb", sha256 = sourcePin, leaves = 2, triangle_cap = triangleCap },
                layers = new { fog = new { file = "fog.json", sha256 = Digest(fog) } }
            }));
            return (manifest, world, Digest(manifest));
        }
        var previousRoots = Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
        try
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", packs);
            reset.Invoke(null, null);
            save.Invoke(project, null);
            Import();
            save.Invoke(project, null);
            check("A standalone scene opens without an installed map", AsyncPin() is null, null);

            Install("primary", "Installed restrictive map", triangleCap: 1);
            string? importError = null;
            try { Import(); }
            catch (InvalidDataException error) { importError = error.Message; }
            check("Standalone scene import sees a newly installed map's exact triangle limit",
                importError?.Contains("map pack's triangle cap (1)", StringComparison.Ordinal) == true, importError);

            var installed = Install("primary", "Installed map");
            var installedPin = AsyncPin();
            check("Async standalone scene open attaches a map installed after an earlier open", installedPin == installed.Pin, installedPin);

            // Seed a known installed baseline so replacement and removal fail independently of the install regression.
            reset.Invoke(null, null);
            var baselinePin = MapPin(lookup.Invoke(null, [sourcePin, installed.World]));
            check("The standalone fixture starts with the exact installed map pin", baselinePin == installed.Pin, baselinePin);
            var replacement = Install("primary", "Replacement map layers");
            var replacementPin = SyncPin();
            check("Synchronous standalone scene open uses replacement layers for the same scene SHA",
                replacementPin == replacement.Pin && replacement.Pin != installed.Pin, replacementPin);

            var alternate = Install("alternate", "Alternate map layers");
            var ambiguousPin = AsyncPin();
            var exactPin = MapPin(lookup.Invoke(null, [sourcePin, replacement.World]));
            check("A standalone project copy refuses ambiguous layers while the exact map path still resolves",
                ambiguousPin is null && exactPin == replacement.Pin, new { ambiguousPin, exactPin });

            File.Delete(alternate.Manifest);
            var remainingPin = AsyncPin();
            check("Removing the alternate map restores the standalone scene's unique layer binding", remainingPin == replacement.Pin, remainingPin);

            var copy = (string)projects.GetMethod("ResolveScene", All)!.Invoke(project, null)!;
            var original = File.ReadAllBytes(copy);
            string? ReopenErrorAfter(Action change)
            {
                try { change(); _ = AsyncPin(); return null; }
                catch (InvalidDataException error) { return error.Message; }
                finally { File.WriteAllBytes(copy, original); }
            }
            var tamperError = ReopenErrorAfter(() => File.AppendAllText(copy, "fixture tamper"));
            check("An installed map cannot authorize a changed standalone project copy",
                tamperError?.Contains("Imported scene copy changed", StringComparison.Ordinal) == true, tamperError);
            var truncationError = ReopenErrorAfter(() => File.WriteAllBytes(copy, original[..12]));
            check("A truncated standalone project copy keeps the original recovery message",
                truncationError is not null && truncationError == tamperError, truncationError);

            var malformed = Path.Combine(Directory.CreateDirectory(Path.Combine(packs, "a-malformed")).FullName, "map-manifest.json");
            File.WriteAllText(malformed, JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = "UnrelatedFixture", name = "Malformed unrelated map",
                scene = new { file = "invalid\0world.glb", sha256 = sourcePin }
            }));
            string? reopenedPin = null, reopenError = null;
            try { reopenedPin = AsyncPin(); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException) { reopenError = error.Message; }
            finally { File.Delete(malformed); }
            check("A malformed unrelated map path does not block a valid standalone scene reopen",
                reopenedPin == replacement.Pin, new { reopenedPin, reopenError });

            File.Delete(replacement.Manifest);
            var removedPin = SyncPin();
            check("Removing the last installed map drops its standalone scene layers", removedPin is null, removedPin);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots);
            reset.Invoke(null, null);
        }
    }

    static void CheckRegisteredMapScenePin(Type inventory, Action<string, bool, object?> check, string output)
    {
        const string code = "SceneFixture";
        const string package = "/Game/Maps/SceneFixture/SceneFixture";
        string[] builds = ["++Ares-Core+release-13.09"];
        string Pin(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        string Stage(string label, bool includeScenePin, bool correctScenePin, Func<string, string, object>? stageLayers = null)
        {
            var root = Path.Combine(output, "registered-scene-pin", label);
            var pack = Path.Combine(root, "packs", code);
            Directory.CreateDirectory(pack);
            var scene = Path.Combine(pack, "scene.glb");
            File.WriteAllBytes(scene, [1, 2, 3]);
            var scenePin = Pin(scene);
            object Layers()
            {
                if (stageLayers is not null) return stageLayers(pack, scenePin);
                var layer = Path.Combine(pack, "layer.json");
                File.WriteAllText(layer, "{}");
                return new { fog = new { file = "layer.json", sha256 = Pin(layer) } };
            }
            var proof = new Dictionary<string, object>
            {
                ["schema"] = "mvm-map-compatibility-evidence-1", ["codename"] = code, ["native_package"] = package,
                ["replay_builds"] = builds, ["kind"] = "source_native_metadata", ["native_property_proof"] = "Fixture.",
                ["property_chain"] = new[] { new { source = new { file = "assembly.json", sha256 = new string('b', 64) },
                    json_pointer = "/map", value = package } }
            };
            if (includeScenePin) proof["scene_sha256"] = correctScenePin ? scenePin : new string('c', 64);
            var evidence = Path.Combine(pack, "native-compatibility.json");
            File.WriteAllText(evidence, JsonSerializer.Serialize(proof));
            File.WriteAllText(Path.Combine(pack, "map-manifest.json"), JsonSerializer.Serialize(new
            {
                schema = "mvm-map-pack-1", codename = code, name = code, placeholder = false,
                scene = new { file = "scene.glb", sha256 = scenePin },
                layers = Layers(),
                native_compatibility = new { native_package = package, replay_builds = builds, basis = "Fixture.",
                    evidence = new { file = "native-compatibility.json", sha256 = Pin(evidence) } }
            }));
            return root;
        }
        (object Result, string? MapPin) Inspect(string root)
        {
            var result = inventory.GetMethod("Create", All)!.Invoke(null, [root, null])!;
            var maps = (System.Collections.IEnumerable)result.GetType().GetProperty("Maps", All)!.GetValue(result)!;
            var map = maps.Cast<object>().SingleOrDefault(map => Equals(map.GetType().GetProperty("Codename", All)!.GetValue(map), code));
            return (result, (string?)map?.GetType().GetProperty("ManifestSha256", All)!.GetValue(map));
        }
        var previousRoots = Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
        try
        {
            Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", null);
            check("Native map evidence with a matching scene pin registers the map", Inspect(Stage("matching", true, true)).MapPin is not null, null);
            check("Native map evidence cannot be reused with a different scene pin", Inspect(Stage("mismatch", true, false)).MapPin is null, null);
            check("Legacy native map evidence without a scene pin still registers", Inspect(Stage("legacy", false, false)).MapPin is not null, null);

            var atlasBytes = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
            var uvBytes = new byte[8];
            const string atlasFile = "lightmap-atlas.bin", uvFile = "lightmap-uv.bin", bindingsFile = "lightmap-bindings.json";
            var lit = Stage("lightmap-sidecars", true, true, (pack, scenePin) =>
            {
                var folder = Directory.CreateDirectory(Path.Combine(pack, "lightmaps")).FullName;
                var atlas = Path.Combine(folder, atlasFile);
                var uv = Path.Combine(folder, uvFile);
                var bindings = Path.Combine(folder, bindingsFile);
                File.WriteAllBytes(atlas, atlasBytes);
                File.WriteAllBytes(uv, uvBytes);
                File.WriteAllText(bindings, JsonSerializer.Serialize(new
                {
                    SceneSha256 = scenePin,
                    Atlas = new { File = atlasFile, Sha256 = Pin(atlas), Width = 8, Height = 8, Levels = 1,
                        LevelOffsets = new[] { 0 }, LevelBytes = new[] { atlasBytes.Length } },
                    Uv = new { File = uvFile, Sha256 = Pin(uv), Floats = 2 },
                    Coefficients = new[] { new float[16] }, Meshes = new { }, Nodes = new { }, Textures = new { }
                }), System.Text.Encoding.Unicode);
                return new { lightmaps = new { file = "lightmaps/" + bindingsFile, sha256 = Pin(bindings) } };
            });
            var mapFolder = Path.Combine(lit, "packs", code);
            var manifestPin = Pin(Path.Combine(mapFolder, "map-manifest.json"));
            var atlasPath = Path.Combine(mapFolder, "lightmaps", atlasFile);
            var uvPath = Path.Combine(mapFolder, "lightmaps", uvFile);
            var healthy = Inspect(lit);
            check("Native map inventory accepts pinned UTF-16 lightmap bindings and reuses an unchanged scan",
                healthy.MapPin == manifestPin && ReferenceEquals(healthy.Result, Inspect(lit).Result), healthy.MapPin);

            File.Delete(atlasPath);
            var missingAtlas = Inspect(lit);
            File.Delete(uvPath);
            var missingBoth = Inspect(lit);
            File.WriteAllBytes(atlasPath, atlasBytes);
            var missingUv = Inspect(lit);
            check("Native map inventory tracks both missing lightmap sidecars and withdraws the declared bake",
                missingAtlas.MapPin is null && missingBoth.MapPin is null && missingUv.MapPin is null &&
                !ReferenceEquals(missingAtlas.Result, missingBoth.Result) && !ReferenceEquals(missingBoth.Result, missingUv.Result),
                new { MissingAtlas = missingAtlas.MapPin, MissingBoth = missingBoth.MapPin, MissingUv = missingUv.MapPin });
            File.WriteAllBytes(uvPath, uvBytes);
            check("Restoring missing lightmap sidecars restores the same map manifest", Inspect(lit).MapPin == manifestPin, manifestPin);

            foreach (var (path, bytes) in new[] { (atlasPath, atlasBytes), (uvPath, uvBytes) })
            {
                var corrupt = (byte[])bytes.Clone();
                corrupt[0] ^= 1;
                var before = File.GetLastWriteTimeUtc(path);
                File.WriteAllBytes(path, corrupt);
                File.SetLastWriteTimeUtc(path, before.AddSeconds(2));
                var damaged = Inspect(lit);
                check("Native map inventory rejects same-size damage to " + Path.GetFileName(path), damaged.MapPin is null, damaged.MapPin);
                File.WriteAllBytes(path, bytes);
                File.SetLastWriteTimeUtc(path, before.AddSeconds(4));
                var repaired = Inspect(lit);
                check("Exact lightmap sidecar repair restores the same map manifest for " + Path.GetFileName(path),
                    repaired.MapPin == manifestPin, repaired.MapPin);
            }
        }
        finally { Environment.SetEnvironmentVariable("MVM_DATA_ROOTS", previousRoots); }
    }

    static void CheckReplayCacheActivationRace(Func<string, Type> type, Action<string, bool, object?> check, string output)
    {
        var registry = type("ReplayPacks");
        var replayType = type("ReplayPack");
        var cacheType = type("ReplayCache`1").MakeGenericType(typeof(object));
        var get = cacheType.GetMethod("Get", All)!;
        var getFor = cacheType.GetMethod("GetFor", All)!;
        var loaderType = get.GetParameters()[0].ParameterType;
        var activate = registry.GetMethod("Activate", All)!;
        var active = registry.GetProperty("Active", All)!;
        var timeout = TimeSpan.FromSeconds(5);
        object Active() => active.GetValue(null)!;
        void Activate(object replay) => activate.Invoke(null, [replay]);
        object Replay(string id)
        {
            var replay = Activator.CreateInstance(replayType, nonPublic: true)!;
            replayType.GetProperty("Id", All)!.SetValue(replay, id);
            replayType.GetProperty("Build", All)!.SetValue(replay, "++Ares-Core+release-13.09");
            return replay;
        }
        object Cache() => Activator.CreateInstance(cacheType, nonPublic: true)!;
        Delegate Loader(Func<object, object> callback) => callback.Method.CreateDelegate(loaderType, callback.Target);
        object Read(object cache, Func<object, object> callback) => get.Invoke(cache, [Loader(callback)])!;
        void Wait(ManualResetEventSlim signal)
        {
            if (!signal.Wait(timeout)) throw new TimeoutException("Replay cache race did not reach its synchronization point.");
        }

        var previous = Active();
        var first = Replay("cache-race-a");
        var second = Replay("cache-race-b");
        try
        {
            ExerciseRace(throwWhileObsolete: false);
            ExerciseRace(throwWhileObsolete: true);

            Activate(second);
            var explicitCache = Cache();
            var explicitCalls = 0;
            var explicitSawActive = false;
            var explicitValue = getFor.Invoke(explicitCache, [first, Loader(requested =>
            {
                explicitCalls++;
                explicitSawActive = ReferenceEquals(Active(), second);
                return requested;
            })]);
            check("Explicit replay cache loading stays bound to its requested pack",
                ReferenceEquals(explicitValue, first) && explicitSawActive && explicitCalls == 1, null);

            var stableCache = Cache();
            var stableFailure = new InvalidDataException("Stable replay cache loader failure");
            Exception? observedFailure = null;
            try { _ = Read(stableCache, _ => throw stableFailure); }
            catch (TargetInvocationException error) { observedFailure = error.InnerException; }
            check("A stable replay cache loader failure is propagated unchanged",
                ReferenceEquals(observedFailure, stableFailure) && ReferenceEquals(Read(stableCache, requested => requested), second), null);
            CheckRecordedKitOwnerReservation(type, check, output, first);
        }
        finally { Activate(previous); }

        void ExerciseRace(bool throwWhileObsolete)
        {
            Activate(first);
            var cache = Cache();
            var calls = 0;
            var initialKeyWasFirst = false;
            var observedSecond = false;
            var obsoleteFailure = new InvalidDataException("Obsolete replay cache loader failure");
            using var loaderEntered = new ManualResetEventSlim();
            using var secondActive = new ManualResetEventSlim();
            using var loaderReadActive = new ManualResetEventSlim();
            using var firstRestored = new ManualResetEventSlim();
            var pending = Task.Run(() => Read(cache, requested =>
            {
                if (Interlocked.Increment(ref calls) != 1) return Active();
                initialKeyWasFirst = ReferenceEquals(requested, first);
                loaderEntered.Set();
                Wait(secondActive);
                var selected = Active();
                observedSecond = ReferenceEquals(selected, second);
                loaderReadActive.Set();
                Wait(firstRestored);
                if (throwWhileObsolete) throw obsoleteFailure;
                return selected;
            }));
            try
            {
                Wait(loaderEntered);
                Activate(second);
                secondActive.Set();
                Wait(loaderReadActive);
                Activate(first);
            }
            finally
            {
                secondActive.Set();
                firstRestored.Set();
            }
            object? value = null;
            Exception? failure = null;
            try { value = pending.WaitAsync(timeout).GetAwaiter().GetResult(); }
            catch (TargetInvocationException error) { failure = error.InnerException; }
            var cacheHit = Read(cache, requested => requested);
            check(throwWhileObsolete
                ? "Replay cache propagates an obsolete loader failure without publishing it"
                : "Replay cache discards a mixed active value after switching away and back",
                initialKeyWasFirst && observedSecond && ReferenceEquals(cacheHit, first) &&
                (throwWhileObsolete
                    ? calls == 1 && value is null && ReferenceEquals(failure, obsoleteFailure)
                    : calls == 2 && ReferenceEquals(value, first) && failure is null),
                new { Calls = calls, InitialKeyWasFirst = initialKeyWasFirst, ObservedSecond = observedSecond,
                    ReturnedFirst = ReferenceEquals(value, first), CachedFirst = ReferenceEquals(cacheHit, first), Failure = failure?.Message });
        }
    }

    static void CheckRecordedKitOwnerReservation(Func<string, Type> type, Action<string, bool, object?> check,
        string output, object requestedReplay)
    {
        const string reynaDismiss = "/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active";
        const long duration = 2000;
        const int character = 41;
        var directory = Path.Combine(output, "explicit-recorded-kit");
        Directory.CreateDirectory(directory);
        string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var replaySha = new string('a', 64);
        var abilities = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-ability-data-1", source_replay_sha256 = replaySha, duration_ms = duration,
            objects = Array.Empty<object>(), realm_intervals = Array.Empty<object>(),
            equipment = new[] { new { player_index = 0, character_guid = character, actor_guid = 52,
                class_name = "Ability_Vampire_E_Escape", start_ms = 100, end_ms_exclusive = 1200 } }
        });
        var abilityPath = Path.Combine(directory, "ability-data.json");
        File.WriteAllBytes(abilityPath, abilities);
        var layer = Activator.CreateInstance(type("PackLayer"), abilityPath, Digest(abilities),
            JsonSerializer.SerializeToElement(new { objects = 0, equipment = 1, realms = 0 }))!;
        var replayType = requestedReplay.GetType();
        replayType.GetProperty("ReplaySha256", All)!.SetValue(requestedReplay, replaySha);
        replayType.GetProperty("DurationMs", All)!.SetValue(requestedReplay, duration);
        replayType.GetProperty("Abilities", All)!.SetValue(requestedReplay, layer);
        replayType.GetProperty("Counts", All)!.SetValue(requestedReplay, Activator.CreateInstance(type("ReplayCounts"), 1, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>()));

        var native = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "mvm-native-vfx-1", actors = new { }, materials = new { }, meshes = new { }, particles = new { }
        });
        File.WriteAllBytes(Path.Combine(directory, "native-vfx.json"), native);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        { ["native-vfx.json"] = Digest(native) }));
        var vfx = type("NativeVfx").GetConstructor(All, null, [typeof(string)], null)!.Invoke([directory]);
        var matchType = type("MatchData");
        var match = RuntimeHelpers.GetUninitializedObject(matchType);
        var players = Array.CreateInstance(type("MatchPlayer"), 1);
        players.SetValue(Activator.CreateInstance(type("MatchPlayer"), 0, character, 13, "Vampire", "Reyna",
            false, 'A', false, true, 0u, "Reyna"), 0);
        var playerData = matchType.GetNestedType("PlayerData", All)!;
        var tracks = Array.CreateInstance(playerData, 1);
        tracks.SetValue(Activator.CreateInstance(playerData, nonPublic: true), 0);
        matchType.GetField("data", All)!.SetValue(match, tracks);
        matchType.GetField("<Players>k__BackingField", All)!.SetValue(match, players);
        matchType.GetField("<Rounds>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchRound"), 0));
        matchType.GetField("<Kills>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchKill"), 0));
        matchType.GetField("<Deaths>k__BackingField", All)!.SetValue(match, Array.CreateInstance(type("MatchKill"), 0));
        object? catalog = null;
        Exception? failure = null;
        var matchCache = matchType.GetField("bundled", All)!.GetValue(null)!;
        var cacheType = matchCache.GetType();
        var key = cacheType.GetField("pack", All)!;
        var value = cacheType.GetField("value", All)!;
        lock (cacheType.GetField("gate", All)!.GetValue(matchCache)!)
        {
            var priorKey = key.GetValue(matchCache);
            var priorValue = value.GetValue(matchCache);
            key.SetValue(matchCache, requestedReplay);
            value.SetValue(matchCache, match);
            try { catalog = type("NativeVfxScene").GetMethod("BuildRecordedKit", All)!.Invoke(null, [requestedReplay, vfx, match]); }
            catch (TargetInvocationException error) { failure = error.InnerException; }
            finally
            {
                key.SetValue(matchCache, priorKey);
                value.SetValue(matchCache, priorValue);
            }
        }
        var reserved = (Func<string, bool>?)catalog?.GetType().GetProperty("ReservedForDedicatedRoute", All)?.GetValue(catalog);
        check("Explicit recorded kit builds Reyna reservations from its own pack while another replay is active",
            failure is null && reserved is not null && reserved(reynaDismiss + "_InvulnOnly") && !reserved(reynaDismiss),
            failure?.Message);
    }
}
