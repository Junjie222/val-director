using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using SharpGLTF.Schema2;
using N=System.Numerics;
namespace ValorantMvm;

// Screen geometry in native centimetres, Z up, the screen facing local +X (a viewer in front looks along -X; their right is +Y).
// Screen UVs run u left to right and v top to bottom as seen from the front, so media uploaded top row first reads correctly.
sealed record ScreenModel(RecordedPlayers.Part[] Parts,int[] ScreenParts,double Aspect,Point3D Centre,Vector3D Normal,double WidthCm,double HeightCm,string[] PartNames)
{
 public bool IsScreen(int part)=>Array.IndexOf(ScreenParts,part)>=0;
}
static class ScreenModels
{
 static System.Windows.Media.Media3D.Material Paint(byte r,byte g,byte b){var m=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(r,g,b)));m.Freeze();return m;}
 // Shared frozen materials: the renderer's material cache keys on these instances.
 internal static readonly System.Windows.Media.Media3D.Material Body=Paint(78,73,66),Front=Paint(54,53,52),Button=Paint(150,150,150),Knob=Paint(34,34,34),Glass=Paint(14,17,16),Back=Paint(62,59,55),Stand=Paint(28,28,30);
 sealed class Builder(System.Windows.Media.Media3D.Material material,bool doubled=false)
 {
  readonly List<float> v=[];readonly List<int> ix=[];
  int Vertex(Point3D p,Vector3D n,double u,double w){n.Normalize();var i=v.Count/12;v.AddRange([(float)p.X,(float)p.Y,(float)p.Z,(float)n.X,(float)n.Y,(float)n.Z,(float)u,(float)w,0,0,0,-1]);return i;}
  // One triangle wound so its face normal agrees with `outward` (front faces are counter-clockwise about the outward normal).
  void Tri(int a,int b,int c,Vector3D outward){var p=P(a);var e=Vector3D.CrossProduct(P(b)-p,P(c)-p);if(Vector3D.DotProduct(e,outward)<0)(b,c)=(c,b);ix.AddRange([a,b,c]);}
  Point3D P(int i)=>new(v[i*12],v[i*12+1],v[i*12+2]);
  internal void Quad(Point3D a,Point3D b,Point3D c,Point3D d,Vector3D? normal=null)
  {
   var n=normal??Vector3D.CrossProduct(b-a,d-a);if(n.LengthSquared<1e-12)return;var i0=Vertex(a,n,0,0);var i1=Vertex(b,n,1,0);var i2=Vertex(c,n,1,1);var i3=Vertex(d,n,0,1);Tri(i0,i1,i2,n);Tri(i0,i2,i3,n);
  }
  // Axis-aligned box: six outward faces.
  internal void Box(Point3D lo,Point3D hi)
  {
   Point3D C(int x,int y,int z)=>new(x==0?lo.X:hi.X,y==0?lo.Y:hi.Y,z==0?lo.Z:hi.Z);
   Quad(C(1,0,0),C(1,1,0),C(1,1,1),C(1,0,1),new(1,0,0));Quad(C(0,0,0),C(0,1,0),C(0,1,1),C(0,0,1),new(-1,0,0));
   Quad(C(0,1,0),C(1,1,0),C(1,1,1),C(0,1,1),new(0,1,0));Quad(C(0,0,0),C(1,0,0),C(1,0,1),C(0,0,1),new(0,-1,0));
   Quad(C(0,0,1),C(1,0,1),C(1,1,1),C(0,1,1),new(0,0,1));Quad(C(0,0,0),C(1,0,0),C(1,1,0),C(0,1,0),new(0,0,-1));
  }
  // A knob: a 12-sided cylinder along +X from x0 to x1, with a front cap.
  internal void Knob(double x0,double x1,double y,double z,double r)
  {
   const int sides=12;for(var s=0;s<sides;s++)
   {
    double a0=s*2*Math.PI/sides,a1=(s+1)*2*Math.PI/sides;Point3D O(double x,double a)=>new(x,y+r*Math.Cos(a),z+r*Math.Sin(a));var mid=(a0+a1)/2;
    Quad(O(x0,a0),O(x1,a0),O(x1,a1),O(x0,a1),new(0,Math.Cos(mid),Math.Sin(mid)));
    var c=Vertex(new(x1,y,z),new(1,0,0),0,0);var p=Vertex(O(x1,a0),new(1,0,0),0,0);var q=Vertex(O(x1,a1),new(1,0,0),0,0);Tri(c,p,q,new(1,0,0));
   }
  }
  // The curved glass: a grid bulging toward +X by `bulge` at the centre, u left→right and v top→bottom from the front.
  internal void Glass(double x,double halfWidth,double bottom,double top,double bulge,int columns,int rows)
  {
   var first=v.Count/12;var hh=(top-bottom)/2;var zc=(bottom+top)/2;
   for(var r=0;r<=rows;r++)for(var c=0;c<=columns;c++)
   {
    double u=c/(double)columns,w=r/(double)rows,a=2*u-1,b=1-2*w;var y=a*halfWidth;var z=zc+b*hh;
    var px=x+bulge*(1-a*a)*(1-b*b);var dy=bulge*(-2*a/halfWidth)*(1-b*b);var dz=bulge*(1-a*a)*(-2*b/hh);Vertex(new(px,y,z),new(1,-dy,-dz),u,w);
   }
   for(var r=0;r<rows;r++)for(var c=0;c<columns;c++){var i=first+r*(columns+1)+c;Tri(i,i+1,i+columns+2,new(1,0,0));Tri(i,i+columns+2,i+columns+1,new(1,0,0));}
  }
  internal RecordedPlayers.Part Part()=>new([..v],[..ix],material,doubled,false,true);
 }
 static Point3D Pt(double x,double y,double z)=>new(x,y,z);
 // Boxy tube TV: tapered cabinet, a front bezel around a recessed 4:3 curved glass, a control strip with buttons and two knobs.
 static ScreenModel BuildCrt()
 {
  const double front=22,back=-26,hw=24,sb=11,st=47;// glass half width 24 cm, 48 x 36 cm (4:3)
  var body=new Builder(Body);var fr=new Builder(Front);var glass=new Builder(Glass);var buttons=new Builder(Button);var knobs=new Builder(Knob);var rear=new Builder(Back);
  Point3D F(double y,double z)=>Pt(front,y,z);Point3D B(double y,double z)=>Pt(back,y,z);
  // Cabinet: front 64 x 54 cm at x=22 tapering to 42 x 36 at the back.
  const double W=32,H=54,bw=21,bz0=7,bz1=43;
  // The four tapered sides, each with its outward normal (away from the cabinet's middle).
  Vector3D Out(Point3D a,Point3D b,Point3D c){var n=Vector3D.CrossProduct(b-a,c-a);var mid=new Point3D((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3,(a.Z+b.Z+c.Z)/3);if(Vector3D.DotProduct(n,mid-Pt(-2,0,27))<0)n=-n;n.Normalize();return n;}
  void Side(Point3D a,Point3D b,Point3D c,Point3D d)=>body.Quad(a,b,c,d,Out(a,b,c));
  Side(F(-W,H),F(W,H),B(bw,bz1),B(-bw,bz1));Side(F(-W,0),F(W,0),B(bw,bz0),B(-bw,bz0));Side(F(W,0),F(W,H),B(bw,bz1),B(bw,bz0));Side(F(-W,0),F(-W,H),B(-bw,bz1),B(-bw,bz0));
  rear.Quad(B(-bw,bz0),B(bw,bz0),B(bw,bz1),B(-bw,bz1),new(-1,0,0));rear.Box(Pt(back-6,-9,17),Pt(back,9,33));// the tube's neck housing
  // Bezel: the front face around the opening, then a short bevel down to the recessed glass.
  var n=new Vector3D(1,0,0);fr.Quad(F(-W,st),F(W,st),F(W,H),F(-W,H),n);fr.Quad(F(-W,0),F(W,0),F(W,sb),F(-W,sb),n);fr.Quad(F(hw,sb),F(W,sb),F(W,st),F(hw,st),n);fr.Quad(F(-W,sb),F(-hw,sb),F(-hw,st),F(-W,st),n);
  const double g=front-1.6;Point3D G(double y,double z)=>Pt(g,y,z);
  fr.Quad(F(-hw,st),F(hw,st),G(hw-.8,st-.8),G(-hw+.8,st-.8),new(.3,0,-1));fr.Quad(F(-hw,sb),F(hw,sb),G(hw-.8,sb+.8),G(-hw+.8,sb+.8),new(.3,0,1));
  fr.Quad(F(hw,sb),F(hw,st),G(hw-.8,st-.8),G(hw-.8,sb+.8),new(.3,-1,0));fr.Quad(F(-hw,sb),F(-hw,st),G(-hw+.8,st-.8),G(-hw+.8,sb+.8),new(.3,1,0));
  glass.Glass(g,hw-.8,sb+.8,st-.8,2.4,32,24);
  // Control strip below the glass (viewer's right is +Y): three buttons and a power button on the left, two knobs on the right.
  foreach(var y in new[]{-10.0,-14,-18})buttons.Box(Pt(front,y-1.3,4.2),Pt(front+.9,y+1.3,6.8));buttons.Box(Pt(front,-28.5,4),Pt(front+1.1,-24.5,7));
  knobs.Knob(front,front+1.8,18,5.5,1.9);knobs.Knob(front,front+1.8,25,5.5,1.9);
  var parts=new[]{body.Part(),rear.Part(),fr.Part(),glass.Part(),buttons.Part(),knobs.Part()};
  return new(parts,[3],4/3d,Pt(g+2.4,0,(sb+st)/2),new(1,0,0),(hw-.8)*2,st-sb-1.6,["Cabinet","Back","Bezel","Screen","Buttons","Knobs"]);
 }
 // A 16:9 flat panel on a stand (screen 118 x 66.4 cm, its bottom 30 cm above the floor).
 static ScreenModel BuildFlat()
 {
  const double hw=59,sb=31.8,st=98.2,front=2;var frame=new Builder(Front);var glass=new Builder(Glass);var stand=new Builder(Stand);
  frame.Box(Pt(-3,-61,29.8),Pt(front,61,100.2));glass.Glass(front+.05,hw,sb,st,0,2,2);
  stand.Box(Pt(-7,-4,2),Pt(-3,4,34));stand.Box(Pt(-14,-20,0),Pt(8,20,2));
  return new([frame.Part(),glass.Part(),stand.Part()],[1],16/9d,Pt(front+.05,0,(sb+st)/2),new(1,0,0),hw*2,st-sb,["Frame","Screen","Stand"]);
 }
 // A floating 16:9 panel, 160 x 90 cm, centred on its origin, with a thin dark slab behind it.
 static ScreenModel BuildPanel()
 {
  var glass=new Builder(Glass);var slab=new Builder(Back);glass.Glass(.05,80,-45,45,0,2,2);slab.Box(Pt(-1.5,-80.5,-45.5),Pt(0,80.5,45.5));
  return new([slab.Part(),glass.Part()],[1],16/9d,Pt(.05,0,0),new(1,0,0),160,90,["Back","Screen"]);
 }
 static readonly Lazy<ScreenModel> crt=new(BuildCrt),flat=new(BuildFlat),panel=new(BuildPanel);
 internal static ScreenModel BuiltIn(string model)=>model switch{ScreenSettings.Crt=>crt.Value,ScreenSettings.Flat=>flat.Value,ScreenSettings.Panel=>panel.Value,_=>throw new InvalidDataException("Unknown screen model.")};
 internal static bool PartId(string id)=>id.StartsWith("material:",StringComparison.Ordinal)&&id.Length is >9 and <=200&&!id.Any(char.IsControl)||id.StartsWith("part:",StringComparison.Ordinal)&&int.TryParse(id[5..],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var n)&&n<4096&&id=="part:"+n;

 // ---- The user's own .glb: static triangle meshes, base colour factor/texture; one material (or one part) is the screen.
 internal sealed record CustomModel(RecordedPlayers.Part[] Parts,string[] Materials,string[] PartNames);
 static readonly Dictionary<string,CustomModel> custom=[];static readonly Dictionary<(string,string),ScreenModel> customScreens=[];
 internal static CustomModel LoadGlb(string path,string sha256)
 {
  lock(custom)if(custom.TryGetValue(sha256,out var hit))return hit;
  var bytes=File.ReadAllBytes(path);if(bytes.Length is <20 or >256*1024*1024)throw new InvalidDataException("A screen model must be a .glb of at most 256 MiB.");
  if(CineProjectStore.Hash(bytes)!=sha256)throw new InvalidDataException("The screen model changed since it was added.");
  try{GltfScene.Preflight(bytes);}catch(System.Text.Json.JsonException e){throw new InvalidDataException("Invalid GLB JSON chunk.",e);}
  ModelRoot model;try{using var stream=new MemoryStream(bytes,false);model=ModelRoot.ReadGLB(stream,new ReadSettings{Validation=SharpGLTF.Validation.ValidationMode.TryFix});}
  catch(Exception e)when(e is not InvalidDataException and not OutOfMemoryException){throw new InvalidDataException("GLB rejected: "+e.Message,e);}
  var scene=model.DefaultScene??model.LogicalScenes.FirstOrDefault()??throw new InvalidDataException("GLB has no scene.");
  var parts=new List<RecordedPlayers.Part>();var names=new List<string>();var materials=new Dictionary<SharpGLTF.Schema2.Material,System.Windows.Media.Media3D.Material>();long triangles=0;
  System.Windows.Media.Media3D.Material Mat(SharpGLTF.Schema2.Material? source)
  {
   if(source is null)return Body;if(materials.TryGetValue(source,out var m))return m;var channel=source.FindChannel("BaseColor");var f=channel?.Color??N.Vector4.One;Brush brush=new SolidColorBrush(Color.FromScRgb(1,Math.Clamp(f.X,0,1),Math.Clamp(f.Y,0,1),Math.Clamp(f.Z,0,1)));
   if(channel?.Texture?.PrimaryImage?.Content is { } content&&(content.IsPng||content.IsJpg))
   {using var s=content.Open();var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=s;image.DecodePixelWidth=1024;image.EndInit();image.Freeze();brush=new ImageBrush(image){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new System.Windows.Rect(0,0,1,1)};}
   brush.Freeze();m=new DiffuseMaterial(brush);m.Freeze();materials[source]=m;return m;
  }
  var all=new List<(N.Vector3 P,N.Vector3 Nrm,N.Vector2 Uv)[]>();var allIx=new List<int[]>();var allMat=new List<SharpGLTF.Schema2.Material?>();
  void Visit(Node node,int depth)
  {
   if(depth>128)throw new InvalidDataException("Invalid or excessively deep scene hierarchy.");
   if(node.Mesh is { } mesh)
   {
    var world=node.WorldMatrix;N.Matrix4x4.Invert(world,out var inverse);var normalMatrix=N.Matrix4x4.Transpose(inverse);var reversed=world.GetDeterminant()<0;
    foreach(var prim in mesh.Primitives)
    {
     if(prim.DrawPrimitiveType!=PrimitiveType.TRIANGLES)continue;var ps=prim.GetVertexAccessor("POSITION")?.AsVector3Array();if(ps is null)continue;var ns=prim.GetVertexAccessor("NORMAL")?.AsVector3Array();var uv=prim.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
     var tris=prim.GetTriangleIndices().ToArray();triangles+=tris.Length;if(triangles>1_000_000)throw new InvalidDataException("A screen model is limited to one million triangles.");
     var verts=new (N.Vector3,N.Vector3,N.Vector2)[tris.Length*3];var ix=new int[tris.Length*3];
     for(var t=0;t<tris.Length;t++)
     {
      var (a,b,c)=tris[t];var order=reversed?new[]{a,c,b}:new[]{a,b,c};var p0=N.Vector3.Transform(ps[order[0]],world);var face=N.Vector3.Cross(N.Vector3.Transform(ps[order[1]],world)-p0,N.Vector3.Transform(ps[order[2]],world)-p0);
      for(var k=0;k<3;k++){var i=order[k];var p=N.Vector3.Transform(ps[i],world);var nn=ns is not null?N.Vector3.TransformNormal(ns[i],normalMatrix):face;nn=nn.LengthSquared()>0?N.Vector3.Normalize(nn):N.Vector3.UnitY;verts[t*3+k]=(p,nn,uv is not null?uv[i]:default);ix[t*3+k]=t*3+k;}
     }
     if(verts.Length>0){all.Add(verts);allIx.Add(ix);allMat.Add(prim.Material);names.Add((prim.Material?.Name is {Length:>0} mn?mn:"Material "+(prim.Material?.LogicalIndex??-1))+" · "+(mesh.Name is {Length:>0} me?me:"Mesh "+mesh.LogicalIndex)+" #"+prim.LogicalIndex);}
    }
   }
   foreach(var child in node.VisualChildren)Visit(child,depth+1);
  }
  foreach(var node in scene.VisualChildren)Visit(node,0);if(all.Count==0)throw new InvalidDataException("The model has no triangle meshes.");
  // glTF Y-up metres → native Z-up centimetres (the scene importer's mapping); the pivot is the bottom centre.
  static Point3D Native(N.Vector3 p)=>new(p.X*100,-p.Z*100,p.Y*100);
  var bounds=Rect3D.Empty;foreach(var list in all)foreach(var x in list){var q=Native(x.P);bounds.Union(q);}
  var offset=new Vector3D(-(bounds.X+bounds.SizeX/2),-(bounds.Y+bounds.SizeY/2),-bounds.Z);
  for(var i=0;i<all.Count;i++)
  {
   var src=all[i];var v=new float[src.Length*12];for(var k=0;k<src.Length;k++){var p=Native(src[k].P)+offset;var nn=src[k].Nrm;var j=k*12;v[j]=(float)p.X;v[j+1]=(float)p.Y;v[j+2]=(float)p.Z;v[j+3]=nn.X;v[j+4]=-nn.Z;v[j+5]=nn.Y;v[j+6]=src[k].Uv.X;v[j+7]=src[k].Uv.Y;v[j+11]=-1;}
   parts.Add(new(v,allIx[i],Mat(allMat[i]),allMat[i]?.DoubleSided==true,false,true));
  }
  var mats=allMat.Select(m=>m?.Name is {Length:>0} n?n:"Material "+(m?.LogicalIndex??-1)).Distinct(StringComparer.Ordinal).ToArray();
  var result=new CustomModel([..parts],mats,[..names]);lock(custom)custom[sha256]=result;return result;
 }
 internal static string MaterialOf(CustomModel m,int part)=>m.PartNames[part][..m.PartNames[part].LastIndexOf(" · ",StringComparison.Ordinal)];
 // The chosen screen part(s): their UVs are normalised to their bounds and turned so media reads left→right, top→bottom from the
 // front (or planar-projected when the part has no UVs); size, centre and facing come from the geometry.
 internal static ScreenModel Custom(CustomModel model,string sha256,string partId)
 {
  lock(customScreens)if(customScreens.TryGetValue((sha256,partId),out var hit))return hit;
  int[] screens=partId.StartsWith("part:",StringComparison.Ordinal)?[int.Parse(partId[5..],System.Globalization.CultureInfo.InvariantCulture)]:[..Enumerable.Range(0,model.Parts.Length).Where(i=>"material:"+MaterialOf(model,i)==partId)];
  if(screens.Length==0||screens.Any(i=>i<0||i>=model.Parts.Length))throw new InvalidDataException("The chosen screen part is not in this model.");
  var parts=model.Parts.ToArray();
  // Area-weighted facing, UV tangents and bounds over the screen triangles.
  Vector3D normal=default,tu=default,tv=default;double area=0;var centre=new Vector3D();double umin=double.MaxValue,umax=double.MinValue,vmin=double.MaxValue,vmax=double.MinValue;
  foreach(var s in screens)
  {
   var p=parts[s];var v=p.Vertices;for(var k=0;k<v.Length;k+=12){umin=Math.Min(umin,v[k+6]);umax=Math.Max(umax,v[k+6]);vmin=Math.Min(vmin,v[k+7]);vmax=Math.Max(vmax,v[k+7]);}
   for(var t=0;t+2<p.Indices.Length;t+=3)
   {
    Point3D P(int i)=>new(v[p.Indices[t+i]*12],v[p.Indices[t+i]*12+1],v[p.Indices[t+i]*12+2]);(double U,double W) T(int i)=>(v[p.Indices[t+i]*12+6],v[p.Indices[t+i]*12+7]);
    var e1=P(1)-P(0);var e2=P(2)-P(0);var c=Vector3D.CrossProduct(e1,e2);var a=c.Length/2;if(a<=0)continue;normal+=c/2;area+=a;centre+=((Vector3D)P(0)+(Vector3D)P(1)+(Vector3D)P(2))/3*a;
    var (u0,w0)=T(0);var (u1,w1)=T(1);var (u2,w2)=T(2);var du1=u1-u0;var dw1=w1-w0;var du2=u2-u0;var dw2=w2-w0;var det=du1*dw2-du2*dw1;if(Math.Abs(det)<1e-12)continue;
    tu+=(e1*dw2-e2*dw1)/det*a;tv+=(e2*du1-e1*du2)/det*a;
   }
  }
  if(area<=0)throw new InvalidDataException("The chosen screen part has no area.");normal.Normalize();centre/=area;tu/=area;tv/=area;
  var up=new Vector3D(0,0,1);if(Math.Abs(Vector3D.DotProduct(normal,up))>.95)up=new Vector3D(-1,0,0);up-=normal*Vector3D.DotProduct(up,normal);up.Normalize();var right=Vector3D.CrossProduct(up,normal);
  var hasUv=umax-umin>1e-6&&vmax-vmin>1e-6&&tu.LengthSquared>0&&tv.LengthSquared>0;
  bool flipU=hasUv&&Vector3D.DotProduct(tu,right)<0,flipV=hasUv&&Vector3D.DotProduct(tv,up)>0;bool swap=hasUv&&Math.Abs(Vector3D.DotProduct(tu,up))>Math.Abs(Vector3D.DotProduct(tu,right));
  double rmin=double.MaxValue,rmax=double.MinValue,zmin=double.MaxValue,zmax=double.MinValue;
  foreach(var s in screens){var v=parts[s].Vertices;for(var k=0;k<v.Length;k+=12){var q=new Vector3D(v[k],v[k+1],v[k+2])-centre;var x=Vector3D.DotProduct(q,right);var z=Vector3D.DotProduct(q,up);rmin=Math.Min(rmin,x);rmax=Math.Max(rmax,x);zmin=Math.Min(zmin,z);zmax=Math.Max(zmax,z);}}
  foreach(var s in screens)
  {
   var v=(float[])parts[s].Vertices.Clone();
   for(var k=0;k<v.Length;k+=12)
   {
    double u,w;
    if(hasUv){u=(v[k+6]-umin)/(umax-umin);w=(v[k+7]-vmin)/(vmax-vmin);if(swap){(u,w)=(w,u);var su=Vector3D.DotProduct(tv,right)<0;var sw=Vector3D.DotProduct(tu,up)>0;if(su)u=1-u;if(sw)w=1-w;}else{if(flipU)u=1-u;if(flipV)w=1-w;}}
    else{var q=new Vector3D(v[k],v[k+1],v[k+2])-centre;u=(Vector3D.DotProduct(q,right)-rmin)/Math.Max(1e-6,rmax-rmin);w=(zmax-Vector3D.DotProduct(q,up))/Math.Max(1e-6,zmax-zmin);}
    v[k+6]=(float)u;v[k+7]=(float)w;
   }
   parts[s]=parts[s] with{Vertices=v};
  }
  var width=Math.Max(1,hasUv?tu.Length*(umax-umin)*(swap?0:1)+tv.Length*(vmax-vmin)*(swap?1:0):rmax-rmin);var height=Math.Max(1,hasUv?tv.Length*(vmax-vmin)*(swap?0:1)+tu.Length*(umax-umin)*(swap?1:0):zmax-zmin);
  var result=new ScreenModel(parts,screens,Math.Clamp(width/height,.1,10),(Point3D)centre,normal,width,height,model.PartNames);
  lock(customScreens)customScreens[(sha256,partId)]=result;return result;
 }
 // The model for a screen object; a missing or changed own model falls back to the flat screen shape so the object stays visible.
 internal static (ScreenModel Model,string? Problem) For(ScreenSettings s)
 {
  if(s.Model!=ScreenSettings.Custom)return(BuiltIn(s.Model),null);
  var path=ScreenMedia.Resolve(s.ModelFile,s.ModelSha256);if(path is null)return(BuiltIn(ScreenSettings.Flat),"Own model missing: "+s.ModelFile);
  try{return(Custom(LoadGlb(path,s.ModelSha256!),s.ModelSha256!,s.ScreenPart!),null);}catch(InvalidDataException e){return(BuiltIn(ScreenSettings.Flat),e.Message);}
 }
}
