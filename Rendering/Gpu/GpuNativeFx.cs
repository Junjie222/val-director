using OpenTK.Graphics.OpenGL4;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Reyna's Dismiss body: translation of the native 3P_Vampire_E_FX material (unlit, BLEND_TranslucentGreyTransmittance) from its
// instance parameters. Native: base/highlight colours, the fresnel powers/multipliers, the distance brightness ramp, the scrolling
// tiled wraith normal (TextureD) and the switches (alpha fresnel uses the body normal map; the colour fresnel is inverted). The
// graph that combines them is not exported, so the combination below is a reconstruction: emissive = base x inverted fresnel +
// highlight x fresnel^B + highlightB x fresnel^C, scaled by distance brightness; opacity = alpha multiply x fresnel^alpha power;
// output = emissive + scene x (1 - opacity). Tattoo pulse, birth flash and the team tint are not reproduced.
sealed partial class GpuWorldRenderer
{
 internal sealed record DismissFxParameters(System.Numerics.Vector3 Base,System.Numerics.Vector3 Rim,System.Numerics.Vector3 Edge,float AlphaMultiply,float AlphaPower,float RimPower,float EdgePower,float ColorMultiply,System.Numerics.Vector4 Detail,System.Numerics.Vector4 Brightness,string? DetailFile);
 internal const string DismissMaterialPath="/Game/Characters/Vampire/S0/VFX/Ability_E/3P_Vampire_E_FX_Inst";
 static DismissFxParameters? dismissFx;static bool dismissFxLoaded;
 internal static DismissFxParameters? DismissFx()
 {
  if(!NativeVfx.AbilityPatchCompatible)return null;
  if(dismissFxLoaded)return dismissFx;dismissFxLoaded=true;if(!NativeVfx.BundleAvailable)return null;var vfx=NativeVfx.LoadBundled();if(vfx.MaterialData(DismissMaterialPath) is not { } m)return null;
  System.Numerics.Vector3 C(string name){var c=NativeVfx.Color(m,name,out _)??default;return new((float)c.X,(float)c.Y,(float)c.Z);}float S(string name,double fallback)=>(float)(NativeVfx.Scalar(m,name)??fallback);
  return dismissFx=new(C("BaseColor"),C("BaseHighlight"),C("BaseHighlightB"),S("Fresnel_Alpha Multiply",.75),S("Fresnel_Alpha Power",1),S("Fresnel_Color_B Power",3),S("Fresnel_Color_C Power",30),S("Fresnel_Color Multiply",.01)*S("Emissive Brightness",100),
   new(S("TextureDUtile",3),S("TextureDVtile",3),S("TextureDUScoll",0),S("TextureDVScoll",-.1)),new(S("Brightness Min Distance",0),S("Brightness Max Distance",2000),S("Brightness Min Value",1),S("Brightness Max Value",2.75)),vfx.TexturePath(m,"TextureD"));
 }
 // Agent states strength scales the Dismiss body's opacity and brightness; 100 % returns the bundled parameters unchanged.
 internal static DismissFxParameters? DismissFxForRender()
 {
  var p=DismissFx();var s=(float)EffectSwitches.Current.AgentStates.Strength;if(p is null||s==1f)return p;
  return p with{AlphaMultiply=p.AlphaMultiply*s,Brightness=new(p.Brightness.X,p.Brightness.Y,p.Brightness.Z*s,p.Brightness.W*s)};
 }
 int fxModeLoc=-1,fxBaseLoc,fxRimLoc,fxEdgeLoc,fxShapeLoc,fxDetailLoc,fxBrightLoc,fxTimeLoc,fxDetailTextureLoc,fxColorMulLoc,fxFlowLoc,fxGradientLoc,fxAlphaLoc,fxTexLoc=-1;int? lastFxMode;string? lastFxMaterial;int fxDetailTexture;float fxTime;readonly Dictionary<string,int> fxTextures=new(StringComparer.OrdinalIgnoreCase);
 void InitNativeFx()
 {int F(string n)=>GL.GetUniformLocation(program,n);fxModeLoc=F("uFxMode");fxBaseLoc=F("uFxBase");fxRimLoc=F("uFxRim");fxEdgeLoc=F("uFxEdge");fxShapeLoc=F("uFxShape");fxDetailLoc=F("uFxDetail");fxBrightLoc=F("uFxBright");fxTimeLoc=F("uFxTime");fxDetailTextureLoc=F("uFxDetailTexture");fxColorMulLoc=F("uFxColorMultiply");fxFlowLoc=F("uFxFlowTexture");fxGradientLoc=F("uFxGradientTexture");fxAlphaLoc=F("uFxAlphaTexture");fxTexLoc=F("uFxTex");InitNativeSmoke();}
 internal void SetFxTime(double seconds)=>fxTime=(float)seconds;
 // Iso's teleport dissolve (SEQ_X_TP_MI, BLEND_TranslucentGreyTransmittance over the body): translation of the native parameters and the
 // container's timeline tracks at the dissolve age. Native: DissolveMask (SEQ_E_HexaWipe_TFX) at DM_ScaleU/V, HexaFade, EdgeColor,
 // EdgeThicknes, Emissive Brightness and EmissiveTP. Reconstructed (graph not exported): opacity = saturate(mask x HexaFade); an edge glow
 // over 1/EdgeThicknes (in mask x HexaFade units) past the dissolve front, EdgeColor x EmissiveTP x Emissive Brightness; the body keeps its
 // own lit albedo. Not reproduced: the Emissive Color ripple (SEQ_X_HexaFlowRipple_TFX, TextureScale), RimColor/RimExp/RimFade fresnel,
 // ColorBG, HighlightColor and OpacityTP - how the graph combines them is unknown, and guessing overexposed the whole body.
 void SetIsoDissolve(NativeVfxScene.IsoDissolveParameters p,float age)
 {
  var mask=FxTexture(p.Mask,255);var ripple=FxTexture(p.Ripple,0);GL.ActiveTexture(TextureUnit.Texture11);GL.BindTexture(TextureTarget.Texture2D,mask);GL.ActiveTexture(TextureUnit.Texture12);GL.BindTexture(TextureTarget.Texture2D,ripple);GL.ActiveTexture(TextureUnit.Texture0);
  GL.Uniform1(fxDetailTextureLoc,11);GL.Uniform1(fxFlowLoc,12);var hexa=NativeVfx.EvalCurve(p.HexaFade,age,1000);var scale=NativeVfx.EvalCurve(p.TextureScale,age,1);var emissive=NativeVfx.EvalCurve(p.Emissive,age,0);
  GL.Uniform3(fxBaseLoc,(float)p.ColorBG.X,(float)p.ColorBG.Y,(float)p.ColorBG.Z);GL.Uniform3(fxRimLoc,(float)p.Rim.X,(float)p.Rim.Y,(float)p.Rim.Z);GL.Uniform3(fxEdgeLoc,(float)p.Edge.X,(float)p.Edge.Y,(float)p.Edge.Z);
  GL.Uniform4(fxShapeLoc,(float)hexa,(float)scale,(float)NativeVfx.EvalCurve(p.Opacity,age,0),(float)emissive);GL.Uniform4(fxDetailLoc,(float)p.ScaleU,(float)p.ScaleV,(float)p.EdgeThickness,(float)p.RimExp);GL.Uniform4(fxBrightLoc,(float)(emissive*p.EmissiveBrightness),0f,0f,0f);
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;lastFxMaterial=null;
 }
 int FxTexture(string? file,byte fallback)
 {
  var key=file??"flat:"+fallback;if(fxTextures.TryGetValue(key,out var texture))return texture;byte[] px;int w,h;
  if(file is not null&&File.Exists(file)){using var stream=File.OpenRead(file);var bmp=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);w=bmp.PixelWidth;h=bmp.PixelHeight;px=new byte[w*h*4];bmp.CopyPixels(px,w*4,0);}
  else{w=h=1;px=[fallback,fallback,fallback,255];}
  GL.ActiveTexture(TextureUnit.Texture0);texture=UploadBgra(w,h,px);fxTextures.Add(key,texture);ResetDrawState();return texture;
 }
 void SetScreenBuff(NativeVfx.ScreenBuffParameters p,string material)
 {
  var a=FxTexture(p.TextureA,255);var flow=FxTexture(p.Flow,128);var gradient=FxTexture(p.ColorGradient,255);var alpha=FxTexture(p.AlphaGradient,255);
  GL.ActiveTexture(TextureUnit.Texture11);GL.BindTexture(TextureTarget.Texture2D,a);GL.ActiveTexture(TextureUnit.Texture12);GL.BindTexture(TextureTarget.Texture2D,flow);GL.ActiveTexture(TextureUnit.Texture13);GL.BindTexture(TextureTarget.Texture2D,gradient);GL.ActiveTexture(TextureUnit.Texture14);GL.BindTexture(TextureTarget.Texture2D,alpha);GL.ActiveTexture(TextureUnit.Texture0);
  if(lastFxMaterial!=material)
  {
   GL.Uniform1(fxDetailTextureLoc,11);GL.Uniform1(fxFlowLoc,12);GL.Uniform1(fxGradientLoc,13);GL.Uniform1(fxAlphaLoc,14);
   GL.Uniform3(fxBaseLoc,(float)p.Color.X,(float)p.Color.Y,(float)p.Color.Z);GL.Uniform3(fxRimLoc,(float)p.ColorB.X,(float)p.ColorB.Y,(float)p.ColorB.Z);GL.Uniform3(fxEdgeLoc,(float)p.GradientColor,(float)p.GradientColorB,0f);
   GL.Uniform4(fxShapeLoc,(float)p.APower,(float)p.AMultiply,(float)p.DissolveAdd,0f);GL.Uniform4(fxDetailLoc,(float)p.ATile[0],(float)p.ATile[1],(float)p.AScroll[0],(float)p.AScroll[1]);GL.Uniform4(fxBrightLoc,(float)p.BTile[0],(float)p.BTile[1],(float)p.BScrollV,(float)p.BMultiplyU);lastFxMaterial=material;
  }
  GL.Uniform1(fxTimeLoc,fxTime);Blend(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;
 }
 // Mode 4 (NativeVfx.TrailParameters): A -> unit 12, B -> unit 13, the TextureC stamp -> unit 11; per-texture tile/offset/scroll/power/
 // multiply in uFxTex; the particle colour arrives as the material colour and AlphaScrollV per vertex. uFxTex[6] = (C time scroll U/V,
 // tar flag, 0): tar stamps scroll with time and wrap, tar ramps are sampled clamped.
 void SetTrail(NativeVfx.TrailParameters p,string material)
 {
  var a=FxTexture(p.A,255);var b=FxTexture(p.B,255);var c=FxTexture(p.C,0);
  GL.ActiveTexture(TextureUnit.Texture11);GL.BindTexture(TextureTarget.Texture2D,c);GL.ActiveTexture(TextureUnit.Texture12);GL.BindTexture(TextureTarget.Texture2D,a);GL.ActiveTexture(TextureUnit.Texture13);GL.BindTexture(TextureTarget.Texture2D,b);GL.ActiveTexture(TextureUnit.Texture0);
  if(lastFxMaterial!=material)
  {
   GL.Uniform1(fxDetailTextureLoc,11);GL.Uniform1(fxFlowLoc,12);GL.Uniform1(fxGradientLoc,13);GL.Uniform3(fxBaseLoc,(float)p.Color.X,(float)p.Color.Y,(float)p.Color.Z);GL.Uniform3(fxRimLoc,(float)p.ColorB.X,(float)p.ColorB.Y,(float)p.ColorB.Z);
   GL.Uniform4(fxShapeLoc,p.CAlphaFromRed?1f:0f,p.ScrollU?1f:0f,0f,0f);var t=p.ATex.Concat(p.BTex).Concat(p.CTex).Concat([p.CScroll?[0]??0,p.CScroll?[1]??0,p.Tar?1:0,0]).Select(x=>(float)x).ToArray();if(fxTexLoc>=0)GL.Uniform4(fxTexLoc,7,t);lastFxMaterial=material;
  }
  GL.Uniform1(fxTimeLoc,fxTime);GL.BlendFunc(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;
 }
 void SetFx(GpuMaterial material)
 {
  if(fxModeLoc<0)return;var buff=material.FxMode==2&&NativeVfx.DrawAvailable?NativeVfx.LoadBundled().ScreenBuff(material.FxMaterial):null;var iso=material.FxMode==3?NativeVfxScene.IsoDissolve(material.FxMaterial):null;var trail=material.FxMode==6&&NativeVfx.DrawAvailable?NativeVfx.LoadBundled().Trail(material.FxMaterial):null;var mode=material.FxMode==4&&material.Smoke is not null&&!SmokeAsMaterialForChecks?4:material.FxMode==1&&DismissFx() is not null?1:buff is not null?2:iso is not null?3:trail is not null?6:material.FxMode==FxHdrCoverage&&material.NativeParticle?FxHdrCoverage:0;
  if(lastFxMode!=mode){GL.Uniform1(fxModeLoc,mode);lastFxMode=mode;lastFxMaterial=null;}
  if(mode==3&&iso is not null){SetIsoDissolve(iso,material.FxAge);return;}
  if(mode==4){SetSmoke(material.Smoke!);return;}
  if(mode==2&&buff is not null){SetScreenBuff(buff,material.FxMaterial!);return;}
  if(mode==6&&trail is not null){SetTrail(trail,material.FxMaterial!);return;}
  // HDR coverage (GpuNativeVfx.HdrCoverage): the shader premultiplies and writes the coverage as alpha. Translucent parts draw over the
  // scene x (1 - coverage), additive parts are screened over it (src x (1 - dst) + dst). Scene-linear output uses native opacity and additive radiance.
  if(mode==FxHdrCoverage){Blend(material.NativeAdditive&&!HdrOutput?BlendingFactor.OneMinusDstColor:BlendingFactor.One,material.NativeAdditive?BlendingFactor.One:BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;return;}
  if(mode!=1)return;var p=DismissFxForRender()!;
  if(fxDetailTexture==0&&p.DetailFile is { } file&&File.Exists(file))
  {
   using var stream=File.OpenRead(file);var bmp=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);var px=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(px,bmp.PixelWidth*4,0);
   GL.ActiveTexture(TextureUnit.Texture11);fxDetailTexture=UploadBgra(bmp.PixelWidth,bmp.PixelHeight,px);GL.ActiveTexture(TextureUnit.Texture0);ResetDrawState();lastFxMode=mode;
  }
  GL.ActiveTexture(TextureUnit.Texture11);GL.BindTexture(TextureTarget.Texture2D,fxDetailTexture);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(fxDetailTextureLoc,11);
  lastFxMaterial=null;GL.Uniform3(fxBaseLoc,p.Base.X,p.Base.Y,p.Base.Z);GL.Uniform3(fxRimLoc,p.Rim.X,p.Rim.Y,p.Rim.Z);GL.Uniform3(fxEdgeLoc,p.Edge.X,p.Edge.Y,p.Edge.Z);GL.Uniform4(fxShapeLoc,p.AlphaMultiply,p.AlphaPower,p.RimPower,p.EdgePower);
  GL.Uniform4(fxDetailLoc,p.Detail.X,p.Detail.Y,p.Detail.Z,p.Detail.W);GL.Uniform4(fxBrightLoc,p.Brightness.X,p.Brightness.Y,p.Brightness.Z,p.Brightness.W);GL.Uniform1(fxTimeLoc,fxTime);GL.Uniform1(fxColorMulLoc,p.ColorMultiply);
  // GreyTransmittance: emissive adds, the scene behind is scaled by (1 - opacity).
  Blend(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);lastNativeAdditive=null;
 }
}
