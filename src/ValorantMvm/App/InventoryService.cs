using System.Diagnostics;
using System.Text.Json;
namespace ValorantMvm;
public sealed class InventoryService
{
 public static string FindPython()
 {
  var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
  foreach(var version in new[]{"Python312","Python313","Python311"})
  {var path=Path.Combine(home,"AppData","Local","Programs","Python",version,"python.exe");if(File.Exists(path))return path;}
  throw new FileNotFoundException("Python 3.12 is required for verified replay metadata. See the local app README.");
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
