using System.Numerics;
namespace ValorantMvm;

// Inferred presentation compatibility for the exact recorded Circle mesh, not a
// recovered native visibility rule. Native source topology/weights identify the
// rigid upright post; the neighbouring barrel sleeve and sloped support remain.
internal static class CircleHipSightCompatibility
{
 internal const string Key="3edcba769f808f6c4dd9";
 internal const string MeshSha256="c68ea450f4ae8e6eb7caf8bc87d24dd08ed75a3cd95f83b8e5e464d4cd91429b";
 internal const int TriangleCount=82;
 static readonly IReadOnlySet<int> triangles=new HashSet<int>(new[]{(31,36),(1166,1195),(3229,3230),(3236,3237),(5752,5761),(5773,5782),(5972,5993)}.SelectMany(r=>Enumerable.Range(r.Item1,r.Item2-r.Item1+1)));
 // Only the mesh this rule was made from has these triangles; another file under the same key (a skin prepared on this PC) has none.
 internal static IReadOnlySet<int>? Find(string meshSha256,Vector3[] positions,int[] indices,int[] joints,float[] weights,int[] rigJoints,string[] names)=>
  meshSha256==MeshSha256?Validate(meshSha256,positions,indices,joints,weights,rigJoints,names):null;
 internal static IReadOnlySet<int> Validate(string meshSha256,Vector3[] positions,int[] indices,int[] joints,float[] weights,int[] rigJoints,string[] names)
 {
  if(meshSha256!=MeshSha256||positions.Length!=8212||indices.Length!=9040*3||triangles.Count!=TriangleCount)throw new InvalidDataException("Circle upright-sight compatibility requires its exact source mesh/topology.");
  var vertices=triangles.SelectMany(t=>indices.Skip(t*3).Take(3)).Distinct().ToArray();if(vertices.Length!=100)throw new InvalidDataException("Circle upright-sight source vertex membership changed.");
  foreach(var vertex in vertices)
  {
   var p=positions[vertex];if(p.X<.668864f||p.X>.689059f||p.Y<.099639f||p.Y>.172348f||Math.Abs(p.Z)>.009294f)throw new InvalidDataException("Circle upright-sight source bounds changed.");
   var total=0f;for(var j=0;j<4;j++){var i=vertex*4+j;var w=weights[i];if(w<=0)continue;if(names[rigJoints[joints[i]]]!="Root")throw new InvalidDataException("Circle upright-sight source skin weights changed.");total+=w;}if(Math.Abs(total-1)>1e-6)throw new InvalidDataException("Circle upright-sight source weights are not rigid.");
  }
  return triangles;
 }
}
