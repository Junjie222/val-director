using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// The first-person trailer take. tour=find lists long unbroken first-person fights with small pictures of each; tour=take films one of
// them (MVM_TOUR_TAKE = player,start ms,seconds) twice on the same frames: the clean 1440p picture at 60 fps with motion blur, and the editor around it, while the
// weapon's skin, the sun, the fog and the colour change and then return to the recorded look.
static partial class StudioTour
{
 static void SavePicture(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static async Task<byte[]> Clean(StudioWindow w,int width,int height)
 {
  var frame=w.Current!;var px=await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,includeFirstPersonOverlay:true);w.CrosshairForTour(px,width,height,frame);return px;
 }
 const int Rate=60;
 // Starts at full speed, so a change is seen on its beat rather than half a ramp later.
 static double Hit(double x){x=1-Math.Clamp(x,0,1);return 1-x*x*x;}
 static async Task FirstPersonAsync(StudioWindow w,string root,string mode,Action<string> show,List<object> report)
 {
  w.SelectTab(1);var match=w.MatchForChecks;string Gun()=>w.Current is {FirstPersonWeapon:true} f?GeneralPovWeapon.EquipmentCode(f.Equipment)??"":"";
  if(mode=="find")
  {
   const int Length=17000;var kills=w.ClipSource().Kills;var found=new List<(int Player,long Start,int Kills,string Guns)>();
   foreach(var one in kills)
   {
    var start=one.StartMs-4000;if(start<0||found.Any(f=>f.Player==one.Player&&Math.Abs(f.Start-start)<6000)||!match.AliveIntervals(one.Player).Any(a=>a.Start<=start&&a.End>=start+Length))continue;
    w.SelectPlayer(one.Player);var guns=new List<string>();var whole=true;for(var t=start;t<=start+Length&&whole;t+=500){w.SeekTo(t);var gun=Gun();whole=gun.Length>0;guns.Add(gun);}
    if(whole)found.Add((one.Player,start,kills.Count(k=>k.Player==one.Player&&k.StartMs>=start&&k.StartMs<start+Length),string.Join(' ',guns.Distinct())));
   }
   var n=0;foreach(var f in found.OrderByDescending(f=>f.Kills).Take(10))
   {
    w.SelectPlayer(f.Player);for(var i=0;i<9;i++){w.SeekTo(f.Start+i*2000);SavePicture(await Clean(w,480,270),480,270,Path.Combine(root,$"find-{n:00}-{i}.png"));}
    report.Add(new{Kind="find",Number=n++,f.Player,match.Players[f.Player].Label,f.Start,f.Kills,f.Guns});
   }
   return;
  }
  var plan=(Environment.GetEnvironmentVariable("MVM_TOUR_TAKE")??throw new InvalidDataException("Set MVM_TOUR_TAKE to player,start ms,seconds.")).Split(',');var player=int.Parse(plan[0],CultureInfo.InvariantCulture);var from=long.Parse(plan[1],CultureInfo.InvariantCulture);var seconds=double.Parse(plan[2],CultureInfo.InvariantCulture);
  var quick=plan.Length>3?int.Parse(plan[3],CultureInfo.InvariantCulture):1;// every n-th frame only, to look at a take before filming it
  var first=plan.Length>4?double.Parse(plan[4],CultureInfo.InvariantCulture):0;var last=plan.Length>5?double.Parse(plan[5],CultureInfo.InvariantCulture):seconds;// only this part of the take, in seconds
  var looks=new[]{"Primordium","Kuronami","Singularity","Belaflaire","Evori","Sky Reaper","Divergence","Neo Frontier"};var clean=Directory.CreateDirectory(Path.Combine(root,"clean")).FullName;var editor=Directory.CreateDirectory(Path.Combine(root,"editor")).FullName;Width=3840;
  w.SelectPlayer(player);w.HideOutlinerForTour();w.SeekTo(from);w.Timeline.Fit(from-4000,from+(long)(seconds*1000)+4000);var plain=RenderSettings.Composition;
  SceneKeyChannel Channel(string id)=>SceneKeyCatalog.All.First(c=>c.Id==id);
  var start0=SceneKeyCatalog.OpenGate(SceneKeyCatalog.OpenGate(plain,Channel("sun.intensity")),Channel("fog.density"));
  // Every change sits on a beat of the 100 BPM music, counted from the first frame. The recorded look is back for the quiet beats before the drop.
  const double Beat=.6,SunAt=8*Beat,FogAt=12*Beat,ColdAt=16*Beat,Back=22*Beat,Drop=24*Beat;double[] swaps=[..new[]{4,6,8,10,12,14,16,18,19,20,20.5,21,21.5,26,28,30}.Select(b=>b*Beat)];
  CompositionSettings At(double t)
  {
   var off=1-Hit((t-Back)/.45);var sun=Hit((t-SunAt)/1.5)*off;var fog=Hit((t-FogAt)/1.8)*off;var cold=Hit((t-ColdAt)/1.2)*off;if(sun+fog+cold<=0)return plain;
   double Mix(double x,double y,double k)=>x+(y-x)*k;
   return start0 with{SunIntensity=Mix(Mix(1,6.5,sun),2.2,cold),SunAzimuth=CameraMath.Wrap(start0.SunAzimuth+sun*70),SunElevation=Mix(start0.SunElevation,42,sun),SunWarmth=.55*sun*(1-cold),SkyIntensity=Mix(1,1.5,sun),
    FogDensity=Mix(1,5,fog),FogStartCm=start0.FogStartCm*(1-fog),FogHeightCm=start0.FogHeightCm+(3600-900*cold)*fog,FogRed=Mix(start0.FogRed,Mix(.76,.5,cold),fog),FogGreen=Mix(start0.FogGreen,Mix(.79,.66,cold),fog),FogBlue=Mix(start0.FogBlue,Mix(.82,.9,cold),fog),
    Temperature=-cold,Saturation=plain.Saturation*(1+.05*cold),Contrast=plain.Contrast,ExposureEv=plain.ExposureEv+.55*sun*(1-.7*fog)-.15*cold};
  }
  w.ShowPropertySection("skins");show("CinematicSkinPanel");var used=new Dictionary<string,int>();var swap=0;var recorded=false;var page="skins";var frames=(int)Math.Round(seconds*Rate);var marks=new List<object>();
  // The skin list shows this weapon only, with the chosen skin in view.
  void Reveal(string gun,string name)
  {
   if(Find<System.Windows.Controls.ComboBox>(w).FirstOrDefault(b=>b.Name=="CinematicSkinWeapon") is not { } filter)return;
   if(filter.Items.OfType<CinematicSkinPanel.WeaponChoice>().FirstOrDefault(c=>c.Code==gun) is { } choice&&!Equals(filter.SelectedItem,choice))filter.SelectedItem=choice;w.UpdateLayout();
   if(Find<System.Windows.Controls.Primitives.ToggleButton>(w).FirstOrDefault(b=>b.IsChecked==true&&b.Tag is CinematicSkinPanel.SkinRow row&&row.Name==name) is { } shown)shown.BringIntoView();
  }
  void Page(string id,string control){if(page==id+control)return;page=id+control;w.ShowPropertySection(id);w.UpdateLayout();if(control.Length>0&&w.Properties.SearchIndex().FirstOrDefault(h=>h.PageId==id&&h.Label==control) is { } hit)w.Properties.Jump(hit);}
  for(var i=0;i<frames;i+=quick)
  {
   var t=i/(double)Rate;w.SeekTo(from+(long)Math.Round(t*1000));
   while(swap<swaps.Length&&t>=swaps[swap])
   {
    swap++;var gun=Gun();var skins=CinematicSkinCatalog.All.Where(s=>s.Weapon==gun).DistinctBy(s=>s.Name).Where(s=>!s.Name.StartsWith("Origin",StringComparison.Ordinal)).ToArray();if(skins.Length==0)continue;
    var order=looks.Select(l=>skins.FirstOrDefault(s=>s.Name.Contains(l,StringComparison.OrdinalIgnoreCase))).OfType<CinematicSkin>().Concat(skins).DistinctBy(s=>s.Name).ToArray();var turn=used.GetValueOrDefault(gun);used[gun]=turn+1;var skin=order[turn%order.Length];w.ChooseSkin(gun,skin.Key);Reveal(gun,skin.Name);marks.Add(new{t,Weapon=gun,skin.Name});
   }
   if(t>=Back&&!recorded){recorded=true;w.ResetTourSkins();marks.Add(new{t,Weapon="",Name="Recorded"});}
   if(i==0||page=="skins"&&swap==0&&Gun() is {Length:>0} held&&held!="Melee")Reveal("AK",CinematicSkinPanel.Recorded);
   w.SetCompositionForChecks(At(t));
   if(t<SunAt||t>=Back)Page("skins","");else if(t<FogAt)Page("scene","Intensity");else if(t<ColdAt)Page("scene","Density");else Page("look","Temperature");
   if(t<first||t>=last)continue;
   var centre=from+t*1000;var times=MotionBlurSettings.SubframeTimes(centre,1000d/Rate,quick>1?1:8,180,0,match.DurationMs);var frame=w.ExactForTour(player,centre);var (width,height)=quick>1?(1280,720):(2560,1440);
   var px=await w.Gpu.CaptureRasterMotionBlurAsync(frame,At(t),[..times.Select(ms=>(w.ExactForTour(player,ms),At((ms-from)/1000)))],width,height,CancellationToken.None);w.CrosshairForTour(px,width,height,frame);
   SavePicture(px,width,height,Path.Combine(clean,$"{i/quick:0000}.png"));
   // The film starts as the picture alone; the editor around it is seen when the camera pulls back on the drop.
   if(t>=Drop)await SaveAsync(w,Path.Combine(editor,$"{i/quick:0000}.png"));
  }
  w.SetCompositionForChecks(plain);w.ResetTourSkins();Width=1920;var sound=quick>1&&first>0?null:await w.SoundForTour(Path.Combine(root,"gunfire.wav"),player,from,from+(long)(seconds*1000));
  report.Add(new{Kind="take",Rate,Sound=sound,Viewport=w.ViewportForTour(),player,from,seconds,quick,frames,SunAt,FogAt,ColdAt,Back,Drop,Skins=marks,Labels=w.Properties.SearchIndex().Where(h=>h.PageId is "scene" or "look").Select(h=>h.PageId+"/"+h.Section+"/"+h.Label).Take(80)});
 }
}
