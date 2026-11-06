using System.Globalization;
using System.Text;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Camera data written with a render: camera.csv (one row per rendered frame) plus a Blender script and an After Effects script that
// rebuild the same camera. Positions are MVM world centimetres: right-handed, Z up (= Unreal X, -Unreal Y, Z). Yaw/pitch/roll are
// the app's angles (NativeStage.CameraBasis): yaw 0 looks along +Y, 90 along +X; pitch up is positive; roll turns the up vector toward
// the right. The forward/up columns state the exact basis, so no angle convention has to be trusted. FOV is horizontal.
static class CameraDataExport
{
 internal sealed record Sample(int Frame,long TimeMs,CameraPose Pose);
 internal sealed record Files(string Csv,string Blender,string AfterEffects);
 internal const string CsvHeader="frame,time_ms,output_s,x_cm,y_cm,z_cm,yaw_deg,pitch_deg,roll_deg,hfov_deg,vfov_deg,aspect,focal_mm_36mm,forward_x,forward_y,forward_z,up_x,up_y,up_z";
 internal const double SensorMm=36,AePoiDistanceCm=1000;
 static string F(double v,int digits=6){var r=Math.Round(v,digits);return (r==0?0:r).ToString("0."+new string('#',digits),CultureInfo.InvariantCulture);}
 static double Deg(double r)=>r*180/Math.PI;static double Rad(double d)=>d*Math.PI/180;
 internal static (Vector3D Forward,Vector3D Up,Vector3D Right) Basis(CameraPose pose){var (f,u)=NativeStage.CameraBasis(pose);f.Normalize();u.Normalize();var r=Vector3D.CrossProduct(f,u);r.Normalize();return(f,u,r);}
 internal static double VerticalFov(double hfov,int width,int height)=>Deg(2*Math.Atan(Math.Tan(Rad(hfov)/2)*height/width));
 internal static double FocalMm(double hfov)=>SensorMm/2/Math.Tan(Rad(hfov)/2);
 internal static double AeZoom(double hfov,int width)=>width/2d/Math.Tan(Rad(hfov)/2);
 // Blender camera rotation (XYZ Euler, radians): local X = right, local Y = up, local -Z = forward. Each frame takes the solution
 // closest to the previous one (like Blender's compatible Euler), so keyed rotations never spin through ±180.
 internal static (double X,double Y,double Z) BlenderEuler(CameraPose pose,(double X,double Y,double Z)? previous)
 {
  var (f,u,r)=Basis(pose);double r00=r.X,r10=r.Y,r20=r.Z,r11=u.Y,r21=u.Z,r12=-f.Y,r22=-f.Z;
  var b=Math.Asin(Math.Clamp(-r20,-1,1));double a,c;
  if(Math.Cos(b)>1e-7){a=Math.Atan2(r21,r22);c=Math.Atan2(r10,r00);}else{a=Math.Atan2(-r12,r11);c=0;}
  if(previous is not { } p)return(a,b,c);
  static double Near(double v,double target){while(v-target>Math.PI)v-=2*Math.PI;while(target-v>Math.PI)v+=2*Math.PI;return v;}
  var one=(Near(a,p.X),Near(b,p.Y),Near(c,p.Z));var two=(Near(a+Math.PI,p.X),Near(Math.PI-b,p.Y),Near(c+Math.PI,p.Z));
  double D((double X,double Y,double Z) e)=>Math.Abs(e.X-p.X)+Math.Abs(e.Y-p.Y)+Math.Abs(e.Z-p.Z);return D(one)<=D(two)?one:two;
 }
 // Rotation matrix of a Blender XYZ Euler (R = Rz·Ry·Rx), used by checks to rebuild the camera from the exported numbers.
 internal static (Vector3D Right,Vector3D Up,Vector3D Back) BlenderAxes(double x,double y,double z)
 {
  double ca=Math.Cos(x),sa=Math.Sin(x),cb=Math.Cos(y),sb=Math.Sin(y),cc=Math.Cos(z),sc=Math.Sin(z);
  return(new(cb*cc,cb*sc,-sb),new(sa*sb*cc-ca*sc,sa*sb*sc+ca*cc,sa*cb),new(ca*sb*cc+sa*sc,ca*sb*sc-sa*cc,ca*cb));
 }
 // After Effects: x = MVM x, y = -MVM z (AE y points down), z = MVM y; 1 px per cm. A two-node camera looks at its point of interest
 // with its x axis level; Z Rotation then rolls it about the view axis (positive = clockwise from behind, matching the app's roll).
 internal static Vector3D ToAe(Vector3D v)=>new(v.X,-v.Z,v.Y);
 internal static Vector3D FromAe(Vector3D v)=>new(v.X,v.Z,-v.Y);
 internal static (Vector3D Position,Vector3D PointOfInterest,double ZRotation,double Zoom) AfterEffects(CameraPose pose,int width)
 {var (f,_,_)=Basis(pose);var p=ToAe(new(pose.X,pose.Y,pose.Z));return(p,p+ToAe(f)*AePoiDistanceCm,pose.Roll,AeZoom(pose.Fov,width));}
 // Blender's render.fps is a short limited to 1..32767 (larger values clamp silently), so the scene rate is an integer fps over a
 // fractional base, as Blender's own presets write 29.97 (30 / 1.001). Blender stores fps_base as a 32-bit float: the rate it rebuilds
 // is within 1e-7 of the exact rational (keys sit on whole frames, so the camera per frame is exact either way).
 internal static (int Fps,double Base) BlenderRate(VideoFrameRate fps)
 {fps.Validate();var whole=(int)Math.Clamp(Math.Round(fps.Value,MidpointRounding.AwayFromZero),1,32767);return(whole,whole*(double)fps.Denominator/fps.Numerator);}
 internal static string PyFloat(double v){var t=v.ToString("R",CultureInfo.InvariantCulture);return t.Contains('.')||t.Contains('E')?t:t+".0";}
 internal static string JsAscii(string s){var b=new StringBuilder(s.Length);foreach(var c in s)if(c is >=' ' and <='~')b.Append(c);else b.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));return b.ToString();}
 public static Files Write(string folder,string prefix,string name,IReadOnlyList<Sample> samples,int width,int height,VideoFrameRate fps)
 {
  if(samples.Count==0)throw new InvalidDataException("Camera data needs at least one rendered frame.");if(width<=0||height<=0)throw new ArgumentOutOfRangeException(nameof(width));
  Directory.CreateDirectory(folder);var csv=Path.Combine(folder,prefix+"camera.csv");var py=Path.Combine(folder,prefix+"camera.blender.py");var jsx=Path.Combine(folder,prefix+"camera.aftereffects.jsx");
  foreach(var file in new[]{csv,py,jsx})if(File.Exists(file))throw new IOException("Camera data already exists: "+file);
  var aspect=width/(double)height;var text=new StringBuilder(CsvHeader).Append('\n');
  foreach(var s in samples)
  {
   var p=s.Pose;var (f,u,_)=Basis(p);
   text.AppendJoin(',',[s.Frame.ToString(CultureInfo.InvariantCulture),s.TimeMs.ToString(CultureInfo.InvariantCulture),F(s.Frame*(double)fps.Denominator/fps.Numerator,9),F(p.X,4),F(p.Y,4),F(p.Z,4),F(p.Yaw),F(p.Pitch),F(p.Roll),F(p.Fov),F(VerticalFov(p.Fov,width,height)),F(aspect,9),F(FocalMm(p.Fov)),F(f.X,9),F(f.Y,9),F(f.Z,9),F(u.X,9),F(u.Y,9),F(u.Z,9)]).Append('\n');
  }
  var (blenderFps,blenderBase)=BlenderRate(fps);
  var title=name.Replace("\\","/").Replace("\"","'").Replace("\r"," ").Replace("\n"," ");
  var blender=new StringBuilder();(double X,double Y,double Z)? last=null;
  blender.Append($$"""
   # VALORANT Movie Maker camera: "{{title}}" ({{samples.Count}} frames, {{width}}x{{height}}, {{fps}} fps).
   # Blender: Scripting workspace > Open this file > Run Script. Adds one camera keyed on every rendered frame and makes it the scene camera.
   # Units: metres (1 m = 100 game cm). Axes: MVM world (right-handed, Z up; = Unreal X, -Unreal Y, Z), the same handedness as Blender.
   # Lens: horizontal sensor fit on a 36 mm sensor, so the horizontal field of view matches the render. Render frame N = FIRST_FRAME + N.
   import bpy

   NAME = "{{title}}"
   WIDTH, HEIGHT = {{width}}, {{height}}
   # Frame rate {{fps}} = FPS / FPS_BASE (render.fps is an integer limited to 1..32767, so the rate is an integer over a fractional base).
   FPS, FPS_BASE = {{blenderFps}}, {{PyFloat(blenderBase)}}
   FIRST_FRAME = 1
   SENSOR_MM = 36.0
   # rendered frame index, location x y z (m), rotation x y z (radians, XYZ Euler), lens (mm)
   FRAMES = [

   """);
  foreach(var s in samples)
  {
   var p=s.Pose;var e=BlenderEuler(p,last);last=e;
   blender.Append("    (").AppendJoin(", ",[s.Frame.ToString(CultureInfo.InvariantCulture),F(p.X/100,8),F(p.Y/100,8),F(p.Z/100,8),F(e.X,9),F(e.Y,9),F(e.Z,9),F(FocalMm(p.Fov),6)]).Append("),\n");
  }
  blender.Append("""
   ]


   def build(scene=None):
       scene = scene or bpy.context.scene
       data = bpy.data.cameras.new(NAME)
       data.sensor_fit = 'HORIZONTAL'
       data.sensor_width = SENSOR_MM
       data.clip_start, data.clip_end = 0.05, 5000.0
       cam = bpy.data.objects.new(NAME, data)
       scene.collection.objects.link(cam)
       cam.rotation_mode = 'XYZ'
       render = scene.render
       render.resolution_x, render.resolution_y, render.resolution_percentage = WIDTH, HEIGHT, 100
       render.pixel_aspect_x = render.pixel_aspect_y = 1.0
       render.fps, render.fps_base = FPS, FPS_BASE
       edit = bpy.context.preferences.edit
       interpolation = edit.keyframe_new_interpolation_type
       edit.keyframe_new_interpolation_type = 'LINEAR'
       try:
           for index, x, y, z, rx, ry, rz, lens in FRAMES:
               frame = FIRST_FRAME + index
               cam.location = (x, y, z)
               cam.rotation_euler = (rx, ry, rz)
               data.lens = lens
               cam.keyframe_insert("location", frame=frame)
               cam.keyframe_insert("rotation_euler", frame=frame)
               data.keyframe_insert("lens", frame=frame)
       finally:
           edit.keyframe_new_interpolation_type = interpolation
       scene.frame_start, scene.frame_end = FIRST_FRAME, FIRST_FRAME + FRAMES[-1][0]
       scene.camera = cam
       return cam


   if __name__ == "__main__":
       build()

   """);
  // ExtendScript reads a script without a BOM in the system code page, so the After Effects script stays pure ASCII (\uXXXX in the name).
  var ae=new StringBuilder();var seconds=samples.Count*(double)fps.Denominator/fps.Numerator;var aeTitle=JsAscii(title);
  ae.Append($$"""
   // VALORANT Movie Maker camera: "{{aeTitle}}" ({{samples.Count}} frames, {{width}}x{{height}}, {{fps}} fps).
   // After Effects: File > Scripts > Run Script File. Creates a comp with a two-node camera keyed (linear) on every rendered frame.
   // Units: SCALE px per game cm (1 by default). Axes: AE x = MVM x, AE y = -MVM z (down), AE z = MVM y. Zoom matches the horizontal
   // field of view; Z Rotation is the camera roll. Comp time = rendered frame index / fps.
   (function () {
     var NAME = "{{aeTitle}}", W = {{width}}, H = {{height}}, FPS = {{fps.Numerator}} / {{fps.Denominator}}, DURATION = {{F(seconds,9)}}, SCALE = 1;
     // time (s), position x y z (cm), point of interest x y z (cm), z rotation (deg), zoom (px)
     var K = [

   """);
  foreach(var s in samples)
  {
   var a=AfterEffects(s.Pose,width);
   ae.Append("      [").AppendJoin(", ",[F(s.Frame*(double)fps.Denominator/fps.Numerator,9),F(a.Position.X,4),F(a.Position.Y,4),F(a.Position.Z,4),F(a.PointOfInterest.X,4),F(a.PointOfInterest.Y,4),F(a.PointOfInterest.Z,4),F(a.ZRotation,6),F(a.Zoom,4)]).Append("],\n");
  }
  ae.Append("""
     ];
     app.beginUndoGroup(NAME);
     try {
       var comp = app.project.items.addComp(NAME, W, H, 1, DURATION, FPS);
       var cam = comp.layers.addCamera(NAME, [W / 2, H / 2]);
       var t = [], p = [], poi = [], roll = [], zoom = [];
       for (var i = 0; i < K.length; i++) {
         var k = K[i];
         t.push(k[0]);
         p.push([k[1] * SCALE, k[2] * SCALE, k[3] * SCALE]);
         poi.push([k[4] * SCALE, k[5] * SCALE, k[6] * SCALE]);
         roll.push(k[7]);
         zoom.push(k[8]);
       }
       cam.transform.position.setValuesAtTimes(t, p);
       cam.transform.pointOfInterest.setValuesAtTimes(t, poi);
       cam.transform.zRotation.setValuesAtTimes(t, roll);
       cam.cameraOption.zoom.setValuesAtTimes(t, zoom);
       // Linear in time and space (Blender's keys are LINEAR too), so motion-blur samples between frames follow straight segments
       // rather than AE's default auto-Bezier spatial curves.
       var props = [cam.transform.position, cam.transform.pointOfInterest, cam.transform.zRotation, cam.cameraOption.zoom];
       for (var j = 0; j < props.length; j++) {
         var prop = props[j];
         for (var n = 1; n <= prop.numKeys; n++) {
           prop.setInterpolationTypeAtKey(n, KeyframeInterpolationType.LINEAR, KeyframeInterpolationType.LINEAR);
           if (prop.isSpatial) {
             prop.setSpatialAutoBezierAtKey(n, false);
             prop.setSpatialContinuousAtKey(n, false);
             prop.setSpatialTangentsAtKey(n, [0, 0, 0], [0, 0, 0]);
           }
         }
       }
       return comp;
     } finally {
       app.endUndoGroup();
     }
   })();

   """);
  NativeStage.WriteAtomicFile(csv,s=>s.Write(Encoding.UTF8.GetBytes(text.ToString())));NativeStage.WriteAtomicFile(py,s=>s.Write(Encoding.UTF8.GetBytes(blender.ToString())));NativeStage.WriteAtomicFile(jsx,s=>s.Write(Encoding.UTF8.GetBytes(ae.ToString())));
  return new(csv,py,jsx);
 }
}
