using System.Text.Json;
namespace ValorantMvm;

// Native smoke materials: Clove (SMO_E_Smoke-CoverLayer_MAT / SMO_E_Smoke-Stripes_MAT), Miks (IRIS_E_SmokeProxy5_MAT / _Interior_MAT,
// Iris_E_SmokeProxy5_OuterLayer_MAT, Iris_E_Smoke_Intro_Wipe_MAT) and Jett (Jett_C_MainShape/MidLayer/SoftRim/Intro/Windstreak_Mat,
// 2_FresnelRimOutline), Brimstone (SmokeBomb, SmokeBomb_Dissipation_MAT, SmokeBomb_Interior_MAT). Parameter-level translation: the cooked material graphs are not exported, so every look reads the instance's exact
// scalar/vector parameters, static switches and textures by their native names, and the combination (the shared GLSL in GpuNativeSmoke.cs,
// used by raster and traced output alike) is a reconstruction. Texture roles that no parameter names (the parent graph's CUE4Parse
// ReferencedTextures) are assigned by asset name and are inferred: Clove SMO_SmokeBombPack01 = smoke detail, SMO_Noise_Contrast_High_Blurry
// = LUT noise, wraith_dissolve_height90 = dissolve noise, SMO_Stripes = stripe mask, SMO_SmokeBombPack03 = stripe distortion; Miks
// VFX_Iris_ripples = height ripple bands, IRIS_FlowMap = distortion, Iris_E_Smoke_InnerRipples = interior bands,
// Gradient_Vertical_Ramp_MiddleTight = wipe band. Named parameters (ColorTex, MidLayer_Lut, UnderLayerLayer_Lut, Nora LUT Texture,
// Stripe_LUT_Tex, Line_Tex, Distortion_Tex_GChannel, TextureA/B/C) are used in their named role.
// Dynamic: the material graph's own DynamicParameter names (CachedExpressionData.DynamicParameterNames, bundle dynamic_names).
// Sampling: each texture decodes sRGB only where the game's sampler does (TextureDecodes: SRGB on and a format with an sRGB variant).
// Params (16 vec4): 0..2 texture tile/scroll, 3..8 native colours/scalars per family, 9 particle DynamicParameter values by the graph's
// names (dissolve, ShadowStrength, Desaturation, Time; 1, 1, 0, -1 when the graph has no such parameter),
// 10 TeamColor (viewer relation), 11 particle colour/alpha, 12 sphere centre (app space) + radius, 13 (family, clip, flags, time scale),
// 14..15 family scalars. Slots 9..12 are per part (NativeVfxScene.AddSmokeMesh).
internal sealed partial class NativeVfx
{
 internal sealed record SmokeLook(string Material,int Family,string Parent,bool Shell,bool TwoSided,float Clip,string? A,string? B,string?[] Lut,string? Noise,float[] Params,string Roles,string[]? Dynamic=null);
 internal sealed record SmokeInstance(SmokeLook Look,float[] Params);
 internal static bool SmokesOn=>Environment.GetEnvironmentVariable("MVM_NATIVE_SMOKES_OFF")!="1";
 // Jett Fresnel_Alpha(_B) reading (see GpuNativeSmoke.cs): N.V-weighted by default; MVM_JETT_FRESNEL_RIM=1 = the earlier rim-weighted reading.
 internal static bool JettFresnelRim=>Environment.GetEnvironmentVariable("MVM_JETT_FRESNEL_RIM")=="1";
 static readonly (string Parent,int Family)[] SmokeParents=[("SMO_E_Smoke-CoverLayer_MAT",1),("SMO_E_Smoke-Stripes_MAT",2),("IRIS_E_SmokeProxy5_MAT",3),("IRIS_E_SmokeProxy5_Interior_MAT",4),("Iris_E_SmokeProxy5_OuterLayer_MAT",5),("Iris_E_Smoke_Intro_Wipe_MAT",6),
  ("Jett_C_MainShape_Mat",7),("Jett_C_MidLayer_Mat",7),("Jett_C_MidLayer_Outro_Mat",7),("Jett_C_SoftRim_Mat",7),("Jett_C_Intro_Mat",7),("Jett_C_Windstreak_Mat",7),("2_FresnelRimOutline_MI_V2",8),("2_FresnelRimOutline_MI",8),("SmokeBomb",10),("SmokeBomb_Dissipation_MAT",10),("SmokeBomb_Interior_MAT",11)];
 // Brimstone's see-through layers over the smoke's solid ball (fine lines, the first wisps, the shock ring, the fading copy of the ball).
 // How they fade is only in their graphs, so they are left out instead of drawn as solid balls.
 static readonly string[] SmokeLayers=["SmokeBomb_Dissipation_MAT","SmokeBomb_Interior_MAT","SmokeBomb_Trans_MAT","SmokeBomb_b_Trans_AllInOne_MAT","Sarge_E_SmokeBomb__SmokeRingImpact"];
 internal bool SmokeLayerLeftOut(string? material)=>material is not null&&materials.TryGetValue(material,out var m)&&SmokeLayers.Contains(SmokeParent(m),StringComparer.Ordinal)&&SmokeLookFor(material) is null;
 static string SmokeParent(JsonElement m)=>Field(m,"chain") is {ValueKind:JsonValueKind.Array} chain?chain.EnumerateArray().Select(c=>Text(c,"path")).LastOrDefault(p=>p is not null)?.Split('/')[^1]??"":"";
 static bool SolidSmoke(JsonElement m)=>Text(m,"blend") is { } blend&&(blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal)||blend.EndsWith("BLEND_Masked",StringComparison.Ordinal));
 // How the game samples a material texture, from its exported Texture2D metadata (bundle srgb/compression): true = decoded by an sRGB
 // sampler (SRGB on, BGRA8/DXT formats); false = read raw (SRGB off, or G8/BC4/BC5/HDR formats, which have no sRGB view; TC_Grayscale
 // with SRGB on is read raw, inferred for the PC D3D11 path); null = no metadata for that file.
 static readonly HashSet<string> RawFormats=new(StringComparer.Ordinal){"TC_Grayscale","TC_Displacementmap","TC_Alpha","TC_Normalmap","TC_DistanceFieldFont","TC_HDR","TC_HDR_Compressed","TC_HalfFloat","TC_Masks"};
 internal bool? TextureDecodes(JsonElement material,string? file)
 {
  if(file is null)return null;
  foreach(var section in new[]{"textures","texture_params"})if(Field(material,section) is {ValueKind:JsonValueKind.Object} list)foreach(var t in list.EnumerateObject())
   if(Text(t.Value,"file") is { } f&&TextureFile(f)==file&&Field(t.Value,"srgb") is {ValueKind:JsonValueKind.True or JsonValueKind.False} srgb)return srgb.ValueKind==JsonValueKind.True&&!RawFormats.Contains(Text(t.Value,"compression")??"TC_Default");
  return null;
 }
 internal static readonly string[] SmokeFamilyNames=["","Clove cover layer","Clove stripes","Miks exterior shell","Miks interior","Miks sound lines","Miks wipe","Jett TextureA/B/C layer","fresnel rim outline","plain ball","Brimstone shell","Brimstone interior"];internal const int PlainSmokeFamily=9;
 readonly Dictionary<string,SmokeLook?> smokeLooks=new(StringComparer.Ordinal);bool? smokeLooksRim;
 internal SmokeLook? SmokeLookFor(string? material)
 {
  if(material is null)return null;if(smokeLooksRim!=JettFresnelRim){smokeLooks.Clear();smokeLooksRim=JettFresnelRim;}if(smokeLooks.TryGetValue(material,out var cached))return cached;SmokeLook? look=null;
  if(materials.TryGetValue(material,out var m))
  {
   var parent=SmokeParent(m);var family=SmokeParents.FirstOrDefault(x=>x.Parent==parent).Family;
   if(family>0&&(family<PlainSmokeFamily||SolidSmoke(m)))look=BuildSmokeLook(material,m,family,parent);
  }
  smokeLooks[material]=look;return look;
 }
 SmokeLook BuildSmokeLook(string material,JsonElement m,int family,string parent)
 {
  float S(string n,double f)=>(float)(Scalar(m,n)??f);bool Has(string n)=>Scalar(m,n) is not null;bool W(string n)=>Field(Field(m,"switches"),n).ValueKind==JsonValueKind.True;
  (float R,float G,float B) C(string n,double r=0,double g=0,double b=0){var c=Color(m,n,out _);return c is { } v?((float)v.X,(float)v.Y,(float)v.Z):((float)r,(float)g,(float)b);}
  var p=new float[64];void Set(int slot,float x,float y,float z,float w){p[slot*4]=x;p[slot*4+1]=y;p[slot*4+2]=z;p[slot*4+3]=w;}void SetC(int slot,(float R,float G,float B) c,float w)=>Set(slot,c.R,c.G,c.B,w);
  var blend=Text(m,"blend")??"";var masked=blend.EndsWith("BLEND_Masked",StringComparison.Ordinal);var shell=masked||blend.EndsWith("BLEND_Opaque",StringComparison.Ordinal);
  var clip=masked?(float)Num(m,"clip",.3333):0f;var twoSided=Field(m,"two_sided").ValueKind==JsonValueKind.True;
  string? R(string asset)=>ReferencedTexture(m,asset);string? T(string name)=>TextureParam(m,name)??TexturePath(m,name);
  string? a=null,b=null,noise=null;string?[] lut=[];var speed=1f;var flags=0;string roles;
  switch(family)
  {
   case 1:
    a=R("SMO_SmokeBombPack01_TFX");b=R("SMO_Noise_Contrast_High_Blurry_Grayscale_TFX");lut=[T("ColorTex"),T("MidLayer_Lut"),T("UnderLayerLayer_Lut")];noise=R("wraith_dissolve_height90_Grayscale");speed=S("GLOBAL_Speed",1);
    Set(0,S("Smoke_Tex_ScaleX",1),S("Smoke_Tex_ScaleY",1),S("Smoke_Tex_Speed_U",0),S("Smoke_Tex_Speed_V",0));Set(1,S("Lut Tiling",1),S("Lut Tiling",1),0,0);Set(2,S("DissolveTex_Scale_U",1),S("DissolveTex_Scale_V",1),0,S("DissolveTex_Speed",0));
    SetC(3,C("Undertone"),S("SmokeTex_Undertone",0));SetC(4,C("DropShadowColor"),S("DropShadow_Intensity",0));SetC(5,C("RoundnessColor",1,1,1),S("Roundness Tweak",0));
    Set(6,S("DropShadowLength",.04),S("Lut Noise Intensity",1),S("Underlayer_ColorOverlay_Bloom",1),(W("Idle")?1:0)+(W("VerticalDissolve")?2:0));
    Set(7,S("SmokeTex_Intensity",.2),S("Core_Fresnel_Exponent",1),S("Core_Desaturation_Intensity",0),S("Vertical Gradient Intensity",0));
    Set(8,S("Shadow_Intensity",0),S("DissolveTex_Intensity",.25),S("Dissolve_MidLayer_Offset",.7),S("Dissolve_UnderLayer_Offset",.5));Set(14,S("DropShadow_Sharpness",.015),S("TEST_DissolveOffsetValue",0),0,0);
    roles="ColorTex/MidLayer_Lut/UnderLayerLayer_Lut (named) stacked as the cover/mid/under-layer LUT rows; SMO_SmokeBombPack01 smoke detail, SMO_Noise_Contrast_High_Blurry LUT noise, wraith_dissolve_height90 dissolve noise (inferred roles)";break;
   case 2:
    a=R("SMO_Stripes_TFX");b=R("SMO_SmokeBombPack03_TFX");lut=[T("ColorTex")];noise=R("wraith_dissolve_height90_Grayscale");speed=S("GLOBAL_Speed",1);
    Set(0,S("Stripe_Tex_Scale_U",1),S("Stripe_Tex_Scale_V",1),S("Stripe_Tex_Speed_U",0),S("Stripe_Tex_Speed_V",0));Set(1,S("StripeDistortion_Tex_Scale_U",1),S("StripeDistortion_Tex_Scale_V",1),0,0);Set(2,1,1,0,0);
    SetC(3,C("ShadowColor"),S("Shadow_Intensity",0));SetC(4,C("DropShadowColor"),S("DropShadow_Intensity",0));SetC(5,C("Undertone"),S("SmokeTex_Undertone",0));Set(6,S("Desaturation_Multiplier",0),S("SmokeTex_Opacity",0),0,0);
    Set(7,S("Stripes_Width",.3),S("Stripes Softness",.04),S("DistortionStrength",0),S("DropShadow Softness",.07));Set(8,S("ColorScale",1),S("ColorSpeed",0),S("VerticalDissolve_Scale",-800),S("Dissolve Sharpness",.35));
    roles="ColorTex (named) stripe colour LUT; SMO_Stripes stripe mask, SMO_SmokeBombPack03 stripe distortion, wraith_dissolve_height90 dissolve noise (inferred roles)";break;
   case 3:
    a=R("VFX_Iris_ripples_TFX");b=R("IRIS_FlowMap_TFX");lut=[T("Nora LUT Texture")];noise=R("VFX_Iris_sphere_TFX");
    Set(0,S("TFX_Scale",1),S("TFX_Scale",1),0,0);Set(1,1,1,0,0);Set(2,1,1,0,0);SetC(3,C("Background Color"),0);SetC(4,C("Center Gradient Color"),0);SetC(5,C("Hard Fresnel Color"),0);SetC(6,C("Soft Fresnel Color"),0);SetC(7,C("Top/Bottom Gradient Color"),0);SetC(8,C("Nora_Allycolor"),S("Scale",1));
    roles="Nora LUT Texture (named) on VFX_Iris_ripples height bands; IRIS_FlowMap distortion (inferred roles)";break;
   case 4:
    a=R("Iris_E_Smoke_InnerRipples_TFX");b=T("Distortion_Tex_GChannel");lut=[T("Stripe_LUT_Tex")];
    Set(0,1,1,0,0);Set(1,S("Dist_X_Tile",1),S("Dist_Y_Tile",1),S("Dist_X_Speed",0),S("Dist_Y_Speed",0));SetC(3,C("Background_Color"),0);Set(7,S("Dist_Strength",0),0,0,0);
    roles="Stripe_LUT_Tex and Distortion_Tex_GChannel (named); Iris_E_Smoke_InnerRipples interior bands (inferred role)";break;
   case 5:
    a=T("Line_Tex");b=T("Distortion_Tex_GChannel");speed=S("GlobalTime",1);
    Set(0,S("Line_Tile",1),S("Line_Tile",1),S("Line_X_Speed",0),S("Line_Y_Speed",0));Set(1,S("Dist_X_Tile",1),S("Dist_Y_Tile",1),S("Dist_X_Speed",0),S("Dist_Y_Speed",0));SetC(3,C("Color",1,1,1),0);
    Set(7,S("Dist_Strength",0),S("SeamPosition",0),S("Sine_Time",0),S("FadeDistance",0));Set(8,W("Use_Floorband")?1:0,0,0,0);roles="Line_Tex and Distortion_Tex_GChannel (named); lines run as height rings (inferred mapping)";break;
   case 6:
    a=R("Gradient_Vertical_Ramp_MiddleTight_TFX");b=R("IRIS_FlowMap_TFX");Set(1,1,1,0,0);Set(7,S("X_Offset",0),W("Outro")?1:0,0,0);roles="Gradient_Vertical_Ramp_MiddleTight wipe band driven by the Y_Offset dynamic parameter (inferred role)";break;
   case 7:
    a=T("TextureA");b=T("TextureB");noise=TexturePath(m,"TextureC");flags=(noise is not null?4:0)+(W("Fresnel_Alpha Invert")?8:0)+(JettFresnelRim?16:0);
    Set(0,S("TextureAUtile",1),S("TextureAVtile",1),S("TextureAUScoll",0)*S("TextureAScollSpeed",1),S("TextureAVScoll",0)*S("TextureAScollSpeed",1));
    Set(1,S("TextureBUtile",1),S("TextureBVtile",1),S("TextureBUScoll",0)*S("TextureBScollSpeed",1),S("TextureBVScoll",0)*S("TextureBScollSpeed",1));
    Set(2,S("TextureCUtile",1),S("TextureCVtile",1),S("TextureCUScoll",0)*S("TextureCScollSpeed",1),S("TextureCScoll",0)*S("TextureCScollSpeed",1));
    SetC(3,C("ColorA",1,1,1),S("TextureA_Pwr",1));SetC(4,C("ColorB",1,1,1),S("TextureB_Pwr",1));SetC(5,C("ColorMultiply",1,1,1),S("TextureC_Pwr",1));
    Set(6,Has("Fresnel_Alpha Power")?S("Fresnel_Alpha Power",1):0,S("Fresnel_Alpha Multiply",1),Has("Fresnel_Alpha_B Power")?S("Fresnel_Alpha_B Power",1):0,S("Fresnel_Alpha_B Multiply",1));
    Set(7,S("TextureA_Multiply",1),S("TextureB_Multiply",1),S("TextureC_Multiply",1),S("Add on Alpha Texture",0));Set(8,S("AlphaDissolve",1),S("AlphaDissolveSharpness",1),S("GlobalOpacity",1),W("Fresnel_Alpha_B Invert")?1:0);
    Set(14,S("TextureA_Contrast",0),S("TextureB_Contrast",0),S("TextureC_Contrast",0),S("brightness",1));Set(15,S("TextureAUOffset",0),S("TextureAVOffset",0),S("TextureBUOffset",0),S("TextureBVOffset",0));
    roles="TextureA/TextureB/TextureC (named): ColorB->ColorA ramp by TextureA; AlphaDissolve x the graph's AlphaDissolve DynamicParameter sets the dissolve threshold on TextureB (+ Add on Alpha Texture, AlphaDissolveSharpness); TextureC opacity only where an instance sets it (the parent default vignette is unused); opacity x particle alpha x Fresnel_Alpha x Fresnel_Alpha_B (Riot ShaderPreset functions, no cooked graph), each read as N.V^Power x Multiply or (1 - N.V)^Power x Multiply when inverted, so the 3.4 m layers are dense with soft edges over the 1.5 m masked core and SoftRim (Fresnel_Alpha_B inverted) is a band near the silhouette (inferred reading and combination; MVM_JETT_FRESNEL_RIM=1 = the earlier rim-weighted reading)";break;
   case 10:
    a=R("T_Sarge_SmokeBomb_Pack");flags=a is null?0:4;a??=T("EmissiveA Texture");b=T("TeamColorMask");noise=T("TextureC");
    Set(0,S("EmissiveA Scale U",3),S("EmissiveA Scale V",3),S("EmissiveA Scroll U",-.13)*S("EmissiveA Scroll Speed",4),S("EmissiveA Scroll V",.13)*S("EmissiveA Scroll Speed",4));
    Set(1,S("TextureCUtile",1),S("TextureCVtile",.3),S("TextureCUScoll",-.3),S("TextureCVScoll",.3));Set(2,S("TextureCUtile Twist",.5),0,0,0);
    SetC(3,C("ColorA",.302083,.203374,.158908),S("EmissiveA_Power",1.586397));SetC(4,C("ColorD_B",.213542,.13763,.103434),S("EmissiveA_Multiply",2));SetC(5,C("ColorC_D",.098958,.030733,0),S("OutlineValueMultiply",.5));
    Set(6,S("TeamColorMaskMultiply",3.5),0,0,0);roles="T_Sarge_SmokeBomb_Pack (or EmissiveA Texture, TeamColorMask and TextureC): green the smoke's own brightness, blue the gaps between its puffs (team colour), red the dissolve; ColorA the smoke, ColorD_B the rim, ColorC_D its outermost edge (inferred roles)";break;
   case 11:
    a=T("EmissiveA Texture");noise=T("TextureC");Set(0,S("EmissiveA Scale U",1),S("EmissiveA Scale V",1),S("EmissiveA Scroll U",-.1)*S("EmissiveA Scroll Speed",1.1),S("EmissiveA Scroll V",.1)*S("EmissiveA Scroll Speed",1.1));
    Set(1,S("TextureCUtile",1),S("TextureCVtile",.2),S("TextureCUScoll",-.3),S("TextureCVScoll",.3));Set(2,S("TextureCUtile Twist",.52),0,0,0);SetC(3,(1,1,1),S("EmissiveA_Power",.8));SetC(4,(0,0,0),S("EmissiveA_Multiply",5));
    roles="EmissiveA Texture the inside of the smoke, TextureC its dissolve (named); the brightness of the inside is a guess";break;
   default:
    Set(7,S("Opacity Rim Fresnel",1),S("Opacity Rim Power",2),S("Opacity Rim Reverse Fresnel",0),S("Opacity Rim Reverse Power",1));Set(8,S("Opacity Rim Multiply",1),0,0,0);SetC(3,C("Opacity",1,1,1),0);roles="fresnel rim opacity from the Opacity Rim parameters";break;
  }
  // sRGB decode per texture as the game samples it (bundle srgb/compression from the exported Texture2D metadata); without metadata the
  // earlier reading: masks and noise raw, LUT rows and Miks's line mask decoded.
  flags+=((TextureDecodes(m,a)??family==5)?32:0)+((TextureDecodes(m,b)??false)?64:0)+((TextureDecodes(m,noise)??false)?128:0)+((lut.Select(f=>TextureDecodes(m,f)).FirstOrDefault(x=>x is not null)??true)?256:0);
  Set(13,family,clip,(shell?1:0)+(twoSided?2:0)+flags,speed);
  var dynamic=Field(m,"dynamic_names") is {ValueKind:JsonValueKind.Array} dn?dn.EnumerateArray().Select(x=>x.GetString()??"").ToArray():null;
  return new(material,family,parent,shell,twoSided,clip,a,b,lut,noise,p,roles,dynamic);
 }
}
