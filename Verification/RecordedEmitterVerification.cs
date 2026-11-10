using System.Text.Json;

namespace ValorantMvm;

// CPU-only checks of which emitters the pinned recorded-effect route keeps from one particle system. Synthetic systems, no assets.
static class RecordedEmitterVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  static object Emitter(string name,bool local,params object[] modules)=>new{emitter=name,type="ParticleSpriteEmitter",enabled=true,
   required=new{type="ParticleModuleRequired",properties=new{bUseLocalSpace=local}},spawn=new{properties=new{}},modules};
  static object Module(string type,object? properties=null)=>new{type,properties=properties??new{}};
  static string[] Kept(params object[] emitters)=>[..NativeVfxScene.RecordedWorldEmitters(NativeVfx.Synthetic("/Game/Fixture/System",JsonSerializer.Serialize(emitters))).Select(e=>e.Name)];
  var life=Module("ParticleModuleLifetime");var size=Module("ParticleModuleSize");
  Require(Kept(Emitter("A",true,life,size),Emitter("B",true,life)).SequenceEqual(["A","B"]),"A system whose emitters are all supported is kept whole");
  Require(Kept(Emitter("Glow",true,life,size),Emitter("Orbiting",true,life,Module("ParticleModuleOrbit")),Emitter("Inherit",true,life,Module("ParticleModuleVelocityInheritParent")),Emitter("World",false,life))
   .SequenceEqual(["Glow"]),"Emitters that orbit, inherit the owner's velocity or live in world space are left out and the rest are kept");
  Require(Kept(Emitter("Sparkle",true,life,Module("ParticleModuleParameterDynamic"),Module("ParticleModuleLocationBoneSocket"))).SequenceEqual(["Sparkle"]),
   "Modules that have no effect here or only feed the material do not exclude an emitter");
  Require(Kept(Emitter("Unknown",true,life,Module("ParticleModuleNotARealModule")),Emitter("Team",true,life,Module("ParticleModuleTeamColor"))).Length==0,"An unknown module or a team colour excludes its emitter");
  var generator=Module("ParticleModuleEventGenerator",new{Events=new[]{new{Type="EPET_Death",CustomName="Died"}}});
  var receiver=Module("ParticleModuleEventReceiverSpawn",new{EventName="Died",EventGeneratorType="EPET_Death"});
  Require(Kept(Emitter("Source",true,life,generator),Emitter("Child",true,life,receiver)).SequenceEqual(["Source","Child"]),"An event-spawned emitter is kept with the emitter that feeds it");
  Require(Kept(Emitter("Source",true,life,generator,Module("ParticleModuleOrbit")),Emitter("Child",true,life,receiver),Emitter("Plain",true,life)).SequenceEqual(["Plain"]),
   "An event-spawned emitter is left out when its source emitter is");
  return checks;
 }
}
