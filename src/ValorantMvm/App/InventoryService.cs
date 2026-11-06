using System.Diagnostics;
using System.Text.Json;
namespace ValorantMvm;
public sealed class InventoryService
{
 public static string FindPython()
 {
  // Per-user and all-users python.org installs first (newest supported first), then python.exe on PATH.
  var versions=new[]{"Python314","Python313","Python312","Python311"};
  var roots=new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Python"),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)};
  foreach(var root in roots)foreach(var version in versions){var path=Path.Combine(root,version,"python.exe");if(File.Exists(path))return path;}
  foreach(var dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
  {if(dir.Contains("WindowsApps",StringComparison.OrdinalIgnoreCase))continue;string path;try{path=Path.Combine(dir.Trim('"'),"python.exe");}catch(ArgumentException){continue;}if(File.Exists(path))return path;}
  throw new FileNotFoundException("Python 3.11 or later was not found. Install it from python.org or put python.exe on PATH (see the repository README).");
 }
 public async Task<DemoMetadata> ReadAsync(string path)
 {
  var start=new ProcessStartInfo(FindPython()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
  start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"tools","read_one.py"));start.ArgumentList.Add(Path.GetFullPath(path));
  using var process=Process.Start(start)??throw new IOException("Could not start the original metadata reader.");
  try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(InvalidOperationException){}
  var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
  using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
  try{await process.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){process.Kill();throw new IOException("Metadata inspection timed out; no file was imported.");}
  if(process.ExitCode!=0)throw new InvalidDataException((await error).Trim());
  return JsonSerializer.Deserialize<DemoMetadata>(await output)??throw new InvalidDataException("No replay metadata returned.");
 }
}
