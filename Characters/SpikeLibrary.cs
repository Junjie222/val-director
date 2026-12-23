using System.Numerics;
using System.Text.Json;
using System.Windows.Media.Media3D;
using Quaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// The spike, the defuser and what empty hands do, made on this PC with the agents and guns (packs/characters/generated-<id>/spike, written by
// tools/spikekit): meshes with the game's own materials, the first-person clips each equipment class names, and where a body carries each object.
// Every clip, socket and colour comes from the installed game's classes; the manifest's own notes name what had to be inferred.
sealed class SpikeLibrary
{
 internal const string Schema="mvm-prepared-spike-1",ManifestFile="spike-manifest.json";
 // First person: the clips and montages of one equipment class; Rig is null when the hands hold nothing.
 internal sealed record Hands(string EquipmentClass,string? Rig,IReadOnlyDictionary<string,string> Slots,AbilityViewmodels.Ability Montages);
 // Third person: an object on a body bone, relative to that bone in glTF metres.
 internal sealed record Mount(string Object,string Bone,Matrix4x4 Relative,string? Clip,AbilityViewmodels.Ability? Montages);
 // The spike on its own in the world, held at the start or the end of one of its clips.
 internal sealed record WorldPose(string Object,string? Clip,bool AtEnd,Matrix4x4 Relative);
 internal required string Folder {get;init;}
 internal required JsonDocument Document {get;init;}
 internal required float[] Values {get;init;}
 internal IReadOnlyDictionary<string,Hands> FirstPerson {get;init;}=new Dictionary<string,Hands>();
 internal IReadOnlyDictionary<string,Mount> Held {get;init;}=new Dictionary<string,Mount>();
 internal Mount? Back {get;init;}
 // The body's own clips per equipment class; they lie in the prepared body library, named here ("upper" and "lower" parts).
 internal IReadOnlyDictionary<string,Hands> Bodies {get;init;}=new Dictionary<string,Hands>();
 internal IReadOnlyDictionary<string,WorldPose> WorldPoses {get;init;}=new Dictionary<string,WorldPose>();
 // The materials of the planted spike that light up with its beeps.
 internal IReadOnlySet<string> Lamps {get;init;}=new HashSet<string>();
 // A defuse holds the spike in its first half's state until the checkpoint, then in the second's.
 internal WorldPose? Standing(string state,double defuseProgress)
 {
  WorldPose? Named(string name)=>WorldPoses.GetValueOrDefault(name);
  return state switch{"dropped"=>Named("dropped"),"defusing" or "defused"=>(defuseProgress>=.5?Named("defuse_second"):null)??Named("defuse_first")??Named("planted"),_=>Named("planted")};
 }
 internal IReadOnlyDictionary<string,ThirdPersonAbilityAnimations.Clip> Clips {get;init;}=new Dictionary<string,ThirdPersonAbilityAnimations.Clip>();
 readonly Dictionary<string,ThirdPersonAbilityAttachments.Rig?> rigs=new(StringComparer.Ordinal);
 static readonly object gate=new();static (string? Folder,SpikeLibrary? Library) loaded;
 internal static bool Off=>Environment.GetEnvironmentVariable("MVM_SPIKE_OFF")=="1";
 internal static string? Problem {get;private set;}
 internal static bool Available=>!Off&&PreparedCharacters.Spike is not null;
 // A damaged set leaves the spike out and says so; the match opens all the same.
 internal static SpikeLibrary? Load()
 {
  if(Off||PreparedCharacters.Spike is not { } folder)return null;
  lock(gate)
  {
   if(loaded.Folder==folder)return loaded.Library;loaded=(folder,null);Problem=null;
   try{loaded=(folder,Read(folder));}catch(Exception error)when(Recoverable(error)){Problem="The prepared spike cannot be read; prepare the agents and guns again.";}
   return loaded.Library;
  }
 }
 internal static bool Recoverable(Exception error)=>error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException;
 static string? Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 static double Number(JsonElement e,string name,double fallback=0)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():fallback;
 static JsonElement[] Rows(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().ToArray():[];
 internal static void Need(bool condition,string what){if(!condition)throw new InvalidDataException("The prepared spike is damaged: "+what);}
 internal static byte[] ReadPinned(string folder,JsonElement descriptor,int maximum)
 {
  var path=ReplayPacks.Inside(folder,descriptor.GetProperty("file").GetString()!);var info=new FileInfo(path);Need(info.Exists&&info.Length is >0&&info.Length<=maximum,"file size");
  var bytes=File.ReadAllBytes(path);Need(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))==descriptor.GetProperty("sha256").GetString(),"file contents");return bytes;
 }
 internal static SpikeLibrary Read(string folder)
 {
  var path=Path.Combine(folder,ManifestFile);Need(new FileInfo(path).Length<=16<<20,"manifest size");var doc=JsonDocument.Parse(File.ReadAllBytes(path));var root=doc.RootElement;Need(Text(root,"schema")==Schema,"format");
  var bytes=ReadPinned(folder,root.GetProperty("animation_binary"),64<<20);Need(bytes.Length>=16&&bytes.Length%4==0&&bytes.AsSpan(0,8).SequenceEqual("MVMPOV01"u8),"animation header");var values=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,values,0,bytes.Length);
  var names=new HashSet<(string,string)>();var clips=new Dictionary<string,ThirdPersonAbilityAnimations.Clip>(StringComparer.Ordinal);
  foreach(var c in Rows(root,"clips"))
  {
   var name=Text(c,"name");var target=Text(c,"target");var bones=Rows(c,"bones").Select(b=>b.GetString()!).ToArray();var offset=c.GetProperty("byte_offset").GetInt32();var frames=c.GetProperty("frames").GetInt32();var rate=Number(c,"rate");var length=Number(c,"length");var keyed=Text(c,"keyed")??"";var reliable=Text(c,"reliable")??"";
   Need(name is {Length:>0}&&target is "arms" or "gun" or "object"&&names.Add((target!,name!)),"clip name");
   Need(offset>=16&&offset%4==0&&frames is >=1 and <=8192&&bones.Length is >=1 and <=1024&&offset/4+(long)frames*bones.Length*10<=values.Length&&keyed.Length==bones.Length&&reliable.Length==bones.Length&&double.IsFinite(rate)&&rate>=0&&double.IsFinite(length)&&length>=0,"clip bounds: "+name);
   if(target!="object")continue;var skeleton=new ThirdPersonAbilityAnimations.Skeleton("spike",bones,Enumerable.Repeat(-1,bones.Length).ToArray(),[]);
   clips.Add(name!,new(name!,values,offset/4,frames,length,rate,bones,keyed,reliable,c.TryGetProperty("additive",out var additive)&&additive.ValueKind==JsonValueKind.True,Text(c,"reference"),(int)Number(c,"reference_frame"),Text(c,"additive_type")??"",skeleton));
  }
  Need(values.All(float.IsFinite),"animation values");
  var hands=new Dictionary<string,Hands>(StringComparer.Ordinal);
  foreach(var e in Rows(root,"first_person"))
  {
   var code=Text(e,"equipment_class");Need(code is {Length:>0},"equipment class");var slots=e.GetProperty("slots").EnumerateObject().Where(s=>s.Value.ValueKind==JsonValueKind.String).ToDictionary(s=>s.Name,s=>s.Value.GetString()!,StringComparer.Ordinal);
   Need(slots.TryGetValue("arms_reference",out var reference)&&names.Contains(("arms",reference)),"hands pose: "+code);Need(slots.All(s=>names.Contains((s.Key.StartsWith("gun_",StringComparison.Ordinal)?"gun":"arms",s.Value))),"hands clip: "+code);
   var montages=Rows(e,"montages").Select(ReadMontage).ToArray();Need(montages.All(m=>m.Segments.All(s=>names.Contains((m.Target,s.Clip)))),"montage clip: "+code);
   hands.Add(code!,new(code!,Text(e,"rig"),slots,new(code!,"","",slots,montages,Text(e,"rig"),[],[])));
  }
  var empty=new Dictionary<string,string>();
  static Matrix4x4 Placed(JsonElement e)=>(e.TryGetProperty("component_relative",out var relative)?ThirdPersonAbilityAttachments.Relative(relative):Matrix4x4.Identity)*(e.TryGetProperty("socket",out var socket)?ThirdPersonAbilityAttachments.Relative(socket):Matrix4x4.Identity);
  Mount? ReadMount(JsonElement e)
  {
   if(e.ValueKind!=JsonValueKind.Object||Text(e,"object") is not { } id)return null;var clip=Text(e,"clip");Need(clip is null||clips.ContainsKey(clip),"object clip");
   var montages=Rows(e,"montages").Select(ReadMontage).ToArray();Need(montages.All(m=>m.Target=="object"&&m.Segments.All(s=>clips.ContainsKey(s.Clip))),"object montage clip");
   return new(id,Text(e,"bone")??throw new InvalidDataException("The prepared spike names no body bone."),Placed(e),clip,montages.Length==0?null:new(id,"","",empty,montages,null,[],[]));
  }
  var third=root.TryGetProperty("third_person",out var tp)?tp:default;var held=new Dictionary<string,Mount>(StringComparer.Ordinal);foreach(var e in Rows(third,"held"))if(ReadMount(e) is { } mount)held.Add(Text(e,"equipment_class")!,mount);
  var bodies=new Dictionary<string,Hands>(StringComparer.Ordinal);
  foreach(var e in Rows(third,"bodies"))
  {
   var code=Text(e,"equipment_class")!;var montages=Rows(e,"montages").Select(ReadMontage).ToArray();Need(montages.All(m=>m.Target is "upper" or "lower"),"body montage");
   bodies.Add(code,new(code,null,e.GetProperty("slots").EnumerateObject().Where(s=>s.Value.ValueKind==JsonValueKind.String).ToDictionary(s=>s.Name,s=>s.Value.GetString()!,StringComparer.Ordinal),new(code,"","",empty,montages,null,[],[])));
  }
  var poses=new Dictionary<string,WorldPose>(StringComparer.Ordinal);
  if(root.TryGetProperty("world",out var world)&&world.TryGetProperty("poses",out var named))foreach(var p in named.EnumerateObject())
  {var clip=Text(p.Value,"clip");Need(clip is null||clips.ContainsKey(clip),"world clip");poses.Add(p.Name,new(Text(p.Value,"object")??throw new InvalidDataException("The prepared spike names no world object."),clip,Text(p.Value,"at")=="end",Placed(p.Value)));}
  return new(){Folder=folder,Document=doc,Values=values,FirstPerson=hands,Held=held,Back=third.ValueKind==JsonValueKind.Object&&third.TryGetProperty("back",out var back)?ReadMount(back):null,Clips=clips,Bodies=bodies,WorldPoses=poses,
   Lamps=Rows(world,"lamps").Select(l=>l.GetString()!).ToHashSet(StringComparer.Ordinal)};
 }
 static AbilityViewmodels.Montage ReadMontage(JsonElement m)
 {
  var montage=new AbilityViewmodels.Montage(Text(m,"action")!,Text(m,"target")!,Text(m,"montage")??"",Number(m,"length"),Number(m,"rate_scale",1),Number(m,"play_rate",1),Number(m,"blend_in"),Number(m,"blend_out"),!(m.TryGetProperty("auto_blend_out",out var auto)&&auto.ValueKind==JsonValueKind.False),false,
   Rows(m,"segments").Select(s=>new AbilityViewmodels.Segment(Text(s,"clip")!,Number(s,"start_pos"),Number(s,"anim_start"),Number(s,"anim_end"),Number(s,"rate",1))).ToArray(),
   Rows(m,"sections").Select(s=>new AbilityViewmodels.Section(Text(s,"name")??"",Text(s,"next")??"",Number(s,"time"))).OrderBy(s=>s.Time).ToArray(),[]);
  Need(montage.Fxc is {Length:>0}&&montage.Target is "arms" or "gun" or "object" or "upper" or "lower"&&double.IsFinite(montage.Length)&&montage.Length>0&&montage.Segments.Length>0&&montage.Sections.Length>0,"montage "+montage.Name);return montage;
 }
 // First-person rows for the arms library (PovRigAnimation); the clip offsets are inside Values.
 internal IEnumerable<JsonElement> HandClips=>Rows(Document.RootElement,"clips").Where(c=>Text(c,"target")!="object");
 internal IEnumerable<JsonElement> HandRigs=>Rows(Document.RootElement,"rigs");
 // A world object's rig, read once. An object whose mesh cannot be read is left out.
 internal ThirdPersonAbilityAttachments.Rig? Rig(string id)
 {
  lock(rigs)
  {
   if(rigs.TryGetValue(id,out var rig))return rig;
   try{foreach(var e in Rows(Document.RootElement,"objects"))if(Text(e,"id")==id)rig=ThirdPersonAbilityAttachments.ReadRig(Folder,e);}
   catch(Exception error)when(Recoverable(error)){Problem="Part of the prepared spike cannot be read; prepare the agents and guns again.";rig=null;}
   return rigs[id]=rig;
  }
 }
}
