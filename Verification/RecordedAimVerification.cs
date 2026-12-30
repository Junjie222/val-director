using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The player's own view in any match: aiming from the recorded zoom states, a gun's own zoom steps, muzzle flashes by gun and skin, and
// hit marks from a small set. Made-up states and files.
public static class RecordedAimVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  // One gun: hip, asked to aim, aimed, asked for the second step, second step, hip, a short aim, hip. A second gun from 9000 on.
  (long Start,string Name)[] steps=[(0,"NoZoom"),(1000,"BufferedZoomLevel1"),(1100,"ZoomStateLevel1"),(3000,"BufferedZoomLevel2"),(3100,"ZoomStateLevel2"),(5000,"NoZoom"),(7000,"ZoomStateLevel1"),(7060,"NoZoom"),(8900,"ZoomStateLevel1")];
  RecordedWeaponState.Sample? At(long t)
  {
   if(t<0)return null;if(t>=9000)return new(2,null,new("NoZoom",1,1,9000,99999,null,0),null,null,null,null);
   var i=Array.FindLastIndex(steps,s=>s.Start<=t);return new(1,null,new(steps[i].Name,i+1,1,steps[i].Start,i+1<steps.Length?steps[i+1].Start:9000,null,0),null,null,null,null);
  }
  double Aim(long t)=>RecordedAim.Fraction(At,t)!.Value;bool Near(double a,double b)=>Math.Abs(a-b)<1e-9;
  Require(Aim(500)==0&&Aim(1050)==0&&Aim(1100)==0&&Aim(1175) is >.4 and <.6&&Aim(1250)==1,"Aiming begins with the recorded state and takes 150 ms");
  Require(Aim(2999)==1&&Aim(3050)==1&&Aim(3100)==1&&Aim(4999)==1,"The second step does not lower the gun");
  Require(Aim(5000)==1&&Aim(5060) is >.4 and <.6&&Aim(5120)==0&&Aim(6900)==0,"Letting go takes 120 ms");
  Require(Aim(7059) is >0 and <.5&&Aim(7060)<.5&&Aim(7060)>=Aim(7059)-.02&&Aim(7100)<Aim(7060)&&Aim(7200)==0,"A short aim goes back from where it was");
  Require(Aim(8999)>0&&Aim(9000)==0,"Another gun starts from the hip");
  Require(RecordedAim.Fraction(_=>new(1,null,null,null,null,null,null),10) is null&&RecordedAim.Fraction(_=>null,10) is null,"No zoom state is not the same as not aiming");
  Require(RecordedAim.Level(At,2000)==1&&RecordedAim.Level(At,3050)==1&&RecordedAim.Level(At,4000)==2&&RecordedAim.Level(At,5060)==2&&RecordedAim.Level(At,5500)==0&&RecordedAim.Level(At,500)==0,"The zoom step is the recorded one, and keeps while the view opens up");
  static RecordedAim.Lens[] Levels(string json){using var d=JsonDocument.Parse(json);return RecordedAim.ReadLevels(d.RootElement);}
  Require(Levels("""{"zoom_levels":[{"world_fov":72,"first_person_fov":40},{"world_fov":28}]}""") is [{WorldFov:72,FirstPersonFov:40},{WorldFov:28,FirstPersonFov:null}],"A gun's own zoom steps are read");
  Require(Levels("{}").Length==0&&Levels("""{"zoom_levels":[{"world_fov":0}]}""").Length==0&&Levels("""{"zoom_levels":"x"}""").Length==0&&Near(RecordedAim.Toward(103,72,.5),87.5),"A gun without usable steps stays unzoomed");
  Require(RecordedAim.Usual("AK") is [{FirstPersonFov:55.2}]&&Near(RecordedAim.Usual("AK")[0].WorldFov,82.4)&&RecordedAim.Usual("Boltsniper") is [{FirstPersonFov:5},{FirstPersonFov:5}]&&RecordedAim.Usual("BasePistol").Length==0&&RecordedAim.HandsFov(60) is null,"A gun's usual zoom is used where nothing better is known");
  var lens=new RecordedWeaponState.Zoom(103,51.5,null,null,-1,0,.1,0,1000,1000,null,null,"made-up");var opening=PresentationBindings.ProjectionAt(lens,1050);var open=PresentationBindings.ProjectionAt(lens with{TransitionStateRaw=2},1200);
  Require(Near(opening.NativeWorldFov!.Value,77.25)&&Near(opening.FirstPersonFov!.Value,42.5)&&opening.AdsFraction==.5&&open is{NativeWorldFov:51.5,FirstPersonFov:15,AdsFraction:1}&&PresentationBindings.ProjectionAt(lens with{SourceFov1P=70,TargetFov1P=30},1200).FirstPersonFov==30,"A recorded world lens brings the lens for hands and gun with it; a recorded one stays");
  var folder=Path.Combine(Path.GetTempPath(),"mvm-aim-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try{Flashes(folder,Require);Hits(Path.Combine(folder,"hits"),Require);}finally{Directory.Delete(folder,true);}
  return lines;
 }
 static void Flashes(string folder,Action<bool,string> require)
 {
  const string Gun="Vandal",Skin="/Game/Test/FXC_Skin",Base="/Game/Test/FXC_Base",Smoke="/Game/Test/PS_Flash";var code=GeneralPovWeapon.EquipmentCode(Gun)!;
  object State(string name,string fire)=>new{state=name,fire_fxc=fire,base_fire_fxc=Base,cosmetic_override=fire!=Base};object Variant(string key,string fire)=>new{asset_tuple_key=key,weapon_code=code,source_forced_silencer=false,states=new[]{State("FiringState_GEN_VARIABLE",fire)}};
  object outlaw=new{asset_tuple_key="base:Doublesniper",weapon_code="Doublesniper",source_forced_silencer=false,states=new[]{State("FiringState_GEN_VARIABLE",Base),State("ZoomedFiringState_FXC_Selector_GEN_VARIABLE",Skin)}};
  string Write(string name,string schema){var path=Path.Combine(folder,name);File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new{schema,variants=new[]{Variant("a-skin",Skin),Variant("b-plain",Base),outlaw},
   components=new[]{new{fxc=Base,bindings=new[]{new{perspective="FXs3P",particle=Smoke,attach_point="Muzzle",error_type="",stability=(object?)null}}}},particles=new[]{new{path=Smoke,emitters=Array.Empty<object>()}}}));return path;}
  ShotEvents.Shot Shot(int id,string weapon)=>new(1000*id,id,0,100,weapon,700+id,"primary",10,null,null,default,0,0,new(1,0,0),[new(1,0,0)],[]);ShotEvents.Shot[] shots=[Shot(1,Gun),Shot(2,"Melee"),Shot(3,"SomethingElse"),Shot(4,"DS_Gun"),Shot(5,"Outlaw")];
  var guns=NativeMuzzleProfiles.LoadGuns(Write("guns.json","mvm-native-muzzle-profiles-1"),shots,null,null);var flash=guns.ForShot(1,701,1000,NativeMuzzleProfiles.Perspective.ThirdPerson);
  require(guns.Covers(1)&&flash is{CosmeticOverride:false,Effects:[{ParticlePath:Smoke}]}&&flash.FireFxc==Base,"A shot of any match has the flash of its gun; an unknown skin has the gun's own");
  require(guns.Covers(4)&&guns.Covers(5)&&guns.BaseClassFallback("DoubleSniper","primary",NativeMuzzleProfiles.Perspective.ThirdPerson,true)?.StateName=="ZoomedFiringState_FXC_Selector_GEN_VARIABLE"&&GeneralPovWeapon.SetCode("Doublesniper")=="DoubleSniper"&&GeneralPovWeapon.SetCode("Somethingnew")=="Somethingnew","The Outlaw has its flash whichever way a set spells its code");
  require(!guns.Covers(2)&&!guns.Covers(3)&&guns.ForShot(3,703,3000,NativeMuzzleProfiles.Perspective.ThirdPerson) is null,"A weapon that is not in the data keeps the plain flash");
  bool Refused(){try{NativeMuzzleProfiles.LoadGuns(Write("other.json","other"),shots,null,null);return false;}catch(InvalidDataException){return true;}}require(Refused(),"Flash data of another format is refused");
 }
 static void Hits(string folder,Action<bool,string> require)
 {
  const string Body="/Game/Test/PS_Body",Head="/Game/Test/PS_Head",Loop="/Game/Test/PS_Loop",Curve="/Game/Test/Curve";Directory.CreateDirectory(folder);
  static object Emitters(int loops)=>new{emitters=JsonDocument.Parse("""[{"emitter":"Dot","required":{"type":"ParticleModuleRequired","properties":{"bUseLocalSpace":true,"EmitterDuration":1.0,"EmitterLoops":LOOPS}},"spawn":{"type":"ParticleModuleSpawn","properties":{"Rate":{"Table":{"Values":[0],"Op":1,"EntryCount":1,"EntryStride":1}},"BurstList":[{"Count":1,"CountLow":-1,"Time":0.0}]}},"typedata":null,"modules":[{"type":"ParticleModuleLifetime","properties":{"Lifetime":{"Table":{"Values":[0.5],"Op":1,"EntryCount":1,"EntryStride":1}}}}]}]""".Replace("LOOPS",loops.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal)).RootElement.Clone()};
  static object Entry(string particle)=>new{particle,distance_curve=Curve,orientation="Direction"};
  void Write(bool body)
  {
   var native=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-native-vfx-1",materials=new{},meshes=new{},actors=new{},particles=new Dictionary<string,object>{[Body]=Emitters(1),[Head]=Emitters(1),[Loop]=Emitters(0)}});
   var parts=new Dictionary<string,object>{["HeadDamage"]=Entry(Head),["BodyKill"]=Entry(Loop),["LegDamage"]=Entry("/Game/Test/PS_NotMade")};if(body)parts["BodyDamage"]=Entry(Body);
   var selector=JsonSerializer.SerializeToUtf8Bytes(new{curves=new Dictionary<string,object>{[Curve]=new{Keys=new[]{new{Time=0,Value=1}}}},selection_tables=new Dictionary<string,object>{["Non Blood Particles"]=parts,["Non-Blood 3P Particles"]=parts}});
   string Put(string name,byte[] bytes){File.WriteAllBytes(Path.Combine(folder,name),bytes);return Convert.ToHexStringLower(SHA256.HashData(bytes));}
   var list=new Dictionary<string,object>{["native-vfx.json"]=Put("native-vfx.json",native),["files"]=new[]{new{file="confirmed-character-selector.json",sha256=Put("confirmed-character-selector.json",selector)}}};File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(list));
  }
  bool Refused(){try{_=new NativeHitPresentation(folder);return false;}catch(InvalidDataException){return true;}}
  Write(true);var hits=new NativeHitPresentation(folder);
  require(hits.Select("headshot",false,true).ParticlePath==Head&&hits.Select("normal",false,false).ParticlePath==Body&&hits.MaximumLookbackMs==500,"Hit marks come from whatever the set holds");
  require(hits.Select("legshot",false,true).ParticlePath==Body&&hits.Select("headshot",true,true).ParticlePath==Head&&hits.Select("normal",true,false).ParticlePath==Body,"A part or a kill without an effect of its own uses the plain hit");
  double Pull(double distance,double offset)=>GpuWorldRenderer.CameraPull(new(0,0,0),new(distance,0,0),offset).X;
  require(Pull(2000,100)==100&&Pull(300,100)==100&&Pull(300,-20)==-20&&Math.Abs(Pull(110,100)-110*GpuWorldRenderer.NearPull)<1e-9&&Pull(0,100)==0,"A hit's glow stays at the body when the camera is close, and never lands on the lens");
  File.AppendAllText(Path.Combine(folder,"confirmed-character-selector.json")," ");var changed=Refused();Write(false);require(changed&&Refused(),"A changed set, or one without the plain hit, is refused");
 }
}
