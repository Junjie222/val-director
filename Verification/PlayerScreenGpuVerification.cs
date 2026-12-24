using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-player-screen <new-dir> [replay.vrf]: flash and nearsight on a player's own view, off-screen with the real GPU renderer.
//  Made-up blinds on a recorded first-person view: over the whole picture, never see-through, the same in the viewport and in a rendered
//  frame, gone with the switch, never in the free camera; path traced too when the map can be traced. With a prepared replay, also its
//  longest recorded flash and nearsight.
static class PlayerScreenGpuVerification
{
 static void Png(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static int Count(byte[] a,byte[] b,Func<int,int,bool> test,bool alpha=false){var n=0;for(var i=0;i<a.Length;i+=4)if(alpha?test(a[i+3],b[i+3]):test(a[i],b[i])||test(a[i+1],b[i+1])||test(a[i+2],b[i+2]))n++;return n;}
 static int Changed(byte[] a,byte[] b)=>Count(a,b,(x,y)=>Math.Abs(x-y)>6);
 static int Darker(byte[] a,byte[] b)=>Count(a,b,(x,y)=>x+2<y);
 static int SeeThrough(byte[] a,byte[] b)=>Count(a,b,(x,y)=>x<y,true);
 static double Mean(byte[] px){var sum=0L;for(var i=0;i<px.Length;i++)if(i%4!=3)sum+=px[i];return sum/(px.Length*.75);}
 public static async Task RunAsync(string root,string? replayPath=null)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var passed=false;string? failure=null;StudioWindow? w=null;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  try
  {
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
   EffectSwitches.Current=EffectSwitches.Default;var replay=replayPath??ReplayViewerLauncher.BundledReplay;w=await StudioLauncher.CreateAsync(replay,store,StudioStartup.CreateProject(store,store.ProjectsFolder,"Player screen check",replay));
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);w.RequireGpu();w.SetViewportMode(ViewportDisplayMode.Lit);
   var pack=ReplayPacks.Active;var players=MatchData.LoadBundled().Players.Count;var look=RenderSettings.CaptureComposition();const int W=1280,H=720;var gpu=w.Gpu;var panel=w.EffectsPanel;var win=w;
   async Task<(byte[] Px,int W,int H)> View(){win.Refresh();await PlayerVisibilityVerification.Settle(win);var c=await gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height);}
   Task<byte[]> Rendered()=>gpu.CaptureExportFrameAsync(win.Current!,W,H,CancellationToken.None,true,null,look);
   void Look(int player,long t){win.SelectPlayer(player);win.SelectTab(1);win.SeekTo(t);}
   // the first shot whose shooter is seen in first person, gun in hand
   var shooter=-1;var t=0L;foreach(var shot in ShotEvents.LoadBundled().All.Take(200)){Look(shot.Shooter,shot.TimeMs+20);await View();if(win.Current is {FirstPersonWeapon:true} f&&PlayerBlinds.Applies(f)){shooter=shot.Shooter;t=shot.TimeMs+20;break;}}
   Require(shooter>=0,"A recorded shot is seen through its shooter's eyes");
   void Blind(string kind,long left)=>PlayerBlinds.CheckRows=PlayerBlinds.Read(JsonSerializer.SerializeToUtf8Bytes(new{schema=PlayerBlinds.Schema,source_replay_sha256=pack.ReplaySha256,blinds=new[]{new{player=shooter,start_ms=Math.Max(0,t-1000),end_ms=t+left,kind,actor_class="/Game/Test/Blind"}}}),pack.ReplaySha256,pack.DurationMs,players);
   void Clear()=>PlayerBlinds.CheckRows=PlayerBlinds.Read(JsonSerializer.SerializeToUtf8Bytes(new{schema=PlayerBlinds.Schema,source_replay_sha256=pack.ReplaySha256,blinds=Array.Empty<int>()}),pack.ReplaySha256,pack.DurationMs,players);
   Clear();Look(shooter,t);var plain=await View();var plainFrame=await Rendered();
   Blind("flash",150);var flash=await View();var flashFrame=await Rendered();Png(plainFrame,W,H,Path.Combine(root,"plain.png"));Png(flashFrame,W,H,Path.Combine(root,"flash.png"));
   stats["Flash"]=new{Player=shooter,TimeMs=t,Changed=Changed(flash.Px,plain.Px),Pixels=flash.W*flash.H,Mean=Mean(flashFrame),PlainMean=Mean(plainFrame)};
   Require(Changed(flash.Px,plain.Px)>flash.W*flash.H/2&&Darker(flash.Px,plain.Px)==0&&Changed(flashFrame,plainFrame)>W*H/2&&Darker(flashFrame,plainFrame)<=W*H/1000,"A flash brightens the player's whole view, in the viewport and in a rendered frame");
   Require(SeeThrough(flash.Px,plain.Px)==0&&SeeThrough(flashFrame,plainFrame)==0,"A half faded flash leaves the picture as solid as it was");
   Blind("nearsight",2000);var near=await View();var nearDrawn=gpu.LastNearsightDrawn;var nearFrame=await Rendered();Png(nearFrame,W,H,Path.Combine(root,"nearsight.png"));
   stats["Nearsight"]=new{Changed=Changed(nearFrame,plainFrame),Pixels=W*H,Mean=Mean(nearFrame),PlainMean=Mean(plainFrame)};
   Require(nearDrawn&&Changed(near.Px,plain.Px)>near.W*near.H/20&&Changed(nearFrame,plainFrame)>W*H/20&&Mean(nearFrame)<Mean(plainFrame)&&SeeThrough(near.Px,plain.Px)==0&&SeeThrough(nearFrame,plainFrame)==0,"A nearsight darkens what is far away in the player's view, in the viewport and in a rendered frame");
   panel.SetForChecks(EffectSwitches.BlindsIndex,false,1);var off=await View();Require(off.Px.AsSpan().SequenceEqual(plain.Px),"The switch takes flash and nearsight off the player's view");panel.SetForChecks(EffectSwitches.BlindsIndex,true,1);
   win.SelectTab(0);var free=await View();Clear();var freePlain=await View();Require(free.Px.AsSpan().SequenceEqual(freePlain.Px),"The free camera is never blinded");
   {
    // the same two through the path tracer, which darkens by the distance its camera rays travelled
    const int TW=480,TH=270;async Task<byte[]> Traced(string name){win.Refresh();var px=await gpu.CapturePathTracedFrameAsync(win.Current!,TW,TH,32);Png(px,TW,TH,Path.Combine(root,name));return px;}
    Look(shooter,t);await View();byte[]? tracedPlain=null;
    try{tracedPlain=await Traced("traced-plain.png");}catch(InvalidOperationException e)when(e.Message.StartsWith("Path tracing needs the map",StringComparison.Ordinal)){stats["Traced"]="not run: "+e.Message;}
    if(tracedPlain is not null)
    {
     Blind("flash",150);var a=await Traced("traced-flash.png");Blind("nearsight",2000);var b=await Traced("traced-nearsight.png");
     stats["Traced"]=new{Pixels=TW*TH,Flash=Changed(a,tracedPlain),Nearsight=Changed(b,tracedPlain),Mean=Mean(tracedPlain),FlashMean=Mean(a),NearsightMean=Mean(b)};
     Require(Changed(a,tracedPlain)>TW*TH/2&&Mean(a)>Mean(tracedPlain)&&Changed(b,tracedPlain)>TW*TH/20&&Mean(b)<Mean(tracedPlain),"Path traced frames of the player's view carry the flash and the nearsight");
    }
   }
   PlayerBlinds.CheckRows=null;
   foreach(var kind in new[]{BlindKind.Flash,BlindKind.Nearsight})
   {
    // the longest recorded one whose player is seen in first person at that moment
    var tried=0;foreach(var b in PlayerBlinds.LoadBundled().Rows.Where(r=>r.Kind==kind).OrderByDescending(r=>r.EndMs-r.StartMs).Take(12))
    {
     var at=kind==BlindKind.Flash?b.StartMs+20:(b.StartMs+b.EndMs)/2;Look(b.Player,at);var on=await View();tried++;if(win.Current is not { } seen||!PlayerBlinds.Applies(seen)||PlayerBlinds.View(seen) is not ({HasFlash:true} or {HasNear:true}))continue;
     var picture=await Rendered();panel.SetForChecks(EffectSwitches.BlindsIndex,false,1);var without=await View();panel.SetForChecks(EffectSwitches.BlindsIndex,true,1);var name=kind==BlindKind.Flash?"recorded-flash":"recorded-nearsight";Png(picture,W,H,Path.Combine(root,name+".png"));
     stats[name]=new{b.Player,b.StartMs,b.EndMs,AtMs=at,Changed=Changed(on.Px,without.Px),Pixels=on.W*on.H};Require(Changed(on.Px,without.Px)>on.W*on.H/20,"The match's longest recorded "+kind.ToString().ToLowerInvariant()+" is on its player's view");tried=-1;break;
    }
    if(tried>=0)stats[kind.ToString()+"Recorded"]=tried==0?"none in this match":"no first-person view at any of the "+tried+" longest";
   }
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   PlayerBlinds.CheckRows=null;EffectSwitches.Current=EffectSwitches.Default;
   File.WriteAllText(Path.Combine(root,"player-screen.json"),JsonSerializer.Serialize(new{Passed=passed,Failure=failure,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
   if(w is not null){w.StopPlayback();w.AbortOpen();}
  }
 }
}
