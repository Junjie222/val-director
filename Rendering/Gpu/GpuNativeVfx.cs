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
 // HDR coverage (FX mode 5): raster translucency is tonemapped per fragment and blended after, so a native emission brighter than display
 // white could add at most its opacity (Reyna's Empress eye trails, colorB (40, 9, 80) at 0.2 opacity, drew invisibly). In the HDR scene
 // blend UE performs before tonemapping such an emission saturates and the emitter dominates the pixel. A fragment brighter than white
 // (peak channel after exposure) turns its overflow into coverage c = min(1, opacity x peak) carrying tonemap(E x opacity / c), i.e.
 // tonemap(E / peak) until full coverage, then tonemap(E x opacity). Translucent parts draw it over the scene x (1 - c); additive parts,
 // which transmit the scene, screen it over the scene (cover x (1 - dst) + dst). Neither can pass white. Against the HDR composite
 // tonemap(scene x (1 - opacity) + E x opacity) (additive: tonemap(scene + E x opacity)) of the translated emission, evaluated offline
 // with this tonemapper over dark, mid and sky backgrounds (an offline blend simulation), it is
 // closer than the old blend. The discard applies to the coverage (c < 0.01), so a bright part's soft edge fades instead of stepping.
 // Scope: Reyna's kit only (sources under /Game/Characters/Vampire/: her owner-effect containers and ability actors), whose HDR colours
 // are native material vectors reviewed against traced frames. The blend is only as right as the translated emission, and other
 // agents' emissions (Cascade particle colour x an inferred emissive scalar) are not established as screen brightness: Sova's shock-dart
 // ElectricTrail reaches (9.5, 452, 18057), so every faint texel of its mask saturated and the trail drew as a flat white streak, and
 // the recon-bolt trail and the Thumper heal filled in white. Those agents keep the old per-fragment blend. MVM_VFX_HDR_COVERAGE_ALL=1
 // applies it to every agent's parts (evaluation), MVM_VFX_HDR_COVERAGE_OFF=1 to none. A blending approximation without bloom, not the
 // engine pipeline.
 internal const int FxHdrCoverage=5;
 internal static bool HdrCoverageScope(NativeVfxScene.Part part)=>part.Source.StartsWith("/Game/Characters/Vampire/",StringComparison.Ordinal)||part.Source.Contains("/Wushu_X_Trail",StringComparison.Ordinal)||Environment.GetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_ALL")=="1";
 static bool HdrCoverage(NativeVfxScene.Part part)=>Math.Max(part.Emission.X,Math.Max(part.Emission.Y,part.Emission.Z))>1&&HdrCoverageScope(part)&&Environment.GetEnvironmentVariable("MVM_VFX_HDR_COVERAGE_OFF")!="1";
 // The effect set of the match. A plain smoke, the spike and pinned skin effects are drawn without one, so there may be none.
 static NativeVfx? MatchEffects=>NativeVfx.Available?NativeVfx.LoadBundled():null;
 // the parts NativeVfxMaterial draws in FX mode 5 (not lit meshes, screen buffs or stamp-scroll translations)
 internal static bool UsesHdrCoverage(NativeVfxScene.Part part)=>part.RecordedAssetPin is null&&!part.Lit&&HdrCoverage(part)&&MatchEffects is { } v&&v.ScreenBuff(part.Surface.Material) is null&&v.Trail(part.Surface.Material) is null;
 // traced: the tracer has no stamp-scroll kind; tar parts keep their generic surface there (unchanged traced look).
 GpuMaterial NativeVfxMaterial(NativeVfxScene.Part part,bool traced=false)
 {
  var s=part.Surface;var key=part.RecordedAssetPin is { } pin?pin+"|"+s.Material+"|"+s.Key:s.Material+"|"+s.Key;
  if(!nativeVfxTextures.TryGetValue(key,out var texture)){GL.ActiveTexture(TextureUnit.Texture0);texture=UploadBgra(s.Width,s.Height,s.Bgra);nativeVfxTextures.Add(key,texture);ResetDrawState();}
  if(part.Lit)return new(texture,(float)s.Tint.X,(float)s.Tint.Y,(float)s.Tint.Z,1,false,true,false,false,false){OpaqueAlpha=true};
  if(part.Smoke is { } smoke)return new(texture,1,1,1,part.Alpha,true,true,false,true,false){FxMode=4,Smoke=smoke};
  if(part.RecordedAssetPin is null&&MatchEffects is { } bundle)
  {
   if(bundle.ScreenBuff(s.Material) is not null)return new(texture,1,1,1,part.Alpha,true,true,false,true,false){FxMode=2,FxMaterial=s.Material};
   if(bundle.Trail(s.Material) is {Tar:var tar}&&!(traced&&tar))return new(texture,part.ParticleColor.X,part.ParticleColor.Y,part.ParticleColor.Z,part.Alpha,true,true,false,true,false){FxMode=6,FxMaterial=s.Material};
  }
  // vertex-coloured mesh parts carry colour in the sub-UV slots, so they never sub-UV blend (mesh parts have no sub-UV frames)
  return new(texture,1,1,1,part.Alpha,true,true,false,true,false){NativeParticle=true,NativeSubUv=!part.VertexColor,NativeVertexColor=part.VertexColor,NativeAdditive=part.Additive,NativeEmission=part.Emission,FxMode=part.RecordedAssetPin is null&&HdrCoverage(part)?FxHdrCoverage:0};
 }
 GpuMesh NativeVfxMeshFor(NativeVfxScene.Part part)
 {
  if(nativeVfxMesh is null){var vao=GL.GenVertexArray();var vbo=GL.GenBuffer();var ebo=GL.GenBuffer();GL.BindVertexArray(vao);GL.BindBuffer(BufferTarget.ArrayBuffer,vbo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);Attributes();GL.BindVertexArray(0);nativeVfxMesh=new(vao,vbo,ebo,0,NativeVfxMaterial(part),true,new(0,0,0,0,0,0,true));}
  var mesh=nativeVfxMesh;GL.BindVertexArray(mesh.VertexArray);GL.BindBuffer(BufferTarget.ArrayBuffer,mesh.VertexBuffer);GL.BufferData(BufferTarget.ArrayBuffer,part.Vertices.Length*sizeof(float),part.Vertices,BufferUsageHint.StreamDraw);GL.BindBuffer(BufferTarget.ElementArrayBuffer,mesh.IndexBuffer);GL.BufferData(BufferTarget.ElementArrayBuffer,part.Indices.Length*sizeof(int),part.Indices,BufferUsageHint.StreamDraw);GL.BindVertexArray(0);
  return mesh with{Material=NativeVfxMaterial(part),Indices=part.Indices.Length,DoubleSided=true};
 }
 void DrawNativeVfxParts(IReadOnlyList<NativeVfxScene.Part> parts)
 {
  var blend=CaptureBlendState();
  GL.GetInteger(GetPName.DepthWritemask,out var depthWrite);
  var colourWrite=new int[4];GL.GetInteger(GetPName.ColorWritemask,colourWrite);
  GL.UseProgram(program);GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);ResetDrawState();var wasTranslucent=translucentPass;
  try
  {
   GL.BlendEquation(BlendEquationMode.FuncAdd);
   SetLayerGroup(LayerEffects);translucentPass=false;foreach(var part in parts.Where(p=>p.Lit||p.Shell))DrawMesh(NativeVfxMeshFor(part));
   translucentPass=true;if(layerMask is null&&!hdrOutput&&Environment.GetEnvironmentVariable("MVM_VFX_ALPHA_WRITE")!="1")GL.ColorMask(colourWrite[0]!=0,colourWrite[1]!=0,colourWrite[2]!=0,false);if(layerMask is not {Data:true})foreach(var part in parts.Where(p=>!p.Lit&&!p.Shell)){if(part.ReverseDepth)GL.DepthFunc(DepthFunction.Greater);try{DrawMesh(NativeVfxMeshFor(part));}finally{if(part.ReverseDepth)GL.DepthFunc(DepthFunction.Lequal);}}
  }
  finally
  {
   translucentPass=wasTranslucent;
   GL.ColorMask(colourWrite[0]!=0,colourWrite[1]!=0,colourWrite[2]!=0,colourWrite[3]!=0);
   GL.DepthMask(depthWrite!=0);
   blend.Restore();
   ResetDrawState();
  }
 }
 // Looks only: parts made elsewhere over the finished frame, by the same two ways as a match's own.
 internal void DrawLoneVfx(ReplayFrame frame,int width,int height,IReadOnlyList<NativeVfxScene.Part> parts)
 {
  EffectLooksReady();LastEffectLookParts=LastEffectLookDraws=0;EffectLooksRun(parts);DrawWorldVfx(frame,width,height,parts);
 }
 void DrawWorldVfx(ReplayFrame frame,int width,int height,IReadOnlyList<NativeVfxScene.Part> parts)=>DrawVfxRuns(frame,width,height,parts,false,()=>{SetSmokeTime(frame.TimeMs/1000d);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);});
 internal void DrawNativeVfx(ReplayFrame frame)
 {
  EffectLooksReady();LastEffectLookParts=LastEffectLookDraws=0;using var older=EffectLooks.Classic(activeDisplayMode!=ViewportDisplayMode.Lit);LastNativeVfxParts=0;LastNativeVfxSources=[];LastSmokeLinearDraws=LastSmokeBackdropCopies=LastSmokePlainDraws=0;var parts=RunnableParts(()=>NativeVfxScene.Joined(NativeVfxScene.Joined(SwitchedVfx(NativeVfxScene.RasterWorld(frame)),WallHitParts(frame)),LevelParts(frame)));LastNativeVfxParts=parts.Count;LastNativeVfxSources=parts.Select(p=>p.Source).Distinct().ToArray();if(parts.Count==0)return;
  var size=new int[4];GL.GetInteger(GetPName.Viewport,size);DrawWorldVfx(frame,size[2],size[3],parts);
 }
 // Camera-attached owner effects (e.g. Reyna's Dismiss screen particles) use the world camera's field of view and draw over
 // the frame, hands included, as camera-attached translucent particles do.
 internal void DrawPovNativeVfx(ReplayFrame frame,int width,int height)
 {
  LastPovNativeVfxParts=0;if(!NativeVfxEnabled||!EffectSwitches.AbilitiesOn)return;using var older=EffectLooks.Classic(activeDisplayMode!=ViewportDisplayMode.Lit);var parts=RunnableParts(()=>SwitchedVfx(NativeVfxScene.Pov(frame)));LastPovNativeVfxParts=parts.Count;if(parts.Count==0)return;
  SetFxTime(frame.TimeMs/1000d);var tanH=(float)Math.Tan(frame.Camera.Fov*Math.PI/360);GL.UseProgram(program);GL.Uniform3(eyeLoc,0f,0f,0f);GL.Uniform3(forwardLoc,1f,0f,0f);GL.Uniform3(rightLoc,0f,-1f,0f);GL.Uniform3(upLoc,0f,0f,1f);GL.Uniform1(tanHLoc,tanH);GL.Uniform1(tanVLoc,tanH*height/width);GL.Uniform1(nearLoc,.05f);GL.Uniform1(farLoc,10000f);GL.Uniform1(mShadowsLoc,0);GL.Uniform1(fogLoc,0);GL.Uniform1(iblLoc,0);GL.Uniform1(lightmapsLoc,0);
  GL.Disable(EnableCap.DepthTest);try{DrawVfxRuns(frame,width,height,parts,true,()=>GL.Disable(EnableCap.DepthTest));}finally{GL.Enable(EnableCap.DepthTest);}
 }
 // Arm-attached first-person effects (Iso's ult hands): in the viewmodel's camera space and projection, after the arms, depth-tested
 // against the arms' depth (same near/far as DrawViewmodel) without writing it.
 internal int LastPovHandVfxParts {get;private set;}internal int LastHandNativeVfxParts=>LastPovHandVfxParts;
 static IReadOnlyList<NativeVfxScene.Part> PovHandParts(ReplayFrame frame,System.Windows.Media.Media3D.Model3D? root)
 {if(root is null||!PovRigAnimation.Available||!NativeVfxEnabled||!EffectSwitches.AbilitiesOn)return [];using var older=EffectLooks.Classic();var rig=PovRigAnimation.LoadBundled();var equipped=NativeVfxScene.Hands(frame,root);var containers=AbilityViewmodels.HandsOf(root).Select(s=>s.Effect.Spec.Fxc).ToHashSet(StringComparer.Ordinal);return NativeVfxScene.FilterPovForChecks(SwitchedVfx(NativeVfxScene.PovHands(frame,bone=>rig.ArmBoneUe(root,bone)).Where(p=>!containers.Any(c=>p.Source.StartsWith(c,StringComparison.Ordinal))).Concat(equipped).Concat(NativeVfxScene.HavenCloveNotifyHands(frame)).ToArray()));}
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
   parts.Add((v,part.Indices,NativeVfxMaterial(part,true),true));
  }
  return parts;
 }
 // Raster-only translations (Reyna's Dismiss HUD trails and the Vampire_Q_Hud_TarGlide sprite): the tracer has no matching material
 // kind, and their generic surfaces draw as flat dark cards, so traced frames leave them out. The intro swirls keep their generic
 // traced surface (a bright stamp), which reads as the effect.
 internal static bool RasterOnly(NativeVfxScene.Part part)=>part.Game is null&&part.Smoke is null&&MatchEffects is { } v&&(v.Trail(part.Surface.Material) is {ScrollU:false,Tar:false}||v.ScreenBuff(part.Surface.Material) is not null&&v.IsHudTarGlide(part.Surface.Material));
 List<(float[],int[],GpuMaterial,bool)> NativeVfxTraceParts(ReplayFrame frame)
 {
  EffectLooksReady();traceEffectParts=[];var hitSheets=new List<NativeVfxScene.Part>();var worldSheets=new List<NativeVfxScene.Part>();var povSheets=new List<NativeVfxScene.Part>();var parts=new List<(float[],int[],GpuMaterial,bool)>();var hits=RunnableParts(()=>NativeVfxScene.Joined(WallHitParts(frame,true),LevelParts(frame)));var abilities=NativeVfxScene.WorldActorsPossible&&EffectSwitches.AbilitiesOn;if(!abilities&&hits.Count==0)return parts;var basis=NativeStage.CameraBasis(frame.Camera);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();
  // From far to near together, what is fixed to the camera last.
  void Sheets()=>traceEffectParts=[..NativeVfxScene.Joined(hitSheets,worldSheets),..povSheets];
  void Add(NativeVfxScene.Part part,bool pov,List<NativeVfxScene.Part> sheets)
  {
   // Drawn once over the picture with the map's light sheets instead of being met by rays.
   if(part.Game is not null){sheets.Add(pov?NativeVfxScene.BeforeCamera(part,frame.Camera):part);return;}
   var source=part.Vertices;var v=new float[source.Length];
   for(var k=0;k<v.Length;k+=12)
   {
    var p=new Point3D(source[k],source[k+1],source[k+2]);var n=new Vector3D(source[k+3],source[k+4],source[k+5]);
    if(pov){var offset=basis.Forward*p.X-right*p.Y+basis.Up*p.Z;p=new(frame.Camera.X+offset.X,frame.Camera.Y+offset.Y,frame.Camera.Z+offset.Z);n=basis.Forward*n.X-right*n.Y+basis.Up*n.Z;}
    v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=source[k+6];v[k+4]=(float)n.X;v[k+5]=(float)n.Y;v[k+6]=(float)n.Z;v[k+7]=source[k+7];v[k+8]=source[k+8];v[k+9]=source[k+9];v[k+10]=source[k+10];v[k+11]=source[k+11];
   }
   parts.Add((v,part.Indices,NativeVfxMaterial(part,true),true));
  }
  foreach(var part in hits)Add(part,false,hitSheets);if(!abilities){Sheets();return parts;}
  foreach(var part in RunnableParts(()=>SwitchedVfx(NativeVfxScene.World(frame))))if(!RasterOnly(part))Add(part,false,worldSheets);foreach(var part in RunnableParts(()=>SwitchedVfx(NativeVfxScene.Pov(frame))))if(!RasterOnly(part))Add(part,true,povSheets);Sheets();return parts;
 }
 // Abilities strength (EffectSwitches.cs): additive particles scale emission, alpha particles opacity (and emission above 100 %);
 // opaque lit native meshes are unchanged until the switch turns the family off.
 static IReadOnlyList<NativeVfxScene.Part> SwitchedVfx(IReadOnlyList<NativeVfxScene.Part> parts)=>VfxAtStrength(parts,EffectSwitches.Drawn.Abilities.Strength);
 // What the map itself plays; not in Iso's arena, which has none of the map.
 IReadOnlyList<NativeVfxScene.Part> LevelParts(ReplayFrame frame)=>realmLightingForFrame?[]:NativeVfxScene.LevelParts(frame);
 // Hits on walls belong to the Impacts switch.
 static IReadOnlyList<NativeVfxScene.Part> WallHitParts(ReplayFrame frame,bool all=false)=>ShotEffectsEnabled&&EffectSwitches.ImpactsOn?VfxAtStrength(NativeVfxScene.WallHits(frame,all),EffectSwitches.Drawn.Impacts.Strength):[];
 static IReadOnlyList<NativeVfxScene.Part> VfxAtStrength(IReadOnlyList<NativeVfxScene.Part> parts,double strength)
 {
  var s=(float)strength;if(s==1f)return parts;
  return parts.Select(p=>p.Game is not null?NativeVfxScene.AtStrength(p,s):p.Lit?p:p.Additive?p with{Emission=p.Emission*s}:p with{Alpha=Math.Clamp(p.Alpha*Math.Min(s,1f),0f,1f),Emission=p.Emission*Math.Max(s,1f)}).ToArray();
 }
 void DisposeNativeVfx()
 {if(nativeVfxMesh is { } mesh){GL.DeleteVertexArray(mesh.VertexArray);GL.DeleteBuffer(mesh.VertexBuffer);GL.DeleteBuffer(mesh.IndexBuffer);nativeVfxMesh=null;}foreach(var texture in nativeVfxTextures.Values)GL.DeleteTexture(texture);nativeVfxTextures.Clear();DisposeEffectLooks();}
}
