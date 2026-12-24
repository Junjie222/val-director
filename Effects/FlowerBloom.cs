using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Flower bloom: AUTHORED moment art grown from each recorded death. Only the victim and the death time come from the replay. The body
// pose comes from presentation bones and the surfaces from render-geometry rays, so placement is INFERRED. Growth is a pure function
// of replay time and the settings, so scrubbing backward un-grows exactly. Nothing here touches recorded data or native ability code.
internal static class FlowerBloom
{
 internal sealed record Settings
 {
  internal bool Enabled {get;init;}
  internal double ReachM {get;init;}=1.6;internal double CreepMps {get;init;}=1.1;internal double SoftnessM {get;init;}=.55;internal double SettleS {get;init;}=.9;
  internal double HoldS {get;init;}=14;internal double WitherS {get;init;}=2.5;internal double Density {get;init;}=1;internal double Size {get;init;}=1;
  internal bool ClimbWalls {get;init;}=true;internal double Wander {get;init;}=.35;internal int Species {get;init;}=0;internal int Seed {get;init;}
  internal double LifeS=>SettleS+ReachM/Math.Max(.05,CreepMps)+SoftnessM/Math.Max(.05,CreepMps)+HoldS+WitherS;
 }
 internal const int SpeciesMixed=0,Daisy=1,Buttercup=2,Blossom=3,ForgetMeNot=4;
 internal static readonly string[] SpeciesNames=["Mixed","Daisy","Buttercup","Blossom","Forget-me-not"];
 // Site kinds: a flower over grass, a grass tuft over moss, or flat ivy on a wall.
 internal const byte KindFlower=0,KindGrass=1,KindIvy=2;
 internal const int TriangleBudget=200_000,RayBudget=24000,ActiveFirings=24,TurfPerFiring=60,MaxTurf=96;internal const double TurfRadiusCm=46;
 internal static bool Disabled=>Environment.GetEnvironmentVariable("MVM_MOMENT_EFFECTS_OFF")=="1";
 // Test-only switch for stills before a project carries the setting.
 internal static Settings? FromEnvironment()=>Environment.GetEnvironmentVariable("MVM_FLOWER_BLOOM")=="1"?new(){Enabled=true}:null;
 internal static Settings? From(CompositionSettings c)=>c.Flowers?new(){Enabled=true,Species=c.FlowerSpecies,ReachM=c.FlowerReachM,CreepMps=c.FlowerGrowSpeed,Density=c.FlowerDensity,Size=c.FlowerSize,HoldS=c.FlowerHoldS,ClimbWalls=c.FlowerClimbWalls,Seed=c.FlowerSeed}:FromEnvironment();
 internal readonly record struct Site(Point3D P,Vector3D N,Vector3D Heading,double Arrival,float Size,float Rank,int Hash,byte Kind,byte Species);
 internal sealed record Baked(int Victim,long TimeMs,Site[] Sites,int Rays,double Milliseconds,string Basis){internal (Point3D Centre,double Arrival)[] Turf {get;init;}=[];}

 // ---- palette: one generated texture, columns addressed by UV (the vertex layout has no colour). Soft pastel flowers over natural greens.
 const int Columns=12,ColumnPx=8,Rows=32;
 const int CStem=0,CLeaf=1,CDaisy=2,CEye=3,CButtercup=4,CBlossom=5,CBlue=6,CLavender=7,CGrassA=8,CGrassB=9,CMoss=10,CBud=11;
 static readonly (double R,double G,double B,double R2,double G2,double B2)[] Swatches=
 [
  (.20,.36,.12,.34,.54,.20),(.18,.38,.13,.38,.60,.22),(.90,.88,.84,1,1,.98),(.90,.64,.10,1,.84,.30),(.95,.76,.16,1,.93,.48),(.97,.70,.78,.99,.87,.91),
  (.42,.58,.92,.66,.80,1),(.62,.54,.86,.82,.76,.97),(.14,.29,.08,.44,.63,.22),(.22,.35,.09,.58,.69,.26),(.13,.24,.07,.22,.38,.12),(.30,.46,.18,.92,.70,.78),
 ];
 static Material? material;
 internal static Material PaletteMaterial=>material??=CreateMaterial();
 static Material CreateMaterial()
 {
  var w=Columns*ColumnPx;var px=new byte[w*Rows*4];
  for(var y=0;y<Rows;y++)for(var x=0;x<w;x++)
  {
   var s=Swatches[x/ColumnPx];var t=y/(Rows-1d);var k=(y*w+x)*4;
   px[k]=(byte)Math.Round(255*(s.B+(s.B2-s.B)*t));px[k+1]=(byte)Math.Round(255*(s.G+(s.G2-s.G)*t));px[k+2]=(byte)Math.Round(255*(s.R+(s.R2-s.R)*t));px[k+3]=255;
  }
  var bitmap=BitmapSource.Create(w,Rows,96,96,PixelFormats.Bgra32,null,px,w*4);bitmap.Freeze();
  var brush=new ImageBrush(bitmap);brush.Freeze();var result=new DiffuseMaterial(brush);result.Freeze();return result;
 }
 static float U(int column)=>(column*ColumnPx+ColumnPx/2f)/(Columns*ColumnPx);

