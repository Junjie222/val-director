using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-player-visibility-render <new-dir>: the Studio on the bundled replay, a shot camera on a group of players. All players vs "Show only
// this player" from the strip's context menu, in raster, the Players matte pass and a short traced sample: hidden players' pixels change,
// the matte keeps only the shown player, body counters drop to one. Undo/redo, save/reopen and the hidden player's own POV are covered.
static class PlayerToggleGpuVerification
{
 static void Save(byte[] p,int w,int h,string path){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,p,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var f=new FileStream(path,FileMode.CreateNew);e.Save(f);}
 static void SaveMask(byte[] m,int w,int h,string path){var px=new byte[w*h*4];for(var i=0;i<m.Length;i++){px[i*4]=px[i*4+1]=px[i*4+2]=m[i];px[i*4+3]=255;}Save(px,w,h,path);}
 static int Diff(byte[] a,byte[] b,int i)=>Math.Abs(a[i*4]-b[i*4])+Math.Abs(a[i*4+1]-b[i*4+1])+Math.Abs(a[i*4+2]-b[i*4+2]);
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");Directory.CreateDirectory(root);
  var passed=new List<string>();var stats=new Dictionary<string,object>();void Check(bool ok,string name,string detail=""){stats["Last"]=name+" "+detail;if(!ok)throw new InvalidOperationException("Check failed: "+name+" "+detail);passed.Add(name);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");LookPresets.Folder=Path.Combine(sandbox,"presets");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Player visibility",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  var ok=false;
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("Studio did not present GPU frames off-screen.");
   var match=MatchData.LoadBundled();const int width=640,height=360;var none=new CompositionSettings();
   async Task<byte[]> Raster(ReplayFrame f)=>await w.Gpu.CaptureExportFrameAsync(f,width,height,CancellationToken.None,false,null,none);
   async Task<byte[]> Matte(ReplayFrame f)=>(await w.Gpu.CapturePassesAsync(f,width,height,new RenderPassSettings().With(RenderLayer.Players,RenderPass.Matte,true),CancellationToken.None,false,null,none)).Layers[RenderLayer.Players].Matte!;
   // candidates: a player with the most living players within 9 m, the camera 6 m in front of the group looking back at it
   var candidates=new List<(long T,int Subject,int[] Group,CameraPose Pose)>();
   for(var t=300000L;t<Math.Min(match.DurationMs-1000,900000);t+=3000)
    foreach(var p in match.Players)
    {
     if(match.Sample(p.Index,t) is not {Alive:true} s)continue;var near=match.Players.Where(q=>q.Index!=p.Index&&match.Sample(q.Index,t) is {Alive:true} o&&Math.Pow(o.NativeRootCm.X-s.NativeRootCm.X,2)+Math.Pow(o.NativeRootCm.Y-s.NativeRootCm.Y,2)<900d*900&&Math.Abs(o.NativeRootCm.Z-s.NativeRootCm.Z)<250).Select(q=>q.Index).ToArray();
     if(near.Length<2)continue;var c=new Point3D(near.Append(p.Index).Average(i=>match.Sample(i,t)!.Value.NativeRootCm.X),near.Append(p.Index).Average(i=>match.Sample(i,t)!.Value.NativeRootCm.Y),s.NativeRootCm.Z);
     var angle=-s.ViewYawDeg*Math.PI/180;var forward=new Vector3D(Math.Cos(angle),Math.Sin(angle),0);var right=new Vector3D(-forward.Y,forward.X,0);var eye=c+forward*650+right*160+new Vector3D(0,0,110);var delta=c-eye;
     candidates.Add((t,p.Index,near,new CameraPose(eye.X,eye.Y,eye.Z,Math.Atan2(delta.X,delta.Y)*180/Math.PI,Math.Atan2(delta.Z,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y))*180/Math.PI,0,80)));
    }
   Check(candidates.Count>0,"the replay has a moment with a player among at least two others");
   (long T,int Subject,int[] Group,CameraPose Pose)? chosen=null;byte[] matteAll=[],matteOne=[];var tried=0;
   foreach(var c in candidates.OrderByDescending(c=>c.Group.Length).ThenBy(c=>c.T).Take(24))
   {
    tried++;w.SelectTab(0);w.SetFreePoseForChecks(c.Pose);w.SeekTo(c.T);await Settle();var f=w.Current! with{Camera=c.Pose};
    var all=await Matte(f);var one=await Matte(f with{Hidden=PlayerVisibility.For(PlayerVisibility.ShowOnly(c.Subject,match.Players.Count),match)});
    var subjectPixels=one.Count(v=>v==255);var others=all.Count(v=>v==255)-subjectPixels;if(subjectPixels>400&&others>800){chosen=c;matteAll=all;matteOne=one;break;}
   }
   stats["CandidatesTried"]=tried;Check(chosen is not null,"a camera shows the subject and other players");var (time,subject,group,pose)=chosen!.Value;
   stats["TimeMs"]=time;stats["Subject"]=match.Players[subject].Label;stats["Group"]=group.Select(i=>match.Players[i].Label).ToArray();stats["Pose"]=new[]{pose.X,pose.Y,pose.Z,pose.Yaw,pose.Pitch,pose.Roll,pose.Fov};
   w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(time);await Settle();var frameAll=w.Current! with{Camera=pose};Check(frameAll.Hidden is null,"a new project starts with everyone visible");
   var rasterAll=await Raster(frameAll);var bodiesAll=w.Gpu.LastPlayerBodiesDrawn;var guidsAll=w.Gpu.LastPlayerGuids.ToArray();
   // the strip's context menu: Show only this player
   var menu=w.PlayerRows.OpenMenuForChecks(subject)!;var items=menu.Items.OfType<MenuItem>().ToArray();Check((string)items[0].Header=="Show only this player","the subject card's menu starts with Show only this player");
   items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();
   Check(w.HiddenPlayersForChecks.SequenceEqual(Enumerable.Range(0,match.Players.Count).Where(i=>i!=subject)),"Show only hides every other player in the project");
   Check(w.PlayerRows.IsHidden(group[0])&&!w.PlayerRows.IsHidden(subject)&&w.Dirty,"hidden cards are dimmed; the project is marked changed");
   var frameOne=w.Current! with{Camera=pose};Check(frameOne.Hidden is not null&&frameOne.HidesPlayer(group[0])&&!frameOne.HidesPlayer(subject),"Studio frames carry the hidden players");
   var rasterOne=await Raster(frameOne);var bodiesOne=w.Gpu.LastPlayerBodiesDrawn;var guidsOne=w.Gpu.LastPlayerGuids.ToArray();
   stats["BodiesDrawnAll"]=bodiesAll;stats["BodiesDrawnOne"]=bodiesOne;
   Check(bodiesAll>=3&&bodiesOne==1&&guidsOne.SequenceEqual([match.Players[subject].CharacterGuid])&&guidsAll.Contains(match.Players[subject].CharacterGuid),"raster draws every living body before and only the shown player after",$"{bodiesAll} -> {bodiesOne}");
   var matteShown=await Matte(frameOne);Check(matteShown.SequenceEqual(matteOne),"the Players matte through the Studio state matches the renderer state");
   var hiddenPx=Enumerable.Range(0,width*height).Where(i=>matteAll[i]==255&&matteOne[i]==0).ToArray();var subjectPx=Enumerable.Range(0,width*height).Where(i=>matteOne[i]==255).ToArray();
   Check(Enumerable.Range(0,width*height).All(i=>matteOne[i]==0||matteAll[i]>0),"the shown player's matte lies within the all-player matte");
   var changedHidden=hiddenPx.Count(i=>Diff(rasterAll,rasterOne,i)>12);stats["HiddenPlayerPixels"]=hiddenPx.Length;stats["HiddenPlayerPixelsChanged"]=changedHidden;
   Check(hiddenPx.Length>800&&changedHidden>hiddenPx.Length*.85,"raster pixels where hidden players stood change",$"{changedHidden}/{hiddenPx.Length}");
   var interior=subjectPx.Where(i=>{int x=i%width,y=i/width;if(x<3||y<3||x>=width-3||y>=height-3)return false;for(var dy=-3;dy<=3;dy++)for(var dx=-3;dx<=3;dx++)if(matteAll[i+dy*width+dx]!=255||matteOne[i+dy*width+dx]!=255)return false;return true;}).ToArray();
   var subjectSame=interior.Count(i=>Diff(rasterAll,rasterOne,i)<=12);stats["SubjectInteriorPixels"]=interior.Length;stats["SubjectInteriorUnchanged"]=subjectSame;
   Check(interior.Length==0||subjectSame>interior.Length*.8,"the shown player's own pixels stay",$"{subjectSame}/{interior.Length}");
   Save(rasterAll,width,height,Path.Combine(root,"raster-all.png"));Save(rasterOne,width,height,Path.Combine(root,"raster-only-subject.png"));SaveMask(matteAll,width,height,Path.Combine(root,"matte-all.png"));SaveMask(matteOne,width,height,Path.Combine(root,"matte-only-subject.png"));
   // traced: the same frames at 16 samples
   var tracedAll=await w.Gpu.CapturePathTracedFrameAsync(frameAll,width,height,16,null,false,none);var traceBodiesAll=w.Gpu.TracePlayerBodiesDrawn;
   var tracedOne=await w.Gpu.CapturePathTracedFrameAsync(frameOne,width,height,16,null,false,none);var traceBodiesOne=w.Gpu.TracePlayerBodiesDrawn;
   Save(tracedAll,width,height,Path.Combine(root,"traced-all.png"));Save(tracedOne,width,height,Path.Combine(root,"traced-only-subject.png"));
   stats["TracedBodiesAll"]=traceBodiesAll;stats["TracedBodiesOne"]=traceBodiesOne;Check(traceBodiesAll>=3&&traceBodiesOne==1,"the tracer receives only the shown player's body",$"{traceBodiesAll} -> {traceBodiesOne}");
   var far=Enumerable.Range(0,width*height).Where(i=>matteAll[i]==0).ToArray();double MeanDiff(IEnumerable<int> px,byte[] a,byte[] b){var n=0;double s=0;foreach(var i in px){s+=Diff(a,b,i);n++;}return s/Math.Max(1,n);}
   var tracedHidden=MeanDiff(hiddenPx,tracedAll,tracedOne);var tracedFar=MeanDiff(far,tracedAll,tracedOne);stats["TracedMeanDiffHiddenPixels"]=tracedHidden;stats["TracedMeanDiffBackground"]=tracedFar;
   var tracedChanged=hiddenPx.Count(i=>Diff(tracedAll,tracedOne,i)>20);stats["TracedHiddenPixelsChanged"]=tracedChanged;
   Check(tracedHidden>40&&tracedHidden>6*tracedFar&&tracedChanged>hiddenPx.Length*.7,"traced pixels where hidden players stood change, the rest barely",$"{tracedHidden:0.0} vs {tracedFar:0.0}, {tracedChanged}/{hiddenPx.Length}");
   // undo / redo through the editor history
   w.UndoAny();await Settle();var frameUndone=w.Current! with{Camera=pose};Check(w.HiddenPlayersForChecks.Count==0&&frameUndone.Hidden is null,"Undo shows everyone again");
   Check((await Raster(frameUndone)).SequenceEqual(rasterAll),"after undo the frame is byte-identical to the all-visible frame");
   w.RedoAny();await Settle();Check(w.HiddenPlayersForChecks.Count==match.Players.Count-1&&(await Raster(w.Current! with{Camera=pose})).SequenceEqual(rasterOne),"Redo hides them again with the same pixels");
   // independent toggles: Show this player on one hidden card, then Hide on the subject
   var other=group[0];menu=w.PlayerRows.OpenMenuForChecks(other)!;items=menu.Items.OfType<MenuItem>().ToArray();Check((string)items[1].Header=="Show this player","a hidden card offers Show this player");items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
   menu=w.PlayerRows.OpenMenuForChecks(subject)!;items=menu.Items.OfType<MenuItem>().ToArray();Check((string)items[1].Header=="Hide this player","a visible card offers Hide this player");items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();
   var expected=Enumerable.Range(0,match.Players.Count).Where(i=>i!=other).ToArray();Check(w.HiddenPlayersForChecks.SequenceEqual(expected),"players hide and show independently");
   await Raster(w.Current! with{Camera=pose});stats["BodiesDrawnOther"]=w.Gpu.LastPlayerBodiesDrawn;Check(w.Gpu.LastPlayerGuids.SequenceEqual([match.Players[other].CharacterGuid]),"only the re-shown player is drawn");
   // save and reopen
   Check(w.SaveProject(),"the project saves");var path=w.Session!.PathName;var saved=CineProjectStore.Parse(File.ReadAllBytes(path));Check(saved.HiddenPlayers is { } list&&list.SequenceEqual(expected),"the .mvmcine file holds the hidden players");
   menu=w.PlayerRows.OpenMenuForChecks(subject)!;menu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Check(w.HiddenPlayersForChecks.Count==0,"Show all players clears the list");
   w.SwitchTo(store.Open(path));await Settle();Check(w.HiddenPlayersForChecks.SequenceEqual(expected)&&w.PlayerRows.IsHidden(subject)&&!w.PlayerRows.IsHidden(other),"reopening the project restores visibility and dimming");
   // owned effects through the export path: a shooter's shots, a smoke's native effect, a victim's corpse and dropped weapon
   menu=w.PlayerRows.OpenMenuForChecks(subject)!;menu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();Check(w.HiddenPlayersForChecks.Count==0,"everyone visible before the effect checks");
   var r=w.Gpu.Renderer!;HiddenPlayers? Only(int p)=>PlayerVisibility.For([p],match);
   async Task<ReplayFrame> At(long t,CameraPose camera){w.SelectTab(0);w.SetFreePoseForChecks(camera);w.SeekTo(t);await Settle();return w.Current! with{Camera=camera};}
   var shot=ShotEvents.LoadBundled().All.First(s=>s.TimeMs>time&&s.Impacts.Count>0&&match.Sample(s.Shooter,s.TimeMs) is {Alive:true});
   var shotFrame=await At(shot.TimeMs+10,ReynaKitVerification.LookAt(shot.OriginCm+new Vector3D(0,0,250)-shot.Direction*350,shot.OriginCm+shot.Direction*300,80));
   var shotAll=await Raster(shotFrame);var idsAll=r.LastShotEffectIds.ToArray();var tracersAll=r.LastShotTracersDrawn;var shotHidden=await Raster(shotFrame with{Hidden=Only(shot.Shooter)});var idsHidden=r.LastShotEffectIds.ToArray();var tracersHidden=r.LastShotTracersDrawn;
   var shooterIds=ShotEvents.LoadBundled().ForPlayer(shot.Shooter).Select(s=>s.EffectId).ToHashSet();
   stats["ShotShooter"]=match.Players[shot.Shooter].Label;stats["ShotTimeMs"]=shot.TimeMs;stats["ShotEffectIdsAll"]=idsAll.Length;stats["ShotEffectIdsHidden"]=idsHidden.Length;stats["TracersAll"]=tracersAll;stats["TracersHidden"]=tracersHidden;stats["ShotPixelsChanged"]=Enumerable.Range(0,width*height).Count(i=>Diff(shotAll,shotHidden,i)>12);
   Check(idsAll.Contains(shot.EffectId)&&!idsHidden.Any(shooterIds.Contains)&&idsHidden.SequenceEqual(idsAll.Where(id=>!shooterIds.Contains(id))),"a hidden shooter's muzzle, tracer and impacts leave; other shooters' stay");
   Save(shotAll,width,height,Path.Combine(root,"shot-all.png"));Save(shotHidden,width,height,Path.Combine(root,"shot-shooter-hidden.png"));
   var abilities=AbilityData.LoadBundled();var smoke=abilities.PresentationWorldObjects.First(o=>o.ClassPath.Contains("Smonk_NewSmoke",StringComparison.Ordinal)&&NativeVfxScene.OwnerOf(o)>=0&&o.EndMsExclusive-o.StartMs>4000);var smokeOwner=NativeVfxScene.OwnerOf(smoke);
   var smokeFrame=await At(smoke.StartMs+2500,ReynaKitVerification.LookAt(smoke.LocationCm+new Vector3D(-900,0,300),smoke.LocationCm,80));
   var smokeAll=await Raster(smokeFrame);var smokeSourcesAll=r.LastNativeVfxSources.Count(s=>s.Contains("Smonk_NewSmoke",StringComparison.Ordinal));var smokeHidden=await Raster(smokeFrame with{Hidden=Only(smokeOwner)});var smokeSourcesHidden=r.LastNativeVfxSources.Count(s=>s.Contains("Smonk_NewSmoke",StringComparison.Ordinal));
   var smokeChanged=Enumerable.Range(0,width*height).Count(i=>Diff(smokeAll,smokeHidden,i)>12);stats["SmokeOwner"]=match.Players[smokeOwner].Label;stats["SmokeTimeMs"]=smokeFrame.TimeMs;stats["SmokeSourcesAll"]=smokeSourcesAll;stats["SmokeSourcesHidden"]=smokeSourcesHidden;stats["SmokePixelsChanged"]=smokeChanged;
   Save(smokeAll,width,height,Path.Combine(root,"smoke-all.png"));Save(smokeHidden,width,height,Path.Combine(root,"smoke-owner-hidden.png"));
   Check(smokeSourcesAll>0&&smokeSourcesHidden==0&&smokeChanged>500,"a hidden player's smoke leaves the frame",$"{smokeSourcesAll} -> {smokeSourcesHidden}, {smokeChanged} px");
   var dropTried=0;var dropFound=false;
   foreach(var k in match.Kills.Where(k=>k.TimeMs>time).Take(20))
   {
    dropTried++;var root0=match.Sample(k.Victim,k.TimeMs-30)?.NativeRootCm;if(root0 is not { } at)continue;var f=await At(k.TimeMs+2500,ReynaKitVerification.LookAt(at+new Vector3D(-500,0,250),at,80));
    await Raster(f);var dropsAll=r.LastDroppedWeaponsDrawn;var corpseAll=r.LastPlayerGuids.Contains(match.Players[k.Victim].CharacterGuid);
    await Raster(f with{Hidden=Only(k.Victim)});var dropsHidden=r.LastDroppedWeaponsDrawn;var corpseHidden=r.LastPlayerGuids.Contains(match.Players[k.Victim].CharacterGuid);
    if(!(corpseAll&&dropsAll>dropsHidden))continue;stats["DropVictim"]=match.Players[k.Victim].Label;stats["DropTimeMs"]=f.TimeMs;stats["DroppedWeaponsAll"]=dropsAll;stats["DroppedWeaponsHidden"]=dropsHidden;
    Check(!corpseHidden,"a hidden victim's corpse leaves the frame");dropFound=true;break;
   }
   stats["DropKillsTried"]=dropTried;Check(dropFound,"a hidden victim's dropped weapon leaves the frame");
   // the hidden player's own POV keeps their first-person view: hiding only them changes nothing in their Player camera
   var pov=match.Players.Select(p=>p.Index).FirstOrDefault(i=>match.Sample(i,time) is {Alive:true},-1);Check(pov>=0,"a living player for the POV check");
   menu=w.PlayerRows.OpenMenuForChecks(subject)!;menu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();
   w.SelectPlayer(pov);w.SelectTab(1);w.SeekTo(time);await Settle();var povVisible=w.Current!;var povAll=await w.Gpu.CaptureExportFrameAsync(povVisible,width,height,CancellationToken.None,true,null,none);var viewmodelAll=w.Gpu.ViewmodelContent is not null;
   menu=w.PlayerRows.OpenMenuForChecks(pov)!;menu.Items.OfType<MenuItem>().ElementAt(1).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();var povHidden=w.Current!;
   Check(povHidden.Hidden is not null&&!povHidden.HidesPlayer(pov)&&povHidden.Pov!=PovKind.None,"a POV frame of a hidden player keeps that player");
   var povOwn=await w.Gpu.CaptureExportFrameAsync(povHidden,width,height,CancellationToken.None,true,null,none);
   Save(povAll,width,height,Path.Combine(root,"pov-visible.png"));Save(povOwn,width,height,Path.Combine(root,"pov-own-player-hidden.png"));
   Check(povOwn.SequenceEqual(povAll)&&viewmodelAll==(w.Gpu.ViewmodelContent is not null),"the hidden player's own first-person view and viewmodel are unchanged");
   stats["PovPlayer"]=match.Players[pov].Label;stats["PovViewmodel"]=viewmodelAll;ok=true;
  }
  finally{File.WriteAllText(Path.Combine(root,"player-visibility-render.json"),JsonSerializer.Serialize(new{Passed=ok,Checks=passed,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));w.Close();}
 }
}
