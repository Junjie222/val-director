using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Spray paint and image sprays (Scene > Paint): AUTHORED marks painted onto the map in the viewport. A spray group is a scene object of
// kind "paint" holding world-space strokes (the surface points the brush passed over and the direction back to the brush); an image spray is a scene object of
// kind "decal" that projects a copied, hash-checked PNG ("paint-images/<sha256>.png") along its local X onto whatever lies within its
// depth. Both renderers evaluate the same projection at each shaded point (GpuSprayPaint.cs): a stroke covers surfaces within its radius
// of the brush path that face the brush (the camera it was sprayed from), so paint wraps into corners and over edges the spray could
// reach, but never through a wall to its far side. Paint
// replaces the surface's base colour before lighting, so the scene lights it. Saved inside SceneObject.Paint; projects without paint keep
// their bytes. MVM_SPRAY_PAINT_OFF=1 hides all paint (read every frame).
sealed record PaintStroke
{
 // sRGB brush colour 0..1; Size is the brush radius in cm.
 public double Red {get;init;}=1;public double Green {get;init;}=1;public double Blue {get;init;}=1;
 public double Size {get;init;}=15;public double Softness {get;init;}=.5;public double Opacity {get;init;}=1;
 // Keeps its colour over Look > White world (off = bleached like the map, a faint imprint).
 public bool WhiteWorld {get;init;}=true;
 // An eraser stroke removes paint of its own group laid before it.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public bool Erase {get;init;}
 // x, y, z (cm, 0.1 cm), nx, ny, nz (unit direction from the point back to the brush, 0.001) per point, in brush order.
 public double[] Points {get;init;}=[];
 [JsonIgnore] public int Count=>Points.Length/6;
 internal Point3D P(int i)=>new(Points[i*6],Points[i*6+1],Points[i*6+2]);internal Vector3D N(int i)=>new(Points[i*6+3],Points[i*6+4],Points[i*6+5]);
}
sealed record PaintSettings
{
 public const string Folder="paint-images";
 // Spray groups only.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public PaintStroke[]? Strokes {get;init;}
 // Image sprays only: the copied PNG and its original file name.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Image {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ImageSha256 {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? ImageName {get;init;}
 // Typed graffiti (image sprays placed by the Text tool, GraffitiText.cs): the picture is drawn from these, so the lettering can be
 // retyped. Colour is "#RRGGBB". Absent on ordinary image sprays, whose saved form is unchanged.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? Text {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? TextFont {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? TextColour {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int TextStyle {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] public int TextSeed {get;init;}
 public double Opacity {get;init;}=1;
 // Image sprays: keep colours over White world (spray strokes carry their own setting). DepthCm: how far in front of and behind its
 // plane the image reaches (times Scale X).
 public bool WhiteWorld {get;init;}=true;public double DepthCm {get;init;}=15;
 // Draw on: off by default. Strokes appear in the order they were painted (an image wipes in left to right) from DrawStartMs over
 // DrawSeconds; Reveal (keyable) scales the progress, so keys give any other timing.
 public bool DrawOn {get;init;}public long DrawStartMs {get;init;}public double DrawSeconds {get;init;}=2;public double Reveal {get;init;}=1;
 public void Validate(string kind)
 {
  static void R(double v,double min,double max,string name){if(!double.IsFinite(v)||v<min||v>max)throw new InvalidDataException($"Paint {name} must be {min:0.##}–{max:0.##}.");}
  R(Opacity,0,1,"opacity");R(DepthCm,1,500,"depth");R(DrawSeconds,0,600,"draw-on duration");R(Reveal,0,1,"reveal");
  if(DrawStartMs is < -86_400_000 or >86_400_000)throw new InvalidDataException("Draw on must start within one day of the replay.");
  if(kind=="paint")
  {
   if(Image is not null||ImageSha256 is not null||ImageName is not null)throw new InvalidDataException("A spray group has no image.");
   if(Text is not null||TextFont is not null||TextColour is not null||TextStyle!=0||TextSeed!=0)throw new InvalidDataException("A spray group has no typed text.");
   if(Strokes is null||Strokes.Length>SprayPaint.MaxStrokes||Strokes.Any(s=>s is null))throw new InvalidDataException($"A spray group holds up to {SprayPaint.MaxStrokes} strokes.");
   var total=0;
   foreach(var s in Strokes)
   {
    R(s.Red,0,1,"colour");R(s.Green,0,1,"colour");R(s.Blue,0,1,"colour");R(s.Size,.5,500,"size");R(s.Softness,0,1,"softness");R(s.Opacity,0,1,"stroke opacity");
    var p=s.Points;if(p is null||p.Length==0||p.Length%6!=0||p.Length/6>SprayPaint.MaxStrokePoints)throw new InvalidDataException($"A stroke has 1–{SprayPaint.MaxStrokePoints} points.");
    for(var i=0;i<p.Length;i+=6)
    {
     if(!p.AsSpan(i,6).ToArray().All(double.IsFinite)||Math.Abs(p[i])>1e6||Math.Abs(p[i+1])>1e6||Math.Abs(p[i+2])>1e6)throw new InvalidDataException("Stroke points must be finite native positions.");
     var l=Math.Sqrt(p[i+3]*p[i+3]+p[i+4]*p[i+4]+p[i+5]*p[i+5]);if(l is <.98 or >1.02)throw new InvalidDataException("Stroke normals must be unit vectors.");
    }
    total+=p.Length/6;
   }
   if(total>SprayPaint.MaxGroupPoints)throw new InvalidDataException($"A spray group holds up to {SprayPaint.MaxGroupPoints} points; start a new group.");
  }
  else if(kind=="decal")
  {
   if(Strokes is not null)throw new InvalidDataException("An image spray has no strokes.");
   if(!ScreenSettings.Sha(ImageSha256)||!ScreenSettings.RelativeFile(Image,Folder,ImageSha256,[".png"]))throw new InvalidDataException("An image spray needs a copied PNG in paint-images.");
   if(ImageName is not {Length:>0 and <=200}||ImageName.Any(char.IsControl))throw new InvalidDataException("An image spray needs its file name.");
   if(Text is null){if(TextFont is not null||TextColour is not null||TextStyle!=0||TextSeed!=0)throw new InvalidDataException("Text settings belong to typed graffiti.");}
   else if(GraffitiText.Problem(Text,TextFont,TextStyle,TextSeed,TextColour) is { } problem)throw new InvalidDataException(problem);
  }
  else throw new InvalidDataException("Paint settings belong to spray groups and image sprays.");
 }
}

