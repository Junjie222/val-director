using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
public partial class App : Application
{
 static App()=>LinkPaths.ResolveAppFolder();
 protected override async void OnStartup(StartupEventArgs e)
 {
  base.OnStartup(e);LaunchDefaults.Apply(e.Args);
  // A failing check closes its window first, which would end the app with code 0 before the failure is reported.
  if(e.Args.Length>0&&e.Args[0].StartsWith("--verify",StringComparison.Ordinal))ShutdownMode=ShutdownMode.OnExplicitShutdown;
  // Tests exactly that: a window opens and closes, and the failure comes later. The exit code must be 1.
  if(e.Args is ["--verify-failure-exit-code"])
  {
   try{var window=new Window{Width=80,Height=60,Left=-4000,WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false};window.Show();window.Close();await Task.Delay(500);throw new InvalidOperationException("expected");}
   catch(InvalidOperationException){Shutdown(1);}return;
  }
  if(e.Args.Length is 2 or 3&&e.Args[0]==StartCheck.Argument)
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await StartCheck.RunAsync(this,e.Args[1],e.Args.Length==3?int.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):4);Shutdown(0);}
   catch(Exception error){var file=Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[1]))+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.FirstOrDefault()=="--prepare-replay"){ShutdownMode=ShutdownMode.OnExplicitShutdown;Shutdown(await ReplayPreparationCommand.RunAsync(this,e.Args));return;}
  if(e.Args.FirstOrDefault()=="--prepare-map"){ShutdownMode=ShutdownMode.OnExplicitShutdown;Shutdown(await Task.Run(()=>MapPreparationCommand.RunAsync(this,e.Args)));return;}
  if(e.Args.Length is 5 or 8&&e.Args[0]=="--export-photographic-scene")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try
   {
    var inv=System.Globalization.CultureInfo.InvariantCulture;CameraPose? camera=null;
    if(Environment.GetEnvironmentVariable("MVM_TRACE_CAMERA") is {Length:>0} text)
    {var c=text.Split(',').Select(x=>double.Parse(x,inv)).ToArray();if(c.Length!=6||c.Any(x=>!double.IsFinite(x)))throw new InvalidDataException("MVM_TRACE_CAMERA requires x,y,z,yaw,pitch,fov.");camera=new(c[0],c[1],c[2],c[3],c[4],0,c[5]);}
    await PhotographicSceneExport.ExportAsync(e.Args[1],e.Args[2],e.Args[3],long.Parse(e.Args[4],inv),camera,e.Args.Length==8?int.Parse(e.Args[5],inv):960,e.Args.Length==8?int.Parse(e.Args[6],inv):960,e.Args.Length==8?int.Parse(e.Args[7],inv):64);Shutdown(0);
   }
   catch(Exception error){var file=Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[3]))+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length>0&&e.Args[0].StartsWith("--",StringComparison.Ordinal)&&e.Args[0]!="--verify-shot-range")StudioWindow.ShotRangeFromKeys=false;
  if(e.Args.Length==2&&e.Args[0]=="--verify-shot-range")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ShotRangeVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[1]))+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-haven-agents")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(HavenAgentPolishVerification.Run(e.Args[1],e.Args[2]));}
   catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==3&&e.Args[0]=="--verify-iso-arena-square")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{var pack=ReplayPacks.ReadReplay(e.Args[2]);ReplayPacks.Activate(pack);Shutdown(IsoArenaSquareVerification.Run(Path.Combine(e.Args[1],"iso-arena-square-verification.json")));}
   catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-reliability-ui")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;var output=Path.GetFullPath(e.Args[1]);try
   {
    if(Directory.Exists(output)||File.Exists(output))throw new IOException("Use a new verification output directory.");Directory.CreateDirectory(output);
    var history=SidebarUndoVerification.Run();var timeline=TimelineInteractionVerification.Run();
    SceneObjectTransformVerification.Run(Path.Combine(output,"objects"));LensFlareAuthoringVerification.Run(Path.Combine(output,"flares"));
    TracePerformanceVerification.Run(Path.Combine(output,"trace-performance.json"));
    File.WriteAllText(Path.Combine(output,"verification.json"),System.Text.Json.JsonSerializer.Serialize(new{Passed=true,History=history,Timeline=timeline,NoGpu=true},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));Shutdown(0);
   }
   catch(Exception error){File.WriteAllText(output+".error.txt",error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==3&&e.Args[0]=="--verify-native-materials")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{SourceNormalSupplementVerification.Run(e.Args[1],e.Args[2]);Shutdown(0);}
   catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-trace-speed")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{TraceSpeedVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-trace-speed-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await TraceSpeedVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==5&&e.Args[0]=="--verify-trace-speed-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await TraceSpeedVerification.RunWorldAsync(e.Args[1],e.Args[2],long.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture),e.Args[4]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0] is "--verify-custom-sampling" or "--verify-campath-timing" or "--verify-render-eta")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try
   {
    if(e.Args[0]=="--verify-custom-sampling")CustomSamplingVerification.Run(e.Args[1]);
    else
    {
     Directory.CreateDirectory(e.Args[1]);object result;
     if(e.Args[0]=="--verify-campath-timing")result=CampathTimingVerification.Run();
     else{var checks=new List<string>();RenderEtaVerification.Verify((name,ok)=>{if(!ok)throw new InvalidDataException(name);checks.Add(name);});result=new{Passed=true,Checks=checks};}
     File.WriteAllText(Path.Combine(e.Args[1],"verification.json"),System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    }
    Shutdown(0);
   }
   catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-cinematic-lite")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{CinematicLiteVerification.Run(e.Args[1]);Shutdown(0);}
   catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-weapon-holding")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(WeaponHoldingVerification.Run(e.Args[1]));}
   catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==5&&e.Args[0]=="--capture-player")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await PlayerStillCapture.RunAsync(e.Args[1],e.Args[2],int.Parse(e.Args[3]),e.Args[4].Split(',').Select(x=>long.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray());Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 4 or 5&&e.Args[0]=="--capture-skins")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await SkinStillCapture.RunAsync(e.Args[1],e.Args[2],e.Args[3],e.Args.Length==5&&e.Args[4]=="traced");Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--capture-spike")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await SpikeStillCapture.RunAsync(e.Args[1],e.Args[2],e.Args.Length==4?int.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture):0);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-tp-ads-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ThirdPersonAdsVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-actors-studio")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ActorVerification.RunStudioAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[1]))+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-actors-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ActorVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-blood-look-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await BloodLookVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--verify-blood-white-world-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await BloodWhiteWorldVerification.RunGpuAsync(e.Args[1],e.Args[2],e.Args.Length==4?e.Args[3]:null);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-spray-paint")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(SprayPaintVerification.Run(e.Args[1]));}catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-spray-paint-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await SprayPaintVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[2]))+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-spray-paint-studio")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await SprayPaintVerification.RunStudioAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[1]))+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-screen-props")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(ScreenPropsVerification.Run(e.Args[1]));}catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-screen-props-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ScreenPropsVerification.RunGpuAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(Path.GetFullPath(e.Args[1]))+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-rain-lens-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await RainLensVerification.RunGpuAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-rain-lens")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(RainLensVerification.Run(e.Args[1]));}catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-blood-white-world")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{Shutdown(BloodWhiteWorldVerification.Run(e.Args[1]));}catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 5&&e.Args[0]=="--verify-white-world-reflections-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{var inv=System.Globalization.CultureInfo.InvariantCulture;await WhiteWorldReflectionVerification.RunGpuAsync(e.Args[1],e.Args[2],e.Args.Length==5?int.Parse(e.Args[3],inv):8,e.Args.Length==5?long.Parse(e.Args[4],inv):2004478);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=2&&e.Args[0] is "--verify-cinematic-skins" or "--verify-white-world-reflections")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try
   {
    if(e.Args[0]=="--verify-cinematic-skins")CinematicSkinsVerification.Run(e.Args[1]);
    else{WhiteWorldReflectionVerification.Run(e.Args[1]);if(e.Args.Length==3)WhiteWorldReflectionVerification.ShaderContracts(e.Args[2],e.Args[1]);}
    Shutdown(0);
   }
   catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==4&&e.Args[0]=="--dump-player-cameras")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await FrameRender.DumpPlayerCamerasAsync(e.Args[1],e.Args[2],e.Args[3]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==5&&e.Args[0]=="--probe-corpse")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await FrameRender.ProbeCorpseAsync(e.Args[1],e.Args[2],int.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture),long.Parse(e.Args[4],System.Globalization.CultureInfo.InvariantCulture));Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--dump-flower-bloom")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await FrameRender.DumpFlowerBloomAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--dump-world-presentation")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await FrameRender.DumpWorldPresentationAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--gallery-ability-looks")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{AbilityLookGallery.Run(e.Args[1],e.Args[2],e.Args.ElementAtOrDefault(3));Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(Path.GetFullPath(e.Args[2]),"error.txt"),error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-map-surfaces")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;try{MapSurfacesVerification.RunGpu(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;
  }
  if(e.Args.FirstOrDefault()=="--render-map")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;
   try{await MapRasterPreview.RunAsync(e.Args[1..]);Shutdown(0);}
   catch(Exception error){Console.Error.WriteLine(error.Message);Shutdown(1);}
   return;
  }
  // Allocate replay-bound rigs only after studio selection; avoid loading Pearl then Haven.
  if(e.Args.Length==6&&e.Args[0]=="--render-pathtraced")
  {try{var inv=System.Globalization.CultureInfo.InvariantCulture;await FrameRender.RunTracedAsync(e.Args[1],long.Parse(e.Args[2],inv),int.Parse(e.Args[3],inv),int.Parse(e.Args[4],inv),int.Parse(e.Args[5],inv));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  var legacy=Environment.GetEnvironmentVariable("MVM_LEGACY_VIEWER")=="1";
  var studioLaunch=!legacy&&(e.Args.Length==0||e.Args.Length==1&&(e.Args[0].EndsWith(".vrf",StringComparison.OrdinalIgnoreCase)||e.Args[0].EndsWith(CineProjectStore.Extension,StringComparison.OrdinalIgnoreCase)||SourceTakeFile.IsTake(e.Args[0])||e.Args[0].EndsWith(".mvmshot.json",StringComparison.OrdinalIgnoreCase)));
  if(!studioLaunch&&e.Args.FirstOrDefault() is not ("--verify-source-take" or "--verify-source-take-data"))PresentationBindings.Configure();
  if(e.Args.Length==2&&e.Args[0]=="--verify-lens-flare-finite")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{LensFlareFiniteVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--validate-prepared-replay")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;var output=Path.GetFullPath(e.Args[2]);try{var result=await AutomaticReplayImport.ValidatePackAsync(e.Args[1]);Directory.CreateDirectory(Path.GetDirectoryName(output)!);File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));Shutdown(0);}catch(Exception error){Directory.CreateDirectory(Path.GetDirectoryName(output)!);File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{Status="failed",Error=error.ToString()}));Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--validate-map-geometry")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;
   try
   {
    var output=Path.GetFullPath(e.Args[2]);Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    using var report=File.Open(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    object result;var code=0;
    try{result=await ReplayViewerLauncher.ValidateMapGeometryAsync(e.Args[1]);}
    catch(Exception error){result=new{Schema=ReplayViewerLauncher.MapGeometryCheckSchema,Status="failed",Error=error.Message};code=1;}
    System.Text.Json.JsonSerializer.Serialize(report,result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
    Shutdown(code);
   }
   catch(Exception error){Console.Error.WriteLine(error.Message);Shutdown(2);}
   return;
  }
  if(e.Args.Length==5&&e.Args[0]=="--validate-recorded-vfx-assets")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;
   var output=Path.GetFullPath(e.Args[4]);Directory.CreateDirectory(Path.GetDirectoryName(output)!);
   try
   {
    var report=await Task.Run(()=>NativeVfx.ValidateRecordedAssets(e.Args[1],e.Args[2],e.Args[3]));
    File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(report,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    Shutdown(0);
   }
   catch(Exception error)
   {
    File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{Status="failed",Error=error.Message}));
    Shutdown(1);
   }
   return;
  }
  if(e.Args.Length==3&&e.Args[0]=="--verify-captured-actor-pov")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{CapturedActorPovVerification.Run(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0] is "--verify-source-take" or "--verify-source-take-data")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await SourceTakeVerification.Run(e.Args[1],e.Args[2],e.Args[0]=="--verify-source-take-data");Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-pov-dof")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await PovDofVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"pov-dof-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-dof")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await DofVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"dof-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-preview-feedback")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await PreviewFeedbackVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"preview-feedback-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--capture-play")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await PlayYourselfVerification.CaptureAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"play-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-demo-discovery")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await DemoDiscoveryVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"demo-discovery-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=5&&e.Args[0]=="--capture-lit-artifacts")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await LitArtifactCapture.RunAsync(e.Args[1],e.Args[2],long.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture),e.Args[4..]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"lit-artifacts-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=4&&e.Args[0]=="--capture-map-views")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await MultiReplayVerification.CaptureViewsAsync(e.Args[1],e.Args[2],long.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture),e.Args[4..]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"map-views-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-multi-replay")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await MultiReplayVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"multi-replay-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0] is "--verify-iso-scene" or "--verify-scene-environment" or "--verify-iso-materials" or "--verify-pov-sight")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{if(e.Args[0]=="--verify-iso-scene")await IsoSceneRepairVerification.RunAsync(e.Args[1]);else if(e.Args[0]=="--verify-iso-materials")IsoNativeMaterialVerification.Run(e.Args[1]);else if(e.Args[0]=="--verify-pov-sight")PovSightVerification.Run(e.Args[1]);else SceneEnvironmentVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-inspection-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await PovInspectionGpuVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"inspection-gpu-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--render-painting-reference")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ProductionWorkflowVerification.RenderPaintingsAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==7&&e.Args[0]=="--verify-weapon-audio"){try{WeaponAudioVerification.Run(e.Args[1],e.Args[2],e.Args[3],e.Args[4],e.Args[5],e.Args[6]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0] is "--verify-trace-performance" or "--verify-work-area" or "--verify-video" or "--verify-production" or "--verify-inspections" or "--verify-inspection-motion")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{switch(e.Args[0]){case "--verify-trace-performance":TracePerformanceVerification.Run(e.Args[1]);break;case "--verify-work-area":await ReplayWorkAreaVerification.RunAsync(e.Args[1]);break;case "--verify-video":await VideoExportVerification.RunAsync(e.Args[1]);break;case "--verify-production":await ProductionWorkflowVerification.RunAsync(e.Args[1]);break;case "--verify-inspections":RecordedInspectionVerification.Run(e.Args[1]);break;case "--verify-inspection-motion":PovInspectionVerification.Run(e.Args[1]);break;}Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-cosmetic-rigs")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{CosmeticRigVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"cosmetic-rigs-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-cosmetic-gpu")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await CosmeticGpuVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"cosmetic-gpu-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-native-materials")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{if(File.Exists(e.Args[1]))throw new IOException("Use a new native material report.");File.WriteAllText(e.Args[1],System.Text.Json.JsonSerializer.Serialize(NativeCosmeticMaterials.VerifyConstantRules(),new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0] is "--verify-fidelity" or "--render-colour-reference")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{if(e.Args[0]=="--verify-fidelity")await FidelityFrameVerification.RunAsync(e.Args[1]);else await FidelityFrameVerification.RenderColourAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"fidelity-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-animation-studio")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await AnimationStudioVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"animation-studio-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-colour")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{SourceColourVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-abilities")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{AbilityVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-cosmetics")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{if(File.Exists(e.Args[1]))throw new IOException("Use a new cosmetics verification file.");var result=CosmeticDataVerification.Run(CosmeticData.DataDirectory,e.Args[2]);File.WriteAllText(e.Args[1],System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0] is "--verify-studio-layout" or "--verify-body-animation" or "--verify-shot-effects" or "--verify-composition" or "--verify-pov-rigs" or "--verify-campath-world")
  {
   ShutdownMode=ShutdownMode.OnExplicitShutdown;
   try{switch(e.Args[0]){case "--verify-studio-layout":await StudioLayoutVerification.RunAsync(e.Args[1]);break;case "--verify-body-animation":BodyAnimationVerification.Run(e.Args[1]);break;case "--verify-shot-effects":ShotEffectsVerification.Run(e.Args[1]);break;case "--verify-composition":CompositionVerification.Run(e.Args[1]);break;case "--verify-pov-rigs":PovRigVerification.Run(e.Args[1]);break;case "--verify-campath-world":CampathWorldVerification.Run(e.Args[1]);break;}Shutdown(0);}
   catch(Exception error){var file=Path.GetFullPath(e.Args[1])+".error.txt";Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,error.ToString());Shutdown(1);}return;
  }
  if(e.Args.Length==2&&e.Args[0]=="--verify-pov-weapons")
  {try{GeneralPovWeaponVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"pov-weapons-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-player-visibility")
  {try{await PlayerVisibilityVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"player-visibility-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>0&&e.Args[0].StartsWith("--"))ShutdownMode=ShutdownMode.OnExplicitShutdown;
  if(e.Args.Length==2&&e.Args[0]=="--probe-world-brush-mapping")
  {try{WorldBrushMappingProbe.Run(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"brush-mapping-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-gpu-viewmodel-parity")
  {try{await NativeUsabilityProbe.GpuViewmodelParityAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"gpu-viewmodel-parity-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-gl-export")
  {try{await OffscreenGlExportVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"gl-export-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-gl-export-full")
  {try{await FullGlExportVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"full-gl-export-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-frustum-parity")
  {try{await FrustumParityVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"frustum-parity-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--audit-gl-export-full-existing")
  {try{await FullGlExportVerification.AuditExistingAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"full-gl-export-audit-error.txt"),error.ToString());Shutdown(1);}return;}
  if((e.Args.Length is 2 or 3)&&e.Args[0]=="--measure-native-cadence")
  {try{await NativeUsabilityProbe.CadenceAsync(e.Args[1],e.Args.Length==3?int.Parse(e.Args[2]):40);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"cadence-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--render-weapon-motion-slices")
  {try{await NativeUsabilityProbe.WeaponSlicesAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"weapon-slices-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--probe-native-controls")
  {try{await NativeUsabilityProbe.ControlsAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"controls-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--probe-gpu")
  {try{await GpuViewportProbe.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"gpu-probe-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--probe-gpu-replay")
  {try{await GpuReplayPrototype.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"gpu-replay-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-gpu-integration")
  {try{await GpuIntegrationVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"gpu-integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-segments")
  {try{await SegmentedReplayVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"segment-verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-basepistol")
  {try{await BasePistolVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"basepistol-verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-ak-coverage")
  {try{await AkCoverageVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"ak-verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-smonk-import")
  {try{var scene=GltfScene.Load(e.Args[1],100);File.WriteAllText(e.Args[2],System.Text.Json.JsonSerializer.Serialize(new{Passed=true,scene.SourceSha256,scene.TriangleCount,Models=scene.Model.Children.Count,scene.TexturedMaterials,scene.ScopeNote}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-second-actor")
  {try{await SecondActorVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"second-actor-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==4&&e.Args[0]=="--dump-ability-pov")
  {try{await AbilityPovDump.RunAsync(e.Args[1],int.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture),e.Args[3]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-ability-pov")
  {try{await AbilityPovVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"ability-pov-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-reyna")
  {try{await ReynaKitVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"reyna-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--capture-native-gallery")
  {try{await NativeVfxVerification.GalleryAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"gallery-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--capture-native-closeups")
  {try{await NativeVfxCloseups.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"closeups-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--capture-ability-classes")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await AbilityCloseups.RunAsync(e.Args[1],e.Args[2],e.Args.Length==4?e.Args[3]:null);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.TrimEndingDirectorySeparator(e.Args[2])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--audit-abilities")
  {try{AbilityCoverageAudit.Write(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.FirstOrDefault()=="--audit-match"){ShutdownMode=ShutdownMode.OnExplicitShutdown;Shutdown(await MatchHealthAudit.RunAsync(e.Args));return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-match-health")
  {try{MatchHealthVerification.Write(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--audit-native-vfx")
  {try{NativeVfxAudit.Write(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-native-audit")
  {try{await NativeVfxAudit.VerifyAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"native-audit-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--verify-native-isolation")
  {try{await NativeVfxIsolation.RunAsync(e.Args[1],e.Args[2],e.Args.Length==4?e.Args[3]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"native-isolation-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]==NativeVfxIsolation.ChildFlag)
  {try{NativeVfxIsolation.WriteSignatures(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 4&&e.Args[0]=="--capture-native-shots")
  {try{await NativeVfxShots.RunAsync(e.Args[1],e.Args[2],e.Args.Length==4?e.Args[3]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"shots-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--dump-native-vfx")
  {try{NativeVfxVerification.Dump(e.Args[1],long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-native-vfx")
  {try{await NativeVfxVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"native-vfx-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-pro-export")
  {try{await ProExportVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"pro-export-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-render-passes")
  {try{await RenderPassesVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"render-passes-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-player-screen")
  {try{await PlayerScreenGpuVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"player-screen-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-level-view")
  {try{await LevelViewVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"level-view-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-replace-key")
  {try{await ReplaceKeyVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"replace-key-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-fit-campath")
  {try{await FitCampathVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"fit-campath-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-save-while-rendering")
  {try{await SaveWhileRenderingVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"save-while-rendering-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-left-off")
  {try{await LeftOffVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"left-off-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-memory-watchdog")
  {try{await MemoryWatchdogVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"memory-watchdog-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-crash-safety")
  {try{await CrashSafetyVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"crash-safety-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]==CrashSafetyVerification.ProbeFlag)
  {await CrashSafetyVerification.ProbeAsync(this,e.Args[1],e.Args[2]);return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-clean-playback")
  {try{await CleanPlaybackVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:"all");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"clean-playback-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-frame-step")
  {try{await FrameStepVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"frame-step-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-time-curve")
  {try{await TimeCurveVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"time-curve-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-pov-feel")
  {try{await PovFeelVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"pov-feel-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-smooth-view")
  {try{await SmoothViewVerification.RunAsync(e.Args[1],e.Args.Length==3&&e.Args[2]=="cpu");Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"smooth-view-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-loop-moments")
  {try{await LoopMomentsVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"loop-moments-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-thumbnail-still")
  {try{ThumbnailStillVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-thumbnail-still-render")
  {try{await ThumbnailStillVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"thumbnail-still-render-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-player-visibility-toggle")
  {try{PlayerToggleVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-player-visibility-render")
  {try{await PlayerToggleGpuVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"player-visibility-render-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-render-speed")
  {try{RenderSpeedVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-time-of-day")
  {try{TimeOfDayVerification.Run(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-look-tools")
  {try{await LookToolsVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"look-tools-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-scene-objects")
  {try{await SceneObjectsVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"scene-objects-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-atmosphere")
  {try{await AtmosphereVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"atmosphere-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--atmosphere-shots")
  {try{await AtmosphereVerification.RunShotsAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"atmosphere-shots-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-scene-keys")
  {try{await SceneKeysVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"scene-keys-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-studio-polish")
  {try{await StudioPolishVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"studio-polish-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 4&&e.Args[0]=="--capture-editor")
  {try{EditorPictures.Run(e.Args[1],e.Args.Length==4?double.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):1600,e.Args.Length==4?double.Parse(e.Args[3],System.Globalization.CultureInfo.InvariantCulture):900);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is >=2 and <=5&&e.Args[0]=="--capture-studio")
  {try{await StudioCapture.RunAsync(e.Args[1],e.Args.Length>=3?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):462000,e.Args.Length>=4?e.Args[3]:"ui",e.Args.Length==5?e.Args[4]:null);Shutdown(0);}catch(Exception error){File.WriteAllText(Path.GetFullPath(e.Args[1])+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is >=2 and <=4&&e.Args[0]=="--capture-ui")
  {try{await UiCapture.RunAsync(e.Args[1],e.Args.Length>=3&&e.Args[2]!="-"?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):null,e.Args.Length==4&&e.Args[3]=="camera-tools");Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==4&&e.Args[0]=="--audit-texture-match")
  {try{TextureMatchAudit.Run(e.Args[1],e.Args[2],e.Args[3]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[3]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--measure-freecam-input")
  {try{await FreecamMeasure.RunInputAsync(e.Args[1],e.Args.Length==3?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):462000);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--measure-freecam-keys")
  {try{await FreecamMeasure.RunKeysAsync(e.Args[1],e.Args.Length==3?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):462000);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--measure-freecam")
  {try{await FreecamMeasure.RunAsync(e.Args[1],e.Args.Length==3?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):462000);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--measure-playback")
  {try{await PlaybackMeasure.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-textures")
  {try{await SourceTextureVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-textures-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 3 or 5&&e.Args[0]=="--render-frame")
  {try{await FrameRender.RunAsync(e.Args[1],long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture),e.Args.Length==5?int.Parse(e.Args[3]):1280,e.Args.Length==5?int.Parse(e.Args[4]):720);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-volume")
  {try{await SourceVolumeVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-volume-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-lightmaps")
  {try{await SourceLightmapVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-lightmaps-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-ibl")
  {try{await SourceIblVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-ibl-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-alpha")
  {try{await SourceAlphaVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-alpha-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-fog")
  {try{await SourceFogVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-fog-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-mra")
  {try{await SourceMraVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-mra-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-shadows")
  {try{await SourceShadowVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-shadows-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-sun")
  {try{await SourceSunVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-sun-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-source-normals")
  {try{await SourceNormalVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-normals-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-wallpanel-normal")
  {try{await WallPanelNormalVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"wallpanel-normal-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-studio")
  {try{await StudioVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"studio-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-match-data")
  {try{await MatchDataVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"match-data-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--render-tag-check")
  {try{await MatchDataVerification.RenderTagCheckAsync(e.Args[1],e.Args.Length==3?long.Parse(e.Args[2],System.Globalization.CultureInfo.InvariantCulture):462000);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"tag-check-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 4 or 6 or 7&&e.Args[0]=="--render-pov")
  {try{var inv=System.Globalization.CultureInfo.InvariantCulture;await MatchDataVerification.RenderPovAsync(e.Args[1],int.Parse(e.Args[2],inv),long.Parse(e.Args[3],inv),e.Args.Length>=6?int.Parse(e.Args[4],inv):1280,e.Args.Length>=6?int.Parse(e.Args[5],inv):720,e.Args.Length==7?int.Parse(e.Args[6],inv):0);Shutdown(0);}catch(Exception error){if(!File.Exists(e.Args[1]+".error.txt"))File.WriteAllText(e.Args[1]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-zoom-sights")
  {ShutdownMode=ShutdownMode.OnExplicitShutdown;try{await ZoomSightVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"zoom-sights-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-timeline")
  {try{TimelineVerification.Run(e.Args[1],e.Args.Length>2?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"timeline-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length is 2 or 3&&e.Args[0]=="--verify-overlays")
  {if(Directory.Exists(e.Args[1])||File.Exists(e.Args[1])){Shutdown(2);return;}try{await OverlayVerification.RunAsync(e.Args[1],e.Args.Length==3?e.Args[2]:null);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"overlay-verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-keybinds")
  {try{await KeybindsVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"keybinds-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-shot-editor")
  {try{await ShotEditorVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"shot-editor-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-shot-editor-gpu")
  {try{await ShotEditorVerification.RunGpuAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"shot-editor-gpu-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-cine-project")
  {try{CineProjectVerification.Verify(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"cine-project-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=2&&e.Args[0]=="--capture-loader")
  {try{await CineProjectVerification.CaptureLoaderAsync(e.Args[1],e.Args[2..]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"capture-loader-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-loader-live")
  {try{await CineProjectVerification.LiveAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"loader-live-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-startup")
  {try{await StartupVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"startup-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-studio-startup")
  {try{await StudioStartupVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"studio-startup-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-dolly")
  {try{await DollyVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"dolly-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-cinematic-workflow")
  {try{await CinematicWorkflowVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"cinematic-workflow-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-source-blend")
  {try{await SourceBlendVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"source-blend-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-compact-extension-export")
  {try{await CompactExtensionExportVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"extension-export-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-reconstruction")
  {try{await ReconstructionVerification.RunAsync(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"reconstruction-verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=1&&e.Args.Length<=2&&e.Args[0]=="--reconstruct")
  {try{var window=await ReplayViewerLauncher.CreateReconstructedAsync(e.Args.Length==2?e.Args[1]:ReplayViewerLauncher.BundledReplay,true);window.Show();}catch(Exception error){new ReplayOpenWindow(error.Message).Show();}return;}
  if(e.Args.Length>=3&&e.Args.Length<=4&&e.Args[0]=="--render-reconstructed-sequence")
  {try{var clip=await ReplayClip.OpenReconstructedAsync(e.Args[1]);await ReplaySequenceExport.RunAsync(clip,e.Args[2],e.Args.Length==4?int.Parse(e.Args[3]):24);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-base-material")
  {try{await BaseMaterialVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-base-support")
  {try{BaseMaterialVerification.BaseSupport(e.Args[1]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[1]);File.WriteAllText(Path.Combine(e.Args[1],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-material-linear")
  {try{BaseMaterialVerification.Tint(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-fidelity")
  {try{await ReplayFidelityVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"verification-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--capture-replay")
  {try{await ReplayCapture.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"capture-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length>=3&&e.Args.Length<=4&&e.Args[0]=="--render-replay-sequence")
  {try{var clip=await ReplayClip.OpenReplayAsync(e.Args[1]);await ReplaySequenceExport.RunAsync(clip,e.Args[2],e.Args.Length==4?int.Parse(e.Args[3]):24);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2]+".error.txt",error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-replay")
  {try{await ReplaySliceVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-replay-support")
  {try{ReplaySliceVerification.CheckSupport(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[2],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--capture-first-person")
  {try{await FirstPersonCapture.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"capture-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-first-person")
  {try{await FirstPersonVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-bsite")
  {try{await BsiteMilestoneVerification.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){Directory.CreateDirectory(e.Args[2]);File.WriteAllText(Path.Combine(e.Args[2],"integration-error.txt"),error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--verify-bsite-scope")
  {try{BsiteScopeVerification.Run(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){if(!File.Exists(e.Args[2]))File.WriteAllText(e.Args[2],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==2&&e.Args[0]=="--verify-mesh")
  {if(File.Exists(e.Args[1])||Directory.Exists(e.Args[1])){Shutdown(2);return;}try{var checks=new List<string>();MeshReuseVerification.Run((value,name)=>{if(!value)throw new Exception(name);checks.Add(name);});File.WriteAllText(e.Args[1],System.Text.Json.JsonSerializer.Serialize(new{Passed=true,Checks=checks}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1],error.ToString());Shutdown(1);}return;}
  // Made-up data only: pictures decoded ahead, rays against a map, memory.
  if(e.Args.Length==2&&e.Args[0]=="--verify-memory-use")
  {if(File.Exists(e.Args[1])||Directory.Exists(e.Args[1])){Shutdown(2);return;}try{string[] checks=[..FirstPlayVerification.Run(),..MemoryUseVerification.Run()];File.WriteAllText(e.Args[1],System.Text.Json.JsonSerializer.Serialize(new{Passed=true,Checks=checks}));Shutdown(0);}catch(Exception error){File.WriteAllText(e.Args[1],error.ToString());Shutdown(1);}return;}
  if(e.Args.Length==3&&e.Args[0]=="--profile-render")
  {try{await RenderProfiling.RunAsync(e.Args[1],e.Args[2]);Shutdown(0);}catch(Exception error){try{File.WriteAllText(e.Args[2]+".error.txt",error.ToString());}catch{}Shutdown(1);}return;}
  if(e.Args.Length>=3&&e.Args[0]=="--benchmark-scene")
  {try{await ScenePerformance.RunAsync(e.Args[1],e.Args[2],e.Args.Length>3?int.Parse(e.Args[3]):1280,e.Args.Length>4?int.Parse(e.Args[4]):720,e.Args.Length>5?int.Parse(e.Args[5]):24);Shutdown(0);}catch(Exception error){Console.Error.WriteLine(error);Shutdown(1);}return;}
  if(e.Args.Length>0&&e.Args[0].StartsWith("--")&&(e.Args.Length<3||e.Args[0] is not ("--verify" or "--render-preview" or "--render-authoring" or "--render-stage-sequence" or "--render-imported-sequence"))){Shutdown(2);return;}
  if(e.Args.Length>=3&&e.Args[0] is "--verify" or "--render-preview" or "--render-authoring")
  {var extension=e.Args[0]=="--verify"?".json":".png";if(!string.Equals(Path.GetExtension(e.Args[2]),extension,StringComparison.OrdinalIgnoreCase)||File.Exists(e.Args[2])||Directory.Exists(e.Args[2])){Shutdown(2);return;}}
  if(e.Args.Length>0&&(e.Args[0]=="--render-stage-sequence"||e.Args[0]=="--render-imported-sequence"))
  {try{NativeStage.ExportSequence(e.Args[1],e.Args[2],e.Args.Length>3?int.Parse(e.Args[3]):12,e.Args[0]=="--render-imported-sequence");Shutdown(0);}catch(Exception error){Console.Error.WriteLine(error);Shutdown(1);}return;}
  if(e.Args.Length > 0 && e.Args[0] == "--verify")
  {
   try { await Verification.RunAsync(e.Args[1],e.Args[2],e.Args.Length>3?e.Args[3]:null); Shutdown(0); }
   catch(Exception error) { try{File.WriteAllText(e.Args[2],error.ToString());}catch(Exception outputError){Console.Error.WriteLine(outputError);} Shutdown(1); }
   return;
  }
  if(e.Args.Length > 0 && (e.Args[0] == "--render-preview"||e.Args[0]=="--render-authoring"))
  {
   try
   {
    var window=new MainWindow(e.Args[1]=="-"?null:ProjectSession.Open(e.Args[1]),true);
    if(e.Args[0]=="--render-authoring")
    {window.ShowAuthoring();((System.Windows.Controls.Button)window.CameraEditor.FindName("SampleButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));window.Status.Text="Offscreen actual WPF - public replay metadata with a synthetic manual camera example";}
    var width=e.Args.Length>3?Math.Max(1000,int.Parse(e.Args[3])):1280;
    var height=e.Args.Length>4?Math.Max(680,int.Parse(e.Args[4])):800;
    var root=(FrameworkElement)window.Content;
    root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
    var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(root);
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var output=File.Create(e.Args[2]);encoder.Save(output);Shutdown(0);
   }
   catch(Exception error){try{using var diagnostic=new StreamWriter(new FileStream(e.Args[2]+".error.txt",FileMode.CreateNew,FileAccess.Write));diagnostic.Write(error);}catch(Exception outputError){Console.Error.WriteLine(outputError);}Shutdown(1);}
   return;
  }
  var seed=Path.Combine(AppContext.BaseDirectory,"sample-project","B Site static snapshot.mvmproject");
  // Studio (dolly pass): start screen -> project -> studio editor. MVM_LEGACY_VIEWER=1 opens the previous viewer exactly as before.
  if(studioLaunch)
  {
   // Crash safety and startup checks (CrashReporter, StartupChecks): off-screen runs skip both; MVM_CRASH_REPORTS_OFF=1 skips the reporter.
   var file=e.Args.Length==1?Path.GetFullPath(e.Args[0]):null;
   if(!NativePlacement.Offscreen)
   {
    if(SingleInstance.Claim(file) is not { } only){Shutdown(0);return;}
    Exit+=(_,_)=>only.Dispose();only.Listen(path=>Dispatcher.BeginInvoke(()=>StudioStartup.OpenFromOutside(path)));PlayYourself.RegisterThisApp();
   }
   CrashReporter.CrashDialog=ErrorDialog.ShowCrash;CrashReporter.Install(this);StartupChecks.Start(RenderSettings.OutputFolder);
   await StudioStartup.RunAsync(this,file);return;
  }
  if(e.Args.Length==0||(e.Args.Length==1&&string.Equals(Path.GetExtension(e.Args[0]),".vrf",StringComparison.OrdinalIgnoreCase))){await ReplayViewerLauncher.ShowAsync(e.Args.Length==1?e.Args[0]:ReplayViewerLauncher.BundledReplay);return;}
  if(e.Args.Length==1&&e.Args[0].EndsWith(".mvmshot.json",StringComparison.OrdinalIgnoreCase))
  {try{(await ReplayViewerLauncher.OpenCinematicAsync(e.Args[0])).Show();}catch(Exception error){new ReplayOpenWindow("Could not open the camera take: "+error.Message).Show();}return;}
  try
  {
   var path=e.Args.Length==1?Path.GetFullPath(e.Args[0]):seed;
   if(e.Args.Length==1&&!File.Exists(path))throw new FileNotFoundException("Project file is missing.",path);
   var project=File.Exists(path)?ProjectSession.Open(path):null;var main=new MainWindow(project){Title="Valorant Director - B Site development snapshot"};
   if(project?.Document.Scene is not null){main.ShowAuthoring();main.Status.Text="Frozen B Site snapshot loaded. Preview scene opens the existing camera studio; the timeline moves only your camera.";}
   else main.Status.Text="B Site development build. Open the bundled sample project to start; no game connection.";
   main.Show();
  }
  catch(Exception error){MessageBox.Show("Could not open the development project: "+error.Message,"B Site development build",MessageBoxButton.OK,MessageBoxImage.Error);Shutdown(1);}
 }
}
