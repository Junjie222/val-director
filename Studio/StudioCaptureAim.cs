namespace ValorantMvm;
// aim[=gun+gun]: one first-person picture of every gun type of the open match at complete aim, one more at its second zoom step, and for a gun
// with a scope one before the aim and one while it zooms in; the scoped ones also path traced. A gun with a zoom that nobody aims in this
// match is shown at a moment it is held, with the aim set by this check ("made" in the name). Each picture is measured: what covers its middle, and how far the
// sight is from it.
// A gun with a scope and Chamber's own guns are also shown from in front of the player; Chamber's in hand, fired and just after they are gone.
static partial class StudioCapture
{
 static async Task Aimed(StudioWindow w,string root,string? only,List<object> report)
 {
  var match=w.MatchForChecks;if(!RecordedWeaponState.Available){report.Add(new{Kind="aim",Note="This match has no recorded weapon states."});return;}
  var states=RecordedWeaponState.LoadBundled();var guns=only?.Split('+',StringSplitOptions.RemoveEmptyEntries);bool Wanted(string gun)=>guns is null||guns.Contains(gun,StringComparer.OrdinalIgnoreCase)||guns.Contains(CinematicSkins.WeaponName(gun),StringComparer.OrdinalIgnoreCase);
  var moments=AimMoments.Of(states,match,ShotEvents.Available?ShotEvents.LoadBundled():null).Where(m=>Wanted(m.Gun)).ToList();var faults=new List<string>();var old=GeneralPovWeapon.AdsSelector;
  w.SelectTab(1);w.SetPlayerView(PlayerView.FirstPerson);
  async Task Picture(string name,int player,long time,string gun,bool aimed,bool trace)
  {
   w.SelectPlayer(player);w.SeekTo(time);var frame=w.Current;if(frame is null){faults.Add(name+": no picture at this time");return;}
   var pixels=await w.Gpu.CaptureExportFrameAsync(frame,1920,1080,CancellationToken.None,includeFirstPersonOverlay:true);w.CrosshairForTour(pixels,1920,1080,frame);Save(pixels,1920,1080,Path.Combine(root,name+".png"));
   var hands=GeneralPovWeapon.ViewmodelFov(frame);var view=GeneralPovWeapon.PoseInfo(frame)?.Aim;var off=view is {GunHidden:false}?view.Off(hands):null;var middle=GeneralPovWeapon.SampleShown(frame) is { } model?AimView.Middle(model,hands):null;
   if(aimed){if(middle is {Covered:>0})faults.Add($"{name}: {middle.Covered} of {middle.Rays} points around the middle are covered by the gun");if(off>HealthLimits.SightOff)faults.Add($"{name}: the sight is {off:0.000} of the picture beside the crosshair");if(view is null)faults.Add(name+": the gun is not aimed");}
   report.Add(new{Kind="aim",Name=name,Gun=CinematicSkins.WeaponName(gun),Player=player,TimeMs=time,Aim=GeneralPovWeapon.AdsSelector?.Invoke(frame),WorldFov=Math.Round(frame.Camera.Fov,2),HandsFov=Math.Round(hands,2),frame.FirstPersonWeapon,Skin=GeneralPovWeapon.CosmeticKey(frame) is not null,Scope=view?.GunHidden,Off=off,Basis=view?.Basis,Middle=middle});
   if(!trace)return;
   var traced=await w.Gpu.CapturePathTracedFrameAsync(frame,1280,720,64);w.CrosshairForTour(traced,1280,720,frame);Save(traced,1280,720,Path.Combine(root,name+"-traced.png"));
  }
  async Task Outside(string name,int player,long time)
  {
   w.SelectPlayer(player);w.SetPlayerView(PlayerView.Follow);w.EditPlayerView(new(170,0,0,155),null);w.SeekTo(time);
   if(w.Current is { } frame){Save(await w.Gpu.CaptureExportFrameAsync(frame,1920,1080,CancellationToken.None,includeFirstPersonOverlay:false),1920,1080,Path.Combine(root,name+".png"));report.Add(new{Kind="aim_outside",Name=name,Player=player,TimeMs=time});}else faults.Add(name+": no picture at this time");
   w.EditPlayerView(PlayerViewOffsets.DefaultOf(PlayerView.Follow),null);w.SetPlayerView(PlayerView.FirstPerson);
  }
  try
  {
   foreach(var own in moments.Where(m=>m.Level==1&&HavenChamber.GunClass(m.ClassPath) is not null))
   {
    var name="aim-"+CinematicSkins.WeaponName(own.Gun);var held=states.EquippedIntervals(own.Player).Where(h=>h.ClassPath==own.ClassPath).ToArray();var longest=held.MaxBy(h=>h.EndMsExclusive-h.StartMs)!;var still=longest.StartMs+Math.Min(1200,(longest.EndMsExclusive-longest.StartMs)/2);
    await Picture($"{name}-{still}-held",own.Player,still,own.Gun,false,false);await Outside($"{name}-{still}-held-outside",own.Player,still);
    if(ShotEvents.Available&&ShotEvents.LoadBundled().ForPlayer(own.Player).FirstOrDefault(s=>held.Any(h=>s.TimeMs>=h.StartMs&&s.TimeMs<h.EndMsExclusive)) is { } shot){await Picture($"{name}-{shot.TimeMs}-fired",own.Player,shot.TimeMs+40,own.Gun,false,false);await Outside($"{name}-{shot.TimeMs}-fired-outside",own.Player,shot.TimeMs+40);}
    await Picture($"{name}-{longest.EndMsExclusive}-gone",own.Player,longest.EndMsExclusive+250,own.Gun,false,false);await Outside($"{name}-{longest.EndMsExclusive}-gone-outside",own.Player,longest.EndMsExclusive+250);
   }
   foreach(var m in moments)
   {
    var name=$"aim-{CinematicSkins.WeaponName(m.Gun)}{(m.Level>1?"-step"+m.Level:"")}-{m.TimeMs}";var scoped=AimView.IsScoped(m.Gun);await Picture(name,m.Player,m.TimeMs,m.Gun,true,scoped||guns is not null);
    if(m.Level==1&&(scoped||guns is not null))await Outside(name+"-outside",m.Player,m.TimeMs);if(!scoped||m.Level>1)continue;
    await Picture(name+"-raised",m.Player,Math.Max(0,m.AimedMs-120),m.Gun,false,false);await Picture(name+"-zooming",m.Player,m.AimedMs+(m.Gun=="Boltsniper"?100:50),m.Gun,false,false);
   }
   // Guns with a zoom that nobody aims here.
   var seen=moments.Select(m=>m.Gun).ToHashSet(StringComparer.Ordinal);
   for(var player=0;player<match.Players.Count;player++)foreach(var held in states.EquippedIntervals(player))
   {
    var time=(held.StartMs+held.EndMsExclusive)/2;if(held.EndMsExclusive-held.StartMs<3000||AimMoments.Gun(match,player,time,held.ClassPath) is not { } gun||RecordedAim.Usual(gun).Length==0||!Wanted(gun)||!seen.Add(gun))continue;
    GeneralPovWeapon.AdsSelector=_=>1;var world=GeneralPovWeapon.WorldFovSelector;var hands=GeneralPovWeapon.ViewmodelFovSelector;var lens=RecordedAim.Usual(gun)[0];
    GeneralPovWeapon.WorldFovSelector=f=>PresentationBindings.MapLens((f.RecordedPovCamera??f.Camera).Fov,lens.WorldFov);GeneralPovWeapon.ViewmodelFovSelector=_=>lens.FirstPersonFov;PovRigAnimation.LoadBundled().ClearPoseCacheForChecks();
    try{await Picture($"aim-{CinematicSkins.WeaponName(gun)}-made-{time}",player,time,gun,true,AimView.IsScoped(gun)||guns is not null);}
    finally{GeneralPovWeapon.AdsSelector=old;GeneralPovWeapon.WorldFovSelector=world;GeneralPovWeapon.ViewmodelFovSelector=hands;PovRigAnimation.LoadBundled().ClearPoseCacheForChecks();}
   }
  }
  finally{GeneralPovWeapon.AdsSelector=old;}
  report.Add(new{Kind="aim_faults",Pictures=report.Count,Faults=faults});
 }
}
