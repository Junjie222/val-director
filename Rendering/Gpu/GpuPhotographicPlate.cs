using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// A photographic plate supplies surface lighting only. Native geometry still supplies coverage and depth; sky, scene objects,
// particles, fog and the lens/composition passes retain their normal draw paths. All GL work, including Dispose, stays on the draw callback.
sealed partial class GpuWorldRenderer
{
 const int PhotographicPlateUnit=23; // Reflection intermediates use 17..22; paint uses 26..28.
 int photographicPlateTexture,photographicPlateEnabledLoc,photographicPlateSamplerLoc,photographicPlateViewportLoc,photographicPlateSuspended;
 bool? photographicPlateEnabled;
 readonly HashSet<GpuMesh> photographicNativeMeshes=new(ReferenceEqualityComparer.Instance);

 internal static float[] PreparePhotographicPlatePixels(float[] topDownLinearRgba,int width,int height)
 {
  ArgumentNullException.ThrowIfNull(topDownLinearRgba);
  if(width<=0||height<=0||topDownLinearRgba.Length!=checked(width*height*4))throw new ArgumentException("A photographic plate needs one complete linear RGBA frame.");
  foreach(var value in topDownLinearRgba)if(!float.IsFinite(value))throw new ArgumentException("A photographic plate contains a non-finite colour.",nameof(topDownLinearRgba));
  var bottomUp=new float[topDownLinearRgba.Length];var row=checked(width*4);
  for(var y=0;y<height;y++)Array.Copy(topDownLinearRgba,y*row,bottomUp,(height-1-y)*row,row);
  return bottomUp;
 }

