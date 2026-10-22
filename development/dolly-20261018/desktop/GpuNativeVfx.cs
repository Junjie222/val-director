using OpenTK.Graphics.OpenGL4;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Draws NativeVfxScene parts: native textures through the existing native-particle shader path (unlit HDR emission, additive or
// alpha blend, sub-UV frame blend) and opaque lit native meshes through the ordinary material path. World parts depth-test
// against the scene without writing depth; camera-attached owner effects draw last, over the frame, in the POV camera space.
sealed partial class GpuWorldRenderer
{
 readonly Dictionary<string,int> nativeVfxTextures=new(StringComparer.Ordinal);GpuMesh? nativeVfxMesh;
 internal int LastNativeVfxParts {get;private set;}internal int LastPovNativeVfxParts {get;private set;}internal IReadOnlyList<string> LastNativeVfxSources {get;private set;}=[];
 internal static bool NativeVfxEnabled=>NativeVfxScene.Enabled;
 GpuMaterial NativeVfxMaterial(NativeVfxScene.Part part)
 {
  var s=part.Surface;var key=s.Material+"|"+s.Key;
  if(!nativeVfxTextures.TryGetValue(key,out var texture)){GL.ActiveTexture(TextureUnit.Texture0);texture=UploadBgra(s.Width,s.Height,s.Bgra);nativeVfxTextures.Add(key,texture);ResetDrawState();}
  if(part.Lit)return new(texture,(float)s.Tint.X,(float)s.Tint.Y,(float)s.Tint.Z,1,false,true,false,false,false){OpaqueAlpha=true};
  if(part.Smoke is { } smoke)return new(texture,1,1,1,part.Alpha,true,true,false,true,false){FxMode=4,Smoke=smoke};
  if(NativeVfx.LoadBundled().ScreenBuff(s.Material) is not null)return new(texture,1,1,1,part.Alpha,true,true,false,true,false){FxMode=2,FxMaterial=s.Material};
  // vertex-coloured mesh parts carry colour in the sub-UV slots, so they never sub-UV blend (mesh parts have no sub-UV frames)
  return new(texture,1,1,1,part.Alpha,true,true,false,true,false){NativeParticle=true,NativeSubUv=!part.VertexColor,NativeVertexColor=part.VertexColor,NativeAdditive=part.Additive,NativeEmission=part.Emission};
 }
 GpuMesh NativeVfxMeshFor(NativeVfxScene.Part part)
 {
  if(nativeVfxMesh is null){var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);Attributes();GL.BindVertexArray(0);nativeVfxMesh=new(vao,vbo,ebo,0,NativeVfxMaterial(part),true,new(0,0,0,0,0,0,true));}
  var mesh=nativeVfxMesh;GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.StreamDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StreamDraw);GL.BindVertexArray(0);
  return mesh with{Material=NativeVfxMaterial(part),Indices=part.Indices.Length,DoubleSided=true};
 }
 void DrawNativeVfxParts(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  GL.UseProgram(program);GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);ResetDrawState();var wasTranslucent=translucentPass;
  try
  {
   SetLayerGroup(LayerEffects);translucentPass=false;foreach(var part in parts.Where(p=>p.Lit||p.Shell))DrawMesh(NativeVfxMeshFor(part));
   translucentPass=true;if(layerMask is not {Data:true})foreach(var part in parts.Where(p=>!p.Lit&&!p.Shell)){if(part.ReverseDepth)GL.DepthFunc(DepthFunction.Greater);try{DrawMesh(NativeVfxMeshFor(part));}finally{if(part.ReverseDepth)GL.DepthFunc(DepthFunction.Lequal);}}
  }
  finally{translucentPass=wasTranslucent;GL.DepthMask(true);ResetDrawState();if(smokeDualSource){GL.BlendFunc(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);smokeDualSource=false;}}
 }
 internal void DrawNativeVfx(ReplayFrame frame)
 {
  LastNativeVfxParts=0;LastNativeVfxSources=[];LastSmokeLinearDraws=LastSmokeBackdropCopies=LastSmokePlainDraws=0;if(!NativeVfxEnabled||!EffectSwitches.AbilitiesOn)return;var parts=SwitchedVfx(NativeVfxScene.World(frame));LastNativeVfxParts=parts.Count;LastNativeVfxSources=parts.Select(p=>p.Source).Distinct().ToArray();if(parts.Count==0)return;
  SetSmokeTime(frame.TimeMs/1000d);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);DrawNativeVfxParts(parts);
 }
 // Camera-attached owner effects (e.g. Reyna's Dismiss screen particles) use the world camera's field of view and draw over
 // the frame, hands included, as camera-attached translucent particles do.
 internal void DrawPovNativeVfx(ReplayFrame frame,int width,int height)
 {
  LastPovNativeVfxParts=0;if(!NativeVfxEnabled||!EffectSwitches.AbilitiesOn)return;var parts=SwitchedVfx(NativeVfxScene.Pov(frame));LastPovNativeVfxParts=parts.Count;if(parts.Count==0)return;
  SetFxTime(frame.TimeMs/1000d);var tanH=(float)Math.Tan(frame.Camera.Fov*Math.PI/360);GL.UseProgram(program);GL.Uniform3(eyeLoc,0f,0f,0f);GL.Uniform3(forwardLoc,1f,0f,0f);GL.Uniform3(rightLoc,0f,-1f,0f);GL.Uniform3(upLoc,0f,0f,1f);GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanH*height/width);GL.Uniform1(nearLoc,.05f);GL.Uniform1(farLoc,10000f);GL.Uniform1(mShadowsLoc,0);GL.Uniform1(fogLoc,0);GL.Uniform1(iblLoc,0);GL.Uniform1(lightmapsLoc,0);
  GL.Disable(EnableCap.DepthTest);try{DrawNativeVfxParts(parts);}finally{GL.Enable(EnableCap.DepthTest);}
 }
 // Arm-attached first-person effects (Iso's ult hands): in the viewmodel's camera space and projection, after the arms, depth-tested
 // against the arms' depth (same near/far as DrawViewmodel) without writing it.
 internal int LastPovHandVfxParts {get;private set;}
 static IReadOnlyList<NativeVfxScene.Part> PovHandParts(ReplayFrame frame,System.Windows.Media.Media3D.Model3D? root)
 {if(root is null||!PovRigAnimation.Available||!NativeVfxEnabled)return [];var rig=PovRigAnimation.LoadBundled();return NativeVfxScene.PovHands(frame,bone=>rig.ArmBoneUe(root,bone));}
 internal void DrawPovHandVfx(ReplayFrame frame,double horizontalFov,int width,int height,System.Windows.Media.Media3D.Model3D? root)
 {
  LastPovHandVfxParts=0;var parts=PovHandParts(frame,root);LastPovHandVfxParts=parts.Count;if(parts.Count==0)return;
  SetFxTime(frame.TimeMs/1000d);var tanH=(float)Math.Tan(horizontalFov*Math.PI/360);GL.UseProgram(program);GL.Uniform3(eyeLoc,0f,0f,0f);GL.Uniform3(forwardLoc,1f,0f,0f);GL.Uniform3(rightLoc,0f,-1f,0f);GL.Uniform3(upLoc,0f,0f,1f);GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanH*height/width);GL.Uniform1(nearLoc,.05f);GL.Uniform1(farLoc,1000f);GL.Uniform1(mShadowsLoc,0);GL.Uniform1(fogLoc,0);GL.Uniform1(iblLoc,0);GL.Uniform1(lightmapsLoc,0);
  GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);DrawNativeVfxParts(parts);
 }
 // Traced: the hand parts are placed like the traced viewmodel muzzle effects (camera basis, viewmodel-to-world FOV scale).
 List<(float[],int[],GpuMaterial,bool)> NativeVfxHandTraceParts(ReplayFrame frame,System.Windows.Media.Media3D.Model3D? root,double viewmodelFov)
 {
  var parts=new List<(float[],int[],GpuMaterial,bool)>();if(Environment.GetEnvironmentVariable("MVM_TRACE_VIEWMODEL_OFF")=="1")return parts;var hands=PovHandParts(frame,root);if(hands.Count==0)return parts;
  var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var scale=Math.Tan(frame.Camera.Fov*Math.PI/360)/Math.Tan(viewmodelFov*Math.PI/360);
  foreach(var part in hands)
  {
   var source=part.Vertices;var v=new float[source.Length];
   for(var k=0;k<v.Length;k+=12)
   {
    var offset=basis.Forward*source[k]-right*(source[k+1]*scale)+basis.Up*(source[k+2]*scale);var n=basis.Forward*source[k+3]-right*(source[k+4]/scale)+basis.Up*(source[k+5]/scale);if(n.LengthSquared>1e-12)n.Normalize();
    v[k]=(float)(frame.Camera.X+offset.X);v[k+1]=(float)(frame.Camera.Y+offset.Y);v[k+2]=(float)(frame.Camera.Z+offset.Z);v[k+3]=source[k+6];v[k+4]=(float)n.X;v[k+5]=(float)n.Y;v[k+6]=(float)n.Z;v[k+7]=source[k+7];v[k+8]=source[k+8];v[k+9]=source[k+9];v[k+10]=source[k+10];v[k+11]=source[k+11];
   }
   parts.Add((v,part.Indices,NativeVfxMaterial(part),true));
  }
  return parts;
 }
 List<(float[],int[],GpuMaterial,bool)> NativeVfxTraceParts(ReplayFrame frame)
 {
  var parts=new List<(float[],int[],GpuMaterial,bool)>();if(!NativeVfxEnabled||!EffectSwitches.AbilitiesOn)return parts;var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();
  void Add(NativeVfxScene.Part part,bool pov)
  {
   var source=part.Vertices;var v=new float[source.Length];
   for(var k=0;k<v.Length;k+=12)
   {
    var p=new Point3D(source[k],source[k+1],source[k+2]);var n=new Vector3D(source[k+3],source[k+4],source[k+5]);
    if(pov){var offset=basis.Forward*p.X-right*p.Y+basis.Up*p.Z;p=new(frame.Camera.X+offset.X,frame.Camera.Y+offset.Y,frame.Camera.Z+offset.Z);n=basis.Forward*n.X-right*n.Y+basis.Up*n.Z;}
    v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=source[k+6];v[k+4]=(float)n.X;v[k+5]=(float)n.Y;v[k+6]=(float)n.Z;v[k+7]=source[k+7];v[k+8]=source[k+8];v[k+9]=source[k+9];v[k+10]=source[k+10];v[k+11]=source[k+11];
   }
   parts.Add((v,part.Indices,NativeVfxMaterial(part),true));
  }
  foreach(var part in SwitchedVfx(NativeVfxScene.World(frame)))Add(part,false);foreach(var part in SwitchedVfx(NativeVfxScene.Pov(frame)))Add(part,true);return parts;
 }
 // Abilities strength (EffectSwitches.cs): additive particles scale emission, alpha particles opacity (and emission above 100 %);
 // opaque lit native meshes are unchanged until the switch turns the family off.
 static IReadOnlyList<NativeVfxScene.Part> SwitchedVfx(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  var s=(float)EffectSwitches.Current.Abilities.Strength;if(s==1f)return parts;
  return parts.Select(p=>p.Lit?p:p.Additive?p with{Emission=p.Emission*s}:p with{Alpha=Math.Clamp(p.Alpha*Math.Min(s,1f),0f,1f),Emission=p.Emission*Math.Max(s,1f)}).ToArray();
 }
 void DisposeNativeVfx()
 {if(nativeVfxMesh is { } mesh){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);nativeVfxMesh=null;}foreach(var texture in nativeVfxTextures.Values)GL.DeleteTexture(texture);nativeVfxTextures.Clear();}
}