 // ---- deterministic hashing (no System.Random)
 static uint Mix(uint x){x^=x>>16;x*=0x7feb352dU;x^=x>>15;x*=0x846ca68bU;x^=x>>16;return x;}
 static int Hash(int a,int b,int c)=>(int)Mix(unchecked((uint)a*73856093U^Mix((uint)b*19349663U^Mix((uint)c*83492791U))));
 static double H01(int h,int salt)=>Mix(unchecked((uint)h^(uint)salt*2654435761U))/(double)uint.MaxValue;

 // ---- placement
 static readonly string[] BoneNames=["Pelvis","Spine2","Neck","Head","L_Shoulder","R_Shoulder","L_Elbow","R_Elbow","L_Hand","R_Hand","L_Hip","R_Hip","L_Knee","R_Knee","L_Foot","R_Foot"];
 static readonly (string,string)[] Segments=[("Pelvis","Spine2"),("Spine2","Neck"),("Neck","Head"),("Spine2","L_Shoulder"),("Spine2","R_Shoulder"),("L_Shoulder","L_Elbow"),("R_Shoulder","R_Elbow"),("L_Elbow","L_Hand"),("R_Elbow","R_Hand"),("Pelvis","L_Hip"),("Pelvis","R_Hip"),("L_Hip","L_Knee"),("R_Hip","R_Knee"),("L_Knee","L_Foot"),("R_Knee","R_Foot")];
 const double StepCm=12,BodySideCm=28,BodyGapCm=17,CellCm=8.5,MaxClimbCm=300,SupportCm=6,WallClimbCm=90;
 static Vector3D Flat(Vector3D v)=>new(v.X,v.Y,0);
 static Vector3D Unit(Vector3D v){var l=v.Length;return l<1e-9?new(0,0,0):v/l;}
 static Vector3D Plane(Vector3D v,Vector3D n)=>Unit(v-n*Vector3D.DotProduct(v,n));
 static Vector3D Rotate(Vector3D v,Vector3D axis,double a){var c=Math.Cos(a);var s=Math.Sin(a);return v*c+Vector3D.CrossProduct(axis,v)*s+axis*Vector3D.DotProduct(axis,v)*(1-c);}
 static double SegmentDistance(Point3D p,Point3D a,Point3D b){var ab=b-a;var l=ab.LengthSquared;var t=l<1e-9?0:Math.Clamp(Vector3D.DotProduct(p-a,ab)/l,0,1);return (p-(a+ab*t)).Length;}

