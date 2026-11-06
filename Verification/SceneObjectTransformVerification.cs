using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Bounded CPU/WPF checks: no native map, GPU device, project file or installed-preview state is opened.
static class SceneObjectTransformVerification
{
 internal static void Run(string root)
 {
  Directory.CreateDirectory(root);var checks=new List<string>();var passed=false;
  void Check(bool good,string text){if(!good)throw new InvalidOperationException("Object transform: "+text);checks.Add(text);}
  static bool Near(double a,double b)=>Math.Abs(a-b)<1e-8;
  static bool VectorNear(Vector3D a,Vector3D b)=>(a-b).Length<1e-8;
  try
  {
   foreach(var id in new[]{"x","y","z"})
   {
    var field=SceneObjectEditing.Field(id,-1000000,1000000);field.SetValue(125000);var values=new List<double>();var tokens=new List<object?>();field.ValueChanged+=v=>{values.Add(v);tokens.Add(field.DragGesture);};
    field.ScrubForChecks([1,2,3],160);Check(values.SequenceEqual(new[]{125001d,125002d,125003d}),id+" scrub updates every intermediate centimetre live");Check(tokens.Count==3&&tokens[0] is not null&&tokens.All(t=>Equals(t,tokens[0]))&&field.DragGesture is null,id+" scrub keeps one gesture until release");
    field.SetValue(125000);field.ScrubForChecks([3],320);Check(Near(field.Value,125003),id+" scrub distance is independent of sidebar width");
    field.SetValue(125000);field.ScrubForChecks([3],160,true);Check(Near(field.Value,125000.3),id+" Shift permits sub-centimetre adjustment");Check(field.TypeForChecks("999999.75")&&Near(field.Value,999999.75),id+" typed position retains native range and precision");
   }
   var o=new SceneObject{Kind="prop",Asset="map:123",X=120000,Y=-230000,Z=750,ScaleX=2,ScaleY=3,ScaleZ=4,Yaw=90};
   var angles=SceneObjectTransforms.RotateLocal(o.Yaw,o.Pitch,o.Roll,new(1,0,0),90);var changed=o with{Yaw=angles.Yaw,Pitch=angles.Pitch,Roll=angles.Roll};var matrix=SceneObjects.Local(changed);
   Check((matrix.Transform(new Point3D())-new Point3D(o.X,o.Y,o.Z)).Length<1e-8,"rotation preserves a distant authored pivot");Check(changed.Asset==o.Asset&&changed.ScaleX==2&&changed.ScaleY==3&&changed.ScaleZ==4,"rotation retains native map id and nonuniform scale");
   Check(VectorNear(matrix.Transform(new Vector3D(1,0,0)),new(0,2,0))&&VectorNear(matrix.Transform(new Vector3D(0,1,0)),new(0,0,3))&&VectorNear(matrix.Transform(new Vector3D(0,0,1)),new(4,0,0)),"ring rotation follows the object's local axes");
   foreach(var pitch in new[]{-90d,90d})
   {angles=SceneObjectTransforms.RotateLocal(30,pitch,70,new(0,1,0),37);Check(double.IsFinite(angles.Yaw)&&double.IsFinite(angles.Pitch)&&double.IsFinite(angles.Roll),"rotation remains finite at pitch "+pitch);}
   Check(Near(SceneObjectTransforms.SignedAngle(new(1,0,0),new(0,1,0),new(0,0,1)),90),"positive rotation ring follows right-hand direction");Check(Near(SceneObjectTransforms.SignedAngle(new(1,0,0),new(0,-1,0),new(0,0,1)),-90),"negative rotation ring follows opposite direction");
   Check(SceneObjectTransforms.PlanePoint(new(0,0,10),new(1,0,0),new(),new(0,0,1)) is null,"edge-on ring uses bounded screen dragging");
   var editor=new SceneKeyEditor();var composition=new CompositionSettings{Objects=[new SceneObject{X=500}]};var baseline=composition;var rows=new SceneKeyRows(()=>composition,s=>composition=s);rows.Bind(new(editor,()=>0,_=>{}));var x=SceneObjectEditing.Field("x",-1000000,1000000);x.SetValue(500);var live=new List<double>();
   x.ValueChanged+=v=>{rows.Apply(s=>s with{Objects=[s.Objects![0] with{X=v}]},x.DragGesture);live.Add(composition.Objects![0].X);};x.DragCancelled+=token=>rows.CancelGesture(token);
   x.ScrubForChecks([1,2,3],160);Check(live.SequenceEqual(new[]{501d,502d,503d}),"position scrub updates actual scene state while held");editor.Undo();Check(composition.Objects![0].X==500,"one undo restores a complete numeric gesture");editor.Redo();Check(composition.Objects![0].X==503,"redo restores the released numeric position");
   x.SetValue(503);x.ScrubForChecks([10,20],160,cancel:true);Check(composition.Objects![0].X==503,"cancelled numeric scrub restores actual scene state");editor.Undo();Check(composition==baseline,"cancelled numeric scrub leaves no extra undo step");
   passed=true;
  }
  finally{File.WriteAllText(Path.Combine(root,"object-transforms.json"),JsonSerializer.Serialize(new{Passed=passed,Count=checks.Count,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));}
 }
}
