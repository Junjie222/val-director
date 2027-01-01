using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// CPU source/pose checks only. These do not establish native visual fidelity or playback rate.
static class BodyAnimationVerification
{
 static double Difference(float[] a,float[] b,int firstBone=0,int lastBone=120)
 {if(a.Length!=b.Length||a.Length!=1210)return double.PositiveInfinity;var sum=0d;for(var bone=firstBone;bone<=lastBone;bone++)for(var k=0;k<10;k++)sum+=Math.Abs(a[bone*10+k]-b[bone*10+k]);return sum;}
 static string Hash(float[] values){var bytes=new byte[values.Length*sizeof(float)];Buffer.BlockCopy(values,0,bytes,0,bytes.Length);return Convert.ToHexString(SHA256.HashData(bytes));}
 internal static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Verification output must be new.");
  var checks=new List<string>();void Check(bool okay,string label){if(!okay)throw new InvalidDataException("Body animation: "+label);checks.Add(label);}
  Check(Math.Abs(BodyMotion.Direction(100,0,0))<1e-9,"Source +X is forward at zero yaw.");
  Check(Math.Abs(BodyMotion.Direction(0,-100,0)-90)<1e-9,"Native -Y is right at zero source yaw.");
  Check(Math.Abs(BodyMotion.Direction(0,-100,90))<1e-9,"Recorded yaw rotates the movement direction with the body.");
  Check(Math.Abs(Math.Abs(BodyMotion.Direction(-100,0,0))-180)<1e-9,"Backward movement selects the rear direction.");
  Check(BodyMotion.Stride(150,0)<BodyMotion.Stride(450,0)&&BodyMotion.Stride(450,1)==202,"Walk/run/crouch use distinct inferred distance strides.");
  Check(BodyMotion.FireImpulseWeight(0,1)==0&&BodyMotion.FireImpulseWeight(-1,1)==0&&BodyMotion.FireImpulseWeight(1000,1)==0,"Native firing impulse starts and ends at zero weight without a first-frame reset.");
  Check(BodyMotion.FireImpulseWeight(1,1)>0&&BodyMotion.FireImpulseWeight(1,1)<BodyMotion.FireImpulseWeight(10,1)&&BodyMotion.FireImpulseWeight(18,1)==1,"Native firing impulse has a continuous bounded attack.");
  Check(BodyMotion.FireImpulseWeight(999,1)<BodyMotion.FireImpulseWeight(950,1)&&BodyMotion.FireImpulseWeight(950,1)<1,"Native firing impulse releases smoothly at the source clip end.");
  var match=MatchData.LoadBundled();var source=RecordedPlayers.LoadBundled();var shots=ShotEvents.LoadBundled();
  Check(source.CorrectedDefaultScaleBones>0,"Exact all-frame constant double-reference additive scale artifacts are corrected.");
  var twistBind=System.Numerics.Quaternion.Identity;var twistPose=System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX,MathF.PI/2);var twistAngle=RecordedPlayers.TwistAngle(twistBind,twistPose,.7f);
  Check(Math.Abs(twistAngle-MathF.PI*.35f)<1e-4f&&source.TwistBindingCount>0,$"Third-person twist helper bones load and follow their drivers' local twist ({source.TwistBindingCount} bindings, 90° driver gives {twistAngle:0.###} rad).");
  foreach(var bone in new[]{"Spine4","R_Hand","L_Hand","R_Index3","R_WeaponMaster"})
  {var scale=source.JointScaleForChecks(4,59439,bone);Check(Math.Abs(scale-1)<.001,$"Recorded Sage Sheriff/downward-aim {bone} preserves body proportions (global scale {scale:F5}).");}
  var probes=new List<RecordedPlayers.AnimationState>();
  for(long t=1000;t<match.DurationMs;t+=500)foreach(var player in match.Players)
   if(source.AnimationAt(player.Index,t) is {IsDead:false} s)probes.Add(s);
  Check(probes.Count>1000,"Motion diagnostics cover recorded alive samples throughout the match.");
  if(RecordedMovementState.Available)
  {
   var modes=RecordedMovementState.LoadBundled();var airborne=probes.Where(p=>p.Motion.AirKind is "Jump" or "Falling").ToArray();var landed=probes.Where(p=>p.Motion.AirKind=="Landing").ToArray();
   Check(airborne.Length>10&&airborne.Any(p=>p.Motion.AirKind=="Jump")&&airborne.Any(p=>p.Motion.AirKind=="Falling"),"Recorded raw mode 3 plus continuous observed height motion yields ascending and falling native-pose candidates.");
   Check(airborne.All(p=>p.Motion.RawMovementMode==3&&p.Motion.AirStartMs>=p.Motion.SegmentStartMs&&modes.At(p.Player,p.TimeMs)?.RawMode==3),"Airborne selection never crosses a source/life/teleport segment or uses walking-only height changes.");
   Check(landed.Length>0&&landed.All(p=>p.Motion.RawMovementMode==1&&modes.At(p.Player,p.Motion.LandStartMs-1)?.RawMode==3&&p.TimeMs-p.Motion.LandStartMs is >=0 and <667),"Landing candidates require an actual raw 3 to 1 edge and expire with the recovered clip duration.");
   Check(probes.Where(p=>p.Motion.RawMovementMode==1&&p.Motion.LandStartMs==0).All(p=>p.Motion.AirKind.Length==0),"Walking-mode stairs and slopes do not become jumps from vertical position alone.");
   foreach(var candidate in airborne.Take(2).Concat(landed.Take(1)))
   {
    var pose=source.CorePoseForChecks(candidate.Player,candidate.TimeMs);source.CorePoseForChecks((candidate.Player+1)%10,Math.Max(0,candidate.TimeMs-900));Check(pose.All(float.IsFinite)&&pose.SequenceEqual(source.CorePoseForChecks(candidate.Player,candidate.TimeMs)),"Airborne/landing poses remain finite and deterministic after unrelated seeks.");
    Check(Math.Abs(pose[4])+Math.Abs(pose[5])+Math.Abs(pose[6])<1e-5,"Airborne clip root motion never replaces the recorded root position.");
   }
   Check(!RecordedMovementState.PackingValidated,"VALORANT movement-mode packing and exact native jump intent remain explicitly unvalidated.");
  }
  if(RecordedWeaponState.Available)
  {
   var observed=RecordedWeaponState.LoadBundled();var reloads=probes.Where(p=>source.WeaponActionForChecks(p.Player,p.TimeMs).State=="Reload").Take(4).ToArray();var equips=probes.Where(p=>source.WeaponActionForChecks(p.Player,p.TimeMs).State=="Equip").Take(4).ToArray();
   Check(reloads.Length>0&&equips.Length>0,"Actual recorded native states select recovered third-person reload and equip clips.");
   foreach(var candidate in reloads.Concat(equips))
   {
    var action=source.WeaponActionForChecks(candidate.Player,candidate.TimeMs);var state=observed.At(candidate.Player,candidate.TimeMs);Check(action.Clip.EndsWith("_UB",StringComparison.Ordinal)&&action.Weight is >=0 and <=1,"Recorded weapon actions use bounded native upper-body clips.");
    Check(action.State=="Reload"?state?.Reload is { } reload&&reload.StartMs==action.StartMs:state?.MainState?.Name is "ReadyingState" or "EquipState","Reload/equip activation has an observed native state edge rather than an ammunition guess.");
    var pose=source.CorePoseForChecks(candidate.Player,candidate.TimeMs);Check(pose.All(float.IsFinite)&&pose.SequenceEqual(source.CorePoseForChecks(candidate.Player,candidate.TimeMs)),"Recorded reload/equip clip sampling is finite and independent of seek order.");
   }
  }
  var idle=probes.FirstOrDefault(p=>p.Motion.SpeedCmPerSecond<1&&p.Motion.CrouchWeight<.01);
  var walk=probes.FirstOrDefault(p=>p.Motion.SpeedCmPerSecond is >70 and <230&&p.Motion.CrouchWeight<.01&&p.Weapon is not ("" or "Melee"));
  var run=probes.FirstOrDefault(p=>p.Motion.SpeedCmPerSecond>440&&p.Motion.CrouchWeight<.01&&source.AnimationAt(p.Player,p.TimeMs+100) is {IsDead:false} next&&next.Motion.SegmentStartMs==p.Motion.SegmentStartMs);
  var crouch=probes.FirstOrDefault(p=>p.Motion.SpeedCmPerSecond>30&&p.Motion.CrouchWeight>.99);
  Check(idle is not null&&walk is not null&&run is not null&&crouch is not null,"Recorded source yields idle, walking, running and moving crouch states.");
  Check(probes.Any(p=>p.Motion.SpeedCmPerSecond>70&&Math.Abs(p.Motion.DirectionDegrees)>70),"Recorded strafing/backward movement produces a non-forward direction.");
  var stationary=probes.FirstOrDefault(p=>p.Motion.SpeedCmPerSecond<.01&&source.AnimationAt(p.Player,p.TimeMs+150) is {IsDead:false} next&&next.Motion.SpeedCmPerSecond<.01&&Math.Abs(next.Motion.GaitCycles-p.Motion.GaitCycles)<1e-9);
  Check(stationary is not null,"A recorded stationary interval holds the distance-driven gait phase.");
  var selected=new[]{idle!,walk!,run!,crouch!};var fingerprints=new List<object>();
  foreach(var s in selected)
  {
   var pose=source.CorePoseForChecks(s.Player,s.TimeMs);Check(pose.Length==1210&&pose.All(float.IsFinite),$"Finite decoded Core pose at player {s.Player}, {s.TimeMs} ms.");
   // Visit unrelated time and player before returning to prove no playback-state phase.
   source.CorePoseForChecks((s.Player+1)%10,Math.Max(0,s.TimeMs-777));var repeat=source.CorePoseForChecks(s.Player,s.TimeMs);
   Check(pose.SequenceEqual(repeat),$"Backward/forward seeks preserve identical pose at {s.Player}/{s.TimeMs}.");
   Check(Math.Abs(pose[4])+Math.Abs(pose[5])+Math.Abs(pose[6])<1e-5,"Clip root-motion translation never displaces the recorded root.");
   fingerprints.Add(new{s.Player,s.TimeMs,s.Motion.SpeedCmPerSecond,s.Motion.DirectionDegrees,s.Motion.GaitCycles,s.Motion.CrouchWeight,Hash=Hash(pose)});
  }
  var motionPose=source.CorePoseForChecks(run!.Player,run.TimeMs,false);var motionLater=source.CorePoseForChecks(run.Player,run.TimeMs+100,false);
  Check(Difference(motionPose,motionLater,3,56)>.01,"Upper torso/arms animate during source locomotion.");
  var neutral=source.CorePoseForChecks(walk!.Player,walk.TimeMs,false,0);var up=source.CorePoseForChecks(walk.Player,walk.TimeMs,false,45);var down=source.CorePoseForChecks(walk.Player,walk.TimeMs,false,-45);
  Check(Difference(neutral,up,3,56)>.1&&Difference(up,down,3,56)>.1,"Decoded aim offsets respond to positive and negative recorded pitch.");
  var gunUp=source.PitchVerticalForChecks(walk.Player,walk.TimeMs,45);var gunDown=source.PitchVerticalForChecks(walk.Player,walk.TimeMs,-45);Check(gunUp>.1&&gunDown<-.1,$"Recorded pitch tilts {walk.Weapon} weapon-master forward upward/downward rather than yawing sideways (up {gunUp:F4}, down {gunDown:F4}).");
  var melee=probes.First(p=>p.Weapon=="Melee"&&p.Motion.CrouchWeight<.01);var headUp=source.PitchVerticalForChecks(melee.Player,melee.TimeMs,45,"Head");var headDown=source.PitchVerticalForChecks(melee.Player,melee.TimeMs,-45,"Head");Check(headUp>.1&&headDown<-.1,$"Melee pitch turns its head upward/downward with its separate hand attachment (up {headUp:F4}, down {headDown:F4}).");
  Check(Difference(neutral,up,57,85)<1e-5,"Pitch layers preserve the locomotion leg chain.");
  var fired=new HashSet<string>();foreach(var shot in shots.All)
  {
   var t=shot.TimeMs+67;if(source.AnimationAt(shot.Shooter,t) is not {IsDead:false} state||GeneralPovWeapon.EquipmentCode(shot.Weapon)!=state.Weapon||fired.Contains(state.Weapon))continue;
   var active=source.CorePoseForChecks(shot.Shooter,t);var without=source.CorePoseForChecks(shot.Shooter,t,false);
   if(Difference(active,without,3,56)<=.001)continue;
   Check(active.All(float.IsFinite),$"Source-timed {state.Weapon} firing pose remains finite.");
   Check(Difference(active,without,57,85)<1e-5,$"Source-timed {state.Weapon} fire layer preserves legs.");fired.Add(state.Weapon);
  }
  Check(fired.Count>=6,"Actual recorded shot events activate at least six recovered class fire clips.");
  var overlap=shots.All.Select(s=>(Shot:s,Layers:source.FireLayersForChecks(s.Shooter,s.TimeMs+20))).FirstOrDefault(x=>x.Layers.Count>=2&&x.Layers.ShotTimes.Contains(x.Shot.TimeMs));
  Check(overlap.Shot is not null,"A real recorded automatic-fire burst retains more than one native additive phase.");
  var burstShot=overlap.Shot!;var atShot=source.FireLayersForChecks(burstShot.Shooter,burstShot.TimeMs);var afterShot=source.FireLayersForChecks(burstShot.Shooter,burstShot.TimeMs+20);
  Check(atShot.ShotTimes.Any(t=>t<burstShot.TimeMs)&&afterShot.ShotTimes.Any(t=>t<burstShot.TimeMs)&&afterShot.TotalWeight<=1.000001,"A new shot retains older phases and normalizes their combined weight instead of restarting the latest clip.");
  Check(afterShot.ShotTimes.SequenceEqual(source.FireLayersForChecks(burstShot.Shooter,burstShot.TimeMs+20).ShotTimes),"Overlapping shot selection is deterministic at arbitrary seeks.");
  var deaths=0;var animated=0;var held=0;var fading=0;
  foreach(var kill in match.Kills)
  {
   var before=match.Sample(kill.Victim,kill.TimeMs-1);if(before is not {Alive:true})continue;
   var death=source.AnimationAt(kill.Victim,kill.TimeMs);Check(death is {IsDead:true,DeathAgeMs:0,Opacity:1},$"Victim {kill.Victim} starts a real death at {kill.TimeMs} instead of disappearing.");deaths++;
   Check(death!.Sample.NativeRootCm==before.Value.NativeRootCm&&death.Sample.ViewYawDeg==before.Value.ViewYawDeg,"Death anchors to the last alive recorded root and yaw.");
   if(source.AnimationAt(kill.Victim,kill.TimeMs+1000) is {IsDead:true} fall&&fall.DeathTimeMs==kill.TimeMs)
   {Check(Difference(source.CorePoseForChecks(kill.Victim,kill.TimeMs+200),source.CorePoseForChecks(kill.Victim,kill.TimeMs+1000))>.1,"The decoded full-body death has an articulated fall.");animated++;}
   if(source.AnimationAt(kill.Victim,kill.TimeMs+5000) is {IsDead:true} corpse&&corpse.DeathTimeMs==kill.TimeMs)
   {Check(source.CorePoseForChecks(kill.Victim,kill.TimeMs+3000).SequenceEqual(source.CorePoseForChecks(kill.Victim,kill.TimeMs+5000)),"Completed death clamps at its last frame without looping.");held++;}
   if(source.AnimationAt(kill.Victim,kill.TimeMs+7000) is {IsDead:true} fade&&fade.DeathTimeMs==kill.TimeMs)
   {Check(Math.Abs(fade.Opacity-.5)<.0001,"Corpse fades during the bounded final two seconds.");fading++;}
   var expired=source.AnimationAt(kill.Victim,kill.TimeMs+RecordedPlayers.DeathLifetimeMs);Check(expired is null||!expired.IsDead||expired.DeathTimeMs!=kill.TimeMs,"Corpse expires at eight seconds or an earlier lifecycle boundary.");
  }
  Check(deaths==70&&animated>50&&held>20&&fading>20,"All 70 source kills begin a death; fall, clamped corpse and fade intervals are covered.");
  var crouchedKill=match.Kills[0];var crouchedDeath=source.AnimationAt(crouchedKill.Victim,crouchedKill.TimeMs+1800)!;var standingAnchor=match.Sample(crouchedKill.Victim,56000)!.Value;
  Check(crouchedDeath.IsDead&&crouchedDeath.Sample.Crouched&&!standingAnchor.Crouched&&Math.Abs(standingAnchor.NativeRootCm.Z-crouchedDeath.Sample.NativeRootCm.Z-20)<.05,"First recorded crouched death has the observed 20 cm capsule-center reduction.");
  var crouchFloors=new long[]{56436,56506,56631,56725}.Select(t=>RecordedPlayers.PresentationRoot(source.AnimationAt(crouchedKill.Victim,t)!).Z).ToArray();
  Check(crouchFloors.Max()-crouchFloors.Min()<.25,"The observed 275 ms crouch capsule transition preserves the floor height without a 20 cm toggle jump.");
  var grounded=source.Sample(crouchedKill.TimeMs+1800).Single(p=>p.Player==crouchedKill.Victim);var floor=standingAnchor.NativeRootCm.Z-RecordedSecondActor.CapsuleHalfHeightCm;
  Check(Math.Abs(grounded.Root.Z-floor)<.05,"Crouched corpse stays on the same observed floor as its standing sample.");
  var heights=grounded.Parts.Take(grounded.BodyParts).SelectMany(p=>Enumerable.Range(0,p.Vertices.Length/12).Select(i=>p.Vertices[i*12+2]+grounded.Root.Z)).Order().ToArray();
  Check(heights[heights.Length/2]>floor+5&&heights.Count(h=>h>=floor-3)>heights.Length*.8,"The skinned crouched corpse torso lies above the observed floor rather than sinking underground.");
  foreach(var p in match.Players)foreach(var life in match.AliveIntervals(p.Index).Skip(1))
   if(source.AnimationAt(p.Index,life.Start) is { } state)Check(!state.IsDead&&state.Motion.GaitCycles<1e-5,"A resurrection/round life starts clean without the previous corpse or gait phase.");
  var gapChecks=0;foreach(var p in match.Players)foreach(var cut in match.Cuts(p.Index).Where(c=>c.Next-c.Prev>1).Take(4))
  {var t=cut.Prev+(cut.Next-cut.Prev)/2;if(match.IsAlive(p.Index,t)){Check(source.AnimationAt(p.Index,t) is null,"Missing alive source intervals produce no extrapolated body.");gapChecks++;}}
  Check(gapChecks>0,"Source-gap checks ran.");
  foreach(var s in selected.Take(2))
  {
   var instance=source.Sample(s.TimeMs).First(x=>x.Player==s.Player);var root=s.Sample.NativeRootCm;
   Check(instance.Root.X==root.X&&instance.Root.Y==root.Y&&Math.Abs(instance.Root.Z-root.Z+RecordedSecondActor.CapsuleHalfHeightCm-20*s.Motion.CapsuleWeight)<1e-8,"Skinned geometry preserves source root and standing/crouched capsule-floor placement.");
   Check(instance.Parts.All(p=>p.Vertices.All(float.IsFinite)),"Actual skinned body and gun vertices are finite.");
   Check(!source.Sample(s.TimeMs,instance.Guid).Any(x=>x.Guid==instance.Guid),"POV self-exclusion still removes its body and gun.");
  }
  if(File.Exists(Path.Combine(CosmeticData.DataDirectory,"cosmetic-data.json")))
  {
   var carried=CosmeticData.LoadBundled();var checkedCosmetics=0;
   foreach(var t in new long[]{12600,200000,390772,600000})foreach(var player in match.Players)
   {
    if(source.AnimationAt(player.Index,t) is not {IsDead:false,Weapon.Length:>0})continue;var choice=source.CosmeticForChecks(player.Index,t);var expected=carried.At(player.Index,t)?.AssetTuple?.Key;
    Check(choice.Key==expected,"Third-person gun selection retains the exact carried/picked-up tuple rather than a selected loadout.");
    Check(choice.Parts>0&&(choice.Status=="native carried cosmetic"||choice.Status.StartsWith("default fallback:",StringComparison.Ordinal)),"A supported third-person gun has native geometry or an explicit missing-entry fallback status.");checkedCosmetics++;
   }
   Check(checkedCosmetics>10&&source.CachedCosmeticWeapons<=RecordedPlayers.CosmeticCacheLimit,"Third-person cosmetic checks cover recorded players while keeping the lazy part cache bounded.");
  }
  File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=new{Probes=probes.Count,FireClasses=fired.Order().ToArray(),Deaths=deaths,Animated=animated,Held=held,Fading=fading,source.CorrectedDefaultScaleBones,Fingerprints=fingerprints},Scope="CPU decoded poses, source timing/lifecycle, deterministic seeks and skinned geometry; animation graph, phase, derived additives and death selection inferred. Native visual fidelity/performance require separate render review."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