static class SprayPaint
{
 public const int MaxStrokes=4000,MaxStrokePoints=4000,MaxGroupPoints=40000,MaxDecals=16,MaxGroups=64,Buckets=1<<14,ImageSide=512;
 // Shader constants mirrored by Cover: a surface whose normal is turned more than this from the brush direction gets nothing (the far
 // side of a wall); paint fades in up to FacingFull. Overspray droplets reach 1.5 radii.
 internal const float FacingCut=-.6f,FacingFull=-.2f,Reach=1.5f;
 internal static bool Disabled=>Environment.GetEnvironmentVariable("MVM_SPRAY_PAINT_OFF")=="1";
 // =1 restores the eraser that had a soft edge and droplets of its own (it left the rim of erased paint behind). Read every frame.
 internal static bool EraserSoft=>Environment.GetEnvironmentVariable("MVM_PAINT_ERASER_SOFT")=="1";
 internal static bool IsPaint(SceneObject o)=>o.Kind is "paint" or "decal";
 internal static double Reveal(PaintSettings s,double timeMs)=>!s.DrawOn?1:s.Reveal*(s.DrawSeconds<=0?(timeMs>=s.DrawStartMs?1:0):Math.Clamp((timeMs-s.DrawStartMs)/(s.DrawSeconds*1000),0,1));
 internal static string NextName(IEnumerable<SceneObject>? objects,string stem){var used=new HashSet<string>(objects?.Select(o=>o.Name)??[]);for(var i=1;;i++)if(!used.Contains($"{stem} {i}"))return $"{stem} {i}";}

