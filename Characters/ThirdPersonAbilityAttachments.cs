using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Transform=ValorantMvm.ThirdPersonAbilityAnimations.Transform;
using Quaternion=System.Numerics.Quaternion;
namespace ValorantMvm;

// Source-native 3P equippable components, attached to the actual posed body socket.
// The body callback and every intermediate rig matrix are glTF metres/Y-up. Only
// the final vertex write converts to the renderer's native centimetres/Z-up.
// No first-person grip, camera transform, screenshot offset or actor yaw enters here.
internal static class ThirdPersonAbilityAttachments
{
 internal sealed record Primitive(Vector3[] Positions,Vector3[] Normals,Vector2[] Uv,int[] Joints,float[] Weights,int[] Indices,Material Material,bool DoubleSided,bool Blend,bool OpaqueAlpha,int Node);
 internal sealed record Child(string Component,string Bone,Matrix4x4 Relative,Rig Rig,string? RootBone,string? HideFxc);
 internal sealed class Rig
 {
  internal required string[] Names;internal required int[] Parents,Joints;internal required Transform[] Bind;internal required Matrix4x4[] InverseBind;internal required Primitive[] Parts;
  internal Child[] Children=[];
 }
 internal sealed record Entry(string Agent,string EquipmentClass,string Directory,JsonElement Descriptor,string Evidence);
 internal sealed class Library
 {
  internal readonly Dictionary<string,Entry> Entries=new(StringComparer.Ordinal);
  internal readonly Dictionary<string,Rig> Rigs=new(StringComparer.Ordinal);
  internal readonly Dictionary<string,double> RateScales=new(StringComparer.Ordinal);
  internal readonly ThirdPersonAbilityAnimations.Data Animation=new();
 }
 internal sealed record Proof(string Agent,string EquipmentClass,string Source,string BodyBone,int Parts,int Vertices,int? ResourceCount,string[] Components,string[] Clips,string Evidence);
 static readonly object gate=new();static readonly ReplayCache<Library> cache=new();static readonly List<string> failures=[];
 internal static string[] Failures{get{lock(gate)return failures.ToArray();}}
 internal static Proof? LastProof{get;private set;}
 internal static bool Enabled=>ThirdPersonAbilityAnimations.Enabled&&Environment.GetEnvironmentVariable("MVM_TP_ABILITY_ATTACHMENTS_OFF")!="1";
 static void Note(string message){lock(gate)if(failures.Count<64&&!failures.Contains(message))failures.Add(message);}
 static string Text(JsonElement e,string name,string fallback="")=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:fallback;
 static double Number(JsonElement e,string name,double fallback=0)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():fallback;
 static bool Flag(JsonElement e,string name,bool fallback=false)=>e.TryGetProperty(name,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():fallback;
 static string[] Strings(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().Select(x=>x.GetString()!).ToArray():[];
 static string Key(string agent,string equipment)=>agent+"/"+equipment;
 static string Pin(string directory,JsonElement descriptor,int maximum)
 {
  var file=descriptor.GetProperty("file").GetString()!;var path=ReplayPacks.Inside(directory,file);var info=new FileInfo(path);
  if(!info.Exists||info.Length<1||info.Length>maximum||ProjectSession.Hash(path)!=descriptor.GetProperty("sha256").GetString())throw new InvalidDataException("TP attachment asset missing, changed or exceeds bound: "+file);return path;
 }
 internal static Library ReadDirectory(string directory,IReadOnlySet<string>? roster=null)
 {
  var result=new Library();if(EffectSets.Supplements(directory,roster) is not { } supplements)return result;
  foreach(var item in supplements)
  {
   try{var path=Pin(directory,item,16<<20);using var json=JsonDocument.Parse(File.ReadAllBytes(path));ReadSupplement(result,Path.GetDirectoryName(path)!,json.RootElement);}
   catch(Exception error)when(Recoverable(error)){Note("TP attachment supplement: "+error.Message);}
  }
  ThirdPersonAbilityAnimations.Index(result.Animation);return result;
 }
 // Every held ability model of the match: an agent's models come from the first set that has them.
 static Library ReadSets(ReplayPack _)
 {
  Library? result=null;
  foreach(var s in EffectSets.Current.Sets)
   try
   {
    var from=ReadDirectory(s.Set.Root,EffectSets.Current.Roster);if(from.Entries.Count==0)continue;if(result is null){result=from;continue;}
    var held=result.Entries.Values.Select(e=>e.Agent).ToHashSet(StringComparer.Ordinal);foreach(var (key,entry) in from.Entries)if(!held.Contains(entry.Agent))result.Entries.Add(key,entry);
    foreach(var (name,rate) in from.RateScales)result.RateScales.TryAdd(name,rate);foreach(var (name,clip) in from.Animation.Clips)result.Animation.Clips.TryAdd(name,clip);
    result.Animation.Routes.AddRange(from.Animation.Routes.Where(r=>!held.Contains(r.Agent)));ThirdPersonAbilityAnimations.Index(result.Animation);
   }
   catch(Exception error)when(Recoverable(error)){Note("TP attachment set: "+error.Message);}
  return result??new();
 }
 static bool Recoverable(Exception error)=>error is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or OverflowException;
 internal static void ReadSupplement(Library library,string directory,JsonElement root)
 {
  if(Text(root,"schema")!="mvm-ability-pov-supplement-1")throw new InvalidDataException("TP attachment supplement schema changed.");
  if(root.TryGetProperty("third_person_rigs",out var entries))foreach(var entry in entries.EnumerateArray())
  {
   var agent=Text(entry,"agent");var equipment=Text(entry,"equipment_class");var source=Text(entry,"source_3p");var evidence=Text(entry,"evidence");
   if(agent.Length==0||equipment.Length==0||!source.StartsWith("/Game/",StringComparison.Ordinal)||evidence.Length==0||!entry.TryGetProperty("attach_socket",out var socket)||Text(socket,"bone").Length==0||Text(socket,"evidence").Length==0)throw new InvalidDataException("TP rig lacks native component/socket provenance: "+equipment);
   library.Entries.Add(Key(agent,equipment),new(agent,equipment,directory,entry.Clone(),evidence));
  }
  if(!root.TryGetProperty("clips",out var clips)||!clips.EnumerateArray().Any(c=>Text(c,"target")=="gun3p"))return;
  var bytes=File.ReadAllBytes(Pin(directory,root.GetProperty("animation_binary"),256<<20));if(bytes.Length<16||bytes.Length%4!=0||!bytes.AsSpan(0,8).SequenceEqual("MVMPOV01"u8))throw new InvalidDataException("TP attachment animation header changed.");var values=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,values,0,bytes.Length);
  foreach(var c in clips.EnumerateArray())
  {
   if(Text(c,"target")!="gun3p")continue;var name=Text(c,"name");var path=Text(c,"source_path");
   if(!path.Contains("/3P/",StringComparison.OrdinalIgnoreCase)||path.Contains("/1P/",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("TP equippable clip lacks native 3P provenance: "+name);
   var bones=Strings(c,"bones");var offset=c.GetProperty("byte_offset").GetInt32();var frames=c.GetProperty("frames").GetInt32();var rate=Number(c,"rate");var length=Number(c,"length");var keyed=Text(c,"keyed");var reliable=Text(c,"reliable");
   if(offset<16||offset%4!=0||frames<1||frames>16384||bones.Length<1||bones.Length>1024||offset/4+(long)frames*bones.Length*10>values.Length||keyed.Length!=bones.Length||reliable.Length!=bones.Length||!double.IsFinite(rate)||rate<0||!double.IsFinite(length)||length<0)throw new InvalidDataException("TP attachment clip exceeds native bounds: "+name);
   // The owning skeletal mesh supplies bind locals; the TP sampler is shared
   // with bodies, but no body retargeting is performed on this exact native rig.
   var skeleton=new ThirdPersonAbilityAnimations.Skeleton("equippable",bones,Enumerable.Repeat(-1,bones.Length).ToArray(),[]);
   library.Animation.Clips.Add(name,new(name,values,offset/4,frames,length,rate,bones,keyed,reliable,Flag(c,"additive"),Text(c,"reference") is{Length:>0} reference?reference:null,(int)Number(c,"reference_frame"),Text(c,"additive_type"),skeleton));
   var rateScale=Number(c,"rate_scale",1);if(!double.IsFinite(rateScale)||rateScale<=0)throw new InvalidDataException("TP equippable native sequence rate is invalid: "+name);library.RateScales.Add(name,rateScale);
  }
  if(!root.TryGetProperty("third_person_equippable",out var routes))return;
  foreach(var r in routes.EnumerateArray())
  {
   var segments=r.GetProperty("segments").EnumerateArray().Select(s=>new ThirdPersonAbilityAnimations.Segment(Text(s,"clip"),Number(s,"start_pos"),Number(s,"anim_start"),Number(s,"anim_end"),Number(s,"rate",1))).OrderBy(s=>s.Start).ToArray();
   var sections=r.GetProperty("sections").EnumerateArray().Select(s=>new ThirdPersonAbilityAnimations.Section(Text(s,"name"),Text(s,"next"),Number(s,"time"))).OrderBy(s=>s.Time).ToArray();
   var route=new ThirdPersonAbilityAnimations.Route(Text(r,"agent"),Text(r,"fxc"),Text(r,"montage"),Text(r,"native_slot",Text(r,"slot","DefaultSlot")),Number(r,"length"),Number(r,"rate_scale",1)*Number(r,"play_rate",1),Number(r,"start_time"),Number(r,"blend_in"),Number(r,"blend_out"),Flag(r,"auto_blend_out",true),Flag(r,"stop_with_effect"),segments,sections,Strings(r,"bone_filter"),null,null,Text(r,"equipment_class"));
   if(route.Agent.Length==0||!route.Fxc.StartsWith("/Game/",StringComparison.Ordinal)||!double.IsFinite(route.Length)||route.Length<=0||!double.IsFinite(route.Rate)||route.Rate<=0||segments.Length==0||sections.Length==0||segments.Any(s=>!library.Animation.Clips.ContainsKey(s.Clip)||s.Rate<=0||s.AnimStart<0||s.AnimEnd<s.AnimStart))throw new InvalidDataException("TP equippable montage route is incomplete: "+route.Montage);
   library.Animation.Routes.Add(route);
  }
 }
 internal static Matrix4x4 Relative(JsonElement entry)
 {
  double[] V(string key,double[] fallback)=>entry.TryGetProperty(key,out var v)?v.EnumerateArray().Select(x=>x.GetDouble()).ToArray():fallback;
  var reference=entry.TryGetProperty("reference_socket_rotation_ue_quat",out _);var q=V(reference?"reference_socket_rotation_ue_quat":"rotation_ue_quat",[0,0,0,1]);var t=V(reference?"reference_socket_translation_ue_cm":"translation_ue_cm",[0,0,0]);var s=V(reference?"reference_socket_scale":"scale",[1,1,1]);
  if(q.Length!=4||t.Length!=3||s.Length!=3||q.Concat(t).Concat(s).Any(v=>!double.IsFinite(v))||q.Sum(v=>v*v)<1e-16)throw new InvalidDataException("TP attachment relative transform is invalid.");
  return PovRigAnimation.UeTransform(q,t,s);
 }
 sealed class Glb:IDisposable
 {
  readonly byte[] bytes;readonly int binary;internal readonly JsonDocument Document;internal JsonElement Root=>Document.RootElement;
  internal Glb(string path)
  {bytes=File.ReadAllBytes(path);if(bytes.Length<28||!bytes.AsSpan(0,4).SequenceEqual("glTF"u8))throw new InvalidDataException("TP attachment GLB header changed.");var length=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));if(length<2||length>bytes.Length-28)throw new InvalidDataException("TP attachment GLB JSON exceeds bounds.");Document=JsonDocument.Parse(bytes.AsMemory(20,length));binary=28+length;}
  internal float[][] Access(int index)
  {
   var a=Root.GetProperty("accessors")[index];var view=Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];var type=a.GetProperty("componentType").GetInt32();var size=type switch{5121=>1,5123=>2,5125 or 5126=>4,_=>throw new InvalidDataException("TP attachment accessor type is unsupported.")};var width=Text(a,"type") switch{"SCALAR"=>1,"VEC2"=>2,"VEC3"=>3,"VEC4"=>4,"MAT4"=>16,_=>throw new InvalidDataException("TP attachment accessor width is unsupported.")};var count=a.GetProperty("count").GetInt32();var start=binary+(int)Number(view,"byteOffset")+(int)Number(a,"byteOffset");var stride=(int)Number(view,"byteStride",width*size);var normalized=Flag(a,"normalized");
   if(count<0||count>1000000||stride<width*size||start<binary||start+(long)Math.Max(0,count-1)*stride+width*size>bytes.Length)throw new InvalidDataException("TP attachment accessor exceeds bounded mesh.");var result=new float[count][];
   for(var i=0;i<count;i++){var row=result[i]=new float[width];for(var j=0;j<width;j++){var at=start+i*stride+j*size;row[j]=type switch{5121=>bytes[at]/(normalized?255f:1),5123=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at))/(normalized?65535f:1),5125=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)),_=>BitConverter.ToSingle(bytes,at)};if(!float.IsFinite(row[j]))throw new InvalidDataException("TP attachment mesh has a nonfinite value.");}}return result;
  }
  public void Dispose()=>Document.Dispose();
 }
 static Transform Node(JsonElement node)
 {
  Vector3 V(string name,Vector3 fallback)=>node.TryGetProperty(name,out var value)?new(value[0].GetSingle(),value[1].GetSingle(),value[2].GetSingle()):fallback;
  var q=node.TryGetProperty("rotation",out var r)?new Quaternion(r[0].GetSingle(),r[1].GetSingle(),r[2].GetSingle(),r[3].GetSingle()):Quaternion.Identity;
  if(node.TryGetProperty("matrix",out var m)){var a=m.EnumerateArray().Select(x=>x.GetSingle()).ToArray();return Transform.Of(Matrix(a));}return new(Quaternion.Normalize(q),V("translation",Vector3.Zero),V("scale",Vector3.One));
 }
 static Matrix4x4 Matrix(float[] x)=>new(x[0],x[1],x[2],x[3],x[4],x[5],x[6],x[7],x[8],x[9],x[10],x[11],x[12],x[13],x[14],x[15]);
 internal static Rig ReadRig(string directory,JsonElement entry,int depth=0)
 {
  if(depth>8)throw new InvalidDataException("TP component hierarchy exceeds bounded depth.");using var glb=new Glb(Pin(directory,entry.GetProperty("rig"),96<<20));var root=glb.Root;var nodes=root.GetProperty("nodes").EnumerateArray().ToArray();var names=nodes.Select(n=>Text(n,"name")).ToArray();var parents=Enumerable.Repeat(-1,nodes.Length).ToArray();
  for(var i=0;i<nodes.Length;i++)if(nodes[i].TryGetProperty("children",out var children))foreach(var c in children.EnumerateArray()){var index=c.GetInt32();if(index<0||index>=nodes.Length||parents[index]>=0||index==i)throw new InvalidDataException("TP component skeleton hierarchy is invalid.");parents[index]=i;}
  for(var i=0;i<nodes.Length;i++){var count=0;for(var b=i;b>=0;b=parents[b])if(++count>nodes.Length)throw new InvalidDataException("TP component skeleton contains a cycle.");}
  var skinned=root.TryGetProperty("skins",out var skins)&&skins.GetArrayLength()>0;var skin=skinned?skins[0]:default;var joints=skinned?skin.GetProperty("joints").EnumerateArray().Select(x=>x.GetInt32()).ToArray():[];var inverse=skinned?glb.Access(skin.GetProperty("inverseBindMatrices").GetInt32()).Select(Matrix).ToArray():[];
  if(joints.Length!=inverse.Length||joints.Any(i=>i<0||i>=nodes.Length))throw new InvalidDataException("TP component skin binding is invalid.");
  var materials=new Dictionary<string,(Material Material,bool Double,bool Blend,bool Opaque)>(StringComparer.Ordinal);var overrides=new Dictionary<int,(Material Material,bool Double,bool Blend,bool Opaque)>();
  if(entry.TryGetProperty("materials",out var descriptors))foreach(var descriptor in descriptors.EnumerateArray())
  {
   var material=GeneralPovWeapon.MaterialFactory?.Invoke(descriptor,directory)??AbilityViewmodels.Material(descriptor,directory);
   if(material is null&&!descriptor.TryGetProperty("native_parameters",out _)&&descriptor.TryGetProperty("base_color",out var texture))
   {var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;using(var stream=File.OpenRead(Pin(directory,texture,32<<20))){image.StreamSource=stream;image.EndInit();}image.Freeze();var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();material=new DiffuseMaterial(brush);material.Freeze();}
   if(material is null)continue;if(!material.IsFrozen)material.Freeze();GeneralPovWeapon.MaterialObserver?.Invoke(material,descriptor,directory);var binding=NativeCosmeticMaterials.TryGet(material,out var native)?native:null;var blend=binding is{BlendMode:2 or 3 or 4};var value=(material,Flag(descriptor,"double_sided"),blend,binding is{BlendMode:0});materials[Text(descriptor,"name")]=value;if(descriptor.TryGetProperty("slot",out var slot))overrides[slot.GetInt32()]=value;
  }
  var parts=new List<Primitive>();var meshes=root.GetProperty("meshes").EnumerateArray().ToArray();Vector3[] Vec(float[][] values)=>values.Select(v=>new Vector3(v[0],v[1],v[2])).ToArray();
  for(var meshIndex=0;meshIndex<meshes.Length;meshIndex++)foreach(var primitive in meshes[meshIndex].GetProperty("primitives").EnumerateArray())
  {
   var slot=primitive.GetProperty("material").GetInt32();var name=Text(root.GetProperty("materials")[slot],"name");if(!overrides.TryGetValue(slot,out var material)&&!materials.TryGetValue(name,out material))continue;var a=primitive.GetProperty("attributes");var p=Vec(glb.Access(a.GetProperty("POSITION").GetInt32()));var n=Vec(glb.Access(a.GetProperty("NORMAL").GetInt32()));var uv=glb.Access(a.GetProperty("TEXCOORD_0").GetInt32()).Select(v=>new Vector2(v[0],v[1])).ToArray();var j=skinned?glb.Access(a.GetProperty("JOINTS_0").GetInt32()).SelectMany(v=>v.Select(x=>(int)x)).ToArray():[];var w=skinned?glb.Access(a.GetProperty("WEIGHTS_0").GetInt32()).SelectMany(v=>v).ToArray():[];var indices=glb.Access(primitive.GetProperty("indices").GetInt32()).Select(v=>(int)v[0]).ToArray();var node=Array.FindIndex(nodes,x=>x.TryGetProperty("mesh",out var mi)&&mi.GetInt32()==meshIndex);
   if(p.Length!=n.Length||p.Length!=uv.Length||skinned&&(j.Length!=p.Length*4||w.Length!=j.Length||j.Any(x=>x<0||x>=joints.Length))||indices.Any(x=>x<0||x>=p.Length)||node<0)throw new InvalidDataException("TP component mesh topology is invalid.");parts.Add(new(p,n,uv,j,w,indices,material.Material,material.Double,material.Blend,material.Opaque,node));
  }
  var rig=new Rig{Names=names,Parents=parents,Joints=joints,InverseBind=inverse,Bind=nodes.Select(Node).ToArray(),Parts=parts.ToArray()};
  if(entry.TryGetProperty("attachments",out var attachments))rig.Children=attachments.EnumerateArray().Where(a=>a.TryGetProperty("rig",out _)).Select(a=>new Child(Text(a,"component"),Text(a,"reference_socket_bone",Text(a,"socket_bone",Text(a,"socket"))),(a.TryGetProperty("component_relative",out var relative)?Relative(relative):Matrix4x4.Identity)*Relative(a),ReadRig(directory,a,depth+1),Text(a,"root_bone") is{Length:>0} rootBone?rootBone:null,Text(a,"hide_from_fxc") is{Length:>0} hide?hide:null)).ToArray();return rig;
 }
 internal static Matrix4x4[] Globals(Rig rig,Transform[] local)
 {var result=new Matrix4x4[local.Length];var done=new bool[local.Length];Matrix4x4 At(int i){if(done[i])return result[i];done[i]=true;return result[i]=local[i].Matrix*(rig.Parents[i]>=0?At(rig.Parents[i]):Matrix4x4.Identity);}for(var i=0;i<result.Length;i++)At(i);return result;}
 static Transform Mix(Transform a,Transform b,double weight){var w=(float)Math.Clamp(weight,0,1);return new(Quaternion.Normalize(Quaternion.Slerp(a.Q,b.Q,w)),Vector3.Lerp(a.T,b.T,w),Vector3.Lerp(a.S,b.S,w));}
 internal static void ApplyClip(Rig rig,Transform[] local,ThirdPersonAbilityAnimations.Clip clip,double seconds,double weight)
 {
  if(clip.Additive){Note("TP equippable additive omitted without native graph-qualified reference: "+clip.Name);return;}
  for(var i=0;i<clip.Bones.Length;i++){var bone=Array.IndexOf(rig.Names,clip.Bones[i]);if(bone<0||clip.Keyed[i]!='1'||clip.Reliable[i]!='1')continue;local[bone]=Mix(local[bone],ThirdPersonAbilityAnimations.Sample(clip,i,seconds),weight);}
 }
 internal static RecordedPlayers.Part[] Skin(Rig rig,Matrix4x4[] global,Matrix4x4 attachment)
 {
  var skin=rig.Joints.Select((j,i)=>rig.InverseBind[i]*global[j]*attachment).ToArray();var output=new List<RecordedPlayers.Part>();
  foreach(var p in rig.Parts)
  {
   var vertices=new float[p.Positions.Length*12];for(var i=0;i<p.Positions.Length;i++)
   {
    var position=Vector3.Zero;var normal=Vector3.Zero;if(p.Joints.Length==0){position=Vector3.Transform(p.Positions[i],global[p.Node]*attachment);normal=Vector3.TransformNormal(p.Normals[i],global[p.Node]*attachment);}else for(var j=0;j<4;j++){var at=i*4+j;var weight=p.Weights[at];if(weight<=0)continue;var matrix=skin[p.Joints[at]];position+=Vector3.Transform(p.Positions[i],matrix)*weight;normal+=Vector3.TransformNormal(p.Normals[i],matrix)*weight;}
    if(normal.LengthSquared()>1e-12)normal=Vector3.Normalize(normal);var atVertex=i*12;vertices[atVertex]=position.X*100;vertices[atVertex+1]=-position.Z*100;vertices[atVertex+2]=position.Y*100;vertices[atVertex+3]=normal.X;vertices[atVertex+4]=-normal.Z;vertices[atVertex+5]=normal.Y;vertices[atVertex+6]=p.Uv[i].X;vertices[atVertex+7]=p.Uv[i].Y;vertices[atVertex+11]=-1;
   }
   if(vertices.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("TP attachment produced nonfinite native vertices.");output.Add(new(vertices,p.Indices,p.Material,p.DoubleSided,p.Blend,p.OpaqueAlpha));
  }
  return output.ToArray();
 }
 internal static IReadOnlyList<RecordedPlayers.Part> Sample(Library library,RecordedPlayers.AbilityAttachmentContext context,AbilityData.Equipment equipment,IReadOnlyList<RecordedAbilityEffects.Effect> effects,int? resources=null)
 {
  if(context.CharacterGuid!=equipment.CharacterGuid||context.Player!=equipment.Player||!equipment.Active(context.TimeMs)||!library.Entries.TryGetValue(Key(context.Agent,equipment.ClassName),out var entry))return [];
  var descriptor=entry.Descriptor;var socket=descriptor.GetProperty("attach_socket");var bodyBone=Text(socket,"bone");if(context.BodyBone(bodyBone) is not{ } body)return [];
  var equipmentEffects=effects.Where(e=>e.CharacterGuid==context.CharacterGuid&&e.TimeMs>=equipment.StartMs&&e.TimeMs<=context.TimeMs&&e.OwnerActiveAt(context.TimeMs)).ToArray();
  var key=Key(context.Agent,equipment.ClassName);if(!library.Rigs.TryGetValue(key,out var rig)){rig=ReadRig(entry.Directory,descriptor);library.Rigs.Add(key,rig);}var local=rig.Bind.ToArray();var layers=ThirdPersonAbilityAnimations.Layers(library.Animation,context.Player,context.Agent,context.TimeMs,0,0,equipmentEffects).Where(l=>l.Route.EquipmentClass==equipment.ClassName).ToArray();var used=new List<string>();
  if(descriptor.TryGetProperty("third_person_slots",out var slots)&&Text(slots,"gun_idle") is{Length:>0} idle&&library.Animation.Clips.TryGetValue(idle,out var idleClip)){var seconds=(context.TimeMs-equipment.StartMs)/1000d*library.RateScales.GetValueOrDefault(idle,1);if(idleClip.Length>0&&Flag(slots,"gun_idle_loops",true))seconds%=idleClip.Length;ApplyClip(rig,local,idleClip,seconds,1);used.Add(idle);}
  foreach(var layer in layers){ApplyClip(rig,local,library.Animation.Clips[layer.Clip],layer.Seconds,layer.Weight);used.Add(layer.Clip);}var global=Globals(rig,local);var attachment=(descriptor.TryGetProperty("component_relative",out var componentRelative)?Relative(componentRelative):Matrix4x4.Identity)*Relative(socket)*body;var parts=Skin(rig,global,attachment).ToList();var components=new List<string>();
  var hidden=equipment.ClassName==HavenJettResources.DaggerClass?HavenJettResources.Hidden(resources).Select(c=>c.Replace("_1P","_3P",StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal):new HashSet<string>(StringComparer.Ordinal);
  void AppendChildren(Rig parent,Matrix4x4[] parentPose,Matrix4x4 parentAttachment)
  {
   foreach(var child in parent.Children)
   {
    if(hidden.Contains(child.Component)||child.HideFxc is{ } hide&&equipmentEffects.Any(e=>e.Path==hide))continue;var bone=Array.IndexOf(parent.Names,child.Bone);if(bone<0){Note("TP native child socket missing: "+equipment.ClassName+"/"+child.Bone);continue;}var childPose=Globals(child.Rig,child.Rig.Bind);var childRoot=child.RootBone is{ } rootBone?Array.IndexOf(child.Rig.Names,rootBone):-1;var registration=Matrix4x4.Identity;if(childRoot>=0&&!Matrix4x4.Invert(childPose[childRoot],out registration))throw new InvalidDataException("TP native child root is singular.");var childAttachment=registration*child.Relative*parentPose[bone]*parentAttachment;parts.AddRange(Skin(child.Rig,childPose,childAttachment));components.Add(child.Component);AppendChildren(child.Rig,childPose,childAttachment);
   }
  }
  AppendChildren(rig,global,attachment);
  LastProof=new(context.Agent,equipment.ClassName,Text(descriptor,"source_3p"),bodyBone,parts.Count,parts.Sum(p=>p.Vertices.Length/12),resources,components.ToArray(),used.Distinct(StringComparer.Ordinal).ToArray(),entry.Evidence+"; posed body native socket * serialized component TRS; "+(used.Count>0?"native TP equippable clips; owner FXC montage layers="+layers.Length+"; idle clock uses recorded equipment interval":"native equippable bind pose; native animation state unavailable")+"; shader graph and absent native anim-graph states remain reconstructed"+(equipment.ClassName==HavenJettResources.DaggerClass?"; replicated resource count exact when present; numbered knife mask INFERRED from ThrowFXCArray/socket order":""));return parts;
 }
 internal static IReadOnlyList<RecordedPlayers.Part> Select(RecordedPlayers.AbilityAttachmentContext context)
 {
  if(!Enabled||!AbilityData.Available)return [];
  lock(gate)try
  {
   var match=MatchData.LoadBundled();if(context.Player<0||context.Player>=match.Players.Count||match.Players[context.Player].CharacterGuid!=context.CharacterGuid||match.Players[context.Player].AgentCodename!=context.Agent)return [];
   var equipment=EquipmentAt(context,match);var recorded=RecordedAbilityEffects.LoadBundled();IReadOnlyList<RecordedAbilityEffects.Effect> effects=recorded.Effects;
   if(context.Agent==HavenChamber.Agent&&RecordedWeaponState.Available)effects=effects.Concat(HavenChamber.GunEffects().Select(e=>new RecordedAbilityEffects.Effect(e.PlayMs,e.CharacterGuid,match.IndexOfGuid(e.CharacterGuid),"oneshot",null,e.Fxc,"recorded",e.StopMs,null,null,null,null){OwnerPawn=e.OwnerPawn})).OrderBy(e=>e.TimeMs).ToArray();
   if(equipment is null)return [];var resources=equipment.ClassName==HavenJettResources.DaggerClass?RecordedAbilityEffects.AmmoAt(recorded.Resources,equipment.ActorGuid,context.TimeMs):null;return Sample(cache.Get(ReadSets),context,equipment,effects,resources);
  }
  catch(Exception error)when(Recoverable(error)){Note("TP attachment sample: "+error.Message);return [];}
 }
 static AbilityData.Equipment? EquipmentAt(RecordedPlayers.AbilityAttachmentContext context,MatchData match)
 {
  var equipment=AbilityData.LoadBundled().EquippedAt(context.Player,context.TimeMs);if(context.Agent!=HavenChamber.Agent)return equipment;
  // Chamber's Q/X are recorded gun inventory entries. Rendezvous instead
  // overlays current inventory using the native owner montage's bounded clock.
  if(AbilityViewmodels.Load() is{ } viewmodels&&HavenChamber.TeleportEquipment(viewmodels,match,context.Player,context.TimeMs,AbilityViewmodels.EffectsForReplay(viewmodels)) is{ } teleport)return teleport;
  return equipment??(RecordedWeaponState.Available?HavenChamber.GunEquipment(match,RecordedWeaponState.LoadBundled(),context.Player,context.TimeMs):null);
 }
 internal static bool HasNativeReplacement(Library library,RecordedPlayers.AbilityAttachmentContext context,AbilityData.Equipment equipment)
 {
  if(context.Player!=equipment.Player||context.CharacterGuid!=equipment.CharacterGuid||!equipment.Active(context.TimeMs)||!library.Entries.TryGetValue(Key(context.Agent,equipment.ClassName),out var entry)||context.BodyBone(Text(entry.Descriptor.GetProperty("attach_socket"),"bone")) is not{ } body)return false;
  var attachment=Relative(entry.Descriptor.GetProperty("attach_socket"))*body;if(entry.Descriptor.TryGetProperty("component_relative",out var component))attachment=Relative(component)*attachment;
  if(!new[]{attachment.M11,attachment.M12,attachment.M13,attachment.M21,attachment.M22,attachment.M23,attachment.M31,attachment.M32,attachment.M33,attachment.M41,attachment.M42,attachment.M43}.All(float.IsFinite))return false;
  var key=Key(context.Agent,equipment.ClassName);if(!library.Rigs.TryGetValue(key,out var rig)){rig=ReadRig(entry.Directory,entry.Descriptor);library.Rigs.Add(key,rig);}
  // Support is a property of the pinned native rig, independent of this frame's
  // resource mask. Zero remaining daggers must not resurrect the legacy gun.
  static bool Supported(Rig value)=>value.Parts.Length>0||value.Children.Any(c=>value.Names.Contains(c.Bone,StringComparer.Ordinal)&&Supported(c.Rig));return Supported(rig);
 }
 // One native floating knife (the child mesh of Jett's owning rig) in its bind pose, native cm: the mesh a thrown knife flies as.
 static RecordedPlayers.Part[]? knifeParts;static string? knifeRead;
 internal static RecordedPlayers.Part[]? StaticKnifeParts()
 {
  if(!Enabled)return null;
  lock(gate)
  {
   var set=EffectSets.Current.Key;if(knifeRead==set)return knifeParts;knifeRead=set;knifeParts=null;
   try
   {
    var library=cache.Get(ReadSets);var key=Key(HavenJettKnives.Agent,HavenJettResources.DaggerClass);if(!library.Entries.TryGetValue(key,out var entry))return null;
    if(!library.Rigs.TryGetValue(key,out var rig)){rig=ReadRig(entry.Directory,entry.Descriptor);library.Rigs.Add(key,rig);}
    if(rig.Children.FirstOrDefault(c=>c.Rig.Parts.Length>0)?.Rig is not{ } knife)return null;
    return knifeParts=Skin(knife,Globals(knife,knife.Bind),Matrix4x4.Identity);
   }
   catch(Exception error)when(Recoverable(error)){Note("Jett knife mesh: "+error.Message);return null;}
  }
 }
 internal static bool ReplacesWeapon(RecordedPlayers.AbilityAttachmentContext context)
 {
  if(!Enabled||!AbilityData.Available)return false;
  lock(gate)try
  {
   var match=MatchData.LoadBundled();if(context.Player<0||context.Player>=match.Players.Count||match.Players[context.Player].CharacterGuid!=context.CharacterGuid||match.Players[context.Player].AgentCodename!=context.Agent)return false;
   return EquipmentAt(context,match) is{ } equipment&&HasNativeReplacement(cache.Get(ReadSets),context,equipment);
  }
  catch(Exception error)when(Recoverable(error)){Note("TP native replacement: "+error.Message);return false;}
 }
}
