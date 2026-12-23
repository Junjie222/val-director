using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Exercise production presentation normalization without starting the app, scene or GPU.
if (args.Length is not (1 or 3))
    throw new ArgumentException("Usage: AgentDisplayNames <app.dll> [<match-data.json> <report.json>]");
var dll = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(Path.GetDirectoryName(dll)!, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
var playerType = assembly.GetType("ValorantMvm.MatchPlayer", true)!;
var namesType = assembly.GetType("ValorantMvm.AgentDisplayNames", true)!;
const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
var normalize = namesType.GetMethod("Normalize", flags)!;
var references = namesType.GetMethod("References", flags)!;
object Player(string code, string name, string label, int guid = 123) => Activator.CreateInstance(playerType,
    [0, guid, 456, code, name, true, 'A', true, false, 0xff123456u, label])!;
object Normalize(object player) => normalize.Invoke(null, [player])!;
T Value<T>(object player, string property) => (T)playerType.GetProperty(property)!.GetValue(player)!;
string References(string text) => (string)references.Invoke(null, [text])!;
var checks = new List<object>();
var failures = 0;
void Check(string name, bool passed, object? detail = null)
{
    checks.Add(new { Name = name, Passed = passed, Detail = detail });
    if (!passed) failures++;
    Console.WriteLine((passed ? "PASS " : "FAIL ") + name + (detail is null ? "" : ": " + JsonSerializer.Serialize(detail)));
}
// Paprika/Hush and BountyHunter/Fade are independently documented in the checked sources in README.md.
var expected = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["AggroBot"] = "Gekko", ["Hunter"] = "Sova", ["Iris"] = "Miks", ["Sequoia"] = "Iso",
    ["Thorne"] = "Sage", ["Vampire"] = "Reyna", ["Wushu"] = "Jett", ["Smonk"] = "Clove",
    ["Wraith"] = "Omen", ["Clay"] = "Raze", ["Grenadier"] = "KAY/O", ["Guide"] = "Skye",
    ["Cable"] = "Deadlock", ["Deadeye"] = "Chamber", ["Paprika"] = "Hush", ["BountyHunter"] = "Fade", ["Pine"] = "Veto"
};
foreach (var (code, name) in expected)
{
    foreach (var suffix in new[] { " \u00b7 #123", " #123" })
    {
        var before = Player(code, code, code + suffix);
        var after = Normalize(before);
        Check(code + suffix + " gets its public name", Value<string>(after, "AgentName") == name
            && Value<string>(after, "Label") == name + suffix);
        Check(code + suffix + " preserves native identity", Value<string>(after, "AgentCodename") == code
            && Value<int>(after, "CharacterGuid") == 123 && Value<int>(after, "PlayerStateGuid") == 456);
        Check(code + suffix + " is idempotent", Normalize(after).Equals(after));
        Check(code + suffix + " retains inference convention", Value<bool>(after, "AgentNameInferred") == (code != "Iris"));
    }
    Check(code + " event references are normalized", References(code + " #123 used ultimate") == name + " #123 used ultimate");
}
foreach (var absent in new[] { "", "   " })
{
    var after = Normalize(Player("Paprika", absent, "Paprika \u00b7 #123"));
    Check("Missing display name still normalizes the codename label", Value<string>(after, "AgentName") == "Hush"
        && Value<string>(after, "Label") == "Hush \u00b7 #123", new { OriginalName = absent });
}
foreach (var code in new[] { "UnknownFutureAgent", "paprika", "Killjoy", "Phoenix" })
{
    var player = Player(code, code, code + " \u00b7 #123");
    Check(code + " fallback stays unchanged", ReferenceEquals(Normalize(player), player));
    Check(code + " unknown or public event stays unchanged", References(code + " #123") == code + " #123");
}
foreach (var name in new[] { "Hush", "Localized name", "Paprika Fan" })
{
    var player = Player("Paprika", name, name + " \u00b7 #123");
    Check("Explicit display name is preserved: " + name, ReferenceEquals(Normalize(player), player));
}
var custom = Normalize(Player("Paprika", "Paprika", "PaprikaFan"));
Check("Custom player label is preserved", Value<string>(custom, "AgentName") == "Hush"
    && Value<string>(custom, "Label") == "PaprikaFan");
