using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Draws the map's light glows, water, mist and holograms (MapSurfaces) with the shaders the map tools translated from the installed game. They
// expect the game's own frame: centimetres with Y to the other side, the camera at the origin, depth as nearest distance / distance, and pixels
// counted from the top. All surfaces go into one half-float picture of light and cover, in linear scene values, over the finished solid world;
// that picture is then laid over the frame the way smoke is, or handed to the path tracer, which shows it in front of what its first ray met.
// MVM_MAP_SURFACES_OFF=1 leaves them out.
sealed partial class GpuWorldRenderer
{
 // ---- what the shaders are told about the camera (pure numbers, checked without a GPU)
 internal const float SurfaceNearCm=10;internal const int SurfaceViewRows=320,SurfacePrimitiveRows=64,SurfaceFogRows=32,SurfaceMeshRows=8,SurfaceFadeRows=8,SurfaceSunRows=64,SurfaceMirroredRows=16,SurfaceIndirectRows=16;
 // A direction or place of this program's world in the game's: the same axes with Y turned over.
 static Vector3D GameSide(Vector3D v)=>new(v.X,-v.Y,v.Z);
 internal static float[] SurfaceView(CameraPose pose,int width,int height,double seconds)
 {
  var rows=new float[SurfaceViewRows*4];void Set(int row,double x,double y,double z,double w){rows[row*4]=(float)x;rows[row*4+1]=(float)y;rows[row*4+2]=(float)z;rows[row*4+3]=(float)w;}void Axis(int row,Vector3D v,double w=0)=>Set(row,v.X,v.Y,v.Z,w);
  var basis=NativeStage.CameraBasis(pose);var f=basis.Forward;var u=basis.Up;var r=Vector3D.CrossProduct(f,u);r.Normalize();f=GameSide(f);u=GameSide(u);r=GameSide(r);
  var across=1/Math.Tan(pose.Fov*Math.PI/360);var up=across*width/height;var eye=GameSide(new(pose.X,pose.Y,pose.Z));
  // World (camera at the origin) to clip: a row vector times rows of axes.
  Set(0,r.X*across,u.X*up,0,f.X);Set(1,r.Y*across,u.Y*up,0,f.Y);Set(2,r.Z*across,u.Z*up,0,f.Z);Set(3,0,0,SurfaceNearCm,0);
  // The same for a place counted from the world's own origin; then the camera's axes both ways (the game keeps each twice).
  double Along(Vector3D v)=>-Vector3D.DotProduct(eye,v);Set(20,r.X*across,u.X*up,0,f.X);Set(21,r.Y*across,u.Y*up,0,f.Y);Set(22,r.Z*across,u.Z*up,0,f.Z);Set(23,Along(r)*across,Along(u)*up,SurfaceNearCm,Along(f));
  foreach(var row in new[]{28,36}){Set(row,r.X,u.X,f.X,0);Set(row+1,r.Y,u.Y,f.Y,0);Set(row+2,r.Z,u.Z,f.Z,0);Set(row+3,0,0,0,1);}
  foreach(var row in new[]{32,40}){Axis(row,r);Axis(row+1,u);Axis(row+2,f);Set(row+3,0,0,0,1);}
  Set(44,across,0,0,0);Set(45,0,up,0,0);Set(46,0,0,0,1);Set(47,0,0,SurfaceNearCm,0);
  Set(52,1/across,0,0,0);Set(53,0,1/up,0,0);Set(54,0,0,0,1/SurfaceNearCm);Set(55,0,0,1,0);
  Axis(82,f);Axis(83,u);Axis(84,r);
  // A pixel (counted from the top left) and its depth back to the world, the camera at the origin; to be divided by the last number.
  Set(60,2/across/width*r.X,2/across/width*r.Y,2/across/width*r.Z,0);Set(61,-2/up/height*u.X,-2/up/height*u.Y,-2/up/height*u.Z,0);Set(62,0,0,0,1/SurfaceNearCm);Axis(63,f-r/across+u/up);
  Set(87,0,0,1/SurfaceNearCm,-1e-8);Set(88,.5,-.5,.5,.5);
  Axis(89,eye);Axis(91,eye);Axis(92,-eye);
  Set(145,width,height,1d/width,1d/height);Set(148,width,height,1d/width,1d/height);Set(149,.5/width,.5/height,1-.5/width,1-.5/height);Set(152,0,0,1,1);
  // Nothing overrides a material's own normal and roughness; front sides count as front; the match's time.
  Set(153,0,0,0,1);Set(155,0,0,0,1);Set(156,0,1,0,0);Set(158,0,0,0,1);Set(159,SurfaceNearCm,seconds,seconds,0);
  return rows;
 }
 // For what takes light: how strong the sky is, and how much of what a rough surface mirrors is left (the engine's own limits; the game's are not known).
 internal static void SurfaceSkyRows(float[] rows,(float R,float G,float B) sky)
 {
  void Set(int row,float x,float y,float z,float w){rows[row*4]=x;rows[row*4+1]=y;rows[row*4+2]=z;rows[row*4+3]=w;}
  Set(174,1,1,1,1);Set(203,sky.R,sky.G,sky.B,1);Set(212,0,0,1,0);Set(214,5,-.5f,10000,0);
 }
 // The sun (its light, the way to it, how strongly it glints, the one group of lights everything belongs to), then what is mirrored: how many sizes the
 // picture of the sky has, 0 when the map has none.
 internal static float[] SurfaceLight((Vector3D To,float R,float G,float B) sun,int skySide)
 {
  var rows=new float[(SurfaceSunRows+SurfaceMirroredRows)*4];(rows[0],rows[1],rows[2],rows[3])=(sun.R,sun.G,sun.B,1);var to=GameSide(sun.To);(rows[4],rows[5],rows[6],rows[7])=((float)to.X,(float)to.Y,(float)to.Z,0);
  rows[14]=1;rows[37*4]=BitConverter.Int32BitsToSingle(1);var sky=SurfaceSunRows*4;(rows[sky],rows[sky+1],rows[sky+2],rows[sky+3])=(1,skySide>0?(float)Math.Log2(skySide)+1:0,0,0);return rows;
 }
 (Vector3D To,float R,float G,float B) sheetSun=(new(0,0,1),0,0,0);(float R,float G,float B) surfaceSky;
 // What shines on the sheets of this frame.
 void SheetLight(CompositionSettings environment)
 {
  if(sourceLight is null){sheetSun=(new(0,0,1),0,0,0);return;}var (r,g,b)=SunLmForAtmosphere(environment);var to=-EnvironmentSunDirection(environment,sourceLight.SunDirectionNative);to.Normalize();sheetSun=(to,(float)(r*Math.PI),(float)(g*Math.PI),(float)(b*Math.PI));
 }
 // One placed surface. The matrix is the mesh's axes and place in the game's world.
 internal static float[] SurfacePrimitive(MapSurfaces.Draw draw,MapSurfaces.Mesh mesh)
 {
  var rows=new float[SurfacePrimitiveRows*4];var m=draw.Matrix;double Length(int r)=>Math.Sqrt(m[r*3]*m[r*3]+m[r*3+1]*m[r*3+1]+m[r*3+2]*m[r*3+2]);
  for(var r=0;r<4;r++)for(var c=0;c<3;c++)rows[(2+r)*4+c]=(float)m[r*3+c];rows[5*4+3]=1;
  var mirrored=Vector3D.DotProduct(Vector3D.CrossProduct(new(m[0],m[1],m[2]),new(m[3],m[4],m[5])),new(m[6],m[7],m[8]))<0;
  rows[0]=BitConverter.UInt32BitsToSingle(0x8000u|(mirrored?0x40u:0));
  for(var r=0;r<3;r++)rows[22*4+r]=Length(r) is >1e-9 and var n?(float)(1/n):0;
  // The way back into the mesh, the middle and size of what is drawn, the place of its owner, where its Z axis points, the mesh's own corners.
  var back=new Matrix3D(m[0],m[1],m[2],0,m[3],m[4],m[5],0,m[6],m[7],m[8],0,m[9],m[10],m[11],1);if(back.HasInverse){back.Invert();double[] b=[back.M11,back.M12,back.M13,back.M21,back.M22,back.M23,back.M31,back.M32,back.M33,back.OffsetX,back.OffsetY,back.OffsetZ];for(var r=0;r<4;r++)for(var c=0;c<3;c++)rows[(6+r)*4+c]=(float)b[r*3+c];rows[9*4+3]=1;}
  var (middle,radius)=SurfaceBall(draw,mesh);rows[23*4]=(float)middle.X;rows[23*4+1]=(float)middle.Y;rows[23*4+2]=(float)middle.Z;rows[23*4+3]=(float)radius;
  for(var c=0;c<3;c++){rows[24*4+c]=(float)m[9+c];rows[25*4+c]=(float)(m[6+c]*rows[22*4+2]);rows[29*4+c]=(float)mesh.Low[c];rows[30*4+c]=(float)mesh.High[c];}
  Array.Copy(draw.Values,0,rows,39*4,MapSurfaces.CustomValues);rows[50*4]=1;return rows;
 }
 internal static float[] SurfaceFog(SourceFog.Fog? fog,double eyeZ)
 {
  var rows=new float[SurfaceFogRows*4];void Set(int row,double x,double y,double z,double w){rows[row*4]=(float)x;rows[row*4+1]=(float)y;rows[row*4+2]=(float)z;rows[row*4+3]=(float)w;}
  Set(3,0,0,0,1);Set(5,0,0,1,-1);if(fog is null)return rows;double density=fog.Density/1000,falloff=fog.HeightFalloff/1000;var c=fog.InscatteringLinear;
  Set(1,density*Math.Pow(2,-Math.Max(-127,falloff*(eyeZ-fog.FogHeightCm))),falloff,0,fog.StartDistanceCm);Set(3,c.R,c.G,c.B,1-fog.MaxOpacity);Set(4,density,fog.FogHeightCm,0,0);return rows;
 }
 // Farther than the game draws it, or outside the picture. The box is the mesh's, turned into the game's world.
 internal static bool SurfaceShown(Vector3D middle,double radius,Vector3D eye,double nearest,double farthest)
 {
  var distance=(middle-eye).Length;return (farthest<=0||distance<=farthest)&&(nearest<=0||distance>=nearest)&&radius>0;
 }

