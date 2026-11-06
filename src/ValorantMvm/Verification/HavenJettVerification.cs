using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// CPU-only source fixtures: these values are literal decoded Haven observations,
// including resets during rapid fire. They do not synthesize missing throw events.
internal static class HavenJettVerification
{
 // The aggregate runner chooses this overload. Resource arithmetic alone must
 // not accept a candidate which forgot to mount the native Jett supplement.
 // Catalog loading is CPU-only; pose/geometry and scene acceptance stay in
 // their separate native harnesses.
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();string? error=null;
  void Need(bool value,string why){if(!value)throw new InvalidDataException("Jett mounted catalog failed: "+why);checks.Add(why);}
  static string Text(JsonElement e,string name)=>e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
  static bool PinExists(string directory,JsonElement e)=>Text(e,"file").Length>0&&Text(e,"sha256").Length==64&&File.Exists(ReplayPacks.Inside(directory,Text(e,"file")));
  try
  {
   Run();checks.Add("ten decoded Haven resource fixtures");
   var knives=HavenJettKnives.Build(RecordedAbilityEffects.LoadBundled().Effects,MatchData.LoadBundled(),null);var throws=RecordedAbilityEffects.LoadBundled().Effects.Count(e=>e.Path.StartsWith(HavenJettKnives.ThrowPrefix,StringComparison.Ordinal));
   Need(knives.Count>0&&knives.All(k=>k.FlightSeconds>0&&k.EndMs>k.StartMs&&(k.End-k.Start).Length<=HavenJettKnives.RangeCm+1),"every recorded living throw flies a bounded path ("+knives.Count+" knives from "+throws+" throws)");
   Need(knives.Where(k=>k.Fan).GroupBy(k=>k.StartMs).All(g=>g.Count()==5),"a recorded right click throws five knives");
   var lethal=MatchData.LoadBundled().Kills.Where(k=>k.Weapon.Contains("Dagger",StringComparison.Ordinal)).ToArray();
   Need(lethal.All(k=>knives.Any(x=>x.Victim==k.Victim&&Math.Abs(x.StartMs-k.TimeMs)<=40)),"each dagger kill's knife ends on its recorded victim");
   Need(AbilityViewmodels.Enabled&&ThirdPersonAbilityAnimations.Enabled&&ThirdPersonAbilityAttachments.Enabled,"native FP, TP body and TP attachment layers enabled");
   var data=AbilityViewmodels.Load()??throw new InvalidDataException("Jett FP catalog unavailable: "+AbilityViewmodels.LoadFailure);
   Need(data.Abilities.TryGetValue(HavenJettResources.DaggerClass,out var ability)&&ability.Agent=="Wushu","mounted Wushu dagger ability");
   var clips=data.Root.GetProperty("clips").EnumerateArray().GroupBy(c=>Text(c,"name"),StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.Ordinal);
   const string throw5="/Game/Characters/Wushu/S0/Ability_X/FXC_Wushu_X_DaggerThrow5";
   const string quick="/Game/Characters/Wushu/S0/Ability_X/FXC_Wushu_X_DaggerEquipFast";
   foreach(var (fxc,suffix) in new[]{(throw5,"Attack05"),(quick,"Quick_Equip")})
   foreach(var (target,prefix) in new[]{("arms","FP"),("gun","AB")})
   {
    var name="ab1p:"+prefix+"_Wushu_S0_X_"+suffix;
    Need(clips.TryGetValue(name,out var clip)&&Text(clip,"target")==target&&Text(clip,"source_path").Contains("/1P/",StringComparison.Ordinal)&&Text(clip,"source_path").EndsWith(name[5..]+".uasset",StringComparison.Ordinal),"native FP clip "+name);
    Need(ability!.Montages.Any(m=>m.Fxc==fxc&&m.Target==target&&m.Segments.Any(s=>s.Clip==name)&&m.Length>0&&m.Sections.Length>0),"native FP route "+target+" "+fxc);
   }
   var body=ThirdPersonAbilityAnimations.Load();
   var slots=new Dictionary<string,ThirdPersonAbilityAnimations.BaseSlot>(StringComparer.Ordinal);
   foreach(var entry in body.Bases.Where(b=>b.Agent=="Wushu"&&b.EquipmentClass==HavenJettResources.DaggerClass))foreach(var slot in entry.Slots)slots[slot.Key]=slot.Value;
   foreach(var name in new[]{"idle","crouch_idle"})Need(slots.TryGetValue(name,out var slot)&&slot.Clip=="ab3p:TP_Wushu_S0_X_Idle_UB"&&slot.Loop&&body.Clips.ContainsKey(slot.Clip),"mounted native TP held "+name);
   foreach(var fxc in new[]{throw5,quick})Need(body.Routes.Any(r=>r.Agent=="Wushu"&&r.EquipmentClass==HavenJettResources.DaggerClass&&r.Fxc==fxc&&r.Slot=="UpperBody"&&r.Segments.Length>0&&r.Segments.All(s=>s.Clip.StartsWith("ab3p:TP_Wushu_",StringComparison.Ordinal)&&body.Clips.ContainsKey(s.Clip))),"mounted native TP body route "+fxc);
   var attachments=ThirdPersonAbilityAttachments.ReadDirectory(NativeVfx.DataDirectory);
   Need(attachments.Entries.TryGetValue("Wushu/"+HavenJettResources.DaggerClass,out var mountedRig),"mounted native TP owning rig");
   var rig=mountedRig??throw new InvalidDataException("Mounted Jett owning rig entry is absent.");var descriptor=rig.Descriptor;
   Need(Text(descriptor,"source_3p").EndsWith(":WeaponMesh3P",StringComparison.Ordinal)&&PinExists(rig.Directory,descriptor.GetProperty("rig")),"native TP owning mesh descriptor and asset");
   var socket=descriptor.GetProperty("attach_socket");
   Need(Text(socket,"bone")=="L_WeaponMaster"&&Text(socket,"socket")=="L_WeaponMasterSocket"&&Text(socket,"evidence").Length>0,"native TP body socket provenance");
   var children=descriptor.GetProperty("attachments").EnumerateArray().ToArray();
   Need(children.Length==5&&Enumerable.Range(1,5).All(n=>children.Count(c=>Text(c,"component")=="Knife"+n+"_3P"&&Text(c,"socket_bone")=="Knife"+n&&Text(c,"source_3p").EndsWith(":Knife"+n+"_3P",StringComparison.Ordinal)&&PinExists(rig.Directory,c.GetProperty("rig")))==1),"five distinct native TP knife child descriptors and assets");
   var held=descriptor.GetProperty("third_person_slots");const string idle="ab3p:ABTP_Wushu_S0_X_Idle";
   Need(Text(held,"gun_idle")==idle&&held.GetProperty("gun_idle_loops").ValueKind==JsonValueKind.True&&attachments.Animation.Clips.TryGetValue(idle,out var nativeIdle)&&Enumerable.Range(1,5).All(n=>nativeIdle.Bones.Contains("Knife"+n)),"native TP owning-rig idle drives five dagger bones");
   Need(attachments.Animation.Routes.Any(r=>r.Agent=="Wushu"&&r.EquipmentClass==HavenJettResources.DaggerClass&&r.Fxc==quick&&r.Segments.Length>0&&r.Segments.All(s=>s.Clip.StartsWith("ab3p:ABTP_Wushu_",StringComparison.Ordinal)&&attachments.Animation.Clips.ContainsKey(s.Clip))),"native TP owning-rig QuickEquip route");
  }
  catch(Exception failure){error=failure.ToString();}
  File.WriteAllText(Path.Combine(output,"haven-jett-verification.json"),JsonSerializer.Serialize(new{Passed=error is null,NoGpu=true,Scope="Resource fixtures and mounted native catalogs; no pose, geometry, shader or scene acceptance",Checks=checks,Error=error},new JsonSerializerOptions{WriteIndented=true}));return error is null?0:1;
 }
 internal static void Run()
 {
  RecordedAbilityEffects.Resource[] resources=[new(1967264,26496,5,null),new(2005163,26496,4,null),new(2005335,26496,3,null),new(2005507,26496,2,null),new(2005679,26496,1,null),new(2005851,26496,5,null),new(1081714,1458,0,null)];
  void Need(bool value,string why){if(!value)throw new InvalidOperationException("Jett fixture failed: "+why);}
  Need(RecordedAbilityEffects.AmmoAt(resources,26496,1967263) is null,"no count before the first recorded observation");
  Need(RecordedAbilityEffects.AmmoAt(resources,26496,2005162)==5,"first throw has not happened before its source edge");
  Need(RecordedAbilityEffects.AmmoAt(resources,26496,2005163)==4,"first throw consumes one at the recorded edge");
  Need(RecordedAbilityEffects.AmmoAt(resources,26496,2005679)==1,"rapid throws preserve each intermediate count");
  Need(RecordedAbilityEffects.AmmoAt(resources,26496,2005851)==5,"source refill is retained instead of inventing zero");
  Need(RecordedAbilityEffects.AmmoAt(resources,1458,1081714)==0,"right click's recorded zero survives");
  Need(RecordedAbilityEffects.AmmoAt(resources,1458,2005851)==0,"later actor replacement never leaks count into old actor");
  Need(HavenJettResources.Hidden(4).SequenceEqual(new[]{"Knife1_1P"}),"one consumed dagger leaves four floating attachments");
  Need(HavenJettResources.Hidden(0).Length==5&&HavenJettResources.Hidden(5).Length==0,"all consumed and all reset visibility boundaries");
  Need(HavenJettResources.Hidden(null).Length==0&&HavenJettResources.Hidden(6).Length==0,"unknown resource never invents a visibility mask");
 }
}
