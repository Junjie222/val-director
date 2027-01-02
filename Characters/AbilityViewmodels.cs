using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// First-person ability viewmodels for every recorded ability class (source-vfx/ability-pov, staged by the ability preparation tool):
// the native 1P montages and sequences named by each ability's FXC Comp_FXC_PlayAnimation components and CDO slot maps, the equippable
// 1P mesh with its SCS attachments (Sova's bow and arrow, Gekko's creatures, Jett's knives), the FXC 1P particle components attached to
// hand/mesh sockets (Reyna's Leer orb, Miks' finger glows) and the recorded owner EffectManager play/stop edges that anchor them. A
// montage plays from its recorded FXC play edge and stops at its recorded FXC stop (StopAnimWhenEffectIsDestroyed) or when a later
// montage takes the same slot group, blending with the native BlendIn/BlendOut times; slot sequences play at their native RateScale.
// INFERRED (labelled in the bundle): the default attach socket, the bow's hold state, slot bone filters, the arrow hiding from the
// recorded release, the generic VFX UV transform order and particle attach targets. MVM_ABILITY_POV_OFF=1 = old presentation;
// MVM_ABILITY_POV_FX_OFF=1 keeps the viewmodels and drops their 1P particles.
internal static class AbilityViewmodels
{
 internal sealed record Layer(string Target,string Clip,double Seconds,double Weight,string[] BoneFilter);
 internal sealed record Pose(string ArmsReference,string? ArmsIdle,double IdleSeconds,string? ArmsRun,string? ArmsWalk,string? ArmsCrouchWalk,string? GunBase,double GunBaseSeconds,bool GunBaseLoops,string? GunRun,IReadOnlyList<Layer> Layers,string[] HiddenComponents,string Phase,string Evidence)
 {internal IReadOnlyList<HandEffect> Effects{get;init;}=[];internal double BaseSeconds{get;init;}internal int? ResourceCount{get;init;}
  // The hands of a gun looked through its sight, and how they walk and run then; null for everything that is not aimed.
  internal string? ArmsAim{get;init;}internal string? ArmsAimRun{get;init;}internal string? ArmsAimWalk{get;init;}internal string? ArmsAimCrouchWalk{get;init;}}
 internal sealed record Segment(string Clip,double StartPos,double AnimStart,double AnimEnd,double Rate);
 internal sealed record Section(string Name,string Next,double Time);
 internal sealed record Montage(string Fxc,string Target,string Name,double Length,double RateScale,double PlayRate,double BlendIn,double BlendOut,bool AutoBlendOut,bool StopWithEffect,Segment[] Segments,Section[] Sections,string[] BoneFilter){internal double StartTime{get;init;}internal double[] MotionDirections{get;init;}=[];}
 internal sealed record Ability(string EquipmentClass,string Agent,string Library,IReadOnlyDictionary<string,string> Slots,Montage[] Montages,string? Rig,(string Component,string Fxc)[] Hides,Particle[] Particles)
 {
  // The set says that this ability holds a thing it could not make.
  internal bool ThingMissing{get;init;}
 }
 // A 1P particle component: its system, the socket it rides (arms, 1P mesh or camera) and its relative transform, in UE terms.
 internal sealed record Particle(string Fxc,string Component,string System,string Target,string? Bone,double[] SocketQ,double[] SocketT,double[] SocketS,double[] RelQ,double[] RelT,double[] RelS);
 internal sealed record HandEffect(Particle Spec,long PlayMs,long? StopMs,bool Continuous);
 internal sealed record Effect(int CharacterGuid,string Fxc,long PlayMs,long? StopMs,bool Continuous)
 {
  internal RecordedPawnSpan? OwnerPawn{get;init;}
  internal bool OwnerActiveAt(long timeMs)=>OwnerPawn?.Contains(timeMs)??true;
  internal long LimitOwnerEnd(long endExclusive)=>OwnerPawn?.LimitEnd(endExclusive)??endExclusive;
 }
 internal sealed record Surface(Vector3 Emission,bool Additive,string Evidence);
 static readonly object gate=new();static AbilityViewmodels.Data? bundled;static string? loadedDirectory;const string ListFile="ability-pov/ability-pov.json";
 static readonly ConditionalWeakTable<System.Windows.Media.Media3D.Material,Surface> surfaces=new();
 internal static bool Enabled=>Environment.GetEnvironmentVariable("MVM_ABILITY_POV_OFF")!="1"&&NativeVfx.AbilityPatchCompatible;
 internal static bool FxEnabled=>Environment.GetEnvironmentVariable("MVM_ABILITY_POV_FX_OFF")!="1";
 internal static bool Available=>EffectSets.FolderOf(ListFile) is not null;
 internal sealed class Data
 {
  internal required JsonDocument Document;internal required byte[] Animation;internal required IReadOnlyDictionary<string,Ability> Abilities;internal required IReadOnlyList<Effect> Effects;internal required IReadOnlyDictionary<string,double> RateScales;
  // Where a rig's files are (by its code), and the other game version an ability was made from (by equipment class; absent = the match's own).
  internal IReadOnlyDictionary<string,string> Folders{get;init;}=new Dictionary<string,string>();internal IReadOnlyDictionary<string,string> OtherVersion{get;init;}=new Dictionary<string,string>();
  internal JsonElement Root=>Document.RootElement;
 }
 // A bundle whose ability data fails its pins or schema leaves the layer off (LoadFailure says why); the POV keeps working.
 internal static string? LoadFailure{get;private set;}
 internal static Data? Load()
 {
  var folders=EffectSets.FoldersOf(ListFile);if(folders.Count==0)return null;
  // The app's own match keeps every ability of its bundle; any other match loads the abilities of its agents only.
  var roster=ReplayPacks.Active.BuiltIn?null:EffectSets.Current.Roster;var key=string.Join('|',folders)+"#"+(roster is null?"*":string.Join(',',roster.Order(StringComparer.OrdinalIgnoreCase)));
  lock(gate)
  {
   if(string.Equals(loadedDirectory,key,StringComparison.OrdinalIgnoreCase))return bundled;
   loadedDirectory=key;bundled=null;LoadFailure=null;var library=new PovLibrary(roster);
   foreach(var folder in folders)try{library.Add(folder);}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException){LoadFailure??=error.Message;}
   if(library.Empty)return null;
   try{return bundled=Read(library);}catch(Exception error)when(error is InvalidDataException or IOException or JsonException or KeyNotFoundException or InvalidOperationException){LoadFailure=error.Message;return null;}
  }
 }
 internal static Data Read(PovLibrary library)
 {
  {
   var (doc,bin)=library.Build();var root=doc.RootElement;
   static string[] Strings(JsonElement e)=>e.ValueKind==JsonValueKind.Array?e.EnumerateArray().Select(x=>x.GetString()!).ToArray():[];
   static double[] D(JsonElement e,string name,params double[] fallback)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.Array?v.EnumerateArray().Select(x=>x.GetDouble()).ToArray():fallback;
   var abilities=new Dictionary<string,Ability>(StringComparer.Ordinal);
   foreach(var a in root.GetProperty("abilities").EnumerateArray())
   {
    var montages=a.GetProperty("montages").EnumerateArray().Select(m=>new Montage(m.GetProperty("fxc").GetString()!,m.GetProperty("target").GetString()!,m.GetProperty("montage").GetString()!,m.GetProperty("length").GetDouble(),m.GetProperty("rate_scale").GetDouble(),
     m.TryGetProperty("play_rate",out var pr)&&pr.ValueKind==JsonValueKind.Number?pr.GetDouble():1,m.GetProperty("blend_in").GetDouble(),m.GetProperty("blend_out").GetDouble(),m.GetProperty("auto_blend_out").ValueKind!=JsonValueKind.False,m.GetProperty("stop_with_effect").GetBoolean(),
     m.GetProperty("segments").EnumerateArray().Select(s=>new Segment(s.GetProperty("clip").GetString()!,s.GetProperty("start_pos").GetDouble(),s.GetProperty("anim_start").GetDouble(),s.GetProperty("anim_end").GetDouble(),s.GetProperty("rate").GetDouble())).ToArray(),
     m.GetProperty("sections").EnumerateArray().Select(s=>new Section(s.GetProperty("name").GetString()!,s.GetProperty("next").GetString()!,s.GetProperty("time").GetDouble())).OrderBy(s=>s.Time).ToArray(),
     m.TryGetProperty("bone_filter",out var bf)?Strings(bf):[]){StartTime=m.TryGetProperty("start_time",out var st)&&st.ValueKind==JsonValueKind.Number?st.GetDouble():0,MotionDirections=m.TryGetProperty("motion_directions_degrees",out var md)&&md.ValueKind==JsonValueKind.Array?md.EnumerateArray().Select(x=>x.GetDouble()).ToArray():m.TryGetProperty("motion_direction_degrees",out var direction)&&direction.ValueKind==JsonValueKind.Number?[direction.GetDouble()]:[]}).ToArray();
    var rig=a.TryGetProperty("rig",out var r)&&r.ValueKind==JsonValueKind.String?r.GetString():null;var hides=new List<(string,string)>();
    if(rig is not null)foreach(var g in root.GetProperty("rigs").EnumerateArray())if(g.GetProperty("code").GetString()==rig)foreach(var at in g.GetProperty("attachments").EnumerateArray())if(at.TryGetProperty("hide_from_fxc",out var hf))hides.Add((at.GetProperty("component").GetString()!,hf.GetString()!));
    var particles=a.TryGetProperty("particles",out var ps)?ps.EnumerateArray().Select(p=>{var sk=p.GetProperty("socket");var rel=p.GetProperty("relative");
     return new Particle(p.GetProperty("fxc").GetString()!,p.GetProperty("component").GetString()!,p.GetProperty("particle").GetString()!,p.GetProperty("target").GetString()!,sk.ValueKind==JsonValueKind.Object?sk.GetProperty("bone").GetString():null,
      D(sk,"rotation_ue_quat",0,0,0,1),D(sk,"translation_ue_cm",0,0,0),D(sk,"scale",1,1,1),D(rel,"rotation_ue_quat",0,0,0,1),D(rel,"translation_ue_cm",0,0,0),D(rel,"scale",1,1,1));}).ToArray():[];
    if(particles.Any(p=>p.Target is not("arms" or "gun" or "camera")||p.Target!="camera"&&p.Bone is null||p.Target=="gun"&&rig is null))throw new InvalidDataException("Ability viewmodel particle attachment is invalid.");
    var ability=new Ability(a.GetProperty("equipment_class").GetString()!,a.GetProperty("agent").GetString()!,a.GetProperty("library").GetString()!,a.GetProperty("slots").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetString()!,StringComparer.Ordinal),montages,rig,hides.ToArray(),particles){ThingMissing=a.TryGetProperty("mesh_missing",out var lost)&&lost.ValueKind==JsonValueKind.True};
    if(montages.Any(m=>m.Length<=0||m.Segments.Length==0||m.Sections.Length==0)||!ability.Slots.ContainsKey("arms_reference"))throw new InvalidDataException("Ability viewmodel montage data is incomplete: "+ability.EquipmentClass);abilities.Add(ability.EquipmentClass,ability);
   }
   var effects=(root.TryGetProperty("recorded_effects",out var recorded)&&recorded.ValueKind==JsonValueKind.Array?recorded.EnumerateArray():default).Select(e=>new Effect(e.GetProperty("character_guid").GetInt32(),e.GetProperty("fxc").GetString()!,e.GetProperty("play_ms").GetInt64(),e.GetProperty("stop_ms").ValueKind==JsonValueKind.Number?e.GetProperty("stop_ms").GetInt64():null,e.GetProperty("continuous").GetBoolean())).OrderBy(e=>e.PlayMs).ToArray();
   var rates=root.GetProperty("clips").EnumerateArray().GroupBy(c=>c.GetProperty("name").GetString()!).ToDictionary(g=>g.Key,g=>g.First().TryGetProperty("rate_scale",out var rs)&&rs.ValueKind==JsonValueKind.Number?rs.GetDouble():1,StringComparer.Ordinal);
   return new Data{Document=doc,Animation=bin,Abilities=abilities,Effects=effects,RateScales=rates,Folders=library.Rigs,OtherVersion=library.OtherVersion};
  }
 }
 // The held things that cannot be drawn, by the library code of their hands: not made, or their files cannot be read. An ability that
 // holds nothing (an arms-only cast) is not one of them.
 internal static HashSet<string> Itemless(IEnumerable<Ability> abilities,Func<string,bool> loaded,IEnumerable<string> failed)
  =>[..abilities.Where(a=>a.ThingMissing||a.Rig is { } rig&&!loaded(rig)).Select(a=>a.Library),..failed.Where(code=>!loaded(code))];
 internal static bool Supports(string equipmentClass)=>Enabled&&Load() is { } d&&d.Abilities.ContainsKey(equipmentClass);
 // Native clips are replay-independent, but FXC play/stop observations are not.
 // The original bundle embeds Pearl's edges; another replay must provide its own
 // hash-pinned layer, and an absent layer must never borrow Pearl character GUIDs.
 static readonly ConditionalWeakTable<RecordedAbilityEffects.Data,Effect[]> replayEffectProjections=new();
 internal static IReadOnlyList<Effect> EffectsForReplay(Data data)=>ReplayPacks.Active.BuiltIn?data.Effects:replayEffectProjections.GetValue(RecordedAbilityEffects.LoadBundled(),d=>d.Effects.Select(e=>new Effect(e.CharacterGuid,e.Path,e.TimeMs,e.StopMs,e.Kind=="play"){OwnerPawn=e.OwnerPawn}).ToArray());
 // Montage position after `elapsed` seconds of play: sections advance to their Next; a missing Next ends the montage (UE semantics).
 static (double Position,double? NaturalEnd) Position(Montage m,double elapsed)
 {
  var rate=Math.Max(1e-6,m.RateScale*m.PlayRate);var start=Math.Clamp(m.StartTime,0,m.Length);var section=m.Sections.LastOrDefault(s=>s.Time<=start)??m.Sections[0];var offset=Math.Max(0,start-section.Time);var remaining=elapsed*rate+offset;var played=-offset;
  for(var guard=0;guard<4096;guard++)
  {
   var index=Array.IndexOf(m.Sections,section);var end=index+1<m.Sections.Length?m.Sections[index+1].Time:m.Length;var span=Math.Max(0,end-section.Time);
   if(remaining<span)return(section.Time+remaining,null);remaining-=span;played+=span;
   var next=m.Sections.FirstOrDefault(s=>s.Name==section.Next);if(next is null)return(end,played/rate);section=next;if(span<=1e-9&&next==m.Sections[index])return(end,null);
  }
  return(m.Length,null);
 }
 static (string Clip,double Seconds) SegmentAt(Montage m,double position)
 {
  var segment=m.Segments.LastOrDefault(s=>s.StartPos<=position+1e-9)??m.Segments[0];return(segment.Clip,segment.AnimStart+Math.Max(0,position-segment.StartPos)*segment.Rate);
 }
 // A pure native montage sample for explicitly labelled graph/equip fallbacks.
 // It creates no recorded effect, cast or timestamp; the caller owns the source
 // readiness/equipment window and must not add this sample to the FXC inventory.
 internal static IReadOnlyList<Layer> SampleMontageLayers(Ability ability,string fxc,double elapsedSeconds)
 {
  if(!double.IsFinite(elapsedSeconds)||elapsedSeconds<0)return [];var layers=new List<Layer>();
  foreach(var montage in ability.Montages.Where(m=>m.Fxc==fxc))
  {
   var(position,end)=Position(montage,elapsedSeconds);if(montage.AutoBlendOut&&end is{ } naturalEnd&&elapsedSeconds>=naturalEnd)continue;
   var weight=montage.BlendIn<=0?1:Math.Clamp(elapsedSeconds/montage.BlendIn,0,1);
   if(montage.AutoBlendOut&&end is{ } natural&&montage.BlendOut>0)weight*=Math.Clamp((natural-elapsedSeconds)/montage.BlendOut,0,1);
   if(weight<=1e-6)continue;var(clip,seconds)=SegmentAt(montage,position);layers.Add(new(montage.Target,clip,seconds,weight,montage.BoneFilter));
  }
  return layers;
 }
 internal sealed record Instance(string Fxc,string Target,string Montage,long StartMs,long? StopMs,double StopBlend,double Weight,string Clip,double Seconds,bool Ended);
 static Effect[] EquipmentEffects(IReadOnlyList<Effect> effects,AbilityData.Equipment equipment,long timeMs)=>effects.Where(e=>e.CharacterGuid==equipment.CharacterGuid&&e.PlayMs>=equipment.StartMs&&e.PlayMs<equipment.EndMsExclusive&&e.PlayMs<=timeMs&&e.OwnerActiveAt(timeMs)).ToArray();
 // Every montage instance of this ability window at `timeMs`, from the recorded owner FXC edges inside the recorded equipment interval.
 internal static IReadOnlyList<Instance> Instances(Data data,Ability ability,AbilityData.Equipment equipment,long timeMs,IReadOnlyList<Effect>? recordedEffects=null,Func<int,long,double?>? directionAt=null)
  =>Instances(ability,equipment,timeMs,EquipmentEffects(recordedEffects??EffectsForReplay(data),equipment,timeMs),directionAt);
 static IReadOnlyList<Instance> Instances(Ability ability,AbilityData.Equipment equipment,long timeMs,IReadOnlyList<Effect> effects,Func<int,long,double?>? directionAt)
 {
  double? MotionDirection(Effect effect)
  {
   var match=MatchData.LoadBundled();var player=equipment.Player;var start=effect.PlayMs;
   if(match.Sample(player,start) is not{Alive:true} a)return null;
   var end=effect.LimitOwnerEnd(equipment.EndMsExclusive);
   foreach(var step in new long[]{100,160,50})if(match.Sample(player,Math.Min(start+step,end-1)) is{Alive:true} b)
   {var dx=b.NativeRootCm.X-a.NativeRootCm.X;var dy=b.NativeRootCm.Y-a.NativeRootCm.Y;var distance=dx*dx+dy*dy;if(distance>=25&&distance<1e6)return BodyMotion.Direction(dx,dy,a.ViewYawDeg);}
   return null;
  }
  var started=new List<(Montage M,Effect E)>();foreach(var e in effects)
  {
   var candidates=ability.Montages.Where(m=>m.Fxc==e.Fxc).ToArray();
   var angle=candidates.Any(m=>m.MotionDirections.Length>0)?(directionAt is null?MotionDirection(e):directionAt(equipment.Player,e.PlayMs)):null;
   foreach(var group in candidates.GroupBy(m=>m.Target))
   {
    var selected=angle is { } direction&&double.IsFinite(direction)?group.Where(m=>m.MotionDirections.Length>0).OrderBy(m=>m.MotionDirections.Min(d=>Math.Abs(Math.IEEERemainder(direction-d,360)))).FirstOrDefault():null;
    foreach(var m in group)if(m.MotionDirections.Length==0||ReferenceEquals(m,selected))started.Add((m,e));
   }
  }
  var result=new List<Instance>();
  for(var i=0;i<started.Count;i++)
  {
   var (m,e)=started[i];var age=(timeMs-e.PlayMs)/1000d;long? stop=null;var blend=m.BlendOut;
   if(m.StopWithEffect&&e.StopMs is { } s&&s<=timeMs){stop=s;}
   // A later montage on the same slot group stops this one with the newcomer's BlendIn (one montage per slot group at a time).
   foreach(var (n,ne) in started.Skip(i+1))if(n.Target==m.Target&&(n.BoneFilter.Length==0)==(m.BoneFilter.Length==0)&&ne.PlayMs>=e.PlayMs&&(stop is null||ne.PlayMs<stop)){stop=ne.PlayMs;blend=n.BlendIn;break;}
   var (position,naturalEnd)=Position(m,age);var ended=false;
   var weight=m.BlendIn<=0?1:Math.Clamp(age/m.BlendIn,0,1);
   if(naturalEnd is { } natural&&m.AutoBlendOut)
   {
    // Auto blend-out begins BlendOut before the natural end; at the end the instance is gone.
    if(age>=natural)ended=true;else if(m.BlendOut>0)weight*=Math.Clamp((natural-age)/m.BlendOut,0,1);
    if(stop is { } st2&&(st2-e.PlayMs)/1000d>=natural)stop=null;
   }
   if(stop is { } stopped){var since=(timeMs-stopped)/1000d;if(since>=0)weight*=blend<=0?0:Math.Clamp(1-since/blend,0,1);}
   if(ended||weight<=1e-6){result.Add(new(m.Fxc,m.Target,m.Name,e.PlayMs,stop,blend,0,"",0,true));continue;}
   var (clip,seconds)=SegmentAt(m,position);result.Add(new(m.Fxc,m.Target,m.Name,e.PlayMs,stop,blend,weight,clip,seconds,false));
  }
  return result;
 }
 internal static Pose WithAim(Pose pose,IReadOnlyDictionary<string,string> slots){string? S(string key)=>slots.GetValueOrDefault(key);return pose with{ArmsAim=S("arms_aim"),ArmsAimRun=S("arms_aim_run"),ArmsAimWalk=S("arms_aim_walk"),ArmsAimCrouchWalk=S("arms_aim_crouch_walk")};}
 internal static PovRigAnimation.AbilityRequest? Select(ReplayFrame frame,int player,AbilityData.Equipment equipment,IReadOnlyList<Effect>? recordedEffects=null)
 {
  if(!Enabled||Load() is not { } data||!data.Abilities.TryGetValue(equipment.ClassName,out var ability))return null;
  var match=MatchData.LoadBundled();if(player<0||player>=match.Players.Count||match.Players[player].AgentCodename!=ability.Agent)return null;
  var t=frame.TimeMs;var equipmentEffects=EquipmentEffects(recordedEffects??EffectsForReplay(data),equipment,t);var instances=Instances(ability,equipment,t,equipmentEffects,null);var layers=new List<Layer>();
  foreach(var i in instances.Where(i=>!i.Ended&&i.Weight>0))layers.Add(new(i.Target,i.Clip,i.Seconds,i.Weight,ability.Montages.First(m=>m.Name==i.Montage&&m.Target==i.Target).BoneFilter));
  string? S(string key)=>ability.Slots.TryGetValue(key,out var v)?v:null;
  // Slot sequences play at their native RateScale (sequence players apply it; montage segments use their own AnimPlayRate).
  double Rate(string? clip)=>clip is not null&&data.RateScales.TryGetValue(clip,out var rate)?rate:1;var held=(t-equipment.StartMs)/1000d;
  // Gun base: the anim graph's idle sequence; while a charge FXC is live after its draw montage has ended, the graph's hold sequence (INFERRED state).
  var gunBase=S("gun_idle");var gunSeconds=held*Rate(gunBase);var gunLoops=true;
  if(S("gun_hold") is { } hold)foreach(var i in instances.Where(i=>i.Target=="gun"&&i.Ended))
  {
   var source=equipmentEffects.FirstOrDefault(e=>e.Fxc==i.Fxc&&e.PlayMs==i.StartMs);var m=ability.Montages.First(x=>x.Name==i.Montage&&x.Target=="gun");
   if(source is{Continuous:true}&&(source.StopMs is null||source.StopMs>t)&&!m.StopWithEffect&&m.BoneFilter.Length==0){var natural=Position(m,1e6).NaturalEnd??m.Length;gunBase=hold;gunSeconds=Math.Max(0,(t-i.StartMs)/1000d-natural)*Rate(hold);gunLoops=true;}
  }
  var hidden=ability.Hides.Where(h=>equipmentEffects.Any(e=>e.Fxc==h.Fxc)).Select(h=>h.Component).ToArray();
  int? resourceCount=null;if(equipment.ClassName==HavenJettResources.DaggerClass&&RecordedAbilityEffects.Available)
  {resourceCount=RecordedAbilityEffects.AmmoAt(RecordedAbilityEffects.LoadBundled().Resources,equipment.ActorGuid,t);hidden=hidden.Concat(HavenJettResources.Hidden(resourceCount)).Distinct(StringComparer.Ordinal).ToArray();}
  // 1P particle components of the containers recorded inside this interval (continuous ones until their recorded stop plus a tail).
  var effects=new List<HandEffect>();
  if(FxEnabled)foreach(var p in ability.Particles)foreach(var e in equipmentEffects)
  {
   if(e.Fxc!=p.Fxc||p.Target=="camera"&&NativeVfxScene.DrawsOwnerCameraEffects(p.Fxc))continue;
   // Hush RedirectCast exports 8 inactive directional EffectParticles{0..315} and ProjectileSkelMeshProxy exports an inactive Fizzle1P.
   if(p.Fxc.Contains("Paprika",StringComparison.OrdinalIgnoreCase))
   {
    if(p.Component.Contains("Fizzle1P",StringComparison.OrdinalIgnoreCase)&&p.Fxc.Contains("ProjectileSkelMeshProxy",StringComparison.OrdinalIgnoreCase))continue;
    if(p.Fxc.Contains("RedirectCast",StringComparison.OrdinalIgnoreCase)&&p.Component.StartsWith("EffectParticles",StringComparison.OrdinalIgnoreCase)&&!p.Component.StartsWith("EffectParticles0",StringComparison.OrdinalIgnoreCase))continue;
   }
   if(e.Continuous?e.StopMs is { } stop&&t-stop>4000:t-e.PlayMs>8000)continue;effects.Add(new(p,e.PlayMs,e.StopMs,e.Continuous));
  }
  var top=instances.Where(i=>!i.Ended&&i.Weight>0&&i.Target=="arms").OrderBy(i=>i.StartMs).LastOrDefault();var phase=top is null?"idle":top.Montage;
  var evidence="Native 1P montages from recorded owner FXC play/stop edges ("+string.Join(", ",instances.Select(i=>i.Montage+"@"+i.StartMs+(i.StopMs is { } s?"-"+s:"")))+"); native BlendIn/BlendOut and sections; CDO idle/gait slots; "
   +"INFERRED: default attach socket, bow hold state after the draw montage, slot bone filters, arrow hidden from recorded release, particle attach targets; look aim offset, hand IK, anim-graph states and string-to-hand ModifyBone not evaluated";
  if(data.OtherVersion.TryGetValue(ability.EquipmentClass,out var builtFor))evidence+="; ability library built for "+builtFor+" and not compared with this replay's patch";
  if(resourceCount is not null)evidence+="; replicated dagger resource count="+resourceCount+"; INFERRED numbered floating knife visibility from native ThrowFXCArray/socket order; native visibility bytecode unavailable";
  if(ability.Montages.Any(m=>m.MotionDirections.Length>0))evidence+="; INFERRED native directional montage selection from recorded root displacement and owner view yaw; no dash-direction wire byte recovered";
  var pose=new Pose(ability.Slots["arms_reference"],S("arms_idle"),held*Rate(S("arms_idle")),S("arms_run"),S("arms_walk"),S("arms_crouch_walk"),gunBase,gunSeconds,gunLoops,S("gun_run"),layers,hidden,phase,evidence){Effects=effects,BaseSeconds=held*Rate(ability.Slots["arms_reference"]),ResourceCount=resourceCount};
  return new(ability.Library,phase,equipment.StartMs,false,evidence){Layered=WithAim(pose,ability.Slots)};
 }
 // Reviewed in the viewmodel (ability-pov review sheets): native 1P particle systems and emitter materials whose material graph is not
 // translated well enough to show a hand's width from the lens. They are left out rather than approximated; each reason is the finding.
 internal static readonly IReadOnlyDictionary<string,string> OmittedSystems=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["Thorne_E_1P_Activate"]="camera-anchored cast flash: its wisp/flare/dark-circle cards fill the screen as flat planes without the graph's masks",
  ["Thorne_4_1P_Activate"]="camera-anchored cast flash (same emitter set as Thorne_E_1P_Activate)",
  ["Thorne_Q_1P_HealSelf_Activate"]="camera-anchored cast flash (same emitter set as Thorne_E_1P_Activate)",
 };
 internal static readonly IReadOnlyDictionary<string,string> OmittedMaterials=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["VFX_Iris_fingersChargingUp_MAT"]="fingertip 'FakeLight' cards: the graph's radial mask is not translated, so they draw as white rectangles",
  ["SEQ_DiamondFB_dark_MAT_Inst"]="dark diamond flipbook: grey-transmittance shard cards without the graph's mask cover the hand",
  ["Vampire_Wisp_Smoke_X_Inst"]="grey-transmittance smoke cards darken a hard-edged square around the orb",
  ["wall_stretch"]="wall preview stretch gradient lacks its cross fade: a hard-edged band across the view",
  ["Paprika_E_BeadGlow_1P_MI"]="Hush wrist bead glow card: grey-transmittance channel-packed pattern without the graph's radial mask draws as a pixelated green square",
  ["Paprika_E_GlowAura_1P_MI"]="Hush equip glow aura card: grey-transmittance channel-packed pattern without the graph's radial mask draws as a pixelated green square",
  ["Paprika_E_BrainwaveEquipIdle_MI"]="Hush equip idle wave card: grey-transmittance graph without its mask draws as a flat rectangle",
  ["Paprika_E_BrainWave_Refract_MI"]="Hush equip swipe refract card: untranslated refraction graph draws as a flat rectangle",
  ["Paprika_C_BrainShockwave_1PBead_MI"]="Hush C bead shockwave card: untranslated grey-transmittance graph draws as a flat rectangle",
  ["Paprika_BrainWave_1P_Redirect_BeadSwipe_MI"]="Hush redirect swipe card: untranslated grey-transmittance graph draws as a flat rectangle",
 };
 static readonly List<string> failures=[];
 internal static void NoteFailure(long timeMs,string ability,string message){lock(failures)if(failures.Count<64)failures.Add($"{timeMs} {ability}: {message}");}
 internal static string[] Failures{get{lock(failures)return failures.ToArray();}}
 // ---- 1P particle sockets of a sampled viewmodel (PovRigAnimation registers them on the model it built; glTF metres, POV camera space)
 internal sealed record HandSocket(HandEffect Effect,System.Numerics.Matrix4x4 Camera);
 static readonly ConditionalWeakTable<Model3D,IReadOnlyList<HandSocket>> hands=new();
 internal static void Register(Model3D model,IReadOnlyList<HandSocket> sockets){if(sockets.Count>0)lock(hands)hands.AddOrUpdate(model,sockets);}
 // Resolve the native container identity for dedup; Hands maps these native socket matrices through the presentation transform.
 internal static IReadOnlyList<HandSocket> HandsOf(Model3D? model){if(model is null)return [];if(PovFeelModels.TryUnwrap(model,out var native,out _))return HandsOf(native);lock(hands)return hands.TryGetValue(model,out var sockets)?sockets:[];}
 // ---- clip and rig records merged into PovRigAnimation (supplementary library)
 internal static IEnumerable<JsonElement> Clips(Data data)=>data.Root.GetProperty("clips").EnumerateArray();
 internal static IEnumerable<JsonElement> Rigs(Data data)=>data.Root.GetProperty("rigs").EnumerateArray();
 // ---- generic VFX emissive materials (Sova's bow glow strips and string): native texture x linear HDR Emissive_ColorMult on the GPU path
 internal static bool TryGetSurface(System.Windows.Media.Media3D.Material material,out Surface? surface)=>surfaces.TryGetValue(material,out surface);
 internal static System.Windows.Media.Media3D.Material? Material(JsonElement descriptor,string directory)
 {
  if(!descriptor.TryGetProperty("vfx_emissive",out var v))return null;var tex=v.GetProperty("texture");var file=tex.GetProperty("file").GetString()!;var full=Path.GetFullPath(Path.Combine(directory,file));
  if(Path.IsPathRooted(file)||!full.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||ProjectSession.Hash(full)!=tex.GetProperty("sha256").GetString())throw new InvalidDataException("Ability viewmodel texture changed: "+file);
  BitmapSource source;using(var stream=File.OpenRead(full)){var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];source=frame.Format==PixelFormats.Bgra32?frame:new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);}
  int w=source.PixelWidth,h=source.PixelHeight;if(w>4096||h>4096)throw new InvalidDataException("Ability viewmodel texture exceeds bounded decode.");var px=new byte[w*h*4];source.CopyPixels(px,w*4,0);
  var turns=v.GetProperty("rotate_turns").GetDouble();var off=v.GetProperty("offset").EnumerateArray().Select(x=>x.GetDouble()).ToArray();var scale=v.GetProperty("scale").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
  // INFERRED UV order (graph not exported): UV*Scale, rotate about the centre by Rotate turns, then Offset; panner scroll is not animated.
  var output=new byte[px.Length];var c=Math.Cos(turns*2*Math.PI);var s=Math.Sin(turns*2*Math.PI);
  for(var y=0;y<h;y++)for(var x=0;x<w;x++)
  {
   var u=(x+.5)/w*scale[0]-.5;var q=(y+.5)/h*scale[1]-.5;var su=c*u-s*q+.5+off[0];var sv=s*u+c*q+.5+off[1];
   var sx=(int)Math.Floor((su-Math.Floor(su))*w)%w;var sy=(int)Math.Floor((sv-Math.Floor(sv))*h)%h;var a=(sy*w+sx)*4;var b=(y*w+x)*4;output[b]=px[a];output[b+1]=px[a+1];output[b+2]=px[a+2];output[b+3]=255;
  }
  var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,output,w*4);image.Freeze();var brush=new ImageBrush(image){TileMode=TileMode.Tile,Viewport=new Rect(0,0,1,1),ViewportUnits=BrushMappingMode.Absolute};brush.Freeze();
  var material=new EmissiveMaterial(brush);material.Freeze();var e=v.GetProperty("emission_linear").EnumerateArray().Select(x=>(float)x.GetDouble()).ToArray();
  lock(surfaces)surfaces.Add(material,new(new(e[0],e[1],e[2]),v.GetProperty("blend").GetString()=="additive",v.GetProperty("evidence").GetString()??""));return material;
 }
}
