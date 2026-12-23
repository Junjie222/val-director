using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Every gun and skin with its zoom sight, at a recorded aimed moment of that gun: one picture each plus the geometry checks.
static class ZoomSightVerification
{
 internal static async Task RunAsync(string output,string? only=null)
 {
  if(Directory.Exists(output)||File.Exists(output))throw new IOException("Sight capture output must be new.");if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1 or attach a secondary display.");Directory.CreateDirectory(output);
  PresentationBindings.Configure();var match=MatchData.LoadBundled();var rigs=PovRigAnimation.LoadBundled();var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var manifest=Path.Combine(AppContext.BaseDirectory,"source-pov","sights","sight-manifest.json");using var library=JsonDocument.Parse(File.ReadAllBytes(manifest));var checks=new List<string>();var failures=new List<string>();var rows=new List<object>();void Check(bool ok,string label)=>(ok?checks:failures).Add(label);
  var weapons=library.RootElement.GetProperty("by_weapon").EnumerateObject().Select(p=>p.Name).Where(w=>only is null||only.Split(',').Contains(w)).ToArray();var skins=CosmeticSkins();
  var recorded=GeneralPovWeapon.CosmeticKeySelector;var viewer=await ReplayViewerLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   viewer.ShowActivated=false;viewer.ShowInTaskbar=false;viewer.WindowStartupLocation=WindowStartupLocation.Manual;viewer.Left=NativePlacement.Left;viewer.Top=NativePlacement.Top;viewer.Width=1280;viewer.Height=840;viewer.Show();
   var gpu=viewer.GpuViewport??throw new InvalidOperationException("GPU replay preview missing.");for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
   foreach(var weapon in weapons)
   {
    var frame=Aimed(weapon);if(frame is null){rows.Add(new{Weapon=weapon,Note="No recorded aimed moment of this gun in the bundled replay."});continue;}
    foreach(var key in new string?[]{null}.Concat(skins.Where(s=>s.Weapon==weapon).Select(s=>s.Key)))
    {
     GeneralPovWeapon.CosmeticKeySelector=null;var view=frame with{AuthoredCosmeticKey=key};var hip=rigs.Sample(view with{AuthoredCosmeticKey=key});var parts=hip?.Info.SightAccessoryParts??0;Check(parts>0,"Aiming shows a sight: "+weapon+" "+(key??"default"));
     Environment.SetEnvironmentVariable("MVM_POV_SIGHTS_OFF","1");rigs.ClearPoseCacheForChecks();var off=rigs.Sample(view);Environment.SetEnvironmentVariable("MVM_POV_SIGHTS_OFF",null);rigs.ClearPoseCacheForChecks();
     Check(off is not null&&hip is not null&&hip.Value.Model.Children.Count>off.Value.Model.Children.Count&&off.Value.Info.Muzzle==hip.Value.Info.Muzzle,"The sight only adds parts and leaves the gun's pose alone: "+weapon+" "+(key??"default"));
     var pixels=await gpu.CaptureExportFrameAsync(view,1280,720,CancellationToken.None,includeFirstPersonOverlay:true).WaitAsync(TimeSpan.FromSeconds(60));
     var image=BitmapSource.Create(1280,720,96,96,PixelFormats.Bgra32,null,pixels,1280*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(Path.Combine(output,weapon+"-"+(key??"default")+".png"),encoder.Save);
     rows.Add(new{Weapon=weapon,Key=key,view.TimeMs,SightParts=parts});
    }
   }
  }
  finally{GeneralPovWeapon.CosmeticKeySelector=recorded;Environment.SetEnvironmentVariable("MVM_POV_SIGHTS_OFF",null);viewer.Close();}
  File.WriteAllText(Path.Combine(output,"zoom-sights.json"),JsonSerializer.Serialize(new{Passed=failures.Count==0&&rows.Count>0,Checks=checks,Failures=failures,Rows=rows,NativeCosmeticMaterials.Unsupported},new JsonSerializerOptions{WriteIndented=true}));
  if(failures.Count>0)throw new InvalidDataException("Zoom sight checks failed: "+string.Join("; ",failures.Take(6)));

  (string Weapon,string Key)[] CosmeticSkins()
  {
   using var cosmetic=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"source-cosmetics","cosmetic-manifest.json")));var known=library.RootElement.GetProperty("by_variant").EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal);
   return cosmetic.RootElement.GetProperty("variants").EnumerateArray().Select(v=>(v.GetProperty("weapon_code").GetString()!,v.GetProperty("key").GetString()!)).Where(v=>known.Contains(v.Item2)).ToArray();
  }
  // Fully zoomed, standing still in the middle of a long aim: the first such moment of any player who holds the gun.
  ReplayFrame? Aimed(string weapon)
  {
   for(var time=0L;time<match.DurationMs;time+=250)foreach(var p in match.Players)
   {
    if(match.EquipmentAt(p.Index,time) is not { } held||GeneralPovWeapon.EquipmentCode(held)!=weapon)continue;ReplayFrame f;try{f=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,p.Index,time,match.PovHorizontalFov));}catch(InvalidDataException){continue;}
    if(f.FirstPersonWeapon&&GeneralPovWeapon.AdsSelector?.Invoke(f)>=.999&&GeneralPovWeapon.AdsSelector?.Invoke(f with{TimeMs=time+250})>=.999&&rigs.Sample(f) is{Info.InspectionPackage:null,Info.ActiveFireImpulses:0,Info.State:var state}&&state.Contains("idle",StringComparison.Ordinal))return f;
   }
   return null;
  }
 }
}
