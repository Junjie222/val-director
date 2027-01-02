using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
sealed partial class SceneObjectsPanel : StackPanel
{
 readonly SceneKeyBinding binding;readonly Func<CameraPose> camera;readonly MatchData match;readonly NativePropCatalog catalog;readonly ListBox outliner;readonly StackPanel detail=new(),chosen;IReadOnlyList<SceneObject>? shownObjects;readonly ComboBox picker=new(){IsEditable=true,IsTextSearchEnabled=false,MaxDropDownHeight=300};
 readonly List<Action> refresh=[];SceneKeyRows rows;bool updating;string? selected;readonly List<ValueField> fields=[];readonly ComboBox category=new(){Name="NativePropCategory",ItemsSource=new[]{"All","Vegetation","Props","Weapons","Abilities","Map"},SelectedIndex=0};
 public event Action? Changed,SelectionChanged,GestureStarted,GestureCancelled;public event Action<string>? Message;
 public string? SelectedId=>selected;internal SceneKeyRows Keys=>rows;public SceneObject? Selected=>RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==selected);
 internal bool RotationMode {get;private set;}
 SceneObject? Shown=>rows.Shown().Objects?.FirstOrDefault(o=>o.Id==selected);
 public SceneObjectsPanel(SceneKeyBinding keys,Func<CameraPose> pose,MatchData match,GltfScene scene,ListBox list)
 {
  Name="SceneObjectsPanel";Focusable=true;binding=keys;camera=pose;this.match=match;catalog=new(scene);outliner=list;rows=NewRows();chosen=Props.Section(this,"Selected",true,"SceneObjectSelected",()=>Selected?.Name??"");chosen.Children.Add(detail);var body=Props.Section(this,"Add to the scene",true,"SceneObjectsSection",()=>RenderSettings.Composition.Objects is {Count:>0} a?$"{a.Count} objects":"No objects");
  Props.Buttons(body,"Light",Props.Command("Point","ObjectAddPoint",()=>Add("point")),Props.Command("Spotlight","ObjectAddSpot",()=>Add("spot"),"Add a cone-shaped light in front of the camera, aimed where you look."),Props.Command("Area","ObjectAddRect",()=>Add("rect")),Props.Command("Down light","ObjectAddDownwardSpot",AddDownwardSpotlight,"Place a spotlight 3 m above the point 3 m in front of the camera, aimed straight down. Move it with the coloured axes."));
  AddActorButtons(body);AddScreenButtons(body);
  Props.Row(body,"Prop type",category);category.SelectionChanged+=(s,e)=>{if(updating)return;updating=true;try{picker.SelectedItem=null;picker.Text="";FilterProps();}finally{updating=false;}};
  picker.Name="NativePropPicker";FilterProps();picker.MinWidth=120;picker.ToolTip="Search native plants, props, weapons, abilities and map meshes. Canopy/trunk parts are labelled separately.";picker.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((s,e)=>{if(updating||picker.SelectedItem is not null)return;FilterProps();picker.IsDropDownOpen=true;}));Props.Row(body,"Prop",picker);
  Props.Buttons(body,Props.Command("Place prop","ObjectAddProp",()=>{if(picker.SelectedItem is NativePropEntry p)Add("prop",p);else Message?.Invoke("Choose a recovered mesh from the list.");}));
  outliner.SelectionChanged+=(s,e)=>{if(!updating&&outliner.SelectedItem is SceneObject o)Select(o.Id);};outliner.ItemTemplate=SceneObjectGroups.Row;outliner.GroupStyle.Add(SceneObjectGroups.Style);PaintSection();Rebuild();
 }
 void FilterProps(){var group=category.SelectedItem as string??"All";var q=picker.Text;picker.ItemsSource=catalog.Entries.Where(x=>(group=="All"||x.Group==group)&&(x.Name+" "+x.Group+" "+x.Source).Contains(q,StringComparison.OrdinalIgnoreCase)).OrderBy(x=>x.Group=="Vegetation"?0:1).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Take(250).ToArray();}
 SceneKeyRows NewRows(){var r=new SceneKeyRows(()=>RenderSettings.Composition,s=>RenderSettings.Composition=s);r.Bind(binding);r.GestureStarted+=()=>GestureStarted?.Invoke();r.GestureCancelled+=()=>GestureCancelled?.Invoke();r.Failed+=m=>Message?.Invoke(m);r.Edited+=()=>{Refresh();Changed?.Invoke();};return r;}
 internal void Add(string kind,NativePropEntry? asset=null)
 {
  var c=camera();var basis=NativeStage.CameraBasis(c);var p=new Point3D(c.X,c.Y,c.Z)+basis.Forward*300;
  var o=new SceneObject{Kind=kind,Name=asset?.Name??(kind=="rect"?"Area light":kind=="spot"?"Spotlight":"Point light"),Asset=asset?.Id,X=p.X,Y=p.Y,Z=p.Z,Yaw=CameraMath.Wrap(90-c.Yaw),Pitch=c.Pitch};
  AddObject(o);
 }
 internal static SceneObject DownwardSpotlightAt(CameraPose camera)
 {
  var target=new Point3D(camera.X,camera.Y,camera.Z)+NativeStage.CameraBasis(camera).Forward*300;
  return new SceneObject{Kind="spot",Name="Downward spotlight",X=target.X,Y=target.Y,Z=target.Z+300,Pitch=-90};
 }
 internal void AddDownwardSpotlight()=>AddObject(DownwardSpotlightAt(camera()));
 void AddObject(SceneObject o){EditList(a=>[..a,o],"Object added.");if(RenderSettings.Composition.Objects?.Any(v=>v.Id==o.Id)!=true)return;Select(o.Id);OpenEditor();}
 internal void OpenEditor(){foreach(var e in Props.Logical(this).OfType<Expander>())if(e.Name=="SceneObjectsSection")e.IsExpanded=true;BringIntoView();}
 internal void PointDown()
 {
  if(Shown is not {Kind:"spot"} o)return;
  // Convert the world direction into attachment-local axes so a head-attached light also aims down.
  var parent=o with{Hidden=false,X=0,Y=0,Z=0,Yaw=0,Pitch=0,Roll=0,ScaleX=1,ScaleY=1,ScaleZ=1};
  var transform=SceneObjects.Evaluate(parent,binding.Time,(p,t)=>p>=0&&p<match.Players.Count?match.Sample(p,t):null,match.EyeOffsetCm)?.Transform;
  if(transform is null){Message?.Invoke("The attached player is not observed at this time.");return;}
  var inverse=transform.Value;inverse.OffsetX=inverse.OffsetY=inverse.OffsetZ=0;inverse.Invert();var direction=inverse.Transform(new Vector3D(0,0,-1));direction.Normalize();
  Edit(v=>v with{Yaw=CameraMath.Wrap(Math.Atan2(direction.Y,direction.X)*180/Math.PI),Pitch=Math.Asin(Math.Clamp(direction.Z,-1,1))*180/Math.PI});
 }
 void EditList(Func<IReadOnlyList<SceneObject>,IReadOnlyList<SceneObject>> change,string text,string? removed=null,(string,string)? duplicate=null)
 {try{var b=RenderSettings.Composition;binding.Editor.EditObjects(b,b with{Objects=change(b.Objects??[])},text,removed,duplicate);Rebuild();Changed?.Invoke();}catch(Exception e){Message?.Invoke(e.Message);}}
 internal void Select(string? id){selected=id;Rebuild();SelectionChanged?.Invoke();}
 internal void Duplicate(){if(Selected is not { } o)return;var d=SceneObjects.Duplicate(o);EditList(a=>[..a,d],"Object duplicated.",null,(o.Id,d.Id));Select(d.Id);}
 internal void Delete(){if(Selected is not { } o)return;EditList(a=>a.Where(x=>x.Id!=o.Id).ToArray(),"Object deleted.",o.Id);Select(null);}
 internal void Edit(Func<SceneObject,SceneObject> edit,object? gesture=null)
 {if(selected is null)return;try{if(rows.Apply(s=>s with{Objects=s.Objects?.Select(o=>o.Id==selected?edit(o):o).ToArray()},gesture)){Refresh();Changed?.Invoke();}}catch(Exception e){Message?.Invoke(e.Message);}}
 internal bool SetTransformMode(bool rotation)
 {if(Selected is null||Selected.Kind=="paint")return false;DragCancel.CancelActive();RotationMode=rotation;OpenEditor();SelectionChanged?.Invoke();Message?.Invoke(rotation?"Rotate object: drag a coloured ring. G returns to move; Shift makes fine adjustments.":"Move object: drag a coloured axis or a position value. R switches to rotate; Shift makes fine adjustments.");return true;}
 internal void Rotate(Vector3D localAxis,double degrees,object token)
 {if(!double.IsFinite(degrees)||Math.Abs(degrees)<1e-12)return;Edit(o=>{var a=SceneObjectTransforms.RotateLocal(o.Yaw,o.Pitch,o.Roll,localAxis,degrees);return o with{Yaw=a.Yaw,Pitch=a.Pitch,Roll=a.Roll};},token);}
 internal void Move(Vector3D worldDelta,object token)
 {
  if(Selected is not { } o)return;var parent=o with{X=0,Y=0,Z=0,Yaw=0,Pitch=0,Roll=0,ScaleX=1,ScaleY=1,ScaleZ=1};var a=SceneObjects.Evaluate(parent,binding.Time,(p,t)=>p>=0&&p<match.Players.Count?match.Sample(p,t):null,match.EyeOffsetCm)?.Transform??Matrix3D.Identity;a.OffsetX=a.OffsetY=a.OffsetZ=0;a.Invert();var delta=a.Transform(worldDelta);Edit(v=>v with{X=Math.Clamp(v.X+delta.X,-1000000,1000000),Y=Math.Clamp(v.Y+delta.Y,-1000000,1000000),Z=Math.Clamp(v.Z+delta.Z,-1000000,1000000)},token);
 }
 internal void Cancel(object token){rows.CancelGesture(token);Refresh();}
 void Rebuild()
 {
  updating=true;try{outliner.ItemsSource=SceneObjectGroups.View(RenderSettings.Composition.Objects);outliner.SelectedItem=Selected;((UIElement)chosen.Parent).Visibility=Selected is null?Visibility.Collapsed:Visibility.Visible;detail.Children.Clear();refresh.Clear();fields.Clear();rows=NewRows();if(Selected is not { } o)return;
   var name=new TextBox{Name="ObjectName",Text=o.Name};Props.Row(detail,"Name",name);refresh.Add(()=>{if(!name.IsKeyboardFocusWithin&&Shown is { } shown)name.Text=shown.Name;});void Rename(){if(!updating)Edit(v=>v with{Name=name.Text.Trim()});}name.LostKeyboardFocus+=(s,e)=>Rename();name.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){Rename();if(name.IsKeyboardFocusWithin&&!outliner.Focus())Focus();e.Handled=true;}};
   Props.Buttons(detail,Props.Command("Duplicate","ObjectDuplicate",Duplicate),Props.Command("Delete","ObjectDelete",Delete));if(o.Kind!="paint")Props.Buttons(detail,Props.Command("Move (G)","ObjectMoveMode",()=>SetTransformMode(false)),Props.Command("Rotate (R)","ObjectRotateMode",()=>SetTransformMode(true)));var visible=Props.ToggleKey(detail,"Visible","ObjectVisible",b=>ObjectSwitch("visible",b),v=>{if(!updating)Edit(x=>x with{Hidden=!v});});refresh.Add(()=>visible.IsChecked=Shown?.Hidden==false);
   if(!SprayPaint.IsPaint(o))Field(detail,"opacity","Fade this object smoothly in or out (0 = invisible, 1 = fully visible). Keyable alongside Visible.");
   // Spray groups have no transform (their strokes are in map space); image sprays are placed, turned and sized but never attached.
   if(o.Kind=="paint"){PaintRows(o);return;}if(o.Kind=="actor"){ActorRows(o);return;}if(o.Kind=="decal"){foreach(var id in new[]{"x","y","z","yaw","pitch","roll","width","height"})Field(detail,id);DecalRows(o);return;}
   if(o.Kind=="spot")Props.Buttons(detail,Props.Command("Point down","ObjectSpotPointDown",PointDown,"Aim this spotlight vertically down, keeping its position and attachment."));
   // A light is about its colour and strength, so those come before where it stands; size and, for a point, direction do nothing to it.
   if(!o.IsLight)Placement();
   void Placement()
   {
   foreach(var id in o.IsLight?o.Kind=="point"?["x","y","z"]:new[]{"x","y","z","yaw","pitch","roll"}:["x","y","z","yaw","pitch","roll","sx","sy","sz"])Field(detail,id);
   var defaultPlayer=match.Players.Count>0?Math.Clamp(Math.Max(0,match.RecordingPlayer),0,match.Players.Count-1):-1;
   var attach=new ComboBox{Name="ObjectAttachment",ItemsSource=new[]{"World","Player root","Player head"},SelectedIndex=o.Attachment=="root"?1:o.Attachment=="head"?2:0};Props.Row(detail,"Attach to",attach,"Missing, dead or unobserved players hide the object. Head uses the recorded view and eye-height anchor.");attach.SelectionChanged+=(s,e)=>{if(!updating)Edit(v=>v with{Attachment=attach.SelectedIndex==1?"root":attach.SelectedIndex==2?"head":"world",Player=v.Player>=0&&v.Player<match.Players.Count?v.Player:defaultPlayer});};
   var player=new ComboBox{Name="ObjectPlayer",ItemsSource=match.Players,DisplayMemberPath="Label",SelectedIndex=o.Player>=0&&o.Player<match.Players.Count?o.Player:defaultPlayer};Props.Row(detail,"Player",player);refresh.Add(()=>{if(Shown is { } v){attach.SelectedIndex=v.Attachment=="root"?1:v.Attachment=="head"?2:0;player.SelectedIndex=v.Player>=0&&v.Player<match.Players.Count?v.Player:defaultPlayer;}});player.SelectionChanged+=(s,e)=>{if(!updating&&player.SelectedIndex>=0)Edit(v=>v with{Player=player.SelectedIndex});};
   }
   if(o.Kind=="screen")ScreenRows(o);
   if(o.IsLight)
   {
    var colour=new ColorField("ObjectColour",[("White",Colors.White),("Blue",Color.FromRgb(80,130,255)),("Warm",Color.FromRgb(255,150,70))]);Props.KeyRow(detail,"Colour",colour,rows.Add(ObjectKeyCatalog.Id(o.Id,"colour"),colour,m=>colour.KeyState=m));colour.ColorChanged+=c=>{if(!updating)Edit(v=>v with{Red=c.R/255d,Green=c.G/255d,Blue=c.B/255d,Temperature=0},colour.Gesture);};colour.DragCancelled+=Cancel;refresh.Add(()=>{if(Shown is { } v)colour.SetValue(Color.FromRgb((byte)(v.Red*255),(byte)(v.Green*255),(byte)(v.Blue*255)));});
    foreach(var id in new[]{"temperature","intensity","range","radius"})Field(detail,id);if(o.Kind=="rect")foreach(var id in new[]{"width","height"})Field(detail,id);if(o.Kind=="spot")
    {
     Field(detail,"inner","Full brightness inside this angle.");Field(detail,"outer","The light fades out to this angle. It does not draw a beam in fog.");
    }
    Placement();
   }
   var shadows=Props.ToggleKey(detail,"Shadows","ObjectShadows",b=>ObjectSwitch("shadows",b),v=>{if(!updating)Edit(x=>x with{Shadows=v});},o.Kind is "prop" or "screen"?"Casts directional sun shadows in raster; traced geometry also occludes light.":"Shadow rays in Rendered view and traced exports. Raster point, spot and area lights are unshadowed.");refresh.Add(()=>shadows.IsChecked=Shown?.Shadows==true);
  }finally{updating=false;Refresh();}
 }
 KeyToggle ObjectSwitch(string id,CheckBox field)=>rows.Add(ObjectKeyCatalog.Id(selected!,id),field,m=>field.FontWeight=m==KeyMark.OnKey?FontWeights.SemiBold:FontWeights.Normal);
 void Field(Panel p,string id,string? tip=null)
 {
  var field=ObjectKeyCatalog.Fields.First(f=>f.Id==id);var f=SceneObjectEditing.Field(id,field.Min,field.Max);fields.Add(f);Props.KeyRow(p,field.Label,f,rows.Add(ObjectKeyCatalog.Id(selected!,id),f,m=>f.KeyState=m),tip??(id=="temperature"?"0 = colour; 1000–40000 K = black-body temperature":id=="intensity"?"Direct light power at one metre":id is "x" or "y" or "z"?"Drag to move live: 1 cm per pixel, Shift for 0.1 cm. Click to type a native-space position.":""));
  f.ValueChanged+=v=>{if(!updating)Edit(o=>field.Write(o,[id=="temperature"&&v>0?Math.Max(1000,v):v]),f.DragGesture);};f.DragCancelled+=Cancel;refresh.Add(()=>{if(Shown is { } o)f.SetValue(field.Read(o)[0]);});
 }
 internal bool Commit()=>fields.All(f=>f.CommitPending());
 internal void Refresh(){if(selected is not null&&Selected is null){selected=null;Rebuild();return;}updating=true;try{foreach(var r in refresh)r();rows.Refresh();if(!ReferenceEquals(shownObjects,RenderSettings.Composition.Objects)){shownObjects=RenderSettings.Composition.Objects;outliner.ItemsSource=SceneObjectGroups.View(shownObjects);}outliner.SelectedItem=Selected;}finally{updating=false;}}
 internal void ProjectChanged(){PaintCancel();selected=null;Rebuild();SelectionChanged?.Invoke();}
}
