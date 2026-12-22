using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace ValorantMvm;

// Overlays page > Music: the song under the edit, where it starts and how loud it and the game are.
sealed class MusicPanel:StackPanel
{
 readonly Button choose;readonly UniformGridHost here;readonly ValueField start=new("MusicStart",0,86_400,.1,2,"s"){DragUnitsPerPixel=.05},from=new("MusicFrom",0,MediaDecode.MaxSeconds,.1,2,"s"){DragUnitsPerPixel=.02},volume=new("MusicVolume",0,100,1,0,"%"),game=new("MusicGameVolume",0,100,1,0,"%");
 readonly Func<CineMusic?> get;readonly Action<CineMusic?,string,object?> change;bool syncing;
 sealed class UniformGridHost:StackPanel{}
 internal MusicPanel(Func<CineMusic?> get,Action<CineMusic?,string,object?> change,Action<object> cancel,Action pick,Func<long> playhead,Func<long> workArea)
 {
  this.get=get;this.change=change;Name="MusicPanel";var body=Props.Section(this,"Music",false,"MusicSection",()=>get()?.Name??"None",()=>Set(_=>null,"Song removed."),()=>get() is not null);
  choose=Props.Command("Choose a song…","MusicChoose",pick,"An MP3, M4A, FLAC or WAV file under the replay's sounds, in playback and in every movie");choose.HorizontalContentAlignment=HorizontalAlignment.Left;Props.Row(body,"Song",choose);
  here=new();body.Children.Add(here);Slider(here,"Starts at",start,(m,v)=>m with{StartMs=(long)Math.Round(v*1000)},"Song start moved.","Replay time at which the song comes in; or drag it on the timeline");
  Props.Buttons(here,Props.Command("At playhead","MusicAtPlayhead",()=>Set(m=>m with{StartMs=playhead()},"The song starts at the playhead.")),Props.Command("At work area","MusicAtWorkArea",()=>Set(m=>m with{StartMs=workArea()},"The song starts with the work area.")));
  Slider(here,"Song from",from,(m,v)=>m with{SongSeconds=v},"Song trimmed.","Skips this much of the song, for example its intro");Slider(here,"Music volume",volume,(m,v)=>m with{Volume=v/100},"Music volume changed.");Slider(here,"Game volume",game,(m,v)=>m with{GameVolume=v/100},"Game volume under the song changed.","The replay's sounds while there is a song");
  Props.Buttons(here,Props.Command("Remove song","MusicRemove",()=>Set(_=>null,"Song removed.")));
  void Slider(Panel parent,string label,ValueField field,Func<CineMusic,double,CineMusic> with,string note,string? tip=null){field.ValueChanged+=v=>Set(m=>with(m,Math.Round(v,4)),note,field.DragGesture);field.DragCancelled+=t=>cancel(t);Props.Row(parent,label,field,tip);}
  Sync();
 }
 void Set(Func<CineMusic,CineMusic?> edit,string note,object? gesture=null){if(!syncing&&get() is { } before&&edit(before) is var after&&after!=before)change(after,note,gesture);}
 internal void Sync()
 {
  syncing=true;try{var m=get();choose.Content=m?.Name??"Choose a song…";here.Visibility=m is null?Visibility.Collapsed:Visibility.Visible;if(m is not null){start.SetValue(m.StartMs/1000d);from.SetValue(m.SongSeconds);volume.SetValue(m.Volume*100);game.SetValue(m.GameVolume*100);}}finally{syncing=false;}Props.RefreshHeaders(this);
 }
}

