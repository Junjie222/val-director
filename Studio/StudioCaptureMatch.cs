using System.Diagnostics;
namespace ValorantMvm;
// play: the open match from its first to its last moment with the Studio's own playback at 4x, through the eyes of one living player after
// another. movie: one short clip of a recorded kill in first person, 1080p path traced, with the crosshair and the match's sounds.
static partial class StudioCapture
{
 static async Task WholeMatch(StudioWindow w,Func<string,Task> shot,List<object> report)
 {
  const long Turn=20_000;const double Speed=4;var match=w.MatchForChecks;w.SelectTab(1);w.SetPlayerView(PlayerView.FirstPerson);w.SeekTo(0);w.SetSpeed(Speed);
  var watch=Stopwatch.StartNew();var limit=TimeSpan.FromMilliseconds(match.DurationMs/Speed*3+60_000);var frames=w.PlaybackFramesForChecks;var drawn=w.Gpu.RenderCallbacks;var who=-1;var next=0L;var pictures=0;double longest=0;var longestAt=0L;long peak=0;
  var gpu=new List<double>();FreecamMeasure.Reset();FreecamMeasure.Active=true;
  var seen=new HashSet<int>();var lastFrames=w.PlaybackFramesForChecks;var lastChange=watch.Elapsed;using var process=Process.GetCurrentProcess();
  w.TogglePlay();if(!w.IsPlaying)throw new InvalidOperationException("The match does not play.");
  try
  {
   while(w.IsPlaying&&w.TimeMs<match.DurationMs)
   {
    if(w.GpuFailure is { } failure)throw new InvalidOperationException($"The view stopped at {w.TimeMs} ms.",failure);if(watch.Elapsed>limit)throw new TimeoutException($"Playback did not reach the end; it is at {w.TimeMs} of {match.DurationMs} ms.");
    if(w.TimeMs>=next)
    {
     var alive=match.Players.Where(p=>match.AliveIntervals(p.Index).Any(a=>a.Start<=w.TimeMs&&a.End>w.TimeMs+2000)).Select(p=>p.Index).ToArray();
     if(alive.Length>0){who=alive.FirstOrDefault(i=>i>who,alive[0]);w.SelectPlayer(who);seen.Add(who);}next=w.TimeMs+Turn;process.Refresh();peak=Math.Max(peak,process.PrivateMemorySize64>>20);lastChange=watch.Elapsed;
    }
    await Task.Delay(40);
    if(w.PlaybackFramesForChecks!=lastFrames){lastFrames=w.PlaybackFramesForChecks;lastChange=watch.Elapsed;if(w.Gpu.LastGpuFrameMs>0)gpu.Add(w.Gpu.LastGpuFrameMs);}
    else if((watch.Elapsed-lastChange).TotalMilliseconds is var gap&&gap>longest){longest=gap;longestAt=w.TimeMs;}
   }
  }
  finally{FreecamMeasure.Active=false;if(w.IsPlaying)w.TogglePlay();w.SetSpeed(1);}
  if(w.TimeMs<match.DurationMs)throw new InvalidDataException($"Playback stopped at {w.TimeMs} of {match.DurationMs} ms.");
  report.Add(new{Kind="play",Finished=true,match.DurationMs,Speed,Seconds=Math.Round(watch.Elapsed.TotalSeconds,1),Frames=w.PlaybackFramesForChecks-frames,FramesPerSecond=Math.Round((w.PlaybackFramesForChecks-frames)/watch.Elapsed.TotalSeconds,1),Drawn=w.Gpu.RenderCallbacks-drawn,Players=seen.Count,LongestStallMs=Math.Round(longest),LongestStallAtMs=longestAt,PeakPrivateMb=peak,MedianGpuFrameMs=gpu.Count==0?0:Math.Round(gpu.Order().ElementAt(gpu.Count/2),1),SectionMs=PerFrame(w.Gpu.RenderCallbacks-drawn),Memory=MemoryMb()});
  await PlainSpeed(w,match.Kills.Count>0?match.Kills[match.Kills.Count/2].TimeMs:match.DurationMs/2,report);
  // Still pictures along the match, one player each, for a look at them.
  for(var i=0;i<12;i++)
  {
   var at=(long)(match.DurationMs*(i+.5)/12);var alive=match.Players.Where(p=>match.AliveIntervals(p.Index).Any(a=>a.Start<=at&&a.End>at)).Select(p=>p.Index).ToArray();if(alive.Length==0)continue;
   w.SelectPlayer(alive[i%alive.Length]);w.SeekTo(at);await shot($"play-{pictures++:00}");
  }
 }
 // Where the processor time of a drawn frame goes, the largest parts first. The time outside a frame is "before-world-draw": the pose of the next one, the interface and waiting.
 static Dictionary<string,double> PerFrame(int frames)=>FreecamMeasure.Sections.OrderByDescending(s=>s.Value).Take(14).ToDictionary(s=>s.Key,s=>Math.Round(s.Value/Math.Max(1,frames),2));
 // The speed a viewer sees: ten seconds of the match at 1x around the asked moment.
 static async Task PlainSpeed(StudioWindow w,long at,List<object> report)
 {
  w.SeekTo(Math.Max(0,at-5000));await Task.Delay(500);var drawn=w.Gpu.RenderCallbacks;var watch=Stopwatch.StartNew();FreecamMeasure.Reset();FreecamMeasure.Active=true;w.TogglePlay();
  try{await Task.Delay(10_000);}finally{FreecamMeasure.Active=false;if(w.IsPlaying)w.TogglePlay();}
  var frames=w.Gpu.RenderCallbacks-drawn;report.Add(new{Kind="play-1x",AtMs=at,FramesPerSecond=Math.Round(frames/watch.Elapsed.TotalSeconds,1),SectionMs=PerFrame(frames)});
 }
 static async Task Movie(StudioWindow w,long at,string? length,List<object> report)
 {
  var seconds=length is null?2:double.Parse(length,System.Globalization.CultureInfo.InvariantCulture);if(seconds is not(>0 and <=30))throw new ArgumentException("A test movie is up to 30 seconds long.");
  var source=w.ClipSource();if(source.Kills.Count==0){report.Add(new{Kind="movie",Files=Array.Empty<string>(),Note="No kill in this match."});return;}
  var kill=source.Kills.OrderBy(k=>Math.Abs(k.StartMs-at)).First();var plan=ClipPlanner.Build([kill],seconds*.7,seconds*.3,source.FirstMs,source.LastMs,source.Life);
  // The flat stand-in map can only be rendered Fast (RenderSettings.TracingProblem); the report names the quality that was really used.
  var quality=RenderSettings.TracingProblem is null?2:0;var watch=Stopwatch.StartNew();var files=await w.RenderClipsAsync(new ClipsDialog.Request(plan,PlayerView.FirstPerson,true,null,false,new("Full quality",1920,1080,"30","h264",Quality:2)));
  report.Add(new{Kind="movie",Files=files.Select(Path.GetFileName),Bytes=files.Select(f=>new FileInfo(f).Length),ClipSeconds=Math.Round(plan.Sum(p=>p.Seconds),2),Quality=RenderSettings.Qualities[quality].Label,RenderSeconds=Math.Round(watch.Elapsed.TotalSeconds,1),kill.StartMs,Player=kill.Player,Status=w.StatusText,Memory=MemoryMb()});
  if(files.Count!=plan.Length)throw new InvalidDataException("The clip was not rendered: "+w.StatusText);
  if(!w.Gpu.TracerHeld)return;
  // What the Studio does by itself some time after the last traced picture.
  w.Gpu.RequestTracerRelease();for(var i=0;i<200&&w.Gpu.TracerHeld;i++)await Task.Delay(50);await MemoryRelease.AfterOpeningAsync();
  report.Add(new{Kind="tracer-given-back",GivenBack=!w.Gpu.TracerHeld,Memory=MemoryMb()});
 }
}
