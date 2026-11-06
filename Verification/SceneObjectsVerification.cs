using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 static readonly List<string> checks=[];static readonly Dictionary<string,object> stats=[];
 static void Check(bool value,string message){if(!value)throw new InvalidOperationException("Failed: "+message);checks.Add(message);}
 static void Refuses(Action action,string message){try{action();}catch(InvalidDataException){Check(true,message);return;}Check(false,message);}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Scene objects output must be new.");Directory.CreateDirectory(root);
  var passed=false;try{var p=CineProject.CreateNew("Objects",new string('a',64),"",new DateTimeOffset(2026,10,22,0,0,0,TimeSpan.Zero));var unused=CineProjectStore.Serialize(p);var json=JsonSerializer.SerializeToNode(p)!.AsObject();
  json["SceneObjects"]=JsonNode.Parse("""[{"Id":"11111111-1111-1111-1111-111111111111","Name":"Rim","Kind":"point","X":120,"Y":-40,"Z":200,"Intensity":8}]""");
  var parsed=CineProjectStore.Parse(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()));
  Check(parsed.SceneObjects is {Count:1}&&parsed.SceneObjects[0].Intensity==8,"native object survives project save/reopen");parsed.SceneObjects=null;Check(unused.SequenceEqual(CineProjectStore.Serialize(parsed)),"unused project byte identity after object removal");
  ModelChecks(p);
  await RenderChecks(root);
  passed=true;}finally{File.WriteAllText(Path.Combine(root,"scene-objects.json"),JsonSerializer.Serialize(new{Passed=passed,Count=checks.Count,Checks=checks,Stats=stats,DllSha256=ProjectSession.Hash(typeof(SceneObjectsVerification).Assembly.Location)},new JsonSerializerOptions{WriteIndented=true}));}
 }
 static void ModelChecks(CineProject p)
 {
  var o=new SceneObject{Name="Rim",X=120,Y=-40,Z=200};var d=SceneObjects.Duplicate(o);Check(d.Id!=o.Id&&d.X==120&&d.Intensity==o.Intensity,"duplicate preserves transform/light and changes identity");
  Refuses(()=>SceneObjects.Validate([o,o]),"duplicate ids refused");Refuses(()=>SceneObjects.Validate([o with{X=double.NaN}]),"nonfinite transform refused");Refuses(()=>SceneObjects.Validate([o with{Kind="prop",Asset="native:../secret"}]),"prop traversal refused");Refuses(()=>SceneObjects.Validate([o with{Kind="prop",Asset="C:\\secret.glb"}]),"absolute prop paths refused");Refuses(()=>SceneObjects.Validate([o with{ScaleX=0}]),"singular scale refused");Refuses(()=>SceneObjects.Validate([o with{InnerCone=80,OuterCone=20}]),"inverted spot cones refused");Refuses(()=>SceneObjects.Validate([o with{Attachment="head",Player=-1}]),"attachment without player refused");Refuses(()=>SceneObjects.Validate(Enumerable.Range(0,17).Select(i=>o with{Id=Guid.NewGuid().ToString("D")}).ToArray()),"light count bounded");
  var sample=new PlayerSample(true,"Observed",new(100,200,300),90,0,false);var attached=o with{X=10,Y=0,Z=0,Attachment="root",Player=1};Check((SceneObjects.Evaluate(attached,0,(_,_)=>sample)!.Position-new Point3D(100,190,300)).Length<1e-6,"root local offset rotates with recorded yaw");Check(SceneObjects.Evaluate(attached,0,(_,_)=>null) is null,"recorded gap hides attachment");Check(SceneObjects.Evaluate(attached,0,(_,_)=>sample with{Alive=false}) is null,"death hides attachment");Check(SceneObjects.Evaluate(o with{Hidden=true},0,(_,_)=>sample) is null,"hidden object excluded from render evaluation");
  var head=SceneObjects.Evaluate(attached with{Attachment="head",X=0},0,(_,_)=>sample,60)!.Position;Check(head.Z==360,"head anchor uses measured eye height");Check(SceneObjects.Evaluate(attached with{Attachment="head",X=0},0,(_,_)=>sample with{Crouched=true},60)!.Position.Z==340,"head anchor follows crouch");
  var ed=new SceneKeyEditor();var id=ObjectKeyCatalog.Id(o.Id,"x");ed.Put([(id,[0d])],0);ed.Put([(id,[100d])],1000);ed.SetEase(id,null,SceneKeyEase.Linear);var baseline=new CompositionSettings{Objects=[o]};Check(Math.Abs(ed.Animation.Sample(baseline,500).Objects![0].X-50)<1e-6,"scene keys interpolate object transform");Check(ed.Animation.Sample(baseline,1001).Objects![0].X==120,"outside object keys follows baseline");var mid=ed.Animation.Sample(baseline,500).Objects![0];ed.Animation.Sample(baseline,800);ed.Animation.Sample(baseline,50);Check(ed.Animation.Sample(baseline,500).Objects![0]==mid,"object keys deterministic after reverse seek");
  p.SceneObjects=[o];p.SceneKeys=ed.Export();Check(CineProjectStore.Parse(CineProjectStore.Serialize(p)).SceneKeys!.Count==1,"object keys save/reopen through shared tracks");
  p.SceneObjects=null;Refuses(()=>CineProjectStore.Parse(CineProjectStore.Serialize(p)),"orphan object animation targets refused");p.SceneObjects=[o];
  var prior=RenderSettings.CaptureComposition();try{RenderSettings.RestoreComposition(baseline);ed.EditObjects(baseline,baseline with{Objects=[o with{Name="Key"}]},"rename");Check(RenderSettings.Composition.Objects![0].Name=="Key","rename edits actual scene state");ed.Undo();Check(RenderSettings.Composition.Objects![0].Name=="Rim","object rename undo");ed.Redo();Check(RenderSettings.Composition.Objects![0].Name=="Key","object rename redo");var before=RenderSettings.Composition;ed.EditObjects(before,before with{Objects=[]},"delete",o.Id);Check(RenderSettings.Composition.Objects!.Count==0&&ed.Tracks.Count==0,"delete removes object and its channels");ed.Undo();Check(RenderSettings.Composition.Objects!.Count==1&&ed.Tracks.Count==1,"undo deletion restores object and channels together");
   var gesture=new object();var b=RenderSettings.Composition;ed.EditObjects(b,b with{Objects=[b.Objects![0] with{X=130}]},"move",gesture:gesture);b=RenderSettings.Composition;ed.EditObjects(b,b with{Objects=[b.Objects![0] with{X=150}]},"move",gesture:gesture);ed.Undo();Check(RenderSettings.Composition.Objects![0].X==120,"gizmo gesture undoes as one step");ed.Redo();Check(RenderSettings.Composition.Objects![0].X==150,"gizmo gesture redo restores final position");
  }finally{RenderSettings.RestoreComposition(prior);}
 }
}
