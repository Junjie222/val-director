using System.IO;
using System.Text.Json.Serialization;
namespace ValorantMvm;

// What a render draws over the finished picture besides the crosshair: the recorded kill feed, one caption line, and a fade from and to black.
// The kill feed and the caption also show in the viewport; fades only exist in a rendered clip.
sealed record CineTitles
{
 internal const int MaxCaption=120;internal const double MinSize=.5,MaxSize=3,MaxFade=10;
 internal static readonly string[] Places=["Bottom left","Bottom","Centre","Top left","Top"];
 public bool KillFeed {get;init;}
 public bool SelectedPlayerOnly {get;init;}
 public double KillFeedSize {get;init;}=1;
 public string Caption {get;init;}="";
 public int CaptionPlace {get;init;}
 public double CaptionSize {get;init;}=1;
 public double FadeIn {get;init;}
 public double FadeOut {get;init;}
 internal static readonly CineTitles None=new();
 [JsonIgnore] public bool IsDefault=>this==None;
 [JsonIgnore] public bool Draws=>KillFeed||Caption.Length>0;
 internal static string CleanCaption(string text){var t=new string([..text.Where(c=>!char.IsControl(c))]).Trim();return t.Length>MaxCaption?t[..MaxCaption].TrimEnd():t;}
 internal void Validate()
 {
  static bool In(double v,double min,double max)=>double.IsFinite(v)&&v>=min&&v<=max;
  if(Caption is null||Caption.Length>MaxCaption||Caption.Any(char.IsControl)||CaptionPlace<0||CaptionPlace>=Places.Length||!In(KillFeedSize,MinSize,MaxSize)||!In(CaptionSize,MinSize,MaxSize)||!In(FadeIn,0,MaxFade)||!In(FadeOut,0,MaxFade))throw new InvalidDataException("The kill feed, caption or fade settings are out of range.");
 }
 // How much of the picture is left at frame i of a clip: 0 is black. A fade longer than half the clip is shortened so that both fit.
 internal double Light(int frame,int frames,double fps)
 {
  if(FadeIn<=0&&FadeOut<=0||frames<=1)return 1;var length=(frames-1)/fps;var fit=FadeIn+FadeOut>length?length/(FadeIn+FadeOut):1;var t=frame/fps;
  double Part(double at,double seconds)=>seconds<=0?1:Math.Clamp(at/(seconds*fit),0,1);return Math.Min(Part(t,FadeIn),Part(length-t,FadeOut));
 }
}
