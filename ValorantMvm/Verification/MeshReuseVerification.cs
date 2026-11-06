using System.Windows.Media.Media3D;
namespace ValorantMvm;
static class MeshReuseVerification
{
 public static void Run(Action<bool,string> check)
 {
  var root=Path.Combine(AppContext.BaseDirectory,"scene-fixtures");
  MeshGeometry3D Mesh(string name)=>(MeshGeometry3D)((GeometryModel3D)GltfScene.Load(Path.Combine(root,name),100).Model.Children.Single()).Geometry;
  var smooth=Mesh("original-checker.glb");check(smooth.Positions.Count==4&&smooth.TriangleIndices.SequenceEqual(new[]{0,1,2,0,2,3}),"Provided identical normals reuse four checker vertices while preserving triangle order");
  check(smooth.TextureCoordinates.SequenceEqual(new[]{new System.Windows.Point(0,1),new System.Windows.Point(1,1),new System.Windows.Point(1,0),new System.Windows.Point(0,0)}),"Reused checker vertices preserve their source UVs");
  var flat=Mesh("synthetic-flat-reuse.glb");check(flat.Positions.Count==4&&flat.TriangleIndices.SequenceEqual(new[]{0,1,2,0,2,3}),"Coplanar generated face normals reuse four vertices without changing triangle order");
  var crease=Mesh("synthetic-crease-reuse.glb");check(crease.Positions.Count==6&&crease.TriangleIndices.SequenceEqual(new[]{0,1,2,3,4,5}),"Shared source indices on a crease retain distinct face normals and six hard-edge vertices");
  var mirror=Mesh("synthetic-mirror-reuse.glb");check(mirror.Positions.Count==4&&mirror.Positions[0].X==400&&mirror.Positions[1].Z==1200,"Mirrored nonuniform transforms retain original scale and reversed triangle order");
  var aligned=true;foreach(var mesh in new[]{smooth,flat,crease,mirror})for(var i=0;i<mesh.TriangleIndices.Count;i+=3){var a=mesh.TriangleIndices[i];var b=mesh.TriangleIndices[i+1];var c=mesh.TriangleIndices[i+2];var cross=Vector3D.CrossProduct(mesh.Positions[b]-mesh.Positions[a],mesh.Positions[c]-mesh.Positions[a]);if(Vector3D.DotProduct(cross,mesh.Normals[a])<=0)aligned=false;}
  check(aligned,"Reused geometry preserves front-face winding and normal alignment including reflected transforms");
  var saturated=GltfScene.Load(Path.Combine(root,"synthetic-cache-saturation.glb"),100);var large=(MeshGeometry3D)((GeometryModel3D)saturated.Model.Children.Single()).Geometry;
  check(saturated.PeakVertexReuseCache==65_536&&large.Positions.Count>65_536&&large.TriangleIndices.Count==429900,"Saturated reuse cache remains capped at 65536 while emitting every triangle beyond its budget");
  // The fixture's float32 positions/node translation yield areas 99.966..100.012.
  var correct=true;for(var i=0;i<large.TriangleIndices.Count;i+=3){var a=large.Positions[large.TriangleIndices[i]];var b=large.Positions[large.TriangleIndices[i+1]];var c=large.Positions[large.TriangleIndices[i+2]];var area=Vector3D.CrossProduct(b-a,c-a);if(Math.Abs(area.Length-100)>.1||a.Z!=1500||b.Z!=1500||c.Z!=1500){correct=false;break;}}check(correct,"Every triangle retains its original planar coordinates and area within float32 source tolerance after cache saturation");
 }
}
