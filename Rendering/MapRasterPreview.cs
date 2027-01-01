using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace ValorantMvm;

static class MapRasterPreview
{
 internal static async Task RunAsync(string[] args)
 {
  if(args.Length is not (3 or 5))
   throw new ArgumentException("Usage: --render-map <map-manifest.json> <new-output-dir> <x,y,z,yaw,pitch,fov>[;more places] [width height]");
  // More places are drawn as map-02.png and on, each also without the map's own water and light (-plain).
  var places=args[2].Split(';').Select(ReadCamera).ToArray();var camera=places[0];if(places.Length>32)throw new ArgumentException("At most 32 places.");
  var width=320;
  var height=180;
  if(args.Length==5&&(!int.TryParse(args[3],NumberStyles.Integer,CultureInfo.InvariantCulture,out width)||
   !int.TryParse(args[4],NumberStyles.Integer,CultureInfo.InvariantCulture,out height)||width is <16 or >1920||height is <16 or >1080))
   throw new ArgumentException("Map preview dimensions must be within 16x16 and 1920x1080.");
  var output=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Map preview output directory must be new.");

  var map=ReplayPacks.ReadMap(args[0]);
  if(map.Placeholder)throw new InvalidDataException("A placeholder does not supply native world geometry.");
  var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);
  var renderer=GpuWorldRenderer.ForMapPreview(scene);
  using var context=Window();
  context.MakeCurrent();
  renderer.Initialize();
  var pixels=Draw(renderer,camera,width,height);var drawn=renderer.LastMapSurfacesDrawn;var more=new List<(string Name,byte[] Pixels)>();var sheets=new List<int>{drawn};
  for(var i=0;places.Length>1&&i<places.Length;i++)
  {
   if(i>0){more.Add(($"map-{i+1:00}.png",Draw(renderer,places[i],width,height)));sheets.Add(renderer.LastMapSurfacesDrawn);}
   Environment.SetEnvironmentVariable("MVM_MAP_SURFACES_OFF","1");try{more.Add(($"map-{i+1:00}-plain.png",Draw(renderer,places[i],width,height)));}finally{Environment.SetEnvironmentVariable("MVM_MAP_SURFACES_OFF",null);}
  }

  var parent=Path.GetDirectoryName(output)!;
  Directory.CreateDirectory(parent);
  var temporary=Path.Combine(parent,".map-preview-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(temporary);
  var image=Path.Combine(temporary,"map.png");
  var report=Path.Combine(temporary,"preview.json");
  try
  {
   foreach(var (name,data) in more.Prepend(("map.png",pixels)))
   {
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,data,width*4)));
    NativeStage.WriteAtomicFile(Path.Combine(temporary,name),encoder.Save);
   }
   var receipt=new
   {
    Schema="mvm-map-raster-preview-1",Status="passed",MapCodename=map.Codename,MapManifestSha256=map.ManifestSha256,
    SceneSha256=scene.SourceSha256,Camera=camera,Width=width,Height=height,
    WorldModelsDrawn=renderer.LastWorldModelsDrawn,TrianglesDrawn=renderer.LastTrianglesDrawn,
    LightmappedModelsDrawn=renderer.LastLightmappedModelsDrawn,FarVistaModelsDrawn=renderer.LastFarVistaModelsDrawn,
    FogEnabled=renderer.SourceFogEnabled,SkyDomeDrawn=renderer.LastSkyDomeDrawn,MapSurfaces=renderer.MapSurfaceCount,MapSurfacesDrawn=drawn,MapSurfacesByPlace=sheets,MapSurfaceProblem=renderer.MapSurfaceProblem,
    PlayerBodiesDrawn=renderer.LastPlayerBodiesDrawn,PngSha256=ProjectSession.Hash(image)
   };
   NativeStage.WriteAtomicFile(report,stream=>JsonSerializer.Serialize(stream,receipt,new JsonSerializerOptions{WriteIndented=true}));
   Directory.Move(temporary,output);
  }
  finally
  {
   if(Directory.Exists(temporary))
   {
    File.Delete(image);foreach(var (name,_) in more)File.Delete(Path.Combine(temporary,name));
    File.Delete(report);
    Directory.Delete(temporary);
   }
  }
 }

 // Water and light sheets need OpenGL 4.3; an older graphics driver still shows the map without them.
 static NativeWindow Window()
 {
  NativeWindow Make(Version version)=>new(new NativeWindowSettings
  {
   StartVisible=false,StartFocused=false,ClientSize=new Vector2i(16,16),
   API=ContextAPI.OpenGL,APIVersion=version,Profile=ContextProfile.Core,Flags=ContextFlags.ForwardCompatible
  });
  try{return Make(new(4,6));}catch(Exception e)when(e is not OutOfMemoryException){return Make(new(4,1));}
 }

 static CameraPose ReadCamera(string value)
 {
  var fields=value.Split(',');
  var numbers=new double[6];
  if(fields.Length!=numbers.Length)throw new ArgumentException("Supply six camera values in native centimetres and degrees.");
  for(var i=0;i<numbers.Length;i++)
   if(!double.TryParse(fields[i],NumberStyles.Float,CultureInfo.InvariantCulture,out numbers[i])||!double.IsFinite(numbers[i]))
    throw new ArgumentException("Camera values must be finite numbers.");
  if(Math.Abs(numbers[0])>1e8||Math.Abs(numbers[1])>1e8||Math.Abs(numbers[2])>1e8||
   numbers[4] is <-90 or >90||numbers[5] is <1 or >175)
   throw new ArgumentException("Camera position, pitch or field of view is out of range.");
  return new(numbers[0],numbers[1],numbers[2],numbers[3]%360,numbers[4],0,numbers[5]);
 }

 internal static byte[] Draw(GpuWorldRenderer renderer,CameraPose camera,int width,int height,long timeMs=0,Action<ReplayFrame>? after=null)
 {
  var target=GL.GenFramebuffer();
  var color=GL.GenRenderbuffer();
  var depth=GL.GenRenderbuffer();
  try
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,target);
   GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,color);
   GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Rgba8,width,height);
   GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,RenderbufferTarget.Renderbuffer,color);
   GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);
   GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);
   GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,depth);
   if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)
    throw new InvalidOperationException("Map preview render target is incomplete.");
   GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
   GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   var frame=new ReplayFrame(timeMs,camera,-1,-1,false,false,"Map preview",FirstPersonWeapon:false,Pov:PovKind.None);
   renderer.Draw(frame,width,height,new CompositionSettings());after?.Invoke(frame);
   var pixels=renderer.ReadbackBgra(width,height);
   var error=GL.GetError();
   if(error!=ErrorCode.NoError)throw new InvalidOperationException("Map preview OpenGL error: "+error);
   return pixels;
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,0);
   GL.DeleteFramebuffer(target);
   GL.DeleteRenderbuffer(color);
   GL.DeleteRenderbuffer(depth);
  }
 }
}
