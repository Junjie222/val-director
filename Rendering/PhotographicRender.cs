using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValorantMvm;

// Optional still backend. The existing renderer remains independent of Blender and this authored photographic material set.
static class PhotographicRender
{
 internal sealed record Progress(string Stage,int Sample,int Total,int? ProcessId=null,DateTime? ProcessStartedUtc=null,JsonElement? Device=null);
 internal sealed record Result(string Output,string Receipt,string Blender,TimeSpan Elapsed);
 internal static string Script=>Path.Combine(AppContext.BaseDirectory,"tools","photographic","render_scene.py");
 internal static string Materials=>Path.Combine(AppContext.BaseDirectory,"assets","photographic-materials");
 internal static string WorkRoot=>PhotographicStorage.Root;
 internal static string? FindBlender(string? configured=null,string? programsRoot=null)
 {
  configured??=Environment.GetEnvironmentVariable("MVM_BLENDER_EXE");
  if(string.IsNullOrWhiteSpace(configured))configured=new PhotographicSettings().LoadBlender();
  if(!string.IsNullOrWhiteSpace(configured))return Path.IsPathFullyQualified(configured)&&File.Exists(configured)?Path.GetFullPath(configured):null;
  return DiscoverBlender(programsRoot);
 }
 internal static string? DiscoverBlender(string? programsRoot=null)
 {
  var root=Path.Combine(programsRoot??Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blender Foundation");if(!Directory.Exists(root))return null;
  Version VersionOf(string path)=>Version.TryParse(Path.GetFileName(path).Replace("Blender ","",StringComparison.OrdinalIgnoreCase),out var version)?version:new(0,0);
  return Directory.EnumerateDirectories(root).OrderByDescending(VersionOf).Select(p=>Path.Combine(p,"blender.exe")).FirstOrDefault(File.Exists);
 }
 internal static Progress? ParseProgress(string line,int expected)
 {
  const string marker="MVM_PHOTO_PROGRESS ";var at=line.IndexOf(marker,StringComparison.Ordinal);
  if(at>=0)
  {
   try{using var json=JsonDocument.Parse(line[(at+marker.Length)..]);var p=json.RootElement;var stage=p.TryGetProperty("stage",out var s)?s.GetString()??"render":"render";var sample=p.TryGetProperty("sample",out var n)&&n.TryGetInt32(out var v)?v:0;var total=p.TryGetProperty("total",out var t)&&t.TryGetInt32(out var count)?count:expected;return new(stage,Math.Max(0,sample),Math.Max(1,total),Device:p.TryGetProperty("device",out var device)?device.Clone():null);}
   catch(JsonException){return null;}catch(InvalidOperationException){return null;}
  }
  var match=Regex.Match(line,@"(?:Sample|Rendered)\s+(\d+)\s*/\s*(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
  return match.Success&&int.TryParse(match.Groups[1].Value,out var done)&&int.TryParse(match.Groups[2].Value,out var all)?new("render",done,Math.Max(1,all)):null;
 }
 internal static ProcessStartInfo CreateStartInfo(string blender,string script,string scene,string output,string materials,int samples)
 {
  var start=new ProcessStartInfo(blender){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=scene};
  foreach(var arg in new[]{"--background","--factory-startup","--disable-autoexec","--python-exit-code","1","--python",script,"--",scene,output,"--samples",samples.ToString(CultureInfo.InvariantCulture),"--materials",materials,"--device","gpu"})start.ArgumentList.Add(arg);
  var cache=Path.Combine(scene,".cache");start.Environment["BLENDER_USER_CONFIG"]=Path.Combine(cache,"blender");start.Environment["CUDA_CACHE_PATH"]=Path.Combine(cache,"cuda");start.Environment["OPTIX_CACHE_PATH"]=Path.Combine(cache,"optix");start.Environment["PYTHONPYCACHEPREFIX"]=Path.Combine(cache,"python");
  return start;
 }
 internal static async Task<Result> RunAsync(string sceneDirectory,string output,int samples,Action<Progress>? progress=null,CancellationToken cancellation=default,string? script=null,string? materials=null,string? blender=null)
 {
  if(samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(samples));
  sceneDirectory=Path.GetFullPath(sceneDirectory);output=Path.GetFullPath(output);script??=Script;materials??=Materials;blender??=FindBlender();
  if(blender is null)throw new InvalidOperationException("Photographic stills need an installed Blender with Cycles. Blender was not found.");
  if(!File.Exists(script)||!File.Exists(Path.Combine(materials,"manifest.json")))throw new InvalidOperationException("The photographic renderer or its material set is missing.");
  if(!File.Exists(Path.Combine(sceneDirectory,"scene.gltf"))||!File.Exists(Path.Combine(sceneDirectory,"scene.json")))throw new InvalidDataException("The photographic scene export is incomplete.");
  var receipt=output+".photographic.json";if(File.Exists(output)||File.Exists(receipt))throw new IOException("Photographic output must be a new file.");Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  var stdout=Path.Combine(sceneDirectory,"blender.stdout.log");var stderr=Path.Combine(sceneDirectory,"blender.stderr.log");var watch=Stopwatch.StartNew();
  using var process=new Process{StartInfo=CreateStartInfo(blender,script,sceneDirectory,output,materials,samples)};cancellation.ThrowIfCancellationRequested();
  if(!process.Start())throw new InvalidOperationException("The photographic renderer could not start.");
  async Task Pump(StreamReader reader,string log,bool report)
  {
   await using var writer=new StreamWriter(log,false);while(await reader.ReadLineAsync() is { } line){await writer.WriteLineAsync(line);if(report&&ParseProgress(line,samples) is { } update)progress?.Invoke(update);}
  }
  var outTask=Pump(process.StandardOutput,stdout,true);var errorTask=Pump(process.StandardError,stderr,false);
  var exitTask=process.WaitForExitAsync(cancellation);
  try
  {
   progress?.Invoke(new("process-started",0,samples,process.Id,process.StartTime.ToUniversalTime()));
   // A failed log write or progress callback must not leave Blender blocked on an undrained pipe.
   var pending=new List<Task>{exitTask,outTask,errorTask};
   while(!exitTask.IsCompleted){var finished=await Task.WhenAny(pending);if(ReferenceEquals(finished,exitTask))break;pending.Remove(finished);await finished;}
   await exitTask;await Task.WhenAll(outTask,errorTask);
  }
  catch
  {
   try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
   await process.WaitForExitAsync(CancellationToken.None);try{await Task.WhenAll(outTask,errorTask);}catch{}
   throw;
  }
  if(process.ExitCode!=0)throw new InvalidOperationException($"Photographic rendering stopped (exit {process.ExitCode}). Details: {stderr}");
  if(!File.Exists(output)||new FileInfo(output).Length<8||!File.Exists(receipt))throw new InvalidDataException("The photographic renderer did not complete its image and receipt.");
  using(var image=File.OpenRead(output)){Span<byte> signature=stackalloc byte[8];image.ReadExactly(signature);if(!signature.SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException("The photographic renderer output is not a PNG image.");}
  using(var json=JsonDocument.Parse(await File.ReadAllBytesAsync(receipt,cancellation)))if(!json.RootElement.TryGetProperty("complete",out var complete)||complete.ValueKind!=JsonValueKind.True)throw new InvalidDataException("The photographic renderer receipt is incomplete.");
  progress?.Invoke(new("complete",samples,samples));return new(output,receipt,blender,watch.Elapsed);
 }
}

// A selected executable is a per-user preference. Environment overrides always win.
sealed class PhotographicSettings(string? path=null)
{
 readonly string file=path??Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","setup.json");
 internal string? LoadBlender()=>Programs().GetValueOrDefault("blender");
 internal void SaveBlender(string executable)=>Save("blender","Blender",executable);
 internal string? LoadFfmpeg()=>Programs().GetValueOrDefault("ffmpeg");
 internal void SaveFfmpeg(string executable)=>Save("ffmpeg","ffmpeg",executable);
 Dictionary<string,string> Programs()
 {
  try{using var stream=File.OpenRead(file);if(stream.Length>16*1024)return[];using var json=JsonDocument.Parse(stream);return json.RootElement.EnumerateObject().Where(p=>p.Value.ValueKind==JsonValueKind.String).GroupBy(p=>p.Name).ToDictionary(g=>g.Key,g=>g.Last().Value.GetString()!);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException){return[];}
 }
 void Save(string key,string name,string executable)
 {
  if(!Path.IsPathFullyQualified(executable)||!File.Exists(executable))throw new ArgumentException($"Choose an existing {name} executable using its full path.");
  Directory.CreateDirectory(Path.GetDirectoryName(file)!);var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.WriteAllText(temporary,JsonSerializer.Serialize(new Dictionary<string,string>(Programs()){[key]=Path.GetFullPath(executable)}));File.Move(temporary,file,true);}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
}
