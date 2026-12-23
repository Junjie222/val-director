using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Spray paint in Properties > Scene: the Paint section (tool, brush, image) and the rows of a selected spray group or image spray. The
// tool paints in the Shot camera viewport (StudioWindow forwards left-drags): spray and eraser strokes follow the surfaces under the
// pointer, Image places the chosen PNG on the clicked surface. A stroke previews live and lands as one undo step when the button is released.
sealed partial class SceneObjectsPanel
{
 internal enum PaintTool{Off,Spray,Eraser,Image,Text}
 internal PaintTool Tool {get;private set;}PaintTool lastTool=PaintTool.Spray;
 // The brush and image are per session (the strokes keep what they were painted with).
 internal static PaintStroke Brush {get;set;}=new(){Red=.96,Green=.18,Blue=.52,Size=12,Softness=.5,Opacity=1};
 internal static (string Relative,string Sha,string Name,double Aspect)? BrushImage {get;set;}
 internal static double ImageWidthCm {get;set;}=100;
 // The Text tool's lettering (per session; a placed text spray keeps what it was typed with and can be retyped).
 internal static string BrushText {get;set;}="";internal static string BrushTextFont {get;set;}=GraffitiText.DefaultFont;internal static int BrushTextStyle {get;set;}internal static int BrushTextSeed {get;set;}
 internal static double TextHeightCm {get;set;}=80;
 // New spray groups, images and text start with Draw on from the playhead when this is on.
 internal static bool DrawOnNew {get;set;}internal static double DrawOnNewSeconds {get;set;}=2;
 static Color BrushColour=>Color.FromRgb((byte)Math.Round(Brush.Red*255),(byte)Math.Round(Brush.Green*255),(byte)Math.Round(Brush.Blue*255));
 // The draw-on finishes at the playhead, so the paint stays visible while it is being made.
 PaintSettings NewPaint(PaintSettings p)=>DrawOnNew?p with{DrawOn=true,DrawStartMs=binding.Time-(long)Math.Round(DrawOnNewSeconds*1000),DrawSeconds=DrawOnNewSeconds}:p;
 public event Action? PaintPreview,PaintToolChanged;
 CompositionSettings? strokeBaseline;SprayPaint.StrokeBuilder? stroke;string? strokeTarget;bool strokeNew,strokeFull;
 ComboBox? toolChoice;TextBlock? imageStatus;
 internal bool Stroking=>stroke is not null;
 void PaintSection()
 {
  var body=Props.Section(this,"Paint",false,"PaintSection",()=>Tool==PaintTool.Off?"Tool off":Tool.ToString());
  toolChoice=Props.Choice("PaintToolChoice",["Off","Spray","Eraser","Image","Text"],i=>{if(!updating)SetPaintTool((PaintTool)i);});var wasUpdating=updating;updating=true;toolChoice.SelectedIndex=(int)Tool;updating=wasUpdating;
  Props.Row(body,"Tool",toolChoice,$"{Keybinds.Describe(KeyAction.PaintTool)} turns the tool on and off. Left-drag in the Shot camera to spray or erase, or click a surface to place the image or the typed text; right-drag still flies.");
  var colour=new ColorField("PaintColour",[("Pink",Color.FromRgb(245,46,133)),("Red",Color.FromRgb(220,30,30)),("Yellow",Color.FromRgb(250,210,30)),("Teal",Color.FromRgb(20,200,180)),("Black",Color.FromRgb(15,15,15)),("White",Colors.White)]);
  colour.SetValue(Color.FromRgb((byte)Math.Round(Brush.Red*255),(byte)Math.Round(Brush.Green*255),(byte)Math.Round(Brush.Blue*255)));colour.ColorChanged+=c=>Brush=Brush with{Red=c.R/255d,Green=c.G/255d,Blue=c.B/255d};Props.Row(body,"Colour",colour);
  ValueField Num(string name,string label,double min,double max,double step,int decimals,string unit,double value,Action<double> set,string? tip=null){var f=new ValueField(name,min,max,step,decimals,unit);f.SetValue(value);f.ValueChanged+=set;Props.Row(body,label,f,tip);return f;}
  Num("PaintSize","Size",.5,200,.5,1,"cm",Brush.Size,v=>Brush=Brush with{Size=v},"Brush radius on the surface. Strokes keep the size they were painted with.");
  Num("PaintSoftness","Softness",0,1,.01,2,"",Brush.Softness,v=>Brush=Brush with{Softness=v},"0 = a hard edge; higher values feather the edge with a fine spray grain and a little overspray.");
  Num("PaintOpacity","Opacity",0,1,.01,2,"",Brush.Opacity,v=>Brush=Brush with{Opacity=v});
  var keep=Props.Toggle(body,"Show in white world","PaintBrushWhiteWorld",v=>Brush=Brush with{WhiteWorld=v},"On: new strokes keep their colour over Look > White world. Off: they bleach with the map, leaving a faint imprint.");keep.IsChecked=Brush.WhiteWorld;
  imageStatus=new TextBlock{Name="PaintImageStatus",TextWrapping=TextWrapping.Wrap,Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(body,"Image",imageStatus);ShowBrushImage();
  Props.Buttons(body,Props.Command("Choose image…","PaintChooseImage",ChooseBrushImage,"A PNG (transparency is kept), copied next to the project. The Image tool then places it where you click."));
  Num("PaintImageWidth","Image width",1,2000,1,0,"cm",ImageWidthCm,v=>ImageWidthCm=v,"Width of a newly placed image; its height follows the image's aspect.");
  // ---- typed graffiti
  var text=new TextBox{Name="PaintText",Text=BrushText,MaxLength=GraffitiText.MaxLength};text.TextChanged+=(s,e)=>BrushText=text.Text;
  text.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter){SetPaintTool(PaintTool.Text);e.Handled=true;}};
  Props.Row(body,"Text",text,"Type the graffiti, then click a surface with the Text tool (Enter turns it on). It is sprayed in the brush colour and can be retyped afterwards under Scene objects.");
  var font=new ComboBox{Name="PaintTextFont",ItemsSource=GraffitiText.FontNames,SelectedItem=BrushTextFont,MaxDropDownHeight=300,Focusable=false};font.SelectionChanged+=(s,e)=>{if(font.SelectedItem is string f)BrushTextFont=f;};Props.Row(body,"Font",font,"Any font installed on this PC");
  var style=Props.Choice("PaintTextStyle",GraffitiText.Styles,i=>BrushTextStyle=i);style.SelectedIndex=BrushTextStyle;Props.Row(body,"Text style",style,"Spray: soft edges, grain and a few drips. Drippy: heavy paint that runs. Marker: crisp letters. Outline: filled letters with a contrasting edge.");
  Num("PaintTextHeight","Text height",1,2000,1,0,"cm",TextHeightCm,v=>TextHeightCm=v,"Height of newly placed lettering (drips included); its width follows the text.");
  Num("PaintTextSeed","Text seed",0,GraffitiText.MaxSeed,1,0,"",BrushTextSeed,v=>BrushTextSeed=(int)Math.Round(v),"Changes the wobble of the letters, the spray grain and where the drips run. The same seed always draws the same lettering.");
  Props.Buttons(body,Props.Command("Place text","PaintTextTool",()=>SetPaintTool(PaintTool.Text),"Turn the Text tool on, then click a surface to spray the typed text there."));
  // ---- animation of new paint
  var drawNew=Props.Toggle(body,"Draw on new paint","PaintDrawOnNew",v=>DrawOnNew=v,"On: a new spray group, image or text appears stroke by stroke (text and images wipe in left to right), finishing at the playhead so it stays visible while you work. Move its start, or key Reveal and Paint opacity, under Scene objects.");drawNew.IsChecked=DrawOnNew;
  Num("PaintDrawOnNewSeconds","Draw-on time",0,600,.1,2,"s",DrawOnNewSeconds,v=>DrawOnNewSeconds=v,"How long new paint takes to appear when Draw on new paint is on.");
  Props.Buttons(body,Props.Command("New spray group","PaintNewGroup",()=>NewPaintGroup(),"Start a new group: it appears in the Outliner and the next strokes go into it."));
 }
 void ShowBrushImage(){if(imageStatus is not null)imageStatus.Text=BrushImage is { } b?$"{b.Name} · {b.Aspect:0.##}:1":"None: choose a PNG";}
 internal bool SetPaintTool(PaintTool t)
 {
  if(t!=PaintTool.Off)lastTool=t;PaintCancel();Tool=t;updating=true;try{if(toolChoice is not null)toolChoice.SelectedIndex=(int)t;}finally{updating=false;}
  Props.RefreshHeaders(this);PaintToolChanged?.Invoke();
  Message?.Invoke(t switch{PaintTool.Off=>"Paint tool off.",PaintTool.Eraser=>"Eraser: left-drag over paint of the selected spray group.",PaintTool.Image=>BrushImage is null?"Image: choose a PNG under Paint, then click a surface.":"Image: click a surface to place "+BrushImage.Value.Name+".",PaintTool.Text=>string.IsNullOrWhiteSpace(BrushText)?"Text: type the graffiti under Paint, then click a surface.":"Text: click a surface to spray \""+BrushText.Trim()+"\".",_=>"Spray: left-drag over the map. Each release is one undo step."});
  return true;
 }
 internal void TogglePaintTool()=>SetPaintTool(Tool==PaintTool.Off?lastTool:PaintTool.Off);
 internal SceneObject? NewPaintGroup()
 {
  var o=new SceneObject{Kind="paint",Name=SprayPaint.NextName(RenderSettings.Composition.Objects,"Spray"),Shadows=false,Paint=NewPaint(new PaintSettings{Strokes=[]})};AddObject(o);return RenderSettings.Composition.Objects?.FirstOrDefault(x=>x.Id==o.Id);
 }
 // Strokes go into the selected spray group, else the newest one; spraying with none starts "Spray 1".
 SceneObject? PaintTarget()=>Selected is {Kind:"paint"} s?s:RenderSettings.Composition.Objects?.LastOrDefault(o=>o.Kind=="paint");
 internal void ChooseBrushImage()
 {
  var dialog=new Microsoft.Win32.OpenFileDialog{Title="Image spray",Filter="PNG image (*.png)|*.png"};if(dialog.ShowDialog(Window.GetWindow(this))==true&&SetBrushImage(dialog.FileName))SetPaintTool(PaintTool.Image);
 }
 // Copies the PNG next to the project (hash-named) and makes it the Image tool's picture.
 internal bool SetBrushImage(string file)
 {
  if(Folder is not { } folder){Message?.Invoke("Save the project first: images are copied next to it.");return false;}
  try{var (rel,sha)=SprayPaint.ImportImage(file,folder);var layer=SprayPaint.Image(rel,sha,folder);var name=Path.GetFileName(file);BrushImage=(rel,sha,name.Length>200?name[^200..]:name,layer.Aspect);ShowBrushImage();return true;}
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException){Message?.Invoke("Image not added: "+e.Message);return false;}
 }
 // ---- viewport input (Shot camera): eye and pointer ray from StudioWindow.
 internal bool PaintPress(Point3D eye,Vector3D ray,Vector3D cameraUp)
 {
  if(Tool==PaintTool.Off)return false;PaintCancel();ray.Normalize();
  if(WorldRays.Current?.Hit(eye,ray,1_000_000) is not { } hit){Message?.Invoke("Nothing of the map under the pointer.");return true;}var p=eye+ray*hit.Distance;
  if(Tool==PaintTool.Image)
  {
   if(BrushImage is not { } img){Message?.Invoke("Choose an image under Paint first.");return true;}
   var placed=SprayPaint.DecalAt(p,hit.Normal,cameraUp,img.Relative,img.Sha,img.Name,img.Aspect,ImageWidthCm,SprayPaint.NextName(RenderSettings.Composition.Objects,Path.GetFileNameWithoutExtension(img.Name) is {Length:>0 and <=60} n?n:"Image"));
   AddObject(placed with{Paint=NewPaint(placed.Paint!)});
   Message?.Invoke("Image placed. Move (G) and rotate (R) it, or set its size under Scene objects.");return true;
  }
  if(Tool==PaintTool.Text)
  {
   if(string.IsNullOrWhiteSpace(BrushText)){Message?.Invoke("Type the graffiti under Paint first.");return true;}
   if(Folder is not { } folder){Message?.Invoke("Save the project first: the lettering is copied next to it.");return true;}
   try
   {
    var colour=BrushColour;var typed=BrushText.Trim();var img=GraffitiText.Import(typed,BrushTextFont,BrushTextStyle,BrushTextSeed,colour,folder);
    var placed=SprayPaint.DecalAt(p,hit.Normal,cameraUp,img.Relative,img.Sha,img.Name,img.Aspect,Math.Clamp(TextHeightCm*img.Aspect,1,10000),SprayPaint.NextName(RenderSettings.Composition.Objects,typed.Length>40?typed[..40]:typed));
    AddObject(placed with{Paint=NewPaint(placed.Paint! with{Text=typed,TextFont=BrushTextFont,TextStyle=BrushTextStyle,TextSeed=BrushTextSeed,TextColour=GraffitiText.Hex(colour),Opacity=Brush.Opacity,WhiteWorld=Brush.WhiteWorld})});
    Message?.Invoke("Text sprayed. Retype it, change its font, style or seed, or move (G) and rotate (R) it under Scene objects.");
   }
   catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException){Message?.Invoke("Text not placed: "+e.Message);}
   return true;
  }
  var target=PaintTarget();if(Tool==PaintTool.Eraser&&target is null){Message?.Invoke("Nothing to erase: paint a spray group first.");return true;}
  strokeBaseline=RenderSettings.Composition;strokeNew=target is null;strokeFull=false;
  strokeTarget=target?.Id??Guid.NewGuid().ToString("D");stroke=new SprayPaint.StrokeBuilder(Brush with{Erase=Tool==PaintTool.Eraser,Points=[]});stroke.Add(p,hit.Normal,-ray);Preview();return true;
 }
 internal void PaintDrag(Point3D eye,Vector3D ray)
 {
  if(stroke is null||strokeFull)return;ray.Normalize();if(WorldRays.Current?.Hit(eye,ray,1_000_000) is not { } hit)return;
  if(Existing().Sum(s=>s.Count)+stroke.Points>=SprayPaint.MaxGroupPoints){strokeFull=true;Message?.Invoke("This spray group is full: release and start a new group.");return;}
  if(stroke.Add(eye+ray*hit.Distance,hit.Normal,-ray))Preview();
 }
 PaintStroke[] Existing()=>strokeNew?[]:RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==strokeTarget)?.Paint?.Strokes??strokeBaseline?.Objects?.FirstOrDefault(o=>o.Id==strokeTarget)?.Paint?.Strokes??[];
 IReadOnlyList<SceneObject> Painted()
 {
  var b=strokeBaseline!;var list=b.Objects??[];var add=stroke!.Strokes;
  if(strokeNew)return [..list,new SceneObject{Id=strokeTarget!,Kind="paint",Name=SprayPaint.NextName(list,"Spray"),Shadows=false,Paint=NewPaint(new PaintSettings{Strokes=[..add]})}];
  return [..list.Select(o=>o.Id==strokeTarget&&o.Paint is { } p?o with{Paint=p with{Strokes=[..p.Strokes??[],..add]}}:o)];
 }
 // Live: the composition shows the stroke so far, without an undo step or a dirty project until release.
 void Preview(){if(stroke is null||strokeBaseline is null)return;RenderSettings.Composition=strokeBaseline with{Objects=Painted()};PaintPreview?.Invoke();}
 internal void PaintRelease()
 {
  if(stroke is null||strokeBaseline is null)return;var final=Painted();var target=strokeTarget;var created=strokeNew;var erase=stroke.Brush.Erase;
  RenderSettings.Composition=strokeBaseline;stroke=null;strokeBaseline=null;
  EditList(_=>final,erase?"Erased.":"Stroke painted.");if(created&&target is not null)Select(target);
 }
 internal void PaintCancel(){if(stroke is null||strokeBaseline is null){stroke=null;return;}RenderSettings.Composition=strokeBaseline;stroke=null;strokeBaseline=null;PaintPreview?.Invoke();}

 // ---- the selected spray group or image spray
 void EditPaint(Func<PaintSettings,PaintSettings> change,object? gesture=null)=>Edit(o=>o.Paint is { } p?o with{Paint=change(p)}:o,gesture);
 void PaintPlain(string name,string label,double min,double max,double step,int decimals,string unit,Func<PaintSettings,double> get,Func<PaintSettings,double,PaintSettings> set,string? tip=null)
 {
  var f=new ValueField(name,min,max,step,decimals,unit);fields.Add(f);Props.KeyRow(detail,label,f,null,tip);
  f.ValueChanged+=v=>{if(!updating)EditPaint(s=>set(s,v),f.DragGesture);};f.DragCancelled+=Cancel;refresh.Add(()=>{if(Shown?.Paint is { } s)f.SetValue(get(s));});
 }
 void PaintRows(SceneObject o)
 {
  var info=new TextBlock{Name="PaintGroupInfo",Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(detail,"Strokes",info);
  refresh.Add(()=>{var s=Shown?.Paint?.Strokes??[];info.Text=$"{s.Count(x=>!x.Erase)} strokes{(s.Any(x=>x.Erase)?$", {s.Count(x=>x.Erase)} erased":"")} · {s.Sum(x=>x.Count)} points";});
  Props.Buttons(detail,Props.Command("Spray here","PaintGroupSpray",()=>SetPaintTool(PaintTool.Spray),"Turn the Spray tool on; strokes go into this group."),Props.Command("Erase here","PaintGroupErase",()=>SetPaintTool(PaintTool.Eraser),"Turn the Eraser on; it removes this group's paint."));
  var keep=Props.ToggleKey(detail,"Show in white world","PaintGroupWhiteWorld",b=>ObjectSwitch("paint-white-world",b),v=>{if(!updating)EditPaint(p=>p with{Strokes=p.Strokes?.Select(s=>s with{WhiteWorld=v}).ToArray()});},"Every stroke in this group: on keeps its colour over Look > White world, off bleaches it with the map.");
  refresh.Add(()=>keep.IsChecked=Shown?.Paint?.Strokes is { } s&&s.All(x=>x.WhiteWorld));
  Field(detail,"paint-opacity");DrawOnRows(o,"Strokes appear in the order they were painted.");
 }
 // Typed graffiti: the lettering is drawn again from its text, font, style, colour and seed (a new hash-named picture each time).
 System.Windows.Threading.DispatcherTimer? retypeTimer;PaintSettings? retypePending;Action<string>? retypeText;
 // Types into the selected text spray's Text box and applies it, as Enter does.
 internal void RetypeForChecks(string text)=>retypeText?.Invoke(text);
 void Retype(PaintSettings p,bool wait=false)
 {
  if(wait)
  {
   // Dragging the seed or the colour picker: draw once the value has settled, not for every step.
   retypePending=p;if(retypeTimer is null){retypeTimer=new(){Interval=TimeSpan.FromMilliseconds(300)};retypeTimer.Tick+=(s,e)=>{retypeTimer!.Stop();if(retypePending is { } q){retypePending=null;Retype(q);}};}
   retypeTimer.Stop();retypeTimer.Start();return;
  }
  retypePending=null;retypeTimer?.Stop();
  if(Selected is not {Kind:"decal"}||p.Text is null)return;if(Folder is not { } folder){Message?.Invoke("Save the project first: the lettering is copied next to it.");return;}
  try
  {
   GraffitiText.TryColour(p.TextColour,out var colour);var img=GraffitiText.Import(p.Text,p.TextFont??GraffitiText.DefaultFont,p.TextStyle,p.TextSeed,colour,folder);
   Edit(x=>x with{Paint=p with{Image=img.Relative,ImageSha256=img.Sha,ImageName=img.Name},WidthCm=Math.Clamp(Math.Round(x.HeightCm*img.Aspect,1),1,10000)});
  }
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException){Message?.Invoke("Text not changed: "+e.Message);}
 }
 void TextRows()
 {
  var box=new TextBox{Name="PaintDecalText",Text=Shown?.Paint?.Text??"",MaxLength=GraffitiText.MaxLength};Props.Row(detail,"Text",box,"Retype the lettering; Enter applies it. Its height stays and its width follows the text.");
  void Apply(){if(!updating&&Shown?.Paint is { } p&&box.Text.Trim() is {Length:>0} t&&t!=p.Text)Retype(p with{Text=t});}
  retypeText=t=>{box.Text=t;Apply();};box.LostKeyboardFocus+=(s,e)=>Apply();box.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter){Apply();e.Handled=true;}};refresh.Add(()=>{if(!box.IsKeyboardFocusWithin&&Shown?.Paint?.Text is { } t)box.Text=t;});
  var font=new ComboBox{Name="PaintDecalFont",ItemsSource=GraffitiText.FontNames,MaxDropDownHeight=300,Focusable=false};Props.Row(detail,"Font",font);
  font.SelectionChanged+=(s,e)=>{if(!updating&&font.SelectedItem is string f&&Shown?.Paint is { } p&&f!=p.TextFont)Retype(p with{TextFont=f});};refresh.Add(()=>font.SelectedItem=Shown?.Paint?.TextFont);
  var style=Props.Choice("PaintDecalTextStyle",GraffitiText.Styles,i=>{if(!updating&&Shown?.Paint is { } p&&i!=p.TextStyle)Retype(p with{TextStyle=i});});Props.Row(detail,"Text style",style);refresh.Add(()=>style.SelectedIndex=Shown?.Paint?.TextStyle??0);
  var colour=new ColorField("PaintDecalTextColour",[("Pink",Color.FromRgb(245,46,133)),("Red",Color.FromRgb(220,30,30)),("Yellow",Color.FromRgb(250,210,30)),("Teal",Color.FromRgb(20,200,180)),("Black",Color.FromRgb(15,15,15)),("White",Colors.White)]);Props.Row(detail,"Colour",colour);
  colour.ColorChanged+=c=>{if(!updating&&Shown?.Paint is { } p&&GraffitiText.Hex(c)!=p.TextColour)Retype(p with{TextColour=GraffitiText.Hex(c)},colour.Gesture is not null);};refresh.Add(()=>{if(GraffitiText.TryColour(Shown?.Paint?.TextColour,out var c)&&retypePending is null)colour.SetValue(c);});
  var seed=new ValueField("PaintDecalTextSeed",0,GraffitiText.MaxSeed,1,0,"");fields.Add(seed);Props.Row(detail,"Text seed",seed,"Changes the wobble of the letters, the spray grain and where the drips run. The same seed always draws the same lettering.");
  seed.ValueChanged+=v=>{if(!updating&&Shown?.Paint is { } p&&(int)Math.Round(v)!=p.TextSeed)Retype(p with{TextSeed=(int)Math.Round(v)},seed.DragGesture is not null);};refresh.Add(()=>{if(Shown?.Paint is { } p&&retypePending is null)seed.SetValue(p.TextSeed);});
 }
 void DecalRows(SceneObject o)
 {
  if(o.Paint?.Text is not null)TextRows();
  var status=new TextBlock{Name="PaintDecalImage",TextWrapping=TextWrapping.Wrap,Foreground=Props.Text,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center};Props.Row(detail,"Image",status);
  refresh.Add(()=>{var p=Shown?.Paint;var layer=p is null?null:SprayPaint.Image(p.Image,p.ImageSha256);status.Text=p is null?"":layer is {Missing:true}?"Missing: "+p.ImageName+" (choose it again)":$"{p.ImageName} · {layer!.SourceWidth}×{layer.SourceHeight}";});
  Props.Buttons(detail,Props.Command("Replace image…","PaintDecalReplace",()=>{var d=new Microsoft.Win32.OpenFileDialog{Title="Image spray",Filter="PNG image (*.png)|*.png"};if(d.ShowDialog(Window.GetWindow(this))==true)ReplaceDecalImage(d.FileName);},"Swap the picture; position, size and settings stay."),
   Props.Command("Fit aspect","PaintDecalAspect",()=>{if(Shown is {Paint:{ } p} v)Edit(x=>x with{HeightCm=Math.Clamp(Math.Round(x.WidthCm/SprayPaint.Image(p.Image,p.ImageSha256).Aspect,1),1,10000)});},"Set the height from the width and the image's aspect."));
  Field(detail,"paint-opacity");
  Field(detail,"paint-depth","How far in front of and behind its plane the image reaches: it wraps onto surfaces within it.");
  var keep=Props.ToggleKey(detail,"Show in white world","PaintDecalWhiteWorld",b=>ObjectSwitch("paint-white-world",b),v=>{if(!updating)EditPaint(p=>p with{WhiteWorld=v});},"On keeps the image's colours over Look > White world; off bleaches it with the map.");refresh.Add(()=>keep.IsChecked=Shown?.Paint?.WhiteWorld==true);
  DrawOnRows(o,"The image wipes in from left to right.");
 }
 internal bool ReplaceDecalImage(string file)
 {
  if(Selected is not {Kind:"decal"})return false;if(Folder is not { } folder){Message?.Invoke("Save the project first: images are copied next to it.");return false;}
  try{var (rel,sha)=SprayPaint.ImportImage(file,folder);var name=Path.GetFileName(file);EditPaint(p=>p with{Image=rel,ImageSha256=sha,ImageName=name.Length>200?name[^200..]:name});Rebuild();return true;}
  catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException){Message?.Invoke("Image not added: "+e.Message);return false;}
 }
 void DrawOnRows(SceneObject o,string order)
 {
  var on=Props.Toggle(detail,"Draw on","PaintDrawOn",v=>{if(updating)return;var t=binding.Time;EditPaint(p=>p with{DrawOn=v,DrawStartMs=v&&!p.DrawOn?t:p.DrawStartMs});},"Off by default. On: the paint appears over Duration from Starts at. "+order+" Reveal (keyable) scales it, so keys give any other timing.");
  refresh.Add(()=>on.IsChecked=Shown?.Paint?.DrawOn==true);
  PaintPlain("PaintDrawStart","Starts at",-86400,86400,.1,2,"s",p=>p.DrawStartMs/1000.0,(p,v)=>p with{DrawStartMs=(long)Math.Round(v*1000)});
  Props.Buttons(detail,Props.Command("Start at playhead","PaintDrawHere",()=>{var t=binding.Time;EditPaint(p=>p with{DrawStartMs=t,DrawOn=true});},"Begin drawing on at the playhead."));
  PaintPlain("PaintDrawSeconds","Duration",0,600,.1,2,"s",p=>p.DrawSeconds,(p,v)=>p with{DrawSeconds=v});
  Field(detail,"paint-reveal");
 }
}
