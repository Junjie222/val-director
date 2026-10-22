using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// Look: colour, lens and finishing applied live to the viewport (Lit/Rendered) and to every render. Sun, fog and air live in Scene;
// render-only sampling lives in the Render window.
sealed class CompositionPanel : StackPanel
{
 readonly List<Action<CompositionSettings>> refresh=[];readonly List<ValueField> fields=[];
 readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> set;readonly SceneKeyRows keys;bool updating;
 public event EventHandler? SettingsChanged;
 internal SceneKeyRows Keys=>keys;
 public CompositionSettings Capture()=>get() with{};
 public void Restore(CompositionSettings? settings){foreach(var f in fields)f.Cancel();var restored=settings is null?new CompositionSettings():settings with{};restored.Validate();set(restored);Refresh();}
 public void Refresh(){updating=true;try{var s=keys.Shown();foreach(var action in refresh)action(s);keys.Refresh();}finally{updating=false;}}
 public bool CommitPendingEdits(){var valid=true;foreach(var f in fields)valid=f.CommitPending()&&valid;return valid;}
 internal ValueField FieldForChecks(string name)=>fields.First(f=>f.Name==name);
 // While a property is animated an edit keys it at the playhead; otherwise it changes the Look value (SceneKeyRows.Apply).
 void Change(Func<CompositionSettings,CompositionSettings> edit,object? gesture=null)
 {if(updating)return;if(!keys.Apply(edit,gesture))return;Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 public CompositionPanel(Func<CompositionSettings>? get=null,Action<CompositionSettings>? set=null)
 {
  if((get is null)!=(set is null))throw new ArgumentException("Composition editing needs both a reader and a writer.");this.get=get??(()=>RenderSettings.CaptureComposition());this.set=set??(s=>RenderSettings.Composition=s);
  Name="LookPanel";Margin=new(0,0,0,8);keys=new(this.get,this.set);keys.Edited+=()=>{Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);};
  var view=Props.Section(this,"Viewport",true,"LookViewportSection");
  var show=Props.Toggle(view,"Show look in viewport","CompositionPreview",on=>Change(v=>v with{PreviewEnabled=on}),"Grade the live viewport with these settings. Renders always use them.");refresh.Add(s=>show.IsChecked=s.PreviewEnabled);
  var reset=Props.Command("Reset look","CompositionReset",()=>{foreach(var f in fields)f.Cancel();if(updating)return;if(keys.ApplyToValues(old=>SceneEnvironmentEdits.PreserveEnvironment(old,new(){PreviewEnabled=old.PreviewEnabled,TracedPreview=old.TracedPreview,PreviewSamples=old.PreviewSamples,AdaptiveSampling=old.AdaptiveSampling,NoiseThreshold=old.NoiseThreshold,MinimumSamples=old.MinimumSamples})))SettingsChanged?.Invoke(this,EventArgs.Empty);Refresh();},"Reset colour, lens and finish. Scene sun, fog and air stay as authored.");
  Props.Buttons(view,reset);
  var colour=Props.Section(this,"Colour",true,"LookColourSection");
  var preset=Props.Choice("CompositionPreset",["Neutral","Warm","Cold","Custom"],i=>{if(i is >=0 and <=2)Change(v=>v with{Temperature=i switch{1=>.55,2=>-.55,_=>0},Tint=0});});Props.KeyRow(colour,"White balance",preset,null);
  refresh.Add(s=>preset.SelectedIndex=s.Tint!=0?3:Math.Abs(s.Temperature)<.0001?0:Math.Abs(s.Temperature-.55)<.0001?1:Math.Abs(s.Temperature+.55)<.0001?2:3);
  Field(colour,"Exposure","CompositionExposure",-4,4,.05,2,"EV",s=>s.ExposureEv,(s,v)=>s with{ExposureEv=v},"look.exposure");
  Field(colour,"Temperature","CompositionTemperature",-1,1,.01,2,"",s=>s.Temperature,(s,v)=>s with{Temperature=v},"look.temperature");
  Field(colour,"Tint","CompositionTint",-1,1,.01,2,"",s=>s.Tint,(s,v)=>s with{Tint=v},"look.tint");
  Field(colour,"Contrast","CompositionContrast",0,2,.01,2,"",s=>s.Contrast,(s,v)=>s with{Contrast=v},"look.contrast");
  Field(colour,"Saturation","CompositionSaturation",0,2,.01,2,"",s=>s.Saturation,(s,v)=>s with{Saturation=v},"look.saturation");
  var finish=Props.Section(this,"Finish",true,"LookFinishSection");
  Field(finish,"Bloom","CompositionBloom",0,2,.01,2,"",s=>s.Bloom,(s,v)=>s with{Bloom=v},"look.bloom");
  Field(finish,"Vignette","CompositionVignette",0,1,.01,2,"",s=>s.Vignette,(s,v)=>s with{Vignette=v},"look.vignette");
  var ratios=new(double Value,string Label)[]{(0,"Off"),(1.85,"1.85 : 1"),(2.35,"2.35 : 1"),(2.39,"2.39 : 1")};var bars=Props.Choice("CompositionLetterbox",ratios.Select(v=>v.Label).ToArray(),i=>Change(v=>v with{LetterboxAspect=ratios[i].Value}));Props.KeyRow(finish,"Letterbox",bars,null);
  refresh.Add(s=>bars.SelectedIndex=Array.FindIndex(ratios,v=>Math.Abs(v.Value-s.LetterboxAspect)<.001));
  var lens=Props.Section(this,"Depth of field",false,"LookLensSection");
  var dof=Props.Toggle(lens,"Depth of field","CompositionDepthOfField",on=>Change(v=>v with{DepthOfField=on}),"Lens blur, evaluated by the path tracer (Rendered view and traced renders)");refresh.Add(s=>dof.IsChecked=s.DepthOfField);
  var auto=Props.Toggle(lens,"Focus at screen centre","CompositionAutoFocus",on=>Change(v=>v with{AutoFocus=on}));refresh.Add(s=>{auto.IsChecked=s.AutoFocus;auto.IsEnabled=s.DepthOfField;});
  var distance=Field(lens,"Focus distance","CompositionFocusDistance",.1,1000,.1,1,"m",s=>s.FocusDistanceCm/100,(s,v)=>s with{FocusDistanceCm=v*100},"lens.focus");refresh.Add(s=>distance.IsEnabled=s.DepthOfField&&!s.AutoFocus);
  var aperture=Field(lens,"Aperture","CompositionAperture",.4,32,.1,1,"f/",s=>s.ApertureFStop,(s,v)=>s with{ApertureFStop=v},"lens.aperture");refresh.Add(s=>aperture.IsEnabled=s.DepthOfField);
  lens.Children.Add(Props.Note("Visible in the Rendered viewport and in path-traced renders."));
  Refresh();
 }
 ValueField Field(Panel parent,string label,string name,double min,double max,double step,int decimals,string unit,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,string key)
 {var f=new ValueField(name,min,max,step,decimals,unit);Props.KeyRow(parent,label,f,keys.Add(key,f,m=>f.KeyState=m));fields.Add(f);f.ValueChanged+=v=>Change(s=>edit(s,v),f.DragGesture);f.DragCancelled+=t=>{keys.CancelGesture(t);Refresh();};refresh.Add(s=>f.SetValue(read(s)));return f;}
}
