using System.Text.Json;
namespace ValorantMvm;
public sealed record ReplayFrame(long TimeMs,CameraPose Camera,int Magazine,int Reserve,bool BoltPresent,bool ShotOccurred,string MotionEvidence);
public sealed class ReplayClip
{
 public const string ExpectedClipSha256="735f23baa50c76bc9c2ac717b52a3b37b87cee61db8f7c6be1c031932c17618d";
 public const string ExpectedReplaySha256="a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c";
 public const string ExpectedSceneSha256="2c2bfdfa151eea1b1208bac9ec0e57436857ae30b8989dea76cde891a2013531";
 public const string ExpectedAnimationSha256="d5865b0fe5c9dd31ee1d4337011ee20c09a96a67212c4a0eeb5a2c23cede86a5";
 public string AnimationDataPath=>Path.Combine(Path.GetDirectoryName(ScenePath)!,"compact-fire-asset-poses.bin");
 public long ShotTimeMs=>events.Single(e=>e.Kind=="shot"&&e.Value==1).Time;
 sealed record Motion(long Time,uint Tick,int Segment,CameraPose Pose);
 sealed record StateEvent(long Time,string Kind,int Value);
 readonly Motion[] motion;readonly StateEvent[] events;
 public long StartMs=>motion[0].Time;public long EndMs=>motion[^1].Time;
 public string SourceFile {get;}public string ScopeNote {get;}public string ScenePath {get;}public int SampleCount=>motion.Length;
 ReplayClip(Motion[] m,StateEvent[] e,string file,string note,string scene){motion=m;events=e;SourceFile=file;ScopeNote=note;ScenePath=scene;}
 public static string DataDirectory=>Path.Combine(AppContext.BaseDirectory,"playback-data");
 public static async Task<ReplayClip> OpenReplayAsync(string replay,string? directory=null)
 {
  directory??=DataDirectory;return await Task.Run(()=>
  {
   using(var source=new FileStream(replay,FileMode.Open,FileAccess.Read,FileShare.Read)){if(source.Length!=31084418)throw new InvalidDataException("This replay has no validated playback slice. Open the supplied owned replay.");}
   if(ProjectSession.Hash(replay)!=ExpectedReplaySha256)throw new InvalidDataException("This replay has no validated playback slice. This build supports only the supplied owned replay, 00:48.005-00:53.998.");return Load(directory);
  });
 }
 public static ReplayClip Load(string directory)
 {
  var file=Path.Combine(directory,"owned-replay-clip.json");using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(file,ExpectedClipSha256,1024*1024));var d=json.RootElement;
  if(d.GetProperty("SchemaVersion").GetInt32()!=1||d.GetProperty("SourceSha256").GetString()!=ExpectedReplaySha256||d.GetProperty("Build").GetString()!="++Ares-Core+release-13.08"||d.GetProperty("SourceActorGuid").GetInt32()!=1510||d.GetProperty("CompleteReplay").GetBoolean())throw new InvalidDataException("Validated replay slice identity is unsupported.");
  var scene=Path.Combine(directory,"B Site Replay Slice.glb");if(ProjectSession.Hash(scene)!=ExpectedSceneSha256)throw new InvalidDataException("The local replay scene changed. Restore this development build's playback-data folder.");
  var eye=d.GetProperty("EyeOffsetCm").GetDouble();var fov=d.GetProperty("HorizontalFov").GetDouble();var samples=new List<Motion>();long previous=-1;uint tick=0;var segment=-1;
  foreach(var s in d.GetProperty("Samples").EnumerateArray())
  {
   var t=s.GetProperty("TimeMs").GetInt64();var nextTick=s.GetProperty("ServerTick").GetUInt32();var nextSegment=s.GetProperty("Segment").GetInt32();var p=s.GetProperty("PositionCm").EnumerateArray().Select(x=>x.GetDouble()).ToArray();
   if(samples.Count>=4096||t<=previous||p.Length!=3||!s.GetProperty("Active").GetBoolean()||(previous>=0&&(t-previous>250||nextTick<=tick||nextSegment!=segment)))throw new InvalidDataException("Replay movement has an unsupported gap or lifecycle boundary.");
   var pose=new CameraPose(p[0],-p[1],p[2]+eye,CameraMath.Wrap(90+s.GetProperty("Yaw").GetDouble()),CameraMath.Wrap(s.GetProperty("Pitch").GetDouble()),0,fov);CameraMath.ValidatePose(pose);samples.Add(new(t,nextTick,nextSegment,pose));previous=t;tick=nextTick;segment=nextSegment;
  }
  if(samples.Count!=768||samples[0].Time!=48005||samples[^1].Time!=53998)throw new InvalidDataException("Replay movement coverage changed.");
  var state=new List<StateEvent>();long eventTime=-1;foreach(var e in d.GetProperty("Events").EnumerateArray())
  {var t=e.GetProperty("TimeMs").GetInt64();var kind=e.GetProperty("Kind").GetString()!;var value=e.GetProperty("Value").GetInt32();if(t<eventTime||t<0||t>samples[^1].Time||kind is not ("magazine" or "reserve" or "bolt" or "shot")||value<0||value>1000)throw new InvalidDataException("Replay state event is unsupported.");state.Add(new(t,kind,value));eventTime=t;}
  return new(samples.ToArray(),state.ToArray(),d.GetProperty("SourceFile").GetString()!,d.GetProperty("ScopeNote").GetString()!,scene);
 }
 public ReplayFrame Seek(long time)
 {
  if(time<StartMs||time>EndMs)throw new InvalidDataException("Replay time is outside the validated 00:48.005-00:53.998 slice.");var lo=0;var hi=motion.Length;
  while(lo<hi){var mid=lo+(hi-lo)/2;if(motion[mid].Time<time)lo=mid+1;else hi=mid;}
  CameraPose pose;string evidence;
  if(motion[lo].Time==time){pose=motion[lo].Pose;evidence="observed";}
  else{var a=motion[lo-1];var b=motion[lo];var alpha=(double)(time-a.Time)/(b.Time-a.Time);double L(double x,double y)=>x+(y-x)*alpha;double A(double x,double y)=>CameraMath.Wrap(x+CameraMath.Wrap(y-x)*alpha);pose=new(L(a.Pose.X,b.Pose.X),L(a.Pose.Y,b.Pose.Y),L(a.Pose.Z,b.Pose.Z),A(a.Pose.Yaw,b.Pose.Yaw),A(a.Pose.Pitch,b.Pose.Pitch),0,a.Pose.Fov);evidence="interpolated recorded movement";}
  var magazine=-1;var reserve=-1;var bolt=false;var shot=false;foreach(var e in events){if(e.Time>time)break;switch(e.Kind){case "magazine":magazine=e.Value;break;case "reserve":reserve=e.Value;break;case "bolt":bolt=e.Value==1;break;case "shot":shot=e.Value==1;break;}}
  if(magazine<0||reserve<0)throw new InvalidDataException("Replay ammo baseline is missing.");return new(time,pose,magazine,reserve,bolt,shot,evidence);
 }
 public CameraShot CameraEnvelope()
 {
  CameraKey Key(long t){var p=Seek(t).Camera;return new(){TimeMs=t,X=p.X,Y=p.Y,Z=p.Z,Yaw=p.Yaw,Pitch=p.Pitch,Roll=p.Roll,Fov=p.Fov,Cut=false};}
  return new(){DemoId=ExpectedReplaySha256,Name="Owned replay POV - 00:48.005 to 00:53.998",Keys=[Key(StartMs),Key(EndMs)]};
 }
}
