using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU rays against the loaded map's render geometry, for presentation placement only. Render triangles are not native collision.
// Queries are bounded and every caller caches its answer per event, so no per-frame cost remains after the first look at an event.
internal sealed class WorldRays
{
 // Solid: a bullet stops at it (WallImpacts); Material: the map's own name of its material.
 sealed class Leaf(Rect3D bounds,MeshGeometry3D mesh,string? material=null,bool solid=true)
 {
  internal readonly Rect3D Bounds=bounds;internal readonly string? Material=material;internal readonly bool Solid=solid;readonly MeshGeometry3D source=mesh;Point3D[]? positions;int[]? indices;
  internal Point3D[] Positions=>positions??=source.Positions.ToArray();internal int[] Indices=>indices??=source.TriangleIndices.ToArray();
  // The box of every run of triangles, a little larger than they are: a ray that passes a large wall or floor piece skips most of it. The order in
  // which triangles are tried does not change, so neither does the answer.
  Rect3D[]? runs;internal Rect3D[] Runs=>runs??=RunBoxes(Positions,Indices);
 }
 const int RunIndices=96;// 32 triangles
 static Rect3D[] RunBoxes(Point3D[] positions,int[] indices)
 {
  var boxes=new Rect3D[(indices.Length+RunIndices-1)/RunIndices];
  for(var r=0;r<boxes.Length;r++)
  {
   double x0=double.MaxValue,y0=x0,z0=x0,x1=double.MinValue,y1=x1,z1=x1;
   for(var k=r*RunIndices;k<Math.Min(indices.Length,(r+1)*RunIndices);k++){var p=positions[indices[k]];x0=Math.Min(x0,p.X);y0=Math.Min(y0,p.Y);z0=Math.Min(z0,p.Z);x1=Math.Max(x1,p.X);y1=Math.Max(y1,p.Y);z1=Math.Max(z1,p.Z);}
   boxes[r]=new(x0-.01,y0-.01,z0-.01,x1-x0+.02,y1-y0+.02,z1-z0+.02);
  }
  return boxes;
 }
 // Boxes around neighbouring pieces, and around those again: a ray that passes a group passes all of its pieces, so a short ray looks at a few
 // instead of every piece of the map. The pieces it does meet are tried in their own order, so of two equal hits the same one wins as without.
 sealed class Group(Rect3D box,int[]? pieces,Group? low,Group? high){internal readonly Rect3D Box=box;internal readonly int[]? Pieces=pieces;internal readonly Group? Low=low,High=high;}
 const int GroupPieces=8;
 static Group Grouped(Leaf[] leaves,int[] part)
 {
  double x0=double.MaxValue,y0=x0,z0=x0,x1=double.MinValue,y1=x1,z1=x1;
  foreach(var n in part){var b=leaves[n].Bounds;x0=Math.Min(x0,b.X);y0=Math.Min(y0,b.Y);z0=Math.Min(z0,b.Z);x1=Math.Max(x1,b.X+b.SizeX);y1=Math.Max(y1,b.Y+b.SizeY);z1=Math.Max(z1,b.Z+b.SizeZ);}
  var box=new Rect3D(x0-.01,y0-.01,z0-.01,x1-x0+.02,y1-y0+.02,z1-z0+.02);if(part.Length<=GroupPieces)return new(box,part,null,null);
  var axis=x1-x0>=y1-y0&&x1-x0>=z1-z0?0:y1-y0>=z1-z0?1:2;
  var sorted=part.OrderBy(n=>{var b=leaves[n].Bounds;return axis==0?b.X+b.SizeX/2:axis==1?b.Y+b.SizeY/2:b.Z+b.SizeZ/2;}).ToArray();var half=sorted.Length/2;
  return new(box,null,Grouped(leaves,sorted[..half]),Grouped(leaves,sorted[half..]));
 }
 readonly Group? groups;readonly List<int> met=[];
 // Under the gate: the pieces whose groups the ray meets, in their own order.
 List<int> Met(Point3D origin,Vector3D direction,double range)
 {
  met.Clear();if(groups is not null)Meet(groups);met.Sort();return met;
  void Meet(Group g){if(!Box(g.Box,origin,direction,range))return;if(g.Pieces is { } pieces){met.AddRange(pieces);return;}Meet(g.Low!);Meet(g.High!);}
 }
 readonly Leaf[] leaves;readonly object gate=new();
 internal string Identity {get;}
 static WorldRays? current;
 internal static WorldRays? Current=>Volatile.Read(ref current);
 internal static void Bind(GltfScene scene)
 {
  bool Solid(GeometryModel3D m,string? name)=>!scene.FarVistaModels.Contains(m)&&(m.Material is not { } material||!scene.GpuBlendMaterials.Contains(material)&&!(scene.GpuSourceAlpha.TryGetValue(material,out var alpha)&&alpha.Translucent)&&WallImpacts.Stops(name,scene.GpuMaskCutoff.ContainsKey(material)||scene.GpuSourceAlpha.ContainsKey(material)));
  Volatile.Write(ref current,Of(scene.SourceSha256,scene.Model.Children.OfType<GeometryModel3D>().Where(m=>m.Geometry is MeshGeometry3D).Select(m=>{var name=m.Material is { } material&&scene.GpuSourceMaterialNames.TryGetValue(material,out var known)?known:null;return((MeshGeometry3D)m.Geometry,name,Solid(m,name));})));
 }
 internal static WorldRays Of(string identity,IEnumerable<(MeshGeometry3D Mesh,string? Material,bool Solid)> walls)=>new(identity,walls.Where(w=>w.Mesh.Positions.Count>0&&w.Mesh.TriangleIndices.Count>=3).Select(w=>new Leaf(w.Mesh.Bounds,w.Mesh,w.Material,w.Solid)).ToArray());
 internal static void BindForChecks(WorldRays? rays)=>Volatile.Write(ref current,rays);
 internal static void Clear()=>Volatile.Write(ref current,null);
 internal WorldRays(string identity,IEnumerable<MeshGeometry3D> meshes){Identity=identity;leaves=meshes.Where(m=>m.Positions.Count>0&&m.TriangleIndices.Count>=3).Select(m=>new Leaf(m.Bounds,m)).ToArray();groups=GroupsOf(leaves);}
 WorldRays(string identity,Leaf[] subset){Identity=identity;leaves=subset;groups=GroupsOf(leaves);}
 static Group? GroupsOf(Leaf[] leaves)=>leaves.Length==0?null:Grouped(leaves,Enumerable.Range(0,leaves.Length).ToArray());
 // The leaves whose bounds touch a box around centre: a small private view for many local queries (moment-effect crawl).
 internal WorldRays Region(Point3D centre,double radius)
 {
  var box=new Rect3D(centre.X-radius,centre.Y-radius,centre.Z-radius,radius*2,radius*2,radius*2);Leaf[] subset;
  lock(gate){subset=leaves.Where(l=>l.Bounds.IntersectsWith(box)).ToArray();foreach(var l in subset)_=l.Runs;}
  return new(Identity,subset);
 }
 // First surface along a unit direction with its normal turned to face the ray, or null.
 internal (double Distance,Vector3D Normal)? Hit(Point3D origin,Vector3D direction,double range)
 {if(Nearest(origin,direction,range,false) is { } found)return (found.Distance,found.Normal);return null;}
 // The same for a bullet: what does not stop one is passed. With the name of the material.
 internal (double Distance,Vector3D Normal,string? Material)? Wall(Point3D origin,Vector3D direction,double range)=>Nearest(origin,direction,range,true);
 (double Distance,Vector3D Normal,string? Material)? Nearest(Point3D origin,Vector3D direction,double range,bool solid)
 {
  var best=range;Vector3D normal=default;Leaf? hit=null;
  lock(gate)foreach(var n in Met(origin,direction,range))
  {
   var leaf=leaves[n];if(solid&&!leaf.Solid||!Box(leaf.Bounds,origin,direction,best))continue;var p=leaf.Positions;var i=leaf.Indices;
   var runs=leaf.Runs;for(var r=0;r<runs.Length;r++)
   {
    if(!Box(runs[r],origin,direction,best))continue;var end=Math.Min(i.Length,(r+1)*RunIndices);
    for(var k=r*RunIndices;k+2<end;k+=3)if(Triangle(origin,direction,p[i[k]],p[i[k+1]],p[i[k+2]],best,out var t)){best=t;hit=leaf;normal=Vector3D.CrossProduct(p[i[k+1]]-p[i[k]],p[i[k+2]]-p[i[k]]);}
   }
  }
  if(hit is null||normal.LengthSquared<1e-12)return null;normal.Normalize();if(Vector3D.DotProduct(normal,direction)>0)normal=-normal;return (best,normal,hit.Material);
 }
 // Distance to the first surface along a unit direction, or null when nothing is hit within range.
 internal double? First(Point3D origin,Vector3D direction,double range)
 {
  var best=range;var hit=false;
  lock(gate)foreach(var n in Met(origin,direction,range))
  {
   var leaf=leaves[n];if(!Box(leaf.Bounds,origin,direction,best))continue;var p=leaf.Positions;var i=leaf.Indices;
   var runs=leaf.Runs;for(var r=0;r<runs.Length;r++)
   {
    if(!Box(runs[r],origin,direction,best))continue;var end=Math.Min(i.Length,(r+1)*RunIndices);
    for(var k=r*RunIndices;k+2<end;k+=3)if(Triangle(origin,direction,p[i[k]],p[i[k+1]],p[i[k+2]],best,out var t)){best=t;hit=true;}
   }
  }
  return hit?best:null;
 }
 // A camera position with an unblocked line to the point, for review shots.
 internal Point3D ClearView(Point3D target,double radius)
 {
  var best=target+new Vector3D(radius,0,radius*.45);var bestScore=-1d;
  for(var i=0;i<24;i++)
  {
   var a=i*Math.PI/12;var d=new Vector3D(Math.Cos(a),Math.Sin(a),.45);d.Normalize();var free=First(target,d,radius*1.25)??radius*1.25;if(free>bestScore){bestScore=free;best=target+d*Math.Min(free-25,radius);}
  }
  return best;
 }
 static bool Box(Rect3D b,Point3D o,Vector3D d,double range)
 {
  var near=0d;var far=range;
  static bool Axis(double min,double size,double start,double vector,ref double lower,ref double upper)
  {
   if(Math.Abs(vector)<1e-12)return start>=min&&start<=min+size;
   var a=(min-start)/vector;var c=(min+size-start)/vector;lower=Math.Max(lower,Math.Min(a,c));upper=Math.Min(upper,Math.Max(a,c));return lower<=upper;
  }
  return Axis(b.X,b.SizeX,o.X,d.X,ref near,ref far)&&Axis(b.Y,b.SizeY,o.Y,d.Y,ref near,ref far)&&Axis(b.Z,b.SizeZ,o.Z,d.Z,ref near,ref far);
 }
 internal static bool Triangle(Point3D o,Vector3D d,Point3D a,Point3D b,Point3D c,double range,out double t)
 {
  t=0;var e1=b-a;var e2=c-a;var p=Vector3D.CrossProduct(d,e2);var det=Vector3D.DotProduct(e1,p);if(Math.Abs(det)<1e-9)return false;
  var inverse=1/det;var from=o-a;var u=Vector3D.DotProduct(from,p)*inverse;if(u<0||u>1)return false;var q=Vector3D.CrossProduct(from,e1);var v=Vector3D.DotProduct(d,q)*inverse;if(v<0||u+v>1)return false;
  t=Vector3D.DotProduct(e2,q)*inverse;return t>.01&&t<range;
 }
}

