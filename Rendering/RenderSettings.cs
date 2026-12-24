namespace ValorantMvm;

// Render settings chosen in the Render window; environment variables give the starting values.
static class RenderSettings
{
 // Stable project IDs: append new qualities and sizes; never reorder these arrays. Use QualityDisplayOrder for UI rows.
 // Time estimates use RenderSpeedGuide's measured RTX 5060 path-trace rate.
 public static readonly (string Label,string Detail,int Samples)[] Qualities=[
   ("Fast","For clips: the live scene with lighting, weather, depth of field, sunbeams and dust.",0),
  ("Preview","Path-traced draft, up to 64 samples, denoised. Test a single frame first.",64),
  ("High","Path traced, up to 256 samples, denoised. For stills or short shots with a larger time budget.",256),
  ("Cinematic","Path traced, up to 1024 samples, denoised. Fixed sampling spends the full budget.",1024),
  ("Cinematic Lite","Path traced, up to 16 samples, denoised. Same lighting, reflections and lens; more noise than Preview. Preview one frame first.",16)];
 public const int CinematicLiteQuality=4;
 public static readonly int[] QualityDisplayOrder=[0,CinematicLiteQuality,1,2,3];
 public static int QualityFromDisplayRow(int row)=>row>=0&&row<QualityDisplayOrder.Length?QualityDisplayOrder[row]:throw new ArgumentOutOfRangeException(nameof(row));
 public static int QualityDisplayRow(int quality){var row=Array.IndexOf(QualityDisplayOrder,quality);return row>=0?row:throw new ArgumentOutOfRangeException(nameof(quality));}
 public static readonly (string Label,int Width,int Height)[] Sizes=[("1280 × 720",1280,720),("1920 × 1080",1920,1080),("2560 × 1440",2560,1440),("3840 × 2160 (4K)",3840,2160),
  ("1080 × 1920 · vertical",1080,1920),("1440 × 2560 · vertical",1440,2560),("2160 × 3840 · vertical 4K",2160,3840),("1080 × 1080 · square",1080,1080),("2160 × 2160 · square",2160,2160),("1080 × 1350 · 4:5",1080,1350),("2560 × 1080 · 21:9",2560,1080),("3440 × 1440 · 21:9",3440,1440)];
 public static readonly string[] Looks=["Game","Warm","Cold"];
 public static readonly (string Label,double FStop)[] Focuses=[("Off",0),("f/4 (subtle)",4),("f/1.4 (strong)",1.4)];
 public static readonly int[] Rates=[24,30,60];
 // The path tracer needs the sun and sky of the real map. The flat stand-in of a match whose map is not prepared has none, so every render there
 // is a Fast one; the chosen quality is kept for when the map is there. Null = all qualities work.
 internal static string? TracingProblem=>TracingProblemOf(ReplayPacks.MapFor(ReplayPacks.Active));
 internal static string? TracingProblemOf(MapPack? map)=>map is null or{BuiltIn:true}||map.HasSourceLighting?null:"Path-traced qualities need the real map and its light. Choose Prepare this match to make it.";
 internal static int ChosenQuality {get;private set;}=Initial();
 public static int Quality {get=>ChosenQuality>0&&TracingProblem is not null?0:ChosenQuality;set=>ChosenQuality=value;}
 public const int MaximumSampleBudget=65536;
 static int? customSampleBudget;
 // Null retains preset/environment behavior and keeps older project files unchanged.
 public static int? CustomSampleBudget {get=>customSampleBudget;set{ValidateSampleBudget(value);customSampleBudget=value;}}
 public static void ValidateSampleBudget(int? value){if(value is <1 or >MaximumSampleBudget)throw new ArgumentOutOfRangeException(nameof(value),"Samples must be 1–65536.");}
 public static int EffectiveSamples(int quality,int? sampleBudget=null)
 {
  if(quality<0||quality>=Qualities.Length)throw new ArgumentOutOfRangeException(nameof(quality));ValidateSampleBudget(sampleBudget);
  if(quality==0)return 0;if(sampleBudget is int budget)return budget;
  return int.TryParse(Environment.GetEnvironmentVariable("MVM_EXPORT_SPP"),out var n)&&Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE")=="1"&&quality==Initial()?Math.Clamp(n,1,MaximumSampleBudget):Qualities[quality].Samples;
 }
 static int size=NativePlacement.Offscreen?0:1;static (int Width,int Height)? customSize;// checks expect 1280x720 exports
 public static int Size {get=>size;set{size=value;customSize=null;}}
 // A typed size; it stands in for the row above until a row is picked again.
 public static (int Width,int Height)? CustomSize {get=>customSize;set{if(value is { } v&&OutputFraming.Problem(v.Width,v.Height) is { } problem)throw new ArgumentOutOfRangeException(nameof(value),problem);customSize=value;}}
 public static void SetSize(int width,int height){var row=Array.FindIndex(Sizes,s=>s.Width==width&&s.Height==height);if(row>=0)Size=row;else CustomSize=(width,height);}
 public static string SizeLabel=>customSize is { } c?$"{c.Width} × {c.Height}":Sizes[size].Label;
 static CompositionSettings composition=new(){Temperature=Environment.GetEnvironmentVariable("MVM_TRACE_LOOK") switch{"warm"=>.55,"cold"=>-.55,_=>0}};
 // Keep the old preset indexes usable by existing projects and the legacy viewer. The composition object is authoritative.
 public static int Look {get=>composition.Temperature>.1?1:composition.Temperature<-.1?2:0;set{if(value is <0 or >2)throw new ArgumentOutOfRangeException(nameof(value));Composition=composition with{Temperature=value switch{1=>.55,2=>-.55,_=>0}};}}
 public static int Focus {get=>!composition.DepthOfField?0:composition.ApertureFStop<2?2:1;set{if(value is <0 or >2)throw new ArgumentOutOfRangeException(nameof(value));Composition=composition with{DepthOfField=value>0,ApertureFStop=value==0?composition.ApertureFStop:Focuses[value].FStop};}}
 public static CompositionSettings Composition {get=>composition;set{ArgumentNullException.ThrowIfNull(value);value.Validate();composition=value.Objects is null&&composition.Objects is {Count:>0}?value with{Objects=composition.Objects}:value;}}
 public static CompositionSettings CaptureComposition()=>composition with{};
 public static void RestoreComposition(CompositionSettings? settings){composition=new();Composition=settings is null?new():settings with{};}
 // Scene keys of the open project (immutable snapshot). Every renderer that is not handed an explicit grade samples them at its frame's time;
 // with no keys the baseline object itself is returned, so frames are identical to a project without scene keys.
 public static SceneKeyAnimation SceneKeys {get;set;}=SceneKeyAnimation.Empty;
 public static CompositionSettings CompositionAt(long timeMs)=>SceneKeys.Sample(composition,timeMs);
 public static CompositionSettings Animate(CompositionSettings settings,long timeMs)=>SceneKeys.Sample(settings,timeMs);
 public static int Rate {get;set;}
 public static string? CustomFrameRate {get;set;}
 public static double Speed {get;set;}=1;
 static int motionBlurSamples=MotionBlurSettings.DefaultSamples;
 static double shutterAngle=MotionBlurSettings.DefaultShutterDeg;
 public static int MotionBlurSamples {get=>motionBlurSamples;set{MotionBlurSettings.Validate(value,shutterAngle);motionBlurSamples=value;}}
 public static double ShutterAngle {get=>shutterAngle;set{MotionBlurSettings.Validate(motionBlurSamples,value);shutterAngle=value;}}
 public static bool MotionBlurSplitSamples {get;set;}=true;
 // Speed ramps for work-area renders (TimeCurve.cs); while active they replace Speed. Null or all 1x = off.
 internal static TimeCurvePoint[]? TimeCurve {get;set;}
 // Frozen moments for work-area renders (FrozenMoment.cs).
 internal static FreezePoint[]? Freezes {get;set;}
 // Delivery: clip format (movies or sequences), still format, video levels, alpha and camera data. Video is the legacy movie/PNG switch:
 // setting it only changes the format when the current one is of the other kind (true → H.264, false → 8-bit PNG).
 public static ExportFormat Format {get;set;}=ExportFormat.H264;
 public static ExportFormat StillFormat {get;set;}=ExportFormat.Png8;
 public static VideoRange Range {get;set;}=VideoRange.Limited;
 public static bool TransparentSky {get;set;}
 public static bool CameraData {get;set;}
 public static bool Video {get=>ExportFormats.Of(Format).Movie;set{if(value!=Video)Format=value?ExportFormat.H264:ExportFormat.Png8;}}
 // Alpha is real only where the renderer has coverage: the path tracer's sky fraction, in formats that store alpha.
 public static bool TransparentFor(ExportFormat format)=>TransparentSky&&PathTraced&&ExportFormats.Of(format).Alpha;
 public static RenderPassSettings Passes {get;set;}=new();
 public static VideoFrameRate FrameRate=>VideoFrameRate.Parse(CustomFrameRate??Fps.ToString(System.Globalization.CultureInfo.InvariantCulture));
 public static bool OpenFolderWhenDone {get;set;}=!NativePlacement.Offscreen;
 public static readonly string DefaultOutputFolder=Path.Combine(LinkPaths.Documents,"VALORANT Movie Maker","Renders");
 public static string OutputFolder {get;set;}=DefaultOutputFolder;
 static int Initial()
 {
  if(Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE")!="1")return 0;
  var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_EXPORT_SPP"),out var n)?n:256;return spp<=16?CinematicLiteQuality:spp<=64?1:spp<=256?2:3;
 }
 public static bool PathTraced=>Quality>0;
 public static int Samples=>EffectiveSamples(Quality,CustomSampleBudget);
 public static int ExportWidth=>customSize?.Width??Sizes[size].Width;public static int ExportHeight=>customSize?.Height??Sizes[size].Height;
 public static int Fps=>Rates[Rate];
 public static double FStop=>composition.DepthOfField?composition.ApertureFStop:0;
 public static string? LookName=>Look switch{1=>"warm",2=>"cold",_=>null};
 public static double SecondsPerFrame(int quality,int size){var s=Sizes[size];return quality==0?.15:RenderSpeedGuide.Seconds(s.Width,s.Height,Qualities[quality].Samples);}
 public static string Duration(double seconds)=>seconds<60?$"{Math.Max(1,seconds):0} s":seconds<3600?$"{seconds/60:0.#} min":$"{(int)(seconds/3600)} h {(int)(seconds%3600/60)} min";
}
