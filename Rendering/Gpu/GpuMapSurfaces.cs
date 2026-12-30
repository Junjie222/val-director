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
 internal const float SurfaceNearCm=10;internal const int SurfaceViewRows=320,SurfacePrimitiveRows=64,SurfaceFogRows=32,SurfaceMeshRows=8;
 // A direction or place of this program's world in the game's: the same axes with Y turned over.
 static Vector3D GameSide(Vector3D v)=>new(v.X,-v.Y,v.Z);
 internal static float[] SurfaceView(CameraPose pose,int width,int height,double seconds)
 {
  var rows=new float[SurfaceViewRows*4];void Set(int row,double x,double y,double z,double w){rows[row*4]=(float)x;rows[row*4+1]=(float)y;rows[row*4+2]=(float)z;rows[row*4+3]=(float)w;}void Axis(int row,Vector3D v,double w=0)=>Set(row,v.X,v.Y,v.Z,w);
  var basis=NativeStage.CameraBasis(pose);var f=basis.Forward;var u=basis.Up;var r=Vector3D.CrossProduct(f,u);r.Normalize();f=GameSide(f);u=GameSide(u);r=GameSide(r);
  var across=1/Math.Tan(pose.Fov*Math.PI/360);var up=across*width/height;var eye=GameSide(new(pose.X,pose.Y,pose.Z));
  // World (camera at the origin) to clip: a row vector times rows of axes.
  Set(0,r.X*across,u.X*up,0,f.X);Set(1,r.Y*across,u.Y*up,0,f.Y);Set(2,r.Z*across,u.Z*up,0,f.Z);Set(3,0,0,SurfaceNearCm,0);
  Axis(32,r);Axis(33,u);Axis(34,f);Set(35,0,0,0,1);
  Set(44,across,0,0,0);Set(45,0,up,0,0);Set(46,0,0,0,1);Set(47,0,0,SurfaceNearCm,0);
  Axis(82,f);Axis(83,u);Axis(84,r);
  Set(87,0,0,1/SurfaceNearCm,-1e-8);Set(88,.5,-.5,.5,.5);
  Axis(89,eye);Axis(91,eye);Axis(92,-eye);
  Set(145,width,height,1d/width,1d/height);Set(152,0,0,1,1);
  return rows;
 }
 // One placed surface. The matrix is the mesh's axes and place in the game's world.
 internal static float[] SurfacePrimitive(MapSurfaces.Draw draw)
 {
  var rows=new float[SurfacePrimitiveRows*4];var m=draw.Matrix;double Length(int r)=>Math.Sqrt(m[r*3]*m[r*3]+m[r*3+1]*m[r*3+1]+m[r*3+2]*m[r*3+2]);
  for(var r=0;r<4;r++)for(var c=0;c<3;c++)rows[(2+r)*4+c]=(float)m[r*3+c];rows[5*4+3]=1;
  var mirrored=Vector3D.DotProduct(Vector3D.CrossProduct(new(m[0],m[1],m[2]),new(m[3],m[4],m[5])),new(m[6],m[7],m[8]))<0;
  rows[0]=BitConverter.UInt32BitsToSingle(0x8000u|(mirrored?0x40u:0));
  for(var r=0;r<3;r++)rows[22*4+r]=Length(r) is >1e-9 and var n?(float)(1/n):0;
  for(var c=0;c<3;c++)rows[23*4+c]=(float)m[9+c];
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
 const string SurfaceComposeFragment="""
  #version 430 core
  uniform sampler2D uSheets,uBehind,uInvLut;uniform bool uLinear;uniform float uExposure,uAmount;out vec4 outColor;
  TONEMAP
  float inverse(float d){return texture(uInvLut,vec2((clamp(d,0.0,1.0)*1023.0+0.5)/1024.0,0.5)).r;}
  void main(){ivec2 p=ivec2(gl_FragCoord.xy);vec4 s=texelFetch(uSheets,p,0)*uAmount;if(s.a<=0.0&&max(s.r,max(s.g,s.b))<=0.0)discard;vec3 F=max(s.rgb,vec3(0.0))*uExposure;float a=clamp(s.a,0.0,1.0);
   if(uLinear){outColor=vec4(F,a);return;}
   vec4 D=texelFetch(uBehind,p,0);vec3 G=vec3(inverse(D.r),inverse(D.g),inverse(D.b)),B=G;for(int i=0;i<2;i++){vec3 R=acesTonemap(B);B=max(B+G-vec3(inverse(R.r),inverse(R.g),inverse(R.b)),vec3(0.0));}
   outColor=vec4(acesTonemap(F+(1.0-a)*B),a+D.a*(1.0-a));}
  """;
 sealed record SurfaceProgram(int Id,MapSurfaces.Shader Shader,int PixelLoc,int TurnedLoc);
 sealed record SurfaceMesh(int VertexArray,int[] Buffers,int[] Textures);// texture coordinates, tangents, colours
 sealed record SurfaceDraw(MapSurfaces.Draw Draw,Vector3D Middle,double Radius,int PrimitiveOffset);
 MapSurfaces? mapSurfaces;SurfaceProgram[] surfacePrograms=[];SurfaceMesh[] surfaceMeshes=[];SurfaceDraw[] surfaceDraws=[];int[][] surfacePictures=[];int[] surfaceValueOffsets=[],surfaceMeshOffsets=[];
 int surfaceStatic,surfaceView,surfaceFog,surfaceNothing2D,surfaceNothing3D,surfaceDepthProgram,surfaceComposeProgram,surfaceVao,surfaceDepthTex,surfaceDepthFbo,surfaceTex,surfaceFbo,surfaceW,surfaceH,surfaceBehindTex,surfaceBehindFbo,surfaceBehindW,surfaceBehindH;bool surfaceBehindDeep;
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
  using var stream=new MemoryStream(LayerRows.File(picture.File,picture.Sha256));var image=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
  var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);return (image.PixelWidth,image.PixelHeight,pixels);
 }
 internal void LoadSurfaces(MapSurfaces found)
 {
  // Everything that can be wrong with the files is found before anything reaches the graphics card.
  var geometry=found.Meshes.AsParallel().AsOrdered().Select(MapSurfaces.Geometry).ToArray();
  var files=found.Looks.SelectMany(l=>l.Pictures).Distinct().ToArray();var decoded=files.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(DecodeSurfacePicture).ToArray();
  var wrongLength=GL.GetInteger(GetPName.MaxUniformBlockSize);
  surfacePrograms=[..found.Shaders.Select(s=>{var id=Link(s.Vertex,s.Pixel);GL.UseProgram(id);
   for(var b=0;b<s.Buffers.Count;b++){if(s.Buffers[b].Rows*16>wrongLength)throw new InvalidDataException("a surface's shader reads more than this graphics card allows");var at=GL.GetUniformBlockIndex(id,s.Buffers[b].Block);if(at>=0)GL.UniformBlockBinding(id,at,b);}
   for(var t=0;t<s.Slots.Count;t++)GL.Uniform1(GL.GetUniformLocation(id,s.Slots[t].Name),t+1);GL.Uniform1(GL.GetUniformLocation(id,"uScene"),0);return new SurfaceProgram(id,s,GL.GetUniformLocation(id,"uPixel"),GL.GetUniformLocation(id,"uTurned"));})];
  var pictures=new Dictionary<MapSurfaces.Picture,int>();
  for(var i=0;i<files.Length;i++)
  {
   var (w,h,px)=decoded[i];var id=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,id);
   GL.TexImage2D(TextureTarget.Texture2D,0,files[i].Srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,w,h,0,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,px);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)(files[i].Nearest?TextureMinFilter.NearestMipmapNearest:TextureMinFilter.LinearMipmapLinear));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)(files[i].Nearest?TextureMagFilter.Nearest:TextureMagFilter.Linear));
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)(files[i].ClampU?TextureWrapMode.ClampToEdge:TextureWrapMode.Repeat));GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)(files[i].ClampV?TextureWrapMode.ClampToEdge:TextureWrapMode.Repeat));
   pictures[files[i]]=id;
  }
  surfacePictures=[..found.Looks.Select(l=>l.Pictures.Select(p=>pictures[p]).ToArray())];
  static int Texels(float[] numbers,SizedInternalFormat format,List<int> buffers)
  {
   var buffer=GL.GenBuffer();GL.BindBuffer(BufferTarget.TextureBuffer,buffer);GL.BufferData(BufferTarget.TextureBuffer,numbers.Length*4,numbers,BufferUsageHint.StaticDraw);buffers.Add(buffer);
   var id=GL.GenTexture();GL.BindTexture(TextureTarget.TextureBuffer,id);GL.TexBuffer(TextureBufferTarget.TextureBuffer,format,buffer);return id;
  }
  surfaceMeshes=[..found.Meshes.Select((mesh,i)=>{var (corners,triangles)=geometry[i];int n=mesh.Vertices,stride=mesh.Stride,sets=mesh.CoordinateSets;var places=new float[n*3];var tangents=new float[n*8];var coordinates=new float[n*sets*2];var colours=new float[n*4];
   for(var v=0;v<n;v++)
   {
    var at=v*stride;Array.Copy(corners,at,places,v*3,3);Array.Copy(corners,at+3,tangents,v*8,3);Array.Copy(corners,at+6,tangents,v*8+4,4);Array.Copy(corners,at+10,coordinates,v*sets*2,sets*2);
    if(mesh.Colours)Array.Copy(corners,at+10+2*sets,colours,v*4,4);else colours.AsSpan(v*4,4).Fill(1);
   }
   var buffers=new List<int>();var array=GL.GenVertexArray();GL.BindVertexArray(array);var positions=GL.GenBuffer();buffers.Add(positions);GL.BindBuffer(BufferTarget.ArrayBuffer,positions);GL.BufferData(BufferTarget.ArrayBuffer,places.Length*4,places,BufferUsageHint.StaticDraw);
   GL.EnableVertexAttribArray(0);GL.VertexAttribPointer(0,3,VertexAttribPointerType.Float,false,0,0);
   var elements=GL.GenBuffer();buffers.Add(elements);GL.BindBuffer(BufferTarget.ElementArrayBuffer,elements);GL.BufferData(BufferTarget.ElementArrayBuffer,triangles.Length*4,triangles,BufferUsageHint.StaticDraw);GL.BindVertexArray(0);
   int[] texels=[Texels(coordinates,SizedInternalFormat.Rg32f,buffers),Texels(tangents,SizedInternalFormat.Rgba32f,buffers),Texels(colours,SizedInternalFormat.Rgba32f,buffers)];return new SurfaceMesh(array,[..buffers],texels);})];
  // Numbers that never change share one buffer: every look's, mesh's and placement's own part.
  GL.GetInteger(GetPName.UniformBufferOffsetAlignment,out int step);var all=new List<float>();int Add(float[] rows){while(all.Count*4%step!=0)all.Add(0);var at=all.Count*4;all.AddRange(rows);return at;}
  surfaceValueOffsets=[..found.Looks.Select(l=>Add(l.Values.Length>0?l.Values:new float[4]))];surfaceMeshOffsets=[..found.Meshes.Select(m=>Add(SurfaceMeshValues(m)))];
  surfaceDraws=[..found.Draws.Select(d=>{var (middle,radius)=SurfaceBall(d,found.Meshes[d.Mesh]);return new SurfaceDraw(d,middle,radius,Add(SurfacePrimitive(d)));})];
  surfaceStatic=GL.GenBuffer();GL.BindBuffer(BufferTarget.UniformBuffer,surfaceStatic);GL.BufferData(BufferTarget.UniformBuffer,all.Count*4,CollectionsMarshal.AsSpan(all).ToArray(),BufferUsageHint.StaticDraw);
  surfaceView=GL.GenBuffer();surfaceFog=GL.GenBuffer();surfaceNothing2D=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,surfaceNothing2D);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,new byte[4]);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);
  surfaceNothing3D=GL.GenTexture();GL.BindTexture(TextureTarget.Texture3D,surfaceNothing3D);GL.TexImage3D(TextureTarget.Texture3D,0,PixelInternalFormat.Rgba16f,1,1,1,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,new float[]{0,0,0,1});GL.TexParameter(TextureTarget.Texture3D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);
  surfaceDepthProgram=Link(AtmSkyVertex,SurfaceDepthFragment);surfaceComposeProgram=Link(AtmSkyVertex,SurfaceComposeFragment.Replace("TONEMAP",SurfaceTonemapGlsl()));surfaceVao=GL.GenVertexArray();
  GL.BindBuffer(BufferTarget.UniformBuffer,0);GL.UseProgram(program);ResetDrawState();mapSurfaces=found;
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
 // Paints every surface the camera sees into surfaceTex (light, cover) in linear scene values; false when there is none. `depth` is this
 // program's depth picture or, for the path tracer, the length of its first rays. Leaves its own framebuffer bound.
 bool PaintMapSurfaces(CameraPose pose,int width,int height,double timeMs,SourceFog.Fog? fog,int depth,bool traced)
 {
  LastMapSurfacesDrawn=0;if(mapSurfaces is not { } all||SurfacesOff)return false;
  var basis=NativeStage.CameraBasis(pose);var forward=GameSide(basis.Forward);var up=GameSide(basis.Up);var right=GameSide(Vector3D.CrossProduct(basis.Forward,basis.Up));right.Normalize();var eye=GameSide(new(pose.X,pose.Y,pose.Z));
  double tanH=Math.Tan(pose.Fov*Math.PI/360),tanV=tanH*height/width,lenH=Math.Sqrt(1+tanH*tanH),lenV=Math.Sqrt(1+tanV*tanV);
  var shown=new List<(SurfaceDraw Draw,double Depth)>();
  foreach(var d in surfaceDraws)
  {
   if(!SurfaceShown(d.Middle,d.Radius,eye,d.Draw.Nearest,d.Draw.Farthest))continue;var to=d.Middle-eye;double z=Vector3D.DotProduct(to,forward),x=Math.Abs(Vector3D.DotProduct(to,right)),y=Math.Abs(Vector3D.DotProduct(to,up));
   if(z<-d.Radius||(x-z*tanH)/lenH>d.Radius||(y-z*tanV)/lenV>d.Radius)continue;shown.Add((d,to.Length+d.Draw.SortOffset));
  }
  if(shown.Count==0)return false;
  // The game's order: its own ranks first, then the farther before the nearer.
  shown.Sort((a,b)=>a.Draw.Draw.Order!=b.Draw.Draw.Order?a.Draw.Draw.Order.CompareTo(b.Draw.Draw.Order):b.Depth.CompareTo(a.Depth));
  if(surfaceTex==0||surfaceW!=width||surfaceH!=height){SurfaceTarget(ref surfaceDepthTex,ref surfaceDepthFbo,PixelInternalFormat.R32f,width,height);SurfaceTarget(ref surfaceTex,ref surfaceFbo,PixelInternalFormat.Rgba16f,width,height);(surfaceW,surfaceH)=(width,height);}
  GL.Disable(EnableCap.DepthTest);GL.DepthMask(false);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);GL.Viewport(0,0,width,height);
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,surfaceDepthFbo);GL.UseProgram(surfaceDepthProgram);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,depth);int P(string n)=>GL.GetUniformLocation(surfaceDepthProgram,n);
  GL.Uniform1(P("uDepth"),0);GL.Uniform1(P("uHits"),1);if(traced){GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,aux2Tex);}GL.Uniform1(P("uTraced"),traced?1:0);GL.Uniform4(P("uLens"),(float)WorldFarCm,SurfaceNearCm,(float)tanH,(float)tanV);GL.Uniform2(P("uSize"),(float)width,(float)height);GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  GL.BindFramebuffer(FramebufferTarget.Framebuffer,surfaceFbo);GL.ClearColor(0,0,0,0);GL.Clear(ClearBufferMask.ColorBufferBit);GL.Enable(EnableCap.Blend);GL.BlendEquation(BlendEquationMode.FuncAdd);
  void Fill(int buffer,float[] rows){GL.BindBuffer(BufferTarget.UniformBuffer,buffer);GL.BufferData(BufferTarget.UniformBuffer,rows.Length*4,rows,BufferUsageHint.StreamDraw);}
  Fill(surfaceView,SurfaceView(pose,width,height,timeMs/1000));Fill(surfaceFog,SurfaceFog(fog,pose.Z));GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,surfaceDepthTex);
  int lastLook=-1,lastMesh=-1,lastShader=-1;
  foreach(var (d,_) in shown)
  {
   var look=all.Looks[d.Draw.Look];var use=surfacePrograms[look.Shader];var newShader=look.Shader!=lastShader;
   if(newShader){GL.UseProgram(use.Id);lastShader=look.Shader;}
   if(newShader||lastLook!=d.Draw.Look)
   {
    GL.Uniform4(use.PixelLoc,(float)height,SurfaceNearCm,look.HiddenBySolid?1f:0f,0f);
    if(look.TwoSided)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(TriangleFace.Back);}
    if(look.Blend==MapSurfaces.Blend.Additive)GL.BlendFuncSeparate(BlendingFactorSrc.One,BlendingFactorDest.One,BlendingFactorSrc.Zero,BlendingFactorDest.One);
    else GL.BlendFuncSeparate(look.Blend==MapSurfaces.Blend.Translucent?BlendingFactorSrc.SrcAlpha:BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.One,BlendingFactorDest.OneMinusSrcAlpha);
   }
   var mirrored=!look.TwoSided&&Vector3D.DotProduct(Vector3D.CrossProduct(new(d.Draw.Matrix[0],d.Draw.Matrix[1],d.Draw.Matrix[2]),new(d.Draw.Matrix[3],d.Draw.Matrix[4],d.Draw.Matrix[5])),new(d.Draw.Matrix[6],d.Draw.Matrix[7],d.Draw.Matrix[8]))<0;
   GL.FrontFace(mirrored?FrontFaceDirection.Cw:FrontFaceDirection.Ccw);if(use.TurnedLoc>=0)GL.Uniform1(use.TurnedLoc,mirrored?1:0);// the game tells a shader the side by the winding alone
   for(var b=0;b<use.Shader.Buffers.Count;b++)
   {
    var wanted=use.Shader.Buffers[b];var (buffer,at)=wanted.Kind switch{MapSurfaces.Source.View=>(surfaceView,0),MapSurfaces.Source.Fog=>(surfaceFog,0),MapSurfaces.Source.Primitive=>(surfaceStatic,d.PrimitiveOffset),MapSurfaces.Source.Material=>(surfaceStatic,surfaceValueOffsets[d.Draw.Look]),_=>(surfaceStatic,surfaceMeshOffsets[d.Draw.Mesh])};
    GL.BindBufferRange(BufferRangeTarget.UniformBuffer,b,buffer,at,wanted.Rows*16);
   }
   if(newShader||lastLook!=d.Draw.Look||lastMesh!=d.Draw.Mesh)for(var t=0;t<use.Shader.Slots.Count;t++)
   {
    var slot=use.Shader.Slots[t];GL.ActiveTexture(TextureUnit.Texture1+t);
    switch(slot.Kind)
    {
     case MapSurfaces.Source.Picture:GL.BindTexture(TextureTarget.Texture2D,surfacePictures[d.Draw.Look][slot.Picture]);break;
     case MapSurfaces.Source.Depth:GL.BindTexture(TextureTarget.Texture2D,surfaceDepthTex);break;
     case MapSurfaces.Source.TextureCoordinates:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[0]);break;
     case MapSurfaces.Source.Tangents:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[1]);break;
     case MapSurfaces.Source.VertexColours:GL.BindTexture(TextureTarget.TextureBuffer,surfaceMeshes[d.Draw.Mesh].Textures[2]);break;
     case MapSurfaces.Source.NoVolumetricFog:GL.BindTexture(TextureTarget.Texture3D,surfaceNothing3D);break;
     default:GL.BindTexture(TextureTarget.Texture2D,surfaceNothing2D);break;
    }
   }
   GL.BindVertexArray(surfaceMeshes[d.Draw.Mesh].VertexArray);GL.DrawElements(PrimitiveType.Triangles,d.Draw.Count,DrawElementsType.UnsignedInt,d.Draw.First*4);LastMapSurfacesDrawn++;lastLook=d.Draw.Look;lastMesh=d.Draw.Mesh;
  }
  GL.FrontFace(FrontFaceDirection.Ccw);return true;
 }
 void SurfaceStateBack(int draw,int read,int[] viewport,bool blend,bool cull,bool depth)
 {
  GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.FrontFace(FrontFaceDirection.Ccw);
  for(var b=0;b<8;b++)GL.BindBufferBase(BufferRangeTarget.UniformBuffer,b,0);GL.BindBuffer(BufferTarget.UniformBuffer,0);
  GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);if(blend)GL.Enable(EnableCap.Blend);else GL.Disable(EnableCap.Blend);if(cull)GL.Enable(EnableCap.CullFace);else GL.Disable(EnableCap.CullFace);if(depth)GL.Enable(EnableCap.DepthTest);else GL.Disable(EnableCap.DepthTest);
  GL.BindVertexArray(0);GL.ActiveTexture(TextureUnit.Texture0);GL.UseProgram(program);ResetDrawState();
 }
 // After the solid world and the marks on it, before glass, smoke and effects.
 void DrawMapSurfaces(ReplayFrame frame,int width,int height,CompositionSettings environment,double amount)
 {
  LastMapSurfacesDrawn=0;if(mapSurfaces is null||SurfacesOff||amount<=0||activeDisplayMode!=ViewportDisplayMode.Lit||realmLightingForFrame||layerMask is { } mask&&(mask.Data||!mask.Shows(LayerWorld)))return;
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);bool blend=GL.IsEnabled(EnableCap.Blend),cull=GL.IsEnabled(EnableCap.CullFace),depth=GL.IsEnabled(EnableCap.DepthTest);
  // The pictures the program keeps bound for its own shaders are put back unit by unit.
  var units=SaveSurfaceUnits();
  try
  {
   if(!CopyDepth(draw,width,height)||!PaintMapSurfaces(frame.Camera,width,height,frame.TimeMs,SourceFogEnabled?EnvironmentFog(environment,sourceFog!):null,depthCopyTexture,false))return;
   if(!HdrOutput)
   {
    if(surfaceBehindTex==0||surfaceBehindW!=width||surfaceBehindH!=height||surfaceBehindDeep!=DeepDisplayOutput){SurfaceTarget(ref surfaceBehindTex,ref surfaceBehindFbo,DeepDisplayOutput?PixelInternalFormat.Rgba16:PixelInternalFormat.Rgba8,width,height);(surfaceBehindW,surfaceBehindH,surfaceBehindDeep)=(width,height,DeepDisplayOutput);}
    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,surfaceBehindFbo);GL.BlitFramebuffer(viewport[0],viewport[1],viewport[0]+width,viewport[1]+height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Nearest);
   }
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.Disable(EnableCap.CullFace);
   if(HdrOutput){GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.One,BlendingFactor.OneMinusSrcAlpha);}else GL.Disable(EnableCap.Blend);
   GL.UseProgram(surfaceComposeProgram);int C(string n)=>GL.GetUniformLocation(surfaceComposeProgram,n);GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,surfaceBehindTex);GL.ActiveTexture(TextureUnit.Texture2);GL.BindTexture(TextureTarget.Texture2D,SmokeInvLut());GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,surfaceTex);
   GL.Uniform1(C("uSheets"),0);GL.Uniform1(C("uBehind"),1);GL.Uniform1(C("uInvLut"),2);GL.Uniform1(C("uLinear"),HdrOutput?1:0);GL.Uniform1(C("uExposure"),LightmapExposure);GL.Uniform1(C("uAmount"),(float)amount);
   GL.BindVertexArray(surfaceVao);GL.DrawArrays(PrimitiveType.Triangles,0,3);
  }
  finally{RestoreSurfaceUnits(units);SurfaceStateBack(draw,read,viewport,blend,cull,depth);GL.DepthMask(true);}
 }
 // The path tracer's own frame: the same picture over the lengths of its first rays. How much of it to lay on, 0 when there is nothing.
 float PaintTraceSheets()
 {
  LastMapSurfacesDrawn=0;if(mapSurfaces is null||SurfacesOff||traceSheets.Pose is null||traceSheets.Amount<=0||auxTex==0||layerMask is { } mask&&(mask.Data||!mask.Shows(LayerWorld)))return 0;
  GL.GetInteger(GetPName.DrawFramebufferBinding,out int draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out int read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);bool blend=GL.IsEnabled(EnableCap.Blend),cull=GL.IsEnabled(EnableCap.CullFace),depth=GL.IsEnabled(EnableCap.DepthTest);var units=SaveSurfaceUnits();
  try{return PaintMapSurfaces(traceSheets.Pose,traceW,traceH,traceSheets.TimeMs,traceSheets.Fog,auxTex,true)?(float)traceSheets.Amount:0;}
  finally{RestoreSurfaceUnits(units);SurfaceStateBack(draw,read,viewport,blend,cull,depth);GL.DepthMask(true);}
 }
 const int SurfaceUnits=20;
 static (int Two,int Three,int Cube,int Array,int Buffer)[] SaveSurfaceUnits()
 {
  var units=new (int,int,int,int,int)[SurfaceUnits];
  for(var i=0;i<SurfaceUnits;i++){GL.ActiveTexture(TextureUnit.Texture0+i);GL.GetInteger(GetPName.TextureBinding2D,out int two);GL.GetInteger(GetPName.TextureBinding3D,out int three);GL.GetInteger(GetPName.TextureBindingCubeMap,out int cube);GL.GetInteger(GetPName.TextureBinding2DArray,out int array);GL.GetInteger(GetPName.TextureBindingBuffer,out int buffer);units[i]=(two,three,cube,array,buffer);}
  GL.ActiveTexture(TextureUnit.Texture0);return units;
 }
 static void RestoreSurfaceUnits((int Two,int Three,int Cube,int Array,int Buffer)[] units)
 {
  for(var i=0;i<units.Length;i++){GL.ActiveTexture(TextureUnit.Texture0+i);GL.BindTexture(TextureTarget.Texture2D,units[i].Two);GL.BindTexture(TextureTarget.Texture3D,units[i].Three);GL.BindTexture(TextureTarget.TextureCubeMap,units[i].Cube);GL.BindTexture(TextureTarget.Texture2DArray,units[i].Array);GL.BindTexture(TextureTarget.TextureBuffer,units[i].Buffer);}
  GL.ActiveTexture(TextureUnit.Texture0);
 }
}
