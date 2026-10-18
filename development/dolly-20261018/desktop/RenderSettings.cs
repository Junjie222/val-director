namespace ValorantMvm;

// Render settings chosen in the Render window; environment variables give the starting values.
static class RenderSettings
{
 // Ranked lowest to highest quality. Time estimates use the measured RTX 5060 path-trace rate (~15 M pixel-samples/s).
 public static readonly (string Label,string Detail,int Samples)[] Qualities=[
  ("Draft","Live renderer (instant). Same look as the viewport.",0),
  ("Preview","Path traced, 64 samples, denoised. Quick look at lighting.",64),
  ("High","Path traced, 256 samples, denoised. Recommended.",256),
  ("Cinematic","Path traced, 1024 samples, denoised. Best quality.",1024)];
 public static readonly (string Label,int Width,int Height)[] Sizes=[("1280 × 720",1280,720),("1920 × 1080",1920,1080),("2560 × 1440",2560,1440),("3840 × 2160 (4K)",3840,2160)];
 public static readonly string[] Looks=["Game","Warm","Cold"];
 public static readonly (string Label,double FStop)[] Focuses=[("Off",0),("f/4 (subtle)",4),("f/1.4 (strong)",1.4)];
 public static readonly int[] Rates=[24,30,60];
 public static int Quality {get;set;}=Initial();
 public static int Size {get;set;}=NativePlacement.Offscreen?0:1;// checks expect 1280x720 exports
 public static int Look {get;set;}=Environment.GetEnvironmentVariable("MVM_TRACE_LOOK") switch{"warm"=>1,"cold"=>2,_=>0};
 public static int Focus {get;set;}
 public static int Rate {get;set;}
 public static bool OpenFolderWhenDone {get;set;}=!NativePlacement.Offscreen;
 public static readonly string DefaultOutputFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"VALORANT Movie Maker","Renders");
 public static string OutputFolder {get;set;}=DefaultOutputFolder;
 static int Initial()
 {
  if(Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE")!="1")return 0;
  var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_EXPORT_SPP"),out var n)?n:256;return spp<=64?1:spp<=256?2:3;
 }
 public static bool PathTraced=>Quality>0;
 public static int Samples=>Quality==0?0:int.TryParse(Environment.GetEnvironmentVariable("MVM_EXPORT_SPP"),out var n)&&Environment.GetEnvironmentVariable("MVM_EXPORT_PATHTRACE")=="1"&&Quality==Initial()?Math.Clamp(n,1,65536):Qualities[Quality].Samples;
 public static int ExportWidth=>Sizes[Size].Width;public static int ExportHeight=>Sizes[Size].Height;
 public static int Fps=>Rates[Rate];
 public static double FStop=>Focuses[Focus].FStop;
 public static string? LookName=>Look switch{1=>"warm",2=>"cold",_=>null};
 public static double SecondsPerFrame(int quality,int size){var s=Sizes[size];return quality==0?.15:s.Width*(double)s.Height*Qualities[quality].Samples/15e6+1;}
 public static string Duration(double seconds)=>seconds<60?$"{Math.Max(1,seconds):0} s":seconds<3600?$"{seconds/60:0.#} min":$"{(int)(seconds/3600)} h {(int)(seconds%3600/60)} min";
}
