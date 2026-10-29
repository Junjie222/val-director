using System.Windows;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Viewmodel/reconstruction frames carry positions only, so they were shaded with one flat normal per triangle (faceted arms).
// Each corner now gets the area-weighted normal of the faces that share its welded position and lie within 60 degrees of it,
// so skin is smooth and hard edges (gun body) stay sharp. Triangle order and vertex count are unchanged.
// MVM_VIEWMODEL_FLAT_NORMALS=1 restores flat normals.
static class SmoothNormals
{
 const double CreaseCos=.5;
 public static bool Enabled=>Environment.GetEnvironmentVariable("MVM_VIEWMODEL_FLAT_NORMALS")!="1";
 public static MeshGeometry3D Build(Point3D[] points,IReadOnlyList<int> indices,IReadOnlyList<Point> uv)
 {
  var faces=new List<(int A,int B,int C,Vector3D Area,Vector3D Unit)>();
  for(var i=0;i+2<indices.Count;i+=3)
  {
   var n=Vector3D.CrossProduct(points[indices[i+1]]-points[indices[i]],points[indices[i+2]]-points[indices[i]]);if(n.LengthSquared<1e-16)continue;var u=n;u.Normalize();faces.Add((indices[i],indices[i+1],indices[i+2],n,u));
  }
  var smooth=Enabled;var byPosition=new Dictionary<(long,long,long),List<int>>();
  (long,long,long) Key(Point3D p)=>((long)Math.Round(p.X*1000),(long)Math.Round(p.Y*1000),(long)Math.Round(p.Z*1000));
  if(smooth)for(var f=0;f<faces.Count;f++)foreach(var v in new[]{faces[f].A,faces[f].B,faces[f].C}){var k=Key(points[v]);if(!byPosition.TryGetValue(k,out var list))byPosition[k]=list=[];list.Add(f);}
  var mesh=new MeshGeometry3D();
  foreach(var face in faces)foreach(var v in new[]{face.A,face.B,face.C})
  {
   var normal=face.Unit;
   if(smooth){var sum=new Vector3D();foreach(var f in byPosition[Key(points[v])])if(Vector3D.DotProduct(faces[f].Unit,face.Unit)>=CreaseCos)sum+=faces[f].Area;if(sum.LengthSquared>1e-16){sum.Normalize();normal=sum;}}
   mesh.TriangleIndices.Add(mesh.Positions.Count);mesh.Positions.Add(points[v]);mesh.Normals.Add(normal);mesh.TextureCoordinates.Add(uv[v]);
  }
  return mesh;
 }
}
