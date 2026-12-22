using System.Text.Json;
namespace ValorantMvm;
public sealed record ReplayFrame(long TimeMs,CameraPose Camera,int Magazine,int Reserve,bool BoltPresent,bool ShotOccurred,string MotionEvidence,
 string Equipment="CompactRogue",string AnimationRule="strict_segmented",string AnimationConfidence="source_inferred",bool Reconstructed=false,
 bool FirstPersonWeapon=true,PovKind Pov=PovKind.CameraAndWeapon,int Player=-1,int PovCharacterGuid=-1)
{
 public CameraPose? RecordedPovCamera {get;init;}
 internal ActorView? ActorView {get;init;}
 // Sub-millisecond timestamp for motion-blur subframes and high-FPS resampling; null keeps exact integer TimeMs.
 internal double? ExactTimeMs {get;init;}
 internal double SampleTimeMs=>ExactTimeMs??TimeMs;
 // Cinematic appearance only; recorded inventory, ammunition and cosmetic observations are unchanged.
 public string? AuthoredCosmeticKey {get;init;}
 // The project's skin choices for held third-person weapons. Compared by reference, so a changed choice is a different frame; null = recorded.
 internal IReadOnlyList<CineSkinOverride>? WorldSkins {get;init;}
 // Smooth View only: the unsmoothed presented camera, whose screen centre is where the player recorded aiming (null = not smoothed).
 public CameraPose? AimCamera {get;init;}
 // POV feel only (PovFeel.cs): the authored viewmodel transform, weapon FOV and reconstructed-kick scale for every renderer (null = native).
 public PovFeelFrame? Feel {get;init;}
 // A remotely possessed camera retains player identity for inventory/team state,
 // while the original player's body remains visible from that remote camera.
 public int PovBodyGuid=>HavenSovaMotion.IsDronePov(this)?-1:PovCharacterGuid;
 public bool IsOwnPovOf(uint characterGuid)=>PovBodyGuid>0&&(uint)PovBodyGuid==characterGuid;
 // The recorded player an outside camera follows (StudioPlayerView.cs): their body, gun and shots stay in the picture; -1 = none.
 internal int FollowedGuid {get;init;}=-1;
 // The project's hidden players (PlayerVisibility.cs); null = everyone visible, the frame renders exactly as before.
 internal HiddenPlayers? Hidden {get;init;}
 // A POV frame keeps the player it looks through (the camera chose them); every other hidden player is out of the frame.
 internal bool HidesGuid(int characterGuid)=>Hidden is { } h&&characterGuid>0&&h.Guids.Contains(characterGuid)&&characterGuid!=KeptGuid;
 internal int KeptGuid=>Pov!=PovKind.None?PovCharacterGuid:FollowedGuid;
 internal bool HidesPlayer(int player)=>Hidden is { } h&&player>=0&&h.Indexes.Contains(player)&&!(KeptGuid>0&&h.GuidOf(player)==KeptGuid);
 // The recorded gunfire this frame draws: without hidden shooters (the POV player's own shots stay).
 internal ShotEvents Shots(ShotEvents source)=>Hidden is { } h?h.Shots(source,KeptGuid):source;
}
public sealed record ReplaySegment(long StartMs,long EndMs);
public sealed class ReplayClip
{
 public const string ExpectedClipSha256="421f1333960131305191f255bb10fd3cfbc0d03a45b69ad5abe605814db78309";
 public const string ExpectedReconstructedClipSha256="74f5979b9037f80ba10b87cd731e738e71684c9645a29d37cee4a1c1387006f5";
 public const string ExpectedReplaySha256="a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c";
 public const string ExpectedSceneSha256="222fe9712f0f1b5820870714ad460909189926579a5b085a092ee284cd50d15c";
 public const string ExpectedAnimationSha256="d5865b0fe5c9dd31ee1d4337011ee20c09a96a67212c4a0eeb5a2c23cede86a5";
 public string AnimationDataPath=>Path.Combine(Path.GetDirectoryName(ScenePath)!,"compact-fire-asset-poses.bin");
 public long ShotTimeMs=>ShotTimesMs[0];
 public IReadOnlyList<long> ShotTimesMs=>events.Where(e=>e.Kind=="shot"&&e.Value==1&&e.WeaponGuid is 3446 or 13032).Select(e=>e.Time).ToArray();
 public IReadOnlyList<long> AkShotTimesMs=>events.Where(e=>e.Kind=="shot"&&e.Value==1&&e.WeaponGuid is 7746 or 17208 or 23396).Select(e=>e.Time).ToArray();
 sealed record Motion(long Time,uint Tick,int Segment,CameraPose Pose);
 sealed record StateEvent(long Time,string Kind,int Value,int WeaponGuid);
 readonly Motion[] motion;readonly StateEvent[] events;readonly ReplaySegment[] segments;
 public bool IsReconstructed {get;}
 public IReadOnlyList<ReplaySegment> SupportedSegments=>segments;
 public long StartMs=>motion[0].Time;public long EndMs=>motion[^1].Time;
 public string SourceFile {get;}public string ScopeNote {get;}public string ScenePath {get;}public int SampleCount=>motion.Length;
 ReplayClip(Motion[] m,StateEvent[] e,ReplaySegment[] windows,string file,string note,string scene,bool reconstructed=false){motion=m;events=e;segments=windows;SourceFile=file;ScopeNote=note;ScenePath=scene;IsReconstructed=reconstructed;}
 public static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"playback-data");
 // Replays other than the first have no owned first-person clip: no validated weapon windows, no motion samples, no ammo state.
 // SeekWorld/SeekPov then answer from MatchData only (camera-only POV, reconstructed 1P arms where the agent pack has them).
 internal bool HasWeaponClip=>motion.Length>0;
 internal static ReplayClip MatchOnly(MapPack map,string note)=>new([],[],[],"",note,map.ScenePath);
 public static async Task<ReplayClip> OpenReplayAsync(string replay,string? directory=null)
 {
  directory??=DataDirectory;return await Task.Run(()=>
  {
   using(var source=new FileStream(replay,FileMode.Open,FileAccess.Read,FileShare.Read)){if(source.Length!=31084418)throw new InvalidDataException("This replay has no validated playback slice. Open the supplied owned replay.");}
   if(ProjectSession.Hash(replay)!=ExpectedReplaySha256)throw new InvalidDataException("This replay has no validated playback windows. This build supports only the supplied owned replay.");return Load(directory);
  });
 }
 public static async Task<ReplayClip> OpenReconstructedAsync(string replay,string? directory=null)
 {
  directory??=DataDirectory;return await Task.Run(()=>
  {
   using(var source=new FileStream(replay,FileMode.Open,FileAccess.Read,FileShare.Read))
    if(source.Length!=31084418)throw new InvalidDataException("This replay has no validated reconstruction input.");
   if(ProjectSession.Hash(replay)!=ExpectedReplaySha256)throw new InvalidDataException("This reconstruction supports only the supplied owned replay.");
   return Load(directory,true);
  });
 }
 public static ReplayClip Load(string directory,bool reconstructed=false)
 {
  var file=Path.Combine(directory,reconstructed?"owned-replay-reconstructed-clip.json":"owned-replay-clip.json");using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(file,reconstructed?ExpectedReconstructedClipSha256:ExpectedClipSha256,5*1024*1024));var d=json.RootElement;
  if(d.GetProperty("SchemaVersion").GetInt32()!=(reconstructed?2:1)||d.GetProperty("SourceSha256").GetString()!=ExpectedReplaySha256||d.GetProperty("Build").GetString()!="++Ares-Core+release-13.08"||d.GetProperty("SourceActorGuid").GetInt32()!=1510||d.GetProperty("CompleteReplay").GetBoolean()||(reconstructed&&d.GetProperty("ReconstructionMode").GetString()!="reconstructed_animation_preview"))throw new InvalidDataException("Validated replay slice identity is unsupported.");
  if(reconstructed)ReconstructionRules.VerifyManifest(d);
  var windows=d.GetProperty("SupportedSegments").EnumerateArray().Select(s=>new ReplaySegment(s.GetProperty("StartMs").GetInt64(),s.GetProperty("EndMs").GetInt64())).ToArray();
  if(reconstructed?windows.Length!=1||windows[0]!=new ReplaySegment(46927,80987):windows.Length!=16||windows[0]!=new ReplaySegment(46927,54701)||windows[4]!=new ReplaySegment(458759,470228)||windows[7]!=new ReplaySegment(519311,530097)||windows[11]!=new ReplaySegment(667211,695527)||windows[12]!=new ReplaySegment(800139,807166)||windows[13]!=new ReplaySegment(859826,870500)||windows[14]!=new ReplaySegment(980914,992313)||windows[15]!=new ReplaySegment(1000134,1006827)||windows.Where((window,i)=>window.StartMs<0||window.EndMs<window.StartMs||(i>0&&window.StartMs<=windows[i-1].EndMs)).Any()||!d.GetProperty("SupportedWeaponGuids").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{3446,7746,13032,14528,17208,18858,23396})||d.GetProperty("SupportedWeaponClass").GetString()!="/Game/Equippables/Guns/Sidearms/Compact/CompactPistol"||d.GetProperty("AdditionalWeaponClass").GetString()!="/Game/Equippables/Guns/Sidearms/BasePistol/BasePistol"||!d.GetProperty("AdditionalWeaponGuids").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{14528,18858})||d.GetProperty("AkWeaponClass").GetString()!="/Game/Equippables/Guns/Rifles/AK/AssaultRifle_AK"||!d.GetProperty("AkWeaponGuids").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual(new[]{7746,17208,23396}))throw new InvalidDataException("Replay class gate or segment boundaries changed.");
  var scene=Path.Combine(directory,"B Site Replay Slice.glb");if(ProjectSession.Hash(scene)!=ExpectedSceneSha256)throw new InvalidDataException("The local replay scene changed. Restore this development build's playback-data folder.");
  var eye=d.GetProperty("EyeOffsetCm").GetDouble();var fov=d.GetProperty("HorizontalFov").GetDouble();var samples=new List<Motion>();long previous=-1;uint tick=0;var segment=-1;
  foreach(var s in d.GetProperty("Samples").EnumerateArray())
  {
   var t=s.GetProperty("TimeMs").GetInt64();var nextTick=s.GetProperty("ServerTick").GetUInt32();var nextSegment=s.GetProperty("Segment").GetInt32();var p=s.GetProperty("PositionCm").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
   var inside=nextSegment>=1&&nextSegment<=windows.Length&&t>=windows[nextSegment-1].StartMs&&t<=windows[nextSegment-1].EndMs;
   var sameSegment=nextSegment==segment;
   if(samples.Count>=30000||t<=previous||p.Length!=3||!inside||!s.GetProperty("Active").GetBoolean()||
      (previous>=0&&(sameSegment?(t-previous>20||nextTick<=tick):(nextSegment!=segment+1||t!=windows[nextSegment-1].StartMs||previous!=windows[segment-1].EndMs))))
      throw new InvalidDataException("Replay movement has an unsupported gap or lifecycle boundary.");
   var pose=new CameraPose(p[0],-p[1],p[2]+eye,CameraMath.Wrap(90+s.GetProperty("Yaw").GetDouble()),CameraMath.Wrap(s.GetProperty("Pitch").GetDouble()),0,fov);CameraMath.ValidatePose(pose);samples.Add(new(t,nextTick,nextSegment,pose));previous=t;tick=nextTick;segment=nextSegment;
  }
  if(samples.Count!=(reconstructed?4355:22420)||samples[0].Time!=46927||samples[^1].Time!=(reconstructed?80987:1006827)||samples.Count(s=>s.Segment==1)!=(reconstructed?4355:996)||(!reconstructed&&windows.Where((window,i)=>samples.Count(s=>s.Segment==i+1)<2||samples.First(s=>s.Segment==i+1).Time!=window.StartMs||samples.Last(s=>s.Segment==i+1).Time!=window.EndMs).Any()))throw new InvalidDataException("Replay movement coverage changed.");
  var state=new List<StateEvent>();long eventTime=-1;foreach(var e in d.GetProperty("Events").EnumerateArray())
  {var t=e.GetProperty("TimeMs").GetInt64();var kind=e.GetProperty("Kind").GetString()!;var value=e.GetProperty("Value").GetInt32();var guid=e.TryGetProperty("ObjectGuid",out var actor)?actor.GetInt32():0;if(t<eventTime||t<0||t>samples[^1].Time||kind is not ("magazine" or "reserve" or "bolt" or "shot")||value<0||value>1000)throw new InvalidDataException("Replay state event is unsupported.");state.Add(new(t,kind,value,guid));eventTime=t;}
  if(!state.Where(e=>e.Kind=="shot"&&e.WeaponGuid is 3446 or 13032).Select(e=>e.Time).SequenceEqual(reconstructed?new long[]{50841,71997,72357,79602,79891,80305}:new long[]{50841,71997,72357,79602,79891,80305,83474,606010,606417})||(!reconstructed&&!state.Where(e=>e.Kind=="shot"&&e.WeaponGuid is 7746 or 17208 or 23396).Select(e=>e.Time).SequenceEqual(new long[]{462783,462885,521194,521538,525060,525303,528265,1005306,1005603,1005705})))throw new InvalidDataException("Observed class-scoped shots changed.");
  return new(samples.ToArray(),state.ToArray(),windows,d.GetProperty("SourceFile").GetString()!,d.GetProperty("ScopeNote").GetString()!,scene,reconstructed);
 }
 public ReplaySegment? SegmentAt(long time)=>segments.FirstOrDefault(s=>time>=s.StartMs&&time<=s.EndMs);
 public long? NextSegmentStart(long time)=>segments.FirstOrDefault(s=>s.StartMs>time)?.StartMs;
 public long SegmentEndFor(long time)=>SegmentAt(time)?.EndMs??throw new InvalidDataException("Replay time is in an unsupported equipment/effect interval.");
 public long AdvanceSupported(long start,long elapsedMs)
 {
  if(elapsedMs<0)throw new ArgumentOutOfRangeException(nameof(elapsedMs));
  var index=Array.FindIndex(segments,s=>start>=s.StartMs&&start<=s.EndMs);
  if(index<0)throw new InvalidDataException("Playback start is outside source-gated windows.");
  var time=start;
  while(true)
  {
   var remaining=segments[index].EndMs-time;
   if(elapsedMs<=remaining)return time+elapsedMs;
   if(index==segments.Length-1)return segments[index].EndMs;
   elapsedMs-=remaining+1;
   time=segments[++index].StartMs;
   if(elapsedMs==0)return time;
  }
 }
 // The recorded camera at a time inside a validated window (Seek's pose without its state scan). Smooth View reads the same samples.
 internal (CameraPose Pose,string Evidence) MotionPose(long time)
 {
  var lo=0;var hi=motion.Length;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(motion[mid].Time<time)lo=mid+1;else hi=mid;}
  if(motion[lo].Time==time)return(motion[lo].Pose,"observed");
  var a=motion[lo-1];var b=motion[lo];var alpha=(double)(time-a.Time)/(b.Time-a.Time);double L(double x,double y)=>x+(y-x)*alpha;double A(double x,double y)=>CameraMath.Wrap(x+CameraMath.Wrap(y-x)*alpha);
  return(new(L(a.Pose.X,b.Pose.X),L(a.Pose.Y,b.Pose.Y),L(a.Pose.Z,b.Pose.Z),A(a.Pose.Yaw,b.Pose.Yaw),A(a.Pose.Pitch,b.Pose.Pitch),0,a.Pose.Fov),"interpolated recorded movement");
 }
 // Recorded sample times inside [startMs, endMs] (inclusive), ascending.
 internal IEnumerable<long> MotionTimes(long startMs,long endMs){var lo=0;var hi=motion.Length;while(lo<hi){var mid=lo+(hi-lo)/2;if(motion[mid].Time<startMs)lo=mid+1;else hi=mid;}for(var i=lo;i<motion.Length&&motion[i].Time<=endMs;i++)yield return motion[i].Time;}
 public ReplayFrame Seek(long time)
 {
  if(SegmentAt(time) is null)throw new InvalidDataException(IsReconstructed?"No observed movement at this replay time. Reconstruction is limited to 46.927-80.987 s.":"Replay time is in an unsupported equipment/effect or movement-gap interval. Use Next supported for a validated Compact window.");
  var (pose,evidence)=MotionPose(time);
  var magazine=-1;var reserve=-1;var bolt=false;var shot=false;foreach(var e in events){if(e.Time>time)break;switch(e.Kind){case "magazine":magazine=e.Value;break;case "reserve":reserve=e.Value;break;case "bolt":bolt=e.Value==1;break;case "shot":shot=e.Value==1&&time<e.Time+350;break;}}
  if(magazine<0||reserve<0)throw new InvalidDataException("Replay ammo baseline is missing.");
  var selection=IsReconstructed?ReconstructionRules.At(time):null;
  var segmentNumber=Array.FindIndex(segments,s=>time>=s.StartMs&&time<=s.EndMs)+1;
  var equipment=segmentNumber switch{5 or 6 or 7 or 8 or 13 or 15 or 16=>"AK (cosmetic unverified)",12 or 14=>"BasePistol (cosmetic unverified)",9 or 10 or 11=>"Compact (cosmetic unverified)",_=>"CompactRogue"};
  return new(time,pose,magazine,reserve,bolt,shot,evidence,selection?.Equipment??equipment,selection?.Rule??(IsReconstructed?"compact_source_inferred":"strict_segmented"),selection?.Confidence??(IsReconstructed?"medium":"source_inferred"),IsReconstructed);
 }
 // Whole-match lookups (Seek above stays the strict 16-window weapon path). Neither invents ammo (-1 = unknown) or a weapon layer.
 bool BoltAt(long time){var bolt=false;foreach(var e in events){if(e.Time>time)break;if(e.Kind=="bolt")bolt=e.Value==1;}return bolt;}
 // Any time 0..DurationMs: the recording player's recorded POV camera when valid, else the last valid one (held); no first-person weapon.
 public ReplayFrame SeekWorld(long timeMs)=>SeekWorld(MatchData.LoadBundled(),timeMs);
 internal ReplayFrame SeekWorld(MatchData match,long timeMs)
 {
  if(timeMs<0||timeMs>match.DurationMs)throw new ArgumentOutOfRangeException(nameof(timeMs),"Replay time must be within the match (0-"+match.DurationMs+" ms).");
  // No named recording player (a pack may leave it unset): the world lookup follows player 0's recorded POV instead.
  var (pose,live)=match.PovCameraOrLastValid(match.RecordingPlayer>=0?match.RecordingPlayer:0,timeMs,motion.Length>0?motion[0].Pose.Fov:match.PovHorizontalFov);
  return new(timeMs,pose,-1,-1,BoltAt(timeMs),false,live?"recorded POV camera (world lookup, no first-person weapon)":"held last recorded POV camera (recording player dead or without samples here)",
   "not shown (world lookup)","world_lookup","not_applicable",false,false,PovKind.None,-1);
 }
 // The selected player's recorded POV. Weapon layer only for the recording player inside a validated window (identical to Seek there).
 // Every SeekPov frame names its player's pawn (PovCharacterGuid) so renderers can leave that body out.
 public ReplayFrame SeekPov(MatchData m,int player,long timeMs,double fov)
 {
  if(timeMs<0||timeMs>m.DurationMs)throw new ArgumentOutOfRangeException(nameof(timeMs),"Replay time must be within the match (0-"+m.DurationMs+" ms).");
  var kind=m.PovKindAt(player,timeMs);var guid=m.Players[player].CharacterGuid;
  if(kind==PovKind.CameraAndWeapon&&player==m.RecordingPlayer&&SegmentAt(timeMs) is not null){var f=Seek(timeMs);return f with{Camera=f.Camera with{Fov=fov},FirstPersonWeapon=true,Pov=PovKind.CameraAndWeapon,Player=player,PovCharacterGuid=guid};}
  if(kind!=PovKind.None&&m.PovCamera(player,timeMs,fov) is { } camera)
  {
   var equipment=m.EquipmentAt(player,timeMs) is { } name?name+" (cosmetic unverified)":"unknown";
   var evidence="recorded POV camera only (first-person weapon not rebuilt)"+(m.PossessedPawnAt(player,timeMs) is { } pawn?$"; player state controls pawn #{pawn}, the idle body's camera is shown":"")
    +(m.IsOutsidePlayArea(new(camera.X,camera.Y,camera.Z))?"; recorded position is off the map (outside the play area, e.g. an ultimate arena); the world does not show it":"");
   return new(timeMs,camera,-1,-1,BoltAt(timeMs),m.ShotWithin(player,timeMs),evidence,equipment,"pov_camera_only","recorded_camera",false,false,PovKind.CameraOnly,player,guid);
  }
  var (held,_)=m.PovCameraOrLastValid(player,timeMs,fov);
  return new(timeMs,held,-1,-1,BoltAt(timeMs),false,"no POV here (dead / between rounds); holding the last recorded POV camera","unknown","no_pov","not_applicable",false,false,PovKind.None,player,guid);
 }
 public CameraShot CameraEnvelope()
 {
  CameraKey Key(long t,bool cut=false){var p=Seek(t).Camera;return new(){TimeMs=t,X=p.X,Y=p.Y,Z=p.Z,Yaw=p.Yaw,Pitch=p.Pitch,Roll=p.Roll,Fov=p.Fov,Cut=cut};}
  return IsReconstructed
   ?new(){DemoId=ExpectedReplaySha256,Name="RECONSTRUCTED ANIMATION PREVIEW - 46.927-80.987",Keys=[Key(StartMs),Key(EndMs)]}
   :new(){DemoId=ExpectedReplaySha256,Name="Owned POV - source-gated Compact, BasePistol and AK windows",Keys=segments.SelectMany((segment,index)=>new[]{Key(segment.StartMs,index>0),Key(segment.EndMs)}).ToList()};
 }
}
