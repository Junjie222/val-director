using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

public static class FocusTrackingVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  static SceneKeyTrack Keys(string id,params (long T,double V)[] keys)=>new(){Property=id,Keys=[..keys.Select(k=>new SceneKey{TimeMs=k.T,Value=[k.V]})]};
  var before=(FocusTracking.TargetAt,FocusTracking.NameOf,RenderSettings.SceneKeys);
  try
  {
   var camera=new CameraPose(0,0,150,0,0,0,60);var forward=NativeStage.CameraBasis(camera).Forward;Point3D Ahead(double cm)=>new Point3D(0,0,150)+forward*cm;
   var people=new Dictionary<int,Func<double,Point3D?>>{[1]=t=>Ahead(300+t*.5),[2]=_=>Ahead(1200),[3]=_=>null,[4]=_=>Ahead(-900)};
   FocusTracking.TargetAt=(id,t)=>people.TryGetValue(id,out var f)?f(t):null;FocusTracking.NameOf=id=>"Player "+id;
   var look=new CompositionSettings{DepthOfField=true,FocusTarget=1};look.Validate();double? At(CompositionSettings s,double t,SceneKeyAnimation? keys=null)=>FocusTracking.DistanceCm((keys??SceneKeyAnimation.Empty).Sample(s,t),keys??SceneKeyAnimation.Empty,camera,t);
   Check(At(look,0)==300&&Math.Abs(At(look,1000)!.Value-800)<1e-6,"A followed player is in focus at every time, without lag");
   Check(At(look with{FocusTarget=0},0) is null&&At(look with{DepthOfField=false},0) is null&&At(look with{FocusTarget=3},0) is null&&At(look with{FocusTarget=99},0) is null,"Without a target, or with one that is not there, the lens keeps its own setting");
   Check(At(look with{FocusTarget=4},0)==450,"A target behind the camera keeps a sensible distance");
   Check(FocusTracking.Pulled(-1,.5)==0&&FocusTracking.Pulled(0,0)==1&&FocusTracking.Pulled(500,.5) is >.94 and <.96&&FocusTracking.Pulled(5000,.5)>.9999,"A pull takes its set time");
   var rack=new SceneKeyAnimation([Keys(FocusTracking.Channel,(1000,2),(4000,1),(4200,2))]);
   Check(At(look,500,rack)==1200&&At(look,1000,rack)==1200,"The first key's target holds before it");
   var last=At(look,3999,rack)!.Value;var worst=0d;for(var t=4000;t<7000;t+=10){var now=At(look,t,rack)!.Value;worst=Math.Max(worst,Math.Abs(1/now-1/last));last=now;}
   Check(worst<2.5e-5&&Math.Abs(last-1200)<2,$"Two pulls right after each other stay smooth and arrive (largest step {worst*1e5:0.0} of 1e-5 per 10 ms)");
   var weights=FocusTracking.Weights(rack.Sample(look,4300),rack,4300);Check(Math.Abs(weights.Sum(w=>w.Weight)-1)<1e-9&&weights.All(w=>w.Weight>0)&&weights.Count==2,"The shares of a running pull add up to one");
   var single=new SceneKeyAnimation([Keys(FocusTracking.Channel,(0,2),(1000,1))]);var half=At(look with{FocusPull=1},1354,single)!.Value;var near=300+1354*.5;
   var share=(1/half-1/1200d)/(1/near-1/1200d);Check(Math.Abs(share-FocusTracking.Pulled(354,1))<1e-9,"The blur changes evenly: a pull runs in 1/distance");
   Check(At(look with{FocusPull=0},1000,single)==800,"A pull of 0 s is a cut");
   var manual=new SceneKeyAnimation([Keys(FocusTracking.Channel,(0,0),(1000,2))]);var from=look with{AutoFocus=false,FocusDistanceCm=400};
   Check(At(from,500,manual) is null&&At(from,1001,manual) is <420 and >400&&Math.Abs(At(from,4000,manual)!.Value-1200)<1,"The focus also pulls from a set distance to a player");
   Check(At(look with{AutoFocus=true},999,new SceneKeyAnimation([Keys(FocusTracking.Channel,(0,2),(900,0))])) is null,"A pull to continuous focus is a cut");
   RenderSettings.SceneKeys=SceneKeyAnimation.Empty;var off=look with{FocusTarget=0};var drawn=FocusTracking.Apply(look,camera,200);Check(!drawn.AutoFocus&&drawn.FocusDistanceCm==400&&ReferenceEquals(FocusTracking.Apply(off,camera,200),off),"Renderers get the followed distance as a manual one");
   Check(FocusTracking.ActorTarget("a")!=FocusTracking.ActorTarget("b")&&FocusTracking.ActorTarget("a")==FocusTracking.ActorTarget("a")&&FocusTracking.ActorTarget("a")>=FocusTracking.FirstActor&&FocusTracking.PlayerTarget(0)==1,"Players and actors have their own stable targets");
   var plain=JsonSerializer.Serialize(new CompositionSettings());Check(!plain.Contains("FocusTarget",StringComparison.Ordinal)&&!plain.Contains("FocusPull",StringComparison.Ordinal),"A project that follows nobody keeps its file as it was");
   var kept=JsonSerializer.Deserialize<CompositionSettings>(JsonSerializer.Serialize(look with{FocusPull=.8}))!;Check(kept.FocusTarget==1&&kept.FocusPullSeconds==.8,"Target and pull are saved");
   var channel=SceneKeyCatalog.Get(FocusTracking.Channel);Check(channel.Stepped&&SceneKeyRows.Format(channel,[2])=="Player 2"&&SceneKeyRows.Format(channel,[0])=="Off","Keys show the player's name");
   Check(!SceneKeyCatalog.GateOpen(look with{AutoFocus=false},SceneKeyCatalog.Get("lens.focus"))&&SceneKeyCatalog.OpenGate(look,SceneKeyCatalog.Get("lens.focus")).FocusTarget==0,"A key on the focus distance takes over from following");
   var refused=0;foreach(var bad in new[]{look with{FocusTarget=-1},look with{FocusPull=6},look with{FocusPull=double.NaN}})try{bad.Validate();}catch(InvalidDataException){refused++;}Check(refused==3,"Values out of range are refused");
  }
  finally{(FocusTracking.TargetAt,FocusTracking.NameOf,RenderSettings.SceneKeys)=before;}
  return passed;
 }
}
