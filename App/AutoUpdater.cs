using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace ValorantMvm;

sealed record AvailableUpdate(string Tag,string Version,string ZipUrl,string? ShaUrl,string? AssetDigest,long SizeBytes,DateTimeOffset UpdatedAt,string ReleaseUrl,string ReleaseName)
{
 internal string Identity=>string.IsNullOrEmpty(AssetDigest)?$"{Tag}|{UpdatedAt.UtcTicks}":$"{Tag}|{AssetDigest}";
}

// Polite background polling for GitHub Releases (supports pre-releases and refreshed release zips),
// live launcher banner notifications, SHA-256 verified downloads, and clean swap-and-restart.
static class AutoUpdater
{
 const string ReleasesApiUrl="https://api.github.com/repos/Junjie222/val-director/releases?per_page=5";
 static readonly TimeSpan InitialDelay=TimeSpan.FromSeconds(3);
 static readonly TimeSpan PollInterval=TimeSpan.FromMinutes(15);
 static readonly HttpClient http=CreateClient();
 static readonly object gate=new();
 static readonly SemaphoreSlim checkGate=new(1,1);
 static readonly SemaphoreSlim installGate=new(1,1);
 static CancellationTokenSource? pollStop;
 static string? lastEtag;
 static AvailableUpdate? latestSeen;
 static AvailableUpdate? current;
 static bool installing;
 static string statusText="";
 static bool started;

 internal static event Action? Changed;

 internal static AvailableUpdate? Current{get{lock(gate)return current;}}
 internal static bool Installing{get{lock(gate)return installing;}}
 internal static string StatusText{get{lock(gate)return statusText;}}
 internal static bool CanSelfInstall=>File.Exists(Path.Combine(AppContext.BaseDirectory,"release-files.json"));

 static string DataFolder=>Path.Combine(LinkPaths.Local,"Valorant Director");
 static string InstalledFile=>Path.Combine(DataFolder,"installed-update.json");
 static string DismissedFile=>Path.Combine(DataFolder,"dismissed-update.txt");

 static HttpClient CreateClient()
 {
  var handler=new HttpClientHandler{AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate};
  var client=new HttpClient(handler){Timeout=TimeSpan.FromMinutes(10)};
  client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ValorantDirector",SafeUserAgentVersion()));
  client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
  return client;
 }

