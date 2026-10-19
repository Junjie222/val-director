using System.Windows.Media;
using System.IO;
namespace ValorantMvm;

// WPF dispatcher-owned playback of the explicitly attached WAV recording, never a fake game-SFX channel.
// Update on transport changes and normal playhead ticks. Seek/pause/transport discontinuities do not retrigger old sounds.
sealed class ReplayAudioPreview:IDisposable
{
 readonly MediaPlayer player=new();ReplayAudioTrack? track;bool playing,opened,disposed;long lastMs=-1;double lastRate=1,durationMs;string? problem;
 internal string? Problem=>problem;
 internal bool IsPlaying=>playing;
 internal ReplayAudioPreview()
 {
  player.MediaOpened+=(_,_)=>
  {
   opened=true;
   if(track is { } t&&lastMs>=t.ReplayStartMs){player.Position=TimeSpan.FromMilliseconds(lastMs-t.ReplayStartMs);player.SpeedRatio=lastRate;if(playing)player.Play();}
  };
  player.MediaFailed+=(_,e)=>{problem=e.ErrorException.Message;opened=false;playing=false;};
 }
 internal void SetTrack(ReplayAudioTrack? value)
 {
  ObjectDisposedException.ThrowIf(disposed,this);ReplayAudioTrack.Validate(value);player.Stop();player.Close();playing=false;opened=false;lastMs=-1;problem=null;track=value?.Copy();
  if(track is {Enabled:true} t)
  {try{using var wave=ReplayAudioWave.Open(t.FilePath);durationMs=wave.DurationSeconds*1000;player.Open(new Uri(t.FilePath,UriKind.Absolute));player.Volume=t.Gain;}catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){problem=e.Message;track=null;}}
 }
 internal void Update(bool transportPlaying,long replayTimeMs,double playbackRate,bool forceSeek=false)
 {
  ObjectDisposedException.ThrowIf(disposed,this);
  if(track is not {Enabled:true} t||!double.IsFinite(playbackRate)||playbackRate is <.1 or >4){Pause();return;}
  var positionMs=replayTimeMs-t.ReplayStartMs;
  if(positionMs<0||positionMs>=durationMs||!transportPlaying){Pause();if(positionMs>=0&&positionMs<durationMs&&opened&&(forceSeek||lastMs!=replayTimeMs))player.Position=TimeSpan.FromMilliseconds(positionMs);lastMs=replayTimeMs;lastRate=playbackRate;return;}
  var discontinuity=forceSeek||!playing||lastMs>replayTimeMs||Math.Abs(lastRate-playbackRate)>.0001||Math.Abs(player.Position.TotalMilliseconds-positionMs)>140;
  if(opened&&discontinuity)player.Position=TimeSpan.FromMilliseconds(positionMs);
  player.SpeedRatio=playbackRate;player.Volume=Math.Min(1,t.Gain);if(!playing){player.Play();playing=true;}
  lastMs=replayTimeMs;lastRate=playbackRate;
 }
 internal void Pause(){if(playing)player.Pause();playing=false;}
 public void Dispose(){if(disposed)return;disposed=true;player.Stop();player.Close();track=null;}
}
