using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// --audit-match <replay.vrf> <new-dir> [--pictures] [--raw <decode folder>] [--cpu] [--no-map]
// Walks a whole prepared match before anybody watches it and lists what is wrong, missing or a stand-in, with time and player (index and
// agent only, never a name or an id). It asks the app's own lookups, the ones that draw the match, and compares them with the replay:
// recorded hits on named bones, shots, kills, gun changes, reloads and places. Nothing is changed and nothing is drawn differently.
// Without --pictures or with --cpu no window is opened. --no-map leaves the map model out (little memory); the floor rules then say "not
// checked". Exit code 0: the check finished, whatever it found; 1: it could not run (health-error.txt); 2: nothing was started.
static class MatchHealthAudit
{
 internal sealed record Options(string Replay,string Output,bool Pictures,string? Raw,bool Cpu,bool NoMap);
 internal static Options? Parse(string[] args)
 {
  if(args.Length<3||args[0]!="--audit-match")return null;string? raw=null;bool pictures=false,cpu=false,noMap=false;
  for(var i=3;i<args.Length;i++)switch(args[i])
  {case "--pictures":pictures=true;break;case "--cpu":cpu=true;break;case "--no-map":noMap=true;break;case "--raw" when i+1<args.Length:raw=Path.GetFullPath(args[++i]);break;default:return null;}
  return new(args[1],Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2])),pictures&&!cpu&&!noMap,raw,cpu,noMap);
 }
 internal static async Task<int> RunAsync(string[] args)
 {
  if(Parse(args) is not { } o||Directory.Exists(o.Output)||File.Exists(o.Output))return 2;
  DirectoryInfo? empty=null;
  try
  {
   if(!File.Exists(o.Replay))throw new FileNotFoundException("The replay file is not there.");
   var sha=ProjectSession.Hash(o.Replay);var pack=ReplayPacks.ForSha(sha);
   // A match the app prepared by itself can only be used after this run has checked its copy, as on the start screen. The service watches an
   // empty folder, so it takes up nothing new, and what else it finds to do waits until this check is over.
   if(pack is null&&PreparedByApp(sha))
   {
    empty=Directory.CreateTempSubdirectory("mvm-audit-match-");AutomaticReplayImport.Start(Application.Current,empty.FullName);
    if(await AutomaticReplayImport.ResolveSavedReplayAsync(sha,null,null,CancellationToken.None) is not null)pack=ReplayPacks.ForSha(sha);
   }
   if(pack is null)throw new InvalidDataException(empty is null?"This replay is not prepared on this PC yet. Prepare it first, then check it.":"The prepared copy of this replay could not be used. Open the match once in the app, then check it.");
   using var rest=empty is null?null:AutomaticReplayImport.PauseForRender();
   ReplayPacks.Activate(pack);var map=ReplayPacks.MapFor(pack);var need=o.NoMap||map is null||map.Flat?2.4:4.5;
   if(MemoryWatchdogFree() is { } free&&free<need){Directory.CreateDirectory(o.Output);File.WriteAllText(Path.Combine(o.Output,"health-error.txt"),string.Create(CultureInfo.InvariantCulture,$"Not started: {free:0.0} GB of memory is free, this match needs {need:0.0} GB."));return 2;}
   Directory.CreateDirectory(o.Output);var run=new Audit(o,pack,map);await run.RunAsync();return 0;
  }
  catch(Exception e){Directory.CreateDirectory(o.Output);File.WriteAllText(Path.Combine(o.Output,"health-error.txt"),HealthWalk.Plain(e.Message)+Environment.NewLine+Environment.NewLine+e);return 1;}
  finally{if(empty is not null){AutomaticReplayImport.Stop();try{empty.Delete();}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}}}
 }
 internal static bool PreparedByApp(string sha,IEnumerable<string>? roots=null)=>(roots??PreparationStorage.RecoveryRoots(AppContext.BaseDirectory)).Any(root=>File.Exists(Path.Combine(root,"packs",sha,"replay-manifest.json")));
 // What this program already holds (the lists of the installed packs) is part of what the check needs.
 static double? MemoryWatchdogFree(){if(HostMemory.Read() is not { } m)return null;using var me=System.Diagnostics.Process.GetCurrentProcess();return(m.Available+(ulong)me.WorkingSet64)/1073741824d;}

 // What a missing data layer means for the picture, in plain words.
 static readonly (string Name,Func<ReplayPack,PackLayer?> Get,string Lost)[] layers=
 [
  ("abilities",p=>p.Abilities,"ability objects are not shown"),("cosmetics",p=>p.Cosmetics,"guns are shown without their recorded skins"),("weapon_state",p=>p.WeaponState,"reloads, draw movements and aiming are not shown"),
  ("inspections",p=>p.Inspections,"looking at the gun is not shown"),("movement_state",p=>p.MovementState,"jumps and falls are only guessed from the height"),("muzzle",p=>p.Muzzle,"muzzle flashes are the general ones"),
  ("deaths",p=>p.Deaths,"the recorded way of falling is replaced by a general one"),("dropped_weapons",p=>p.DroppedWeapons,"guns on the ground are not shown"),("native_audio",p=>p.NativeAudio,"the match has no game sounds"),
  ("recorded_effects",p=>p.RecordedEffects,"effects on players are not shown"),("ability_presentation",p=>p.AbilityPresentation,"audited ability details are not shown"),("ability_motion",p=>p.AbilityMotion,"recorded movement of drones and birds is not shown")
 ];
 static readonly (string Name,string Plain)[] mapLayers=
 [("sun","sun and sky light"),("lightmaps","baked light"),("volume","light on players"),("mra","roughness and metal"),("normals","fine surface relief"),("alpha","see-through surfaces"),("textures","sharp pictures"),("colour","surface colours"),("fog","fog"),("ibl","sky reflections"),("lamps","lamps"),("emissive","glowing surfaces")];

 sealed class Audit(Options o,ReplayPack pack,MapPack? map)
 {
  readonly HealthLog log=new();readonly List<string> cut=[];readonly List<object> stages=[];readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();double peak;
  MatchData match=null!;ReplayClip clip=null!;RecordedPlayers? bodies;PovRigAnimation? pov;RecordedWeaponState? weapons;AbilityData? abilities;ShotEvents shots=null!;FloorMap? floor;GltfScene? scene;HealthParity[] parity=[];
  readonly List<double> hitDistances=[];MatchHealthSweep.Result? pictures;FloorWatch floors=null!;HitWatch hits=null!;readonly HashSet<(int,int)> walked=[];readonly Dictionary<string,object> inventory=[];
  readonly List<SweepPlan.Moment> moments=[];readonly Dictionary<string,(long Time,Point3D At)> abilityMoments=new(StringComparer.Ordinal);readonly Dictionary<string,(long Time,int Player)> heldMoments=new(StringComparer.Ordinal);
  string Agent(int p)=>p<0?"":AgentDisplayNames.Name(match.Players[p].AgentCodename);
  bool Flat=>map?.Flat==true;
  void Say(string line)=>File.AppendAllText(Path.Combine(o.Output,"progress.txt"),string.Create(CultureInfo.InvariantCulture,$"{clock.Elapsed.TotalSeconds,7:0.0} s  {line}{Environment.NewLine}"));
  double Used(){using var me=System.Diagnostics.Process.GetCurrentProcess();var now=me.PeakWorkingSet64/1073741824d;peak=Math.Max(peak,now);return now;}
  void Stage(string name,Action work){Say(name);var t=clock.Elapsed.TotalSeconds;HealthWalk.Try(log,name,0,work);stages.Add(new{Name=name,Seconds=Math.Round(clock.Elapsed.TotalSeconds-t,2),PeakGB=Math.Round(Used(),2)});}
  async Task StageAsync(string name,Func<Task> work)
  {
   Say(name);var t=clock.Elapsed.TotalSeconds;try{await work();}catch(Exception e)when(e is not OutOfMemoryException){HealthWalk.Try(log,name,0,()=>System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e));}
   stages.Add(new{Name=name,Seconds=Math.Round(clock.Elapsed.TotalSeconds-t,2),PeakGB=Math.Round(Used(),2)});await Task.Yield();
  }
  internal async Task RunAsync()
  {
   match=MatchData.LoadBundled();clip=ReplayClip.MatchOnly(map??throw new InvalidDataException("No map, and no flat stand-in, belongs to this match. Prepare the replay again."),o.Replay);
   Stage("bindings",PresentationBindings.Configure);
   Stage("bodies",()=>bodies=RecordedPlayers.LoadBundled());Stage("first-person rigs",()=>{if(PovRigAnimation.Available)pov=PovRigAnimation.LoadBundled();});
   Stage("weapon state",()=>{if(RecordedWeaponState.Available)weapons=RecordedWeaponState.LoadBundled();});Stage("abilities",()=>{if(AbilityData.Available)abilities=AbilityData.LoadBundled();});
   shots=ShotEvents.LoadBundled();floors=new(log);hits=new(log);
   Stage("missing data",Layers);Stage("agents",Agents);Stage("guns",Guns);Stage("sounds",Sounds);
   if(!o.NoMap)await StageAsync("map model",async()=>{scene=await ReplayViewerLauncher.LoadMapSceneAsync(map!);WorldRays.Bind(scene);floor=new(scene.Model.Children.OfType<GeometryModel3D>().Select(m=>m.Geometry).OfType<MeshGeometry3D>());});
   Stage("walk",Walk);Stage("shots",Shots);Stage("kills",Kills);Stage("gun changes",Equips);Stage("skins",Skins);Stage("first person",FirstPerson);Stage("aiming",Aiming);Stage("ability coverage",AbilityCoverage);Stage("ability places",AbilityPlaces);Stage("ability flights",Flights);Stage("surfaces",Surfaces);
   floors.Finish(Flat||o.NoMap);hits.Finish();
   Stage("comparison",()=>parity=[..MatchHealthParity.Stored(pack,match,bodies,shots),..o.Raw is null?[]:MatchHealthParity.Raw(o.Raw,pack,match,bodies,weapons,shots,(cm,_)=>hitDistances.Add(cm)).Select(r=>r with{What=r.What+" (from the replay itself)"})]);
   if(o.Pictures)await StageAsync("pictures",Pictures);else foreach(var rule in HealthRules.Titles.Keys.Where(k=>k.StartsWith("picture-",StringComparison.Ordinal)))log.Skip(rule,o.Cpu?"checked without a window":o.NoMap?"the map was left out":"no pictures were asked for");
   MarkFollowing();Used();Report();
  }

  // ---- what is missing before the first moment
  void Layers()
  {
   if(pack.BuiltIn)log.Skip("layer","the built-in match carries its own data");
   else foreach(var (name,get,lost) in layers)
   {
    log.Checked("layer");var layer=get(pack);if(layer is not null&&File.Exists(layer.Path))continue;
    log.Once(new("layer",layer is null?"missing":"wrong","exact",0,match.DurationMs,-1,"",name.Replace('_',' '),null,null,1,0,lost+": "+(layer is null?HealthWalk.Plain(pack.AbsentReason(name)):"its file is gone")));
   }
   log.Checked("map");void Bad(string severity,string subject,string evidence)=>log.Once(new("map",severity,"exact",0,match.DurationMs,-1,"",subject,null,null,1,0,evidence));
   if(map!.Flat)Bad("fallback","flat stand-in map",map.Name+" is not prepared on this PC; a plain ground is shown instead");
   else
   {
    if(map.Placeholder)Bad("fallback","footprint map",map.Name+" is only a footprint");
    if(!ReplayPacks.MapSupports(map,pack.Build))Bad("fallback","map of another game version",$"{map.Name} was not made from {pack.Build}; changed places will not fit");
    foreach(var (name,plain) in mapLayers){log.Checked("map");if(!map.Has(name)&&!(name=="alpha"&&map.Has("alpha_textures")))Bad("missing","map without "+plain,"this map was prepared without "+plain);}
   }
   inventory["layers"]=pack.BuiltIn?"built in":layers.ToDictionary(l=>l.Name,l=>l.Get(pack) is null?"missing":"present");inventory["map"]=map.Flat?"flat stand-in":map.BuiltIn?"built in":ReplayPacks.MapSupports(map,pack.Build)?"this game version":"another game version";
  }
  void Agents()
  {
   var list=new List<object>();
   foreach(var g in match.Players.GroupBy(p=>p.AgentCodename).OrderBy(g=>g.Key,StringComparer.Ordinal))
   {
    var name=AgentDisplayNames.Name(g.Key);var first=g.First().Index;var body=bodies?.BodySource(g.Key)??"missing";var arms=pov?.ArmSource(g.Key)??"missing";list.Add(new{Agent=name,Players=g.Select(p=>p.Index).ToArray(),Body=body,Arms=arms});
    foreach(var (rule,source,what) in new[]{("body-asset",body,"body"),("arms-asset",arms,"first-person arms")})
    {
     log.Checked(rule);if(source=="this game version"||source=="bundled"&&pack.BuiltIn)continue;
     var gone=source is "missing" or "grey stand-in";log.Once(new(rule,gone?"missing":"fallback","exact",0,match.DurationMs,first,name,$"{name}, {what}",null,null,g.Count(),0,gone?$"not prepared from the game; {(source=="missing"?"nothing":"a grey figure")} is shown":source=="bundled"?"taken from the set inside the app, which was made from an older game version":$"taken from {source}"));
    }
   }
   inventory["agents"]=list;
  }
  bool Item(string name)=>name is "none" or "" or "BombEquippable"||name.StartsWith("Ability_",StringComparison.Ordinal)&&GeneralPovWeapon.EquipmentCode(name)is null||name.StartsWith("Equippable_",StringComparison.Ordinal)||abilities?.EquipmentIntervals.Any(e=>e.ClassName==name)==true;
  void Guns()
  {
   if(pov is null||!pov.HasSightLibrary){log.Checked("sight-asset");log.Once(new("sight-asset","missing","exact",0,match.DurationMs,-1,"","sights",null,null,1,0,"no first-person sights are installed; aiming shows only what is part of each gun"));}
   var used=match.Players.SelectMany(p=>match.EquipmentChanges(p.Index).Select(e=>(p.Index,e.StartMs,e.Name))).GroupBy(e=>e.Name).OrderBy(g=>g.Key,StringComparer.Ordinal).ToArray();var list=new List<object>();
   var codes=used.Select(g=>GeneralPovWeapon.EquipmentCode(g.Key)).OfType<string>().Distinct().ToArray();
   // A movement counts as expected when at least half of the guns of this match have it.
   var usual=pov is null?[]:codes.SelectMany(c=>pov.States(c)).GroupBy(s=>s).Where(g=>g.Count()*2>=codes.Length).Select(g=>g.Key).Where(s=>s is "idle" or "fire" or "reload" or "equip").ToArray();
   foreach(var g in used)
   {
    var (player,start,_)=g.MinBy(e=>e.StartMs);var last=g.Max(e=>e.StartMs);void Bad(string rule,string severity,string subject,string evidence)=>log.Once(new(rule,severity,"exact",start,last,player,Agent(player),subject,null,null,g.Count(),start,evidence));
    var code=GeneralPovWeapon.EquipmentCode(g.Key);list.Add(new{Name=g.Key,Uses=g.Count(),Model=code,StandIn=GeneralPovWeapon.StandInGuns.ContainsKey(g.Key)});
    if(code is null){if(!Item(g.Key)){log.Checked("gun-asset");Bad("gun-asset","missing",g.Key,"this gun has no model; the hands are empty");}continue;}
    log.Checked("gun-asset");if(GeneralPovWeapon.StandInGuns.ContainsKey(g.Key))Bad("gun-asset","fallback",g.Key,$"unknown gun, shown as {code}");
    else if(bodies is not null&&code!="Melee"&&!bodies.GunCodes.Contains(code))Bad("gun-asset","missing",g.Key+" in other players' hands","no third-person model of this gun");
    if(bodies is not null&&code!="Melee")
    {
     log.Checked("gun-hold");if(bodies.BorrowedHold(code) is { } from)Bad("gun-hold","fallback",g.Key,$"held and fired with the movements of {from}");
     log.Checked("clip",3);foreach(var action in new[]{"Equip","Reload"})if(!bodies.HasWeaponClip(code,action))Bad("clip","missing",$"{g.Key}: {action.ToLowerInvariant()}, other players","this movement is not installed");if(bodies.FireClipName(code)is null)Bad("clip","missing",g.Key+": fire, other players","this movement is not installed");
    }
    if(pov is not null&&code!="Melee"){var own=pov.States(code);log.Checked("clip",usual.Length);foreach(var state in usual)if(!own.Contains(state)&&!pov.HasClip(code,"arms",state))Bad("clip","missing",$"{g.Key}: {state}, first person","this movement is not installed");}
   }
   inventory["guns"]=list;
  }
  void Sounds()
  {
   Func<NativeReplayAudioSession>? voices=pack.NativeAudio is { } layer?()=>NativeReplayAudioSession.Load(layer.Path,pack.ReplaySha256,pack.Build):null;
   var made=GunSoundBank.Load(voices,pack.ReplaySha256,pack.Build,match.DurationMs,Path.Combine(MatchData.DataDirectory,"gunfire.json"),()=>GunSoundBank.Find(ReplayPacks.AssetRoots(AppContext.BaseDirectory),AppContext.BaseDirectory),[(s,bank)=>RecordedWeaponState.Available?s.AddGunActions(bank,NativeReplayAudioSession.GunActions(match,RecordedWeaponState.LoadBundled(),NativeReplayAudioSession.RecordedSkins())):[],(s,bank)=>pack.MovementSounds is { } steps&&File.Exists(steps.Path)?[s.AddSteps(bank,steps,[..match.Players.Select(p=>(p.CharacterGuid,p.AgentCodename))])]:[],(s,bank)=>s.AddEffectSounds(bank,NativeReplayAudioSession.EffectSounds(match,pack)),..NativeReplayAudioSession.Scene(match,pack,()=>RecordedWeaponState.Available?RecordedWeaponState.LoadBundled():null,NativeReplayAudioSession.RecordedSkins)]);var session=made.Session;
   log.Checked("sound",shots.All.Count+1);inventory["sounds"]=new{ShotsWithSound=made.Guns?.Sounded??0,Shots=shots.All.Count,Playable=session?.PlayableEventCount??0,made.GunText};
   if(made.VoiceProblem is { } problem)log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","voices",null,null,1,0,problem));else if(voices is null&&pack.VoiceLines is null)log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","voices",null,null,1,0,MatchGaps.NoVoices));
   if(shots.All.Count>0&&made.Guns is null)log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","gun shots",0,shots.All.Count,shots.All.Count,0,made.GunText??GunSoundBank.NotPrepared));
   foreach(var (gun,count) in made.Guns?.Missing??[])log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"",$"{gun} shots",null,null,count,0,$"{count} shots have no sound"));
   if(made.Guns is {Unplaced:>0} lost)log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","gun shots without a known shooter",null,null,lost.Unplaced,0,$"{lost.Unplaced} shots have no known shooter"));
   if(made.Guns is {Borrowed:>0} worn)log.Once(new("sound","fallback","exact",0,match.DurationMs,-1,"","shots of skins",null,null,worn.Borrowed,0,$"{worn.Borrowed} shots of skins use the plain gun's sound"));
   if(session is null)return;
   foreach(var (effect,count,reason) in session.UnheardEffects.Take(200))log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","sound of "+effect[(effect.LastIndexOf('/')+1)..],null,null,count,0,$"{count} times: {reason}"));
   foreach(var (line,count,reason) in session.UnheardLines.Take(200))log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"","voice line "+line,null,null,count,0,$"{count} times: {reason}"));
   foreach(var (part,reason) in session.NotFound)log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"",part,null,null,1,0,reason));
   foreach(var g in session.Diagnostics.GroupBy(d=>d.Code).OrderByDescending(g=>g.Count()).Take(20))log.Once(new("sound","missing","exact",0,match.DurationMs,-1,"",g.Key.Replace('_',' '),null,null,g.Count(),0,$"{g.Count()} recorded sounds are left out"));
  }

  // ---- the whole match, twice a second
  // The replay says aimed: by the gun's recorded zoom state, or by its recorded lens.
  bool Aimed(int p,long t)=>t>=0&&weapons?.At(p,t) is { } s&&(s.ZoomState?.Name?.StartsWith("ZoomStateLevel",StringComparison.Ordinal)==true||s.Projection is { } z&&PresentationBindings.ProjectionAt(z,t).AdsFraction>=HealthLimits.AdsFull);
  readonly HashSet<(int,long)> reloads=[];readonly Dictionary<(int,string),List<long>> aims=[];PoseWatch poses=null!;
  void Walk()
  {
   if(bodies is null){foreach(var rule in new[]{"bind-pose","frozen","joint-scale","floating","underground","misplaced","right-hand","support-hand","barrel","gun-place","tp-aim"})log.Skip(rule,"no bodies could be loaded");}
   poses=new(log);var walk=HealthWalk.Run("walk",0,match.DurationMs,500,1000,420,()=>clock.Elapsed.TotalSeconds,Look,log,cut);inventory["walk"]=new{walk.Moments,walk.StepMs,Seconds=Math.Round(walk.Seconds,1),MapTriangles=floor?.Triangles};
  }
  bool NearAbility(int player,long t,Point3D at)=>abilities?.At(t).Any(x=>{var d=x.LocationCm-at;return d.X*d.X+d.Y*d.Y<300*300&&Math.Abs(d.Z)<400;})==true;
  void NoFloorRule(string why){foreach(var rule in new[]{"floating","underground","no-floor"})log.Skip(rule,why);}
  void Look(long t){for(var p=0;p<match.Players.Count;p++){var player=p;HealthWalk.Try(log,"player at one moment",t,()=>Look(player,t));}}
  void Look(int p,long t)
  {
   if(match.Sample(p,t) is not {Alive:true} at)return;var agent=Agent(p);
   if(weapons?.ReloadAt(p,t) is { } reload)reloads.Add((p,reload.StartMs));
   for(var k=0;k<5;k++)if(Aimed(p,t+k*100)&&match.EquipmentAt(p,t+k*100) is { } aimed){var key=(p,aimed);if(!aims.TryGetValue(key,out var list))aims[key]=list=[];list.Add(t+k*100);break;}
   if(bodies is null)return;if(bodies.AnimationAt(p,t) is not {IsDead:false} state){log.Skip("bind-pose","no body at this moment");return;}
   var pose=bodies.HealthPoseAt(p,t)!;var m=state.Motion;var realm=abilities?.InRealm(p,t)==true;var off=match.IsOutsidePlayArea(at.NativeRootCm);var pawn=match.PossessedPawnAt(p,t)is not null;
   PoseWatch.Sample Posed(long time,RecordedPlayers.HealthPose x,BodyMotion.State motion)=>new(time,p,agent,x.LimbTurnDeg,x.LimbAngles,motion.SpeedCmPerSecond,motion.AirKind.Length>0,x.LeastScale,x.MostScale,state.Weapon.Length>0?state.Weapon:"no gun");
   var now=Posed(t,pose,m);poses.Add(now);if(t%1000==0&&m.SpeedCmPerSecond>HealthLimits.FrozenSpeed&&bodies.AnimationAt(p,t+PoseWatch.StrideMs) is {IsDead:false} soon&&bodies.HealthPoseAt(p,t+PoseWatch.StrideMs) is { } step)poses.Stride(now,Posed(t+PoseWatch.StrideMs,step,soon.Motion),()=>bodies.AnimationAt(p,t+2*PoseWatch.StrideMs) is {IsDead:false} last&&bodies.HealthPoseAt(p,t+2*PoseWatch.StrideMs) is { } end?Posed(t+2*PoseWatch.StrideMs,end,last.Motion):null);
   var feet=pose.Drawn;var still=m.SpeedCmPerSecond<20&&m.AirKind.Length==0;
   if(floor is null)NoFloorRule("the map model was not loaded");
   else if(realm||off||pawn)NoFloorRule(realm?"inside an ultimate's own arena":off?"outside the map":"controlling a creature");
   else
   {
    var standing=m.AirKind.Length==0&&Math.Abs(m.VerticalCmPerSecond)<HealthLimits.FloorVerticalCmPerS&&m.RawMovementMode is 0 or 1 or 2;
    if(standing&&NearAbility(p,t,feet)){standing=false;NoFloorRule("next to an ability object that can carry a player");}
    if(standing)walked.Add(((int)Math.Floor(feet.X/100),(int)Math.Floor(feet.Y/100)));
    floors.Add(new(t,p,agent,match.AliveIntervals(p).LastOrDefault(a=>a.Start<=t).Start,feet,standing,standing?floor.Gap(feet):null,match.EquipmentAt(p,t) switch{"BombEquippable"=>"planting the spike","Bomb_Defuser"=>"defusing the spike",_=>""}));
   }
   if(pose.Pelvis is { } hip){var away=new Vector(hip.X-at.NativeRootCm.X,hip.Y-at.NativeRootCm.Y).Length;log.Look("misplaced",away);if(away>HealthLimits.MisplacedCm)log.Add(new("misplaced","wrong","exact",t,t,p,agent,"body",away,HealthLimits.MisplacedCm,1,t,$"hips {away:0} cm sideways from the recorded place"));}
   Hands(p,t,agent,at,state,pose,still);
   var gun=match.EquipmentAt(p,t);if(!realm&&!off&&t%1000==0)Moment(p,t,agent,at,still,gun);
  }
  void Hands(int p,long t,string agent,PlayerSample at,RecordedPlayers.AnimationState state,RecordedPlayers.HealthPose pose,bool still)
  {
   if(state.Weapon is "" or "Melee"||state.HideEquippable)return;
   log.Checked("gun-place");if(pose.GunBasis=="body origin")log.Add(new("gun-place","wrong","exact",t,t,p,agent,state.Weapon,null,null,1,t,"the gun hangs at the body's origin, no hand bone was found"));
   var action=bodies!.WeaponActionForChecks(p,t).State;var looking=weapons?.At(p,t)?.Inspections.Count>0;
   if(action.Length>0||looking){log.Skip("right-hand","reloading, drawing or looking at the gun");return;}
   if(pose.RightHandCm is { } right){log.Look("right-hand",right);if(right>HealthLimits.RightHandCm)log.Add(new("right-hand","wrong","exact",t,t,p,agent,state.Weapon,right,HealthLimits.RightHandCm,1,t,$"wrist {right:0} cm from the gun ({pose.GunBasis})"));}
   if(pose.SupportHandCm is { } left){log.Look("support-hand",left);if(left>HealthLimits.SupportHandCm)log.Add(new("support-hand","wrong","exact",t,t,p,agent,state.Weapon,left,HealthLimits.SupportHandCm,1,t,$"support hand {left:0.0} cm from its place on the gun"));}
   if(pose.Barrel is { } barrel&&(still||match.ShotWithin(p,t,150)))
   {
    double yaw=at.ViewYawDeg*Math.PI/180,pitch=at.ViewPitchDeg*Math.PI/180;var off=HealthRules.Angle(barrel,new(Math.Cos(yaw)*Math.Cos(pitch),-Math.Sin(yaw)*Math.Cos(pitch),Math.Sin(pitch)));log.Look("barrel",off);
    if(off>HealthLimits.BarrelDeg)log.Add(new("barrel","wrong","exact",t,t,p,agent,state.Weapon,off,HealthLimits.BarrelDeg,1,t,$"the gun points {off:0} degrees away from the recorded aim"));
   }
   // Fully aimed for a moment already: the raised hold must be there too.
   if(bodies.ActorHasAds(state.Weapon)&&Aimed(p,t)&&Aimed(p,t-150)&&Aimed(p,t-300))
   {var shown=bodies.ThirdPersonAdsForChecks(p,t);log.Look("tp-aim",shown);if(shown<HealthLimits.AdsBody)log.Add(new("tp-aim","wrong","exact",t,t,p,agent,state.Weapon,shown,HealthLimits.AdsBody,1,t,"the replay says fully aimed, the body holds the gun low"));}
  }
  // Candidates for the picture sweep, one per player and second.
  void Moment(int p,long t,string agent,PlayerSample at,bool still,string? gun)
  {
   if(!o.Pictures)return;var targets=new List<string>{"agent "+agent};if(gun is not null&&GeneralPovWeapon.EquipmentCode(gun) is not null)targets.Add("gun "+gun+(bodies!.CosmeticForChecks(p,t).Key is { } key?" / "+key:""));
   // While a gun comes up it is mostly below the picture, so another moment with it is preferred.
   moments.Add(new(t,p,[..targets],false,still,match.EquipmentChanges(p).Any(e=>e.StartMs<=t&&e.StartMs>t-1000&&e.StartMs>0)));
  }

  // ---- recorded events
  void Shots()
  {
   if(bodies is null){log.Skip("shot","no bodies could be loaded",Math.Max(1,shots.All.Count));log.Skip("hit-bone","no bodies could be loaded",Math.Max(1,shots.ImpactCount));return;}
   foreach(var s in shots.All)HealthWalk.Try(log,"shot",s.TimeMs,()=>
   {
    var known=s.Shooter>=0&&s.Shooter<match.Players.Count;if(known)
    {
     var agent=Agent(s.Shooter);var after=Math.Min(match.DurationMs,s.TimeMs+30);var shown=bodies.AnimationAt(s.Shooter,s.TimeMs) is {IsDead:false};var next=bodies.AnimationAt(s.Shooter,after);
     if(GeneralPovWeapon.EquipmentCode(s.Weapon)is null){log.Checked("shot");log.Once(new("shot","missing","exact",s.TimeMs,s.TimeMs,s.Shooter,agent,s.Weapon,null,null,1,s.TimeMs,"this gun belongs to an ability and is not shown, so nothing in the hands fires"));}
     else if(shown&&(next is not {IsDead:false}||match.EquipmentAt(s.Shooter,after)!=s.Weapon))log.Skip("shot","the shooter died or changed the gun within 30 ms");
     else EventRules.Fire(log,new(s.TimeMs,s.Shooter,agent,s.Weapon,shown?bodies.FireLayersForChecks(s.Shooter,after).Count:0,shown));
     if(shown&&bodies.MuzzleAt(s.ShooterGuid,s.TimeMs) is { } tip){var (along,beside)=HealthRules.FromLine(tip,s.OriginCm,s.Direction);log.Look("muzzle",beside);if(beside>HealthLimits.MuzzleCm||along<0)log.Add(new("muzzle","wrong","exact",s.TimeMs,s.TimeMs,s.Shooter,agent,s.Weapon,beside,HealthLimits.MuzzleCm,1,s.TimeMs,$"muzzle {beside:0} cm beside the recorded line of fire, {Math.Abs(along):0} cm {(along<0?"behind":"in front of")} the eye"));}
     else log.Skip("muzzle","no body or no gun model at this shot");
    }
    foreach(var i in s.Impacts)
    {
     if(i.VictimPlayer<0||i.Bone.Length==0){log.Skip("hit-bone","no player or no bone recorded");continue;}
     // The body of a killing hit is still standing one moment earlier.
     var t=i.Killed?s.TimeMs-1:s.TimeMs;if(bodies.AnimationAt(i.VictimPlayer,t) is not {IsDead:false} state){log.Skip("hit-bone","the victim has no standing body at this moment");continue;}
     var best=bodies.HealthBoneDistance(i.VictimPlayer,t,i.Bone,i.PointCm);if(best is not null&&(state.Motion.SpeedCmPerSecond>HealthLimits.FrozenSpeed||match.Sample(i.VictimPlayer,t-(int)HealthLimits.HitBackMs) is {Alive:true} before&&HealthRules.Jumped(state.Sample.NativeRootCm,before.NativeRootCm)))for(var back=40;back<=(int)HealthLimits.HitBackMs;back+=40)if(bodies.AnimationAt(i.VictimPlayer,t-back) is {IsDead:false}&&bodies.HealthBoneDistance(i.VictimPlayer,t-back,i.Bone,i.PointCm) is { } earlier&&earlier.DistanceCm<best!.Value.DistanceCm)best=earlier;
     if(best is not { } d){log.Skip("hit-bone","the drawn body has no bone of this name");continue;}
     var m=state.Motion;hits.Add(new(s.TimeMs,i.VictimPlayer,Agent(i.VictimPlayer),m.AirKind.Length>0?"in the air":m.CrouchWeight>.5?"crouching":m.SpeedCmPerSecond>100?"running":"standing",i.Bone,d.DistanceCm,d.BodyOffset));
    }
   });
  }
  void Kills()
  {
   foreach(var k in match.Kills)HealthWalk.Try(log,"kill",k.TimeMs,()=>
   {
    if(k.Killer>=0&&k.Killer!=k.Victim)
    {
     var gun=GeneralPovWeapon.EquipmentCode(k.Weapon);var held=new[]{50,250,1000}.Select(back=>match.EquipmentAt(k.Killer,Math.Max(0,k.TimeMs-back))).Select(GeneralPovWeapon.EquipmentCode).ToArray();
     EventRules.KillGun(log,k.TimeMs,k.Killer,Agent(k.Killer),held.Contains(gun)?gun:held[0],gun);
    }
    if(bodies is null){log.Skip("kill","no bodies could be loaded");return;}var agent=Agent(k.Victim);var now=bodies.AnimationAt(k.Victim,Math.Min(match.DurationMs,k.TimeMs+200));var later=k.TimeMs+3000;
    var same=later<=match.DurationMs&&match.RoundAt(later)?.Number==match.RoundAt(k.TimeMs)?.Number&&!match.AliveIntervals(k.Victim).Any(a=>a.Start>k.TimeMs&&a.Start<=later);var body=same?bodies.AnimationAt(k.Victim,later):null;
    EventRules.Kill(log,k.TimeMs,k.Victim,agent,now?.IsDead==true,now?.DeathClip??"",same,body is not null);
    var joints=body is null?[]:bodies.HealthJoints(k.Victim,later);if(body is null||joints.Length==0)return;var hip=joints[0];if(floor is null||Flat||abilities?.InRealm(k.Victim,k.TimeMs)==true||match.IsOutsidePlayArea(body.Sample.NativeRootCm)){log.Skip("corpse",floor is null?"the map model was not loaded":Flat?"the flat stand-in map is shown":"outside the map");return;}
    var lies=HealthRules.Lying(joints,p=>floor.Highest(p.X,p.Y,p.Z+30,p.Z-HealthLimits.FloorRangeCm) is { } z?p.Z-z:null,WorldRays.Current is { } rays?rays.Region(hip,400).First:(_,_,_)=>null);log.Look("corpse",lies.Closest??double.NaN);
    void Bad(string severity,string subject,double? value,double limit,string evidence)=>log.Add(new("corpse",severity,"exact",k.TimeMs,later,k.Victim,agent,subject,value,limit,1,later,evidence+" 3 s after the death",null,hip));
    if(lies.Closest is not { } closest)Bad("wrong","dead body in the air",null,HealthLimits.CorpseFloorCm,"nothing lies below the dead body");
    else if(closest>HealthLimits.CorpseFloorCm)Bad("wrong","dead body in the air",closest,HealthLimits.CorpseFloorCm,$"no part of the body is closer than {closest:0} cm to the floor");
    else if(lies.Hips is not { } hips||hips>HealthLimits.CorpseFloorCm)Bad("needs eyes","dead body over an edge",lies.Hips,HealthLimits.CorpseFloorCm,$"the body touches the floor, its hips are {(lies.Hips is { } h?$"{h:0} cm above it":"over nothing")}");
    if(lies.Hidden>=HealthLimits.CorpseHidden)Bad("needs eyes","dead body inside something",lies.Hidden,HealthLimits.CorpseHidden,$"{lies.Hidden} of {joints.Length-1} main joints are behind a map surface");
   });
  }
  void Equips()
  {
   if(bodies is null){log.Skip("equip","no bodies could be loaded");return;}
   for(var p=0;p<match.Players.Count;p++)
   {
    var player=p;var changes=match.EquipmentChanges(p);
    for(var i=0;i<changes.Count;i++)
    {
     var (t,name)=changes[i];var next=i+1<changes.Count?changes[i+1].StartMs:match.DurationMs;var at=t+300;if(next<=at){log.Skip("equip","changed again within 300 ms");continue;}
     if(at>match.DurationMs||bodies.AnimationAt(p,at) is not {IsDead:false} state){log.Skip("equip","no body at this change");continue;}
     HealthWalk.Try(log,"gun change",t,()=>{var code=GeneralPovWeapon.EquipmentCode(name);EventRules.Equip(log,t,player,Agent(player),name,code,state.HideEquippable||code=="Melee"?code??"":bodies.CosmeticForChecks(player,at).Parts>0?state.Weapon:"",code is null or "Melee"||bodies.HasWeaponClip(code,"Equip"));});
    }
   }
   foreach(var (p,start) in reloads.OrderBy(r=>r.Item2))HealthWalk.Try(log,"reload",start,()=>
   {
    if(weapons!.ReloadAt(p,start) is not { } r||r.EndMsExclusive-r.StartMs<400){log.Skip("reload","shorter than 0.4 s");return;}var mid=(r.StartMs+r.EndMsExclusive)/2;
    if(bodies.AnimationAt(p,mid) is not {IsDead:false} state){log.Skip("reload","no body at this moment");return;}EventRules.Reload(log,r.StartMs,r.EndMsExclusive,p,Agent(p),state.Weapon,bodies.WeaponActionForChecks(p,mid).State=="Reload");
   });
   if(weapons is null)log.Skip("reload","no recorded weapon state in this match");
  }
  void Skins()
  {
   if(bodies is null||!pack.BuiltIn&&pack.Cosmetics is null){log.Skip("skin",bodies is null?"no bodies could be loaded":"no skins were recorded for this match");return;}var seen=new HashSet<string>(StringComparer.Ordinal);var native=0;
   for(var p=0;p<match.Players.Count;p++)foreach(var (t,name) in match.EquipmentChanges(p))
   {
    if(GeneralPovWeapon.EquipmentCode(name) is null)continue;var player=p;var at=t+400;if(at>match.DurationMs)continue;
    HealthWalk.Try(log,"skin",t,()=>
    {
     var shown=bodies.CosmeticForChecks(player,at);if(shown.Status=="no body"){log.Skip("skin","no body at this change");return;}
     if(shown.Key is null){log.Skip("skin","the replay names no skin here");return;}
     log.Checked("skin");seen.Add(shown.Key);if(shown.Status=="native carried cosmetic"){native++;return;}
     log.Once(new("skin","fallback","exact",t,t,player,Agent(player),name+" / "+shown.Key,null,null,1,at,"this skin is not installed; the gun is shown in its standard look"));
    });
   }
   inventory["skins"]=new{Different=seen.Count,ShownWithOwnSkin=native};
  }

  // ---- first person: every kind of gun a player used, at shots and after gun changes
  void FirstPerson()
  {
   if(pov is null){foreach(var rule in new[]{"pov-missing","pov-gun","pov-hand","arms-bind"})log.Skip(rule,"no first-person rigs are installed");return;}
   var wanted=new List<(int P,long T)>();var every=Math.Max(1,shots.All.Count/700);for(var i=0;i<shots.All.Count;i+=every)if(shots.All[i].Shooter>=0)wanted.Add((shots.All[i].Shooter,shots.All[i].TimeMs+20));
   for(var p=0;p<match.Players.Count;p++){var changes=match.EquipmentChanges(p);var step=Math.Max(1,changes.Count/80);for(var i=0;i<changes.Count;i+=step)wanted.Add((p,changes[i].StartMs+900));}
   var arms=new PoseWatch(log);var began=clock.Elapsed.TotalSeconds;var n=0;
   foreach(var (p,t) in wanted.Distinct().OrderBy(w=>w.T))
   {
    if(clock.Elapsed.TotalSeconds-began>240){cut.Add($"first person: {n} of {wanted.Count} moments, the time was over");break;}n++;
    HealthWalk.Try(log,"first person",t,()=>
    {
     if(t>match.DurationMs||match.Sample(p,t) is not {Alive:true}||match.EquipmentAt(p,t) is not { } gun||GeneralPovWeapon.EquipmentCode(gun) is not { } code||match.PossessedPawnAt(p,t)is not null){log.Skip("pov-missing","no gun in the hands at this moment");return;}
     for(var k=0;k<2;k++)
     {
      var at=t+k*200;if(at>match.DurationMs||match.Sample(p,at) is not {Alive:true}||match.EquipmentAt(p,at)!=gun)return;var agent=Agent(p);var frame=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,p,at,match.PovHorizontalFov));
      if(frame.Pov==PovKind.None){log.Skip("pov-missing","the replay has no view of this player here");return;}
      var shown=frame.FirstPersonWeapon?pov.Sample(frame):null;log.Checked("pov-missing");
      if(shown is not { } view||view.Info.ArmParts==0||view.Info.GunParts==0&&code!="Melee"){if(pov.HasZoomSight(code)&&(Aimed(p,at)||Aimed(p,at-150))){log.Skip("pov-missing","looking through a scope, which hides the gun");continue;}log.Add(new("pov-missing","missing","exact",at,at,p,agent,gun,null,null,1,at,!frame.FirstPersonWeapon||shown is null?"neither hands nor gun are drawn":view_(shown.Value)));return;}
      if(pov.HealthViewOf(view.Model,view.Info) is not { } h)return;arms.Add(new(at,p,agent,h.ArmTurnDeg,[],0,false,1,1,gun+" "+view.Info.State),"arms-bind");
      if(code=="Melee"||view.Info.InspectionEffectId is not null||h.Gun.IsEmpty)return;
      if(view.Info.State is "reload" or "equip"){log.Skip("pov-gun","reloading or drawing the gun");continue;}
      var off=HealthRules.FromMiddle(h.Gun);log.Look("pov-gun",off);if(off>HealthLimits.PovAxisDeg)log.Add(new("pov-gun","wrong","exact",at,at,p,agent,gun+" "+view.Info.State,off,HealthLimits.PovAxisDeg,1,at,"the gun is beside or behind the view"));
      if(h.RightHand is { } hand){var far=HealthRules.ToBox(hand,h.Gun);log.Look("pov-hand",far);if(far>HealthLimits.PovHandCm)log.Add(new("pov-hand","wrong","exact",at,at,p,agent,gun+" "+view.Info.State,far,HealthLimits.PovHandCm,1,at,$"holding wrist {far:0} cm from the gun"));}
     }
     static string view_((Model3DGroup Model,PovRigAnimation.PoseInfo Info) v)=>v.Info.ArmParts==0?"no hands are drawn":"no gun is drawn";
    });
   }
   inventory["first_person"]=new{Moments=n};
  }
  void Aiming()
  {
   if(pov is null||weapons is null){foreach(var rule in new[]{"sight","sight-line","sight-cover","pov-aim","tp-aim"})log.Skip(rule,pov is null?"no first-person rigs are installed":"no recorded weapon state in this match");return;}var watch=new SightWatch(log);var tried=new Dictionary<string,int>(StringComparer.Ordinal);
   foreach(var ((p,gun),times) in aims.OrderBy(a=>a.Value[0]))
   {
    var code=GeneralPovWeapon.EquipmentCode(gun);if(code is null)continue;
    foreach(var t in times)
    {
     var look=gun+"/"+(bodies?.CosmeticForChecks(p,t).Key??"standard");if(tried.GetValueOrDefault(look)>=3)continue;tried[look]=tried.GetValueOrDefault(look)+1;
     for(var at=t;at<=Math.Min(match.DurationMs,t+500);at+=100)HealthWalk.Try(log,"aiming",at,()=>
     {
      if(match.Sample(p,at) is not {Alive:true}||match.EquipmentAt(p,at)!=gun||!Aimed(p,at))return;var frame=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,p,at,match.PovHorizontalFov));if(!frame.FirstPersonWeapon||pov.Sample(frame) is not { } view)return;
      // Half a second into the recorded aim every gun is up; before that the movement itself is still running.
      var shown=GeneralPovWeapon.AdsSelector?.Invoke(frame)??0;if(Aimed(p,at-250)&&Aimed(p,at-500)){log.Look("pov-aim",shown);if(shown<HealthLimits.AdsFull)log.Once(new("pov-aim","wrong","exact",at,at,p,Agent(p),gun,shown,HealthLimits.AdsFull,1,at,weapons.At(p,at)?.Projection is null?"the replay says aimed; the prepared match has no lens data, so first person stays at the hip":"the replay says aimed, first person does not reach the aimed view"));}
      watch.Add(at,p,Agent(p),look,shown,view.Info.SightAccessoryParts,view.Info.InspectionEffectId is not null,pov.HasZoomSight(code));
      if(shown>=HealthLimits.AdsFull&&view.Info is{State:"idle",ActiveFireImpulses:0,InspectionEffectId:null,Aim:{ } line}){var fov=GeneralPovWeapon.ViewmodelFov(frame);SightRules.Look(log,at,p,Agent(p),look,line.GunHidden?null:line.Off(fov),AimView.Middle(view.Model,fov));}
     });
    }
   }
   inventory["aiming"]=new{Looks=tried.Count,Moments=aims.Sum(a=>a.Value.Count)};if(tried.Count==0)foreach(var rule in new[]{"sight","sight-line","sight-cover","pov-aim","tp-aim"})log.Skip(rule,"nobody aims down sights in the recorded data");else log.Skip("sight","not fully aimed in the shown picture");
  }

  // ---- abilities, through the coverage audit that already exists
  void AbilityCoverage()
  {
   if(abilities is null){foreach(var rule in new[]{"ability-class","ability-part","ability-held","effect-class"})log.Skip(rule,"no recorded abilities in this match");return;}
   var file=Path.Combine(o.Output,"abilities.tmp.json");var why=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
   NativeVfxScene.DropSink=(_,path,reason,asset)=>{if(!why.TryGetValue(path,out var set))why[path]=set=new(StringComparer.Ordinal);if(set.Count<6)set.Add(HealthRules.WhyNot(reason)+(asset is null?"":" ("+asset.Split('/')[^1].Split('.')[0]+")"));};
   try{AbilityCoverageAudit.Write(o.Replay,file);}finally{NativeVfxScene.DropSink=null;}
   using var doc=JsonDocument.Parse(File.ReadAllBytes(file));File.Delete(file);File.Delete(Path.ChangeExtension(file,".txt"));if(!doc.RootElement.TryGetProperty("Agents",out var agents)){log.Skip("ability-class","no recorded ability data");return;}
   var gates=doc.RootElement.GetProperty("Gates");var drop=!gates.GetProperty("SharedBundle").GetBoolean()?"no ability pack is installed":!gates.GetProperty("WholeBundleAdmitted").GetBoolean()&&!gates.GetProperty("ScopedClaim").GetBoolean()?"the installed ability pack was not made from this game version":"";var unseen=new SortedDictionary<(string Agent,string Reason),List<(string Name,int Plays)>>();
   string Leaf(string path)=>path.Split('/')[^1].Split('.')[0];string Why(string path)=>why.TryGetValue(path,out var set)?string.Join(", ",set.Order(StringComparer.Ordinal)):"";
   foreach(var a in agents.EnumerateArray())
   {
    var agent=a.GetProperty("Name").GetString()??"";var player=match.Players.FirstOrDefault(p=>p.AgentCodename==a.GetProperty("Agent").GetString())?.Index??-1;
    foreach(var w in a.GetProperty("World").EnumerateArray())
    {
     var path=w.GetProperty("Class").GetString()!;var n=w.GetProperty("Instances").GetInt32();var samples=w.GetProperty("Samples").GetInt32();var drawn=w.GetProperty("DrawnSamples").GetInt32();if(samples==0){log.Skip("ability-class","too short to look at",n);continue;}
     var first=abilities.PresentationWorldObjects.Where(x=>x.ClassPath==path).MinBy(x=>x.StartMs)!;var about=Why(path);log.Checked("ability-class",n);
     if(drawn==0)log.Once(new("ability-class","missing","exact",first.StartMs,first.EndMsExclusive,player,agent,Leaf(path),drawn,samples,n,first.StartMs,"never drawn"+(about.Length>0?": "+about:drop.Length>0?": "+drop:"")));
     else{log.Checked("ability-part",n);if(about.Length>0||drawn<samples)log.Once(new("ability-part",about.Length>0?"missing":"needs eyes",about.Length>0?"exact":"unknown",first.StartMs,first.EndMsExclusive,player,agent,Leaf(path),drawn,samples,n,first.StartMs,$"drawn at {drawn} of {samples} moments looked at"+(about.Length>0?"; left out: "+about:"; it may be over before the recorded object goes")));}
     if(drawn>0&&o.Pictures)abilityMoments.TryAdd(path,((first.StartMs+Math.Min(first.EndMsExclusive,first.StartMs+4000))/2,first.LocationCm));
    }
    foreach(var h in a.GetProperty("Held").EnumerateArray())
    {
     var name=h.GetProperty("Class").GetString()!;log.Checked("ability-held");var first=h.GetProperty("FirstPerson").GetString()!;var third=h.GetProperty("ThirdPerson").GetString()!;var use=abilities.EquipmentIntervals.Where(e=>e.ClassName==name).MinBy(e=>e.StartMs)!;var lost=new List<string>();
     if(!first.StartsWith("hands",StringComparison.Ordinal))lost.Add("first person: "+first);if(!third.StartsWith("hold with",StringComparison.Ordinal))lost.Add("other players: "+third);
     if(lost.Count>0)log.Once(new("ability-held","missing","exact",use.StartMs,use.EndMsExclusive,use.Player,agent,name,null,null,h.GetProperty("Uses").GetInt32(),use.StartMs,string.Join("; ",lost)));else if(o.Pictures)heldMoments.TryAdd(name,((use.StartMs+Math.Min(use.EndMsExclusive,use.StartMs+3000))/2,use.Player));
    }
    foreach(var e in a.GetProperty("Effects").EnumerateArray())
    {
     var path=e.GetProperty("Effect").GetString()!;var n=e.GetProperty("Plays").GetInt32();if(e.GetProperty("Samples").GetInt32()==0){log.Skip("effect-class","too short to look at",n);continue;}log.Checked("effect-class",n);
     if(e.GetProperty("DrawnSamples").GetInt32()>0||e.GetProperty("ThirdPersonMontage").GetBoolean()||e.GetProperty("FirstPersonMontage").GetBoolean())continue;
     var reason=e.GetProperty("Omitted").GetString()??"";var group=(agent is "Global" or "_Core"?"all agents":agent,HealthRules.WhyNot(reason));if(!unseen.TryGetValue(group,out var names))unseen[group]=names=[];names.Add((Leaf(path),n));
    }
   }
   // One row per agent and reason; the full list of names is in the inventory. An effect can be sound or camera only, so without a known
   // reason a person has to decide whether a picture is missing.
   foreach(var (key,names) in unseen)
   {
    var player=match.Players.FirstOrDefault(p=>AgentDisplayNames.Name(p.AgentCodename)==key.Agent)?.Index??-1;var known=key.Reason.Length>0;
    log.Once(new("effect-class",known?"missing":"needs eyes",known?"exact":"unknown",0,match.DurationMs,player,key.Agent,$"{key.Agent}, {names.Count} kinds: {(known?key.Reason:"nothing visible comes out, perhaps sound only")}",null,null,names.Sum(x=>x.Plays),0,string.Join(", ",names.OrderByDescending(x=>x.Plays).Take(6).Select(x=>x.Name))+(names.Count>6?", ...":"")));
   }
   inventory["effects_without_picture"]=unseen.Select(u=>new{u.Key.Agent,Reason=u.Key.Reason.Length>0?u.Key.Reason:null,Effects=u.Value.Select(x=>new{x.Name,x.Plays})}).ToArray();
   inventory["abilities"]=JsonSerializer.Deserialize<object>(doc.RootElement.GetProperty("Totals").GetRawText())!;
  }
  void AbilityPlaces()
  {
   if(abilities is null||WorldRays.Current is not { } rays||Flat){foreach(var rule in new[]{"actor-far","actor-floating","actor-buried","ability-path"})log.Skip(rule,abilities is null?"no recorded abilities in this match":Flat?"the flat stand-in map is shown":"the map model was not loaded");return;}
   foreach(var g in abilities.PresentationWorldObjects.Where(x=>x.Kind=="world_object"&&!x.PresentationAnchorOnly).GroupBy(x=>x.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
   {
    var name=g.Key.Split('/')[^1].Split('.')[0];var heights=new List<(AbilityData.Object Object,double? Height)>();foreach(var x in g.OrderBy(x=>x.StartMs).Take(6))HealthWalk.Try(log,"ability place",x.StartMs,()=>
    {
     if(match.IsOutsidePlayArea(x.LocationCm)){log.Skip("actor-far","outside the map");return;}var t=(x.StartMs+Math.Min(x.EndMsExclusive,x.StartMs+3000))/2;var player=x.ContextCharacterGuid>0?match.IndexOfGuid(x.ContextCharacterGuid):-1;var agent=Agent(player);
     var drawn=DrawnParts(name,t);if(drawn.Count>0){var far=drawn.Min(b=>HealthRules.ToBox(x.LocationCm,b));log.Look("actor-far",far);if(far>HealthLimits.ActorFarCm)log.Add(new("actor-far","wrong","exact",x.StartMs,x.EndMsExclusive,player,agent,name,far,HealthLimits.ActorFarCm,1,t,$"the nearest drawn part is {far:0} cm from the recorded place",null,x.LocationCm));}else log.Skip("actor-far","not drawn");
     var local=rays.Region(x.LocationCm,1000);log.Checked("actor-buried");var sides=new Vector3D[]{new(1,0,0),new(-1,0,0),new(0,1,0),new(0,-1,0),new(0,0,1),new(0,0,-1)}.Select(d=>local.First(x.LocationCm,d,HealthLimits.ActorBuriedCm)).ToArray();
     if(sides.All(s=>s is not null))log.Add(new("actor-buried","wrong","exact",x.StartMs,x.EndMsExclusive,player,agent,name,sides.Max(),HealthLimits.ActorBuriedCm,1,t,"map surfaces on all six sides",null,x.LocationCm));
     var below=local.First(x.LocationCm+new Vector3D(0,0,5),new(0,0,-1),HealthLimits.FloorRangeCm);heights.Add((x,below-5));
    });
    log.Checked("actor-floating",heights.Count);foreach(var i in HealthRules.Hanging([..heights.Select(h=>h.Height)])){var (x,height)=heights[i];var player=x.ContextCharacterGuid>0?match.IndexOfGuid(x.ContextCharacterGuid):-1;log.Add(new("actor-floating","needs eyes","exact",x.StartMs,x.EndMsExclusive,player,Agent(player),name,height,HealthLimits.ActorFloatingCm,1,(x.StartMs+Math.Min(x.EndMsExclusive,x.StartMs+3000))/2,$"recorded {(height is null?"with no floor below":$"{height:0} cm above the floor")}, while most of its kind stand on the floor",null,x.LocationCm));}
   }
  }
  // The boxes around everything drawn for one kind of ability object at one moment.
  List<Rect3D> DrawnParts(string name,long t)
  {
   var boxes=new List<Rect3D>();foreach(var part in NativeVfxScene.RasterWorld(clip.SeekWorld(t)))if(part.Vertices.Length>11&&HealthRules.Names(part.Source,name)){var box=Rect3D.Empty;for(var i=0;i+11<part.Vertices.Length;i+=12)box.Union(new Point3D(part.Vertices[i],part.Vertices[i+1],part.Vertices[i+2]));boxes.Add(box);}return boxes;
  }
  // The app works out a flight between the recorded throw and the recorded landing; one that goes through a wall is a wrong guess.
  void Flights()
  {
   if(abilities is null||WorldRays.Current is not { } rays||Flat)return;
   foreach(var g in abilities.PresentationWorldObjects.Where(x=>x.Kind=="projectile"&&!x.PresentationAnchorOnly).GroupBy(x=>x.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))foreach(var x in g)HealthWalk.Try(log,"ability flight",x.StartMs,()=>
   {
    if(match.IsOutsidePlayArea(x.LocationCm)){log.Skip("ability-path","outside the map");return;}if(HealthRules.PassesWalls(g.Key)){log.Skip("ability-path","flies through walls in the game too");return;}if(HavenSovaMotion.Path(x) is not null){log.Skip("ability-path","its recorded movement is shown");return;}if(NativeVfxScene.ImpactFor(abilities,x) is not { } end){log.Skip("ability-path","no recorded landing");return;}
    var seconds=Math.Max(.001,(end.StartMs-x.StartMs)/1000d);var a=x.LocationCm;var local=rays.Region(a+(end.LocationCm-a)*.5,(end.LocationCm-a).Length*.5+500);
    Point3D At(double s){var p=NativeVfxScene.Flight(x,end,s*seconds).Position;return new(p.X,-p.Y,p.Z);}
    if(HealthRules.FlightThroughWall(At,local.First) is not { Left:var far,Share:var share}){log.Look("ability-path",0);return;}log.Look("ability-path",far);
    if(far>HealthLimits.PathThroughCm){var player=x.ContextCharacterGuid>0?match.IndexOfGuid(x.ContextCharacterGuid):-1;log.Once(new("ability-path","wrong","best guess",x.StartMs,end.StartMs,player,Agent(player),g.Key.Split('/')[^1].Split('.')[0],far,HealthLimits.PathThroughCm,1,x.StartMs+(long)(share*(end.StartMs-x.StartMs)),$"the guessed flight goes through a wall {far:0} cm before its recorded end",null,At(share)));}
   });
  }
  // Large map surfaces near the played places that have no picture.
  void Surfaces()
  {
   if(scene is null||Flat){log.Skip("material",Flat?"the flat stand-in map is shown":"the map model was not loaded");return;}var plain=0;double least=100;
   foreach(var m in scene.Model.Children.OfType<GeometryModel3D>())
   {
    if(m.Geometry is not MeshGeometry3D mesh||m.Material is null)continue;var b=mesh.Bounds;if(Math.Max(b.SizeX,Math.Max(b.SizeY,b.SizeZ))<least||!Near(b))continue;log.Checked("material");
    if(Pictured(m.Material))continue;plain++;var name=scene.GpuSourceMaterialNames.TryGetValue(m.Material,out var n)?n:"unnamed surface";
    log.Once(new("material","needs eyes","exact",0,match.DurationMs,-1,"",name,null,null,1,0,$"drawn in one flat colour near x {b.X+b.SizeX/2:0} y {b.Y+b.SizeY/2:0} z {b.Z+b.SizeZ/2:0}; some game surfaces really have no picture"));
   }
   inventory["surfaces_without_picture"]=plain;
  }
  static bool Pictured(Material m)=>m switch{MaterialGroup g=>g.Children.Any(Pictured),DiffuseMaterial d=>d.Brush is ImageBrush,EmissiveMaterial e=>e.Brush is ImageBrush,SpecularMaterial s=>s.Brush is ImageBrush,_=>false};
  bool Near(Rect3D b){for(var x=(int)Math.Floor(b.X/100)-10;x<=(int)Math.Floor((b.X+b.SizeX)/100)+10;x+=2)for(var y=(int)Math.Floor(b.Y/100)-10;y<=(int)Math.Floor((b.Y+b.SizeY)/100)+10;y+=2)if(walked.Contains((x,y))||walked.Contains((x+1,y)))return true;return false;}

  // ---- pictures
  async Task Pictures()
  {
   if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");var rays=WorldRays.Current!;var shotsToTake=new List<MatchHealthSweep.Shot>();
   // A camera in front of a player with free room, or null when there is none.
   (CameraPose Pose,bool Clear)? Front(int p,long t)
   {
    if(match.Sample(p,t) is not {Alive:true} at)return null;var yaw=at.ViewYawDeg*Math.PI/180;var centre=at.NativeRootCm;var chest=centre+new Vector3D(0,0,30);var local=rays.Region(centre,600);
    var (reach,d)=new[]{40d,-40,75,-75,15,140,-140}.Select(side=>{var a=-yaw+side*Math.PI/180;var dir=new Vector3D(Math.Cos(a),Math.Sin(a),0);return(local.First(centre+new Vector3D(0,0,40),dir,400)??400,dir);}).OrderByDescending(x=>x.Item1).First();
    if(reach<90)return null;var eye=centre+d*Math.Min(270,reach-30)+new Vector3D(0,0,55);var line=chest-eye;var length=line.Length;line/=length;return(ThirdPersonAdsVerification.LookAt(eye,chest,60),local.First(eye,line,length-20)is null);
   }
   var plan=SweepPlan.Choose(moments,1);if(moments.Count>0)
   {
    // Look for room only at a sample of moments per target; every ray costs time.
    var pool=moments.Where(m=>m.Still&&!m.Blocked).GroupBy(m=>m.Targets[^1]).SelectMany(g=>{var list=g.ToArray();var step=Math.Max(1,list.Length/8);return list.Where((_,i)=>i%step==0).Take(8);}).Concat(moments.GroupBy(m=>m.Targets[^1]).SelectMany(g=>g.OrderBy(m=>m.Blocked).Take(3))).Distinct().Select(m=>Front(m.Player,m.TimeMs) is { } f?m with{Clear=f.Clear}:m with{Blocked=true}).ToArray();plan=SweepPlan.Choose(pool,100);
   }
   foreach(var m in plan.Moments)
   {
    var agent=Agent(m.Player);var what=m.Targets[^1].Split('/')[0].Trim().Replace("gun Ability_Melee_Base","knife",StringComparison.Ordinal);var name=$"{shotsToTake.Count+1:000}";var caption=$"{HealthRules.Clock(m.TimeMs)} #{m.Player} {agent}, {what}";
    if(Front(m.Player,m.TimeMs) is { } front)shotsToTake.Add(new(name+"-free","free",m.TimeMs,m.Player,agent,caption+", free camera",m.Targets,front.Pose,front.Clear));shotsToTake.Add(new(name+"-own","first person",m.TimeMs,m.Player,agent,caption+", first person",m.Targets,null,false));
   }
   foreach(var (path,(t,at)) in abilityMoments.OrderBy(a=>a.Key,StringComparer.Ordinal).Take(60)){
    // Far enough to see the whole thing: the drawn parts say how large it is and, for something in flight, where it is.
    var name=path.Split('/')[^1].Split('.')[0];var size=Rect3D.Empty;HealthWalk.Try(log,"size of an ability",t,()=>{foreach(var b in DrawnParts(name,t))size.Union(b);});
    var middle=size.IsEmpty||(size.Location-at).Length>20000?at+new Vector3D(0,0,40):new Point3D(size.X+size.SizeX/2,size.Y+size.SizeY/2,size.Z+size.SizeZ/2);var wide=size.IsEmpty?name.Contains("Smoke",StringComparison.Ordinal)?410:100:Math.Max(size.SizeX,Math.Max(size.SizeY,size.SizeZ))/2;var away=Math.Clamp(200+wide*2,250,2600);
    var eye=rays.Region(middle,away*1.4+200).ClearView(middle,away);shotsToTake.Add(new($"{shotsToTake.Count+1:000}-ability","free",t,-1,"",$"{HealthRules.Clock(t)} {name}",["ability "+name],ThirdPersonAdsVerification.LookAt(eye,middle,75),false));
   }
   foreach(var (name,(t,p)) in heldMoments.OrderBy(a=>a.Key,StringComparer.Ordinal).Take(40))shotsToTake.Add(new($"{shotsToTake.Count+1:000}-held","first person",t,p,Agent(p),$"{HealthRules.Clock(t)} #{p} {Agent(p)}, {name}, first person",["held "+name],null,false));
   var places=match.Events.Where(e=>e.Kind==MatchEventKind.SpikePlant&&e.Player>=0).Select(e=>match.Sample(e.Player,e.TimeMs)?.NativeRootCm).OfType<Point3D>().Concat(match.Players.Select(p=>match.Sample(p.Index,Math.Min(match.DurationMs,match.Rounds[0].StartMs+1000))?.NativeRootCm).OfType<Point3D>()).Concat(moments.Where((_,i)=>i%37==0).Select(m=>match.Sample(m.Player,m.TimeMs)?.NativeRootCm).OfType<Point3D>()).Where(p=>!match.IsOutsidePlayArea(p)).ToArray();
   foreach(var spot in SweepPlan.Spots(places,Flat?2:12,2000))
   {
    var eye=spot+new Vector3D(0,0,90);var local=rays.Region(eye,3000);var (_,far)=Enumerable.Range(0,16).Select(i=>{var a=i*Math.PI/8;var d=new Vector3D(Math.Cos(a),Math.Sin(a),0);return(local.First(eye,d,3000)??3000,d);}).OrderByDescending(x=>x.Item1).First();
    shotsToTake.Add(new($"{shotsToTake.Count+1:000}-map","free",match.Rounds[0].StartMs+500,-1,"",$"map near x {spot.X:0} y {spot.Y:0} z {spot.Z:0}",[$"map spot {shotsToTake.Count}"],ThirdPersonAdsVerification.LookAt(eye,eye+far*1000+new Vector3D(0,0,-120),90),false));
   }
   // The worst three of every rule that a picture can show: first the ones about a place or a whole body with its feet, then the player's own view.
   CameraPose From(Point3D target,double away,double fov)=>ThirdPersonAdsVerification.LookAt(rays.Region(target,away*1.4+200).ClearView(target,away),target,fov);
   static bool Whole(HealthFault f)=>f.Rule is "floating" or "underground" or "no-floor" or "misplaced" or "frozen" or "bind-pose" or "joint-scale";var faults=SweepPlan.Faults(log.Rows());
   foreach(var f in faults.Where(f=>f.Place is not null||Whole(f)))
   {
    CameraPose? camera=f.Place is { } place?From(place+new Vector3D(0,0,20),f.Rule is "corpse" or "map-floor"?330:500,70):match.Sample(f.Player,f.WorstMs) is { } at?From(at.NativeRootCm+new Vector3D(0,0,-20),340,65):null;if(camera is null)continue;
    shotsToTake.Add(new($"{shotsToTake.Count+1:000}-fault","free",f.WorstMs,f.Player,f.Agent,$"{HealthRules.Clock(f.WorstMs)}{(f.Player>=0?$" #{f.Player} {f.Agent}":"")}: {HealthRules.Titles[f.Rule]}, {f.Subject}",["fault"],camera,false,f));
   }
   foreach(var f in faults.Where(f=>f.Place is null&&!Whole(f)))
   {
    var own=f.Rule.StartsWith("pov-",StringComparison.Ordinal)||f.Rule is "sight" or "sight-line" or "sight-cover" or "arms-bind";if(own)shotsToTake.Add(new($"{shotsToTake.Count+1:000}-fault","first person",f.WorstMs,f.Player,f.Agent,$"{HealthRules.Clock(f.WorstMs)} #{f.Player} {f.Agent}: {f.Subject}",["fault"],null,false,f));
    else if(Front(f.Player,f.WorstMs) is { } front)shotsToTake.Add(new($"{shotsToTake.Count+1:000}-fault","free",f.WorstMs,f.Player,f.Agent,$"{HealthRules.Clock(f.WorstMs)} #{f.Player} {f.Agent}: {HealthRules.Titles[f.Rule]}",["fault"],front.Pose,false,f));
   }
   inventory["sweep"]=new{Targets=plan.Covered.Count+plan.Missing.Count,NotPictured=plan.Missing.Order(StringComparer.Ordinal).ToArray(),Pictures=shotsToTake.Count};Say($"{shotsToTake.Count} pictures planned");
   var gpu=new GpuReplayViewport(scene!);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
   Exception? broken=null;gpu.Failed+=e=>broken??=e;gpu.SetReplayFrame(clip.SeekWorld(match.Rounds[0].StartMs));viewer.Show();for(var tries=0;tries<400&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);var began=clock.Elapsed.TotalSeconds;var played=new PlayedArea(walked);
   try
   {
    pictures=await MatchHealthSweep.TakeAsync(gpu,clip,match,shotsToTake,Path.Combine(o.Output,"pictures"),log,Flat,(camera,t,p)=>
    {
     // The height somebody stood at near the camera; without one the rule cannot know where the ground is.
     var foot=p>=0&&match.Sample(p,t) is { } s?s.NativeRootCm.Z-100:floor?.Highest(camera.X,camera.Y,camera.Z,camera.Z-400)??double.NaN;return double.IsNaN(foot)?(_,_)=>false:MatchHealthSweep.Ground(camera,foot,played.Has);
    },()=>broken is not null?"the graphics card view stopped":clock.Elapsed.TotalSeconds-began>1500?"the time for pictures was over":null,Say);await Task.Delay(50);if(broken is { } e)HealthWalk.Try(log,"pictures",0,()=>System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e));
    foreach(var shot in shotsToTake.Where(s=>s.Fault is not null))log.Replace(shot.Fault!.Rule,f=>f==shot.Fault&&pictures.Pictures.Any(x=>x.Name==shot.Name)?f with{Picture="pictures/"+shot.Name+".png"}:null);
   }
   finally{gpu.Stop();viewer.Close();}
   foreach(var f in pictures?.Failed??[])cut.Add("picture "+f);
  }

  // ---- what follows from something else, and the two reports
  void MarkFollowing()
  {
   var grey=match.Players.Where(p=>bodies?.BodySource(p.AgentCodename) is "grey stand-in" or "missing").Select(p=>p.Index).ToHashSet();
   foreach(var rule in new[]{"bind-pose","frozen","right-hand","support-hand","barrel","muzzle"})log.Replace(rule,f=>grey.Contains(f.Player)?f with{Certainty="follows from body-asset"}:null);
   if(weapons is null)log.Replace("equip",f=>f with{Certainty="follows from layer"});
  }
  void Report()
  {
   var rows=log.Rows();var results=log.Results();int? Round(long t)=>match.RoundAt(t)?.Number;
   var measured=new{HitCarriedByDrawnBoneCm=Stats(hitDistances),FloorGapCm=Stats(floors.Gaps.Select(Math.Abs)),WalkedCells=floors.WalkedCells,CellsWithoutFloor=floors.EmptyCells,PerRule=log.Measured.ToDictionary(m=>m.Key,m=>Stats(m.Value))};
   var json=new{Schema="mvm-match-health-1",Replay=pack.ReplaySha256[..8],pack.Build,Map=map!.Name,MapSource=inventory["map"],DurationMs=match.DurationMs,Rounds=match.Rounds.Count,App=ProjectSession.Hash(typeof(MatchHealthAudit).Assembly.Location)[..16],
    Limits=HealthLimits.All,Inventory=inventory,Measured=measured,Rules=results,Parity=parity,Faults=rows.Select(f=>new{f.Rule,f.Severity,f.Certainty,f.StartMs,f.EndMs,Time=HealthRules.Clock(f.StartMs),Round=Round(f.StartMs),f.Player,f.Agent,f.Subject,f.Value,f.Limit,f.Samples,f.WorstMs,f.Evidence,f.Picture}),
    Pictures=pictures,Cut=cut,Stages=stages,Seconds=Math.Round(clock.Elapsed.TotalSeconds,1),PeakMemoryGB=Math.Round(peak,2),NotDetectable=notDetectable};
   File.WriteAllText(Path.Combine(o.Output,"health.json"),JsonSerializer.Serialize(json,new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
   File.WriteAllText(Path.Combine(o.Output,"health.txt"),MatchHealthText.Write($"{map.Name}, {pack.Build}, {match.Players.Count} players, {match.Rounds.Count} rounds, {HealthRules.Clock(match.DurationMs)}",rows,results,parity,cut,notDetectable,Round));File.Delete(Path.Combine(o.Output,"progress.txt"));
  }
  static object? Stats(IEnumerable<double> values){var v=values.Where(double.IsFinite).ToArray();return v.Length==0?null:new{Count=v.Length,P01=Math.Round(HealthRules.Percentile(v,.01),2),Median=Math.Round(HealthRules.Median(v),2),P90=Math.Round(HealthRules.Percentile(v,.9),2),P99=Math.Round(HealthRules.Percentile(v,.99),2),Largest=Math.Round(v.Max(),2)};}
 }
 static readonly string[] notDetectable=
 ["whether colours, light and materials look like the game","whether an effect has the right shape, only that something is drawn","which movement phase the game showed, only that a movement plays","the timing of sounds against the picture","anything the replay itself does not record"];
}

// The report for people: worst first, plain words, times as minutes and seconds.
static class MatchHealthText
{
 static string Heading(string severity)=>severity switch{"blocks"=>"The match cannot be shown","wrong"=>"Shown wrongly","missing"=>"Missing","fallback"=>"Shown with a stand-in",_=>"Please look at this"};
 internal static string Write(string title,IReadOnlyList<HealthFault> rows,IReadOnlyList<HealthRuleResult> rules,IReadOnlyList<HealthParity> parity,IReadOnlyList<string> cut,IReadOnlyList<string> blind,Func<long,int?> round)
 {
  var t=new StringBuilder();string N(double? v)=>v is { } x?x.ToString(Math.Abs(x)<10?"0.##":"0",CultureInfo.InvariantCulture):"";
  t.AppendLine(title);t.AppendLine();foreach(var g in rows.GroupBy(r=>r.Severity).OrderBy(g=>HealthLog.Rank(g.Key)))t.AppendLine($"{Heading(g.Key)}: {g.Count()}");if(rows.Count==0)t.AppendLine("Nothing was found.");
  foreach(var g in rows.GroupBy(r=>r.Severity).OrderBy(g=>HealthLog.Rank(g.Key)))
  {
   t.AppendLine();t.AppendLine(Heading(g.Key).ToUpperInvariant());
   foreach(var rule in g.GroupBy(r=>r.Rule))
   {
    var total=rules.First(r=>r.Name==rule.Key).Faults;t.AppendLine();t.AppendLine($"{HealthRules.Titles[rule.Key]} ({total})");
    foreach(var f in rule.Take(25))
    {
     var whole=f.StartMs==0&&f.WorstMs==0;var when=whole?"whole match":HealthRules.Clock(f.WorstMs)+(round(f.WorstMs) is { } r?$", round {r}":"");var who=f.Player>=0?$", #{f.Player} {f.Agent}":f.Agent.Length>0?", "+f.Agent:"";
     t.AppendLine($"  {when}{who}: {f.Subject}. {f.Evidence}{(f.Samples>1?$" ({f.Samples} times)":"")}{(f.Certainty.StartsWith("follows",StringComparison.Ordinal)?" ["+f.Certainty+"]":"")}{(f.Picture is null?"":" ["+f.Picture+"]")}");
    }
    if(rule.Count()>25)t.AppendLine($"  and {rule.Count()-25} more in health.json");
   }
  }
  t.AppendLine();t.AppendLine("SHOWN AGAINST RECORDED");foreach(var p in parity)t.AppendLine($"  {p.What}: {(p.Checked==0?"not compared":$"{p.Equal} of {p.Checked} equal"+(p.LargestDifference is { } d?$", largest difference {(d>1e300?"no counterpart":N(d)+" "+p.Unit)}{(p.LargestMs>=0?" at "+HealthRules.Clock(p.LargestMs):"")}":""))}{(p.Note.Length>0?" ("+p.Note+")":"")}");
  t.AppendLine();t.AppendLine("LOOKED AT AND FINE");foreach(var r in rules.Where(r=>r.Status=="no fault found"))t.AppendLine($"  {r.Title}: {r.Checked} looked at");
  t.AppendLine();t.AppendLine("NOT CHECKED");foreach(var r in rules.Where(r=>r.Status=="not checked"))t.AppendLine($"  {r.Title}: {string.Join("; ",r.SkippedWhy.Keys)}");foreach(var c in cut)t.AppendLine("  "+c);
  t.AppendLine();t.AppendLine("This check cannot see:");foreach(var b in blind)t.AppendLine("  "+b);return t.ToString();
 }
}
