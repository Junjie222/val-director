using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The motion blur of the live picture without a graphics card: when there is any, how much, and that it is off unless it is asked for.
public static class LiveMotionVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidDataException(label);checks.Add(label);}
  static CameraPose At(double x=0,double yaw=0)=>new(x,0,150,yaw,0,0,90);static Dictionary<int,Point3D> One(double y)=>new(){[7]=new(1000,y,0)};var none=new Dictionary<int,Point3D>();
  var m=new LiveMotion();
  Require(m.Next(At(),1000,0,none) is null,"The first picture has no blur");Require(m.Next(At(),1016,16,none) is null,"A camera that stands still has none");
  var turn=m.Next(At(yaw:2),1033,32,none);Require(turn is {Seconds:>.0319 and <.0321}&&turn.From==At()&&turn.To==At(yaw:2),"A turning camera blurs over its last step, counted from when the old view came up");
  Require(m.Next(At(yaw:2),1033,40,none) is { } again&&again==turn||m.Next(At(yaw:2),1033,41,none) is {From.Yaw:0,To.Yaw:2},"A picture drawn twice keeps its blur");
  Require(m.Next(At(yaw:2),1033,120,none) is null,"It is sharp again once the camera has stopped");
  Require(m.Next(At(yaw:4),1033,136,none) is {Seconds:<.03},"After a pause the step begins with the last still picture");
  Require(m.Next(At(500,4),1050,152,none) is null,"A camera cut is not blurred");Require(m.Next(At(501,4),9000,168,none) is null,"A jump along the timeline is not blurred");
  m.Reset();m.Next(At(),1000,0,none);Require(m.Next(At(10),1016,400,none) is null,"A long wait between two pictures is not blurred");
  // One sixtieth of a second at strength 1, whatever the frame rate.
  Require(Math.Abs(LiveMotion.Share(1,1/60d)-1)<1e-9&&Math.Abs(LiveMotion.Share(1,1/30d)-.5)<1e-9&&Math.Abs(LiveMotion.Share(.5,1/120d)-1)<1e-9,"The shutter is open for the same time at every frame rate");
  LiveMotion.Step Pan(double yaw,double x=0)=>new(At(),At(x,yaw),1/60d,[]);
  var near=LiveMotion.Moved(Pan(2),.5,.5,100,1920,1080);var far=LiveMotion.Moved(Pan(2),.5,.5,5000,1920,1080);var expected=Math.Tan(2*Math.PI/180)*960;
  Require(Math.Abs(Math.Abs(near.X)-expected)<.5&&Math.Abs(near.X-far.X)<.5&&Math.Abs(near.Y)<.5,$"Turning moves near and far alike, by {expected:0} pixels here");
  var (_,right,_)=LiveMotion.Axes(At());var side=new LiveMotion.Step(At(),new(right.X*10,right.Y*10,150+right.Z*10,0,0,0,90),1/60d,[]);
  var close=Math.Abs(LiveMotion.Moved(side,.5,.5,100,1920,1080).X);var distant=Math.Abs(LiveMotion.Moved(side,.5,.5,5000,1920,1080).X);Require(Math.Abs(close-96)<.5&&distant<2.5,"Moving sideways blurs what is near far more than what is distant");
  m.Reset();m.Next(At(),1000,0,One(0));var walk=m.Next(At(),1016,16,One(9));Require(walk is {Players.Count:1}&&Math.Abs(walk.Players[0].Moved.Y-9)<1e-9&&walk.From==walk.To,"A walking player blurs in front of a still camera");
  m.Reset();m.Next(At(),1000,0,One(0));Require(m.Next(At(),1016,16,One(2000)) is null or {Players.Count:0},"A player who is somewhere else at once is not smeared");
  Require(LiveMotion.Reach(1080) is >48 and <49&&LiveMotion.Reach(200)==18&&LiveMotion.Reach(4000)==64,"The blur never reaches farther than a set part of the picture");
  Require(new CompositionSettings().LiveMotionBlur==0&&!JsonSerializer.Serialize(new CompositionSettings()).Contains("LiveMotionBlur",StringComparison.Ordinal),"It is off by default and leaves saved projects as they were");
  Require(JsonSerializer.Deserialize<CompositionSettings>(JsonSerializer.Serialize(new CompositionSettings{LiveMotionBlur=.75}))!.LiveMotionBlur==.75,"The setting is saved with the project");
  Require(LookPresets.ShotFields.Contains(nameof(CompositionSettings.LiveMotionBlur)),"A look preset leaves it alone");
  return checks;
 }
}
