using System.Text.Json;
namespace ValorantMvm;

// The animation library (AnimationCatalog.cs, AnimationLibrary.cs) without a window or a GPU: names, what is listed, held and repeated
// lengths, the preview and how it is saved.
public static class AnimationLibraryVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  (string Clip,string Label)[] names=[("TP_Core_Dmr_S0_Reload_UB","Reload"),("TP_Core_AK_S0_EquipFast_UB","Fast equip"),("TP_Core_Doublesniper_S0_FireZoomed_UB","Fire, scoped"),("TP_Core_Doublesniper_S0_ReloadEmpty_UB","Reload from empty"),
   ("TP_Core_Melee_S0_Attack03_UB","Knife attack 3"),("TP_Core_Melee_S0_Alt_Attack_UB","Knife heavy attack"),("TP_Core_Melee_S0_Fury_Attack01_SideBlade_UB","Fury knife attack 1, side blade"),("TP_Core_Melee_S0_Aggressive_Staff_Attack02_UB","Aggressive staff knife attack 2"),("TP_Core_Melee_S0_Macaron_CrouchIdle_UB","Macaron knife crouched idle"),
   ("TP_Core_Grenade_Idle_UB","Ability in hand, idle"),("TP_Core_CrouchIdle_UB","Rifle crouched idle"),("Core_Rifle_Idle","Rifle idle"),("TP_Phoenix_S0_X_Resurrect","Resurrect"),("TP_Grenadier_S0_X_Suppression_Death","Knocked down"),("Core_Bomb_Spike_Defuse","Bomb spike defuse")];
  foreach(var (clip,label) in names)if(AnimationCatalog.Label(clip)!=label)throw new InvalidDataException($"{clip} reads \"{AnimationCatalog.Label(clip)}\", not \"{label}\"");lines.Add($"{names.Length} clip names read as words");

  (string,double)[] clips=[("TP_Core_AK_S0_Reload_UB",2.6),("TP_Core_AK_S0_EquipFast_UB",.7),("TP_Core_Carbine_S0_Reload_UB",3),("TP_Core_Carbine_S0_Equip_LB",1),("TP_Core_AK_S0_IdlePose",1),("TP_Core_Melee_S0_Idle_UB",4.8),("TP_Core_Melee_S0_Attack01_UB",1.4),("TP_Core_Melee_S0_Fury_Attack01_UB",1.5),
   ("TP_Core_Grenade_ThrowPrimary_N45_UB",1.5),("TP_Core_Grenade_Idle_UB",4.5),("TP_Core_CrouchIdle_UB",4.5),("TP_Phoenix_S0_X_Resurrect",.83),("TP_Core_Death_Body_Front_SM",2),("TP_Core_OrbCollect_Loop_UB",2),("TP_Clay_S0_Face_Firing",1),("TP_Core_BasePistol_S0_Jumpland_UB",.6),("TP_Core_AK_S0_Tiny_UB",.1)];
  AnimationCatalog.Entry[] For(string agent,string weapon)=>AnimationCatalog.Build(agent,weapon,clips,SceneActors.Presets.Where(p=>p.Weapon is null||p.Weapon==weapon),_=>1,weapon=="Melee"?["TP_Core_Melee_S0_Attack01_UB"]:[],[("TP_Core_Death_Body_Front_SM",2)],k=>k==ActorSettings.Reload&&weapon=="Melee"?0:2);
  var rifle=For("Phoenix","AK");AnimationCatalog.Entry? Find(AnimationCatalog.Entry[] list,string clip)=>list.FirstOrDefault(e=>e.Clip==clip);
  Require(rifle.Select(e=>e.Id).Distinct().Count()==rifle.Length&&rifle.All(e=>e.Label.Length>0&&AnimationCatalog.Kinds.Contains(e.Kind)&&e.Seconds>0),"Every entry has one name, one group and a length");
  Require(Find(rifle,"TP_Core_AK_S0_Reload_UB") is null&&rifle.Count(e=>e is {Action:ActorSettings.Reload,Label:"Reload",Fits:true})==1&&Find(rifle,"TP_Core_Carbine_S0_Reload_UB")?.For=="Phantom","The held weapon's reload is listed once; another weapon's says whose it is");
  Require(new[]{"TP_Core_Carbine_S0_Equip_LB","TP_Core_AK_S0_IdlePose","TP_Core_Grenade_ThrowPrimary_N45_UB","TP_Core_OrbCollect_Loop_UB","TP_Clay_S0_Face_Firing","TP_Core_BasePistol_S0_Jumpland_UB","TP_Core_AK_S0_Tiny_UB"}.All(n=>Find(rifle,n) is null)&&rifle.Count(e=>e.Clip=="TP_Core_Death_Body_Front_SM")==1,"Parts of other animations, single poses and landings are left out, deaths come once");
  Require(Find(rifle,"TP_Phoenix_S0_X_Resurrect")!.Fits&&Find(For("Wushu","AK"),"TP_Phoenix_S0_X_Resurrect")!.For=="Phoenix"&&!Find(rifle,"TP_Core_Melee_S0_Idle_UB")!.Fits&&Find(For("Wushu","Melee"),"TP_Core_Melee_S0_Idle_UB") is {Fits:true,Loop:true,Kind:AnimationCatalog.Idles},"An ability clip fits its own agent, a knife idle fits the knife and repeats");
  var knife=For("Wushu","Melee");Require(knife.Any(e=>e.Clip=="knife-1")&&Find(knife,"TP_Core_Melee_S0_Attack01_UB") is null&&Find(knife,"TP_Core_Melee_S0_Fury_Attack01_UB") is {Kind:AnimationCatalog.Knife}&&!knife.Any(e=>e is {Action:ActorSettings.Reload}),"A clip that a preset already plays is not listed twice; what the weapon cannot do is not offered");
  Require(SceneActors.FindPreset("TP_Core_Grenade_Idle_UB") is {HideWeapon:true,Full:false,Loop:true}&&SceneActors.FindPreset("TP_Phoenix_S0_X_Resurrect") is {HideWeapon:true,Full:true,Loop:false}&&SceneActors.FindPreset("orb") is {Clips.Length:3}&&SceneActors.FindPreset("nothing") is null&&SceneActors.PresetName("TP_Core_Carbine_S0_Reload_UB")=="Reload","A library clip plays by its own name, beside the presets");

  static bool At((int Index,double Seconds) got,int index,double seconds)=>got.Index==index&&Math.Abs(got.Seconds-seconds)<1e-9;double[] set=[.6,2,.7],one=[1.5];
  Require(At(SceneActors.ClipAt(set,.5,3.3,false),0,.5)&&At(SceneActors.ClipAt(set,2.5,3.3,false),1,1.9)&&At(SceneActors.ClipAt(set,3,3.3,false),2,.4),"A set of three plays in order at its own length");
  Require(At(SceneActors.ClipAt(set,5.1,8,false),1,.5)&&At(SceneActors.ClipAt(set,7.5,8,false),2,.2)&&At(SceneActors.ClipAt(set,1,1.5,false),2,.2),"Held longer or shorter, it repeats its middle and still ends with its last part");
  Require(At(SceneActors.ClipAt(one,4,6,true),0,1)&&At(SceneActors.ClipAt(one,4,6,false),0,1.5)&&At(SceneActors.ClipAt(one,9,6,false),0,1.5)&&At(SceneActors.ClipAt(one,-1,6,true),0,0),"A loop starts over, a single animation holds its last frame");

  var actions=SceneActors.WithAction(SceneActors.WithAction(null,5000,ActorSettings.Reload),9000,ActorSettings.Play,"TP_Core_CrouchIdle_UB",17_000);
  var actor=new SceneObject{Kind="actor",Name="Actor",Actor=new(){Agent="Wushu",Weapon="AK",Actions=actions}};actor.Actor.Validate();var json=JsonSerializer.Serialize(actor.Actor);var back=JsonSerializer.Deserialize<ActorSettings>(json)!;
  Require(back.Actions!.SequenceEqual(actions)&&json.Split("EndMs").Length==2,"A length is saved with its animation and only there");
  bool Refused(params ActorAction[] a){try{(actor.Actor with{Actions=a}).Validate();return false;}catch(InvalidDataException){return true;}}
  Require(Refused(new ActorAction(5,ActorSettings.Reload,null,9))&&Refused(new ActorAction(5,ActorSettings.Play,"orb",5))&&Refused(new ActorAction(5,ActorSettings.Death,"A",9))&&!Refused(new ActorAction(5,ActorSettings.Play,"orb",9)),"Only a played animation has a length, and it ends after it starts");
  Require(SceneActors.Events(actor.Actor).Select(e=>e.Label).SequenceEqual(["Reload","Rifle crouched idle · 8.0 s"]),"The actor's list names the animation and its length");

  try
  {
   SceneActors.Preview=new(actor.Id,ActorSettings.Play,"orb",1.25,4);Require(SceneActors.WithPreview(actions,actor.Id,10_000) is [{TimeMs:8750,EndMs:12_750,Clip:"orb"}]&&ReferenceEquals(SceneActors.WithPreview(actions,"other",10_000),actions),"The preview shows on its own actor only");
   SceneActors.Preview=new(actor.Id,ActorSettings.Death,"TP_Core_Death_Body_Front_SM",.5,2);Require(SceneActors.WithPreview(actions,actor.Id,10_000) is [{TimeMs:9500,EndMs:null}],"A death can be previewed");
  }
  finally{SceneActors.Preview=null;}

  var file=Path.Combine(Path.GetTempPath(),"vd-animations-"+Guid.NewGuid().ToString("N")+".json");AnimationShelf.FileName=file;
  try
  {
   AnimationShelf.Toggle("play:orb");for(var i=0;i<20;i++)AnimationShelf.Used("play:"+i);AnimationShelf.Used("play:15");AnimationShelf.FileName=file;Require(AnimationShelf.IsFavourite("play:orb")&&AnimationShelf.Recent.Count==12&&AnimationShelf.Recent[0]=="play:15"&&AnimationShelf.Recent.Distinct().Count()==12,"Favourites and the last used animations are kept");
   AnimationShelf.Toggle("play:orb");File.WriteAllText(file,"{broken");AnimationShelf.FileName=file;Require(!AnimationShelf.IsFavourite("play:orb")&&AnimationShelf.Recent.Count==0,"A damaged file starts empty");
  }
  finally{File.Delete(file);AnimationShelf.FileName=null;}
  if(RecordedPlayers.Available)
  {
   var bodies=RecordedPlayers.LoadBundled();foreach(var weapon in bodies.ActorWeapons){var list=bodies.ActorLibrary(bodies.ActorAgents[0],weapon);if(list.Length<100||list.Select(e=>e.Id).Distinct().Count()!=list.Length||list.Any(e=>e.Seconds<=0))throw new InvalidDataException($"{weapon} lists {list.Length} animations");}
   lines.Add($"{bodies.ActorWeapons.Count} weapons list {bodies.ActorLibrary(bodies.ActorAgents[0],"AK").Length} animations of the loaded library");
  }
  else lines.Add("No player library beside this build: the loaded list was not checked");
  return lines;
 }
}
