using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace ValorantMvm;

// One slider or colour a look shader exposes, from a comment line in the file:
//   // @param ink "Ink strength" 0.8 0 1       -> uniform float ink;  default 0.8, range 0..1
//   // @color shadow "Shadow tint" 0.2 0.3 0.5 -> uniform vec3 shadow; default colour (0..1 each)
sealed record LookShaderParam(string Name,string Label,bool Colour,double[] Default,double Min,double Max);

// A look shader file: GLSL that defines `vec3 world(vec2 uv)` (the map, before the gun is drawn) and/or `vec3 final(vec2 uv)` (the
// whole graded frame), plus its @param / @color lines.
sealed record LookShaderFile(string Name,string Path,string Source,IReadOnlyList<LookShaderParam> Params,bool HasWorld,bool HasFinal);

// The shader a project uses (a file name in the Shaders folder, without extension) and the values that differ from the file's own.
sealed record CineLookShader(string Name,SortedDictionary<string,double[]>? Values=null)
{
 internal const int MaxValues=64;
 internal static bool Same(CineLookShader? a,CineLookShader? b)=>JsonSerializer.Serialize(a)==JsonSerializer.Serialize(b);
 internal CineLookShader With(string name,double[]? value)
 {
  var next=Values is null?new SortedDictionary<string,double[]>(StringComparer.Ordinal):new(Values,StringComparer.Ordinal);if(value is null)next.Remove(name);else next[name]=value;return this with{Values=next.Count==0?null:next};
 }
 internal void Validate()
 {
  if(string.IsNullOrWhiteSpace(Name)||Name.Length>120||Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Name!=Path.GetFileName(Name))throw new InvalidDataException("The look shader must be a file name in the Shaders folder.");
  if(Values is { } v&&(v.Count>MaxValues||v.Any(p=>p.Value is null||p.Value.Length is not (1 or 3)||!p.Value.All(double.IsFinite))))throw new InvalidDataException("Look shader values must be one number or three colour channels.");
 }
}

// Look shaders: .glsl files in Documents\VALORANT Movie Maker\Shaders (MVM_LOOKS_DIR overrides; off-screen checks get their own folder).
// The included ones are copied in once; after that the folder belongs to whoever edits it. It is watched, so saving a file in any editor
// updates the viewport. A file that does not compile leaves the last good shader on screen and its error in the Look panel.
static class LookShaders
{
 static readonly Regex ParamLine=new(@"^\s*//\s*@(param|color)\s+([A-Za-z_]\w*)\s*(?:""([^""]*)"")?\s*(.*)$",RegexOptions.Multiline|RegexOptions.CultureInvariant);
 static readonly Regex WorldEntry=new(@"\bvec3\s+world\s*\(\s*vec2\b",RegexOptions.CultureInvariant),FinalEntry=new(@"\bvec3\s+final\s*\(\s*vec2\b",RegexOptions.CultureInvariant);
 static readonly Dictionary<string,double[]> values=new(StringComparer.Ordinal);
 static FileSystemWatcher? watcher;static int reloadQueued;

 public static string Folder=>Environment.GetEnvironmentVariable("MVM_LOOKS_DIR") is { Length:>0 } dir?dir:
  NativePlacement.Offscreen?System.IO.Path.Combine(System.IO.Path.GetTempPath(),"VALORANT-MVM-checks","shaders-"+Environment.ProcessId.ToString(CultureInfo.InvariantCulture)):System.IO.Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Shaders");
 public static string ShippedFolder=>System.IO.Path.Combine(AppContext.BaseDirectory,"looks");

 // Bumped whenever another file or another text has to be compiled; values alone never recompile.
 public static int SourceVersion {get;private set;}
 public static string? Active {get;private set;}
 public static LookShaderFile? Current {get;private set;}
 // The last compile error for the active look (null when it compiled), set by the renderer.
 public static string? Error {get;private set;}
 // Raised on the UI thread after a file change, a selection or a compile result.
 public static event Action? Changed;

