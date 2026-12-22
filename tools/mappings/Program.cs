using System.Text.Json;
using ValorantMappings;

// Mappings <installed VALORANT-Win64-Shipping.exe> <new file.usmap> [new receipt.json]
// Exit codes: 0 written, 2 wrong use, 3 the game is running, 4 unknown game version, 1 any other failure.
if (args.Length is not (2 or 3)) { Console.Error.WriteLine("usage: Mappings <VALORANT-Win64-Shipping.exe> <new file.usmap> [new receipt.json]"); return 2; }
try
{
 string source = Path.GetFullPath(args[0]), target = Path.GetFullPath(args[1]); var receipt = args.Length == 3 ? Path.GetFullPath(args[2]) : null;
 if (!File.Exists(source)) { Console.Error.WriteLine("The game executable was not found: " + source); return 2; }
 if (File.Exists(target) || receipt is not null && File.Exists(receipt)) { Console.Error.WriteLine("An output file already exists; nothing was overwritten."); return 2; }
 if (NativeSafety.GameRunning()) { Console.Error.WriteLine("VALORANT is running. Close the game and try again."); return 3; }
 var install = Path.GetDirectoryName(source)!; if (Path.GetFileName(install).Equals("Win64", StringComparison.OrdinalIgnoreCase)) install = Path.GetFullPath(Path.Combine(install, "..", "..", ".."));
 foreach (var output in new[] { target, receipt }) if (output is not null && output.StartsWith(install.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("Choose an output folder outside the game installation."); return 2; }
 var clock = System.Diagnostics.Stopwatch.StartNew(); var result = MappingsGenerator.Generate(source);
 Write(target, result.File);
 var summary = JsonSerializer.Serialize(new { schema = "director-mappings-receipt-1", executable_sha256 = result.ExecutableSha256, mappings_sha256 = result.MappingsSha256, mappings_bytes = result.File.Length, engine = result.Engine, names = result.Names, enums = result.Enums, structs = result.Structs, seconds = Math.Round(clock.Elapsed.TotalSeconds, 2) }, new JsonSerializerOptions { WriteIndented = true });
 if (receipt is not null) Write(receipt, System.Text.Encoding.UTF8.GetBytes(summary)); Console.WriteLine(summary); return 0;
}
catch (UnknownLayoutException error) { Console.Error.WriteLine(error.Message); return 4; }
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Console.Error.WriteLine("The mappings file could not be made: " + error.Message); return 1; }

static void Write(string path, byte[] bytes)
{
 Directory.CreateDirectory(Path.GetDirectoryName(path)!); var partial = path + ".partial";
 using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
 File.Move(partial, path, false);
}
