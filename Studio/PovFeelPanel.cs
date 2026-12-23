using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Player camera Properties: Motion, Weapon and Viewmodel (POV feel, PovFeel.cs). The features are a handheld camera, weapon
// recoil, weapon bob / look sway and viewmodel pivot controls (PovFeel.cs maps each one); the layout is our Properties style: label
// column, drag-or-type value fields, segmented tabs, a live readout per section and a reset per group. Every edit goes through one callback
// that stores only the non-default channels in the project.
sealed class PovFeelPanel
{
 readonly Func<PovFeelSettings> get;readonly Action<Func<PovFeelSettings,PovFeelSettings>,string> edit;readonly SceneKeyRows? keys;
 readonly KeyToggle?[] pivotKeys=new KeyToggle?[3];
 readonly List<(ValueField Field,int Index,double Scale)> fields=[];readonly ValueField[] pivot=new ValueField[3];
 readonly CheckBox enabled,follows,showPivot,followHeld;readonly Segmented bobTabs=new("PovBobTabs"),hand=new("PovHand");readonly ComboBox pivotClass;
 readonly StackPanel walkPage=new(){Name="PovWalkPage"},lookPage=new(){Name="PovLookPage"};readonly TextBlock motionReadout=Readout("PovMotionReadout"),weaponReadout=Readout("PovWeaponReadout"),viewmodelReadout=Readout("PovViewmodelReadout");
 readonly List<FrameworkElement> dimmed=[];bool updating;bool followClass=true;
 readonly List<Expander> sections=[];
 internal event Action? PivotMarkerChanged;
 internal bool ShowPivot=>showPivot.IsChecked==true;internal WeaponClass SelectedClass=>(WeaponClass)Math.Max(0,pivotClass.SelectedIndex);internal int BobTab=>bobTabs.Selected;
 internal string MotionReadoutText=>motionReadout.Text;internal string WeaponReadoutText=>weaponReadout.Text;internal string ViewmodelReadoutText=>viewmodelReadout.Text;
 static TextBlock Readout(string name){var t=Props.Label("",true,10.5);t.Name=name;t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.Margin=new(Props.LabelWidth,0,4,4);return t;}
 static TextBlock Group(string text)=>new(){Text=text.ToUpperInvariant(),FontSize=10,FontWeight=FontWeights.SemiBold,Foreground=Props.Muted,Margin=new(10,8,0,2)};
 internal PovFeelPanel(Panel page,Func<PovFeelSettings> get,Action<Func<PovFeelSettings,PovFeelSettings>,string> edit,string toggleKey):this(page,get,edit,toggleKey,null,null){}
 internal PovFeelPanel(Panel page,Func<PovFeelSettings> get,Action<Func<PovFeelSettings,PovFeelSettings>,string> edit,string toggleKey,SceneKeyRows? keys,Action<Func<PovFeelSettings,PovFeelSettings>,string,object?>? keyedEdit)
 {
  this.get=get;this.edit=edit;this.keys=keys;
  void Toggle(int index,bool value,string message)
  {
   if(updating)return;
   PovFeelSettings Apply(PovFeelSettings s)=>s.With(index,value?1:0);
   if(keyedEdit is null)edit(Apply,message);else keyedEdit(Apply,message,null);
  }
  ValueField Field(Panel body,string label,string name,int index,double scale,int decimals,string unit,string tip)
  {
   var p=PovFeelSettings.Parameters[index];var step=p.Stepped?1:scale>=100?1:Math.Pow(10,-decimals);var f=new ValueField(name,p.Min*scale,p.Max*scale,step,decimals,unit);var key=MovementKeyCatalog.Keyable(index)?keys?.Add(MovementKeyCatalog.PovId(index),f,m=>f.KeyState=m):null;var phase=MovementKeyCatalog.PhaseNote(index);Props.KeyRow(body,label,f,key,tip+(phase is null?"":"\n"+phase));fields.Add((f,index,scale));dimmed.Add(f);
   f.ValueChanged+=v=>{if(!updating){PovFeelSettings Change(PovFeelSettings s)=>s.With(index,p.Stepped?Math.Round(v/scale):Math.Round(v/scale,6));if(keyedEdit is null)edit(Change,$"{label}: {f.Display}");else keyedEdit(Change,$"{label}: {f.Display}",f.DragGesture);}};
   if(keys is not null)f.DragCancelled+=token=>{keys.CancelGesture(token);Sync();};return f;
  }
  Button Reset(string label,string name,int first,int last)=>Props.Command(label,name,()=>edit(s=>s.ResetRange(first,last),label+": native defaults"),"Back to the native defaults for this group");
  // ---- Motion: handheld camera (drift layer)
  var motion=Props.Section(page,"Motion",false,"PovMotionSection",()=>string.IsNullOrWhiteSpace(motionReadout.Text)?"Native":motionReadout.Text);
  sections.Add((Expander)page.Children[^1]);
  enabled=Props.ToggleKey(motion,"POV feel on","PovFeelEnabled",b=>keys?.Add(MovementKeyCatalog.PovId(PovFeelSettings.Enable),b,_=>{}),v=>Toggle(PovFeelSettings.Enable,v,v?"POV feel on":"POV feel bypassed: the Player camera shows the native look"),"Bypass every Motion, Weapon and Viewmodel setting at once without losing them ("+toggleKey+")");
  motion.Children.Add(Group("Handheld camera"));
  Field(motion,"Amount","PovHandheldAmount",PovFeelSettings.HAmount,100,0,"%","How strongly the Player camera moves like a hand-held camera (0 = off)");
  Field(motion,"Frequency","PovHandheldFrequency",PovFeelSettings.HFrequency,1,2,"Hz","Main drift rate; the sway and tremble layers run at 2.2x and 4.7x");
  Field(motion,"Rotation mix","PovHandheldRotation",PovFeelSettings.HRotation,100,0,"%","Share of the motion that rotates the camera; the rest moves it (position)");
  Field(motion,"Seed","PovHandheldSeed",PovFeelSettings.HSeed,1,0,"","Picks another, equally deterministic, hand-held take");
  follows=Props.ToggleKey(motion,"Weapon follows camera","PovWeaponFollows",b=>keys?.Add(MovementKeyCatalog.PovId(PovFeelSettings.HWeaponFollows),b,_=>{}),v=>Toggle(PovFeelSettings.HWeaponFollows,v,v?"The weapon follows the hand-held camera":"The weapon stays on the steady view and moves with the world"),"On: the weapon stays fixed on screen like in game. Off: it stays on the steady view, so the hand-held motion moves it with the world");dimmed.Add(follows);
  Props.Buttons(motion,Reset("Reset handheld","PovResetHandheld",PovFeelSettings.HAmount,PovFeelSettings.HWeaponFollows));motion.Children.Add(motionReadout);
  // ---- Weapon: recoil (scaled reconstructed kick + authored kick) and bob (walk | look)
  var weapon=Props.Section(page,"Weapon",false,"PovWeaponSection",()=>string.IsNullOrWhiteSpace(weaponReadout.Text)?"Native":weaponReadout.Text);
  sections.Add((Expander)page.Children[^1]);
  weapon.Children.Add(Group("Recoil"));
  Field(weapon,"View kick","PovViewKick",PovFeelSettings.RView,100,0,"%","Scales the camera kick reconstructed from the recorded shots and the weapon's native pop values (100% = native)");
  Field(weapon,"Viewmodel kick","PovViewmodelKick",PovFeelSettings.RViewmodel,100,0,"%","Scales the weapon punch reconstructed from the recorded shots and the weapon's native punch values (100% = native)");
  Field(weapon,"Extra kick","PovExtraKick",PovFeelSettings.RExtra,100,0,"%","Authored: an added spring kick on every recorded shot (0 = off)");
  Field(weapon,"Camera share","PovCameraShare",PovFeelSettings.RShare,100,0,"%","How much of the extra kick the camera also receives");
  Field(weapon,"Recovery","PovKickRecovery",PovFeelSettings.RRecovery,100,0,"%","Speed of the extra kick's spring return (higher = snappier)");
  Props.Buttons(weapon,Reset("Reset recoil","PovResetRecoil",PovFeelSettings.RView,PovFeelSettings.RRecovery));
  weapon.Children.Add(Group("Weapon bob"));
  bobTabs.Add("Walk","Walk bob: from the recorded movement speed on the reconstructed (inferred) stride","PovBobWalkTab");bobTabs.Add("Look","Look sway: the weapon lags the recorded aim through a spring","PovBobLookTab");bobTabs.Selected=0;bobTabs.Margin=new(Props.LabelWidth,2,0,4);bobTabs.HorizontalAlignment=HorizontalAlignment.Left;weapon.Children.Add(bobTabs);
  bobTabs.SelectionChanged+=i=>{walkPage.Visibility=i==0?Visibility.Visible:Visibility.Collapsed;lookPage.Visibility=i==1?Visibility.Visible:Visibility.Collapsed;};
  Field(walkPage,"Amount","PovWalkAmount",PovFeelSettings.WAmount,100,0,"%","Walk bob strength (0 = off); it scales with the recorded speed and stops when the player stands still");
  Field(walkPage,"Sway","PovWalkSway",PovFeelSettings.WSway,100,0,"%","Position part of the bob (side to side, step dip)");
  Field(walkPage,"Tilt","PovWalkTilt",PovFeelSettings.WTilt,100,0,"%","Rotation part of the bob (roll, nod, yaw)");
  Field(walkPage,"Cadence","PovWalkCadence",PovFeelSettings.WCadence,100,0,"%","Bob cycles per stride of the reconstructed gait: 100% = one per stride");
  Field(walkPage,"Step sync","PovWalkStepSync",PovFeelSettings.WSync,100,0,"%","100%: the bob follows the reconstructed (inferred) stride phase, the clock the studio plays the native run clip on. 0%: a steady 1.8 Hz walk clock");
  Field(lookPage,"Amount","PovLookAmount",PovFeelSettings.LAmount,100,0,"%","Look sway strength (0 = off): the weapon trails the recorded view-angle motion");
  Field(lookPage,"Sway","PovLookSway",PovFeelSettings.LSway,100,0,"%","Position part of the sway (the weapon shifts against the turn)");
  Field(lookPage,"Tilt","PovLookTilt",PovFeelSettings.LTilt,100,0,"%","Rotation part of the sway (the muzzle lags and rolls into the turn)");
  Field(lookPage,"Response","PovLookResponse",PovFeelSettings.LResponse,1,1,"Hz","Spring frequency: higher catches up with the aim sooner");
  Field(lookPage,"Inertia","PovLookInertia",PovFeelSettings.LInertia,100,0,"%","Overshoot: higher swings past the aim and settles (lower damping)");
  lookPage.Visibility=Visibility.Collapsed;weapon.Children.Add(walkPage);weapon.Children.Add(lookPage);
  Props.Buttons(weapon,Reset("Reset bob","PovResetBob",PovFeelSettings.WAmount,PovFeelSettings.LInertia));weapon.Children.Add(weaponReadout);
  // ---- Viewmodel: weapon FOV, handedness, per-class pivot
  var view=Props.Section(page,"Viewmodel",false,"PovViewmodelSection",()=>string.IsNullOrWhiteSpace(viewmodelReadout.Text)?"Native":viewmodelReadout.Text);
  sections.Add((Expander)page.Children[^1]);
  Field(view,"Weapon FOV","PovWeaponFov",PovFeelSettings.VFov,1,1,"°","Adjusts the weapon and hands on top of camera FOV (70° = native at camera 103°; scope zoom keeps its recorded ratio)");
  hand.Add("Right","Right-handed (native)","PovHandRight");hand.Add("Left","Left-handed: the weapon and hands are mirrored","PovHandLeft");hand.HorizontalAlignment=HorizontalAlignment.Left;Props.KeyRow(view,"Hand",hand,keys?.Add(MovementKeyCatalog.PovId(PovFeelSettings.VHand),hand,_=>{}),"Which hand holds the weapon");dimmed.Add(hand);
  hand.SelectionChanged+=i=>{if(updating)return;var message=i==1?"Left-handed viewmodel (mirrored)":"Right-handed viewmodel (native)";if(keyedEdit is null)edit(s=>s.With(PovFeelSettings.VHand,i),message);else keyedEdit(s=>s.With(PovFeelSettings.VHand,i),message,null);};
  view.Children.Add(Group("Pivot offset"));
  pivotClass=Props.Choice("PovPivotClass",PovFeelSettings.Classes.Select(PovFeel.Label).ToArray(),i=>{if(updating)return;SetFollow(false);SyncPivot();PivotMarkerChanged?.Invoke();});Props.Row(view,"Weapon class",pivotClass,"Each VALORANT weapon class keeps its own pivot offset");
  followHeld=Props.Toggle(view,"Follow held weapon","PovFollowHeld",v=>{if(updating)return;followClass=v;PivotMarkerChanged?.Invoke();},"The class list follows the weapon the player holds; picking a class turns this off");
  string[] axes=["Forward","Right","Up"];
  for(var a=0;a<3;a++){var axis=a;var f=new ValueField("PovPivot"+axes[a],-30,30,.1,1,"cm");pivotKeys[a]=keys?.Add(MovementKeyCatalog.PovId(PovFeelSettings.OffsetIndex(WeaponClass.Rifle,a)),f,m=>f.KeyState=m);Props.KeyRow(view,axes[a],f,pivotKeys[a],$"Moves the {axes[a].ToLowerInvariant()} position of the selected class's weapon pivot (0 = native)");dimmed.Add(f);pivot[a]=f;
   f.ValueChanged+=v=>{if(!updating){var c=SelectedClass;PovFeelSettings Change(PovFeelSettings s)=>s.With(PovFeelSettings.OffsetIndex(c,axis),Math.Round(v,3));var message=$"{PovFeel.Label(c)} pivot {axes[axis].ToLowerInvariant()}: {f.Display}";if(keyedEdit is null)edit(Change,message);else keyedEdit(Change,message,f.DragGesture);}};
   if(keys is not null)f.DragCancelled+=token=>{keys.CancelGesture(token);Sync();};}
  Props.Buttons(view,Props.Command("Reset class","PovResetClass",()=>{var c=SelectedClass;edit(s=>s.ResetClass(c),PovFeel.Label(c)+" pivot: native");},"The selected class's pivot back to native (0)"),
   Props.Command("Reset all","PovResetAllClasses",()=>edit(s=>s.ResetRange(PovFeelSettings.VOffsets,PovFeelSettings.Enable-1),"Every class pivot: native"),"Every class's pivot back to native"));
  showPivot=Props.Toggle(view,"Show pivot marker","PovShowPivot",v=>PivotMarkerChanged?.Invoke(),"Viewport only: marks the pivot the bob, sway and kick rotate about (never rendered)");
  Props.Buttons(view,Reset("Reset viewmodel","PovResetViewmodel",PovFeelSettings.VFov,PovFeelSettings.Enable-1));view.Children.Add(viewmodelReadout);
  pivotClass.SelectedIndex=(int)WeaponClass.Rifle;SetFollow(true);Sync();
 }
 void SetFollow(bool on){followClass=on;var was=updating;updating=true;try{followHeld.IsChecked=on;}finally{updating=was;}}
 internal bool FollowsHeldWeapon=>followClass;
 // Model -> controls without raising edits.
 internal void Sync()
 {
  var s=get();var was=updating;updating=true;
  try
  {
   foreach(var (f,i,scale) in fields)f.SetValue(s[i]*scale);enabled.IsChecked=s.Enabled;follows.IsChecked=s.WeaponFollows;hand.Selected=s.LeftHanded?1:0;SyncPivot();
   foreach(var c in dimmed){c.IsEnabled=s.Enabled;c.Opacity=s.Enabled?1:.45;}
  }
  finally{updating=was;}keys?.Refresh();
 }
 void SyncPivot(){var s=get();var o=s.Offset(SelectedClass);var was=updating;updating=true;try{pivot[0].SetValue(o.X);pivot[1].SetValue(o.Y);pivot[2].SetValue(o.Z);for(var a=0;a<3;a++)if(pivotKeys[a] is { } key)keys!.Rebind(key,MovementKeyCatalog.PovId(PovFeelSettings.OffsetIndex(SelectedClass,a)));}finally{updating=was;}}
 internal FrameworkElement? RevealKey(string id)
 {
  if(MovementKeyCatalog.PovIndex(id) is not { } index)return null;
  if(index==PovFeelSettings.VHand)return hand;
  if(index==PovFeelSettings.Enable)return enabled;
  if(index==PovFeelSettings.HWeaponFollows)return follows;
  if(index>=PovFeelSettings.VOffsets){SetFollow(false);pivotClass.SelectedIndex=(index-PovFeelSettings.VOffsets)/3;SyncPivot();}
  if(index>=PovFeelSettings.WAmount&&index<=PovFeelSettings.LInertia){var look=index>=PovFeelSettings.LAmount;bobTabs.Selected=look?1:0;walkPage.Visibility=look?Visibility.Collapsed:Visibility.Visible;lookPage.Visibility=look?Visibility.Visible:Visibility.Collapsed;}
  var section=index<PovFeelSettings.RView?0:index<PovFeelSettings.VFov?1:2;sections[section].IsExpanded=true;return keys?.ToggleForChecks(id);
 }
 internal void SelectClassForChecks(WeaponClass c){pivotClass.SelectedIndex=(int)c;}
 internal void SelectBobTabForChecks(int i)=>bobTabs.ClickForChecks(i);
 internal void SetHandForChecks(int i)=>hand.ClickForChecks(i);
 internal ValueField FieldForChecks(string name)=>fields.Select(x=>x.Field).Concat(pivot).Single(f=>f.Name==name);
 // Live readouts for the shown frame (e = its evaluated components; null without POV feel or outside the Player camera).
 internal void ShowLive(ReplayFrame? f,PovFeel.Components? e,bool playerCamera)
 {
  foreach(var section in sections)section.Visibility=playerCamera?Visibility.Visible:Visibility.Collapsed;
  var s=get();var held=f is not null&&f.Pov!=PovKind.None?PovFeel.ClassOf(f):(WeaponClass?)null;
  if(followClass&&held is { } h&&SelectedClass!=h&&!pivot.Any(p=>p.IsEditing||p.DragGesture is not null)){var was=updating;updating=true;try{pivotClass.SelectedIndex=(int)h;}finally{updating=was;}SyncPivot();}
  string Set(TextBlock t,string text){if(t.Text!=text)t.Text=text;return text;}
  if(!playerCamera||f is null||f.Pov==PovKind.None){var why=!playerCamera?"Player camera only":"No recorded POV here";Set(motionReadout,why);Set(weaponReadout,why);Set(viewmodelReadout,why);return;}
  if(!s.Enabled){var off="Bypassed · native look";Set(motionReadout,off);Set(weaponReadout,off);Set(viewmodelReadout,off+$" · holding {PovFeel.Label(held!.Value)}");return;}
  var c=e??default;var inv=CultureInfo.InvariantCulture;
  Set(motionReadout,s.HandheldAmount>0?string.Create(inv,$"Handheld {c.HhYaw:+0.00;-0.00}° yaw · {c.HhPitch:+0.00;-0.00}° pitch · {c.HhRoll:+0.00;-0.00}° roll"):"Handheld off");
  var parts=new List<string>();
  if(s.ViewKick!=1||s.ViewmodelKick!=1)parts.Add(string.Create(inv,$"reconstructed kick {s.ViewKick*100:0}% view / {s.ViewmodelKick*100:0}% weapon"));
  if(s.ExtraKick>0)parts.Add(c.KickShots>0?$"extra kick on {c.KickShots} shot{(c.KickShots==1?"":"s")}":"extra kick idle");
  if(s.WalkAmount>0)parts.Add(f.FirstPersonWeapon?string.Create(inv,$"walk {c.SpeedCmS:0} cm/s, bob {c.BobEnvelope/s.WalkAmount*100:0}% of full"):"walk: no weapon drawn");
  if(s.LookAmount>0)parts.Add(f.FirstPersonWeapon?string.Create(inv,$"look lag {c.LagYaw:+0.0;-0.0}° / {c.LagPitch:+0.0;-0.0}°"):"look: no weapon drawn");
  Set(weaponReadout,parts.Count==0?"Reconstructed kick 100% · bob off":char.ToUpperInvariant(parts[0][0])+string.Join(" · ",parts)[1..]);
  var fov=GeneralPovWeapon.ViewmodelFov(f);var native=GeneralPovWeapon.NativeViewmodelFov(f);
  Set(viewmodelReadout,string.Create(inv,$"Holding {PovFeel.Label(held!.Value)} · weapon FOV {fov:0.#}°{(Math.Abs(fov-native)>.05?$" (native {native:0.#}°)":" (native)")}{(s.LeftHanded?" · left-handed":"")}{(s.HasOffset(held.Value)?" · pivot offset":"")}"));
 }
}

// Viewport-only marker of the POV feel pivot (the hinge the authored bob, sway and kick rotate about), projected with the viewmodel lens like
// the weapon itself. It is an editing aid that never reaches a render; a pivot at or behind the eye has no screen position.
// A pivot outside the frame (a grip below the screen edge is common) is pinned to the edge with an arrow pointing toward it.
sealed class PivotMarker:FrameworkElement
{
 Point? at;Vector? off;internal Point? Position=>at;internal bool OffFrame=>off is not null;
 static readonly Brush Amber=Freeze(new SolidColorBrush(Color.FromRgb(240,163,48)));static readonly Pen Ring=FreezePen(new Pen(Amber,1.6)),Shadow=FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(150,0,0,0)),3.2));
 static Brush Freeze(Brush b){b.Freeze();return b;}static Pen FreezePen(Pen p){p.Freeze();return p;}
 public PivotMarker(){IsHitTestVisible=false;}
 // Viewmodel space (cm, x forward, y left, z up) to element pixels with GpuWorldRenderer's viewmodel projection.
 internal static Point? Project(Point3D p,double fov,double width,double height)=>Place(p,fov,width,height)?.At;
 // Element pixels and, when the pivot is outside the frame, the outward screen direction (the marker is then pinned 16 px inside the edge).
 internal static (Point At,Vector? Off)? Place(Point3D p,double fov,double width,double height)
 {
  if(p.X<=.5||width<32||height<32)return null;var tanH=Math.Tan(Math.Clamp(fov,1,175)*Math.PI/360);var tanV=tanH*height/width;var x=-p.Y/(p.X*tanH);var y=p.Z/(p.X*tanV);
  var px=new Point((x+1)/2*width,(1-y)/2*height);if(Math.Abs(x)<=1&&Math.Abs(y)<=1)return(px,null);
  var c=new Point(width/2,height/2);var d=px-c;var s=Math.Min((width/2-16)/Math.Max(1e-9,Math.Abs(d.X)),(height/2-16)/Math.Max(1e-9,Math.Abs(d.Y)));d.Normalize();return(c+(px-c)*s,d);
 }
 internal void Show(Point3D pivot,double fov){var next=Place(pivot,fov,ActualWidth,ActualHeight);if(next?.At==at&&next?.Off==off)return;at=next?.At;off=next?.Off;InvalidateVisual();}
 internal void Clear(){if(at is null)return;at=null;off=null;InvalidateVisual();}
 protected override void OnRender(DrawingContext dc)
 {
  if(at is not { } p)return;
  if(off is { } d)
  {
   var n=new Vector(-d.Y,d.X);var tip=p+d*14;var g=new StreamGeometry();using(var c=g.Open()){c.BeginFigure(tip,true,true);c.LineTo(p+d*5+n*6,true,false);c.LineTo(p+d*5-n*6,true,false);}g.Freeze();
   dc.DrawGeometry(Amber,Shadow,g);dc.DrawGeometry(Amber,null,g);dc.DrawEllipse(null,Shadow,p,5,5);dc.DrawEllipse(null,Ring,p,5,5);return;
  }
  foreach(var pen in new[]{Shadow,Ring}){dc.DrawEllipse(null,pen,p,7,7);dc.DrawLine(pen,new(p.X-12,p.Y),new(p.X-8,p.Y));dc.DrawLine(pen,new(p.X+8,p.Y),new(p.X+12,p.Y));dc.DrawLine(pen,new(p.X,p.Y-12),new(p.X,p.Y-8));dc.DrawLine(pen,new(p.X,p.Y+8),new(p.X,p.Y+12));}
  dc.DrawEllipse(Amber,null,p,2,2);
 }
}