foreach (var text in new[]
{
    "/Game/Characters/Paprika/Paprika_PC.Paprika_PC_C", "Paprika_Ability_Q", "BountyHunter_Main", "Paprika Fan",
    "SuperPaprika #123", "_Paprika #123", "\u00e9Paprika #123", "Paprika #123abc", "Paprika #abc"
}) Check("Non-reference text stays unchanged: " + text, References(text) == text);
Check("Both sides of an event are normalized", References("Paprika #600 killed BountyHunter #1022 (Ghost)")
    == "Hush #600 killed Fade #1022 (Ghost)");

var roster = new List<object>();
int eventCount = 0, changedEvents = 0, timelineCount = 0, changedTimeline = 0;
string? replaySha = null;
if (args.Length == 3)
{
    using var match = JsonDocument.Parse(File.ReadAllText(args[1]));
    replaySha = match.RootElement.GetProperty("source_replay_sha256").GetString();
    foreach (var row in match.RootElement.GetProperty("players").EnumerateArray())
    {
        var code = row.GetProperty("agent_codename").GetString()!;
        var oldName = row.GetProperty("agent_name").GetString()!;
        var oldLabel = row.GetProperty("label").GetString()!;
        var guid = row.GetProperty("character_guid").GetInt32();
        var after = Normalize(Player(code, oldName, oldLabel, guid));
        var name = Value<string>(after, "AgentName");
        var label = Value<string>(after, "Label");
        var desired = expected.GetValueOrDefault(code, oldName);
        Check("Replay roster #" + guid + " uses " + desired, name == desired && label == oldLabel.Replace(code + " \u00b7 #", desired + " \u00b7 #", StringComparison.Ordinal));
        roster.Add(new { CharacterGuid = guid, AgentCodename = code, Before = oldName, After = name, Label = label });
    }
    string ExpectedReferences(string label)
    {
        // Longest first: the distinct Hunter and BountyHunter identities must not overlap.
        foreach (var (code, name) in expected.OrderByDescending(pair => pair.Key.Length))
            label = label.Replace(code + " #", name + " #", StringComparison.Ordinal);
        return label;
    }
    foreach (var row in match.RootElement.GetProperty("events").EnumerateArray())
    {
        var label = row.GetProperty("label").GetString()!;
        var normalized = References(label);
        eventCount++;
        if (normalized != label) changedEvents++;
        Check("Replay event " + eventCount + " uses public agent references", normalized == ExpectedReferences(label));
        if (row.TryGetProperty("timeline_label", out var timelineLabel))
        {
            label = timelineLabel.GetString()!;
            normalized = References(label);
            timelineCount++;
            if (normalized != label) changedTimeline++;
            Check("Replay timeline " + timelineCount + " uses public agent references", normalized == ExpectedReferences(label));
        }
    }
    var output = Path.GetFullPath(args[2]);
    if (File.Exists(output)) throw new IOException("Report must be new.");
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    File.WriteAllText(output, JsonSerializer.Serialize(new
    {
        Passed = failures == 0, Scope = "Production display-name normalization and exact replay JSON audit; no app or GPU launch",
        AssemblySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(dll))),
        ReplaySha256 = replaySha, Roster = roster, EventCount = eventCount, ChangedEvents = changedEvents,
        TimelineLabelCount = timelineCount, ChangedTimelineLabels = changedTimeline, Checks = checks
    }, new JsonSerializerOptions { WriteIndented = true }));
}
Console.WriteLine($"Checks: {checks.Count}; failures: {failures}; roster entries: {roster.Count}; events: {eventCount}; explicit timeline labels: {timelineCount}");
return failures == 0 ? 0 : 1;
