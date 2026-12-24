using System.Buffers.Binary;
using System.Text.Json;
namespace ValorantMvm;

// Gun fire. A replay records no gun audio, so these events are built from the recorded shots (gunfire.json) and a bank of the game's own
// fire sounds (GunSoundBank). Timing is the recorded shot; variant choice, the distance curve and left/right are authored.
sealed partial class NativeReplayAudioSession
{
 internal const string ShotsPolicyId="recorded_shots_v1";const int MaxGunfireBytes=64<<20;const long MaxWeaponPcmBytes=512L<<20;const int BurstGapMs=150;
 internal string WeaponBankSha256 {get;private set;}="";internal string GunfireSha256 {get;private set;}="";
 internal int FamilyCount(AudioFamily family)=>events.Count(e=>e.Family==family);
 internal int VoiceEventCount=>FamilyCount(AudioFamily.Agents)+FamilyCount(AudioFamily.Abilities);
 const double WeaponNearCm=600,WeaponFarCm=7000,PanWidth=.8,PanNearCm=150;
 // A sound that goes on follows both the player and the listener: its loudness is read every step of the match time and runs straight in between, so a
 // block of any size gives the same mix.
 const int FollowStepMs=50;static bool Follows(AudioEvent e)=>e.Loop&&e.FarCm>0;
 // Loudness and side as the listener stood when the sound began: they stay the same until its end. Without a known view direction both sides are equal.
 static (double Left,double Right) WeaponPlacement(NativeAudioListenerContext context,AudioEvent e,double startMs)
 {
  if(context.ListenerAtMs(startMs) is not {} at)return default;
  if(e.Route.At is not { } from){if(context.EmitterAtMs(e.Route.SpeakerActorGuid,startMs) is not {} body)return default;from=(body.X,body.Y,body.Z);}
  var x=from.X-at.X;var y=from.Y-at.Y;var z=from.Z-at.Z;var d=Math.Sqrt(x*x+y*y+z*z);if(!double.IsFinite(d)||d>=e.FarCm)return default;
  var fade=1-Math.Clamp((d-e.FarCm*.5)/(e.FarCm*.5),0,1);var gain=WeaponNearCm/(WeaponNearCm+d)*fade;var flat=Math.Sqrt(x*x+y*y);if(!double.IsFinite(at.YawDeg)||flat<1e-6)return(gain,gain);
  // The camera's right is (cos yaw, -sin yaw), see NativeStage.CameraBasis. Equal power: the middle keeps both sides at 1.
  var yaw=at.YawDeg*Math.PI/180;var side=(x*Math.Cos(yaw)-y*Math.Sin(yaw))/d*PanWidth*(flat/(flat+PanNearCm));var angle=(side+1)*Math.PI/4;
  return(gain*Math.Sqrt(2)*Math.Cos(angle),gain*Math.Sqrt(2)*Math.Sin(angle));
 }
 // A replay without prepared voice lines: the match length at 48 kHz and no events until its shots are added.
 internal static NativeReplayAudioSession ForShots(string replaySha256,string build,long durationMs)
 {
  if(durationMs is <1 or >86_400_000)throw Bad("The replay length is invalid.");return new(Pin(replaySha256),build,durationMs);
 }
 NativeReplayAudioSession(string sha,string build,long durationMs)
 {
  ReplaySha256=sha;ReplayBuild=build;TimelineSampleRate=48_000;DurationFrames=checked(durationMs*48);ResolutionPolicyId=ListenerPolicyId=ShotsPolicyId;
  ManifestSha256=Hash(System.Text.Encoding.UTF8.GetBytes(string.Join("|",ShotsPolicyId,sha,build,durationMs)));BankSha256=CapturedEventsSha256="";events=[];diagnostics=[];
 }
 static PcmClip ReadWeaponClip(string path)
 {
  var bytes=ReadBytes(path,MaxClipBytes,default);if(bytes.Length<44||!bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)||!bytes.AsSpan(8,4).SequenceEqual("WAVE"u8))throw Bad("Weapon clip is not a WAV: "+Path.GetFileName(path));
  int rate=0,channels=0,offset=-1,count=0;
  for(long at=12;at+8<=bytes.Length;)
  {
   var n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at+4));var data=at+8;if(n>bytes.Length-data)throw Bad("Weapon clip is truncated: "+Path.GetFileName(path));var name=bytes.AsSpan((int)at,4);
   if(name.SequenceEqual("fmt "u8)){if(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data))!=3||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+14))!=32)throw Bad("Weapon clip must be float32: "+Path.GetFileName(path));channels=BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+2));rate=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)data+4));}
   else if(name.SequenceEqual("data"u8)){offset=(int)data;count=(int)n;}
   at=data+n+(n&1);
  }
  if(offset<0||channels is <1 or >2||rate is <8000 or >192000||count<channels*4)throw Bad("Weapon clip format is invalid: "+Path.GetFileName(path));
  var samples=new float[count/4];for(var i=0;i<samples.Length;i++){var v=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset+i*4)));samples[i]=float.IsFinite(v)?v:0;}
  return new(samples,rate,channels);
 }
 sealed record GunClips(PcmClip[] First,PcmClip[] Third,double Gain,bool Burst);
 // The prepared bank: its list, and the clips that were asked for, each read once.
 sealed class Bank(string folder,JsonElement catalog,string sha256)
 {
  readonly Dictionary<string,GunClips?> found=new(StringComparer.Ordinal);readonly Dictionary<string,PcmClip> read=new(StringComparer.OrdinalIgnoreCase);long pcm;bool small;
  internal string Folder=>folder;internal string Sha256=>sha256;internal JsonElement Catalog=>catalog;
  // The clips at a place of the list, for example weapons, Vandal, modes, alternate. Null when there are none or they cannot be read.
  internal GunClips? Find(params string[] place)
  {
   var key=string.Join('\n',place);if(!found.TryGetValue(key,out var clips))found[key]=clips=Load(place);return clips;
  }
  // Whether the list names something at this place, readable or not.
  internal bool Lists(params string[] place){var from=catalog;foreach(var name in place)if(from.ValueKind!=JsonValueKind.Object||!from.TryGetProperty(name,out from))return false;return true;}
  // The same for effects and skins, of which a match has many: they are kept in half the memory.
  internal GunClips? FindSmall(params string[] place){small=true;try{return Find(place);}finally{small=false;}}
  GunClips? Load(string[] place)
  {
   try
   {
    var from=catalog;foreach(var name in place)if(from.ValueKind!=JsonValueKind.Object||!from.TryGetProperty(name,out from))return null;if(from.ValueKind!=JsonValueKind.Object)return null;
    var gain=from.TryGetProperty("gain",out var g)?g.GetDouble():1;if(!double.IsFinite(gain)||gain is <0 or >16)throw Bad("Weapon clip gain is invalid.");
    var clips=new GunClips(Clips(from,"first"),Clips(from,"third"),gain,from.TryGetProperty("burst",out var burst)&&burst.GetBoolean());return clips.First.Length+clips.Third.Length>0?clips:null;
   }
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException or OverflowException){return null;}
  }
  PcmClip[] Clips(JsonElement from,string side)=>from.TryGetProperty(side,out var list)?[..list.EnumerateArray().Select(c=>Clip(c.GetString()??""))]:[];
  PcmClip Clip(string path)
  {
   var full=Inside(folder,path);if(read.TryGetValue(full,out var known))return known;
   var clip=ReadWeaponClip(full);if(small)clip=clip.Pack();pcm+=clip.Frames*clip.Channels*(small?2:4);if(pcm>MaxWeaponPcmBytes)throw Bad("The gun sounds are too large.");return read[full]=clip;
  }
 }
 Bank? opened;
 Bank OpenBank(string folder)
 {
  if(opened?.Folder==folder)return opened;var bytes=ReadBytes(Path.Combine(folder,GunSoundBank.Catalog),MaxJsonBytes,default);var catalog=Json(bytes);if(Text(catalog,"schema")!=GunSoundBank.Schema)throw Bad("Unknown weapon audio bank.");
  if(catalog.GetProperty("weapons").ValueKind!=JsonValueKind.Object)throw Bad("The gun sounds have no list of guns.");return opened=new(folder,catalog,Hash(bytes));
 }
 // Adds one first-person and one third-person event per recorded shot of a gun the bank has, and replaces the partial source-component gun rows the
 // replay's own session carries. Only the guns that fire are read; one whose clips are missing or damaged is named instead of stopping the rest.
 // A weapon may hold "modes": clips for a fire effect class or a fire mode. A mode marked "burst" has the whole burst in one clip.
 internal GunSoundCoverage AddWeaponShots(string bankFolder,string gunfirePath)
 {
  try{return AddWeaponShotsCore(bankFolder,gunfirePath);}
  catch(Exception e)when(e is JsonException or KeyNotFoundException or FormatException or OverflowException or InvalidOperationException or ArgumentException){throw new InvalidDataException("The gun sounds or the recorded shots could not be read.",e);}
 }
 GunSoundCoverage AddWeaponShotsCore(string bankFolder,string gunfirePath)
 {
  var sounds=OpenBank(bankFolder);var gunfireBytes=ReadBytes(gunfirePath,MaxGunfireBytes,default);using var fire=JsonDocument.Parse(gunfireBytes);
  GunClips? Find(string gun,string mode)=>mode.Length>0?sounds.Find("weapons",gun,"modes",mode):sounds.Find("weapons",gun);
  static string Field(JsonElement shot,string name)=>shot.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
  var added=new List<AudioEvent>();var missing=new Dictionary<string,int>(StringComparer.Ordinal);var bursts=new Dictionary<(int Shooter,string Gun),long>();int total=0,sounded=0,unplaced=0,borrowed=0,hits=0,hitsSounded=0;
  foreach(var shot in fire.RootElement.GetProperty("events").EnumerateArray())
  {
   total++;var gun=Field(shot,"weapon");var ms=shot.GetProperty("t_ms").GetInt64();var guid=shot.TryGetProperty("shooter_guid",out var id)&&id.ValueKind==JsonValueKind.Number?id.GetInt32():0;
   var effect=Field(shot,"effect_class");var mode=Field(shot,"fire_mode");var hit=HitKind(shot);if(hit is not null)hits++;
   // Only the shooter hears that a shot hit, once for all its pellets. The replay says where it hit, and the game has one sound for the head and one for the rest.
   if(hit is not null&&guid>0&&ms>=0&&ms*TimelineSampleRate/1000<=DurationFrames&&sounds.Find("hits",hit) is { First.Length:>0 } confirm)
   {hitsSounded++;added.Add(new("hit-"+total,confirm.First[total%confirm.First.Length],ms*TimelineSampleRate/1000,null,0,false,confirm.Gain,confirm.Gain,1,new(guid,true,null,null,null,null),AudioFamily.Weapons));}
   var own=effect.Length>0?Find(gun,effect)??Find(gun,ClassPackage(effect)):null;var clips=own??(mode.Length>0?Find(gun,mode):null)??Find(gun,"");
   if(clips is null){var name=gun.Length>0?gun:"unknown gun";missing[name]=missing.GetValueOrDefault(name)+1;continue;}
   var start=checked(ms*TimelineSampleRate/1000);if(start<0||start>DurationFrames||guid<=0){unplaced++;continue;}
   sounded++;if(own is null&&IsSkinShot(effect))borrowed++;
   if(clips.Burst){var again=bursts.TryGetValue((guid,gun),out var last)&&ms-last is >=0 and <BurstGapMs;bursts[(guid,gun)]=ms;if(again)continue;}
   if(clips.First.Length>0)added.Add(new("weapon-first-"+total,clips.First[total%clips.First.Length],start,null,0,false,clips.Gain,clips.Gain,1,new(guid,true,null,null,null,null),AudioFamily.Weapons));
   if(clips.Third.Length>0)added.Add(new("weapon-third-"+total,clips.Third[total%clips.Third.Length],start,null,0,false,clips.Gain,clips.Gain,1,new(guid,false,null,null,null,null,ThirdPersonOnly:true),AudioFamily.Weapons,WeaponFarCm));
  }
  if(added.Count>0){SetEvents(events.Where(e=>e.Family!=AudioFamily.Weapons).Concat(added));WeaponBankSha256=sounds.Sha256;GunfireSha256=Hash(gunfireBytes);if(ResolutionPolicyId==ShotsPolicyId){BankSha256=WeaponBankSha256;CapturedEventsSha256=GunfireSha256;}}
  return new(total,sounded,unplaced,[..missing.OrderByDescending(m=>m.Value).ThenBy(m=>m.Key,StringComparer.Ordinal).Select(m=>(m.Key,m.Value))]){Borrowed=borrowed,Hits=hits,HitsSounded=hitsSounded};
 }
 // The strongest hit of a shot on a player: headshot, or body for every other place. Null when it hit nobody.
 static string? HitKind(JsonElement shot)
 {
  string? kind=null;if(!shot.TryGetProperty("impacts",out var impacts)||impacts.ValueKind!=JsonValueKind.Array)return null;
  foreach(var impact in impacts.EnumerateArray())if(impact.ValueKind==JsonValueKind.Object&&impact.TryGetProperty("regional",out var place)&&place.ValueKind==JsonValueKind.String){if(place.GetString()=="headshot")return "headshot";kind="body";}
  return kind;
 }
 // A skin brings its own fire effects in a folder below its gun: /Game/Equippables/Guns/<kind>/<gun>/<skin>/. S0 is the plain gun itself.
 internal static bool IsSkinShot(string effect)=>effect.StartsWith("/Game/Equippables/Guns/",StringComparison.OrdinalIgnoreCase)&&effect.Split('/') is { Length: >7 } parts&&!parts[6].Equals("S0",StringComparison.OrdinalIgnoreCase);
}
