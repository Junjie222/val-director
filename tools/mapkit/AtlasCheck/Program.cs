// AtlasCheck (mapkit): uploads a SourceLightmaps atlas to the GPU exactly as the Studio's GpuWorldRenderer.UploadLightmaps does
// (GL_COMPRESSED_RGBA_S3TC_DXT5 0x83F3, one CompressedTexImage2D per level, base 0 / max Levels-1), then reads every level back
// with glGetCompressedTexImage and compares it byte for byte with the file. It proves the driver accepts the atlas size (e.g. a
// non-power-of-two height) and keeps the raw blocks unchanged; it renders nothing. Hidden GLFW window (never shown), GL 4.6 core,
// using the OpenTK/GLFW binaries the Studio already ships. Run it under run-locked.ps1 (the GPU mutex).
// Usage: AtlasCheck <app-bin> <source-lightmaps-folder> <new-report.json>     Exit: 0 identical, 1 mismatch/GL error, 2 args/output exists.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

static class Program
{
 static string Bin="";
 static int Main(string[] args)
 {
  if(args.Length!=3||File.Exists(args[2])||Directory.Exists(args[2])){Console.Error.WriteLine("usage: AtlasCheck <app-bin> <source-lightmaps-folder> <new-report.json>");return 2;}
  Bin=Path.GetFullPath(args[0]);
  AssemblyLoadContext.Default.Resolving+=(context,name)=>{var path=Path.Combine(Bin,name.Name+".dll");return File.Exists(path)?context.LoadFromAssemblyPath(path):null;};
  AssemblyLoadContext.Default.ResolvingUnmanagedDll+=(assembly,name)=>
  {var path=Path.Combine(Bin,"runtimes","win-x64","native",Path.GetFileName(name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?name:name+".dll"));return File.Exists(path)?NativeLibrary.Load(path):IntPtr.Zero;};
  return Start(args);
 }
 [MethodImpl(MethodImplOptions.NoInlining)]
 static int Start(string[] args)=>Check.Run(Path.GetFullPath(args[1]),Path.GetFullPath(args[2]));
}

