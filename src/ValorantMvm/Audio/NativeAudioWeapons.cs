using System.Buffers.Binary;
using System.Text.Json;
namespace ValorantMvm;

// Gun fire. A replay records voice-line events but no gun audio, so these events are built from the recorded shots (gunfire.json) and a bank
// of the game's own fire sounds (source-weapon-audio). Timing is the recorded shot; variant choice and the distance curve are authored.
sealed partial class NativeReplayAudioSession
{
 internal int FamilyCount(AudioFamily family)=>events.Count(e=>e.Family==family);
 const double WeaponNearCm=600,WeaponFarCm=7000;
 static double WeaponDistanceGain(NativeAudioListenerContext context,AudioEvent e)
 {
  var ms=e.Start*1000d/48000;if(context.ListenerAtMs(ms) is not {} at||context.EmitterAtMs(e.Route.SpeakerActorGuid,ms) is not {} from)return 0;
  var x=at.X-from.X;var y=at.Y-from.Y;var z=at.Z-from.Z;var d=Math.Sqrt(x*x+y*y+z*z);if(!double.IsFinite(d))return 0;if(d>=WeaponFarCm)return 0;
  var fade=1-Math.Clamp((d-WeaponFarCm*.5)/(WeaponFarCm*.5),0,1);return WeaponNearCm/(WeaponNearCm+d)*fade;
 }
 static PcmClip ReadWeaponClip(string path)
 {
  var bytes=File.ReadAllBytes(path);if(bytes.Length<44||!bytes.AsSpan(0,4).SequenceEqual("RIFF"u8)||!bytes.AsSpan(8,4).SequenceEqual("WAVE"u8))throw Bad("Weapon clip is not a WAV: "+path);
  int rate=0,channels=0,offset=-1,count=0;
  for(long at=12;at+8<=bytes.Length;)
  {
   var n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)at+4));var data=at+8;if(n>bytes.Length-data)throw Bad("Weapon clip is truncated: "+path);var name=bytes.AsSpan((int)at,4);
   if(name.SequenceEqual("fmt "u8)){if(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data))!=3||BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+14))!=32)throw Bad("Weapon clip must be float32: "+path);channels=BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)data+2));rate=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan((int)data+4));}
   else if(name.SequenceEqual("data"u8)){offset=(int)data;count=(int)n;}
   at=data+n+(n&1);
  }
  if(offset<0||channels is <1 or >2||rate is <8000 or >192000||count==0)throw Bad("Weapon clip format is invalid: "+path);
  var samples=new float[count/4];for(var i=0;i<samples.Length;i++){var v=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset+i*4)));samples[i]=float.IsFinite(v)?v:0;}
  return new(samples,rate,channels);
 }
 // Adds one first-person and one third-person event per recorded shot of a weapon the bank has, and replaces the partial source-component
 // gun rows the replay's own session carries. Returns how many shots now sound.
 internal int AddWeaponShots(string bankFolder,string gunfirePath)
 {
  using var catalog=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(bankFolder,"catalog.json")));if(catalog.RootElement.GetProperty("schema").GetString()!="mvm-weapon-audio/1")throw Bad("Unknown weapon audio bank.");
  var bank=new Dictionary<string,(PcmClip[] First,PcmClip[] Third,double Gain)>(StringComparer.Ordinal);
  PcmClip[] Clips(JsonElement weapon,string side)=>weapon.TryGetProperty(side,out var list)?[..list.EnumerateArray().Select(c=>ReadWeaponClip(Path.Combine(bankFolder,c.GetString()!)))]:[];
  foreach(var weapon in catalog.RootElement.GetProperty("weapons").EnumerateObject())bank[weapon.Name]=(Clips(weapon.Value,"first"),Clips(weapon.Value,"third"),weapon.Value.TryGetProperty("gain",out var g)?g.GetDouble():1);
  using var fire=JsonDocument.Parse(File.ReadAllBytes(gunfirePath));var added=new List<AudioEvent>(events.Where(e=>e.Family!=AudioFamily.Weapons));var shots=0;var index=0;
  foreach(var shot in fire.RootElement.GetProperty("events").EnumerateArray())
  {
   index++;if(!shot.TryGetProperty("weapon",out var w)||w.GetString() is not {} name||!bank.TryGetValue(name,out var clips))continue;
   var start=checked(shot.GetProperty("t_ms").GetInt64()*TimelineSampleRate/1000);var guid=shot.GetProperty("shooter_guid").GetInt32();if(start<0||start>DurationFrames||guid<=0)continue;var any=false;
   if(clips.First.Length>0){added.Add(new("weapon-first-"+index,clips.First[index%clips.First.Length],start,null,0,false,clips.Gain,clips.Gain,1,new(guid,true,null,null,null,null),AudioFamily.Weapons));any=true;}
   if(clips.Third.Length>0){added.Add(new("weapon-third-"+index,clips.Third[index%clips.Third.Length],start,null,0,false,clips.Gain,clips.Gain,1,new(guid,false,null,null,null,null,ThirdPersonOnly:true),AudioFamily.Weapons,true));any=true;}
   if(any)shots++;
  }
  events=[..added.OrderBy(e=>e.Id,StringComparer.Ordinal)];return shots;
 }
}
