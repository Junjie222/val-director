using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 internal sealed record ShotEffectPart(float[] Vertices,int[] Indices,int Palette,string Kind,int EffectId,bool RecordedEndpoint,NativeMuzzlePresentation.Sprite? NativeSprite=null,Point3D? NativeAnchor=null,string NativePlacement="");
 internal const string ShotEffectEvidence=ShotEvents.Evidence+"; native source muzzle sprite subset when bundled, explicit cosmetic-base/accuracy/random/attachment reconstruction; native non-blood character-hit source sprites/curves when bundled (viewer/damage/random/material execution reconstructed), otherwise compact reconstructed player-hit mist; procedural tracers and object hit glints, no native blood simulation or reconstructed world hit decals";
 readonly Dictionary<int,GpuMesh> shotGpu=[];readonly Dictionary<int,GpuMaterial> shotMaterials=[];
 int shotFlashTexture,shotBodyTexture,shotTracerTexture;internal const int ShotFlashTextureSize=64;
 internal int LastShotMuzzlesDrawn {get;private set;}
 internal int LastShotTracersDrawn {get;private set;}
 internal int LastShotImpactsDrawn {get;private set;}
 internal int LastPovShotMuzzlesDrawn {get;private set;}
 internal IReadOnlyList<int> LastShotEffectIds {get;private set;}=[];
 static bool ShotEffectsEnabled=>(ShotEvents.Available||ReplayPacks.Active.SourceMap is not null)&&Environment.GetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF")!="1";
 // A single palette is shared by preview and tracing. Quantized fading keeps the trace
 // material identity set bounded during a long export, instead of adding a material each frame.
 GpuMaterial ShotMaterial(int palette)
 {
  if(shotMaterials.TryGetValue(palette,out var found))return found;
  var level=palette%8;var type=palette/8;var fade=(level+1)/8f;
  if(type<2)
  {
   if(shotFlashTexture==0){GL.ActiveTexture(TextureUnit.Texture0);shotFlashTexture=UploadBgra(ShotFlashTextureSize,ShotFlashTextureSize,ShotFlashTexturePixels());GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);ResetDrawState();}
   var flash=new GpuMaterial(shotFlashTexture,1,1,1,fade*(type==0?.9f:.72f),true,true,false,true,false);shotMaterials.Add(palette,flash);return flash;
  }
  if(type is 3 or 4)
  {
   if(shotBodyTexture==0){GL.ActiveTexture(TextureUnit.Texture0);shotBodyTexture=UploadBgra(ShotFlashTextureSize,ShotFlashTextureSize,ShotBodyTexturePixels());GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);ResetDrawState();}
   // A player hit is a faint translucent, scene-lit response. It is neither an
   // opaque red object nor a light source; the actual native blood art is not bundled.
   var hit=type==4?new GpuMaterial(shotBodyTexture,.42f,.055f,.035f,fade*.68f,false,true,false,true,false):new GpuMaterial(shotBodyTexture,.72f,.53f,.26f,fade*.52f,false,true,false,true,false);shotMaterials.Add(palette,hit);return hit;
  }
  if(type is 2 or 5 or 6)
  {
   if(shotTracerTexture==0){GL.ActiveTexture(TextureUnit.Texture0);shotTracerTexture=UploadBgra(ShotFlashTextureSize,ShotFlashTextureSize,ShotTracerTexturePixels());GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);ResetDrawState();}
   if(type==6)
   {
    // Subtle scene-lit translucent ballistic vapor / heat wake trailing behind the round.
    var smoke=new GpuMaterial(shotTracerTexture,.86f,.83f,.79f,fade*.24f,false,true,false,true,false);shotMaterials.Add(palette,smoke);return smoke;
   }
   // Additive HDR emissive bullet streak: type 5 = incandescent white-gold core, type 2 = golden-amber outer glow.
   // FxMode=5 (FxHdrCoverage) preserves HDR visibility in raster display mode instead of ACES-clamping below 1.0 before additive blend.
   var emit=type==5?new System.Numerics.Vector3(12.5f*fade,10.2f*fade,6.2f*fade):new System.Numerics.Vector3(5.2f*fade,2.5f*fade,.62f*fade);
   var streak=new GpuMaterial(shotTracerTexture,1,1,1,fade*(type==5?.96f:.86f),true,true,false,true,false){NativeParticle=true,NativeAdditive=true,NativeEmission=emit,FxMode=5};
   shotMaterials.Add(palette,streak);return streak;
  }
  var (r,g,b)=type switch{3=>(1f,.52f,.18f),_=>(1f,.22f,.08f)};
  var material=new GpuMaterial(whiteTexture,r*fade,g*fade,b*fade,1,true,false,false,false,false){OpaqueAlpha=true};shotMaterials.Add(palette,material);return material;
 }
 // Straight-alpha BGRA for the existing upload path. A small irregular radial plume
 // has a pale hot centre, orange shoulder and a fully transparent soft boundary.
 internal static byte[] ShotFlashTexturePixels()
 {
  var pixels=new byte[ShotFlashTextureSize*ShotFlashTextureSize*4];
  for(var y=0;y<ShotFlashTextureSize;y++)for(var x=0;x<ShotFlashTextureSize;x++)
  {
   var px=(x+.5)/ShotFlashTextureSize*2-1;var py=(y+.5)/ShotFlashTextureSize*2-1;var angle=Math.Atan2(py,px);var radius=Math.Sqrt(px*px+py*py)/(1+.06*Math.Cos(angle*5)+.035*Math.Sin(angle*9));var edge=Math.Clamp((1-radius)/.78,0,1);var alpha=edge*edge*(3-2*edge)*.95;var heat=Math.Exp(-radius*radius*10);var at=(y*ShotFlashTextureSize+x)*4;
   pixels[at]=(byte)Math.Round(255*(.035+.80*heat));pixels[at+1]=(byte)Math.Round(255*(.34+.64*heat));pixels[at+2]=255;pixels[at+3]=(byte)Math.Round(255*alpha);
  }
  // Zero the texture border explicitly, so filtered edges never form a square seam.
  for(var n=0;n<ShotFlashTextureSize;n++){pixels[n*4+3]=0;pixels[((ShotFlashTextureSize-1)*ShotFlashTextureSize+n)*4+3]=0;pixels[(n*ShotFlashTextureSize)*4+3]=0;pixels[(n*ShotFlashTextureSize+ShotFlashTextureSize-1)*4+3]=0;}return pixels;
 }
 internal static byte[] ShotBodyTexturePixels()
 {
  var pixels=new byte[ShotFlashTextureSize*ShotFlashTextureSize*4];
  for(var y=0;y<ShotFlashTextureSize;y++)for(var x=0;x<ShotFlashTextureSize;x++)
  {
   var px=(x+.5)/ShotFlashTextureSize*2-1;var py=(y+.5)/ShotFlashTextureSize*2-1;var angle=Math.Atan2(py,px);
   var radius=Math.Sqrt(px*px+py*py)/(1+.12*Math.Sin(angle*5)+.06*Math.Cos(angle*9));
   var edge=Math.Clamp((1-radius)/.88,0,1);var mottling=.78+.12*Math.Sin(px*23+py*11)*Math.Sin(py*19-px*7);var alpha=edge*edge*(3-2*edge)*mottling*.58;var at=(y*ShotFlashTextureSize+x)*4;
   pixels[at]=pixels[at+1]=pixels[at+2]=255;pixels[at+3]=(byte)Math.Round(255*alpha);
  }
  for(var n=0;n<ShotFlashTextureSize;n++){pixels[n*4+3]=0;pixels[((ShotFlashTextureSize-1)*ShotFlashTextureSize+n)*4+3]=0;pixels[(n*ShotFlashTextureSize)*4+3]=0;pixels[(n*ShotFlashTextureSize+ShotFlashTextureSize-1)*4+3]=0;}return pixels;
 }
 // Tapered ballistic tracer texture: u=0 (soft fading tail) -> u=1 (incandescent leading bullet head),
 // v=0..1 across width with smooth Gaussian radial glow and zeroed borders (no hard polygon edge).
 internal static byte[] ShotTracerTexturePixels()
 {
  var pixels=new byte[ShotFlashTextureSize*ShotFlashTextureSize*4];
  for(var y=0;y<ShotFlashTextureSize;y++)for(var x=0;x<ShotFlashTextureSize;x++)
  {
   var u=(x+.5)/ShotFlashTextureSize;
   var v=(y+.5)/ShotFlashTextureSize;
   var radial=Math.Abs(v*2-1);
   var edgeFade=Math.Clamp((1-radial)/.30,0,1);
   var across=Math.Exp(-radial*radial*5.8)*edgeFade*edgeFade*(3-2*edgeFade);
   double along;
   if(u<.84)
   {
    var t=u/.84;
    along=Math.Pow(t,2.15);
   }
   else
   {
    var t=(1-u)/.16;
    along=t*t*(3-2*t);
   }
   var headHeat=Math.Exp(-Math.Pow((u-.84)/.17,2))*Math.Exp(-radial*radial*4.0);
   var alpha=Math.Clamp(along*across,0,1);
   var r=1.0;
   var g=Math.Clamp(.58+.42*headHeat+.18*Math.Pow(u,1.2),0,1);
   var b=Math.Clamp(.16+.80*headHeat+.10*Math.Pow(u,2.0),0,1);
   var at=(y*ShotFlashTextureSize+x)*4;
   pixels[at]=(byte)Math.Round(255*b);
   pixels[at+1]=(byte)Math.Round(255*g);
   pixels[at+2]=(byte)Math.Round(255*r);
   pixels[at+3]=(byte)Math.Round(255*alpha);
  }
  for(var n=0;n<ShotFlashTextureSize;n++){pixels[n*4+3]=0;pixels[((ShotFlashTextureSize-1)*ShotFlashTextureSize+n)*4+3]=0;pixels[(n*ShotFlashTextureSize)*4+3]=0;pixels[(n*ShotFlashTextureSize+ShotFlashTextureSize-1)*4+3]=0;}
  return pixels;
 }
 static int ShotPalette(int type,double fade)=>type*8+Math.Clamp((int)Math.Ceiling(Math.Clamp(fade,0,1)*8)-1,0,7);
 sealed class ShotMeshBuilder
 {
  readonly List<float> vertices=[];readonly List<int> indices=[];
  internal void Triangle(Point3D a,Point3D b,Point3D c)
  {
   var n=Vector3D.CrossProduct(b-a,c-a);if(n.LengthSquared<1e-12)return;n.Normalize();var start=vertices.Count/12;
   foreach(var p in new[]{a,b,c})vertices.AddRange([(float)p.X,(float)p.Y,(float)p.Z,(float)n.X,(float)n.Y,(float)n.Z,0,0,0,0,0,-1]);indices.AddRange([start,start+1,start+2]);
  }
  internal void Tube(Point3D a,Point3D b,double radius,int sides=5)
  {
   var d=b-a;if(d.LengthSquared<1e-8)return;d.Normalize();var side=Vector3D.CrossProduct(d,Math.Abs(d.Z)>.9?new(0,1,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(side,d);
   for(var k=0;k<sides;k++){var a0=2*Math.PI*k/sides;var a1=2*Math.PI*(k+1)/sides;var q0=(side*Math.Cos(a0)+up*Math.Sin(a0))*radius;var q1=(side*Math.Cos(a1)+up*Math.Sin(a1))*radius;Triangle(a+q0,b+q0,b+q1);Triangle(a+q0,b+q1,a+q1);Triangle(a,a+q1,a+q0);Triangle(b,b+q0,b+q1);}
  }
  internal void Flame(Point3D muzzle,Vector3D direction,double length,double radius,int seed)
  {
   var side=Vector3D.CrossProduct(direction,Math.Abs(direction.Z)>.9?new(0,1,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(side,direction);var start=muzzle-direction*1.5;var mid=muzzle+direction*(length*.22);var tip=muzzle+direction*length;var rotation=(seed%17)*.37;
   for(var k=0;k<6;k++){var a=rotation+k*Math.PI/3;var b=rotation+(k+1)*Math.PI/3;var r0=(side*Math.Cos(a)+up*Math.Sin(a))*radius;var r1=(side*Math.Cos(b)+up*Math.Sin(b))*radius;Triangle(start,mid+r1,mid+r0);Triangle(mid+r0,mid+r1,tip);}
  }
  void Quad(Point3D a,Point3D b,Point3D c,Point3D d)
  {
   var n=Vector3D.CrossProduct(b-a,c-a);if(n.LengthSquared<1e-12)return;n.Normalize();var start=vertices.Count/12;
   void Add(Point3D p,float u,float v)=>vertices.AddRange([(float)p.X,(float)p.Y,(float)p.Z,(float)n.X,(float)n.Y,(float)n.Z,u,v,0,0,0,-1]);Add(a,0,1);Add(b,1,1);Add(c,1,0);Add(d,0,0);indices.AddRange([start,start+1,start+2,start,start+2,start+3]);
  }
  internal void Flash(Point3D muzzle,Vector3D direction,double length,double radius,int seed,Point3D eye)
  {
   var side=Vector3D.CrossProduct(direction,Math.Abs(direction.Z)>.9?new(0,1,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(side,direction);var rotation=(seed%17)*.37;var axis=side*Math.Cos(rotation)+up*Math.Sin(rotation);var other=Vector3D.CrossProduct(direction,axis);var start=muzzle-direction*(length*.05);var end=muzzle+direction*length;
   // Crossed axial cards supply the side-view flame. The eye-facing cap supplies
   // the hot muzzle bloom when looking along the barrel, without a polygon rim.
   foreach(var width in new[]{axis*radius,other*radius})Quad(start-width,end-width,end+width,start+width);
   var center=muzzle+direction*(length*.2);var view=center-eye;if(view.LengthSquared<1e-8)view=direction;view.Normalize();var right=Vector3D.CrossProduct(view,Math.Abs(view.Z)>.9?new(0,1,0):new(0,0,1));right.Normalize();var vertical=Vector3D.CrossProduct(right,view);right*=radius*.85;vertical*=radius*.85;Quad(center-right-vertical,center+right-vertical,center+right+vertical,center-right+vertical);
  }
  internal void SoftParticle(Point3D center,Point3D eye,Vector3D axis,double width,double length)
  {
   var view=eye-center;if(view.LengthSquared<1e-12)view=new(1,0,0);view.Normalize();var vertical=axis-view*Vector3D.DotProduct(axis,view);
   if(vertical.LengthSquared<1e-10)vertical=Vector3D.CrossProduct(view,Math.Abs(view.Z)>.9?new(0,1,0):new(0,0,1));vertical.Normalize();var right=Vector3D.CrossProduct(view,vertical);right.Normalize();right*=width*.5;vertical*=length*.5;
   Quad(center-right-vertical,center+right-vertical,center+right+vertical,center-right+vertical);
  }
  // Camera-facing UV-mapped tapered streak ribbon (u=0 at tail, u=1 at leading nose) with a gentle cross-fin at grazing view angles.
  internal void TracerRibbon(Point3D tail,Point3D head,Point3D eye,double halfWidth)
  {
   var dir=head-tail;if(dir.LengthSquared<1e-6)return;dir.Normalize();
   var mid=new Point3D((tail.X+head.X)*.5,(tail.Y+head.Y)*.5,(tail.Z+head.Z)*.5);
   var toEye=eye-mid;if(toEye.LengthSquared<1e-8)toEye=new(0,0,1);toEye.Normalize();
   var side=Vector3D.CrossProduct(dir,toEye);
   if(side.LengthSquared<1e-6)side=Vector3D.CrossProduct(dir,Math.Abs(dir.Z)>.9?new(0,1,0):new(0,0,1));
   side.Normalize();
   var w=side*halfWidth;
   Quad(tail-w,head-w,head+w,tail+w);
   // Add an orthogonal fin when viewed closely along the barrel axis so the streak keeps volume instead of thinning out.
   if(Math.Abs(Vector3D.DotProduct(dir,toEye))>.72)
   {
    var fin=Vector3D.CrossProduct(dir,side)*halfWidth;
    Quad(tail-fin,head-fin,head+fin,tail+fin);
   }
  }
  internal ShotEffectPart Part(int palette,string kind,int id,bool recorded=true)=>new(vertices.ToArray(),indices.ToArray(),palette,kind,id,recorded);
 }
 internal static bool ShotHasCoverage(ShotEvents.Shot shot,long timeMs,MatchData match)
 {
  var code=GeneralPovWeapon.EquipmentCode(shot.Weapon);
  if(code=="Melee")return false;
  if(code is null)
  {
   var chamberGun=shot.Weapon is "Headhunter" or "Tour de Force" or "TourDeForce"||shot.Weapon.Contains("Deadeye_Q",StringComparison.OrdinalIgnoreCase)||shot.Weapon.Contains("Deadeye_X",StringComparison.OrdinalIgnoreCase);
   if(!chamberGun)return false;
   return match.Sample(shot.Shooter,shot.TimeMs) is {Alive:true};
  }
  return match.Sample(shot.Shooter,shot.TimeMs) is {Alive:true}&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(shot.Shooter,shot.TimeMs))==code;
 }
 internal static Point3D InferredWorldMuzzle(ShotEvents.Shot shot)
 {
  var right=Vector3D.CrossProduct(shot.Direction,new(0,0,1));if(right.LengthSquared<.01)right=new(0,-1,0);right.Normalize();
  return shot.OriginCm+shot.Direction*60+right*17-new Vector3D(0,0,17);
 }
 internal static Point3D ShotTracerPoint(ShotEvents.BulletPath path,Point3D muzzle,double distanceAlongCm)
 {
  var delta=path.EndCm-path.StartCm;var distance=delta.Length;if(distance<1e-8)return path.EndCm;var d=Math.Clamp(distanceAlongCm,0,distance);if(d>=distance)return path.EndCm;
  return path.StartCm+delta*(d/distance)+(muzzle-path.StartCm)*Math.Max(0,1-d/Math.Min(220,distance));
 }
 // These CPU geometry builders contain no GL calls. Source origins and impact points
 // stay in native world centimetres; inferred miss endpoints never create impact sparks.
 internal static IReadOnlyList<ShotEffectPart> WorldShotGeometry(ReplayFrame frame,ShotEvents events,MatchData match,Func<int,long,Point3D?>? muzzleAt=null)
 {
  var parts=new List<ShotEffectPart>();
  var muzzles=NativeMuzzlePresentation.Available?NativeMuzzlePresentation.LoadBundled():null;if(muzzles is not null)parts.AddRange(NativeWorldMuzzleGeometry(frame,events,match,muzzleAt));
  var nativeHits=NativeHitPresentation.Available;if(nativeHits)parts.AddRange(NativeWorldHitGeometry(frame,events,match));
  foreach(var shot in events.ActiveAt(frame.TimeMs))
  {
   if(!ShotHasCoverage(shot,frame.TimeMs,match))continue;var own=shot.ShooterGuid==frame.PovBodyGuid;var muzzle=(!own?muzzleAt?.Invoke(shot.ShooterGuid,frame.TimeMs):null)??InferredWorldMuzzle(shot);var attachedWeapon=GeneralPovWeapon.EquipmentCode(match.EquipmentAt(shot.Shooter,frame.TimeMs))==GeneralPovWeapon.EquipmentCode(shot.Weapon);
   if(muzzles?.Covers(shot.EffectId)!=true&&!own&&attachedWeapon&&ShotEvents.Phase(shot,frame.TimeMs,ShotEvents.MuzzleDurationMs) is >=0 and var flash)
   {
    var strength=1-flash;var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);var outer=new ShotMeshBuilder();outer.Flash(muzzle,shot.Direction,26*(.7+.3*strength),7*(.55+.45*strength),shot.EffectId,eye);parts.Add(outer.Part(ShotPalette(1,strength),"muzzle",shot.EffectId));
    var core=new ShotMeshBuilder();core.Flash(muzzle,shot.Direction,15,3.1,shot.EffectId,eye);parts.Add(core.Part(ShotPalette(0,strength),"muzzle-core",shot.EffectId));
   }
   if(ShotEvents.Phase(shot,frame.TimeMs,ShotEvents.TracerDurationMs) is >=0 and var tracer)
   {
    var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
    var walls=WorldRays.Current;
    foreach(var rawPath in ShotEvents.GetPaths(shot))
    {
     var path=rawPath;
     if(!path.RecordedEndpoint&&walls is not null&&walls.Wall(path.StartCm,path.Direction,ShotEvents.InferredRangeCm) is { } wallHit)
      path=path with{EndCm=path.StartCm+path.Direction*wallHit.Distance};
     var delta=path.EndCm-path.StartCm;var distance=delta.Length;if(distance<35)continue;
     // Advance smoothly across the clipped flight distance so short/mid wall shots stay visible across frames instead of tunneling behind walls.
     var lead=Math.Min(distance,Math.Max(140,distance*(.16+tracer*1.35)));
     var tail=Math.Max(own?45:25,lead-Math.Min(650,Math.Max(180,distance*.55)));
     if(lead<=tail+1)continue;
     var pTail=ShotTracerPoint(path,muzzle,tail);var pHead=ShotTracerPoint(path,muzzle,lead);
     var viewDist=Math.Max(100,(new Point3D((pTail.X+pHead.X)*.5,(pTail.Y+pHead.Y)*.5,(pTail.Z+pHead.Z)*.5)-eye).Length);
     var coreHalfW=Math.Clamp(1.1+viewDist*.0011,1.1,3.6);
     var haloHalfW=coreHalfW*2.2;
     var fade=Math.Pow(1-tracer,.7);
     var halo=new ShotMeshBuilder();halo.TracerRibbon(pTail,pHead,eye,haloHalfW);parts.Add(halo.Part(ShotPalette(2,fade),"tracer",shot.EffectId,path.RecordedEndpoint));
     var core=new ShotMeshBuilder();core.TracerRibbon(pTail,pHead,eye,coreHalfW);parts.Add(core.Part(ShotPalette(5,fade),"tracer-core",shot.EffectId,path.RecordedEndpoint));
    }
   }
   foreach(var impact in shot.Impacts)
   {
    if(impact.VictimPlayer>=0)
    {
     if(nativeHits||frame.HidesPlayer(impact.VictimPlayer))continue;
     var bodyPhase=ShotEvents.Phase(shot,frame.TimeMs,impact.Killed?ShotEvents.BodyKillImpactDurationMs:ShotEvents.BodyImpactDurationMs);if(bodyPhase<0)continue;
     var mist=new ShotMeshBuilder();var n=impact.Normal;var side=Vector3D.CrossProduct(n,Math.Abs(n.Z)>.9?new(0,1,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(side,n);var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);var center=ShotEvents.OnBody(impact,shot.TimeMs,(player,time)=>match.Sample(player,time)?.NativeRootCm)+n*.8;
     // Damage locations are recorded. Directional droplets and their random phase
     // are restrained reconstruction: no enlarged death fireball or opaque star.
     mist.SoftParticle(center+n*(bodyPhase*2),eye,up,3.5+bodyPhase*2,4+bodyPhase*2);
     for(var k=0;k<4;k++){var angle=k*Math.PI*.5+shot.EffectId*.23;var radial=side*Math.Cos(angle)+up*Math.Sin(angle);var direction=n*.6+radial*.8;var p=center+direction*(bodyPhase*8)+new Vector3D(0,0,-bodyPhase*bodyPhase*2);mist.SoftParticle(p,eye,direction,1.1-bodyPhase*.35,2.6-bodyPhase*.8);}
     parts.Add(mist.Part(ShotPalette(4,Math.Pow(1-bodyPhase,1.3)),impact.Killed?"kill-impact":"impact",shot.EffectId));continue;
    }
    var phase=ShotEvents.Phase(shot,frame.TimeMs,ShotEvents.ObjectImpactDurationMs);if(phase<0)continue;
    var spark=new ShotMeshBuilder();var normal=impact.Normal;var tangent=Vector3D.CrossProduct(normal,Math.Abs(normal.Z)>.9?new(0,1,0):new(0,0,1));tangent.Normalize();var bitangent=Vector3D.CrossProduct(tangent,normal);var objectCenter=impact.PointCm+normal*.3;var objectEye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
    // Shield/object hits can be centimetres from the POV eye. A large opaque
    // star there covers the subject; retain only three tiny, soft contact glints.
    for(var k=0;k<3;k++){var angle=k*Math.PI*2/3+shot.EffectId*.23;var radial=tangent*Math.Cos(angle)+bitangent*Math.Sin(angle);spark.SoftParticle(objectCenter+radial*(phase*1.4),objectEye,radial,.45,1.7-phase*.6);}
    parts.Add(spark.Part(ShotPalette(3,1-phase),"impact",shot.EffectId));
   }
  }
  return parts;
 }
 internal static Point3D InferredPovMuzzle(Model3D weaponRoot)
 {
  // Fallback only. Animated POV rigs provide their decoded muzzle socket separately.
  // The foremost mesh cross-section avoids using a bounds centre (often between hands).
  var points=new List<Point3D>();void Add(Model3D node,Transform3D outer)
  {var transform=new Transform3DGroup();transform.Children.Add(node.Transform);transform.Children.Add(outer);if(node is GeometryModel3D{Geometry:MeshGeometry3D mesh})foreach(var p in mesh.Positions)points.Add(transform.Transform(p));else if(node is Model3DGroup group)foreach(var child in group.Children)Add(child,transform);}
  Add(weaponRoot,Transform3D.Identity);if(points.Count==0)return new(65,-14,-13);var max=points.Max(p=>p.X);var front=points.Where(p=>p.X>=max-1.5).ToArray();return new(max,front.Average(p=>p.Y),front.Average(p=>p.Z));
 }
 internal static IReadOnlyList<ShotEffectPart> PovShotGeometry(ReplayFrame frame,Model3D? weaponRoot,ShotEvents events,MatchData match,Point3D? muzzleSocket=null)
 {
  if(weaponRoot is null||!frame.FirstPersonWeapon||frame.Pov==PovKind.None)return [];
  if(frame.ActorView is { } actor)
  {
   if(actor.RecentShots.Length==0||GeneralPovWeapon.EquipmentCode(frame.Equipment) is null or "Melee")return [];
   var latest=actor.RecentShots[^1];var age=frame.TimeMs-latest;if(age<0||age>=ShotEvents.MuzzleDurationMs)return [];
   var actorPhase=(double)age/ShotEvents.MuzzleDurationMs;var actorMuzzle=muzzleSocket??GeneralPovWeapon.MuzzleFor(weaponRoot)??InferredPovMuzzle(weaponRoot);var dir=new Vector3D(1,0,0);var seed=(int)(latest&0x7fffffff);
   var aOuter=new ShotMeshBuilder();aOuter.Flash(actorMuzzle,dir,21,5.3,seed,new(0,0,0));var aCore=new ShotMeshBuilder();aCore.Flash(actorMuzzle,dir,12,2.6,seed,new(0,0,0));
   return [aOuter.Part(ShotPalette(1,1-actorPhase),"pov-muzzle",-100001,false),aCore.Part(ShotPalette(0,1-actorPhase),"pov-muzzle-core",-100002,false)];
  }
  if(frame.PovCharacterGuid<=0)return [];
  var native=NativeMuzzlePresentation.Available?NativePovMuzzleGeometry(frame,weaponRoot,events,match,muzzleSocket):[];
  var shot=events.LastForGuid(frame.PovCharacterGuid,frame.TimeMs,ShotEvents.MuzzleDurationMs);if(shot is null||!ShotHasCoverage(shot,frame.TimeMs,match)||GeneralPovWeapon.EquipmentCode(frame.Equipment)!=GeneralPovWeapon.EquipmentCode(shot.Weapon)||NativeMuzzlePresentation.Available&&NativeMuzzlePresentation.LoadBundled().Covers(shot.EffectId))return native;
  var phase=ShotEvents.Phase(shot,frame.TimeMs,ShotEvents.MuzzleDurationMs);var muzzle=muzzleSocket??GeneralPovWeapon.MuzzleFor(weaponRoot)??InferredPovMuzzle(weaponRoot);var direction=new Vector3D(1,0,0);var outer=new ShotMeshBuilder();outer.Flash(muzzle,direction,21,5.3,shot.EffectId,new(0,0,0));var core=new ShotMeshBuilder();core.Flash(muzzle,direction,12,2.6,shot.EffectId,new(0,0,0));
  return [..native,outer.Part(ShotPalette(1,1-phase),"pov-muzzle",shot.EffectId),core.Part(ShotPalette(0,1-phase),"pov-muzzle-core",shot.EffectId)];
 }
 GpuMesh ShotMesh(ShotEffectPart part)
 {
  if(part.NativeSprite is not null)return NativeMuzzleMesh(part);
  if(!shotGpu.TryGetValue(part.Palette,out var mesh))
  {var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);Attributes();GL.BindVertexArray(0);mesh=new(vao,vbo,ebo,0,ShotMaterial(part.Palette),true,new(0,0,0,0,0,0,true));shotGpu.Add(part.Palette,mesh);}
  GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.StreamDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StreamDraw);GL.BindVertexArray(0);return mesh with{Indices=part.Indices.Length};
 }
 void DrawShotParts(IReadOnlyList<ShotEffectPart> parts)
 {
  if(parts.Count==0)return;var blend=CaptureBlendState();GL.UseProgram(program);SetLayerGroup(LayerEffects);GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.Enable(EnableCap.Blend);GL.BlendEquation(BlendEquationMode.FuncAdd);ResetDrawState();var wasTranslucent=translucentPass;translucentPass=true;
  try{foreach(var part in parts)DrawMesh(ShotMesh(part));}finally{translucentPass=wasTranslucent;GL.DepthMask(true);blend.Restore();ResetDrawState();}
 }
 internal void DrawShotEffects(ReplayFrame frame)
 {
  LastShotMuzzlesDrawn=LastShotTracersDrawn=LastShotImpactsDrawn=0;LastShotEffectIds=[];if(!ShotEffectsEnabled||!EffectSwitches.MuzzleOn&&!EffectSwitches.TracersOn&&!EffectSwitches.ImpactsOn)return;
  Func<int,long,Point3D?>? muzzleAt=recordedPlayers is { } players?players.MuzzleAt:null;var parts=SwitchedShotParts([..WorldShotGeometry(frame,frame.Shots(ShotEvents.LoadBundled()),MatchData.LoadBundled(),muzzleAt),..ActorShotGeometry(frame)]);LastShotMuzzlesDrawn=parts.Count(p=>p.Kind=="muzzle");LastShotTracersDrawn=parts.Count(p=>p.Kind=="tracer");LastShotImpactsDrawn=parts.Count(p=>p.Kind is "impact" or "kill-impact");LastShotEffectIds=parts.Select(p=>p.EffectId).Distinct().ToArray();DrawShotParts(parts);
 }
 internal void DrawPovShotEffects(ReplayFrame frame,double horizontalFov,int width,int height,Model3D? weaponRoot)
 {
  LastPovShotMuzzlesDrawn=0;if(!ShotEffectsEnabled||!EffectSwitches.MuzzleOn)return;var parts=SwitchedShotParts(PovShotGeometry(frame,weaponRoot,frame.Shots(ShotEvents.LoadBundled()),MatchData.LoadBundled()));LastPovShotMuzzlesDrawn=parts.Count(p=>p.Kind=="pov-muzzle");if(parts.Count==0)return;
  var tanH=(float)Math.Tan(horizontalFov*Math.PI/360);GL.UseProgram(program);GL.Uniform3(eyeLoc,0f,0f,0f);GL.Uniform3(forwardLoc,1f,0f,0f);GL.Uniform3(rightLoc,0f,-1f,0f);GL.Uniform3(upLoc,0f,0f,1f);GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanH*height/width);GL.Uniform1(nearLoc,.05f);GL.Uniform1(farLoc,1000f);GL.Uniform1(mShadowsLoc,0);GL.Uniform1(fogLoc,0);GL.Uniform1(iblLoc,0);GL.Uniform1(lightmapsLoc,0);DrawShotParts(parts);
 }
 List<(float[],int[],GpuMaterial,bool)> ShotTraceParts(ReplayFrame frame,Model3D? viewmodelRoot,double viewmodelFov)
 {
  var parts=new List<(float[],int[],GpuMaterial,bool)>();if(!ShotEffectsEnabled||!EffectSwitches.MuzzleOn&&!EffectSwitches.TracersOn&&!EffectSwitches.ImpactsOn)return parts;var events=frame.Shots(ShotEvents.LoadBundled());var match=MatchData.LoadBundled();
  void Add(ShotEffectPart part,bool pov)
  {
   var source=part.Vertices;var v=new float[source.Length];var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var scale=Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Tan(viewmodelFov*Math.PI/360);
   for(var k=0;k<v.Length;k+=12)
   {
    var p=new Point3D(source[k],source[k+1],source[k+2]);var n=new Vector3D(source[k+3],source[k+4],source[k+5]);if(pov){var offset=basis.Forward*p.X-right*(p.Y*scale)+basis.Up*(p.Z*scale);p=new(frame.Camera.X+offset.X,frame.Camera.Y+offset.Y,frame.Camera.Z+offset.Z);n=basis.Forward*n.X-right*(n.Y/scale)+basis.Up*(n.Z/scale);n.Normalize();}
    v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=source[k+6];v[k+4]=(float)n.X;v[k+5]=(float)n.Y;v[k+6]=(float)n.Z;v[k+7]=source[k+7];v[k+8]=source[k+8];v[k+9]=source[k+9];v[k+10]=source[k+10];v[k+11]=-1;
   }
   parts.Add((v,part.Indices,part.NativeSprite is null?ShotMaterial(part.Palette):NativeMuzzleMaterial(part.NativeSprite),true));
  }
  Func<int,long,Point3D?>? muzzleAt=recordedPlayers is { } players?players.MuzzleAt:null;foreach(var part in SwitchedShotParts([..WorldShotGeometry(frame,events,match,muzzleAt),..ActorShotGeometry(frame)]))Add(part,false);if(EffectSwitches.MuzzleOn&&viewmodelRoot is not null&&Environment.GetEnvironmentVariable("MVM_TRACE_VIEWMODEL_OFF")!="1")foreach(var part in SwitchedShotParts(PovShotGeometry(frame,viewmodelRoot,events,match)))Add(part,true);return parts;
 }
 // Project effect switches (EffectSwitches.cs): drop switched-off families, scale the rest. Default switches return the input.
 internal static IReadOnlyList<ShotEffectPart> SwitchedShotParts(IReadOnlyList<ShotEffectPart> parts)
 {
  var s=EffectSwitches.Drawn;if(s.Muzzle.IsDefault&&s.Tracers.IsDefault&&s.Impacts.IsDefault)return parts;var result=new List<ShotEffectPart>(parts.Count);
  foreach(var p in parts)
  {
   var sw=EffectSwitches.ForShot(p.Kind);if(!sw.Visible)continue;if(sw.Strength==1){result.Add(p);continue;}
   if(p.NativeSprite is { } sprite)
   {
    var additive=sprite.Surface.NativeBlend.Contains("Additive",StringComparison.Ordinal);var gain=additive?sw.Strength:Math.Max(1,sw.Strength);
    result.Add(p with{NativeSprite=sprite with{Alpha=additive?sprite.Alpha:Math.Clamp(sprite.Alpha*Math.Min(1,sw.Strength),0,1),Red=sprite.Red*gain,Green=sprite.Green*gain,Blue=sprite.Blue*gain}});continue;
   }
   var fade=(p.Palette%8+1)/8d*sw.Strength;if(fade<1/16d)continue;result.Add(p with{Palette=ShotPalette(p.Palette/8,fade)});
  }
  return result;
 }
 internal const double ActorTracerSpeedCmPerSec=26000;
 internal const long ActorTracerVaporDurationMs=185;
 internal static void AddRealisticActorTracer(List<ShotEffectPart> parts,Point3D muzzle,Point3D start,Point3D end,Point3D eye,long ageMs,int effectId,bool recordedEndpoint,bool hasImpact,Vector3D? impactNormal)
 {
  var delta=end-start;var distance=delta.Length;if(distance<8||ageMs<0||ageMs>=ActorTracerVaporDurationMs)return;
  var dir=delta/distance;
  var path=new ShotEvents.BulletPath(0,start,end,dir,recordedEndpoint,[]);
  var ageSec=ageMs/1000d;
  var flightMs=Math.Max(12,distance/ActorTracerSpeedCmPerSec*1000d);
  // 1) Fast-moving incandescent hot core + warm golden-amber outer glow ribbon.
  var streakLen=Math.Clamp(distance*.38,170,460);
  var headDist=Math.Min(distance,Math.Max(95,ageSec*ActorTracerSpeedCmPerSec+95));
  var rawTailDist=ageSec*ActorTracerSpeedCmPerSec-streakLen+95;
  var tailDist=Math.Clamp(rawTailDist,18,distance);
  if(headDist>tailDist+8&&rawTailDist<distance)
  {
   var pTail=ShotTracerPoint(path,muzzle,tailDist);
   var pHead=ShotTracerPoint(path,muzzle,headDist);
   var mid=new Point3D((pTail.X+pHead.X)*.5,(pTail.Y+pHead.Y)*.5,(pTail.Z+pHead.Z)*.5);
   var viewDist=Math.Max(80,(mid-eye).Length);
   var coreHalfW=Math.Clamp(.38+viewDist*.00048,.38,1.35);
   var haloHalfW=coreHalfW*3.0;
   var life=1-Math.Clamp(ageMs/Math.Max(65,flightMs+38),0,1);
   var intensity=Math.Pow(life,.55);
   if(intensity>.05)
   {
    var halo=new ShotMeshBuilder();halo.TracerRibbon(pTail,pHead,eye,haloHalfW);parts.Add(halo.Part(ShotPalette(2,intensity),"tracer",effectId,recordedEndpoint));
    var core=new ShotMeshBuilder();core.TracerRibbon(pTail,pHead,eye,coreHalfW);parts.Add(core.Part(ShotPalette(5,Math.Min(1,intensity*1.12)),"tracer",effectId,recordedEndpoint));
   }
  }
  // 2) Subtle lingering ballistic heat/smoke vapor trail along the fired path.
  var vaporPhase=(double)ageMs/ActorTracerVaporDurationMs;
  if(vaporPhase<.95&&headDist>45)
  {
   var vaporFade=Math.Pow(1-vaporPhase,1.45);
   var vTail=ShotTracerPoint(path,muzzle,Math.Min(headDist*.25,110));
   var vHead=ShotTracerPoint(path,muzzle,headDist);
   var vMid=new Point3D((vTail.X+vHead.X)*.5,(vTail.Y+vHead.Y)*.5,(vTail.Z+vHead.Z)*.5);
   var vDist=Math.Max(100,(vMid-eye).Length);
   var smokeW=Math.Clamp(1.3+vaporPhase*1.8+vDist*.0005,1.3,4.2);
   var smoke=new ShotMeshBuilder();smoke.TracerRibbon(vTail,vHead,eye,smokeW);parts.Add(smoke.Part(ShotPalette(6,vaporFade),"tracer",effectId,recordedEndpoint));
  }
  // 3) Timed ricochet sparks + contact flash once the round reaches the hit surface.
  if(hasImpact)
  {
   var impactDelayMs=Math.Min(70,(long)Math.Round(distance/ActorTracerSpeedCmPerSec*1000d));
   var impactAge=ageMs-impactDelayMs;
   if(impactAge>=0&&impactAge<110)
   {
    var phase=(double)impactAge/110d;
    var normal=impactNormal??(-dir);if(normal.LengthSquared<1e-8)normal=-dir;normal.Normalize();
    var tangent=Vector3D.CrossProduct(normal,Math.Abs(normal.Z)>.9?new(0,1,0):new(0,0,1));tangent.Normalize();
    var bitangent=Vector3D.CrossProduct(tangent,normal);
    var centre=end+normal*.6;
    if(phase<.45)
    {
     var flash=new ShotMeshBuilder();flash.SoftParticle(centre,eye,normal,3.2*(1-phase*1.6),3.2*(1-phase*1.6));
     parts.Add(flash.Part(ShotPalette(0,1-phase*2.1),"impact",effectId,recordedEndpoint));
    }
    var spark=new ShotMeshBuilder();
    for(var k=0;k<5;k++)
    {
     var angle=k*Math.PI*2/5+(effectId&31)*.37;
     var spread=.42+(k%2)*.35;
     var radial=normal*(.55+.35*(k%2))+(tangent*Math.Cos(angle)+bitangent*Math.Sin(angle))*spread;
     radial.Normalize();
     var travel=phase*14*(.75+(k%3)*.22);
     var gravity=new Vector3D(0,0,-phase*phase*5.5);
     var tailP=centre+radial*(travel*.45)+gravity*.5;
     var headP=centre+radial*travel+gravity;
     spark.TracerRibbon(tailP,headP,eye,.45*(1-phase*.6));
    }
    parts.Add(spark.Part(ShotPalette(2,Math.Pow(1-phase,1.1)),"impact",effectId,recordedEndpoint));
   }
  }
 }
 internal void DisposeShotEffects()
 {DisposeNativeMuzzles();DisposeNativeVfx();foreach(var mesh in shotGpu.Values){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);}shotGpu.Clear();shotMaterials.Clear();if(shotFlashTexture!=0){GL.DeleteTexture(shotFlashTexture);shotFlashTexture=0;}if(shotBodyTexture!=0){GL.DeleteTexture(shotBodyTexture);shotBodyTexture=0;}if(shotTracerTexture!=0){GL.DeleteTexture(shotTracerTexture);shotTracerTexture=0;}}
}
