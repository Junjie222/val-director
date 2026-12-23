using System.Text;
using System.Text.Json;
using ValorantMvm;

// GameInstallFinder <new folder>   checks the search order and the folder check on made-up installs
// GameInstallFinder --this-pc      prints what is found on this computer (reads records and the program file, changes nothing)
if (args is ["--this-pc"])
{
 foreach (var install in GameInstallFinder.FindAll()) { var watch = System.Diagnostics.Stopwatch.StartNew(); var version = GameInstallFinder.VersionText(GameInstallFinder.ReadBuild(install.Executable)); Console.WriteLine($"{install.FoundBy}: {install.Folder} ({version}, {watch.ElapsedMilliseconds} ms)"); }
 return 0;
}
var root = Path.GetFullPath(args.Single()); if (Directory.Exists(root)) throw new IOException("Use a new folder."); Directory.CreateDirectory(root); var failures = 0;
void Check(string name, bool ok) { if (!ok) failures++; Console.WriteLine((ok ? "PASS " : "FAIL ") + name); }
string Install(string name, byte[]? program = null)
{
 var live = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.Combine(live, "ShooterGame", "Content", "Paks")); Directory.CreateDirectory(Path.Combine(live, "ShooterGame", "Binaries", "Win64"));
 File.WriteAllBytes(Path.Combine(live, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe"), program ?? [1, 2, 3]); return live;
}
var data = Path.Combine(root, "ProgramData"); var settings = Path.Combine(data, "Riot Games", "Metadata", "valorant.live", "valorant.live.product_settings.yaml"); Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
string recorded = Install("records/VALORANT/live"), listed = Install("listed/VALORANT/live"), common = Install("drive/Riot Games/VALORANT/live"), associated = Install("associated/VALORANT/live"); string[] uninstall = [listed], drives = [Path.Combine(root, "drive")];
var places = new GameInstallFinder.Places(data, () => uninstall, () => drives);
Check("Without records the Windows app list is used", GameInstallFinder.Find(places) is { FoundBy: "Windows app list" } a && a.Folder == listed);
File.WriteAllText(settings, "patching_policy: \"manual\"\nproduct_install_full_path: \"" + recorded.Replace('\\', '/') + "\"\nproduct_install_root: \"x\"\n");
Check("Riot's install record comes first", GameInstallFinder.Find(places) is { FoundBy: "Riot install record" } b && b.Folder == recorded);
Check("All sources are listed once, in order", GameInstallFinder.FindAll(places).Select(i => i.Folder).SequenceEqual([recorded, listed, common]));
File.WriteAllText(settings, "product_install_full_path: \"" + recorded.Replace("\\", "\\\\") + "\"\r\n");
Check("A record with escaped backslashes is read", GameInstallFinder.Find(places)?.Folder == recorded);
File.WriteAllText(settings, "product_install_full_path: " + recorded.Replace('\\', '/') + "\r\n");
Check("A record without quotes is read", GameInstallFinder.Find(places)?.Folder == recorded);
File.WriteAllText(settings, "product_install_full_path: \"" + Path.Combine(root, "removed").Replace('\\', '/') + "\"\n");
Check("A record of a removed install is skipped", GameInstallFinder.Find(places)?.Folder == listed);
File.WriteAllText(Path.Combine(data, "Riot Games", "RiotClientInstalls.json"), JsonSerializer.Serialize(new { associated_client = new Dictionary<string, string> { [Path.Combine(root, "other", "League").Replace('\\', '/')] = "x", [associated.Replace('\\', '/') + "/"] = "x" } }));
Check("The client's own list is the second record", GameInstallFinder.Find(places)?.Folder == associated);
File.WriteAllText(Path.Combine(data, "Riot Games", "RiotClientInstalls.json"), "{ broken"); uninstall = [];
Check("Broken records fall back to common folders", GameInstallFinder.Find(places) is { FoundBy: "common folder" } c && c.Folder == common);
drives = [];
Check("Nothing found gives no install", GameInstallFinder.Find(places) is null);
foreach (var (name, choice) in new[] { ("the live folder", common), ("the VALORANT folder", Path.GetDirectoryName(common)!), ("the Riot Games folder", Path.Combine(root, "drive", "Riot Games")), ("the drive", Path.Combine(root, "drive")), ("the Paks folder", Path.Combine(common, "ShooterGame", "Content", "Paks")), ("a quoted path", "\"" + common + "\\\"") })
 Check("A choice of " + name + " is accepted", GameInstallFinder.FromChoice(choice, out var problem) is { FoundBy: "chosen by you" } chosen && chosen.Folder == common && problem == "");
Check("A folder without the game is refused with a reason", GameInstallFinder.FromChoice(data, out var why) is null && why.Contains("ShooterGame"));
Check("A missing folder is refused with a reason", GameInstallFinder.FromChoice(Path.Combine(root, "nowhere"), out why) is null && why.Contains("does not exist"));
Check("An empty choice is refused with a reason", GameInstallFinder.FromChoice(" ", out why) is null && why.Contains("Choose"));
byte[] Program(int before, params (Encoding Encoding, string Text)[] texts) { var stream = new MemoryStream(); stream.Write(new byte[before]); foreach (var (encoding, text) in texts) { stream.Write(encoding.GetBytes(text)); stream.Write(new byte[8]); } return stream.ToArray(); }
string? Build(string name, byte[] program) { var path = Path.Combine(root, name + ".bin"); File.WriteAllBytes(path, program); return GameInstallFinder.ReadBuild(path); }
const string build = "++Ares-Core+release-13.10";
Check("The build name is read from wide text", Build("wide", Program(100, (Encoding.Unicode, build))) == build);
Check("The build name is read from plain text", Build("plain", Program(101, (Encoding.ASCII, build), (Encoding.ASCII, build))) == build);
Check("A build name across the read border is found", new[] { 4194304 - 30, 4194304 + 200, 4194304 + 256 - 20 }.All(at => Build("border-" + at, Program(at, (Encoding.Unicode, build))) == build));
Check("Two different build names give none", Build("two", Program(4, (Encoding.ASCII, build), (Encoding.ASCII, "++Ares-Core+release-13.11"))) is null);
Check("A longer name is not cut short", Build("longer", Program(4, (Encoding.ASCII, build + "-hotfix"))) is null);
Check("The version is shown without the prefix", GameInstallFinder.VersionText(build) == "13.10" && GameInstallFinder.VersionText(null) == "unknown");
Console.WriteLine(failures == 0 ? "all passed" : failures + " failed"); return failures == 0 ? 0 : 1;