 [ThreadStatic] internal static string? LastReason;
 internal static Baked? Bake(WorldRays rays,RecordedPlayers players,int victim,long timeMs,Settings settings)
 {var at=timeMs+(long)Math.Round(settings.SettleS*1000);return Bake(rays,n=>players.BoneFrameAt(victim,at,n)?.Origin,victim,timeMs,settings);}
 // bone: the body's bone positions (native cm) at death+settle, or null for a bone the rig lacks.
 internal static Baked? Bake(WorldRays rays,Func<string,Point3D?> bone,int victim,long timeMs,Settings settings)
 {
  LastReason=null;var clock=System.Diagnostics.Stopwatch.StartNew();
  var bones=new Dictionary<string,Point3D>(StringComparer.Ordinal);foreach(var n in BoneNames)if(bone(n) is { } p)bones[n]=p;
  if(!bones.TryGetValue("Pelvis",out var pelvis)&&!bones.TryGetValue("Spine2",out pelvis)){LastReason="no body bones at death+settle";return null;}
  var top=bones.TryGetValue("Neck",out var neck)?neck:bones.TryGetValue("Head",out var head)?head:bones.GetValueOrDefault("Spine2",pelvis);
  var reach=settings.ReachM*100;var local=rays.Region(pelvis,reach+MaxClimbCm);var count=0;
  (double Distance,Vector3D Normal)? Ray(Point3D o,Vector3D d,double r){if(count>=RayBudget)return null;count++;return local.Hit(o,d,r);}
  // The floor under the body: straight down first, then a small ring (a railing or step edge can sit right under the pelvis).
  (double Distance,Vector3D Normal)? ground=null;var probe=pelvis;
  foreach(var (dx,dy) in new[]{(0,0),(25,0),(-25,0),(0,25),(0,-25),(45,45),(-45,-45),(45,-45),(-45,45)}){probe=pelvis+new Vector3D(dx,dy,60);if(Ray(probe,new(0,0,-1),360) is { } g&&g.Normal.Z>=.5){ground=g;break;}}
  if(ground is not { } floor){LastReason=$"no floor under the body (pelvis z {pelvis.Z:0})";return null;}
  var floorZ=probe.Z-floor.Distance;var up=new Vector3D(0,0,1);
  var axis=Unit(Flat(top-pelvis));if(axis.LengthSquared<.5)axis=new(1,0,0);var side=Unit(Vector3D.CrossProduct(axis,up));
  var centre=new Point3D(pelvis.X,pelvis.Y,floorZ);
  double Along(Point3D p)=>Vector3D.DotProduct(Flat(p-centre),axis);
  var span=bones.Values.Select(Along).ToArray();var feet=Math.Min(-40,span.Min())-10;var crown=Math.Max(50,span.Max())+12;
  var segments=Segments.Where(s=>bones.ContainsKey(s.Item1)&&bones.ContainsKey(s.Item2)).Select(s=>(bones[s.Item1],bones[s.Item2])).ToArray();
  var sites=new List<Site>();var cells=new HashSet<(int,int,int)>();var seed=settings.Seed;
  void Emit(Point3D p,Vector3D n,Vector3D heading,double arrival,int h)
  {
   if(p.Z-floorZ>(n.Z<.5?WallClimbCm:MaxClimbCm)||H01(h,8)<.85*Smooth(.5,1.02,arrival/reach))return;foreach(var (a,b) in segments)if(SegmentDistance(p,a,b)<BodyGapCm)return;
   if(!cells.Add(((int)Math.Floor(p.X/CellCm),(int)Math.Floor(p.Y/CellCm),(int)Math.Floor(p.Z/CellCm))))return;
   // Support: real surface within 1 cm under three points around the site, so no patch hangs over an edge or a corner.
   var t1=Plane(heading,n);var t2=Unit(Vector3D.CrossProduct(n,t1));
   foreach(var o in new[]{t1*SupportCm,-t1*SupportCm*.7+t2*SupportCm*.7,-t1*SupportCm*.7-t2*SupportCm*.7})if(Ray(p+o+n*3,-n,6) is not { } under||Math.Abs(under.Distance-3)>1||Vector3D.DotProduct(under.Normal,n)<.9)return;
   var species=settings.Species!=SpeciesMixed?settings.Species:H01(h,3) switch{<.42=>Daisy,<.62=>Buttercup,<.82=>Blossom,_=>ForgetMeNot};
   // Flowers gather in soft clusters (30 cm cells), more of them near the body; the rest is grass. Walls get ivy and a few small flowers.
   var cluster=H01(Hash((int)Math.Floor(p.X/30),(int)Math.Floor(p.Y/30),(int)Math.Floor(p.Z/30)^seed),9);
   var flowerChance=n.Z<.5?.15:.75*Smooth(.3,.75,cluster)*(1-.45*Math.Clamp(arrival/reach,0,1));
   var kind=H01(h,4)<flowerChance?KindFlower:n.Z<.5?KindIvy:KindGrass;
   sites.Add(new(p+n*.05,n,heading,arrival,(float)(.8+.4*H01(h,5)),(float)H01(h,6),h,kind,(byte)species));
  }
  void Crawl(Point3D start,Vector3D heading,double length,int branch)
  {
   if(Ray(start+up*30,-up,90) is not { } snap)return;var p=start+up*30-up*snap.Distance;var n=snap.Normal;if(n.Z<.5)return;heading=Plane(heading,n);var travelled=0d;
   for(var step=0;travelled<length&&count<RayBudget;step++)
   {
    var h=Hash(branch,step,seed);heading=Rotate(heading,n,(H01(h,1)-.5)*2*settings.Wander);
    var lift=p+n*4;
    if(Ray(lift,heading,StepCm+4) is { } wall)
    {
     if(!settings.ClimbWalls||wall.Normal.Z<-.3)break;
     var turned=Plane(n,wall.Normal);if(turned.LengthSquared<.5)break;var moved=Math.Max(1,wall.Distance);
     p=lift+heading*wall.Distance;heading=Unit(turned+Plane(heading,wall.Normal)*.25);n=wall.Normal;travelled+=moved;
    }
    else
    {
     var q=p+heading*StepCm;if(Ray(q+n*20,-n,45) is not { } down||down.Normal.Z<-.3)break;
     p=q+n*20-n*down.Distance;var nn=down.Normal;heading=Plane(heading,nn);if(heading.LengthSquared<.5)break;n=nn;travelled+=StepCm;
    }
    Emit(p,n,heading,travelled,h);
    // Three neighbours widen the carpet; each is snapped onto the same continuous surface or skipped (corners, edges).
    var across=Unit(Vector3D.CrossProduct(n,heading));
    for(var j=0;j<3;j++){var o=(H01(h,10+j)-.5)*2*StepCm;var q=p+across*o+heading*(H01(h,13+j)-.5)*StepCm;if(Ray(q+n*6,-n,12) is { } near&&Math.Abs(near.Distance-6)<1.5&&Vector3D.DotProduct(near.Normal,n)>.9)Emit(q+n*6-n*near.Distance,near.Normal,heading,travelled+Math.Abs(o)*.6,Hash(h,j,7));}
   }
  }
  var branch=1;
  for(var sign=-1;sign<=1;sign+=2)for(var j=0;j<6;j++)
  {
   var along=feet+(crown-feet)*(j+.5)/6;var origin=centre+axis*along+side*sign*BodySideCm;
   foreach(var deg in new[]{-50,-25,0,25,50}){var dir=Rotate(side*sign,up,deg*Math.PI/180);Crawl(origin,dir,reach*(.82+.18*H01(Hash(branch,0,seed),2)),branch++);}
  }
  foreach(var end in new[]{(axis,crown),(-axis,-feet)})foreach(var deg in new[]{-40,0,40})Crawl(centre+end.Item1*(end.Item2+12),Rotate(end.Item1,up,deg*Math.PI/180),reach*.55,branch++);
  var ordered=sites.OrderBy(s=>s.Arrival).ThenBy(s=>s.Hash).ToArray();
  // Grass ground: floor patch centres at least 36 cm apart, in growth order; the shaders turn the floor under them into turf.
  var turf=new List<(Point3D,double)>();foreach(var s in ordered){if(s.N.Z<.7||turf.Count>=TurfPerFiring)continue;if(turf.All(t=>(t.Item1-s.P).LengthSquared>36*36))turf.Add((s.P,s.Arrival));}
  return new(victim,timeMs,ordered,count,clock.Elapsed.TotalMilliseconds,"inferred: presentation bones at death+settle, render-geometry rays"){Turf=[..turf]};
 }