 internal IDisposable UsePhotographicPlate(float[] topDownLinearRgba,int width,int height)
 {
  if(photographicPlateTexture!=0)throw new InvalidOperationException("A photographic plate is already active.");
  var bottomUp=PreparePhotographicPlatePixels(topDownLinearRgba,width,height);
  if(program==0)throw new InvalidOperationException("The photographic plate needs an initialized renderer.");
  GL.GetInteger(GetPName.MaxTextureImageUnits,out var units);GL.GetInteger(GetPName.MaxTextureSize,out var maxSize);
  if(units<=PhotographicPlateUnit||width>maxSize||height>maxSize)throw new InvalidOperationException("The photographic plate exceeds this GPU's texture limits.");
  photographicPlateEnabledLoc=GL.GetUniformLocation(program,"uPhotographicPlateEnabled");photographicPlateSamplerLoc=GL.GetUniformLocation(program,"uPhotographicPlate");photographicPlateViewportLoc=GL.GetUniformLocation(program,"uPhotographicPlateViewport");
  if(photographicPlateEnabledLoc<0||photographicPlateSamplerLoc<0||photographicPlateViewportLoc<0)throw new InvalidOperationException("The photographic plate shader is unavailable.");
  GL.GetUniform(program,photographicPlateEnabledLoc,out int oldEnabled);GL.GetUniform(program,photographicPlateSamplerLoc,out int oldSampler);var oldViewport=new float[2];GL.GetUniform(program,photographicPlateViewportLoc,oldViewport);
  GL.GetInteger(GetPName.CurrentProgram,out var priorProgram);GL.GetInteger(GetPName.ActiveTexture,out var priorActive);
  GL.GetInteger(GetPName.PixelUnpackBufferBinding,out var unpackBuffer);GL.GetInteger(GetPName.UnpackAlignment,out var unpackAlignment);GL.GetInteger(GetPName.UnpackRowLength,out var unpackRowLength);GL.GetInteger(GetPName.UnpackSkipRows,out var unpackSkipRows);GL.GetInteger(GetPName.UnpackSkipPixels,out var unpackSkipPixels);GL.GetInteger(GetPName.UnpackSwapBytes,out var unpackSwapBytes);
  GL.ActiveTexture(TextureUnit.Texture0+PhotographicPlateUnit);GL.GetInteger(GetPName.TextureBinding2D,out var priorTexture);
  var scope=new PhotographicPlateScope(this,priorTexture,oldEnabled,oldSampler,oldViewport);
  try
  {
   scope.Texture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,scope.Texture);GL.BindBuffer(BufferTarget.PixelUnpackBuffer,0);
   GL.PixelStore(PixelStoreParameter.UnpackAlignment,1);GL.PixelStore(PixelStoreParameter.UnpackRowLength,0);GL.PixelStore(PixelStoreParameter.UnpackSkipRows,0);GL.PixelStore(PixelStoreParameter.UnpackSkipPixels,0);GL.PixelStore(PixelStoreParameter.UnpackSwapBytes,0);
   GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba32f,width,height,0,GlPixelFormat.Rgba,PixelType.Float,bottomUp);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
   GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
   GL.UseProgram(program);GL.Uniform1(photographicPlateSamplerLoc,PhotographicPlateUnit);GL.Uniform1(photographicPlateEnabledLoc,1);GL.Uniform2(photographicPlateViewportLoc,(float)width,(float)height);
   photographicNativeMeshes.Clear();photographicPlateSuspended=0;photographicPlateTexture=scope.Texture;photographicPlateEnabled=true;
   return scope;
  }
  catch{scope.Dispose();throw;}
  finally
  {
   GL.BindBuffer(BufferTarget.PixelUnpackBuffer,unpackBuffer);GL.PixelStore(PixelStoreParameter.UnpackAlignment,unpackAlignment);GL.PixelStore(PixelStoreParameter.UnpackRowLength,unpackRowLength);GL.PixelStore(PixelStoreParameter.UnpackSkipRows,unpackSkipRows);GL.PixelStore(PixelStoreParameter.UnpackSkipPixels,unpackSkipPixels);GL.PixelStore(PixelStoreParameter.UnpackSwapBytes,unpackSwapBytes);
   GL.UseProgram(priorProgram);GL.ActiveTexture((TextureUnit)priorActive);
  }
 }

 // Called with the main material program bound. The draw can be supersampled while the plate remains at the selected output size.
 void PhotographicPlateViewport(int width,int height)
 {
  if(photographicPlateTexture!=0)GL.Uniform2(photographicPlateViewportLoc,(float)width,(float)height);
 }
 void PhotographicPlateForMesh(GpuMesh mesh)
 {
  if(photographicPlateTexture==0)return;var enabled=photographicPlateSuspended==0&&!photographicNativeMeshes.Contains(mesh);
  if(photographicPlateEnabled==enabled)return;GL.Uniform1(photographicPlateEnabledLoc,enabled?1:0);photographicPlateEnabled=enabled;
 }
 void RememberPhotographicNativeMeshes(List<TranslucentDraw> translucent,int first)
 {
  if(photographicPlateTexture==0)return;for(var i=first;i<translucent.Count;i++)photographicNativeMeshes.Add(translucent[i].Mesh);
 }
 sealed class PhotographicPlateScope(GpuWorldRenderer renderer,int priorTexture,int oldEnabled,int oldSampler,float[] oldViewport):IDisposable
 {
  GpuWorldRenderer? owner=renderer;internal int Texture;
  public void Dispose()
  {
   if(owner is not { } r)return;owner=null;r.photographicPlateTexture=0;r.photographicPlateSuspended=0;r.photographicPlateEnabled=null;r.photographicNativeMeshes.Clear();
   GL.GetInteger(GetPName.CurrentProgram,out var priorProgram);GL.GetInteger(GetPName.ActiveTexture,out var priorActive);
   try{GL.UseProgram(r.program);GL.Uniform1(r.photographicPlateEnabledLoc,oldEnabled);GL.Uniform1(r.photographicPlateSamplerLoc,oldSampler);GL.Uniform2(r.photographicPlateViewportLoc,oldViewport[0],oldViewport[1]);}
   finally
   {
    try{GL.ActiveTexture(TextureUnit.Texture0+PhotographicPlateUnit);GL.BindTexture(TextureTarget.Texture2D,priorTexture);if(Texture!=0)GL.DeleteTexture(Texture);}
    finally{GL.UseProgram(priorProgram);GL.ActiveTexture((TextureUnit)priorActive);}
   }
  }
 }
}
