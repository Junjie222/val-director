using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Effect parts the game's own shader draws (EffectLooks): plain corners and particle numbers, in UE space, that the first shader made by the map
// tools (mk_shader.own_corners) takes in. What the numbers mean follows the game's particle system; the order is the shader's.
internal static partial class NativeVfxScene
{
 // Section: a mesh of the set, null for a sprite (the unit square) and for a trail, whose own Corners and Triangles are here. Particle: axis X, Y
 // and Z with the place in the fourth numbers, colour, dynamic parameter, middle and radius, size, relative age and picture mix, direction and
 // speed, then the first and the second picture's cut (scale, offset). Owner and Reach: where the effect itself stands and how far it reaches.
 internal sealed record GamePart(EffectLooks.Look Look,EffectLooks.Way Way,NativeVfx.MeshSection? Section,float[]? Corners,int[]? Triangles,float[] Particle,Matrix3D Owner,double Reach,bool Decal,bool Front=false,float Strength=1)
 {
  // This part's own material numbers, when they follow from where it lies; else the look's.
  internal float[]? Values{get;init;}
 }
 // A part fixed to the camera (x forward, y right, z up from the eye), put in the world in front of this camera.
 internal static Part BeforeCamera(Part part,CameraPose camera)
 {
  if(part.Game is not { } g)return part;var view=View.Of(camera);var f=view.Forward;var r=view.Right;var u=view.Up;var to=new Matrix3D(f.X,f.Y,f.Z,0,r.X,r.Y,r.Z,0,u.X,u.Y,u.Z,0,view.Eye.X,view.Eye.Y,view.Eye.Z,1);
  void Turn(float[] n,int at,bool place){var v=new Vector3D(n[at],n[at+1],n[at+2]);v=place?(Vector3D)to.Transform((Point3D)v):to.Transform(v);n[at]=(float)v.X;n[at+1]=(float)v.Y;n[at+2]=(float)v.Z;}
  var p=(float[])g.Particle.Clone();Turn(p,20,true);Turn(p,28,false);var corners=g.Corners;
  if(corners is not null){corners=(float[])corners.Clone();for(var i=0;i<corners.Length;i+=EffectLooks.CornerFloats){Turn(corners,i,true);Turn(corners,i+3,false);Turn(corners,i+6,false);}}
  else{for(var k=0;k<3;k++)Turn(p,k*4,false);var at=to.Transform(new Point3D(p[3],p[7],p[11]));p[3]=(float)at.X;p[7]=(float)at.Y;p[11]=(float)at.Z;}
  var owner=g.Owner;owner.Append(to);return part with{Game=g with{Particle=p,Corners=corners,Owner=owner,Front=true}};
 }
 // How strongly a part shows. It changes what the shader gives back, not what the material is fed: that may be a place in a picture.
 internal static Part AtStrength(Part part,float s)
 {
  return part.Game is { } g?part with{Game=g with{Strength=g.Strength*s}}:part;
 }
 // What the game would draw this emitter's material with; the colour a team module sets is part of the material's numbers.
 static EffectLooks.Look? GameLook(NativeVfx vfx,NativeVfx.Emitter e,string? material,bool? ally)
 {
  if(vfx.LookFor(material,EffectLooks.WayOf(e.Kind)) is not { } look)return null;if(ally is null||look.Variants.Count==0)return look;
  return NativeVfx.TeamModule(e) is { } team&&(ally.Value?team.Ally:team.Enemy) is var c?look.Tinted(team.Parameter,c.X,c.Y,c.Z):look;
 }
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EffectLooks.Look,NativeVfx.Surface> gameSurfaces=new();
 static NativeVfx.Surface GameSurface(EffectLooks.Look look)=>gameSurfaces.GetValue(look,l=>new("game",l.Material,l.Blend switch{MapSurfaces.Blend.Additive=>"BLEND_Additive",MapSurfaces.Blend.Solid=>"BLEND_Masked",_=>"BLEND_Translucent"},"MSM_Unlit",1,1,[255,255,255,255],1,1,new(1,1,1),false,"the game's own shader"));
 static Part Placed(GamePart game,Point3D middle,double reach,Point3D eye,string kind,string source)
 {
  var v=new float[24];for(var k=0;k<2;k++){var s=k==0?-reach:reach;v[k*12]=(float)(middle.X+s);v[k*12+1]=(float)(middle.Y+s);v[k*12+2]=(float)(middle.Z+s);v[k*12+5]=1;v[k*12+11]=-1;}
  return new(Native(v),[],GameSurface(game.Look),new(1,1,1),1,game.Look.Blend==MapSurfaces.Blend.Additive,false,kind,source,(middle-eye).Length){Game=game};
 }
 internal static float[] ParticleNumbers(NativeVfx.Particle p,Matrix3D place,Matrix3D emitter,Point3D middle,double radius,double width,double height,bool plainColour=false)
 {
  var n=new float[EffectLooks.ParticleFloats];var i=0;void Put(double a,double b,double c,double d){n[i++]=(float)a;n[i++]=(float)b;n[i++]=(float)c;n[i++]=(float)d;}
  Put(place.M11,place.M12,place.M13,place.OffsetX);Put(place.M21,place.M22,place.M23,place.OffsetY);Put(place.M31,place.M32,place.M33,place.OffsetZ);
  if(plainColour)Put(1,1,1,1);else Put(p.R,p.G,p.B,p.A);double D(int k)=>p.Dynamic is { } d&&k<d.Length?d[k]:1;Put(D(0),D(1),D(2),D(3));Put(middle.X,middle.Y,middle.Z,radius);
  Put(width,height,p.Life>0&&double.IsFinite(p.Life)?Math.Clamp(p.Age/p.Life,0,1):0,p.FrameBlend);var way=emitter.Transform(p.Velocity);var speed=way.Length;if(speed>1e-9)way/=speed;Put(way.X,way.Y,way.Z,speed);
  // A picture of a sheet: the corner's place in it, mirrored when the particle is, then its row and column.
  void Cut(int image){double c=p.Columns,r=p.Rows;Put((p.FlipU?-1:1)/c,(p.FlipV?-1:1)/r,(image%p.Columns+(p.FlipU?1:0))/c,(image/p.Columns+(p.FlipV?1:0))/r);}Cut(p.Frame);Cut(p.Next);
  for(var k=0;k<n.Length;k++)if(!float.IsFinite(n[k]))n[k]=0;return n;
 }
 // The unit square, u to the right and v down, seen from the side its Z axis points to.
 static Part GameSprite(EffectLooks.Look look,NativeVfx.Particle p,Matrix3D emitter,SpritePlace s,Matrix3D owner,Point3D eye,string source)
 {
  var normal=Vector3D.CrossProduct(s.V,s.U);if(normal.LengthSquared>1e-12)normal.Normalize();var x=s.U*s.Width;var y=-s.V*s.Height;var at=s.Center-s.U*(s.Width*p.PivotU)+s.V*(s.Height*p.PivotV);
  var reach=Math.Max(Math.Abs(s.Width),Math.Abs(s.Height))*.75;
  return Placed(new(look,EffectLooks.Way.Sprite,null,null,null,ParticleNumbers(p,new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,normal.X,normal.Y,normal.Z,0,at.X,at.Y,at.Z,1),emitter,s.Center,Math.Max(Math.Abs(s.Width),Math.Abs(s.Height))/2,s.Width,s.Height),owner,reach,false),s.Center,reach,eye,"sprite",source) with{Order=p.Emitter.Index};
 }
 // A mark on the ground is the box its size says, whatever mesh the emitter names (Sage's names a flat plane).
 internal static Matrix3D MarkWorld(Matrix3D world){world.ScalePrepend(new Vector3D(MarkSides,MarkSides,MarkSides));return world;}
 static Part GameMesh(EffectLooks.Look look,NativeVfx.MeshSection section,NativeVfx.Particle p,Matrix3D world,Point3D center,double radius,Matrix3D owner,bool decal,Matrix3D emitter,Point3D eye,string source)=>
  // A mark on the ground is told its particle's colour and numbers through its material.
  Placed(new(look,EffectLooks.Way.Mesh,section,null,null,ParticleNumbers(p,world,emitter,center,radius,p.Size.X,p.Size.Y),owner,radius,decal){Values=decal&&look.Open.Count>0?look.With([p.R,p.G,p.B,p.A],p.Dynamic??[1,1,1,1]):null},center,radius,eye,decal?"decal":"mesh-particle",source);
 // A solid mesh the sun lights keeps the older look: it belongs to the solid world, with its shadows. One that brings its own light is drawn with
 // the game's shader like everything else; a smoke's ball has a look of its own.
 static bool DrawnByGame(NativeVfx vfx,EffectLooks.Look look)=>look.Blend!=MapSurfaces.Blend.Solid||vfx.OwnLight(look.Material)&&vfx.SmokeLookFor(look.Material) is null;
 // A mesh of the thing itself, in the material's own numbers.
 static Part? GamePlain(NativeVfx vfx,string? material,NativeVfx.MeshSection section,Matrix3D world,double radius,Point3D eye,string source)
 {
  if(vfx.LookFor(material,EffectLooks.Way.Plain) is not { } look||!DrawnByGame(vfx,look))return null;var middle=new Point3D(world.OffsetX,world.OffsetY,world.OffsetZ);
  double Long(double x,double y,double z)=>Math.Sqrt(x*x+y*y+z*z);var reach=radius*2*Math.Max(Long(world.M11,world.M12,world.M13),Math.Max(Long(world.M21,world.M22,world.M23),Long(world.M31,world.M32,world.M33)));
  var n=new float[EffectLooks.ParticleFloats];double[] rows=[world.M11,world.M12,world.M13,middle.X,world.M21,world.M22,world.M23,middle.Y,world.M31,world.M32,world.M33,middle.Z,1,1,1,1,1,1,1,1,middle.X,middle.Y,middle.Z,reach,1,1,0,0,0,0,0,0,1,1,0,0,1,1,0,0];
  for(var k=0;k<n.Length;k++)n[k]=double.IsFinite(rows[k])?(float)rows[k]:0;return Placed(new(look,EffectLooks.Way.Plain,section,null,null,n,world,reach,false),middle,reach,eye,"component",source);
 }
 // A strip along the line, turned to the camera at each point: v across it, u along it as the emitter tiles it and once more over the whole length.
 static Part GameTrail(EffectLooks.Look look,NativeVfx.Particle p,Matrix3D emitter,(Point3D C,double W,double R,double G,double B,double A)[] line,double[] along,Matrix3D owner,Point3D eye,string kind,string source)
 {
  const int F=EffectLooks.CornerFloats;var n=line.Length;var corners=new float[n*2*F];var triangles=new int[(n-1)*6];var low=line[0].C;var high=low;
  for(var i=0;i<n;i++)
  {
   var tangent=line[Math.Min(i+1,n-1)].C-line[Math.Max(i-1,0)].C;if(tangent.LengthSquared>1e-12)tangent.Normalize();else tangent=new(1,0,0);var normal=eye-line[i].C;if(normal.LengthSquared>1e-12)normal.Normalize();
   var side=Vector3D.CrossProduct(tangent,normal);if(side.LengthSquared>1e-12)side.Normalize();side*=line[i].W/2;var c=line[i].C;low=new(Math.Min(low.X,c.X),Math.Min(low.Y,c.Y),Math.Min(low.Z,c.Z));high=new(Math.Max(high.X,c.X),Math.Max(high.Y,c.Y),Math.Max(high.Z,c.Z));
   for(var k=0;k<2;k++)
   {
    var q=k==0?c-side:c+side;var o=(i*2+k)*F;double[] row=[q.X,q.Y,q.Z,tangent.X,tangent.Y,tangent.Z,normal.X,normal.Y,normal.Z,-1,along[i],k,i/(double)Math.Max(1,n-1),k,line[i].R,line[i].G,line[i].B,line[i].A,0,0,0,0];
    for(var j=0;j<F;j++)corners[o+j]=double.IsFinite(row[j])?(float)row[j]:0;
   }
   if(i+1<n){int a=i*2;int[] two=[a,a+1,a+3,a,a+3,a+2];two.CopyTo(triangles,i*6);}
  }
  var middle=low+(high-low)*.5;var reach=(high-low).Length/2+line.Max(x=>Math.Abs(x.W));
  return Placed(new(look,EffectLooks.Way.Trail,null,corners,triangles,ParticleNumbers(p,Matrix3D.Identity,emitter,middle,line[0].W/2,line[0].W,line[0].W,true),owner,reach,false),middle,reach,eye,kind,source);
 }
 // A mesh section's corners in the shader's order. The third axis of a corner points where v grows, which the texture coordinates themselves
 // say: exporters store the same sign for every corner.
 internal static float[] GameCorners(NativeVfx.MeshSection s)
 {
  const int F=EffectLooks.CornerFloats;var n=s.Positions.Length;var corners=new float[n*F];var sides=Handedness(s);
  for(var i=0;i<n;i++)
  {
   var o=i*F;var p=s.Positions[i];var t=s.Tangents is { } all?all[i]:new(1,0,0,1);var q=s.Normals[i];corners[o]=(float)p.X;corners[o+1]=(float)p.Y;corners[o+2]=(float)p.Z;corners[o+3]=t.X;corners[o+4]=t.Y;corners[o+5]=t.Z;corners[o+6]=(float)q.X;corners[o+7]=(float)q.Y;corners[o+8]=(float)q.Z;corners[o+9]=sides[i];
   void Uv(int at,System.Windows.Point[]? uv){if(uv is null||uv.Length!=n)return;corners[o+at]=(float)uv[i].X;corners[o+at+1]=(float)uv[i].Y;}Uv(10,s.Uvs);Uv(12,s.MoreUvs.ElementAtOrDefault(0));Uv(18,s.MoreUvs.ElementAtOrDefault(1));Uv(20,s.MoreUvs.ElementAtOrDefault(2));
   var c=s.Colors is { } colours?colours[i]:System.Numerics.Vector4.One;corners[o+14]=c.X;corners[o+15]=c.Y;corners[o+16]=c.Z;corners[o+17]=c.W;
  }
  for(var i=0;i<corners.Length;i++)if(!float.IsFinite(corners[i]))corners[i]=0;return corners;
 }
 internal static float[] Handedness(NativeVfx.MeshSection s)
 {
  var total=new double[s.Positions.Length];
  if(s.Tangents is { } tangents)for(var i=0;i+2<s.Indices.Length;i+=3)
  {
   int a=s.Indices[i],b=s.Indices[i+1],c=s.Indices[i+2];var e1=s.Positions[b]-s.Positions[a];var e2=s.Positions[c]-s.Positions[a];var d1=s.Uvs[b]-s.Uvs[a];var d2=s.Uvs[c]-s.Uvs[a];var turn=d1.X*d2.Y-d2.X*d1.Y;if(Math.Abs(turn)<1e-12)continue;
   var down=(e2*d1.X-e1*d2.X)/turn;foreach(var q in new[]{a,b,c})total[q]+=Vector3D.DotProduct(Vector3D.CrossProduct(s.Normals[q],new(tangents[q].X,tangents[q].Y,tangents[q].Z)),down);
  }
  return [..total.Select((t,i)=>t!=0?t>0?1f:-1f:s.Tangents is { } all&&all[i].W<0?-1f:1f)];
 }
}

internal sealed partial class NativeVfx
{
 internal sealed record TeamModuleColours(string Parameter,Vector3D Ally,Vector3D Enemy);
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Emitter,System.Runtime.CompilerServices.StrongBox<TeamModuleColours?>> teamModules=new();
 // The material number a team module writes and its two colours.
 internal static TeamModuleColours? TeamModule(Emitter e)=>teamModules.GetValue(e,x=>
 {
  foreach(var m in x.Modules)if(ModuleKind(m)=="ParticleModuleTeamColor"){var p=Props(m);Vector3D C(string n){var c=Field(p,n);return new(Num(c,"R",1),Num(c,"G",1),Num(c,"B",1));}return new(new(Text(p,"MaterialParameter")??"TeamColor",C("BaseColor"),C("DefaultEnemyColor")));}
  return new((TeamModuleColours?)null);
 }).Value;
}
