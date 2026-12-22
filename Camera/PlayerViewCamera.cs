using System.Text.Json.Serialization;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

enum PlayerView{FirstPerson,Follow,Wide}
// Where an outside camera stands, measured from the player's eyes: behind, above and to the right, and turned around them.
sealed record PlayerViewOffsets(double DistanceCm,double HeightCm,double SideCm,double AngleDeg)
{
 internal static readonly PlayerViewOffsets Follow=new(300,45,50,0),Wide=new(820,270,0,-35);
 internal static PlayerViewOffsets DefaultOf(PlayerView view)=>view==PlayerView.Wide?Wide:Follow;
 [JsonIgnore] internal bool Valid=>DistanceCm is >=60 and <=1500&&HeightCm is >=-100 and <=600&&SideCm is >=-300 and <=300&&AngleDeg is >=-180 and <=180;
}
// The project's Player camera view; absent = first person. Each outside view keeps its own offsets, absent = that view's defaults.
sealed record CinePlayerView
{
 [JsonRequired] public string Mode {get;init;}="first";
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public PlayerViewOffsets? Follow {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public PlayerViewOffsets? Wide {get;init;}
 [JsonIgnore] internal PlayerView View=>Mode switch{"follow"=>PlayerView.Follow,"wide"=>PlayerView.Wide,_=>PlayerView.FirstPerson};
 internal PlayerViewOffsets Offsets(PlayerView view)=>(view==PlayerView.Wide?Wide:Follow)??PlayerViewOffsets.DefaultOf(view);
 internal CinePlayerView With(PlayerView view)=>this with{Mode=view switch{PlayerView.Follow=>"follow",PlayerView.Wide=>"wide",_=>"first"}};
 internal CinePlayerView With(PlayerView view,PlayerViewOffsets offsets){var kept=offsets==PlayerViewOffsets.DefaultOf(view)?null:offsets;return view==PlayerView.Wide?this with{Wide=kept}:this with{Follow=kept};}
 // First person with nothing changed is left out of the project file.
 internal static CinePlayerView? Store(CinePlayerView value)=>value==new CinePlayerView()?null:value;
 internal void Validate()
 {
  if(Mode is not ("first" or "follow" or "wide"))throw new InvalidDataException("The player camera view must be \"first\", \"follow\" or \"wide\".");
  if(Follow is {Valid:false}||Wide is {Valid:false})throw new InvalidDataException("A player camera view's position is out of range.");
 }
}

// The Player camera seen from outside. Follow stands behind the player, turns with the recorded aim and looks where they aim; Wide keeps
// one map direction and looks at the player. The camera is a pure function of the recording and the replay time, so scrubbing, stills
// and renders show the same picture as playback: aim and position are averaged over a short window around the time asked for, and the
// distance to a wall is read ahead, so the camera has moved in before the wall arrives instead of jumping.
sealed class PlayerViewCamera
{
 const int StepMs=20;const double AimHalfMs=320,MoveHalfMs=120,WallHalfMs=460,JumpCm=150,PivotDropCm=20,BodyDropCm=30,AheadCm=900,ProbeCm=12,WallGapCm=18,MinReachCm=20;const int CacheLimit=60_000;
 readonly Dictionary<long,CameraPose> eyes=[];readonly Dictionary<long,double> reaches=[];object? eyesKey,reachKey;WorldRays? near;Point3D nearCentre;double nearRadius;

