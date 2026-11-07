using System.Text.Json.Serialization;
namespace ValorantMvm;

// Screen props (Scene objects > Add > Screen): a scene object of kind "screen" that plays the user's own video or image. The model is a
// procedural CRT TV, a flat screen or a floating panel built in code (ScreenModels.cs), or the user's own .glb with one material or part
// chosen as the screen. Media and models are copied next to the project ("screen-media/<sha256>.<ext>", "screen-models/<sha256>.glb") and
// hash-checked when used; a missing or changed file shows a placeholder card. Media time is a pure function of replay time
// (start, speed, loop), so a render is deterministic. Saved inside SceneObject.Screen, written only for screens: projects without
// screens keep their exact bytes.
sealed record ScreenSettings
{
 public const string Crt="crt",Flat="flat",Panel="panel",Custom="custom",FillMode="fill",FitMode="fit",StretchMode="stretch";
 public static readonly string[] Models=[Crt,Flat,Panel,Custom],Fits=[FillMode,FitMode,StretchMode];
 public static readonly string[] VideoExtensions=[".mp4",".mov",".webm",".mkv",".m4v"],ImageExtensions=[".png",".jpg",".jpeg"];
 public string Model {get;init;}=Crt;
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ModelFile {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ModelSha256 {get;init;}
 // "material:<name>" or "part:<index>" of the user's model; null on the built-in models.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ScreenPart {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Media {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? MediaSha256 {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? MediaName {get;init;}
 // The replay time (ms) at which media time zero shows.
 public long StartMs {get;init;}
 public bool Loop {get;init;}=true;public double Speed {get;init;}=1;public string Fit {get;init;}=ScreenSettings.FitMode;
 public bool On {get;init;}=true;public double Brightness {get;init;}=1.5;
 public double Scanlines {get;init;}public double Curvature {get;init;}public double Flicker {get;init;}public double Glow {get;init;}
 // How strongly the screen lights the scene: an area light over the glass in the picture's average colour (raster and traced).
 public double Light {get;init;}=1;
 public bool Audio {get;init;}public double Volume {get;init;}=1;
 [JsonIgnore] public bool IsImage=>Media is { } m&&ImageExtensions.Contains(Path.GetExtension(m).ToLowerInvariant());
 public static ScreenSettings For(string model)=>model switch
 {
  Crt=>new(){Model=Crt,Scanlines=.45,Curvature=.35,Flicker=.15,Glow=.35},
  Flat=>new(){Model=Flat,Glow=.1},
  Panel=>new(){Model=Panel,Glow=.1},
  _=>new(){Model=Custom,Glow=.1}
 };
 internal static bool Sha(string? s)=>s is {Length:64}&&s.All(c=>c is >='0' and <='9' or >='a' and <='f');
 // "<folder>/<sha256><ext>": confined to the project's media folders, never rooted or escaping.
 internal static bool RelativeFile(string? file,string folder,string? sha,string[] extensions)
  =>file is {Length:<200}&&sha is not null&&file==folder+"/"+sha+Path.GetExtension(file).ToLowerInvariant()&&extensions.Contains(Path.GetExtension(file).ToLowerInvariant());
 public void Validate()
 {
  if(!Models.Contains(Model))throw new InvalidDataException("Unknown screen model.");
  if(Model==Custom){if(!Sha(ModelSha256)||!RelativeFile(ModelFile,ScreenMedia.ModelFolder,ModelSha256,[".glb"]))throw new InvalidDataException("The screen's own model must be a copied .glb in screen-models.");if(ScreenPart is not { } part||!ScreenModels.PartId(part))throw new InvalidDataException("Choose which part of the model is the screen.");}
  else if(ModelFile is not null||ModelSha256 is not null||ScreenPart is not null)throw new InvalidDataException("Built-in screens have no model file.");
  if(Media is not null||MediaSha256 is not null)
  {
   if(!Sha(MediaSha256)||!RelativeFile(Media,ScreenMedia.MediaFolder,MediaSha256,[..VideoExtensions,..ImageExtensions]))throw new InvalidDataException("Screen media must be a copied video or image in screen-media.");
   if(MediaName is not {Length:>0 and <=200}||MediaName.Any(char.IsControl))throw new InvalidDataException("Screen media needs its file name.");
  }
  else if(MediaName is not null)throw new InvalidDataException("Screen media name without media.");
  if(StartMs is < -86_400_000 or >86_400_000)throw new InvalidDataException("The screen's media start must be within one day of the replay.");
  if(!double.IsFinite(Speed)||Speed is <.1 or >4)throw new InvalidDataException("Screen media speed must be 0.1x to 4x.");
  if(!Fits.Contains(Fit))throw new InvalidDataException("Screen fit must be fill, fit or stretch.");
  static void R(double v,double min,double max,string name){if(!double.IsFinite(v)||v<min||v>max)throw new InvalidDataException($"Screen {name} must be {min:0.##}–{max:0.##}.");}
  R(Brightness,0,50,"brightness");R(Scanlines,0,1,"scanlines");R(Curvature,0,1,"curvature");R(Flicker,0,1,"flicker");R(Glow,0,1,"glow");R(Light,0,4,"light");R(Volume,0,1,"volume");
 }
}

static class ScreenTiming
{
 // The media frame shown at a replay time: media seconds = (replay - start) x speed; looping wraps (also before the start), otherwise
 // the first frame holds before the start and the last after the end. Exact decimal arithmetic so frame edges never jitter.
 internal static long FrameAt(ScreenSettings s,long replayMs,int fpsNumerator,int fpsDenominator,long frames)
 {
  if(frames<=1||fpsNumerator<=0||fpsDenominator<=0)return 0;
  var n=(decimal)(replayMs-s.StartMs)*(decimal)s.Speed*fpsNumerator/(1000m*fpsDenominator);var i=(long)decimal.Floor(n+0.000001m);
  return s.Loop?((i%frames)+frames)%frames:Math.Clamp(i,0,frames-1);
 }
 // Media seconds of the audio sample at a replay time; null while silent (before the start or after the end without looping).
 internal static double? AudioSeconds(ScreenSettings s,double replayMs,double duration)
 {
  if(!(duration>0))return null;var t=(replayMs-s.StartMs)/1000*s.Speed;
  if(s.Loop){t%=duration;if(t<0)t+=duration;return t;}return t<0||t>=duration?null:t;
 }
}
