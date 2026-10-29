using System.Numerics;
using System.Text.Json;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 internal static (float[] Nodes,int[] Order) BuildTraceBvhForVerification(float[] vertices,uint[] triangles)=>BuildBvh(vertices,triangles);
 internal sealed record PackedTraceBvh(float[] Nodes,int Root,int Branches,int Depth);
 // One 64-byte branch holds both children. Leaves are packed into stack entries,
 // removing a separate node fetch and a second AABB test when they are popped.
 internal static PackedTraceBvh PackTraceBvh(float[] source,int nodeBase=0,int branchBase=0)
 {
  if(source.Length==0||source.Length%8!=0||nodeBase<0||branchBase<0)throw new InvalidDataException("Trace BVH has an invalid node buffer or base.");
  var map=new int[source.Length/8];Array.Fill(map,-1);var branches=0;
  for(var i=0;i<map.Length;i++)if(BitConverter.SingleToInt32Bits(source[i*8+7])==0)map[i]=branches++;
  int Descriptor(int local)
  {
   if((uint)local>=(uint)map.Length)throw new InvalidDataException("Trace BVH child index is outside its node buffer.");
   var first=BitConverter.SingleToInt32Bits(source[local*8+3]);var count=BitConverter.SingleToInt32Bits(source[local*8+7]);
   if(count==0)return checked(map[local]+branchBase);
   if(count is <1 or >16||first<0||first>=1<<27)throw new InvalidDataException("Trace BVH leaf does not fit its exact packed range.");
   return unchecked((int)(0x80000000u|((uint)(count-1)<<27)|(uint)first));
  }
  var packed=new float[checked(branches*16)];
  for(var i=0;i<map.Length;i++)if(map[i]>=0)
  {
   var left=BitConverter.SingleToInt32Bits(source[i*8+3])-nodeBase;
   for(var side=0;side<2;side++)
   {
    var child=left+side;var descriptor=Descriptor(child);var at=map[i]*16+side*8;Array.Copy(source,child*8,packed,at,8);packed[at+3]=BitConverter.Int32BitsToSingle(descriptor);packed[at+7]=0;
   }
  }
  var depth=0;var seen=new byte[map.Length];var visited=0;var pending=new Stack<(int Node,int Depth)>();pending.Push((0,1));
  while(pending.Count>0)
  {
   var (node,level)=pending.Pop();if(seen[node]!=0)throw new InvalidDataException("Trace BVH repeats a node or contains a cycle.");seen[node]=1;visited++;depth=Math.Max(depth,level);
   if(BitConverter.SingleToInt32Bits(source[node*8+7])!=0)continue;var left=BitConverter.SingleToInt32Bits(source[node*8+3])-nodeBase;Descriptor(left);Descriptor(left+1);pending.Push((left,level+1));pending.Push((left+1,level+1));
  }
  if(visited!=map.Length||depth>=63)throw new InvalidDataException("Trace BVH has unreachable nodes or exceeds its shader stack.");
  return new(packed,Descriptor(0),branches,depth);
 }
 // p0, e1, e2 as three aligned vec4s; the padding is zero. Geometry and triangle order are unchanged.
 internal static float[] PackTraceIntersections(float[] vertices,uint[] triangles,int vertexBase=0)
 {
  ArgumentNullException.ThrowIfNull(vertices);ArgumentNullException.ThrowIfNull(triangles);
  if(vertices.Length%12!=0||triangles.Length%4!=0||vertexBase<0)throw new InvalidDataException("Trace intersection input has an invalid stride or base.");
  var packed=new float[checked(triangles.Length/4*12)];var vertexCount=vertices.Length/12;
  for(var triangle=0;triangle<triangles.Length/4;triangle++)
  {
   var a=(long)triangles[triangle*4]-vertexBase;var b=(long)triangles[triangle*4+1]-vertexBase;var c=(long)triangles[triangle*4+2]-vertexBase;
   if(a<0||b<0||c<0||a>=vertexCount||b>=vertexCount||c>=vertexCount)throw new InvalidDataException("Trace intersection index is outside its vertex buffer.");
   var at=triangle*12;
   for(var axis=0;axis<3;axis++)
   {
    var origin=vertices[(int)a*12+axis];var edge1=vertices[(int)b*12+axis]-origin;var edge2=vertices[(int)c*12+axis]-origin;
    if(!float.IsFinite(origin)||!float.IsFinite(edge1)||!float.IsFinite(edge2))throw new InvalidDataException("Trace intersection geometry is not finite.");
    packed[at+axis]=origin;packed[at+4+axis]=edge1;packed[at+8+axis]=edge2;
   }
  }
  return packed;
 }
}

