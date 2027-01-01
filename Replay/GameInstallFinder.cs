using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ValorantMvm;

// The folder that holds ShooterGame, normally "...\Riot Games\VALORANT\live". FoundBy says in plain words where the path came from.
sealed record GameInstall(string Folder, string FoundBy)
{
 internal string Executable => Path.Combine(Folder, "ShooterGame", "Binaries", "Win64", "VALORANT-Win64-Shipping.exe");
 internal string Paks => Path.Combine(Folder, "ShooterGame", "Content", "Paks");
}

// Finds the installed game from a saved user choice, files, and one registry entry. It starts nothing and looks at no process.
// Order: saved user choice, Riot's own install records, the Windows uninstall entry, common folders. FromChoice checks a folder the user picked.
static class GameInstallFinder
{
 internal sealed record Places(string ProgramData, Func<IReadOnlyList<string>> UninstallFolders, Func<IReadOnlyList<string>> Drives, string? ChoiceFile = null)
 {
  internal static Places System => new(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Uninstall, FixedDrives, SavedChoicePath);
 }
 internal static string SavedChoicePath { get; set; } = DefaultChoicePath();
 static string DefaultChoicePath()
 {
  var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  return string.IsNullOrWhiteSpace(local) ? "" : Path.Combine(local, "VALORANT Movie Maker", "valorant-install.txt");
 }
 const string Product = "valorant.live", BuildPrefix = "++Ares-Core+release-";
 const long MaxRecordBytes = 4 << 20;

