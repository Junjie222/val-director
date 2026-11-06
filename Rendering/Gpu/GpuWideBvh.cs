namespace ValorantMvm;

// Four-wide compressed trace BVH (default; MVM_TRACE_WIDE_BVH=0 restores the binary tree). The binary SAH tree is collapsed so each node holds up to four children,
// stored as 8-bit boxes quantized against the node's own box with power-of-two scales: 64 bytes per node, a quarter of the binary
// tree's 64 bytes per pair, so the map's hierarchy fits the GPU's L2 cache and a ray takes about half as many dependent steps.
// Quantization is conservative (every decoded child box contains the exact one); leaves and triangle order are unchanged, so
// closest hits are those of the binary tree. Only the order in which stochastic translucent candidates draw random numbers differs.
sealed partial class GpuWorldRenderer
{
 internal const int WideEmpty=0x7fffffff;
 // Nodes: 16 uints per node. [0..2] origin float bits, [3] per-axis biased exponents (x | y<<8 | z<<16) of the 2^e quantum,
 // [4..6] child low x/y/z bytes, [7] child high x bytes, [8..9] child high y/z bytes, [12..15] child descriptors (WideEmpty = none).
 internal sealed record WideTraceBvh(uint[] Nodes,int Root,int Count,int Depth);
 internal static WideTraceBvh PackWideBvh(float[] source,int nodeBase=0,int wideBase=0)
 {
  if(source.Length==0||source.Length%8!=0||nodeBase<0||wideBase<0)throw new InvalidDataException("Trace BVH has an invalid node buffer or base.");
  var n=source.Length/8;static int Bits(float f)=>BitConverter.SingleToInt32Bits(f);var seen=new byte[n];var visited=0;
  void Visit(int i){if((uint)i>=(uint)n)throw new InvalidDataException("Trace BVH child index is outside its node buffer.");if(seen[i]!=0)throw new InvalidDataException("Trace BVH repeats a node or contains a cycle.");seen[i]=1;visited++;}
  bool Leaf(int i)=>Bits(source[i*8+7])!=0;
  int LeafDescriptor(int i){var first=Bits(source[i*8+3]);var count=Bits(source[i*8+7]);if(count is <1 or >16||first<0||first>=1<<27)throw new InvalidDataException("Trace BVH leaf does not fit its exact packed range.");return unchecked((int)(0x80000000u|((uint)(count-1)<<27)|(uint)first));}
  double Area(int i){double x=source[i*8+4]-source[i*8],y=source[i*8+5]-source[i*8+1],z=source[i*8+6]-source[i*8+2];return x*y+y*z+z*x;}
  Visit(0);if(Leaf(0))return new([],LeafDescriptor(0),0,0);
  var nodes=new List<uint>(n*4);int Alloc(){var w=nodes.Count/16;for(var k=0;k<16;k++)nodes.Add(0);return w;}
  var queue=new Queue<(int Binary,int Wide,int Depth)>();queue.Enqueue((0,Alloc(),1));var depth=0;var kids=new List<int>(4);
  var lo=new float[12];var hi=new float[12];
  while(queue.Count>0)
  {
   var (b,w,level)=queue.Dequeue();depth=Math.Max(depth,level);
   var left=Bits(source[b*8+3])-nodeBase;kids.Clear();Visit(left);Visit(left+1);kids.Add(left);kids.Add(left+1);
   // Open the largest inner child until four slots are used; children keep their spatial order.
   while(kids.Count<4)
   {
    var pick=-1;var best=-1d;for(var k=0;k<kids.Count;k++)if(!Leaf(kids[k])&&Area(kids[k])>best){best=Area(kids[k]);pick=k;}
    if(pick<0)break;var opened=Bits(source[kids[pick]*8+3])-nodeBase;Visit(opened);Visit(opened+1);kids.RemoveAt(pick);kids.Insert(pick,opened+1);kids.Insert(pick,opened);
   }
   for(var k=0;k<kids.Count;k++)for(var a=0;a<3;a++){lo[k*3+a]=source[kids[k]*8+a];hi[k*3+a]=source[kids[k]*8+4+a];if(!float.IsFinite(lo[k*3+a])||!float.IsFinite(hi[k*3+a])||lo[k*3+a]>hi[k*3+a])throw new InvalidDataException("Trace BVH child bounds are not finite and ordered.");}
   var at=w*16;var exponents=0u;
   for(var a=0;a<3;a++)
   {
    var origin=float.MaxValue;var top=float.MinValue;for(var k=0;k<kids.Count;k++){origin=Math.Min(origin,lo[k*3+a]);top=Math.Max(top,hi[k*3+a]);}
    var (e,qlo,qhi)=QuantizeAxis(origin,top,lo,hi,kids.Count,a);
    nodes[at+a]=(uint)Bits(origin);exponents|=(uint)(e+127)<<(8*a);
    for(var k=0;k<kids.Count;k++){nodes[at+4+a]|=(uint)qlo[k]<<(8*k);nodes[at+(a==0?7:7+a)]|=(uint)qhi[k]<<(8*k);}
   }
   nodes[at+3]=exponents;
   for(var k=0;k<4;k++)
   {
    if(k>=kids.Count){nodes[at+12+k]=WideEmpty;continue;}
    var child=kids[k];if(Leaf(child)){nodes[at+12+k]=unchecked((uint)LeafDescriptor(child));continue;}
    var wide=Alloc();queue.Enqueue((child,wide,level+1));nodes[at+12+k]=(uint)checked(wide+wideBase);
   }
  }
  if(visited!=n)throw new InvalidDataException("Trace BVH has unreachable nodes.");
  return new(nodes.ToArray(),wideBase,nodes.Count/16,depth);
 }
 static float WideQuantum(int e)=>BitConverter.Int32BitsToSingle((e+127)<<23);
 // Smallest power-of-two quantum whose 8-bit grid covers the node; every child box is widened by one quantum and then checked with
 // the shader's own float arithmetic, growing the quantum until the decoded box contains the exact one on both sides.
 static (int E,int[] Lo,int[] Hi) QuantizeAxis(float origin,float top,float[] lo,float[] hi,int count,int axis)
 {
  double extent=(double)top-origin;var e=extent>0?Math.Clamp((int)Math.Ceiling(Math.Log2(extent/253)),-126,127):-126;var qlo=new int[count];var qhi=new int[count];
  for(;;e++)
  {
   if(e>127)throw new InvalidDataException("Trace BVH node extent cannot be quantized.");var s=WideQuantum(e);var ok=true;
   for(var k=0;k<count&&ok;k++)
   {
    float l=lo[k*3+axis],h=hi[k*3+axis];
    var ql=Math.Clamp((int)Math.Floor((l-(double)origin)/s)-1,0,255);while(ql>0&&origin+ql*s>l)ql--;
    var qh=Math.Clamp((int)Math.Ceiling((h-(double)origin)/s)+1,0,255);while(qh<255&&origin+qh*s<h)qh++;
    if(origin+ql*s>l||origin+qh*s<h||ql>qh)ok=false;else{qlo[k]=ql;qhi[k]=qh;}
   }
   if(ok)return (e,qlo,qhi);
  }
 }
 // Decoded child box (float arithmetic as the verification and the shader read it).
 internal static (System.Numerics.Vector3 Lo,System.Numerics.Vector3 Hi) WideChildBox(uint[] nodes,int node,int child)
 {
  var at=node*16;float O(int a)=>BitConverter.Int32BitsToSingle((int)nodes[at+a]);float S(int a)=>WideQuantum((int)((nodes[at+3]>>(8*a))&255)-127);
  float L(int a)=>(nodes[at+4+a]>>(8*child))&255;float H(int a)=>(nodes[at+(a==0?7:7+a)]>>(8*child))&255;
  return (new(O(0)+L(0)*S(0),O(1)+L(1)*S(1),O(2)+L(2)*S(2)),new(O(0)+H(0)*S(0),O(1)+H(1)*S(1),O(2)+H(2)*S(2)));
 }
}
