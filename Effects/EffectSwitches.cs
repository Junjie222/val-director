using System.Text.Json.Serialization;
namespace ValorantMvm;

// Project effect switches (Properties > Overlays > Effects): on/off plus a strength for each recorded effect family. The renderers
// read the sampled switches at draw time; the MVM_*_OFF environment switches still force an effect off whatever the project says. Strength
// scales opacity/emission of what is drawn (it never invents an effect): native particles and native muzzle sprites scale
// continuously, the procedural muzzle/tracer/impact palettes in eighths (capped at their recorded full strength), the Dismiss body
// and first-person states scale their opacity and brightness. Recorded ability meshes (Iso orbs, shields, covers, arena) and the
// reconstructed Reyna orb/eye spheres switch on/off only. A project with every switch at its default stores nothing.
sealed record EffectSwitch(bool Enabled=true,double Strength=1)
{
 public const double MaxStrength=2;
 [JsonIgnore] public bool IsDefault=>Enabled&&Strength==1;
 [JsonIgnore] public bool Visible=>Enabled&&Strength>0;
 public void Validate(string name){if(!double.IsFinite(Strength)||Strength<0||Strength>MaxStrength)throw new InvalidDataException($"Effect strength for {name} must be 0–{MaxStrength*100:0} %.");}
}
sealed record EffectSwitches
{
 public EffectSwitch Abilities {get;init;}=new();   // native ability VFX (world + first-person owner effects) and recorded ability meshes
 public EffectSwitch Muzzle {get;init;}=new();      // muzzle flashes, third-person and first-person (native sprites when bundled)
 public EffectSwitch Tracers {get;init;}=new();
 public EffectSwitch Impacts {get;init;}=new();     // hit sparks at recorded damage points
 public EffectSwitch AgentStates {get;init;}=new(); // Reyna Dismiss body, first-person state washes, reconstructed orb/eye actors
 public EffectSwitch Blinds {get;init;}=new();      // recorded flash and nearsight in a player's own view (PlayerBlinds.cs); its row is on the Player camera page
 internal const int BlindsIndex=5;
 public static EffectSwitches Default {get;}=new();
 internal static readonly string[] Names=["Abilities","Muzzle","Tracers","Impacts","AgentStates","Blinds"];
 internal static readonly string[] Labels=["Abilities / VFX","Muzzle flash","Tracers","Impacts","Agent states","Flash and nearsight"];
 [JsonIgnore] public bool IsDefault=>Abilities.IsDefault&&Muzzle.IsDefault&&Tracers.IsDefault&&Impacts.IsDefault&&AgentStates.IsDefault&&Blinds.IsDefault;
 internal EffectSwitch this[int index]=>index switch{0=>Abilities,1=>Muzzle,2=>Tracers,3=>Impacts,4=>AgentStates,5=>Blinds,_=>throw new ArgumentOutOfRangeException(nameof(index))};
 internal EffectSwitches With(int index,EffectSwitch value)=>index switch{0=>this with{Abilities=value},1=>this with{Muzzle=value},2=>this with{Tracers=value},3=>this with{Impacts=value},4=>this with{AgentStates=value},5=>this with{Blinds=value},_=>throw new ArgumentOutOfRangeException(nameof(index))};
 public void Validate()
 {
  for(var i=0;i<Names.Length;i++){if(this[i] is null)throw new InvalidDataException("Effect switch "+Names[i]+" is missing.");this[i].Validate(Names[i]);}
 }
 static EffectSwitches current=Default;
 // Project baseline. Per-frame rendering uses a scoped value so export cannot overwrite the editor state.
 internal static EffectSwitches Current{get=>Volatile.Read(ref current);set{ArgumentNullException.ThrowIfNull(value);value.Validate();Volatile.Write(ref current,value);}}
 [ThreadStatic] static EffectSwitches? frameEffects;
 internal static EffectSwitches Drawn=>frameEffects??Current;
 internal static FrameScope ForFrame(long timeMs)=>new(RenderSettings.SceneKeys.SampleEffects(Current,timeMs));
 internal readonly struct FrameScope:IDisposable
 {
  readonly EffectSwitches? prior;
  internal FrameScope(EffectSwitches? sampled){prior=frameEffects;frameEffects=sampled;}
  public void Dispose()=>frameEffects=prior;
 }
 internal static EffectSwitches? ForProject(EffectSwitches value)=>value.IsDefault?null:value;
 static bool Env(string name)=>Environment.GetEnvironmentVariable(name)=="1";
 // Gates the renderers consult (the environment switches keep forcing an effect off).
 internal static bool AbilitiesOn=>Drawn.Abilities.Visible;
 internal static bool MuzzleOn=>Drawn.Muzzle.Visible;
 internal static bool TracersOn=>Drawn.Tracers.Visible;
 internal static bool ImpactsOn=>Drawn.Impacts.Visible;
 internal static bool AgentStatesOn=>Drawn.AgentStates.Visible&&!Env("MVM_AGENT_STATES_OFF");
 internal static bool BlindsOn=>Drawn.Blinds.Visible&&!Env("MVM_BLINDS_OFF");
 internal static string? ShotFamily(string kind)=>kind switch{"muzzle" or "muzzle-core" or "pov-muzzle" or "pov-muzzle-core"=>"Muzzle","tracer"=>"Tracers","impact" or "kill-impact"=>"Impacts",_=>null};
 internal static EffectSwitch ForShot(string kind)=>ShotFamily(kind) switch{"Muzzle"=>Drawn.Muzzle,"Tracers"=>Drawn.Tracers,"Impacts"=>Drawn.Impacts,_=>new()};
}
