using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ValorantMvm;

// The live surface grades the gameplay renderer. A costly render preview is a separate, explicit command.
sealed class CompositionPanel : StackPanel
{
 readonly List<Action<CompositionSettings>> refresh=[];readonly List<Func<bool>> commit=[];readonly List<Action> clearDrafts=[];
 readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> set;readonly Func<RenderPreviewRequest> previewRequest;
 readonly TextBlock previewStatus;readonly Button preview,cancelPreview;bool updating,previewBusy;
 public event EventHandler? SettingsChanged,PreviewCancelRequested;
 public event EventHandler<RenderPreviewRequest>? PreviewRenderRequested;
 static Brush Res(string key)=>(Brush)Application.Current.FindResource(key);
 static TextBlock Text(string text,bool muted=false)=>new(){Text=text,Foreground=Res(muted?"Muted":"Text"),FontSize=11.5,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 public CompositionSettings Capture()=>get() with{};
 public void Restore(CompositionSettings? settings){foreach(var clear in clearDrafts)clear();var restored=settings is null?new CompositionSettings():settings with{};restored.Validate();set(restored);Refresh();}
 public void SetPreviewStatus(string message)=>SetPreviewStatus(message,false);
 public void SetPreviewStatus(string message,bool busy){previewStatus.Text=message;previewBusy=busy;preview.IsEnabled=!busy;cancelPreview.IsEnabled=busy;}
 public void Refresh(){updating=true;try{var s=Capture();foreach(var action in refresh)action(s);RefreshPreviewRequest();}finally{updating=false;}}
 public void RefreshPreviewRequest(){var detail=Text(previewRequest().Description,true);detail.FontSize=10.5;preview.Content=new StackPanel{Children={Text("Preview render"),detail}};}
 public bool CommitPendingEdits(){var valid=true;foreach(var action in commit)valid=action()&&valid;return valid;}
 void Change(Func<CompositionSettings,CompositionSettings> edit)
 {if(updating)return;var before=Capture();var after=edit(before);if(after==before)return;after.Validate();set(after);Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 public CompositionPanel(Func<CompositionSettings>? get=null,Action<CompositionSettings>? set=null,Func<RenderPreviewRequest>? previewRequest=null)
 {
  if((get is null)!=(set is null))throw new ArgumentException("Composition editing needs both a reader and a writer.");this.get=get??(()=>RenderSettings.CaptureComposition());this.set=set??(s=>RenderSettings.Composition=s);this.previewRequest=previewRequest??(()=>RenderPreviewRequest.Create(Capture(),RenderSettings.Quality,RenderSettings.ExportWidth,RenderSettings.ExportHeight));
  Margin=new(2,2,2,4);
  var heading=new DockPanel{Margin=new(0,0,0,8)};var reset=new Button{Name="CompositionReset",Content="Reset",Padding=new(8,2,8,2),ToolTip="Reset colour, lens and frame settings. Scene sun and fog stay as authored."};DockPanel.SetDock(reset,Dock.Right);heading.Children.Add(reset);heading.Children.Add(Text("Shape the finished frame"));Children.Add(heading);reset.Click+=(s,e)=>{foreach(var clear in clearDrafts)clear();Change(old=>SceneEnvironmentEdits.PreserveEnvironment(old,new(){PreviewEnabled=old.PreviewEnabled,TracedPreview=old.TracedPreview,PreviewSamples=old.PreviewSamples}));Refresh();};
  var show=new CheckBox{Name="CompositionPreview",Content="Show look in viewport",Margin=new(0,0,0,4),ToolTip="Apply colour and framing to the live gameplay renderer. This does not start a render."};Children.Add(show);show.Checked+=(s,e)=>Change(v=>v with{PreviewEnabled=true});show.Unchecked+=(s,e)=>Change(v=>v with{PreviewEnabled=false});refresh.Add(s=>show.IsChecked=s.PreviewEnabled);
  var commandRow=new Grid{Margin=new(0,3,0,4)};commandRow.ColumnDefinitions.Add(new());commandRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});preview=new Button{Name="CompositionRenderPreview",HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new(8,5,8,5),ToolTip="Render this paused frame using the displayed renderer, size and sample count."};commandRow.Children.Add(preview);cancelPreview=new Button{Name="CompositionCancelPreview",Content="Cancel",IsEnabled=false,Margin=new(4,0,0,0),Padding=new(6,3,6,3)};Grid.SetColumn(cancelPreview,1);commandRow.Children.Add(cancelPreview);Children.Add(commandRow);
  previewStatus=Text("Live gameplay view. Preview render is optional.",true);previewStatus.Name="CompositionPreviewStatus";previewStatus.Margin=new(0,0,0,10);Children.Add(previewStatus);
  preview.Click+=(s,e)=>{if(!CommitPendingEdits()){SetPreviewStatus("Check the highlighted number fields.",previewBusy);return;}var request=this.previewRequest();PreviewRenderRequested?.Invoke(this,request);};cancelPreview.Click+=(s,e)=>PreviewCancelRequested?.Invoke(this,EventArgs.Empty);
  StackPanel Section(string title,bool open){var panel=new StackPanel{Margin=new(0,6,0,4)};Children.Add(new Expander{Header=title,IsExpanded=open,Content=panel,Margin=new(0,0,0,6)});return panel;}
  var colour=Section("Colour",true);var preset=new ComboBox{Name="CompositionPreset",ItemsSource=new[]{"Neutral","Warm","Cold","Custom"},MinWidth=90};AddRow(colour,"White balance",preset);preset.SelectionChanged+=(s,e)=>{if(preset.SelectedIndex is >=0 and <=2)Change(v=>v with{Temperature=preset.SelectedIndex switch{1=>.55,2=>-.55,_=>0},Tint=0});};refresh.Add(s=>preset.SelectedIndex=s.Tint!=0?3:Math.Abs(s.Temperature)<.0001?0:Math.Abs(s.Temperature-.55)<.0001?1:Math.Abs(s.Temperature+.55)<.0001?2:3);
  Number(colour,"Exposure","CompositionExposure",-4,4,.1,s=>s.ExposureEv,(s,v)=>s with{ExposureEv=v},"EV");
  Number(colour,"Warm / cold","CompositionTemperature",-1,1,.05,s=>s.Temperature,(s,v)=>s with{Temperature=v});
  Number(colour,"Tint","CompositionTint",-1,1,.05,s=>s.Tint,(s,v)=>s with{Tint=v});
  Number(colour,"Contrast","CompositionContrast",0,2,.05,s=>s.Contrast,(s,v)=>s with{Contrast=v});
  Number(colour,"Saturation","CompositionSaturation",0,2,.05,s=>s.Saturation,(s,v)=>s with{Saturation=v});
  var lens=Section("Lens",true);var dof=new CheckBox{Name="CompositionDepthOfField",Content="Depth of field",Margin=new(0,0,0,5)};lens.Children.Add(dof);dof.Checked+=(s,e)=>Change(v=>v with{DepthOfField=true});dof.Unchecked+=(s,e)=>Change(v=>v with{DepthOfField=false});refresh.Add(s=>dof.IsChecked=s.DepthOfField);
  var focusControls=new StackPanel();lens.Children.Add(focusControls);var auto=new CheckBox{Name="CompositionAutoFocus",Content="Focus at screen centre",Margin=new(0,0,0,5)};focusControls.Children.Add(auto);auto.Checked+=(s,e)=>Change(v=>v with{AutoFocus=true});auto.Unchecked+=(s,e)=>Change(v=>v with{AutoFocus=false});refresh.Add(s=>{auto.IsChecked=s.AutoFocus;focusControls.IsEnabled=s.DepthOfField;});
  var manual=new StackPanel();focusControls.Children.Add(manual);Number(manual,"Focus distance","CompositionFocusDistance",.1,1000,.1,s=>s.FocusDistanceCm/100,(s,v)=>s with{FocusDistanceCm=v*100},"m");refresh.Add(s=>manual.IsEnabled=!s.AutoFocus);
  Number(focusControls,"Aperture","CompositionAperture",.4,32,.1,s=>s.ApertureFStop,(s,v)=>s with{ApertureFStop=v},"f/");var lensHint=Text("Depth of field requires Preview, High or Cinematic quality. Use Preview render to inspect it.",true);lensHint.Margin=new(0,2,0,2);lens.Children.Add(lensHint);
  var finish=Section("Finish & frame",false);Number(finish,"Bloom glow","CompositionBloom",0,2,.05,s=>s.Bloom,(s,v)=>s with{Bloom=v});Number(finish,"Vignette","CompositionVignette",0,1,.05,s=>s.Vignette,(s,v)=>s with{Vignette=v});
  var ratios=new(double Value,string Label)[]{(0,"Off"),(1.85,"1.85 : 1"),(2.35,"2.35 : 1"),(2.39,"2.39 : 1")};var bars=new ComboBox{Name="CompositionLetterbox",ItemsSource=ratios.Select(v=>v.Label).ToArray()};AddRow(finish,"Letterbox",bars);bars.SelectionChanged+=(s,e)=>{if(bars.SelectedIndex>=0)Change(v=>v with{LetterboxAspect=ratios[bars.SelectedIndex].Value});};refresh.Add(s=>bars.SelectedIndex=Array.FindIndex(ratios,v=>Math.Abs(v.Value-s.LetterboxAspect)<.001));
  var sampling=Section("Render sampling",false);var adaptive=new CheckBox{Name="CompositionAdaptiveSampling",Content="Adaptive sampling",Margin=new(0,0,0,5),ToolTip="Stop sampling settled pixels. Quality sets the maximum; disable for a fixed sample count."};sampling.Children.Add(adaptive);adaptive.Checked+=(s,e)=>Change(v=>v with{AdaptiveSampling=true});adaptive.Unchecked+=(s,e)=>Change(v=>v with{AdaptiveSampling=false});refresh.Add(s=>adaptive.IsChecked=s.AdaptiveSampling);
  Number(sampling,"Noise limit","CompositionNoiseThreshold",.001,.1,.001,s=>s.NoiseThreshold,(s,v)=>s with{NoiseThreshold=v});Number(sampling,"Min samples","CompositionMinimumSamples",8,128,1,s=>s.MinimumSamples,(s,v)=>s with{MinimumSamples=(int)Math.Round(v)});sampling.Children.Add(Text("Quality is the maximum sample count. A lower noise limit spends more time on fine detail.",true));
  var sceneHint=Text("Sun and fog live in the Scene panel in your workspace.",true);sceneHint.Margin=new(0,8,0,4);Children.Add(sceneHint);
  Refresh();
 }
 static void AddRow(Panel parent,string label,FrameworkElement control)
 {
  var grid=new Grid{Margin=new(0,0,0,5)};grid.ColumnDefinitions.Add(new(){Width=new GridLength(92)});grid.ColumnDefinitions.Add(new());var text=Text(label,true);text.Margin=new(0,0,6,0);grid.Children.Add(text);Grid.SetColumn(control,1);grid.Children.Add(control);parent.Children.Add(grid);
 }
 void Number(Panel parent,string label,string name,double min,double max,double step,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,string unit="")
 {
  var draft=new NumericSettingDraft(min,max);var field=new StackPanel();var grid=new Grid();grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new GridLength(70)});var slider=new Slider{Name=name,Minimum=min,Maximum=max,SmallChange=step,LargeChange=step*5,TickFrequency=step,IsSnapToTickEnabled=true,VerticalAlignment=VerticalAlignment.Center,MinWidth=38,ToolTip=$"{label}: {min}–{max} {unit}"};grid.Children.Add(slider);var number=new TextBox{Name=name+"Value",FontSize=11,Padding=new(3,2,3,2),TextAlignment=TextAlignment.Right,ToolTip=unit.Length>0?$"{label} ({unit})":label};Grid.SetColumn(number,1);grid.Children.Add(number);field.Children.Add(grid);var error=Text("");error.Foreground=Brushes.Salmon;error.FontSize=10.5;error.Margin=new(0,2,0,0);error.Visibility=Visibility.Collapsed;field.Children.Add(error);AddRow(parent,label,field);
  void Error(){error.Text=draft.Error??"";error.Visibility=draft.Error is null?Visibility.Collapsed:Visibility.Visible;}
  void WriteText(){var wasUpdating=updating;updating=true;try{number.Text=draft.Text;Error();}finally{updating=wasUpdating;}}
  bool Commit(){if(updating||!draft.IsDirty)return draft.Error is null;if(!draft.TryCommit(out var value)){Error();return false;}Change(v=>edit(v,value));WriteText();return true;}
  slider.ValueChanged+=(s,e)=>{if(updating)return;draft.Refresh(e.NewValue,true);Change(v=>edit(v,e.NewValue));WriteText();};number.TextChanged+=(s,e)=>{if(updating)return;draft.Edit(number.Text);Error();};number.LostKeyboardFocus+=(s,e)=>Commit();number.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){Commit();e.Handled=true;}else if(e.Key==Key.Escape){draft.Refresh(read(Capture()),true);WriteText();e.Handled=true;}};
  commit.Add(Commit);clearDrafts.Add(()=>draft.Refresh(read(Capture()),true));refresh.Add(s=>{var value=read(s);slider.Value=value;draft.Refresh(value);number.Text=draft.Text;Error();});
 }
}
