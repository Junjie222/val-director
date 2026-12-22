using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ValorantMvm;

// Where a clip is going: size, frame rate and file format in one choice. The included ones leave quality and motion blur as they are; a
// saved one keeps those too. Saved presets are one file beside the look presets; a file that can't be read is left alone.
sealed record DeliveryPreset(string Name,int Width,int Height,string FrameRate,string Format,string? Levels=null,int? Quality=null,int? Samples=null,int? MotionBlurSamples=null,double? ShutterAngle=null)
{
 internal static readonly DeliveryPreset[] Included=[
  new("YouTube 1080p60",1920,1080,"60","h264"),
  new("YouTube 4K60",3840,2160,"60","h265"),
  new("Shorts, TikTok, Reels",1080,1920,"60","h264"),
  new("Instagram post 4:5",1080,1350,"30","h264"),
  new("Square",1080,1080,"60","h264"),
  new("Cinema 21:9, 24 fps",2560,1080,"24","h264"),
  new("Editing, ProRes 422 HQ",1920,1080,"60","prores422hq"),
  new("Editing, 16-bit PNG",1920,1080,"60","png16")];
 const int MaxSaved=64,MaxBytes=64*1024;
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
 static string PathName=>Path.Combine(LookPresets.Folder,"render.json");
 internal static bool IsIncluded(string name)=>Included.Any(p=>string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase));
 internal void Validate()
 {
  if(!IsIncluded(Name)&&LookPresets.NameProblem(Name) is { } nameProblem)throw new InvalidDataException(nameProblem);if(OutputFraming.Problem(Width,Height) is { } size)throw new InvalidDataException(size);
  if(!VideoFrameRate.TryParse(FrameRate,out _))throw new InvalidDataException("Frame rate: enter 1–1000 fps.");if(ExportFormats.Parse(Format) is null)throw new InvalidDataException("A render preset needs a file format.");_=ExportFormats.ParseRange(Levels);
  if(Quality is { } q&&(q<0||q>=RenderSettings.Qualities.Length))throw new InvalidDataException("Unknown render quality.");
  if(Samples is <1 or >RenderSettings.MaximumSampleBudget)throw new InvalidDataException("Samples must be 1–65536.");
  try{MotionBlurSettings.Validate(MotionBlurSamples??MotionBlurSettings.DefaultSamples,ShutterAngle??MotionBlurSettings.DefaultShutterDeg);}catch(ArgumentException error){throw new InvalidDataException(error.Message);}
 }
 // The render settings this preset stands for; quality and motion blur only where a saved one keeps them.
 internal void Use()
 {
  Validate();RenderSettings.SetSize(Width,Height);RenderSettings.CustomFrameRate=FrameRate;RenderSettings.Format=ExportFormats.Parse(Format)!.Value;RenderSettings.Range=ExportFormats.ParseRange(Levels)??VideoRange.Limited;
  if(Quality is { } quality){RenderSettings.Quality=quality;RenderSettings.CustomSampleBudget=quality==0?null:Samples;}if(MotionBlurSamples is { } blur){RenderSettings.MotionBlurSamples=blur;RenderSettings.ShutterAngle=ShutterAngle??MotionBlurSettings.DefaultShutterDeg;}
 }
 internal static IReadOnlyList<DeliveryPreset> Saved()
 {
  var info=new FileInfo(PathName);if(!info.Exists)return [];if(LinkPaths.IsLink(PathName)||info.Length>MaxBytes)throw new InvalidDataException("The saved render presets can't be read.");
  try{var list=JsonSerializer.Deserialize<DeliveryPreset[]>(File.ReadAllBytes(PathName),Json)??[];if(list.Length>MaxSaved)throw new InvalidDataException("There are too many saved render presets.");foreach(var p in list)p.Validate();return list;}
  catch(JsonException error){throw new InvalidDataException("The saved render presets can't be read: "+error.Message);}
 }
 static void Write(IEnumerable<DeliveryPreset> list)
 {
  Directory.CreateDirectory(LookPresets.Folder);var temporary=PathName+"."+Guid.NewGuid().ToString("N")+".partial";
  try{File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(list.ToArray(),Json));File.Move(temporary,PathName,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
 internal static void Save(DeliveryPreset preset)
 {
  preset.Validate();if(IsIncluded(preset.Name))throw new InvalidDataException("That name belongs to an included preset.");
  var others=Saved().Where(p=>!string.Equals(p.Name,preset.Name,StringComparison.OrdinalIgnoreCase)).ToArray();if(others.Length>=MaxSaved)throw new InvalidDataException("There are too many saved render presets.");
  Write(others.Append(preset).OrderBy(p=>p.Name,StringComparer.OrdinalIgnoreCase));
 }
 internal static void Delete(string name)=>Write(Saved().Where(p=>!string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)));
}
