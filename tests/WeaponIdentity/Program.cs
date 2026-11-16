using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Calls production identity resolution only. No app, scene, animation sampler or GPU is started.
// The optional replay audit compares every observed gun label with its independently pinned class inventory.
if (args.Length is not (1 or 5))
    throw new ArgumentException("Usage: WeaponIdentity <app.dll> [<match-data.json> <weapons-manifest.json> <pov-manifest.json> <report.json>]");
var dll = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(Path.GetDirectoryName(dll)!, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
var method = assembly.GetType("ValorantMvm.GeneralPovWeapon", true)!
    .GetMethod("EquipmentCode", BindingFlags.Static | BindingFlags.NonPublic)!;
string? Resolve(string? equipment) => (string?)method.Invoke(null, [equipment]);
var checks = new List<object>();
var failures = 0;
void Check(string name, bool passed, object? detail = null)
{
    checks.Add(new { Name = name, Passed = passed, Detail = detail });
    if (!passed) failures++;
    Console.WriteLine((passed ? "PASS " : "FAIL ") + name + (detail is null ? "" : ": " + JsonSerializer.Serialize(detail)));
}
// Removing Bandit, choosing a different weapon, or breaking the presentation suffix must fail these checks.
foreach (var label in new[] { "Bandit", "Compact Pistol", "Compact", "CompactRogue" })
foreach (var suffix in new[] { "", " (cosmetic unverified)" })
    Check(label + suffix + " selects Compact", Resolve(label + suffix) == "Compact", Resolve(label + suffix));
// These routes are admitted only with the separately pinned real HMG/DoubleSniper asset packs.
// They must never regress into LMG, Boltsniper or another visually similar gun.
foreach (var pair in new (string[] Labels, string Code)[]
{
    (new[] { "Odin", "HMG", "HeavyMachineGun" }, "HMG"),
    (new[] { "Outlaw", "DS_Gun", "Doublesniper", "DoubleSniper" }, "DoubleSniper"),
    (new[] { "Frenzy", "AutoPistol", "AutomaticPistol" }, "AutoPistol"), (new[] { "Stinger", "Vector" }, "Vector"),
    (new[] { "Bucky", "PumpShotgun" }, "PumpShotgun"), (new[] { "Judge", "AutoShotgun", "AutomaticShotgun" }, "AutoShotgun")
})
foreach (var label in pair.Labels)
foreach (var suffix in new[] { "", " (cosmetic unverified)" })
    Check(label + suffix + " selects its restored native class", Resolve(label + suffix) == pair.Code, Resolve(label + suffix));
foreach (var pair in new (string Label, string Code)[]
{
    ("Classic", "BasePistol"), ("Vandal", "AK"), ("Phantom", "Carbine"), ("Sheriff", "Revolver"),
    ("Operator", "Boltsniper"), ("Ghost", "Luger"), ("Spectre", "MP5"), ("LightMachineGun", "LMG"),
    ("Warden", "BattleRifle"), ("Guardian", "DMR"), ("Ability_Melee_Base", "Melee"), ("Ares", "LMG"),
    ("CompactPistol", "Compact"), ("AssaultRifle_AK", "AK"), ("AssaultRifle_ACR", "Carbine"),
    ("AssaultRifle_Burst", "Burst"), ("LugerPistol", "Luger"), ("RevolverPistol", "Revolver"),
    ("SawedOffShotgun", "Slim"), ("BoltSniper", "Boltsniper"), ("LeverSniperRifle", "Leversniper"), ("SubMachineGun_MP5", "MP5")
})
    Check(pair.Label + " keeps its weapon class", Resolve(pair.Label) == pair.Code, Resolve(pair.Label));
foreach (var label in new string?[] { null, "", "unknown", "Ability_Sequoia_4_Wave", "Ability_Smonk_E_MapTargetSmokeV2", "BombEquippable", "none" })
    Check((label ?? "null") + " does not invent a gun", Resolve(label) is null);
var meleeFallback = assembly.GetType("ValorantMvm.PovRigAnimation", true)!
    .GetMethod("UseBaseMeleeForMissingIdle", BindingFlags.Static | BindingFlags.NonPublic)!;
foreach (var c in new[] { ("Melee", "Melee", false, true), ("Melee", "Melee", true, false),
    ("AK", "AK", false, false), ("Melee", "AK", false, false), ("unknown", "Melee", false, false) })
    Check("Base melee fallback policy " + c, (bool)meleeFallback.Invoke(null, [c.Item1,c.Item2,c.Item3])! == c.Item4);
var gripCache = assembly.GetType("ValorantMvm.RecordedPlayers", true)!
    .GetField("heldGunRegistrations", BindingFlags.Instance | BindingFlags.NonPublic)!;
Check("Third-person grip cache separates agent and weapon across equipment switches",
    gripCache.FieldType.GetGenericArguments()[0] == typeof(ValueTuple<string,string>));
var cachedGrip = assembly.GetType("ValorantMvm.RecordedPlayers", true)!
    .GetMethod("CachedHeldGrip", BindingFlags.Static | BindingFlags.NonPublic)!;
var grips=new Dictionary<(string Agent,string Weapon),System.Numerics.Matrix4x4?>();var loads=0;
Func<System.Numerics.Matrix4x4?> loadGrip=()=>System.Numerics.Matrix4x4.CreateTranslation(++loads,0,0);
System.Numerics.Matrix4x4? Grip(string agent,string weapon)=>(System.Numerics.Matrix4x4?)cachedGrip.Invoke(null,[grips,agent,weapon,loadGrip]);
var sageOdin=Grip("Thorne","HMG");var sageOutlaw=Grip("Thorne","DoubleSniper");
Check("Same agent switches to the new weapon's own grip",sageOdin!=sageOutlaw&&loads==2);
Check("Reverse weapon switch reuses the original exact-pair grip",Grip("Thorne","HMG")==sageOdin&&loads==2);
Check("Distinct agent receives a separate grip",Grip("Phoenix","HMG")!=sageOdin&&loads==3);

var audit = new List<object>();
var missingInventory = new List<object>();
if (args.Length == 5)
{
    using var replay = JsonDocument.Parse(File.ReadAllText(args[1]));
    using var world = JsonDocument.Parse(File.ReadAllText(args[2]));
    using var pov = JsonDocument.Parse(File.ReadAllText(args[3]));
    var byClass = world.RootElement.GetProperty("weapons").EnumerateArray()
        .ToDictionary(x => x.GetProperty("class_path").GetString()!, x => x.GetProperty("code").GetString()!, StringComparer.Ordinal);
    var povCodes = pov.RootElement.GetProperty("weapons").EnumerateArray().Select(x => x.GetProperty("code").GetString()!).ToHashSet(StringComparer.Ordinal);
    var idleCodes = pov.RootElement.GetProperty("clips").EnumerateArray()
        .Where(x => x.GetProperty("target").GetString() == "arms" && x.GetProperty("state").GetString() == "idle")
        .Select(x => x.GetProperty("weapon").GetString()!).ToHashSet(StringComparer.Ordinal);
    var observations = replay.RootElement.GetProperty("players").EnumerateArray().SelectMany(player =>
        player.GetProperty("equipment").EnumerateArray().Where(row => row[3].GetString()!.Contains("/Guns/", StringComparison.Ordinal))
            .Select(row => new { Player = player.GetProperty("index").GetInt32(), Agent = player.GetProperty("agent_codename").GetString(),
                TimeMs = row[0].GetInt64(), Label = row[2].GetString()!, ClassPath = row[3].GetString()! })).ToArray();
    foreach (var group in observations.GroupBy(x => (x.Label, x.ClassPath)).OrderBy(x => x.Key.Label, StringComparer.Ordinal))
    {
        var players = group.Select(x => new { x.Player, x.Agent }).Distinct().ToArray();
        var resolved = Resolve(group.Key.Label);
        if (!byClass.TryGetValue(group.Key.ClassPath, out var expected))
        {
            var gap = new { group.Key.Label, group.Key.ClassPath, Observations = group.Count(), Players = players,
                FirstMs = group.Min(x => x.TimeMs), ResolvedCode = resolved, Reason = "No matching native class in installed third-person weapon inventory" };
            missingInventory.Add(gap);
            Console.WriteLine("GAP " + JsonSerializer.Serialize(gap));
            // A label may be unsupported; it must never silently borrow another class's gun.
            Check(group.Key.Label + " does not substitute another native weapon class", resolved is null, resolved);
            continue;
        }
        var hasPose = povCodes.Contains(expected) && idleCodes.Contains(expected);
        audit.Add(new { group.Key.Label, group.Key.ClassPath, Observations = group.Count(), Players = players,
            FirstMs = group.Min(x => x.TimeMs), ExpectedCode = expected, ResolvedCode = resolved, MatchingPovInventory = hasPose });
        Check("Every observed " + group.Key.Label + " label selects its recorded native class", resolved == expected, new { Expected = expected, Actual = resolved });
        Check(group.Key.Label + " has matching POV gun and idle clip inventory", hasPose);
    }
    var reportPath = Path.GetFullPath(args[4]);
    if (File.Exists(reportPath)) throw new IOException("Report must be new.");
    Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
    File.WriteAllText(reportPath, JsonSerializer.Serialize(new
    {
        Passed = failures == 0, Scope = "Production identity resolution and JSON inventory audit only; no visible pose or GPU acceptance",
        AssemblySha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(dll))),
        ReplaySha256 = replay.RootElement.GetProperty("source_replay_sha256").GetString(),
        FullReplayWeaponsCovered = failures == 0 && missingInventory.Count == 0,
        Checks = checks, WeaponLabels = audit, MissingInventory = missingInventory
    }, new JsonSerializerOptions { WriteIndented = true }));
}
return failures == 0 ? 0 : 1;
