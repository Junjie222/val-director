using System.Text.Json.Serialization;
namespace ValorantMvm;

// Replay sound levels by family (Properties > Overlays > Sound). Weapons lead by default: a replay records every voice line, so at equal
// level voices would bury the guns. A project at these defaults stores nothing.
enum AudioFamily{Weapons,Agents,Abilities}
sealed record AudioMix
{
 public const double DefaultAgents=.5,DefaultAbilities=.7;
 public EffectSwitch Weapons {get;init;}=new();
 public EffectSwitch Agents {get;init;}=new(true,DefaultAgents);
 public EffectSwitch Abilities {get;init;}=new(true,DefaultAbilities);
 public static AudioMix Default {get;}=new();
 [JsonIgnore] public bool IsDefault=>this==Default;
 internal double Gain(AudioFamily family){var s=family switch{AudioFamily.Weapons=>Weapons,AudioFamily.Abilities=>Abilities,_=>Agents};return s.Enabled?s.Strength:0;}
 internal string Key=>FormattableString.Invariant($"{Gain(AudioFamily.Weapons):0.####}-{Gain(AudioFamily.Agents):0.####}-{Gain(AudioFamily.Abilities):0.####}");
 // Slow motion mutes the recorded weapon sounds: stretched below real time, gunfire turns into a low drone. Voices and abilities stay.
 // MVM_SLOWMO_WEAPON_SOUNDS=1 keeps them. Applies to the Studio preview and to work-area renders at a constant speed.
 internal const double SlowMotionBelow=.999;
 internal static bool MutesWeapons(double speed)=>speed<SlowMotionBelow&&Environment.GetEnvironmentVariable("MVM_SLOWMO_WEAPON_SOUNDS")!="1";
 internal AudioMix ForSpeed(double speed)=>MutesWeapons(speed)&&Weapons.Enabled?this with{Weapons=Weapons with{Enabled=false}}:this;
 // The replay's sounds under a song (CineMusic.GameVolume).
 internal AudioMix Under(double volume){if(volume==1)return this;EffectSwitch S(EffectSwitch s)=>s with{Strength=s.Strength*volume};return this with{Weapons=S(Weapons),Agents=S(Agents),Abilities=S(Abilities)};}
 public void Validate(){Weapons.Validate("Weapon sounds");Agents.Validate("Agent voices");Abilities.Validate("Ability voices");}
 // Voice lines name what they belong to: Play_VO_Deadeye_AbilityCPlace is an ability line, Play_VO_Sequoia_MatchStart an agent line.
 internal static AudioFamily Classify(string? nativePath,bool sourceComponent)
 {
  if(sourceComponent)return AudioFamily.Weapons;var name=nativePath??"";var cut=name.LastIndexOf('/');if(cut>=0)name=name[(cut+1)..];
  return name.Contains("Ability",StringComparison.OrdinalIgnoreCase)||name.Contains("_Ult",StringComparison.OrdinalIgnoreCase)?AudioFamily.Abilities:AudioFamily.Agents;
 }
}

// Sound section: a check box and a volume for each family.
sealed class AudioMixPanel : System.Windows.Controls.StackPanel
{
 static readonly string[] Labels=["Weapons","Agent voices","Ability voices"],Names_=["AudioWeapons","AudioAgents","AudioAbilities"];
 static readonly string[] Tips=["Gun fire on recorded shots.","Everything agents say that is not about an ability.","Voice lines tied to abilities and ultimates."];
 readonly System.Windows.Controls.CheckBox[] boxes=new System.Windows.Controls.CheckBox[3];readonly ValueField[] fields=new ValueField[3];bool updating;AudioMix mix=AudioMix.Default;
 public event Action<AudioMix>? Changed;
 internal event Action? GestureStarted;internal event Action<object>? GestureCancelled;
 object? lastGesture;internal object? Gesture=>fields.FirstOrDefault(f=>f?.DragGesture is not null)?.DragGesture;
 public AudioMixPanel()
 {
  Name="AudioMixPanel";Margin=new(0,2,0,2);
  for(var i=0;i<3;i++)
  {
   var index=i;var row=new System.Windows.Controls.Grid{Margin=new(0,1,0,1),MinHeight=24};row.ColumnDefinitions.Add(new(){Width=new System.Windows.GridLength(Props.LabelWidth+38)});row.ColumnDefinitions.Add(new());
   var box=new System.Windows.Controls.CheckBox{Name=Names_[i],Content=Labels[i],Focusable=false,VerticalAlignment=System.Windows.VerticalAlignment.Center,Margin=new(10,0,6,0),ToolTip=Tips[i]};row.Children.Add(box);
   var field=new ValueField(Names_[i]+"Volume",0,EffectSwitch.MaxStrength*100,1,0,"%"){ToolTip=Tips[i]};System.Windows.Controls.Grid.SetColumn(field,1);row.Children.Add(field);
   box.Checked+=(s,e)=>Edit(index,true,null);box.Unchecked+=(s,e)=>Edit(index,false,null);field.ValueChanged+=v=>Edit(index,null,v/100);boxes[i]=box;fields[i]=field;Children.Add(row);
   field.DragCancelled+=token=>GestureCancelled?.Invoke(token);
  }
  var reset=Props.Command("Reset volumes","AudioResetVolumes",()=>{if(!mix.IsDefault){Set(AudioMix.Default);Changed?.Invoke(mix);}},"Weapons 100 %, agents 50 %, abilities 70 %");reset.HorizontalAlignment=System.Windows.HorizontalAlignment.Right;reset.Margin=new(0,4,0,2);Children.Add(reset);
  Set(mix);
 }
 static EffectSwitch At(AudioMix m,int i)=>i switch{0=>m.Weapons,1=>m.Agents,_=>m.Abilities};
 void Edit(int i,bool? enabled,double? volume)
 {
  if(updating)return;var c=At(mix,i);var n=c with{Enabled=enabled??c.Enabled,Strength=Math.Round(volume??c.Strength,4)};if(n==c)return;var gesture=Gesture;if(gesture is not null&&!Equals(gesture,lastGesture))GestureStarted?.Invoke();lastGesture=gesture;
  Set(i switch{0=>mix with{Weapons=n},1=>mix with{Agents=n},_=>mix with{Abilities=n}});Changed?.Invoke(mix);
 }
 internal void Set(AudioMix value){mix=value;updating=true;try{for(var i=0;i<3;i++){var c=At(mix,i);boxes[i].IsChecked=c.Enabled;fields[i].SetValue(c.Strength*100);fields[i].IsEnabled=c.Enabled;}}finally{updating=false;}}
}