// Keeps a fallen body out of map objects. The replay records no corpse physics and native ragdoll/collision is unavailable, so this is
// INFERRED presentation: the recorded death point remains the anchor and the clip is unchanged; only the whole body slides away from a
// surface its final pose would enter, settles on the floor below a mid-air death, and lifts its torso over a low step.
// MVM_CORPSE_CONTACT_OFF=1 restores the unadjusted recorded anchor.
internal static class CorpseContact
{
 internal const double MarginCm=4,MaximumPushCm=170,MaximumDropCm=800,MaximumLiftCm=45,FloorClearanceCm=12,MaximumStandLiftCm=60,InsideMarginCm=40,SlideCm=60,SlideMarginCm=40,EdgeDropCm=35;
 internal static bool Enabled=>Environment.GetEnvironmentVariable("MVM_CORPSE_CONTACT_OFF")!="1";
 internal readonly record struct Bone(Vector3D Offset,bool Torso);
 // feet: the body's presentation root (floor point under the capsule). bones: final posed bones relative to feet, in native cm.
 // A point is boxed in (inside a crate or a closed prop) when surfaces stand within 1.5 m in nearly every horizontal direction. Returns the
 // nearest exit that lands in open space (40 cm past that side), or null. Face winding is not trusted: only distances are used.
 internal static (Vector3D Direction,double Distance)? Inside(WorldRays rays,Point3D at)
 {
  const int N=12;const double Reach=150;var dirs=Enumerable.Range(0,N).Select(i=>new Vector3D(Math.Cos(i*Math.PI*2/N),Math.Sin(i*Math.PI*2/N),0)).ToArray();
  int Enclosed(Point3D p)=>dirs.Count(d=>rays.First(p,d,Reach) is not null);
  var near=dirs.Select(d=>(d,rays.First(at,d,Reach))).Where(x=>x.Item2 is not null).Select(x=>(x.d,Dist:x.Item2!.Value)).ToArray();if(near.Length<N-2)return null;
  foreach(var (d,dist) in near.OrderBy(x=>x.Dist)){var move=dist+InsideMarginCm;if(move>MaximumPushCm)break;if(Enclosed(at+d*move)<N-4)return (d,move);}
  return null;
 }
 internal static Vector3D Solve(WorldRays rays,Point3D feet,IReadOnlyList<Bone> bones)
 {
  var offset=new Vector3D();var capsule=feet+new Vector3D(0,0,100);
  // A death clip that slides the torso far from the feet (a long fall forward) is pulled back along the slide when the path runs into
  // something, so the torso stops short of the crate or wall instead of ending inside it; at most back to where the player stood.
  var torso=bones.Where(b=>b.Torso).ToArray();
  if(torso.Length>0){var travel=new Vector3D(torso.Average(b=>b.Offset.X),torso.Average(b=>b.Offset.Y),0);var slide=travel.Length;
   if(slide>SlideCm){travel/=slide;foreach(var h in new[]{40d,80d})if(rays.First(feet+new Vector3D(0,0,h),travel,slide+SlideMarginCm) is { } hit){var back=Math.Min(slide,slide+SlideMarginCm-hit);if(back>.5){feet-=travel*back;capsule-=travel*back;offset-=travel*back;}break;}}}
  // A body whose recorded position ends up inside a closed prop leaves it through the nearest side first.
  foreach(var height in new[]{30d,100d})if(Inside(rays,feet+new Vector3D(0,0,height)) is { } way){offset+=way.Direction*way.Distance;feet+=way.Direction*way.Distance;capsule+=way.Direction*way.Distance;break;}
  var start=offset;offset=new Vector3D();
  // Settle onto the first surface under the capsule: drop to a floor below a mid-air death, or rise onto a visual top just above the
  // recorded feet (a tarp or crate lid modelled above where the player actually stood), so the body is not swallowed by it.
  if(rays.First(capsule,new(0,0,-1),MaximumDropCm+100) is { } down){if(down-100>FloorClearanceCm)offset.Z=-(down-100);else if(100-down>2&&100-down<=MaximumStandLiftCm)offset.Z=100-down;}
  for(var pass=0;pass<4;pass++)
  {
   var worst=0d;var push=new Vector3D();var at=feet+offset;
   foreach(var bone in bones)
   {
    var tip=at+bone.Offset;var height=Math.Max(tip.Z,at.Z+FloorClearanceCm);var axis=new Point3D(at.X,at.Y,height);var flat=new Vector3D(tip.X-at.X,tip.Y-at.Y,0);var length=flat.Length;if(length<8)continue;flat/=length;
    if(rays.First(axis,flat,length+MarginCm) is not { } free)continue;var depth=length+MarginCm-free;if(depth>worst){worst=depth;push=-flat;}
   }
   if(worst<=.5)break;
   // Never slide through what is behind the body: the opposite side bounds the move.
   var room=rays.First(new Point3D(at.X,at.Y,at.Z+60),push,worst+30) is { } behind?Math.Max(0,behind-30):worst;var step=Math.Min(worst,room);if(step<=.5)break;
   var moved=new Vector3D(offset.X+push.X*step,offset.Y+push.Y*step,0);if(moved.Length>MaximumPushCm)break;
   offset.X=moved.X;offset.Y=moved.Y;
   if(rays.First(new Point3D(feet.X+offset.X,feet.Y+offset.Y,capsule.Z+offset.Z),new(0,0,-1),MaximumDropCm+100) is { } floor&&floor-100>FloorClearanceCm)offset.Z-=floor-100;
  }
  // A body does not lie in the air past an edge: it goes back toward its feet, which stand on a floor, until all of its torso has one below.
  if(torso.Length>0&&rays.First(feet+offset+new Vector3D(0,0,100),new(0,0,-1),100+EdgeDropCm) is not null)
  {
   int Held(Vector3D by)=>torso.Count(b=>{var p=feet+offset+by;return rays.First(new(p.X+b.Offset.X,p.Y+b.Offset.Y,p.Z+MaximumLiftCm+40),new(0,0,-1),MaximumLiftCm+40+EdgeDropCm) is not null;});
   var reach=new Vector3D(torso.Average(b=>b.Offset.X),torso.Average(b=>b.Offset.Y),0);var length=reach.Length;var most=Held(default);var best=new Vector3D();
   if(length>1)for(var back=20d;most<torso.Length;back+=20){var by=reach*(-Math.Min(back,length)/length);var held=Held(by);if(held>most){most=held;best=by;}if(back>=length)break;}
   offset+=best;
  }
  var lift=0d;var placed=feet+offset;
  foreach(var bone in bones.Where(b=>b.Torso))
  {
   var tip=placed+bone.Offset;
   if(rays.First(new Point3D(tip.X,tip.Y,placed.Z+MaximumLiftCm+40),new(0,0,-1),MaximumLiftCm+60) is { } top)lift=Math.Max(lift,placed.Z+MaximumLiftCm+40-top-tip.Z+MarginCm);
  }
  if(lift>.5&&lift<=MaximumLiftCm)offset.Z+=lift;
  return start+offset;
 }
}