 // ---- growth: front=creep*(t-t0); each flower opens as the front passes it, softened, quantised to 1/32
 internal static double Level(Site s,double seconds,Settings settings)
 {
  var grow=seconds-settings.SettleS;if(grow<=0)return 0;var front=grow*settings.CreepMps*100+(H01(s.Hash,20)-.5)*30;
  var x=Math.Clamp((front-s.Arrival)/(settings.SoftnessM*100),0,1);var level=x*x*(3-2*x);
  var end=settings.LifeS-settings.WitherS;if(seconds>end)level*=1-Math.Clamp((seconds-end)/Math.Max(.01,settings.WitherS),0,1);
  return Math.Round(level*32)/32;
 }
 internal static double Wither(double seconds,Settings settings){var end=settings.LifeS-settings.WitherS;return seconds<=end?0:Math.Clamp((seconds-end)/Math.Max(.01,settings.WitherS),0,1);}

 // ---- geometry: 12 floats per vertex (position, normal, uv, lightmap slot unused = -1)
 sealed class Mesh
 {
  internal readonly List<float> V=[];internal readonly List<int> I=[];
  internal int Vertex(Point3D p,Vector3D n,float u,float v){var k=V.Count/12;V.Add((float)p.X);V.Add((float)p.Y);V.Add((float)p.Z);V.Add((float)n.X);V.Add((float)n.Y);V.Add((float)n.Z);V.Add(u);V.Add(v);V.Add(0);V.Add(0);V.Add(0);V.Add(-1);return k;}
  // A ribbon along a centreline: widths per point, across direction per point.
  internal void Ribbon(Point3D[] c,Vector3D[] across,double[] width,float u,float v0,float v1)
  {
   var first=V.Count/12;
   for(var i=0;i<c.Length;i++)
   {
    var t=Unit(i+1<c.Length?c[i+1]-c[i]:c[i]-c[i-1]);var n=Unit(Vector3D.CrossProduct(t,across[i]));if(n.LengthSquared<.5)n=new(0,0,1);var v=v0+(v1-v0)*i/(float)(c.Length-1);
    Vertex(c[i]-across[i]*width[i]*.5,n,u,v);Vertex(c[i]+across[i]*width[i]*.5,n,u,v);
   }
   for(var i=0;i+1<c.Length;i++){var a=first+i*2;I.Add(a);I.Add(a+1);I.Add(a+3);I.Add(a);I.Add(a+3);I.Add(a+2);}
  }
 }
 static double Smooth(double a,double b,double x){var t=Math.Clamp((x-a)/(b-a),0,1);return t*t*(3-2*t);}
 // Gentle overshoot as a flower opens (ease-out-back), so blooms pop softly into place.
 static double Pop(double x){x=Math.Clamp(x,0,1);const double c=1.6;var t=x-1;return 1+(c+1)*t*t*t+c*t*t;}
 static void Flower(Mesh m,Site s,double level,double wither,Settings settings)
 {
  var h=s.Hash;var size=s.Size*settings.Size;var n=s.N;var up=new Vector3D(0,0,1);var wall=n.Z<.5;
  var lean=Unit(Rotate(Plane(new Vector3D(1,0,0),n),n,H01(h,30)*Math.PI*2));if(lean.LengthSquared<.5)lean=Unit(Plane(new Vector3D(0,1,0),n));
  var e1=Unit(Plane(lean,n));var e2=Vector3D.CrossProduct(n,e1);var sink=wither*.7;
  // Ground cover first: a fine grass tuft with the odd clover (or small ivy leaves on a wall).
  var cover=Smooth(0,.45,level)*(1-sink);if(cover<=0)return;
  if(wall||s.Kind==KindIvy)Ivy(m,s.P,n,e1,e2,size,cover,h);else{Grass(m,s.P,n,lean,size,Smooth(.05,.55,level)*(1-sink),wither,h);if(H01(h,25)<.3)Clover(m,s.P+e1*size*2*(H01(h,26)-.5)+e2*size*2*(H01(h,27)-.5),n,e1,e2,size*cover,h);}
  if(s.Kind!=KindFlower)return;
  var stemDir=wall?Unit(n*.55+up*.75+lean*.1):Unit(n*.86+lean*(.12+.1*H01(h,31)));var f1=Unit(Plane(lean,stemDir));if(f1.LengthSquared<.5)f1=Unit(Plane(up,stemDir));var f2=Vector3D.CrossProduct(stemDir,f1);
  var grow=Smooth(.25,.7,level);if(grow<=0)return;var droop=wither*.9;
  if(s.Species==ForgetMeNot){for(var i=0;i<3+(int)(H01(h,22)*3);i++){var o=Unit(f1*Math.Cos(i*2.4+H01(h,23)*6)+f2*Math.Sin(i*2.4+H01(h,23)*6));Stem(m,s.P+o*size*1.6*H01(h,24+i),Unit(stemDir+o*.25),size*(3+3*H01(h,30+i))*grow*(1-sink*.6),size*.32,droop,lean,h+i,level,wither,ForgetMeNot,.45);}return;}
  var height=size*(wall?3.5:5.5+5*H01(h,34))*grow*(1-sink*.5);
  Stem(m,s.P,stemDir,height,size*.42,droop,lean,h,level,wither,s.Species,1);
 }
 static (int Petals,double Length,double Width,double OpenDeg,double CurlDeg,int Column,double EyeR,int EyeColumn) Petals(int species)=>species switch
 {
  Buttercup=>(5,1.7,1.55,52,-18,CButtercup,.46,CEye),
  Blossom=>(5,2.0,1.7,74,6,CBlossom,.4,CEye),
  ForgetMeNot=>(5,.75,.68,80,4,CBlue,.2,CEye),
  _=>(12,2.4,.72,84,8,CDaisy,.7,CEye),
 };
 // A thin stem with one leaf and a head at its tip. scale shrinks the head (forget-me-not florets).
 static void Stem(Mesh m,Point3D at,Vector3D dir,double height,double width,double droop,Vector3D lean,int h,double level,double wither,int species,double scale)
 {
  if(height<=.05)return;var up=new Vector3D(0,0,1);var e1=Unit(Plane(lean,dir));if(e1.LengthSquared<.5)e1=Unit(Plane(up,dir));var e2=Vector3D.CrossProduct(dir,e1);
  var c=new Point3D[4];var a1=new Vector3D[4];var a2=new Vector3D[4];var w=new double[4];
  for(var k=0;k<4;k++){var u=k/3d;c[k]=at+dir*height*u+lean*height*(.12*u*u)+(-up)*height*droop*.35*u*u;a1[k]=e1;a2[k]=e2;w[k]=width*(1-.35*u);}
  m.Ribbon(c,a1,w,U(CStem),0,1);m.Ribbon(c,a2,w,U(CStem),0,1);
  if(scale>=1&&height>2){var leafGrow=Smooth(.3,.7,level)*(1-wither*.6);if(leafGrow>0){var root=c[1];var outward=Unit(Rotate(e1,dir,H01(h,35)*Math.PI*2));var across=Unit(Vector3D.CrossProduct(dir,outward));var len=height*.45*leafGrow;
   var lc=new Point3D[3];var lw=new double[3];var la=new Vector3D[3];for(var k=0;k<3;k++){var u=k/2d;lc[k]=root+outward*len*u+dir*len*(.35*u-.4*u*u);lw[k]=len*.42*Math.Sin(Math.PI*Math.Min(.96,.1+.86*u));la[k]=across;}m.Ribbon(lc,la,lw,U(CLeaf),0,1);}}
  var head=c[3];var headDir=Unit(c[3]-c[2]);if(headDir.LengthSquared<.5)headDir=dir;var f1=Unit(Plane(e1,headDir));if(f1.LengthSquared<.5)f1=e2;var f2=Vector3D.CrossProduct(headDir,f1);
  var p=Petals(species);var bloom=Pop(Smooth(.45,.95,level))*(1-wither*.6)*scale;if(bloom<=.01)return;var open=Smooth(.45,.9,level)*(1-wither*.75);
  var column=species==Blossom&&H01(h,38)<.3?CLavender:p.Column;var tilt=(12+(p.OpenDeg-12)*open)*Math.PI/180;var curl=p.CurlDeg*open*Math.PI/180;var plen=p.Length*bloom;var pw=p.Width*bloom;
  for(var i=0;i<p.Petals;i++)
  {
   var az=i*Math.PI*2/p.Petals+H01(h,60+i)*.2;var radial=Unit(f1*Math.Cos(az)+f2*Math.Sin(az));var axisOut=Unit(Vector3D.CrossProduct(headDir,radial));
   var pc=new Point3D[3];var pwid=new double[3];var pax=new Vector3D[3];var q=head+headDir*.1*bloom;
   for(var k=0;k<3;k++){var u=k/2d;var ang=tilt+curl*u*u+droop*.5*u;var d=Unit(headDir*Math.Cos(ang)+radial*Math.Sin(ang));if(k>0)q+=d*plen/2;pc[k]=q;pax[k]=axisOut;pwid[k]=pw*(species==Daisy?Math.Sin(Math.PI*Math.Min(.97,.15+.85*u)):Math.Sin(Math.PI*(.2+.6*u))*1.05);}
   m.Ribbon(pc,pax,pwid,U(column),0,1);
  }
  if(open>0)Disc(m,head+headDir*.18*bloom,headDir,f1,f2,p.EyeR*bloom,U(p.EyeColumn),.55f);
 }
 // Short grass blades in a tuft, bending outward, over a dense low turf (single-triangle blades) that turns the floor green.
 static void Grass(Mesh m,Point3D at,Vector3D n,Vector3D lean,double size,double grow,double wither,int h)
 {
  if(grow<=0)return;
  for(var i=0;i<12;i++)
  {
   var a=H01(h,200+i)*Math.PI*2;var outward=Unit(Rotate(Plane(lean,n),n,a));var across=Unit(Vector3D.CrossProduct(n,outward));var root=at+outward*size*5*Math.Sqrt(H01(h,230+i));
   var len=size*(1.1+1.6*H01(h,260+i))*grow;var tilt=.6+.5*H01(h,290+i)+wither*.4;var tip=root+(n*Math.Cos(tilt)+outward*Math.Sin(tilt))*len;var half=across*size*.32;
   var first=m.V.Count/12;var nn=Unit(n*.7+outward*.3);var col=U(H01(h,320+i)<.55?CGrassA:CGrassB);m.Vertex(root-half,nn,col,.05f);m.Vertex(root+half,nn,col,.05f);m.Vertex(tip,nn,col,.75f);m.I.Add(first);m.I.Add(first+1);m.I.Add(first+2);
  }
var count=10+(int)(H01(h,80)*7);
  for(var i=0;i<count;i++)
  {
   var a=H01(h,81+i)*Math.PI*2;var outward=Unit(Rotate(Plane(lean,n),n,a));var off=at+outward*size*4.5*Math.Sqrt(H01(h,90+i));var tilt=.15+.55*H01(h,100+i)+wither*.6;
   var dir=Unit(n*Math.Cos(tilt)+outward*Math.Sin(tilt));var across=Unit(Vector3D.CrossProduct(n,outward));var len=size*(2.5+4*H01(h,110+i))*grow;
   var c=new Point3D[3];var w=new double[3];var ax=new Vector3D[3];for(var k=0;k<3;k++){var u=k/2d;c[k]=off+dir*len*u+outward*len*.25*u*u-n*len*wither*.3*u*u;w[k]=size*.36*(1-u*.92);ax[k]=across;}
   m.Ribbon(c,ax,w,U(H01(h,120+i)<.5?CGrassA:CGrassB),0,1);
  }
 }
 // Small leaves lying close against a wall.
 static void Ivy(Mesh m,Point3D at,Vector3D n,Vector3D e1,Vector3D e2,double size,double grow,int h)
 {
  for(var i=0;i<4+(int)(H01(h,130)*4);i++)
  {
   var a=H01(h,131+i)*Math.PI*2;var dir=Unit(e1*Math.Cos(a)+e2*Math.Sin(a));var across=Unit(Vector3D.CrossProduct(n,dir));var len=size*(1.3+1*H01(h,140+i))*grow;var root=at+dir*size*2.2*H01(h,150+i)+n*(.15+.15*H01(h,160+i));
   var c=new Point3D[3];var w=new double[3];var ax=new Vector3D[3];for(var k=0;k<3;k++){var u=k/2d;c[k]=root+dir*len*u+n*len*.12*Math.Sin(Math.PI*u);w[k]=len*.6*Math.Sin(Math.PI*Math.Min(.96,.12+.84*u));ax[k]=across;}
   m.Ribbon(c,ax,w,U(CLeaf),.1f,.9f);
  }
 }
 // A three-leaf clover lying just above the surface.
 static void Clover(Mesh m,Point3D at,Vector3D n,Vector3D e1,Vector3D e2,double size,int h)
 {
  if(size<=.05)return;var turn=H01(h,170)*Math.PI*2;
  for(var i=0;i<3;i++)
  {
   var a=turn+i*Math.PI*2/3;var dir=Unit(e1*Math.Cos(a)+e2*Math.Sin(a));var across=Unit(Vector3D.CrossProduct(n,dir));var len=size*1.25;var root=at+n*(.6*size);
   var c=new Point3D[3];var w=new double[3];var ax=new Vector3D[3];for(var k=0;k<3;k++){var u=k/2d;c[k]=root+dir*len*u+n*len*.1*Math.Sin(Math.PI*u);w[k]=len*(k==0?.2:k==1?1.05:.5);ax[k]=across;}
   m.Ribbon(c,ax,w,U(CLeaf),.35f,.95f);
  }
 }
 static void Disc(Mesh m,Point3D centre,Vector3D n,Vector3D e1,Vector3D e2,double r,float u,float v)
 {
  var first=m.V.Count/12;m.Vertex(centre+n*r*.35,n,u,v);
  for(var i=0;i<8;i++){var a=i*Math.PI/4;var d=Unit(e1*Math.Cos(a)+e2*Math.Sin(a));m.Vertex(centre+d*r,Unit(n+d*.6),u,v*.6f);}
  for(var i=0;i<8;i++){m.I.Add(first);m.I.Add(first+1+i);m.I.Add(first+1+(i+1)%8);}
 }

