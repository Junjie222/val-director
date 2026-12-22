using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Look at (LookAtCamera.cs): where the target ends up in the picture, smoothing, a target that is gone, saving, and undoing a drag.
public static class LookAtVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  // The point in the picture, as a share of its width and height from the middle (x right, y up).
  static (double X,double Y,bool Ahead) Seen(CameraPose c,Point3D p)
  {
   var b=NativeStage.CameraBasis(c);var right=Vector3D.CrossProduct(b.Forward,b.Up);var to=p-new Point3D(c.X,c.Y,c.Z);var ahead=Vector3D.DotProduct(to,b.Forward);var wide=Math.Tan(c.Fov*Math.PI/360);return(Vector3D.DotProduct(to,right)/ahead/wide/2,Vector3D.DotProduct(to,b.Up)/ahead/wide*16/9/2,ahead>0);
  }
  var before=FocusTracking.TargetAt;
  try
  {
   var worst=0d;var random=new Random(5);
   for(var i=0;i<400;i++)
   {
    var pose=new CameraPose(random.NextDouble()*4000-2000,random.NextDouble()*4000-2000,random.NextDouble()*600,random.NextDouble()*360-180,random.NextDouble()*60-30,0,40+random.NextDouble()*70);var at=new Point3D(random.NextDouble()*4000-2000,random.NextDouble()*4000-2000,random.NextDouble()*300);if((at-new Point3D(pose.X,pose.Y,pose.Z)).Length<400)continue;
    double x=random.NextDouble()*.8-.4,y=random.NextDouble()*.8-.4;var middle=Seen(LookAtCamera.Toward(pose,at,0,0),at);var placed=LookAtCamera.Toward(pose,at,x,y);var there=Seen(placed,at);if(Math.Abs(placed.Pitch)>89)continue;
    if(!middle.Ahead||!there.Ahead)throw new InvalidDataException("The target is behind the camera.");worst=Math.Max(worst,Math.Max(Math.Abs(middle.X)+Math.Abs(middle.Y),Math.Max(Math.Abs(there.X-x),Math.Abs(there.Y-y))));
   }
   Require(worst<.002,$"The target sits where it was asked to, from any side (off by {worst*100:0.000} % of the picture at most)");
   var still=new CameraPose(0,0,100,30,5,0,90);Require(LookAtCamera.Toward(still,new(3,4,102),0,0)==still&&LookAtCamera.Toward(still with{Roll=12},new(500,900,100),.2,0) is {Roll:12,X:0,Y:0,Z:100,Fov:90},"Only the direction changes, and a target on top of the camera changes nothing");

   Point3D? Runner(int id,double t)=>id==1?new Point3D(t*.5,1000,100):null;FocusTracking.TargetAt=Runner;var look=new CameraLookAt{Target=1,HeightCm=0,SmoothingSeconds=.5};
   var lag=Enumerable.Range(0,200).Max(i=>Math.Abs(LookAtCamera.Center(look,2000+i*3.7,Runner)!.Value.X-(2000+i*3.7)*.5));Require(lag<.5,$"Smoothing does not trail behind a steady run ({lag:0.00} cm)");
   Point3D? Jump(int id,double t)=>new Point3D(t<2000?0:1000,1000,100);double At(double t)=>LookAtCamera.Center(look,t,Jump)!.Value.X;var last=At(1300);var step=0d;for(var t=1310d;t<2700;t+=10){var x=At(t);if(x<last-1e-9)throw new InvalidDataException("Smoothing swings back.");step=Math.Max(step,x-last);last=x;}
   Require(At(1400)==0&&Math.Abs(At(2600)-1000)<1e-6&&Math.Abs(At(2000)-500)<80&&step<25,$"A sudden move becomes a turn of twice the smoothing time (largest step {step:0} of 1000 cm)");Require(LookAtCamera.Center(look with{SmoothingSeconds=0},1999,Jump)!.Value.X==0,"Without smoothing the camera locks onto the target");
   Point3D? Gone(int id,double t)=>t<3000?new Point3D(t,0,0):null;Require(LookAtCamera.Center(look with{SmoothingSeconds=0},4000,Gone)!.Value.X is >2800 and <3000&&LookAtCamera.Center(look,20_000,Gone) is null,"A target that is gone is looked at where it was last seen, and dropped after a while");

   var shot=new CameraShot{Id=Guid.NewGuid().ToString("D"),Name="Path",DemoId=new string('a',64),Keys=[Key(0,0),Key(4000,2000)]};static CameraKey Key(long t,double x)=>new(){Id=Guid.NewGuid().ToString("D"),TimeMs=t,X=x,Z=100,Yaw=170,Fov=80};
   var plain=CameraMath.Sample(shot,2000);Require(!JsonSerializer.Serialize(shot).Contains("LookAt",StringComparison.Ordinal),"A campath that looks at nobody keeps its file as it was");shot.LookAt=look;var turned=CameraMath.Sample(shot,2000);
   Require((turned.X,turned.Y,turned.Z,turned.Fov)==(plain.X,plain.Y,plain.Z,plain.Fov)&&Seen(turned,new(1000,1000,100)) is {Ahead:true} mid&&Math.Abs(mid.X)<5e-4&&Math.Abs(mid.Y)<5e-4,"The path still moves the camera while it looks at the target");
   FocusTracking.TargetAt=null;Require(CameraMath.Sample(shot,2000)==plain,"Without a target to find, the keys' own view shows");FocusTracking.TargetAt=Runner;
   var kept=CameraMath.CopyShot(shot);Require(kept.LookAt==look,"Look at is saved with its campath");var refused=0;foreach(var bad in new[]{look with{Target=0},look with{SmoothingSeconds=4},look with{X=double.NaN},look with{Y=.6},look with{HeightCm=900}}){shot.LookAt=bad;try{CameraMath.ValidateDraft(shot,10_000);}catch(InvalidDataException){refused++;}}Require(refused==5,"Values out of range are refused");shot.LookAt=null;

   var editor=new CinematicShotEditor([shot],shot.DemoId,10_000,_=>throw new InvalidOperationException());editor.SetLookAt(look,"Player 1");var edits=editor.Edits;object drag=new();for(var i=1;i<=5;i++)editor.SetLookAt(look with{HeightCm=i*10},"Player 1",drag);
   Require(editor.Edits==edits+1&&editor.Active.LookAt!.HeightCm==50,"One drag is one undo step");editor.Undo();Require(editor.Active.LookAt==look,"Undo takes the whole drag back");editor.Redo();Require(editor.Active.LookAt!.HeightCm==50,"Redo brings it back");
   object second=new();var depth=editor.UndoDepth;editor.SetLookAt(look with{X=.2},"Player 1",second);editor.SetLookAt(look with{X=.3},"Player 1",second);editor.CancelGesture(second);Require(editor.Active.LookAt is {X:0,HeightCm:50}&&editor.UndoDepth==depth,"A cancelled drag leaves nothing behind");
   editor.SetLookAt(null,"");Require(editor.Active.LookAt is null&&CameraMath.Sample(editor.Active,2000)==plain,"Off gives the keys their view back");
  }
  finally{FocusTracking.TargetAt=before;}
  return lines;
 }
}