 // While a render runs, a saved file waits for it to end: every frame of a clip has the same shader.
 public static bool Held{get=>held;set{if(held==value)return;held=value;if(!held&&filesWaiting){filesWaiting=false;FilesChanged();}}}
 static bool held,filesWaiting;

 // Copies in shipped looks the folder has not received before, and refreshes shipped looks the user has not edited since (the ledger
 // keeps each shipped file's hash). A shipped look the user deleted stays deleted; an edited one is never overwritten.
 public static void Seed()
 {
  try
  {
   Directory.CreateDirectory(Folder);
   var ledger=System.IO.Path.Combine(Folder,".shipped");var seen=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   if(File.Exists(ledger))foreach(var line in File.ReadAllLines(ledger)){var parts=line.Split('|');if(parts[0].Length>0)seen[parts[0]]=parts.Length>1?parts[1]:"";}
   static string Hash(string path)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
   if(Directory.Exists(ShippedFolder))
    foreach(var file in Directory.GetFiles(ShippedFolder,"*.glsl"))
    {
     var name=System.IO.Path.GetFileName(file);var target=System.IO.Path.Combine(Folder,name);var shipped=Hash(file);
     if(!seen.TryGetValue(name,out var recorded)){if(!File.Exists(target))File.Copy(file,target);seen[name]=shipped;continue;}
     if(recorded==shipped||!File.Exists(target))continue;
     if(Hash(target)==recorded){File.Copy(file,target,true);seen[name]=shipped;}
    }
   File.WriteAllLines(ledger,seen.OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase).Select(p=>p.Key+"|"+p.Value));
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine("The included shaders were not copied: "+error.Message);}
  Watch();
 }

 public static IReadOnlyList<string> List()
 {
  try{return Directory.Exists(Folder)?Directory.GetFiles(Folder,"*.glsl").Select(f=>System.IO.Path.GetFileNameWithoutExtension(f)).Order(StringComparer.OrdinalIgnoreCase).ToArray():[];}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){return [];}
 }

 public static string PathOf(string name)=>System.IO.Path.Combine(Folder,name+".glsl");

 // The project's shader (null = none). The file is only read again when another one is chosen.
 public static void Use(CineLookShader? look)
 {
  values.Clear();if(look?.Values is { } saved)foreach(var (k,v) in saved)values[k]=(double[])v.Clone();
  if(look?.Name==Active&&(Active is null||Current is not null))return;Active=look?.Name;Load();
 }

 // The value a parameter draws with: the saved one when it fits the parameter, else the file's default.
 public static double[] ValueOf(LookShaderParam p)=>values.TryGetValue(p.Name,out var v)&&v.Length==p.Default.Length&&v.All(double.IsFinite)?v:p.Default;

 internal static void ReportCompile(string? error)
 {
  if(error==Error)return;Error=error;Notify();
 }

 static void Load()
 {
  LookShaderFile? loaded=null;string? error=null;
  if(Active is { } name)
  {
   var path=PathOf(name);
   for(var attempt=0;attempt<5&&loaded is null&&error is null;attempt++)
   {
    try{loaded=Parse(name,path,File.ReadAllText(path));}
    catch(FileNotFoundException){error=$"{name}.glsl is not in {Folder}.";}
    catch(DirectoryNotFoundException){error=$"{Folder} does not exist.";}
    catch(IOException)when(attempt<4){Thread.Sleep(40);}// an editor still writing the file
    catch(Exception e)when(e is IOException or UnauthorizedAccessException){error=e.Message;}
   }
  }
  Current=loaded;Error=error;SourceVersion++;Notify();
 }

 internal static LookShaderFile Parse(string name,string path,string source)
 {
  var list=new List<LookShaderParam>();var names=new HashSet<string>(StringComparer.Ordinal);
  foreach(Match m in ParamLine.Matches(source))
  {
   var colour=m.Groups[1].Value=="color";var id=m.Groups[2].Value;if(!names.Add(id))continue;
   var label=m.Groups[3].Success&&m.Groups[3].Value.Length>0?m.Groups[3].Value:id;
   var numbers=m.Groups[4].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(t=>double.TryParse(t,NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:double.NaN).TakeWhile(double.IsFinite).ToArray();
   if(colour){var c=new double[3];for(var i=0;i<3;i++)c[i]=Math.Clamp(i<numbers.Length?numbers[i]:1,0,1);list.Add(new(id,label,true,c,0,1));}
   else
   {
    var d=numbers.Length>0?numbers[0]:0;var min=numbers.Length>1?numbers[1]:Math.Min(0,d);var max=numbers.Length>2?numbers[2]:Math.Max(1,d);if(max<min)(min,max)=(max,min);if(max==min)max=min+1;
    list.Add(new(id,label,false,[Math.Clamp(d,min,max)],min,max));
   }
  }
  // Entry points count only in code, not in comments that mention them.
  var code=Regex.Replace(Regex.Replace(source,@"/\*.*?\*/"," ",RegexOptions.Singleline),@"//[^\n]*","");
  return new(name,path,source,list,WorldEntry.IsMatch(code),FinalEntry.IsMatch(code));
 }

 static void Watch()
 {
  if(watcher is not null||!Directory.Exists(Folder))return;
  try
  {
   watcher=new FileSystemWatcher(Folder,"*.glsl"){NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.FileName|NotifyFilters.Size,IncludeSubdirectories=false};
   void Queue(object? s,FileSystemEventArgs e)
   {
    if(Interlocked.Exchange(ref reloadQueued,1)==1)return;
    // Editors save in several writes; read once they settle.
    _=Task.Delay(120).ContinueWith(_=>{Interlocked.Exchange(ref reloadQueued,0);OnUi(FilesChanged);},TaskScheduler.Default);
   }
   watcher.Changed+=Queue;watcher.Created+=Queue;watcher.Deleted+=Queue;watcher.Renamed+=(s,e)=>Queue(s,e);watcher.EnableRaisingEvents=true;
  }
  catch(Exception error)when(error is IOException or ArgumentException or PlatformNotSupportedException){System.Diagnostics.Trace.WriteLine("The shader folder is not watched: "+error.Message);}
 }

 // Re-reads the active file when its text changed; always tells listeners (the list of looks may have changed).
 internal static void FilesChanged()
 {
  if(held){filesWaiting=true;return;}
  if(Active is { } name)
  {
   string? text=null;try{text=File.ReadAllText(PathOf(name));}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
   if(text is null||text!=Current?.Source){Load();return;}
  }
  Notify();
 }

 // Always posted, never run inline: the renderer reports compile results in the middle of drawing a frame.
 static void Notify(){if(Application.Current?.Dispatcher is { } d)d.BeginInvoke(()=>Changed?.Invoke());else Changed?.Invoke();}
 static void OnUi(Action action)
 {
  var dispatcher=Application.Current?.Dispatcher;
  if(dispatcher is null||dispatcher.CheckAccess())action();else dispatcher.BeginInvoke(action);
 }

 // A new look file from a starting point (an existing look, or the shipped template), named so it does not overwrite anything.
 public static string Duplicate(string? from)
 {
  Directory.CreateDirectory(Folder);
  var source=from is not null&&File.Exists(PathOf(from))?File.ReadAllText(PathOf(from)):File.Exists(System.IO.Path.Combine(ShippedFolder,"template.glsl"))?File.ReadAllText(System.IO.Path.Combine(ShippedFolder,"template.glsl")):"vec3 final(vec2 uv){return scene(uv);}\n";
  var stem=from is null?"my shader":from+" copy";var name=stem;for(var i=2;File.Exists(PathOf(name));i++)name=$"{stem} {i}";
  File.WriteAllText(PathOf(name),source);return name;
 }
}