 // ---- runtime: bakes and meshes cached per firing; settled firings return the same arrays (no re-upload)
 sealed class Live{internal Baked? Bake;internal int Signature;internal RecordedPlayers.Part? Part;}
 static readonly object gate=new();static readonly Dictionary<(int,long),Live> live=[];static object? boundRays,boundPack;static Settings? boundSettings;
 internal static int LastTriangles {get;private set;}internal static int LastFirings {get;private set;}
 internal static IReadOnlyList<(string Key,RecordedPlayers.Part Part)> Parts(Settings? settings,long timeMs)
 {
  if(settings is not {Enabled:true}||Disabled||!RecordedPlayers.Available||WorldRays.Current is not { } rays){LastTriangles=LastFirings=0;return [];}
  var match=MatchData.LoadBundled();var players=RecordedPlayers.LoadBundled();var life=(long)Math.Ceiling(settings.LifeS*1000);
  var firings=match.Deaths.Where(k=>k.TimeMs<=timeMs&&timeMs<k.TimeMs+life).OrderByDescending(k=>k.TimeMs).Take(ActiveFirings).ToArray();
  var result=new List<(string,RecordedPlayers.Part)>();var triangles=0;
  lock(gate)
  {
   var placement=settings with{Density=1,Size=1,HoldS=0,WitherS=0,CreepMps=1};
   if(!ReferenceEquals(boundRays,rays)||!ReferenceEquals(boundPack,ReplayPacks.Active)||boundSettings!=placement){live.Clear();boundRays=rays;boundPack=ReplayPacks.Active;boundSettings=placement;}
   // Over budget, every firing thins by the same stable rank fraction; none is dropped.
   var entries=firings.Select(k=>{var key=(k.Victim,k.TimeMs);if(!live.TryGetValue(key,out var entry))live[key]=entry=new(){Bake=Bake(rays,players,k.Victim,k.TimeMs,settings)};return (k,entry);}).ToArray();
   var density=Math.Clamp(settings.Density,0,1);var estimate=entries.Where(e=>e.entry.Bake is not null).Sum(e=>{var s=(timeMs-e.k.TimeMs)/1000d;return e.entry.Bake!.Sites.Count(x=>x.Rank<density&&Level(x,s,settings)>0)*95d;});
   var scale=estimate<=TriangleBudget?1:TriangleBudget/estimate;
   foreach(var (k,entry) in entries)
   {
    if(entry.Bake is not { } bake)continue;var seconds=(timeMs-k.TimeMs)/1000d;var wither=Wither(seconds,settings);
    var keep=density*scale;var levels=new double[bake.Sites.Length];var signature=17;
    for(var i=0;i<levels.Length;i++){levels[i]=bake.Sites[i].Rank<keep?Level(bake.Sites[i],seconds,settings):0;signature=unchecked(signature*31+(int)(levels[i]*32));}
    signature=unchecked(signature*31+(int)Math.Round(wither*64));
    // Size is used when the mesh is built, so a settled bloom is rebuilt when only Size changes.
    signature=unchecked(signature*31+(int)Math.Round(settings.Size*1000));
    if(entry.Part is null||entry.Signature!=signature)
    {
     var (v,ix)=Build(bake,seconds,settings,keep);entry.Part=ix.Length==0?null:new RecordedPlayers.Part(v,ix,PaletteMaterial,true,false,true);entry.Signature=signature;
    }
    if(entry.Part is { } part){triangles+=part.Indices.Length/3;result.Add(($"bloom:{k.Victim}:{k.TimeMs}",part));}
   }
   foreach(var stale in live.Keys.Where(x=>!firings.Any(k=>(k.Victim,k.TimeMs)==x)).ToArray())if(live[stale].Part is not null)live[stale].Part=null;
  }
  LastTriangles=triangles;LastFirings=result.Count;return result;
 }
 // One firing's geometry at a replay time: a pure function of the bake, time, settings and the kept rank fraction.
 internal static (float[] Vertices,int[] Indices) Build(Baked bake,double seconds,Settings settings,double keep)
 {
  var wither=Wither(seconds,settings);var mesh=new Mesh();
  foreach(var s in bake.Sites){if(s.Rank>=keep)continue;var level=Level(s,seconds,settings);if(level>0)Flower(mesh,s,level,wither,settings);}
  return ([..mesh.V],[..mesh.I]);
 }
 // Grass-ground patches for the shaders at a replay time: centre and radius (cm), newest firings first, at most MaxTurf. Each patch
 // spreads as the growth front passes it and shrinks as the flowers wither; radii are whole centimetres so a settled frame is stable.
 internal static IReadOnlyList<(Point3D Centre,double Radius)> Turf(Settings? settings,long timeMs)
 {
  if(settings is not {Enabled:true}||Disabled||!RecordedPlayers.Available||WorldRays.Current is not { } rays)return [];
  var match=MatchData.LoadBundled();var players=RecordedPlayers.LoadBundled();var life=(long)Math.Ceiling(settings.LifeS*1000);var result=new List<(Point3D,double)>();
  lock(gate)
  {
   var placement=settings with{Density=1,Size=1,HoldS=0,WitherS=0,CreepMps=1};
   if(!ReferenceEquals(boundRays,rays)||!ReferenceEquals(boundPack,ReplayPacks.Active)||boundSettings!=placement){live.Clear();boundRays=rays;boundPack=ReplayPacks.Active;boundSettings=placement;}
   foreach(var k in match.Deaths.Where(k=>k.TimeMs<=timeMs&&timeMs<k.TimeMs+life).OrderByDescending(k=>k.TimeMs).Take(ActiveFirings))
   {
    var key=(k.Victim,k.TimeMs);if(!live.TryGetValue(key,out var entry))live[key]=entry=new(){Bake=Bake(rays,players,k.Victim,k.TimeMs,settings)};if(entry.Bake is not { } bake)continue;
    var seconds=(timeMs-k.TimeMs)/1000d;var keep=1-Wither(seconds,settings);var front=(seconds-settings.SettleS)*settings.CreepMps*100;
    foreach(var (centre,arrival) in bake.Turf){var r=Math.Round(TurfRadiusCm*Smooth(0,settings.SoftnessM*100*.8,front-arrival)*keep);if(r>=1)result.Add((centre,r));if(result.Count>=MaxTurf)return result;}
   }
  }
  return result;
 }
 internal static (int Count,float[] Data) TurfUniforms(IReadOnlyList<(Point3D Centre,double Radius)> turf)
 {
  var data=new float[MaxTurf*4];var count=Math.Min(MaxTurf,turf.Count);for(var i=0;i<count;i++){data[i*4]=(float)turf[i].Centre.X;data[i*4+1]=(float)turf[i].Centre.Y;data[i*4+2]=(float)turf[i].Centre.Z;data[i*4+3]=(float)turf[i].Radius;}
  return (count,data);
 }
 internal static Baked? BakeFor(int victim,long timeMs,Settings settings)=>RecordedPlayers.Available&&WorldRays.Current is { } rays?Bake(rays,RecordedPlayers.LoadBundled(),victim,timeMs,settings):null;
}
