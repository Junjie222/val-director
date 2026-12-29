using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using static ValorantMvm.KeyAction;

namespace ValorantMvm;

enum KeyAction{AddKey,DeleteKey,PreviousKey,NextKey,SeekBack,SeekForward,PlayPause,PlayPath,ResetToPath,MoveForward,MoveBack,MoveLeft,
 MoveRight,MoveUp,MoveDown,MoveFast,MoveSlow,RollLeft,RollRight,LookLeft,LookRight,LookUp,LookDown,SpeedUp,SpeedDown,ToggleUi,Info,
 Controls,Render,RenderStill,Save,FitTimeline,Undo,Redo,Stop,SetWorkAreaStart,SetWorkAreaEnd,ResetWorkArea,ToggleSmoothView,TogglePovFeel,ToggleLoop,SetLoopIn,SetLoopOut,PreviousKill,NextKill,
 PreviousEvent,NextEvent,SearchProperties,KeyScene,PreviousFrame,NextFrame,PreviousSample,NextSample,ReplaceKey,ApplyKeyView,LevelView,PaintTool,ToggleGraph,FindCommand}

// Input: a canonical WPF Key name (PageUp, OemComma, D1, F12 ...), MiddleMouse / XButton1 / XButton2, or Ctrl / Alt / Shift on its own
// (either side). Left and right click are never bindable: they belong to the viewport (select / fly-look). "Ctrl" / "Alt" / "Shift" are not
// Key names, so never Enum.Parse<Key>(Input): use KeyInput / MouseInput (null for the other kinds), IsModifierOnly or Keybinds.DescribeBinding.
sealed record InputBinding(string Input,bool Ctrl,bool Alt,bool Shift)
{
 public bool IsMouse=>Input is "MiddleMouse" or "XButton1" or "XButton2";
 public bool IsModifierOnly=>Input is "Ctrl" or "Alt" or "Shift";
 public Key? KeyInput=>!IsMouse&&!IsModifierOnly&&Enum.TryParse<Key>(Input,out var k)?k:null;
 public MouseButton? MouseInput=>Input switch{"MiddleMouse"=>MouseButton.Middle,"XButton1"=>MouseButton.XButton1,"XButton2"=>MouseButton.XButton2,_=>null};
 public bool HasModifiers=>Ctrl||Alt||Shift;
 public ModifierKeys Modifiers=>(Ctrl?ModifierKeys.Control:ModifierKeys.None)|(Alt?ModifierKeys.Alt:ModifierKeys.None)|(Shift?ModifierKeys.Shift:ModifierKeys.None);
 public override string ToString()=>Keybinds.DescribeBinding(this);
}

