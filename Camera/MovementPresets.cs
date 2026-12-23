using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ValorantMvm;

// A movement preset contains authored POV motion, not viewmodel framing, the global POV bypass or free-camera navigation preferences.
internal sealed record MovementPresetValues(SmoothViewSettings Smooth,PovFeelSettings Feel);

internal static class MovementPresets
{
 internal const string Format="mvm-movement-preset";internal const int Version=1,MaxBytes=64*1024;
 const string BuiltInPrefix="Built-in / ";
 internal static string Folder=>Path.Combine(LookPresets.Folder,"movement");
 internal static readonly int[] FeelIndices=[..Enumerable.Range(0,PovFeelSettings.VFov)];
 static readonly Dictionary<string,int> FeelFields=FeelIndices.ToDictionary(i=>PovFeelSettings.Parameters[i].Name,i=>i,StringComparer.Ordinal);
 static readonly Dictionary<string,(MovementPresetValues Values,string Description)> BuiltIns=Build();
 static Dictionary<string,(MovementPresetValues,string)> Build()
 {
  static PovFeelSettings Feel(params (string Name,double Value)[] values){var s=PovFeelSettings.Default;foreach(var (name,value) in values)s=s.With(name,value);return s;}
  return new(StringComparer.Ordinal)
  {
   [BuiltInPrefix+"Native"]=(new(SmoothViewSettings.Default,PovFeelSettings.Default),"Recorded movement with authored smoothing, handheld motion and bob turned off."),
   [BuiltInPrefix+"Clean stabilized"]=(new(new(true,.65,.85,0,true),Feel(("Recoil.ViewKick",.8))),"Steady recorded aim with restrained camera kick. No added handheld motion or bob."),
   [BuiltInPrefix+"Subtle handheld"]=(new(new(true,.72,.45,.4,true),Feel(("Handheld.Amount",.12),("Handheld.Frequency",.42),("Handheld.Rotation",.65),("Bob.Walk.Amount",.12),("Bob.Look.Amount",.18),("Recoil.ExtraKick",.05),("Recoil.CameraShare",.15),("Recoil.Recovery",1.2))),"Gentle drift, light weapon sway and a small amount of strafe tilt."),
   [BuiltInPrefix+"Floaty cinematic"]=(new(new(true,.28,.92,1.2,true),Feel(("Handheld.Amount",.22),("Handheld.Frequency",.2),("Handheld.Rotation",.6),("Recoil.ViewKick",.65),("Recoil.ExtraKick",.08),("Recoil.CameraShare",.15),("Recoil.Recovery",.7),("Bob.Walk.Amount",.2),("Bob.Walk.Cadence",.8),("Bob.Look.Amount",.35),("Bob.Look.Response",2.5),("Bob.Look.Inertia",.55))),"Slow stabilized aim, broad low-frequency drift and softer weapon recovery."),
   [BuiltInPrefix+"Dynamic action"]=(new(new(true,.8,.35,2.2,true),Feel(("Handheld.Amount",.28),("Handheld.Frequency",.9),("Handheld.Rotation",.8),("Recoil.ViewKick",1.1),("Recoil.ViewmodelKick",1.15),("Recoil.ExtraKick",.25),("Recoil.CameraShare",.3),("Recoil.Recovery",1.5),("Bob.Walk.Amount",.45),("Bob.Walk.Tilt",1.15),("Bob.Look.Amount",.4),("Bob.Look.Response",5.5),("Bob.Look.Inertia",.45))),"Responsive aim with stronger strafe tilt, movement bob and a snappy authored kick."),
   [BuiltInPrefix+"Bodycam"]=(new(new(true,.86,.25,1.8,true),Feel(("Handheld.Amount",.75),("Handheld.Frequency",1.35),("Handheld.Rotation",.65),("Handheld.WeaponFollows",0),("Recoil.ViewKick",.8),("Recoil.ViewmodelKick",1),("Recoil.ExtraKick",.06),("Recoil.CameraShare",.35),("Recoil.Recovery",1.3),("Bob.Walk.Amount",.6),("Bob.Walk.Sway",.8),("Bob.Walk.Tilt",.85),("Bob.Look.Amount",.35),("Bob.Look.Response",6),("Bob.Look.Inertia",.45))),"Wearable-camera style: responsive aim, brisk handheld sway, light strafe roll and a weapon that moves independently. Pair with the Bodycam look.")
  };
 }
 internal static bool IsBuiltIn(string name)=>BuiltIns.ContainsKey(name);
 internal static string DisplayName(string name)=>IsBuiltIn(name)?name[BuiltInPrefix.Length..]:name;
 internal static string? Description(string name)=>BuiltIns.TryGetValue(name,out var b)?b.Description:null;
 internal static MovementPresetValues Capture(SmoothViewSettings smooth,PovFeelSettings feel)
 {
  SmoothViewSettings.Validate(smooth.Tightness,smooth.Stabilization,smooth.StrafeTiltDeg);var onlyMotion=PovFeelSettings.Default;
  foreach(var i in FeelIndices)onlyMotion=onlyMotion.With(i,feel[i]);return new(smooth,onlyMotion);
 }
 // The global bypass also gates viewmodel framing, so keep it and every framing channel from the current project.
 internal static MovementPresetValues Apply(MovementPresetValues current,MovementPresetValues preset)
 {
  var valid=Capture(preset.Smooth,preset.Feel);var feel=current.Feel;foreach(var i in FeelIndices)feel=feel.With(i,valid.Feel[i]);return new(valid.Smooth,feel);
 }
 internal static bool Same(MovementPresetValues a,MovementPresetValues b)=>a.Smooth==b.Smooth&&FeelIndices.All(i=>a.Feel[i]==b.Feel[i]);
 internal static IReadOnlyList<string> List()=>!Directory.Exists(Folder)?[]:[..Directory.EnumerateFiles(Folder,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(n=>LookPresets.NameProblem(n) is null).Order(StringComparer.OrdinalIgnoreCase)];
 internal static IReadOnlyList<string> Catalog()=>[..BuiltIns.Keys,..List()];
 internal static bool Exists(string name)=>IsBuiltIn(name)||LookPresets.NameProblem(name) is null&&List().Contains(name,StringComparer.OrdinalIgnoreCase);
 static string PathFor(string name){if(LookPresets.NameProblem(name) is { } problem)throw new InvalidDataException(problem);return Path.Combine(Folder,name+".json");}
 static void RefuseLinks(string path)
 {
  for(var d=new DirectoryInfo(Path.GetDirectoryName(path)!);d is not null;d=d.Parent)if(LinkPaths.IsLink(d.FullName))throw new InvalidDataException("Presets are not read or written through a linked folder: "+d.FullName);
  if(LinkPaths.IsLink(path))throw new InvalidDataException("A preset file is a link: "+path);
 }
 static void WriteAtomic(string path,byte[] bytes,bool overwrite)
 {
  RefuseLinks(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";
  try{File.WriteAllBytes(temporary,bytes);File.Move(temporary,path,overwrite);}finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
 internal static byte[] Serialize(string name,MovementPresetValues current)
 {
  if(LookPresets.NameProblem(name) is { } problem)throw new InvalidDataException(problem);var s=Capture(current.Smooth,current.Feel);var values=new Dictionary<string,object?>
  { ["Smooth.Enabled"]=s.Smooth.Enabled,["Smooth.Tightness"]=s.Smooth.Tightness,["Smooth.Stabilization"]=s.Smooth.Stabilization,["Smooth.StrafeTiltDeg"]=s.Smooth.StrafeTiltDeg,["Smooth.TrueAimCrosshair"]=s.Smooth.TrueAimCrosshair };
  foreach(var i in FeelIndices)values[PovFeelSettings.Parameters[i].Name]=s.Feel[i];
  return JsonSerializer.SerializeToUtf8Bytes(new{Format,Version,Kind="movement",Name=name,Values=values},new JsonSerializerOptions{WriteIndented=true});
 }
 internal static MovementPresetValues Parse(string name,byte[] bytes)
 {
  if(bytes.Length>MaxBytes)throw new InvalidDataException("A movement preset file is larger than 64 KiB.");JsonDocument parsed;
  try{parsed=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=4});}catch(JsonException error){throw new InvalidDataException("The movement preset is not valid JSON: "+error.Message,error);}
  using var doc=parsed;var root=doc.RootElement;if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("A movement preset is a JSON object.");
  var keys=root.EnumerateObject().Select(p=>p.Name).ToArray();if(!keys.Order(StringComparer.Ordinal).SequenceEqual(new[]{"Format","Kind","Name","Values","Version"}))throw new InvalidDataException("A movement preset has exactly Format, Version, Kind, Name and Values.");
  if(root.GetProperty("Format").ValueKind!=JsonValueKind.String||root.GetProperty("Format").GetString()!=Format)throw new InvalidDataException("Not a Valorant Director movement preset.");
  if(root.GetProperty("Version").ValueKind!=JsonValueKind.Number||!root.GetProperty("Version").TryGetInt32(out var version)||version!=Version)throw new InvalidDataException("Unsupported movement preset version.");
  if(root.GetProperty("Kind").ValueKind!=JsonValueKind.String||root.GetProperty("Kind").GetString()!="movement")throw new InvalidDataException("This is not a movement preset.");
  if(root.GetProperty("Name").ValueKind!=JsonValueKind.String||root.GetProperty("Name").GetString()!=name)throw new InvalidDataException("The movement preset's name does not match its file.");
  var fields=root.GetProperty("Values");if(fields.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Movement preset Values must be an object.");
  var smooth=SmoothViewSettings.Default;var feel=PovFeelSettings.Default;var seen=new HashSet<string>(StringComparer.Ordinal);
  foreach(var p in fields.EnumerateObject())
  {
   if(!seen.Add(p.Name))throw new InvalidDataException("The movement preset repeats "+p.Name+".");
   bool Boolean(){if(p.Value.ValueKind is not(JsonValueKind.True or JsonValueKind.False))throw new InvalidDataException(p.Name+" must be true or false.");return p.Value.GetBoolean();}
   double Number(){if(p.Value.ValueKind!=JsonValueKind.Number||!p.Value.TryGetDouble(out var value)||!double.IsFinite(value))throw new InvalidDataException(p.Name+" must be a finite number.");return value;}
   switch(p.Name)
   {
    case "Smooth.Enabled":smooth=smooth with{Enabled=Boolean()};break;
    case "Smooth.Tightness":smooth=smooth with{Tightness=Number()};break;
    case "Smooth.Stabilization":smooth=smooth with{Stabilization=Number()};break;
    case "Smooth.StrafeTiltDeg":smooth=smooth with{StrafeTiltDeg=Number()};break;
    case "Smooth.TrueAimCrosshair":smooth=smooth with{TrueAimCrosshair=Boolean()};break;
    default:if(!FeelFields.TryGetValue(p.Name,out var index))throw new InvalidDataException(p.Name+" is not part of a movement preset.");feel=feel.With(index,Number());break;
   }
  }
  return Capture(smooth,feel);
 }
 internal static MovementPresetValues Load(string name)
 {
  if(BuiltIns.TryGetValue(name,out var b))return b.Values;var path=PathFor(name);RefuseLinks(path);var info=new FileInfo(path);if(!info.Exists)throw new FileNotFoundException("Movement preset not found: "+name);if(info.Length>MaxBytes)throw new InvalidDataException("A movement preset file is larger than 64 KiB.");return Parse(name,File.ReadAllBytes(path));
 }
 internal static void Save(string name,MovementPresetValues values,bool overwrite)
 {
  if(IsBuiltIn(name))throw new InvalidDataException("Built-in presets cannot be changed. Save a new preset instead.");var path=PathFor(name);var existing=List().FirstOrDefault(n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase));
  if(existing is not null&&!overwrite)throw new InvalidDataException("A movement preset named “"+existing+"” already exists.");if(existing is not null&&existing!=name)throw new InvalidDataException("Rename “"+existing+"” to change its capitals.");WriteAtomic(path,Serialize(name,values),overwrite);
 }
 internal static void Rename(string from,string to)
 {
  if(IsBuiltIn(from)||IsBuiltIn(to))throw new InvalidDataException("Built-in presets cannot be renamed.");var values=Load(from);var source=PathFor(from);var target=PathFor(to);RefuseLinks(source);RefuseLinks(target);
  if(!string.Equals(from,to,StringComparison.OrdinalIgnoreCase)&&Exists(to))throw new InvalidDataException("A movement preset named “"+to+"” already exists.");var parked=source+"."+Guid.NewGuid().ToString("N")+".renaming";File.Move(source,parked);
  try{WriteAtomic(target,Serialize(to,values),false);}catch{File.Move(parked,source);throw;}File.Delete(parked);
 }
 internal static void Delete(string name)
 {
  if(IsBuiltIn(name))throw new InvalidDataException("Built-in presets cannot be deleted.");var path=PathFor(name);RefuseLinks(path);if(!File.Exists(path))throw new FileNotFoundException("Movement preset not found: "+name);File.Delete(path);
 }
}

internal sealed class MovementPresetBar:Grid
{
 readonly Func<MovementPresetValues> get;readonly Action<MovementPresetValues> apply;readonly Func<string,string,string?> prompt;readonly Func<string,bool> confirm;
 readonly ComboBox list;readonly TextBlock custom=new(){Text="Custom",IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,0,0),FontStyle=FontStyles.Italic};
 readonly TextBlock dot=new(){Text="●",FontSize=8,Margin=new(4,0,0,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Hidden,ToolTip="Changed since the preset was applied or saved"};
 readonly TextBlock description=new(){FontSize=11,Margin=new(0,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis,Visibility=Visibility.Collapsed};
 readonly ContextMenu menu=new();bool updating;string? active;
 public event Action<string>? Message;
 internal string? Active=>active;internal bool Modified=>dot.Visibility==Visibility.Visible;internal string Display=>active is null?"Custom":MovementPresets.DisplayName(active)+(Modified?" (modified)":"");internal IReadOnlyList<string> Names=>(IReadOnlyList<string>?)list.ItemsSource??[];
 internal MovementPresetBar(string name,Func<MovementPresetValues> get,Action<MovementPresetValues> apply,Func<string,string,string?> prompt,Func<string,bool>? confirm=null)
 {
  this.get=get;this.apply=apply;this.prompt=prompt;this.confirm=confirm??(_=>true);Name=name;
  RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});ColumnDefinitions.Add(new());ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  list=new ComboBox{Name=name+"List",Focusable=false,MinWidth=80,ToolTip="Movement presets for the Player camera",ItemTemplate=PresetLabels.Template(MovementPresets.DisplayName)};list.SelectionChanged+=(s,e)=>{if(!updating&&list.SelectedItem is string chosen)ApplyPreset(chosen);};
  custom.Foreground=Props.Muted;dot.Foreground=TimelineInk.B(0xFFE8A33D);Children.Add(list);Children.Add(custom);dot.HorizontalAlignment=HorizontalAlignment.Right;dot.Margin=new(0,0,24,0);dot.IsHitTestVisible=false;Children.Add(dot);
  var save=Props.Command("Save…",name+"Save",()=>Run(SaveNew),"Save the current Player camera motion as a new preset");save.Margin=new(4,0,0,0);save.Padding=new(8,2,8,2);save.FontSize=11.5;save.MinHeight=Props.RowHeight;SetColumn(save,2);Children.Add(save);
  Button? more=null;more=StudioChrome.Icon("","Movement preset options",()=>OpenMenu(more!),name+"Menu");more.Margin=new(2,0,0,0);SetColumn(more,3);Children.Add(more);
  description.Foreground=Props.Muted;SetRow(description,1);SetColumnSpan(description,4);Children.Add(description);Refresh();
 }
 void Say(string text)=>Message?.Invoke(text);
 void OpenMenu(Button anchor){BuildMenu();if(NativePlacement.Offscreen){OffscreenMenuOpens++;return;}menu.PlacementTarget=anchor;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;}
 internal ContextMenu MenuForChecks=>menu;internal int OffscreenMenuOpens{get;private set;}
 void BuildMenu()
 {
  menu.Items.Clear();MenuItem Item(string header,bool enabled,Action action){var m=new MenuItem{Header=header,IsEnabled=enabled};m.Click+=(s,e)=>Run(action);menu.Items.Add(m);return m;}
  var name=active;var user=name is not null&&!MovementPresets.IsBuiltIn(name)&&MovementPresets.Exists(name);
  Item("Save as new preset…",true,SaveNew);Item(user?$"Update “{name}”":"Update preset",user&&Modified,()=>SaveOver(name!));Item(user?$"Rename “{name}”…":"Rename…",user,()=>RenameActive(name!));Item(user?$"Delete “{name}”":"Delete",user,()=>DeleteActive(name!));
  Item("Reload selected preset",name is not null&&MovementPresets.Exists(name),()=>ApplyPreset(name!));
 }
 void Run(Action action){try{action();}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){Say("Movement preset not changed: "+error.Message);}Refresh();}
 void SaveNew(){var name=prompt("Save movement preset",active is null?"":MovementPresets.DisplayName(active)+" copy");if(name is null)return;SaveAsForChecks(name.Trim());}
 internal void SaveAsForChecks(string name){MovementPresets.Save(name,get(),false);active=name;Say($"Movement preset “{name}” saved.");Refresh();}
 internal void SaveOver(string name){MovementPresets.Save(name,get(),true);active=name;Say($"Movement preset “{name}” updated.");Refresh();}
 void RenameActive(string name){var to=prompt("Rename preset",name);if(to is null||to.Trim()==name)return;RenameForChecks(name,to.Trim());}
 internal void RenameForChecks(string from,string to){MovementPresets.Rename(from,to);if(active==from)active=to;Say($"Movement preset renamed to “{to}”.");Refresh();}
 void DeleteActive(string name){if(confirm($"Delete the movement preset “{name}”?"))DeleteForChecks(name);}
 internal void DeleteForChecks(string name){MovementPresets.Delete(name);if(active==name)active=null;Say($"Movement preset “{name}” deleted.");Refresh();}
 internal void ApplyPreset(string name)
 {
  try{var values=MovementPresets.Load(name);var merged=MovementPresets.Apply(get(),values);apply(merged);active=name;Say($"Movement preset “{MovementPresets.DisplayName(name)}” applied."+(merged.Feel.Enabled?"":" POV feel is bypassed; enable it to preview the added motion."));}
  catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){Say($"Movement preset “{name}” could not be loaded: "+error.Message);}Refresh();
 }
 internal void ForgetActive(){active=null;Refresh();}
 internal void Refresh()
 {
  updating=true;
  try
  {
   var names=MovementPresets.Catalog();if(active is not null&&!names.Contains(active))active=null;var current=get();
   if(active is null)foreach(var n in names){try{if(MovementPresets.Same(MovementPresets.Load(n),current)){active=n;break;}}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){}}
   var modified=false;if(active is not null){try{modified=!MovementPresets.Same(MovementPresets.Load(active),current);}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){active=null;}}
   if(!Names.SequenceEqual(names))list.ItemsSource=names;list.SelectedItem=active;custom.Visibility=active is null?Visibility.Visible:Visibility.Collapsed;dot.Visibility=modified?Visibility.Visible:Visibility.Hidden;
   description.Text=active is null?"":MovementPresets.Description(active)??"Your saved Player camera movement";list.ToolTip=description.Text.Length>0?description.Text:"Movement presets for the Player camera";
   list.ToolTip=active is null?"Choose movement for the Player camera":(MovementPresets.Description(active)??$"Movement preset “{active}”")+(modified?" Changed since applied or saved.":"");
  }
  catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){Say("Movement presets could not be read: "+error.Message);}
  finally{updating=false;}
 }
}