static class Check
{
 static string Sha(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
 public static int Run(string folder,string report)
 {
  var watch=Stopwatch.StartNew();
  using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"lightmap-bindings.json")));var atlas=json.RootElement.GetProperty("Atlas");
  int w=atlas.GetProperty("Width").GetInt32(),h=atlas.GetProperty("Height").GetInt32(),levels=atlas.GetProperty("Levels").GetInt32();
  var offsets=atlas.GetProperty("LevelOffsets").EnumerateArray().Select(x=>x.GetInt64()).ToArray();var sizes=atlas.GetProperty("LevelBytes").EnumerateArray().Select(x=>x.GetInt64()).ToArray();
  var raw=File.ReadAllBytes(Path.Combine(folder,atlas.GetProperty("File").GetString()!));var fileOk=Sha(raw)==atlas.GetProperty("Sha256").GetString();
  var rows=new List<object>();var errors=new List<string>();var exit=fileOk?0:1;string vendor="",renderer="",version="";int maxSize=0;
  var settings=new OpenTK.Windowing.Desktop.NativeWindowSettings{StartVisible=false,StartFocused=false,ClientSize=new OpenTK.Mathematics.Vector2i(64,64),Title="mapkit AtlasCheck",
   APIVersion=new Version(4,6),Profile=OpenTK.Windowing.Common.ContextProfile.Core};
  using(var window=new OpenTK.Windowing.Desktop.NativeWindow(settings))
  {
   window.MakeCurrent();
   vendor=OpenTK.Graphics.OpenGL4.GL.GetString(OpenTK.Graphics.OpenGL4.StringName.Vendor);renderer=OpenTK.Graphics.OpenGL4.GL.GetString(OpenTK.Graphics.OpenGL4.StringName.Renderer);version=OpenTK.Graphics.OpenGL4.GL.GetString(OpenTK.Graphics.OpenGL4.StringName.Version);
   maxSize=OpenTK.Graphics.OpenGL4.GL.GetInteger(OpenTK.Graphics.OpenGL4.GetPName.MaxTextureSize);
   var tex=OpenTK.Graphics.OpenGL4.GL.GenTexture();OpenTK.Graphics.OpenGL4.GL.BindTexture(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,tex);
   // the Studio's upload, call for call (GpuWorldRenderer.UploadLightmaps)
   for(var l=0;l<levels;l++){var data=raw.AsSpan((int)offsets[l],(int)sizes[l]).ToArray();OpenTK.Graphics.OpenGL4.GL.CompressedTexImage2D(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,(OpenTK.Graphics.OpenGL4.InternalFormat)0x83F3,w>>l,h>>l,0,data.Length,data);}
   OpenTK.Graphics.OpenGL4.GL.TexParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,OpenTK.Graphics.OpenGL4.TextureParameterName.TextureBaseLevel,0);OpenTK.Graphics.OpenGL4.GL.TexParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,OpenTK.Graphics.OpenGL4.TextureParameterName.TextureMaxLevel,levels-1);
   var upload=OpenTK.Graphics.OpenGL4.GL.GetError();if(upload!=OpenTK.Graphics.OpenGL4.ErrorCode.NoError){errors.Add("upload: "+upload);exit=1;}
   for(var l=0;l<levels;l++)
   {
    OpenTK.Graphics.OpenGL4.GL.GetTexLevelParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,(OpenTK.Graphics.OpenGL4.GetTextureParameter)0x1000,out int gw);
    OpenTK.Graphics.OpenGL4.GL.GetTexLevelParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,(OpenTK.Graphics.OpenGL4.GetTextureParameter)0x1001,out int gh);
    OpenTK.Graphics.OpenGL4.GL.GetTexLevelParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,(OpenTK.Graphics.OpenGL4.GetTextureParameter)0x86A0,out int gsize);
    OpenTK.Graphics.OpenGL4.GL.GetTexLevelParameter(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,(OpenTK.Graphics.OpenGL4.GetTextureParameter)0x1003,out int gformat);
    var back=new byte[Math.Max(gsize,1)];OpenTK.Graphics.OpenGL4.GL.GetCompressedTexImage(OpenTK.Graphics.OpenGL4.TextureTarget.Texture2D,l,back);
    var err=OpenTK.Graphics.OpenGL4.GL.GetError();var file=raw.AsSpan((int)offsets[l],(int)sizes[l]);var same=err==OpenTK.Graphics.OpenGL4.ErrorCode.NoError&&gsize==sizes[l]&&back.AsSpan().SequenceEqual(file);
    if(!same)exit=1;if(err!=OpenTK.Graphics.OpenGL4.ErrorCode.NoError)errors.Add($"level {l}: {err}");
    rows.Add(new{Level=l,Width=w>>l,Height=h>>l,GlWidth=gw,GlHeight=gh,GlInternalFormat=$"0x{gformat:X4}",FileBytes=sizes[l],GlCompressedBytes=gsize,FileSha256=Sha(file),ReadbackSha256=Sha(back),Identical=same});
   }
   OpenTK.Graphics.OpenGL4.GL.DeleteTexture(tex);
  }
  var doc=new{Schema="mapkit-atlas-gpu-check/1",Folder=folder,Atlas=new{Width=w,Height=h,Levels=levels,Bytes=raw.LongLength,FileSha256MatchesBindings=fileOk},
   Gl=new{Vendor=vendor,Renderer=renderer,Version=version,MaxTextureSize=maxSize},Levels=rows,Errors=errors,
   Method="CompressedTexImage2D per level as GpuWorldRenderer.UploadLightmaps (internal format 0x83F3), then glGetCompressedTexImage per level compared with the file; hidden window",
   Seconds=Math.Round(watch.Elapsed.TotalSeconds,2),ExitCode=exit};
  File.WriteAllText(report,JsonSerializer.Serialize(doc,new JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine($"atlas {w}x{h} x{levels} on {renderer}: {(exit==0?"identical":"MISMATCH")} ({errors.Count} GL errors); exit {exit}");
  return exit;
 }
}
