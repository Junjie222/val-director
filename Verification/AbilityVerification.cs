using System.IO;
using System.Text.Json;
namespace ValorantMvm;

internal static class AbilityVerification
{
 internal static int Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Refusing to overwrite ability verification output.");
  var checks=new List<object>();void Check(bool ok,string name){checks.Add(new{Name=name,Passed=ok});if(!ok)throw new InvalidDataException(name);}
  var d=AbilityData.LoadBundled();var orbs=d.WorldObjects.Where(x=>x.Kind=="iso_orb").ToArray();
  Check(orbs.Length==5&&d.WorldObjects.Count(x=>x.Kind=="iso_shield")==8,"Exactly five recorded orbs and eight shield actors");
  Check(orbs.Select(x=>(x.ActorGuid,x.StartMs,x.EndMsExclusive)).SequenceEqual(new[]{(6688,248774L,249811L),(10672,525654L,526529L),(11006,535488L,536914L),(11238,540377L,543368L),(24298,1013416L,1014560L)}),"All orb identities and source lifecycle times");
  foreach(var orb in orbs)
  {Check(!d.At(orb.StartMs-1).Contains(orb),$"Orb {orb.ActorGuid} absent before spawn");Check(d.At(orb.StartMs).Contains(orb)&&d.At(orb.EndMsExclusive-1).Contains(orb),$"Orb {orb.ActorGuid} visible at its recorded lifecycle endpoints");Check(!d.At(orb.EndMsExclusive).Contains(orb),$"Orb {orb.ActorGuid} absent at channel close");}
  Check(d.At(526000).Single(x=>x.Kind=="iso_orb").ActorGuid==10672&&d.At(248900).Single(x=>x.Kind=="iso_orb").ActorGuid==6688&&d.At(526000).Single(x=>x.Kind=="iso_orb").ActorGuid==10672,"Arbitrary backward and forward seek is stateless");
  Check(d.InRealm(2,521943)&&d.InRealm(2,528162)&&!d.InRealm(2,521942)&&!d.InRealm(2,528163),"Iso realm uses recorded sample boundaries without crossing a teleport");
  Check(d.InRealm(9,525654)&&!d.InRealm(8,525654)&&d.RealmAnchorAt(2,526000)?.X==-50000,"Only the recorded participants are assigned to the recorded arena");
  Check(d.EquippedAt(2,512043)?.ClassName=="Ability_X_Sequoia_ArenaLineCapture"&&d.EquippedAt(2,521436)?.ClassName=="Equippable_Sequoia_X_ArenaTeleport"&&d.EquippedAt(2,523435) is null,"Ability equipment ends exactly when the recorded gun returns");
  Check(d.WorldObjects.Where(x=>!x.EndRecorded).All(x=>x.EndMsExclusive==d.DurationMs+1),"Unclosed actors are bounded by replay end, not invented destruction");
  var presentation=AbilityPresentation.LoadBundled();Check(AbilityPresentation.IsoAssets&&presentation.RealmParts==16&&presentation.RealmTriangles==8980,"All sixteen source CDO realm component meshes decode as the source's 8980 triangles with their pinned manifest");
  Check(d.WorldObjects.Count(x=>x.Kind=="iso_cover")==6&&presentation.CoverParts==1&&presentation.CoverTriangles==2704,"Six recorded cover actors bind the actual 2704-triangle Seq_C_Wall mesh, not collision cubes");
  var orbFrame=new ReplayFrame(248900,new(5865.9,3100,770.1,180,0,0,103),-1,-1,false,false,"CPU source ability geometry",FirstPersonWeapon:false,Pov:PovKind.None);
  var instance=presentation.Sample(orbFrame).Single(x=>x.Pose.StartsWith("iso_orb_",StringComparison.Ordinal));
  Check(instance.Guid==6688&&instance.Root==orbs[0].LocationCm&&instance.Parts.Single().Indices.Length==6,"Native orb sprite is at its recorded world spawn transform");
  var pv=instance.Parts.Single().Vertices;double Min(int axis)=>Enumerable.Range(0,pv.Length/12).Min(i=>(double)pv[i*12+axis]);double Max(int axis)=>Enumerable.Range(0,pv.Length/12).Max(i=>(double)pv[i*12+axis]);
  Check(Math.Abs(Math.Sqrt(Math.Pow(Max(0)-Min(0),2)+Math.Pow(Max(1)-Min(1),2))-50)<.001&&Math.Abs(Max(2)-Min(2)-50)<.001,"Native active LoopingSphere sprite has the authored fifty centimetre size");
  var arenaFrame=orbFrame with{TimeMs=526000,Camera=new(-50000,-1000,-49800,90,0,0,103),PovCharacterGuid=1204};var arenaInstances=presentation.Sample(arenaFrame);var arenaInstance=arenaInstances.Single(x=>x.Pose.StartsWith("iso_arena_",StringComparison.Ordinal));
  Check(arenaInstance.Guid==1174&&arenaInstance.Root.X==-50000&&arenaInstance.Root.Z==-50000,"Realm is anchored to the recorded arena actor, not the normal map");
  Check(arenaInstance.Parts.All(p=>p.Vertices.Where((_,i)=>i%12<8).All(float.IsFinite))&&arenaInstance.Parts.SelectMany(p=>p.Indices).All(i=>i>=0),"Native realm component transforms produce finite geometry");
  Check(arenaInstances.Any(x=>x.Guid==10672),"Source arena orb is present at its recorded time and transform");
  var coverInstances=arenaInstances.Where(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal)).ToArray();
  Check(coverInstances.Select(x=>x.Guid).Order().SequenceEqual(new[]{1178,1182,1186}),"Only the three cover actors belonging to the visited native arena are rendered");
  Check(coverInstances.All(x=>d.WorldObjects.Single(o=>o.ActorGuid==x.Guid) is { } source&&x.Root==source.LocationCm&&x.Yaw==source.YawDeg),"Cover mesh uses recorded source placement/yaw without applying the collision-only WallZOffset");
  var coverAnchor=d.RealmIntervals.Where(x=>x.ArenaGuid==1174).Min(x=>x.StartMs);int CoversAt(long time)=>presentation.Sample(arenaFrame with{TimeMs=time}).Count(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal));
  Check(CoversAt(67)==0&&CoversAt(coverAnchor+IsoCoverPresentation.StartRelativeMs-1)==0&&CoversAt(coverAnchor+IsoCoverPresentation.StartRelativeMs)==3,"Level-load actor spawn does not invent an intro trigger; source-relative activation uses the explicit inferred realm anchor");
  Check(CoversAt(coverAnchor+IsoCoverPresentation.EndRelativeMs-1)==3&&CoversAt(coverAnchor+IsoCoverPresentation.EndRelativeMs)==0&&CoversAt(528265)==0,"Cover subset stops at its conservative native timer bound and remains absent after the realm");
  Check(CoversAt(524000)==3&&CoversAt(521943)==0&&CoversAt(524000)==3,"Cover source phase is stateless under backward and forward seeking");
  Check(!presentation.Sample(arenaFrame with{TimeMs=524000,Camera=new(50000,-1010,-49800,90,0,0,103)}).Any(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal)),"The unvisited second source arena gets no inferred cover activation");
  var oldCovers=Environment.GetEnvironmentVariable("MVM_ABILITY_COVERS_OFF");
  try{Environment.SetEnvironmentVariable("MVM_ABILITY_COVERS_OFF","1");var without=presentation.Sample(arenaFrame);Check(!without.Any(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal))&&without.Any(x=>x.Pose.StartsWith("iso_arena_",StringComparison.Ordinal))&&without.Any(x=>x.Guid==10672),"Cover A/B toggle preserves realm and recorded orb geometry");}
  finally{Environment.SetEnvironmentVariable("MVM_ABILITY_COVERS_OFF",oldCovers);}
  var shieldFrame=orbFrame with{TimeMs=244000};var visibleShield=presentation.Sample(shieldFrame).Single(x=>x.Pose.StartsWith("iso_shield_",StringComparison.Ordinal));var owner=MatchData.LoadBundled().Sample(2,244000)!;
  Check(visibleShield.Guid==6510&&visibleShield.Root==owner.Value.NativeRootCm&&visibleShield.Parts.Single().Indices.Length>0,"Native FrameAll shield geometry follows its recorded effect-context character");
  Check(!presentation.Sample(shieldFrame with{PovCharacterGuid=1204}).Any(x=>x.Pose.StartsWith("iso_shield_",StringComparison.Ordinal)),"Same-time native three-person shield is omitted only from its recorded owner's POV");
  var oldOrb=Environment.GetEnvironmentVariable("MVM_ABILITY_ORBS_OFF");var oldRealm=Environment.GetEnvironmentVariable("MVM_ABILITY_REALM_OFF");var oldShield=Environment.GetEnvironmentVariable("MVM_ABILITY_SHIELDS_OFF");
  try{Environment.SetEnvironmentVariable("MVM_ABILITY_ORBS_OFF","1");Environment.SetEnvironmentVariable("MVM_ABILITY_REALM_OFF","1");Environment.SetEnvironmentVariable("MVM_ABILITY_SHIELDS_OFF","1");Check(presentation.Sample(arenaFrame).Count==0&&presentation.Sample(shieldFrame).Count==0,"Source ability layer toggles remove only their requested geometry");}
  finally{Environment.SetEnvironmentVariable("MVM_ABILITY_ORBS_OFF",oldOrb);Environment.SetEnvironmentVariable("MVM_ABILITY_REALM_OFF",oldRealm);Environment.SetEnvironmentVariable("MVM_ABILITY_SHIELDS_OFF",oldShield);}
  var zoom=new RecordedWeaponState.Zoom(103,82.4,70,60,-1,0,.2,0,1000,1000,null,null,"Projection test with recorded-form endpoints");
  var half=PresentationBindings.ProjectionAt(zoom,1100);var end=PresentationBindings.ProjectionAt(zoom with{TransitionStateRaw=1},1200);
  Check(Math.Abs(half.NativeWorldFov!.Value-92.7)<1e-9&&half.FirstPersonFov==65&&half.AdsFraction==.5,"Reconstructed linear transition keeps world FOV, viewmodel FOV and ADS channels separate");
  Check(end.NativeWorldFov==82.4&&end.FirstPersonFov==60&&end.AdsFraction==1,"Native zero is the first ADS level and recorded completed states hold their target");
  Check(Math.Abs(PresentationBindings.MapLens(90,103)-90)<1e-9&&Math.Abs(PresentationBindings.MapLens(103,82.4)-82.4)<1e-9,"Native default 103 preserves an authored player lens and source lens maps to itself");
  var custom=PresentationBindings.MapLens(90,82.4);Check(custom>60&&custom<70&&Math.Abs(custom-90*82.4/103)>1,"Authored player FOV uses projective tangent ratios rather than angle multiplication");
  PresentationBindings.Configure();var reloadFrame=orbFrame with{TimeMs=87765,PovCharacterGuid=1646,Player=9};var recordedReload=GeneralPovWeapon.RecordedReloadSelector?.Invoke(reloadFrame);
  Check(recordedReload is {StartMs:87765,EndMsExclusive:89273}&&GeneralPovWeapon.RecordedReloadSelector?.Invoke(reloadFrame with{TimeMs=89273}) is null,"Native Miks reload selector retains its exact recorded end/cancel bound");
  var report=new{schema="mvm-ability-verification-1",passed=checks.Count,failed=0,DataSha256=AbilityData.DataSha256,CoverManifestSha256=IsoCoverPresentation.ManifestSha256,coverPhaseBasis=IsoCoverPresentation.PhaseBasis,objects=d.WorldObjects.Count,equipment=d.EquipmentIntervals.Count,checks,limits="Cover is actual native geometry with an authored Bright Color subset and inferred realm-entry phase. Native procedural wall masks/displacement, visual intro/removal and exact FXC attachment remain unavailable. GPU appearance requires separate checks."};
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
