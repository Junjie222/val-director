using CliReader.JsonExport;
using Replay.Encoding.Archives;
using Replay.Encoding.Net;
using Replay.Models.Descriptors;
using Replay.Models.Errors;
using Replay.Models.Events;
using Replay.Models.Net;
using Replay.Models.Replay;
using Replay.Models.Results;
using Replay.Unreal.Bunches;
using Replay.Unreal.Channels;
using Replay.Unreal.Parsing;
using Replay.Unreal.Readers;
using Replay.Valorant.Descriptors;
using Replay.Valorant.GameState;
using Replay.Valorant.Inventory;

// Replay.Valorant.Tests <new folder>   made-up payloads only, no replay and no game files
var root = Path.GetFullPath(args.Single()); if (Directory.Exists(root)) throw new IOException("Use a new folder."); Directory.CreateDirectory(root); var failures = 0;
void Check(string name, bool ok) { if (!ok) failures++; Console.WriteLine((ok ? "PASS " : "FAIL ") + name); }
var release = new ReplayReleaseVersion(13, 11); var catalog = new DescriptorCatalogIndex(); catalog.SetCatalog(ValorantDescriptors.CreateCatalog(), release);
var store = new BoundExportStore(); store.SetPathAliasProvider(ValorantPathAliasProvider.Instance); var binder = new ReplayExportBinder(catalog, store, ParseProfile.Default, release); var parser = new FieldPayloadParser();
const string modes = "/Game/GameModes/_Development/MadeUpMode/";

// Handles are the places of the names, as the replay's own field table gives them.
NetFieldExportGroup Table(string path, uint length, params (uint Handle, string Name)[] names)
{
 var fields = new NetFieldExport?[length]; foreach (var (handle, name) in names) fields[handle] = new() { Handle = handle, CompatibleChecksum = 0, Name = name };
 return new() { PathName = path, PathNameIndex = 1, NetFieldExports = fields };
}
BoundExportGroup Bind(string path, uint length, params (uint, string)[] names) => catalog.TryGetExportDescriptor(path, out var descriptor) ? binder.BindExportGroup(Table(path, length, names), descriptor) : throw new InvalidDataException("No descriptor for " + path);
FieldDecodeContext Context(ReplayDiagnosticCollector diagnostics, string path) => new() { Diagnostics = diagnostics, ExportGroupPath = path, ReplayReleaseVersion = release, CurrentTimeSeconds = 7 };
T Read<T>(ReplayDiagnosticCollector diagnostics, BoundExportGroup group, string path, Bits payload) { var context = Context(diagnostics, path); return (T)parser.ParseContentPayload(payload.Reader(), group, ref context).Payload!; }
static bool Throws(Action action) { try { action(); return false; } catch (Exception e) when (e is InvalidReplayDataException or ArchiveReadException) { return true; } }

// Every round mode reads through the descriptors of the standard mode.
bool Exports<T>(string path) => catalog.TryGetExportDescriptor(path, out var found) && found is T;
Check("the game state of an unknown mode is readable", Exports<BombGameStateDescriptor>(modes + "MadeUp_GameState.MadeUp_GameState_C"));
Check("the player state of an unknown mode is readable", Exports<BombPlayerStateDescriptor>(modes + "MadeUp_PlayerState.MadeUp_PlayerState_C"));
Check("the functions of an unknown mode are readable", catalog.TryGetClassNetCacheDescriptor(modes + "MadeUp_GameState.MadeUp_GameState_C", out var functions) && functions is BombGameStateClassNetCacheDescriptor);
Check("a function table is not taken for a state", !Exports<BombGameStateDescriptor>(modes + "MadeUp_GameState.MadeUp_GameState_C:MadeUpFunction"));
Check("other classes of a mode stay unknown", !Exports<object>(modes + "MadeUp_Marker.MadeUp_Marker_C") && !Exports<object>("/Game/Other/MadeUp_GameState.MadeUp_GameState_C"));

// Round results: the member handles come from the replay, so a patch that moves them still reads.
var results = modes + "MadeUp_GameState.MadeUp_GameState_C"; var collector = new ReplayDiagnosticCollector();
var game = Bind(results, 80, (4, "RoundNumber"), (50, "RoundResults"), (53, "WinningTeam"), (54, "WinningTeamRole"), (57, "RoundResult"));
var state = Read<BombGameStateDescriptor>(collector, game, results, new Bits().Checksum().Field(50, new Bits().Packed(3)
 .Packed(1).Member(53, new Bits().Name("Blue")).Member(54, new Bits().Raw(2, 3)).Member(57, new Bits().Raw(1, 3)).Packed(0)
 .Packed(3).Member(53, new Bits().Name("Red")).Packed(0).Packed(0)).Field(4, new Bits().Int(2)).End());