 static string SafeUserAgentVersion()
 {
  var raw=AppVersion.Text;
  var clean=new string(raw.Where(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_').ToArray());
  return clean.Length>0?clean:"0.1.0";
 }

 internal static void Start()
 {
  if(NativePlacement.Offscreen)return;
  lock(gate)
  {
   if(started)return;
   started=true;
   pollStop=new();
   var token=pollStop.Token;
   _ = Task.Run(()=>PollLoopAsync(token),token);
  }
 }

 internal static void Stop()
 {
  lock(gate)
  {
   pollStop?.Cancel();
   pollStop?.Dispose();
   pollStop=null;
   started=false;
  }
 }

 static async Task PollLoopAsync(CancellationToken token)
 {
  try
  {
   await Task.Delay(InitialDelay,token).ConfigureAwait(false);
   while(!token.IsCancellationRequested)
   {
    await CheckCoreAsync(force:false,token).ConfigureAwait(false);
    await Task.Delay(PollInterval,token).ConfigureAwait(false);
   }
  }
  catch(OperationCanceledException)when(token.IsCancellationRequested){}
 }

 internal static Task<(AvailableUpdate? Update,string Message)> CheckNowAsync(CancellationToken cancellationToken=default)=>
  CheckCoreAsync(force:true,cancellationToken);

 static async Task<(AvailableUpdate? Update,string Message)> CheckCoreAsync(bool force,CancellationToken cancellationToken)
 {
  if(NativePlacement.Offscreen)return(null,"Update checks are disabled off-screen.");
  if(!await checkGate.WaitAsync(0,cancellationToken).ConfigureAwait(false))
  {
   var existing=Current;
   return(existing,existing is not null?$"Update available: {existing.Tag}":"Checking for updates…");
  }
  try
  {
   using var request=new HttpRequestMessage(HttpMethod.Get,ReleasesApiUrl);
   string? etag;
   lock(gate)etag=force?null:lastEtag;
   if(!string.IsNullOrEmpty(etag))request.Headers.TryAddWithoutValidation("If-None-Match",etag);

   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
   timeout.CancelAfter(TimeSpan.FromSeconds(15));
   using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
   if(response.StatusCode==HttpStatusCode.NotModified)
   {
    var seen=ApplyLatest(latestSeen,includeDismissed:force);
    return(seen,seen is not null?$"Update available: {seen.Tag}":$"You are up to date (v{AppVersion.Text}).");
   }
   if(!response.IsSuccessStatusCode)
    return(Current,$"Could not check GitHub right now (HTTP {(int)response.StatusCode}).");

   var nextEtag=response.Headers.ETag?.Tag;
   await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
   using var doc=await JsonDocument.ParseAsync(stream,cancellationToken:timeout.Token).ConfigureAwait(false);
   var parsed=ParseLatestRelease(doc.RootElement);
   lock(gate){if(!string.IsNullOrEmpty(nextEtag))lastEtag=nextEtag;latestSeen=parsed;}

   var update=ApplyLatest(parsed,includeDismissed:force);
   if(update is not null)return(update,$"Update available: {update.Tag}");
   return(null,$"You are on the latest build (v{AppVersion.Text}).");
  }
  catch(Exception error)when(error is HttpRequestException or TaskCanceledException or JsonException or IOException or InvalidOperationException)
  {
   return(Current,"Could not reach GitHub to check for updates.");
  }
  finally{checkGate.Release();}
 }

 static AvailableUpdate? ApplyLatest(AvailableUpdate? candidate,bool includeDismissed)
 {
  var available=candidate is not null&&IsNewerThanInstalled(candidate)&&(!IsDismissed(candidate)||includeDismissed)?candidate:null;
  bool changed;
  lock(gate)
  {
   changed=current?.Identity!=available?.Identity;
   current=available;
  }
  if(changed)NotifyChanged();
  return available;
 }

 internal static void DismissCurrent()
 {
  AvailableUpdate? dismissed;
  lock(gate){dismissed=current;current=null;}
  if(dismissed is not null)
  {
   try
   {
    Directory.CreateDirectory(DataFolder);
    File.WriteAllText(DismissedFile,dismissed.Identity);
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
   NotifyChanged();
  }
 }

 static bool IsDismissed(AvailableUpdate update)
 {
  try{return File.Exists(DismissedFile)&&string.Equals(File.ReadAllText(DismissedFile).Trim(),update.Identity,StringComparison.OrdinalIgnoreCase);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){return false;}
 }

 internal static AvailableUpdate? ParseLatestRelease(JsonElement root)
 {
  if(root.ValueKind!=JsonValueKind.Array)return null;
  foreach(var release in root.EnumerateArray())
  {
   if(release.ValueKind!=JsonValueKind.Object)continue;
   if(release.TryGetProperty("draft",out var draft)&&draft.ValueKind==JsonValueKind.True)continue;
   var tag=release.TryGetProperty("tag_name",out var t)&&t.ValueKind==JsonValueKind.String?t.GetString()??"":"";
   var htmlUrl=release.TryGetProperty("html_url",out var u)&&u.ValueKind==JsonValueKind.String?u.GetString()??AppVersion.ReleasesPage:AppVersion.ReleasesPage;
   var name=release.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(n.GetString())?n.GetString()!:tag;
   if(string.IsNullOrWhiteSpace(tag)||!release.TryGetProperty("assets",out var assets)||assets.ValueKind!=JsonValueKind.Array)continue;

   string? zipUrl=null,shaUrl=null,digest=null;long size=0;DateTimeOffset updatedAt=DateTimeOffset.MinValue;
   foreach(var asset in assets.EnumerateArray())
   {
    if(asset.ValueKind!=JsonValueKind.Object)continue;
    var assetName=asset.TryGetProperty("name",out var an)&&an.ValueKind==JsonValueKind.String?an.GetString()??"":"";
    var dlUrl=asset.TryGetProperty("browser_download_url",out var dl)&&dl.ValueKind==JsonValueKind.String?dl.GetString():null;
    if(string.IsNullOrWhiteSpace(dlUrl))continue;
    if(assetName.EndsWith("-win-x64.zip",StringComparison.OrdinalIgnoreCase)&&assetName.StartsWith("Valorant-Director-",StringComparison.OrdinalIgnoreCase))
    {
     zipUrl=dlUrl;
     if(asset.TryGetProperty("size",out var sz)&&sz.ValueKind==JsonValueKind.Number)size=sz.GetInt64();
     if(asset.TryGetProperty("digest",out var dg)&&dg.ValueKind==JsonValueKind.String)digest=NormalizeSha(dg.GetString());
     if(asset.TryGetProperty("updated_at",out var ua)&&ua.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(ua.GetString(),out var parsedDate))updatedAt=parsedDate;
    }
    else if(assetName.EndsWith("-win-x64.zip.sha256",StringComparison.OrdinalIgnoreCase)&&assetName.StartsWith("Valorant-Director-",StringComparison.OrdinalIgnoreCase))
    {
     shaUrl=dlUrl;
    }
   }
   if(zipUrl is null)continue;
   if(updatedAt==DateTimeOffset.MinValue&&release.TryGetProperty("published_at",out var pa)&&pa.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(pa.GetString(),out var pubDate))updatedAt=pubDate;
   var version=tag.StartsWith('v')||tag.StartsWith('V')?tag[1..]:tag;
   return new(tag,version,zipUrl,shaUrl,digest,size,updatedAt,htmlUrl,name);
  }
  return null;
 }

 static string? NormalizeSha(string? raw)
 {
  if(string.IsNullOrWhiteSpace(raw))return null;
  var text=raw.Trim();
  if(text.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))text=text[7..].Trim();
  return text.Length==64&&text.All(Uri.IsHexDigit)?text.ToLowerInvariant():null;
 }

 internal static bool IsNewerThanInstalled(AvailableUpdate update)
 {
  var localVersion=AppVersion.Text.Trim();
  var appRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
  var installed=ReadInstalledRecord(appRoot);
  if(installed is not null)
  {
   if(!string.IsNullOrEmpty(update.AssetDigest)&&string.Equals(installed.Digest,update.AssetDigest,StringComparison.OrdinalIgnoreCase))
    return false;
   if(string.IsNullOrEmpty(update.AssetDigest)&&string.Equals(installed.Tag,update.Tag,StringComparison.OrdinalIgnoreCase)&&update.UpdatedAt<=installed.UpdatedAt.AddMinutes(1))
    return false;
  }

  var cmp=CompareSemVer(update.Version,localVersion);
  if(cmp>0)return true;
  if(cmp<0)return false;

  // Same version tag (e.g. refreshed 0.1.0-alpha.1 zip): check release-files.json timestamp with 5 min upload grace.
  var releaseList=Path.Combine(appRoot,"release-files.json");
  if(!File.Exists(releaseList))return false;
  var localBuiltUtc=new DateTimeOffset(File.GetLastWriteTimeUtc(releaseList),TimeSpan.Zero);
  return update.UpdatedAt>localBuiltUtc.AddMinutes(5);
 }

 internal static int CompareSemVer(string a,string b)
 {
  static (int Major,int Minor,int Patch,string Pre) Parse(string v)
  {
   v=v.Trim();if(v.StartsWith('v')||v.StartsWith('V'))v=v[1..];
   var plus=v.IndexOf('+');if(plus>=0)v=v[..plus];
   var dash=v.IndexOf('-');
   var core=dash>=0?v[..dash]:v;
   var pre=dash>=0?v[(dash+1)..]:"";
   var parts=core.Split('.');
   int Num(int i)=>i<parts.Length&&int.TryParse(parts[i],out var n)?n:0;
   return(Num(0),Num(1),Num(2),pre);
  }
  var pa=Parse(a);var pb=Parse(b);
  if(pa.Major!=pb.Major)return pa.Major.CompareTo(pb.Major);
  if(pa.Minor!=pb.Minor)return pa.Minor.CompareTo(pb.Minor);
  if(pa.Patch!=pb.Patch)return pa.Patch.CompareTo(pb.Patch);
  if(pa.Pre==pb.Pre)return 0;
  if(pa.Pre.Length==0)return 1;// release > prerelease
  if(pb.Pre.Length==0)return -1;
  var sa=pa.Pre.Split('.');var sb=pb.Pre.Split('.');
  for(var i=0;i<Math.Max(sa.Length,sb.Length);i++)
  {
   if(i>=sa.Length)return -1;
   if(i>=sb.Length)return 1;
   var na=int.TryParse(sa[i],out var ia);var nb=int.TryParse(sb[i],out var ib);
   var c=na&&nb?ia.CompareTo(ib):string.Compare(sa[i],sb[i],StringComparison.OrdinalIgnoreCase);
   if(c!=0)return c;
  }
  return 0;
 }

 sealed record InstalledRecord(string AppRoot,string Tag,string? Digest,DateTimeOffset UpdatedAt);
 static InstalledRecord? ReadInstalledRecord(string appRoot)
 {
  try
  {
   if(!File.Exists(InstalledFile))return null;
   using var doc=JsonDocument.Parse(File.ReadAllText(InstalledFile));
   var r=doc.RootElement;
   var root=r.TryGetProperty("app_root",out var ar)?ar.GetString():null;
   if(!string.Equals(root,appRoot,StringComparison.OrdinalIgnoreCase))return null;
   var tag=r.TryGetProperty("tag",out var t)?t.GetString()??"":"";
   var digest=r.TryGetProperty("digest",out var d)&&d.ValueKind==JsonValueKind.String?NormalizeSha(d.GetString()):null;
   var updated=r.TryGetProperty("updated_at",out var u)&&u.ValueKind==JsonValueKind.String&&DateTimeOffset.TryParse(u.GetString(),out var dt)?dt:DateTimeOffset.MinValue;
   return new(root!,tag,digest,updated);
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){return null;}
 }

 static void WriteInstalledRecord(string appRoot,AvailableUpdate update)
 {
  Directory.CreateDirectory(DataFolder);
  var node=new JsonObject
  {
   ["app_root"]=appRoot,
   ["tag"]=update.Tag,
   ["digest"]=update.AssetDigest,
   ["updated_at"]=update.UpdatedAt.ToString("O"),
   ["installed_utc"]=DateTimeOffset.UtcNow.ToString("O")
  };
  var tmp=InstalledFile+"."+Guid.NewGuid().ToString("N")+".tmp";
  File.WriteAllText(tmp,node.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
  File.Move(tmp,InstalledFile,true);
 }

 internal static async Task<string?> InstallAsync(AvailableUpdate update,CancellationToken cancellationToken=default)
 {
  if(!CanSelfInstall)
  {
   CrashReporter.OpenReport(update.ReleaseUrl);
   return "Opened the release page in your browser (this is a development build without release-files.json).";
  }
  if(!await installGate.WaitAsync(0,cancellationToken).ConfigureAwait(false))return "An update is already in progress.";
  SetProgress(true,"Starting update download…");
  var updatesRoot=Path.Combine(DataFolder,"updates");
  var id=Guid.NewGuid().ToString("N")[..10];
  var zipPath=Path.Combine(updatesRoot,$"dl-{id}.zip");
  var stageDir=Path.Combine(updatesRoot,$"stage-{id}");
  var scriptPath=Path.Combine(updatesRoot,$"apply-{id}.ps1");
  try
  {
   Directory.CreateDirectory(updatesRoot);
   CleanupOldUpdates(updatesRoot);

   string? expectedSha=update.AssetDigest;
   if(!string.IsNullOrEmpty(update.ShaUrl))
   {
    SetProgress(true,"Reading release checksum…");
    var shaText=await http.GetStringAsync(update.ShaUrl,cancellationToken).ConfigureAwait(false);
    var parsedSha=NormalizeSha(shaText.Split([' ','\t','\r','\n'],StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
    if(parsedSha is null)throw new InvalidDataException("The release .sha256 file could not be read.");
    if(expectedSha is not null&&!string.Equals(expectedSha,parsedSha,StringComparison.OrdinalIgnoreCase))
     throw new InvalidDataException("Release SHA-256 mismatch between GitHub API and .sha256 file.");
    expectedSha=parsedSha;
   }
   if(expectedSha is null)throw new InvalidDataException("No SHA-256 checksum was published for this release.");

   using(var response=await http.GetAsync(update.ZipUrl,HttpCompletionOption.ResponseHeadersRead,cancellationToken).ConfigureAwait(false))
   {
    response.EnsureSuccessStatusCode();
    var total=response.Content.Headers.ContentLength??update.SizeBytes;
    await using var source=await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
    await using var target=new FileStream(zipPath,FileMode.Create,FileAccess.Write,FileShare.None,128*1024,useAsync:true);
    var buffer=new byte[128*1024];
    long readTotal=0;
    var lastReport=DateTime.UtcNow;
    int read;
    while((read=await source.ReadAsync(buffer,cancellationToken).ConfigureAwait(false))>0)
    {
     await target.WriteAsync(buffer.AsMemory(0,read),cancellationToken).ConfigureAwait(false);
     readTotal+=read;
     var now=DateTime.UtcNow;
     if(now-lastReport>=TimeSpan.FromMilliseconds(200))
     {
      lastReport=now;
      if(total>0)SetProgress(true,$"Downloading update… {Math.Min(99,(int)(readTotal*100/total))}% ({readTotal/1048576d:0.0} / {total/1048576d:0.0} MB)");
      else SetProgress(true,$"Downloading update… {readTotal/1048576d:0.0} MB");
     }
    }
   }

   SetProgress(true,"Verifying SHA-256 checksum…");
   string actualSha;
   using(var stream=File.OpenRead(zipPath))
    actualSha=Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,cancellationToken).ConfigureAwait(false));
   if(!string.Equals(actualSha,expectedSha,StringComparison.OrdinalIgnoreCase))
    throw new InvalidDataException("Downloaded update failed SHA-256 verification. Update cancelled.");

   SetProgress(true,"Unpacking update…");
   await Task.Run(()=>ZipFile.ExtractToDirectory(zipPath,stageDir,overwriteFiles:true),cancellationToken).ConfigureAwait(false);
   var topDirs=Directory.GetDirectories(stageDir);
   var payloadDir=topDirs.Length==1&&File.Exists(Path.Combine(topDirs[0],"Valorant-Director.exe"))?topDirs[0]:stageDir;
   if(!File.Exists(Path.Combine(payloadDir,"Valorant-Director.exe"))||!File.Exists(Path.Combine(payloadDir,"release-files.json")))
    throw new InvalidDataException("The downloaded update archive does not contain Valorant-Director.exe.");

   var appDir=Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
   WriteInstalledRecord(appDir,update with{AssetDigest=actualSha});

   SetProgress(true,"Restarting Valorant Director to finish update…");
   var script=BuildApplyScript(Environment.ProcessId,payloadDir,appDir,stageDir,zipPath);
   File.WriteAllText(scriptPath,script,new System.Text.UTF8Encoding(false));

   var start=new ProcessStartInfo("powershell.exe")
   {
    UseShellExecute=false,
    CreateNoWindow=true,
    WindowStyle=ProcessWindowStyle.Hidden
   };
   start.ArgumentList.Add("-NoProfile");
   start.ArgumentList.Add("-ExecutionPolicy");
   start.ArgumentList.Add("Bypass");
   start.ArgumentList.Add("-WindowStyle");
   start.ArgumentList.Add("Hidden");
   start.ArgumentList.Add("-File");
   start.ArgumentList.Add(scriptPath);
   Process.Start(start)?.Dispose();

   Stop();
   Application.Current?.Dispatcher.BeginInvoke(()=>Application.Current.Shutdown(0));
   return null;
  }
  catch(Exception error)when(error is not OutOfMemoryException)
  {
   try{if(File.Exists(zipPath))File.Delete(zipPath);}catch{}
   try{if(Directory.Exists(stageDir))Directory.Delete(stageDir,true);}catch{}
   SetProgress(false,"");
   return "Update failed: "+error.Message;
  }
  finally{installGate.Release();}
 }

 static void CleanupOldUpdates(string updatesRoot)
 {
  try
  {
   foreach(var file in Directory.EnumerateFiles(updatesRoot))
    if(File.GetLastWriteTimeUtc(file)<DateTime.UtcNow.AddDays(-1))try{File.Delete(file);}catch{}
   foreach(var dir in Directory.EnumerateDirectories(updatesRoot))
    if(Directory.GetLastWriteTimeUtc(dir)<DateTime.UtcNow.AddDays(-1))try{Directory.Delete(dir,true);}catch{}
  }
  catch{}
 }

 static string PsQuote(string value)=>"'"+value.Replace("'","''")+"'";

 static string BuildApplyScript(int pid,string sourceDir,string targetDir,string stageRoot,string zipPath)=>$$"""
$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {{pid}}
$source = {{PsQuote(sourceDir)}}
$target = {{PsQuote(targetDir)}}
$stageRoot = {{PsQuote(stageRoot)}}
$zipPath = {{PsQuote(zipPath)}}

$deadline = (Get-Date).AddSeconds(45)
while ((Get-Date) -lt $deadline) {
  if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
  Start-Sleep -Milliseconds 250
}
Start-Sleep -Milliseconds 400

$oldListPath = Join-Path $target 'release-files.json'
$newListPath = Join-Path $source 'release-files.json'
$oldFiles = @()
if (Test-Path -LiteralPath $oldListPath) {
  try { $oldFiles = @((Get-Content -LiteralPath $oldListPath -Raw | ConvertFrom-Json).files | ForEach-Object { $_.path }) } catch {}
}
$newSet = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
if (Test-Path -LiteralPath $newListPath) {
  try { (Get-Content -LiteralPath $newListPath -Raw | ConvertFrom-Json).files | ForEach-Object { [void]$newSet.Add($_.path) } } catch {}
}

foreach ($rel in $oldFiles) {
  if (-not $newSet.Contains($rel)) {
    $stale = Join-Path $target $rel
    if (Test-Path -LiteralPath $stale) { Remove-Item -LiteralPath $stale -Force -ErrorAction SilentlyContinue }
  }
}

$files = Get-ChildItem -LiteralPath $source -Recurse -File -Force
foreach ($f in $files) {
  $rel = $f.FullName.Substring($source.Length).TrimStart('\','/')
  $dest = Join-Path $target $rel
  $destDir = Split-Path -Parent $dest
  if (-not (Test-Path -LiteralPath $destDir)) { New-Item -ItemType Directory -Path $destDir -Force | Out-Null }
  for ($try = 0; $try -lt 12; $try++) {
    try {
      Copy-Item -LiteralPath $f.FullName -Destination $dest -Force -ErrorAction Stop
      break
    } catch {
      Start-Sleep -Milliseconds 250
    }
  }
}

Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
$exe = Join-Path $target 'Valorant-Director.exe'
if (Test-Path -LiteralPath $exe) {
  Start-Process -FilePath $exe -WorkingDirectory $target
}
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
""";

 static void SetProgress(bool active,string text)
 {
  lock(gate){installing=active;statusText=text;}
  NotifyChanged();
 }

 static void NotifyChanged()
 {
  try{Changed?.Invoke();}catch{}
 }
}