 // ---- strokes: the brush path, sampled at a spacing of a third of the radius; a jump (off an edge onto a far surface, or a turn of
 // more than 120° in the surface) starts a new stroke so no segment bridges empty space.
 internal sealed class StrokeBuilder(PaintStroke brush)
 {
  readonly List<PaintStroke> done=[];readonly List<double> points=[];Point3D last;Vector3D lastN;
  public PaintStroke Brush=>brush;
  public IReadOnlyList<PaintStroke> Strokes=>points.Count==0?done:[..done,brush with{Points=[..points]}];
  public int Points=>done.Sum(s=>s.Count)+points.Count/6;
  public double Spacing=>Math.Max(.5,brush.Size/3);public double Jump=>brush.Size*4+60;
  public bool Add(Point3D p,Vector3D n)=>Add(p,n,n);
  // `surface` is the hit's normal (a flip ends the stroke); `toward` is the direction from the point back to the brush, which is saved.
  public bool Add(Point3D p,Vector3D surface,Vector3D n)
  {
   if(!double.IsFinite(p.X+p.Y+p.Z)||n.LengthSquared<1e-12||surface.LengthSquared<1e-12)return false;n.Normalize();surface.Normalize();
   if(points.Count>0)
   {
    var d=(p-last).Length;if(d<Spacing)return false;
    if(d>Jump||Vector3D.DotProduct(surface,lastN)<-.5||points.Count/6>=MaxStrokePoints){done.Add(brush with{Points=[..points]});points.Clear();}
   }
   points.AddRange([Math.Round(p.X,1),Math.Round(p.Y,1),Math.Round(p.Z,1),Math.Round(n.X,3),Math.Round(n.Y,3),Math.Round(n.Z,3)]);
   var k=points.Count-3;var l=Math.Sqrt(points[k]*points[k]+points[k+1]*points[k+1]+points[k+2]*points[k+2]);for(var i=0;i<3;i++)points[k+i]=Math.Round(points[k+i]/l,3);
   last=p;lastN=surface;return true;
  }
 }

