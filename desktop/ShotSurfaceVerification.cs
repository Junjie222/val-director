using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Small CPU fixtures: no bundled replay load, renderer, GL context or map allocation.
internal static class ShotSurfaceVerification
{
 internal static void Run(string reportPath)
 {
  if(File.Exists(reportPath)||Directory.Exists(reportPath))throw new IOException("Surface verification output must be new.");
  var checks=new List<string>();
  void Check(bool condition,string name){if(!condition)throw new InvalidDataException("Shot surface check failed: "+name);checks.Add(name);}
  const string scene="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",replay="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
  static ShotEvents.Shot Shot(int id,Point3D? origin=null,IReadOnlyList<Vector3D>? directions=null,IReadOnlyList<ShotEvents.Impact>? impacts=null)
   =>new(1000,id,0,100,"Vandal",200,"primary",20,null,null,origin??new(0,0,0),90,0,new(0,1,0),directions??new[]{new Vector3D(1,0,0)},impacts??Array.Empty<ShotEvents.Impact>());
  static ShotSurfaceQueries.SurfaceLeaf Leaf(double x,string name="exact-source-material",bool reverse=false,Rect3D? bounds=null,int node=7,Transform3D? transform=null)
  {
   var mesh=new MeshGeometry3D{Positions=new(){new(x,-2,-2),new(x,2,-2),new(x,0,2)},TriangleIndices=reverse?new(){0,2,1}:new(){0,1,2}};
   if(transform is not null)for(var i=0;i<mesh.Positions.Count;i++)mesh.Positions[i]=transform.Transform(mesh.Positions[i]);
   mesh.Freeze();return new(mesh,bounds??mesh.Bounds,new(name,"/Game/Exact/"+name),node,3,2);
  }
  ShotSurfaceQueries Service(ShotEvents.Shot shot,IReadOnlyList<ShotSurfaceQueries.SurfaceLeaf> leaves,int budget=100000)
   =>new(scene,replay,new[]{shot},()=>leaves,budget);
  static bool Close(double a,double b)=>Math.Abs(a-b)<1e-8;
  static bool ClosePoint(Point3D p,Point3D expected)=>(p-expected).Length<1e-8;

  // Wrong nearest-hit selection must fail even if the broadphase finds a farther leaf first.
  var shot=Shot(1);var nearer=Leaf(6,"near-material",node:11);var farther=Leaf(10,"far-material",bounds:new Rect3D(0,-2,-2,10,4,4),node:22);
  var nearest=Service(shot,new[]{farther,nearer}).ForProjectile(shot,0);
  Check(nearest.Status==ShotSurfaceQueries.QueryStatus.Hit&&nearest.Contact is { } hit&&ClosePoint(hit.PointCm,new(6,0,0))&&Close(hit.DistanceCm,6)&&hit.Node==11&&hit.Material.SourceName=="near-material","Nearest actual triangle wins over earlier broadphase box and retains exact source material");
  Check(nearest.Contact is { } normal&&normal.Normal==new Vector3D(-1,0,0)&&normal.NativePhysSurface is null&&!normal.NativeCollisionOverrideVerified&&normal.Evidence==ShotSurfaceQueries.ContactEvidence.ReconstructedRenderGeometry,"Contact normal faces incoming ray and evidence never claims native collision or physical surface");

  var reverse=Service(shot,new[]{Leaf(6,reverse:true)}).ForProjectile(shot,0);
  Check(reverse.Contact is { } mirrored&&ClosePoint(mirrored.PointCm,new(6,0,0))&&mirrored.Normal==new Vector3D(-1,0,0)&&mirrored.SourceFaceNormal==new Vector3D(-1,0,0),"Mirrored winding retains the point and source face normal while orienting presentation normal");
  var tie=Service(shot,new[]{Leaf(6,"first"),Leaf(6,"second")}).ForProjectile(shot,0);
  Check(tie.Contact?.Material.SourceName=="first"&&tie.Contact.Leaf==0&&tie.Contact.Triangle==0,"Coincident triangle tie uses stable leaf and triangle order");

  var off=Leaf(3,transform:new TranslateTransform3D(0,100,0));var cull=Service(shot,new[]{off,Leaf(6)}).ForProjectile(shot,0);
  Check(cull.CandidateLeaves==1&&cull.TestedTriangles==1&&Close(cull.Contact!.DistanceCm,6),"Off-ray leaf bounds cull triangle work");
  var transform=new Transform3DGroup();transform.Children.Add(new ScaleTransform3D(-2,3,.5));transform.Children.Add(new TranslateTransform3D(20,0,0));
  var transformed=Service(shot,new[]{Leaf(3,transform:transform)}).ForProjectile(shot,0);
  Check(transformed.Contact is { } baked&&ClosePoint(baked.PointCm,new(14,0,0))&&baked.Normal==new Vector3D(-1,0,0),"Already baked mirrored nonuniform scale and translation are applied exactly once");
  var rotatedShot=Shot(7,directions:new[]{new Vector3D(0,1,0)});var rotation=new RotateTransform3D(new AxisAngleRotation3D(new(0,0,1),90));
  var rotated=Service(rotatedShot,new[]{Leaf(3,transform:rotation)}).ForProjectile(rotatedShot,0);
  Check(rotated.Contact is { } rotatedHit&&ClosePoint(rotatedHit.PointCm,new(0,3,0))&&(rotatedHit.Normal-new Vector3D(0,-1,0)).Length<1e-8,"Baked rotation preserves literal ray point and geometric normal");
  var obliqueMesh=new MeshGeometry3D{Positions=new(){new(9,0,0),new(0,9,0),new(0,0,9)},TriangleIndices=new(){0,1,2}};obliqueMesh.Freeze();
  var obliqueShot=Shot(8,new(1,1,1),new[]{new Vector3D(.5773502691896258,.5773502691896258,.5773502691896258)});
  var oblique=Service(obliqueShot,new[]{new ShotSurfaceQueries.SurfaceLeaf(obliqueMesh,obliqueMesh.Bounds,new("oblique"),8,9,10)}).ForProjectile(obliqueShot,0);
  Check(oblique.Contact is { } obliqueHit&&ClosePoint(obliqueHit.PointCm,new(3,3,3))&&Close(obliqueHit.DistanceCm,3.4641016151377544)&&(obliqueHit.Normal-new Vector3D(-.5773502691896258,-.5773502691896258,-.5773502691896258)).Length<1e-8,"Translated oblique ray intersects all three axes with literal point distance and normal");
  var multipleMesh=new MeshGeometry3D{Positions=new(){new(10,-2,-2),new(10,2,-2),new(10,0,2),new(6,-2,-2),new(6,2,-2),new(6,0,2)},TriangleIndices=new(){0,1,2,3,4,5}};multipleMesh.Freeze();
  var multiple=Service(shot,new[]{new ShotSurfaceQueries.SurfaceLeaf(multipleMesh,multipleMesh.Bounds,new("multiple"),1,1,1)}).ForProjectile(shot,0);
  Check(multiple.Contact is {DistanceCm:6,Triangle:1}&&multiple.TestedTriangles==2,"Nearest triangle is selected within one leaf rather than accepting its first triangle");

  var missShot=Shot(2,directions:new[]{new Vector3D(0,1,0)});var miss=Service(missShot,new[]{Leaf(6)}).ForProjectile(missShot,0);
  Check(miss.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&miss.Contact is null&&miss.TestedTriangles==0,"Parallel ray outside a leaf is an explicit geometry miss");
  var coplanarShot=Shot(14,new(6,-3,0),new[]{new Vector3D(0,1,0)});var coplanar=Service(coplanarShot,new[]{Leaf(6)}).ForProjectile(coplanarShot,0);
  Check(coplanar.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&coplanar.CandidateLeaves==1&&coplanar.TestedTriangles==1,"Coplanar parallel triangle ray does not divide by zero or fabricate a contact");
  var outsideTriangle=Shot(9,new(0,1.9,1.9));var triangleMiss=Service(outsideTriangle,new[]{Leaf(6)}).ForProjectile(outsideTriangle,0);
  Check(triangleMiss.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&triangleMiss.CandidateLeaves==1&&triangleMiss.TestedTriangles==1,"Intersecting a leaf box outside its triangle does not create a contact");
  var bounded=Service(shot,new[]{Leaf(6)}).ForProjectile(shot,0,5);
  Check(bounded.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&bounded.Contact is null,"Surface beyond inferred maximum range is not invented as an endpoint");
  var edgeShot=Shot(3,new(0,-2,-2));var edge=Service(edgeShot,new[]{Leaf(6)}).ForProjectile(edgeShot,0);
  Check(edge.Contact is { } edgeHit&&ClosePoint(edgeHit.PointCm,new(6,-2,-2)),"Exact triangle vertex grazing remains a bounded hit");
  var roundedMesh=new MeshGeometry3D{Positions=new(){new(6,9999,-2),new(6,10000.0001,-2),new(6,10000.0001,2)},TriangleIndices=new(){0,1,2}};roundedMesh.Freeze();
  var roundedShot=Shot(10,new(0,10000.00005,0));var roundedLeaf=new ShotSurfaceQueries.SurfaceLeaf(roundedMesh,new Rect3D(6,9999,-2,0,1,4),new("float-bounds"),1,1,1,.001);
  Check(Service(roundedShot,new[]{roundedLeaf}).ForProjectile(roundedShot,0).Contact is { } padded&&ClosePoint(padded.PointCm,new(6,10000.00005,0)),"Explicit measured padding prevents float-rounded GPU bounds from hiding a double-position edge");
  var onPlane=Service(shot,new[]{Leaf(0),Leaf(6)}).ForProjectile(shot,0);
  Check(onPlane.Contact is { } positive&&Close(positive.DistanceCm,6),"Zero-distance origin-plane contact is excluded in favor of a positive surface");
  var degenerateMesh=new MeshGeometry3D{Positions=new(){new(3,0,0),new(3,1,0),new(3,2,0)},TriangleIndices=new(){0,1,2}};degenerateMesh.Freeze();
  var degenerate=new ShotSurfaceQueries.SurfaceLeaf(degenerateMesh,degenerateMesh.Bounds,new("degenerate"),-1,-1,-1);
  Check(Service(shot,new[]{degenerate,Leaf(6)}).ForProjectile(shot,0).Contact is {DistanceCm:6},"Degenerate triangles cannot replace a valid nearer-facing surface");

  var impacts=new[]{new ShotEvents.Impact(new(4,0,0),new(-1,0,0),300,1,"Head","headshot",160,true,true,4,0)};
  var recorded=Shot(4,impacts:impacts);var leavesCalled=0;
  var bypass=new ShotSurfaceQueries(scene,replay,new[]{recorded},()=>{leavesCalled++;return new[]{Leaf(2)};});var before=ShotEvents.GetPaths(recorded)[0];var bypassResult=bypass.ForProjectile(recorded,0);var after=ShotEvents.GetPaths(recorded)[0];
  Check(bypassResult.Status==ShotSurfaceQueries.QueryStatus.RecordedEndpointBypass&&bypassResult.Contact is null&&leavesCalled==0&&before.EndCm==new Point3D(4,0,0)&&after.EndCm==before.EndCm&&ReferenceEquals(recorded.Impacts[0],impacts[0]),"Recorded damage and wallbang endpoints bypass lazy geometry without mutation");
  var pellets=Shot(5,directions:new[]{new Vector3D(1,0,0),new Vector3D(0,1,0)},impacts:impacts);var pelletService=Service(pellets,new[]{Leaf(2)});
  Check(pelletService.ForProjectile(pellets,0).Status==ShotSurfaceQueries.QueryStatus.RecordedEndpointBypass&&pelletService.ForProjectile(pellets,1).Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange,"Only the projectile with a recorded endpoint bypasses; aim direction is never substituted for another pellet");

  // A partial search must not report the early farther hit as complete.
  var budget=Service(shot,new[]{farther,nearer},1);var incomplete=budget.ForProjectile(shot,0);
  Check(incomplete.Status==ShotSurfaceQueries.QueryStatus.IncompleteBudget&&incomplete.Contact is null&&incomplete.TestedTriangles==1,"Hard budget discards partial nearest result and remains distinct from a miss");
  Check(ReferenceEquals(incomplete,budget.ForProjectile(shot,0)),"Bounded incomplete result is cached to avoid recurring frame work");
  var pruned=Service(shot,new[]{Leaf(6),Leaf(10)},1).ForProjectile(shot,0);
  Check(pruned.Status==ShotSurfaceQueries.QueryStatus.Hit&&pruned.Contact is {DistanceCm:6}&&pruned.TestedTriangles==1,"Established nearest hit prunes farther boxes without false budget exhaustion");
  var exactBudget=Service(outsideTriangle,new[]{Leaf(6),Leaf(10)},2).ForProjectile(outsideTriangle,0);
  Check(exactBudget.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&exactBudget.TestedTriangles==2,"An exactly sufficient triangle budget completes an explicit miss");
  var calls=0;var cached=new ShotSurfaceQueries(scene,replay,new[]{shot},()=>{calls++;return new[]{Leaf(6)};});var first=cached.ForProjectile(shot,0);
  Check(ReferenceEquals(first,cached.ForProjectile(shot,0))&&calls==1&&cached.ComputedProjectiles==1&&cached.CachedProjectiles==1,"Paused frames and freecam repeated requests reuse one projectile result and one lazy leaf initialization");
  var ranges=Service(shot,new[]{Leaf(6)});var shortRange=ranges.ForProjectile(shot,0,5);var longRange=ranges.ForProjectile(shot,0,10);
  Check(shortRange.Status==ShotSurfaceQueries.QueryStatus.NoHitWithinRange&&longRange.Contact is {DistanceCm:6}&&ReferenceEquals(shortRange,ranges.ForProjectile(shot,0,5))&&ranges.ComputedProjectiles==2,"Different inferred maximum ranges have distinct cached outcomes");
  var sameId=Shot(1);var otherReplay=new ShotSurfaceQueries(scene,new string('c',64),new[]{sameId},()=>new[]{Leaf(9)});var otherScene=new ShotSurfaceQueries(new string('d',64),replay,new[]{sameId},()=>new[]{Leaf(12)});
  Check(otherReplay.ForProjectile(sameId,0).Contact is {DistanceCm:9}&&otherScene.ForProjectile(sameId,0).Contact is {DistanceCm:12}&&first.Contact is {DistanceCm:6},"Equal effect IDs in separate replay and scene instances cannot share cached contacts");
  var foreignRejected=false;try{cached.ForProjectile(sameId,0);}catch(ArgumentException){foreignRejected=true;}
  Check(foreignRejected,"A same-ID foreign replay shot cannot enter an existing scoped query cache");
  var evictionA=Shot(11);var evictionB=Shot(12);var evictionC=Shot(13);var boundedCache=new ShotSurfaceQueries(scene,replay,new[]{evictionA,evictionB,evictionC},()=>new[]{Leaf(6)},cacheCapacity:2);
  var oldResult=boundedCache.ForProjectile(evictionA,0);boundedCache.ForProjectile(evictionB,0);boundedCache.ForProjectile(evictionC,0);var renewed=boundedCache.ForProjectile(evictionA,0);
  Check(boundedCache.CachedProjectiles==2&&boundedCache.ComputedProjectiles==4&&!ReferenceEquals(oldResult,renewed)&&renewed.Contact is {DistanceCm:6},"Bounded cache evicts an old result without changing reconstructed geometry");
  var invalidShot=Shot(6,directions:new[]{new Vector3D(0,0,0)});var invalidRejected=false;try{Service(invalidShot,new[]{Leaf(6)}).ForProjectile(invalidShot,0);}catch(ArgumentException){invalidRejected=true;}
  Check(invalidRejected,"Zero projectile vector is rejected before intersection math");
  var mutableRejected=false;var mutable=new MeshGeometry3D{Positions=new(){new(1,-1,-1),new(1,1,-1),new(1,0,1)},TriangleIndices=new(){0,1,2}};
  try{Service(shot,new[]{new ShotSurfaceQueries.SurfaceLeaf(mutable,mutable.Bounds,new("mutable"),0,0,0)}).ForProjectile(shot,0);}catch(InvalidDataException){mutableRejected=true;}
  Check(mutableRejected,"Mutable geometry is refused instead of producing stale cached contacts");
  var physical=Leaf(6) with{Material=new("exact-source-material","/Game/Exact/source","/Game/Environment/PhysicalMaterials/M_Wood.0","direct explicit nonnull PhysMaterial")};var declared=Service(shot,new[]{physical}).ForProjectile(shot,0).Contact!;
  Check(declared.Material.DeclaredPhysicalMaterial=="/Game/Environment/PhysicalMaterials/M_Wood.0"&&declared.NativePhysSurface is null&&!declared.NativeCollisionOverrideVerified,"Exact authoring physical declaration survives without inventing a native physical surface or override");

  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
  File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=true,CheckCount=checks.Count,Checks=checks,Scope="Synthetic frozen meshes and literal recorded-ray DTOs only; no map load, GL, app, native collision or visual parity claim."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
