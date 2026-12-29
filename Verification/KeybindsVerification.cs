using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static ValorantMvm.KeyAction;

namespace ValorantMvm;

// --verify-keybinds <new-dir>: the keybind model (defaults, matching rules, fly-look-only modifiers,
// Ctrl+S vs movement), the JSON store (round trip, atomic save, refused conflicts, unusable files kept as .invalid) and the
// Controls & keybinds window driven off-screen through its own chips and buttons, rendered to PNG. WPF only; no scene is loaded.
static class KeybindsVerification
{
 static InputBinding B(string input,bool ctrl=false,bool alt=false,bool shift=false)=>new(input,ctrl,alt,shift);
 static Key KeyOf(string input)=>Enum.Parse<Key>(input);
 static Key ModifierKey(string token)=>token switch{"Ctrl"=>Key.LeftCtrl,"Alt"=>Key.LeftAlt,_=>Key.LeftShift};
 static MouseButton MouseOf(string input)=>input switch{"XButton1"=>MouseButton.XButton1,"XButton2"=>MouseButton.XButton2,_=>MouseButton.Middle};
 static bool Fires(KeyAction a,InputBinding b,bool flyLook)=>b.IsMouse?Keybinds.MatchesMouse(a,MouseOf(b.Input),b.Modifiers,flyLook):b.IsModifierOnly?Keybinds.Matches(a,ModifierKey(b.Input),b.Modifiers|(b.Input=="Ctrl"?ModifierKeys.Control:b.Input=="Alt"?ModifierKeys.Alt:ModifierKeys.Shift),flyLook):Keybinds.Matches(a,KeyOf(b.Input),b.Modifiers,flyLook);
 static async Task Capture(Window window,string path)
 {
  await Task.Delay(120);var content=(FrameworkElement)window.Content;content.UpdateLayout();
  var w=(int)Math.Ceiling(content.ActualWidth);var h=(int)Math.Ceiling(content.ActualHeight);
  var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);var visual=new DrawingVisual();
  using(var dc=visual.RenderOpen()){dc.DrawRectangle(window.Background,null,new Rect(0,0,w,h));dc.DrawRectangle(new VisualBrush(content),null,new Rect(0,0,content.ActualWidth,content.ActualHeight));}
  bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);encoder.Save(file);
 }
 static void RoutedKey(Window window,Key key)
 {
  var source=PresentationSource.FromVisual(window)??throw new InvalidOperationException("No presentation source.");
  window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.PreviewKeyUpEvent});
 }
 static void RoutedMouse(Window window,MouseButton button)=>window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,button){RoutedEvent=Mouse.PreviewMouseDownEvent});
 static void Click(Window window,string name)=>((ButtonBase)(window.FindName(name)??throw new InvalidOperationException("No control "+name))).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Keybinds verification output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool okay,string label){if(!okay)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var stats=new Dictionary<string,object?>();var images=new List<string>();
  var userFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","keybinds.json");
  static string? Fingerprint(string p)=>File.Exists(p)?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))+"@"+File.GetLastWriteTimeUtc(p).Ticks:null;var userBefore=Fingerprint(userFile);
  var offscreenDefault=Keybinds.StorageFolder;var offscreenName=Path.GetFileName(offscreenDefault);const string offscreenPrefix="MVM-keybinds-offscreen-";
  Require(Environment.GetEnvironmentVariable("MVM_KEYBINDS_DIR") is {Length:>0}||Path.GetDirectoryName(offscreenDefault)==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&offscreenName.StartsWith(offscreenPrefix,StringComparison.Ordinal)&&offscreenName.Length==offscreenPrefix.Length+32&&offscreenName[offscreenPrefix.Length..].All(Uri.IsHexDigit)&&!Directory.Exists(offscreenDefault)&&offscreenDefault!=Keybinds.UserFolder,"Off-screen runs default to a new temp folder named by a per-process GUID (not created yet), never the user's own keybinds.json");stats["OffscreenDefaultFolder"]=offscreenDefault;
  if(Environment.GetEnvironmentVariable("MVM_KEYBINDS_DIR") is not {Length:>0})
  {
   Keybinds.Load();Require(Keybinds.LoadWarning is null&&Keybinds.Describe(AddKey)=="Mouse 3 / K","The off-screen default folder starts empty: defaults");
   Keybinds.StepFlySpeed(1);Keybinds.Save();var offscreenFile=Path.Combine(offscreenDefault,"keybinds.json");
   Require(File.Exists(offscreenFile)&&Keybinds.FilePath==offscreenFile,"Save in an off-screen run writes only to that per-process folder (the runner checks it is deleted at exit)");stats["OffscreenSavedFile"]=offscreenFile;
   Keybinds.StorageFolder=null;Require(Keybinds.StorageFolder==offscreenDefault,"StorageFolder = null goes back to the same per-process default");
  }
  var store=Path.Combine(root,"store");Keybinds.StorageFolder=store;Require(Keybinds.FilePath==Path.Combine(store,"keybinds.json"),"The store folder is injectable (tests never touch %LOCALAPPDATA%)");
  // ---- defaults
  Keybinds.Load();Require(!File.Exists(Keybinds.FilePath)&&Keybinds.LoadWarning is null,"No keybinds.json: defaults load without a warning and nothing is written");
  Require(Keybinds.Validate(Keybinds.Defaults) is null,"Defaults have no conflicts");
  Require(Enum.GetValues<KeyAction>().All(a=>Keybinds.Defaults.TryGetValue(a,out var l)&&(a==ResetWorkArea?l.Count==0:l.Count is 1 or 2)),"Every action has one or two default bindings; Whole replay is deliberately unbound");
  Require(Keybinds.Groups.SelectMany(g=>g.Actions).Order().SequenceEqual(Enum.GetValues<KeyAction>())&&Keybinds.Groups.Select(g=>g.Name).SequenceEqual(["Camera","Playback","Work area","Camera keys","View","File"]),"Every action is in exactly one group: Camera, Playback, Work area, Cameras, View, File");
  var design=new Dictionary<KeyAction,string>{[AddKey]="Mouse 3 / K",[DeleteKey]="Delete",[PreviousKey]="Page Up",[NextKey]="Page Down",[SeekBack]="Comma",[SeekForward]="Period",[PlayPause]="N",[PlayPath]="Mouse 5",
   [ResetToPath]="Shift+Backspace",[Stop]="Backspace",[MoveForward]="W",[MoveBack]="S",[MoveLeft]="A",[MoveRight]="D",[MoveUp]="Space",[MoveDown]="Ctrl",[MoveFast]="Shift",[MoveSlow]="Alt",[RollLeft]="Z / Q",[RollRight]="C / E",
   [LookLeft]="←",[LookRight]="→",[LookUp]="↑",[LookDown]="↓",[SpeedUp]="Equals / Num +",[SpeedDown]="Minus / Num -",[ToggleUi]="Tab",[Info]="I",[Controls]="F1",[Render]="F12",[RenderStill]="Ctrl+F12",[KeyAction.Save]="Ctrl+S",
   [FitTimeline]="F",[Undo]="Ctrl+Z",[Redo]="Ctrl+Y / Ctrl+Shift+Z",[SetWorkAreaStart]="[",[SetWorkAreaEnd]="]",[ResetWorkArea]="Unbound",[ToggleSmoothView]="H",[TogglePovFeel]="G",
   [ToggleLoop]="L",[SetLoopIn]="Shift+[",[SetLoopOut]="Shift+]",[PreviousKill]="Shift+Page Up",[NextKill]="Shift+Page Down",[PreviousEvent]="Ctrl+Page Up",[NextEvent]="Ctrl+Page Down",[SearchProperties]="Ctrl+F",[KeyScene]="Ctrl+K",
   [PreviousFrame]="Shift+Comma",[NextFrame]="Shift+Period",[PreviousSample]="Alt+Comma",[NextSample]="Alt+Period",[ReplaceKey]="U",[ApplyKeyView]="T",[LevelView]="X",[PaintTool]="P",[ToggleGraph]="J",[FindCommand]="Ctrl+Shift+P"};
  var mismatches=Enum.GetValues<KeyAction>().Where(a=>Keybinds.Describe(a)!=design[a]).Select(a=>$"{a}: {Keybinds.Describe(a)}").ToArray();
  Require(mismatches.Length==0,"Defaults match the documented default table , plus the fixed extras as second bindings (Num +/- speed, Ctrl+Shift+Z redo)"+(mismatches.Length>0?": "+string.Join(", ",mismatches):""));
  stats["Defaults"]=Enum.GetValues<KeyAction>().ToDictionary(a=>a.ToString(),a=>Keybinds.Describe(a));
  Require(Enum.GetValues<KeyAction>().Select(Keybinds.Label).Distinct().Count()==Enum.GetValues<KeyAction>().Length&&Keybinds.Label(MoveFast)=="Move faster (×4)"&&Keybinds.Label(RollLeft)=="Tilt left (roll)","Every action has its own readable label");
  // ---- matching
  var noMatch=Keybinds.Defaults.SelectMany(p=>p.Value.Select(b=>(p.Key,b))).Where(e=>!Fires(e.Key,e.b,e.b.IsModifierOnly)).Select(e=>$"{e.Key}={e.b}").ToArray();
  Require(noMatch.Length==0,"Every default binding Matches its action (keys, Mouse 3/5, and Ctrl/Alt/Shift alone while fly-look is held)"+(noMatch.Length>0?": "+string.Join(", ",noMatch):""));
  var doubles=new List<string>();
  foreach(var (a,list) in Keybinds.Defaults)foreach(var b in list)foreach(var other in Enum.GetValues<KeyAction>())if(other!=a&&Fires(other,b,b.IsModifierOnly))doubles.Add($"{b} fires {a} and {other}");
  Require(doubles.Count==0,"Each default input fires exactly one action (no double fire)"+(doubles.Count>0?": "+string.Join("; ",doubles):""));
  Require(Keybinds.MatchesMouse(AddKey,MouseButton.Middle,ModifierKeys.None)&&Keybinds.Matches(AddKey,Key.K,ModifierKeys.None)&&!Keybinds.MatchesMouse(AddKey,MouseButton.Left,ModifierKeys.None)&&!Keybinds.MatchesMouse(AddKey,MouseButton.Right,ModifierKeys.None),"AddKey MatchesMouse(Middle) and K; left/right click never match");
  Require(Keybinds.MatchesMouse(PlayPath,MouseButton.XButton2,ModifierKeys.None)&&!Keybinds.MatchesMouse(PlayPath,MouseButton.XButton1,ModifierKeys.None)&&Enum.GetValues<KeyAction>().All(a=>!Keybinds.MatchesMouse(a,MouseButton.XButton1,ModifierKeys.None)),"Mouse 5 plays the cinematic; Mouse 4 is free by default");
  Require(Keybinds.MatchesMouse(AddKey,MouseButton.Middle,ModifierKeys.Shift,flyLookHeld:true)&&!Keybinds.MatchesMouse(AddKey,MouseButton.Middle,ModifierKeys.Shift),"Mouse 3 drops a key while flying fast (Shift held during fly-look), but Shift+Mouse 3 is not AddKey otherwise");
  Require(Keybinds.FromMouse(MouseButton.Left,ModifierKeys.None) is null&&Keybinds.FromMouse(MouseButton.Right,ModifierKeys.None) is null&&Keybinds.FromMouse(MouseButton.Middle,ModifierKeys.None)?.Input=="MiddleMouse"&&Keybinds.FromMouse(MouseButton.XButton1,ModifierKeys.Control)==B("XButton1",true),"Recorder: left/right click are not bindable; Middle / X1 / X2 (with modifiers) are");
  bool Held(KeyAction a,bool fly,params Key[] down)=>Keybinds.IsHeld(a,k=>down.Contains(k),fly);
  Require(!Held(MoveDown,false,Key.LeftCtrl)&&Held(MoveDown,true,Key.LeftCtrl)&&Held(MoveDown,true,Key.RightCtrl)&&!Keybinds.Matches(MoveDown,Key.LeftCtrl,ModifierKeys.Control)&&Keybinds.Matches(MoveDown,Key.LeftCtrl,ModifierKeys.Control,flyLookHeld:true),"Ctrl-only MoveDown counts only while fly-look is held (press and hold)");
  Require(Held(RollLeft,false,Key.Q)&&Held(MoveUp,false,Key.Space)&&!Held(MoveDown,false,Key.LeftCtrl)&&Held(MoveDown,true,Key.LeftCtrl)&&!Held(MoveFast,false,Key.LeftShift)&&Held(MoveFast,true,Key.RightShift)&&!Held(MoveSlow,false,Key.LeftAlt)&&Held(MoveSlow,true,Key.LeftAlt),"Space (up) and Q (tilt) work without fly-look; Ctrl (down), Shift (fast) and Alt (slow) alone need fly-look");
  Require(Keybinds.Matches(KeyAction.Save,Key.S,ModifierKeys.Control)&&!Keybinds.Matches(MoveBack,Key.S,ModifierKeys.Control)&&!Held(MoveBack,false,Key.S,Key.LeftCtrl)&&!Held(MoveDown,false,Key.S,Key.LeftCtrl),"Ctrl+S is Save, not move back and not move down");
  Require(Keybinds.Matches(MoveBack,Key.S,ModifierKeys.None)&&!Keybinds.Matches(KeyAction.Save,Key.S,ModifierKeys.None)&&Keybinds.Matches(MoveForward,Key.W,ModifierKeys.Shift)&&Held(MoveForward,false,Key.W,Key.LeftShift),"Plain S moves back; W keeps flying with Shift held (no command uses Shift+W)");
  Require(!Held(MoveForward,false,Key.W,Key.LeftCtrl)&&!Held(MoveForward,false,Key.W,Key.RightAlt)&&!Held(MoveBack,false,Key.S,Key.LeftAlt)&&!Held(MoveBack,false,Key.S,Key.LeftCtrl,Key.LeftShift)&&!Held(RollRight,false,Key.C,Key.LeftCtrl)&&!Held(LookUp,false,Key.Up,Key.LeftAlt)
   &&!Keybinds.Matches(MoveForward,Key.W,ModifierKeys.Control)&&!Keybinds.Matches(MoveBack,Key.S,ModifierKeys.Alt)&&!Keybinds.Matches(MoveBack,Key.S,ModifierKeys.Control|ModifierKeys.Shift)
   &&Held(MoveForward,true,Key.W,Key.LeftCtrl)&&Held(MoveForward,true,Key.W,Key.LeftAlt)&&Held(MoveDown,true,Key.W,Key.LeftCtrl),
   "Outside fly-look Ctrl or Alt stop held movement (Ctrl+W, Alt+W, Alt+S, Ctrl+Shift+S, Ctrl+C, Alt+Up never nudge the camera: the old CanFly rule); while fly-look is held Ctrl+W flies forward and down");
  Require(Keybinds.Matches(Undo,Key.Z,ModifierKeys.Control)&&!Keybinds.Matches(RollLeft,Key.Z,ModifierKeys.Control)&&Keybinds.Matches(RollLeft,Key.Z,ModifierKeys.None)&&Keybinds.Matches(RenderStill,Key.F12,ModifierKeys.Control)&&!Keybinds.Matches(Render,Key.F12,ModifierKeys.Control)&&Keybinds.Matches(Render,Key.F12,ModifierKeys.None)&&!Keybinds.Matches(Redo,Key.Y,ModifierKeys.Control|ModifierKeys.Shift),"Ctrl+Z undoes (Z alone rolls), Ctrl+F12 is the still render, F12 the Render window; commands need their exact modifiers");
  Require(Keybinds.Matches(Redo,Key.Z,ModifierKeys.Control|ModifierKeys.Shift)&&!Keybinds.Matches(Undo,Key.Z,ModifierKeys.Control|ModifierKeys.Shift)&&!Keybinds.Matches(RollLeft,Key.Z,ModifierKeys.Control|ModifierKeys.Shift)&&!Held(RollLeft,false,Key.Z,Key.LeftCtrl,Key.LeftShift)&&Held(RollLeft,false,Key.Z)&&Keybinds.Matches(SpeedUp,Key.Add,ModifierKeys.None)&&Keybinds.Matches(SpeedDown,Key.Subtract,ModifierKeys.None)&&Keybinds.Describe(SpeedUp)=="Equals / Num +","Ctrl+Shift+Z redoes (Dolly) instead of tilting; Num + / Num - step the fly speed; the OemPlus key reads Equals (Shift+= is not Speed up)");
  Require(!Keybinds.Matches(KeyAction.Save,Key.S,ModifierKeys.Control,flyLookHeld:true)&&Keybinds.Matches(MoveBack,Key.S,ModifierKeys.Control,flyLookHeld:true)&&Held(MoveBack,true,Key.S,Key.LeftCtrl)&&Held(MoveDown,true,Key.S,Key.LeftCtrl),"While fly-look is held Ctrl steers: Ctrl+S moves back while descending and does not save");
  Require(Keybinds.IsHeld(AddKey,k=>false,false,b=>b==MouseButton.Middle)&&!Keybinds.IsHeld(AddKey,k=>false,false,b=>false),"IsHeld uses the supplied Mouse 3/4/5 state");
  Require(!Keybinds.IsHeld(AddKey,k=>false,false)&&!Keybinds.MouseButtonDown(MouseButton.Middle),"Without a mouse state IsHeld reads the real mouse device (Released here: no window of this process is under the mouse)");
  // Fly-look suppresses shortcuts that use the steering modifiers instead of letting a shorter command stand in for them.
  string Fired(Key key,ModifierKeys mods,bool fly)=>string.Join("+",Keybinds.Fired(key,mods,fly));string FiredMouse(MouseButton b,ModifierKeys mods,bool fly)=>string.Join("+",Keybinds.FiredMouse(b,mods,fly));
  var flight=new Dictionary<string,string>{["F12"]=Fired(Key.F12,ModifierKeys.None,false),["Ctrl+F12"]=Fired(Key.F12,ModifierKeys.Control,false),["F12 (fly-look)"]=Fired(Key.F12,ModifierKeys.None,true),["Ctrl+F12 (fly-look)"]=Fired(Key.F12,ModifierKeys.Control,true),
   ["Ctrl+S"]=Fired(Key.S,ModifierKeys.Control,false),["Ctrl+S (fly-look)"]=Fired(Key.S,ModifierKeys.Control,true),["Ctrl+Z"]=Fired(Key.Z,ModifierKeys.Control,false),["Ctrl+Z (fly-look)"]=Fired(Key.Z,ModifierKeys.Control,true),
   ["Shift+Mouse 3 (fly-look)"]=FiredMouse(MouseButton.Middle,ModifierKeys.Shift,true),["Shift+Mouse 3"]=FiredMouse(MouseButton.Middle,ModifierKeys.Shift,false),["Mouse 5"]=FiredMouse(MouseButton.XButton2,ModifierKeys.None,false),
   ["Ctrl+Shift+Z"]=Fired(Key.Z,ModifierKeys.Control|ModifierKeys.Shift,false),["Ctrl+Shift+Z (fly-look)"]=Fired(Key.Z,ModifierKeys.Control|ModifierKeys.Shift,true),["Num +"]=Fired(Key.Add,ModifierKeys.None,false),["Equals"]=Fired(Key.OemPlus,ModifierKeys.None,false),["Shift+Equals"]=Fired(Key.OemPlus,ModifierKeys.Shift,false),
   ["Ctrl+W"]=Fired(Key.W,ModifierKeys.Control,false),["Alt+S"]=Fired(Key.S,ModifierKeys.Alt,false),["Ctrl+Shift+S"]=Fired(Key.S,ModifierKeys.Control|ModifierKeys.Shift,false),["Shift+W"]=Fired(Key.W,ModifierKeys.Shift,false),["Ctrl+W (fly-look)"]=Fired(Key.W,ModifierKeys.Control,true)};
  stats["FiredByDefault"]=flight;
  Require(flight["Ctrl+W"]==""&&flight["Alt+S"]==""&&flight["Ctrl+Shift+S"]==""&&flight["Shift+W"]=="MoveForward"&&flight["Ctrl+W (fly-look)"]=="MoveForward","Fired(): an unbound Ctrl / Alt shortcut (Ctrl+W, Alt+S, Ctrl+Shift+S) starts no movement outside fly-look; Shift+W and Ctrl+W during fly-look still fly");
  Require(flight["F12"]=="Render"&&flight["Ctrl+F12"]=="RenderStill"&&flight["F12 (fly-look)"]=="Render"&&flight["Ctrl+F12 (fly-look)"]==""&&flight["Ctrl+S"]=="Save"&&flight["Ctrl+S (fly-look)"]=="MoveBack"&&flight["Ctrl+Z"]=="Undo"&&flight["Ctrl+Z (fly-look)"]=="RollLeft"&&flight["Shift+Mouse 3 (fly-look)"]=="AddKey"&&flight["Shift+Mouse 3"]==""&&flight["Mouse 5"]=="PlayPath"&&flight["Ctrl+Shift+Z"]=="Redo"&&flight["Ctrl+Shift+Z (fly-look)"]=="RollLeft"&&flight["Num +"]=="SpeedUp"&&flight["Equals"]=="SpeedUp"&&flight["Shift+Equals"]=="",
   "Fired(): Ctrl+F12 during fly-look fires nothing (not Render), Ctrl+S / Ctrl+Z steer instead of saving / undoing, Shift+Mouse 3 still adds a key while flying fast");
  // A partial Apply is validated against the bindings it leaves alone.
  var beforePartial=Keybinds.Snapshot();var partialRefusal=Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[AddKey]=[B("W")]});
  Require(partialRefusal=="W is assigned to both Add / replace key and Move forward. Choose a different binding or clear one."&&Enum.GetValues<KeyAction>().All(a=>Keybinds.Get(a).SequenceEqual(beforePartial[a]))&&Keybinds.Validate(Keybinds.Snapshot()) is null,"A partial Apply that clashes with an untouched action (AddKey = W vs Move forward) is refused and nothing changes");
  stats["PartialApplyRefusal"]=partialRefusal;
  Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[Info]=[B("O")]}) is null&&Keybinds.Describe(Info)=="O"&&Enum.GetValues<KeyAction>().Where(a=>a!=Info).All(a=>Keybinds.Get(a).SequenceEqual(beforePartial[a])),"A valid partial Apply changes only the actions it lists");
  // The most specific binding on one input wins, for holds too.
  Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[MoveBack]=[B("W",false,false,true)]}) is null&&Keybinds.Matches(MoveBack,Key.W,ModifierKeys.Shift)&&!Keybinds.Matches(MoveForward,Key.W,ModifierKeys.Shift)&&Keybinds.Matches(MoveForward,Key.W,ModifierKeys.None)&&!Keybinds.Matches(MoveBack,Key.W,ModifierKeys.None)
   &&Held(MoveBack,false,Key.W,Key.LeftShift)&&!Held(MoveForward,false,Key.W,Key.LeftShift)&&Held(MoveForward,false,Key.W)&&Held(MoveBack,true,Key.W,Key.LeftShift)&&!Held(MoveForward,true,Key.W,Key.LeftShift)&&Held(MoveFast,true,Key.W,Key.LeftShift),
   "With MoveBack = Shift+W and MoveForward = W, Shift+W holds only Move back (also while flying fast) and W alone only Move forward");
  // Any action can live on Mouse 3/4/5: commands dispatch through FiredMouse, holds through IsHeld's mouse state.
  Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[SeekBack]=[B("XButton1")],[RollLeft]=[B("Z"),B("XButton2",false,false,true)]}) is null&&FiredMouse(MouseButton.XButton1,ModifierKeys.None,false)=="SeekBack"&&FiredMouse(MouseButton.XButton2,ModifierKeys.None,false)=="PlayPath"
   &&FiredMouse(MouseButton.XButton2,ModifierKeys.Shift,false)=="RollLeft"&&FiredMouse(MouseButton.XButton2,ModifierKeys.Shift,true)=="RollLeft"&&Keybinds.IsHeld(RollLeft,k=>k==Key.LeftShift,false,b=>b==MouseButton.XButton2)&&!Keybinds.IsHeld(RollLeft,k=>false,false,b=>b==MouseButton.XButton2)&&!Keybinds.IsHeld(PlayPath,k=>k==Key.LeftShift,false,b=>b==MouseButton.XButton2),
   "Mouse-bound actions: Mouse 4 = Seek back, Shift+Mouse 5 = tilt left (held, also mid-flight where it is not Play cinematic), Mouse 5 alone still plays the cinematic");
  // A hold binding that uses Ctrl itself still works outside fly-look (only the Ctrl / Alt it doesn't use stop it).
  Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[MoveDown]=[B("Q",true)]}) is null&&Held(MoveDown,false,Key.Q,Key.LeftCtrl)&&!Held(MoveDown,false,Key.Q)&&!Held(MoveDown,false,Key.Q,Key.LeftCtrl,Key.LeftAlt)&&Fired(Key.Q,ModifierKeys.Control,false)=="MoveDown"
   &&Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[MoveDown]=Keybinds.Defaults[MoveDown]}) is null&&Keybinds.Describe(MoveDown)=="Ctrl",
   "MoveDown = Ctrl+Q holds with Ctrl+Q outside fly-look, not with Q alone or Ctrl+Alt+Q (then back to Ctrl)");
  Require(B("PageUp").KeyInput==Key.PageUp&&B("Ctrl").KeyInput is null&&B("Ctrl").MouseInput is null&&B("XButton2").MouseInput==MouseButton.XButton2&&B("XButton2").KeyInput is null&&Keybinds.Defaults.SelectMany(p=>p.Value).All(b=>b.IsModifierOnly||b.KeyInput is not null||b.MouseInput is not null),
   "InputBinding.KeyInput / MouseInput give the WPF key or mouse button (null for Ctrl / Alt / Shift alone, which are not Key names); every default is one of the three kinds");
  // Hints and details describe the live (or given) bindings, not the defaults.
  Require(Keybinds.Hint(MoveDown)=="Ctrl alone: while flying"&&Keybinds.Hint(MoveFast)=="Shift alone: while flying"&&Keybinds.Hint(MoveForward) is null&&Keybinds.Hint(PlayPause)=="Space too, in the Player camera tab"&&Keybinds.Detail(MoveDown)=="Straight down in the world. Ctrl on its own only counts while flying (right mouse held, or fly mode).","Default hints name the modifier-only bindings (Ctrl down, Shift fast) and the Player-tab Space");
  Require(Keybinds.Apply(new Dictionary<KeyAction,IReadOnlyList<InputBinding>>{[MoveDown]=[B("Q")],[RollLeft]=[B("Z")],[MoveForward]=[B("W"),B("Ctrl")]}) is null&&Keybinds.Hint(MoveDown) is null&&Keybinds.Detail(MoveDown)=="Straight down in the world."&&Keybinds.Hint(MoveForward)=="Ctrl alone: while flying"&&Keybinds.Detail(MoveForward)=="Ctrl on its own only counts while flying (right mouse held, or fly mode)."&&Keybinds.Hint(PlayPause,[B("Space")]) is null&&Keybinds.Hint(MoveSlow,[B("V")]) is null,"Rebound (Move down = Q, Move forward = W / Ctrl): the hints and details follow the bindings, not the defaults");
  Keybinds.ResetDefaults();
  Require(Keybinds.Describe(AddKey)=="Mouse 3 / K"&&Keybinds.DescribeBinding(B("XButton1",true,false,true))=="Ctrl+Shift+Mouse 4"&&Keybinds.DescribeBinding(B("D7",false,true))=="Alt+7"&&Keybinds.DescribeBinding(B("NumPad4"))=="Num 4","Describe reads naturally (Mouse 3 / K, Ctrl+Shift+Mouse 4, Alt+7, Num 4)");
  Require(Keybinds.FromKey(Key.Next,ModifierKeys.None)==B("PageDown")&&Keybinds.FromKey(Key.Prior,ModifierKeys.None)==B("PageUp")&&Keybinds.FromKey(Key.Return,ModifierKeys.Control)==B("Enter",true)&&Keybinds.FromKey(Key.RightShift,ModifierKeys.Shift)==B("Shift")&&Keybinds.FromKey(Key.Escape,ModifierKeys.None) is null&&Keybinds.FromKey(Key.LWin,ModifierKeys.None) is null,"Key aliases record one canonical name (PageDown, PageUp, Enter); either Shift records Shift; Esc and Windows keys are refused");
  // ---- fly speed / look sensitivity
  Require(Keybinds.FlySpeedCmS==600&&Keybinds.LookSensitivity==.6,"Fly speed defaults to 600 cm/s and look sensitivity to 0.6 (0.12 degrees per count)");
  var up=Keybinds.StepFlySpeed(1);var down=Keybinds.StepFlySpeed(-2);Keybinds.FlySpeedCmS=5;var low=Keybinds.FlySpeedCmS;Keybinds.FlySpeedCmS=50000;var high=Keybinds.FlySpeedCmS;Keybinds.FlySpeedCmS=double.NaN;var nan=Keybinds.FlySpeedCmS;
  Keybinds.LookSensitivity=10;var lookHigh=Keybinds.LookSensitivity;Keybinds.LookSensitivity=0;var lookLow=Keybinds.LookSensitivity;
  Require(Math.Abs(up-750)<1e-9&&Math.Abs(down-480)<1e-9&&low==10&&high==20000&&nan==600&&lookHigh==4&&lookLow==.1,"SpeedUp / SpeedDown step ×1.25 (600 → 750 → 480), speed clamps to 10–20000 cm/s, sensitivity to 0.1–4");
  Keybinds.ResetDefaults();Require(Keybinds.FlySpeedCmS==600&&Keybinds.LookSensitivity==.6&&Keybinds.Describe(AddKey)=="Mouse 3 / K","ResetDefaults restores bindings, speed and sensitivity");
  // ---- round trip
  var custom=Keybinds.Snapshot();custom[AddKey]=[B("XButton1"),B("K")];custom[SeekBack]=[B("OemComma",true)];custom[RollLeft]=[B("Z",false,false,true),B("NumPad7")];custom[Info]=[];custom[MoveUp]=[B("LeftAlt")];custom[MoveSlow]=[B("V")];
  var events=0;void Count()=>events++;Keybinds.Changed+=Count;
  Require(Keybinds.Apply(custom,1234,1.7) is null&&events==1&&Keybinds.Get(MoveUp).SequenceEqual([B("Alt")])&&Keybinds.Describe(Info)=="Unbound","Apply accepts a valid map, normalises LeftAlt to Alt, allows an unbound action and raises Changed once");var applied=Keybinds.Snapshot();
  Keybinds.Save();var saved=File.ReadAllBytes(Keybinds.FilePath);var leftovers=Directory.GetFiles(store).Where(f=>!f.EndsWith("keybinds.json",StringComparison.Ordinal)).ToArray();
  Require(leftovers.Length==0,"Save writes keybinds.json through a temp file and leaves no temp file behind");
  using(var doc=JsonDocument.Parse(saved))Require(doc.RootElement.GetProperty("format").GetString()=="mvm-keybinds"&&doc.RootElement.GetProperty("version").GetInt32()==1&&doc.RootElement.GetProperty("flySpeedCmS").GetDouble()==1234&&doc.RootElement.GetProperty("bindings").EnumerateObject().Count()==Enum.GetValues<KeyAction>().Length,"keybinds.json is schema-versioned (format mvm-keybinds, version 1) and lists every action");
  File.Copy(Keybinds.FilePath,Path.Combine(root,"keybinds.sample.json"));
  Keybinds.ResetDefaults();Keybinds.Load();var reloaded=Keybinds.Snapshot();
  Require(Enum.GetValues<KeyAction>().All(a=>reloaded[a].SequenceEqual(applied[a]))&&reloaded[AddKey].SequenceEqual([B("XButton1"),B("K")])&&reloaded[RollLeft].SequenceEqual([B("Z",false,false,true),B("NumPad7")])&&reloaded[Info].Count==0&&Keybinds.FlySpeedCmS==1234&&Keybinds.LookSensitivity==1.7&&Keybinds.LoadWarning is null,"Round trip: Save then Load gives the same bindings, speed and sensitivity");
  Keybinds.Save();Require(File.ReadAllBytes(Keybinds.FilePath).SequenceEqual(saved),"Saving the same state again is byte-identical");
  var bomStore=Path.Combine(root,"store-bom");Directory.CreateDirectory(bomStore);File.WriteAllBytes(Path.Combine(bomStore,"keybinds.json"),[0xEF,0xBB,0xBF,..saved]);Keybinds.StorageFolder=bomStore;Keybinds.Load();var bomLoaded=Keybinds.Snapshot();
  Require(Keybinds.LoadWarning is null&&Enum.GetValues<KeyAction>().All(a=>bomLoaded[a].SequenceEqual(applied[a]))&&Keybinds.FlySpeedCmS==1234&&Directory.GetFiles(bomStore,"*.invalid").Length==0,"A keybinds.json with a UTF-8 BOM (PowerShell 5.1 / editor hand edit) loads normally and is not set aside");
  Keybinds.StorageFolder=store;
  Keybinds.StorageFolder=Path.Combine(root,"store-empty");Require(Keybinds.Describe(AddKey)=="Mouse 3 / K","Changing the folder reloads lazily (empty folder = defaults)");
  Keybinds.StorageFolder=store;Require(Keybinds.Describe(AddKey)=="Mouse 4 / K","Back to the first folder reloads its saved bindings");
  Keybinds.Changed-=Count;
  // ---- refusals
  var conflict=Keybinds.Snapshot();conflict[SeekBack]=[B("S",true)];var refusal=Keybinds.Apply(conflict,99);
  Require(refusal=="Ctrl+S is assigned to both Seek back 1 s and Save project. Choose a different binding or clear one."&&Keybinds.Describe(SeekBack)=="Ctrl+Comma"&&Keybinds.FlySpeedCmS==1234&&File.ReadAllBytes(Keybinds.FilePath).SequenceEqual(saved),"A conflict is refused with a message and nothing changes (memory or file)");
  stats["ConflictMessage"]=refusal;
  string? With(KeyAction a,params InputBinding[] list){var m=Keybinds.Snapshot();m[a]=list;return Keybinds.Validate(m);}
  var refusals=new Dictionary<string,string?>{["Save = Ctrl alone"]=With(KeyAction.Save,B("Ctrl")),["AddKey = left click"]=With(AddKey,B("LeftMouse")),["AddKey = right click"]=With(AddKey,B("RightMouse")),["Info = Esc"]=With(Info,B("Escape")),
   ["Info = three bindings"]=With(Info,B("I"),B("O"),B("P")),["Info = I twice"]=With(Info,B("I"),B("I")),["Info = unknown key"]=With(Info,B("Hyper")),["Info = numeric"]=With(Info,B("44")),["MoveDown = Ctrl+Shift alone"]=With(MoveDown,B("Ctrl",false,false,true))};
  Require(refusals.Values.All(v=>v is not null)&&refusals["Save = Ctrl alone"]!.Contains("only drives camera movement")&&refusals["AddKey = left click"]!.Contains("reserved")&&refusals["Info = I twice"]!.Contains("listed twice"),"Refused: modifier-only on a command, left/right click, Esc, three bindings, duplicates, unknown or numeric key names, modifier combos without a key");
  stats["Refusals"]=refusals;
  // ---- unusable files are kept as keybinds.json.<id>.invalid and the defaults are used
  var invalidCases=new (string Name,byte[] Bytes,string Expect)[]{
   ("not JSON","{ this is not json"u8.ToArray(),"not valid JSON"),
   ("conflict inside",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"SeekBack\":[{\"input\":\"S\",\"ctrl\":true}],\"Save\":[{\"input\":\"S\",\"ctrl\":true}]}}"),"assigned to both"),
   ("newer schema",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":2,\"bindings\":{}}"),"newer version"),
   ("unknown action",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Teleport\":[]}}"),"unknown action"),
   ("comma-joined action names",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"AddKey,DeleteKey\":[{\"input\":\"J\"}]}}"),"unknown action \"AddKey,DeleteKey\""),
   ("padded action name",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Info \":[]}}"),"unknown action \"Info \""),
   ("lower-case action name",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"info\":[]}}"),"unknown action \"info\""),
   ("over 64 KiB",System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"pad\":\""+new string('x',70000)+"\"}"),"larger than 64 KiB")};
  var kept=new List<object>();
  for(var i=0;i<invalidCases.Length;i++)
  {
   var (name,bytes,expect)=invalidCases[i];var folder=Path.Combine(root,"store-invalid-"+i);Directory.CreateDirectory(folder);File.WriteAllBytes(Path.Combine(folder,"keybinds.json"),bytes);
   Keybinds.StorageFolder=folder;Keybinds.Load();var files=Directory.GetFiles(folder,"keybinds.json.*.invalid");
   Require(!File.Exists(Keybinds.FilePath)&&files.Length==1&&File.ReadAllBytes(files[0]).SequenceEqual(bytes)&&Keybinds.LoadWarning is { } w&&w.Contains(expect,StringComparison.Ordinal)&&w.Contains(Path.GetFileName(files[0]),StringComparison.Ordinal)&&Keybinds.Describe(AddKey)=="Mouse 3 / K",$"Unusable file ({name}) is kept byte-for-byte as {Path.GetFileName(files[0])} and the defaults are used");
   kept.Add(new{Case=name,Kept=Path.GetFileName(files[0]),Keybinds.LoadWarning});
   if(i==0){Keybinds.Save();Require(File.Exists(Keybinds.FilePath)&&Directory.GetFiles(folder,"*.invalid").Length==1&&Keybinds.LoadWarning is null,"After an unusable file, Save writes a fresh keybinds.json, clears the warning and the kept copy stays");}
  }
  stats["InvalidFiles"]=kept;
  var lazy=Path.Combine(root,"store-invalid-lazy");Directory.CreateDirectory(lazy);File.WriteAllText(Path.Combine(lazy,"keybinds.json"),"{ nope");Keybinds.StorageFolder=lazy;var lazyWarning=Keybinds.LoadWarning;
  Require(lazyWarning is { } lw&&lw.Contains("not valid JSON",StringComparison.Ordinal)&&Directory.GetFiles(lazy,"keybinds.json.*.invalid").Length==1&&!File.Exists(Path.Combine(lazy,"keybinds.json")),"LoadWarning read first at startup (before any Get) loads the file and reports it was set aside");stats["LazyLoadWarning"]=lazyWarning;
  var overwrite=Path.Combine(root,"store-overwrite");Keybinds.StorageFolder=overwrite;Keybinds.Load();Keybinds.Save();var corrupt="{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"AddKey\":[{\"input\":\"LeftMouse\"}]}}"u8.ToArray();File.WriteAllBytes(Keybinds.FilePath,corrupt);Keybinds.Save();
  Require(Directory.GetFiles(overwrite,"*.invalid") is [var keptCopy]&&File.ReadAllBytes(keptCopy).SequenceEqual(corrupt)&&Keybinds.Parse(File.ReadAllBytes(Keybinds.FilePath)).Map[AddKey].SequenceEqual(Keybinds.Defaults[AddKey]),"Save never silently overwrites a file that became unusable after loading: it is kept first");
  // The new file is written before an unusable one is set aside, so a failed write changes nothing on disk.
  var faulty=Path.Combine(root,"store-write-fault");Keybinds.StorageFolder=faulty;Keybinds.Load();Keybinds.Save();File.WriteAllBytes(Keybinds.FilePath,corrupt);string? faultMessage=null;
  Keybinds.WriteFaultForChecks=_=>throw new IOException("simulated write failure");
  try{Keybinds.Save();}catch(IOException error){faultMessage=error.Message;}finally{Keybinds.WriteFaultForChecks=null;}
  Require(faultMessage=="simulated write failure"&&File.Exists(Keybinds.FilePath)&&File.ReadAllBytes(Keybinds.FilePath).SequenceEqual(corrupt)&&Directory.GetFiles(faulty).Length==1,"When the write fails, an unusable keybinds.json is left exactly where it was (not renamed to .invalid) and no temp file remains");
  Keybinds.Save();Require(Directory.GetFiles(faulty,"*.invalid") is [var faultKept]&&File.ReadAllBytes(faultKept).SequenceEqual(corrupt)&&Keybinds.LoadWarning is null&&Keybinds.Parse(File.ReadAllBytes(Keybinds.FilePath)).Notes.Length==0,"The next successful Save sets the unusable file aside and writes a fresh one");
  // Forward compatibility: an action the file doesn't list (added by a later build, or trimmed by hand) takes its defaults, except a default
  // the file already uses for something else, which is left off and named; the user's own bindings are not set aside for it.
  var older=Path.Combine(root,"store-older-file");Directory.CreateDirectory(older);
  var olderBytes=System.Text.Encoding.UTF8.GetBytes("{\"format\":\"mvm-keybinds\",\"version\":1,\"bindings\":{\"Info\":[{\"input\":\"K\"}],\"MoveFast\":[{\"input\":\"leftctrl\"}],\"RollLeft\":[{\"input\":\"N\"}],\"FitTimeline\":[{\"input\":\"G\"}]}}");
  File.WriteAllBytes(Path.Combine(older,"keybinds.json"),olderBytes);Keybinds.StorageFolder=older;Keybinds.Load();var olderWarning=Keybinds.LoadWarning;stats["OlderFileNotes"]=olderWarning;
  Require(Directory.GetFiles(older,"*.invalid").Length==0&&File.ReadAllBytes(Keybinds.FilePath).SequenceEqual(olderBytes)&&Keybinds.Describe(Info)=="K"&&Keybinds.Describe(MoveFast)=="Ctrl"&&Keybinds.Describe(RollLeft)=="N"&&Keybinds.Describe(FitTimeline)=="G"
   &&Keybinds.Describe(AddKey)=="Mouse 3"&&Keybinds.Describe(MoveDown)=="Unbound"&&Keybinds.Describe(PlayPause)=="Unbound"&&Keybinds.Describe(KeyAction.Save)=="Ctrl+S"&&Keybinds.Describe(MoveUp)=="Space"&&Keybinds.Validate(Keybinds.Snapshot()) is null
   &&olderWarning is { } ow&&ow.Contains("Add / replace key is not in keybinds.json and its default K is already used for Info panel, so it only has Mouse 3.",StringComparison.Ordinal)&&ow.Contains("Move down",StringComparison.Ordinal)&&ow.Contains("Play / pause replay",StringComparison.Ordinal)&&ow.Contains("it is unbound",StringComparison.Ordinal)&&!ow.Contains("Move up",StringComparison.Ordinal),
   "A file missing actions loads with its own bindings kept; missing actions get their defaults minus any the file uses (Add key keeps Mouse 3, Move down is unbound because the file gives Ctrl to Move faster, Play / pause is unbound) and LoadWarning names each one");
  Keybinds.Save();var olderSaved=Keybinds.Snapshot();Keybinds.Load();Require(Keybinds.LoadWarning is null&&Enum.GetValues<KeyAction>().All(a=>Keybinds.Get(a).SequenceEqual(olderSaved[a]))&&Directory.GetFiles(older,"*.invalid").Length==0,"Saving that state lists every action, so the next load has nothing to note");
  // ---- the window, off-screen
  var dialogStore=Path.Combine(root,"store-dialog");Keybinds.StorageFolder=dialogStore;Keybinds.Load();
  var owner=new Window{Width=320,Height=200,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Background=Brushes.Black,Title="keybinds owner"};owner.Show();
  try
  {
   // Placement helpers: a window hanging off the work area is pulled back in (also on a monitor right of the primary); the owner's monitor
   // work area is what Win32 reports for it (on a one-monitor desktop: the primary work area).
   Require(KeybindsDialog.ClampInto(new Rect(0,0,1920,1040),new Rect(1500,900,1060,800))==new Point(860,240)&&KeybindsDialog.ClampInto(new Rect(0,0,1920,1040),new Rect(100,50,1060,800))==new Point(100,50)
    &&KeybindsDialog.ClampInto(new Rect(1920,0,1280,680),new Rect(3000,-50,1000,600))==new Point(2200,0)&&KeybindsDialog.ClampInto(new Rect(0,0,800,500),new Rect(300,300,1060,700))==new Point(0,0),"ClampInto keeps the window inside the work area (top-left wins when it is bigger)");
   var monitorArea=KeybindsDialog.MonitorWorkArea(owner);var oneMonitor=SystemParameters.VirtualScreenWidth==SystemParameters.PrimaryScreenWidth&&SystemParameters.VirtualScreenHeight==SystemParameters.PrimaryScreenHeight;
   stats["OwnerMonitorWorkArea"]=monitorArea?.ToString(System.Globalization.CultureInfo.InvariantCulture);stats["OneMonitor"]=oneMonitor;
   Require(monitorArea is { } ma&&ma.Width>0&&ma.Height>0&&(!oneMonitor||Math.Abs(ma.X-SystemParameters.WorkArea.X)<1&&Math.Abs(ma.Y-SystemParameters.WorkArea.Y)<1&&Math.Abs(ma.Width-SystemParameters.WorkArea.Width)<1&&Math.Abs(ma.Height-SystemParameters.WorkArea.Height)<1),
    $"MonitorWorkArea reads the owner's monitor work area in DIP ({monitorArea?.ToString(System.Globalization.CultureInfo.InvariantCulture)}{(oneMonitor?" = the primary work area on this one-monitor desktop":"")})");
   var dialog=new KeybindsDialog(owner);dialog.Show();
   Require(dialog.Left>=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth&&dialog.Title=="Controls & keybinds","The window opens off-screen under MVM_OFFSCREEN=1 (titled Controls & keybinds)");
   var png=Path.Combine(root,"keybinds-dialog.png");await Capture(dialog,png);images.Add(png);stats["DialogSize"]=$"{dialog.ActualWidth:0}x{dialog.ActualHeight:0}";
   Require(dialog.CanSave&&!dialog.IsRecording&&dialog.StatusText.StartsWith("No conflicts",StringComparison.Ordinal),"Opens with the live bindings, no conflicts and Save available");
   var scroller=(ScrollViewer)dialog.FindName("KeybindsScroll");var content=(UIElement)dialog.Content;stats["WorkArea"]=$"{SystemParameters.WorkArea.Width:0}x{SystemParameters.WorkArea.Height:0}";
   var initialHeight=dialog.ActualHeight;var initialTop=dialog.Top;stats["DefaultScrollbar"]=scroller.ComputedVerticalScrollBarVisibility.ToString();
   Require(dialog.SizeToContent==SizeToContent.Manual&&dialog.ActualHeight<=SystemParameters.WorkArea.Height&&(scroller.ComputedVerticalScrollBarVisibility!=Visibility.Visible||dialog.ActualHeight>=dialog.MaxHeight-1),$"The window fits the work area and only scrolls when it is at its maximum height; its height is fixed after the first layout ({dialog.ActualWidth:0}x{dialog.ActualHeight:0} on {SystemParameters.WorkArea.Height:0} px, scrollbar {scroller.ComputedVerticalScrollBarVisibility})");
   double X(string name)=>((FrameworkElement)dialog.FindName(name)).TranslatePoint(new Point(0,0),content).X;double W(string name)=>((FrameworkElement)dialog.FindName(name)).ActualWidth;
   var xs=new[]{X("Chip_MoveForward_0"),X("Chip_Render_0"),X("Reset_Render"),W("Chip_Render_0")};var maxHeight=dialog.MaxHeight;dialog.MaxHeight=600;await Task.Delay(150);content.UpdateLayout();
   var scrolled=new[]{X("Chip_MoveForward_0"),X("Chip_Render_0"),X("Reset_Render"),W("Chip_Render_0")};stats["ColumnXBeforeAfterScrollbar"]=new{Before=xs,After=scrolled};
   Require(scroller.ComputedVerticalScrollBarVisibility==Visibility.Visible&&xs.Zip(scrolled).All(p=>Math.Abs(p.First-p.Second)<=1.01),"When the window has to scroll, the scrollbar takes the gutter and the columns don't move (chip x within 1 px)");
   png=Path.Combine(root,"keybinds-dialog-scroll.png");await Capture(dialog,png);images.Add(png);dialog.MaxHeight=maxHeight;dialog.Height=initialHeight;await Task.Delay(150);content.UpdateLayout();
   Click(dialog,"Chip_SeekBack_0");Require(dialog.IsRecording&&dialog.RecordingSlot==(SeekBack,0)&&!dialog.CanSave&&dialog.StatusText.StartsWith("Recording Seek back 1 s",StringComparison.Ordinal),"Clicking a chip records into it (Save waits)");
   png=Path.Combine(root,"keybinds-dialog-recording.png");await Capture(dialog,png);images.Add(png);
   dialog.Press(Key.LeftCtrl,ModifierKeys.Control);Require(dialog.IsRecording&&dialog.StatusText.Contains("Release Ctrl",StringComparison.Ordinal),"Holding Ctrl while recording waits for a key (or release for Ctrl alone)");
   dialog.Press(Key.S,ModifierKeys.Control);
   Require(!dialog.IsRecording&&dialog.Draft[SeekBack].SequenceEqual([B("S",true)])&&dialog.ChipConflict(SeekBack,0)&&dialog.ChipConflict(KeyAction.Save,0)&&dialog.NoteFor(SeekBack)==dialog.NoteFor(KeyAction.Save)&&dialog.NoteFor(SeekBack)=="Ctrl+S is assigned to both Seek back 1 s and Save project. Choose a different binding or clear one."&&!dialog.CanSave&&Keybinds.Describe(SeekBack)=="Comma","Ctrl+S on Seek back shows the conflict inline on both rows, blocks Save and changes nothing yet");
   png=Path.Combine(root,"keybinds-dialog-conflict.png");await Capture(dialog,png);images.Add(png);stats["ConflictDialogSize"]=$"{dialog.ActualWidth:0}x{dialog.ActualHeight:0}, scrollbar {scroller.ComputedVerticalScrollBarVisibility}";
   Require(Math.Abs(dialog.ActualHeight-initialHeight)<.5&&Math.Abs(dialog.Top-initialTop)<.5,$"Conflict notes don't grow the window or move its footer: they scroll inside the fixed height ({initialHeight:0} -> {dialog.ActualHeight:0} px, top {initialTop:0} -> {dialog.Top:0}, Height {dialog.Height:0}, {dialog.SizeToContent})");
   Click(dialog,"Chip_SeekBack_0");dialog.Press(Key.Escape,ModifierKeys.None);Require(!dialog.IsRecording&&dialog.Draft[SeekBack].SequenceEqual([B("S",true)])&&dialog.StatusText.Contains("Cancelled",StringComparison.Ordinal),"Esc cancels recording and keeps the binding");
   Click(dialog,"Chip_SeekBack_0");dialog.Press(Key.Back,ModifierKeys.None);Require(dialog.Draft[SeekBack].Count==0&&dialog.CanSave&&dialog.NoteFor(SeekBack) is null&&dialog.NoteFor(KeyAction.Save) is null,"Backspace clears the binding and the conflict goes away");
   Click(dialog,"Chip_SeekBack_0");dialog.PressMouse(MouseButton.Right,ModifierKeys.None);Require(!dialog.IsRecording&&dialog.Draft[SeekBack].Count==0&&dialog.StatusText.Contains("reserved",StringComparison.Ordinal),"Right click while recording cancels: it can't be bound");
   Click(dialog,"Chip_SeekBack_0");dialog.PressMouse(MouseButton.XButton1,ModifierKeys.None);Require(dialog.Draft[SeekBack].SequenceEqual([B("XButton1")])&&dialog.CanSave,"Mouse 4 records as a binding");
   Click(dialog,"Chip_MoveUp_1");dialog.Press(Key.LeftAlt,ModifierKeys.Alt);dialog.Release(Key.LeftAlt);
   Require(dialog.Draft[MoveUp].SequenceEqual([B("Space"),B("Alt")])&&dialog.ChipConflict(MoveUp,1)&&dialog.ChipConflict(MoveSlow,0)&&!dialog.CanSave,"Releasing Alt alone records a modifier-only binding (conflict with Move slower shown)");
   Click(dialog,"Reset_MoveUp");Require(dialog.Draft[MoveUp].SequenceEqual(Keybinds.Defaults[MoveUp])&&dialog.CanSave,"The row's reset button restores that action's default");
   var tipDefault=dialog.TipText;stats["TipDefault"]=tipDefault;
   Require(dialog.HintFor(MoveDown)=="Ctrl alone: while flying"&&dialog.HintFor(MoveForward) is null&&tipDefault.Contains("Ctrl, Alt and Shift on their own steer",StringComparison.Ordinal)&&tipDefault.Contains("Ctrl+S is Save project",StringComparison.Ordinal),"By default the Move down row and the fly-look tip name Ctrl / Alt / Shift alone");
   Click(dialog,"Chip_MoveDown_0");dialog.Press(Key.Back,ModifierKeys.None);var tipNoCtrl=dialog.TipText;stats["TipWithoutCtrl"]=tipNoCtrl;
   Require(dialog.Draft[MoveDown].Count==0&&dialog.HintFor(MoveDown) is null&&dialog.DetailFor(MoveDown)=="Straight down in the world."&&tipNoCtrl.Contains("Alt and Shift on their own",StringComparison.Ordinal)&&!tipNoCtrl.Contains("Ctrl,",StringComparison.Ordinal)&&!tipNoCtrl.Contains("Ctrl+S ",StringComparison.Ordinal)&&tipNoCtrl.Contains("Shift+Backspace is Return camera to path",StringComparison.Ordinal),"With Ctrl cleared from Move down, its hint and the tip stop claiming Ctrl steers");
   png=Path.Combine(root,"keybinds-dialog-hints-follow.png");await Capture(dialog,png);images.Add(png);
   Click(dialog,"Reset_MoveDown");Require(dialog.HintFor(MoveDown)=="Ctrl alone: while flying"&&dialog.TipText==tipDefault,"Resetting the row brings the hint and tip back");
   Click(dialog,"Chip_Stop_0");dialog.Press(Key.Back,ModifierKeys.None);Click(dialog,"Chip_Info_1");var emptyStatus=dialog.StatusText;dialog.Press(Key.Back,ModifierKeys.None);
   Require(dialog.Draft[Stop].Count==0&&dialog.Draft[Info].SequenceEqual([B("I"),B("Back")])&&!dialog.IsRecording&&dialog.CanSave&&emptyStatus.Contains("Backspace binds Backspace here",StringComparison.Ordinal),"Backspace clears a filled binding; on an empty one it records Backspace itself (moved from Stop to Info)");
   Click(dialog,"Reset_Info");Click(dialog,"Reset_Stop");Require(dialog.Draft[Info].SequenceEqual(Keybinds.Defaults[Info])&&dialog.Draft[Stop].SequenceEqual(Keybinds.Defaults[Stop])&&dialog.CanSave,"Row resets put Info and Return camera to path back");
   // The window's own routed input handlers (modifiers come from the real keyboard state, so only the input name is compared).
   Click(dialog,"Chip_Info_1");RoutedKey(dialog,Key.J);Require(!dialog.IsRecording&&dialog.Draft[Info].Count==2&&dialog.Draft[Info][1].Input=="J","A routed PreviewKeyDown (J) reaches the recorder");
   Click(dialog,"Chip_Info_1");RoutedMouse(dialog,MouseButton.Middle);
   Require(!dialog.IsRecording&&dialog.Draft[Info][1].Input=="MiddleMouse"&&(dialog.Draft[Info][1].HasModifiers||dialog.ChipConflict(Info,1)&&dialog.ChipConflict(AddKey,0)),"A routed PreviewMouseDown (Middle) records Mouse 3 (and flags the clash with Add / replace key)");
   Click(dialog,"Reset_Info");Click(dialog,"Chip_Info_0");RoutedMouse(dialog,MouseButton.Left);Require(!dialog.IsRecording&&dialog.Draft[Info].SequenceEqual(Keybinds.Defaults[Info]),"A routed left click elsewhere cancels recording without binding it");
   Click(dialog,"Chip_Info_0");dialog.Press(Key.RightShift,ModifierKeys.Shift);dialog.Release(Key.RightShift);
   Require(dialog.NoteFor(Info)?.Contains("only drives camera movement",StringComparison.Ordinal)==true&&!dialog.CanSave,"Shift alone on a command is flagged inline (modifiers alone only steer the camera)");
   Click(dialog,"Reset_Info");Click(dialog,"Chip_RenderStill_1");dialog.Press(Key.O,ModifierKeys.Control|ModifierKeys.Shift);Require(dialog.Draft[RenderStill].SequenceEqual([B("F12",true),B("O",true,false,true)]),"A second binding with two modifiers (Ctrl+Shift+O) records into the secondary chip");
   ((Slider)dialog.FindName("FlySpeed")).Value=Math.Log10(1500);((Slider)dialog.FindName("LookSensitivity")).Value=Math.Log10(.5);
   Require(dialog.DraftFlySpeed==1500&&dialog.DraftLook==.5&&dialog.StatusText.StartsWith("Unsaved changes",StringComparison.Ordinal),"Fly speed and look sensitivity sliders set the draft (unsaved changes shown)");
   png=Path.Combine(root,"keybinds-dialog-edited.png");await Capture(dialog,png);images.Add(png);
   Require(!File.Exists(Keybinds.FilePath)&&Keybinds.Describe(SeekBack)=="Comma","Nothing is applied or written before Save");
   Click(dialog,"SaveKeybinds");
   Require(dialog.Saved&&!dialog.IsVisible&&Keybinds.Describe(SeekBack)=="Mouse 4"&&Keybinds.Describe(RenderStill)=="Ctrl+F12 / Ctrl+Shift+O"&&Keybinds.FlySpeedCmS==1500&&Keybinds.LookSensitivity==.5&&File.Exists(Keybinds.FilePath),"Save applies the draft, writes keybinds.json and closes");
   Keybinds.ResetDefaults();Keybinds.Load();Require(Keybinds.Describe(SeekBack)=="Mouse 4"&&Keybinds.FlySpeedCmS==1500,"The dialog's save reloads from disk");
   var second=new KeybindsDialog(owner);second.Show();
   Click(second,"RestoreDefaults");png=Path.Combine(root,"keybinds-dialog-restore-confirm.png");await Capture(second,png);images.Add(png);
   Require(((FrameworkElement)second.FindName("ConfirmRestore")).IsVisible&&second.Draft[SeekBack].SequenceEqual([B("XButton1")]),"Restore defaults asks first (inline) and changes nothing yet");
   RoutedKey(second,Key.Escape);Require(second.IsVisible&&!second.ConfirmOpen&&second.Draft[SeekBack].SequenceEqual([B("XButton1")])&&((FrameworkElement)second.FindName("RestoreDefaults")).IsVisible,"Esc on the restore confirmation only closes the confirmation (the window and its draft stay)");
   Click(second,"RestoreDefaults");
   Click(second,"ConfirmRestore");Require(Enum.GetValues<KeyAction>().All(a=>second.Draft[a].SequenceEqual(Keybinds.Defaults[a]))&&second.DraftFlySpeed==600&&second.DraftLook==.6&&second.CanSave,"Confirmed restore puts every default (and 600 cm/s, 0.6×) in the draft");
   Click(second,"CancelKeybinds");Require(!second.IsVisible&&Keybinds.Describe(SeekBack)=="Mouse 4"&&Keybinds.FlySpeedCmS==1500,"Cancel discards the draft");
   // keybinds.json can't be written (it is a folder): Save is all or nothing.
   var blocked=Path.Combine(root,"store-unwritable");Directory.CreateDirectory(Path.Combine(blocked,"keybinds.json"));Keybinds.StorageFolder=blocked;Keybinds.Load();
   var failing=new KeybindsDialog(owner);failing.Show();Click(failing,"Chip_SeekBack_0");failing.PressMouse(MouseButton.XButton1,ModifierKeys.None);((Slider)failing.FindName("FlySpeed")).Value=Math.Log10(2000);
   Click(failing,"SaveKeybinds");png=Path.Combine(root,"keybinds-dialog-write-failed.png");await Capture(failing,png);images.Add(png);stats["WriteFailedStatus"]=failing.StatusText;
   Require(failing.IsVisible&&!failing.Saved&&failing.StatusText.Contains("could not be written",StringComparison.Ordinal)&&failing.StatusText.Contains("Your controls were not changed",StringComparison.Ordinal)&&Keybinds.Describe(SeekBack)=="Comma"&&Keybinds.FlySpeedCmS==600&&failing.Draft[SeekBack].SequenceEqual([B("XButton1")])&&failing.DraftFlySpeed==2000&&Directory.GetFiles(blocked).Length==0,
    "When keybinds.json can't be written, Save rolls the live controls back, keeps the draft and the window open, says why and leaves no temp file");
   Click(failing,"CancelKeybinds");Require(!failing.IsVisible&&Keybinds.Describe(SeekBack)=="Comma"&&Keybinds.FlySpeedCmS==600,"Cancel after a failed write leaves the controls exactly as they were");
   var modalFailing=new KeybindsDialog(owner);_=modalFailing.Dispatcher.BeginInvoke(()=>{Click(modalFailing,"Chip_SeekBack_0");modalFailing.PressMouse(MouseButton.XButton1,ModifierKeys.None);Click(modalFailing,"SaveKeybinds");Click(modalFailing,"CancelKeybinds");},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
   Require(modalFailing.ShowDialog()==false&&Keybinds.Describe(SeekBack)=="Comma","Shown modally, a failed write then Cancel returns false and the live controls did not change");
   Keybinds.StorageFolder=Path.Combine(root,"store-invalid-0");File.WriteAllText(Keybinds.FilePath,"[1,2,3]");Keybinds.Load();
   var third=new KeybindsDialog(owner);third.Show();png=Path.Combine(root,"keybinds-dialog-load-warning.png");await Capture(third,png);images.Add(png);
   Require(third.FindName("KeybindsLoadWarning") is FrameworkElement {IsVisible:true},"The window shows the load warning when keybinds.json had to be set aside");
   RoutedKey(third,Key.Escape);Require(!third.IsVisible,"Esc (not recording) closes the window like Cancel");
   // Modal use (what F1 does): ShowDialog returns true after Save and false after Cancel.
   bool? Modal(string button){var modal=new KeybindsDialog(owner);_=modal.Dispatcher.BeginInvoke(()=>Click(modal,button),System.Windows.Threading.DispatcherPriority.ApplicationIdle);return modal.ShowDialog();}
   Keybinds.StorageFolder=Path.Combine(root,"store-modal");Keybinds.Load();var modalSaved=Modal("SaveKeybinds");var modalCancelled=Modal("CancelKeybinds");
   Require(modalSaved==true&&modalCancelled==false&&File.Exists(Keybinds.FilePath),"Shown modally, Save returns true (and writes keybinds.json) and Cancel returns false");
   // Smaller work areas (sized from the owner's monitor; injected here): 1920x1200 at 200 % = 960x576 DIP gets one column, 1280x720 at
   // 125 % = 1024x538 DIP keeps two columns but is shorter than the old 560 px floor. Both fit, scroll inside and keep the footer visible.
   var layouts=new List<object>();
   foreach(var (label,work,file) in new[]{("1920x1200 at 200 %",new Rect(0,0,960,576),"keybinds-dialog-narrow.png"),("1280x720 at 125 %",new Rect(0,0,1024,537.6),"keybinds-dialog-short.png")})
   {
    KeybindsDialog small;KeybindsDialog.WorkAreaForChecks=work;try{small=new KeybindsDialog(owner);}finally{KeybindsDialog.WorkAreaForChecks=null;}
    small.Show();await Task.Delay(150);var c=(FrameworkElement)small.Content;c.UpdateLayout();var sv=(ScrollViewer)small.FindName("KeybindsScroll");
    FrameworkElement E(string n)=>(FrameworkElement)small.FindName(n);Rect In(string n,Visual to)=>E(n).TransformToVisual(to).TransformBounds(new Rect(0,0,E(n).ActualWidth,E(n).ActualHeight));
    var oneColumnLaidOut=Math.Abs(In("Chip_MoveForward_0",c).X-In("Chip_Render_0",c).X)<1;var footerFits=In("SaveKeybinds",c).Right<=c.ActualWidth+.5&&In("SaveKeybinds",c).Bottom<=c.ActualHeight+.5;
    var rowsFit=new[]{"Reset_RollLeft","Reset_Render","Chip_RenderStill_1"}.All(n=>In(n,sv).Right<=sv.ViewportWidth+.5);
    var reachable=new[]{"Chip_RenderStill_1","LookSensitivity","Chip_LookDown_1","Chip_MoveForward_0"}.All(n=>{E(n).BringIntoView();c.UpdateLayout();var r=In(n,sv);return r.Top>=-.5&&r.Bottom<=sv.ViewportHeight+.5;});
    sv.ScrollToHome();c.UpdateLayout();png=Path.Combine(root,file);await Capture(small,png);images.Add(png);
    Click(small,"RestoreDefaults");c.UpdateLayout();var confirmFits=In("KeepBindings",c).Right<=c.ActualWidth+.5&&In("KeepBindings",c).Right<=In("CancelKeybinds",c).Left+.5&&In("SaveKeybinds",c).Right<=c.ActualWidth+.5;
    if(small.OneColumn){png=Path.Combine(root,"keybinds-dialog-narrow-confirm.png");await Capture(small,png);images.Add(png);}
    layouts.Add(new{WorkArea=label,Dip=$"{work.Width:0.#}x{work.Height:0.#}",Window=$"{small.ActualWidth:0}x{small.ActualHeight:0}",small.OneColumn,Scrollbar=sv.ComputedVerticalScrollBarVisibility.ToString(),FooterFits=footerFits,RowsFit=rowsFit,AllRowsReachable=reachable,ConfirmFits=confirmFits});
    Require(small.ActualWidth<=work.Width-24+.5&&small.ActualHeight<=work.Height-24+.5&&small.OneColumn==(work.Width-24<960)&&oneColumnLaidOut==small.OneColumn&&sv.ComputedVerticalScrollBarVisibility==Visibility.Visible&&footerFits&&rowsFit&&reachable&&confirmFits,
     $"On a {label} work area ({work.Width:0.#}x{work.Height:0.#} DIP) the window is {small.ActualWidth:0}x{small.ActualHeight:0} ({(small.OneColumn?"one column":"two columns")}): it fits, every row scrolls into view, chips and footer (also with the restore confirmation) stay inside");
    Click(small,"CancelKeybinds");
   }
   stats["SmallWorkAreas"]=layouts;
  }
  finally{owner.Close();}
  Require(Fingerprint(userFile)==userBefore,"The user's own %LOCALAPPDATA% keybinds.json was not changed by these checks");
  stats["Images"]=images.Select(Path.GetFileName).ToArray();stats["UserFileExisted"]=userBefore is not null;
  File.WriteAllText(Path.Combine(root,"keybinds-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,Scope="Keybind model, JSON store and the Controls & keybinds window, off-screen. The window is driven through its own chips/buttons and the recorder's key/mouse entry points with explicit modifiers; physical keyboard/mouse input and the integration into the viewer are not tested here."},new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
 }
}
