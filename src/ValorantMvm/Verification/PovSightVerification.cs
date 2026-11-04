using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Exact reported-frame CPU geometry regression. Native GPU/cut-boundary review is separate.
internal static class PovSightVerification
{
 internal sealed record Hit(int Part,int Triangle,int[] Vertices,double Distance);
 internal static Hit[] Ray(Model3DGroup model,double fov,int x,int y)
 {
  var tangent=Math.Tan(fov*Math.PI/360);var ray=new Vector3D(1,-((x+.5-960)/960)*tangent,-((y+.5-540)/960)*tangent);var result=new List<Hit>();var part=0;
  foreach(var g in model.Children.OfType<GeometryModel3D>())
  {
   var mesh=(MeshGeometry3D)g.Geometry;var indices=mesh.TriangleIndices;
   for(var i=0;i<indices.Count;i+=3)
   {
    var a=mesh.Positions[indices[i]];var b=mesh.Positions[indices[i+1]];var c=mesh.Positions[indices[i+2]];var e1=b-a;var e2=c-a;var h=Vector3D.CrossProduct(ray,e2);var det=Vector3D.DotProduct(e1,h);if(Math.Abs(det)<1e-9)continue;var s=new Vector3D(-a.X,-a.Y,-a.Z);var u=Vector3D.DotProduct(s,h)/det;if(u<0||u>1)continue;var q=Vector3D.CrossProduct(s,e1);var v=Vector3D.DotProduct(ray,q)/det;if(v<0||u+v>1)continue;var distance=Vector3D.DotProduct(e2,q)/det;if(distance>0)result.Add(new(part,i/3,[indices[i],indices[i+1],indices[i+2]],distance));
   }
   part++;
  }
  return result.OrderBy(h=>h.Distance).ToArray();
 }
 static Point3D[] Points(Model3DGroup m)=>m.Children.OfType<GeometryModel3D>().SelectMany(g=>((MeshGeometry3D)g.Geometry).Positions).ToArray();
 static int Triangles(Model3DGroup m)=>m.Children.OfType<GeometryModel3D>().Sum(g=>((MeshGeometry3D)g.Geometry).TriangleIndices.Count/3);
 static string Identity(Model3DGroup m){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var g in m.Children.OfType<GeometryModel3D>()){var mesh=(MeshGeometry3D)g.Geometry;foreach(var p in mesh.Positions){hash.AppendData(BitConverter.GetBytes(p.X));hash.AppendData(BitConverter.GetBytes(p.Y));hash.AppendData(BitConverter.GetBytes(p.Z));}foreach(var i in mesh.TriangleIndices)hash.AppendData(BitConverter.GetBytes(i));}return Convert.ToHexString(hash.GetHashAndReset());}
 internal static void Run(string output)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Reported sight output must be new.");Directory.CreateDirectory(output);PresentationBindings.Configure();var match=MatchData.LoadBundled();var rigs=PovRigAnimation.LoadBundled();var cosmetics=CosmeticData.LoadBundled();var checks=new List<string>();var failures=new List<string>();var rows=new List<object>();void Check(bool value,string label){if(value)checks.Add(label);else failures.Add(label);}
  ReplayFrame Frame(int player,long time)=>GeneralPovWeapon.ForPresentation(new(time,match.PovCamera(player,time,103)??throw new InvalidDataException("Sight fixture lacks recorded camera"),-1,-1,false,false,"reported sight regression",match.EquipmentAt(player,time)??"unknown",GeneralPovWeapon.Rule,"native_asset_reconstructed_phase",false,true,PovKind.CameraOnly,player,match.Players[player].CharacterGuid));
  (Model3DGroup Model,PovRigAnimation.PoseInfo Info) Sample(ReplayFrame f,bool off){Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF",off?"1":null);return rigs.Sample(f)??throw new InvalidDataException("Reported sight fixture lacks source geometry");}
  var priorRigid=Environment.GetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF");var priorSight=Environment.GetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF");var priorInspect=Environment.GetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF");
  try
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",null);Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",null);var frame=Frame(2,525378);var actual=Sample(frame,false);var control=Sample(frame,true);var binding=cosmetics.At(2,525378);var fov=GeneralPovWeapon.ViewmodelFov(frame);
   Check(binding?.ActorGuid==9970&&actual.Info.Agent=="Sequoia"&&actual.Info.CosmeticKey==CircleHipSightCompatibility.Key,"Exact525378ms fixture preserves recorded Iso P2 actor9970 Circle tuple");Check(GeneralPovWeapon.AdsSelector?.Invoke(frame)==0&&fov==70&&actual.Info.SightAccessoryParts==0&&actual.Info.InspectionPackage is null,"Reported frame is native hip projection, without a separate optic or inspection");
   Check(actual.Info.SightCompatibilityRigidTriangles==82&&control.Info.SightCompatibilityRigidTriangles==0&&Triangles(control.Model)-Triangles(actual.Model)==82,"Exact source-pinned upright post omits82triangles independently of prior284triangle compatibility");Check(Points(actual.Model).SequenceEqual(Points(control.Model))&&actual.Info.Muzzle==control.Info.Muzzle,"Rigid post compatibility preserves every skinned vertex, pose and native muzzle");
   var rays=new List<object>();foreach(var (x,y) in new[]{(1165,592),(1184,591)}){var a=Ray(actual.Model,fov,x,y);var b=Ray(control.Model,fov,x,y);Check(a.Length==0&&b.Any(h=>h.Part==actual.Info.ArmParts),"Reported raised-post ray clears only with rigid post compatibility at "+x+","+y);rays.Add(new{X=x,Y=y,Actual=a,PreviousBehavior=b});}
   var barrelPreservation=new List<object>();foreach(var probe in new[]{(X:1145,Y:675,Vertices:new[]{3688,3687,3686}),(X:1150,Y:675,Vertices:new[]{3687,3684,3686})})
   {
    // These source-pinned triangles are independently confirmed Barrel1.0 vertices
    // on the retained forward tube. The former1162,629 ray hit only the removed
    // Root plate, so it could not establish preservation of the adjacent barrel.
    var before=Ray(control.Model,fov,probe.X,probe.Y);var after=Ray(actual.Model,fov,probe.X,probe.Y);Check(before.Length>0&&before[0].Part==actual.Info.ArmParts&&before[0].Vertices.SequenceEqual(probe.Vertices),"Preservation control first hits its independently pinned Barrel triangle at "+probe.X+","+probe.Y);Check(before.Length>0&&before.Length==after.Length&&before.Zip(after).All(pair=>pair.First.Part==pair.Second.Part&&pair.First.Vertices.SequenceEqual(pair.Second.Vertices)&&Math.Abs(pair.First.Distance-pair.Second.Distance)<1e-10),"All retained lower-barrel ray intersections preserve exact source vertices and distance at "+probe.X+","+probe.Y);barrelPreservation.Add(new{probe.X,probe.Y,NativeSourceBone="Barrel",SourceWeight=1,Before=before,After=after});
   }
   var identity=Identity(actual.Model);Check(Identity(Sample(frame,false).Model)==identity,"Rigid post diagnostic toggle participates in pose caching and restores exact geometry");rows.Add(new{Kind="reported_frame",Player=2,Actor=9970,TimeMs=525378,ViewmodelFov=fov,PoseSha256=identity,ControlPoseSha256=Identity(control.Model),actual.Info.SightCompatibilityRigidTriangles,actual.Info.SightCompatibilityOmittedTriangles,Rays=rays,BarrelPreservation=barrelPreservation});
   foreach(var time in new[]{525000L,525500L}){var sample=Sample(Frame(2,time),false);Check(sample.Info.CosmeticKey==CircleHipSightCompatibility.Key&&sample.Info.SightCompatibilityRigidTriangles==82,"Nearby actual hip state uses the same bounded source topology at "+time);}
   foreach(var probe in new[]{(Name:"ads",Player:3,Time:274080L),(Name:"inspect",Player:3,Time:287107L),(Name:"other_skin",Player:8,Time:783590L)})
   {
    var f=Frame(probe.Player,probe.Time);var a=Sample(f,false);var b=Sample(f,true);Check(a.Info.SightCompatibilityRigidTriangles==0&&Identity(a.Model)==Identity(b.Model),"Rigid post compatibility preserves exact "+probe.Name+" geometry");if(probe.Name=="ads")Check(a.Info.SightAccessoryParts>0,"Recorded settled ADS retains its separate native Reflex optic");if(probe.Name=="inspect")Check(a.Info.InspectionPackage is not null,"Inspection control samples an actual recorded native inspection");rows.Add(new{Kind=probe.Name,probe.Player,TimeMs=probe.Time,PoseSha256=Identity(a.Model),a.Info.SightCompatibilityRigidTriangles,a.Info.SightAccessoryParts,a.Info.InspectionPackage});
   }
  }
  finally{Environment.SetEnvironmentVariable("MVM_CIRCLE_RIGID_SIGHT_COMPAT_OFF",priorRigid);Environment.SetEnvironmentVariable("MVM_NATIVE_SIGHT_COMPAT_OFF",priorSight);Environment.SetEnvironmentVariable("MVM_NATIVE_INSPECT_OFF",priorInspect);}
  File.WriteAllText(Path.Combine(output,"sight-verification.json"),JsonSerializer.Serialize(new{Passed=failures.Count==0,Checks=checks,Failures=failures,Rows=rows,SourceMeshSha256=CircleHipSightCompatibility.MeshSha256,ManifestSha256=PovRigAnimation.ManifestSha256,Scope="Inferred source-topology hip compatibility, not a recovered native hide/fold rule. CPU exact reported-frame rays and preservation controls. Native GPU cut-boundary/filmstrip acceptance is separate."},new JsonSerializerOptions{WriteIndented=true}));if(failures.Count>0)throw new InvalidDataException("Reported sight regression failed: "+string.Join("; ",failures));
 }
}
