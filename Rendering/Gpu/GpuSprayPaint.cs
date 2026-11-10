using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;
namespace ValorantMvm;

// Spray paint and image sprays (SprayPaint.cs) in both renderers. paintAt is the same GLSL in the raster world shader (uniform-gated) and
// the trace kernel (compiled only into variants that have paint, MVM_PAINT, so a frame without paint runs the earlier program). It
// returns the paint's sRGB colour and coverage at a world point; the raster mixes it into the surface's base colour before lighting,
// the tracer into the linear albedo of every bounce. Over White world the white target is multiplied by the paint colour where it keeps
// its colours, or dimmed slightly (a faint imprint) where it bleaches. Buffers: units 26 (segments) and 27 (hash index), images on 28.
sealed partial class GpuWorldRenderer
{
 internal const string PaintGlsl="""
  uniform int uPaintCount,uDecalCount;uniform float uPaintCell;uniform bool uPaintBleached,uPaintEraserSoft;uniform vec4 uPaintGroup[64];uniform samplerBuffer uPaintSeg;uniform isamplerBuffer uPaintIndex;
  uniform vec4 uDecalA[16],uDecalU[16],uDecalV[16],uDecalN[16];uniform sampler2DArray uPaintImages;
  float paintHash(vec3 c){uvec3 q=uvec3(ivec3(floor(c)));uint h=(q.x*1664525u)^(q.y*22695477u)^(q.z*2654435761u);h^=h>>16;h*=2246822519u;h^=h>>13;h*=3266489917u;h^=h>>16;return float(h>>8)*(1.0/16777216.0);}
  // One brush segment: a soft capsule around the path, mottled inside the soft edge, with sparse droplets out to 1.5 radii; surfaces
  // turned away from the brush fade out. fp = the world size of a pixel here (cm): grains and droplets average out when it is large.
  float paintSeg(int s,vec3 p,vec3 n,float fp,float reveal){
   vec4 q=texelFetch(uPaintSeg,s*5+4);if(reveal<=q.x)return 0.0;vec4 m=texelFetch(uPaintSeg,s*5+2);float facing=dot(n,m.xyz);if(facing<=-0.6)return 0.0;
   vec4 a=texelFetch(uPaintSeg,s*5),b=texelFetch(uPaintSeg,s*5+1);vec3 ab=b.xyz-a.xyz;float t=clamp(dot(p-a.xyz,ab)/max(dot(ab,ab),1e-6),0.0,reveal<q.y?(reveal-q.x)/max(q.y-q.x,1e-6):1.0);
   vec3 dv=p-(a.xyz+ab*t);float d=sqrt(dot(dv,dv)),R=a.w;if(d>=R*1.5)return 0.0;
   // An eraser (reveal 2) wipes clean out to its radius and fades over the overspray beyond it. Its own soft edge and droplets used
   // to leave the rim of the paint behind as thin lines, plain to see over White world. MVM_PAINT_ERASER_SOFT=1 = the earlier eraser.
   if(reveal>1.5&&!uPaintEraserSoft)return (1.0-smoothstep(R,R*1.5,d))*m.w*smoothstep(-0.6,-0.5,facing);
   float soft=b.w,e0=min(R*(1.0-soft),R-0.25),core=1.0-smoothstep(e0,R,d),detail=1.0-smoothstep(0.25,1.0,fp*2.0);
   float g=paintHash(p*2.0+q.w);core=clamp(core+(g-0.5)*soft*core*(1.0-core)*2.0*detail,0.0,1.0);
   float density=0.2*(0.25+soft)*(1.0-smoothstep(R*0.9,R*1.5,d))*(d>=e0?1.0:0.0);float w=q.w*1.7+17.0;
   float drop=(density+((paintHash(p*2.5+w)>=1.0-density?1.0:0.0)-density)*detail)*0.85;
   return max(core,drop)*m.w*smoothstep(-0.6,-0.2,facing);}
  // Paint at a point: strokes in paint order (a stroke's segments take their maximum; erasers clear their own group), groups over one
  // another with their opacity, then image sprays. Returns sRGB colour and coverage; keep = the share that keeps its colour over White world.
  vec4 paintAt(vec3 p,vec3 n,float fp,out float keep){
   vec3 C=vec3(0.0);float A=0.0,W=0.0;
   if(uPaintCount>0){
    ivec3 c=ivec3(floor(p/uPaintCell));uint h=((uint(c.x)*73856093u)^(uint(c.y)*19349663u)^(uint(c.z)*83492791u))&16383u;
    int start=texelFetch(uPaintIndex,int(h)*2).r,count=texelFetch(uPaintIndex,int(h)*2+1).r;
    vec3 gC=vec3(0.0),col=vec3(0.0);float gA=0.0,gW=0.0,cov=0.0;int group=-1,stroke=-1,flags=0;
    for(int k=0;k<=count;k++){
     int s=k<count?texelFetch(uPaintIndex,32768+start+k).r:-1;int id=-1;vec4 info=vec4(0.0);if(s>=0){info=texelFetch(uPaintSeg,s*5+3);id=int(texelFetch(uPaintSeg,s*5+4).z+0.5);}
     if(id!=stroke){
      if(cov>0.0){if((flags&2)!=0){gC*=1.0-cov;gA*=1.0-cov;gW*=1.0-cov;}else{gC=col*cov+gC*(1.0-cov);gA=cov+gA*(1.0-cov);gW=float(flags&1)*cov+gW*(1.0-cov);}}
      int f=int(info.w+0.5);int g=s>=0?f>>2:-1;
      if(g!=group){if(group>=0&&gA>0.0){float o=uPaintGroup[group].y;C=gC*o+C*(1.0-gA*o);W=gW*o+W*(1.0-gA*o);A=gA*o+A*(1.0-gA*o);}gC=vec3(0.0);gA=0.0;gW=0.0;group=g;}
      stroke=id;cov=0.0;flags=f&3;col=info.rgb;}
     if(s>=0)cov=max(cov,paintSeg(s,p,n,fp,(flags&2)!=0?2.0:uPaintGroup[group].x));
    }
   }
   for(int i=0;i<uDecalCount;i++){
    vec3 N=uDecalN[i].xyz,d=p-uDecalA[i].xyz;float h=dot(d,N),depth=uDecalA[i].w;if(abs(h)>=depth)continue;float facing=dot(n,N);if(facing<=-0.6)continue;
    float u=dot(d,uDecalU[i].xyz)*0.5+0.5,v=0.5-dot(d,uDecalV[i].xyz)*0.5;if(u<0.0||u>1.0||v<0.0||v>1.0)continue;
    float rv=uDecalN[i].w;if(rv<1.0&&u>=rv)continue;int f=int(uDecalV[i].w+0.5);
    vec4 img=textureLod(uPaintImages,vec3(u,v,float(f>>1)),log2(max(fp*256.0*length(uDecalU[i].xyz),1.0)));
    float k=uDecalU[i].w*smoothstep(-0.6,-0.2,facing)*(1.0-smoothstep(depth*0.6,depth,abs(h)))*(rv<1.0?1.0-smoothstep(rv-0.03,rv,u):1.0);float a=img.a*k;
    C=img.rgb*k+C*(1.0-a);W=float(f&1)*a+W*(1.0-a);A=a+A*(1.0-a);}
   keep=A>0.0&&!uPaintBleached?W/A:0.0;return A>0.0?vec4(C/A,A):vec4(0.0);}
  // The White-world target under paint: the paint's colour where it keeps it, a faint imprint where it bleaches; a colour-wave drain greys it.
  vec3 paintStain(vec3 col,float a,float keep,float drain){vec3 s=mix(vec3(1.0),col,a*keep)*(1.0-0.06*a*(1.0-keep));return mix(s,vec3(dot(s,vec3(0.2126,0.7152,0.0722))),drain);}

  """;
 internal const string PaintTraceGlsl="\n  #ifdef MVM_PAINT\n  uniform float uPaintPixel;\n"+PaintGlsl+"  #endif\n";
 internal const int PaintSegUnit=26,PaintIndexUnit=27,PaintImageUnit=28;
 int paintSegBuffer,paintSegTexture,paintIndexBuffer,paintIndexTexture,paintImageTexture;SprayPaint.Geometry? paintUploaded;string paintLayerKey="";
 // The raster world program's paint (the tracer sets its own per sample).
 internal SprayPaint.Frame LastPaintFrame {get;private set;}=SprayPaint.Empty;internal SprayPaint.Frame LastTracePaintFrame {get;private set;}=SprayPaint.Empty;
 internal int PaintUploads {get;private set;}
 // Uploads what changed (segments when the strokes change, images when the set of images changes) and binds the paint units.
 void PreparePaint(SprayPaint.Frame f)
 {
  if(!f.Any)return;
  if(f.Geometry is { } g&&!ReferenceEquals(g,paintUploaded))
  {
   if(paintSegBuffer==0){paintSegBuffer=GL.GenBuffer();paintIndexBuffer=GL.GenBuffer();paintSegTexture=GL.GenTexture();paintIndexTexture=GL.GenTexture();}
   GL.BindBuffer(BufferTarget.TextureBuffer,paintSegBuffer);GL.BufferData(BufferTarget.TextureBuffer,Math.Max(1,g.Segments.Length)*sizeof(float),g.Segments.Length>0?g.Segments:new float[4],BufferUsageHint.StaticDraw);
   GL.BindBuffer(BufferTarget.TextureBuffer,paintIndexBuffer);GL.BufferData(BufferTarget.TextureBuffer,g.Index.Length*sizeof(int),g.Index,BufferUsageHint.StaticDraw);GL.BindBuffer(BufferTarget.TextureBuffer,0);
   GL.BindTexture(TextureTarget.TextureBuffer,paintSegTexture);GL.TexBuffer(TextureBufferTarget.TextureBuffer,SizedInternalFormat.Rgba32f,paintSegBuffer);
   GL.BindTexture(TextureTarget.TextureBuffer,paintIndexTexture);GL.TexBuffer(TextureBufferTarget.TextureBuffer,SizedInternalFormat.R32i,paintIndexBuffer);GL.BindTexture(TextureTarget.TextureBuffer,0);
   paintUploaded=g;PaintUploads++;
  }
  var key=string.Join("|",f.Layers.Select(l=>l.Image+":"+l.Sha))+"@"+ScreenMedia.ProjectFolder;
  if(paintImageTexture==0||key!=paintLayerKey)
  {
   if(paintImageTexture==0)paintImageTexture=GL.GenTexture();var n=Math.Max(1,f.Layers.Length);const int S=SprayPaint.ImageSide;
   GL.BindTexture(TextureTarget.Texture2DArray,paintImageTexture);GL.TexImage3D(TextureTarget.Texture2DArray,0,PixelInternalFormat.Rgba8,S,S,n,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,IntPtr.Zero);
   for(var i=0;i<f.Layers.Length;i++){var layer=SprayPaint.Image(f.Layers[i].Image,f.Layers[i].Sha);GL.TexSubImage3D(TextureTarget.Texture2DArray,0,0,0,i,S,S,1,GlPixelFormat.Bgra,PixelType.UnsignedByte,layer.Pbgra);}
   GL.GenerateMipmap(GenerateMipmapTarget.Texture2DArray);GL.TexParameter(TextureTarget.Texture2DArray,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2DArray,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.Texture2DArray,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2DArray,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   GL.BindTexture(TextureTarget.Texture2DArray,0);paintLayerKey=key;
  }
 }
 // The paint uniforms of the program `loc` belongs to (raster world program or a trace variant). With nothing to draw only the counts.
 void SetPaintUniforms(Func<string,int> loc,SprayPaint.Frame f)
 {
  var count=f.Geometry?.Count??0;GL.Uniform1(loc("uPaintCount"),count);GL.Uniform1(loc("uDecalCount"),f.DecalCount);if(!f.Any)return;
  GL.Uniform1(loc("uPaintSeg"),PaintSegUnit);GL.Uniform1(loc("uPaintIndex"),PaintIndexUnit);GL.Uniform1(loc("uPaintImages"),PaintImageUnit);
  GL.ActiveTexture(TextureUnit.Texture0+PaintSegUnit);GL.BindTexture(TextureTarget.TextureBuffer,paintSegTexture);GL.ActiveTexture(TextureUnit.Texture0+PaintIndexUnit);GL.BindTexture(TextureTarget.TextureBuffer,paintIndexTexture);
  GL.ActiveTexture(TextureUnit.Texture0+PaintImageUnit);GL.BindTexture(TextureTarget.Texture2DArray,paintImageTexture);GL.ActiveTexture(TextureUnit.Texture0);
  if(count>0){GL.Uniform1(loc("uPaintCell"),f.Geometry!.Cell);GL.Uniform4(loc("uPaintGroup"),SprayPaint.MaxGroups,f.Groups);}
  GL.Uniform1(loc("uPaintBleached"),f.Bleached?1:0);GL.Uniform1(loc("uPaintEraserSoft"),SprayPaint.EraserSoft?1:0);
  if(f.DecalCount>0){GL.Uniform4(loc("uDecalA"),SprayPaint.MaxDecals,f.DecalA);GL.Uniform4(loc("uDecalU"),SprayPaint.MaxDecals,f.DecalU);GL.Uniform4(loc("uDecalV"),SprayPaint.MaxDecals,f.DecalV);GL.Uniform4(loc("uDecalN"),SprayPaint.MaxDecals,f.DecalN);}
 }
 // The world program's paint for this frame: drawn in the Lit and Material viewport modes, Fast exports and passes that shade colour.
 void SetRasterPaint(CompositionSettings environment,long time)
 {
  var f=activeDisplayMode is ViewportDisplayMode.Lit or ViewportDisplayMode.Material?SprayPaint.Build(environment,time):SprayPaint.Empty;
  if(f.Any||LastPaintFrame.Any){PreparePaint(f);GL.UseProgram(program);SetPaintUniforms(n=>GL.GetUniformLocation(program,n),f);}LastPaintFrame=f;
 }
 // Scene objects and dropped weapons share the world layer but are not map surfaces: no paint on them.
 void SuspendPaint(bool off){if(!LastPaintFrame.Any)return;GL.UseProgram(program);GL.Uniform1(GL.GetUniformLocation(program,"uPaintCount"),off?0:LastPaintFrame.Geometry?.Count??0);GL.Uniform1(GL.GetUniformLocation(program,"uDecalCount"),off?0:LastPaintFrame.DecalCount);}
}
