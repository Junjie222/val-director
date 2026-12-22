using System.Diagnostics;
using System.Text;
namespace ValorantMvm;

// A kill or a moment someone picked to become a clip: whose it is and the replay time its events span.
sealed record ClipPick(int Player,string PlayerName,long StartMs,long EndMs,int Round,string What,long[] KillsMs);
// One clip to render: a stretch of the replay seen by one player.
sealed record ClipPlan(int Player,long StartMs,long EndMs,string Name,long[] KillsMs)
{
 public double Seconds=>(EndMs-StartMs)/1000d;
}
static class ClipPlanner
{
 internal const double MaxLeadS=30,MaxTailS=30;internal const int MaxClips=500;
 // Every pick with its lead and tail, in time order. Picks of one player whose clips would touch become one clip. `life` limits a
 // clip to the time the player's view exists (their life around a moment); null leaves it alone.
 internal static ClipPlan[] Build(IEnumerable<ClipPick> picks,double leadS,double tailS,long firstMs,long lastMs,Func<int,long,(long Start,long End)?>? life=null)
 {
  if(!double.IsFinite(leadS)||leadS is <0 or >MaxLeadS||!double.IsFinite(tailS)||tailS is <0 or >MaxTailS)throw new ArgumentOutOfRangeException(nameof(leadS),"Clips start and end at most 30 seconds from the moment.");
  var lead=(long)Math.Round(leadS*1000);var tail=(long)Math.Round(tailS*1000);var open=new List<(ClipPick Pick,long Start,long End,List<ClipPick> All)>();
  foreach(var p in picks.OrderBy(p=>p.Player).ThenBy(p=>p.StartMs).ThenBy(p=>p.EndMs))
  {
   var start=p.StartMs-lead;var end=p.EndMs+tail;
   if(life?.Invoke(p.Player,p.StartMs) is { } from)start=Math.Max(start,Math.Min(from.Start,p.StartMs));if(life?.Invoke(p.Player,p.EndMs) is { } until)end=Math.Min(end,Math.Max(until.End,p.EndMs));
   start=Math.Clamp(start,firstMs,Math.Max(firstMs,lastMs-1));end=Math.Clamp(end,start+1,Math.Max(start+1,lastMs));
   if(open.Count>0&&open[^1] is var last&&last.Pick.Player==p.Player&&start<=last.End){last.All.Add(p);open[^1]=last with{End=Math.Max(last.End,end)};continue;}
   open.Add((p,start,end,[p]));
  }
  var clips=open.OrderBy(c=>c.Start).ThenBy(c=>c.Pick.Player).ToArray();if(clips.Length>MaxClips)throw new InvalidDataException($"Pick at most {MaxClips} clips.");var digits=Math.Max(2,clips.Length.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
  return[..clips.Select((c,i)=>
  {
   var kills=c.All.SelectMany(p=>p.KillsMs).Distinct().Order().ToArray();var what=c.All.Count==1?c.Pick.What:kills.Length>1?kills.Length+" kills":c.Pick.What;
   return new ClipPlan(c.Pick.Player,c.Start,c.End,FileName($"{(i+1).ToString("D"+digits,System.Globalization.CultureInfo.InvariantCulture)} {c.Pick.PlayerName}{(c.Pick.Round>0?$" R{c.Pick.Round}":"")} {what}"),kills);
  })];
 }
 // Letters, digits and a few safe marks, so the same name works in every folder and in the movie list below.
 internal static string FileName(string text)
 {
  var name=new StringBuilder();foreach(var c in text)name.Append(char.IsLetterOrDigit(c)||c is ' ' or '-' or '+' or '.' or '_'?c:' ');
  var words=string.Join(' ',name.ToString().Split(' ',StringSplitOptions.RemoveEmptyEntries));return(words.Length>80?words[..80]:words).Trim(' ','.') is {Length:>0} kept?kept:"Clip";
 }
 // A speed ramp that slows down around each kill, added to the ramps that are already there.
 internal static TimeCurvePoint[] SlowKills(IEnumerable<long> killsMs,int recipe,TimeCurvePoint[]? onto=null)
 {
  var curve=onto;long? previous=null;
  // A kill inside the ramp of the one before it keeps that ramp going instead of cutting it short.
  foreach(var at in killsMs.Order()){if(previous is { } p&&at-p<600)continue;curve=TimeCurve.Ramp(curve,at,recipe);previous=at;}
  return curve??[];
 }
}
// Joins finished clips of one format into one movie without encoding them again.
static class ClipMovie
{
 internal static async Task JoinAsync(IReadOnlyList<string> clips,string output,CancellationToken ct)
 {
  if(clips.Count<2)throw new ArgumentException("Joining needs at least two clips.",nameof(clips));if(File.Exists(output))throw new IOException("A movie already exists at the selected output path.");
  if(VideoExport.TryFindEncoder() is null&&clips.All(c=>c.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))){await Task.Run(()=>{var staging=Path.Combine(Path.GetDirectoryName(output)!,"."+Path.GetFileNameWithoutExtension(output)+"-"+Guid.NewGuid().ToString("N")+".joining.mp4");SystemMovie.Join(clips,staging,ct);File.Move(staging,output);},ct);return;}
  var list=output+".clips.txt";var temporary=Path.Combine(Path.GetDirectoryName(output)!,"."+Path.GetFileNameWithoutExtension(output)+"-"+Guid.NewGuid().ToString("N")+".joining"+Path.GetExtension(output));
  try
  {
   await File.WriteAllLinesAsync(list,clips.Select(c=>"file '"+Path.GetFullPath(c).Replace('\\','/').Replace("'","'\\''")+"'"),new UTF8Encoding(false),ct);
   var info=new ProcessStartInfo(VideoExport.FindEncoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};foreach(var arg in new[]{"-hide_banner","-loglevel","error","-nostats","-n","-f","concat","-safe","0","-i",list,"-map","0","-c","copy","-movflags","+faststart",temporary})info.ArgumentList.Add(arg);
   using var process=Process.Start(info)??throw new IOException("Could not start the movie encoder.");
   try{var errors=await process.StandardError.ReadToEndAsync(ct);await process.WaitForExitAsync(ct);if(process.ExitCode!=0||!File.Exists(temporary))throw new IOException("The clips could not be joined. "+errors.Trim());}
   finally{if(!process.HasExited)try{process.Kill(true);await process.WaitForExitAsync(CancellationToken.None);}catch(InvalidOperationException){}}
   File.Move(temporary,output);
  }
  finally{File.Delete(list);if(File.Exists(temporary))File.Delete(temporary);}
 }
}
