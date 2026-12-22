using System.Windows.Media;
using System.IO;
namespace ValorantMvm;

// WPF dispatcher-owned playback of the explicitly attached WAV recording, never a fake game-SFX channel.
// Update on transport changes and normal playhead ticks. Seek/pause/transport discontinuities do not retrigger old sounds.
sealed class ReplayAudioPreview:IDisposable
{
 MediaPlayer? player;ReplayAudioTrack? track;bool playing,playRequested,opened,disposed;long generation,lastMs=-1;double lastRate=1,durationMs;string? problem;long seekedAt=long.MinValue;
 internal string? Problem=>problem;
 internal bool IsPlaying=>playing;internal string? FilePath=>track?.FilePath;internal double PositionMsForChecks=>player?.Position.TotalMilliseconds??-1;
 internal void SetGain(double gain){if(track is null)return;track.Gain=Math.Clamp(gain,0,1);if(player is not null)player.Volume=track.Gain;}
 internal void SetTrack(ReplayAudioTrack? value)
 {
  ObjectDisposedException.ThrowIf(disposed,this);ReplayAudioTrack.Validate(value);generation++;ReleasePlayer();playing=false;playRequested=false;opened=false;lastMs=-1;durationMs=0;problem=null;track=value?.Copy();
  if(track is {Enabled:true} t)
  {
   try
   {
    using var wave=ReplayAudioWave.Open(t.FilePath);durationMs=wave.DurationSeconds*1000;
    var current=new MediaPlayer();var session=generation;player=current;
    current.MediaOpened+=(_,_)=>
    {
     if(disposed||session!=generation||!ReferenceEquals(player,current))return;
     opened=true;if(lastMs>=0)Update(playRequested,lastMs,lastRate,forceSeek:true);
     // WPF's native clock may advance after Open even without a controller Play request.
     if(!playRequested)current.Pause();
    };
    current.MediaFailed+=(_,e)=>
    {
     if(disposed||session!=generation||!ReferenceEquals(player,current))return;
     problem=e.ErrorException.Message;opened=false;playing=false;playRequested=false;
    };
    current.Volume=t.Gain;current.Open(new Uri(t.FilePath,UriKind.Absolute));current.Pause();
   }
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){generation++;ReleasePlayer();problem=e.Message;track=null;}
  }
 }
 internal void Update(bool transportPlaying,long replayTimeMs,double playbackRate,bool forceSeek=false)
 {
  ObjectDisposedException.ThrowIf(disposed,this);
  if(track is not {Enabled:true} t||!double.IsFinite(playbackRate)||playbackRate is <.1 or >4){Pause();return;}
  var positionMs=replayTimeMs-t.ReplayStartMs;
  if(positionMs<0||positionMs>=durationMs||!transportPlaying){Pause();if(positionMs>=0&&positionMs<durationMs&&opened&&player is { } paused&&(forceSeek||lastMs!=replayTimeMs)){paused.Position=TimeSpan.FromMilliseconds(positionMs);paused.Pause();}lastMs=replayTimeMs;lastRate=playbackRate;return;}
  playRequested=true;
  // A pending Open remembers transport intent but cannot start until this session's Opened callback.
  if(!opened||player is null){lastMs=replayTimeMs;lastRate=playbackRate;return;}
  // A seek reports its new position only a moment later, so drift is judged again after that; otherwise a slow PC would seek on every frame.
  var now=Environment.TickCount64;var discontinuity=forceSeek||!playing||lastMs>replayTimeMs||now-seekedAt>400&&Math.Abs(player.Position.TotalMilliseconds-positionMs)>140;
  if(opened&&discontinuity){player.Position=TimeSpan.FromMilliseconds(positionMs);seekedAt=now;}
  // A speed ramp changes the rate on every frame: small steps are left out, the position check above keeps the sound in place.
  if(discontinuity||Math.Abs(player.SpeedRatio/playbackRate-1)>.06)player.SpeedRatio=playbackRate;player.Volume=Math.Min(1,t.Gain);if(!playing){player.Play();playing=true;}
  lastMs=replayTimeMs;lastRate=playbackRate;
 }
 internal void Pause(){playRequested=false;player?.Pause();playing=false;}
 void ReleasePlayer(){var previous=player;player=null;if(previous is null)return;previous.Stop();previous.Close();}
 public void Dispose(){if(disposed)return;disposed=true;generation++;playing=false;playRequested=false;opened=false;ReleasePlayer();track=null;}
}
