using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
namespace ValorantMvm;

// The song under the edit. SongSeconds of it is heard at StartMs on the timeline, and from there it runs in movie time: a speed ramp or a
// frozen moment changes the picture and the game sounds, never the song. GameVolume lowers the replay's own sounds beneath it.
sealed record CineMusic
{
 public string FilePath {get;init;}="";
 public string? Sha256 {get;init;}
 public long StartMs {get;init;}
 public double SongSeconds {get;init;}
 public double Volume {get;init;}=.8;
 public double GameVolume {get;init;}=1;
 [JsonIgnore] internal string Name=>Path.GetFileNameWithoutExtension(FilePath);
 internal void Validate()
 {
  static bool In(double v,double max)=>double.IsFinite(v)&&v>=0&&v<=max;if(string.IsNullOrWhiteSpace(FilePath)||FilePath.Length>2048||!Path.IsPathFullyQualified(FilePath)||FilePath.Any(char.IsControl))throw new InvalidDataException("The song needs a full file path.");
  if(StartMs is <0 or >86_400_000||!In(SongSeconds,MediaDecode.MaxSeconds)||!In(Volume,1)||!In(GameVolume,1))throw new InvalidDataException("The song settings are out of range.");if(Sha256 is { } sha&&(sha.Length!=64||!sha.All(char.IsAsciiHexDigitLower)))throw new InvalidDataException("The song file identity is invalid.");
 }
}

// Replay time to movie time: how many seconds of the finished movie have passed at a point of the replay, with its speed ramps and frozen moments.
// Only differences mean anything.
sealed class MovieTime
{
 const int Steps=128;readonly List<(double Ms,double Seconds)> table=[];readonly double before=1,after=1;readonly FreezePoint[] freezes;
 internal MovieTime(IReadOnlyList<TimeCurvePoint>? curve,IReadOnlyList<FreezePoint>? held,double speed=1)
 {
  freezes=[..held??[]];if(!TimeCurve.Active(curve)){before=after=speed>0?speed:1;table.Add((0,0));return;}
  before=curve![0].Speed;after=curve[^1].Speed;double total=0;table.Add((curve[0].TimeMs,0));
  for(var i=0;i+1<curve.Count;i++)
  {
   double a=curve[i].TimeMs,b=curve[i+1].TimeMs;if(curve[i].Speed==curve[i+1].Speed){total+=(b-a)/1000/curve[i].Speed;table.Add((b,total));continue;}
   var h=(b-a)/Steps;for(var k=0;k<Steps;k++){var x=a+k*h;total+=h/6000*(1/TimeCurve.SpeedAt(curve,x)+4/TimeCurve.SpeedAt(curve,x+h/2)+1/TimeCurve.SpeedAt(curve,x+h));table.Add((x+h,total));}
  }
 }
 // `hold` is the time already spent in a frozen moment that stands at `ms`.
 internal double Seconds(double ms,double hold=0)
 {
  double s;if(ms<=table[0].Ms)s=(ms-table[0].Ms)/1000/before;else if(ms>=table[^1].Ms)s=table[^1].Seconds+(ms-table[^1].Ms)/1000/after;
  else{int lo=0,hi=table.Count-1;while(hi-lo>1){var mid=(lo+hi)/2;if(table[mid].Ms<=ms)lo=mid;else hi=mid;}var a=table[lo];var b=table[hi];s=a.Seconds+(b.Seconds-a.Seconds)*(ms-a.Ms)/(b.Ms-a.Ms);}
  foreach(var f in freezes)if(f.TimeMs<ms)s+=f.Seconds;return s+hold;
 }
 // The replay time at which `seconds` of the movie have passed; a time inside a frozen moment gives the moment.
 internal double ReplayMs(double seconds,double from,double to){for(var i=0;i<48&&to-from>.01;i++){var mid=(from+to)/2;if(Seconds(mid)<seconds)from=mid;else to=mid;}return(from+to)/2;}
 // Where the song is when the replay stands at `ms`; negative before it begins.
 internal double Song(CineMusic music,double ms,double hold=0)=>music.SongSeconds+Seconds(ms,hold)-Seconds(music.StartMs);
}

