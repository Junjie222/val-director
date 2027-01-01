using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Output only: what to render, quality, size, format, frame rate, folder and sampling. The look (colour, lens, finish) and the scene
// (sun, fog, air) are edited live in the workspace. Cancel never applies the dialog's draft.
sealed class RenderDialog : Window
{
 public enum Target{Still,Shot,Window,Thumbnail}
 public Target Choice {get;private set;}=Target.Still;
 internal PhotographicStillDialog.Selection? PhotographicSettings {get;private set;}
 public bool PhotographicRequested=>PhotographicSettings is not null;
 // Asks for the name of a new render preset; null leaves out saving.
 internal Func<string,string?>? PresetPrompt {get;init;}
 IReadOnlyList<DeliveryPreset> deliveries=[];bool syncingPreset;
 readonly bool photographicAvailable;readonly string? traceless=RenderSettings.TracingProblem;readonly CheckBox photographicFill;bool previewBusy;
 bool PhotographicSelected=>photographicAvailable&&quality.SelectedIndex==RenderSettings.QualityDisplayOrder.Length;
 readonly RadioButton still,thumbnail,shotTarget,windowTarget;readonly SizePicker size;readonly ComboBox preset,quality,format,stillFormat,channels,levels,levelsNone,motionBlur;readonly TextBox folder,rate;readonly CheckBox openFolder,adaptive,lowNoise,cameraData;readonly Button locateEncoder;readonly TextBlock estimate,qualityDetail,previewStatus,formatDetail,stillDetail,expected;
 readonly ValueField noise,minimum;readonly ComboBox samples;readonly Button resetSamples;int? sampleBudget=RenderSettings.CustomSampleBudget;bool syncingSamples;readonly Button previewButton,cancelPreview;
 readonly Image previewImage=new(){Name="RenderPreviewImage",Stretch=Stretch.Uniform};
 readonly TextBlock previewPlaceholder=Label("Preview this paused frame at the chosen quality",true);
 CompositionSettings draft=RenderSettings.CaptureComposition();
 RenderPassSettings passes=RenderSettings.Passes;
 public RenderPassSettings Passes=>passes;
 readonly Dictionary<(RenderLayer,RenderPass),CheckBox> passBoxes=[];readonly TextBlock passSummary=new(){Name="RenderPassesSummary",FontSize=11,VerticalAlignment=VerticalAlignment.Center};
 public CompositionSettings DraftComposition=>draft with{};
 public event EventHandler<RenderPreviewRequest>? PreviewRenderRequested;
 public event EventHandler? PreviewCancelRequested,DraftChanged;
 readonly long shotMs,windowMs;
 VideoFrameRate? displayedRate;RenderTimeEstimate? traceTime;Action? refreshTiming;
 static Brush Res(string key)=>(Brush)Application.Current.FindResource(key);
 static TextBlock Label(string text,bool muted=false,double size=12)=>new(){Text=text,FontSize=size,Foreground=muted?Res("Muted"):Res("Text"),TextWrapping=TextWrapping.Wrap};
 public bool IncludeCrosshair {get;private set;}
 int? SnapshotSampleBudget()
 {
  if(PhotographicSelected){if(!int.TryParse(samples.Text,out var photoSamples)||photoSamples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(samples),"Samples must be a whole number from 1 to 65536.");return photoSamples;}
  var qi=RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex));if(qi==0)return null;
  if(!int.TryParse(samples.Text,out var value)||value<1||value>RenderSettings.MaximumSampleBudget)throw new ArgumentOutOfRangeException(nameof(samples),"Samples must be a whole number from 1 to 65536.");
  return sampleBudget is null&&value==RenderSettings.EffectiveSamples(qi)?null:value;
 }
 public RenderPreviewRequest CreatePreviewRequest(){if(PhotographicSelected)throw new InvalidOperationException("Choose Render to create a photographic still.");sampleBudget=SnapshotSampleBudget();var target=size.Size;return RenderPreviewRequest.Create(draft,RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex)),target.Width,target.Height,sampleBudget);}
 public void SetPreviewStatus(string text,bool busy=false){previewBusy=busy;previewStatus.Text=PhotographicSelected?"Choose Render to create a photographic still using the settings below.":text;previewButton.IsEnabled=!busy&&!PhotographicSelected;cancelPreview.IsEnabled=busy;}
 public void SetPreviewImage(byte[] pixels,int width,int height){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);bitmap.Freeze();previewImage.Source=bitmap;previewPlaceholder.Visibility=Visibility.Collapsed;}
 public void ClearPreviewImage(){previewImage.Source=null;previewPlaceholder.Visibility=Visibility.Visible;}
 public void SetTraceMetrics(object? metrics){traceTime=RenderTimeEstimate.FromMetrics(metrics);refreshTiming?.Invoke();}
 // Frame count of the work area under a time curve and/or frozen moments, at a frame rate and typed speed; null without either.
 internal Func<VideoFrameRate,double,int>? TimeCurveFrames {get;init;}
 // The same count over the Free camera's own range, which follows its campath keys rather than the work area.
 internal Func<VideoFrameRate,double,int>? ShotTimeCurveFrames {get;init;}
 internal bool CurveSetsSpeed {get;init;}
 public RenderDialog(Window owner,string? shotLabel,long shotDurationMs,string windowLabel,long windowDurationMs,bool sequenceAllowed=true,string? shotUnavailable=null,string? windowDescription=null,bool allowBoth=false,bool? crosshairOption=null,Target? initial=null,bool deliveryFormats=true,bool passesAvailable=true,bool thumbnailAvailable=false,string? shotDescription=null,bool photographicAvailable=false)
 {
  VideoExport.InvalidateEncoderCache();
  photographicAvailable&=traceless is null;this.photographicAvailable=photographicAvailable;
  StackPanel? sampling=null;
  if(!passesAvailable)passes=new();
  Owner=owner;Title="Render";Width=900;Height=740;MinWidth=780;MinHeight=520;MaxHeight=Math.Max(520,SystemParameters.WorkArea.Height-40);ResizeMode=ResizeMode.CanResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;Background=Res("Panel");ShowInTaskbar=false;shotMs=shotDurationMs;windowMs=windowDurationMs;
  StudioWindow.DarkTitle(this);
  var root=new DockPanel();Content=root;var gaps=new MatchGapsLine(this,false);DockPanel.SetDock(gaps,Dock.Top);root.Children.Add(gaps);
  var footer=new DockPanel{Margin=new(16,10,16,14)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);var cancel=new Button{Content="Cancel",MinWidth=90,IsCancel=true};var go=new Button{Name="RenderConfirm",Content="Render",MinWidth=110,IsDefault=true,Style=(Style)Application.Current.FindResource("Primary")};var proof=new Button{Name="RenderProof",Content="Proof",MinWidth=90,Visibility=Visibility.Collapsed,ToolTip="32 samples, up to 960 x 540, complete scene finish"};actions.Children.Add(cancel);actions.Children.Add(proof);actions.Children.Add(go);estimate=Label("",true,11.5);estimate.Margin=new(0,0,14,0);estimate.VerticalAlignment=VerticalAlignment.Center;footer.Children.Add(estimate);
  var columns=new Grid{Margin=new(10,8,10,0)};columns.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});columns.ColumnDefinitions.Add(new(){Width=new GridLength(12)});columns.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(columns);
  var left=new StackPanel();columns.Children.Add(new ScrollViewer{Name="RenderSettingsScroll",Content=left,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  var what=Props.Section(left,"Output",true,"RenderOutputSection");
  RadioButton TargetChoice(string title,string detail,bool enabled=true){var name=Label(title);var description=Label(detail,true,11);return new(){GroupName="what",IsEnabled=enabled,HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new(6,2,0,6),Content=new StackPanel{Children={name,description}}};}
  still=TargetChoice("Current frame","One image of the current camera, in the still format.");still.Name="RenderTargetStill";still.IsChecked=true;what.Children.Add(still);
  // Thumbnail (ThumbnailStill.cs): the current frame as plate + 16-bit players matte + cut-out, in one new folder.
  thumbnail=TargetChoice("Thumbnail","Plate, players matte and cut-out of the current frame, in one folder.",passesAvailable&&thumbnailAvailable);thumbnail.Name="RenderTargetThumbnail";thumbnail.ToolTip="Writes plate.png (the frame), players_matte.png (16-bit matte of the visible players) and cutout.png (the frame with that matte as alpha) at this quality and resolution. Show only one player in the player strip to cut out that player alone.";if(!(passesAvailable&&thumbnailAvailable))thumbnail.Visibility=Visibility.Collapsed;what.Children.Add(thumbnail);
  shotTarget=TargetChoice(shotLabel is null?"Free camera":"Free camera — "+shotLabel,shotLabel is null?shotUnavailable??"Add two camera keys to render a shot.":shotDescription??"The work area with the Free camera.",shotLabel is not null&&sequenceAllowed);shotTarget.Name="RenderTargetShot";what.Children.Add(shotTarget);
  windowTarget=TargetChoice("Player POV — "+windowLabel,windowDescription??"The work area from the player's recorded view.",sequenceAllowed&&(allowBoth||shotLabel is null));windowTarget.Name="RenderTargetPov";what.Children.Add(windowTarget);
  CheckBox? cross=null;if(crosshairOption is bool on){cross=new CheckBox{Content="Include the default VALORANT crosshair in player views",ToolTip="The player's own crosshair is not stored in this replay.",IsChecked=on,Margin=new(6,2,0,6)};what.Children.Add(cross);}
  if(initial==Target.Shot&&shotTarget.IsEnabled)shotTarget.IsChecked=true;else if(initial==Target.Window&&windowTarget.IsEnabled)windowTarget.IsChecked=true;
  var shotAvailable=shotTarget.IsEnabled;var povAvailable=windowTarget.IsEnabled;var thumbAvailable=thumbnail.IsEnabled;
  var lastNonPhotoTarget=shotTarget.IsChecked==true?Target.Shot:windowTarget.IsChecked==true?Target.Window:thumbnail.IsChecked==true?Target.Thumbnail:Target.Still;
  var restoringTarget=false;
  var output=Props.Section(left,"Format",true,"RenderFormatSection");
  // Where the clip is going (DeliveryPresets.cs): size, frame rate and file format in one choice.
  preset=new ComboBox{Name="RenderPreset"};var presetRow=new DockPanel();var savePreset=new Button{Name="RenderPresetSave",Content="Save…",Padding=new(7,2,7,2),Margin=new(4,0,0,0),ToolTip="Keep these settings as a preset"};var deletePreset=new Button{Name="RenderPresetDelete",Content="Delete",Padding=new(7,2,7,2),Margin=new(4,0,0,0),Visibility=Visibility.Collapsed};
  DockPanel.SetDock(savePreset,Dock.Right);DockPanel.SetDock(deletePreset,Dock.Right);presetRow.Children.Add(savePreset);presetRow.Children.Add(deletePreset);presetRow.Children.Add(preset);var presetGrid=Props.DialogRow(output,"Preset",presetRow);
  quality=new ComboBox{Name="RenderQuality",ItemsSource=RenderSettings.QualityDisplayOrder.Where(i=>i==0||traceless is null).Select(i=>RenderSettings.Qualities[i].Label+(i==0?" · recommended for video":" / path traced")).Concat(photographicAvailable?new[]{"Photographic / realistic still"}:Array.Empty<string>()).ToArray(),SelectedIndex=RenderSettings.QualityDisplayRow(RenderSettings.Quality)};Props.DialogRow(output,"Quality",quality);qualityDetail=Props.Note("");output.Children.Add(qualityDetail);
  photographicFill=new CheckBox{Name="RenderPhotographicSoftFill",Content="Soft camera fill",IsChecked=false,Visibility=Visibility.Collapsed,Margin=new(Props.LabelWidth,3,0,6),ToolTip="Optional extra light beside the camera. Leave off to keep the scene's authored lighting."};output.Children.Add(photographicFill);
  size=new SizePicker("Render",RenderSettings.ExportWidth,RenderSettings.ExportHeight);Props.DialogRow(output,"Resolution",size);
  displayedRate=RenderSettings.FrameRate;
  rate=new TextBox{Name="RenderFrameRate",Text=RenderFrameRatePresets.Display(displayedRate.Value),Margin=new(0),ToolTip="Frames per second. Higher rates render more frames (including 240, 480, 600, 1000 fps for resampling). Choose a preset or enter a custom number from 1 to 1000."};var rateRow=new DockPanel();var presets=new Button{Name="RenderFrameRatePresets",Content="Presets ▾",Padding=new(7,2,7,2),Margin=new(4,0,0,0)};DockPanel.SetDock(presets,Dock.Right);rateRow.Children.Add(presets);rateRow.Children.Add(rate);var rateGrid=Props.DialogRow(output,"Frame rate",rateRow);presets.Click+=(s,e)=>{var menu=new ContextMenu();foreach(var value in RenderFrameRatePresets.All){var item=new MenuItem{Header=value.Label};item.Click+=(a,b)=>{rate.Text=value.Display;displayedRate=value.Rate;refreshTiming?.Invoke();};menu.Items.Add(item);}menu.PlacementTarget=presets;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
  var speedBox=new TextBox{Name="RenderSpeed",Text=ReplaySpeed.Number(RenderSettings.Speed),Margin=new(0),ToolTip="Replay speed of the clip. Below 1x is slow motion: 0.5x renders twice the frames and runs twice as long. 0.01x to 4x."};var speedRow=new DockPanel();var speedPresets=new Button{Name="RenderSpeedPresets",Content="Presets ▾",Padding=new(7,2,7,2),Margin=new(4,0,0,0)};DockPanel.SetDock(speedPresets,Dock.Right);speedRow.Children.Add(speedPresets);speedRow.Children.Add(speedBox);var speedGrid=Props.DialogRow(output,"Speed",speedRow);speedPresets.Click+=(s,e)=>{var menu=new ContextMenu();foreach(var value in new[]{1,.75,.5,.25,.1,.05}){var item=new MenuItem{Header=ReplaySpeed.Display(value)};item.Click+=(a,b)=>speedBox.Text=ReplaySpeed.Number(value);menu.Items.Add(item);}menu.PlacementTarget=speedPresets;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};speedBox.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>refreshTiming?.Invoke()));
  motionBlur=new ComboBox{Name="RenderMotionBlur",ItemsSource=MotionBlurSettings.SimplePresets.Select(p=>p.Label).ToArray(),SelectedIndex=MotionBlurSettings.MatchPresetIndex(RenderSettings.MotionBlurSamples,RenderSettings.ShutterAngle),ToolTip="GPU-accelerated linear-light motion blur. Natural or Smooth gives a clean high-FPS resampling look directly on Fast and Path Traced clips."};var blurGrid=Props.DialogRow(output,"Motion blur",motionBlur);
  bool TryFrameRate(out VideoFrameRate value){if(displayedRate is { } exact){value=exact;return true;}return VideoFrameRate.TryParse(rate.Text,out value);}
  // File: what gets written (AE output module / Blender output properties): container and codec, depth, channels, levels, data.
  // It sits under the frame preview in the right column, so the default window shows every output setting without scrolling.
  // The legacy viewer (MVM_LEGACY_VIEWER) writes 8-bit PNG only, so it shows that fixed format instead of the delivery choices.
  var fileHost=new StackPanel();var file=Props.Section(fileHost,"File",true,"RenderFileSection");
  if(!deliveryFormats){var fixedFormat=Label("PNG · 8-bit sRGB");fixedFormat.Name="RenderFixedFormat";fixedFormat.VerticalAlignment=VerticalAlignment.Center;fixedFormat.Padding=new(2,0,0,0);fixedFormat.ToolTip="The legacy viewer writes 8-bit PNG images. The Studio's Render offers movies, 16-bit PNG, OpenEXR and camera data.";Props.DialogRow(file,"Image format",fixedFormat);}
  format=new ComboBox{Name="RenderFormat",ItemsSource=ExportFormats.All.Select(f=>f.Label).ToArray(),SelectedIndex=(int)RenderSettings.Format};var formatGrid=Props.DialogRow(file,"Clip format",format);
  formatDetail=Props.Note("");formatDetail.Name="RenderFormatDetail";file.Children.Add(formatDetail);
  locateEncoder=Props.Command("Locate ffmpeg…","RenderLocateFfmpeg",async()=>{if(await FfmpegLocator.AskAsync(this) is { } answer){VideoExport.InvalidateEncoderCache();refreshTiming?.Invoke();if(!answer.Found)formatDetail.Text=answer.Text;}},"H.265 and ProRes need a full FFmpeg build (e.g. winget install Gyan.FFmpeg, or an official full build). Choose the ffmpeg.exe on this PC.");locateEncoder.HorizontalAlignment=HorizontalAlignment.Left;locateEncoder.Margin=new(Props.LabelWidth,0,0,6);locateEncoder.Visibility=Visibility.Collapsed;file.Children.Add(locateEncoder);
  stillFormat=new ComboBox{Name="RenderStillFormat",ItemsSource=ExportFormats.Stills.Select(f=>ExportFormats.Of(f).Label.Replace(" sequence","")).ToArray(),SelectedIndex=Math.Max(0,Array.IndexOf(ExportFormats.Stills,RenderSettings.StillFormat))};var stillGrid=Props.DialogRow(file,"Still format",stillFormat);
  stillDetail=Props.Note("");stillDetail.Name="RenderStillDetail";file.Children.Add(stillDetail);
  var wasPhotographic=false;var nativeStillFormat=stillFormat.SelectedIndex;
  // Channels shows RGB whenever alpha is unavailable; the RGBA preference is kept for when it is. Video levels likewise shows the fixed
  // limited range for ProRes and keeps the H.264/H.265 choice.
  var wantAlpha=RenderSettings.TransparentSky;var settingChannels=false;
  channels=new ComboBox{Name="RenderChannels",ItemsSource=new[]{"RGB","RGBA · transparent sky"},SelectedIndex=wantAlpha?1:0};var channelsGrid=Props.DialogRow(file,"Channels",channels);
  channels.SelectionChanged+=(s,e)=>{if(!settingChannels&&channels.IsEnabled)wantAlpha=channels.SelectedIndex==1;};
  var wantFull=RenderSettings.Range==VideoRange.Full;var settingLevels=false;
  levels=new ComboBox{Name="RenderVideoLevels",ItemsSource=new[]{"Rec.709 · limited (16–235)","Rec.709 · full (0–255)"},SelectedIndex=wantFull?1:0};
  // Image sequences and stills have no video levels: the row then reads as not applicable instead of showing the kept movie choice.
  levelsNone=new ComboBox{Name="RenderVideoLevelsNone",ItemsSource=new[]{"None · image format"},SelectedIndex=0,IsEnabled=false,Visibility=Visibility.Collapsed,ToolTip="Video levels apply to H.264, H.265 and ProRes movies."};var levelsHost=new Grid();levelsHost.Children.Add(levels);levelsHost.Children.Add(levelsNone);var levelsGrid=Props.DialogRow(file,"Video levels",levelsHost);
  levels.SelectionChanged+=(s,e)=>{if(!settingLevels&&levels.IsEnabled)wantFull=levels.SelectedIndex==1;};
  var folderRow=new DockPanel();var browse=new Button{Content="Browse…",Margin=new(4,0,0,0),Padding=new(7,3,7,3)};DockPanel.SetDock(browse,Dock.Right);folderRow.Children.Add(browse);folder=new TextBox{Name="RenderOutputFolder",Text=RenderSettings.OutputFolder,Margin=new(0)};folderRow.Children.Add(folder);Props.DialogRow(file,"Folder",folderRow);browse.Click+=(s,e)=>{var picker=new Microsoft.Win32.OpenFolderDialog{Title="Render output folder"};if(Directory.Exists(folder.Text))picker.InitialDirectory=folder.Text;if(picker.ShowDialog(this)==true)folder.Text=picker.FolderName;};
  openFolder=new CheckBox{Content="Open folder when finished",IsChecked=RenderSettings.OpenFolderWhenDone,Margin=new(Props.LabelWidth,3,0,3)};file.Children.Add(openFolder);
  cameraData=new CheckBox{Name="RenderCameraData",Content="Camera data · CSV, Blender, After Effects",IsChecked=RenderSettings.CameraData,Margin=new(Props.LabelWidth,3,0,3),ToolTip="Writes camera.csv plus Blender (.py) and After Effects (.jsx) scripts that rebuild this camera, frame for frame."};file.Children.Add(cameraData);
  if(!deliveryFormats)foreach(var hidden in new FrameworkElement[]{formatGrid,formatDetail,stillGrid,stillDetail,channelsGrid,levelsGrid,cameraData})hidden.Visibility=Visibility.Collapsed;
  // Normal renders need no pass configuration. Editing recipes retain the complete custom matrix behind Advanced.
  var passHost=new StackPanel{Margin=new(0,6,0,0)};var passBody=Props.Section(passHost,"Extra files for editing",false,"RenderPassesSection");
  var passRecipe=new ComboBox{Name="RenderExtraFiles",ItemsSource=RenderPassPresets.All.Select(p=>p.Label).ToArray()};Props.DialogRow(passBody,"Extra files",passRecipe);
  var passRecipeDetail=Props.Note("");passRecipeDetail.Name="RenderExtraFilesDetail";passBody.Children.Add(passRecipeDetail);
  Props.Tip(passBody,"For an animated white map, use Look → World style → White world and its keyframe button. Extra files are for editing in another app.");
  var advancedPassBody=new StackPanel();var advancedPasses=new Expander{Name="RenderPassesAdvanced",Header="Advanced · individual passes",IsExpanded=false,Content=advancedPassBody,Margin=new(0,5,0,0)};passBody.Children.Add(advancedPasses);
  var passGrid=new Grid{Name="RenderPassesGrid",Margin=new(0,2,0,2)};Action SyncPasses=()=>{};
  passGrid.ColumnDefinitions.Add(new(){Width=new GridLength(Props.LabelWidth)});foreach(var _ in RenderPassNames.Passes)passGrid.ColumnDefinitions.Add(new());passGrid.RowDefinitions.Add(new(){Height=new GridLength(22)});
  Button Head(string text,string tip,Action toggle){var b=new Button{Content=text,ToolTip=tip,Focusable=false,Padding=new(2,1,2,1),Margin=new(1,0,1,2),FontSize=11,Background=Brushes.Transparent,BorderBrush=Brushes.Transparent,Foreground=Res("Muted")};b.Click+=(s,e)=>toggle();return b;}
  void Toggle(IEnumerable<(RenderLayer,RenderPass)> cells){var list=cells.ToArray();var on=!list.All(c=>passes.Has(c.Item1,c.Item2));foreach(var (l,p) in list)passes=passes.With(l,p,on);SyncPasses();Update();}
  for(var c=0;c<RenderPassNames.Passes.Length;c++){var pass=RenderPassNames.Passes[c];var head=Head(RenderPassNames.Label(pass),"Toggle "+RenderPassNames.Label(pass)+" for every layer",()=>Toggle(RenderPassNames.Layers.Select(l=>(l,pass))));head.Name="RenderPassColumn"+RenderPassNames.Label(pass);Grid.SetColumn(head,c+1);passGrid.Children.Add(head);}
  for(var r=0;r<RenderPassNames.Layers.Length;r++)
  {
   var layer=RenderPassNames.Layers[r];passGrid.RowDefinitions.Add(new(){Height=new GridLength(24)});
   var head=Head(RenderPassNames.Label(layer),RenderPassNames.Detail(layer)+". Click to toggle the row.",()=>Toggle(RenderPassNames.Passes.Select(p=>(layer,p))));head.HorizontalAlignment=HorizontalAlignment.Right;head.Foreground=Res("Text");head.Name="RenderPassRow"+layer;Grid.SetRow(head,r+1);passGrid.Children.Add(head);
   for(var c=0;c<RenderPassNames.Passes.Length;c++)
   {
    var pass=RenderPassNames.Passes[c];var box=new CheckBox{Name="RenderPass"+layer+pass,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Focusable=false,ToolTip=RenderPassNames.Label(layer)+" · "+RenderPassNames.Label(pass)};
    System.Windows.Automation.AutomationProperties.SetName(box,RenderPassNames.Label(layer)+" "+RenderPassNames.Label(pass));
    box.Checked+=(s,e)=>{if(passes.Has(layer,pass))return;passes=passes.With(layer,pass,true);SyncPasses();Update();};box.Unchecked+=(s,e)=>{if(!passes.Has(layer,pass))return;passes=passes.With(layer,pass,false);SyncPasses();Update();};
    Grid.SetRow(box,r+1);Grid.SetColumn(box,c+1);passGrid.Children.Add(box);passBoxes[(layer,pass)]=box;
   }
  }
  advancedPassBody.Children.Add(passGrid);
  // depth range with its float EXR toggle inline (one row), then the layer alpha mode
  var syncingPassOptions=false;
  var far=new ValueField("RenderPassDepthFar",RenderPassSettings.MinFarM,RenderPassSettings.MaxFarM,1,0,"m");far.SetValue(passes.DepthFarM);far.ValueChanged+=v=>{if(syncingPassOptions)return;passes=passes with{DepthFarM=v};Update();};
  var exr=new CheckBox{Name="RenderPassDepthExr",Content="Float EXR",IsChecked=passes.DepthExr,Focusable=false,VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,0,0),ToolTip="Also write depth as 32-bit float OpenEXR in centimetres (channels Y and depth.Z)"};exr.Checked+=(s,e)=>{if(syncingPassOptions)return;passes=passes with{DepthExr=true};SyncPasses();Update();};exr.Unchecked+=(s,e)=>{if(syncingPassOptions)return;passes=passes with{DepthExr=false};SyncPasses();Update();};
  var depthRow=new DockPanel();DockPanel.SetDock(exr,Dock.Right);depthRow.Children.Add(exr);depthRow.Children.Add(far);Props.DialogRow(advancedPassBody,"Depth range",depthRow,"16-bit depth maps 0 m (camera) to this distance (white). The EXR keeps raw centimetres.");
  var layerAlpha=new ComboBox{Name="RenderPassAlpha",ItemsSource=new[]{"Premultiplied","Straight + glow"},SelectedIndex=passes.StraightAlpha?1:0};layerAlpha.SelectionChanged+=(s,e)=>{if(syncingPassOptions)return;passes=passes with{StraightAlpha=layerAlpha.SelectedIndex==1};SyncPasses();Update();};
  Props.DialogRow(advancedPassBody,"Layer alpha",layerAlpha,"Players, First-person and Effects beauty. Premultiplied: one image per layer. Straight + glow: straight alpha, as editors read PNG by default, plus a glow image per layer to add on top.");
  var passFooter=new DockPanel{Margin=new(Props.LabelWidth,2,0,4)};var clearPasses=Props.Command("Clear","RenderPassesClear",()=>{passes=passes with{Streams=[]};SyncPasses();Update();},"No passes");DockPanel.SetDock(clearPasses,Dock.Right);passFooter.Children.Add(clearPasses);passSummary.Foreground=Res("Muted");passFooter.Children.Add(passSummary);passBody.Children.Add(passFooter);
  SyncPasses=()=>
  {
   syncingPassOptions=true;try{foreach(var ((l,p),box) in passBoxes)box.IsChecked=passes.Has(l,p);exr.IsChecked=passes.DepthExr;layerAlpha.SelectedIndex=passes.StraightAlpha?1:0;var key=RenderPassPresets.Match(passes);passRecipe.SelectedIndex=Array.FindIndex(RenderPassPresets.All,p=>p.Key==key);passRecipeDetail.Text=RenderPassPresets.All[passRecipe.SelectedIndex].Detail;}finally{syncingPassOptions=false;}
  };
  passRecipe.SelectionChanged+=(s,e)=>{if(syncingPassOptions||passRecipe.SelectedIndex<0)return;var key=RenderPassPresets.All[passRecipe.SelectedIndex].Key;if(key=="custom"){advancedPasses.IsExpanded=true;passRecipeDetail.Text=RenderPassPresets.All[passRecipe.SelectedIndex].Detail;return;}passes=RenderPassPresets.Apply(key,passes);SyncPasses();Update();};
  SyncPasses();
  sampling=Props.Section(left,"Sampling",false,"RenderSamplingSection");
  samples=new ComboBox{Name="RenderSamples",IsEditable=true,ItemsSource=new[]{1,2,4,8,16,32,64,128,256,512,1024,2048,4096,8192,16384,32768,65536},Text=RenderSettings.Samples.ToString(),ToolTip="Samples per traced frame: 1–65536. Lower budgets render faster but can show grain and flicker, even with denoising."};
  resetSamples=new Button{Name="RenderSamplesReset",Content="Preset",Margin=new(4,0,0,0),Padding=new(7,2,7,2),ToolTip="Use this quality's default sample budget."};var samplesRow=new DockPanel();DockPanel.SetDock(resetSamples,Dock.Right);samplesRow.Children.Add(resetSamples);samplesRow.Children.Add(samples);Props.DialogRow(output,"Samples",samplesRow);
  expected=Label("",true,11.5);expected.Name="RenderExpected";expected.VerticalAlignment=VerticalAlignment.Center;Props.DialogRow(output,"Expected",expected,"Estimated grain and time per frame at this resolution. Grain is estimated from a reference frame and does not include depth of field, night, rain or a raised noise limit. Time doubles with samples and is measured from the last traced frame when there is one.");
  void ResetSamples(){sampleBudget=null;syncingSamples=true;try{samples.Text=PhotographicSelected?"128":RenderSettings.EffectiveSamples(RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex))).ToString();}finally{syncingSamples=false;}}
  bool TrySamples(out int value)=>int.TryParse(samples.Text,out value)&&value>=1&&value<=RenderSettings.MaximumSampleBudget;
  void SamplesChanged(){if(syncingSamples)return;if(TrySamples(out _))sampleBudget=SnapshotSampleBudget();refreshTiming?.Invoke();}
  samples.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>SamplesChanged()));
  // ComboBox.Text is also changed by presets and automation before its editable TextBox is loaded.
  // Observe the dependency property itself so those changes refresh the same draft and estimate.
  var sampleTextProperty=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ComboBox.TextProperty,typeof(ComboBox))!;
  EventHandler sampleTextChanged=(s,e)=>SamplesChanged();sampleTextProperty.AddValueChanged(samples,sampleTextChanged);
  samples.SelectionChanged+=(s,e)=>{if(!syncingSamples)Dispatcher.BeginInvoke(new Action(SamplesChanged));};
  Closed+=(s,e)=>sampleTextProperty.RemoveValueChanged(samples,sampleTextChanged);
  resetSamples.Click+=(s,e)=>{ResetSamples();refreshTiming?.Invoke();};
  adaptive=new CheckBox{Name="CompositionAdaptiveSampling",Content="Adaptive sampling",IsChecked=draft.AdaptiveSampling,Margin=new(Props.LabelWidth,3,0,3),ToolTip="Stop sampling settled pixels. Samples sets the maximum; turn off for a fixed sample count. Budgets below 32 finish before adaptive convergence checks."};sampling.Children.Add(adaptive);adaptive.Checked+=(s,e)=>Edit(v=>v with{AdaptiveSampling=true});adaptive.Unchecked+=(s,e)=>Edit(v=>v with{AdaptiveSampling=false});
  noise=new ValueField("CompositionNoiseThreshold",.001,.1,.001,3);noise.SetValue(draft.NoiseThreshold);noise.ValueChanged+=v=>Edit(s=>s with{NoiseThreshold=v});Props.DialogRow(sampling,"Noise limit",noise,"Lower spends more time on fine detail");
  minimum=new ValueField("CompositionMinimumSamples",8,128,1,0);minimum.SetValue(draft.MinimumSamples);minimum.ValueChanged+=v=>Edit(s=>s with{MinimumSamples=(int)Math.Round(v)});Props.DialogRow(sampling,"Min samples",minimum);
  lowNoise=new CheckBox{Name="CompositionLowNoiseSampling",Content="Low-noise sampling",IsChecked=draft.LowNoiseSampling,Margin=new(Props.LabelWidth,3,0,3),ToolTip="Stratified samples for the camera-visible lighting: cleaner at the same sample count and time. Off matches earlier renders exactly."};sampling.Children.Add(lowNoise);lowNoise.Checked+=(s,e)=>Edit(v=>v with{LowNoiseSampling=true});lowNoise.Unchecked+=(s,e)=>Edit(v=>v with{LowNoiseSampling=false});
  // right column: preview of the final frame at the chosen quality
  var right=new DockPanel();Grid.SetColumn(right,2);columns.Children.Add(right);var previewBody=new StackPanel{Margin=new(0,2,0,2)};var previewSection=new Expander{Header="Frame preview",IsExpanded=true,Content=previewBody};DockPanel.SetDock(previewSection,Dock.Top);right.Children.Add(previewSection);var passScroll=new ScrollViewer{Name="RenderPassesScroll",Content=passHost,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};if(!passesAvailable)passHost.Visibility=Visibility.Collapsed;
  // Keep the simple selector visible even in a short window; scrolling to the bottom hides it above the viewport.
  if(passBody.Parent is Expander passSection)passSection.Expanded+=(s,e)=>{if(ReferenceEquals(e.OriginalSource,passSection))Dispatcher.BeginInvoke(()=>passRecipe.BringIntoView(),System.Windows.Threading.DispatcherPriority.Loaded);};
  var previewHost=new Grid{Height=196,Background=Brushes.Black,Margin=new(4,0,4,6)};previewHost.Children.Add(previewImage);previewPlaceholder.HorizontalAlignment=HorizontalAlignment.Center;previewPlaceholder.VerticalAlignment=VerticalAlignment.Center;previewHost.Children.Add(previewPlaceholder);previewBody.Children.Add(new Border{BorderBrush=Res("Divider"),BorderThickness=new(1),Child=previewHost});
  var previewRow=new DockPanel{Margin=new(4,0,4,4)};cancelPreview=new Button{Name="CompositionCancelPreview",Content="Cancel",IsEnabled=false,Margin=new(4,0,0,0)};DockPanel.SetDock(cancelPreview,Dock.Right);previewRow.Children.Add(cancelPreview);previewButton=new Button{Name="CompositionRenderPreview",Content="Preview frame",Style=(Style)Application.Current.FindResource("Primary"),Margin=new(0)};previewRow.Children.Add(previewButton);previewBody.Children.Add(previewRow);
  previewStatus=Label("Look and scene changes show live in the workspace viewport. Preview here checks the final quality.",true,11);previewStatus.Name="CompositionPreviewStatus";previewStatus.Margin=new(4,2,4,0);previewBody.Children.Add(previewStatus);
  right.Children.Add(new ScrollViewer{Name="RenderFileScroll",Content=new StackPanel{Children={fileHost,passScroll}},Margin=new(0,6,0,0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  previewButton.Click+=(s,e)=>{if(size.Problem is { } sizeProblem){SetPreviewStatus("Resolution: "+sizeProblem);return;}if(RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex))>0&&!TrySamples(out _)){SetPreviewStatus("Samples: enter a whole number from 1 to 65536.");return;}if(!noise.CommitPending()||!minimum.CommitPending()){SetPreviewStatus("Check the highlighted number fields.");return;}PreviewRenderRequested?.Invoke(this,CreatePreviewRequest());};cancelPreview.Click+=(s,e)=>PreviewCancelRequested?.Invoke(this,EventArgs.Empty);
  void Update()
  {
   if(samples is null||resetSamples is null||adaptive is null||noise is null||minimum is null||lowNoise is null||expected is null||previewButton is null||previewStatus is null||sampling is null)return;
   var photo=PhotographicSelected;proof.Visibility=photo?Visibility.Visible:Visibility.Collapsed;shotTarget.IsEnabled=shotAvailable&&!photo;windowTarget.IsEnabled=povAvailable&&!photo;thumbnail.IsEnabled=thumbAvailable&&!photo;photographicFill.Visibility=photo?Visibility.Visible:Visibility.Collapsed;if(cross is not null)cross.Visibility=photo?Visibility.Collapsed:Visibility.Visible;cameraData.IsEnabled=passHost.IsEnabled=!photo;previewButton.IsEnabled=!photo&&!previewBusy;
   if(photo&&!wasPhotographic){wasPhotographic=true;nativeStillFormat=stillFormat.SelectedIndex;}
   else if(!photo&&wasPhotographic)
   {
    wasPhotographic=false;if(stillFormat.SelectedIndex!=nativeStillFormat)stillFormat.SelectedIndex=nativeStillFormat;previewStatus.Text="Look and scene changes show live in the workspace viewport. Preview here checks the final quality.";
    restoringTarget=true;
    try
    {
     if(lastNonPhotoTarget==Target.Shot&&shotAvailable)shotTarget.IsChecked=true;
     else if(lastNonPhotoTarget==Target.Window&&povAvailable)windowTarget.IsChecked=true;
     else if(lastNonPhotoTarget==Target.Thumbnail&&thumbAvailable)thumbnail.IsChecked=true;
     else still.IsChecked=true;
    }
    finally{restoringTarget=false;}
   }
   if(sampling.Parent is Expander samplingExpander)samplingExpander.Visibility=photo?Visibility.Collapsed:Visibility.Visible;
   previewPlaceholder.Text=photo?"Photographic materials are applied when you render":"Preview this paused frame at the chosen quality";
   if(photo)
   {
    restoringTarget=true;try{still.IsChecked=true;}finally{restoringTarget=false;}
    samples.IsEnabled=resetSamples.IsEnabled=true;adaptive.IsEnabled=noise.IsEnabled=minimum.IsEnabled=lowNoise.IsEnabled=false;
    rate.IsEnabled=presets.IsEnabled=speedBox.IsEnabled=speedPresets.IsEnabled=motionBlur.IsEnabled=format.IsEnabled=stillFormat.IsEnabled=channels.IsEnabled=levels.IsEnabled=false;
    var png=Array.IndexOf(ExportFormats.Stills,ExportFormat.Png8);if(stillFormat.SelectedIndex!=png)stillFormat.SelectedIndex=png;
    settingChannels=true;try{channels.SelectedIndex=0;}finally{settingChannels=false;}levels.Visibility=Visibility.Collapsed;levelsNone.Visibility=Visibility.Visible;formatDetail.Visibility=Visibility.Collapsed;stillDetail.Visibility=Visibility.Visible;
    qualityDetail.Text="Reworked skin, fabric and map materials (still PNG only — 1 frame). For path-traced video clips with custom FPS and motion blur, choose Cinematic Lite, Preview, High or Cinematic / path traced.";
    stillDetail.Text="PNG · 8-bit sRGB · photographic materials";expected.Text="Start with 64–128 samples. First use may compile GPU kernels.";previewStatus.Text="Proof: 32 samples. Render: full settings.";
    foreach(var row in new FrameworkElement[]{rateGrid,speedGrid,blurGrid,formatGrid,stillGrid,channelsGrid,levelsGrid})row.Opacity=.45;
    estimate.ToolTip=null;estimate.Text=TrySamples(out var count)?$"1 frame · photographic materials · {count} samples":"Samples: enter a whole number from 1 to 65536.";return;
   }
   var qi=RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex));if(qi>0&&TrySamples(out _))sampleBudget=SnapshotSampleBudget();var effectiveSamples=RenderSettings.EffectiveSamples(qi,sampleBudget);samples.IsEnabled=resetSamples.IsEnabled=qi>0;adaptive.IsEnabled=noise.IsEnabled=minimum.IsEnabled=lowNoise.IsEnabled=qi>0;var thumb=thumbnail.IsChecked==true;var single=still.IsChecked==true||thumb;var clip=!single;
   var blurPreset=MotionBlurSettings.SimplePresets[Math.Max(0,motionBlur.SelectedIndex)];var blurActive=clip&&blurPreset.Samples>1;
   rate.IsEnabled=presets.IsEnabled=speedBox.IsEnabled=speedPresets.IsEnabled=motionBlur.IsEnabled=format.IsEnabled=clip;stillFormat.IsEnabled=!clip&&!thumb;passBody.IsEnabled=!thumb;if(passBody.Parent is Expander passExpander)passExpander.IsEnabled=!thumb;
   rateGrid.ToolTip=clip?null:"Frame rate applies to clip renders (Player POV or Free camera). Switch Output above from Current frame to edit FPS.";
   motionBlur.ToolTip=blurPreset.Detail+" Uses GPU accumulation for fast renders.";
   qualityDetail.Text=qi>0&&sampleBudget is not null?$"ACTIVE: {effectiveSamples} samples per frame (custom override), denoised. {RenderSettings.Qualities[qi].Label} preset selected.":RenderSettings.Qualities[qi].Detail+(traceless is null?"":"\n"+traceless);minimum.ToolTip=$"Adaptive minimum is bounded by the {effectiveSamples}-sample total budget.";var targetSize=size.Size;expected.Text=RenderSpeedGuide.Expected(targetSize.Width,targetSize.Height,qi>0?effectiveSamples:0,draft.LowNoiseSampling,traceTime,draft.AdaptiveSampling);
   var clipInfo=ExportFormats.Of((ExportFormat)Math.Max(0,format.SelectedIndex));var stillInfo=ExportFormats.Of(ExportFormats.Stills[Math.Max(0,stillFormat.SelectedIndex)]);var active=clip?clipInfo:thumb?ExportFormats.Of(ExportFormat.Png8):stillInfo;var alpha=active.Alpha&&qi>0;
   var noEncoder=clip&&clipInfo.Movie&&VideoExport.EncoderFor(clipInfo.Format) is null;locateEncoder.Visibility=deliveryFormats&&noEncoder?Visibility.Visible:Visibility.Collapsed;
   formatDetail.Text=noEncoder?clipInfo.Format==ExportFormat.H264?"This Windows has no movie encoder. Install a full FFmpeg build (winget install Gyan.FFmpeg, or an official full build), click Locate ffmpeg…, or choose an image sequence.":"Needs a full FFmpeg build (winget install Gyan.FFmpeg, or an official full build). Click Locate ffmpeg… below, or use MP4 · H.264 which works without it.":ExportFormats.DetailOf(clipInfo.Format,qi>0);stillDetail.Text=thumb?"Thumbnail: 8-bit PNG plate and cut-out, 16-bit PNG players matte.":ExportFormats.DetailOf(stillInfo.Format,qi>0);if(deliveryFormats){formatDetail.Visibility=clip?Visibility.Visible:Visibility.Collapsed;stillDetail.Visibility=clip?Visibility.Collapsed:Visibility.Visible;}
   levels.Visibility=active.Movie?Visibility.Visible:Visibility.Collapsed;levelsNone.Visibility=active.Movie?Visibility.Collapsed:Visibility.Visible;levels.IsEnabled=clip&&(active.Format==ExportFormat.H265||active.Format==ExportFormat.H264&&!VideoEncoding.LegacyH264);
   var fixedLimited=clip&&(active.Format is ExportFormat.ProRes422HQ or ExportFormat.ProRes4444||active.Format==ExportFormat.H264&&VideoEncoding.LegacyH264);settingLevels=true;try{levels.SelectedIndex=!fixedLimited&&wantFull?1:0;}finally{settingLevels=false;}
   levels.ToolTip=fixedLimited?(active.Format==ExportFormat.H264?"The legacy H.264 movie (MVM_MOVIE_LEGACY) is always limited range.":"ProRes is always limited range."):levels.IsEnabled?"Limited suits web and broadcast delivery; full needs players that honour the range tag.":"Levels apply to H.264 and H.265 movies.";
   channels.IsEnabled=alpha;settingChannels=true;try{channels.SelectedIndex=alpha&&wantAlpha?1:0;}finally{settingChannels=false;}
   channels.ToolTip=alpha?"Transparent sky: the path tracer's sky coverage becomes alpha.":"Alpha needs a path-traced quality and ProRes 4444, 16-bit PNG or OpenEXR.";
   // Rows that do not apply to the chosen output are dimmed as well as disabled; only the active format's note is shown.
   foreach(var (row,on) in new (FrameworkElement,bool)[]{(rateGrid,clip),(speedGrid,clip),(blurGrid,clip),(formatGrid,clip),(stillGrid,!clip&&!thumb),(channelsGrid,alpha),(levelsGrid,levels.IsEnabled)})row.Opacity=on?1:.45;
   passSummary.Text=thumb?"Thumbnail: plate, players matte and cut-out":passes.IsEmpty?"Final render only":$"{passes.Count} extra {(passes.Count==1?"file":"files")} per frame · PNG"+(passes.DepthExr&&passes.Selected().Any(x=>x.Pass==RenderPass.Depth)?" + EXR":"");
   SyncPreset();presetGrid.Opacity=clip?1:.45;preset.IsEnabled=savePreset.IsEnabled=deletePreset.IsEnabled=clip;
   if(size.Problem is { } sizeProblem){estimate.Text="Resolution: "+sizeProblem;return;}
   if(qi>0&&!TrySamples(out _)){estimate.Text="Samples: enter a whole number from 1 to 65536.";return;}
   if(!TryFrameRate(out var fps)){if(single)fps=RenderSettings.FrameRate;else{estimate.Text="Frame rate: enter 1–1000 fps.";return;}}
   if(!ReplaySpeed.TryParse(speedBox.Text,out var clipSpeed)){if(single)clipSpeed=1;else{estimate.Text="Speed: enter 0.01x to 4x.";return;}}if(single)clipSpeed=1;
   if(CurveSetsSpeed){speedBox.IsEnabled=false;speedBox.ToolTip="A speed ramp sets the speed. Right-click the work-area bar to change or clear it.";clipSpeed=1;}
   int? curveFrames=!single&&(shotTarget.IsChecked==true?ShotTimeCurveFrames??TimeCurveFrames:TimeCurveFrames) is { } curveCount?curveCount(fps,clipSpeed):null;
   var frames=curveFrames??(single?1:(int)Math.Ceiling((shotTarget.IsChecked==true?shotMs:windowMs)*fps.Value/1000d/clipSpeed));var frameLabel=$"{frames} {(frames==1?"frame":"frames")}";if(clipSpeed!=1||curveFrames is not null)frameLabel+=$" · {frames/fps.Value:0.##} s movie"+(curveFrames is null?"":CurveSetsSpeed?" · speed ramp":" · frozen moments");
   var blurNote=blurActive?$" · {blurPreset.Label} blur":"";
   var subSpp=qi>0?MotionBlurSettings.SubframePathSamples(effectiveSamples,blurPreset.Samples,true):0;
   var totalFrameSamples=blurActive?subSpp*blurPreset.Samples:effectiveSamples;
   if(qi==0)estimate.Text=frameLabel+" · Fast video renderer"+blurNote;
   else if(traceTime is { } timing){var seconds=timing.SecondsFor(targetSize.Width,targetSize.Height,totalFrameSamples,draft.LowNoiseSampling,draft.AdaptiveSampling&&!blurActive);estimate.Text=$"{(draft.AdaptiveSampling&&!blurActive?"Adaptive estimate":"Measured estimate")}: about {RenderSettings.Duration(frames*seconds*PassCost(qi))} · {frameLabel}{blurNote}";estimate.ToolTip="Based on the last previewed or rendered frame. Camera, effects and noise convergence can change the total; this is not a guaranteed finish time.";}
   else estimate.Text=frameLabel+$" · path traced, {totalFrameSamples} samples/frame{blurNote}. Preview one frame to measure the cost.";
   if(thumb)estimate.Text+=" · plate, players matte and cut-out";else if(!passes.IsEmpty)estimate.Text+=$" · {passes.Count} extra {(passes.Count==1?"file":"files")}/frame";
   if(fps.Value/clipSpeed>1000)estimate.Text+=" · Frames above 1000 fps interpolate captured actor/camera motion smoothly; recorded demo events step at 1 ms.";
  }
  // traced passes add a World trace when a World stream is selected; raster passes add one cheap draw per layer and data set
  double PassCost(int qi){var p=thumbnail.IsChecked==true?ThumbnailStill.Passes:passes;return p.IsEmpty?1:qi>0?(p.HasLayer(RenderLayer.World)?2:1):1+.35*RenderPassNames.Layers.Count(l=>p.HasLayer(l));}
  void Changed(){Update();DraftChanged?.Invoke(this,EventArgs.Empty);}
  void Edit(Func<CompositionSettings,CompositionSettings> edit){var next=edit(draft);next.Validate();if(next==draft)return;draft=next;Changed();}
  // The row shows the preset the settings add up to, or "Custom".
  void LoadPresets(){IReadOnlyList<DeliveryPreset> saved=[];var presetProblem="";try{saved=DeliveryPreset.Saved();}catch(Exception error)when(error is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException){presetProblem=error.Message;}deliveries=[..DeliveryPreset.Included,..saved];syncingPreset=true;try{preset.ItemsSource=deliveries.Select(p=>p.Name).Prepend("Custom").ToArray();}finally{syncingPreset=false;}preset.ToolTip=presetProblem.Length>0?presetProblem:"Size, frame rate and file format for where the clip is going";}
  DeliveryPreset Now(string name){var qi=RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex));var blur=MotionBlurSettings.SimplePresets[Math.Max(0,motionBlur.SelectedIndex)];return new(name,size.Size.Width,size.Size.Height,TryFrameRate(out var fps)?fps.ToString():"",ExportFormats.Of((ExportFormat)Math.Max(0,format.SelectedIndex)).Id,wantFull?"full":null,qi,qi==0?null:sampleBudget,blur.Samples,blur.ShutterDeg);}
  static bool SameDelivery(DeliveryPreset p,DeliveryPreset now)=>p.Width==now.Width&&p.Height==now.Height&&VideoFrameRate.TryParse(p.FrameRate,out var a)&&VideoFrameRate.TryParse(now.FrameRate,out var b)&&a==b&&p.Format==now.Format&&(!ExportFormats.Of(ExportFormats.Parse(p.Format)!.Value).Movie||(p.Levels=="full")==(now.Levels=="full"))&&
   (p.Quality is null||p.Quality==now.Quality&&(p.Samples??0)==(now.Samples??0)&&MotionBlurSettings.MatchPresetIndex(p.MotionBlurSamples??1,p.ShutterAngle??180)==MotionBlurSettings.MatchPresetIndex(now.MotionBlurSamples??1,now.ShutterAngle??180));
  void SyncPreset(){if(syncingPreset||deliveries.Count==0)return;var now=Now("");var row=-1;for(var i=deliveries.Count-1;i>=0&&row<0;i--)if(SameDelivery(deliveries[i],now))row=i;syncingPreset=true;try{preset.SelectedIndex=row+1;}finally{syncingPreset=false;}deletePreset.Visibility=row>=DeliveryPreset.Included.Length?Visibility.Visible:Visibility.Collapsed;}
  void ApplyPreset(DeliveryPreset p)
  {
   syncingPreset=true;
   try
   {
    if(p.Quality is { } q){if(q==0||traceless is null)quality.SelectedIndex=RenderSettings.QualityDisplayRow(q);if(q>0&&p.Samples is { } budget)samples.Text=budget.ToString(System.Globalization.CultureInfo.InvariantCulture);motionBlur.SelectedIndex=MotionBlurSettings.MatchPresetIndex(p.MotionBlurSamples??1,p.ShutterAngle??180);}
    size.Set(p.Width,p.Height);var fps=VideoFrameRate.Parse(p.FrameRate);rate.Text=RenderFrameRatePresets.Display(fps);displayedRate=fps;format.SelectedIndex=(int)ExportFormats.Parse(p.Format)!.Value;wantFull=p.Levels=="full";
   }
   finally{syncingPreset=false;}
   Changed();
  }
  preset.SelectionChanged+=(s,e)=>{if(syncingPreset)return;if(preset.SelectedIndex>0)ApplyPreset(deliveries[preset.SelectedIndex-1]);else SyncPreset();};
  void ChangePresets(Action action){try{action();}catch(Exception error)when(error is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException){estimate.Text=error.Message;return;}LoadPresets();SyncPreset();}
  savePreset.Click+=(s,e)=>{if(size.Problem is null&&PresetPrompt?.Invoke("")?.Trim() is {Length:>0} name)ChangePresets(()=>DeliveryPreset.Save(Now(name)));};
  deletePreset.Click+=(s,e)=>{if(preset.SelectedIndex>DeliveryPreset.Included.Length)ChangePresets(()=>DeliveryPreset.Delete(deliveries[preset.SelectedIndex-1].Name));};LoadPresets();
  refreshTiming=Update;quality.SelectionChanged+=(s,e)=>{ResetSamples();Changed();};size.Changed+=Changed;format.SelectionChanged+=(s,e)=>Update();stillFormat.SelectionChanged+=(s,e)=>Update();motionBlur.SelectionChanged+=(s,e)=>Update();rate.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>{displayedRate=null;Update();}));
  foreach(var target in new[]{still,thumbnail,shotTarget,windowTarget})target.Checked+=(s,e)=>{if(!restoringTarget&&!PhotographicSelected)lastNonPhotoTarget=shotTarget.IsChecked==true?Target.Shot:windowTarget.IsChecked==true?Target.Window:thumbnail.IsChecked==true?Target.Thumbnail:Target.Still;Update();};
  Update();Loaded+=(s,e)=>Update();
  proof.Click+=(_,_)=>
  {
   if(!PhotographicSelected)return;if(size.Problem is { } sizeProblem){estimate.Text="Resolution: "+sizeProblem;return;}
   if(CineProjectStore.FolderProblem(folder.Text.Trim()) is { } problem){estimate.Text=problem;folder.Focus();return;}
   var dimensions=size.Size;PhotographicSettings=new PhotographicStillDialog.Selection(dimensions.Width,dimensions.Height,32,folder.Text.Trim(),photographicFill.IsChecked==true).AsProof() with{OpenFolder=openFolder.IsChecked==true};DialogResult=true;
  };
  go.Click+=(s,e)=>
  {
   if(size.Problem is { } sizeProblem){estimate.Text="Resolution: "+sizeProblem;return;}
   if(PhotographicSelected)
   {
    if(!TrySamples(out var count)){estimate.Text="Samples: enter a whole number from 1 to 65536.";samples.Focus();return;}
    if(CineProjectStore.FolderProblem(folder.Text.Trim()) is { } folderProblem){estimate.Text=folderProblem;folder.Focus();return;}
    var dimensions=size.Size;PhotographicSettings=new(dimensions.Width,dimensions.Height,count,folder.Text.Trim(),photographicFill.IsChecked==true);RenderSettings.OpenFolderWhenDone=openFolder.IsChecked==true;DialogResult=true;return;
   }
   if(RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex))>0&&!TrySamples(out _)){estimate.Text="Samples: enter a whole number from 1 to 65536.";samples.Focus();return;}
   sampleBudget=SnapshotSampleBudget();
   if(!noise.CommitPending()||!minimum.CommitPending()){estimate.Text="Check the highlighted sampling fields.";return;}
   if(CineProjectStore.FolderProblem(folder.Text.Trim()) is { } problem){estimate.Text=problem;folder.Focus();return;}
   var singleFrame=still.IsChecked==true||thumbnail.IsChecked==true;
   if(!TryFrameRate(out var selectedRate)){if(singleFrame)selectedRate=RenderSettings.FrameRate;else{estimate.Text="Frame rate: enter 1–1000 fps.";rate.Focus();return;}}
   var selectedSpeed=RenderSettings.Speed;if(!singleFrame&&!ReplaySpeed.TryParse(speedBox.Text,out selectedSpeed)){estimate.Text="Speed: enter 0.01x to 4x.";speedBox.Focus();return;}
   if(!singleFrame&&deliveryFormats&&ExportFormats.Of((ExportFormat)Math.Max(0,format.SelectedIndex)) is {Movie:true} movie&&VideoExport.EncoderFor(movie.Format) is null){estimate.Text=movie.Label+" needs ffmpeg. Locate it under File, or choose another format.";locateEncoder.Focus();return;}
   if(!far.CommitPending()){estimate.Text="Check the depth range.";return;}if(passesAvailable)RenderSettings.Passes=passes;
   var chosenBlur=MotionBlurSettings.SimplePresets[Math.Max(0,motionBlur.SelectedIndex)];
   if(traceless is null){RenderSettings.Quality=RenderSettings.QualityFromDisplayRow(Math.Max(0,quality.SelectedIndex));RenderSettings.CustomSampleBudget=RenderSettings.Quality==0?null:sampleBudget;}RenderSettings.SetSize(size.Size.Width,size.Size.Height);RenderSettings.CustomFrameRate=selectedRate.ToString();RenderSettings.Speed=selectedSpeed;RenderSettings.MotionBlurSamples=chosenBlur.Samples;RenderSettings.ShutterAngle=chosenBlur.ShutterDeg;RenderSettings.MotionBlurSplitSamples=true;RenderSettings.Format=(ExportFormat)Math.Max(0,format.SelectedIndex);RenderSettings.StillFormat=ExportFormats.Stills[Math.Max(0,stillFormat.SelectedIndex)];RenderSettings.Range=wantFull?VideoRange.Full:VideoRange.Limited;RenderSettings.TransparentSky=wantAlpha;RenderSettings.CameraData=cameraData.IsChecked==true;RenderSettings.RestoreComposition(draft);RenderSettings.OutputFolder=folder.Text.Trim();RenderSettings.OpenFolderWhenDone=openFolder.IsChecked==true;
   Choice=still.IsChecked==true?Target.Still:thumbnail.IsChecked==true?Target.Thumbnail:shotTarget.IsChecked==true?Target.Shot:Target.Window;IncludeCrosshair=cross?.IsChecked==true;DialogResult=true;
  };
  Closed+=(s,e)=>PreviewCancelRequested?.Invoke(this,EventArgs.Empty);
 }
}