var rounds = (state.RoundResults as AresRoundResultsUpdate)?.Updates;
Check("moved round results are read", rounds is [{ RoundNumber: 0, WinningTeam: "Blue", WinningTeamRole: AresTeamRole.Defender, RoundResult: AresRoundOutcome.Defuse }, { RoundNumber: 2, WinningTeam: "Red", RoundResult: null }] && state.RoundNumber == 2);
Check("and leave no diagnostic", collector.TotalDiagnosticCount == 0 && collector.DroppedFields.Count == 0);
state = Read<BombGameStateDescriptor>(collector, game, results, new Bits().Checksum().Field(50, new Bits().Packed(1).Packed(1).Member(55, new Bits().Raw(1, 3)).Packed(0).Packed(0)).Field(4, new Bits().Int(5)).End());
Check("a round result member nobody names drops the field, not the replay", state is { RoundResults: null, RoundNumber: 5 } && collector.TotalDiagnosticCount == 0 && collector.DroppedFields.Single() is { FieldName: "RoundResults", TimeSeconds: 7 } lost && lost.ExportGroupPath == results);

// An optional field that cannot be read is left out from then on; its neighbours stay.
const string teamPath = "/Script/ShooterGame.BaseTeamState"; collector = new();
var team = Bind(teamPath, 40, (10, "TeamPlayerStates"), (12, "TeamComponent"), (13, "InitialRole"), (14, "TeamRole"), (15, "Wins"), (16, "Points"));
var first = Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Field(10, new Bits().Packed(3).Packed(1).Member(11, new Bits().Packed(70)).Packed(0).Packed(3).Member(11, new Bits().Packed(72)).Packed(0).Packed(0))
 .Field(12, new Bits().Packed(64)).Field(14, new Bits().Raw(1, 3)).Field(15, new Bits().Int(4)).End());
Check("a team state names its players sparsely", first.TeamPlayerStates is [{ NetGuid.NetGuid: 70 }, null, { NetGuid.NetGuid: 72 }] && first is { TeamComponent.NetGuid: 64, TeamRole: AresTeamRole.Attacker, Wins: 4 });
var second = Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Field(15, new Bits().Raw(5, 9)).Field(14, new Bits().Raw(2, 3)).End());
Check("a short number drops only its own field", second is { Wins: 0, TeamRole: AresTeamRole.Defender } && collector.TotalDiagnosticCount == 0 && collector.DroppedFields.Single() is { ExportGroupPath: teamPath, FieldName: "Wins" });
second = Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Field(15, new Bits().Int(9)).Field(16, new Bits().Int(3)).End());
Check("a dropped field stays out later on", second is { Wins: 0, Points: 3 } && collector.DroppedFields.Count == 1);
_ = Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Field(16, new Bits().Int(3).Raw(1, 4)).End());
Check("bits left over in an optional field drop it", collector.DroppedFields.Any(x => x.FieldName == "Points"));
_ = Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Field(10, new Bits().Packed(1).Packed(1).Member(30, new Bits().Packed(70)).Packed(0).Packed(0)).End());
Check("an array whose elements are numbered differently is dropped", collector.DroppedFields.Any(x => x.FieldName == "TeamPlayerStates"));
Check("a broken frame around the fields still ends the read", Throws(() => Read<BaseTeamStateDescriptor>(collector, team, teamPath, new Bits().Checksum().Packed(17).Packed(5000).Int(1))));

// Without the character link a replay has no players, so those two fields stay mandatory.
var player = modes + "MadeUp_PlayerState.MadeUp_PlayerState_C"; var member = Bind(player, 40, (5, "AssignedTeamState"), (6, "SpawnedCharacter"), (7, "PossessedCharacter"), (8, "bUltimateActive"));
var assigned = Read<BombPlayerStateDescriptor>(collector, member, player, new Bits().Checksum().Field(5, new Bits().Packed(50)).Field(6, new Bits().Packed(900)).End());
Check("a player names its team and character", assigned is { AssignedTeamState.NetGuid: 50, SpawnedCharacter.NetGuid: 900 });
Check("an unreadable character link ends the read", Throws(() => Read<BombPlayerStateDescriptor>(collector, member, player, new Bits().Checksum().Field(6, new Bits().Packed(900).Raw(1, 3)).End())));

