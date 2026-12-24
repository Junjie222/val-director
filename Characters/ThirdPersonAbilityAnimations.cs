using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Native third-person channels only. Recorded owner FXCs supply clocks and roles;
// montage sections/blends and source bone-local channels are sampled directly.
// Slot branch masks without an exported anim-graph filter are explicit inference.
internal static class ThirdPersonAbilityAnimations
{
 internal readonly record struct Transform(Quaternion Q,Vector3 T,Vector3 S)
 {
  internal Matrix4x4 Matrix=>Matrix4x4.CreateScale(S)*Matrix4x4.CreateFromQuaternion(Q)*Matrix4x4.CreateTranslation(T);
  internal static Transform Of(Matrix4x4 value){if(!Matrix4x4.Decompose(value,out var s,out var q,out var t))throw new InvalidDataException("TP local matrix is not decomposable.");return new(Quaternion.Normalize(q),t,s);}
 }
 internal sealed record Skeleton(string Key,string[] Names,int[] Parents,Transform[] Rest);
 internal sealed record Clip(string Name,float[] Values,int Offset,int Frames,double Length,double Rate,string[] Bones,string Keyed,string Reliable,bool Additive,string? Reference,int ReferenceFrame,string AdditiveType,Skeleton Skeleton,double RateScale=1);
 internal sealed record BaseSlot(string Clip,double Rate,bool Loop);
 internal sealed record Base(string Agent,string EquipmentClass,IReadOnlyDictionary<string,BaseSlot> Slots);
 internal sealed record Motion(double Speed,double Crouch,double Cycle);
 internal sealed record Held(string EquipmentClass,long StartMs);
 internal sealed record Segment(string Clip,double Start,double AnimStart,double AnimEnd,double Rate);
 internal sealed record Section(string Name,string Next,double Time);
 internal sealed record Route(string Agent,string Fxc,string Montage,string Slot,double Length,double Rate,double StartTime,double BlendIn,double BlendOut,bool AutoBlendOut,bool StopWithEffect,Segment[] Segments,Section[] Sections,string[] Filter,double? Pitch,double? Direction,string? EquipmentClass);
 internal sealed class Data
 {
  internal readonly Dictionary<string,Clip> Clips=new(StringComparer.Ordinal);
  internal readonly List<Route> Routes=[];
  internal readonly List<Base> Bases=[];
  internal Dictionary<string,Route[]> ByEffect=new(StringComparer.Ordinal);
  // Loaded assets and source timelines are immutable. Weak keys drop the old
  // replay projection when its source effects are no longer retained.
  internal readonly ConditionalWeakTable<IReadOnlyList<RecordedAbilityEffects.Effect>,OwnerEffects> EffectOwners=new();
 }
 internal sealed class OwnerEffects
 {internal readonly Dictionary<(int Player,string Agent),RecordedAbilityEffects.Effect[]> Owners=[];}
 internal sealed record Layer(Route Route,string Clip,double Seconds,double Weight,long StartMs,string Evidence);
 internal sealed record Result(bool Applied,bool Arms,IReadOnlyList<Layer> Layers,string Evidence);
 static readonly Result None=new(false,false,[],"");
 static readonly Data incompatible=new();
 static readonly object gate=new();static Data? cached;static string? loaded;
 static readonly List<string> failures=[];
 internal static string[] Failures{get{lock(gate)return failures.ToArray();}}
 static void Note(string message){lock(gate)if(failures.Count<64&&!failures.Contains(message))failures.Add(message);}
 internal static bool Enabled=>Environment.GetEnvironmentVariable("MVM_TP_ABILITIES_OFF")!="1"&&NativeVfx.AbilityPatchCompatible;
 internal static Data Load()
 {
  if(!NativeVfx.AbilityPatchCompatible)return incompatible;
  lock(gate)
  {
   var key=EffectSets.Current.Key;if(loaded==key)return cached!;loaded=key;var result=cached=new();
   // An agent's third-person holds and casts come from the first set of the match that has them.
   foreach(var s in EffectSets.Current.Sets)
    try{Merge(result,ReadDirectory(s.Set.Root,EffectSets.Current.Roster));}catch(Exception error)when(error is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or OverflowException){Note(error.Message);}
   Index(result);return result;
  }
 }
 internal static void Merge(Data into,Data from)
 {
  if(from.Routes.Count==0&&from.Bases.Count==0)return;var held=into.Routes.Select(r=>r.Agent).Concat(into.Bases.Select(b=>b.Agent)).ToHashSet(StringComparer.Ordinal);
  foreach(var (name,clip) in from.Clips)into.Clips.TryAdd(name,clip);into.Routes.AddRange(from.Routes.Where(r=>!held.Contains(r.Agent)));into.Bases.AddRange(from.Bases.Where(b=>!held.Contains(b.Agent)));
 }
 internal static void Index(Data data)=>data.ByEffect=data.Routes.GroupBy(r=>r.Fxc).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
 static string Text(JsonElement e,string n,string fallback="")=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:fallback;
 static double Number(JsonElement e,string n,double fallback=0)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():fallback;
 static bool Flag(JsonElement e,string n,bool fallback=false)=>e.TryGetProperty(n,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():fallback;
 static string[] Strings(JsonElement e,string n)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().Select(x=>x.GetString()!).ToArray():[];
 static byte[] Pinned(string directory,JsonElement descriptor,int maximum)
 {
  var relative=descriptor.GetProperty("file").GetString()!;var path=Path.GetFullPath(Path.Combine(directory,relative));var root=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;
  if(Path.IsPathRooted(relative)||!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("TP asset escaped its supplement directory.");
  var info=new FileInfo(path);if(!info.Exists||info.Length<2||info.Length>maximum)throw new InvalidDataException("TP asset missing or exceeds bounded size: "+relative);
  var bytes=File.ReadAllBytes(path);if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=descriptor.GetProperty("sha256").GetString())throw new InvalidDataException("TP asset hash changed: "+relative);return bytes;
 }
 internal static Data ReadDirectory(string directory,IReadOnlySet<string>? roster=null)
 {
  var result=new Data();if(EffectSets.Supplements(directory,roster) is not { } supplements)return result;
  foreach(var item in supplements)
  {
   try
   {
    var bytes=Pinned(directory,item,16<<20);var subdir=Path.GetDirectoryName(Path.GetFullPath(Path.Combine(directory,item.GetProperty("file").GetString()!)))!;
    using var supplement=JsonDocument.Parse(bytes);ReadSupplement(result,subdir,supplement.RootElement);
   }
   catch(Exception error)when(error is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or OverflowException){Note("TP supplement: "+error.Message);}
  }
  Index(result);return result;
 }
 internal static void ReadSupplement(Data data,string directory,JsonElement root)
 {
  if(Text(root,"schema")!="mvm-ability-pov-supplement-1")throw new InvalidDataException("TP supplement schema changed.");
  var hasRoutes=root.TryGetProperty("third_person",out var routes)&&routes.ValueKind==JsonValueKind.Array&&routes.GetArrayLength()>0;
  var baseArrays=new[]{"third_person_bases","third_person_base_poses","third_person_idle","third_person_slots"};
  if(!hasRoutes&&!baseArrays.Any(n=>root.TryGetProperty(n,out var a)&&a.ValueKind==JsonValueKind.Array&&a.GetArrayLength()>0))return;
  var raw=Pinned(directory,root.GetProperty("animation_binary"),256<<20);if(raw.Length<16||raw.Length%4!=0||!raw.AsSpan(0,8).SequenceEqual("MVMPOV01"u8))throw new InvalidDataException("TP clip binary header changed.");
  var values=new float[raw.Length/4];Buffer.BlockCopy(raw,0,values,0,raw.Length);var skeletons=new Dictionary<string,Skeleton>(StringComparer.Ordinal);
  foreach(var c in root.GetProperty("clips").EnumerateArray())
  {
   if(Text(c,"target")!="body")continue;var name=Text(c,"name");var path=Text(c,"source_path");
   if(path.Contains("/1P/",StringComparison.OrdinalIgnoreCase)||name.Contains("FP_",StringComparison.Ordinal)||!path.Contains("/3P/",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("TP body clip lacks third-person provenance: "+name);
   var descriptor=c.GetProperty("source_skeleton");var key=descriptor.GetProperty("sha256").GetString()!;
   if(!skeletons.TryGetValue(key,out var skeleton)){using var sk=JsonDocument.Parse(Pinned(directory,descriptor,8<<20));skeleton=ReadSkeleton(key,sk.RootElement);skeletons.Add(key,skeleton);}
   var bones=Strings(c,"bones");var offset=c.GetProperty("byte_offset").GetInt32();var frames=c.GetProperty("frames").GetInt32();var length=Number(c,"length");var rate=Number(c,"rate");var keyed=Text(c,"keyed");var reliable=Text(c,"reliable");
   if(offset%4!=0||offset<16||frames<1||frames>16384||bones.Length<1||bones.Length>1024||offset/4+(long)frames*bones.Length*10>values.Length||!double.IsFinite(length)||length<0||!double.IsFinite(rate)||rate<0||rate>1000||keyed.Length!=bones.Length||reliable.Length!=bones.Length||bones.Distinct(StringComparer.Ordinal).Count()!=bones.Length||bones.Any(b=>!skeleton.Names.Contains(b,StringComparer.Ordinal)))throw new InvalidDataException("TP clip bounds or skeleton changed: "+name);
   data.Clips.Add(name,new(name,values,offset/4,frames,length,rate,bones,keyed,reliable,Flag(c,"additive"),Text(c,"reference") is {Length:>0} reference?reference:null,(int)Number(c,"reference_frame"),Text(c,"additive_type"),skeleton,Number(c,"rate_scale",1)));
  }
  foreach(var field in baseArrays)
  {
   if(!root.TryGetProperty(field,out var array)||array.ValueKind!=JsonValueKind.Array)continue;
   foreach(var b in array.EnumerateArray())
   {
    var agent=Text(b,"agent");var equipment=Text(b,"equipment_class");var slots=new Dictionary<string,BaseSlot>(StringComparer.Ordinal);
    if(b.TryGetProperty("upper_slots",out var upper)&&upper.ValueKind==JsonValueKind.Object)
    {
     foreach(var slot in upper.EnumerateObject())
     {
      var name=slot.Value.ValueKind==JsonValueKind.String?slot.Value.GetString()!:slot.Value.ValueKind==JsonValueKind.Object?Text(slot.Value,"clip"):"";
      if(name.Length==0)continue;var nativeRate=data.Clips.GetValueOrDefault(name)?.RateScale??1;var rate=slot.Value.ValueKind==JsonValueKind.Object?Number(slot.Value,"rate_scale",Number(b,"rate_scale",nativeRate)):Number(b,"rate_scale",nativeRate);var loop=slot.Value.ValueKind==JsonValueKind.Object?Flag(slot.Value,"loop",Flag(b,"loop",true)):Flag(b,"loop",true);
      slots[slot.Name]=new(name,rate,loop);
     }
    }
    else if(NormalizeSlot(Text(b,"native_slot",Text(b,"slot","UpperBody")))=="UpperBody"&&Text(b,"clip") is {Length:>0} idle)slots["idle"]=new(idle,Number(b,"rate_scale",data.Clips.GetValueOrDefault(idle)?.RateScale??1),Flag(b,"loop",true));
    if(slots.Count==0)continue;
    if(agent.Length==0||equipment.Length==0||slots.Values.Any(s=>!data.Clips.ContainsKey(s.Clip)||!double.IsFinite(s.Rate)||s.Rate<=0))throw new InvalidDataException("TP native base slots are inconsistent: "+equipment);
    data.Bases.Add(new(agent,equipment,slots));
   }
  }
  foreach(var r in hasRoutes?(IEnumerable<JsonElement>)routes.EnumerateArray():Enumerable.Empty<JsonElement>())
  {
   if(Text(r,"target","body")!="body")continue;
   var segments=r.GetProperty("segments").EnumerateArray().Select(s=>new Segment(Text(s,"clip"),Number(s,"start_pos"),Number(s,"anim_start"),Number(s,"anim_end"),Number(s,"rate",1))).OrderBy(s=>s.Start).ToArray();
   var sections=r.GetProperty("sections").EnumerateArray().Select(s=>new Section(Text(s,"name"),Text(s,"next"),Number(s,"time"))).OrderBy(s=>s.Time).ToArray();
   double? Optional(string name)=>r.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetDouble():null;
   var route=new Route(Text(r,"agent"),Text(r,"fxc"),Text(r,"montage"),Text(r,"native_slot",Text(r,"slot","UpperBody")),Number(r,"length"),Number(r,"rate_scale",1)*Number(r,"play_rate",1),Number(r,"start_time"),Number(r,"blend_in",.25),Number(r,"blend_out",.25),Flag(r,"auto_blend_out",true),Flag(r,"stop_with_effect"),segments,sections,Strings(r,"bone_filter"),Optional("pitch_variant_degrees"),Optional("motion_direction_degrees")??Optional("direction_variant_degrees"),Text(r,"equipment_class") is {Length:>0} ec?ec:null);
   if(route.Agent.Length==0||!route.Fxc.StartsWith("/Game/",StringComparison.Ordinal)||!double.IsFinite(route.Length)||route.Length<=0||!double.IsFinite(route.Rate)||route.Rate<=0||route.StartTime<0||route.BlendIn<0||route.BlendOut<0||segments.Length==0||sections.Length==0||segments.Any(s=>!data.Clips.ContainsKey(s.Clip)||s.Rate<=0||s.AnimStart<0||s.AnimEnd<s.AnimStart))throw new InvalidDataException("TP montage route is inconsistent: "+route.Montage);
   data.Routes.Add(route);
  }
 }
 static Skeleton ReadSkeleton(string key,JsonElement root)
 {
  var path=Text(root,"SourcePackage",Text(root,"SourcePath"));if(path.Contains("/1P/",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("First-person skeleton cannot drive a body.");
  var bones=root.GetProperty("Bones").EnumerateArray().ToArray();var names=bones.Select(b=>Text(b,"Name")).ToArray();var parents=bones.Select(b=>b.GetProperty("ParentIndex").GetInt32()).ToArray();
  Transform Rest(JsonElement b){var q=b.GetProperty("RotationUEQuat");var t=b.GetProperty("TranslationUECm");var s=b.GetProperty("Scale3D");return new(Quaternion.Normalize(new(q[0].GetSingle(),q[2].GetSingle(),q[1].GetSingle(),-q[3].GetSingle())),new Vector3(t[0].GetSingle(),t[2].GetSingle(),t[1].GetSingle())*.01f,new(s[0].GetSingle(),s[2].GetSingle(),s[1].GetSingle()));}
  if(bones.Length<3||bones.Length>1024||!names.Contains("Spine1")||!names.Contains("R_Hand")||!names.Contains("L_Hand")||parents.Where((p,i)=>p>=i||p< -1).Any())throw new InvalidDataException("TP rest skeleton hierarchy changed.");
  return new(key,names,parents,bones.Select(Rest).ToArray());
 }
 static (double Position,double? End) Position(Route r,double age)
 {
  var remaining=Math.Max(0,age)*r.Rate+r.StartTime;var played=0d;var section=r.Sections[0];
  for(var guard=0;guard<4096;guard++)
  {
   var i=Array.IndexOf(r.Sections,section);var end=i+1<r.Sections.Length?r.Sections[i+1].Time:r.Length;var span=Math.Max(0,end-section.Time);
   if(remaining<span)return(section.Time+remaining,null);remaining-=span;played+=span;var next=r.Sections.FirstOrDefault(s=>s.Name==section.Next);
   if(next is null)return(end,Math.Max(0,(played-r.StartTime)/r.Rate));if(span<=1e-9&&next==section)return(end,null);section=next;
  }
  return(r.Length,null);
 }
 static IEnumerable<(Route Route,double Weight)> Variants(Route[] routes,double pitch,double direction)
 {
  var selected=routes.Where(r=>r.Pitch is null&&r.Direction is null).Select(r=>(r,1d)).ToList();
  var pitches=routes.Where(r=>r.Pitch is not null).OrderBy(r=>r.Pitch).ToArray();
  if(pitches.Length>0&&double.IsFinite(pitch))
  {
   // Each native angle entry is a separate montage. Without the component's
   // selection bytecode, choose one nearest recorded play-edge angle rather
   // than invent a blended montage that has no source asset.
   selected.Add((pitches.MinBy(r=>Math.Abs(r.Pitch!.Value-pitch))!,1));
  }
  var directions=routes.Where(r=>r.Direction is not null).ToArray();if(directions.Length>0&&double.IsFinite(direction)){static double Distance(double a,double b)=>Math.Abs(((a-b)%360+540)%360-180);selected.Add((directions.MinBy(r=>Distance(r.Direction!.Value,direction))!,1));}
  return selected;
 }
 internal static IReadOnlyList<Layer> Layers(Data data,int player,string agent,long time,double pitch,double direction,IReadOnlyList<RecordedAbilityEffects.Effect> effects,Func<long,(double Pitch,double Direction)>? variantAt=null)
 {
  var started=new List<(Route R,RecordedAbilityEffects.Effect E,double Variant)>();
  var ownerIndex=data.EffectOwners.GetValue(effects,source=>
  {
   var index=new OwnerEffects();var groups=new Dictionary<(int Player,string Agent),List<RecordedAbilityEffects.Effect>>();
   foreach(var effect in source)
   {
    if(!data.ByEffect.TryGetValue(effect.Path,out var routes))continue;
    foreach(var code in routes.Select(r=>r.Agent).Distinct(StringComparer.Ordinal))
    {var key=(effect.Player,code);if(!groups.TryGetValue(key,out var group))groups.Add(key,group=[]);group.Add(effect);}
   }
   foreach(var pair in groups)index.Owners.Add(pair.Key,pair.Value.OrderBy(e=>e.TimeMs).ToArray());return index;
  });
  if(!ownerIndex.Owners.TryGetValue((player,agent),out var ownerEffects))return [];
  foreach(var e in ownerEffects)
  {
   if(e.TimeMs>time)break;
   if(!e.OwnerActiveAt(time))continue;
   var candidates=data.ByEffect[e.Path];
   var variant=variantAt?.Invoke(e.TimeMs)??(pitch,direction);
   foreach(var slot in candidates.Where(r=>r.Agent==agent).GroupBy(r=>r.Slot))foreach(var (route,weight) in Variants(slot.ToArray(),variant.Item1,variant.Item2))if(weight>1e-6)started.Add((route,e,weight));
  }
  var result=new List<Layer>();
  // Resolve the next montage start per native slot once. An already-finished
  // incoming montage still interrupts an older loop, so retain source history
  // here rather than trimming it by an invented maximum animation duration.
  var incomingBySlot=new Dictionary<(string Slot,long Start),(long Time,double Blend)>();
  foreach(var slot in started.GroupBy(x=>x.R.Slot))
  {
   var starts=slot.GroupBy(x=>x.E.TimeMs).OrderBy(g=>g.Key).ToArray();
   for(var i=0;i+1<starts.Length;i++)incomingBySlot.Add((slot.Key,starts[i].Key),(starts[i+1].Key,starts[i+1].First().R.BlendIn));
  }
  foreach(var (r,e,variant) in started)
  {
   var age=(time-e.TimeMs)/1000d;var (position,end)=Position(r,age);var weight=r.BlendIn>0?Math.Clamp(age/r.BlendIn,0,1):1;long? stopped=r.StopWithEffect?e.StopMs:null;var stopBlend=r.BlendOut;
   if(incomingBySlot.TryGetValue((r.Slot,e.TimeMs),out var incoming)&&(stopped is null||incoming.Time<stopped)){stopped=incoming.Time;stopBlend=incoming.Blend;}
   if(end is { } natural&&r.AutoBlendOut){if(age>=natural)continue;if(r.BlendOut>0)weight*=Math.Clamp((natural-age)/r.BlendOut,0,1);}
   if(stopped is { } stop&&time>=stop)weight*=stopBlend>0?Math.Clamp(1-(time-stop)/1000d/stopBlend,0,1):0;
   if(weight<=1e-6)continue;var segment=r.Segments.LastOrDefault(s=>s.Start<=position+1e-9)??r.Segments[0];var seconds=Math.Clamp(segment.AnimStart+Math.Max(0,position-segment.Start)*segment.Rate,segment.AnimStart,segment.AnimEnd);
   result.Add(new(r,segment.Clip,seconds,weight*variant,e.TimeMs,"recorded owner FXC or native-CDO-bound recorded gunfire; native TP montage segments/sections/blends; slot branch and nearest play-edge pitch/direction selection reconstructed where graph unavailable"));
  }
  return result;
 }
 static Transform Mix(Transform a,Transform b,double weight){var w=(float)Math.Clamp(weight,0,1);return new(Quaternion.Normalize(Quaternion.Slerp(a.Q,b.Q,w)),Vector3.Lerp(a.T,b.T,w),Vector3.Lerp(a.S,b.S,w));}
 static Transform Value(Clip c,int bone,int frame)
 {
  var i=c.Offset+(frame*c.Bones.Length+bone)*10;var d=c.Values;var q=new Quaternion(d[i],d[i+2],d[i+1],-d[i+3]);var result=new Transform(q.LengthSquared()>1e-12?Quaternion.Normalize(q):Quaternion.Identity,new Vector3(d[i+4],d[i+6],d[i+5])*.01f,new(d[i+7],d[i+9],d[i+8]));
  if(!Finite(result.Matrix))throw new InvalidDataException("Nonfinite native TP channel: "+c.Name);return result;
 }
 internal static Transform Sample(Clip c,int bone,double seconds)
 {var frame=Math.Clamp(seconds*c.Rate,0,c.Frames-1);var a=(int)Math.Floor(frame);return Mix(Value(c,bone,a),Value(c,bone,Math.Min(c.Frames-1,a+1)),frame-a);}
 static bool Finite(Matrix4x4 m)=>float.IsFinite(m.M11)&&float.IsFinite(m.M12)&&float.IsFinite(m.M13)&&float.IsFinite(m.M21)&&float.IsFinite(m.M22)&&float.IsFinite(m.M23)&&float.IsFinite(m.M31)&&float.IsFinite(m.M32)&&float.IsFinite(m.M33)&&float.IsFinite(m.M41)&&float.IsFinite(m.M42)&&float.IsFinite(m.M43);
 static bool Descendant(int index,string bone,string[] names,int[] parents){for(var guard=0;index>=0&&guard<names.Length;guard++,index=parents[index])if(names[index]==bone)return true;return false;}
 internal static string NormalizeSlot(string slot)=>slot.Replace("_","",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal).ToLowerInvariant() switch{"upperbody"=>"UpperBody","fullbody" or "fullbodyoverride"=>"FullBody","lowerbody"=>"LowerBody","lowerbodyjump"=>"LowerBodyJump","face"=>"Face",_=>slot};
 static bool Selected(Route r,int i,string[] names,int[] parents)
 {
  if(names[i] is "Skeleton" or "Root")return false;
  if(r.Filter.Length>0)return r.Filter.Any(b=>Descendant(i,b,names,parents));
  var upper=Descendant(i,"Spine1",names,parents)||Descendant(i,"MasterWeaponAim",names,parents);
  return NormalizeSlot(r.Slot) switch{"UpperBody"=>upper&&!Descendant(i,"Head",names,parents),"FullBody"=>!Descendant(i,"Head",names,parents),"LowerBody" or "LowerBodyJump"=>false,"Face"=>false,_=>false};
 }
 static double Smooth(double a,double b,double value){var t=Math.Clamp((value-a)/(b-a),0,1);return t*t*(3-2*t);}
 internal static IReadOnlyList<Layer> BaseLayers(Data data,string agent,long time,Held? held,Motion? motion)
 {
  if(held is null||time<held.StartMs)return [];var bases=data.Bases.Where(b=>b.Agent==agent&&b.EquipmentClass==held.EquipmentClass).ToArray();if(bases.Length==0)return [];
  var slots=new Dictionary<string,BaseSlot>(StringComparer.Ordinal);foreach(var b in bases)foreach(var slot in b.Slots)slots[slot.Key]=slot.Value;
  BaseSlot? Slot(string name,string? fallback=null)=>slots.GetValueOrDefault(name)??(fallback is null?null:slots.GetValueOrDefault(fallback));
  var move=Smooth(12,65,Math.Max(0,motion?.Speed??0));var run=Smooth(255,440,Math.Max(0,motion?.Speed??0));var crouch=Math.Clamp(motion?.Crouch??0,0,1);var layers=new List<Layer>();
  void Add(BaseSlot? source,double weight,bool gait)
  {
   if(source is null||weight<=1e-6||!data.Clips.TryGetValue(source.Clip,out var clip))return;
   var seconds=gait&&motion is not null?Math.Max(0,motion.Cycle)*clip.Length*source.Rate:Math.Max(0,(time-held.StartMs)/1000d)*source.Rate;
   if(source.Loop&&clip.Length>0)seconds%=clip.Length;
   var route=new Route(agent,"","native CDO upper-body base / "+held.EquipmentClass,"UpperBody",Math.Max(.001,clip.Length),1,0,0,0,false,false,[],[],[],null,null,held.EquipmentClass);
   layers.Add(new(route,source.Clip,seconds,weight,held.StartMs,"recorded equipped class; native CharacterAnimsUpperBody3P slots/rate/loop; equip-relative loop phase, upper mask and speed/crouch/gait mixing reconstructed; native lower slots retained as evidence only"));
  }
  var idle=Slot("idle");var walk=Slot("walk","idle");var running=Slot("run","walk")??idle;var crouchIdle=Slot("crouch_idle","idle");var crouchWalk=Slot("crouch_walk","walk")??crouchIdle;
  Add(idle,(1-move)*(1-crouch),false);Add(walk,move*(1-run)*(1-crouch),slots.ContainsKey("walk"));Add(running,move*run*(1-crouch),slots.ContainsKey("run")||slots.ContainsKey("walk"));Add(crouchIdle,(1-move)*crouch,false);Add(crouchWalk,move*crouch,slots.ContainsKey("crouch_walk")||slots.ContainsKey("walk"));return layers;
 }
 internal static Transform Retarget(Transform sample,Transform sourceRest,Transform targetRest,string mode)
 {
  var rotation=Matrix4x4.CreateFromQuaternion(targetRest.Q)*Matrix4x4.Transpose(Matrix4x4.CreateFromQuaternion(sourceRest.Q))*Matrix4x4.CreateFromQuaternion(sample.Q);
  var translation=mode=="Skeleton"?targetRest.T:sample.T+targetRest.T-sourceRest.T;
  if(mode=="AnimationScaled"&&sourceRest.T.Length()>1e-6)translation=sample.T*(targetRest.T.Length()/sourceRest.T.Length());
  var ratio=new Vector3(Math.Abs(sourceRest.S.X)>1e-8f?sample.S.X/sourceRest.S.X:1,Math.Abs(sourceRest.S.Y)>1e-8f?sample.S.Y/sourceRest.S.Y:1,Math.Abs(sourceRest.S.Z)>1e-8f?sample.S.Z/sourceRest.S.Z:1);
  return new(Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotation)),translation,targetRest.S*ratio);
 }
 internal static Result Apply(Data data,int player,string agent,long time,double pitch,double direction,string[] names,int[] parents,Matrix4x4[] bind,string[] modes,Matrix4x4[] local,IReadOnlyList<RecordedAbilityEffects.Effect> effects,Func<long,(double Pitch,double Direction)>? variantAt=null,Motion? motion=null,Held? held=null)
 {
  // Native equipped base slots remain underneath finite FXC montage layers, so
  // a completed throw returns to the actual held hand pose rather than rifle gait.
  var layers=BaseLayers(data,agent,time,held,motion).Concat(Layers(data,player,agent,time,pitch,direction,effects,variantAt)).ToArray();if(layers.Length==0)return None;var applied=false;var arms=false;var working=(Matrix4x4[])local.Clone();
  foreach(var group in layers.GroupBy(l=>(l.StartMs,l.Route.Fxc,l.Route.Slot)))
  {
   for(var i=0;i<names.Length;i++)
   {
    var weight=0d;Transform target=default;
    foreach(var layer in group)
    {
     if(!Selected(layer.Route,i,names,parents)||!data.Clips.TryGetValue(layer.Clip,out var clip))continue;
     // An additive without its graph-qualified reference is evidence only;
     // never treat native deltas as an absolute body pose.
     if(clip.Additive){Note("TP additive layer retained as evidence, not applied without graph-qualified reference: "+clip.Name);continue;}
     var bone=Array.IndexOf(clip.Bones,names[i]);if(bone<0||clip.Keyed[bone]!='1'||clip.Reliable[bone]!='1')continue;
     var source=Array.IndexOf(clip.Skeleton.Names,names[i]);if(source<0)continue;var sp=clip.Skeleton.Parents[source];var tp=parents[i];if(sp>=0&&(tp<0||clip.Skeleton.Names[sp]!=names[tp]))continue;
     var sample=Retarget(Sample(clip,bone,layer.Seconds),clip.Skeleton.Rest[source],Transform.Of(bind[i]),modes[i]);
     target=weight==0?sample:Mix(target,sample,layer.Weight/(weight+layer.Weight));weight+=layer.Weight;
    }
    if(weight<=1e-6)continue;working[i]=Mix(Transform.Of(working[i]),target,weight).Matrix;applied=true;if(Descendant(i,"L_Clavicle",names,parents)||Descendant(i,"R_Clavicle",names,parents))arms=true;
   }
  }
  if(applied)Array.Copy(working,local,local.Length);
  return applied?new(true,arms,layers,"Native TP ability base/montage from recorded equipment and owner FXC/gunfire; source-rest to agent-rest retarget once; unselected gait/root/face preserved; slot mask and play-edge angle selection inferred where native graph unavailable"):None;
 }
 internal static Result Apply(int player,string agent,long time,double pitch,double direction,string[] names,int[] parents,Matrix4x4[] bind,string[] modes,Matrix4x4[] local,bool dead,Func<long,(double Pitch,double Direction)>? variantAt=null,Motion? motion=null,Held? held=null,IReadOnlyList<RecordedAbilityEffects.Effect>? effectsOverride=null)
 {
  if(dead||!Enabled)return None;
  try{return Apply(Load(),player,agent,time,pitch,direction,names,parents,bind,modes,local,effectsOverride??(RecordedAbilityEffects.Available?RecordedAbilityEffects.LoadBundled().Effects:[]),variantAt,motion,held);}catch(Exception error)when(error is InvalidDataException or InvalidOperationException or ArgumentException){Note("TP sample: "+error.Message);return None;}
 }
}