// A song ready to use: decoded to a WAV in the cache, with its loudness for the timeline (one value per 1/100 s) and the seconds where a
// beat or another hit lands, which the timeline shows and snaps to.
sealed record MusicFile(string Source,string Wave,string Sha256,double Seconds,byte[] Peaks,double[] Hits)
{
 internal const int PeaksPerSecond=100;const int Keep=8;static string? folder;
 internal static string Folder{get=>folder??(NativePlacement.Offscreen?Path.Combine(Path.GetTempPath(),"vd-music-"+Environment.ProcessId):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","music"));set=>folder=value;}
 // `known` is the identity saved with the project; another file in its place is refused rather than quietly used.
 internal static MusicFile Load(string source,string? known,CancellationToken token=default)
 {
  if(!File.Exists(source))throw new FileNotFoundException("The song file is missing: "+source,source);string sha;using(var file=File.OpenRead(source))sha=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();if(known is not null&&known!=sha)throw new InvalidDataException(Path.GetFileName(source)+" is not the same file any more. Choose the song again.");
  Directory.CreateDirectory(Folder);var wave=Path.Combine(Folder,sha+".wav");if(!File.Exists(wave)){try{MediaDecode.ToWave(source,wave,token);}catch(IOException) when(File.Exists(wave)){}Trim(wave);}else try{File.SetLastWriteTimeUtc(wave,DateTime.UtcNow);}catch(IOException){}
  using var read=ReplayAudioWave.Open(wave);var peaks=new byte[(int)Math.Ceiling(read.DurationSeconds*PeaksPerSecond)];var energy=new double[peaks.Length];var per=read.SampleRate/(double)PeaksPerSecond;double low=0;var bass=1-Math.Exp(-2*Math.PI*160*2/read.SampleRate);
  for(var i=0;i<peaks.Length;i++)
  {
   if((i&1023)==0)token.ThrowIfCancellationRequested();double peak=0,deep=0,all=0;var n=0;var end=Math.Min(read.Frames,(long)((i+1)*per));
   for(var f=(long)(i*per);f<end;f+=2){var s=read.Sample(f);peak=Math.Max(peak,Math.Max(Math.Abs(s.Left),Math.Abs(s.Right)));var mono=(s.Left+s.Right)/2;low+=bass*(mono-low);deep+=low*low;all+=mono*mono;n++;}
   peaks[i]=(byte)Math.Round(Math.Clamp(peak,0,1)*255);if(n>0)energy[i]=Math.Log(1+60*Math.Sqrt(deep/n))+.4*Math.Log(1+60*Math.Sqrt(all/n));
  }
  return new(source,wave,sha,read.DurationSeconds,peaks,FindHits(energy));
 }
 // A hit is a sudden rise in loudness, the bass counting most, that stands out from the half second around it.
 internal static double[] FindHits(double[] energy)
 {
  const int Around=50,Gap=12;var rise=new double[energy.Length];for(var i=1;i<rise.Length;i++)rise[i]=Math.Max(0,energy[i]-(energy[Math.Max(0,i-1)]+energy[Math.Max(0,i-2)]+energy[Math.Max(0,i-3)])/3);
  var sum=new double[rise.Length+1];for(var i=0;i<rise.Length;i++)sum[i+1]=sum[i]+rise[i];var hits=new List<double>();
  for(var i=0;i<rise.Length;i++)
  {
   int a=Math.Max(0,i-Around),b=Math.Min(rise.Length,i+Around+1);if(rise[i]<.18+2.2*(sum[b]-sum[a])/(b-a))continue;var top=true;for(var k=Math.Max(0,i-Gap);k<=Math.Min(rise.Length-1,i+Gap)&&top;k++)if(rise[k]>rise[i]||rise[k]==rise[i]&&k<i)top=false;
   if(top)hits.Add(i/(double)PeaksPerSecond);
  }
  return[..hits];
 }
 static void Trim(string current){foreach(var old in new DirectoryInfo(Folder).GetFiles("*.wav").OrderByDescending(f=>f.LastWriteTimeUtc).Skip(Keep))if(old.FullName!=current)try{old.Delete();}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}}
 // The loudest value between two times of the song, 0 to 1.
 internal double Peak(double from,double to){var a=Math.Max(0,(int)Math.Floor(from*PeaksPerSecond));var b=Math.Min(Peaks.Length-1,(int)Math.Floor(to*PeaksPerSecond));var best=0;for(var i=a;i<=b;i++)best=Math.Max(best,Peaks[i]);return best/255d;}
}