 internal static GameInstall? Find(Places? places = null) => FindAll(places).FirstOrDefault();
 internal static IReadOnlyList<GameInstall> FindAll(Places? places = null)
 {
  places ??= Places.System; var found = new List<GameInstall>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  void Add(string? folder, string by) { if (Usable(folder) is { } live && seen.Add(live)) found.Add(new(live, by)); }
  if (SavedChoice(places.ChoiceFile) is { } saved) Add(saved, "chosen by you");
  foreach (var folder in RiotRecords(places.ProgramData)) Add(folder, "Riot install record");
  foreach (var folder in places.UninstallFolders()) Add(folder, "Windows app list");
  foreach (var drive in places.Drives()) foreach (var parent in new[] { "", "Games", "Program Files", "Program Files (x86)" }) Add(Path.Combine(drive, parent, "Riot Games", "VALORANT", "live"), "common folder");
  return found;
 }
 // Persists a validated VALORANT install folder so non-default installs are found automatically across sessions.
 internal static void SaveChoice(string root)
 {
  if (FromChoice(root, out _) is not { } valid) return;
  var path = SavedChoicePath;
  if (string.IsNullOrWhiteSpace(path)) return;
  var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
  try
  {
   Directory.CreateDirectory(Path.GetDirectoryName(path)!);
   File.WriteAllText(temporary, valid.Folder, new UTF8Encoding(false));
   File.Move(temporary, path, true);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
  finally
  {
   try { if (File.Exists(temporary)) File.Delete(temporary); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
  }
 }
 static string? SavedChoice(string? path)
 {
  if (string.IsNullOrWhiteSpace(path) || Text(path) is not { } saved) return null;
  var line = saved.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
  return string.IsNullOrWhiteSpace(line) ? null : line;
 }
 // Accepts the live folder, a folder around it (VALORANT, Riot Games) or a folder inside it.
 internal static GameInstall? FromChoice(string? folder, out string problem)
 {
  problem = "";
  if (string.IsNullOrWhiteSpace(folder)) { problem = "Choose the folder VALORANT is installed in."; return null; }
  string full;
  try { full = Path.GetFullPath(folder.Trim().Trim('"')); }
  catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { problem = "This is not a folder path."; return null; }
  if (!Directory.Exists(full)) { problem = "This folder does not exist."; return null; }
  foreach (var inside in new[] { "", "live", Path.Combine("VALORANT", "live"), Path.Combine("Riot Games", "VALORANT", "live") }) if (Usable(Path.Combine(full, inside)) is { } live) return new(live, "chosen by you");
  for (var (parent, depth) = (Path.GetDirectoryName(full), 0); parent is not null && depth < 6; parent = Path.GetDirectoryName(parent), depth++) if (Usable(parent) is { } live) return new(live, "chosen by you");
  problem = "VALORANT was not found in this folder. Choose the folder that contains ShooterGame, normally Riot Games\\VALORANT\\live."; return null;
 }
 // The build name the program carries, for example "++Ares-Core+release-13.10". Null when there is none or more than one.
 internal static string? ReadBuild(string executable)
 {
  var builds = new HashSet<string>(StringComparer.Ordinal); byte[][] prefixes = [Encoding.ASCII.GetBytes(BuildPrefix), Encoding.Unicode.GetBytes(BuildPrefix)];
  using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
  const int overlap = 256; var buffer = new byte[(4 << 20) + overlap]; var kept = 0;
  while (true)
  {
   var read = stream.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, false); var length = kept + read; var last = length < buffer.Length;
   for (var wide = 0; wide < 2; wide++)
    for (var at = 0; at < length;)
    {
     var hit = buffer.AsSpan(at, length - at).IndexOf(prefixes[wide]); if (hit < 0) break;
     var start = at + hit; at = start + 1; if (!last && start >= length - overlap) break;
     var tail = buffer.AsSpan(start, Math.Min(length - start, 160)); var text = wide == 1 ? Encoding.Unicode.GetString(tail[..(tail.Length & ~1)]) : Encoding.Latin1.GetString(tail);
     var match = Regex.Match(text, @"\A\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}(?![A-Za-z0-9_.+\-])"); if (match.Success) builds.Add(match.Value);
    }
   if (last) break;
   buffer.AsSpan(length - overlap, overlap).CopyTo(buffer); kept = overlap;
  }
  return builds.Count == 1 ? builds.First() : null;
 }
 internal static string VersionText(string? build) => build is { } b && b.StartsWith(BuildPrefix, StringComparison.Ordinal) ? b[BuildPrefix.Length..] : "unknown";

 static string? Usable(string? folder)
 {
  if (string.IsNullOrWhiteSpace(folder)) return null;
  try
  {
   var live = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); var install = new GameInstall(live, "");
   return File.Exists(install.Executable) && Directory.Exists(install.Paks) ? live : null;
  }
  catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return null; }
 }
 static IEnumerable<string> RiotRecords(string programData)
 {
  var riot = Path.Combine(programData, "Riot Games");
  if (Text(Path.Combine(riot, "Metadata", Product, Product + ".product_settings.yaml")) is { } settings)
   foreach (Match line in Regex.Matches(settings, @"^\s*product_install_full_path:\s*(?:""((?:[^""\\]|\\.)*)""|'([^']*)'|(\S.*?))\s*$", RegexOptions.Multiline))
    yield return line.Groups[1].Success ? Regex.Replace(line.Groups[1].Value, @"\\(.)", "$1") : line.Groups[2].Success ? line.Groups[2].Value : line.Groups[3].Value;
  if (Text(Path.Combine(riot, "RiotClientInstalls.json")) is not { } clients) yield break;
  var names = new List<string>();
  try { using var json = JsonDocument.Parse(clients); if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("associated_client", out var games) && games.ValueKind == JsonValueKind.Object) names.AddRange(games.EnumerateObject().Select(game => game.Name)); }
  catch (JsonException) { }
  foreach (var name in names) if (name.Contains("VALORANT", StringComparison.OrdinalIgnoreCase)) yield return name;
 }
 static string? Text(string path)
 {
  try { var file = new FileInfo(path); return file.Exists && file.Length <= MaxRecordBytes ? File.ReadAllText(path) : null; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
 }
 static IReadOnlyList<string> Uninstall()
 {
  var folders = new List<string>(); if (!OperatingSystem.IsWindows()) return folders;
  foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
   try
   {
    using var root = RegistryKey.OpenBaseKey(hive, view); using var entry = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Riot Game " + Product);
    if (entry?.GetValue("InstallLocation") is string folder) folders.Add(folder);
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
  return folders;
 }
 static IReadOnlyList<string> FixedDrives()
 {
  try { return DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive => drive.RootDirectory.FullName).ToArray(); }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
 }
}
