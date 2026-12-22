using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// Camera › Look at: who the active campath keeps in view, how softly it turns and where in the picture they sit.
sealed class LookAtPanel:StackPanel
{
 readonly ComboBox target=new(){Name="LookAtTarget",Focusable=false,MaxDropDownHeight=320};readonly StackPanel rows=new();(int Id,string Name)[] targets=[];bool updating;CameraLookAt? shown;
 readonly ValueField smoothing=new("LookAtSmoothing",0,3,.05,2,"s"),height=new("LookAtHeight",-300,300,1,0,"cm"),across=new("LookAtX",-45,45,1,0,"%"),up=new("LookAtY",-45,45,1,0,"%");
 internal event Action<CameraLookAt?,object?>? Changed;internal event Action<object>? Cancelled;
 internal LookAtPanel()
 {
  Name="LookAtPanel";Props.Row(this,"Target",target,"The campath keeps moving along its keys while the camera turns to this player or actor.");Children.Add(rows);
  Props.Row(rows,"Smoothing",smoothing,"How softly the camera turns. 0 locks onto the target.");Props.Row(rows,"Height",height,"Above or below the eyes.");Props.Row(rows,"Across",across,"Where the target sits: left or right of the middle, in parts of the picture's width.");Props.Row(rows,"Up",up,"Where the target sits: above or below the middle, in parts of the picture's height.");
  target.SelectionChanged+=(s,e)=>{if(updating||target.SelectedIndex<0)return;Changed?.Invoke(target.SelectedIndex==0?null:(shown??new()) with{Target=targets[target.SelectedIndex-1].Id},null);};
  foreach(var (field,change) in new (ValueField,Func<CameraLookAt,double,CameraLookAt>)[]{(smoothing,(l,v)=>l with{SmoothingSeconds=v}),(height,(l,v)=>l with{HeightCm=v}),(across,(l,v)=>l with{X=v/100}),(up,(l,v)=>l with{Y=v/100})})
  {field.ValueChanged+=v=>{if(!updating&&shown is { } l)Changed?.Invoke(change(l,v),field.DragGesture);};field.DragCancelled+=token=>Cancelled?.Invoke(token);}
  Sync(null);
 }
 internal void SetTargets((int Id,string Name)[] list){if(targets.SequenceEqual(list))return;targets=list;updating=true;try{target.ItemsSource=new[]{"Off"}.Concat(list.Select(t=>t.Name)).ToArray();}finally{updating=false;}Sync(shown);}
 internal void Sync(CameraLookAt? look)
 {
  shown=look;updating=true;try{target.SelectedIndex=look is null?0:Array.FindIndex(targets,t=>t.Id==look.Target)+1 is >0 and var at?at:-1;rows.Visibility=look is null?Visibility.Collapsed:Visibility.Visible;if(look is null)return;smoothing.SetValue(look.SmoothingSeconds);height.SetValue(look.HeightCm);across.SetValue(look.X*100);up.SetValue(look.Y*100);}finally{updating=false;}
 }
}
sealed partial class StudioWindow
{
 LookAtPanel? lookAt;internal LookAtPanel? LookAtForChecks=>lookAt;
 void BuildLookAt(Panel page)
 {
  var body=Props.Section(page,"Look at",false,"LookAtSection",()=>editor.Active.LookAt is { } l?FocusTracking.Name(l.Target):"Off",()=>SetLookAt(null),()=>editor.Active.LookAt is not null);body.Children.Add(lookAt=new());
  lookAt.Changed+=SetLookAt;lookAt.Cancelled+=token=>Act(()=>editor.CancelGesture(token));
 }
 internal void SetLookAt(CameraLookAt? look,object? gesture=null)=>Act(()=>
 {
  editor.SetLookAt(look,look is null?"":FocusTracking.Name(look.Target),gesture);if(look is not null&&editor.Active.Keys.Count>0&&!followPath&&!playing){cinematicReturn=freePose;followPath=true;if(tab!=0)SetTabCore(0);}
  Refresh();if(look is not null&&editor.Active.Keys.Count==0)status.Text="Add a campath key: the camera looks at "+FocusTracking.Name(look.Target)+" from there.";
 });
}
