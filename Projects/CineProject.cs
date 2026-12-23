using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// *.mvmcine (format mvm-cine-project-1): one camera project over one demo. The demo is identified by SHA-256 only; PathHint is a
// convenience that is never trusted without the hash. Composition stores typed look/lens settings while preserving unknown
// object members; Weather remains reserved. Unknown formats and invalid campaths are refused, never repaired.
sealed class CineDemoRef
{
 [JsonRequired] public string Sha256 {get;set;}="";
 [JsonRequired] public string PathHint {get;set;}="";
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public SourceTakeBinding? SourceTake {get;set;}
}
// Indexes into RenderSettings.Qualities/Sizes/Rates/Looks/Focuses. OutputFolder null = the default Renders folder.
sealed class CineRender
{
 [JsonRequired] public int Quality {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public int? SampleBudget {get;set;}
 [JsonRequired] public int Size {get;set;}=1;
 // A typed size instead of a listed one (both or neither).
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public int? CustomWidth {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public int? CustomHeight {get;set;}
 [JsonRequired] public int Rate {get;set;}
 [JsonRequired] public int Look {get;set;}
 [JsonRequired] public int Focus {get;set;}
 [JsonRequired] public string? OutputFolder {get;set;}
 public string? FrameRate {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public double? Speed {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public TimeCurvePoint[]? TimeCurve {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public FreezePoint[]? Freezes {get;set;}
 public bool Video {get;set;}=true;
 // Optional delivery settings (written only when not the default, so older projects save byte-identically): clip format id when not
 // H.264/8-bit PNG, still format id when not 8-bit PNG, "full" video levels, RGBA with transparent sky, camera data beside renders.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Format {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? StillFormat {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? VideoLevels {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? TransparentSky {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? CameraData {get;set;}
 // Render passes grid (layer group x pass); omitted while no pass is selected.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public RenderPassSettings? Passes {get;set;}
 // Multi-subframe motion blur / temporal resampling (omitted at defaults so older projects round-trip unchanged).
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public int? MotionBlurSamples {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public double? ShutterAngle {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? MotionBlurSplitSamples {get;set;}
}
sealed class CineCrosshair{[JsonRequired] public bool Enabled {get;set;}=true;}
// Player camera Smooth View (SmoothView.cs). Absent from projects that never touched it, so they keep their exact fields.
sealed class CineSmoothView
{
 [JsonRequired] public bool Enabled {get;set;}
 [JsonRequired] public double Tightness {get;set;}=SmoothViewSettings.Default.Tightness;
 [JsonRequired] public double Stabilization {get;set;}=SmoothViewSettings.Default.Stabilization;
 [JsonRequired] public double StrafeTilt {get;set;}
 [JsonRequired] public bool TrueAimCrosshair {get;set;}=true;
 internal SmoothViewSettings Settings=>new(Enabled,Tightness,Stabilization,StrafeTilt,TrueAimCrosshair);
 internal CineSmoothView Copy()=>(CineSmoothView)MemberwiseClone();
}
// Playback loop marks [StartMs, EndMs), separate from the render work area. Either mark may be
// missing while the other is set (the loop waits: "incomplete"). Written only when a mark exists, so projects without one keep their exact
// bytes; projects written before loops read as "no loop".
sealed record CineLoop
{
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public long? StartMs {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public long? EndMs {get;set;}
 [JsonRequired] public bool Enabled {get;set;}
 [JsonIgnore] public ReplayWorkArea? Range=>PlaybackLoop.Usable(StartMs,EndMs)?new(StartMs!.Value,EndMs!.Value):null;
 public CineLoop Copy()=>this with{};
 public void Validate(long maxTimeMs)
 {
  if(StartMs is null&&EndMs is null||StartMs is <0||StartMs>maxTimeMs||EndMs is <0||EndMs>maxTimeMs||StartMs is { } s&&EndMs is { } e&&e<=s)
   throw new InvalidDataException("The playback loop must lie inside the replay with its out point after its in point.");
 }
}
sealed class CineProject
{
 public const string FormatId="mvm-cine-project-1",TabShot="shot",TabPlayer="player";public const double DefaultFov=103;// the lens a new project starts with
 [JsonRequired] public string Format {get;set;}=FormatId;
 [JsonRequired] public string Name {get;set;}="";
 [JsonRequired] public DateTimeOffset CreatedUtc {get;set;}
 [JsonRequired] public DateTimeOffset ModifiedUtc {get;set;}
 [JsonRequired] public CineDemoRef Demo {get;set;}=new();
 [JsonRequired] public List<CameraShot> Shots {get;set;}=[];
 [JsonRequired] public string? ActiveShotId {get;set;}
 [JsonRequired] public long PlayheadMs {get;set;}
 [JsonRequired] public string ActiveTab {get;set;}=TabShot;
 [JsonRequired] public int SelectedPlayer {get;set;}=-1;   // MatchPlayer.Index; -1 = the recording player
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? SelectedActorId {get;set;}
 public double PlayerCameraFov {get;set;}=DefaultFov;            // optional for projects written before independent lens controls
 public double ShotCameraFov {get;set;}=DefaultFov;
 public ReplayWorkArea? WorkArea {get;set;}
 public ViewportDisplayMode ViewportMode {get;set;}=ViewportDisplayMode.Lit;
 public ReplayAudioTrack? Audio {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public bool? NativeAudioEnabled {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CineLoop? Loop {get;set;}
 [JsonRequired] public CineRender Render {get;set;}=new();
 [JsonRequired] public CineCrosshair Crosshair {get;set;}=new();
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CineSmoothView? SmoothView {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CinePlayerView? PlayerView {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CineLookShader? LookShader {get;set;}
 // Kill feed, caption and fades (CineTitles.cs); absent while nothing is set.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public CineTitles? Titles {get;set;}
 // Projects from the days of the song feature still open; what they stored about the song is dropped at the next save.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public JsonElement? Music {get=>null;set{}}
 // Player camera POV feel (PovFeel.cs): only the settings that differ from the native defaults, by channel name ("Bob.Walk.Amount": 0.8, ...),
 // so each is one animatable scalar. Absent from projects that never changed one, which keep their exact fields.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public SortedDictionary<string,double>? PovFeel {get;set;}
 public JsonElement? Composition {get;set;}                // typed composition plus preserved future members; object when present
 public JsonElement? Weather {get;set;}                    // reserved (weather pass); must be an object when present
 // Effect switches (Properties > Overlays > Effects); omitted while every switch is at its default, so older files round-trip unchanged.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EffectSwitches? Effects {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public AudioMix? AudioMix {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public List<CineSkinOverride>? SkinOverrides {get;set;}
 // Players hidden from the viewport and every render (PlayerVisibility.cs): MatchPlayer indexes, sorted. Omitted while everyone is
 // visible, so older projects open with everyone visible and round-trip unchanged.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public List<int>? HiddenPlayers {get;set;}
 // Scene keys (scene-keys pass): animated Scene/Look properties. Omitted from the file when nothing is animated, so older projects stay byte-identical.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public List<SceneKeyTrack>? SceneKeys {get;set;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public List<SceneObject>? SceneObjects {get;set;}
 [JsonRequired] public string Notes {get;set;}="";
 // Any offset is accepted and stored as UTC (the file only holds +00:00 times).
 public static CineProject CreateNew(string name,string demoSha256,string demoPath,DateTimeOffset? now=null)
 {var time=(now??DateTimeOffset.UtcNow).ToUniversalTime();return new(){Name=name,CreatedUtc=time,ModifiedUtc=time,Demo=new(){Sha256=demoSha256,PathHint=demoPath}};}
 public CineProject Copy()=>JsonSerializer.Deserialize<CineProject>(CineProjectStore.Serialize(this),CineProjectStore.Options)!;
}
sealed record RecentProject(string Path,string Name,string DemoPath,int Campaths,DateTimeOffset ModifiedUtc,DateTimeOffset OpenedUtc)
{
 [JsonIgnore] public string ThumbnailPath=>CineProjectStore.ThumbnailPath(Path);
 // A *.unsaved-recovery.<guid>.mvmcine copy the user opened; the Home card labels it so it never passes for the original.
 [JsonIgnore] public bool IsRecovery=>CineProjectStore.IsRecoveryFile(Path);
}

// Roots are injectable so checks use sandbox folders; Default is Documents\VALORANT Movie Maker\Projects plus
// %LOCALAPPDATA%\VALORANT Movie Maker\recent-projects.json.
sealed class CineProjectStore(string projectsFolder,string recentFile)
{
 public const string Extension=".mvmcine",RecentFormat="mvm-recent-projects-1";
 public const int MaxBytes=16*1024*1024,MaxRecent=12,MaxShots=1000,MaxKeys=1000,MaxNotes=16_384,ThumbWidth=480,ThumbHeight=270;
 public const long MaxTimeMs=86_400_000;
 public string ProjectsFolder {get;}=Path.GetFullPath(projectsFolder);
 public string RecentFile {get;}=Path.GetFullPath(recentFile);
 public static string DefaultProjectsFolder=>Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Projects");
 public static string DefaultRecentFile=>Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","recent-projects.json");
 public static CineProjectStore Default=>new(DefaultProjectsFolder,DefaultRecentFile){Versions=ProjectVersions.ForApplication()};
 internal ProjectVersions? Versions {get;init;}
 internal static readonly JsonSerializerOptions Options=new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,AllowDuplicateProperties=false};
 public static string ThumbnailPath(string projectPath)=>projectPath+".png";
 static readonly System.Text.RegularExpressions.Regex recoveryName=new(@"\.unsaved-recovery\.[0-9a-f]{32}\.mvmcine$",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
 public static bool IsRecoveryFile(string path)=>recoveryName.IsMatch(path);
 public static string ProjectPath(string folder,string name)=>Path.Combine(folder,name+Extension);
 public static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
 static readonly ConcurrentDictionary<(string,long,DateTime),string> fileHashes=new();
 // SHA-256 of a demo or project file, cached by (path,length,last write) for the loader's demo matching.
 public static string HashFile(string path)
 {var info=new FileInfo(path);var key=(info.FullName.ToLowerInvariant(),info.Length,info.LastWriteTimeUtc);return fileHashes.GetOrAdd(key,_=>ProjectSession.Hash(info.FullName));}
 public static byte[] Serialize(CineProject project)=>JsonSerializer.SerializeToUtf8Bytes(project,Options);
 static bool IsSha(string? value)=>value is {Length:64}&&value.All(c=>c is >='0' and <='9' or >='a' and <='f');
 static bool In(int value,int count)=>value>=0&&value<count;
 static readonly string[] Reserved=["CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"];
 // File-name rules for a new project's name; null = acceptable.
 public static string? NameProblem(string? name)
 {
  if(string.IsNullOrWhiteSpace(name))return "Enter a project name.";
  if(name.Length>80)return "Use 80 characters or fewer.";
  if(name!=name.Trim())return "Remove the spaces at the start or end.";
  if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.Any(char.IsControl))return "Names cannot contain \\ / : * ? \" < > |.";
  if(name.EndsWith('.'))return "Names cannot end with a dot.";
  if(Reserved.Contains(name.Split('.')[0].Trim(),StringComparer.OrdinalIgnoreCase))return "That name is reserved by Windows.";
  return null;
 }
 public static string? FolderProblem(string? folder)
 {
  if(string.IsNullOrWhiteSpace(folder))return "Choose a folder.";
  if(folder.Length>200||folder.IndexOfAny(Path.GetInvalidPathChars())>=0||folder.Any(char.IsControl)||folder.IndexOfAny(['*','?','"','<','>','|'])>=0)return "Choose a valid local folder.";
  try{if(!Path.IsPathFullyQualified(folder))return "Use a full folder path, for example C:\\Users\\you\\Documents.";Path.GetFullPath(folder);}catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return "Choose a valid local folder.";}
  return null;
 }
 public string SuggestName(string? folder=null)
 {
  folder??=ProjectsFolder;const string stem="Untitled film";
  for(var i=1;i<1000;i++){var name=i==1?stem:$"{stem} {i}";if(!File.Exists(ProjectPath(folder,name)))return name;}
  return stem+" "+Guid.NewGuid().ToString("N")[..6];
 }
 public static void Validate(CineProject project,long maxTimeMs=MaxTimeMs)
 {
  if(project is null)throw new InvalidDataException("The project is empty.");
  if(project.Format!=CineProject.FormatId)throw new InvalidDataException($"Unknown project format \"{project.Format}\"; this build reads {CineProject.FormatId}.");
  if(string.IsNullOrWhiteSpace(project.Name)||project.Name.Length>128||project.Name.Any(char.IsControl))throw new InvalidDataException("The project name must be 1-128 characters.");
  static bool Time(DateTimeOffset t)=>t.Offset==TimeSpan.Zero&&t.Year is >=2000 and <=2200;
  if(!Time(project.CreatedUtc)||!Time(project.ModifiedUtc))throw new InvalidDataException("Project times must be UTC, between 2000 and 2200.");
  project.Demo?.SourceTake?.Validate();
  if(project.Demo is null||!IsSha(project.Demo.Sha256)||project.Demo.PathHint is null||project.Demo.PathHint.Length>1024||project.Demo.PathHint.Any(char.IsControl))
   throw new InvalidDataException("The project's demo reference is invalid (SHA-256 must be 64 lowercase hex characters).");
  if(project.Shots is null||project.Shots.Count>MaxShots)throw new InvalidDataException($"A project holds at most {MaxShots} campaths.");
  // Each campath follows the shots contract (CameraMath.ValidateDraft: 0-1000 keys, key ids unique per campath, Spline never
  // cuts, first keys never cut); the project adds unique campath ids, the demo binding and control-free names.
  var ids=new HashSet<string>(StringComparer.Ordinal);
  for(var index=0;index<project.Shots.Count;index++)
  {
   var shot=project.Shots[index];
   if(shot is null||!Guid.TryParse(shot.Id,out _)||!ids.Add(shot.Id))throw new InvalidDataException("Each campath needs a unique GUID id.");
   if(string.IsNullOrWhiteSpace(shot.Name)||shot.Name.Length>128||shot.Name.Any(char.IsControl))throw new InvalidDataException($"Campath {index+1}: names must be 1-128 characters without control characters.");
   if(shot.DemoId!=project.Demo.Sha256)throw new InvalidDataException($"Campath \"{shot.Name}\" belongs to a different demo.");
   try{CameraMath.ValidateDraft(shot,maxTimeMs);}catch(InvalidDataException error){throw new InvalidDataException($"Campath \"{shot.Name}\": {error.Message}",error);}
  }
  if(project.ActiveShotId is not null&&!ids.Contains(project.ActiveShotId))throw new InvalidDataException("The active campath is not in this project.");
  if(project.PlayheadMs<0||project.PlayheadMs>maxTimeMs)throw new InvalidDataException("The playhead is outside the match.");
  if(project.ActiveTab is not (CineProject.TabShot or CineProject.TabPlayer))throw new InvalidDataException("The active tab must be \"shot\" or \"player\".");
  if(project.SelectedPlayer is < -1 or > 63)throw new InvalidDataException("The selected player is out of range.");
  if(!double.IsFinite(project.PlayerCameraFov)||project.PlayerCameraFov is <10 or >150||!double.IsFinite(project.ShotCameraFov)||project.ShotCameraFov is <10 or >150)throw new InvalidDataException("Camera fields of view must be between 10 and 150 degrees.");
  project.PlayerView?.Validate();project.LookShader?.Validate();project.Titles?.Validate();
  var r=project.Render;
  if(r is null||!In(r.Quality,RenderSettings.Qualities.Length)||!In(r.Size,RenderSettings.Sizes.Length)||!In(r.Rate,RenderSettings.Rates.Length)||!In(r.Look,RenderSettings.Looks.Length)||!In(r.Focus,RenderSettings.Focuses.Length))
   throw new InvalidDataException("Render settings are out of range.");
  if(r.CustomWidth is null!=r.CustomHeight is null||r is {CustomWidth:{ } customWidth,CustomHeight:{ } customHeight}&&OutputFraming.Problem(customWidth,customHeight) is not null)throw new InvalidDataException("The custom render size is out of range.");
  if(r.SampleBudget is <1 or >RenderSettings.MaximumSampleBudget)throw new InvalidDataException("Render samples must be 1–65536.");
  if(r.OutputFolder is { } output&&(output.Length>1024||output.Any(char.IsControl)||!Path.IsPathFullyQualified(output)))throw new InvalidDataException("The render output folder must be a full local path.");
  if(r.FrameRate is not null&&!VideoFrameRate.TryParse(r.FrameRate,out _))throw new InvalidDataException("The project frame rate must be 1–1000 fps.");
  if(r.Speed is { } speed&&!ReplaySpeed.Valid(speed))throw new InvalidDataException("The project render speed must be 0.01x to 4x.");
  if(r.MotionBlurSamples is { } mb&&mb is <MotionBlurSettings.MinSamples or >MotionBlurSettings.MaxSamples)throw new InvalidDataException($"Motion blur subframes must be {MotionBlurSettings.MinSamples}–{MotionBlurSettings.MaxSamples}.");
  if(r.ShutterAngle is { } sa&&(!double.IsFinite(sa)||sa is <MotionBlurSettings.MinShutterDeg or >MotionBlurSettings.MaxShutterDeg))throw new InvalidDataException($"Shutter angle must be {MotionBlurSettings.MinShutterDeg}–{MotionBlurSettings.MaxShutterDeg} degrees.");
  if(ExportFormats.Parse(r.Format) is { } clip&&ExportFormats.Of(clip).Movie!=r.Video)throw new InvalidDataException("The project's clip format and movie setting disagree.");
  if(ExportFormats.Parse(r.StillFormat) is { } still&&!ExportFormats.Stills.Contains(still))throw new InvalidDataException("The project's still format must be an image format.");
  _=ExportFormats.ParseRange(r.VideoLevels);
  project.WorkArea?.Validate(0,maxTimeMs);project.Loop?.Validate(maxTimeMs);ViewportDisplayModes.Validate(project.ViewportMode);ReplayAudioTrack.Validate(project.Audio);
  if(project.Crosshair is null)throw new InvalidDataException("Crosshair settings are missing.");
  if(project.SmoothView is { } smooth)SmoothViewSettings.Validate(smooth.Tightness,smooth.Stabilization,smooth.StrafeTilt);
  PovFeelSettings.Validate(project.PovFeel);
  CinematicSkins.Validate(project.SkinOverrides);PlayerVisibility.Validate(project.HiddenPlayers);
  if(project.Composition is {ValueKind:not JsonValueKind.Object}||project.Weather is {ValueKind:not JsonValueKind.Object})throw new InvalidDataException("Reserved Composition/Weather data must be JSON objects.");
  _=CompositionState.Read(project.Composition);project.Effects?.Validate();project.AudioMix?.Validate();project.Render.Passes?.Validate();ValorantMvm.TimeCurve.Validate(project.Render.TimeCurve);FrozenMoment.Validate(project.Render.Freezes);SceneObjects.Validate(project.SceneObjects);SceneKeyTracks.Validate(project.SceneKeys,maxTimeMs);
  if(project.SceneKeys?.Any(t=>ObjectKeyCatalog.Target(t.Property) is { } id&&project.SceneObjects?.Any(o=>o.Id==id)!=true)==true)throw new InvalidDataException("A scene key targets an object that is missing from the project.");
  if(project.Notes is null||project.Notes.Length>MaxNotes)throw new InvalidDataException($"Notes are limited to {MaxNotes} characters.");
 }
 public static CineProject Parse(byte[] bytes,long maxTimeMs=MaxTimeMs)
 {
  if(bytes.Length>MaxBytes)throw new InvalidDataException("The project file is larger than 16 MB.");
  string text;try{text=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');}catch(DecoderFallbackException error){throw new InvalidDataException("The project file is not UTF-8 text.",error);}
  CineProject? project;
  try
  {
   using(var envelope=JsonDocument.Parse(text))
   {
    var root=envelope.RootElement;
    if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("Format",out var format)||format.ValueKind!=JsonValueKind.String)throw new InvalidDataException("This is not a Valorant Director project (no Format).");
    if(format.GetString()!=CineProject.FormatId)throw new InvalidDataException($"Unknown project format \"{format.GetString()}\"; this build reads {CineProject.FormatId}.");
   }
   project=JsonSerializer.Deserialize<CineProject>(text,Options);
  }
  catch(JsonException error){throw new InvalidDataException(Plain(error),error);}
  Validate(project!,maxTimeMs);return project!;
 }
 // System.Text.Json messages name .NET types; the user sees one plain sentence (field names as written in the file), and the
 // raw message stays on the inner exception for "Copy details".
 internal static string Plain(JsonException error)
 {
  var raw=error.Message;var at=error.Path is { Length:>1 } p?p.TrimStart('$').TrimStart('.'):null;
  // The parser lists a few missing fields ("including"); six are shown, with an ellipsis when it gave more or exactly six.
  string Names(){var list=System.Text.RegularExpressions.Regex.Matches(raw[(raw.IndexOf(':')+1)..],@"'([^']{1,64})'").Select(m=>m.Groups[1].Value).Distinct().ToList();return string.Join(", ",list.Take(6))+(list.Count>=6?", …":"");}
  string Where()=>at is null?"":" (at "+at+")";
  if(raw.Contains("missing required properties",StringComparison.Ordinal)){var names=Names();return "The project file is damaged or incomplete"+(names.Length>0?" (missing: "+names+(at is null?"":" in "+at)+")":Where())+".";}
  // For a named field the path ends with that field; only its parent ("in Render") is worth saying.
  string In(string field)=>at is null||at==field?"":" in "+(at.EndsWith("."+field,StringComparison.Ordinal)?at[..^(field.Length+1)]:at);
  var unknown=System.Text.RegularExpressions.Regex.Match(raw,@"^The JSON property '([^']{1,64})' could not be mapped");
  if(unknown.Success)return $"The project file has a field this build does not know (\"{unknown.Groups[1].Value}\"{In(unknown.Groups[1].Value)}). It may come from a newer build.";
  var duplicate=System.Text.RegularExpressions.Regex.Match(raw,@"^Duplicate property '([^']{1,64})'");
  if(duplicate.Success)return $"The project file lists the field \"{duplicate.Groups[1].Value}\" twice{In(duplicate.Groups[1].Value)}.";
  if(raw.StartsWith("The JSON value could not be converted",StringComparison.Ordinal))return "The project file has a value of the wrong kind"+Where()+".";
  return "The project file is damaged or not valid JSON"+(error.LineNumber is { } line?$" (line {line+1})":"")+".";
 }
 static byte[] ReadCapped(string path,int cap,FileShare share=FileShare.Read)
 {
  using var input=new FileStream(path,FileMode.Open,FileAccess.Read,share);
  if(input.Length>cap)throw new InvalidDataException(cap==MaxBytes?"The project file is larger than 16 MB.":"File is too large.");
  var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);return bytes;
 }
 internal static string ProjectFile(string path)
 {
  if(string.IsNullOrWhiteSpace(path)||path.Any(char.IsControl))throw new InvalidDataException("Choose a .mvmcine project file.");
  path=Path.GetFullPath(path);
  if(!path.EndsWith(Extension,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a .mvmcine project file.");
  if(LinkPaths.IsLink(path))throw new InvalidDataException("Linked project files are not supported.");
  return path;
 }
 // Reads and validates without touching the recent list (the loader's preview).
 public static CineProject Read(string path,long maxTimeMs=MaxTimeMs)=>Parse(ReadCapped(ProjectFile(path),MaxBytes),maxTimeMs);
 public CineProjectSession Open(string path,long maxTimeMs=MaxTimeMs)
 {
  path=ProjectFile(path);var bytes=ReadCapped(path,MaxBytes);var project=Parse(bytes,maxTimeMs);
  var session=new CineProjectSession(this,path,project,Hash(bytes)){MaxTimeMs=maxTimeMs};TryTouch(path,project);return session;
 }
 // A new, not yet written project; Save() creates the file with a non-overwriting move.
 public CineProjectSession Create(string folder,string name,string demoSha256,string demoPath,long maxTimeMs=MaxTimeMs)
 {
  if(NameProblem(name) is { } nameProblem)throw new InvalidDataException(nameProblem);
  if(FolderProblem(folder) is { } folderProblem)throw new InvalidDataException(folderProblem);
  var path=ProjectFile(ProjectPath(Path.GetFullPath(folder),name));
  if(File.Exists(path)||Directory.Exists(path))throw new IOException($"A project named \"{name}\" already exists in this folder. Open it or choose another name.");
  var project=CineProject.CreateNew(name,demoSha256,demoPath);Validate(project,maxTimeMs);return new(this,path,project,null){MaxTimeMs=maxTimeMs};
 }
 // Recent list: newest first, at most 12, files that no longer exist are pruned (and the pruned list is written back).
 List<RecentProject> ReadRecent(out bool readable)
 {
  readable=true;if(!File.Exists(RecentFile))return [];
  try
  {
   // Recent()'s first read is outside the lock: sharing delete lets a concurrent Touch replace the file atomically meanwhile (the reader
   // keeps the bytes it opened) instead of failing that replace with access denied.
   using var document=JsonDocument.Parse(ReadCapped(RecentFile,1024*1024,FileShare.ReadWrite|FileShare.Delete));var root=document.RootElement;
   if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("Format",out var format)||format.GetString()!=RecentFormat||!root.TryGetProperty("Projects",out var items)||items.ValueKind!=JsonValueKind.Array){readable=false;return [];}
   var list=new List<RecentProject>();
   foreach(var item in items.EnumerateArray())
   {
    try{var entry=item.Deserialize<RecentProject>(Options);if(entry is {Path.Length:>0 and <=1024,Name.Length:>0 and <=128}&&entry.DemoPath is not null&&Path.IsPathFullyQualified(entry.Path)&&entry.Path.EndsWith(Extension,StringComparison.OrdinalIgnoreCase))list.Add(entry);}
    catch(JsonException){}
   }
   return list;
  }
  catch(Exception error)when(error is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or DecoderFallbackException){readable=false;return [];}
 }
 void WriteRecent(IReadOnlyList<RecentProject> list)
 {
  Directory.CreateDirectory(Path.GetDirectoryName(RecentFile)!);var temporary=RecentFile+"."+Guid.NewGuid().ToString("N")+".tmp";
  // A virus scanner or a reader outside the lock can hold either file for a moment; the atomic replace is retried briefly (about 1 s at most).
  try{using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(output,new{Format=RecentFormat,Projects=list},Options);output.Flush(true);}for(var attempt=0;;attempt++){try{File.Move(temporary,RecentFile,true);break;}catch(Exception error)when(attempt<20&&error is IOException or UnauthorizedAccessException){Thread.Sleep(5+attempt*5);}}}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
 static List<RecentProject> Distinct(IEnumerable<RecentProject> list)=>list.GroupBy(r=>r.Path,StringComparer.OrdinalIgnoreCase).Select(g=>g.OrderByDescending(r=>r.OpenedUtc).First()).OrderByDescending(r=>r.OpenedUtc).ToList();
 // Present = show it; Missing = its local drive is there but the file is gone (pruned for good); Unavailable = the drive is not
 // there (unplugged) or a network path did not answer in time: hidden now, kept in the list for when it comes back.
 internal enum Reach{Present,Missing,Unavailable}
 public const int NetworkProbeMs=1500;
 // Classified from the path alone (UNC, or a drive letter mapped to the network); never touches the network itself.
 public static bool IsNetworkPath(string path)
 {
  var root=Path.GetPathRoot(path)??"";if(root.StartsWith(@"\\",StringComparison.Ordinal))return true;
  try{return root.Length>0&&new DriveInfo(root).DriveType==DriveType.Network;}catch(Exception error)when(error is ArgumentException or IOException or UnauthorizedAccessException){return false;}
 }
 internal static Reach LocalReach(string path)
 {
  if(IsNetworkPath(path))return Reach.Unavailable;var root=Path.GetPathRoot(path);
  return string.IsNullOrEmpty(root)||!Directory.Exists(root)?Reach.Unavailable:File.Exists(path)?Reach.Present:Reach.Missing;
 }
 // Network entries are probed in parallel, all within one NetworkProbeMs budget, so an offline share costs at most that once.
 internal static Reach[] Probe(IReadOnlyList<RecentProject> list)
 {
  var clock=System.Diagnostics.Stopwatch.StartNew();var probes=list.Select(r=>IsNetworkPath(r.Path)?Task.Run(()=>File.Exists(r.Path)):null).ToArray();var result=new Reach[list.Count];
  for(var i=0;i<list.Count;i++)
   result[i]=probes[i] is { } probe?(probe.Wait(Math.Max(0,NetworkProbeMs-(int)clock.ElapsedMilliseconds))&&probe.Result?Reach.Present:Reach.Unavailable):LocalReach(list[i].Path);
  return result;
 }
 // Newest first, at most 12 shown. Missing local files are pruned and the list written back; unavailable ones are only hidden.
 // Call it off the UI thread: it touches every listed path.
 // The probe runs outside the lock (it may wait on a network share); the prune is then applied under the lock to a fresh read,
 // removing only entries that were missing and still are, so a Touch from another thread in between is never lost.
 public IReadOnlyList<RecentProject> Recent()
 {
  var raw=ReadRecent(out var readable);var list=Distinct(raw);var reach=Probe(list);
  var kept=list.Select((r,i)=>(Entry:r,State:reach[i])).Where(x=>x.State!=Reach.Missing).Take(MaxRecent).ToList();
  if(readable&&kept.Count!=raw.Count)
  {
   BeforePruneWrite?.Invoke();var gone=list.Where((_,i)=>reach[i]==Reach.Missing).Select(r=>r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
   try{lock(RecentGate){var fresh=ReadRecent(out var ok);if(ok){var next=Distinct(fresh).Where(r=>!(gone.Contains(r.Path)&&LocalReach(r.Path)==Reach.Missing)).Take(MaxRecent).ToList();if(next.Count!=fresh.Count)WriteRecent(next);}}}
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
  }
  return kept.Where(x=>x.State==Reach.Present).Select(x=>x.Entry).ToList();
 }
 // One in-process lock per recent-list file serialises every read-modify-write (Recent's prune, Touch, Forget), whichever
 // store instance and thread they come from. Another app instance writing at the same moment can still win (last writer).
 static readonly ConcurrentDictionary<string,object> recentGates=new(StringComparer.OrdinalIgnoreCase);
 object RecentGate=>recentGates.GetOrAdd(RecentFile,_=>new object());
 // Checks only: runs between Recent's probe and its locked write-back, to interleave a Touch deterministically.
 internal Action? BeforePruneWrite {get;set;}
 // Prunes only local files that are certainly gone; network and unplugged entries are kept untouched (no probing on save).
 public void Touch(string path,CineProject project,DateTimeOffset? openedUtc=null)
 {
  path=Path.GetFullPath(path);var entry=new RecentProject(path,project.Name,project.Demo.PathHint,project.Shots.Count,project.ModifiedUtc,(openedUtc??DateTimeOffset.UtcNow).ToUniversalTime());
  lock(RecentGate)WriteRecent(Distinct(ReadRecent(out _).Where(r=>!string.Equals(r.Path,path,StringComparison.OrdinalIgnoreCase)&&LocalReach(r.Path)!=Reach.Missing).Prepend(entry)).Take(MaxRecent).ToList());
 }
 internal void TryTouch(string path,CineProject project){try{Touch(path,project);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 public void Forget(string path)
 {var full=Path.GetFullPath(path);lock(RecentGate){var list=ReadRecent(out var readable);if(readable)WriteRecent(list.Where(r=>!string.Equals(r.Path,full,StringComparison.OrdinalIgnoreCase)).ToList());}}
 // Area-average downscale of a top-down BGRA frame, centre-cropped to 16:9; alpha forced opaque.
 public static byte[] Thumbnail(byte[] bgra,int width,int height,int outWidth=ThumbWidth,int outHeight=ThumbHeight)
 {
  if(width<1||height<1||(long)width*height>64_000_000||bgra.Length<(long)width*height*4)throw new InvalidDataException("Thumbnail source frame is invalid.");
  var aspect=(double)outWidth/outHeight;int cw=width,ch=height;if((double)width/height>aspect)cw=Math.Max(1,(int)Math.Round(height*aspect));else ch=Math.Max(1,(int)Math.Round(width/aspect));
  int ox=(width-cw)/2,oy=(height-ch)/2;var output=new byte[outWidth*outHeight*4];
  for(var y=0;y<outHeight;y++)
  {
   int y0=oy+(int)((long)y*ch/outHeight),y1=Math.Max(y0+1,oy+(int)((long)(y+1)*ch/outHeight));
   for(var x=0;x<outWidth;x++)
   {
    int x0=ox+(int)((long)x*cw/outWidth),x1=Math.Max(x0+1,ox+(int)((long)(x+1)*cw/outWidth));long b=0,g=0,r=0,n=0;
    for(var sy=y0;sy<y1;sy++)for(var sx=x0;sx<x1;sx++){var i=(sy*width+sx)*4;b+=bgra[i];g+=bgra[i+1];r+=bgra[i+2];n++;}
    var o=(y*outWidth+x)*4;output[o]=(byte)((b+n/2)/n);output[o+1]=(byte)((g+n/2)/n);output[o+2]=(byte)((r+n/2)/n);output[o+3]=255;
   }
  }
  return output;
 }
}

// One open project. Save = validate, size cap, exclusive .lock, expected-hash re-check, temp file, (non-)overwriting move.
// An IOException or UnauthorizedAccessException while saving writes <name>.unsaved-recovery.<guid>.mvmcine (project folder,
// else the default folder) and is rethrown as an IOException that names it. External edits are never overwritten. Retries that fail again (a stale conflict keeps
// failing until the project is reopened; a held lock) refresh that same recovery copy rather than adding one per attempt,
// and recovery copies are kept out of the recent list: the error message is where the user finds them.
sealed class CineProjectSession
{
 readonly CineProjectStore store;
 string? expectedHash,recoveryPath,recoveryHash;
 public string? RecoveryPath=>recoveryPath;
 internal CineProjectSession(CineProjectStore owner,string path,CineProject project,string? hash){store=owner;PathName=path;Project=project;expectedHash=hash;}
 public string PathName {get;}
 public CineProject Project {get;}
 public string? SavedHash=>expectedHash;
 public bool IsNew=>expectedHash is null;
 public long MaxTimeMs {get;init;}=CineProjectStore.MaxTimeMs;
 public string ThumbnailPath=>CineProjectStore.ThumbnailPath(PathName);
 public string Save(DateTimeOffset? now=null)
 {
  var previous=Project.ModifiedUtc;byte[] bytes;
  try
  {
   Project.ModifiedUtc=(now??DateTimeOffset.UtcNow).ToUniversalTime();CineProjectStore.Validate(Project,MaxTimeMs);bytes=CineProjectStore.Serialize(Project);
   if(bytes.Length>CineProjectStore.MaxBytes)throw new InvalidDataException("The project would exceed the 16 MB limit, so the saved file was kept. Remove unused campaths or keys and save again.");
  }
  catch{Project.ModifiedUtc=previous;throw;}
  // Access denied (read-only file, folder or drive; Controlled folder access on Documents) is a save failure like any other:
  // it is reported as an IOException naming the recovery copy, so a caller catching IOException handles every case.
  try{SaveCore(bytes);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException)
  {
   var recovery=PreserveRecovery(bytes);
   var reason=error is UnauthorizedAccessException?"Windows denied write access to "+PathName+" (a read-only file, folder or drive, or Controlled folder access); the file on disk was not changed.":error.Message;
   throw new IOException(reason+(recovery is null?" Unsaved changes remain in this window; keep it open while you restore the folder or write access.":" Unsaved work was preserved in a recovery project: "+recovery+". Open that file to continue."),error);
  }
  recoveryPath=recoveryHash=null;store.TryTouch(PathName,Project);return PathName;
 }
 void VerifyExpected()
 {
  if(File.Exists(PathName))
  {
   if(expectedHash is null)throw new IOException("A file already exists at "+PathName+"; it was not overwritten.");
   if(ProjectSession.Hash(PathName)!=expectedHash)throw new IOException("The project changed on disk since it was opened. Reopen it to keep those changes; the file on disk was not overwritten.");
  }
  else if(expectedHash is not null)throw new IOException("The project file was moved or removed; saving does not recreate it silently.");
 }
 void SaveCore(byte[] bytes)
 {
  var folder=Path.GetDirectoryName(PathName)!;
  if(expectedHash is not null&&!Directory.Exists(folder))throw new DirectoryNotFoundException("The project folder was moved or removed; it is not recreated silently.");
  Directory.CreateDirectory(folder);
  foreach(var file in new[]{PathName,PathName+".lock"})if(LinkPaths.IsLink(file))throw new InvalidDataException("Linked project files are not supported.");
  using var writerLock=new FileStream(PathName+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
  VerifyExpected();
  var temporary=Path.Combine(folder,"."+Path.GetFileName(PathName)+"."+Guid.NewGuid().ToString("N")+".tmp");
  try
  {
   using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);output.Flush(true);}
   VerifyExpected();if(expectedHash is not null)store.Versions?.Keep(PathName);File.Move(temporary,PathName,expectedHash is not null);expectedHash=CineProjectStore.Hash(bytes);
  }
  finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }
 static void WriteNew(string path,byte[] bytes){using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);output.Write(bytes);output.Flush(true);}
 string? PreserveRecovery(byte[] bytes)
 {
  // Same session, failing again: refresh its recovery copy, unless someone changed or removed it (then a new one is written).
  if(recoveryPath is { } again&&recoveryHash is { } written)
  {
   var temporary=again+"."+Guid.NewGuid().ToString("N")+".tmp";
   try{if(File.Exists(again)&&ProjectSession.Hash(again)==written){WriteNew(temporary,bytes);File.Move(temporary,again,true);recoveryHash=CineProjectStore.Hash(bytes);return again;}}
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
   finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
  }
  var destination=WriteRecoveryCopy(PathName,Project.Name,store.ProjectsFolder,bytes);if(destination is not null){recoveryPath=destination;recoveryHash=CineProjectStore.Hash(bytes);}
  return destination;
 }
 // <name>.unsaved-recovery.<guid>.mvmcine beside the project (its folder must exist), else in the Projects folder (created when missing).
 // Never overwrites; null when neither folder can be written. Also used by the crash handler (CrashReporter), where projectPath is null
 // for a project that was never saved and name is its display name.
 internal static string? WriteRecoveryCopy(string? projectPath,string name,string projectsFolder,byte[] bytes)
 {
  name=projectPath is null?string.Concat(name.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim():Path.GetFileNameWithoutExtension(projectPath);if(name.Length==0)name="Untitled";if(name.Length>80)name=name[..80];
  foreach(var folder in (projectPath is null?[projectsFolder]:new[]{Path.GetDirectoryName(projectPath)!,projectsFolder}).Distinct(StringComparer.OrdinalIgnoreCase))
  {
   string? temporary=null;
   try
   {
    if(!Directory.Exists(folder)){if(!string.Equals(folder,projectsFolder,StringComparison.OrdinalIgnoreCase))continue;Directory.CreateDirectory(folder);}
    var destination=Path.Combine(folder,name+".unsaved-recovery."+Guid.NewGuid().ToString("N")+CineProjectStore.Extension);temporary=destination+".tmp";
    WriteNew(temporary,bytes);File.Move(temporary,destination);temporary=null;return destination;
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
   finally{if(temporary is not null)try{File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
  }
  return null;
 }
 // Opening an existing project fills a missing card without changing its document or a previously chosen image.
 public async Task EnsureThumbnailAsync(Func<bool> stillVisible,Func<Task<(byte[] Pixels,int Width,int Height)>> capture)
 {
  try
  {
   if(await Task.Run(()=>File.Exists(ThumbnailPath))||!stillVisible())return;
   var frame=await capture();
   if(!stillVisible())return;
   await Task.Run(()=>SaveThumbnail(frame.Pixels,frame.Width,frame.Height,replaceExisting:false));
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidOperationException or
   TimeoutException or OperationCanceledException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
  {
   System.Diagnostics.Trace.WriteLine($"Project thumbnail unavailable for {PathName}: {error.Message}");
  }
 }
 public string SaveThumbnail(byte[] bgraTopDown,int width,int height)=>SaveThumbnail(bgraTopDown,width,height,replaceExisting:true);
 string SaveThumbnail(byte[] bgraTopDown,int width,int height,bool replaceExisting)
 {
  var pixels=CineProjectStore.Thumbnail(bgraTopDown,width,height);
  var bitmap=BitmapSource.Create(CineProjectStore.ThumbWidth,CineProjectStore.ThumbHeight,96,96,PixelFormats.Bgra32,null,pixels,CineProjectStore.ThumbWidth*4);bitmap.Freeze();
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));var path=ThumbnailPath;var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";
  try
  {
   Directory.CreateDirectory(Path.GetDirectoryName(path)!);
   using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){encoder.Save(output);output.Flush(true);}
   try{File.Move(temporary,path,replaceExisting);}
   catch(IOException)when(!replaceExisting&&File.Exists(path)){} // A save or another window supplied the image first.
  }
  catch(UnauthorizedAccessException error){throw new IOException("Windows denied write access for the project thumbnail "+path+"; the project itself is unaffected.",error);}
  finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
  return path;
 }
 public string SaveThumbnail(BitmapSource frame)
 {
  var bgra=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);var pixels=new byte[bgra.PixelWidth*bgra.PixelHeight*4];bgra.CopyPixels(pixels,bgra.PixelWidth*4,0);
  return SaveThumbnail(pixels,bgra.PixelWidth,bgra.PixelHeight);
 }
}
