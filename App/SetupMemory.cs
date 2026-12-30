using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace ValorantMvm;

// What Setup already found to be right, so opening the page does not read every file and start Blender again. A finding holds only while
// each file it was about keeps its size and date; Check again never uses it, and neither does the work itself: reading a match and
// rendering with Blender make their own full checks every time. Only good results are kept.
sealed class SetupMemory(string? file)
{
 internal sealed record Finding(string Stamp,string Explanation,string Diagnostics);
 readonly Dictionary<string,Finding> known=Load(file);
 static Dictionary<string,Finding> Load(string? file)
 {
  try{if(file is null||!File.Exists(file)||new FileInfo(file).Length>64*1024)return[];return JsonSerializer.Deserialize<Dictionary<string,Finding>>(File.ReadAllText(file))??[];}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){return[];}
 }
 internal Finding? For(string feature,string? stamp)=>stamp is not null&&known.TryGetValue(feature,out var finding)&&finding is not null&&finding.Stamp==stamp&&finding.Explanation is not null&&finding.Diagnostics is not null?finding:null;
 internal void Keep(string feature,string? stamp,ReadinessItem item)
 {
  if(stamp is null)return;known[feature]=new(stamp,item.Explanation,item.Diagnostics);if(file is null)return;var temporary=file+"."+Guid.NewGuid().ToString("N")+".partial";
  try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(temporary,JsonSerializer.Serialize(known));File.Move(temporary,file,true);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
  finally{try{File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }
 // Names, sizes and dates only; null = something is not there or cannot be read, so nothing is taken from memory.
 internal static string? Stamp(params string[] paths)
 {
  try
  {
   var lines=new StringBuilder();
   foreach(var path in paths)
   {
    var files=Directory.Exists(path)?new DirectoryInfo(path).EnumerateFiles("*",SearchOption.AllDirectories).OrderBy(f=>f.FullName,StringComparer.OrdinalIgnoreCase):File.Exists(path)?(IEnumerable<FileInfo>)[new FileInfo(path)]:null;if(files is null)return null;
    foreach(var f in files)lines.Append(f.FullName).Append('|').Append(f.Length).Append('|').Append(f.LastWriteTimeUtc.Ticks).Append('\n');
   }
   return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())));
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){return null;}
 }
}
