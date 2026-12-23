using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// The first-person ability arms of a match, put together from the ability-pov folders of its effect sets (best set first): each ability
// comes from the first set that has it, with the clips it names and its rig, and only the agents of the match are kept. The result has the
// layout of one ability-pov.json and one clip file, so a single whole bundle is passed on as it is.
sealed class PovLibrary(IReadOnlySet<string>? roster)
{
 sealed record Piece(byte[] Json,byte[] Clips);
 Piece? whole;JsonObject? merged;MemoryStream? clips;readonly HashSet<string> abilities=new(StringComparer.Ordinal);readonly HashSet<(string,string)> names=[];
 internal Dictionary<string,string> Rigs{get;}=new(StringComparer.Ordinal);internal Dictionary<string,string> OtherVersion{get;}=new(StringComparer.Ordinal);
 internal bool Empty=>whole is null&&merged is null;
 static string Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
 static IEnumerable<JsonElement> List(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray():[];
 internal void Add(string root)
 {
  var folder=Path.Combine(root,"ability-pov");var pinned=EffectSets.Pins(root);
  void Pin(string name,byte[] sha){if(!pinned("ability-pov/"+name,Convert.ToHexStringLower(sha)))throw new InvalidDataException("Ability viewmodel data changed after bundling: "+name);}
  var json=File.ReadAllBytes(Path.Combine(folder,"ability-pov.json"));Pin("ability-pov.json",SHA256.HashData(json));
  using var document=JsonDocument.Parse(json);var list=document.RootElement;if(Text(list,"schema")!="mvm-ability-pov-2")throw new InvalidDataException("Ability viewmodel schema changed.");
  var all=List(list,"abilities").ToArray();var kept=all.Where(a=>!abilities.Contains(Text(a,"equipment_class"))&&(roster is null||roster.Contains(Text(a,"agent")))).ToArray();if(kept.Length==0&&(all.Length>0||!Empty))return;
  var binary=list.GetProperty("animation_binary");var file=ReplayPacks.Inside(folder,Text(binary,"file"));
  using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1<<20,FileOptions.SequentialScan);if(stream.Length is <16 or >512<<20||stream.Length%4!=0)throw new InvalidDataException("Ability viewmodel clip binary is invalid.");
  var clipList=List(list,"clips").ToArray();var everything=kept.Length==all.Length&&Empty;
  if(everything)
  {
   var bytes=new byte[stream.Length];stream.ReadExactly(bytes);Pin(Text(binary,"file"),SHA256.HashData(bytes));Header(bytes);whole=new(json,bytes);
  }
  else
  {
   var hash=SHA256.HashData(stream);Pin(Text(binary,"file"),hash);if(Text(binary,"sha256") is {Length:>0} said&&!said.Equals(Convert.ToHexStringLower(hash),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Ability viewmodel clip binary does not match its list.");
   stream.Position=0;var head=new byte[16];stream.ReadExactly(head);Header(head);Open(head,list);
   var libraries=kept.Select(a=>Text(a,"library")).ToHashSet(StringComparer.Ordinal);var wanted=new HashSet<string>(StringComparer.Ordinal);
   foreach(var a in kept)
   {
    foreach(var slot in a.GetProperty("slots").EnumerateObject())if(slot.Value.ValueKind==JsonValueKind.String)wanted.Add(slot.Value.GetString()!);
    foreach(var m in List(a,"montages"))foreach(var s in List(m,"segments"))wanted.Add(Text(s,"clip"));
    merged!["abilities"]!.AsArray().Add(Copy(a));
   }
   // A clip shared by several abilities is stored once under the first of them; an additive clip also needs its reference pose.
   for(var grew=true;grew;){grew=false;foreach(var c in clipList)if((libraries.Contains(Text(c,"weapon"))||wanted.Contains(Text(c,"name")))&&Text(c,"reference") is {Length:>0} reference)grew|=wanted.Add(reference);}
   foreach(var c in clipList)
   {
    if(!libraries.Contains(Text(c,"weapon"))&&!wanted.Contains(Text(c,"name"))||!names.Add((Text(c,"target"),Text(c,"name"))))continue;
    var offset=c.GetProperty("byte_offset").GetInt64();var length=(long)c.GetProperty("frames").GetInt32()*c.GetProperty("bones").GetArrayLength()*40;if(offset<16||offset%4!=0||length<0||offset+length>stream.Length)throw new InvalidDataException("Ability viewmodel clip exceeds its file.");
    var values=new byte[length];stream.Position=offset;stream.ReadExactly(values);var copy=Copy(c);copy["byte_offset"]=clips!.Position;clips.Write(values);merged!["clips"]!.AsArray().Add(copy);
   }
  }
  var rigs=kept.Select(a=>Text(a,"rig")).ToHashSet(StringComparer.Ordinal);
  foreach(var g in List(list,"rigs"))if(everything||rigs.Contains(Text(g,"code"))){if(Rigs.TryAdd(Text(g,"code"),folder)&&!everything)merged!["rigs"]!.AsArray().Add(Copy(g));}
  var other=NativeVfx.NearPatchBuild(root);foreach(var a in kept){abilities.Add(Text(a,"equipment_class"));if(other is not null)OtherVersion[Text(a,"equipment_class")]=other;}
  if(everything)foreach(var c in clipList)names.Add((Text(c,"target"),Text(c,"name")));
 }
 static JsonObject Copy(JsonElement e)=>JsonNode.Parse(e.GetRawText())!.AsObject();
 static void Header(ReadOnlySpan<byte> bytes){if(!bytes[..8].SequenceEqual("MVMPOV01"u8))throw new InvalidDataException("Ability viewmodel clip binary is invalid.");}
 // The merged list starts as a copy of a whole bundle already taken in, or as an empty one with the first set's notes.
 void Open(byte[] head,JsonElement list)
 {
  if(merged is not null)return;clips=new();
  if(whole is { } first){merged=JsonNode.Parse(first.Json)!.AsObject();foreach(var name in new[]{"abilities","clips","rigs"})merged[name]??=new JsonArray();clips.Write(first.Clips);whole=null;return;}
  merged=new(){["schema"]="mvm-ability-pov-2",["abilities"]=new JsonArray(),["clips"]=new JsonArray(),["rigs"]=new JsonArray(),["recorded_effects"]=new JsonArray()};clips.Write(head);
  foreach(var name in new[]{"excluded","skipped","unstaged"})if(list.TryGetProperty(name,out var note))merged[name]=JsonNode.Parse(note.GetRawText());
 }
 internal (JsonDocument List,byte[] Clips) Build()=>whole is { } w?(JsonDocument.Parse(w.Json),w.Clips):(JsonDocument.Parse(merged!.ToJsonString()),clips!.ToArray());
}
