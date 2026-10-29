using OpenTK.Graphics.OpenGL4;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 readonly Dictionary<string,int> nativeMuzzleTextures=new(StringComparer.Ordinal);
 readonly Dictionary<string,GpuMesh> nativeMuzzleMeshes=new(StringComparer.Ordinal);
 internal const string NativeMuzzleGpuEvidence="Native source sprite/burst/module subset; raw source HDR color, sizes, lifetimes, atlas modes, pivots and axis locks; native named POV socket basis where present. POV world-space particles retain the recorded birth camera and sampled birth socket; world gun basis and particle execution remain reconstructed. Native GreyTransmittance/LUT/full Cascade execution is not reproduced.";
 // Smooth View: a smoothed POV frame (AimCamera set) anchors world-space muzzle particles to the view shown at their birth, so they leave
 // the drawn gun. Set by the studio; unused for unsmoothed frames.
 internal static Func<ReplayFrame,ReplayFrame>? PovViewFilter{get;set;}
 internal static bool NativeMuzzlesEnabled=>NativeMuzzlePresentation.Available&&Environment.GetEnvironmentVariable("MVM_NATIVE_MUZZLES_OFF")!="1";
 readonly record struct MuzzleBasis(Vector3D Forward,Vector3D Right,Vector3D Up)
 {
  internal Vector3D Map(Point3D p)=>Forward*p.X-Right*p.Y+Up*p.Z;
  internal Vector3D Map(Vector3D p)=>Forward*p.X-Right*p.Y+Up*p.Z;
 }
 static MuzzleBasis MuzzleAxes(Vector3D forward)
 {if(forward.LengthSquared<1e-12)forward=new(1,0,0);forward.Normalize();var right=Vector3D.CrossProduct(forward,Math.Abs(forward.Z)>.99?new(0,1,0):new(0,0,1));right.Normalize();var up=Vector3D.CrossProduct(right,forward);up.Normalize();return new(forward,right,up);}
 static Point3D InPov(Point3D world,ReplayFrame frame)
 {var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var delta=world-new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);return new(Vector3D.DotProduct(delta,basis.Forward),-Vector3D.DotProduct(delta,right),Vector3D.DotProduct(delta,basis.Up));}
 static MuzzleBasis InPov(MuzzleBasis world,ReplayFrame frame)
 {var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();Vector3D Convert(Vector3D v)=>new(Vector3D.DotProduct(v,basis.Forward),-Vector3D.DotProduct(v,right),Vector3D.DotProduct(v,basis.Up));return new(Convert(world.Forward),Convert(world.Right),Convert(world.Up));}
 internal static long NativeParticleBirthMs(long shotMs,long nowMs,double particleAgeSeconds)=>shotMs+(long)Math.Round(((nowMs-shotMs)/1000d-particleAgeSeconds)*1000d);
 static ReplayFrame NativeShotFrame(ReplayFrame current,ShotEvents.Shot shot,MatchData match,long timeMs,CameraPose camera)
  =>current with{TimeMs=timeMs,Camera=camera,RecordedPovCamera=camera,Equipment=match.EquipmentAt(shot.Shooter,timeMs)??shot.Weapon,Pov=match.PovKindAt(shot.Shooter,timeMs),Player=shot.Shooter,PovCharacterGuid=shot.ShooterGuid,FirstPersonWeapon=true,AnimationRule=GeneralPovWeapon.Rule};
 internal static NativeMuzzleProfiles.Perspective NativeShotPerspective(ReplayFrame current,ShotEvents.Shot shot,MatchData match)
 {
  var raw=match.PovCamera(shot.Shooter,shot.TimeMs,current.RecordedPovCamera?.Fov??103)??current.RecordedPovCamera??current.Camera;
  return GeneralPovWeapon.AdsSelector?.Invoke(NativeShotFrame(current,shot,match,shot.TimeMs,raw)) is >0?NativeMuzzleProfiles.Perspective.FirstPersonZoomed:NativeMuzzleProfiles.Perspective.FirstPerson;
 }
 static ShotEffectPart? NativeMuzzleQuad(NativeMuzzlePresentation.Sprite sprite,int effectId,string kind,Point3D anchor,MuzzleBasis emitter,Point3D eye,string placement,MuzzleBasis? worldAxisBasis=null)
 {return NativeSpriteQuad(sprite,effectId,kind,anchor,emitter,eye,placement,worldAxisBasis,null);}
 // A supplied view basis enables the complete native sprite alignment contract. The
 // muzzle wrapper retains its existing unlocked reconstruction until separately migrated.
 static ShotEffectPart? NativeSpriteQuad(NativeMuzzlePresentation.Sprite sprite,int effectId,string kind,Point3D anchor,MuzzleBasis emitter,Point3D eye,string placement,MuzzleBasis? worldAxisBasis,MuzzleBasis? cameraBasis)
 {
  var worldAxes=worldAxisBasis??new MuzzleBasis(new(1,0,0),new(0,-1,0),new(0,0,1));var lockAxes=sprite.LocalSpace?emitter:worldAxes;
  // Sprite axes are authored in UE space, then reflected on Y for the viewer.
  // Right is that reflected UE +Y; preserve NativeVfxScene.Sprite's final transport.
  var lockX=lockAxes.Forward;var lockY=lockAxes.Right;var lockZ=lockAxes.Up;var center=anchor+emitter.Map(sprite.OffsetCm);
  if(cameraBasis is not null&&(eye-center).LengthSquared<1e-8)return null;
  Vector3D horizontal,vertical;var axis=sprite.AxisLock;
  if(axis.EndsWith("EPAL_X",StringComparison.Ordinal)){horizontal=lockY;vertical=lockZ;}
  else if(axis.EndsWith("EPAL_Y",StringComparison.Ordinal)){horizontal=lockX;vertical=lockZ;}
  else if(axis.EndsWith("EPAL_Z",StringComparison.Ordinal)){horizontal=lockX;vertical=lockY;}
  else if(axis.EndsWith("EPAL_NEGATIVE_X",StringComparison.Ordinal)){horizontal=-lockY;vertical=-lockZ;}
  else if(axis.EndsWith("EPAL_NEGATIVE_Y",StringComparison.Ordinal)){horizontal=-lockX;vertical=-lockZ;}
  else if(axis.EndsWith("EPAL_NEGATIVE_Z",StringComparison.Ordinal)){horizontal=-lockX;vertical=-lockY;}
  else if(axis.Contains("EPAL_ROTATE_",StringComparison.Ordinal))
  {
   horizontal=axis.EndsWith("_X",StringComparison.Ordinal)?lockX:axis.EndsWith("_Y",StringComparison.Ordinal)?lockY:lockZ;
   var facing=eye-center;if(facing.LengthSquared<1e-8)return null;facing.Normalize();vertical=Vector3D.CrossProduct(facing,horizontal);if(vertical.LengthSquared<1e-12)return null;vertical.Normalize();
  }
  else
  {
   var facing=eye-center;if(facing.LengthSquared<1e-8)facing=emitter.Forward;facing.Normalize();
   if(sprite.ScreenAlignment.EndsWith("PSA_Velocity",StringComparison.Ordinal))
   {
    if(cameraBasis is not null)
    {
     // Native velocity alignment keeps its unprojected long axis. Y reflection
     // reverses the UE cross-product order in the final viewer coordinates.
     vertical=sprite.LocalSpace?emitter.Map(sprite.VelocityCmPerSecond):sprite.VelocityCmPerSecond;if(vertical.LengthSquared<1e-12)return null;vertical.Normalize();horizontal=Vector3D.CrossProduct(vertical,facing);if(horizontal.LengthSquared<1e-12)return null;horizontal.Normalize();placement+="; native unprojected velocity alignment";
    }
    else
    {
     var velocity=emitter.Map(sprite.VelocityCmPerSecond);vertical=velocity-facing*Vector3D.DotProduct(velocity,facing);if(vertical.LengthSquared<1e-12)return null;vertical.Normalize();horizontal=Vector3D.CrossProduct(facing,vertical);horizontal.Normalize();placement+="; reconstructed projected muzzle velocity alignment";
    }
   }
   else if(cameraBasis is { } camera&&sprite.ScreenAlignment.EndsWith("PSA_FacingCameraPosition",StringComparison.Ordinal))
   {horizontal=Vector3D.CrossProduct(new(0,0,1),facing);if(horizontal.LengthSquared<1e-12)horizontal=camera.Right;horizontal.Normalize();vertical=Vector3D.CrossProduct(facing,horizontal);vertical.Normalize();}
   else if(cameraBasis is { } plane){horizontal=plane.Right;vertical=plane.Up;}
   else{horizontal=Vector3D.CrossProduct(facing,Math.Abs(facing.Z)>.99?new(0,1,0):new(0,0,1));horizontal.Normalize();vertical=Vector3D.CrossProduct(horizontal,facing);vertical.Normalize();}
  }
  var c=Math.Cos(sprite.RotationRadians);var s=Math.Sin(sprite.RotationRadians);var u=horizontal*c-vertical*s;var v=vertical*c+horizontal*s;var normal=Vector3D.CrossProduct(u,v);if(normal.LengthSquared>1e-12)normal.Normalize();
  var vertices=new float[48];var corners=new[]{(0d,0d),(1d,0d),(1d,1d),(0d,1d)};
  (double U,double V) Uv(double x,double y,int image)
  {if(sprite.FlipU)x=1-x;if(sprite.FlipV)y=1-y;var a=(x+image%sprite.Columns)/sprite.Columns;var b=(y+image/sprite.Columns)/sprite.Rows;return sprite.Surface.Rotate90?(b,1-a):(a,b);}
  for(var i=0;i<4;i++)
  {var (x,y)=corners[i];var p=center+u*((x-sprite.PivotU)*sprite.WidthCm)+v*((sprite.PivotV-y)*sprite.HeightCm);var uv=Uv(x,y,sprite.FrameIndex);var uv2=Uv(x,y,sprite.NextFrameIndex);var k=i*12;vertices[k]=(float)p.X;vertices[k+1]=(float)p.Y;vertices[k+2]=(float)p.Z;vertices[k+3]=(float)normal.X;vertices[k+4]=(float)normal.Y;vertices[k+5]=(float)normal.Z;vertices[k+6]=(float)uv.U;vertices[k+7]=(float)uv.V;vertices[k+8]=(float)uv2.U;vertices[k+9]=(float)uv2.V;vertices[k+10]=(float)sprite.FrameBlend;vertices[k+11]=-1;}
  return new(vertices,[0,1,2,0,2,3],0,kind,effectId,false,sprite,anchor,placement);
 }
 internal static IReadOnlyList<ShotEffectPart> NativeWorldMuzzleGeometry(ReplayFrame frame,ShotEvents events,MatchData match,Func<int,long,Point3D?>? muzzleAt=null)
 {
  if(!NativeMuzzlesEnabled)return [];var native=NativeMuzzlePresentation.LoadBundled();var parts=new List<ShotEffectPart>();var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  foreach(var shot in events.All.Where(s=>s.TimeMs<=frame.TimeMs&&frame.TimeMs-s.TimeMs<native.MaximumBurstLookbackMs&&s.ShooterGuid!=frame.PovCharacterGuid))
  {
   if(match.Sample(shot.Shooter,shot.TimeMs) is not{Alive:true}||match.Sample(shot.Shooter,frame.TimeMs) is null)continue;
   var output=native.Sample(shot.EffectId,shot.WeaponGuid,shot.TimeMs,frame.TimeMs,NativeMuzzleProfiles.Perspective.ThirdPerson);var basis=MuzzleAxes(shot.Direction);
   foreach(var sprite in output.Sprites)
   {
    if(sprite.LocalSpace&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(shot.Shooter,frame.TimeMs))!=GeneralPovWeapon.EquipmentCode(shot.Weapon))continue;
    var time=sprite.LocalSpace?frame.TimeMs:NativeParticleBirthMs(shot.TimeMs,frame.TimeMs,sprite.AgeSeconds);
    var provided=muzzleAt?.Invoke(shot.ShooterGuid,time);var anchor=provided??InferredWorldMuzzle(shot);
    if(NativeMuzzleQuad(sprite,shot.EffectId,"muzzle",anchor,basis,eye,(provided is null?"inferred world muzzle":"animated world muzzle")+"; recorded firing direction as emitter basis; "+(sprite.LocalSpace?"local-space follow":"world-space birth anchor")+(output.UsedBaseClassFallback?"; explicit cosmetic base fallback":"")) is{} part)parts.Add(part);
   }
  }
  return parts;
 }
 internal static IReadOnlyList<ShotEffectPart> NativePovMuzzleGeometry(ReplayFrame frame,Model3D weaponRoot,ShotEvents events,MatchData match,Point3D? suppliedMuzzle=null)
 {
  if(!NativeMuzzlesEnabled)return [];var native=NativeMuzzlePresentation.LoadBundled();var parts=new List<ShotEffectPart>();var cameraAxes=new MuzzleBasis(new(1,0,0),new(0,-1,0),new(0,0,1));
  // A native rig sample is frozen and already kept in the rig's bounded pose cache.
  // Only active source-burst birth samples are retained in this call; no historical
  // model is allowed to replace the caller's current-pose model/socket.
  var births=new Dictionary<(int Shooter,long Time),(ReplayFrame Frame,Model3DGroup? Model)>();
  foreach(var shot in events.ForGuid(frame.PovCharacterGuid).Where(s=>s.TimeMs<=frame.TimeMs&&frame.TimeMs-s.TimeMs<native.MaximumBurstLookbackMs))
  {
   if(GeneralPovWeapon.EquipmentCode(frame.Equipment)!=GeneralPovWeapon.EquipmentCode(shot.Weapon)||match.Sample(shot.Shooter,shot.TimeMs) is not{Alive:true}||match.Sample(shot.Shooter,frame.TimeMs) is null)continue;
   var output=native.Sample(shot.EffectId,shot.WeaponGuid,shot.TimeMs,frame.TimeMs,NativeShotPerspective(frame,shot,match));
   foreach(var sprite in output.Sprites)
   {
    var sourceFrame=GeneralPovWeapon.MuzzleFrameFor(weaponRoot,sprite.AttachPoint);var anchor=suppliedMuzzle??sourceFrame?.Position??GeneralPovWeapon.MuzzleFor(weaponRoot,sprite.AttachPoint)??GeneralPovWeapon.MuzzleFor(weaponRoot,output.Profile?.SourceForcedSilencer==true)??InferredPovMuzzle(weaponRoot);
    var basis=!sprite.AttachToVfxCamera&&sourceFrame is not null?new MuzzleBasis(sourceFrame.Forward,sourceFrame.Right,sourceFrame.Up):cameraAxes;var placement=sourceFrame is null?"inferred camera-local muzzle/basis":"native named POV socket/basis";
    if(!sprite.LocalSpace)
    {
     var birthMs=NativeParticleBirthMs(shot.TimeMs,frame.TimeMs,sprite.AgeSeconds);var key=(shot.Shooter,birthMs);
     if(!births.TryGetValue(key,out var birth))
     {
      // Missing source camera/pose omits this particle; a current socket would make
      // an already emitted world-space particle follow present gun bob or recoil.
      if(match.PovCamera(shot.Shooter,birthMs,frame.RecordedPovCamera?.Fov??103) is not{} raw)continue;
      var presented=GeneralPovWeapon.ForPresentation(NativeShotFrame(frame,shot,match,birthMs,raw));if((frame.AimCamera is not null||frame.Feel is not null)&&PovViewFilter is { } filter)presented=filter(presented);birth=(presented,GeneralPovWeapon.SampleShown(presented));births.Add(key,birth);
     }
     if(birth.Model is null)continue;
     var birthSocket=GeneralPovWeapon.MuzzleFrameFor(birth.Model,sprite.AttachPoint);var birthPoint=birthSocket?.Position??GeneralPovWeapon.MuzzleFor(birth.Model,sprite.AttachPoint)??GeneralPovWeapon.MuzzleFor(birth.Model,output.Profile?.SourceForcedSilencer==true);
     if(birthPoint is null)continue;
     var cb=NativeStage.CameraBasis(birth.Frame.Camera);var right=Vector3D.CrossProduct(cb.Forward,cb.Up);right.Normalize();var cameraWorld=new MuzzleBasis(cb.Forward,right,cb.Up);
     var worldPoint=new Point3D(birth.Frame.Camera.X,birth.Frame.Camera.Y,birth.Frame.Camera.Z)+cameraWorld.Map(birthPoint.Value);
     var socketWorld=!sprite.AttachToVfxCamera&&birthSocket is not null?new MuzzleBasis(cameraWorld.Map(birthSocket.Forward),cameraWorld.Map(birthSocket.Right),cameraWorld.Map(birthSocket.Up)):cameraWorld;
     anchor=InPov(worldPoint,frame);basis=InPov(socketWorld,frame);placement=(birthSocket is null?"native birth muzzle point; inferred camera attachment basis":"native named birth POV socket/basis")+"; recorded birth camera at "+birthMs+" ms; fixed world-space birth anchor";
    }
    if(NativeMuzzleQuad(sprite,shot.EffectId,"pov-muzzle",anchor,basis,new(0,0,0),placement+(sprite.AttachToVfxCamera?"; native camera attachment axes":"")+(output.UsedBaseClassFallback?"; explicit cosmetic base fallback":""),InPov(cameraAxes,frame)) is{} part)parts.Add(part);
   }
  }
  return parts;
 }
 GpuMaterial NativeMuzzleMaterial(NativeMuzzlePresentation.Sprite sprite)
 {
  var surface=sprite.Surface;if(!nativeMuzzleTextures.TryGetValue(surface.Key,out var texture)){GL.ActiveTexture(TextureUnit.Texture0);texture=UploadBgra(surface.Width,surface.Height,surface.Bgra);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);nativeMuzzleTextures.Add(surface.Key,texture);ResetDrawState();}
  return new(texture,1,1,1,(float)sprite.Alpha,true,true,false,true,false){NativeParticle=true,NativeSubUv=sprite.FrameBlend>0,NativeAdditive=surface.NativeBlend.Contains("Additive",StringComparison.Ordinal),NativeEmission=new((float)sprite.Red,(float)sprite.Green,(float)sprite.Blue)};
 }
 GpuMesh NativeMuzzleMesh(ShotEffectPart part)
 {
  var sprite=part.NativeSprite!;var material=NativeMuzzleMaterial(sprite);var key=sprite.Surface.Key;
  if(!nativeMuzzleMeshes.TryGetValue(key,out var mesh)){var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);Attributes();GL.BindVertexArray(0);mesh=new(vao,vbo,ebo,0,material,true,new(0,0,0,0,0,0,true));nativeMuzzleMeshes.Add(key,mesh);}
  GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.StreamDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StreamDraw);GL.BindVertexArray(0);return mesh with{Material=material,Indices=part.Indices.Length};
 }
 void DisposeNativeMuzzles()
 {foreach(var mesh in nativeMuzzleMeshes.Values){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);}nativeMuzzleMeshes.Clear();foreach(var texture in nativeMuzzleTextures.Values)GL.DeleteTexture(texture);nativeMuzzleTextures.Clear();}
}