 // ---- segments: one per pair of points (a dot for a single point), with the reveal span each covers in its group.
 internal readonly record struct Segment(Point3D A,Point3D B,Vector3D N,float R,float Soft,float Opacity,float Red,float Green,float Blue,int Group,bool Keep,bool Erase,float F0,float F1,int Stroke,float Seed);
 internal static List<Segment> Segments(IReadOnlyList<PaintStroke[]> groups)
 {
  var list=new List<Segment>();var serial=0;
  for(var g=0;g<groups.Count;g++)
  {
   var strokes=groups[g];double Length(PaintStroke s){var l=0d;for(var i=1;i<s.Count;i++)l+=(s.P(i)-s.P(i-1)).Length;return l;}
   var total=strokes.Where(s=>!s.Erase).Sum(s=>Math.Max(Length(s),s.Size));var at=0d;
   foreach(var s in strokes)
   {
    var len=Length(s);var span=Math.Max(len,s.Size);var seed=(float)(serial*7%101);var cum=0d;
    for(var i=0;i<Math.Max(1,s.Count-1);i++)
    {
     var a=s.P(i);var b=s.Count>1?s.P(i+1):a;var n=s.N(i)+(s.Count>1?s.N(i+1):s.N(i));if(n.LengthSquared<1e-9)n=s.N(i);n.Normalize();var step=(b-a).Length;
     float f0=-1,f1=-1;if(!s.Erase&&total>0){f0=(float)((at+(len>0?cum/len:0)*span)/total);f1=(float)((at+(len>0?(cum+step)/len:1)*span)/total);}
     list.Add(new(a,b,n,(float)s.Size,(float)s.Softness,(float)s.Opacity,(float)s.Red,(float)s.Green,(float)s.Blue,g,s.WhiteWorld,s.Erase,f0,f1,serial,seed));cum+=step;
    }
    if(!s.Erase)at+=span;serial++;
   }
  }
  return list;
 }
 internal static int Bucket(int x,int y,int z)=>(int)(unchecked((uint)x*73856093u^(uint)y*19349663u^(uint)z*83492791u)&(Buckets-1));
 // GPU layout: 5 RGBA32F texels per segment (A + radius, B + softness, normal + opacity, colour + flags, f0 f1 stroke seed); the index
 // holds Buckets (start, count) pairs then the segment lists of a spatial hash over Cell-sized cubes, each list in paint order.
 internal sealed record Geometry(float[] Segments,int[] Index,int Count,float Cell,IReadOnlyList<Segment> List);
 internal static Geometry Pack(IReadOnlyList<PaintStroke[]> groups)
 {
  var segs=Segments(groups);var data=new float[segs.Count*20];
  var maxR=segs.Count==0?1:segs.Max(s=>s.R);var cell=(float)Math.Clamp(maxR*Reach*2,8,512);var lists=new List<int>?[Buckets];
  for(var i=0;i<segs.Count;i++)
  {
   var s=segs[i];var o=i*20;
   data[o]=(float)s.A.X;data[o+1]=(float)s.A.Y;data[o+2]=(float)s.A.Z;data[o+3]=s.R;data[o+4]=(float)s.B.X;data[o+5]=(float)s.B.Y;data[o+6]=(float)s.B.Z;data[o+7]=s.Soft;
   data[o+8]=(float)s.N.X;data[o+9]=(float)s.N.Y;data[o+10]=(float)s.N.Z;data[o+11]=s.Opacity;data[o+12]=s.Red;data[o+13]=s.Green;data[o+14]=s.Blue;data[o+15]=s.Group*4+(s.Keep?1:0)+(s.Erase?2:0);
   data[o+16]=s.F0;data[o+17]=s.F1;data[o+18]=s.Stroke;data[o+19]=s.Seed;
   var reach=s.R*Reach+1;int C(double v)=>(int)Math.Floor(v/cell);
   int x0=C(Math.Min(s.A.X,s.B.X)-reach),x1=C(Math.Max(s.A.X,s.B.X)+reach),y0=C(Math.Min(s.A.Y,s.B.Y)-reach),y1=C(Math.Max(s.A.Y,s.B.Y)+reach),z0=C(Math.Min(s.A.Z,s.B.Z)-reach),z1=C(Math.Max(s.A.Z,s.B.Z)+reach);
   for(var x=x0;x<=x1;x++)for(var y=y0;y<=y1;y++)for(var z=z0;z<=z1;z++){var l=lists[Bucket(x,y,z)]??=[];if(l.Count==0||l[^1]!=i)l.Add(i);}
  }
  var index=new int[Buckets*2+lists.Sum(l=>l?.Count??0)];var at=0;
  for(var b=0;b<Buckets;b++){index[b*2]=at;var l=lists[b];index[b*2+1]=l?.Count??0;if(l is null)continue;foreach(var s in l)index[Buckets*2+at++]=s;}
  return new(data,index,segs.Count,cell,segs);
 }

