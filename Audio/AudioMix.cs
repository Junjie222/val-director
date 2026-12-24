using System.Text.Json.Serialization;
namespace ValorantMvm;

// Replay sound levels by family (Properties > Overlays > Sound). Weapons lead by default: a replay records every voice line, so at equal
// level voices would bury the guns. A project at these defaults stores nothing.
enum AudioFamily{Weapons,Agents,Abilities,Handling,Steps,Effects,Announcer}
sealed record AudioMix
{
 public const double DefaultAgents=.5,DefaultAbilities=.7,DefaultHandling=.6,DefaultSteps=.6,DefaultEffects=.8,DefaultAnnouncer=.6;
 public EffectSwitch Weapons {get;init;}=new();
 public EffectSwitch Agents {get;init;}=new(true,DefaultAgents);
 public EffectSwitch Abilities {get;init;}=new(true,DefaultAbilities);
 // Reloads and drawn guns, footsteps, and the sounds of abilities and the spike. A project from before they existed has no value: they then follow its gun sounds, so a project
 // that was muted stays silent.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EffectSwitch? Handling {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EffectSwitch? Steps {get;init;}
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EffectSwitch? Effects {get;init;}
 // An older project's announcer follows its agent voices.
 [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public EffectSwitch? Announcer {get;init;}
 internal EffectSwitch At(AudioFamily family)=>family switch{AudioFamily.Weapons=>Weapons,AudioFamily.Agents=>Agents,AudioFamily.Abilities=>Abilities,AudioFamily.Handling=>Handling??new(Weapons.Enabled,DefaultHandling),AudioFamily.Effects=>Effects??new(Weapons.Enabled,DefaultEffects),AudioFamily.Announcer=>Announcer??new(Agents.Enabled,DefaultAnnouncer),_=>Steps??new(Weapons.Enabled,DefaultSteps)};
 // Every family with its own value, so that a change of one never moves another.
 internal AudioMix With(AudioFamily family,EffectSwitch value)
 {
  var all=this with{Handling=At(AudioFamily.Handling),Steps=At(AudioFamily.Steps),Effects=At(AudioFamily.Effects),Announcer=At(AudioFamily.Announcer)};
  return family switch{AudioFamily.Weapons=>all with{Weapons=value},AudioFamily.Agents=>all with{Agents=value},AudioFamily.Abilities=>all with{Abilities=value},AudioFamily.Handling=>all with{Handling=value},AudioFamily.Effects=>all with{Effects=value},AudioFamily.Announcer=>all with{Announcer=value},_=>all with{Steps=value}};
 }
 public static AudioMix Default {get;}=new();
 [JsonIgnore] public bool IsDefault=>Enum.GetValues<AudioFamily>().All(f=>At(f)==Default.At(f));
 internal double Gain(AudioFamily family){var s=At(family);return s.Enabled?s.Strength:0;}
 internal string Key=>string.Join("-",Enum.GetValues<AudioFamily>().Select(f=>FormattableString.Invariant($"{Gain(f):0.####}")));
 // Slow motion mutes the sounds of guns, steps and effects: stretched below real time, gunfire turns into a low drone. Voices stay.
 // MVM_SLOWMO_WEAPON_SOUNDS=1 keeps them. Applies to the Studio preview and to work-area renders at a constant speed.
 internal const double SlowMotionBelow=.999;
 internal static bool MutesWeapons(double speed)=>speed<SlowMotionBelow&&Environment.GetEnvironmentVariable("MVM_SLOWMO_WEAPON_SOUNDS")!="1";
 internal AudioMix ForSpeed(double speed)=>MutesWeapons(speed)?this with{Weapons=Weapons with{Enabled=false},Handling=At(AudioFamily.Handling) with{Enabled=false},Steps=At(AudioFamily.Steps) with{Enabled=false},Effects=At(AudioFamily.Effects) with{Enabled=false}}:this;
 public void Validate(){Weapons.Validate("Weapon sounds");Agents.Validate("Agent voices");Abilities.Validate("Ability voices");Handling?.Validate("Reloads and drawn guns");Steps?.Validate("Footsteps");Effects?.Validate("Ability and spike sounds");Announcer?.Validate("Announcer");}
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
 static readonly string[] Labels=["Weapons","Reloads","Footsteps","Abilities and spike","Agent voices","Ability voices","Announcer"],Names_=["AudioWeapons","AudioHandling","AudioSteps","AudioEffects","AudioAgents","AudioAbilities","AudioAnnouncer"];
 static readonly AudioFamily[] Families=[AudioFamily.Weapons,AudioFamily.Handling,AudioFamily.Steps,AudioFamily.Effects,AudioFamily.Agents,AudioFamily.Abilities,AudioFamily.Announcer];
 static readonly string[] Tips=["Gun fire on recorded shots, hits and kills.","Reloads and drawn guns at their recorded times.","Recorded footsteps, jumps and landings.","The sounds of recorded abilities, the spike and knives.","Everything agents say that is not about an ability.","Voice lines tied to abilities and ultimates.","The announcer of the watched player's side."];
 readonly System.Windows.Controls.CheckBox[] boxes=new System.Windows.Controls.CheckBox[7];readonly ValueField[] fields=new ValueField[7];bool updating;AudioMix mix=AudioMix.Default;
 public event Action<AudioMix>? Changed;
 internal event Action? GestureStarted;internal event Action<object>? GestureCancelled;
 object? lastGesture;internal object? Gesture=>fields.FirstOrDefault(f=>f?.DragGesture is not null)?.DragGesture;
 public AudioMixPanel()
 {
  Name="AudioMixPanel";
  for(var i=0;i<Families.Length;i++)
  {
   var index=i;var box=new System.Windows.Controls.CheckBox{Name=Names_[i],ToolTip=Tips[i]};
   var field=new ValueField(Names_[i]+"Volume",0,EffectSwitch.MaxStrength*100,1,0,"%"){ToolTip=Tips[i]};Props.SwitchField(this,Labels[i],box,null,field,null,Tips[i]);
   box.Checked+=(s,e)=>Edit(index,true,null);box.Unchecked+=(s,e)=>Edit(index,false,null);field.ValueChanged+=v=>Edit(index,null,v/100);boxes[i]=box;fields[i]=field;
   field.DragCancelled+=token=>GestureCancelled?.Invoke(token);
  }
  status.Name="SoundStatus";Status=null;Children.Add(status);Set(mix);
 }
 // Weapons 100 %, reloads and footsteps 60 %, abilities and the spike 80 %, agents 50 %, ability voices 70 %, the announcer 60 %.
 internal void Reset(){if(!mix.IsDefault){Set(AudioMix.Default);Changed?.Invoke(mix);}}
 internal bool Modified=>!mix.IsDefault;
 // One line under the levels: how many shots have a sound, or that none were prepared.
 readonly System.Windows.Controls.TextBlock status=Props.Note("");
 internal string? Status{get=>status.Text;set{status.Text=value??"";status.Visibility=string.IsNullOrEmpty(value)?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;}}
 static EffectSwitch At(AudioMix m,int i)=>m.At(Families[i]);
 void Edit(int i,bool? enabled,double? volume)
 {
  if(updating)return;var c=At(mix,i);var n=c with{Enabled=enabled??c.Enabled,Strength=Math.Round(volume??c.Strength,4)};if(n==c)return;var gesture=Gesture;if(gesture is not null&&!Equals(gesture,lastGesture))GestureStarted?.Invoke();lastGesture=gesture;
  Set(mix.With(Families[i],n));Changed?.Invoke(mix);
 }
 internal void Set(AudioMix value){mix=value;updating=true;try{for(var i=0;i<Families.Length;i++){var c=At(mix,i);boxes[i].IsChecked=c.Enabled;fields[i].SetValue(c.Strength*100);fields[i].IsEnabled=c.Enabled;}}finally{updating=false;}}
}