// Skins: the knife has one class for every skin, guns also list their attachments.
const string knife = "/Game/Equippables/Melee/Ability_Melee_Base.Ability_Melee_Base_C"; var blade = Read<MeleeActorDescriptor>(collector, Bind(knife, 20, (3, "Owner"), (9, "SkinDataAsset"), (10, "ChromaDataAsset")), knife, new Bits().Checksum().Field(3, new Bits().Packed(900)).Field(9, new Bits().Packed(31)).Field(10, new Bits().Packed(33)).End());
Check("a knife names its owner and skin", blade is { Owner.NetGuid: 900, SkinDataAsset.NetGuid: 31, ChromaDataAsset.NetGuid: 33, SkinLevelDataAsset: null });
var gun = GunActorDescriptor.ClassPaths.First(); var held = Read<GunActorDescriptor>(collector, Bind(gun, 30, (9, "AttachmentDataAssets"), (11, "ChromaDataAsset")), gun, new Bits().Checksum().Field(9, new Bits().Packed(2).Packed(2).Member(10, new Bits().Packed(44)).Packed(0).Packed(0)).Field(11, new Bits().Packed(33)).End());
Check("a gun lists its attachments", held.AttachmentDataAssets is [null, { NetGuid.NetGuid: 44 }] && held.ChromaDataAsset?.NetGuid == 33);

// A function of an optional table that cannot be read is left out; the next one in the same payload still arrives.
collector = new(); var cachePath = modes + "MadeUp_GameState.MadeUp_GameState_C"; catalog.TryGetClassNetCacheExportDescriptor(cachePath + "_ClassNetCache", out var cacheDescriptor);
var cache = binder.BindClassNetCache(Table(cachePath + "_ClassNetCache", 8, (2, "ClientRoundStart"), (3, "MulticastEndRound")), cacheDescriptor!);
IReadOnlyList<DecodedRpcInvocation> Call(Bits payload) { var context = Context(collector, cachePath); return parser.ParseClassNetCachePayload(payload.Reader(), cache, ref context); }
var end = new Bits().Checksum().Field(0, new Bits().Int(6)).End(); var start = new Bits().Raw(0, 1);
var calls = Call(new Bits().Function(3, end).Function(2, start));
Check("functions of an unknown mode are read", calls is [{ Name: "MulticastEndRound", Payload: MulticastEndRoundParameters { NewRoundNumber: 6 } }, { Name: "ClientRoundStart" }] && collector.DroppedFields.Count == 0);
calls = Call(new Bits().Function(3, new Bits().Checksum().Field(0, new Bits().Raw(6, 7)).End()).Function(2, start));
Check("an unreadable function drops itself only", calls is [{ Name: "ClientRoundStart" }] && collector.TotalDiagnosticCount == 0 && collector.DroppedFields.Single() is { FieldName: "MulticastEndRound" } gone && gone.ExportGroupPath == cachePath);
calls = Call(new Bits().Function(3, end).Function(2, start));
Check("a dropped function stays out later on", calls is [{ Name: "ClientRoundStart" }] && collector.DroppedFields.Count == 1);