 // ---- a frame's paint: the packed strokes of the visible spray groups (cached on their stroke arrays, so keys and draw-on only change
 // uniforms) and up to 16 image sprays.
 internal sealed record Frame(Geometry? Geometry,float[] Groups,int DecalCount,float[] DecalA,float[] DecalU,float[] DecalV,float[] DecalN,(string Image,string Sha)[] Layers,bool Bleached)
 {internal bool Any=>Geometry is {Count:>0}||DecalCount>0;}
 internal static readonly Frame Empty=new(null,new float[MaxGroups*4],0,[],[],[],[],[],false);
 static readonly object gate=new();static PaintStroke[][]? cachedKey;static Geometry? cached;
 internal static int Packs {get;private set;}
 internal static Frame Build(CompositionSettings c,long timeMs)
 {
  if(Disabled||c.Objects is not {Count:>0} objects)return Empty;var visible=objects.Where(o=>IsPaint(o)&&!o.Hidden&&o.Paint is not null).ToArray();if(visible.Length==0)return Empty;
  var groups=visible.Where(o=>o.Kind=="paint"&&o.Paint!.Strokes is {Length:>0}).Take(MaxGroups).ToArray();var key=groups.Select(o=>o.Paint!.Strokes!).ToArray();Geometry? geometry=null;
  if(key.Length>0)lock(gate){if(cachedKey is null||!cachedKey.SequenceEqual(key,ReferenceEqualityComparer.Instance)){cached=Pack(key);cachedKey=key;Packs++;}geometry=cached;}
  var g=new float[MaxGroups*4];for(var i=0;i<groups.Length;i++){var p=groups[i].Paint!;g[i*4]=(float)Reveal(p,timeMs);g[i*4+1]=(float)p.Opacity;}
  var decals=visible.Where(o=>o.Kind=="decal").Take(MaxDecals).ToArray();var layers=new List<(string,string)>();
  float[] a=new float[MaxDecals*4],u=new float[MaxDecals*4],v=new float[MaxDecals*4],n=new float[MaxDecals*4];
  for(var i=0;i<decals.Length;i++)
  {
   var o=decals[i];var p=o.Paint!;var (centre,nx,ux,vx)=DecalBasis(o);var halfW=Math.Max(.5,o.WidthCm*Math.Abs(o.ScaleY)/2);var halfH=Math.Max(.5,o.HeightCm*Math.Abs(o.ScaleZ)/2);
   var id=(p.Image!,p.ImageSha256!);var layer=layers.IndexOf(id);if(layer<0){layer=layers.Count;layers.Add(id);}
   void Put(float[] t,Vector3D w,double x,double s){t[i*4]=(float)(w.X*s);t[i*4+1]=(float)(w.Y*s);t[i*4+2]=(float)(w.Z*s);t[i*4+3]=(float)x;}
   a[i*4]=(float)centre.X;a[i*4+1]=(float)centre.Y;a[i*4+2]=(float)centre.Z;a[i*4+3]=(float)Math.Max(1,p.DepthCm*Math.Abs(o.ScaleX));
   Put(u,ux,p.Opacity,1/halfW);Put(v,vx,layer*2+(p.WhiteWorld?1:0),1/halfH);Put(n,nx,Reveal(p,timeMs),1);
  }
  return new(geometry,g,decals.Length,a,u,v,n,[..layers],c.PaintBleached);
 }
 // An image spray's centre and unit axes: X = out of the surface toward the viewer, Y = the image's right, Z = its up.
 internal static (Point3D Centre,Vector3D X,Vector3D Y,Vector3D Z) DecalBasis(SceneObject o)
 {
  var m=SceneObjects.Local(o with{X=0,Y=0,Z=0,ScaleX=1,ScaleY=1,ScaleZ=1});Vector3D A(Vector3D v){var w=m.Transform(v);w.Normalize();return w;}
  return(new(o.X,o.Y,o.Z),A(new(1,0,0)),A(new(0,1,0)),A(new(0,0,1)));
 }
 // Yaw, pitch and roll whose local X is `normal` and local Z is `up` (made perpendicular), in SceneObjects.Local's convention.
 internal static (double Yaw,double Pitch,double Roll) Orient(Vector3D normal,Vector3D up)
 {
  normal.Normalize();var z=up-normal*Vector3D.DotProduct(up,normal);if(z.LengthSquared<1e-6){z=new Vector3D(1,0,0)-normal*normal.X;if(z.LengthSquared<1e-6)z=new(0,1,0);}z.Normalize();var y=Vector3D.CrossProduct(z,normal);
  var horizontal=Math.Sqrt(normal.X*normal.X+normal.Y*normal.Y);var pitch=Math.Atan2(normal.Z,horizontal)*180/Math.PI;var yaw=horizontal>1e-10?Math.Atan2(normal.Y,normal.X)*180/Math.PI:0;
  var roll=(horizontal>1e-10?Math.Atan2(y.Z,z.Z):Math.Atan2(-z.Y,y.Y))*180/Math.PI;
  return(CameraMath.Wrap(yaw),CameraMath.Wrap(pitch),CameraMath.Wrap(roll));
 }
 // A new image spray on a hit surface: upright (image up along world up, or the camera's up on floors and ceilings), `width` wide.
 internal static SceneObject DecalAt(Point3D p,Vector3D n,Vector3D cameraUp,string relative,string sha,string fileName,double aspect,double width,string name)
 {
  n.Normalize();var up=Math.Abs(n.Z)>.9?cameraUp:new Vector3D(0,0,1);var (yaw,pitch,roll)=Orient(n,up);var file=fileName.Length>200?fileName[^200..]:fileName;
  return new SceneObject{Kind="decal",Name=name,X=Math.Round(p.X,1),Y=Math.Round(p.Y,1),Z=Math.Round(p.Z,1),Yaw=yaw,Pitch=pitch,Roll=roll,WidthCm=width,HeightCm=Math.Clamp(Math.Round(width/Math.Clamp(aspect,.05,20),1),1,10000),Shadows=false,
   Paint=new PaintSettings{Image=relative,ImageSha256=sha,ImageName=file}};
 }