static class TracePerformanceVerification
{
 public static void Run(string reportPath)
 {
  if(File.Exists(reportPath)||Directory.Exists(reportPath))throw new InvalidDataException("Trace performance verification requires a new report path.");
  var results=new List<object>();void Check(string name,bool passed){results.Add(new{Name=name,Passed=passed});if(!passed)throw new InvalidDataException("Trace performance check failed: "+name);}
  var random=new Random(20261018);var vertices=new float[64*12];
  for(var i=0;i<64;i++)for(var axis=0;axis<12;axis++)vertices[i*12+axis]=(float)(random.NextDouble()*20000-10000);
  var triangles=new uint[80*4];for(var i=0;i<80;i++){triangles[i*4]=(uint)random.Next(64);triangles[i*4+1]=(uint)random.Next(64);triangles[i*4+2]=(uint)random.Next(64);triangles[i*4+3]=(uint)random.Next(20);}
  var before=(float[])vertices.Clone();var beforeTriangles=(uint[])triangles.Clone();var packed=GpuWorldRenderer.PackTraceIntersections(vertices,triangles);
  Check("Inputs remain byte-identical",vertices.SequenceEqual(before)&&triangles.SequenceEqual(beforeTriangles));Check("Aligned triangle payload count",packed.Length==80*12);
  Vector3 V(float[] source,int at)=>new(source[at],source[at+1],source[at+2]);
  bool Same(float a,float b)=>BitConverter.SingleToInt32Bits(a)==BitConverter.SingleToInt32Bits(b);
  var componentsMatch=true;for(var i=0;i<80;i++)for(var axis=0;axis<3;axis++)
  {var origin=vertices[triangles[i*4]*12+axis];componentsMatch&=Same(packed[i*12+axis],origin)&&Same(packed[i*12+4+axis],vertices[triangles[i*4+1]*12+axis]-origin)&&Same(packed[i*12+8+axis],vertices[triangles[i*4+2]*12+axis]-origin);}
  Check("Every triangle origin and edge retains exact float bits",componentsMatch);Check("Alignment padding is zero",Enumerable.Range(0,80).All(i=>packed[i*12+3]==0&&packed[i*12+7]==0&&packed[i*12+11]==0));
  var shifted=(uint[])triangles.Clone();for(var i=0;i<80;i++)for(var axis=0;axis<3;axis++)shifted[i*4+axis]+=314159;
  Check("Dynamic world index rebasing retains geometry",GpuWorldRenderer.PackTraceIntersections(vertices,shifted,314159).SequenceEqual(packed));
  static (bool Hit,float T,float U,float V) Intersection(Vector3 o,Vector3 d,Vector3 p0,Vector3 e1,Vector3 e2)
  {var pv=Vector3.Cross(d,e2);var det=Vector3.Dot(e1,pv);if(Math.Abs(det)<1e-9f)return default;var id=1/det;var tv=o-p0;var u=Vector3.Dot(tv,pv)*id;if(u<0||u>1)return default;var qv=Vector3.Cross(tv,e1);var v=Vector3.Dot(d,qv)*id;if(v<0||u+v>1)return default;var t=Vector3.Dot(e2,qv)*id;return t<=.01f?default:(true,t,u,v);}
  var intersectionsMatch=true;var rayCount=0;var hits=0;
  for(var i=0;i<2000;i++)
  {
   var triangle=i%80;var origin=new Vector3((float)(random.NextDouble()*25000-12500),(float)(random.NextDouble()*25000-12500),(float)(random.NextDouble()*25000-12500));var target=V(vertices,(int)triangles[triangle*4]*12);var direction=Vector3.Normalize(target-origin+new Vector3(500,700,300));
   var p0=V(vertices,(int)triangles[triangle*4]*12);var e1=V(vertices,(int)triangles[triangle*4+1]*12)-p0;var e2=V(vertices,(int)triangles[triangle*4+2]*12)-p0;
   var a=Intersection(origin,direction,p0,e1,e2);var b=Intersection(origin,direction,V(packed,triangle*12),V(packed,triangle*12+4),V(packed,triangle*12+8));
   intersectionsMatch&=a.Hit==b.Hit&&Same(a.T,b.T)&&Same(a.U,b.U)&&Same(a.V,b.V);rayCount++;if(a.Hit)hits++;
  }
  Check("Two thousand deterministic ray intersections retain exact hits and barycentrics",intersectionsMatch&&hits>0);
  var built=GpuWorldRenderer.BuildTraceBvhForVerification(vertices,triangles);var ordered=new uint[triangles.Length];for(var i=0;i<built.Order.Length;i++)Array.Copy(triangles,built.Order[i]*4,ordered,i*4,4);
  var compact=GpuWorldRenderer.PackTraceBvh(built.Nodes);Check("Compact BVH stores one paired branch per original internal node",compact.Nodes.Length==(built.Nodes.Length/8-1)/2*16&&compact.Branches>0);Check("Compact BVH reports bounded nonzero depth",compact.Depth>1&&compact.Depth<63);
  bool Box(Vector3 o,Vector3 inv,float[] data,int at,float maximum,out float near)
  {var low=(V(data,at)-o)*inv;var high=(V(data,at+4)-o)*inv;var mn=Vector3.Min(low,high);var mx=Vector3.Max(low,high);near=Math.Max(Math.Max(mn.X,mn.Y),Math.Max(mn.Z,0));return near<=Math.Min(Math.Min(mx.X,mx.Y),Math.Min(mx.Z,maximum));}
  (int Hit,float T,float U,float V,List<int> Candidates) Traverse(Vector3 o,Vector3 d,bool fast,float[] nodes,int root,int triangleBase=0)
  {
   var inv=new Vector3(1/(Math.Abs(d.X)+1e-20f)*Math.Sign(d.X+1e-30f),1/(Math.Abs(d.Y)+1e-20f)*Math.Sign(d.Y+1e-30f),1/(Math.Abs(d.Z)+1e-20f)*Math.Sign(d.Z+1e-30f));var stack=new Stack<int>();stack.Push(root);var best=1e30f;var index=-1;float u=0,v=0;var candidates=new List<int>();
   void Leaf(int first,int count)
   {for(var i=first;i<first+count;i++){var local=i-triangleBase;var p0=V(vertices,(int)ordered[local*4]*12);var result=Intersection(o,d,p0,V(vertices,(int)ordered[local*4+1]*12)-p0,V(vertices,(int)ordered[local*4+2]*12)-p0);if(result.Hit&&result.T<best){candidates.Add(local);index=local;best=result.T;u=result.U;v=result.V;}}}
   while(stack.Count>0)
   {
    var descriptor=stack.Pop();if(fast&&descriptor<0){Leaf(descriptor&0x07ffffff,(int)(((uint)descriptor>>27)&15)+1);continue;}
    int left,right,li,ri;if(fast){left=descriptor*16;right=left+8;li=BitConverter.SingleToInt32Bits(nodes[left+3]);ri=BitConverter.SingleToInt32Bits(nodes[right+3]);}
    else{var at=descriptor*8;if(!Box(o,inv,nodes,at,best,out _))continue;var count=BitConverter.SingleToInt32Bits(nodes[at+7]);var first=BitConverter.SingleToInt32Bits(nodes[at+3]);if(count>0){Leaf(first,count);continue;}left=first*8;right=(first+1)*8;li=first;ri=first+1;}
    var hl=Box(o,inv,nodes,left,best,out var tl);var hr=Box(o,inv,nodes,right,best,out var tr);if(hl&&hr){if(tl<tr){stack.Push(ri);stack.Push(li);}else{stack.Push(li);stack.Push(ri);}}else if(hl)stack.Push(li);else if(hr)stack.Push(ri);
   }
   return(index,best,u,v,candidates);
  }
  var bvhMatch=true;for(var i=0;i<1000;i++)
  {var o=new Vector3((float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000));var d=Vector3.Normalize(-o+new Vector3(400,600,900));var a=Traverse(o,d,false,built.Nodes,0);var b=Traverse(o,d,true,compact.Nodes,compact.Root);bvhMatch&=a.Hit==b.Hit&&Same(a.T,b.T)&&Same(a.U,b.U)&&Same(a.V,b.V)&&a.Candidates.SequenceEqual(b.Candidates);}
  Check("One thousand compact traversal rays retain exact nearest hits and candidate order",bvhMatch);
  var relocated=(float[])built.Nodes.Clone();for(var i=0;i<relocated.Length/8;i++){var count=BitConverter.SingleToInt32Bits(relocated[i*8+7]);relocated[i*8+3]=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(relocated[i*8+3])+(count==0?12345:67890));}
  var relocatedCompact=GpuWorldRenderer.PackTraceBvh(relocated,12345,4321);var relocationMatch=relocatedCompact.Root==compact.Root+4321&&relocatedCompact.Nodes.Length==compact.Nodes.Length;
  for(var i=0;i<compact.Nodes.Length/8;i++){var a=BitConverter.SingleToInt32Bits(compact.Nodes[i*8+3]);var b=BitConverter.SingleToInt32Bits(relocatedCompact.Nodes[i*8+3]);relocationMatch&=a<0?((b&0x07ffffff)==(a&0x07ffffff)+67890&&((uint)b>>27)==((uint)a>>27)):b==a+4321;for(var axis=0;axis<3;axis++)relocationMatch&=Same(compact.Nodes[i*8+axis],relocatedCompact.Nodes[i*8+axis])&&Same(compact.Nodes[i*8+4+axis],relocatedCompact.Nodes[i*8+4+axis]);}
  Check("Dynamic compact nodes preserve global branch/triangle relocation and bounds",relocationMatch);
  void Reject(string name,float[] v,uint[] t,int offset=0){var rejected=false;try{GpuWorldRenderer.PackTraceIntersections(v,t,offset);}catch(InvalidDataException){rejected=true;}Check(name,rejected);}
  Reject("Invalid vertex stride rejected",new float[13],new uint[4]);Reject("Invalid triangle stride rejected",new float[12],new uint[3]);Reject("Out-of-range index rejected",new float[12],[0,1,0,0]);Reject("Invalid rebase rejected",new float[12],[0,0,0,0],1);Reject("Non-finite edge rejected",[float.NaN,0,0,0,0,0,0,0,0,0,0,0],[0,0,0,0]);
  AdaptiveSamplingVerification.Verify(Check);
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=true,Checks=results.Count,RayCount=rayCount,BvhRayCount=1000,Hits=hits,Results=results,Scope="CPU exact geometry transformation and compact BVH traversal checks; native GPU timing and output parity must be measured separately."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
