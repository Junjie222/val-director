using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ValorantMvm;

// Properties > Overlays > Effects: one row per effect family, a check box and a strength field (0–200 %). Edits apply to the
// viewport and every render immediately and are saved with the project (EffectSwitches.cs). The flash and nearsight switch belongs to
// the Player camera page (BlindsRow) and shares this panel's values and keys.
sealed class EffectSwitchesPanel : StackPanel
{
 static readonly string[] Tips=[
  "Native ability VFX (world and first-person owner effects) and recorded ability meshes. Strength scales particle opacity and glow; ability meshes switch on or off.",
  "Muzzle flashes, third- and first-person. Strength scales opacity and glow.",
  "Bullet tracers from recorded shots. Strength scales brightness.",
  "Hit sparks at recorded damage points. Strength scales brightness.",
  "Reyna's Dismiss body, first-person state washes and reconstructed orb/eye actors. Strength scales opacity and brightness.",
  "Shows the recorded flashes and nearsight on the watched player's screen."];
 // Environment overrides per row. All = every listed variable set switches the whole row off for the session (the row's controls
 // disable); any set variable (All or Part) shows the row's "env" badge naming what is off.
 static readonly (string[] All,string[] Part)[] Overrides=[
  (["MVM_NATIVE_VFX_OFF","MVM_ABILITIES_OFF"],["MVM_ABILITY_REALM_OFF","MVM_ABILITY_ORBS_OFF","MVM_ABILITY_SHIELDS_OFF","MVM_ABILITY_COVERS_OFF"]),
  (["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_AGENT_STATES_OFF"],["MVM_REYNA_ACTORS_OFF"]),(["MVM_BLINDS_OFF"],[])];
 static bool Set(string name)=>Environment.GetEnvironmentVariable(name)=="1";
 internal static bool Forced(int index)=>Overrides[index].All.All(Set);
 internal static string[] ActiveOverrides(int index)=>[..Overrides[index].All.Where(Set),..Overrides[index].Part.Where(Set)];
 readonly CheckBox[] boxes=new CheckBox[EffectSwitches.Names.Length];readonly ValueField[] fields=new ValueField[EffectSwitches.Names.Length];readonly TextBlock[] badges=new TextBlock[EffectSwitches.Names.Length];bool updating;
 public event Action? Changed;
 internal StackPanel BlindsRow {get;}=new(){Name="BlindsRow"};
 static EffectSwitches Rows(EffectSwitches s)=>s with{Blinds=EffectSwitches.Default.Blinds};// the families this panel lists itself
 internal SceneKeyRows Keys {get;}=new(()=>new CompositionSettings{EffectKeys=EffectSwitches.Current},s=>EffectSwitches.Current=s.EffectKeys??EffectSwitches.Default);
 public EffectSwitchesPanel()
 {
  Keys.Edited+=Notify;
  Name="EffectSwitchesPanel";
  for(var i=0;i<boxes.Length;i++)
  {
   var index=i;var own=i!=EffectSwitches.BlindsIndex;
   var box=own?new CheckBox{Name="Effect"+EffectSwitches.Names[i],ToolTip=Tips[i]}:Props.ToggleKey(BlindsRow,EffectSwitches.Labels[i],"Effect"+EffectSwitches.Names[i],b=>Keys.Add(EffectKeyCatalog.Id(index,false),b,_=>{}),v=>Edit(index,v,null),Tips[i]);
   var badge=new TextBlock{Name="Effect"+EffectSwitches.Names[i]+"Override",Text="env",FontSize=9.5,Foreground=(Brush)Application.Current.FindResource("Accent"),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0),Visibility=Visibility.Collapsed};badges[i]=badge;
   var field=new ValueField("Effect"+EffectSwitches.Names[i]+"Strength",0,EffectSwitch.MaxStrength*100,1,0,"%"){ToolTip=Tips[i]};
   if(!own){boxes[i]=box;fields[i]=field;continue;}
   var onKey=Keys.Add(EffectKeyCatalog.Id(i,false),box,m=>box.FontWeight=m==KeyMark.OnKey?FontWeights.SemiBold:FontWeights.Normal);
   var strengthKey=Keys.Add(EffectKeyCatalog.Id(i,true),field,m=>field.KeyState=m);
   var row=Props.SwitchField(this,EffectSwitches.Labels[i],box,onKey,field,strengthKey,Tips[i]);row.Children.Add(badge);
   box.Checked+=(s,e)=>Edit(index,true,null);box.Unchecked+=(s,e)=>Edit(index,false,null);field.ValueChanged+=v=>Edit(index,null,v/100);
   field.DragCancelled+=token=>{Keys.CancelGesture(token);Refresh();};
   row.MouseRightButtonUp+=(s,e)=>{var menu=new ContextMenu();var reset=new MenuItem{Header="Reset to 100 %"};reset.Click+=(a,b)=>Edit(index,true,1);menu.Items.Add(reset);menu.PlacementTarget=row;menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;e.Handled=true;};
   boxes[i]=box;fields[i]=field;
  }
  Refresh();
 }
 // Every effect on at 100 %.
 internal void Reset(){if(Keys.ApplyToValues(s=>s with{EffectKeys=EffectSwitches.Default with{Blinds=(s.EffectKeys??EffectSwitches.Default).Blinds}}))Notify();}
 internal void ResetBlinds(){if(Keys.ApplyToValues(s=>s with{EffectKeys=(s.EffectKeys??EffectSwitches.Default) with{Blinds=EffectSwitches.Default.Blinds}}))Notify();}
 internal bool Modified=>!Equals(Rows(Keys.Shown().EffectKeys??EffectSwitches.Default),EffectSwitches.Default);
 internal string Summary{get{var v=Keys.Shown().EffectKeys??EffectSwitches.Default;var rows=Enumerable.Range(0,boxes.Length).Where(i=>i!=EffectSwitches.BlindsIndex).ToArray();var off=rows.Count(i=>!v[i].Enabled);return off==0?Modified?"Changed":"All on":off==rows.Length?"All off":off+" off";}}
 void Edit(int index,bool? enabled,double? strength)
 {
  if(updating)return;
  if(Keys.Apply(s=>{
   var values=s.EffectKeys??EffectSwitches.Default;var current=values[index];
   return s with{EffectKeys=values.With(index,current with{Enabled=enabled??current.Enabled,Strength=Math.Round(strength??current.Strength,4)})};
  },fields[index].DragGesture))Notify();
 }
 void Notify(){Refresh();Changed?.Invoke();}
 public void Refresh()
 {
  updating=true;var blinds=PlayerBlinds.Available&&PlayerBlinds.LoadBundled().Problem is null;
  try
  {
   var values=Keys.Shown().EffectKeys??EffectSwitches.Default;
   for(var i=0;i<boxes.Length;i++)
   {
    var s=values[i];var forced=Forced(i);var active=ActiveOverrides(i);var note=string.Join(", ",active.Select(n=>n+"=1"));
    boxes[i].IsChecked=s.Enabled;fields[i].SetValue(s.Strength*100);fields[i].IsEnabled=s.Enabled&&!forced;boxes[i].IsEnabled=!forced&&(blinds||i!=EffectSwitches.BlindsIndex);
    boxes[i].ToolTip=forced?$"Switched off for this session by {note}.":active.Length>0?Tips[i]+$" Partly off for this session: {note}.":Tips[i];
    if(i==EffectSwitches.BlindsIndex&&!blinds)boxes[i].ToolTip="The flashes of this match were not prepared.";
    badges[i].Visibility=active.Length>0?Visibility.Visible:Visibility.Collapsed;badges[i].ToolTip=forced?$"Off for this session: {note}":$"Partly off for this session: {note}";
   }
   Keys.Refresh();
  }
  finally{updating=false;}
 }
 internal void SetForChecks(int index,bool enabled,double strength)=>Edit(index,enabled,strength);
 internal CheckBox Box(int index)=>boxes[index];internal ValueField Field(int index)=>fields[index];internal TextBlock Badge(int index)=>badges[index];
}
