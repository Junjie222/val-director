using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Screen props in Properties > Objects: the Add buttons and the selected screen's rows (model or screen part, media,
// timing, power and brightness, CRT look, raster light, sound). Media and models are copied next to the project when chosen.
sealed partial class SceneObjectsPanel
{
 internal bool PickingScreenPart {get;private set;}
 void AddScreenButtons(Panel body)
 {
  Props.Buttons(body,"Screen",Props.Command("CRT TV","ObjectAddCrt",()=>AddScreen(ScreenSettings.Crt),"Add a tube TV standing on the floor in front of the camera, facing you. Choose what it plays under Media."),
   Props.Command("Flat","ObjectAddFlatScreen",()=>AddScreen(ScreenSettings.Flat),"Add a 16:9 flat screen on a stand, facing the camera."),
   Props.Command("Panel","ObjectAddScreenPanel",()=>AddScreen(ScreenSettings.Panel),"Add a floating 16:9 panel facing the camera."));
  Props.Buttons(body,Props.Command("Screen from your model…","ObjectAddCustomScreen",ChooseCustomScreen,"Import your own .glb (copied next to the project) and choose which part of it is the screen."));
 }
 static string? Folder=>ScreenMedia.ProjectFolder;
 // A new screen 3 m ahead facing the camera; TVs and flat screens stand on the floor below that point when there is one.
 internal SceneObject? AddScreen(string model,string? glb=null)
 {
  if(model==ScreenSettings.Custom&&glb is null)return null;
  var c=camera();var p=new Point3D(c.X,c.Y,c.Z)+NativeStage.CameraBasis(c).Forward*300;var s=ScreenSettings.For(model);var name=model switch{ScreenSettings.Crt=>"CRT TV",ScreenSettings.Flat=>"Flat screen",ScreenSettings.Panel=>"Screen panel",_=>Path.GetFileNameWithoutExtension(glb!)};
  try
  {
   if(glb is not null)
   {
    if(Folder is not { } folder){Message?.Invoke("Save the project first: your model is copied next to it.");return null;}
    var (rel,sha)=ScreenMedia.ImportModel(glb,folder);var loaded=ScreenModels.LoadGlb(ScreenMedia.Resolve(rel,sha,folder)!,sha);s=s with{ModelFile=rel,ModelSha256=sha,ScreenPart=GuessScreenPart(loaded)};
    if(name.Length>60)name=name[..60];if(string.IsNullOrWhiteSpace(name))name="Screen";
   }
  }
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){Message?.Invoke("Model not added: "+e.Message);return null;}
  if(model!=ScreenSettings.Panel&&WorldRays.Current?.Hit(p+new Vector3D(0,0,60),new(0,0,-1),2000) is { } floor)p=new(p.X,p.Y,p.Z+60-floor.Distance);
  var o=new SceneObject{Kind="screen",Name=name,Screen=s,X=p.X,Y=p.Y,Z=p.Z,Yaw=FacingYaw(c,ScreenModels.For(s).Model.Normal),Pitch=model==ScreenSettings.Panel?Math.Clamp(-c.Pitch,-89,89):0,Shadows=model!=ScreenSettings.Panel};
  AddObject(o);return RenderSettings.Composition.Objects?.FirstOrDefault(x=>x.Id==o.Id);
 }
 // The yaw that turns a model's screen (facing `normal` in its own axes) toward the camera.
 internal static double FacingYaw(CameraPose c,Vector3D normal)=>CameraMath.Wrap(270-c.Yaw-Math.Atan2(normal.Y,normal.X)*180/Math.PI);
 // A material named like a screen, else the part with the largest area.
 internal static string GuessScreenPart(ScreenModels.CustomModel m)
 {
  var named=m.Materials.FirstOrDefault(n=>new[]{"screen","display","monitor","lcd","tv","glass"}.Any(k=>n.Contains(k,StringComparison.OrdinalIgnoreCase)));if(named is not null)return "material:"+named;
  double Area(RecordedPlayers.Part p){double a=0;var v=p.Vertices;for(var t=0;t+2<p.Indices.Length;t+=3){Point3D P(int i)=>new(v[p.Indices[t+i]*12],v[p.Indices[t+i]*12+1],v[p.Indices[t+i]*12+2]);a+=Vector3D.CrossProduct(P(1)-P(0),P(2)-P(0)).Length;}return a;}
  var best=0;for(var i=1;i<m.Parts.Length;i++)if(Area(m.Parts[i])>Area(m.Parts[best]))best=i;return "part:"+best;
 }
 internal void AddCustomScreenFromMenu()=>ChooseCustomScreen();
 void ChooseCustomScreen()
 {
  if(Folder is null){Message?.Invoke("Save the project first: your model is copied next to it.");return;}
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Screen from your model",Filter="glTF binary (*.glb)|*.glb"};if(dialog.ShowDialog(Window.GetWindow(this))==true)AddScreen(ScreenSettings.Custom,dialog.FileName);
 }
 void EditScreen(Func<ScreenSettings,ScreenSettings> change,object? gesture=null)=>Edit(o=>o.Screen is { } s?o with{Screen=change(s)}:o,gesture);
 // Copies the media next to the project and plays it on the selected screen from the playhead.
 internal bool SetScreenMedia(string file)
 {
  if(Selected is not {Kind:"screen"})return false;if(Folder is not { } folder){Message?.Invoke("Save the project first: screen media is copied next to it.");return false;}
  try{_=ScreenMedia.Kind(file);var (rel,sha)=ScreenMedia.ImportMedia(file,folder);var name=Path.GetFileName(file);if(name.Length>200)name=name[^200..];var start=binding.Time;EditScreen(s=>s with{Media=rel,MediaSha256=sha,MediaName=name,StartMs=s.Media is null?start:s.StartMs});Rebuild();return true;}
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){Message?.Invoke("Media not added: "+e.Message);return false;}
 }
 void ChooseMedia()
 {
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Screen media",Filter="Video or image|*.mp4;*.mov;*.webm;*.mkv;*.m4v;*.png;*.jpg;*.jpeg|All files|*.*"};if(dialog.ShowDialog(Window.GetWindow(this))==true)SetScreenMedia(dialog.FileName);
 }
 static string FormatVideo(ScreenSettings s,ScreenMedia.Video v)=>$"{s.MediaName} · {v.Width}×{v.Height} · {v.FpsNumerator/(double)v.FpsDenominator:0.##} fps · {v.DurationSeconds:0.0} s{(v.HasAudio?" · sound":"")}";
 internal static string Describe(ScreenSettings? s)
 {
  if(s is null)return "";if(s.Media is null)return "No media: choose a video or image";var path=ScreenMedia.Resolve(s.Media,s.MediaSha256);if(path is null)return "Missing: "+s.MediaName+" (add it again)";
  if(s.IsImage)return s.MediaName+" · image";
  try{return FormatVideo(s,ScreenMedia.Probe(path));}
  catch(Exception e)when(e is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){return s.MediaName+" · unreadable: "+e.Message;}
 }
 string DescribeNonBlocking(ScreenSettings? s)
 {
  if(s is null)return "";if(s.Media is null)return "No media: choose a video or image";var path=ScreenMedia.Resolve(s.Media,s.MediaSha256);if(path is null)return "Missing: "+s.MediaName+" (add it again)";
  if(s.IsImage)return s.MediaName+" · image";
  return ScreenMedia.TryProbeNonBlocking(path,out var video,out var error,()=>Dispatcher.BeginInvoke(new Action(Refresh),System.Windows.Threading.DispatcherPriority.Background)) switch
  {
   ScreenMedia.ProbeStatus.Ready=>FormatVideo(s,video!),
   ScreenMedia.ProbeStatus.Failed=>s.MediaName+" · unreadable: "+error,
   _=>s.MediaName+" · reading…"
  };
 }
 void ScreenRows(SceneObject o)
 {
  var s=o.Screen!;
  if(s.Model==ScreenSettings.Custom)
  {
   var path=ScreenMedia.Resolve(s.ModelFile,s.ModelSha256);ScreenModels.CustomModel? model=null;try{if(path is not null)model=ScreenModels.LoadGlb(path,s.ModelSha256!);}catch(InvalidDataException){}
   if(model is null)detail.Children.Add(Props.Note("Own model missing or unreadable: "+s.ModelFile+". A flat screen stands in."));
   else
   {
    var items=model.Materials.Select(m=>("material:"+m,"Material: "+m)).Concat(model.PartNames.Select((n,i)=>("part:"+i,$"Part {i}: {n}"))).ToArray();
    var part=new ComboBox{Name="ScreenPart",ItemsSource=items.Select(x=>x.Item2).ToArray(),SelectedIndex=Array.FindIndex(items,x=>x.Item1==s.ScreenPart),MaxDropDownHeight=300};
    Props.Row(detail,"Screen part",part,"Which material or part of your model plays the media.");part.SelectionChanged+=(x,e)=>{if(!updating&&part.SelectedIndex>=0)EditScreen(v=>v with{ScreenPart=items[part.SelectedIndex].Item1});};
    refresh.Add(()=>{if(Shown?.Screen is { } v)part.SelectedIndex=Array.FindIndex(items,x=>x.Item1==v.ScreenPart);});
    Props.Buttons(detail,Props.Command("Pick in viewport","ScreenPickPart",()=>{PickingScreenPart=true;SelectionChanged?.Invoke();Message?.Invoke("Click your model's screen in the viewport. Esc cancels.");},"Click the part of your model that should show the media."));
   }
  }
  else
  {
   string[] models=[ScreenSettings.Crt,ScreenSettings.Flat,ScreenSettings.Panel];var shape=new ComboBox{Name="ScreenModel",ItemsSource=new[]{"CRT TV","Flat screen","Floating panel"},SelectedIndex=Array.IndexOf(models,s.Model)};
   Props.Row(detail,"Model",shape);shape.SelectionChanged+=(x,e)=>{if(!updating&&shape.SelectedIndex>=0)EditScreen(v=>v with{Model=models[shape.SelectedIndex]});};refresh.Add(()=>{if(Shown?.Screen is { } v)shape.SelectedIndex=Array.IndexOf(models,v.Model);});
  }
  var media=new TextBlock{Name="ScreenMediaStatus",TextWrapping=TextWrapping.Wrap,Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(detail,"Media",media);refresh.Add(()=>media.Text=DescribeNonBlocking(Shown?.Screen));
  Props.Buttons(detail,Props.Command("Choose media…","ScreenChooseMedia",ChooseMedia,"A video (MP4, MOV, WebM, MKV) or an image (PNG, JPG), copied next to the project."),Props.Command("Clear","ScreenClearMedia",()=>EditScreen(v=>v with{Media=null,MediaSha256=null,MediaName=null,Audio=false})));
  Plain("ScreenStart","Starts at",-86400,86400,.1,2,"s",v=>v.StartMs/1000.0,(v,x)=>v with{StartMs=(long)Math.Round(x*1000)},"Replay time at which the media's first frame shows. Before it the first frame holds (or the loop continues).");
  Props.Buttons(detail,Props.Command("Start at playhead","ScreenStartHere",()=>{var t=binding.Time;EditScreen(v=>v with{StartMs=t});},"Play the media from its first frame at the playhead."));
  var loop=Props.Toggle(detail,"Loop","ScreenLoop",v=>{if(!updating)EditScreen(x=>x with{Loop=v});},"Repeat the media; otherwise its last frame holds.");refresh.Add(()=>loop.IsChecked=Shown?.Screen?.Loop==true);
  Plain("ScreenSpeed","Speed",.1,4,.05,2,"×",v=>v.Speed,(v,x)=>v with{Speed=x});
  var fits=ScreenSettings.Fits;var fit=new ComboBox{Name="ScreenFit",ItemsSource=new[]{"Fill (crop)","Fit (bars)","Stretch"},SelectedIndex=Array.IndexOf(fits,s.Fit)};
  Props.KeyRow(detail,"Fit",fit,rows.Add(ObjectKeyCatalog.Id(o.Id,"screen-fit"),fit,_=>{}));fit.SelectionChanged+=(x,e)=>{if(!updating&&fit.SelectedIndex>=0)EditScreen(v=>v with{Fit=fits[fit.SelectedIndex]});};refresh.Add(()=>{if(Shown?.Screen is { } v)fit.SelectedIndex=Array.IndexOf(fits,v.Fit);});
  var on=new CheckBox{Name="ScreenOn",Content="On",Focusable=false,VerticalAlignment=VerticalAlignment.Center};
  Props.KeyRow(detail,"Power",on,rows.Add(ObjectKeyCatalog.Id(o.Id,"screen-on"),on,m=>on.FontWeight=m==KeyMark.OnKey?FontWeights.Bold:FontWeights.Normal),"Keyable: the screen switches where the keyed value crosses one half.");
  on.Checked+=(x,e)=>{if(!updating)EditScreen(v=>v with{On=true});};on.Unchecked+=(x,e)=>{if(!updating)EditScreen(v=>v with{On=false});};refresh.Add(()=>on.IsChecked=Shown?.Screen?.On==true);
  foreach(var id in new[]{"screen-brightness","screen-scanlines","screen-curvature","screen-flicker","screen-glow"})Field(detail,id);
  Field(detail,"screen-light","How strongly the screen lights its surroundings: a soft light over the glass in the picture's average colour (shadowed in path-traced renders).");
  var audio=Props.Toggle(detail,"Include sound in movie renders","ScreenAudio",v=>{if(!updating)EditScreen(x=>x with{Audio=v});},"The media's sound is muted by default; on, it is mixed into MP4/MOV renders at the media's timing.");refresh.Add(()=>audio.IsChecked=Shown?.Screen?.Audio==true);
  Plain("ScreenVolume","Volume",0,1,.01,2,"",v=>v.Volume,(v,x)=>v with{Volume=x});
 }
 void Plain(string name,string label,double min,double max,double step,int decimals,string unit,Func<ScreenSettings,double> get,Func<ScreenSettings,double,ScreenSettings> set,string? tip=null)
 {
  var f=new ValueField(name,min,max,step,decimals,unit);fields.Add(f);Props.KeyRow(detail,label,f,null,tip);
  f.ValueChanged+=v=>{if(!updating)EditScreen(s=>set(s,v),f.DragGesture);};f.DragCancelled+=Cancel;refresh.Add(()=>{if(Shown?.Screen is { } s)f.SetValue(get(s));});
 }
 internal void CancelPick(){if(!PickingScreenPart)return;PickingScreenPart=false;SelectionChanged?.Invoke();}
 // A viewport click while picking: the nearest triangle of the selected own model under the ray chooses the screen part.
 internal bool PickScreenPart(Point3D origin,Vector3D ray)
 {
  PickingScreenPart=false;SelectionChanged?.Invoke();if(Selected is not {Screen:{Model:ScreenSettings.Custom} s} o)return false;
  var path=ScreenMedia.Resolve(s.ModelFile,s.ModelSha256);if(path is null)return false;var model=ScreenModels.LoadGlb(path,s.ModelSha256!);
  var pose=SceneObjects.Evaluate(o with{Hidden=false},binding.Time,(p,t)=>p>=0&&p<match.Players.Count?match.Sample(p,t):null,match.EyeOffsetCm);if(pose is null)return false;
  var hit=Raycast(model.Parts,pose.Transform,origin,ray);if(hit<0){Message?.Invoke("No part of your model under the pointer.");return false;}
  EditScreen(v=>v with{ScreenPart="part:"+hit});Rebuild();Message?.Invoke("Screen part: "+model.PartNames[hit]);return true;
 }
 internal static int Raycast(RecordedPlayers.Part[] parts,Matrix3D transform,Point3D origin,Vector3D ray)
 {
  var best=double.MaxValue;var hit=-1;
  for(var i=0;i<parts.Length;i++)
  {
   var v=parts[i].Vertices;var ix=parts[i].Indices;var w=new Point3D[v.Length/12];for(var k=0;k<w.Length;k++)w[k]=transform.Transform(new Point3D(v[k*12],v[k*12+1],v[k*12+2]));
   for(var t=0;t+2<ix.Length;t+=3)
   {
    var a=w[ix[t]];var e1=w[ix[t+1]]-a;var e2=w[ix[t+2]]-a;var pv=Vector3D.CrossProduct(ray,e2);var det=Vector3D.DotProduct(e1,pv);if(Math.Abs(det)<1e-12)continue;
    var tv=origin-a;var u=Vector3D.DotProduct(tv,pv)/det;if(u<0||u>1)continue;var q=Vector3D.CrossProduct(tv,e1);var vv=Vector3D.DotProduct(ray,q)/det;if(vv<0||u+vv>1)continue;
    var d=Vector3D.DotProduct(e2,q)/det;if(d>0&&d<best){best=d;hit=i;}
   }
  }
  return hit;
 }
}
