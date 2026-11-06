using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ValorantMvm;

// Properties > Overlays > Effects: one row per effect family, a check box and a strength field (0–200 %). Edits apply to the
// viewport and every render immediately and are saved with the project (EffectSwitches.cs).
sealed class EffectSwitchesPanel : StackPanel
{
 static readonly string[] Tips=[
  "Native ability VFX (world and first-person owner effects) and recorded ability meshes. Strength scales particle opacity and glow; ability meshes switch on or off.",
  "Muzzle flashes, third- and first-person. Strength scales opacity and glow.",
  "Bullet tracers from recorded shots. Strength scales brightness.",
  "Hit sparks at recorded damage points. Strength scales brightness.",
  "Reyna's Dismiss body, first-person state washes and reconstructed orb/eye actors. Strength scales opacity and brightness."];
 // Environment overrides per row. All = every listed variable set switches the whole row off for the session (the row's controls
 // disable); any set variable (All or Part) shows the row's "env" badge naming what is off.
 static readonly (string[] All,string[] Part)[] Overrides=[
  (["MVM_NATIVE_VFX_OFF","MVM_ABILITIES_OFF"],["MVM_ABILITY_REALM_OFF","MVM_ABILITY_ORBS_OFF","MVM_ABILITY_SHIELDS_OFF","MVM_ABILITY_COVERS_OFF"]),
  (["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_SHOT_EFFECTS_OFF"],[]),(["MVM_AGENT_STATES_OFF"],["MVM_REYNA_ACTORS_OFF"])];
 static bool Set(string name)=>Environment.GetEnvironmentVariable(name)=="1";
 internal static bool Forced(int index)=>Overrides[index].All.All(Set);
 internal static string[] ActiveOverrides(int index)=>[..Overrides[index].All.Where(Set),..Overrides[index].Part.Where(Set)];
 readonly CheckBox[] boxes=new CheckBox[EffectSwitches.Names.Length];readonly ValueField[] fields=new ValueField[EffectSwitches.Names.Length];readonly TextBlock[] badges=new TextBlock[EffectSwitches.Names.Length];bool updating;
 public event Action? Changed;
 internal event Action? GestureStarted;internal event Action<object>? GestureCancelled;
 object? lastGesture;internal object? Gesture=>fields.FirstOrDefault(f=>f?.DragGesture is not null)?.DragGesture;
 public EffectSwitchesPanel()
 {
  Name="EffectSwitchesPanel";Margin=new(0,2,0,2);
  var header=new Grid{Margin=new(0,0,0,2)};header.ColumnDefinitions.Add(new(){Width=new GridLength(Props.LabelWidth+38)});header.ColumnDefinitions.Add(new());
  var strength=Props.Label("Strength",true,10.5);strength.HorizontalAlignment=HorizontalAlignment.Center;Grid.SetColumn(strength,1);header.Children.Add(strength);Children.Add(header);
  for(var i=0;i<boxes.Length;i++)
  {
   var index=i;var row=new Grid{Margin=new(0,1,0,1),MinHeight=24};row.ColumnDefinitions.Add(new(){Width=new GridLength(Props.LabelWidth+38)});row.ColumnDefinitions.Add(new());
   var box=new CheckBox{Name="Effect"+EffectSwitches.Names[i],Content=EffectSwitches.Labels[i],Focusable=false,VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,6,0),ToolTip=Tips[i]};row.Children.Add(box);
   var badge=new TextBlock{Name="Effect"+EffectSwitches.Names[i]+"Override",Text="env",FontSize=9.5,Foreground=(Brush)Application.Current.FindResource("Accent"),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0),Visibility=Visibility.Collapsed};row.Children.Add(badge);badges[i]=badge;
   var field=new ValueField("Effect"+EffectSwitches.Names[i]+"Strength",0,EffectSwitch.MaxStrength*100,1,0,"%"){ToolTip=Tips[i]};Grid.SetColumn(field,1);row.Children.Add(field);
   System.Windows.Automation.AutomationProperties.SetName(field,EffectSwitches.Labels[i]+" strength");
   box.Checked+=(s,e)=>Edit(index,true,null);box.Unchecked+=(s,e)=>Edit(index,false,null);field.ValueChanged+=v=>Edit(index,null,v/100);
   field.DragCancelled+=token=>GestureCancelled?.Invoke(token);
   row.MouseRightButtonUp+=(s,e)=>{var menu=new ContextMenu();var reset=new MenuItem{Header="Reset to 100 %"};reset.Click+=(a,b)=>Edit(index,true,1);menu.Items.Add(reset);menu.PlacementTarget=row;menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;e.Handled=true;};
   boxes[i]=box;fields[i]=field;Children.Add(row);
  }
  var resetAll=Props.Command("Reset all","EffectsResetAll",()=>{if(EffectSwitches.Current.IsDefault)return;EffectSwitches.Current=EffectSwitches.Default;Refresh();Changed?.Invoke();},"Every effect on at 100 %");resetAll.HorizontalAlignment=HorizontalAlignment.Right;resetAll.Margin=new(0,4,0,2);Children.Add(resetAll);
  Refresh();
 }
 void Edit(int index,bool? enabled,double? strength)
 {
  if(updating)return;var current=EffectSwitches.Current[index];var next=current with{Enabled=enabled??current.Enabled,Strength=Math.Round(strength??current.Strength,4)};if(next==current)return;var gesture=Gesture;if(gesture is not null&&!Equals(gesture,lastGesture))GestureStarted?.Invoke();lastGesture=gesture;
  EffectSwitches.Current=EffectSwitches.Current.With(index,next);Refresh();Changed?.Invoke();
 }
 public void Refresh()
 {
  updating=true;
  try
  {
   for(var i=0;i<boxes.Length;i++)
   {
    var s=EffectSwitches.Current[i];var forced=Forced(i);var active=ActiveOverrides(i);var note=string.Join(", ",active.Select(n=>n+"=1"));
    boxes[i].IsChecked=s.Enabled;fields[i].SetValue(s.Strength*100);fields[i].IsEnabled=s.Enabled&&!forced;boxes[i].IsEnabled=!forced;fields[i].Opacity=s.Enabled&&!forced?1:.45;
    boxes[i].ToolTip=forced?$"Switched off for this session by {note}.":active.Length>0?Tips[i]+$" Partly off for this session: {note}.":Tips[i];
    badges[i].Visibility=active.Length>0?Visibility.Visible:Visibility.Collapsed;badges[i].ToolTip=forced?$"Off for this session: {note}":$"Partly off for this session: {note}";
   }
  }
  finally{updating=false;}
 }
 internal void SetForChecks(int index,bool enabled,double strength){EffectSwitches.Current=EffectSwitches.Current.With(index,new(enabled,strength));Refresh();Changed?.Invoke();}
 internal CheckBox Box(int index)=>boxes[index];internal ValueField Field(int index)=>fields[index];internal TextBlock Badge(int index)=>badges[index];
}