sealed partial class StudioWindow
{
 MusicPanel? musicPanel;MusicFile? musicFile;readonly ReplayAudioPreview musicPreview=new();CancellationTokenSource? musicLoading;MovieTime musicTime=new(null,null);string? musicProblem;
 internal MusicFile? MusicFileForChecks=>musicFile;internal ReplayAudioPreview MusicPreviewForChecks=>musicPreview;internal CineMusic? Music=>project.Music;
 void BuildMusic(Panel page)
 {
  musicPanel=new(()=>Music,(v,note,g)=>Act(()=>SetMusic(v,note,g)),t=>{sceneKeys.CancelGesture(t);musicPanel?.Sync();},()=>Act(ChooseMusic),()=>time,()=>seq.WorkArea.StartMs);page.Children.Add(musicPanel);
 }
 void WireMusic()
 {
  seq.MusicMoved+=at=>Act(()=>{if(Music is { } m)SetMusic(m with{StartMs=at},"The song starts at "+Clock(at)+".");});
  seq.MusicMenu=at=>
  {
   if(Music is not { } m)return null;var menu=new ContextMenu{PlacementTarget=seq};void Add(string title,Action run){var item=new MenuItem{Header=title};item.Click+=(s,e)=>Act(run);menu.Items.Add(item);}
   Add("Start here ("+Clock(at)+")",()=>SetMusic(m with{StartMs=at},"The song starts at "+Clock(at)+"."));Add("Start at the playhead",()=>SetMusic(m with{StartMs=time},"The song starts at the playhead."));Add("Start with the work area",()=>SetMusic(m with{StartMs=seq.WorkArea.StartMs},"The song starts with the work area."));
   menu.Items.Add(new Separator());Add("Volume and trim…",()=>ShowPropertySection("overlays"));Add("Choose another song…",ChooseMusic);Add("Remove song",()=>SetMusic(null,"Song removed."));return menu;
  };
 }
 void ChooseMusic()
 {
  if(rendering)return;var picker=new Microsoft.Win32.OpenFileDialog{Title="Choose a song",Filter="Music (*.mp3;*.m4a;*.aac;*.flac;*.wav;*.wma)|*.mp3;*.m4a;*.aac;*.flac;*.wav;*.wma|All files|*.*"};if(picker.ShowDialog(this)==true)UseSong(picker.FileName).Forget(this);
 }
 // A new song starts with the work area unless there was one already, which it replaces in its place.
 internal async Task UseSong(string path)
 {
  if(rendering)return;path=Path.GetFullPath(path);status.Text="Reading "+Path.GetFileName(path)+"…";
  try
  {
   var file=await Task.Run(()=>MusicFile.Load(path,null));if(rendering)return;var next=(Music??new CineMusic{StartMs=seq.WorkArea.StartMs}) with{FilePath=path,Sha256=file.Sha256,SongSeconds=0};musicLoading?.Cancel();musicFile=file;musicProblem=null;SetMusic(next,"Song: "+next.Name+".");
  }
  catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException){status.Text=error.Message;status.ToolTip=error.ToString();}
 }
 internal void SetMusic(CineMusic? value,string note,object? gesture=null)
 {
  if(rendering||value==Music)return;value?.Validate();sceneKeys.ChangeValue(new MusicState(Music),new MusicState(value),s=>StoreMusic(s.Song),note,gesture);
 }
 readonly record struct MusicState(CineMusic? Song);
 void StoreMusic(CineMusic? value){project.Music=value;dirty=true;SyncMusic();}
 // Brings the timeline, the panel and playback in line with the project's song, reading the file when it is another one.
 void SyncMusic()
 {
  var m=Music;musicTime=new(RenderSettings.TimeCurve,RenderSettings.Freezes,TimeCurve.Active(RenderSettings.TimeCurve)?1:RenderSettings.Speed);musicPanel?.Sync();
  if(m is null){musicLoading?.Cancel();musicFile=null;musicProblem=null;}
  else if(musicFile is null||musicFile.Source!=m.FilePath||m.Sha256 is { } sha&&musicFile.Sha256!=sha)
  {
   musicFile=null;musicProblem=null;musicLoading?.Cancel();var cancel=musicLoading=new();
   async Task Read(){try{var file=await Task.Run(()=>MusicFile.Load(m.FilePath,m.Sha256,cancel.Token),cancel.Token);if(cancel.IsCancellationRequested)return;musicFile=file;}catch(OperationCanceledException){return;}catch(Exception error){if(cancel.IsCancellationRequested)return;musicProblem=error.Message;status.Text="Music: "+error.Message;}ShowMusic();}
   Read().Forget(this);
  }
  ShowMusic();
 }
 void ShowMusic()
 {
  seq.SetMusic(Music,musicFile,musicTime,musicProblem);var track=Music is { } m&&musicFile is { } file?new ReplayAudioTrack{FilePath=file.Wave,Gain=m.Volume}:null;if(track?.FilePath!=musicPreview.FilePath)musicPreview.SetTrack(track);else if(track is not null)musicPreview.SetGain(track.Gain);
  audioPreview.SetGain((project.Audio?.Gain??1)*GameVolume);UpdateAudioPreview(playing&&!rendering,time,speed,forceSeek:true,resetListenerEpoch:false);
 }
 double GameVolume=>Music?.GameVolume??1;
 // The song is heard while playback runs as the movie will: the project's own speed, with its ramps. At any other speed it would not fit the picture.
 void UpdateMusicPreview(bool transportPlaying,long ms,double transport,bool forceSeek)
 {
  if(musicFile is null||Music is not { } m){musicPreview.Pause();return;}var ramps=TimeCurve.Active(RenderSettings.TimeCurve);var fits=movie is null?!MovieClock.Wanted(RenderSettings.TimeCurve,RenderSettings.Freezes)&&Math.Abs(transport-RenderSettings.Speed)<1e-6:transport==1&&(ramps||RenderSettings.Speed==1);
  var stop=transportPlaying&&playing?movie?.Current:null;musicPreview.Update(transportPlaying&&fits,(long)Math.Round(musicTime.Song(m,stop is {Freeze:null} s?s.ReplayMs:ms,stop is {Freeze:{ } held} h?h.Hold*held.Seconds:0)*1000),1,forceSeek);
 }
}
