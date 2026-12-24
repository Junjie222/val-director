using System.Globalization;
using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// How many of the recorded shots have a sound, and which guns have none.
sealed record GunSoundCoverage(int Shots,int Sounded,int Unplaced,IReadOnlyList<(string Gun,int Shots)> Missing)
{
 // Shots of a skin whose own sound is not prepared: the plain gun is heard instead.
 internal int Borrowed {get;init;}
 // Recorded shots that hit somebody, and how many of them the shooter hears.
 internal int Hits {get;init;}internal int HitsSounded {get;init;}
 static string N(int n)=>n.ToString("N0",CultureInfo.InvariantCulture);
 public override string ToString()=>$"Gun sounds: {N(Sounded)} of {N(Shots)} shots"+(Missing.Count==0?"":". No sound for "+string.Join(", ",Missing.Select(m=>$"{m.Gun} ({N(m.Shots)})")))+(Borrowed==0?"":$". {N(Borrowed)} of skins with the plain gun's sound")+(Unplaced==0?"":$". {N(Unplaced)} without a known shooter")+(Hits==0?"":$". Hits: {N(HitsSounded)} of {N(Hits)}");
}

// The fire sounds made on this PC from the installed game: catalog.json plus float32 WAV clips. They are looked up in the prepared sets
// (packs/audio/generated-<id>, or the sounds folder of packs/characters/generated-<id>), then beside the app. A set with the sounds of effects and skins
// comes before one of plain guns only, and the newest readable one first.
static class GunSoundBank
{
 internal const string Catalog="catalog.json",Schema="mvm-weapon-audio/1",AppFolder="source-weapon-audio",NotPrepared="Gun sounds are not prepared yet. You can attach your own audio file.";
 internal static string? Find(IEnumerable<string> packRoots,string appRoot)
 {
  var sets=new List<(string Folder,DateTime Time)>();
  foreach(var root in packRoots)foreach(var (kind,part) in new[]{("audio",""),(PreparedCharacters.Folder,"sounds")})
   try
   {
    var folder=new DirectoryInfo(Path.Combine(root,kind));if(!folder.Exists)continue;
    foreach(var set in folder.EnumerateDirectories("generated-*").Where(d=>(d.Attributes&FileAttributes.ReparsePoint)==0))
    {var file=new FileInfo(Path.Combine(set.FullName,part,Catalog));if(file.Exists)sets.Add((file.DirectoryName!,file.LastWriteTimeUtc));}
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){/* a pack root can disappear between scans */}
  return sets.OrderByDescending(s=>Wide(s.Folder)).ThenByDescending(s=>s.Time).ThenBy(s=>s.Folder,StringComparer.OrdinalIgnoreCase).Select(s=>s.Folder).Append(Path.Combine(appRoot,AppFolder)).FirstOrDefault(Usable);
 }
 static bool Wide(string folder)
 {
  try{var file=new FileInfo(Path.Combine(folder,Catalog));if(file.Length>16<<20)return false;using var document=JsonDocument.Parse(File.ReadAllBytes(file.FullName));return document.RootElement.TryGetProperty("effects",out var effects)&&effects.ValueKind==JsonValueKind.Object;}
  catch(Exception error)when(Expected(error)){return false;}
 }
 // The list can be read and at least one gun has a clip that exists.
 internal static bool Usable(string folder)
 {
  try
  {
   var path=Path.Combine(folder,Catalog);if(!File.Exists(path)||new FileInfo(path).Length>16<<20)return false;using var document=JsonDocument.Parse(File.ReadAllBytes(path));var root=document.RootElement;if(root.GetProperty("schema").GetString()!=Schema)return false;
   foreach(var gun in root.GetProperty("weapons").EnumerateObject())foreach(var side in new[]{"first","third"})
    if(gun.Value.ValueKind==JsonValueKind.Object&&gun.Value.TryGetProperty(side,out var list)&&list.ValueKind==JsonValueKind.Array)
     foreach(var clip in list.EnumerateArray())if(clip.ValueKind==JsonValueKind.String&&clip.GetString() is { Length: >0 } name&&!Path.IsPathRooted(name)&&File.Exists(Path.Combine(folder,name)))return true;
  }
  catch(Exception error)when(Expected(error)){}
  return false;
 }
 static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException or OverflowException;
 internal sealed record Sounds(NativeReplayAudioSession? Session,GunSoundCoverage? Guns,string? VoiceProblem,string? GunText);
 // Voice lines when they were prepared, and gun fire on every replay with recorded shots. Neither stops the other, and neither stops the Studio.
 // `more` adds reloads and footsteps; each is on its own too, and says how many of them have a sound.
 internal static Sounds Load(Func<NativeReplayAudioSession>? voices,string replaySha,string build,long durationMs,string gunfirePath,Func<string?> bank,params Func<NativeReplayAudioSession,string,IEnumerable<ActionCoverage>>[] more)
 {
  NativeReplayAudioSession? session=null;string? voiceProblem=null;
  if(voices is not null)try{session=voices();}catch(Exception error)when(Expected(error)){voiceProblem=error.Message;}
  try
  {
   if(!File.Exists(gunfirePath))return new(session,null,voiceProblem,null);
   if(bank() is not { } folder)return new(session,null,voiceProblem,NotPrepared);
   var target=session??NativeReplayAudioSession.ForShots(replaySha,build,durationMs);var guns=target.AddWeaponShots(folder,gunfirePath);
   var text=new List<string>{guns.ToString()};
   foreach(var add in more)try{text.AddRange(add(target,folder).Where(c=>c.Total>0).Select(c=>c.ToString()));}catch(Exception error)when(Expected(error)){text.Add(error.Message);}
   return new(target.PlayableEventCount>0?target:session,guns,voiceProblem,string.Join("\n",text));
  }
  catch(Exception error)when(Expected(error)){return new(session,null,voiceProblem,"Gun sounds could not be used: "+error.Message);}
 }
}