// Rebindable controls: up to two bindings per action, stored in %LOCALAPPDATA%\VALORANT Movie Maker\keybinds.json
// (schema-versioned, atomic temp + move, an unusable file is kept as keybinds.json.<id>.invalid and the defaults are used).
// Commands need their exact modifiers. Hold actions (move/roll/look/fast/slow) keep working while other modifiers are held, but the most
// specific binding on an input wins: Ctrl+S saves and does not move back; with MoveBack=Shift+W, Shift+W moves back, not forward. Outside
// fly-look a Ctrl or Alt the hold binding doesn't use stops it (the old CanFly rule): Ctrl+W, Alt+S or Ctrl+Shift+S never nudge the camera.
// Ctrl/Alt/Shift bound on their own only count while the right-mouse fly-look is held. While it is held they steer the camera and are not
// part of shortcuts, and a shortcut that uses them is suppressed rather than falling back to a shorter one (Ctrl+F12 mid-flight is
// neither Render still nor Render; Shift+Mouse 3 mid-flight still adds a key because no shortcut uses Shift+Mouse 3).
static class Keybinds
{
 public const string Format="mvm-keybinds";public const int Version=1;public const int MaxBytes=64*1024;
 public const double DefaultFlySpeedCmS=600,MinFlySpeedCmS=10,MaxFlySpeedCmS=20000,FlySpeedStep=1.25,DefaultLookSensitivity=.6,MinLookSensitivity=.1,MaxLookSensitivity=4;
 public static event Action? Changed;
 // Why keybinds.json was set aside (or could not be read), or which defaults of actions the file doesn't list were left off because the
 // file already uses them. Reading it loads the file first, so a startup check sees it. Null when the file was used as it is.
 public static string? LoadWarning{get{Ensure();return loadWarning;}}
 static string? loadWarning;
 public static bool IsHoldAction(KeyAction a)=>a is >=MoveForward and <=LookDown;
 // Playback shortcuts keep working when focus remains on a player chip, tab or button. Text entry still belongs to the editor field.
 public static bool IsGlobalCommand(KeyAction a)=>a is PlayPause or Undo or Redo;
 public static readonly (string Name,KeyAction[] Actions)[] Groups=[
  ("Camera",[MoveForward,MoveBack,MoveLeft,MoveRight,MoveUp,MoveDown,MoveFast,MoveSlow,RollLeft,RollRight,LookLeft,LookRight,LookUp,LookDown,SpeedUp,SpeedDown,LevelView]),
  ("Playback",[PlayPause,SeekBack,SeekForward,PreviousFrame,NextFrame,PreviousSample,NextSample,ToggleLoop,SetLoopIn,SetLoopOut,PreviousKill,NextKill,PreviousEvent,NextEvent]),
  ("Work area",[SetWorkAreaStart,SetWorkAreaEnd,ResetWorkArea]),
  ("Camera keys",[AddKey,ReplaceKey,ApplyKeyView,DeleteKey,PreviousKey,NextKey,PlayPath,Stop,ResetToPath,Undo,Redo,KeyScene]),
  ("View",[ToggleUi,Info,Controls,FitTimeline,ToggleSmoothView,TogglePovFeel,SearchProperties,FindCommand,PaintTool,ToggleGraph]),
  ("File",[KeyAction.Save,Render,RenderStill])];
 static readonly Dictionary<KeyAction,string> labels=new(){
  [AddKey]="Add / replace key",[DeleteKey]="Delete key",[PreviousKey]="Previous key",[NextKey]="Next key",[SeekBack]="Seek back 1 s",[SeekForward]="Seek forward 1 s",
  [PlayPause]="Play / pause replay",[PlayPath]="Play cinematic",[ResetToPath]="Return camera to path",[Stop]="Stop / give the free camera back",[MoveForward]="Move forward",[MoveBack]="Move back",
  [MoveLeft]="Move left",[MoveRight]="Move right",[MoveUp]="Move up",[MoveDown]="Move down",[MoveFast]="Move faster (×4)",[MoveSlow]="Move slower (×0.2)",
  [RollLeft]="Tilt left (roll)",[RollRight]="Tilt right (roll)",[LookLeft]="Look left",[LookRight]="Look right",[LookUp]="Look up",[LookDown]="Look down",
  [SpeedUp]="Fly speed up (×1.25)",[SpeedDown]="Fly speed down (÷1.25)",[ToggleUi]="Hide / show UI",[Info]="Info panel",[Controls]="Controls & keybinds",
  [Render]="Render…",[RenderStill]="Render still",[KeyAction.Save]="Save project",[FitTimeline]="Fit timeline",[Undo]="Undo",[Redo]="Redo",
  [SetWorkAreaStart]="Work area start at playhead",[SetWorkAreaEnd]="Work area end at playhead",[ResetWorkArea]="Work area: whole replay",[ToggleSmoothView]="Smooth View on / off (Player camera)",[TogglePovFeel]="POV feel on / bypass (Player camera)",
  [ToggleLoop]="Loop playback on / off",[SetLoopIn]="Loop in at playhead",[SetLoopOut]="Loop out at playhead",[PreviousKill]="Previous kill (selected player)",[NextKill]="Next kill (selected player)",
  [PreviousEvent]="Previous match event",[NextEvent]="Next match event",[SearchProperties]="Search properties",[FindCommand]="Find a command",[KeyScene]="Key animated scene properties",
  [PreviousFrame]="Previous frame (render rate)",[NextFrame]="Next frame (render rate)",[PreviousSample]="Previous recorded sample",[NextSample]="Next recorded sample",
  [ReplaceKey]="Replace selected key with current view",[ApplyKeyView]="Apply selected key's view here",[LevelView]="Level view (roll 0, default lens)",[PaintTool]="Paint tool on / off",[ToggleGraph]="Camera graph on / off"};
 static readonly Dictionary<KeyAction,string> details=new(){
  [AddKey]="Adds a key at the current replay time with the current view, or replaces the key there. Playback keeps running.",
  [PlayPause]="Plays or pauses the timeline in either camera, including when a player chip, tab or button has focus. Text entry keeps its normal typing. In the Player camera tab Space also plays / pauses; in the Shot camera Space keeps its binding.",
  [SetWorkAreaStart]="Places the render work area's start marker at the playhead. Drag either handle in the Work area lane to adjust it.",
  [SetWorkAreaEnd]="Places the render work area's end marker at the playhead. The end marker is exclusive; rendering stops just before it.",
  [ResetWorkArea]="Resets the render work area to the whole replay.",
  [ToggleLoop]="While playing, reaching the loop's out point goes back to its in point; a paused playhead is left alone. Switching on with no loop uses the active camera's keys, else 6 s from the playhead, and brings the playhead into the loop. Renders always use the work area.",
  [SetLoopIn]="Sets the playback loop's in point at the playhead (separate from the render work area). An out point at or before it is dropped; the loop waits for a new one.",
  [SetLoopOut]="Sets the playback loop's out point at the playhead; the out point is exclusive. An in point at or after it is dropped; the loop waits for a new one.",
  [PreviousKill]="Jumps to 2 s before the selected player's previous kill.",[NextKill]="Jumps to 2 s before the selected player's next kill.",
  [PreviousEvent]="Jumps to 2 s before the previous kill, spike plant / defuse or ultimate by anyone.",[NextEvent]="Jumps to 2 s before the next kill, spike plant / defuse or ultimate by anyone.",
  [PreviousFrame]="Steps the playhead back one frame at the render frame rate and speed, on the frames a work-area render samples. The camera stays where it is (a camera that follows its keys is held at its current view). Pauses playback first.",
  [NextFrame]="Steps the playhead forward one frame at the render frame rate and speed, on the frames a work-area render samples. The camera stays where it is (a camera that follows its keys is held at its current view). Pauses playback first.",
  [PreviousSample]="Steps the playhead back to the selected player's previous recorded movement sample. The camera stays where it is. Pauses playback first.",
  [NextSample]="Steps the playhead forward to the selected player's next recorded movement sample. The camera stays where it is. Pauses playback first.",
  [ReplaceKey]="Writes the current view into the selected key at that key's own time; the playhead and the key's time stay. One undo step. A click on a key in the Keys list or on the timeline selects it without seeking.",
  [LevelView]="Sets the live Shot camera's roll to 0 and its lens to the project default (103°); position and aim stay. Adds no key, changes no project setting and adds no undo step. Works while flying; a camera that follows its keys lets go at its levelled view. The Player camera keeps the recorded view.",
  [ToggleGraph]="Shows the active camera as curves in place of the timeline lanes (position, rotation, FOV, speed), or returns to the lanes. Drag a key in the graph to change its value or time.",
  [PaintTool]="Turns the Paint tool (Scene > Paint) on or off in the Shot camera. While it is on, left-drag in the viewport sprays, erases or places an image; right-drag still flies.",
  [ApplyKeyView]="Moves the shot camera to the selected key's view at the current time, without seeking or changing any key. Reframe, then Replace selected key writes it back.",
  [SearchProperties]="Puts the cursor in the Properties search box: type part of any setting, Enter jumps to it.",
  [FindCommand]="Opens one box that finds every command, setting, player, round and camera by name.",
  [PlayPath]="Plays the replay with the picture following the active camera's keys.",[Stop]="Stops playback and the cinematic and gives the free camera back where it was.",[ResetToPath]="Puts the free camera back on its keys at the current time.",
  [MoveUp]="Straight up in the world, whatever the pitch.",[MoveDown]="Straight down in the world.",[MoveFast]="Hold for ×4 speed.",[MoveSlow]="Hold for ×0.2 speed.",
  [SpeedUp]="Multiplies the fly speed by 1.25.",[SpeedDown]="Divides the fly speed by 1.25."};
 // Hints and details describe the bindings they are given (the dialog's draft) or the live ones, never the defaults: a Ctrl / Alt /
 // Shift bound on its own to a hold action is named because it only counts while fly-look is held.
 static string[] Alone(KeyAction a,IReadOnlyList<InputBinding>? bindings)=>IsHoldAction(a)?(bindings??Get(a)).Where(b=>b.IsModifierOnly).Select(b=>b.Input).Distinct().ToArray():[];
 public static string? Detail(KeyAction a,IReadOnlyList<InputBinding>? bindings=null)
 {
  var alone=Alone(a,bindings);var text=details.GetValueOrDefault(a);if(alone.Length==0)return text;
  var note=$"{string.Join(" or ",alone)} on its own only counts while flying (right mouse held, or fly mode).";return text is null?note:text+" "+note;
 }
 public static string Label(KeyAction a)=>labels.TryGetValue(a,out var l)?l:a.ToString();
 public static string? Hint(KeyAction a,IReadOnlyList<InputBinding>? bindings=null)
 {
  if(Alone(a,bindings) is {Length:>0} alone)return $"{string.Join(" / ",alone)} alone: while flying";
  return a switch{AddKey=>"Playback keeps running",PlayPause when !(bindings??Get(a)).Contains(B("Space"))=>"Space too, in the Player camera tab",_=>null};
 }
 // Bindable keys (including the numpad and the OEM keys). Esc stays reserved for Cancel / Back.
 static readonly Dictionary<Key,string> keyNames=BuildKeyNames();
 static readonly Dictionary<string,Key> namedKeys=keyNames.ToDictionary(p=>p.Value,p=>p.Key,StringComparer.OrdinalIgnoreCase);
 static Dictionary<Key,string> BuildKeyNames()
 {
  var d=new Dictionary<Key,string>();void Range(Key from,Key to){for(var k=from;k<=to;k++)d[k]=k.ToString();}
  Range(Key.A,Key.Z);Range(Key.D0,Key.D9);Range(Key.NumPad0,Key.NumPad9);Range(Key.F1,Key.F24);
  foreach(var n in "Space Tab Enter Back Insert Delete Home End PageUp PageDown Left Right Up Down OemComma OemPeriod OemMinus OemPlus OemOpenBrackets OemCloseBrackets OemSemicolon OemQuotes OemQuestion OemPipe OemTilde OemBackslash Add Subtract Multiply Divide Decimal Pause".Split(' '))d[Enum.Parse<Key>(n)]=n;
  return d;
 }
 static readonly Dictionary<string,string> display=new(){
  ["Back"]="Backspace",["PageUp"]="Page Up",["PageDown"]="Page Down",["Left"]="←",["Right"]="→",["Up"]="↑",["Down"]="↓",["OemComma"]="Comma",["OemPeriod"]="Period",
  ["OemMinus"]="Minus",["OemPlus"]="Equals",["OemOpenBrackets"]="[",["OemCloseBrackets"]="]",["OemSemicolon"]=";",["OemQuotes"]="'",["OemQuestion"]="/",["OemPipe"]="\\",
  ["OemTilde"]="`",["OemBackslash"]="ISO \\",["Add"]="Num +",["Subtract"]="Num -",["Multiply"]="Num *",["Divide"]="Num /",["Decimal"]="Num .",
  ["MiddleMouse"]="Mouse 3",["XButton1"]="Mouse 4",["XButton2"]="Mouse 5"};
 public static string DisplayInput(string input)=>display.TryGetValue(input,out var s)?s:input.Length==2&&input[0]=='D'&&char.IsDigit(input[1])?input[1..]:input.StartsWith("NumPad",StringComparison.Ordinal)?"Num "+input[6..]:input;
 public static string DescribeBinding(InputBinding b)=>(b.Ctrl?"Ctrl+":"")+(b.Alt?"Alt+":"")+(b.Shift?"Shift+":"")+DisplayInput(b.Input);
 static InputBinding B(string input,bool ctrl=false,bool shift=false)=>new(input,ctrl,false,shift);static InputBinding AltB(string input)=>new(input,false,true,false);
 // Default camera bindings (M3 drops a key, N play/pause, Mouse 5 plays the cinematic, Backspace stops, Space up, Ctrl down,
 // Z/C roll, look 0.12 degrees per mouse count = 0.6 here); Q/E tilt is offered too, so Q/E are the second roll bindings,
 // plus fixed extras as second bindings: numpad +/- step the fly speed and Ctrl+Shift+Z redoes. The playback loop sits beside the
 // work area's [ / ] as Shift+[ / Shift+] with L to toggle; Shift+Page Up / Down step the selected player's kills next to Page Up / Down
 // for keys, Ctrl+Page Up / Down every match event. Frame stepping sits on the 1 s seek keys: Shift+Comma / Period one render frame,
 // Alt+Comma / Period one recorded sample (the arrows belong to look). U (update) writes the view into the selected key and T (take) applies its
 // view here: plain keys, so they work mid-flight (R / G stay the scene object tools). X, between the Z / C tilt keys, levels the view
 // (R would be the usual key, but it is the object-rotate tool). P toggles the Paint tool and J the camera graph (both otherwise unused).
 public static readonly IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> Defaults=new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{
  [AddKey]=[B("MiddleMouse"),B("K")],[DeleteKey]=[B("Delete")],[PreviousKey]=[B("PageUp")],[NextKey]=[B("PageDown")],[SeekBack]=[B("OemComma")],[SeekForward]=[B("OemPeriod")],
  [PlayPause]=[B("N")],[PlayPath]=[B("XButton2")],[ResetToPath]=[B("Back",false,true)],[Stop]=[B("Back")],[MoveForward]=[B("W")],[MoveBack]=[B("S")],[MoveLeft]=[B("A")],[MoveRight]=[B("D")],
  [MoveUp]=[B("Space")],[MoveDown]=[B("Ctrl")],[MoveFast]=[B("Shift")],[MoveSlow]=[B("Alt")],[RollLeft]=[B("Z"),B("Q")],[RollRight]=[B("C"),B("E")],
  [LookLeft]=[B("Left")],[LookRight]=[B("Right")],[LookUp]=[B("Up")],[LookDown]=[B("Down")],[SpeedUp]=[B("OemPlus"),B("Add")],[SpeedDown]=[B("OemMinus"),B("Subtract")],
  [ToggleUi]=[B("Tab")],[Info]=[B("I")],[Controls]=[B("F1")],[Render]=[B("F12")],[RenderStill]=[B("F12",true)],[KeyAction.Save]=[B("S",true)],[FitTimeline]=[B("F")],
  [Undo]=[B("Z",true)],[Redo]=[B("Y",true),B("Z",true,true)],
  [SetWorkAreaStart]=[B("OemOpenBrackets")],[SetWorkAreaEnd]=[B("OemCloseBrackets")],[ResetWorkArea]=[],[ToggleSmoothView]=[B("H")],[TogglePovFeel]=[B("G")],
  [ToggleLoop]=[B("L")],[SetLoopIn]=[B("OemOpenBrackets",false,true)],[SetLoopOut]=[B("OemCloseBrackets",false,true)],
  [PreviousKill]=[B("PageUp",false,true)],[NextKill]=[B("PageDown",false,true)],[PreviousEvent]=[B("PageUp",true)],[NextEvent]=[B("PageDown",true)],[SearchProperties]=[B("F",true)],[KeyScene]=[B("K",true)],
  [PreviousFrame]=[B("OemComma",false,true)],[NextFrame]=[B("OemPeriod",false,true)],[PreviousSample]=[AltB("OemComma")],[NextSample]=[AltB("OemPeriod")],[ReplaceKey]=[B("U")],[ApplyKeyView]=[B("T")],[LevelView]=[B("X")],[PaintTool]=[B("P")],[ToggleGraph]=[B("J")],[FindCommand]=[B("P",true,true)]};
 static Dictionary<KeyAction,IReadOnlyList<InputBinding>> Copy(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> source)=>Enum.GetValues<KeyAction>().ToDictionary(a=>a,a=>(IReadOnlyList<InputBinding>)(source.TryGetValue(a,out var l)?l.ToArray():[]));
 static Dictionary<KeyAction,IReadOnlyList<InputBinding>> map=Copy(Defaults);
 static double flySpeed=DefaultFlySpeedCmS,lookSensitivity=DefaultLookSensitivity;static bool loaded;static string? folder,offscreenFolder;
 // Tests inject the folder (null = back to the default); MVM_KEYBINDS_DIR redirects it. Off-screen runs (MVM_OFFSCREEN=1: checks and
 // captures) default to a fresh temp folder named by a per-process GUID (created only by Save, deleted at process exit), so every
 // existing check sees the default bindings, never inherits another run's saves and never reads or writes the user's own file.
 [System.Diagnostics.CodeAnalysis.AllowNull]
 public static string StorageFolder{get=>folder??(Environment.GetEnvironmentVariable("MVM_KEYBINDS_DIR") is {Length:>0} env?env:NativePlacement.Offscreen?OffscreenFolder():UserFolder);set{folder=value;loaded=false;}}
 static string OffscreenFolder()
 {
  if(offscreenFolder is { } existing)return existing;var created=Path.Combine(Path.GetTempPath(),"MVM-keybinds-offscreen-"+Guid.NewGuid().ToString("N"));offscreenFolder=created;
  AppDomain.CurrentDomain.ProcessExit+=(s,e)=>{try{if(Directory.Exists(created))Directory.Delete(created,true);}catch(Exception error) when (error is IOException or UnauthorizedAccessException){}};
  return created;
 }
 public static string UserFolder=>Path.Combine(LinkPaths.Local,"VALORANT Movie Maker");
 public static string FilePath=>Path.Combine(StorageFolder,"keybinds.json");
 static void Ensure(){if(!loaded)Load();}
 public static double FlySpeedCmS{get{Ensure();return flySpeed;}set{Ensure();flySpeed=ClampSpeed(value);Changed?.Invoke();}}
 public static double LookSensitivity{get{Ensure();return lookSensitivity;}set{Ensure();lookSensitivity=ClampLook(value);Changed?.Invoke();}}
 public static double ClampSpeed(double v)=>double.IsFinite(v)?Math.Clamp(v,MinFlySpeedCmS,MaxFlySpeedCmS):DefaultFlySpeedCmS;
 public static double ClampLook(double v)=>double.IsFinite(v)?Math.Clamp(v,MinLookSensitivity,MaxLookSensitivity):DefaultLookSensitivity;
 // SpeedUp / SpeedDown: one step = ×1.25 or ÷1.25, clamped. Not saved by itself; call Save() when the session should keep it.
 public static double StepFlySpeed(int steps){FlySpeedCmS=FlySpeedCmS*Math.Pow(FlySpeedStep,steps);return flySpeed;}
 public static IReadOnlyList<InputBinding> Get(KeyAction a){Ensure();return map.TryGetValue(a,out var l)?l:[];}
 public static Dictionary<KeyAction,IReadOnlyList<InputBinding>> Snapshot(){Ensure();return Copy(map);}
 public static string Describe(KeyAction a)=>Get(a) is {Count:>0} l?string.Join(" / ",l.Select(DescribeBinding)):"Unbound";
 // WPF reports Alt combinations and F10 as Key.System; always match on the real key.
 public static Key RealKey(KeyEventArgs e)=>e.Key switch{Key.System=>e.SystemKey,Key.ImeProcessed=>e.ImeProcessedKey,Key.DeadCharProcessed=>e.DeadCharProcessedKey,_=>e.Key};
 static string? ModifierToken(Key k)=>k switch{Key.LeftCtrl or Key.RightCtrl=>"Ctrl",Key.LeftAlt or Key.RightAlt=>"Alt",Key.LeftShift or Key.RightShift=>"Shift",_=>null};
 static ModifierKeys TokenModifier(string t)=>t switch{"Ctrl"=>ModifierKeys.Control,"Alt"=>ModifierKeys.Alt,"Shift"=>ModifierKeys.Shift,_=>ModifierKeys.None};
 static string? MouseName(MouseButton b)=>b switch{MouseButton.Middle=>"MiddleMouse",MouseButton.XButton1=>"XButton1",MouseButton.XButton2=>"XButton2",_=>null};
 static MouseButton MouseOf(string input)=>input switch{"XButton1"=>MouseButton.XButton1,"XButton2"=>MouseButton.XButton2,_=>MouseButton.Middle};
 static ModifierKeys Mask(ModifierKeys m)=>m&(ModifierKeys.Control|ModifierKeys.Alt|ModifierKeys.Shift);
 // The recorder's view of one press: null when the input can never be bound (left/right click, Esc, Windows keys ...).
 public static InputBinding? FromKey(Key key,ModifierKeys mods)
 {
  if(ModifierToken(key) is { } token)return new(token,false,false,false);
  if(!keyNames.TryGetValue(key,out var name))return null;mods=Mask(mods);
  return new(name,mods.HasFlag(ModifierKeys.Control),mods.HasFlag(ModifierKeys.Alt),mods.HasFlag(ModifierKeys.Shift));
 }
 public static InputBinding? FromMouse(MouseButton button,ModifierKeys mods){if(MouseName(button) is not { } name)return null;mods=Mask(mods);return new(name,mods.HasFlag(ModifierKeys.Control),mods.HasFlag(ModifierKeys.Alt),mods.HasFlag(ModifierKeys.Shift));}
 // While fly-look is held, a modifier bound on its own (Ctrl down, Shift fast, Alt slow) steers the camera and is not part of a shortcut.
 static ModifierKeys Effective(ModifierKeys mods,bool flyLookHeld)
 {
  mods=Mask(mods);if(!flyLookHeld)return mods;
  foreach(var list in map.Values)foreach(var b in list)if(b.IsModifierOnly)mods&=~TokenModifier(b.Input);
  return mods;
 }
 static bool Within(ModifierKeys inner,ModifierKeys outer)=>(inner&~outer)==ModifierKeys.None;
 // Fly-look consumed a held modifier (eff < raw) that another binding on this input uses: no shorter command may stand in for it
 // (Ctrl+F12 mid-flight opens neither Render still nor Render; with RollLeft = Shift+Mouse 5, Shift+Mouse 5 mid-flight only tilts).
 static bool FlightSuppressed(string input,ModifierKeys eff,ModifierKeys raw)
 {
  var stripped=raw&~eff;if(stripped==ModifierKeys.None)return false;
  foreach(var list in map.Values)foreach(var o in list)if(o.Input==input&&Within(o.Modifiers,raw)&&(o.Modifiers&stripped)!=ModifierKeys.None)return true;
  return false;
 }
 static bool CommandFires(InputBinding b,string input,ModifierKeys eff,ModifierKeys raw)=>b.Input==input&&b.Modifiers==eff&&!FlightSuppressed(input,eff,raw);
 // One binding against the input pressed / held now. raw = the modifiers that are down; eff = raw minus those steering during fly-look.
 // Commands need exactly eff. A hold binding matches while its modifiers are down (extra ones allowed; outside fly-look no extra Ctrl or
 // Alt, which mean a shortcut there) unless a more specific binding on the same input is active too: a command that fires (Ctrl+S over S)
 // or a hold whose modifiers are also down (Shift+W over W).
 const ModifierKeys ShortcutModifiers=ModifierKeys.Control|ModifierKeys.Alt;
 static bool Hit(KeyAction a,InputBinding b,string input,ModifierKeys raw,bool flyLookHeld)
 {
  if(b.Input!=input)return false;raw=Mask(raw);var eff=Effective(raw,flyLookHeld);
  if(!IsHoldAction(a))return CommandFires(b,input,eff,raw);
  if(!Within(b.Modifiers,raw)||!flyLookHeld&&(raw&~b.Modifiers&ShortcutModifiers)!=ModifierKeys.None)return false;
  foreach(var (x,list) in map)foreach(var o in list)
   if(o.Input==input&&o.Modifiers!=b.Modifiers&&Within(b.Modifiers,o.Modifiers)&&(IsHoldAction(x)?Within(o.Modifiers,raw):CommandFires(o,input,eff,raw)))return false;
  return true;
 }
 public static bool Matches(KeyAction a,Key key,ModifierKeys mods,bool flyLookHeld=false)
 {
  var bindings=Get(a);
  if(ModifierToken(key) is { } token)return flyLookHeld&&bindings.Any(b=>b.Input==token);
  if(!keyNames.TryGetValue(key,out var input))return false;
  return bindings.Any(b=>Hit(a,b,input,mods,flyLookHeld));
 }
 public static bool MatchesMouse(KeyAction a,MouseButton b,ModifierKeys mods,bool flyLookHeld=false)
 {
  var bindings=Get(a);if(MouseName(b) is not { } input)return false;
  return bindings.Any(x=>Hit(a,x,input,mods,flyLookHeld));
 }
 // Every action one press fires, in KeyAction order (commands to dispatch; hold actions mean "start flying"). Any action can be bound to
 // Mouse 3/4/5, so the viewer dispatches through these instead of testing a few actions by hand.
 public static KeyAction[] Fired(Key key,ModifierKeys mods,bool flyLookHeld=false)=>Enum.GetValues<KeyAction>().Where(a=>Matches(a,key,mods,flyLookHeld)).ToArray();
 public static KeyAction[] FiredMouse(MouseButton button,ModifierKeys mods,bool flyLookHeld=false)=>Enum.GetValues<KeyAction>().Where(a=>MatchesMouse(a,button,mods,flyLookHeld)).ToArray();
 // The real Mouse 3/4/5 state (Released when no WPF window of this thread is active). IsHeld uses it when no mouseDown is supplied.
 public static bool MouseButtonDown(MouseButton button)
 {
  try{return(button switch{MouseButton.Middle=>Mouse.MiddleButton,MouseButton.XButton1=>Mouse.XButton1,MouseButton.XButton2=>Mouse.XButton2,_=>MouseButtonState.Released})==MouseButtonState.Pressed;}
  catch(InvalidOperationException){return false;}
 }
 // Continuous state for flying: keyDown reports held keys (e.g. Keyboard.IsKeyDown or the window's held set, which must then track
 // Left/Right Ctrl, Alt and Shift too); mouseDown reports Mouse 3/4/5 and defaults to the real mouse state.
 public static bool IsHeld(KeyAction a,Func<Key,bool> keyDown,bool flyLookHeld,Func<MouseButton,bool>? mouseDown=null)
 {
  var bindings=Get(a);mouseDown??=MouseButtonDown;
  bool Down(string token)=>token switch{"Ctrl"=>keyDown(Key.LeftCtrl)||keyDown(Key.RightCtrl),"Alt"=>keyDown(Key.LeftAlt)||keyDown(Key.RightAlt),"Shift"=>keyDown(Key.LeftShift)||keyDown(Key.RightShift),_=>false};
  var raw=(Down("Ctrl")?ModifierKeys.Control:ModifierKeys.None)|(Down("Alt")?ModifierKeys.Alt:ModifierKeys.None)|(Down("Shift")?ModifierKeys.Shift:ModifierKeys.None);
  foreach(var b in bindings)
  {
   if(b.IsModifierOnly){if(flyLookHeld&&Down(b.Input))return true;continue;}
   if(!(b.IsMouse?mouseDown(MouseOf(b.Input)):keyDown(namedKeys[b.Input])))continue;
   if(Hit(a,b,b.Input,raw,flyLookHeld))return true;
  }
  return false;
 }
 // Canonical form of one binding, or null with a user-facing reason.
 public static InputBinding? Normalize(InputBinding b,out string? error)
 {
  error=null;var s=(b.Input??"").Trim();var lower=s.ToLowerInvariant();
  if(lower is "leftmouse" or "rightmouse" or "leftbutton" or "rightbutton" or "mouse1" or "mouse2"){error="Left and right click are reserved for the viewport and can't be bound.";return null;}
  if(lower is "escape" or "esc"){error="Esc is reserved: it cancels and goes back.";return null;}
  string? token=lower switch{"middlemouse" or "middle" or "mouse3" or "mbutton"=>"MiddleMouse","xbutton1" or "mouse4"=>"XButton1","xbutton2" or "mouse5"=>"XButton2",
   "ctrl" or "control" or "leftctrl" or "rightctrl"=>"Ctrl","alt" or "leftalt" or "rightalt"=>"Alt","shift" or "leftshift" or "rightshift"=>"Shift",_=>null};
  if(token is null)
  {
   if(s.Length==0||!char.IsLetter(s[0])||s.Contains(',')||!Enum.TryParse<Key>(s,true,out var key)||!keyNames.TryGetValue(key,out token)){error=s.Length==0?"The binding is empty.":$"\"{s}\" can't be bound.";return null;}
  }
  if(token is "Ctrl" or "Alt" or "Shift")
  {
   var same=TokenModifier(token);var others=b.Modifiers&~same;
   if(others!=ModifierKeys.None){error=$"Bind {token} on its own, or a key with {token} held.";return null;}
   return new(token,false,false,false);
  }
  return new(token,b.Ctrl,b.Alt,b.Shift);
 }
 // Every problem in a set of bindings; Slot is the caller's slot index. Both sides of a conflict are reported.
 internal static List<(KeyAction Action,int Slot,string Message)> Problems(IEnumerable<(KeyAction Action,int Slot,InputBinding Binding)> entries)
 {
  var problems=new List<(KeyAction,int,string)>();var seen=new Dictionary<InputBinding,(KeyAction Action,int Slot)>();
  foreach(var (a,slot,binding) in entries)
  {
   if(!Enum.IsDefined(a)){problems.Add((a,slot,$"Unknown action {(int)a}."));continue;}
   var n=Normalize(binding,out var error);
   if(n is null){problems.Add((a,slot,$"{Label(a)}: {error}"));continue;}
   if(n.IsModifierOnly&&!IsHoldAction(a)){problems.Add((a,slot,$"{n.Input} on its own only drives camera movement (while flying). Give {Label(a)} a key, e.g. {n.Input}+{DisplayInput(Defaults[a].FirstOrDefault(d=>!d.IsModifierOnly&&!d.IsMouse)?.Input??"K")}."));continue;}
   if(seen.TryGetValue(n,out var first))
   {
    var message=first.Action==a?$"{DescribeBinding(n)} is listed twice for {Label(a)}.":$"{DescribeBinding(n)} is assigned to both {Label(first.Action)} and {Label(a)}. Choose a different binding or clear one.";
    problems.Add((first.Action,first.Slot,message));problems.Add((a,slot,message));
   }
   else seen[n]=(a,slot);
  }
  return problems;
 }
 static IEnumerable<(KeyAction,int,InputBinding)> Entries(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> source)=>source.OrderBy(p=>p.Key).SelectMany(p=>p.Value.Select((b,i)=>(p.Key,i,b)));
 public static string? Validate(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> source)
 {
  foreach(var (a,list) in source)if(list is null||list.Count>2)return $"{Label(a)} can have at most two bindings.";else if(list.Any(b=>b is null))return $"{Label(a)} has an empty binding.";
  return Problems(Entries(source)).Select(p=>p.Message).FirstOrDefault();
 }
 // Replaces the live bindings (actions missing from source keep theirs). The merged result is validated, so a partial map can't clash with
 // the actions it leaves alone. Returns the refusal message and changes nothing on a problem.
 public static string? Apply(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> source,double? flySpeedCmS=null,double? look=null)
 {
  Ensure();if(Validate(source) is { } error)return error;
  var next=Copy(map);foreach(var (a,list) in source)next[a]=list.Select(b=>Normalize(b,out _)!).ToArray();
  if(Validate(next) is { } merged)return merged;
  map=next;if(flySpeedCmS is { } f)flySpeed=ClampSpeed(f);if(look is { } l)lookSensitivity=ClampLook(l);Changed?.Invoke();return null;
 }
 public static void ResetDefaults(){Ensure();map=Copy(Defaults);flySpeed=DefaultFlySpeedCmS;lookSensitivity=DefaultLookSensitivity;Changed?.Invoke();}
 public static void Load()
 {
  loaded=true;loadWarning=null;var path=FilePath;var next=Copy(Defaults);double speed=DefaultFlySpeedCmS,look=DefaultLookSensitivity;
  try{if(File.Exists(path)){(next,speed,look,var notes)=Parse(ReadBounded(path));if(notes.Length>0)loadWarning=string.Join(" ",notes);}}
  catch(InvalidDataException error)
  {
   try{var kept=Preserve(path);loadWarning=$"keybinds.json could not be used ({error.Message}). It was kept as {Path.GetFileName(kept)} and the default controls are in use.";}
   catch(Exception keepError) when (keepError is IOException or UnauthorizedAccessException){loadWarning=$"keybinds.json could not be used ({error.Message}) and could not be set aside ({keepError.Message}). The default controls are in use.";}
  }
  catch(Exception error) when (error is IOException or UnauthorizedAccessException){loadWarning=$"keybinds.json could not be read ({error.Message}). The default controls are in use; the file was left as it is.";}
  map=next;flySpeed=speed;lookSensitivity=look;Changed?.Invoke();
 }
 // Checks only: called with the temp path just before it is written, so a check can make the write fail (throw IOException).
 internal static Action<string>? WriteFaultForChecks;
 public static void Save()
 {
  Ensure();var path=FilePath;Directory.CreateDirectory(StorageFolder);
  var bytes=Serialize(map,flySpeed,lookSensitivity);var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try
  {
   WriteFaultForChecks?.Invoke(temp);
   using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}
   // Never overwrite an unusable file silently: set it aside as Load does, but only once the new file is written, so a failed write
   // leaves keybinds.json exactly as it was.
   if(File.Exists(path)){try{Parse(ReadBounded(path));}catch(InvalidDataException){Preserve(path);}}
   File.Move(temp,path,true);
  }
  finally{if(File.Exists(temp))File.Delete(temp);}
  loadWarning=null;// the file on disk is usable again and lists every action (any set-aside copy stays)
 }
 static byte[] ReadBounded(string path)
 {
  using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  if(stream.Length>MaxBytes)throw new InvalidDataException($"it is larger than {MaxBytes/1024} KiB");
  var bytes=new byte[stream.Length];stream.ReadExactly(bytes);return bytes;
 }
 static string Preserve(string path)
 {
  string Hash(string p){using var s=File.OpenRead(p);return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();}
  var hash=Hash(path);
  for(var n=0;;n++)
  {
   var target=path+"."+hash[..12]+(n==0?"":"-"+n)+".invalid";
   if(!File.Exists(target)){File.Move(path,target);return target;}
   if(Hash(target)==hash){File.Delete(path);return target;}// the same bytes are already kept
  }
 }
 static InvalidDataException Bad(string message)=>new(message);
 static readonly Dictionary<string,KeyAction> actionNames=Enum.GetValues<KeyAction>().ToDictionary(a=>a.ToString(),StringComparer.Ordinal);
 internal static (Dictionary<KeyAction,IReadOnlyList<InputBinding>> Map,double FlySpeed,double Look,string[] Notes) Parse(byte[] bytes)
 {
  try
  {
   ReadOnlyMemory<byte> text=bytes;if(text.Span.StartsWith((ReadOnlySpan<byte>)[0xEF,0xBB,0xBF]))text=text[3..];// a UTF-8 BOM (PowerShell 5.1, some editors) is fine
   using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=8});var root=doc.RootElement;
   if(root.ValueKind!=JsonValueKind.Object)throw Bad("the top level is not an object");
   string? format=null;int? version=null;double speed=DefaultFlySpeedCmS,look=DefaultLookSensitivity;JsonElement? bindings=null;var names=new HashSet<string>();
   double Number(JsonElement e,string name){if(e.ValueKind!=JsonValueKind.Number||!e.TryGetDouble(out var v)||!double.IsFinite(v))throw Bad($"\"{name}\" is not a finite number");return v;}
   foreach(var p in root.EnumerateObject())
   {
    if(!names.Add(p.Name))throw Bad($"\"{p.Name}\" appears twice");
    switch(p.Name)
    {
     case "format":format=p.Value.ValueKind==JsonValueKind.String?p.Value.GetString():null;break;
     case "version":version=p.Value.ValueKind==JsonValueKind.Number&&p.Value.TryGetInt32(out var v)?v:throw Bad("\"version\" is not an integer");break;
     case "flySpeedCmS":speed=Number(p.Value,p.Name);break;
     case "lookSensitivity":look=Number(p.Value,p.Name);break;
     case "bindings":bindings=p.Value;break;
     default:throw Bad($"unknown field \"{p.Name}\"");
    }
   }
   if(format!=Format)throw Bad("it is not an MVM keybinds file");
   if(version!=Version)throw Bad(version>Version?$"it was written by a newer version (schema {version})":"its schema version is not supported");
   var result=new Dictionary<KeyAction,IReadOnlyList<InputBinding>>();
   if(bindings is { } list)
   {
    if(list.ValueKind!=JsonValueKind.Object)throw Bad("\"bindings\" is not an object");var actions=new HashSet<KeyAction>();
    foreach(var p in list.EnumerateObject())
    {
     if(!actionNames.TryGetValue(p.Name,out var a))throw Bad($"unknown action \"{p.Name}\"");// exact names only: no "A,B", padding or case folding
     if(!actions.Add(a))throw Bad($"{p.Name} appears twice");
     if(p.Value.ValueKind!=JsonValueKind.Array||p.Value.GetArrayLength()>2)throw Bad($"{p.Name} must be a list of at most two bindings");
     var items=new List<InputBinding>();
     foreach(var item in p.Value.EnumerateArray())
     {
      if(item.ValueKind!=JsonValueKind.Object)throw Bad($"a {p.Name} binding is not an object");
      string? input=null;bool ctrl=false,alt=false,shift=false;var fields=new HashSet<string>();
      bool Flag(JsonElement e,string name)=>e.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw Bad($"\"{name}\" of a {p.Name} binding is not true/false")};
      foreach(var f in item.EnumerateObject())
      {
       if(!fields.Add(f.Name))throw Bad($"\"{f.Name}\" appears twice in a {p.Name} binding");
       switch(f.Name){case "input":input=f.Value.ValueKind==JsonValueKind.String?f.Value.GetString():throw Bad($"a {p.Name} input is not a string");break;case "ctrl":ctrl=Flag(f.Value,f.Name);break;case "alt":alt=Flag(f.Value,f.Name);break;case "shift":shift=Flag(f.Value,f.Name);break;default:throw Bad($"unknown field \"{f.Name}\" in a {p.Name} binding");}
      }
      if(input is null)throw Bad($"a {p.Name} binding has no input");
      items.Add(new(input,ctrl,alt,shift));
     }
     result[a]=items.ToArray();
    }
   }
   if(Problems(Entries(result)) is {Count:>0} problems)throw Bad(problems[0].Message.TrimEnd('.'));
   foreach(var a in result.Keys.ToArray())result[a]=result[a].Select(b=>Normalize(b,out _)!).ToArray();
   // Actions the file doesn't list (it predates them, or was trimmed by hand) take their defaults, except a default the file already gives
   // to another action: that one is left off and named in the notes, so the user's own bindings are never all set aside for it.
   var used=result.SelectMany(p=>p.Value.Select(b=>(Binding:b,Action:p.Key))).ToDictionary(x=>x.Binding,x=>x.Action);var notes=new List<string>();
   foreach(var a in Enum.GetValues<KeyAction>())
   {
    if(result.ContainsKey(a))continue;var dropped=Defaults[a].Where(used.ContainsKey).ToArray();var keep=Defaults[a].Except(dropped).ToArray();result[a]=keep;
    if(dropped.Length>0)notes.Add($"{Label(a)} is not in keybinds.json and its default {string.Join(" and ",dropped.Select(d=>$"{DescribeBinding(d)} is already used for {Label(used[d])}"))}, so {(keep.Length==0?"it is unbound":"it only has "+string.Join(" / ",keep.Select(DescribeBinding)))}. Change it in Controls & keybinds.");
   }
   if(Problems(Entries(result)) is {Count:>0} merged)throw Bad(merged[0].Message.TrimEnd('.'));// defensive: defaults never clash with each other
   return(result,ClampSpeed(speed),ClampLook(look),notes.ToArray());
  }
  catch(JsonException error){throw Bad("it is not valid JSON: "+error.Message.TrimEnd('.'));}
 }
 internal static byte[] Serialize(IReadOnlyDictionary<KeyAction,IReadOnlyList<InputBinding>> source,double speed,double look)
 {
  using var buffer=new MemoryStream();
  using(var w=new Utf8JsonWriter(buffer,new JsonWriterOptions{Indented=true}))
  {
   w.WriteStartObject();w.WriteString("format",Format);w.WriteNumber("version",Version);w.WriteNumber("flySpeedCmS",Math.Round(speed,3));w.WriteNumber("lookSensitivity",Math.Round(look,4));
   w.WriteStartObject("bindings");
   foreach(var a in Enum.GetValues<KeyAction>())
   {
    w.WriteStartArray(a.ToString());
    foreach(var b in source.TryGetValue(a,out var l)?l:Array.Empty<InputBinding>()){w.WriteStartObject();w.WriteString("input",b.Input);w.WriteBoolean("ctrl",b.Ctrl);w.WriteBoolean("alt",b.Alt);w.WriteBoolean("shift",b.Shift);w.WriteEndObject();}
    w.WriteEndArray();
   }
   w.WriteEndObject();w.WriteEndObject();
  }
  return buffer.ToArray();
 }
}
