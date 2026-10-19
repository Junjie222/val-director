using System.Security.Cryptography;
using System.IO;
namespace ValorantMvm;

// An optional recording/soundtrack supplied by the user. This is not reconstructed native replay SFX.
// Source sample zero belongs at ReplayStartMs. A negative offset permits a recording begun before the replay.
sealed class ReplayAudioTrack
{
 public string FilePath {get;set;}="";
 public long ReplayStartMs {get;set;}
 public double Gain {get;set;}=1;
 public bool Enabled {get;set;}=true;
 public string? Sha256 {get;set;}
 public ReplayAudioTrack Copy()=>new(){FilePath=FilePath,ReplayStartMs=ReplayStartMs,Gain=Gain,Enabled=Enabled,Sha256=Sha256};
 public static void Validate(ReplayAudioTrack? track)
 {
  if(track is null)return;
  if(string.IsNullOrWhiteSpace(track.FilePath)||track.FilePath.Length>2048||!Path.IsPathFullyQualified(track.FilePath)||track.FilePath.Any(char.IsControl))throw new InvalidDataException("Choose a WAV audio file using its full path.");
  if(track.ReplayStartMs is < -86_400_000 or >86_400_000)throw new InvalidDataException("The audio start must be within one day of the replay.");
  if(!double.IsFinite(track.Gain)||track.Gain is <0 or >1)throw new InvalidDataException("Audio volume must be between 0% and 100%.");
  if(track.Sha256 is { } sha&&(sha.Length!=64||!sha.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')))throw new InvalidDataException("The audio file identity is invalid.");
 }
 public static ReplayAudioTrack FromWaveFile(string path,long replayStartMs=0)
 {
  path=Path.GetFullPath(path);using var wave=ReplayAudioWave.Open(path);
  using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  return new(){FilePath=path,ReplayStartMs=replayStartMs,Sha256=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()};
 }
}
