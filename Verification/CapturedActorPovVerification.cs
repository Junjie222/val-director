using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

static class CapturedActorPovVerification
{
 internal static void Run(string projectPath,string output)
 {
  var project=CineProjectStore.Read(projectPath);
  if(project.Shots.Any(s=>s.Keys.Count>0))throw new InvalidDataException("Expected clean 0-keyframe campaths.");
  if(project.SceneKeys is {Count:>0})throw new InvalidDataException("Expected no cluttered SceneKeys.");
  var actor=project.SceneObjects!.Single(o=>o.Id==project.SelectedActorId);
  var track=actor.Actor?.Track??throw new InvalidDataException("Missing captured ActorTrack.");
  var bots=project.SceneObjects!.Where(o=>o.Kind=="actor"&&o.Actor?.IsBot==true).ToArray();
  var keys=new SceneKeyAnimation(project.SceneKeys??[]);
  if(actor.Actor.Airborne is { } contacts)
  {
   double GaitAt(double t)
   {
    var camera=SceneActors.CameraFor(actor,project.Shots,t,project.PlayerCameraFov);
    var world=new ReplayFrame((long)Math.Round(t),camera,-1,-1,false,false,"landing") {ExactTimeMs=t};
    return SceneActors.View(world,actor,keys,camera).ActorView!.MoveWeight;
   }
   foreach(var contact in contacts)
   {
    var t=contact.EndMs;
    if(GaitAt(t-1)!=0||GaitAt(t)!=0||GaitAt(t+.5)>.001||GaitAt(t+4)>.01)
     throw new InvalidDataException($"POV gait snaps at the landing at {t} ms.");
   }
  }
  PresentationBindings.Configure();
  var povRig=PovRigAnimation.LoadBundled();

  // Verify 1P states at key moments: airborne, equip, fire, reload, inspect, melee attack.
  var probes=new List<(string Label,long TimeMs)>();
  if(actor.Actor.Airborne is {Count:>0} air)
  {
   probes.Add(("pre-jump",Math.Max(track.StartMs,air[0].StartMs-16)));
   probes.Add(("air-apex",air[0].ApexMs));
   probes.Add(("post-land",air[0].EndMs+16));
  }
  foreach(var ev in actor.Actor.PovEvents??[])
  {
   if(ev.Kind is ActorSettings.Equip or ActorSettings.Reload or ActorSettings.Inspect or ActorSettings.Attack or ActorSettings.AttackAlt)
    probes.Add((ev.Kind,ev.TimeMs+80));
  }
  if(actor.Actor.Shots is {Count:>0} shots)probes.Add(("fire",shots[0]+30));
  if(probes.Count==0)probes.Add(("start",track.StartMs+50));

  var samples=new List<object>();
  var sw=Stopwatch.StartNew();
  foreach(var (label,t) in probes)
  {
   var camera=SceneActors.CameraFor(actor,project.Shots,t,project.PlayerCameraFov);
   var frame=SceneActors.View(new ReplayFrame(t,camera,-1,-1,false,false,"fixture"),actor,keys,camera);
   var view=frame.ActorView!;
   var pose=povRig.Sample(frame)??throw new InvalidDataException($"Missing actor viewmodel for {label} at {t}.");
   var info=pose.Info;
   if(info.Agent!=actor.Actor.Agent||info.Weapon!=actor.Actor.EquippedAt(t).Weapon||info.ArmParts<1||info.GunParts<1||
      pose.Model.Children.OfType<GeometryModel3D>().Sum(g=>((MeshGeometry3D)g.Geometry).Positions.Count)<100)
    throw new InvalidDataException($"Captured identity or rig geometry failed for {label} at {t}");
   if(label=="air-apex"&&(view.Speed!=0||info.State=="move"))
    throw new InvalidDataException($"Expected stationary airborne gait at apex {t}, got speed={view.Speed}, state={info.State}");
   if(label==ActorSettings.Equip&&info.State!="equip")
    throw new InvalidDataException($"Expected equip state at {t}, got {info.State}");
   if(label==ActorSettings.Reload&&info.State!="reload")
    throw new InvalidDataException($"Expected reload state at {t}, got {info.State}");
   if(label=="fire"&&info.State!="fire")
    throw new InvalidDataException($"Expected fire state at {t}, got {info.State}");
   if(label==ActorSettings.Inspect&&info.State!="inspect")
    throw new InvalidDataException($"Expected inspect state at {t}, got {info.State}");
   if(label is ActorSettings.Attack or ActorSettings.AttackAlt&&info.State is not ("attack1" or "attack2" or "attack3" or "attack_alt" or "fire"))
    throw new InvalidDataException($"Expected melee attack state at {t}, got {info.State}");
   var eqSkin=actor.Actor.EquippedAt(t).Skin;
   if(eqSkin is not null&&povRig.HasCosmetic(eqSkin)&&info.CosmeticKey!=eqSkin)
    throw new InvalidDataException($"Expected cosmetic skin {eqSkin} at {t}, got {info.CosmeticKey ?? "<default>"}");
   samples.Add(new{label,t,view.Id,info.Agent,info.Weapon,info.CosmeticKey,info.State,info.ArmClip,info.GunClip,info.ArmParts,info.GunParts,view.Speed});
  }
  sw.Stop();
  var avgSampleMs=sw.Elapsed.TotalMilliseconds/Math.Max(1,probes.Count);

  // Verify exported bots and hidden demo players.
  var botChecks=new List<object>();
  var hiddenSkipCount=-1;
  if(RecordedPlayers.Available)
  {
   var rp=RecordedPlayers.LoadBundled();
   var match=MatchData.LoadBundled();
   var hidden=PlayerVisibility.For(project.HiddenPlayers,match);
   var demoShown=rp.Sample(track.StartMs,-1,null,hidden?.Indexes);
   hiddenSkipCount=demoShown.Count;
   if(project.HiddenPlayers is {Count:>=10}&&demoShown.Count!=0)
    throw new InvalidDataException($"Expected 0 demo players when HiddenPlayers hides all 10, got {demoShown.Count}.");
   for(var i=0;i<bots.Length;i++)
   {
    var bot=bots[i];
    var death=SceneActors.DeathAt(bot.Actor!.Actions,CineProjectStore.MaxTimeMs);
    var aliveT=death is not null?Math.Max(track.StartMs,death.TimeMs-100):track.StartMs;
    var (shownAlive,motionAlive,_)=SceneActors.Evaluate(keys,bot,aliveT);
    var poseAlive=rp.Actor(i+1,shownAlive,aliveT,motionAlive)??throw new InvalidDataException($"Bot {bot.Name} failed to pose at {aliveT}.");
    bool? deadAfter=null;
    if(death is not null)
    {
     var deadT=death.TimeMs+300;
     var (shownDead,motionDead,_)=SceneActors.Evaluate(keys,bot,deadT);
     var poseDead=rp.Actor(i+1,shownDead,deadT,motionDead)??throw new InvalidDataException($"Dead bot {bot.Name} failed to pose at {deadT}.");
     deadAfter=poseDead.Instance.IsDead;
     if(!poseDead.Instance.IsDead)throw new InvalidDataException($"Bot {bot.Name} did not enter dead state after {death.TimeMs}.");
    }
    botChecks.Add(new{bot.Name,bot.Actor.Agent,aliveParts=poseAlive.Instance.Parts.Count,deadAfter});
   }
  }

  // Render one visual frame check and Studio selection check.
  var firstT=probes[0].TimeMs;
  var firstCam=SceneActors.CameraFor(actor,project.Shots,firstT,project.PlayerCameraFov);
  var firstFrame=SceneActors.View(new ReplayFrame(firstT,firstCam,-1,-1,false,false,"fixture"),actor,keys,firstCam);
  var firstPose=povRig.Sample(firstFrame)??throw new InvalidDataException("Missing actor viewmodel for render check.");
  var visiblePixels=RenderRig(firstPose.Model,Path.ChangeExtension(output,"pov.png"));
  if(visiblePixels<200)throw new InvalidDataException("The bound viewmodel was outside its camera.");
  VerifySelection(project,actor.Id,firstT,Path.GetDirectoryName(Path.GetFullPath(output))!);

  File.WriteAllText(output,JsonSerializer.Serialize(new{
   shotKeyCount=project.Shots.Sum(s=>s.Keys.Count),
   sceneKeyCount=project.SceneKeys?.Count??0,
   hiddenPlayers=project.HiddenPlayers?.Count??0,
   demoPlayersRendered=hiddenSkipCount,
   botCount=bots.Length,
   avgSampleMs,
   visiblePixels,
   samples,
   botChecks
  },new JsonSerializerOptions{WriteIndented=true}));
 }
 static void VerifySelection(CineProject project,string actorId,long time,string outputDir)
 {
  Environment.SetEnvironmentVariable("MVM_OFFSCREEN","1");
  var pack=ReplayPacks.Active;var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Missing prepared map.");
  var transient=project.Copy();transient.Demo.Sha256=pack.ReplaySha256;
  foreach(var shot in transient.Shots)shot.DemoId=pack.ReplaySha256;
  var match=MatchData.LoadBundled();var clip=ReplayClip.MatchOnly(map,"captured actor check");
  var window=new StudioWindow(clip,match,new GltfScene{MatchWorld=true},new CineProjectStore(outputDir,Path.Combine(outputDir,"recent-check.json")),null,transient);
  window.SeekTo(time);
  if(window.Tab!=1||window.Current?.ActorView?.Id!=actorId||window.Gpu.ViewmodelContent is null)
   throw new InvalidDataException("The installed Studio did not open in the runner POV.");
  var equipped=transient.SceneObjects!.Single(o=>o.Id==actorId).Actor!.EquippedAt(time);
  var alternate=CinematicSkinCatalog.All.FirstOrDefault(s=>s.Weapon==equipped.Weapon&&s.Key!=equipped.Skin);
  if(alternate is not null)
  {
   window.ChooseSkin(equipped.Weapon,alternate.Key);
   if(window.Current?.AuthoredCosmeticKey!=alternate.Key)throw new InvalidDataException("Skin picker missed the selected actor.");
   window.ChooseSkin(equipped.Weapon,null);
   if(window.Current?.AuthoredCosmeticKey!=equipped.Skin)throw new InvalidDataException("Restoring the recorded skin missed the selected actor.");
  }
  var actorChip=window.PlayerRows.Selected;
  window.PlayerRows.Cycle(1);
  if(window.PlayerRows.Selected!=actorChip&&window.Current?.ActorView?.Id==actorId)
   throw new InvalidDataException("Changing the selected player left the previous actor in view.");
  window.PlayerRows.Cycle(-1);
  if(window.PlayerRows.Selected!=actorChip||window.Current?.ActorView?.Id!=actorId||window.Gpu.ViewmodelContent is null)
   throw new InvalidDataException("Reselecting the runner did not restore its viewmodel.");
  window.Close();
 }
 static int RenderRig(Model3DGroup rig,string path)
 {
  const int w=640,h=360;
  var view=new Viewport3D{Width=w,Height=h,Camera=new PerspectiveCamera(new(0,0,0),new(1,0,0),new(0,0,1),70){NearPlaneDistance=.01}};
  view.Children.Add(new ModelVisual3D{Content=new AmbientLight(Colors.White)});
  view.Children.Add(new ModelVisual3D{Content=rig});
  view.Measure(new Size(w,h));view.Arrange(new Rect(0,0,w,h));view.UpdateLayout();
  var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
  var pixels=new byte[w*h*4];bitmap.CopyPixels(pixels,w*4,0);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using(var file=File.Create(path))encoder.Save(file);
  return Enumerable.Range(0,w*h).Count(i=>pixels[i*4+3]>32);
 }
}
