using System.Numerics;
using System.Text.Json;

namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 // Fill exact-size world buffers directly; no growing list plus ToArray duplicate.
 internal static void PackTraceLeaf(float[] source,int[] indices,int material,float[] vertices,uint[] triangles,ref int vertexOffset,ref int triangleOffset)
 {
  if(source.Length%12!=0||indices.Length%3!=0||vertexOffset%12!=0||triangleOffset%4!=0||material<0||vertexOffset<0||triangleOffset<0||source.Length>vertices.Length-vertexOffset||(long)indices.Length/3*4>triangles.Length-triangleOffset)throw new InvalidDataException("Trace leaf packing bounds changed.");
  var count=source.Length/12;var baseVertex=(uint)(vertexOffset/12);
  foreach(var index in indices)if((uint)index>=(uint)count)throw new InvalidDataException("Trace leaf index exceeds its vertex array.");
  for(var k=0;k<source.Length;k+=12){var at=vertexOffset+k;vertices[at]=source[k];vertices[at+1]=source[k+1];vertices[at+2]=source[k+2];vertices[at+3]=source[k+6];vertices[at+4]=source[k+3];vertices[at+5]=source[k+4];vertices[at+6]=source[k+5];vertices[at+7]=source[k+7];Array.Copy(source,k+8,vertices,at+8,4);}
  for(var k=0;k<indices.Length;k+=3){triangles[triangleOffset++]=baseVertex+(uint)indices[k];triangles[triangleOffset++]=baseVertex+(uint)indices[k+1];triangles[triangleOffset++]=baseVertex+(uint)indices[k+2];triangles[triangleOffset++]=(uint)material;}
  vertexOffset+=source.Length;
 }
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
  var leafRandom=new Random(41027);var sourceLeaves=Enumerable.Range(0,20).Select(i=>Enumerable.Range(0,(i+3)*12).Select(_=>BitConverter.Int32BitsToSingle(leafRandom.Next())).ToArray()).ToArray();
  var indexLeaves=sourceLeaves.Select(v=>new[]{0,1,v.Length/12-1}).ToArray();var packedVertices=new float[sourceLeaves.Sum(v=>v.Length)];var packedIndices=new uint[20*4];int vo=0,io=0;var oracleVertices=new List<float>();var oracleIndices=new List<uint>();
  for(var li=0;li<sourceLeaves.Length;li++){var v=sourceLeaves[li];var baseVertex=(uint)(oracleVertices.Count/12);for(var k=0;k<v.Length;k+=12)foreach(var offset in new[]{0,1,2,6,3,4,5,7,8,9,10,11})oracleVertices.Add(v[k+offset]);foreach(var i in indexLeaves[li])oracleIndices.Add(baseVertex+(uint)i);oracleIndices.Add((uint)li);GpuWorldRenderer.PackTraceLeaf(v,indexLeaves[li],li,packedVertices,packedIndices,ref vo,ref io);}
  Check("Direct world packing preserves all vertex float bits and ordered material/index records",System.Runtime.InteropServices.MemoryMarshal.AsBytes(packedVertices.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(oracleVertices.ToArray().AsSpan()))&&packedIndices.SequenceEqual(oracleIndices)&&vo==packedVertices.Length&&io==packedIndices.Length);
  var rejectedLeaf=false;try{int a=0,b=0;GpuWorldRenderer.PackTraceLeaf(new float[36],[0,1,3],0,new float[36],new uint[4],ref a,ref b);}catch(InvalidDataException){rejectedLeaf=true;}Check("Direct world packing rejects out-of-range leaf indices",rejectedLeaf);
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
  (int Hit,float T,float U,float V,List<int> Candidates,int Visited,int TriangleTests) Traverse(Vector3 o,Vector3 d,bool fast,float[] nodes,int root,int triangleBase=0,bool nearCull=false)
  {
   var inv=new Vector3(1/(Math.Abs(d.X)+1e-20f)*Math.Sign(d.X+1e-30f),1/(Math.Abs(d.Y)+1e-20f)*Math.Sign(d.Y+1e-30f),1/(Math.Abs(d.Z)+1e-20f)*Math.Sign(d.Z+1e-30f));var stack=new Stack<(int Descriptor,float Near)>();stack.Push((root,0));var best=1e30f;var index=-1;float u=0,v=0;var candidates=new List<int>();var visited=0;var triangleTests=0;
   void Leaf(int first,int count)
   {for(var i=first;i<first+count;i++){triangleTests++;var local=i-triangleBase;var p0=V(vertices,(int)ordered[local*4]*12);var result=Intersection(o,d,p0,V(vertices,(int)ordered[local*4+1]*12)-p0,V(vertices,(int)ordered[local*4+2]*12)-p0);if(result.Hit&&result.T<best){candidates.Add(local);index=local;best=result.T;u=result.U;v=result.V;}}}
   while(stack.Count>0)
   {
    var (descriptor,near)=stack.Pop();if(nearCull&&near>best)continue;visited++;if(fast&&descriptor<0){Leaf(descriptor&0x07ffffff,(int)(((uint)descriptor>>27)&15)+1);continue;}
    int left,right,li,ri;if(fast){left=descriptor*16;right=left+8;li=BitConverter.SingleToInt32Bits(nodes[left+3]);ri=BitConverter.SingleToInt32Bits(nodes[right+3]);}
    else{var at=descriptor*8;if(!Box(o,inv,nodes,at,best,out _))continue;var count=BitConverter.SingleToInt32Bits(nodes[at+7]);var first=BitConverter.SingleToInt32Bits(nodes[at+3]);if(count>0){Leaf(first,count);continue;}left=first*8;right=(first+1)*8;li=first;ri=first+1;}
    var hl=Box(o,inv,nodes,left,best,out var tl);var hr=Box(o,inv,nodes,right,best,out var tr);if(hl&&hr){if(tl<tr){stack.Push((ri,tr));stack.Push((li,tl));}else{stack.Push((li,tl));stack.Push((ri,tr));}}else if(hl)stack.Push((li,tl));else if(hr)stack.Push((ri,tr));
   }
   return(index,best,u,v,candidates,visited,triangleTests);
  }
  var bvhMatch=true;var nearCullMatch=true;long nodesBefore=0,nodesAfter=0,trianglesBefore=0,trianglesAfter=0;for(var i=0;i<1000;i++)
  {var o=new Vector3((float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000));var d=Vector3.Normalize(-o+new Vector3(400,600,900));var a=Traverse(o,d,false,built.Nodes,0);var b=Traverse(o,d,true,compact.Nodes,compact.Root);var culled=Traverse(o,d,true,compact.Nodes,compact.Root,nearCull:true);bvhMatch&=a.Hit==b.Hit&&Same(a.T,b.T)&&Same(a.U,b.U)&&Same(a.V,b.V)&&a.Candidates.SequenceEqual(b.Candidates);nearCullMatch&=b.Hit==culled.Hit&&Same(b.T,culled.T)&&Same(b.U,culled.U)&&Same(b.V,culled.V)&&b.Candidates.SequenceEqual(culled.Candidates);nodesBefore+=b.Visited;nodesAfter+=culled.Visited;trianglesBefore+=b.TriangleTests;trianglesAfter+=culled.TriangleTests;}
  Check("One thousand compact traversal rays retain exact nearest hits and candidate order",bvhMatch);
  Check("Pending-near culling retains exact nearest hits and stochastic-material candidate order",nearCullMatch);
  Check("Pending-near culling avoids nodes and triangle tests on the same deterministic rays",nodesAfter<nodesBefore&&trianglesAfter<trianglesBefore);
  (Vector3 Transmission,int TriangleTests) Shadow(Vector3 o,Vector3 d,bool nearFirst,bool glass,float tmax)
  {
   var inv=new Vector3(1/(Math.Abs(d.X)+1e-20f)*Math.Sign(d.X+1e-30f),1/(Math.Abs(d.Y)+1e-20f)*Math.Sign(d.Y+1e-30f),1/(Math.Abs(d.Z)+1e-20f)*Math.Sign(d.Z+1e-30f));var stack=new Stack<int>();stack.Push(compact.Root);var tint=Vector3.One;var tested=0;
   while(stack.Count>0)
   {
    var descriptor=stack.Pop();if(descriptor<0)
    {
     var first=descriptor&0x07ffffff;var count=(int)(((uint)descriptor>>27)&15)+1;
     for(var i=first;i<first+count;i++)
     {
      tested++;var p0=V(vertices,(int)ordered[i*4]*12);var hit=Intersection(o,d,p0,V(vertices,(int)ordered[i*4+1]*12)-p0,V(vertices,(int)ordered[i*4+2]*12)-p0);if(!hit.Hit||hit.T>=tmax)continue;
      var material=ordered[i*4+3];if(material%5==0&&hit.U+hit.V<.7f)continue;// deterministic cutout texel
      if(material%7==0){if(glass)tint*=new Vector3(.72f,.86f,.93f);continue;}// translucent glass
      if(material%11==0)continue;// short-lived particle
      return(Vector3.Zero,tested);
     }
     continue;
    }
    var left=descriptor*16;var right=left+8;var hl=Box(o,inv,compact.Nodes,left,tmax,out var tl);var hr=Box(o,inv,compact.Nodes,right,tmax,out var tr);var li=BitConverter.SingleToInt32Bits(compact.Nodes[left+3]);var ri=BitConverter.SingleToInt32Bits(compact.Nodes[right+3]);
    if(nearFirst&&!glass&&hl&&hr){if(tl<tr){stack.Push(ri);stack.Push(li);}else{stack.Push(li);stack.Push(ri);}}else{if(hl)stack.Push(li);if(hr)stack.Push(ri);}
   }
   return(tint,tested);
  }
  var shadowsMatch=true;var glassShadowsMatch=true;long shadowBefore=0,shadowAfter=0;
  for(var i=0;i<1000;i++)
  {
   var o=new Vector3((float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000));var d=Vector3.Normalize(-o+new Vector3(400,600,900));var tmax=i%2==0?1e30f:18000f;
   var a=Shadow(o,d,false,false,tmax);var b=Shadow(o,d,true,false,tmax);shadowsMatch&=a.Transmission==b.Transmission;shadowBefore+=a.TriangleTests;shadowAfter+=b.TriangleTests;
   var ag=Shadow(o,d,false,true,tmax);var bg=Shadow(o,d,true,true,tmax);glassShadowsMatch&=ag.Transmission==bg.Transmission&&ag.TriangleTests==bg.TriangleTests;
  }
  Check("Near-first binary shadows retain visibility with cutout, particle and ignored glass hits",shadowsMatch);
  Check("Tinted-glass shadows retain the original exact traversal and multiplication order",glassShadowsMatch);
  Check("Near-first binary shadows reduce tested triangles for finite and infinite shadow segments",shadowAfter<shadowBefore);
  var relocated=(float[])built.Nodes.Clone();for(var i=0;i<relocated.Length/8;i++){var count=BitConverter.SingleToInt32Bits(relocated[i*8+7]);relocated[i*8+3]=BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(relocated[i*8+3])+(count==0?12345:67890));}
  var relocatedCompact=GpuWorldRenderer.PackTraceBvh(relocated,12345,4321);var relocationMatch=relocatedCompact.Root==compact.Root+4321&&relocatedCompact.Nodes.Length==compact.Nodes.Length;
  for(var i=0;i<compact.Nodes.Length/8;i++){var a=BitConverter.SingleToInt32Bits(compact.Nodes[i*8+3]);var b=BitConverter.SingleToInt32Bits(relocatedCompact.Nodes[i*8+3]);relocationMatch&=a<0?((b&0x07ffffff)==(a&0x07ffffff)+67890&&((uint)b>>27)==((uint)a>>27)):b==a+4321;for(var axis=0;axis<3;axis++)relocationMatch&=Same(compact.Nodes[i*8+axis],relocatedCompact.Nodes[i*8+axis])&&Same(compact.Nodes[i*8+4+axis],relocatedCompact.Nodes[i*8+4+axis]);}
  Check("Dynamic compact nodes preserve global branch/triangle relocation and bounds",relocationMatch);
  // Four-wide compressed hierarchy: every decoded child box contains its exact content, and nearest hits equal brute force on
  // a dense field of tiny far-away triangles (quantization stress) and on the binary set above.
  (int Index,float T,float U,float V) Brute(Vector3 o,Vector3 d,float[] verts,uint[] tris)
  {var best=1e30f;var index=-1;float u=0,v=0;for(var i=0;i<tris.Length/4;i++){var p0=V(verts,(int)tris[i*4]*12);var r=Intersection(o,d,p0,V(verts,(int)tris[i*4+1]*12)-p0,V(verts,(int)tris[i*4+2]*12)-p0);if(r.Hit&&r.T<best){best=r.T;index=i;u=r.U;v=r.V;}}return(index,best,u,v);}
  (int Index,float T,float U,float V,int Visited) WideTraverse(Vector3 o,Vector3 d,GpuWorldRenderer.WideTraceBvh wide,float[] verts,uint[] tris)
  {
   var inv=new Vector3(1/(Math.Abs(d.X)+1e-20f)*Math.Sign(d.X+1e-30f),1/(Math.Abs(d.Y)+1e-20f)*Math.Sign(d.Y+1e-30f),1/(Math.Abs(d.Z)+1e-20f)*Math.Sign(d.Z+1e-30f));var best=1e30f;var index=-1;float u=0,v=0;var visited=0;
   var stack=new Stack<int>();var descriptor=wide.Root;var w=wide.Nodes;
   for(;;)
   {
    if(descriptor<0){var first=descriptor&0x07ffffff;var count=(int)(((uint)descriptor>>27)&15)+1;for(var i=first;i<first+count;i++){var p0=V(verts,(int)tris[i*4]*12);var r=Intersection(o,d,p0,V(verts,(int)tris[i*4+1]*12)-p0,V(verts,(int)tris[i*4+2]*12)-p0);if(r.Hit&&r.T<best){best=r.T;index=i;u=r.U;v=r.V;}}}
    else
    {
     visited++;var at=(descriptor-wide.Root)*16;var hits=new List<(float T,int C)>();
     for(var c=0;c<4;c++)
     {
      var child=(int)w[at+12+c];if(child==GpuWorldRenderer.WideEmpty)continue;float near=0,far=best;
      for(var a=0;a<3;a++)
      {
       var org=BitConverter.Int32BitsToSingle((int)w[at+a]);var sc=BitConverter.Int32BitsToSingle((int)(((w[at+3]>>(8*a))&255)<<23));var ia=a==0?inv.X:a==1?inv.Y:inv.Z;var oa=a==0?o.X:a==1?o.Y:o.Z;
       float A=sc*ia,B=(org-oa)*ia;float ql=(w[at+4+a]>>(8*c))&255,qh=(w[at+(a==0?7:7+a)]>>(8*c))&255;float l=ql*A+B,h=qh*A+B;near=Math.Max(near,Math.Min(l,h));far=Math.Min(far,Math.Max(l,h));
      }
      if(near<=far)hits.Add((near,child));
     }
     hits.Sort((x,y)=>x.T.CompareTo(y.T));for(var k=hits.Count-1;k>=1;k--)stack.Push(hits[k].C);if(hits.Count>0){descriptor=hits[0].C;continue;}
    }
    if(stack.Count==0)break;descriptor=stack.Pop();
   }
   return(index,best,u,v,visited);
  }
  bool WideConservative(GpuWorldRenderer.WideTraceBvh wide,float[] verts,uint[] tris)
  {
   var ok=true;
   (Vector3 Lo,Vector3 Hi) Exact(int descriptor)
   {
    var lo=new Vector3(float.MaxValue);var hi=new Vector3(float.MinValue);
    if(descriptor<0){var first=descriptor&0x07ffffff;var count=(int)(((uint)descriptor>>27)&15)+1;for(var i=first;i<first+count;i++)for(var k=0;k<3;k++){var p=V(verts,(int)tris[i*4+k]*12);lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);}return(lo,hi);}
    var node=descriptor-wide.Root;
    for(var c=0;c<4;c++)
    {
     var child=(int)wide.Nodes[node*16+12+c];if(child==GpuWorldRenderer.WideEmpty)continue;var e=Exact(child);var q=GpuWorldRenderer.WideChildBox(wide.Nodes,node,c);
     ok&=q.Lo.X<=e.Lo.X&&q.Lo.Y<=e.Lo.Y&&q.Lo.Z<=e.Lo.Z&&q.Hi.X>=e.Hi.X&&q.Hi.Y>=e.Hi.Y&&q.Hi.Z>=e.Hi.Z;lo=Vector3.Min(lo,e.Lo);hi=Vector3.Max(hi,e.Hi);
    }
    return(lo,hi);
   }
   Exact(wide.Root);return ok;
  }
  var wideSmall=GpuWorldRenderer.PackWideBvh(built.Nodes);
  Check("Wide BVH keeps every binary inner node within fewer, at most four-child nodes",wideSmall.Count>0&&wideSmall.Count<=compact.Branches&&wideSmall.Depth<compact.Depth&&3*wideSmall.Depth+1<=96);
  Check("Wide BVH child boxes conservatively contain their exact content",WideConservative(wideSmall,vertices,ordered));
  var wideSmallMatch=true;for(var i=0;i<1000;i++)
  {var o=new Vector3((float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000),(float)(random.NextDouble()*40000-20000));var d=Vector3.Normalize(-o+new Vector3(400,600,900));var a=Traverse(o,d,true,compact.Nodes,compact.Root);var b=WideTraverse(o,d,wideSmall,vertices,ordered);wideSmallMatch&=a.Hit==b.Index&&Same(a.T,b.T)&&Same(a.U,b.U)&&Same(a.V,b.V);}
  Check("One thousand wide traversal rays retain the binary tree's exact nearest hits",wideSmallMatch);
  // Stress: 6,000 triangles from 0.2 cm to 3 m spread over 400 m, rays from up to 1 km away.
  var stressRandom=new Random(20261104);const int StressCount=6000;var sv=new float[StressCount*3*12];var st=new uint[StressCount*4];
  for(var i=0;i<StressCount;i++)
  {
   var size=(float)Math.Pow(10,stressRandom.NextDouble()*3.2-.7);var centre=new Vector3((float)(stressRandom.NextDouble()*40000-20000),(float)(stressRandom.NextDouble()*40000-20000),(float)(stressRandom.NextDouble()*4000-2000));
   for(var k=0;k<3;k++){var p=centre+new Vector3((float)(stressRandom.NextDouble()-.5),(float)(stressRandom.NextDouble()-.5),(float)(stressRandom.NextDouble()-.5))*size;sv[(i*3+k)*12]=p.X;sv[(i*3+k)*12+1]=p.Y;sv[(i*3+k)*12+2]=p.Z;st[i*4+k]=(uint)(i*3+k);}
   st[i*4+3]=(uint)(i%17);
  }
  var stressBuilt=GpuWorldRenderer.BuildTraceBvhForVerification(sv,st);var stressOrdered=new uint[st.Length];for(var i=0;i<stressBuilt.Order.Length;i++)Array.Copy(st,stressBuilt.Order[i]*4,stressOrdered,i*4,4);
  var stressCompact=GpuWorldRenderer.PackTraceBvh(stressBuilt.Nodes);var stressWide=GpuWorldRenderer.PackWideBvh(stressBuilt.Nodes);
  Check("Stress wide BVH child boxes conservatively contain their exact content",WideConservative(stressWide,sv,stressOrdered));
  var stressMatch=true;var stressHits=0;long wideVisited=0;
  for(var i=0;i<1500;i++)
  {
   var target=stressRandom.Next(StressCount);var c=(V(sv,(int)stressOrdered[target*4]*12)+V(sv,(int)stressOrdered[target*4+1]*12)+V(sv,(int)stressOrdered[target*4+2]*12))/3;var reach=i%3==0?100000f:i%3==1?3000f:200f;
   var o=c+Vector3.Normalize(new Vector3((float)(stressRandom.NextDouble()-.5),(float)(stressRandom.NextDouble()-.5),(float)(stressRandom.NextDouble()-.5)))*reach;var d=Vector3.Normalize(c-o);
   var a=Brute(o,d,sv,stressOrdered);var b=WideTraverse(o,d,stressWide,sv,stressOrdered);stressMatch&=a.Index==b.Index&&Same(a.T,b.T)&&Same(a.U,b.U)&&Same(a.V,b.V);if(a.Index>=0)stressHits++;wideVisited+=b.Visited;
  }
  Check("1,500 stress rays (to 1 km) through the wide BVH equal brute-force nearest hits",stressMatch&&stressHits>1000);
  var relocatedWide=GpuWorldRenderer.PackWideBvh(relocated,12345,4321);var wideRelocation=relocatedWide.Root==4321&&relocatedWide.Count==wideSmall.Count;
  for(var i=0;i<wideSmall.Nodes.Length;i++){var a=wideSmall.Nodes[i];var b=relocatedWide.Nodes[i];if(i%16<12)wideRelocation&=a==b;else wideRelocation&=a==GpuWorldRenderer.WideEmpty?b==a:(int)a<0?((b&0x07ffffff)==(a&0x07ffffff)+67890&&(b>>27)==(a>>27)):b==a+4321;}
  Check("Dynamic wide nodes preserve global node/triangle relocation and quantized bounds",wideRelocation);
  void Reject(string name,float[] v,uint[] t,int offset=0){var rejected=false;try{GpuWorldRenderer.PackTraceIntersections(v,t,offset);}catch(InvalidDataException){rejected=true;}Check(name,rejected);}
  Reject("Invalid vertex stride rejected",new float[13],new uint[4]);Reject("Invalid triangle stride rejected",new float[12],new uint[3]);Reject("Out-of-range index rejected",new float[12],[0,1,0,0]);Reject("Invalid rebase rejected",new float[12],[0,0,0,0],1);Reject("Non-finite edge rejected",[float.NaN,0,0,0,0,0,0,0,0,0,0,0],[0,0,0,0]);
  AdaptiveSamplingVerification.Verify(Check);
  Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=true,Checks=results.Count,RayCount=rayCount,BvhRayCount=1000,ShadowRayCount=1000,Hits=hits,NearCull=new{NodesBefore=nodesBefore,NodesAfter=nodesAfter,TrianglesBefore=trianglesBefore,TrianglesAfter=trianglesAfter},NearShadows=new{TrianglesBefore=shadowBefore,TrianglesAfter=shadowAfter},Wide=new{SmallNodes=wideSmall.Count,SmallDepth=wideSmall.Depth,BinaryBranches=compact.Branches,BinaryDepth=compact.Depth,StressNodes=stressWide.Count,StressDepth=stressWide.Depth,StressBinaryBranches=stressCompact.Branches,StressBinaryDepth=stressCompact.Depth,StressHits=stressHits,StressVisitedNodes=wideVisited},Results=results,Scope="CPU exact geometry transformation and compact BVH traversal checks; native GPU timing and output parity must be measured separately."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