 // ---- pictures of the frame
 const string SurfaceDepthFragment="""
  #version 430 core
  uniform sampler2D uDepth,uHits;uniform bool uTraced;uniform vec4 uLens;uniform vec2 uSize;out float outDepth;
  // Rows count from the top. A raster depth is this program's own (nearest 1 cm, farthest uLens.x); a traced one is the summed length of the rays.
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);float cm;
   if(uTraced){float hits=texelFetch(uHits,p,0).a;if(hits<0.5){outDepth=0.0;return;}
    vec2 at=(vec2(p)+0.5)/uSize*2.0-1.0;cm=texelFetch(uDepth,p,0).a/hits/length(vec3(at*uLens.zw,1.0));}
   else{float d=texelFetch(uDepth,ivec2(p.x,int(uSize.y)-1-p.y),0).r;if(d>=1.0){outDepth=0.0;return;}float z=d*2.0-1.0;cm=2.0*uLens.x/((uLens.x+1.0)-z*(uLens.x-1.0));}
   outDepth=cm>0.0?uLens.y/cm:0.0;}
  """;
 // The other way round than SurfaceDepthFragment: from the game's depth to this program's own.
 const string SurfaceSolidFragment="""
  #version 430 core
  uniform sampler2D uSolid;uniform vec2 uLens;
  void main(){float near=texelFetch(uSolid,ivec2(gl_FragCoord.xy),0).r*2.0-1.0;if(near<=0.0)discard;float cm=uLens.y/near;gl_FragDepth=clamp((((uLens.x+1.0)-2.0*uLens.x/cm)/(uLens.x-1.0)+1.0)*0.5,0.0,1.0);}
  """;
 const string SurfaceComposeFragment="""
  #version 430 core
  uniform sampler2D uSheets,uThrough,uBehind,uInvLut;uniform int uLinear;uniform float uExposure,uAmount;out vec4 outColor;
  TONEMAP
  float inverse(float d){return texture(uInvLut,vec2((clamp(d,0.0,1.0)*1023.0+0.5)/1024.0,0.5)).r;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec4 s=texelFetch(uSheets,p,0)*uAmount;vec3 T=mix(vec3(1.0),max(texelFetch(uThrough,p,0).rgb,vec3(0.0)),uAmount);
   if(max(s.r,max(s.g,s.b))<=0.0&&T==vec3(1.0))discard;vec3 F=max(s.rgb,vec3(0.0))*uExposure;float a=clamp(1.0-min(T.r,min(T.g,T.b)),0.0,1.0);
   if(uLinear>0){outColor=uLinear==1?vec4(T,1.0-a):vec4(F,a);return;}
   vec4 D=texelFetch(uBehind,p,0);vec3 G=vec3(inverse(D.r),inverse(D.g),inverse(D.b)),B=G;for(int i=0;i<2;i++){vec3 R=acesTonemap(B);B=max(B+G-vec3(inverse(R.r),inverse(R.g),inverse(R.b)),vec3(0.0));}
   outColor=vec4(acesTonemap(F+T*B),a+D.a*(1.0-a));}
  """;
 // The frame behind the abilities as light again, in the units their shaders work in: for the ones that bend, split or tint what lies behind them.
 const string SurfaceBehindLightFragment="""
  #version 430 core
  uniform sampler2D uBehind,uInvLut;uniform int uLinear,uTurned;uniform float uExposure;out vec4 light;
  TONEMAP
  float inverse(float d){return texture(uInvLut,vec2((clamp(d,0.0,1.0)*1023.0+0.5)/1024.0,0.5)).r;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);if(uTurned!=0)p.y=textureSize(uBehind,0).y-1-p.y;vec4 D=texelFetch(uBehind,p,0);vec3 B=D.rgb;
   if(uLinear==0){vec3 G=vec3(inverse(D.r),inverse(D.g),inverse(D.b));B=G;for(int i=0;i<2;i++){vec3 R=acesTonemap(B);B=max(B+G-vec3(inverse(R.r),inverse(R.g),inverse(R.b)),vec3(0.0));}}
   light=vec4(max(B,vec3(0.0))/uExposure,1.0);}
  """;
 // `from` holds the frame, `linear` whether it is light already (after the exposure) or a finished picture, `turned` whether its first row is the top one.
 void BehindAsLight(int from,bool linear,bool turned,int width,int height)
 {
  if(surfaceBehindLightProgram==0)surfaceBehindLightProgram=Link(AtmSkyVertex,SurfaceBehindLightFragment.Replace("TONEMAP",SurfaceTonemapGlsl()));
  if(surfaceBehindLightTex==0||surfaceBehindLightW!=width||surfaceBehindLightH!=height)
  {
   SurfaceTarget(ref surfaceBehindLightTex,ref surfaceBehindLightFbo,PixelInternalFormat.Rgba16f,width,height);(surfaceBehindLightW,surfaceBehindLightH)=(width,height);GL.BindTexture(TextureTarget.Texture2D,surfaceBehindLightTex);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  }
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,surfaceBehindLightFbo);GL.Viewport(0,0,width,height);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);
  GL.UseProgram(surfaceBehindLightProgram);int P(string n)=>GL.GetUniformLocation(surfaceBehindLightProgram,n);var lut=SmokeInvLut();GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,lut);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,from);
  GL.Uniform1(P("uBehind"),0);GL.Uniform1(P("uInvLut"),1);GL.Uniform1(P("uLinear"),linear?1:0);GL.Uniform1(P("uTurned"),turned?1:0);GL.Uniform1(P("uExposure"),LightmapExposure);GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
 }
 void CopyBehind(int draw,int[] viewport,int width,int height)
 {
  var kind=HdrOutput?PixelInternalFormat.Rgba16f:DeepDisplayOutput?PixelInternalFormat.Rgba16:PixelInternalFormat.Rgba8;
  if(surfaceBehindTex==0||surfaceBehindW!=width||surfaceBehindH!=height||surfaceBehindKind!=kind){SurfaceTarget(ref surfaceBehindTex,ref surfaceBehindFbo,kind,width,height);(surfaceBehindW,surfaceBehindH,surfaceBehindKind)=(width,height,kind);}
  GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,surfaceBehindFbo);GL.BlitFramebuffer(viewport[0],viewport[1],viewport[0]+width,viewport[1]+height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
 }
 sealed record SurfaceProgram(int Id,MapSurfaces.Shader Shader,int PixelLoc,int TurnedLoc,int StrengthLoc);
 sealed record SurfaceMesh(int VertexArray,int[] Buffers,int[] Textures);// texture coordinates, tangents, colours
 sealed record SurfaceDraw(MapSurfaces.Draw Draw,Vector3D Middle,double Radius,int PrimitiveOffset);
 MapSurfaces? mapSurfaces;SurfaceProgram?[] surfacePrograms=[];SurfaceMesh[] surfaceMeshes=[];SurfaceDraw[] surfaceDraws=[];int[][] surfacePictures=[];int[] surfaceValueOffsets=[],surfaceMeshOffsets=[];int surfaceFadeOffset;
 int surfaceSolidTex,surfaceSolidProgram;bool surfaceSolids;int surfaceStatic,surfaceView,surfaceFog,surfaceLight,surfaceNothing2D,surfaceNothing3D,surfaceDepthProgram,surfaceComposeProgram,surfaceFadeProgram,surfaceVao,surfaceDepthTex,surfaceDepthFbo,surfaceTex,surfaceFbo,surfaceThroughTex,surfaceW,surfaceH,surfaceBehindTex,surfaceBehindFbo,surfaceBehindW,surfaceBehindH,surfaceBehindLightTex,surfaceBehindLightFbo,surfaceBehindLightProgram,surfaceBehindLightW,surfaceBehindLightH;PixelInternalFormat surfaceBehindKind;(int Volume,int Flat) surfaceNoise;
 // Why the map's light sheets and water are not shown although the map has them.
 internal string? MapSurfaceProblem {get;private set;}
 internal int MapSurfaceCount=>surfaceDraws.Length;internal int LastMapSurfacesDrawn {get;private set;}
 static bool SurfacesOff=>Environment.GetEnvironmentVariable("MVM_MAP_SURFACES_OFF")=="1";
 void LoadMapSurfaces()
 {
  if(mapPack?.Has(MapSurfaces.LayerName)!=true)return;GL.GetInteger(GetPName.MajorVersion,out int major);GL.GetInteger(GetPName.MinorVersion,out int minor);
  if(major*10+minor<43){Missing("this graphics driver is older than OpenGL 4.3");return;}
  // A map without them is still the map, so a fault here leaves them out and says so.
  try{LoadSurfaces(MapSurfaces.Load(mapPack!));}
  catch(Exception e)when(LayerRows.Unreadable(e)){mapSurfaces=null;surfaceDraws=[];Missing(e.Message);GL.BindVertexArray(0);GL.UseProgram(program);ResetDrawState();}
 }
 void Missing(string why){MapSurfaceProblem=why;MatchGaps.Set(MatchGaps.MapEffects,[new(MatchGaps.MapEffects,"water, light and mist",GapMark.Missing,"Not shown: "+why+".")]);}
 static string SurfaceTonemapGlsl(){var from=FragmentShader.IndexOf("const mat3 ACES_INPUT",StringComparison.Ordinal);var to=FragmentShader.IndexOf("// HQ lightmap decode",StringComparison.Ordinal);return from>=0&&to>from?FragmentShader[from..to]:throw new InvalidOperationException("Tonemap source markers not found.");}
 static (int Width,int Height,byte[] Pixels) DecodeSurfacePicture(MapSurfaces.Picture picture)
 {
  var file=LayerRows.File(picture.File,picture.Sha256);if(picture.Around||SurfaceAround.Is(file)){SurfaceAround.Read(file,!picture.Around);return (0,0,file);}using var stream=new MemoryStream(file);var image=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
  var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);return (image.PixelWidth,image.PixelHeight,pixels);
 }
 static TextureWrapMode SurfaceEdge(MapSurfaces.Edge edge)=>edge switch{MapSurfaces.Edge.Clamp=>TextureWrapMode.ClampToEdge,MapSurfaces.Edge.Mirror=>TextureWrapMode.MirroredRepeat,_=>TextureWrapMode.Repeat};
 static int UploadSurfacePicture(MapSurfaces.Picture picture,(int Width,int Height,byte[] Pixels) decoded)
 {
  var (w,h,px)=decoded;if(w==0)return SurfaceAround.Upload(px,picture.Srgb,picture.Nearest,picture.Around?null:(SurfaceEdge(picture.Across),SurfaceEdge(picture.Down)));var id=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,id);
  GL.TexImage2D(TextureTarget.Texture2D,0,picture.Srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,w,h,0,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,px);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)(picture.Nearest?TextureMinFilter.NearestMipmapNearest:TextureMinFilter.LinearMipmapLinear));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)(picture.Nearest?TextureMagFilter.Nearest:TextureMagFilter.Linear));
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)SurfaceEdge(picture.Across));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)SurfaceEdge(picture.Down));
  return id;
 }
 // One program and where its buffers and pictures plug in: buffer b at point b, picture t at unit t+1, the frame's depth at unit 0.
 SurfaceProgram LinkSurface(MapSurfaces.Shader s)
 {
  var longest=GL.GetInteger(GetPName.MaxUniformBlockSize);var id=Link(s.Vertex,s.Pixel);GL.UseProgram(id);
  for(var b=0;b<s.Buffers.Count;b++){if(s.Buffers[b].Rows*16>longest)throw new InvalidDataException("a surface's shader reads more than this graphics card allows");var at=GL.GetUniformBlockIndex(id,s.Buffers[b].Block);if(at>=0)GL.UniformBlockBinding(id,at,b);}
  for(var t=0;t<s.Slots.Count;t++)GL.Uniform1(GL.GetUniformLocation(id,s.Slots[t].Name),t+1);GL.Uniform1(GL.GetUniformLocation(id,"uScene"),0);return new SurfaceProgram(id,s,GL.GetUniformLocation(id,"uPixel"),GL.GetUniformLocation(id,"uTurned"),GL.GetUniformLocation(id,"uStrength"));
 }
 // What every sheet needs, whether the map or an ability brings it.
 bool surfaceCommon;
 void SurfaceCommon()
 {
  if(surfaceCommon)return;surfaceView=GL.GenBuffer();surfaceFog=GL.GenBuffer();surfaceLight=GL.GenBuffer();GL.ActiveTexture(TextureUnit.Texture0);surfaceNothing2D=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,surfaceNothing2D);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,new byte[4]);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);
  surfaceNoise=EngineNoise.Upload();surfaceNothing3D=GL.GenTexture();GL.BindTexture(TextureTarget.Texture3D,surfaceNothing3D);GL.TexImage3D(TextureTarget.Texture3D,0,PixelInternalFormat.Rgba16f,1,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,new float[]{0,0,0,1});GL.TexParameter(TextureTarget.Texture3D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);
  surfaceDepthProgram=Link(AtmSkyVertex,SurfaceDepthFragment);surfaceComposeProgram=Link(AtmSkyVertex,SurfaceComposeFragment.Replace("TONEMAP",SurfaceTonemapGlsl()));surfaceFadeProgram=Link(AtmSkyVertex,"#version 430 core\nlayout(location=0) out vec4 light;layout(location=1) out vec4 through;void main(){light=vec4(1.0);through=vec4(1.0);}");surfaceVao=GL.GenVertexArray();surfaceCommon=true;
 }
 internal void DisposeMapSurfaces()
 {
  foreach(var p in surfacePrograms)if(p is {Id:not 0})GL.DeleteProgram(p.Id);
  var deletedTex=new HashSet<int>();
  void DeleteTex(int id){if(id!=0&&deletedTex.Add(id))GL.DeleteTexture(id);}
  foreach(var look in surfacePictures)foreach(var tex in look)DeleteTex(tex);
  foreach(var mesh in surfaceMeshes)
  {
   if(mesh.VertexArray!=0)GL.DeleteVertexArray(mesh.VertexArray);
   foreach(var b in mesh.Buffers)if(b!=0)GL.DeleteBuffer(b);
   foreach(var t in mesh.Textures)DeleteTex(t);
  }
  if(surfaceStatic!=0){GL.DeleteBuffer(surfaceStatic);surfaceStatic=0;}
  if(surfaceView!=0){GL.DeleteBuffer(surfaceView);surfaceView=0;}
  if(surfaceFog!=0){GL.DeleteBuffer(surfaceFog);surfaceFog=0;}
  if(surfaceLight!=0){GL.DeleteBuffer(surfaceLight);surfaceLight=0;}
  DeleteTex(surfaceNothing2D);surfaceNothing2D=0;
  DeleteTex(surfaceNothing3D);surfaceNothing3D=0;
  DeleteTex(surfaceNoise.Volume);DeleteTex(surfaceNoise.Flat);surfaceNoise=(0,0);
  if(surfaceDepthProgram!=0){GL.DeleteProgram(surfaceDepthProgram);surfaceDepthProgram=0;}
  if(surfaceComposeProgram!=0){GL.DeleteProgram(surfaceComposeProgram);surfaceComposeProgram=0;}
  if(surfaceFadeProgram!=0){GL.DeleteProgram(surfaceFadeProgram);surfaceFadeProgram=0;}
  if(surfaceSolidProgram!=0){GL.DeleteProgram(surfaceSolidProgram);surfaceSolidProgram=0;}
  if(surfaceBehindLightProgram!=0){GL.DeleteProgram(surfaceBehindLightProgram);surfaceBehindLightProgram=0;}
  if(surfaceVao!=0){GL.DeleteVertexArray(surfaceVao);surfaceVao=0;}
  if(surfaceDepthFbo!=0){GL.DeleteFramebuffer(surfaceDepthFbo);surfaceDepthFbo=0;}
  DeleteTex(surfaceDepthTex);surfaceDepthTex=0;
  if(surfaceFbo!=0){GL.DeleteFramebuffer(surfaceFbo);surfaceFbo=0;}
  DeleteTex(surfaceTex);surfaceTex=0;
  DeleteTex(surfaceThroughTex);surfaceThroughTex=0;
  DeleteTex(surfaceSolidTex);surfaceSolidTex=0;
  if(surfaceBehindFbo!=0){GL.DeleteFramebuffer(surfaceBehindFbo);surfaceBehindFbo=0;}
  DeleteTex(surfaceBehindTex);surfaceBehindTex=0;
  if(surfaceBehindLightFbo!=0){GL.DeleteFramebuffer(surfaceBehindLightFbo);surfaceBehindLightFbo=0;}
  DeleteTex(surfaceBehindLightTex);surfaceBehindLightTex=0;
  surfaceW=surfaceH=surfaceBehindW=surfaceBehindH=surfaceBehindLightW=surfaceBehindLightH=0;
  surfacePrograms=[];surfaceMeshes=[];surfaceDraws=[];surfacePictures=[];surfaceValueOffsets=[];surfaceMeshOffsets=[];
  mapSurfaces=null;surfaceCommon=false;surfaceSolids=false;
 }
 internal void LoadSurfaces(MapSurfaces found)
 {
  var uploadedTextures=new List<int>();var uploadedMeshes=new List<SurfaceMesh>();var uploadedPrograms=new List<SurfaceProgram?>();
  try
  {
   // Stream-decode pictures and meshes in small bounded chunks (4 at a time -> upload -> release CPU buffers) so
   // maps with hundreds of surface textures never hold all decoded PNGs and meshes simultaneously in RAM.
   var refused=new List<string>();
   foreach(var s in found.Shaders)
   {
    try{uploadedPrograms.Add(LinkSurface(s));}
    catch(Exception e)when(e is InvalidOperationException or InvalidDataException){refused.Add(e.Message);uploadedPrograms.Add(null);}
   }
   surfacePrograms=[..uploadedPrograms];
   var files=found.Looks.SelectMany(l=>l.Pictures).Distinct().ToArray();
   var pictures=new Dictionary<MapSurfaces.Picture,int>();
   const int Chunk=4;
   for(var start=0;start<files.Length;start+=Chunk)
   {
    var count=Math.Min(Chunk,files.Length-start);
    var decoded=new (int Width,int Height,byte[] Pixels)[count];
    var offset=start;
    Parallel.For(0,count,j=>decoded[j]=DecodeSurfacePicture(files[offset+j]));
    for(var j=0;j<count;j++){var id=UploadSurfacePicture(files[start+j],decoded[j]);pictures[files[start+j]]=id;uploadedTextures.Add(id);}
   }
   surfacePictures=[..found.Looks.Select(l=>l.Pictures.Select(p=>pictures[p]).ToArray())];
   static int Texels(float[] numbers,SizedInternalFormat format,List<int> buffers)
   {
    var buffer=GL.GenBuffer();GL.BindBuffer(BufferTarget.TextureBuffer,buffer);GL.BufferData(BufferTarget.TextureBuffer,numbers.Length*4,numbers,BufferUsageHint.StaticDraw);buffers.Add(buffer);
    var id=GL.GenTexture();GL.BindTexture(TextureTarget.TextureBuffer,id);GL.TexBuffer(TextureBufferTarget.TextureBuffer,format,buffer);return id;
   }
   for(var start=0;start<found.Meshes.Count;start+=Chunk)
   {
    var count=Math.Min(Chunk,found.Meshes.Count-start);
    var chunkGeom=new (float[] Corners,uint[] Triangles)[count];
    var offset=start;
    Parallel.For(0,count,(int j)=>chunkGeom[j]=MapSurfaces.Geometry(found.Meshes[offset+j]));
    for(var j=0;j<count;j++)
    {
     var mesh=found.Meshes[start+j];var (corners,triangles)=chunkGeom[j];int n=mesh.Vertices,stride=mesh.Stride,sets=mesh.CoordinateSets;
     var places=new float[n*3];var tangents=new float[n*8];var coordinates=new float[n*sets*2];var colours=new float[n*4];
     for(var v=0;v<n;v++)
     {
      var at=v*stride;Array.Copy(corners,at,places,v*3,3);Array.Copy(corners,at+3,tangents,v*8,3);Array.Copy(corners,at+6,tangents,v*8+4,4);Array.Copy(corners,at+10,coordinates,v*sets*2,sets*2);
      if(mesh.Colours)Array.Copy(corners,at+10+2*sets,colours,v*4,4);else colours.AsSpan(v*4,4).Fill(1);
     }
     var buffers=new List<int>();var array=GL.GenVertexArray();GL.BindVertexArray(array);var positions=GL.GenBuffer();buffers.Add(positions);GL.BindBuffer(BufferTarget.ArrayBuffer,positions);GL.BufferData(BufferTarget.ArrayBuffer,places.Length*4,places,BufferUsageHint.StaticDraw);
     GL.EnableVertexAttribArray(0);GL.VertexAttribPointer(0,3,VertexAttribPointerType.Float,false,0,0);
     var elements=GL.GenBuffer();buffers.Add(elements);GL.BindBuffer(BufferTarget.ElementArrayBuffer,elements);GL.BufferData(BufferTarget.ElementArrayBuffer,triangles.Length*4,triangles,BufferUsageHint.StaticDraw);GL.BindVertexArray(0);
     int[] texels=[Texels(coordinates,SizedInternalFormat.Rg32f,buffers),Texels(tangents,SizedInternalFormat.Rgba32f,buffers),Texels(colours,SizedInternalFormat.Rgba32f,buffers)];
     uploadedMeshes.Add(new SurfaceMesh(array,[..buffers],texels));
    }
   }
   surfaceMeshes=[..uploadedMeshes];
   // Numbers that never change share one buffer: every look's, mesh's and placement's own part.
   GL.GetInteger(GetPName.UniformBufferOffsetAlignment,out int step);var all=new List<float>();int Add(float[] rows){while(all.Count*4%step!=0)all.Add(0);var at=all.Count*4;all.AddRange(rows);return at;}
   surfaceValueOffsets=[..found.Looks.Select(l=>Add(l.Values.Length>0?l.Values:new float[4]))];surfaceMeshOffsets=[..found.Meshes.Select(m=>Add(SurfaceMeshValues(m)))];
   surfaceDraws=[..found.Draws.Where(d=>surfacePrograms[found.Looks[d.Look].Shader] is not null).Select(d=>{var (middle,radius)=SurfaceBall(d,found.Meshes[d.Mesh]);return new SurfaceDraw(d,middle,radius,Add(SurfacePrimitive(d,found.Meshes[d.Mesh])));})];surfaceFadeOffset=Add([0,1,0,0,..new float[(SurfaceFadeRows-1)*4]]);
   surfaceStatic=GL.GenBuffer();GL.BindBuffer(BufferTarget.UniformBuffer,surfaceStatic);GL.BufferData(BufferTarget.UniformBuffer,all.Count*4,CollectionsMarshal.AsSpan(all).ToArray(),BufferUsageHint.StaticDraw);
   SurfaceCommon();
   GL.BindBuffer(BufferTarget.UniformBuffer,0);GL.UseProgram(program);ResetDrawState();mapSurfaces=found;
   if(refused.Count>0){MapSurfaceProblem=refused[0];MatchGaps.Set(MatchGaps.MapEffects,[new(MatchGaps.MapEffects,"water, light and mist",surfaceDraws.Length>0?GapMark.BestGuess:GapMark.Missing,$"{found.Draws.Count-surfaceDraws.Length:N0} of {found.Draws.Count:N0} pieces are not shown: this graphics card does not run their shader.")]);}
  }
  catch
  {
   foreach(var p in uploadedPrograms)if(p is {Id:not 0})GL.DeleteProgram(p.Id);
   foreach(var id in uploadedTextures)if(id!=0)GL.DeleteTexture(id);
   foreach(var m in uploadedMeshes)
   {
    if(m.VertexArray!=0)GL.DeleteVertexArray(m.VertexArray);
    foreach(var b in m.Buffers)if(b!=0)GL.DeleteBuffer(b);
    foreach(var t in m.Textures)if(t!=0)GL.DeleteTexture(t);
   }
   surfacePrograms=[];surfacePictures=[];surfaceMeshes=[];surfaceDraws=[];surfaceValueOffsets=[];surfaceMeshOffsets=[];
   DisposeMapSurfaces();
   throw;
  }
 }
 internal static float[] SurfaceMeshValues(MapSurfaces.Mesh mesh)
 {
  // How the shader finds a corner's own numbers: which colours count, how many texture coordinates each corner has.
  var rows=new float[SurfaceMeshRows*4];rows[0]=BitConverter.Int32BitsToSingle(-1);rows[1]=BitConverter.Int32BitsToSingle(mesh.CoordinateSets);rows[2]=BitConverter.Int32BitsToSingle(0);rows[3]=BitConverter.Int32BitsToSingle(0);return rows;
 }
 internal static (Vector3D Middle,double Radius) SurfaceBall(MapSurfaces.Draw draw,MapSurfaces.Mesh mesh)
 {
  var m=draw.Matrix;Vector3D To(double x,double y,double z)=>new(x*m[0]+y*m[3]+z*m[6]+m[9],x*m[1]+y*m[4]+z*m[7]+m[10],x*m[2]+y*m[5]+z*m[8]+m[11]);
  var middle=To((mesh.Low[0]+mesh.High[0])/2,(mesh.Low[1]+mesh.High[1])/2,(mesh.Low[2]+mesh.High[2])/2);double radius=0;
  for(var c=0;c<8;c++)radius=Math.Max(radius,(To((c&1)==0?mesh.Low[0]:mesh.High[0],(c&2)==0?mesh.Low[1]:mesh.High[1],(c&4)==0?mesh.Low[2]:mesh.High[2])-middle).Length);return (middle,Math.Max(radius,.1));
 }
 // ---- one frame
 void SurfaceTarget(ref int texture,ref int framebuffer,PixelInternalFormat format,int width,int height)
 {
  if(texture!=0)GL.DeleteTexture(texture);if(framebuffer==0)framebuffer=GL.GenFramebuffer();texture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,texture);
  GL.TexImage2D(TextureTarget.Texture2D,0,format,width,height,0,format==PixelInternalFormat.R32f?OpenTK.Graphics.OpenGL4.PixelFormat.Red:OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
  // The shaders read the depth between its pixels as the game does: the nearest one.
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,texture,0);
  if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("The picture for light sheets and water could not be made.");
 }
 // Paints every surface the camera sees, then the parts of abilities the game's own shaders draw, into surfaceTex (light, cover) in linear scene
 // values; false when there is none. `depth` is this program's depth picture or, for the path tracer, the length of its first rays; 0 = nothing
 // solid in the way. Leaves its own framebuffer bound.
 bool PaintSheets(CameraPose pose,int width,int height,double timeMs,SourceFog.Fog? fog,int depth,bool traced,List<(SurfaceDraw Draw,double Depth)> shown,List<EffectBatch> ready,Action behind,out int maxUnit,double mapAmount=1)
 {
  maxUnit=3;if(shown.Count==0&&ready.Count==0)return false;
  foreach(var d in shown)maxUnit=Math.Max(maxUnit,mapSurfaces!.Shaders[mapSurfaces.Looks[d.Draw.Draw.Look].Shader].Slots.Count);
  foreach(var b in ready)maxUnit=Math.Max(maxUnit,b.Program.Slots.Count);
  if(ready.Any(b=>ReadsBehind(b.Program.Slots))||shown.Any(d=>ReadsBehind(mapSurfaces!.Shaders[mapSurfaces.Looks[d.Draw.Draw.Look].Shader].Slots))){SurfaceCommon();behind();}
  BeginSheets(pose,width,height,timeMs,fog,depth,traced);if(shown.Count>0){DrawMapSheets(shown,height);if(mapAmount<1)FadeSheets(mapAmount);}if(ready.Count>0)DrawEffectBatches(ready,height);GL.FrontFace(FrontFaceDirection.Ccw);return true;
 }
 // So far only the map's own sheets are in the picture: they get weaker, and more of what is behind comes through.
 void FadeSheets(double amount)
 {
  GL.UseProgram(surfaceFadeProgram);GL.Disable(EnableCap.CullFace);GL.BlendColor(0f,0f,0f,(float)Math.Clamp(amount,0,1));GL.BlendFunc(0,BlendingFactorSrc.Zero,BlendingFactorDest.ConstantAlpha);GL.BlendFunc(1,BlendingFactorSrc.OneMinusConstantAlpha,BlendingFactorDest.ConstantAlpha);
  GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);GL.BlendFunc(1,BlendingFactorSrc.Zero,BlendingFactorDest.SrcColor);
 }
 bool BuyPhaseAt(double timeMs)=>!mapPreview&&MatchData.LoadBundled().IsBuyPhase((long)Math.Floor(timeMs));
 List<(SurfaceDraw Draw,double Depth)> MapSheetsSeen(CameraPose pose,int width,int height,bool buyPhase)
 {
  var shown=new List<(SurfaceDraw Draw,double Depth)>();if(mapSurfaces is null||SurfacesOff)return shown;
  var basis=NativeStage.CameraBasis(pose);var forward=GameSide(basis.Forward);var up=GameSide(basis.Up);var right=GameSide(Vector3D.CrossProduct(basis.Forward,basis.Up));right.Normalize();var eye=GameSide(new(pose.X,pose.Y,pose.Z));
  double tanH=Math.Tan(pose.Fov*Math.PI/360),tanV=tanH*height/width,lenH=Math.Sqrt(1+tanH*tanH),lenV=Math.Sqrt(1+tanV*tanV);
  foreach(var d in surfaceDraws)
  {
   if(d.Draw.BuyPhaseOnly&&!buyPhase)continue;
   if(!SurfaceShown(d.Middle,d.Radius,eye,d.Draw.Nearest,d.Draw.Farthest))continue;var to=d.Middle-eye;double z=Vector3D.DotProduct(to,forward),x=Math.Abs(Vector3D.DotProduct(to,right)),y=Math.Abs(Vector3D.DotProduct(to,up));
   if(z<-d.Radius||(x-z*tanH)/lenH>d.Radius||(y-z*tanV)/lenV>d.Radius)continue;shown.Add((d,to.Length+d.Draw.SortOffset));
  }
  // The game's order: its own ranks first, then the farther before the nearer.
  shown.Sort((a,b)=>a.Draw.Draw.Order!=b.Draw.Draw.Order?a.Draw.Draw.Order.CompareTo(b.Draw.Draw.Order):b.Depth.CompareTo(a.Depth));return shown;
 }
 void BeginSheets(CameraPose pose,int width,int height,double timeMs,SourceFog.Fog? fog,int depth,bool traced)
 {
  SurfaceCommon();double tanH=Math.Tan(pose.Fov*Math.PI/360),tanV=tanH*height/width;
  if(surfaceTex==0||surfaceW!=width||surfaceH!=height){SurfaceTarget(ref surfaceDepthTex,ref surfaceDepthFbo,PixelInternalFormat.R32f,width,height);SurfaceTarget(ref surfaceThroughTex,ref surfaceFbo,PixelInternalFormat.Rgba16f,width,height);SurfaceTarget(ref surfaceTex,ref surfaceFbo,PixelInternalFormat.Rgba16f,width,height);
   GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment1,TextureTarget.Texture2D,surfaceThroughTex,0);GL.DrawBuffers(2,[DrawBuffersEnum.ColorAttachment0,DrawBuffersEnum.ColorAttachment1]);
   // The depth of the solid things painted here, counted as the game does: the nearest is the largest, nothing is 0.
   if(surfaceSolidTex!=0)GL.DeleteTexture(surfaceSolidTex);surfaceSolidTex=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,surfaceSolidTex);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent32f,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.DepthComponent,PixelType.Float,IntPtr.Zero);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,surfaceSolidTex,0);if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("The picture for solid ability parts could not be made.");(surfaceW,surfaceH)=(width,height);}
  surfaceSolids=false;
  GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);GL.Viewport(0,0,width,height);
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,surfaceDepthFbo);if(depth==0)GL.ClearBuffer(ClearBuffer.Color,0,new float[4]);else{GL.UseProgram(surfaceDepthProgram);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,depth);int P(string n)=>GL.GetUniformLocation(surfaceDepthProgram,n);
  GL.Uniform1(P("uDepth"),0);GL.Uniform1(P("uHits"),1);if(traced){GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,aux2Tex);}GL.Uniform1(P("uTraced"),traced?1:0);GL.Uniform4(P("uLens"),(float)WorldFarCm,SurfaceNearCm,(float)tanH,(float)tanV);GL.Uniform2(P("uSize"),(float)width,(float)height);GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);}
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,surfaceFbo);GL.ClearBuffer(ClearBuffer.Color,0,new float[4]);GL.ClearBuffer(ClearBuffer.Color,1,new float[]{1,1,1,1});GL.Enable(EnableCap.Blend);GL.BlendEquation(BlendEquationMode.FuncAdd);
  // The second picture is what of the solid world still comes through; every surface multiplies it with its own part.
  GL.BlendFunc(1,BlendingFactorSrc.Zero,BlendingFactorDest.SrcColor);
  void Fill(int buffer,float[] rows){GL.BindBuffer(BufferTarget.UniformBuffer,buffer);GL.BufferData(BufferTarget.UniformBuffer,rows.Length*4,rows,BufferUsageHint.StreamDraw);}
  var view=SurfaceView(pose,width,height,timeMs/1000);SurfaceSkyRows(view,surfaceSky);Fill(surfaceView,view);Fill(surfaceFog,SurfaceFog(fog,pose.Z));Fill(surfaceLight,SurfaceLight(sheetSun,sourceIbl?.FaceSize??0));GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,surfaceDepthTex);
 }
 // How a sheet covers what is behind it, for the shader's second result, and how its light goes on the picture.
 static float SheetThrough(MapSurfaces.Blend blend)=>blend switch{MapSurfaces.Blend.Additive=>1f,MapSurfaces.Blend.Multiplied=>2f,MapSurfaces.Blend.Solid=>3f,_=>0f};
 static void SheetBlend(MapSurfaces.Blend blend)
 {
  if(blend==MapSurfaces.Blend.Additive)GL.BlendFuncSeparate(0,BlendingFactorSrc.One,BlendingFactorDest.One,BlendingFactorSrc.Zero,BlendingFactorDest.One);
  else if(blend==MapSurfaces.Blend.Multiplied)GL.BlendFuncSeparate(0,BlendingFactorSrc.Zero,BlendingFactorDest.SrcColor,BlendingFactorSrc.Zero,BlendingFactorDest.One);
  else if(blend==MapSurfaces.Blend.Solid)GL.BlendFuncSeparate(0,BlendingFactorSrc.One,BlendingFactorDest.Zero,BlendingFactorSrc.One,BlendingFactorDest.Zero);
  else GL.BlendFuncSeparate(0,blend==MapSurfaces.Blend.Translucent?BlendingFactorSrc.SrcAlpha:BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrcAlpha);
 }
 void DrawMapSheets(List<(SurfaceDraw Draw,double Depth)> shown,int height)
 {
  var all=mapSurfaces!;int lastLook=-1,lastMesh=-1,lastShader=-1;
  bool Solid(SurfaceDraw s)=>all.Looks[s.Draw.Look].Blend==MapSurfaces.Blend.Solid;
  var solids=shown.Any(x=>Solid(x.Draw));
  if(solids){shown=[..shown.Where(x=>Solid(x.Draw)),..shown.Where(x=>!Solid(x.Draw))];surfaceSolids=true;GL.DepthMask(true);GL.ClearBuffer(ClearBuffer.Depth,0,new float[]{0});GL.DepthFunc(DepthFunction.Gequal);GL.Enable(EnableCap.DepthTest);}
  try
  {
  foreach(var (d,_) in shown)
  {
   if(solids)GL.DepthMask(Solid(d));
   var look=all.Looks[d.Draw.Look];var use=surfacePrograms[look.Shader]!;var newShader=look.Shader!=lastShader;
   if(newShader){GL.UseProgram(use.Id);lastShader=look.Shader;}
   if(newShader||lastLook!=d.Draw.Look)
   {
    GL.Uniform4(use.PixelLoc,(float)height,SurfaceNearCm,look.HiddenBySolid?1f:0f,SheetThrough(look.Blend));
    if(look.TwoSided)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(TriangleFace.Back);}
    SheetBlend(look.Blend);
   }
   var mirrored=!look.TwoSided&&Vector3D.DotProduct(Vector3D.CrossProduct(new(d.Draw.Matrix[0],d.Draw.Matrix[1],d.Draw.Matrix[2]),new(d.Draw.Matrix[3],d.Draw.Matrix[4],d.Draw.Matrix[5])),new(d.Draw.Matrix[6],d.Draw.Matrix[7],d.Draw.Matrix[8]))<0;
   GL.FrontFace(mirrored?FrontFaceDirection.Cw:FrontFaceDirection.Ccw);if(use.TurnedLoc>=0)GL.Uniform1(use.TurnedLoc,mirrored?1:0);// the game tells a shader the side by the winding alone
   for(var b=0;b<use.Shader.Buffers.Count;b++)
   {
    var wanted=use.Shader.Buffers[b];var (buffer,at)=wanted.Kind switch{MapSurfaces.Source.View=>(surfaceView,0),MapSurfaces.Source.Fog=>(surfaceFog,0),MapSurfaces.Source.Fade=>(surfaceStatic,surfaceFadeOffset),MapSurfaces.Source.Primitive=>(surfaceStatic,d.PrimitiveOffset),MapSurfaces.Source.Material=>(surfaceStatic,surfaceValueOffsets[d.Draw.Look]),_=>(surfaceStatic,surfaceMeshOffsets[d.Draw.Mesh])};
    GL.BindBufferRange(BufferRangeTarget.UniformBuffer,b,buffer,at,wanted.Rows*16);
   }
   if(newShader||lastLook!=d.Draw.Look||lastMesh!=d.Draw.Mesh)for(var t=0;t<use.Shader.Slots.Count;t++)
   {
    var slot=use.Shader.Slots[t];GL.ActiveTexture(TextureUnit.Texture1+t);
    switch(slot.Kind)
    {
     case MapSurfaces.Source.Picture:GL.BindTexture(TextureTarget.Texture2D,surfacePictures[d.Draw.Look][slot.Picture]);break;
     case MapSurfaces.Source.Around:GL.BindTexture(TextureTarget.TextureCubeMap,surfacePictures[d.Draw.Look][slot.Picture]);break;
     case MapSurfaces.Source.Depth:GL.BindTexture(TextureTarget.Texture2D,surfaceDepthTex);break;
     case MapSurfaces.Source.TextureCoordinates:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[0]);break;
     case MapSurfaces.Source.Tangents:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[1]);break;
     case MapSurfaces.Source.VertexColours:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[2]);break;
     case MapSurfaces.Source.Behind:GL.BindTexture(TextureTarget.Texture2D,surfaceBehindLightTex);break;
     case MapSurfaces.Source.NoVolumetricFog:GL.BindTexture(TextureTarget.Texture3D,surfaceNothing3D);break;
     case MapSurfaces.Source.NoiseVolume:GL.BindTexture(TextureTarget.Texture3D,surfaceNoise.Volume);break;
     case MapSurfaces.Source.NoiseFlat:GL.BindTexture(TextureTarget.Texture2D,surfaceNoise.Flat);break;
     default:GL.BindTexture(TextureTarget.Texture2D,surfaceNothing2D);break;
    }
   }
   GL.BindVertexArray(surfaceMeshes[d.Draw.Mesh].VertexArray);GL.DrawElements(PrimitiveType.Triangles,d.Draw.Count,DrawElementsType.UnsignedInt,d.Draw.First*4);LastMapSurfacesDrawn++;lastLook=d.Draw.Look;lastMesh=d.Draw.Mesh;
  }
  }
  finally{if(solids){GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.DepthFunc(DepthFunction.Lequal);}}
 }
 void SurfaceStateBack(int draw,int read,int[] viewport,bool blend,bool cull,bool depth)
 {
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.FrontFace(FrontFaceDirection.Ccw);GL.CullFace(TriangleFace.Back);
  for(var b=0;b<8;b++)GL.BindBufferBase(BufferRangeTarget.UniformBuffer,b,0);GL.BindBuffer(BufferTarget.UniformBuffer,0);
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);if(blend)GL.Enable(EnableCap.Blend);else GL.Disable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);else GL.Disable(EnableCap.CullFace);if(depth)GL.Enable(EnableCap.DepthTest);else GL.Disable(EnableCap.DepthTest);
  GL.BindVertexArray(0);GL.ActiveTexture(TextureUnit.Texture0);GL.UseProgram(program);ResetDrawState();
 }
 // After the solid world and the marks on it, before glass, smoke and effects.
 void DrawMapSurfaces(ReplayFrame frame,int width,int height,CompositionSettings environment,double amount)
 {
  LastMapSurfacesDrawn=0;if(mapSurfaces is null||SurfacesOff||amount<=0||activeDisplayMode!=ViewportDisplayMode.Lit||realmLightingForFrame||layerMask is { } mask&&(mask.Data||!mask.Shows(LayerWorld)))return;
  LaySheets(frame.Camera,width,height,frame.TimeMs,SourceFogEnabled?EnvironmentFog(environment,sourceFog!):null,true,amount,true,[]);
 }
 void LaySheets(CameraPose pose,int width,int height,double timeMs,SourceFog.Fog? fog,bool behindSolid,double amount,bool map,IReadOnlyList<NativeVfxScene.Part> parts)
 {
  if(map)LastMapSurfacesDrawn=0;
  var shown=map?MapSheetsSeen(pose,width,height,BuyPhaseAt(timeMs)):[];
  var hasParts=parts.Count>0&&parts.Any(p=>p.Game is not null);
  if(shown.Count==0&&!hasParts)return;
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);bool blend=GL.IsEnabled(EnableCap.Blend),cull=GL.IsEnabled(EnableCap.CullFace),depth=GL.IsEnabled(EnableCap.DepthTest);
  var copied=false;var maxUnit=3;
  try
  {
   var ready=hasParts?EffectBatches(parts):[];
   if(shown.Count==0&&ready.Count==0)return;
   if(behindSolid&&!CopyDepth(draw,width,height))return;
   if(!PaintSheets(pose,width,height,timeMs,fog,behindSolid?depthCopyTexture:0,false,shown,ready,()=>{CopyBehind(draw,viewport,width,height);copied=true;BehindAsLight(surfaceBehindTex,HdrOutput,false,width,height);},out maxUnit))return;
   if(!HdrOutput&&!copied)CopyBehind(draw,viewport,width,height);
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.Disable(EnableCap.CullFace);
   GL.Disable(EnableCap.Blend);
   GL.UseProgram(surfaceComposeProgram);int C(string n)=>GL.GetUniformLocation(surfaceComposeProgram,n);GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,surfaceBehindTex);GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,SmokeInvLut());GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,surfaceTex);
   GL.Uniform1(C("uSheets"),0);GL.Uniform1(C("uBehind"),1);GL.Uniform1(C("uInvLut"),2);GL.Uniform1(C("uLinear"),HdrOutput?1:0);GL.Uniform1(C("uThrough"),3);GL.ActiveTexture(TextureUnit.Texture3);GL.BindTexture(TextureTarget.Texture2D,surfaceThroughTex);GL.ActiveTexture(TextureUnit.Texture0);GL.Uniform1(C("uExposure"),LightmapExposure);GL.Uniform1(C("uAmount"),(float)amount);
   // A linear frame is not copied: first what comes through dims or tints it, then the light is added.
   GL.BindVertexArray(surfaceVao);if(HdrOutput){GL.Enable(EnableCap.Blend);GL.BlendFuncSeparate(BlendingFactorSrc.Zero,BlendingFactorDest.SrcColor,BlendingFactorSrc.Zero,BlendingFactorDest.SrcAlpha);GL.DrawArrays(PrimitiveType.Triangles,0,3);GL.Uniform1(C("uLinear"),2);GL.BlendFunc(BlendingFactor.One,BlendingFactor.One);}
   GL.DrawArrays(PrimitiveType.Triangles,0,3);if(surfaceSolids&&behindSolid)KeepSolidDepth();
  }
  finally{RestoreKnownSurfaceUnits(maxUnit);SurfaceStateBack(draw,read,viewport,blend,cull,depth);GL.DepthMask(true);}
 }
 // Solid things of the game's shaders hide what is drawn after them: their depth goes into the frame's own.
 void KeepSolidDepth()
 {
  if(surfaceSolidProgram==0)surfaceSolidProgram=Link(AtmSkyVertex,SurfaceSolidFragment);var colours=new int[4];GL.GetInteger(GetPName.ColorWritemask,colours);
  GL.UseProgram(surfaceSolidProgram);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,surfaceSolidTex);GL.Uniform1(GL.GetUniformLocation(surfaceSolidProgram,"uSolid"),0);GL.Uniform2(GL.GetUniformLocation(surfaceSolidProgram,"uLens"),(float)WorldFarCm,SurfaceNearCm);
  GL.ColorMask(false,false,false,false);GL.Disable(EnableCap.Blend);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Less);GL.DepthMask(true);
  try{GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);}finally{GL.ColorMask(colours[0]!=0,colours[1]!=0,colours[2]!=0,colours[3]!=0);GL.DepthFunc(DepthFunction.Lequal);}
 }
 // The path tracer's own frame: the same picture over the lengths of its first rays. How much of it to lay on, 0 when there is nothing.
 float PaintTraceSheets(Action behind)
 {
  LastMapSurfacesDrawn=LastEffectLookParts=LastEffectLookDraws=0;if(traceSheets.Pose is null||auxTex==0||layerMask is {Data:true})return 0;var map=mapSurfaces is not null&&!SurfacesOff&&traceSheets.Amount>0&&layerMask?.Shows(LayerWorld)!=false;if(!map&&traceEffectParts.Count==0)return 0;
  var shown=map?MapSheetsSeen(traceSheets.Pose,traceW,traceH,BuyPhaseAt(traceSheets.TimeMs)):[];
  var hasParts=traceEffectParts.Count>0&&traceEffectParts.Any(p=>p.Game is not null);
  if(shown.Count==0&&!hasParts)return 0;
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);bool blend=GL.IsEnabled(EnableCap.Blend),cull=GL.IsEnabled(EnableCap.CullFace),depth=GL.IsEnabled(EnableCap.DepthTest);var maxUnit=3;
  try
  {
   var ready=hasParts?EffectBatches(traceEffectParts):[];
   if(shown.Count==0&&ready.Count==0)return 0;
   return PaintSheets(traceSheets.Pose,traceW,traceH,traceSheets.TimeMs,traceSheets.Fog,auxTex,true,shown,ready,()=>{behind();BehindAsLight(hdrTex,true,true,traceW,traceH);},out maxUnit,traceSheets.Amount)?1:0;
  }
  finally{RestoreKnownSurfaceUnits(maxUnit);SurfaceStateBack(draw,read,viewport,blend,cull,depth);GL.DepthMask(true);}
 }
 // The first for the depth of the solid world, then one for each picture a shader reads.
 internal const int SurfaceUnits=40;
 // Restores the renderer's known persistent texture units directly from tracked handles without synchronous GL.GetInteger
 // or GL.IsTexture stalls (which previously triggered 200+ pipeline sync queries per LaySheets call).
 void RestoreKnownSurfaceUnits(int maxTouchedUnit)
 {
  var top=Math.Min(SurfaceUnits-1,maxTouchedUnit);
  if(top>=2){GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,shadowTexture);}
  if(top>=4){GL.ActiveTexture(TextureUnit.Texture4);GL.BindTexture(TextureTarget.TextureCubeMap,skyCubeTexture);}
  if(top>=5){GL.ActiveTexture(TextureUnit.Texture5);GL.BindTexture(TextureTarget.Texture2D,lightmapAtlas);}
  if(top>=6){GL.ActiveTexture(TextureUnit.Texture6);GL.BindTexture(TextureTarget.Texture2D,lightmapCoef);}
  if(top>=9){GL.ActiveTexture(TextureUnit.Texture9);GL.BindTexture(TextureTarget.Texture2D,nativeShadowTexture);}
  if(top>=15){GL.ActiveTexture(TextureUnit.Texture15);GL.BindTexture(TextureTarget.Texture2D,LastAtmosphere.Wet||LastAtmosphere.RainOn?coverTexture:0);}
  if(top>=16){GL.ActiveTexture(TextureUnit.Texture16);GL.BindTexture(TextureTarget.Texture3D,LastAtmosphere.Night>0?lampGridTexture:0);}
  if(top>=PhotographicPlateUnit&&photographicPlateTexture!=0){GL.ActiveTexture(TextureUnit.Texture0+PhotographicPlateUnit);GL.BindTexture(TextureTarget.Texture2D,photographicPlateTexture);}
  if(top>=PaintSegUnit&&paintSegTexture!=0){GL.ActiveTexture(TextureUnit.Texture0+PaintSegUnit);GL.BindTexture(TextureTarget.TextureBuffer,paintSegTexture);}
  if(top>=PaintIndexUnit&&paintIndexTexture!=0){GL.ActiveTexture(TextureUnit.Texture0+PaintIndexUnit);GL.BindTexture(TextureTarget.TextureBuffer,paintIndexTexture);}
  if(top>=PaintImageUnit&&paintImageTexture!=0){GL.ActiveTexture(TextureUnit.Texture0+PaintImageUnit);GL.BindTexture(TextureTarget.Texture2DArray,paintImageTexture);}
  GL.ActiveTexture(TextureUnit.Texture0);
 }
}
