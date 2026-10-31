using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Static render-geometry reconstruction only. This does not decode a native collision result.
internal sealed class ShotSurfaceQueries
{
 internal enum QueryStatus { Hit,NoHitWithinRange,RecordedEndpointBypass,IncompleteBudget }
 internal enum ContactEvidence { ReconstructedRenderGeometry }
 internal sealed record SurfaceMaterial(string? SourceName,string? SourcePackage=null,string? DeclaredPhysicalMaterial=null,string PhysicalBindingBasis="unavailable",string? NativePhysSurface=null);
 // Bounds must conservatively enclose the frozen native-centimetre positions. An adapter
 // reusing float GPU bounds supplies its measured position error plus epsilon as padding.
 internal sealed record SurfaceLeaf(MeshGeometry3D Geometry,Rect3D Bounds,SurfaceMaterial Material,int Node,int Mesh,int Primitive,double BoundsPaddingCm=0);
 internal sealed record ReconstructedSurfaceContact(Point3D PointCm,Vector3D Normal,Vector3D SourceFaceNormal,double DistanceCm,int Leaf,int Node,int Mesh,int Primitive,int Triangle,SurfaceMaterial Material)
 {
  internal ContactEvidence Evidence=>ContactEvidence.ReconstructedRenderGeometry;
  internal string? NativePhysSurface=>Material.NativePhysSurface;
  internal bool NativeCollisionOverrideVerified=>false;
 }
 internal sealed record SurfaceQueryResult(QueryStatus Status,ReconstructedSurfaceContact? Contact,int CandidateLeaves,int TestedTriangles);
 internal string SceneSha256 {get;}
 internal string GunfireSha256 {get;}
 const double MinimumDistanceCm=.01,HitToleranceCm=1e-8;
 readonly object gate=new();
 readonly Dictionary<int,ShotEvents.Shot> sourceShots=[];
 readonly Lazy<IndexedLeaf[]> leaves;
 readonly int triangleBudget,cacheCapacity;
 readonly Dictionary<CacheKey,SurfaceQueryResult> cache=[];
 readonly Queue<CacheKey> cacheOrder=[];
 int computedProjectiles;
 readonly record struct CacheKey(int EffectId,int Projectile,double MaximumDistanceCm);
 sealed record IndexedLeaf(int Index,SurfaceLeaf Source,Rect3D Bounds);
 readonly record struct Candidate(IndexedLeaf Leaf,double Near);
 internal int ComputedProjectiles=>Volatile.Read(ref computedProjectiles);
 internal int CachedProjectiles {get{lock(gate)return cache.Count;}}
 internal ShotSurfaceQueries(string sceneSha256,string gunfireSha256,IReadOnlyList<ShotEvents.Shot> sourceShots,Func<IReadOnlyList<SurfaceLeaf>> leaves,int triangleBudget=100000,int cacheCapacity=8192)
 {
  static string Hash(string value,string name){if(value is null||value.Length!=64||value.Any(c=>!Uri.IsHexDigit(c)))throw new ArgumentException("A pinned SHA-256 is required.",name);return value.ToLowerInvariant();}
  SceneSha256=Hash(sceneSha256,nameof(sceneSha256));GunfireSha256=Hash(gunfireSha256,nameof(gunfireSha256));
  ArgumentNullException.ThrowIfNull(sourceShots);ArgumentNullException.ThrowIfNull(leaves);
  if(triangleBudget<=0)throw new ArgumentOutOfRangeException(nameof(triangleBudget));if(cacheCapacity<=0)throw new ArgumentOutOfRangeException(nameof(cacheCapacity));
  this.triangleBudget=triangleBudget;this.cacheCapacity=cacheCapacity;
  foreach(var shot in sourceShots){if(shot is null||shot.EffectId<=0||!this.sourceShots.TryAdd(shot.EffectId,shot))throw new ArgumentException("Source shot identities must be positive and unique.",nameof(sourceShots));}
  this.leaves=new(()=>IndexLeaves(leaves()),LazyThreadSafetyMode.ExecutionAndPublication);
 }
 internal SurfaceQueryResult ForProjectile(ShotEvents.Shot shot,int projectile,double maximumDistanceCm=ShotEvents.InferredRangeCm)
 {
  ArgumentNullException.ThrowIfNull(shot);
  if(!double.IsFinite(maximumDistanceCm)||maximumDistanceCm<=0||maximumDistanceCm>1_000_000)throw new ArgumentOutOfRangeException(nameof(maximumDistanceCm));
  lock(gate)
  {
   if(!sourceShots.TryGetValue(shot.EffectId,out var source)||!ReferenceEquals(source,shot))throw new ArgumentException("Shot does not belong to this replay query scope.",nameof(shot));
   if((uint)projectile>=(uint)shot.BulletDirections.Count)throw new ArgumentOutOfRangeException(nameof(projectile));
   var key=new CacheKey(shot.EffectId,projectile,maximumDistanceCm);if(cache.TryGetValue(key,out var known))return known;
   var origin=shot.OriginCm;var direction=shot.BulletDirections[projectile];
   if(!Finite(origin)||!Finite(direction)||direction.LengthSquared<1e-16)throw new ArgumentException("A finite nonzero recorded projectile ray is required.",nameof(shot));
   SurfaceQueryResult result;
   // Never replace or shorten a recorded damage endpoint, including a wallbang.
   if(shot.Impacts.Count>0&&ShotEvents.GetPaths(shot,maximumDistanceCm)[projectile].RecordedEndpoint)result=new(QueryStatus.RecordedEndpointBypass,null,0,0);
   else{direction.Normalize();result=Query(origin,direction,maximumDistanceCm);}
   computedProjectiles++;
   // Budget exhaustion is an explicit stable diagnostic, not a cached miss or a
   // partially proved hit. Cache it too so a paused frame cannot repeat the work.
   if(cache.Count>=cacheCapacity)cache.Remove(cacheOrder.Dequeue());cache.Add(key,result);cacheOrder.Enqueue(key);return result;
  }
 }
 static bool Finite(Point3D p)=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z);
 static bool Finite(Vector3D v)=>double.IsFinite(v.X)&&double.IsFinite(v.Y)&&double.IsFinite(v.Z)&&double.IsFinite(v.LengthSquared);
 static IndexedLeaf[] IndexLeaves(IReadOnlyList<SurfaceLeaf> source)
 {
  ArgumentNullException.ThrowIfNull(source);var result=new List<IndexedLeaf>(source.Count);
  for(var index=0;index<source.Count;index++)
  {
   var leaf=source[index];if(leaf is null||leaf.Geometry is null||leaf.Material is null||!leaf.Geometry.IsFrozen)throw new InvalidDataException("Surface geometry and provenance must be immutable.");
   if(leaf.Geometry.TriangleIndices.Count%3!=0)throw new InvalidDataException("Surface geometry must contain indexed triangles.");
   if(leaf.Geometry.Positions.Count==0||leaf.Geometry.TriangleIndices.Count==0)continue;
   var b=leaf.Bounds;var pad=leaf.BoundsPaddingCm;
   if(b.IsEmpty||!double.IsFinite(pad)||pad<0||!Finite(new Point3D(b.X,b.Y,b.Z))||!Finite(new Vector3D(b.SizeX,b.SizeY,b.SizeZ)))throw new InvalidDataException("Surface bounds must be finite and conservative.");
   var padded=new Rect3D(b.X-pad,b.Y-pad,b.Z-pad,b.SizeX+pad*2,b.SizeY+pad*2,b.SizeZ+pad*2);
   if(!Finite(new Point3D(padded.X+padded.SizeX,padded.Y+padded.SizeY,padded.Z+padded.SizeZ)))throw new InvalidDataException("Padded surface bounds exceed finite coordinates.");
   result.Add(new(index,leaf,padded));
  }
  return result.ToArray();
 }
 SurfaceQueryResult Query(Point3D origin,Vector3D direction,double maximumDistanceCm)
 {
  var candidates=new List<Candidate>();foreach(var leaf in leaves.Value)if(BoundsIntersection(leaf.Bounds,origin,direction,maximumDistanceCm,out var near))candidates.Add(new(leaf,near));
  candidates.Sort((a,b)=>{var comparison=a.Near.CompareTo(b.Near);return comparison!=0?comparison:a.Leaf.Index.CompareTo(b.Leaf.Index);});
  ReconstructedSurfaceContact? best=null;var distance=maximumDistanceCm;var tested=0;
  foreach(var candidate in candidates)
  {
   if(candidate.Near>distance+HitToleranceCm)continue;
   var leaf=candidate.Leaf;var mesh=leaf.Source.Geometry;var positions=mesh.Positions;var indices=mesh.TriangleIndices;
   for(var at=0;at<indices.Count;at+=3)
   {
    if(tested>=triangleBudget)return new(QueryStatus.IncompleteBudget,null,candidates.Count,tested);
    tested++;var a=indices[at];var b=indices[at+1];var c=indices[at+2];
    if((uint)a>=(uint)positions.Count||(uint)b>=(uint)positions.Count||(uint)c>=(uint)positions.Count)throw new InvalidDataException("Surface triangle references an absent position.");
    var pa=positions[a];var pb=positions[b];var pc=positions[c];if(!Finite(pa)||!Finite(pb)||!Finite(pc))throw new InvalidDataException("Surface triangle positions must be finite.");
    if(!TriangleIntersection(origin,direction,pa,pb,pc,distance,out var t,out var face))continue;
    var triangle=at/3;
    if(best is not null&&Math.Abs(t-distance)<=HitToleranceCm&&(leaf.Index>best.Leaf||leaf.Index==best.Leaf&&triangle>=best.Triangle))continue;
    var normal=Vector3D.DotProduct(face,direction)>0?-face:face;distance=t;
    best=new(origin+direction*t,normal,face,t,leaf.Index,leaf.Source.Node,leaf.Source.Mesh,leaf.Source.Primitive,triangle,leaf.Source.Material);
   }
  }
  return new(best is null?QueryStatus.NoHitWithinRange:QueryStatus.Hit,best,candidates.Count,tested);
 }
 static bool BoundsIntersection(Rect3D bounds,Point3D origin,Vector3D direction,double maximum,out double near)
 {
  near=MinimumDistanceCm;var far=maximum;
  bool Axis(double minimum,double size,double start,double vector,ref double lower,ref double upper)
  {
   if(Math.Abs(vector)<1e-15)return start>=minimum&&start<=minimum+size;
   var a=(minimum-start)/vector;var b=(minimum+size-start)/vector;lower=Math.Max(lower,Math.Min(a,b));upper=Math.Min(upper,Math.Max(a,b));return lower<=upper+HitToleranceCm;
  }
  return Axis(bounds.X,bounds.SizeX,origin.X,direction.X,ref near,ref far)&&Axis(bounds.Y,bounds.SizeY,origin.Y,direction.Y,ref near,ref far)&&Axis(bounds.Z,bounds.SizeZ,origin.Z,direction.Z,ref near,ref far);
 }
 static bool TriangleIntersection(Point3D origin,Vector3D direction,Point3D a,Point3D b,Point3D c,double maximum,out double distance,out Vector3D face)
 {
  distance=0;var e1=b-a;var e2=c-a;face=Vector3D.CrossProduct(e1,e2);if(face.LengthSquared<1e-16)return false;
  var p=Vector3D.CrossProduct(direction,e2);var determinant=Vector3D.DotProduct(e1,p);
  if(Math.Abs(determinant)<1e-12*Math.Sqrt(e1.LengthSquared*e2.LengthSquared))return false;
  var inverse=1/determinant;var from=origin-a;var u=Vector3D.DotProduct(from,p)*inverse;if(u< -1e-10||u>1+1e-10)return false;
  var q=Vector3D.CrossProduct(from,e1);var v=Vector3D.DotProduct(direction,q)*inverse;if(v< -1e-10||u+v>1+1e-10)return false;
  distance=Vector3D.DotProduct(e2,q)*inverse;if(distance<MinimumDistanceCm||distance>maximum+HitToleranceCm)return false;face.Normalize();return true;
 }
}
