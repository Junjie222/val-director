using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Omen's zone differs from the FXC-phase smoke subclasses: it names its loop and
// outro ParticleSystems directly on the CDO. Keep this route exclusive so its
// visible loop component is never also emitted by AddActor. Native timers and
// component transforms are used; blueprint timer order remains reconstructed.
internal static partial class NativeVfxScene
{
 internal const string OmenSmokeZone="/Game/Characters/Wraith/S0/Ability_4/Zone_Wraith_4_Smoke";
 internal static bool IsOmenSmokeZone(NativeVfx.Actor actor)=>actor.Path==OmenSmokeZone;
 // The exported SCS attaches this component to native TheScene; that source
 // scene component and its parent CDO carry identity defaults. The translator
 // omits identity SceneComponents. Fail soft if a future bundle names another
 // parent/socket rather than silently dropping a nonidentity ancestor frame.
 internal static NativeVfx.Component? OmenSmokeComponent(NativeVfx.Actor actor)
  =>IsOmenSmokeZone(actor)&&actor.Templates.TryGetValue("AllyParticle",out var ally)?actor.Components.FirstOrDefault(c=>c.Visible&&c.Type=="ParticleSystemComponent"&&c.Particle==ally&&string.IsNullOrEmpty(c.Parent)&&string.IsNullOrEmpty(c.Socket)):null;
 static bool OmenSmokeTimers(NativeVfx.Actor actor,out double delay,out double duration,out double contract)
 {
  delay=duration=contract=0;
  return actor.Scalars.TryGetValue("SmokeDelayTime",out delay)&&double.IsFinite(delay)&&delay>=0
   &&actor.Scalars.TryGetValue("SmokeDuration",out duration)&&double.IsFinite(duration)&&duration>0
   &&actor.Scalars.TryGetValue("SmokeContractDuration",out contract)&&double.IsFinite(contract)&&contract>=0;
 }
 static bool OmenSmokeTemplates(NativeVfx.Actor actor,bool? ally,out string loopKey,out string outroKey,out string loop,out string outro)
 {
  loopKey=ally==false?"EnemyParticle":"AllyParticle";outroKey=ally==false?"EndEnemyParticle":"EndAllyParticle";loop=outro="";
  if(!actor.Templates.TryGetValue(loopKey,out var loopValue)||string.IsNullOrWhiteSpace(loopValue)
   ||!actor.Templates.TryGetValue(outroKey,out var outroValue)||string.IsNullOrWhiteSpace(outroValue))return false;
  loop=loopValue;outro=outroValue;return true;
 }
 internal static bool OmenSmokeTemplatesReady(NativeVfx.Actor actor,bool? ally,Func<string,bool> systemStaged)
  =>IsOmenSmokeZone(actor)&&OmenSmokeTimers(actor,out _,out _,out _)&&OmenSmokeComponent(actor) is not null
   &&OmenSmokeTemplates(actor,ally,out _,out _,out var loop,out var outro)&&systemStaged(loop)&&systemStaged(outro);
 // SmokePhase.Fxc identifies this source zone CDO here, not an invented FXC.
 // Its keys are the actual direct-template property names. Stop is relative to
 // Start; End is the recorded owner close, including the loop's native tail.
 internal static IReadOnlyList<SmokePhase> OmenSmokePhases(NativeVfx.Actor actor,AbilityData.Object o,bool? ally,out bool truncated)
 {
  truncated=false;
  if(!IsOmenSmokeZone(actor)||o.ClassPath!=OmenSmokeZone||!OmenSmokeTimers(actor,out var delay,out var duration,out var contract)
   ||!OmenSmokeTemplates(actor,ally,out var loopKey,out var outroKey,out var loop,out var outro))return [];
  var life=(o.EndMsExclusive-o.StartMs)/1000d;if(life<=0)return [];
  var nominalEnd=delay+duration+contract;truncated=life<nominalEnd-.05;var loopEnd=Math.Min(delay+duration,life);
  var variant=ally==false?"direct enemy template":ally==true?"direct ally template":"direct CDO ally template (relation unknown)";
  var phases=new List<SmokePhase>();
  if(loopEnd>delay)phases.Add(new(loopKey,actor.Path,delay,loopEnd-delay,life,loop,variant));
  if(!truncated&&o.EndRecorded&&contract>0&&life>delay+duration)
   phases.Add(new(outroKey,actor.Path,delay+duration,Math.Min(contract,life-delay-duration),life,outro,variant));
  return phases;
 }
 internal static bool OmenSmokePhaseActive(SmokePhase phase,double age)=>age>=phase.Start&&age<phase.End;
 // Return true for every Omen zone, even when a template is unavailable: fail
 // soft with a note instead of falling back to a full-life generic ally loop.
 // Call before World's temporary relation/killOnDeactivate assignments.
 internal static bool TryAddOmenSmokeZone(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,double age,Point3D eye,bool? ally,ICollection<string>? notes)
 {
  if(!IsOmenSmokeZone(actor)||o.ClassPath!=OmenSmokeZone)return false;
  if(!NativeVfx.SmokesOn||SmokeOnly!=0&&SmokeOnly!=o.ActorGuid)return true;
  var life=(o.EndMsExclusive-o.StartMs)/1000d;if(age<0||age>=life)return true;
  if(!OmenSmokeTemplatesReady(actor,ally,path=>vfx.System(path) is not null))
  {notes?.Add($"{o.ClassPath} #{o.ActorGuid}: native direct smoke templates/component/timers unavailable; generic loop deliberately omitted");return true;}
  var phases=OmenSmokePhases(actor,o,ally,out var truncated);var component=OmenSmokeComponent(actor)!;
  var local=Trs(component.Location,component.RotationDeg,component.Scale);var root=Trs((Vector3D)Ue(o.LocationCm),new(o.PitchDeg,o.YawDeg,o.RollDeg),new(1,1,1));local.Append(root);
  notes?.Add($"{o.ClassPath} #{o.ActorGuid}: direct native loop/outro; recorded owner end {o.EndMsExclusive} ms{(truncated?" (early close; no invented outro)":"")}; native component scale; timer order inferred; blueprint ExpandCurve/ContractCurve material binding not evaluated");
  var previousRelation=relation;var previousKill=killOnDeactivate;using var audit=NativeVfx.EnterAudit(InAuditScope(actor.Path));
  try
  {
   relation=InAuditScope(actor.Path)?ally:null;killOnDeactivate=false;
   for(var i=0;i<phases.Count;i++)
   {
    var phase=phases[i];if(!OmenSmokePhaseActive(phase,age)||vfx.System(phase.System) is not { } system)continue;
    AddSystem(parts,vfx,system,new(_=>local,age-phase.Start,phase.Stop,unchecked(o.ActorGuid*17+i+1),o.ClassPath+" / direct:"+phase.Key),eye,false,ally,true);
   }
  }
  finally{relation=previousRelation;killOnDeactivate=previousKill;}
  return true;
 }
}
