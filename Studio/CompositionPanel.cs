using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// Look: colour, exposure, finish, lens flare and depth of field applied live to the viewport (Lit/Rendered) and to every render. Sun,
// fog and air live in Scene; render-only sampling lives in the Render window. Each section has a one-line readout while collapsed and a
// reset that restores its values (effect on/off switches stay as they are). Focus aids are a viewport overlay only, never rendered.
sealed class CompositionPanel : StackPanel
{
 readonly List<Action<CompositionSettings>> refresh=[];readonly List<ValueField> fields=[];
 readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> set;readonly SceneKeyRows keys;bool updating;readonly PresetBar presets;readonly Segmented aid;int focusAid;
 Button? gunFocusButton;
 // The amount the World style header switch brings back.
 double lastWhite=1;
 public event EventHandler? SettingsChanged;public event Action<int>? FocusAidChanged;public event Action? FocusSelectedPlayerRequested,FocusGunRequested;public event Action<string>? Message;
 internal event Action<CompositionSettings,CompositionSettings>? PresetApplied;
 internal Func<string,string,string?> PresetPrompt {get;set;}=(title,value)=>null;internal Func<string,bool> PresetConfirm {get;set;}=_=>true;
 internal Func<bool> CanFocusGun {get;set;}=()=>false;
 internal void RefreshGunFocusAvailability(){if(gunFocusButton is{} button)button.IsEnabled=Shown().DepthOfField&&CanFocusGun();}
 internal PresetBar Presets=>presets;internal SceneKeyRows Keys=>keys;
 internal int FocusAid{get=>focusAid;set{var v=Math.Clamp(value,0,3);if(v==focusAid&&aid.Selected==v)return;focusAid=v;aid.Selected=v;FocusAidChanged?.Invoke(v);}}
 public CompositionSettings Capture()=>get() with{};
 // A focus pick goes through the same undo/keyframe transaction as editing the distance field.
 internal void SetFocusDistanceCm(double distance){if(!double.IsFinite(distance)||distance<10||distance>100000)return;Change(s=>s with{AutoFocus=false,FocusTarget=0,FocusDistanceCm=distance});}
 (int Id,string Name)[] focusTargets=[],focusItems=[];Action showFocusTargets=()=>{};
 internal void SetFocusTargets((int Id,string Name)[] targets){if(targets.SequenceEqual(focusTargets))return;focusTargets=targets;var was=updating;updating=true;try{showFocusTargets();}finally{updating=was;}}
 // Auto exposure: the studio feeds the viewport's metered exposure a few times a second; the greyed Exposure field and the section readout show it.
 double? metered;Action<CompositionSettings> showMetered=_=>{};
 internal double? MeteredExposure=>metered;
 internal void ShowMeteredExposure(double? ev){ev=ev is { } e&&double.IsFinite(e)?Math.Round(e,2):null;if(Nullable.Equals(ev,metered))return;metered=ev;showMetered(keys.Shown());Props.RefreshHeaders(this);}
 public void Restore(CompositionSettings? settings){foreach(var f in fields)f.Cancel();var restored=settings is null?new CompositionSettings():settings with{};restored.Validate();set(restored);presets.ForgetActive();Refresh();}
 public void Refresh(){updating=true;try{var s=keys.Shown();foreach(var action in refresh)action(s);keys.Refresh();presets.Refresh();Props.RefreshHeaders(this);}finally{updating=false;}}
 public bool CommitPendingEdits(){var valid=true;foreach(var f in fields)valid=f.CommitPending()&&valid;return valid;}
 internal ValueField FieldForChecks(string name)=>fields.First(f=>f.Name==name);
 internal Segmented FocusAidControl=>aid;
 // While a property is animated an edit keys it at the playhead; otherwise it changes the Look value (SceneKeyRows.Apply).
 void Change(Func<CompositionSettings,CompositionSettings> edit,object? gesture=null)
 {if(updating)return;if(!keys.Apply(edit,gesture))return;Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 void ChangeGroup(string name,Func<CompositionSettings,CompositionSettings> edit)
 {if(updating||!keys.ApplyGroup(name,edit))return;Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);}
 // Resets and presets act on the Look values and never add keys (an animated property keeps its keys).
 void ChangeValues(Func<CompositionSettings,CompositionSettings> edit)
 {foreach(var f in fields)f.Cancel();if(updating)return;if(keys.ApplyToValues(edit))SettingsChanged?.Invoke(this,EventArgs.Empty);Refresh();}
 void ApplyPresetValues(CompositionSettings value){var before=Capture();ChangeValues(_=>value);var after=Capture();if(after!=before)PresetApplied?.Invoke(before,after);}
 // Section readouts show the values at the playhead.
 CompositionSettings Shown()=>keys.Shown();
 static string N(double v,string format)=>v.ToString(format,CultureInfo.InvariantCulture);
 // The key toggle of a switch row: the label goes semi-bold on a key.
 KeyToggle SwitchKey(string id,CheckBox box)=>keys.Add(id,box,m=>box.FontWeight=m==KeyMark.OnKey?FontWeights.SemiBold:FontWeights.Normal);
 static readonly CompositionSettings Defaults=new();
 internal static readonly (string Name,Func<CompositionSettings,CompositionSettings> Apply)[] FlarePresets=
 [
  ("Cinematic",s=>ResetFlare(s) with{LensFlare=true}),
  ("Anamorphic",s=>ResetFlare(s) with{LensFlare=true,FlareGhosts=2,FlareHalo=.1,FlareStreak=2,FlareStreakLength=.9,FlareTint=3,FlareStreakTint=0}),
  ("Classic",s=>ResetFlare(s) with{LensFlare=true,FlareModel=1,FlareGhosts=8,FlareHalo=1.2,FlareStreak=0}),
  ("Subtle",s=>ResetFlare(s) with{LensFlare=true,FlareIntensity=.6,FlareGhosts=3,FlareHalo=.25,FlareStreak=.3})
 ];
 internal static CompositionSettings ResetExposure(CompositionSettings s)=>s with{ExposureEv=0,AutoExposureSpeed=Defaults.AutoExposureSpeed,AutoExposureCompensation=0};
 internal static CompositionSettings ResetColour(CompositionSettings s)=>s with{Temperature=0,Tint=0,Contrast=1,Saturation=1};
 internal static CompositionSettings ResetFinish(CompositionSettings s)=>s with{Bloom=0,Vignette=0,LetterboxAspect=0,ChromaticAberration=0,GrainAmount=0,GrainSizePx=Defaults.GrainSizePx,GrainColour=false,GrainSeed=0};
 internal Func<(double X,double Y,double Z)?>? FlarePinPoint {get;set;}
 internal static CompositionSettings ResetFlare(CompositionSettings s)=>s with{FlareModel=Defaults.FlareModel,FlareAnchor=Defaults.FlareAnchor,FlareAnchorX=Defaults.FlareAnchorX,FlareAnchorY=Defaults.FlareAnchorY,FlareIntensity=Defaults.FlareIntensity,FlareThreshold=Defaults.FlareThreshold,FlareGhosts=Defaults.FlareGhosts,FlareHalo=Defaults.FlareHalo,FlareStreak=Defaults.FlareStreak,FlareStreakLength=Defaults.FlareStreakLength,FlareStreakThickness=Defaults.FlareStreakThickness,FlareSun=Defaults.FlareSun,FlareTint=0,FlareStreakTint=0};
 internal static CompositionSettings ResetDepth(CompositionSettings s)=>s with{AutoFocus=true,FocusTarget=0,FocusPull=null,FocusDistanceCm=Defaults.FocusDistanceCm,ApertureFStop=Defaults.ApertureFStop,BlurStrength=Defaults.BlurStrength};
 static string WhiteBalance(CompositionSettings s)=>s.Tint!=0?"Custom balance":Math.Abs(s.Temperature)<.0001?"":Math.Abs(s.Temperature-.55)<.0001?"Warm":Math.Abs(s.Temperature+.55)<.0001?"Cold":s.Temperature>0?"Warmer":"Cooler";
 static string Join(IEnumerable<string> parts,string none){var list=parts.Where(p=>p.Length>0).ToArray();return list.Length==0?none:string.Join(" · ",list);}
 public CompositionPanel(Func<CompositionSettings>? get=null,Action<CompositionSettings>? set=null)
 {
  if((get is null)!=(set is null))throw new ArgumentException("Composition editing needs both a reader and a writer.");this.get=get??(()=>RenderSettings.CaptureComposition());this.set=set??(s=>RenderSettings.Composition=s);
  Name="LookPanel";Margin=new(0,0,0,8);keys=new(this.get,this.set);keys.Edited+=()=>{Refresh();SettingsChanged?.Invoke(this,EventArgs.Empty);};
  var top=new StackPanel{Margin=new(12,6,6,4)};presets=new PresetBar(PresetKind.Look,"LookPreset",Capture,ApplyPresetValues,(t,v)=>PresetPrompt(t,v),m=>PresetConfirm(m));presets.Message+=m=>Message?.Invoke(m);Props.Wide(Props.Row(top,"Preset",presets,"Load a look or save your own: colour, exposure, finish and lens character. Existing animation keys stay in place."));Children.Add(top);
  // ---- viewport
  var view=Props.Section(this,"Viewport",false,"LookViewportSection",()=>Shown().PreviewEnabled?"Look shown":"Look hidden");
  var show=Props.Toggle(view,"Show look in viewport","CompositionPreview",on=>Change(v=>v with{PreviewEnabled=on}),"Grade the live viewport with these settings. Renders always use them.");refresh.Add(s=>show.IsChecked=s.PreviewEnabled);
  var lowNoise=Props.Toggle(view,"Low-noise sampling","CompositionLowNoise",on=>Change(v=>v with{LowNoiseSampling=on}),"Rendered view and path-traced renders: stratified samples, cleaner at the same sample count and time. Off matches earlier renders exactly.");refresh.Add(s=>lowNoise.IsChecked=s.LowNoiseSampling);
  Field(view,"Motion blur","CompositionLiveMotionBlur",0,1.5,.05,2,"",s=>s.LiveMotionBlur,(s,v)=>s with{LiveMotionBlur=v},"Smears the live picture along the movement of the camera and the players. 0 is off, 1 is a shutter open for 1/60 s. Your own gun stays sharp. Videos use Motion blur in the Render window instead.");
  void ResetLook()=>ChangeValues(old=>SceneEnvironmentEdits.PreserveEnvironment(old,new(){PreviewEnabled=old.PreviewEnabled,TracedPreview=old.TracedPreview,PreviewSamples=old.PreviewSamples,AdaptiveSampling=old.AdaptiveSampling,NoiseThreshold=old.NoiseThreshold,MinimumSamples=old.MinimumSamples,LowNoiseSampling=old.LowNoiseSampling,LiveMotionBlur=old.LiveMotionBlur}));
  // ---- exposure
  var exposure=Props.Section(this,"Exposure",true,"LookExposureSection",()=>{var s=Shown();return s.AutoExposure?"Auto"+(metered is { } m?" "+N(m,"+0.00;-0.00;0")+" EV":"")+(s.AutoExposureCompensation!=0?" (comp "+N(s.AutoExposureCompensation,"+0.0;-0.0")+")":""):N(s.ExposureEv,"+0.00;-0.00;0")+" EV";},
   ()=>ChangeValues(ResetExposure),()=>{var s=Capture();return ResetExposure(s)!=s;});
  var manual=Field(exposure,"Exposure","CompositionExposure","look.exposure",-4,4,.05,2,"EV",s=>s.ExposureEv,(s,v)=>s with{ExposureEv=v},"Manual exposure in stops. While auto exposure is on, this shows the metered exposure of the viewport (read-only).");
  showMetered=s=>manual.SetValue(s.AutoExposure&&metered is { } m?m:s.ExposureEv);refresh.Add(s=>{manual.IsEnabled=!s.AutoExposure;showMetered(s);});
  var autoExposure=Props.ToggleKey(exposure,"Auto exposure","CompositionAutoExposure",b=>SwitchKey("look.auto-exposure",b),on=>Change(v=>v with{AutoExposure=on}),"Meter each frame and adapt to mid-grey like a camera (centre-weighted, 10th–90th percentile). Off in the game: the map pins its exposure.");refresh.Add(s=>autoExposure.IsChecked=s.AutoExposure);
  var compensation=Field(exposure,"Compensation","CompositionAutoExposureCompensation","look.auto-compensation",-4,4,.1,1,"EV",s=>s.AutoExposureCompensation,(s,v)=>s with{AutoExposureCompensation=v},"Brighter or darker than the metered exposure");
  var speed=Field(exposure,"Adapt speed","CompositionAutoExposureSpeed","look.auto-speed",.05,30,.1,1,"EV/s",s=>s.AutoExposureSpeed,(s,v)=>s with{AutoExposureSpeed=v},"How fast exposure follows the light during playback and rendered sequences; stills and paused frames are fully adapted");
  refresh.Add(s=>{compensation.IsEnabled=s.AutoExposure;speed.IsEnabled=s.AutoExposure;});
  // ---- colour
  var colour=Props.Section(this,"Colour",true,"LookColourSection",()=>{var s=Shown();return Join([WhiteBalance(s),s.Contrast!=1?"contrast "+N(s.Contrast,"0.00"):"",s.Saturation!=1?"saturation "+N(s.Saturation,"0.00"):""],"Neutral");},
   ()=>ChangeValues(ResetColour),()=>{var s=Capture();return ResetColour(s)!=s;});
  var preset=Props.Choice("CompositionPreset",["Neutral","Warm","Cold","Custom"],i=>{if(i is >=0 and <=2)ChangeGroup("WhiteBalance",v=>v with{Temperature=i switch{1=>.55,2=>-.55,_=>0},Tint=0});});Props.KeyRow(colour,"White balance",preset,keys.AddGroup("WhiteBalance","White balance",preset,["look.temperature","look.tint"]));
  refresh.Add(s=>preset.SelectedIndex=s.Tint!=0?3:Math.Abs(s.Temperature)<.0001?0:Math.Abs(s.Temperature-.55)<.0001?1:Math.Abs(s.Temperature+.55)<.0001?2:3);
  Field(colour,"Temperature","CompositionTemperature","look.temperature",-1,1,.01,2,"",s=>s.Temperature,(s,v)=>s with{Temperature=v});
  Field(colour,"Tint","CompositionTint","look.tint",-1,1,.01,2,"",s=>s.Tint,(s,v)=>s with{Tint=v});
  Field(colour,"Contrast","CompositionContrast","look.contrast",0,2,.01,2,"",s=>s.Contrast,(s,v)=>s with{Contrast=v});
  Field(colour,"Saturation","CompositionSaturation","look.saturation",0,2,.01,2,"",s=>s.Saturation,(s,v)=>s with{Saturation=v});
  // ---- world style: this changes world materials before lighting, leaving character and weapon materials in colour.
  var useWhite=new CheckBox{Name="CompositionWhiteWorldEnabled",Focusable=false,ToolTip="White world on or off (off sets it to 0; on brings the last amount back)"};
  useWhite.Checked+=(s,e)=>Change(v=>v.WhiteWorldAmount>0?v:v with{WhiteWorldAmount=lastWhite});useWhite.Unchecked+=(s,e)=>Change(v=>{if(v.WhiteWorldAmount>0)lastWhite=v.WhiteWorldAmount;return v with{WhiteWorldAmount=0};});refresh.Add(s=>useWhite.IsChecked=s.WhiteWorldAmount>0);
  var worldStyle=Props.Section(this,"World style",false,"LookWorldStyleSection",()=>Shown().WhiteWorldAmount>0?"White world "+N(Shown().WhiteWorldAmount*100,"0")+"%":"Original map",
   ()=>ChangeValues(s=>s with{WhiteWorldAmount=0,WhiteWorldShadowDepthOffset=0,WhiteWorldReflectionAmount=0,WhiteWorldReflectionSoftness=0,PaintBleached=false,PlayerOverlap=false}),()=>Capture().WhiteWorldAmount!=0||Capture().WhiteWorldShadowDepthOffset!=0||Capture().WhiteWorldReflectionAmount!=0||Capture().WhiteWorldReflectionSoftness!=0||Capture().PaintBleached||Capture().PlayerOverlap,useWhite);
  Field(worldStyle,"White world","CompositionWhiteWorldAmount","look.white-world",0,1,.01,2,"",s=>s.WhiteWorldAmount,(s,v)=>s with{WhiteWorldAmount=v},"Fade the map and sky toward white while players, weapons, blood and effects keep their colours. Map lighting, normals and shadows keep a sense of depth. Use the diamond to key 0 before a kill and 1 after it; add a final key to keep the look until the end of the shot.");
  Field(worldStyle,"Shadow depth","CompositionWhiteWorldShadowDepth","look.white-world-shadow-depth",0,2,.05,2,"×",s=>1+s.WhiteWorldShadowDepthOffset,(s,v)=>s with{WhiteWorldShadowDepthOffset=v-1},"White-map shading: 0 = flat white, 1 = the original depth, 2 = deeper shadows. Acts only while White world is above zero; players, weapons and effects keep their materials. The diamond animates this control independently.");
  Field(worldStyle,"Floor reflections","CompositionWhiteWorldReflections","look.white-world-reflections",0,1,.01,2,"",s=>s.WhiteWorldReflectionAmount,(s,v)=>s with{WhiteWorldReflectionAmount=v},"Glossy reflections on upward-facing map surfaces while White world is active. Players and weapons keep their colours in the reflection. The Lit viewport and Fast renders reflect what is on screen; path-traced renders trace the whole scene.");
  Field(worldStyle,"Reflection softness","CompositionWhiteWorldReflectionSoftness","look.white-world-reflection-softness",0,1,.01,2,"",s=>s.WhiteWorldReflectionSoftness,(s,v)=>s with{WhiteWorldReflectionSoftness=v},"0 = sharp mirror, 1 = broad, soft reflection. Try Floor reflections 0.35 and softness 0.2 for a polished white floor. Higher softness needs more samples in path-traced renders.");
  var paintKeeps=Props.ToggleKey(worldStyle,"Paint keeps its colours","CompositionPaintWhiteWorld",b=>SwitchKey("look.paint-colours",b),on=>Change(v=>v with{PaintBleached=!on}),"Spray paint and image sprays whose own 'Show in white world' is on keep their colours over White world. Off: all paint bleaches with the map, leaving a faint imprint.");refresh.Add(s=>paintKeeps.IsChecked=!s.PaintBleached);
  var playerOverlap=Props.ToggleKey(worldStyle,"Player overlap","CompositionPlayerOverlap",b=>SwitchKey("look.player-overlap",b),on=>Change(v=>v with{PlayerOverlap=on}),"Draw every player and their gun over the white map, so walls and props never cover them. Effects still cover players as usual. Acts only while White world is above 0, in the Lit and Rendered viewports and in Fast and path-traced renders.");refresh.Add(s=>{playerOverlap.IsChecked=s.PlayerOverlap;playerOverlap.IsEnabled=s.WhiteWorldAmount>0;});
  Props.Tip(worldStyle,"White world keeps players, weapons and effects in colour. Floor reflections show in the Lit viewport, Fast renders and path-traced renders. Try reflections 0.35 and softness 0.2 for a polished floor.");
  // ---- finish
  var finish=Props.Section(this,"Finish",false,"LookFinishSection",()=>{var s=Shown();return Join([s.Bloom>0?"bloom "+N(s.Bloom,"0.00"):"",s.Vignette>0?"vignette "+N(s.Vignette,"0.00"):"",s.ChromaticAberration>0?"CA "+N(s.ChromaticAberration,"0.00"):"",s.GrainAmount>0?(s.GrainColour?"colour grain ":"grain ")+N(s.GrainAmount,"0.00"):"",s.LetterboxAspect>0?N(s.LetterboxAspect,"0.00")+" : 1":""],"Clean");},
   ()=>ChangeValues(ResetFinish),()=>{var s=Capture();return ResetFinish(s)!=s;});
  Field(finish,"Bloom","CompositionBloom","look.bloom",0,2,.01,2,"",s=>s.Bloom,(s,v)=>s with{Bloom=v});
  Field(finish,"Vignette","CompositionVignette","look.vignette",0,1,.01,2,"",s=>s.Vignette,(s,v)=>s with{Vignette=v});
  Field(finish,"Aberration","CompositionAberration","look.aberration",0,1,.01,2,"",s=>s.ChromaticAberration,(s,v)=>s with{ChromaticAberration=v},"Lateral chromatic aberration: red and blue split toward the frame edges");
  var ratios=new(double Value,string Label)[]{(0,"Off"),(1.85,"1.85 : 1"),(2.35,"2.35 : 1"),(2.39,"2.39 : 1")};var bars=Props.Choice("CompositionLetterbox",ratios.Select(v=>v.Label).ToArray(),i=>Change(v=>v with{LetterboxAspect=ratios[i].Value}));Props.KeyRow(finish,"Letterbox",bars,keys.Add("look.letterbox",bars,_=>{}));
  refresh.Add(s=>bars.SelectedIndex=Array.FindIndex(ratios,v=>Math.Abs(v.Value-s.LetterboxAspect)<.001));
  var grain=Field(finish,"Grain","CompositionGrain","look.grain",0,1,.01,2,"",s=>s.GrainAmount,(s,v)=>s with{GrainAmount=v},"Film grain, strongest in the midtones; applied last on the output pixels");
  var grainType=new Segmented("CompositionGrainType");grainType.Add("Mono","Monochrome grain","CompositionGrainMono");grainType.Add("Colour","Independent grain per colour channel","CompositionGrainColour");grainType.SelectionChanged+=i=>Change(v=>v with{GrainColour=i==1});Props.KeyRow(finish,"Grain type",grainType,keys.Add("look.grain-colour",grainType,_=>{}));
  var grainSize=Field(finish,"Grain size","CompositionGrainSize","look.grain-size",.5,6,.05,2,"px",s=>s.GrainSizePx,(s,v)=>s with{GrainSizePx=v},"Grain size in pixels at 1080 lines; scaled with the output height");
  var seed=Field(finish,"Grain seed","CompositionGrainSeed","look.grain-seed",0,99999,1,0,"",s=>s.GrainSeed,(s,v)=>s with{GrainSeed=(int)Math.Round(v)},"Changes the grain pattern; the same seed renders the same grain every time");
  refresh.Add(s=>{grainType.Selected=s.GrainColour?1:0;grainType.IsEnabled=s.GrainAmount>0;grainSize.IsEnabled=s.GrainAmount>0;seed.IsEnabled=s.GrainAmount>0;});
  // ---- lens flare
  var flare=new CheckBox{Name="CompositionLensFlare",Focusable=false,ToolTip="Lens flare: ghosts, halo and an anamorphic streak from the sun and small bright lights. An authored effect, not VALORANT's: the map's post-process volumes do not turn a lens flare on."};
  flare.Checked+=(s,e)=>Change(v=>v with{LensFlare=true});flare.Unchecked+=(s,e)=>Change(v=>v with{LensFlare=false});
  var lens=Props.Section(this,"Lens",false,"LookFlareSection",()=>{var s=Shown();return !s.LensFlare?"No flare":Join([s.ClassicFlare?"Classic":"",N(s.FlareIntensity,"0.00")+"×",s.FlareGhosts>0?s.FlareGhosts+" ghosts":"",s.FlareHalo>0?"halo":"",s.FlareStreak>0?"streak":"",LensFlareMath.Tints[s.FlareTint].Name.ToLowerInvariant()],"Flare");},
   ()=>ChangeValues(ResetFlare),()=>{var s=Capture();return ResetFlare(s)!=s;},flare,keys.Add("lens.flare-on",flare,_=>{}));
  refresh.Add(s=>flare.IsChecked=s.LensFlare);
  var looks=new ButtonStrip(FlarePresets.Select((p,i)=>Props.Command(p.Name,"CompositionFlarePreset"+i,()=>ChangeGroup("FlareLook",p.Apply),p.Name+" flare: resets the flare controls to this look")));
  Props.KeyRow(lens,"Preset",looks,keys.AddGroup("FlareLook","Flare look",looks,["lens.flare-on","lens.flare-model","lens.flare-intensity","lens.flare-threshold","lens.flare-ghosts","lens.flare-halo","lens.flare-streak","lens.flare-length","lens.flare-thickness","lens.flare-sun","lens.flare-anchor","lens.flare-anchor-x","lens.flare-anchor-y","lens.flare-tint","lens.flare-streak-tint"]));
  var flareFields=new List<FrameworkElement>{looks};
  var flareModel=Props.Choice("CompositionFlareModel",LensFlareMath.Models,i=>Change(v=>v with{FlareModel=i}));Props.KeyRow(lens,"Model",flareModel,keys.Add("lens.flare-model",flareModel,_=>{}),"Current preserves the original exposure-sensitive response. Classic finds lights before the look's exposure and colour changes, with direct flare strength.");refresh.Add(s=>flareModel.SelectedIndex=s.FlareModel);flareFields.Add(flareModel);
  flareFields.Add(Field(lens,"Intensity","CompositionFlareIntensity","lens.flare-intensity",0,2,.01,2,"",s=>s.FlareIntensity,(s,v)=>s with{FlareIntensity=v},"Strength of the whole flare; it never pushes the frame past white"));
  flareFields.Add(Field(lens,"Threshold","CompositionFlareThreshold","lens.flare-threshold",.5,1,.005,3,"",s=>s.FlareThreshold,(s,v)=>s with{FlareThreshold=v},"Brightness a light must reach to flare; higher keeps only the brightest lights. Classic uses neutral light with higher sensitivity, so changing exposure does not move the threshold. 1 turns the flare off."));
  flareFields.Add(Field(lens,"Sun","CompositionFlareSun","lens.flare-sun",0,2,.01,2,"",s=>s.FlareSun,(s,v)=>s with{FlareSun=v},"How strongly the sun flares when it is in view and not blocked"));
  flareFields.Add(Field(lens,"Ghosts","CompositionFlareGhosts","lens.flare-ghosts",0,LensFlareMath.MaxGhosts,1,0,"",s=>s.FlareGhosts,(s,v)=>s with{FlareGhosts=(int)Math.Round(v)},"Reflections along the line through the frame centre"));
  flareFields.Add(Field(lens,"Halo","CompositionFlareHalo","lens.flare-halo",0,2,.01,2,"",s=>s.FlareHalo,(s,v)=>s with{FlareHalo=v},"The ring around the frame centre"));
  flareFields.Add(Field(lens,"Streak","CompositionFlareStreak","lens.flare-streak",0,4,.01,2,"",s=>s.FlareStreak,(s,v)=>s with{FlareStreak=v},"Horizontal anamorphic streak"));
  flareFields.Add(Field(lens,"Streak length","CompositionFlareStreakLength","lens.flare-length",.05,1.5,.01,2,"",s=>s.FlareStreakLength,(s,v)=>s with{FlareStreakLength=v},"Streak reach as a share of the frame width"));
  flareFields.Add(Field(lens,"Streak thickness","CompositionFlareStreakThickness","lens.flare-thickness",.1,8,.05,2,"×",s=>s.FlareStreakThickness,(s,v)=>s with{FlareStreakThickness=v},"Vertical spread of the streak, separate from its length and strength. 1× keeps the original spread; smaller values tighten it toward the light source, larger values soften and widen it."));
  var anchor=Props.Choice("CompositionFlareAnchor",["Sun","Screen point","World point"],i=>Change(v=>v with{FlareAnchor=i}));Props.KeyRow(lens,"Anchor",anchor,keys.Add("lens.flare-anchor",anchor,_=>{}),"Where the flare comes from: the sun, a fixed point on screen, or a point pinned in the world. Bright lights in the frame still flare.");refresh.Add(s=>anchor.SelectedIndex=s.FlareAnchor);flareFields.Add(anchor);
  flareFields.Add(Field(lens,"Screen X","CompositionFlareAnchorX","lens.flare-anchor-x",0,1,.005,3,"",s=>s.FlareAnchorX,(s,v)=>s with{FlareAnchorX=v},"Screen point, left (0) to right (1)"));
  flareFields.Add(Field(lens,"Screen Y","CompositionFlareAnchorY","lens.flare-anchor-y",0,1,.005,3,"",s=>s.FlareAnchorY,(s,v)=>s with{FlareAnchorY=v},"Screen point, top (0) to bottom (1)"));
  var pin=Props.Command("Pin world point in view","CompositionFlarePin",()=>{if(FlarePinPoint?.Invoke() is { } at)Change(v=>v with{LensFlare=true,FlareAnchor=2,FlareAnchorWorldX=at.X,FlareAnchorWorldY=at.Y,FlareAnchorWorldZ=at.Z});},"Pins the flare 20 m ahead along the centre of the view; it then stays at that place as the camera moves");Props.Buttons(lens,pin);flareFields.Add(pin);
  flareFields.Add(Field(lens,"World X","CompositionFlareWorldX","lens.flare-world-x",-1e6,1e6,1,1,"cm",s=>s.FlareAnchorWorldX,(s,v)=>s with{FlareAnchorWorldX=v}));
  flareFields.Add(Field(lens,"World Y","CompositionFlareWorldY","lens.flare-world-y",-1e6,1e6,1,1,"cm",s=>s.FlareAnchorWorldY,(s,v)=>s with{FlareAnchorWorldY=v}));
  flareFields.Add(Field(lens,"World Z","CompositionFlareWorldZ","lens.flare-world-z",-1e6,1e6,1,1,"cm",s=>s.FlareAnchorWorldZ,(s,v)=>s with{FlareAnchorWorldZ=v}));
  var tint=Props.Choice("CompositionFlareTint",[..LensFlareMath.Tints.Select(t=>t.Name)],i=>Change(v=>v with{FlareTint=i}));Props.KeyRow(lens,"Tint",tint,keys.Add("lens.flare-tint",tint,_=>{}),"Colour of the ghosts and halo");refresh.Add(s=>tint.SelectedIndex=s.FlareTint);flareFields.Add(tint);
  var streakTint=Props.Choice("CompositionFlareStreakTint",[..LensFlareMath.StreakTints.Select(t=>t.Name)],i=>Change(v=>v with{FlareStreakTint=i}));Props.KeyRow(lens,"Streak tint",streakTint,keys.Add("lens.flare-streak-tint",streakTint,_=>{}),"Colour of the streak");refresh.Add(s=>streakTint.SelectedIndex=s.FlareStreakTint);flareFields.Add(streakTint);
  refresh.Add(s=>{foreach(var f in flareFields)f.IsEnabled=s.LensFlare;});
  Props.Tip(lens,"Classic keeps flare strength independent of exposure. Use a Screen point or World point anchor to place a flare directly. Aim the Sun anchor toward the visible sun; a flat bright sky alone does not create a flare.");
  // ---- depth of field (path traced) and its viewport-only focus aids
  var dof=new CheckBox{Name="CompositionDepthOfField",Focusable=false,ToolTip="Depth of field: lens blur. Fast depth-based preview in Lit; physical lens sampling in Rendered and traced renders"};
  dof.Checked+=(s,e)=>Change(v=>v with{DepthOfField=true});dof.Unchecked+=(s,e)=>Change(v=>v with{DepthOfField=false});
  var dofBody=Props.Section(this,"Depth of field",false,"LookLensSection",()=>{var s=Shown();return !s.DepthOfField?"Off":"f/"+N(s.ApertureFStop,"0.0")+" · "+(s.FocusTarget!=0?"follows "+FocusTracking.Name(s.FocusTarget):s.AutoFocus?"centre auto":"manual "+N(s.FocusDistanceCm/100,s.FocusDistanceCm<100?"0.000":"0.0")+" m")+(s.BlurStrength!=1?" · "+N(s.BlurStrength,"0.#")+"×":"")+(focusAid>0?" · aid":"");},
   ()=>ChangeValues(ResetDepth),()=>{var s=Capture();return ResetDepth(s)!=s;},dof,keys.Add("lens.dof-on",dof,_=>{}));
  refresh.Add(s=>dof.IsChecked=s.DepthOfField);
  // The list is rebuilt when players or actors change (SetFocusTargets); a target that is gone stays visible as missing.
  var follow=new System.Windows.Controls.ComboBox{Name="CompositionFocusTarget",Focusable=false,MaxDropDownHeight=320};showFocusTargets=()=>
  {
   var now=Shown().FocusTarget;(int Id,string Name)[] items=[(0,"Off"),..focusTargets];if(items.All(t=>t.Id!=now))items=[..items,(now,FocusTracking.Name(now))];
   if(!items.SequenceEqual(focusItems)){focusItems=items;follow.ItemsSource=items.Select(t=>t.Name).ToArray();}follow.SelectedIndex=Array.FindIndex(focusItems,t=>t.Id==now);
  };
  follow.SelectionChanged+=(s,e)=>{if(follow.SelectedIndex>=0){var id=focusItems[follow.SelectedIndex].Id;Change(v=>v with{FocusTarget=id,DepthOfField=v.DepthOfField||id!=0});}};
  Props.KeyRow(dofBody,"Follow",follow,keys.Add(FocusTracking.Channel,follow,_=>{}),"Keep the eyes of a player or an actor in focus. Key it on two players for a rack focus");refresh.Add(s=>{showFocusTargets();follow.IsEnabled=s.DepthOfField;});
  var pull=Field(dofBody,"Focus pull","CompositionFocusPull",0,5,.05,2,"s",s=>s.FocusPullSeconds,(s,v)=>s with{FocusPull=v==CompositionSettings.DefaultFocusPull?null:v},"How long the focus takes from one followed target to the next");refresh.Add(s=>pull.IsEnabled=s.DepthOfField&&(s.FocusTarget!=0||keys.IsAnimated(FocusTracking.Channel)));
  var auto=Props.ToggleKey(dofBody,"Continuous centre focus","CompositionAutoFocus",b=>SwitchKey("lens.auto-focus",b),on=>Change(v=>v with{AutoFocus=on}),"Continuously follows world depth at the centre of the screen. The manual distance is ignored while this is on. Focus gun switches to manual focus.");refresh.Add(s=>{auto.IsChecked=s.AutoFocus;auto.IsEnabled=s.DepthOfField&&s.FocusTarget==0;});
  var distance=Field(dofBody,"Focus distance","CompositionFocusDistance","lens.focus",.1,1000,.001,3,"m",s=>s.FocusDistanceCm/100,(s,v)=>s with{FocusDistanceCm=v*100},"Manual forward distance from the camera. A first-person weapon is usually about 0.3–0.8 m away. Drag for centimetres, hold Shift for millimetres, or type a distance.");distance.DragUnitsPerPixel=.01;refresh.Add(s=>distance.IsEnabled=s.DepthOfField&&!s.AutoFocus&&s.FocusTarget==0);
  var gunFocus=gunFocusButton=Props.Command("Focus gun","CompositionFocusGun",()=>FocusGunRequested?.Invoke(),"Switch to manual focus at the actual visible first-person weapon and hands. This keeps their main surfaces in focus and lets the distant world blur.");Props.Row(dofBody,"POV focus",gunFocus);refresh.Add(s=>gunFocus.IsEnabled=s.DepthOfField&&CanFocusGun());
  var selectedFocus=Props.Command("Focus selected player","CompositionFocusSelectedPlayer",()=>FocusSelectedPlayerRequested?.Invoke(),"Set manual focus to the selected player's recorded position at this frame. Choose the player in the player strip first.");Props.Row(dofBody,"Set focus",selectedFocus);refresh.Add(s=>selectedFocus.IsEnabled=s.DepthOfField);
  var aperture=Field(dofBody,"Aperture","CompositionAperture","lens.aperture",.4,32,.1,1,"f/",s=>s.ApertureFStop,(s,v)=>s with{ApertureFStop=v});refresh.Add(s=>aperture.IsEnabled=s.DepthOfField);
  var strength=Field(dofBody,"Blur strength","CompositionBlurStrength","lens.blur-strength",1,100,.1,1,"×",s=>s.BlurStrength,(s,v)=>s with{BlurStrength=v},"1× is the physical lens. Increase this artistic boost for stronger separation with a wide lens or distant subject; it affects Lit, Rendered and exports equally.");strength.DragUnitsPerPixel=.1;refresh.Add(s=>strength.IsEnabled=s.DepthOfField);
  aid=new Segmented("CompositionFocusAid");aid.Add("Off","No focus aid","CompositionFocusAidOff");aid.Add("Focus","Paint what is sharp in green","CompositionFocusAidFocus");aid.Add("Blur","Blur map: near blur red, far blur teal, brighter = blurrier","CompositionFocusAidBlur");aid.Add("Zebra","Light and dark bars over what is sharp","CompositionFocusAidZebra");
  aid.Selected=0;aid.SelectionChanged+=i=>FocusAid=i;Props.KeyRow(dofBody,"Show",aid,null,"Viewport only: the aid is never part of a render or export");refresh.Add(s=>aid.IsEnabled=s.DepthOfField);
  Props.Tip(dofBody,"For a sharp POV weapon, use Focus gun. Continuous centre focus follows the world instead. Start Blur strength near 1×: large boosts also make parts of the weapon fall out of focus.");
  // How the viewer shows the look is not part of the look: it stands below it.
  var viewSection=(UIElement)view.Parent;Children.Remove(viewSection);Children.Add(viewSection);
  Props.PageReset(this,"Reset look","CompositionReset",ResetLook,"Reset colour, exposure, finish and lens. Scene sun, fog and air stay as authored.");
  Refresh();
 }
 ValueField Field(Panel parent,string label,string name,double min,double max,double step,int decimals,string unit,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,string? tip=null)=>Field(parent,label,name,null,min,max,step,decimals,unit,read,edit,tip);
 // key: the scene key channel (SceneKeyCatalog) or null for a property that cannot be animated; the key column stays so values line up.
 ValueField Field(Panel parent,string label,string name,string? key,double min,double max,double step,int decimals,string unit,Func<CompositionSettings,double> read,Func<CompositionSettings,double,CompositionSettings> edit,string? tip=null)
 {var f=new ValueField(name,min,max,step,decimals,unit);Props.KeyRow(parent,label,f,key is null?null:keys.Add(key,f,m=>f.KeyState=m),tip);fields.Add(f);f.ValueChanged+=v=>Change(s=>edit(s,v),f.DragGesture);f.DragCancelled+=t=>{keys.CancelGesture(t);Refresh();};refresh.Add(s=>f.SetValue(read(s)));return f;}
}
