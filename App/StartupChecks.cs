using System.Globalization;
using System.Runtime.InteropServices;
namespace ValorantMvm;
// One problem the start screen reports. Blocking: the Studio cannot draw (OpenGL); otherwise a warning (the rest still works).
sealed record StartupIssue(string Id,bool Blocking,string Title,string Text);
// What a hidden OpenGL context on this PC reports. Supported: a context of the version the Studio asks for could be created.
sealed record GlProbeResult(bool Supported,int Major,int Minor,string? Vendor,string? Renderer,string? Version,string? Error);
// Startup checks for the normal Studio launch, run once off the UI thread while Home opens (CrashSafetyVerification):
// OpenGL 4.6 (4.1 with MVM_GL_41=1) on a hidden window's own context (WGL, created and destroyed on a private thread, never shown),
// the movie encoder (media\ffmpeg.exe or PATH; a warning only: PNG sequences need no encoder) and the default render folder (a probe
// file opened delete-on-close in the folder, or in its nearest existing parent when the folder does not exist yet; nothing is created
// or left behind). Problems are shown on Home with plain wording; a passing PC shows nothing. The probe's GPU strings also feed crash
// reports until the Studio's renderer reports its own. Off-screen (automation) runs skip the checks unless a check supplies issues.
// MVM_STARTUP_CHECKS_OFF=1 skips them.
static class StartupChecks
{
 internal static IReadOnlyList<StartupIssue>? IssuesForChecks;internal static bool? EnvironmentOffForChecks;
 static readonly bool environmentOff=EnvironmentOff(Environment.GetEnvironmentVariable);
 internal static bool EnvironmentOff(Func<string,string?> env)=>env("MVM_STARTUP_CHECKS_OFF")=="1";
 internal static bool Enabled(bool offscreen,bool supplied)=>!(EnvironmentOffForChecks??environmentOff)&&(!offscreen||supplied);
 static Task<IReadOnlyList<StartupIssue>>? running;static GlProbeResult? probe;static readonly object gate=new();
 internal static GlProbeResult? LastProbe{get{lock(gate)return probe;}set{lock(gate)probe=value;}}
 internal static bool Gl41=>Environment.GetEnvironmentVariable("MVM_GL_41")=="1";
 // Starts the checks once (no-op when they are off); Home awaits Issues.
 internal static void Start(string outputFolder)
 {
  if(!Enabled(NativePlacement.Offscreen,IssuesForChecks is not null))return;
  lock(gate)running??=Task.Run(()=>Run(outputFolder));
 }
 internal static Task<IReadOnlyList<StartupIssue>> Issues
 {
  get{if(IssuesForChecks is { } supplied)return Task.FromResult(supplied);lock(gate)return running??Task.FromResult<IReadOnlyList<StartupIssue>>([]);}
 }
 internal static IReadOnlyList<StartupIssue> Run(string outputFolder)
 {
  var issues=new List<StartupIssue>();
  var gl=RunProbe(4,Gl41?1:6);lock(gate)probe=gl;
  if(gl.Vendor is not null)CrashReporter.NoteGpu(gl.Vendor,gl.Renderer,gl.Version,"startup");
  if(GlIssue(gl,Gl41) is { } g)issues.Add(g);
  if(EncoderIssue(AppContext.BaseDirectory,Environment.GetEnvironmentVariable("PATH")) is { } e)issues.Add(e);
  if(OutputIssue(outputFolder) is { } o)issues.Add(o);
  return issues;
 }
 // ---------- OpenGL ----------
 internal static StartupIssue? GlIssue(GlProbeResult r,bool gl41)
 {
  if(r.Supported)return null;var need=gl41?"4.1":"4.6";
  var found=r.Version is null?(r.Error is null?"no OpenGL driver answered":r.Error):$"this PC offers OpenGL {Short(r.Version)}"+(r.Renderer is null?"":$" on {r.Renderer}");
  return new("opengl",true,$"OpenGL {need} is not available",$"The Studio draws replays with OpenGL {need}, but {found}. Update the graphics driver from the GPU maker (NVIDIA, AMD or Intel); a remote desktop session or a basic display driver cannot run the Studio.");
 }
 // "4.6.0 NVIDIA 581.57" -> "4.6"; anything unparseable is returned as it is.
 internal static string Short(string version){var head=version.Split(' ')[0].Split('.');return head.Length>=2&&int.TryParse(head[0],NumberStyles.None,CultureInfo.InvariantCulture,out var a)&&int.TryParse(head[1],NumberStyles.None,CultureInfo.InvariantCulture,out var b)?$"{a}.{b}":version;}
 internal static (int Major,int Minor)? ParseVersion(string? version){if(version is null)return null;var s=Short(version).Split('.');return s.Length==2&&int.TryParse(s[0],NumberStyles.None,CultureInfo.InvariantCulture,out var a)&&int.TryParse(s[1],NumberStyles.None,CultureInfo.InvariantCulture,out var b)?(a,b):null;}
 // The Studio's own failure, worded with the probe's finding when OpenGL is the cause.
 internal static string RendererFailure(Exception error)=>LastProbe is { } p&&GlIssue(p,Gl41) is { } issue?issue.Title+". "+issue.Text+" ("+error.Message+")":"The renderer could not start: "+error.Message;
 internal static GlProbeResult RunProbe(int major,int minor)
 {
  GlProbeResult? result=null;var thread=new Thread(()=>{try{result=Probe(major,minor);}catch(Exception error){result=new(false,major,minor,null,null,null,"the OpenGL check failed: "+error.Message);}}){IsBackground=true,Name="MVM OpenGL check"};
  thread.Start();return thread.Join(TimeSpan.FromSeconds(15))?result!:new(false,major,minor,null,null,null,"the graphics driver did not answer within 15 s");
 }
 [StructLayout(LayoutKind.Sequential)] struct Pfd{public ushort Size,Version;public uint Flags;public byte PixelType,ColorBits,RedBits,RedShift,GreenBits,GreenShift,BlueBits,BlueShift,AlphaBits,AlphaShift,AccumBits,AccumRed,AccumGreen,AccumBlue,AccumAlpha,DepthBits,StencilBits,AuxBuffers,LayerType,Reserved;public uint LayerMask,VisibleMask,DamageMask;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct WndClass{public uint Size,Style;public nint Proc;public int ClsExtra,WndExtra;public nint Instance,Icon,Cursor,Background;public string? Menu,Name;public nint IconSmall;}
 delegate nint WndProc(nint hwnd,uint msg,nint w,nint l);
 delegate nint CreateContextAttribs(nint dc,nint share,int[] attributes);
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern ushort RegisterClassExW(ref WndClass c);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool UnregisterClassW(string name,nint instance);
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
 [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
 [DllImport("user32.dll")] static extern nint DefWindowProcW(nint hwnd,uint msg,nint w,nint l);
 [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
 [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd,nint dc);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
 [DllImport("gdi32.dll")] static extern int ChoosePixelFormat(nint dc,ref Pfd pfd);
 [DllImport("gdi32.dll")] static extern bool SetPixelFormat(nint dc,int format,ref Pfd pfd);
 [DllImport("opengl32.dll")] static extern nint wglCreateContext(nint dc);
 [DllImport("opengl32.dll")] static extern bool wglMakeCurrent(nint dc,nint context);
 [DllImport("opengl32.dll")] static extern bool wglDeleteContext(nint context);
 [DllImport("opengl32.dll",CharSet=CharSet.Ansi)] static extern nint wglGetProcAddress(string name);
 [DllImport("opengl32.dll")] static extern nint glGetString(uint name);
 static readonly WndProc proc=DefWindowProcW;
 static GlProbeResult Probe(int major,int minor)
 {
  var cls="MvmGlCheck"+Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture);var instance=GetModuleHandleW(null);
  var wc=new WndClass{Size=(uint)Marshal.SizeOf<WndClass>(),Style=0x20,Proc=Marshal.GetFunctionPointerForDelegate(proc),Instance=instance,Name=cls};// CS_OWNDC
  if(RegisterClassExW(ref wc)==0)return new(false,major,minor,null,null,null,"the OpenGL check could not create its hidden window");
  nint hwnd=0,dc=0,legacy=0,modern=0;
  try
  {
   hwnd=CreateWindowExW(0,cls,"",0x06000000,0,0,16,16,0,0,instance,0);// WS_CLIPCHILDREN|WS_CLIPSIBLINGS, never shown
   if(hwnd==0)return new(false,major,minor,null,null,null,"the OpenGL check could not create its hidden window");
   dc=GetDC(hwnd);var pfd=new Pfd{Size=(ushort)Marshal.SizeOf<Pfd>(),Version=1,Flags=0x4|0x20|0x1,PixelType=0,ColorBits=32,DepthBits=24,StencilBits=8};// DRAW_TO_WINDOW|SUPPORT_OPENGL|DOUBLEBUFFER
   var format=ChoosePixelFormat(dc,ref pfd);if(format==0||!SetPixelFormat(dc,format,ref pfd))return new(false,major,minor,null,null,null,"no OpenGL pixel format is available (a basic display driver or remote session)");
   legacy=wglCreateContext(dc);if(legacy==0||!wglMakeCurrent(dc,legacy))return new(false,major,minor,null,null,null,"no OpenGL driver answered (a basic display driver or remote session)");
   string? S(uint name){var p=glGetString(name);return p==0?null:Marshal.PtrToStringAnsi(p);}
   var vendor=S(0x1F00);var renderer=S(0x1F01);var version=S(0x1F02);
   var create=wglGetProcAddress("wglCreateContextAttribsARB");
   if((long)create is 0 or 1 or 2 or 3 or -1)return new(ParseVersion(version) is { } v&&(v.Major>major||v.Major==major&&v.Minor>=minor),major,minor,vendor,renderer,version,null);
   var make=Marshal.GetDelegateForFunctionPointer<CreateContextAttribs>(create);
   // WGL_CONTEXT_MAJOR/MINOR_VERSION with the compatibility profile, then the core profile: either one is enough.
   modern=make(dc,0,[0x2091,major,0x2092,minor,0x9126,0x2,0]);if(modern==0)modern=make(dc,0,[0x2091,major,0x2092,minor,0x9126,0x1,0]);
   if(modern!=0&&wglMakeCurrent(dc,modern)){var v=S(0x1F02);if(v is not null)version=v;vendor=S(0x1F00)??vendor;renderer=S(0x1F01)??renderer;}
   return new(modern!=0,major,minor,vendor,renderer,version,null);
  }
  finally
  {
   wglMakeCurrent(0,0);if(modern!=0)wglDeleteContext(modern);if(legacy!=0)wglDeleteContext(legacy);
   if(dc!=0)ReleaseDC(hwnd,dc);if(hwnd!=0)DestroyWindow(hwnd);UnregisterClassW(cls,instance);
  }
 }
 // ---------- movie encoder ----------
 internal static StartupIssue? EncoderIssue(string baseDirectory,string? path)=>VideoExport.TryFindEncoder(baseDirectory,path) is not null?null:
  new StartupIssue("ffmpeg",false,"Movie export is unavailable","The movie encoder (media\\ffmpeg.exe) is missing, so MP4 and MOV renders cannot be written. PNG and EXR image sequences and stills still work; reinstall the app to restore movie export.");
 // ---------- render folder ----------
 // Null when a file can be created in the folder (or, while it does not exist yet, in its nearest existing parent). Nothing is left behind.
 internal static string? FolderProblem(string folder)
 {
  string full;try{full=Path.GetFullPath(folder);}catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException){return "it is not a valid folder path";}
  var probeIn=full;
  while(!Directory.Exists(probeIn))
  {
   if(File.Exists(probeIn))return $"{probeIn} is a file, not a folder";
   var parent=Path.GetDirectoryName(probeIn);if(parent is null)return "its drive is not available";probeIn=parent;
  }
  var probeFile=Path.Combine(probeIn,".valorant-director-write-check-"+Guid.NewGuid().ToString("N")+".tmp");
  try{using var s=new FileStream(probeFile,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);s.WriteByte(0);return null;}
  catch(UnauthorizedAccessException){return "Windows denied write access (a read-only folder or drive, or Controlled folder access)";}
  catch(IOException error){return error.Message.TrimEnd('.');}
  finally{try{if(File.Exists(probeFile))File.Delete(probeFile);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }
 internal static StartupIssue? OutputIssue(string folder)=>FolderProblem(folder) is { } problem?new StartupIssue("output",false,"The render folder cannot be written",$"Renders go to {folder}, but {problem}. Choose another folder in Render settings before you render; projects still open and save.") :null;
}
