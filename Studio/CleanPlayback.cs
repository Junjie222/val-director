using System.Text.Json;
namespace ValorantMvm;
// Clean playback: while Play cinematic runs (playing and following the active campath from its first key) the studio hides its editor
// overlays: campath lines and key frames, player tags, the scene-object gizmo, the focus aid, the mode chip, the crosshair, the pivot
// marker and a notification still fading from before Play. The overlay settings themselves never change, so a pause, Stop or the
// campath's end shows exactly what the settings say, including a change made mid-cinematic. Exports never contain these overlays.
// The side panels stay: the existing hide-UI mode (Tab) also enters fly mode in the Shot camera and resizes the viewport, which would
// change the playing view. MVM_CLEAN_PLAYBACK_OFF=1 keeps every overlay.
static class CleanPlayback
{
 internal static bool? EnvironmentOffForChecks;
 static readonly bool environmentOff=EnvironmentOff(Environment.GetEnvironmentVariable);
 internal static bool EnvironmentOff(Func<string,string?> env)=>env("MVM_CLEAN_PLAYBACK_OFF")=="1";
 internal static bool Off=>EnvironmentOffForChecks??environmentOff;
 public static bool Active(bool autoHide,bool playing,bool pathPlayback,bool rendering)=>autoHide&&!Off&&playing&&pathPlayback&&!rendering;
}
// Per-user Studio settings (not project content, so projects stay byte-identical): studio-preferences.json beside keybinds.json, which
// also gives off-screen checks their throwaway folder. No file or an unusable one means the defaults; an unusable file is left as it is.
static class StudioPreferences
{
 public const string Format="mvm-studio-preferences";public const int Version=1;const string AutoHideKey="autoHideOverlaysInCinematic";const int MaxBytes=64*1024;
 static string? loadedFrom;static bool autoHide=true;
 internal static string? LoadWarning{get;private set;}
 public static string FilePath=>Path.Combine(Keybinds.StorageFolder,"studio-preferences.json");
 public static bool AutoHideOverlaysInCinematic{get{Ensure();return autoHide;}}
 static void Ensure(){if(loadedFrom!=FilePath)Load();}
 public static void Load()
 {
  var path=FilePath;loadedFrom=path;LoadWarning=null;autoHide=true;
  try{if(File.Exists(path)){var info=new FileInfo(path);if(info.Length>MaxBytes)throw new InvalidDataException("it is larger than 64 KiB");autoHide=Parse(File.ReadAllBytes(path));}}
  catch(InvalidDataException error){LoadWarning=$"studio-preferences.json could not be used ({error.Message}); the defaults are in use and the file was left as it is.";}
  catch(Exception error) when (error is IOException or UnauthorizedAccessException){LoadWarning=$"studio-preferences.json could not be read ({error.Message}); the defaults are in use.";}
 }
 // Returns null when saved, else why not (the value still applies for this session).
 public static string? SetAutoHideOverlaysInCinematic(bool value)
 {
  Ensure();autoHide=value;var path=FilePath;var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try
  {
   Directory.CreateDirectory(Keybinds.StorageFolder);
   using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(Serialize(value));stream.Flush(true);}
   File.Move(temp,path,true);LoadWarning=null;return null;
  }
  catch(Exception error) when (error is IOException or UnauthorizedAccessException){return error.Message;}
  finally{try{if(File.Exists(temp))File.Delete(temp);}catch(Exception error) when (error is IOException or UnauthorizedAccessException){}}
 }
 internal static byte[] Serialize(bool autoHide)
 {
  using var buffer=new MemoryStream();
  using(var w=new Utf8JsonWriter(buffer,new JsonWriterOptions{Indented=true})){w.WriteStartObject();w.WriteString("format",Format);w.WriteNumber("version",Version);w.WriteBoolean(AutoHideKey,autoHide);w.WriteEndObject();}
  return buffer.ToArray();
 }
 internal static bool Parse(byte[] bytes)
 {
  try
  {
   using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("it is not a JSON object");
   if(!root.TryGetProperty("format",out var f)||f.ValueKind!=JsonValueKind.String||f.GetString()!=Format)throw new InvalidDataException("its format is not "+Format);
   if(!root.TryGetProperty("version",out var v)||v.ValueKind!=JsonValueKind.Number||!v.TryGetInt32(out var version)||version!=Version)throw new InvalidDataException("its version is not "+Version);
   if(!root.TryGetProperty(AutoHideKey,out var a))return true;
   return a.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw new InvalidDataException(AutoHideKey+" is not true or false")};
  }
  catch(JsonException error){throw new InvalidDataException("it is not valid JSON: "+error.Message.TrimEnd('.'));}
 }
}
