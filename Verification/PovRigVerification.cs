using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class PovRigVerification
{
 internal static void Run(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("POV rig verification output must be new.");Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool condition,string label){if(!condition)throw new InvalidDataException("Failed: "+label);checks.Add(label);}
  Check(PovRigAnimation.Available,"Hash-pinned private first-person rig library exists");var match=MatchData.LoadBundled();var rigs=PovRigAnimation.LoadBundled();Check(rigs.AgentCount>=8&&rigs.WeaponCount>=15,"All eight replay agents and at least the fifteen recorded weapon classes have owned source rigs");
  Check(rigs.CorrectedDefaultScaleBones>=204,"The 204 verified baseline constant doubled additive default-scale tracks remain corrected; native extension aliases may add signatures (actual "+rigs.CorrectedDefaultScaleBones+"); varying source scale remains authored");var rows=new List<object>();var armIdentities=new Dictionary<string,string>();var camera=new CameraPose(0,0,0,0,0,0,103);
  ReplayFrame Frame(MatchPlayer p,string code,long time=200000)=>new(time,camera,-1,-1,false,false,"recorded equipment / inferred phase",code,GeneralPovWeapon.Rule,"source_rig_inferred_phase",false,true,PovKind.CameraOnly,p.Index,p.CharacterGuid);
  string ArmIdentity(Model3DGroup model,int count)
  {
   using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);foreach(var child in model.Children.Take(count).OfType<GeometryModel3D>())if(child.Geometry is MeshGeometry3D mesh)foreach(var point in mesh.Positions){hash.AppendData(BitConverter.GetBytes(point.X));hash.AppendData(BitConverter.GetBytes(point.Y));hash.AppendData(BitConverter.GetBytes(point.Z));}return Convert.ToHexString(hash.GetHashAndReset());
  }
  foreach(var agent in rigs.AgentCodes)
  {
   var player=match.Players.First(p=>p.AgentCodename==agent);foreach(var weapon in rigs.WeaponCodes)
   {
    var frame=Frame(player,weapon);var idle=rigs.Sample(frame,"idle",0)??throw new InvalidDataException("Missing first-person rig "+agent+" / "+weapon);var m=idle.Model;var info=idle.Info;
    Check(info.Agent==agent&&info.Weapon==weapon&&info.ArmParts>0&&info.GunParts>0&&m.Children.Count>=info.ArmParts+info.GunParts,agent+" / "+weapon+" binds matching agent arms and matching gun geometry");
    var points=m.Children.OfType<GeometryModel3D>().SelectMany(x=>((MeshGeometry3D)x.Geometry).Positions).ToArray();var tan=Math.Tan(103*Math.PI/360);var visible=points.Count(p=>p.X>.05&&Math.Abs(p.Y/p.X)<tan&&Math.Abs(p.Z/p.X)<tan*9/16);
    Check(m.IsFrozen&&!m.Bounds.IsEmpty&&points.Length>100&&visible>100&&points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),agent+" / "+weapon+" produces finite visible immutable camera-relative skinned geometry");
    if(weapon=="AK")armIdentities[agent]=ArmIdentity(m,info.ArmParts);
    foreach(var state in weapon=="Melee"?new[]{"move","equip","fire"}:new[]{"move","equip","fire","reload"})
    {
     Check(rigs.States(weapon).Contains(state),weapon+" has a decoded "+state+" arm sequence (shared native clip where applicable)");
     var animated=rigs.Sample(frame,state,Math.Max(.05,rigs.StateLength(weapon,state)*.35))??throw new InvalidDataException("Missing animated POV state");Check(animated.Info.State==state&&animated.Info.Agent==agent&&animated.Info.ArmParts==info.ArmParts&&animated.Info.GunParts==info.GunParts,agent+" / "+weapon+" samples "+state+" with both arms and weapon intact");
     Check(ArmIdentity(animated.Model,info.ArmParts)!=ArmIdentity(m,info.ArmParts),agent+" / "+weapon+" "+state+" changes decoded arm bones from idle");
    }
    rows.Add(new{Agent=agent,Weapon=weapon,info.ArmClip,info.GunClip,info.ArmParts,info.GunParts,Vertices=points.Length,VisibleVertices=visible,States=rigs.States(weapon)});
   }
  }
  Check(armIdentities.Count==8&&armIdentities.Values.Distinct().Count()==8,"Each replay agent produces a distinct source arm mesh, never a tinted Gekko substitute");
  foreach(var player in match.Players)
  {
   var f=Frame(player,"AK");Check(rigs.ResolvePlayer(f)==player.Index&&rigs.ResolveAgent(f)==player.AgentCodename,"Player "+player.Index+" resolves to its recorded agent");var mismatch=f with{Player=(player.Index+1)%10};Check(rigs.ResolvePlayer(mismatch)==player.Index,"Pawn identity wins over a mismatched player index for #"+player.CharacterGuid);
   Check(GeneralPovWeapon.UsesOriginalRecorderRig(f)==player.IsRecordingPlayer,"Only recording Gekko #1510 can use the old Gekko asset-pose path");
  }
  var first=match.Players[0];Check(rigs.Sample(Frame(first,"unknown")) is null&&rigs.Sample(Frame(first,"AK") with{Pov=PovKind.None}) is null,"Unsupported equipment and no-POV frames never substitute a weapon");
  var shots=ShotEvents.LoadBundled();var observed=0;foreach(var shot in shots.All)
  {
   if(observed>=20)break;var code=GeneralPovWeapon.EquipmentCode(shot.Weapon);if(code is null||code=="Melee"||!rigs.WeaponCodes.Contains(code)||match.PovKindAt(shot.Shooter,shot.TimeMs+30)==PovKind.None||GeneralPovWeapon.EquipmentCode(match.EquipmentAt(shot.Shooter,shot.TimeMs+30))!=code)continue;var f=Frame(match.Players[shot.Shooter],code,shot.TimeMs+30);var sampled=rigs.Sample(f);if(sampled is null)continue;Check(sampled.Value.Info.State=="fire",code+" selects fire at recorded player "+shot.Shooter+" shot "+shot.TimeMs+" ms");observed++;
  }
  Check(observed>=10,"At least ten recorded shot events drive player-specific first-person fire clips");Check(rigs.CachedPoses<=PovRigAnimation.PoseCacheLimit,"First-person CPU pose cache remains bounded");
  var temporalFailures=new List<string>();void TemporalCheck(bool condition,string label){if(condition)checks.Add(label);else temporalFailures.Add(label);}
  var temporal=Temporal(rigs,match,shots,TemporalCheck,root);
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=temporalFailures.Count==0,Checks=checks,Failures=temporalFailures,ManifestSha256=PovRigAnimation.ManifestSha256,Rows=rows,Temporal=temporal,Scope="CPU bind/skin, player identity, fractional pose continuity, overlapping fire impulses, deterministic seeking and camera idempotence. Decoded local asset tracks; gait, transitions and cosmetic recoil remain inferred. Native GPU appearance and motion are separate acceptance checks."},new JsonSerializerOptions{WriteIndented=true}));
  if(temporalFailures.Count>0)throw new InvalidDataException("Failed temporal checks: "+string.Join("; ",temporalFailures));
 }

 static IReadOnlyList<object> Temporal(PovRigAnimation rigs,MatchData match,ShotEvents shots,Action<bool,string> check,string root)
 {
  var rows=new List<object>();var camera=new CameraPose(10,20,30,41,3,0,103);
  ReplayFrame Frame(int player,string code,long time)=>new(time,camera,-1,-1,false,false,"temporal source rig verification",code,GeneralPovWeapon.Rule,"source_rig_inferred_phase",false,true,PovKind.CameraOnly,player,match.Players[player].CharacterGuid);
  (Model3DGroup Model,PovRigAnimation.PoseInfo Info) Sample(ReplayFrame frame,string? state=null,double? seconds=null)=>rigs.Sample(frame,state,seconds)??throw new InvalidDataException("Missing temporal rig at "+frame.TimeMs);
  static Point3D[] Points(Model3DGroup model)=>model.Children.OfType<GeometryModel3D>().SelectMany(x=>((MeshGeometry3D)x.Geometry).Positions).ToArray();
  static (double Max,double Rms) Delta(Point3D[] a,Point3D[] b)
  {
   if(a.Length!=b.Length)throw new InvalidDataException("Temporal pose changed source topology.");var max=0d;var sum=0d;for(var i=0;i<a.Length;i++){var d=(a[i]-b[i]).LengthSquared;max=Math.Max(max,d);sum+=d;}return(Math.Sqrt(max),Math.Sqrt(sum/a.Length));
  }
  static string Identity(Point3D[] points)
  {
   using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);foreach(var p in points){hash.AppendData(BitConverter.GetBytes(p.X));hash.AppendData(BitConverter.GetBytes(p.Y));hash.AppendData(BitConverter.GetBytes(p.Z));}return Convert.ToHexString(hash.GetHashAndReset());
  }
  var hunter=match.Players.Single(p=>p.AgentCodename=="Hunter");var gaitFrame=Frame(hunter.Index,"AK",260800);
  var gaitA=Sample(gaitFrame,"move",.105);var gaitB=Sample(gaitFrame,"move",.110);var gaitC=Sample(gaitFrame,"move",.115);var gaitAB=Delta(Points(gaitA.Model),Points(gaitB.Model));var gaitBC=Delta(Points(gaitB.Model),Points(gaitC.Model));
  check(gaitA.Info.ArmFrame==gaitB.Info.ArmFrame&&gaitB.Info.ArmFrame==gaitC.Info.ArmFrame&&gaitB.Info.ArmSubframe>gaitA.Info.ArmSubframe&&gaitC.Info.ArmSubframe>gaitB.Info.ArmSubframe,"A 30 Hz source gait advances fractionally across three samples within the same integer frame");
  check(gaitAB.Max>1e-5&&gaitBC.Max>1e-5&&gaitAB.Max<2&&gaitBC.Max<2,"Five millisecond gait steps move actual source vertices continuously by less than two centimetres");
  check(gaitAB.Max/gaitBC.Max is >.5 and <2,"Neighbouring subframe gait steps retain comparable displacement instead of alternating holds and jumps");
  rows.Add(new{Kind="fractional_gait",Source=gaitA.Info.ArmClip,Seconds=new[]{.105,.110,.115},Frames=new[]{gaitA.Info.ArmSubframe,gaitB.Info.ArmSubframe,gaitC.Info.ArmSubframe},MaximumVertexStepCm=new[]{gaitAB.Max,gaitBC.Max},RmsVertexStepCm=new[]{gaitAB.Rms,gaitBC.Rms}});

  var burstTimes=new long[]{260859,260945,261039,261125};
  check(burstTimes.All(t=>shots.ForPlayer(hunter.Index).Any(s=>s.TimeMs==t&&GeneralPovWeapon.EquipmentCode(s.Weapon)=="Carbine")),"Temporal burst uses four actual recorded Sova Phantom shots");
  var burstFrame=Frame(hunter.Index,"Carbine",burstTimes[^1]+1);var overlap=Sample(burstFrame);
  check(overlap.Info.State=="fire"&&overlap.Info.ActiveFireImpulses==4,"The fourth Phantom shot retains all four active native fire impulses");
  var times=Enumerable.Range(0,129).Select(i=>260830L+i*5).Concat(burstTimes.SelectMany(t=>new[]{t-1,t,t+1})).Distinct().Order().ToArray();var identities=new Dictionary<long,string>();var steps=new List<object>();Point3D[]? previous=null;long previousTime=0;var maxStep=0d;var maxRms=0d;long maximumStepTime=0;var maximumScreenStep=0d;var minimumVisible=int.MaxValue;var maxShotBoundary=0d;var tan=Math.Tan(103*Math.PI/360);
  foreach(var time in times)
  {
   var pose=Sample(burstFrame with{TimeMs=time});var points=Points(pose.Model);identities[time]=Identity(points);var visible=points.Count(p=>p.X>1&&Math.Abs(p.Y/p.X)<tan&&Math.Abs(p.Z/p.X)<tan*9/16);minimumVisible=Math.Min(minimumVisible,visible);
   check(points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),"Phantom temporal pose is finite at "+time+" ms");
   if(previous is not null)
   {
    var step=Delta(previous,points);var normalized=step.Max*5/(time-previousTime);if(normalized>maxStep){maxStep=normalized;maximumStepTime=time;}maxRms=Math.Max(maxRms,step.Rms*5/(time-previousTime));steps.Add(new{FromMs=previousTime,ToMs=time,MaximumVertexDeltaCm=step.Max,RmsVertexDeltaCm=step.Rms,MaximumPer5Ms=normalized,pose.Info.ArmSubframe,pose.Info.GunSubframe,pose.Info.ActiveFireImpulses});
    if(burstTimes.Contains(time))maxShotBoundary=Math.Max(maxShotBoundary,step.Max);
    for(var i=0;i<points.Length;i++)if(previous[i].X>10&&points[i].X>10)
    {
     var ay=previous[i].Y/previous[i].X/tan;var az=previous[i].Z/previous[i].X/(tan*9/16);var by=points[i].Y/points[i].X/tan;var bz=points[i].Z/points[i].X/(tan*9/16);
     if(Math.Abs(ay)<1&&Math.Abs(az)<1&&Math.Abs(by)<1&&Math.Abs(bz)<1)maximumScreenStep=Math.Max(maximumScreenStep,Math.Sqrt((ay-by)*(ay-by)+(az-bz)*(az-bz))*5/(time-previousTime));
    }
   }
   previous=points;previousTime=time;
  }
  File.WriteAllText(Path.Combine(root,"phantom-temporal-steps.json"),JsonSerializer.Serialize(new{MaximumVertexStepCmPer5Ms=maxStep,MaximumRmsStepCmPer5Ms=maxRms,MaximumStepTimeMs=maximumStepTime,MaximumShotBoundaryStepCm=maxShotBoundary,MaximumNormalizedScreenStepPer5Ms=maximumScreenStep,MinimumVisibleVertices=minimumVisible,Steps=steps},new JsonSerializerOptions{WriteIndented=true}));
  check(minimumVisible>1000,"All sampled burst/recovery poses retain over one thousand source vertices inside the 103 degree frame");
  check(maxStep<5&&maxRms<1,$"Actual burst and recovery geometry stays below five centimetres maximum and one centimetre RMS per five milliseconds (actual max {maxStep:R}, RMS {maxRms:R}, at {maximumStepTime} ms)");
  check(maxShotBoundary<1,"One millisecond steps into each recorded shot do not reset the whole pose (less than one centimetre)");
  check(maximumScreenStep<.1,"Visible burst vertices move less than ten percent of the normalized screen per five milliseconds");
  rows.Add(new{Kind="recorded_phantom_burst",Player=hunter.Index,ShotsMs=burstTimes,Samples=times.Length,MinimumVisibleVertices=minimumVisible,MaximumVertexStepCmPer5Ms=maxStep,MaximumRmsStepCmPer5Ms=maxRms,MaximumShotBoundaryStepCm=maxShotBoundary,MaximumNormalizedScreenStepPer5Ms=maximumScreenStep,OverlappingFireImpulses=overlap.Info.ActiveFireImpulses});
  var recoilBeforeArticulation=GeneralPovWeapon.CosmeticRecoilEnabled;var sourceMaximum=0d;var sourceRms=0d;var sourceBoundary=0d;previous=null;previousTime=0;
  try
  {
   GeneralPovWeapon.CosmeticRecoilEnabled=false;foreach(var time in times)
   {
    var points=Points(Sample(burstFrame with{TimeMs=time}).Model);if(previous is not null){var step=Delta(previous,points);sourceMaximum=Math.Max(sourceMaximum,step.Max*5/(time-previousTime));sourceRms=Math.Max(sourceRms,step.Rms*5/(time-previousTime));if(burstTimes.Contains(time))sourceBoundary=Math.Max(sourceBoundary,step.Max);}previous=points;previousTime=time;
   }
  }
  finally{GeneralPovWeapon.CosmeticRecoilEnabled=recoilBeforeArticulation;}
  check(sourceMaximum<5&&sourceRms<1&&sourceBoundary<1,$"Decoded articulation independently stays continuous with cosmetic punch disabled (max {sourceMaximum:R} cm/5 ms, RMS {sourceRms:R}, shot boundary {sourceBoundary:R} cm)");
  rows.Add(new{Kind="decoded_articulation_only",Samples=times.Length,MaximumVertexStepCmPer5Ms=sourceMaximum,MaximumRmsStepCmPer5Ms=sourceRms,MaximumShotBoundaryStepCm=sourceBoundary,CosmeticRecoilEnabled=false});
  // A fresh sampler avoids passing this check merely because a previous answer is cached.
  var independent=new PovRigAnimation(PovRigAnimation.DataDirectory,match);rigs.CopyPresentationAssetsTo(independent);foreach(var time in times.Where((_,i)=>i%11==0).Reverse())
  {
   var pose=independent.Sample(burstFrame with{TimeMs=time})??throw new InvalidDataException("Missing reverse-seek pose");check(identities[time]==Identity(Points(pose.Model)),"Uncached out-of-order seek reproduces exact source geometry at "+time+" ms");
  }
  var settled=Sample(burstFrame with{TimeMs=burstTimes[^1]+(long)Math.Ceiling(rigs.FireDurationAt(burstFrame)*1000)+1});check(settled.Info.ActiveFireImpulses==0&&settled.Info.State!="fire","Native arm/core/cosmetic fire impulse tails expire after the longest source clip without a persistent firing state");

  var savedWeaponState=GeneralPovWeapon.WeaponStateSelector;
  if(savedWeaponState is not null)
  {
   var readyFrame=Frame(3,"Revolver",489190);var ready=savedWeaponState(readyFrame);
   if(ready is {Name:"ReadyingState" or "EquipState"})
   {
    check(Sample(readyFrame).Info.State=="equip","Recorded ReadyingState selects its native equip at the real39ms Protocol fixture");
    try
    {
     GeneralPovWeapon.WeaponStateSelector=_=>new("IdleState",488000,490000,"Synthetic authoritative-ready regression over the actual recorded39ms inventory age");
     check(Sample(readyFrame).Info.State!="equip","An authoritative IdleState suppresses inventory-age equip inference for an already-ready gun");
    }
    finally{GeneralPovWeapon.WeaponStateSelector=savedWeaponState;rigs.ClearPoseCacheForChecks();}
    rows.Add(new{Kind="recorded_ready_gate",Player=3,TimeMs=489190,SourceState=ready.Name,ready.StartMs,ready.EndMsExclusive,Scope="Real native Readying fixture plus a separately labeled selector regression; inventory age cannot override authoritative idle."});
   }
  }
  var motion=new PovMotion(match);var staleDeath=0;var staleCut=0;var staleEquipment=0;
  foreach(var shot in shots.All)
  {
   var code=GeneralPovWeapon.EquipmentCode(shot.Weapon);if(code is null||!rigs.WeaponCodes.Contains(code))continue;var duration=rigs.StateLength(code,"fire")*1000;
   if(staleDeath==0)foreach(var life in match.AliveIntervals(shot.Shooter).Where(l=>l.Start<=shot.TimeMs&&l.End>=shot.TimeMs&&l.End+1<shot.TimeMs+duration))
   {
    var at=life.End+1;check(Sample(Frame(shot.Shooter,code,at)).Info.ActiveFireImpulses==0,"Death blocks a still-young shot impulse at "+at+" ms");check(GeneralPovWeapon.ApplyCameraMotion(Frame(shot.Shooter,code,at),camera)==camera,"Death also blocks cosmetic camera recoil");rows.Add(new{Kind="death_guard",shot.Shooter,ShotMs=shot.TimeMs,BoundaryMs=at});staleDeath++;break;
   }
   if(staleCut==0)foreach(var cut in match.Cuts(shot.Shooter).Where(c=>c.Prev>=shot.TimeMs&&c.Prev+1<shot.TimeMs+duration&&c.Next>c.Prev+1))
   {
    var at=cut.Prev+1;if(match.Sample(shot.Shooter,at) is not null)continue;check(Sample(Frame(shot.Shooter,code,at)).Info.ActiveFireImpulses==0,"Missing coverage blocks a still-young shot impulse at "+at+" ms");check(motion.Sample(shot.Shooter,cut.Next).Cycle==0,"A coverage cut restarts distance phase without borrowing prior-life travel");rows.Add(new{Kind="coverage_guard",shot.Shooter,ShotMs=shot.TimeMs,GapStartMs=at,NextMs=cut.Next});staleCut++;break;
   }
   if(staleDeath>0&&staleCut>0)break;
  }
  using(var document=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(MatchData.DataDirectory,"match-data.json"))))foreach(var player in document.RootElement.GetProperty("players").EnumerateArray())
  {
   var index=player.GetProperty("index").GetInt32();foreach(var row in player.GetProperty("equipment").EnumerateArray())
   {
    var at=row[0].GetInt64();var shot=shots.LastForPlayer(index,at-1,400);if(shot is null)continue;var oldCode=GeneralPovWeapon.EquipmentCode(shot.Weapon);var newCode=GeneralPovWeapon.EquipmentCode(row[2].GetString());if(oldCode is null||newCode==oldCode||!rigs.WeaponCodes.Contains(oldCode)||at-shot.TimeMs>=rigs.StateLength(oldCode,"fire")*1000)continue;
    check(Sample(Frame(index,oldCode,at)).Info.ActiveFireImpulses==0,"An equipment event blocks an unfinished previous-weapon fire impulse at "+at+" ms");check(GeneralPovWeapon.ApplyCameraMotion(Frame(index,oldCode,at),camera)==camera,"An equipment event also blocks prior-weapon cosmetic camera recoil");rows.Add(new{Kind="equipment_guard",Player=index,ShotMs=shot.TimeMs,BoundaryMs=at,OldCode=oldCode,NewCode=newCode});staleEquipment++;break;
   }
   if(staleEquipment>0)break;
  }
  check(staleDeath>0&&staleCut>0&&staleEquipment>0,"Real replay fixtures exercise death, missing-coverage and equipment guards while the preceding fire clip is still young");

  var savedRecoil=GeneralPovWeapon.CosmeticRecoilEnabled;var savedReload=GeneralPovWeapon.RecordedReloadStartSelector;var savedAbility=GeneralPovWeapon.AbilitySelector;var savedAds=GeneralPovWeapon.AdsSelector;
  try
  {
   GeneralPovWeapon.AbilitySelector=null;GeneralPovWeapon.RecordedReloadStartSelector=null;GeneralPovWeapon.AdsSelector=null;GeneralPovWeapon.CosmeticRecoilEnabled=true;
   var f=burstFrame with{TimeMs=burstTimes[1]+20};var once=GeneralPovWeapon.ForPresentation(f);var twice=GeneralPovWeapon.ForPresentation(once);
   check(once.RecordedPovCamera==camera&&once.Camera==twice.Camera&&twice.RecordedPovCamera==camera,"Applying presentation twice preserves the recorded camera and never doubles recoil");
   check(once==twice,"Applying presentation twice preserves the complete frame, including motion evidence metadata");
   check(once.Camera.Pitch>camera.Pitch&&once.Camera.X==camera.X&&once.Camera.Y==camera.Y&&once.Camera.Z==camera.Z&&once.Camera.Yaw==camera.Yaw&&once.Camera.Roll==camera.Roll,"Native-profile cosmetic pop is visible while recorded position, yaw and roll remain exact");
   GeneralPovWeapon.CosmeticRecoilEnabled=false;var disabled=GeneralPovWeapon.ForPresentation(once);var expectedZoom=GeneralPovWeapon.WorldFovSelector?.Invoke(disabled)??camera.Fov;var expectedCamera=camera with{Fov=expectedZoom};check(disabled.Camera==expectedCamera&&disabled.RecordedPovCamera==camera,"Disabling cosmetic recoil restores recorded position and aim while retaining source-selected ADS projection");check(GeneralPovWeapon.ForPresentation(disabled)==disabled&&GeneralPovWeapon.ViewmodelFov(disabled)==GeneralPovWeapon.ViewmodelFov(GeneralPovWeapon.ForPresentation(disabled)),"Disabling cosmetic recoil remains idempotent and never applies native world or viewmodel zoom twice");
   GeneralPovWeapon.CosmeticRecoilEnabled=true;
   using(var profiles=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(PovRigAnimation.DataDirectory,"pov-recoil-profiles.json"))))
   {
    var profile=profiles.RootElement.GetProperty("profiles").EnumerateArray().Single(p=>p.GetProperty("weapon").GetString()=="Carbine");var punch=profile.GetProperty("punch").GetDouble();var height=profile.GetProperty("height").GetDouble();var recovery=profile.GetProperty("recovery_seconds").GetDouble();var recoil=new PovRecoil(PovRigAnimation.DataDirectory,match);var peakPitch=0d;var peakTranslation=0d;var translationStep=0d;var pitchStep=0d;PovRecoil.State? previousPulse=null;long previousPulseTime=0;var pulseBounded=true;
    foreach(var time in times)
    {
     var plan=motion.Sample(hunter.Index,time);var pulse=recoil.Sample(hunter.Index,time,"Carbine",plan.SegmentStartMs,match.EquipmentStartAt(hunter.Index,time));var matrix=pulse.Weapon;var x=matrix.M41*100d;var y=matrix.M42*100d;peakPitch=Math.Max(peakPitch,pulse.PitchDeg);peakTranslation=Math.Max(peakTranslation,Math.Abs(x));pulseBounded&=double.IsFinite(pulse.PitchDeg)&&pulse.PitchDeg>=0&&pulse.PitchDeg<4.5&&Math.Abs(x)<=Math.Abs(punch)*2.5+1e-5&&Math.Abs(y)<=Math.Abs(height)*2.5+1e-5;
     if(previousPulse is{} prev){translationStep=Math.Max(translationStep,Math.Abs(matrix.M41-prev.Weapon.M41)*100*5/(time-previousPulseTime));pitchStep=Math.Max(pitchStep,Math.Abs(pulse.PitchDeg-prev.PitchDeg)*5/(time-previousPulseTime));}previousPulse=pulse;previousPulseTime=time;
    }
    check(pulseBounded&&peakPitch>0&&peakTranslation>0,"The separate cosmetic pulse stays finite, nonzero and bounded by native-profile magnitude with documented saturation");
    check(translationStep<1&&pitchStep<3,$"Cosmetic punch and camera pop have independent bounded temporal steps (translation {translationStep:R} cm/5 ms, pitch {pitchStep:R} degrees/5 ms)");
    var end=burstTimes[^1]+(long)Math.Ceiling(recovery*1000)+1;check(!shots.ForPlayer(hunter.Index).Any(s=>s.TimeMs>burstTimes[^1]&&s.TimeMs<=end),"The pulse recovery fixture has no later recorded shot");var endPlan=motion.Sample(hunter.Index,end);var recovered=recoil.Sample(hunter.Index,end,"Carbine",endPlan.SegmentStartMs,match.EquipmentStartAt(hunter.Index,end));check(recovered.Weapon==System.Numerics.Matrix4x4.Identity&&recovered.PitchDeg==0&&recovered.Impulses==0,"Cosmetic weapon punch and camera pop both return exactly to zero after the source recovery interval");
    rows.Add(new{Kind="cosmetic_pulse",NativePunch=punch,NativeHeight=height,NativeRecoverySeconds=recovery,PeakCameraPitchDeg=peakPitch,PeakWeaponTranslationCm=peakTranslation,MaximumTranslationStepCmPer5Ms=translationStep,MaximumPitchStepDegPer5Ms=pitchStep,RecoveredAtMs=end,Scope="Source-informed presentation reconstruction; not recorded gameplay aim or a recovered native evaluation graph."});
   }
   GeneralPovWeapon.RecordedReloadStartSelector=savedReload;var emptyCount=0;foreach(var shot in shots.All)
   {
    var code=GeneralPovWeapon.EquipmentCode(shot.Weapon);if(code is null||code=="Melee"||!rigs.WeaponCodes.Contains(code))continue;var at=shot.TimeMs+(long)Math.Ceiling(rigs.StateLength(code,"fire")*1000)+50;if(match.Sample(shot.Shooter,at) is not{Alive:true}||GeneralPovWeapon.EquipmentCode(match.EquipmentAt(shot.Shooter,at))!=code)continue;
    var candidate=Frame(shot.Shooter,code,at) with{Magazine=0};var preceding=candidate with{TimeMs=Math.Max(0,at-100)};if(GeneralPovWeapon.RecordedReloadSelector?.Invoke(candidate) is not null||GeneralPovWeapon.RecordedReloadSelector?.Invoke(preceding) is not null||GeneralPovWeapon.RecordedReloadStartSelector?.Invoke(candidate) is not null)continue;
    check(Sample(candidate).Info.State!="reload","An empty presentation magazine with no recorded reload or outgoing reload blend does not invent a reload at "+at+" ms");emptyCount++;if(emptyCount>=5)break;
   }
   check(emptyCount==5,"Five real post-fire replay times with an empty presentation magazine remain free of invented reload states");
   rows.Add(new{Kind="no_fabricated_reload",CheckedFrames=emptyCount,PresentationMagazine=0,RecordedZeroAmmoShots=shots.All.Count(s=>s.AmmoAfter==0),Scope="The current recorded feed contains no zero-ammo shot fixture; no claim is made that a recorded empty-magazine transition was exercised."});
   var forced=Sample(gaitFrame,"reload",.3);check(forced.Info.State=="reload"&&forced.Info.ArmSubframe>0,"An explicitly requested reload remains available for source animation inspection");
   GeneralPovWeapon.CosmeticRecoilEnabled=false;foreach(var code in new[]{"AK","Carbine","LMG","Boltsniper"})
   {
    var frame=Frame(hunter.Index,code,260800);GeneralPovWeapon.AdsSelector=_=>0;var hip=Sample(frame);GeneralPovWeapon.AdsSelector=_=>.5;var half=Sample(frame);GeneralPovWeapon.AdsSelector=_=>1;var aimed=Sample(frame);var hipPoints=Points(hip.Model);var halfPoints=Points(half.Model);var aimedPoints=Points(aimed.Model);check(halfPoints.Length>=hipPoints.Length&&aimedPoints.Length>=halfPoints.Length,code+" aiming only adds the zoom sight after the arms and gun");halfPoints=halfPoints[..hipPoints.Length];aimedPoints=aimedPoints[..hipPoints.Length];var firstHalf=Delta(hipPoints,halfPoints);var secondHalf=Delta(halfPoints,aimedPoints);var total=Delta(hipPoints,aimedPoints);
    check(rigs.States(code).Contains("ads_idle")&&firstHalf.Max>.01&&secondHalf.Max>.01&&total.Max>.02,code+" ADS weights 0, 0.5 and 1 sample distinct decoded native aiming geometry");
    check(firstHalf.Max<total.Max*1.5&&secondHalf.Max<total.Max*1.5&&total.Max<100&&aimedPoints.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),code+" native ADS blend stays finite and between bounded hip/aimed source poses");
    check(aimedPoints.Count(p=>p.X>1&&Math.Abs(p.Y/p.X)<tan&&Math.Abs(p.Z/p.X)<tan*9/16)>1000,code+" native ADS pose retains visible matching arms and gun");
    rows.Add(new{Kind="native_ads_blend",Weapon=code,HipToHalfMaximumVertexDeltaCm=firstHalf.Max,HalfToAimedMaximumVertexDeltaCm=secondHalf.Max,HipToAimedMaximumVertexDeltaCm=total.Max,Vertices=aimedPoints.Length,Scope="Explicit ADS selector; no ADS timing inferred from an ultimate event or an unrecorded input."});
   }
   GeneralPovWeapon.AdsSelector=null;GeneralPovWeapon.CosmeticRecoilEnabled=true;
   foreach(var request in new[]{("Sequoia","Iso_X","equip"),("Sequoia","Iso_X","idle"),("Sequoia","Iso_X","cast"),("Sequoia","Iso_X","ready"),("Sequoia","Iso_X","confirm_hit"),("Iris","Realm_Victim","ready"),("Iris","Realm_Victim","hit_react")})
   {
    var player=match.Players.Single(p=>p.AgentCodename==request.Item1);var at=300000L;GeneralPovWeapon.AbilitySelector=_=>new(request.Item2,request.Item3,at-300,request.Item3=="idle","Explicit verification request; ability phase is not inferred from an ultimate marker");var pose=Sample(Frame(player.Index,"AK",at));
    check(pose.Info.Agent==request.Item1&&pose.Info.Weapon==request.Item2&&pose.Info.State==request.Item3&&pose.Info.ArmParts>0&&pose.Info.GunParts==0&&pose.Model.Children.Count==pose.Info.ArmParts,request.Item1+" "+request.Item3+" uses that player's own arms and no stale gun");
    check(GeneralPovWeapon.ApplyCameraMotion(Frame(player.Index,"AK",at),camera)==camera,"Explicit ability pose suppresses weapon cosmetic camera motion for "+request.Item1+" "+request.Item3);
    rows.Add(new{Kind="explicit_ability",Agent=pose.Info.Agent,Library=pose.Info.Weapon,State=pose.Info.State,pose.Info.ArmClip,pose.Info.ArmParts,pose.Info.GunParts,Vertices=Points(pose.Model).Length});
   }
  }
  finally{GeneralPovWeapon.CosmeticRecoilEnabled=savedRecoil;GeneralPovWeapon.RecordedReloadStartSelector=savedReload;GeneralPovWeapon.AbilitySelector=savedAbility;GeneralPovWeapon.AdsSelector=savedAds;}
  check(rigs.CachedPoses<=PovRigAnimation.PoseCacheLimit&&independent.CachedPoses<=PovRigAnimation.PoseCacheLimit,"Temporal sweeps and reverse seeks keep both CPU pose caches bounded");
  return rows;
 }
}