 // ---- the shaded colour at a point: a CPU mirror of paintAt (GpuSprayPaint.cs) in single precision, for checks. Returns sRGB colour,
 // coverage and how much of it keeps its colour over White world. `image` samples an image spray's layer (premultiplied BGRA bytes).
 static float Smooth(float a,float b,float x){var t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3-2*t);}
 internal static float Hash(float x,float y,float z)
 {
  uint qx=unchecked((uint)(int)MathF.Floor(x)),qy=unchecked((uint)(int)MathF.Floor(y)),qz=unchecked((uint)(int)MathF.Floor(z));
  var h=unchecked(qx*1664525u^qy*22695477u^qz*2654435761u);h^=h>>16;h=unchecked(h*2246822519u);h^=h>>13;h=unchecked(h*3266489917u);h^=h>>16;return (h>>8)*(1f/16777216f);
 }
 internal static float SegmentCover(in Segment s,Point3D point,Vector3D normal,float fp,float reveal)
 {
  if(reveal<=s.F0)return 0;float px=(float)point.X,py=(float)point.Y,pz=(float)point.Z,nx=(float)normal.X,ny=(float)normal.Y,nz=(float)normal.Z;
  float facing=nx*(float)s.N.X+ny*(float)s.N.Y+nz*(float)s.N.Z;if(facing<=FacingCut)return 0;
  float ax=(float)s.A.X,ay=(float)s.A.Y,az=(float)s.A.Z,bx=(float)s.B.X-ax,by=(float)s.B.Y-ay,bz=(float)s.B.Z-az;
  var t=Math.Clamp(((px-ax)*bx+(py-ay)*by+(pz-az)*bz)/Math.Max(bx*bx+by*by+bz*bz,1e-6f),0f,reveal<s.F1?(reveal-s.F0)/Math.Max(s.F1-s.F0,1e-6f):1f);
  float dx=px-(ax+bx*t),dy=py-(ay+by*t),dz=pz-(az+bz*t);var d=MathF.Sqrt(dx*dx+dy*dy+dz*dz);var r=s.R;if(d>=r*Reach)return 0;
  if(s.Erase&&!EraserSoft)return (1-Smooth(r,r*Reach,d))*s.Opacity*Smooth(FacingCut,-.5f,facing);
  var e0=Math.Min(r*(1-s.Soft),r-.25f);var core=1-Smooth(e0,r,d);var detail=1-Smooth(.25f,1f,fp*2);
  var g=Hash(px*2+s.Seed,py*2+s.Seed,pz*2+s.Seed);core=Math.Clamp(core+(g-.5f)*s.Soft*core*(1-core)*2*detail,0f,1f);
  var density=.2f*(.25f+s.Soft)*(1-Smooth(r*.9f,r*Reach,d))*(d>=e0?1:0);var w=s.Seed*1.7f+17;var drop=(density+((Hash(px*2.5f+w,py*2.5f+w,pz*2.5f+w)>=1-density?1:0)-density)*detail)*.85f;
  return Math.Max(core,drop)*s.Opacity*Smooth(FacingCut,FacingFull,facing);
 }
 internal static (float R,float G,float B,float A,float Keep) Cover(Frame f,Point3D point,Vector3D normal,float fp,Func<int,float,float,(float B,float G,float R,float A)>? image=null)
 {
  float cr=0,cg=0,cb=0,ca=0,cw=0;
  if(f.Geometry is {Count:>0} geo)
  {
   float gr=0,gg=0,gb=0,ga=0,gw=0,cov=0;int group=-1,stroke=-1;Segment? current=null;
   void FlushStroke(){if(current is not { } s||cov<=0)return;if(s.Erase){gr*=1-cov;gg*=1-cov;gb*=1-cov;ga*=1-cov;gw*=1-cov;}else{gr=s.Red*cov+gr*(1-cov);gg=s.Green*cov+gg*(1-cov);gb=s.Blue*cov+gb*(1-cov);ga=cov+ga*(1-cov);gw=(s.Keep?1:0)*cov+gw*(1-cov);}}
   void FlushGroup(){if(group<0||ga<=0)return;var o=f.Groups[group*4+1];cr=gr*o+cr*(1-ga*o);cg=gg*o+cg*(1-ga*o);cb=gb*o+cb*(1-ga*o);cw=gw*o+cw*(1-ga*o);ca=ga*o+ca*(1-ga*o);}
   foreach(var s in geo.List)
   {
    if(s.Stroke!=stroke){FlushStroke();if(s.Group!=group){FlushGroup();gr=gg=gb=ga=gw=0;group=s.Group;}stroke=s.Stroke;cov=0;current=s;}
    cov=Math.Max(cov,SegmentCover(s,point,normal,fp,s.Erase?2:f.Groups[s.Group*4]));
   }
   FlushStroke();FlushGroup();
  }
  for(var i=0;i<f.DecalCount;i++)
  {
   var nx=f.DecalN[i*4];var ny=f.DecalN[i*4+1];var nz=f.DecalN[i*4+2];float dx=(float)point.X-f.DecalA[i*4],dy=(float)point.Y-f.DecalA[i*4+1],dz=(float)point.Z-f.DecalA[i*4+2];
   var h=dx*nx+dy*ny+dz*nz;var depth=f.DecalA[i*4+3];if(Math.Abs(h)>=depth)continue;var facing=(float)(normal.X*nx+normal.Y*ny+normal.Z*nz);if(facing<=FacingCut)continue;
   var u=(dx*f.DecalU[i*4]+dy*f.DecalU[i*4+1]+dz*f.DecalU[i*4+2])*.5f+.5f;var v=.5f-(dx*f.DecalV[i*4]+dy*f.DecalV[i*4+1]+dz*f.DecalV[i*4+2])*.5f;if(u<0||u>1||v<0||v>1)continue;
   var rv=f.DecalN[i*4+3];if(rv<1&&u>=rv)continue;var flags=(int)(f.DecalV[i*4+3]+.5f);var img=image?.Invoke(flags>>1,u,v)??(0,0,0,0);
   var k=f.DecalU[i*4+3]*Smooth(FacingCut,FacingFull,facing)*(1-Smooth(depth*.6f,depth,Math.Abs(h)))*(rv<1?1-Smooth(rv-.03f,rv,u):1);
   var a=img.A*k;cr=img.R*k+cr*(1-a);cg=img.G*k+cg*(1-a);cb=img.B*k+cb*(1-a);cw=(flags&1)*a+cw*(1-a);ca=a+ca*(1-a);
  }
  return ca>0?(cr/ca,cg/ca,cb/ca,ca,f.Bleached?0:cw/ca):(0,0,0,0,0);
 }

 // ---- images: PNGs copied next to the project and hash-checked on use, decoded to a 512x512 premultiplied BGRA layer (the decal's
 // width and height carry the aspect). A missing or changed file shows a grey checker so the spray stays findable.
 internal static (string Relative,string Sha256) ImportImage(string file,string folder)
 {
  if(!string.Equals(Path.GetExtension(file),".png",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Choose a PNG image.");
  _=Decode(file);return ScreenMedia.Import(file,folder,PaintSettings.Folder,[".png"]);
 }
 internal sealed record Layer(byte[] Pbgra,int SourceWidth,int SourceHeight,bool Missing){internal double Aspect=>SourceWidth/(double)Math.Max(1,SourceHeight);}
 static readonly Dictionary<string,Layer> layers=[];
 internal static Layer Image(string? relative,string? sha,string? folder=null)
 {
  var key=(folder??ScreenMedia.ProjectFolder)+"|"+relative+"|"+sha;lock(layers)if(layers.TryGetValue(key,out var hit))return hit;
  Layer result;try{result=ScreenMedia.Resolve(relative,sha,folder) is { } path?Decode(path):Missing();}catch(Exception e)when(e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or FileFormatException){result=Missing();}
  lock(layers){if(layers.Count>64)layers.Clear();if(!result.Missing)layers[key]=result;}return result;
 }
 static Layer Missing(){var px=new byte[ImageSide*ImageSide*4];for(var y=0;y<ImageSide;y++)for(var x=0;x<ImageSide;x++){var c=(byte)(((x/64+y/64)&1)==0?150:90);var o=(y*ImageSide+x)*4;px[o]=px[o+1]=px[o+2]=(byte)(c*.6);px[o+3]=153;}return new(px,1,1,true);}
 internal static Layer Decode(string path)
 {
  var info=new FileInfo(path);if(!info.Exists||info.Length is 0 or >256L*1024*1024)throw new InvalidDataException("PNG images up to 256 MiB can be used.");
  BitmapSource frame;using(var stream=File.OpenRead(path)){var d=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);frame=d.Frames[0];}
  int w=frame.PixelWidth,h=frame.PixelHeight;if(w<1||h<1||(long)w*h>64L*1024*1024)throw new InvalidDataException("The image must be at most 64 megapixels.");
  var source=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);var src=new byte[w*h*4];source.CopyPixels(src,w*4,0);
  // Box-filtered resample to the layer: each output texel averages the source texels it covers (bilinear when enlarging).
  var dst=new byte[ImageSide*ImageSide*4];var sx=w/(double)ImageSide;var sy=h/(double)ImageSide;
  Parallel.For(0,ImageSide,y=>
  {
   for(var x=0;x<ImageSide;x++)
   {
    double x0=x*sx,x1=(x+1)*sx,y0=y*sy,y1=(y+1)*sy;var acc=new double[4];double wsum=0;
    if(sx<=1&&sy<=1){var fx=Math.Clamp((x+.5)*sx-.5,0,w-1);var fy=Math.Clamp((y+.5)*sy-.5,0,h-1);int ix=(int)fx,iy=(int)fy,jx=Math.Min(w-1,ix+1),jy=Math.Min(h-1,iy+1);var ax=fx-ix;var ay=fy-iy;
     foreach(var (px,py,wt) in new[]{(ix,iy,(1-ax)*(1-ay)),(jx,iy,ax*(1-ay)),(ix,jy,(1-ax)*ay),(jx,jy,ax*ay)}){for(var c=0;c<4;c++)acc[c]+=src[(py*w+px)*4+c]*wt;wsum+=wt;}}
    else for(var py=(int)y0;py<Math.Min(h,(int)Math.Ceiling(y1));py++){var wy=Math.Min(y1,py+1)-Math.Max(y0,py);if(wy<=0)continue;for(var px=(int)x0;px<Math.Min(w,(int)Math.Ceiling(x1));px++){var wx=Math.Min(x1,px+1)-Math.Max(x0,px);if(wx<=0)continue;var wt=wx*wy;for(var c=0;c<4;c++)acc[c]+=src[(py*w+px)*4+c]*wt;wsum+=wt;}}
    var o=(y*ImageSide+x)*4;for(var c=0;c<4;c++)dst[o+c]=(byte)Math.Round(Math.Clamp(acc[c]/Math.Max(wsum,1e-9),0,255));
   }
  });
  return new(dst,w,h,false);
 }
 // Copies the images a project's sprays use into another folder (Save project as…); files already there are reused.
 internal static int CarryTo(IEnumerable<SceneObject>? objects,string from,string to)
 {
  var n=0;if(objects is null||string.Equals(Path.GetFullPath(from),Path.GetFullPath(to),StringComparison.OrdinalIgnoreCase))return 0;
  foreach(var p in objects.Select(o=>o.Paint).OfType<PaintSettings>().Where(p=>p.Image is not null).DistinctBy(p=>p.ImageSha256))
   if(ScreenMedia.Resolve(p.Image,p.ImageSha256,to) is null&&ScreenMedia.Resolve(p.Image,p.ImageSha256,from) is { } src){ScreenMedia.Import(src,to,PaintSettings.Folder,[".png"]);n++;}
  return n;
 }
}