 // eyeAt gives the player's recorded eye at whole milliseconds inside [0, endMs]. `key` names everything the answer depends on.
 internal CameraPose Pose(object key,PlayerView view,PlayerViewOffsets offsets,double timeMs,double fov,long endMs,Func<long,CameraPose> eyeAt,WorldRays? world)
 {
  if(view==PlayerView.FirstPerson)throw new ArgumentOutOfRangeException(nameof(view));
  object recorded=(key,endMs),placed=(key,view,offsets,endMs,world);if(!recorded.Equals(eyesKey)||eyes.Count>CacheLimit){eyesKey=recorded;eyes.Clear();reachKey=null;}if(!placed.Equals(reachKey)){reachKey=placed;reaches.Clear();near=null;}
  var last=endMs/StepMs;
  CameraPose Eye(long step){if(eyes.TryGetValue(step,out var e))return e;return eyes[step]=eyeAt(Math.Clamp(step*StepMs,0,endMs));}
  static bool Jump(CameraPose a,CameraPose b){double x=a.X-b.X,y=a.Y-b.Y,z=a.Z-b.Z;return x*x+y*y+z*z>JumpCm*JumpCm;}
  // The steps around t that belong to one continuous movement: a respawn or a teleport is never averaged across.
  (long From,long To) Span(double t,double half)
  {
   var a=Math.Clamp((long)Math.Floor(t/StepMs),0,last);var b=Math.Min(last,a+1);
   if(a!=b&&Jump(Eye(a),Eye(b))){var here=eyeAt((long)Math.Clamp(Math.Round(t),0,endMs));if(Distance(here,Eye(a))<=Distance(here,Eye(b)))b=a;else a=b;}
   var first=(long)Math.Ceiling((t-half)/StepMs);var final=(long)Math.Floor((t+half)/StepMs);
   while(a>Math.Max(0,first)&&!Jump(Eye(a-1),Eye(a)))a--;while(b<Math.Min(last,final)&&!Jump(Eye(b),Eye(b+1)))b++;return(a,b);
  }
  // A window that reaches zero at both ends: a step entering or leaving it changes nothing.
  static double Weight(double dt,double half){var u=dt/half;return Math.Abs(u)>=1?0:(1-u*u)*(1-u*u);}
  (Point3D Eye,double Yaw,double Pitch) Smooth(double t)
  {
   var (a,b)=Span(t,AimHalfMs);var start=Eye(a);double wa=0,yaw=0,pitch=0,wm=0,x=0,y=0,z=0,turned=0,previous=start.Yaw;
   for(var i=a;i<=b;i++)
   {
    var e=Eye(i);turned+=CameraMath.Wrap(e.Yaw-previous);previous=e.Yaw;var dt=i*StepMs-t;var w=Weight(dt,AimHalfMs);wa+=w;yaw+=w*turned;pitch+=w*e.Pitch;
    w=Weight(dt,MoveHalfMs);wm+=w;x+=w*e.X;y+=w*e.Y;z+=w*e.Z;
   }
   // A lone step exactly at the edge of the window (the first moment after a cut) stands for itself.
   if(wa<=1e-9||wm<=1e-9){var e=Eye(Math.Clamp((long)Math.Round(t/StepMs),a,b));return(new(e.X,e.Y,e.Z),e.Yaw,e.Pitch);}
   return(new(x/wm,y/wm,z/wm),start.Yaw+yaw/wa,pitch/wa);
  }
  Vector3D Offset(double yaw){var bearing=((view==PlayerView.Follow?yaw:0)+offsets.AngleDeg)*Math.PI/180;var f=new Vector3D(Math.Sin(bearing),Math.Cos(bearing),0);var r=new Vector3D(f.Y,-f.X,0);return -f*offsets.DistanceCm+r*offsets.SideCm+new Vector3D(0,0,offsets.HeightCm);}
  var span=Math.Sqrt(offsets.DistanceCm*offsets.DistanceCm+offsets.SideCm*offsets.SideCm+offsets.HeightCm*offsets.HeightCm);
  double Clear(long step)
  {
   if(reaches.TryGetValue(step,out var known))return known;var s=Smooth(step*StepMs);var direction=Offset(s.Yaw);direction.Normalize();return reaches[step]=Free(s.Eye-new Vector3D(0,0,PivotDropCm),direction,span,world);
  }
  double Reach(double t)
  {
   if(world is null)return span;var (a,b)=Span(t,WallHalfMs);var reach=span;var perMs=span/WallHalfMs;
   for(var i=a;i<=b;i++)reach=Math.Min(reach,Clear(i)+perMs*Math.Abs(i*StepMs-t));return Math.Max(MinReachCm,reach);
  }
  var now=Smooth(timeMs);var pivot=now.Eye-new Vector3D(0,0,PivotDropCm);var out_=Offset(now.Yaw);out_.Normalize();var at=pivot+out_*Reach(timeMs);
  var look=pivot-new Vector3D(0,0,BodyDropCm);
  if(view==PlayerView.Follow)
  {
   // From behind it looks where the player aims; the further it is turned around them, the more it looks at the player.
   var behind=Math.Max(0,Math.Cos(offsets.AngleDeg*Math.PI/180));double yaw=now.Yaw*Math.PI/180,pitch=now.Pitch*Math.PI/180;
   var aim=now.Eye+new Vector3D(Math.Sin(yaw)*Math.Cos(pitch),Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(pitch))*AheadCm;look+=(aim-look)*behind*behind;
  }
  var d=look-at;var flat=Math.Sqrt(d.X*d.X+d.Y*d.Y);
  return new(at.X,at.Y,at.Z,CameraMath.Wrap(flat<1e-6?now.Yaw:Math.Atan2(d.X,d.Y)*180/Math.PI),Math.Clamp(Math.Atan2(d.Z,flat)*180/Math.PI,-89,89),0,fov);
 }
 static double Distance(CameraPose a,CameraPose b)=>(new Point3D(a.X,a.Y,a.Z)-new Point3D(b.X,b.Y,b.Z)).Length;
 // How far a camera with a little room around it can stand from the pivot along the direction.
 double Free(Point3D pivot,Vector3D direction,double span,WorldRays? world)
 {
  if(world is null)return span;
  if(near is null||(pivot-nearCentre).Length+span+100>nearRadius){nearCentre=pivot;nearRadius=span+1200;near=world.Region(pivot,nearRadius);}
  var side=Vector3D.CrossProduct(direction,Math.Abs(direction.Z)>.95?new(1,0,0):new(0,0,1));side.Normalize();var up=Vector3D.CrossProduct(side,direction);var free=span;
  foreach(var (u,v) in Probes)if(near.First(pivot+side*(u*ProbeCm)+up*(v*ProbeCm),direction,free+WallGapCm) is { } hit)free=Math.Min(free,Math.Max(MinReachCm,hit-WallGapCm));
  return free;
 }
 static readonly (double U,double V)[] Probes=[(0,0),(1,1),(-1,1),(1,-1),(-1,-1)];
}
