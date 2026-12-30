using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ValorantMvm;

enum PresetKind{Look,Scene}

// Named Look and Scene presets: one strictly validated JSON file per preset in %LOCALAPPDATA%\VALORANT Movie Maker\presets\look|scene,
// and defaults.json naming the preset a new project starts with. A Look preset holds the colour, exposure, finish, lens flare and lens
// character (aperture, depth of field on/off) but never the shot's focus distance; a Scene preset holds sun, sky, fog and air. Off-screen
// checks get a per-process sandbox (or MVM_PRESETS_DIR), never the user's folder. Files that fail validation are refused, not repaired.
// Included presets are immutable app resources, loaded alongside user files without seeding or replacing any of them.
static class LookPresets
{
 internal const string Format="mvm-look-preset",DefaultsFormat="mvm-look-preset-defaults";internal const int Version=1,MaxBytes=64*1024,MaxNameLength=40;
 static string? folder;
 internal static string? LastNewProjectNote {get;set;}
 internal static string Folder{get=>folder??=DefaultFolder();set=>folder=Path.GetFullPath(value);}
 static string DefaultFolder()
 {
  if(Environment.GetEnvironmentVariable("MVM_PRESETS_DIR") is {Length:>0} custom)return Path.GetFullPath(custom);
  if(NativePlacement.Offscreen)return Path.Combine(Path.GetTempPath(),"VALORANT-MVM-checks","presets-"+Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
  return Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","presets");
 }
 internal static readonly string[] SceneFields=[nameof(CompositionSettings.Blood),nameof(CompositionSettings.BloodAmount),nameof(CompositionSettings.BloodHoldS),..CompositionSettings.BloodLookFields,nameof(CompositionSettings.LightningCue),nameof(CompositionSettings.ColourWave),nameof(CompositionSettings.ColourWaveMode),nameof(CompositionSettings.ColourWaveRest),nameof(CompositionSettings.ColourWaveSpeed),nameof(CompositionSettings.ColourWaveReachM),nameof(CompositionSettings.ColourWaveSoftnessM),nameof(CompositionSettings.ColourWaveHoldS),nameof(CompositionSettings.ColourWaveGlow),nameof(CompositionSettings.Flowers),nameof(CompositionSettings.FlowerSpecies),nameof(CompositionSettings.FlowerReachM),nameof(CompositionSettings.FlowerGrowSpeed),nameof(CompositionSettings.FlowerDensity),nameof(CompositionSettings.FlowerSize),nameof(CompositionSettings.FlowerHoldS),nameof(CompositionSettings.FlowerClimbWalls),nameof(CompositionSettings.FlowerSeed),nameof(CompositionSettings.CustomLighting),nameof(CompositionSettings.SunAzimuth),nameof(CompositionSettings.SunElevation),nameof(CompositionSettings.SunIntensity),nameof(CompositionSettings.SkyIntensity),nameof(CompositionSettings.SunWarmth),nameof(CompositionSettings.SunAngularSize),
  nameof(CompositionSettings.CustomFog),nameof(CompositionSettings.FogEnabled),nameof(CompositionSettings.FogDensity),nameof(CompositionSettings.FogHeightCm),nameof(CompositionSettings.FogHeightFalloff),nameof(CompositionSettings.FogStartCm),nameof(CompositionSettings.FogRed),nameof(CompositionSettings.FogGreen),nameof(CompositionSettings.FogBlue),
  nameof(CompositionSettings.BakedBounce),nameof(CompositionSettings.ShaftAmount),nameof(CompositionSettings.ShaftScatter),nameof(CompositionSettings.ShaftRangeM),nameof(CompositionSettings.DustAmount),nameof(CompositionSettings.DustSizeMm),nameof(CompositionSettings.DustRangeM),nameof(CompositionSettings.DustBrightness),nameof(CompositionSettings.DustMotion),nameof(CompositionSettings.DustSpeed),nameof(CompositionSettings.DustDirection),..CompositionSettings.AtmosphereFields];
 internal static readonly string[] LookFields=[nameof(CompositionSettings.ExposureEv),nameof(CompositionSettings.Temperature),nameof(CompositionSettings.Tint),nameof(CompositionSettings.Contrast),nameof(CompositionSettings.Saturation),nameof(CompositionSettings.Bloom),nameof(CompositionSettings.Vignette),nameof(CompositionSettings.LetterboxAspect),
  nameof(CompositionSettings.DepthOfField),nameof(CompositionSettings.ApertureFStop),nameof(CompositionSettings.BlurStrength),nameof(CompositionSettings.PaintBleached),nameof(CompositionSettings.PlayerOverlap),nameof(CompositionSettings.WhiteWorldAmount),nameof(CompositionSettings.WhiteWorldShadowDepthOffset),nameof(CompositionSettings.WhiteWorldReflectionAmount),nameof(CompositionSettings.WhiteWorldReflectionSoftness),..CompositionSettings.LookToolFields];
 // Per shot or per render, never part of a preset.
 internal static readonly string[] ShotFields=[nameof(CompositionSettings.AutoFocus),nameof(CompositionSettings.FocusDistanceCm),nameof(CompositionSettings.FocusTarget),nameof(CompositionSettings.FocusPull),nameof(CompositionSettings.PreviewEnabled),nameof(CompositionSettings.TracedPreview),nameof(CompositionSettings.PreviewSamples),nameof(CompositionSettings.AdaptiveSampling),nameof(CompositionSettings.NoiseThreshold),nameof(CompositionSettings.MinimumSamples),nameof(CompositionSettings.LowNoiseSampling),nameof(CompositionSettings.LiveMotionBlur)];
 internal static string[] Fields(PresetKind kind)=>kind==PresetKind.Look?LookFields:SceneFields;
 static readonly Dictionary<string,PropertyInfo> Properties=typeof(CompositionSettings).GetProperties().Where(p=>p.CanWrite).ToDictionary(p=>p.Name);
 internal static IReadOnlyCollection<string> AllFields=>Properties.Keys;
 static string KindName(PresetKind kind)=>kind==PresetKind.Look?"look":"scene";
 internal static string KindFolder(PresetKind kind)=>Path.Combine(Folder,KindName(kind));
 static readonly string[] Reserved=["CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"];
 internal static string? NameProblem(string? name)
 {
  if(string.IsNullOrWhiteSpace(name))return "Enter a preset name.";if(name!=name.Trim())return "A preset name cannot start or end with a space.";if(name.Length>MaxNameLength)return $"Use at most {MaxNameLength} characters.";
  if(name.Any(c=>!(char.IsLetterOrDigit(c)||c is ' ' or '-' or '_' or '(' or ')' or '&' or '+' or '\'' or ',' or '.')))return "Use letters, digits, spaces and - _ ( ) & + ' , . only.";
  if(name.EndsWith('.')||name.StartsWith('.'))return "A preset name cannot start or end with a dot.";if(Reserved.Contains(name.Split('.')[0],StringComparer.OrdinalIgnoreCase))return "That name is reserved by Windows.";return null;
 }
 static string PathFor(PresetKind kind,string name){var problem=NameProblem(name);if(problem is not null)throw new InvalidDataException(problem);return Path.Combine(KindFolder(kind),name+".json");}
 static void RefuseLinks(string path)
 {
  for(var d=new DirectoryInfo(Path.GetDirectoryName(path)!);d is not null;d=d.Parent)if(LinkPaths.IsLink(d.FullName))throw new InvalidDataException("Presets are not read or written through a linked folder: "+d.FullName);
  if(LinkPaths.IsLink(path))throw new InvalidDataException("A preset file is a link: "+path);
 }
 static void WriteAtomic(string path,byte[] bytes,bool overwrite)
 {
  Directory.CreateDirectory(Path.GetDirectoryName(path)!);RefuseLinks(path);var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";
  try{File.WriteAllBytes(temporary,bytes);File.Move(temporary,path,overwrite);}finally{if(File.Exists(temporary))File.Delete(temporary);}
 }
 internal static IReadOnlyList<string> List(PresetKind kind)
 {
  var dir=KindFolder(kind);if(!Directory.Exists(dir))return [];
  return [..Directory.EnumerateFiles(dir,"*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(n=>NameProblem(n) is null).Order(StringComparer.OrdinalIgnoreCase)];
 }
 internal static IReadOnlyList<string> Catalog(PresetKind kind)=>[..BuiltInPresets.For(kind).Select(p=>p.Key),..List(kind)];
 internal static bool IsBuiltIn(PresetKind kind,string? name)=>BuiltInPresets.Find(kind,name) is not null;
 internal static string DisplayName(PresetKind kind,string name)=>BuiltInPresets.Find(kind,name)?.Name??name;
 internal static string? Description(PresetKind kind,string? name)=>BuiltInPresets.Find(kind,name)?.Description;
 internal static bool Exists(PresetKind kind,string name)=>IsBuiltIn(kind,name)||(NameProblem(name) is null&&List(kind).Contains(name,StringComparer.OrdinalIgnoreCase));
 static void RequireUserPreset(PresetKind kind,string name){if(IsBuiltIn(kind,name))throw new InvalidDataException("Built-in presets cannot be changed. Save a copy with a new name.");}
 static object Read(JsonElement value,PropertyInfo property,string key)
 {
  var t=property.PropertyType;
  if(t==typeof(bool))return value.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw new InvalidDataException(key+" must be true or false.")};
  if(value.ValueKind!=JsonValueKind.Number)throw new InvalidDataException(key+" must be a number.");
  if(t==typeof(int)){if(!value.TryGetInt32(out var i))throw new InvalidDataException(key+" must be a whole number.");return i;}
  if(t==typeof(double)){if(!value.TryGetDouble(out var d)||!double.IsFinite(d))throw new InvalidDataException(key+" must be a finite number.");return d;}
  throw new InvalidDataException(key+" has an unsupported type.");
 }
 // Settings with each named field taken from `source`; everything else from `target`.
 internal static CompositionSettings Copy(CompositionSettings target,CompositionSettings source,IEnumerable<string> fields)
 {var copy=target with{};foreach(var f in fields)Properties[f].SetValue(copy,Properties[f].GetValue(source));return copy;}
 internal static bool Same(CompositionSettings a,CompositionSettings b,PresetKind kind)=>Fields(kind).All(f=>Equals(Properties[f].GetValue(a),Properties[f].GetValue(b)));
 // A preset's complete values: fields missing from the file (an older preset) take the defaults.
 internal static CompositionSettings Load(PresetKind kind,string name)
 {
  if(BuiltInPresets.Find(kind,name) is { } included)return included.Settings with{};
  var path=PathFor(kind,name);RefuseLinks(path);var info=new FileInfo(path);if(!info.Exists)throw new FileNotFoundException("Preset not found: "+name);if(info.Length>MaxBytes)throw new InvalidDataException("A preset file is larger than 64 KiB.");
  var stamp=(info.LastWriteTimeUtc,info.Length);lock(Cache)if(Cache.TryGetValue(path,out var hit)&&hit.Stamp==stamp&&hit.Name==name)return hit.Settings with{};
  var parsed=Parse(kind,name,File.ReadAllBytes(path));lock(Cache)Cache[path]=(stamp,name,parsed);return parsed with{};
 }
 static readonly Dictionary<string,((DateTime,long) Stamp,string Name,CompositionSettings Settings)> Cache=new(StringComparer.OrdinalIgnoreCase);
 internal static CompositionSettings Parse(PresetKind kind,string name,byte[] bytes)
 {
  if(bytes.Length>MaxBytes)throw new InvalidDataException("A preset file is larger than 64 KiB.");
  JsonDocument parsed;
  try{parsed=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowTrailingCommas=false,CommentHandling=JsonCommentHandling.Disallow,MaxDepth=4});}
  catch(JsonException error){throw new InvalidDataException(FormattableString.Invariant($"The preset file is not valid JSON at line {(error.LineNumber??0)+1}, character {(error.BytePositionInLine??0)+1}. Presets are plain JSON: no comments or trailing commas."),error);}
  using var doc=parsed;var root=doc.RootElement;
  if(root.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("A preset is a JSON object.");
  var keys=root.EnumerateObject().Select(p=>p.Name).ToArray();if(keys.Length!=keys.Distinct(StringComparer.Ordinal).Count())throw new InvalidDataException("A preset repeats a key.");
  if(!keys.Order(StringComparer.Ordinal).SequenceEqual(new[]{"Format","Kind","Name","Values","Version"}))throw new InvalidDataException("A preset has exactly Format, Version, Kind, Name and Values.");
  if(root.GetProperty("Format").ValueKind!=JsonValueKind.String||root.GetProperty("Format").GetString()!=Format)throw new InvalidDataException("Not a Valorant Director preset.");
  if(root.GetProperty("Version").ValueKind!=JsonValueKind.Number||!root.GetProperty("Version").TryGetInt32(out var version)||version!=Version)throw new InvalidDataException("Unsupported preset version.");
  if(root.GetProperty("Kind").ValueKind!=JsonValueKind.String||root.GetProperty("Kind").GetString()!=KindName(kind))throw new InvalidDataException("This is not a "+KindName(kind)+" preset.");
  if(root.GetProperty("Name").ValueKind!=JsonValueKind.String||root.GetProperty("Name").GetString()!=name)throw new InvalidDataException("The preset's name does not match its file.");
  var values=root.GetProperty("Values");if(values.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Values must be an object.");
  var allowed=Fields(kind);var settings=new CompositionSettings();var seen=new HashSet<string>(StringComparer.Ordinal);
  foreach(var p in values.EnumerateObject())
  {
   if(!seen.Add(p.Name))throw new InvalidDataException("A preset repeats "+p.Name+".");if(!allowed.Contains(p.Name))throw new InvalidDataException(p.Name+" is not part of a "+KindName(kind)+" preset.");
   Properties[p.Name].SetValue(settings,Read(p.Value,Properties[p.Name],p.Name));
  }
  settings.Validate();return settings;
 }
 internal static byte[] Serialize(PresetKind kind,string name,CompositionSettings current)
 {
  current.Validate();var values=new Dictionary<string,object?>();foreach(var f in Fields(kind)){if(f==nameof(CompositionSettings.WhiteWorldAmount)&&current.WhiteWorldAmount==0||f==nameof(CompositionSettings.WhiteWorldShadowDepthOffset)&&current.WhiteWorldShadowDepthOffset==0||f==nameof(CompositionSettings.WhiteWorldReflectionAmount)&&current.WhiteWorldReflectionAmount==0||f==nameof(CompositionSettings.WhiteWorldReflectionSoftness)&&current.WhiteWorldReflectionSoftness==0||f==nameof(CompositionSettings.FlareModel)&&current.FlareModel==0||f==nameof(CompositionSettings.FlareStreakThickness)&&current.FlareStreakThickness==1)continue;values[f]=Properties[f].GetValue(current);}
  return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,object?>{["Format"]=Format,["Version"]=Version,["Kind"]=KindName(kind),["Name"]=name,["Values"]=values},new JsonSerializerOptions{WriteIndented=true});
 }
 internal static void Save(PresetKind kind,string name,CompositionSettings current,bool overwrite)
 {
  RequireUserPreset(kind,name);
  var path=PathFor(kind,name);var existing=List(kind).FirstOrDefault(n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase));
  if(existing is not null&&!overwrite)throw new InvalidDataException("A "+KindName(kind)+" preset named “"+existing+"” already exists.");if(existing is not null&&existing!=name)throw new InvalidDataException("Rename “"+existing+"” to change its capitals.");
  WriteAtomic(path,Serialize(kind,name,current),overwrite);
 }
 internal static void Rename(PresetKind kind,string from,string to)
 {
  RequireUserPreset(kind,from);RequireUserPreset(kind,to);
  var values=Load(kind,from);var problem=NameProblem(to);if(problem is not null)throw new InvalidDataException(problem);var source=PathFor(kind,from);var target=PathFor(kind,to);
  var sameFile=string.Equals(from,to,StringComparison.OrdinalIgnoreCase);if(!sameFile&&Exists(kind,to))throw new InvalidDataException("A "+KindName(kind)+" preset named “"+to+"” already exists.");
  var parked=source+"."+Guid.NewGuid().ToString("N")+".renaming";File.Move(source,parked);
  try{WriteAtomic(target,Serialize(kind,to,values),false);}catch{File.Move(parked,source);throw;}File.Delete(parked);
  if(Default(kind)==from)SetDefault(kind,to);
 }
 internal static void Delete(PresetKind kind,string name){RequireUserPreset(kind,name);var path=PathFor(kind,name);RefuseLinks(path);if(!File.Exists(path))throw new FileNotFoundException("Preset not found: "+name);File.Delete(path);if(Default(kind)==name)SetDefault(kind,null);}
 static string DefaultsPath=>Path.Combine(Folder,"defaults.json");
 static (string? Look,string? Scene) ReadDefaults()
 {
  var path=DefaultsPath;if(!File.Exists(path))return(null,null);RefuseLinks(path);if(new FileInfo(path).Length>MaxBytes)throw new InvalidDataException("defaults.json is too large.");
  using var doc=JsonDocument.Parse(File.ReadAllBytes(path));var root=doc.RootElement;
  if(root.ValueKind!=JsonValueKind.Object||!root.EnumerateObject().Select(p=>p.Name).Order(StringComparer.Ordinal).SequenceEqual(new[]{"Format","Look","Scene","Version"})||root.GetProperty("Format").GetString()!=DefaultsFormat||!root.GetProperty("Version").TryGetInt32(out var v)||v!=Version)throw new InvalidDataException("defaults.json is not a preset defaults file.");
  string? Name(string key,PresetKind kind){var e=root.GetProperty(key);if(e.ValueKind==JsonValueKind.Null)return null;if(e.ValueKind!=JsonValueKind.String)throw new InvalidDataException("defaults.json names an invalid preset.");var name=e.GetString();if(NameProblem(name) is not null&&!IsBuiltIn(kind,name))throw new InvalidDataException("defaults.json names an invalid preset.");return name;}
  return(Name("Look",PresetKind.Look),Name("Scene",PresetKind.Scene));
 }
 internal static string? Default(PresetKind kind){try{var d=ReadDefaults();return kind==PresetKind.Look?d.Look:d.Scene;}catch(Exception error)when(error is InvalidDataException or JsonException or IOException){return null;}}
 internal static void SetDefault(PresetKind kind,string? name)
 {
  if(name is not null&&!Exists(kind,name))throw new FileNotFoundException("Preset not found: "+name);(string? Look,string? Scene) d;try{d=ReadDefaults();}catch(Exception error)when(error is InvalidDataException or JsonException){d=(null,null);}
  d=kind==PresetKind.Look?(name,d.Scene):(d.Look,name);WriteAtomic(DefaultsPath,JsonSerializer.SerializeToUtf8Bytes(new{Format=DefaultsFormat,Version,Look=d.Look,Scene=d.Scene},new JsonSerializerOptions{WriteIndented=true}),true);
 }
 // A new project's starting look: the default Look and Scene presets, when set and valid. Problems are reported, never fatal.
 internal static (CompositionSettings Settings,List<string> Applied,List<string> Problems) NewProjectDefaults()
 {
  var s=new CompositionSettings();var applied=new List<string>();var problems=new List<string>();
  foreach(var kind in new[]{PresetKind.Look,PresetKind.Scene}){if(Default(kind) is not { } name)continue;try{s=Copy(s,Load(kind,name),Fields(kind));applied.Add(KindName(kind)+":"+DisplayName(kind,name));}catch(Exception error)when(error is InvalidDataException or JsonException or IOException){problems.Add(DisplayName(kind,name)+": "+error.Message);}}
  return(s,applied,problems);
 }
}

