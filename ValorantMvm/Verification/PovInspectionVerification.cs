using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class PovInspectionVerification
{
 internal static void Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Inspection motion output must be new.");Directory.CreateDirectory(output);
  var checks=new List<string>();var failures=new List<string>();void Check(bool value,string label){if(value)checks.Add(label);else failures.Add(label);}
  var match=MatchData.LoadBundled();var rigs=PovRigAnimation.LoadBundled();var events=RecordedInspections.LoadBundled();var rows=new List<object>();
  using var manifest=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(Path.Combine(PovRigAnimation.DataDirectory,"pov-manifest.json"),PovRigAnimation.ManifestSha256,16<<20));var m=manifest.RootElement;
  var clips=m.GetProperty("clips").EnumerateArray().ToArray();var routes=m.GetProperty("native_inspect_routes").EnumerateArray().ToArray();
  Check(routes.Length==25&&rigs.InspectionRouteCount==25,"All 25 recorded native FXC packages have explicit pose or nonpose classification");
  var targets=0;foreach(var route in routes)foreach(var target in new[]{"arms","gun_core","gun"})if(route.TryGetProperty(target,out var value)&&value.ValueKind==JsonValueKind.Object)
  {
   targets++;var clock=PovInspectionMotion.Read(value,name=>clips.FirstOrDefault(c=>c.GetProperty("target").GetString()==target&&c.GetProperty("name").GetString()==name) is var c&&c.ValueKind==JsonValueKind.Object?c.GetProperty("length").GetDouble():null);
   var seconds=Math.Min(.25,clock.Length/clock.Rate*.2);var a=clock.At(seconds,1000);var b=clock.At(seconds+.005,1000);
   Check(a is not null&&b is not null&&a.Clip==b.Clip&&b.Seconds>a.Seconds,"Native inspect fractional clock advances: "+route.GetProperty("effect_package").GetString()+" / "+target);
   Check(clock.At(-.001,1000) is null,"Inspection cannot precede its recorded start: "+target);
   if(clock.Sections.Length==0||clock.Sections.All(s=>s.Next is null||s.Next=="None"))Check(clock.At(clock.Length/clock.Rate+.001,1000) is null,"Finite native inspection terminates despite a still-active FXC: "+route.GetProperty("effect_package").GetString()+" / "+target);
   Check(clock.At(seconds,1000)==a,"Native montage random-access sampling is deterministic: "+target);
  }
  Check(targets==35,"All 35 exact native arm/core/cosmetic inspection targets were validated");
  ReplayFrame Frame(int player,long time)=>new(time,match.PovCamera(player,time,103)??new CameraPose(0,0,0,0,0,0,103),-1,-1,false,false,"recorded inspection geometry verification",match.EquipmentAt(player,time)??"unknown",GeneralPovWeapon.Rule,"native_asset_reconstructed_phase",false,true,PovKind.CameraOnly,player,match.Players[player].CharacterGuid);
  var geometryRoutes=0;foreach(var route in routes.Where(r=>r.GetProperty("pose_event").GetBoolean()))
  {
   var package=route.GetProperty("effect_package").GetString()!;object? row=null;
   foreach(var e in events.All.Where(e=>e.Package==package).OrderByDescending(e=>e.EndMsExclusive-e.StartMs))
   {
    var time=e.StartMs+Math.Min(250,Math.Max(20,(e.EndMsExclusive-e.StartMs)/3));if(time+5>=e.EndMsExclusive||match.Sample(e.Player,time) is not{Alive:true}||match.PovKindAt(e.Player,time)==PovKind.None)continue;
    var frame=Frame(e.Player,time);var first=rigs.Sample(frame);var next=rigs.Sample(frame with{TimeMs=time+5});if(first is null||next is null||first.Value.Info.InspectionPackage!=package||next.Value.Info.InspectionPackage!=package)continue;
    var a=Points(first.Value.Model);var b=Points(next.Value.Model);var maximum=a.Length==b.Length?a.Zip(b).Max(p=>(p.First-p.Second).Length):double.PositiveInfinity;
    Check(a.Length>200&&a.All(Finite)&&b.All(Finite),"Recorded inspect has finite source arms and body: "+package);
    Check(first.Value.Info.Agent==match.Players[e.Player].AgentCodename&&first.Value.Info.ArmParts>0&&first.Value.Info.GunParts>0,"Recorded inspection preserves owning agent and weapon geometry: "+package);
    Check(maximum>1e-6&&maximum<30,"Five millisecond inspection sample changes decoded geometry within a bounded step: "+package+" actual="+maximum);
    var hash=Identity(first.Value.Model);rigs.ClearPoseCacheForChecks();_ =rigs.Sample(frame with{TimeMs=time+31});var reverse=rigs.Sample(frame)!.Value;Check(Identity(reverse.Model)==hash,"Recorded inspection reverse seek reproduces exact geometry: "+package);
    row=new{Package=package,e.EffectId,e.Player,e.WeaponActor,e.StartMs,e.EndMsExclusive,TimeMs=time,NextMs=time+5,first.Value.Info,first.Value.Info.CosmeticKey,first.Value.Info.InspectionEffectId,first.Value.Info.InspectionPackage,first.Value.Info.InspectionManualPhaseInferred,first.Value.Info.InspectionPhaseStartMs,first.Value.Info.InspectionOutgoingEffectIds,first.Value.Info.CosmeticPostActionClip,MaximumVertexDeltaCm=maximum,PoseSha256=hash,Vertices=a.Length};geometryRoutes++;break;
   }
   Check(row is not null,"A real recorded equipped/alive interval samples the native pose route: "+package);if(row is not null)rows.Add(row);
  }
  Check(geometryRoutes==23,"All 23 pose-bearing native inspection packages produce actual recorded motion; two state/music-only packages never invent a pose");
  var edgeRows=new List<object>();foreach(var edge in new[]{286966L,287107L,287255L})
  {
   var before=rigs.Sample(Frame(3,edge-1))!.Value;var at=rigs.Sample(Frame(3,edge))!.Value;var after=rigs.Sample(Frame(3,edge+1))!.Value;var a=Points(Arms(before.Model,before.Info.ArmParts));var b=Points(Arms(at.Model,at.Info.ArmParts));var c=Points(Arms(after.Model,after.Info.ArmParts));var d0=a.Zip(b).Max(p=>(p.First-p.Second).Length);var d1=b.Zip(c).Max(p=>(p.First-p.Second).Length);
   Check(before.Info.State=="inspect"&&at.Info.State=="inspect"&&after.Info.State=="inspect"&&d0<1&&d1<1,"Incoming Circle inspect preserves matching-agent arm geometry across recorded edge "+edge+" (cm "+d0+", "+d1+")");
   var parts=new List<object>();for(var part=0;part<before.Model.Children.Count;part++)
   {
    var x=((MeshGeometry3D)((GeometryModel3D)before.Model.Children[part]).Geometry).Positions;var y=((MeshGeometry3D)((GeometryModel3D)at.Model.Children[part]).Geometry).Positions;var delta=x.Zip(y).Max(v=>(v.First-v.Second).Length);var visibleX=x.Count(Visible);var visibleY=y.Count(Visible);if(delta>100)Check(visibleX==0&&visibleY==0,"Native offstage Magazine_Extra reset has zero visible vertices at "+edge+" / part "+part);parts.Add(new{Part=part,MaximumVertexDeltaCm=delta,BeforeVisibleVertices=visibleX,AfterVisibleVertices=visibleY});
   }
   var circle=routes.Single(r=>r.GetProperty("effect_package").GetString()!.Contains("FXC_AK_Circle_Inspect_v2",StringComparison.Ordinal));Check(circle.GetProperty("gun").GetProperty("blend_in_seconds").GetDouble()==0,"Native Circle cosmetic zero blend is retained rather than inventing a smoothing duration");edgeRows.Add(new{TimeMs=edge,BeforeArmMaxCm=d0,AfterArmMaxCm=d1,at.Info.ArmClip,at.Info.InspectionPhaseStartMs,Parts=parts,NativeLimit="Circle gun cosmetic OverwriteSlot BlendIn=0 restarts authored ring rotations (Rear_L_Ring02 about77deg in first.15s); source-visible ring pop remains explicit. Offstage Magazine_Extra resets are reported separately."});
  }
  var fan=rigs.Sample(Frame(4,311283))!.Value;Check(fan.Info.State=="inspect"&&fan.Info.InspectionManualPhaseInferred&&fan.Info.InspectionPhaseStartMs<311033,"Repeated manual Fan taps keep an explicitly inferred continuous source-default phase instead of resetting at every FXC");
  var interruptedStarts=events.All.Where(e=>(e.Player==3&&e.StartMs==766700)||(e.Player==2&&e.StartMs==708465)).ToArray();
  var copyProof=rigs.VerifyCopiedCoreBinding("3edcba769f808f6c4dd9");Check(copyProof.ExcludedBones.Contains("Barrel")&&copyProof.ExcludedStayAtBind,"Circle skin-only Barrel retains native mesh bind instead of unrelated unkeyed USkeleton default");Check(copyProof.CopiedTracks>=10&&copyProof.CoreTracksMatch,"Actual core mesh bone channels including Root remain exactly copied");Check(copyProof.NativeStandaloneExtraTracks>0&&copyProof.NativeStandaloneTracksPreserved,"Native standalone cosmetic inspect/fire channels still animate skin-only bones exactly");
  var additiveProof=rigs.VerifyNativeAdditiveReference();Check(additiveProof.Target=="gun"&&additiveProof.ReferenceInNativeClosure,"Native standalone gun reference closure retains target-qualified skin-only reference transforms");Check(additiveProof.ReferenceVsBindDegrees>1,"Circle native Main_L_Ring03 reference differs meaningfully from mesh bind (over one degree)");Check(additiveProof.ComparedTracks>=7&&additiveProof.MaximumRotationError<.00002&&additiveProof.MaximumTranslationError<.00001&&additiveProof.MaximumScaleError<.00001,"Actual additive Delta at source reference frame reproduces all decoded selected tracks without adding the reference offset");
  var originalSight=Environment.GetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF");var originalInspect=Environment.GetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF");
  try
  {
   foreach(var start in interruptedStarts)
   {
    Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",null);var enabled=rigs.Sample(Frame(start.Player,start.StartMs));Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF","1");var disabled=rigs.Sample(Frame(start.Player,start.StartMs));
    Check(enabled is not null&&disabled is not null,"Interrupted inspect fixture has its recorded equipped source rig: "+start.StartMs);if(enabled is null||disabled is null)continue;var canceled=start.Player==3?4280L:3861L;
    Check(!enabled.Value.Info.InspectionOutgoingEffectIds.Contains(canceled),"A previously interrupted inspection cannot return as outgoing pose at "+start.StartMs);
    if(start.Player==3){var armsA=Points(Arms(enabled.Value.Model,enabled.Value.Info.ArmParts));var armsB=Points(Arms(disabled.Value.Model,disabled.Value.Info.ArmParts));Check(armsA.SequenceEqual(armsB),"Hype source .2-second incoming blend begins at zero weight after old inspect was canceled by attack");}
   }
   Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",null);var on=rigs.Sample(Frame(8,783590))!.Value;Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF","1");var off=rigs.Sample(Frame(8,783590))!.Value;Check(on.Info.State=="inspect"&&off.Info.InspectionEffectId is null&&Identity(on.Model)!=Identity(off.Model),"Same-frame inspect diagnostic toggle changes actual native geometry and participates in the pose cache");Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",null);Check(Identity(rigs.Sample(Frame(8,783590))!.Value.Model)==Identity(on.Model),"Restoring inspection mode reproduces its exact prior cached geometry");
   Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",null);var hip=rigs.Sample(Frame(3,273900))!.Value;Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF","1");var source=rigs.Sample(Frame(3,273900))!.Value;Check(hip.Info.SightCompatibilityApplied&&hip.Info.SightCompatibilityOmittedTriangles is >200 and <400,"Circle recorded Reflex hip compatibility omits only the exact rigid sight-subtree triangles");Check(Points(hip.Model).SequenceEqual(Points(source.Model))&&hip.Info.Muzzle==source.Info.Muzzle&&Triangles(source.Model)-Triangles(hip.Model)==hip.Info.SightCompatibilityOmittedTriangles,"Sight compatibility preserves every source vertex and the native muzzle; only selected triangle indices differ");
   Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",null);Check(Identity(rigs.Sample(Frame(3,273900))!.Value.Model)==Identity(hip.Model),"Same-frame sight off/on restores exact masked triangle geometry through cache");
   var gateBefore=rigs.Sample(Frame(3,273947))!.Value;var gateAfter=rigs.Sample(Frame(3,273948))!.Value;var ads=rigs.Sample(Frame(3,274080))!.Value;
   Check(gateBefore.Info.SightCompatibilityApplied&&gateBefore.Info.SightAccessoryParts==0&&!gateAfter.Info.SightCompatibilityApplied&&gateAfter.Info.SightAccessoryParts>0,"Native recorded .15 second zoom crosses the separate Reflex .25 visibility gate at 273948ms");Check(!ads.Info.SightCompatibilityApplied&&ads.Info.SightAccessoryParts>0&&Points(ads.Model).All(Finite),"Settled recorded ADS includes finite native Circle v2 optic geometry and leaves integrated source sights unchanged");
   var other=rigs.Sample(Frame(8,783590))!.Value;Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF","1");Check(Identity(rigs.Sample(Frame(8,783590))!.Value.Model)==Identity(other.Model)&&!other.Info.SightCompatibilityApplied,"A non-Circle recorded skin is byte-identical under the Circle-only compatibility toggle");
   rows.Add(new{Kind="circle_sight",Player=3,Actor=5782,Key="3edcba769f808f6c4dd9",HipMs=273900,GateBeforeMs=273947,GateAfterMs=273948,AdsMs=274080,hip.Info.SightCompatibilityOmittedTriangles,AdsParts=ads.Info.SightAccessoryParts,HipPoseSha256=Identity(hip.Model),AdsPoseSha256=Identity(ads.Model)});
  }
  finally{Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",originalSight);Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",originalInspect);}
  File.WriteAllText(Path.Combine(output,"verification.json"),JsonSerializer.Serialize(new{Passed=failures.Count==0,Checks=checks,Failures=failures,ManifestSha256=PovRigAnimation.ManifestSha256,CosmeticRecoilEnabled=GeneralPovWeapon.CosmeticRecoilEnabled,RecordedEffects=events.All.Count,RecordedStartGroups=events.DistinctStartGroups,NativeTargets=targets,GeometryRoutes=geometryRoutes,InspectionEdges=edgeRows,CopyPoseBinding=copyProof,NativeAdditiveReference=additiveProof,Rows=rows,Scope="CPU native source montage section/segment clock, actual recorded player/weapon inspect geometry and reverse seeking. Native local montage positions, persistent Fan loop queues, TimeModifier, interrupted blend graph and 3P inspect assets remain unavailable; phase is reconstructed from observed FXC edges."},new JsonSerializerOptions{WriteIndented=true}));
  if(failures.Count>0)throw new InvalidDataException("Inspection motion failed: "+string.Join("; ",failures));
 }
 static Model3DGroup Arms(Model3DGroup model,int count){var result=new Model3DGroup();foreach(var part in model.Children.Take(count))result.Children.Add(part);return result;}
 static int Triangles(Model3DGroup model)=>model.Children.OfType<GeometryModel3D>().Sum(p=>((MeshGeometry3D)p.Geometry).TriangleIndices.Count/3);
 static bool Visible(Point3D p)=>p.X>1&&Math.Abs(p.Y/p.X)<Math.Tan(70*Math.PI/360)&&Math.Abs(p.Z/p.X)<Math.Tan(70*Math.PI/360)*9/16;
 static bool Finite(Point3D p)=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z);
 static Point3D[] Points(Model3DGroup model)=>model.Children.OfType<GeometryModel3D>().SelectMany(p=>((MeshGeometry3D)p.Geometry).Positions).ToArray();
 static string Identity(Model3DGroup model){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var part in model.Children.OfType<GeometryModel3D>()){var mesh=(MeshGeometry3D)part.Geometry;foreach(var p in mesh.Positions){hash.AppendData(BitConverter.GetBytes(p.X));hash.AppendData(BitConverter.GetBytes(p.Y));hash.AppendData(BitConverter.GetBytes(p.Z));}foreach(var i in mesh.TriangleIndices)hash.AppendData(BitConverter.GetBytes(i));}return Convert.ToHexString(hash.GetHashAndReset());}
}