// Voice lines: each agent speaks through a class of its own, and the replay names the component only by its own name.
const string voices = "/Game/Audio/VOComponent/CharacterVOComponents/", spoken = VoiceLineToAllParameters.ExportPath; var guids = new NetGuidCache(); var bindings = new ExportBindingRegistry(ValorantDescriptors.CreateCatalog(), releaseVersion: release);
void Send(uint index, string path, uint length, params (uint, string)[] fields) { var table = Table(path, length, fields); bindings.OnExportGroupAdded(guids.AddExportGroup(new() { PathName = path, PathNameIndex = index, NetFieldExports = table.NetFieldExports })); }
Send(1, spoken, 15, (0, "Event"), (2, "ToSelf"), (3, "ToAllies"), (4, "ToEnemies"), (7, "Must Be in Range to Start"), (8, "AkSwitchArray"));
Send(2, voices + "AudMadeUpVoComponent.AudMadeUpVOComponent_C_ClassNetCache", 8, (1, "TriggerVOLineToAll"), (2, "TriggerVOLineToTeam")); Send(3, voices + "AnnouncerVOComponent.AnnouncerVOComponent_C_ClassNetCache", 8, (1, "TriggerVOLineToAll"));
guids.SetNetGuidPath(70, "AudMadeUpVOComponent"); guids.SetNetGuidPath(72, "DefenderAnnouncer"); guids.SetNetGuidPath(74, "ViewTarget"); guids.SetNetGuidPath(76, "AudUnseenVOComponent"); guids.SetNetGuidPath(91, "/Game/WwiseAudio/Events/VO/Play_VO_MadeUp.Play_VO_MadeUp");
var resolver = new ContentBlockPathResolver(guids, bindings); string? ClassOf(uint guid) => resolver.ResolveClassPath(new() { ObjectNetGuid = new(guid), IsStablyNamed = true }, new());
Check("a voice component is found by its own name, whatever its case", ClassOf(70) == voices + "AudMadeUpVoComponent.AudMadeUpVOComponent_C");
Check("both announcers share one class", ClassOf(72) == voices + "AnnouncerVOComponent.AnnouncerVOComponent_C");
Check("other components stay unknown, and so does a voice whose table was not sent", ClassOf(74) is null && ClassOf(76) is null);
collector = new(); IReadOnlyList<DecodedRpcInvocation> Say(uint guid, Bits payload) { var context = new FieldDecodeContext { Diagnostics = collector, NetGuidCache = guids, ObjectNetGuid = new(guid), ExportGroupPath = ClassOf(guid), ReplayReleaseVersion = release }; return parser.ParseClassNetCachePayload(payload.Reader(), bindings.GetBoundCache(ClassOf(guid)!)!, ref context); }
var words = Say(70, new Bits().Function(1, new Bits().Checksum().Field(0, new Bits().Packed(91)).Field(2, new Bits().Raw(1, 1)).Field(3, new Bits().Raw(1, 1)).Field(7, new Bits().Raw(BitConverter.DoubleToUInt64Bits(2500), 64)).Field(8, new Bits().Raw(5, 40)).End()));
Check("a voice line names its sound, its hearers and its range", words is [{ Name: "TriggerVOLineToAll", Payload: VoiceLineToAllParameters { Event: { NetGuid: 91, Path: "/Game/WwiseAudio/Events/VO/Play_VO_MadeUp.Play_VO_MadeUp" }, ToSelf: true, ToAllies: true, ToEnemies: null, StartRange: 2500, Component: "AudMadeUpVOComponent" } }] && collector.DroppedFields.Count == 0);
Check("the announcer of a side is known by its name", Say(72, new Bits().Function(1, new Bits().Checksum().Field(0, new Bits().Packed(91)).End())) is [{ Payload: VoiceLineToAllParameters { Component: "DefenderAnnouncer" } }]);
Check("a voice table that cannot be framed costs only itself", Say(70, new Bits().Raw(1, 3).Packed(5000).Int(1)).Count == 0 && collector.TotalDiagnosticCount == 0 && collector.DroppedFields.Single() is { FieldName: "functions" } && Say(70, new Bits()).Count == 0 && Say(72, new Bits().Function(1, new Bits().Checksum().Field(0, new Bits().Packed(91)).End())).Count == 1);

// The last frame lies up to a millisecond past the replay's own length.
float At(float seconds) => ReplayEventTime.Within(new ActorClosed(seconds, 1, 2, 3, default), 852844).TimeSeconds;
Check("an event of the last frame stays inside the replay", Math.Round(At(852.8447f) * 1000d) == 852844 && At(852.84f) == 852.84f && At(852.9f) == 852.9f);

File.WriteAllText(Path.Combine(root, "result.txt"), failures == 0 ? "pass" : "fail"); Console.WriteLine(failures == 0 ? "All decoder checks passed." : $"{failures} decoder checks failed."); return failures == 0 ? 0 : 1;

/// <summary>Writes the wire form the parser reads: least significant bit first.</summary>
sealed class Bits
{
 readonly List<bool> bits = [];
 public Bits Raw(ulong value, int count) { for (var i = 0; i < count; i++) bits.Add(i < 64 && (value >> i & 1) != 0); return this; }
 public Bits Int(int value) => Raw(unchecked((uint)value), 32);
 public Bits Checksum() => Raw(0, 1);
 public Bits End() => Packed(0);
 public Bits Packed(uint value) { do { var part = value & 127; value >>= 7; Raw(part << 1 | (value == 0 ? 0u : 1u), 8); } while (value != 0); return this; }
 public Bits Name(string text) { Raw(0, 1).Int(text.Length + 1); foreach (var c in text) Raw(c, 8); return Raw(0, 8).Int(0); }
 public Bits Field(uint handle, Bits value) { Packed(handle + 1).Packed((uint)value.bits.Count); bits.AddRange(value.bits); return this; }
 public Bits Member(uint handle, Bits value) => Field(handle, value);
 public Bits Function(uint handle, Bits value) { Raw(handle, 3).Packed((uint)value.bits.Count); bits.AddRange(value.bits); return this; }
 public FBitArchive Reader() { var bytes = new byte[(bits.Count + 7) / 8]; for (var i = 0; i < bits.Count; i++) if (bits[i]) bytes[i >> 3] |= (byte)(1 << (i & 7)); return new BitArchiveReader(bytes, bits.Count); }
}