// Preset row at the top of the Look and Scene pages: the preset list, a modified marker and a menu (save, update, rename, delete, default).
sealed class PresetBar : Grid
{
 readonly PresetKind kind;readonly Func<CompositionSettings> get;readonly Action<CompositionSettings> apply;readonly Func<string,string,string?> prompt;readonly Func<string,bool> confirm;
 readonly ComboBox list;readonly TextBlock custom=new(){Text="Custom",IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,0,0),FontStyle=FontStyles.Italic};
 readonly TextBlock dot=new(){Text="●",FontSize=8,Margin=new(4,0,0,0),VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Hidden,ToolTip="Changed since the preset was applied or saved"};
 readonly TextBlock description=new(){FontSize=11,Margin=new(0,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis,Visibility=Visibility.Collapsed};
 readonly ContextMenu menu=new();bool updating;string? active;
 public event Action<string>? Message;
 internal string? Active=>active;internal bool Modified=>dot.Visibility==Visibility.Visible;internal string Display=>active is null?"Custom":LookPresets.DisplayName(kind,active)+(Modified?" (modified)":"");internal IReadOnlyList<string> Names=>(IReadOnlyList<string>?)list.ItemsSource??[];
 internal PresetBar(PresetKind kind,string name,Func<CompositionSettings> get,Action<CompositionSettings> apply,Func<string,string,string?> prompt,Func<string,bool>? confirm=null)
 {
  this.kind=kind;this.get=get;this.apply=apply;this.prompt=prompt;this.confirm=confirm??(_=>true);Name=name;
  RowDefinitions.Add(new(){Height=GridLength.Auto});RowDefinitions.Add(new(){Height=GridLength.Auto});ColumnDefinitions.Add(new());ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=GridLength.Auto});ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  list=new ComboBox{Name=name+"List",Focusable=false,ItemTemplate=PresetLabels.Template(key=>LookPresets.DisplayName(kind,key)),ToolTip=(kind==PresetKind.Look?"Look":"Scene")+" presets"};list.SelectionChanged+=(s,e)=>{if(!updating&&list.SelectedItem is string chosen)ApplyPreset(chosen);};
  custom.Foreground=Props.Muted;dot.Foreground=TimelineInk.B(0xFFE8A33D);Children.Add(list);Children.Add(custom);dot.HorizontalAlignment=HorizontalAlignment.Right;dot.Margin=new(0,0,24,0);dot.IsHitTestVisible=false;Children.Add(dot);
  var save=Props.Command("Save…",name+"Save",()=>Run(SaveNew),"Save the current settings as a new preset");save.Margin=new(4,0,0,0);save.Padding=new(8,2,8,2);save.FontSize=11.5;save.MinHeight=Props.RowHeight;SetColumn(save,2);Children.Add(save);
  Button? more=null;more=StudioChrome.Icon("","Preset options",()=>OpenMenu(more!),name+"Menu");more.Margin=new(2,0,0,0);SetColumn(more,3);Children.Add(more);
  description.Foreground=Props.Muted;SetRow(description,1);SetColumnSpan(description,4);Children.Add(description);
  Refresh();
 }
 void Say(string text)=>Message?.Invoke(text);
 // Off-screen (checks) the menu is built but its popup is not opened: WPF moves every popup onto a visible monitor, past the off-screen window.
 void OpenMenu(Button anchor){BuildMenu();if(NativePlacement.Offscreen){OffscreenMenuOpens++;return;}menu.PlacementTarget=anchor;menu.Placement=PlacementMode.Bottom;menu.IsOpen=true;}
 internal ContextMenu MenuForChecks=>menu;internal int OffscreenMenuOpens {get;private set;}
 void BuildMenu()
 {
  menu.Items.Clear();MenuItem Item(string header,bool enabled,Action action){var m=new MenuItem{Header=header,IsEnabled=enabled};m.Click+=(s,e)=>Run(action);menu.Items.Add(m);return m;}
  var name=active;var exists=name is not null&&LookPresets.Exists(kind,name);var editable=exists&&!LookPresets.IsBuiltIn(kind,name);var shown=name is null?null:LookPresets.DisplayName(kind,name);
  Item("Reload selected preset",exists,()=>ApplyPreset(name!));
  Item("Save as new preset…",true,SaveNew);Item(exists?$"Update “{shown}”":"Update preset",editable&&Modified,()=>SaveOver(name!));Item(exists?$"Rename “{shown}”…":"Rename…",editable,()=>RenameActive(name!));Item(exists?$"Delete “{shown}”":"Delete",editable,()=>DeleteActive(name!));
  menu.Items.Add(new Separator());var isDefault=exists&&LookPresets.Default(kind)==name;var d=Item(exists?$"Use “{shown}” for new projects":"Use for new projects",exists,()=>SetDefault(isDefault?null:name));d.IsCheckable=true;d.IsChecked=isDefault;
  if(LookPresets.Default(kind) is { } current&&current!=name)Item($"Stop using “{LookPresets.DisplayName(kind,current)}” for new projects",true,()=>SetDefault(null));
 }
 void Run(Action action){try{action();}catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException){Say("Preset not changed: "+error.Message);}Refresh();}
 void SaveNew(){var name=prompt("Save "+(kind==PresetKind.Look?"look":"scene")+" preset",active is null?"":LookPresets.DisplayName(kind,active)+" copy");if(name is null)return;SaveAsForChecks(name.Trim());}
 internal void SaveAsForChecks(string name){if(LookPresets.NameProblem(name) is { } problem)throw new InvalidDataException(problem);LookPresets.Save(kind,name,get(),false);active=name;Say($"Preset “{name}” saved.");Refresh();}
 internal void SaveOver(string name){LookPresets.Save(kind,name,get(),true);active=name;Say($"Preset “{name}” updated.");Refresh();}
 void RenameActive(string name){var to=prompt("Rename preset",name);if(to is null||to.Trim()==name)return;RenameForChecks(name,to.Trim());}
 internal void RenameForChecks(string from,string to){LookPresets.Rename(kind,from,to);if(active==from)active=to;Say($"Preset renamed to “{to}”.");Refresh();}
 void DeleteActive(string name){if(!confirm($"Delete the preset “{name}”?"))return;DeleteForChecks(name);}
 internal void DeleteForChecks(string name){LookPresets.Delete(kind,name);if(active==name)active=null;Say($"Preset “{name}” deleted.");Refresh();}
 internal void SetDefault(string? name){LookPresets.SetDefault(kind,name);Say(name is null?"New projects start without a "+(kind==PresetKind.Look?"look":"scene")+" preset.":$"New projects start with “{LookPresets.DisplayName(kind,name)}”.");Refresh();}
 internal void ApplyPreset(string name)
 {
  try{var values=LookPresets.Load(kind,name);active=name;apply(LookPresets.Copy(get(),values,LookPresets.Fields(kind)));Say($"Preset “{LookPresets.DisplayName(kind,name)}” applied.");}
  catch(Exception error)when(error is InvalidDataException or IOException or JsonException){Say($"Preset “{LookPresets.DisplayName(kind,name)}” could not be loaded: "+error.Message);}
  Refresh();
 }
 // A project boundary forgets the session's active preset; a preset whose values match is still shown.
 internal void ForgetActive(){active=null;Refresh();}
 internal void Refresh()
 {
  updating=true;
  try
  {
   var names=LookPresets.Catalog(kind);if(active is not null&&!names.Contains(active))active=null;var current=get();
   if(active is null)foreach(var n in names){try{if(LookPresets.Same(LookPresets.Load(kind,n),current,kind)){active=n;break;}}catch(Exception error)when(error is InvalidDataException or IOException or JsonException){}}
   var modified=false;if(active is not null){try{modified=!LookPresets.Same(LookPresets.Load(kind,active),current,kind);}catch(Exception error)when(error is InvalidDataException or IOException or JsonException){active=null;}}
   if(!Names.SequenceEqual(names))list.ItemsSource=names;list.SelectedItem=active;custom.Visibility=active is null?Visibility.Visible:Visibility.Collapsed;custom.Text=names.Count==0?"No presets yet":"Custom";
   dot.Visibility=modified?Visibility.Visible:Visibility.Hidden;var detail=LookPresets.Description(kind,active);description.Text=detail??"";list.ToolTip=detail??"Presets";
   var shown=active is null?null:LookPresets.DisplayName(kind,active);list.ToolTip=active is null?"Choose a preset":modified?$"“{shown}” — changed since applied or saved":detail??$"“{shown}”";
  }
  finally{updating=false;}
 }
}
