using System.Diagnostics;
namespace ValorantMvm;

// One clip of a batch, for RenderSequenceAsync.
sealed record ClipJob(ClipPlan Plan,int Number,int Total,string Folder);

// Render clips: every picked kill or moment as its own file, seen by the player it belongs to.
sealed partial class StudioWindow
{
 bool clipCancelled;
 string ClipPlayerName(int index)=>sandboxFeed is { } sb?sb.Name(index):MatchMoments.Name(match,index);
 internal ClipsDialog.Source ClipSource()
 {
  ShotEvents? shots=null;try{shots=ShotEvents.LoadBundled();}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException){}
  var rows=sandboxFeed?.HunterRows??HunterIndex.For(match,shots);var count=sandboxFeed?.Actors.Count??match.Players.Count;
  bool Owned(int p)=>p>=0&&p<count;string Weapon(HunterRow r)=>(r.Weapon.StartsWith("Ability_",StringComparison.Ordinal)?"Ability":DisplayWeapon(r.Weapon))+(r.Headshot?" headshot":"")+(r.Wallbang?" wallbang":"");
  var kills=rows.Where(r=>Owned(r.Killer)&&r.Killer!=r.Victim).OrderBy(r=>r.TimeMs).Select(r=>new ClipPick(r.Killer,ClipPlayerName(r.Killer),r.TimeMs,r.TimeMs,r.Round,Weapon(r),[r.TimeMs])).ToArray();
  var picks=ActiveMoments.Where(m=>Owned(m.Player)).OrderBy(m=>m.StartMs).Select(m=>PickOf(m,kills)).ToArray();
  var players=kills.Concat(picks).Select(p=>p.Player).Distinct().Order().Select(p=>(p,ClipPlayerName(p))).ToArray();
  // A recorded player's own view ends with their life; a scene actor has one for its whole take.
  Func<int,long,(long Start,long End)?>? life=sandboxFeed is not null?null:(p,t)=>{foreach(var (s,e) in match.AliveIntervals(p))if(t>=s&&t<=e)return(s,e);return null;};
  return new(kills,picks,players,sandboxFeed is not null?SelectedSandboxIndex:player,PlayerCameraView,project.Crosshair.Enabled,sandboxFeed?.ClipStartMs??0,sandboxFeed?.ClipEndMs??match.DurationMs,life);
 }
 ClipPick PickOf(MatchMoment m,IReadOnlyList<ClipPick> kills)=>new(m.Player,ClipPlayerName(m.Player),m.StartMs,m.EndMs,sandboxFeed is null?m.Round:0,m.Kind switch{MomentKind.MultiKill=>m.Count>=5?"Ace":m.Count+" kills",MomentKind.FirstBlood=>"First blood",MomentKind.Clutch=>"Clutch",MomentKind.UltimateKill=>"Ultimate kill",MomentKind.HeadshotStreak=>m.Count+" headshots",MomentKind.Wallbang=>"Wallbang",MomentKind.SpikePlant=>"Spike plant",_=>"Spike defuse"},
  [..kills.Where(k=>k.Player==m.Player&&k.StartMs>=m.StartMs&&k.StartMs<=m.EndMs).Select(k=>k.StartMs)]);
 static string DisplayWeapon(string weapon)=>SceneActors.WeaponName(GeneralPovWeapon.EquipmentCode(weapon) is {Length:>0} code?code:weapon);
 internal async Task RenderClipsAsync(MatchMoment? only=null)
 {
  if(rendering||clipsRunning||!CommitEnvironmentEdits())return;StopPlayback();var source=ClipSource();if(source.Kills.Count==0&&source.Moments.Count==0){status.Text="This replay has no kills to make clips of.";return;}
  using var preparationPause=AutomaticReplayImport.PauseForRender();var pick=only is null?null:source.Moments.FirstOrDefault(p=>p.Player==only.Player&&p.StartMs==only.StartMs&&p.EndMs==only.EndMs);
  var dialog=new ClipsDialog(this,source,pick);if(NativePlacement.Offscreen){dialog.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;}
  if(dialog.ShowDialog()==true&&dialog.Result is { } request)await RenderClipsAsync(request);
 }
 bool clipsRunning;
 // The clips are rendered one after another with the project's own look, camera feel and render settings. Cancelling keeps the finished
 // ones; a clip that fails does not stop the rest. Everything changed for a clip is put back at the end.
 internal async Task<IReadOnlyList<string>> RenderClipsAsync(ClipsDialog.Request request)
 {
  if(rendering||clipsRunning||request.Clips.Length==0)return [];clipsRunning=true;
  var before=(Player:player,Actor:project.SelectedActorId,View:project.PlayerView,Curve:RenderSettings.TimeCurve,RenderSettings.Format,Size:(RenderSettings.ExportWidth,RenderSettings.ExportHeight),RenderSettings.CustomFrameRate,RenderSettings.Range,Quality:RenderSettings.ChosenQuality,RenderSettings.CustomSampleBudget,RenderSettings.MotionBlurSamples,RenderSettings.ShutterAngle);
  var watch=Stopwatch.StartNew();var files=new List<string>();var failed=new List<string>();string? problem=null,movie=null;var root="";var cancelled=false;
  try
  {
   request.Preset?.Use();var stamp=DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss",System.Globalization.CultureInfo.InvariantCulture);root=Path.Combine(RenderSettings.OutputFolder,ClipPlanner.FileName(project.Name)+" clips "+stamp);
   for(var i=0;i<request.Clips.Length;i++)
   {
    var clipPlan=request.Clips[i];
    if(sandboxFeed is { } sb)project.SelectedActorId=sb.Actors[clipPlan.Player].Id;else{player=clipPlan.Player;project.SelectedActorId=null;}
    project.PlayerView=CinePlayerView.Store((before.View??new()).With(request.View));RenderSettings.TimeCurve=request.SlowRecipe is { } recipe?clipPlan.KillsMs.Length>0?ClipPlanner.SlowKills(clipPlan.KillsMs,recipe):null:before.Curve;
    var file=await RenderSequenceAsync(false,request.Crosshair,new(clipPlan,i+1,request.Clips.Length,root));if(file is not null){files.Add(file);continue;}
    if(clipCancelled||!IsLoaded){cancelled=true;break;}failed.Add(clipPlan.Name);problem??=status.Text;if(files.Count==0&&failed.Count>=3)break;// the same fault every time
   }
   if(request.Join&&files.Count>1&&!cancelled)try{status.Text="Joining the clips…";movie=Path.Combine(root,ClipPlanner.FileName(project.Name)+" all clips"+Path.GetExtension(files[0]));await ClipMovie.JoinAsync(files,movie,CancellationToken.None);}catch(Exception error)when(error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){movie=null;problem??=error.Message;}
  }
  finally
  {
   player=before.Player;project.SelectedActorId=before.Actor;project.PlayerView=before.View;RenderSettings.TimeCurve=before.Curve;
   if(request.Preset is not null){RenderSettings.Format=before.Format;RenderSettings.SetSize(before.Size.ExportWidth,before.Size.ExportHeight);RenderSettings.CustomFrameRate=before.CustomFrameRate;RenderSettings.Range=before.Range;RenderSettings.Quality=before.Quality;RenderSettings.CustomSampleBudget=before.CustomSampleBudget;RenderSettings.MotionBlurSamples=before.MotionBlurSamples;RenderSettings.ShutterAngle=before.ShutterAngle;}
   clipsRunning=false;if(IsLoaded){LayoutViewport();Refresh();UpdateReadouts();}
  }
  if(files.Count>0)LastRenderPath=movie??files[^1];
  status.Text=(files.Count==0?"No clip was rendered.":$"{Plural(files.Count,"clip")} saved in {Format(watch.Elapsed)}: {root}")+(cancelled?" Cancelled; finished clips are kept.":failed.Count>0?$" {Plural(failed.Count,"clip")} failed.":"")+(problem is null?"":" "+problem);
  if(files.Count>0&&!cancelled&&RenderSettings.OpenFolderWhenDone)OpenFolder(movie??files[0]);return files;
 }
}
