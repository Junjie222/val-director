using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ValorantMvm;

// The studio's connection to a project's scene keys: the editor, the playhead and a seek.
sealed class SceneKeyBinding(SceneKeyEditor editor,Func<long> time,Action<long> seek)
{
 public SceneKeyEditor Editor=>editor;public long Time=>time();public void Seek(long t)=>seek(t);
}

// Key toggles, animated display and keyed edits for one Properties page (Scene or Look). A page shows each property's value at the
// playhead; while a property is animated an edit keys it at the playhead (it re-keys the key under the playhead, else
// adds one) and leaves its Scene/Look value alone; other edits change the Scene/Look value as before.
sealed class SceneKeyRows(Func<CompositionSettings> get,Action<CompositionSettings> set)
{
 sealed class RowRef(SceneKeyChannel channel,KeyToggle toggle,FrameworkElement field,Action<KeyMark> tint)
 {
  public SceneKeyChannel Channel {get;set;}=channel;public KeyToggle Toggle {get;}=toggle;public FrameworkElement Field {get;}=field;public Action<KeyMark> Tint {get;}=tint;
 }
 readonly List<RowRef> rows=[];SceneKeyBinding? binding;
 // These are the existing timeline channels affected by the directional light and time-of-day controls.
 static readonly SceneKeyChannel[] skyLightChannels=Array.ConvertAll(
  new[]{"sun.on","sun.azimuth","sun.elevation","sun.intensity","sun.warmth","sun.softness","sun.bounce",
   "sky.night","sky.fill","sky.stars","sky.moon-size","clouds.on","clouds.coverage"},SceneKeyCatalog.Get);
 sealed record GroupRef(string Label,KeyToggle Toggle,SceneKeyChannel[] Channels,Func<CompositionSettings,CompositionSettings>? Prepare);
 readonly Dictionary<string,GroupRef> groups=new(StringComparer.Ordinal);
 // Raised after a key or Scene/Look change made from this page (the page refreshes and tells the studio).
 public event Action? Edited;
 public SceneKeyBinding? Binding=>binding;
 public void Bind(SceneKeyBinding b)=>binding=b;
 internal IEnumerable<KeyToggle> Toggles=>rows.Select(r=>r.Toggle);
 internal IEnumerable<(string Id,KeyToggle Toggle)> TogglesForChecks=>rows.Select(r=>(r.Channel.Id,r.Toggle));
 internal KeyToggle ToggleForChecks(string id)=>rows.First(r=>r.Channel.Id==id).Toggle;
 public CompositionSettings Shown()=>binding is { } b?b.Editor.Animation.Sample(get(),b.Time):get();
 public KeyToggle Add(string id,FrameworkElement field,Action<KeyMark> tint)
 {
  var c=SceneKeyCatalog.Get(id);var toggle=new KeyToggle("Key_"+id.Replace('.','_').Replace('-','_'));var row=new RowRef(c,toggle,field,tint);rows.Add(row);
  toggle.Toggled+=()=>Guard(()=>Toggle(row));toggle.MenuRequested+=()=>Guard(()=>Menu(row));return toggle;
 }
 public KeyToggle AddSkyLight(FrameworkElement field)=>AddGroup("SkyLight","Sky and light",field,skyLightChannels,
  s=>s.CustomLighting?s:SceneKeyCatalog.OpenGate(s,SceneKeyCatalog.Get("sun.elevation")) with{Night=0});
 public KeyToggle AddGroup(string name,string label,FrameworkElement field,string[] ids)=>AddGroup(name,label,field,Array.ConvertAll(ids,SceneKeyCatalog.Get));
 KeyToggle AddGroup(string name,string label,FrameworkElement field,SceneKeyChannel[] channels,Func<CompositionSettings,CompositionSettings>? prepare=null)
 {
  var toggle=new KeyToggle("Key_"+name);
  System.Windows.Automation.AutomationProperties.SetLabeledBy(toggle,field);
  var group=new GroupRef(label,toggle,channels,prepare);groups.Add(name,group);
  toggle.Toggled+=()=>Guard(()=>ToggleGroup(group));
  toggle.MenuRequested+=()=>Guard(()=>
  {
   if(binding is not { } b)return;
   var at=group.Channels.Where(c=>!c.Stepped&&b.Editor.KeyAt(c.Id,b.Time) is not null).Select(c=>(c.Id,b.Time)).ToArray();
   if(at.Length==0)return;
   var menu=new ContextMenu{PlacementTarget=toggle};
   foreach(var ease in SceneKeyEase.All)
   {
    var item=new MenuItem{Header=SceneKeyEase.Label(ease),IsCheckable=true,
     IsChecked=at.All(key=>b.Editor.KeyAt(key.Id,key.Time)?.Ease==ease)};
    item.Click+=(s,e)=>Guard(()=>{if(b.Editor.SetEaseMany(at,ease))Edited?.Invoke();});
    menu.Items.Add(item);
   }
   menu.IsOpen=true;
  });
  return toggle;
 }
 public bool ToggleSkyLight()=>groups.TryGetValue("SkyLight",out var group)&&ToggleGroup(group);
 bool ToggleGroup(GroupRef group)
 {
  if(binding is not { } b)return false;
  var t=b.Time;
  if(group.Channels.All(c=>b.Editor.KeyAt(c.Id,t) is not null))
  {
   var deleted=b.Editor.DeleteMany(group.Channels.Select(c=>(c.Id,t)).ToArray());
   if(deleted)Edited?.Invoke();
   return deleted;
  }
  var baseline=get();var shown=b.Editor.Animation.Sample(baseline,t);
  var opened=group.Prepare?.Invoke(baseline)??baseline;
  var gate=opened==baseline?null:new SceneGateChange(baseline,opened,get,set){ValuesChanged=true};
  var ok=PutGroup(b,group,group.Prepare?.Invoke(shown)??shown,gate);
  if(ok)Edited?.Invoke();
  return ok;
 }
 static bool PutGroup(SceneKeyBinding b,GroupRef group,CompositionSettings value,SceneGateChange? gate=null)=>
  b.Editor.Put(group.Channels.Select(c=>(c.Id,c.Read(value))).ToArray(),b.Time,$"{group.Label} keyed at {Clock(b.Time)}.",null,gate);
 // Write unchanged endpoints too, so the next preset interpolates from this moment.
 public bool ApplyGroup(string name,Func<CompositionSettings,CompositionSettings> edit)
 {
  var group=groups[name];
  if(binding is not { } b||!group.Channels.All(c=>b.Editor.IsAnimated(c.Id)))return Apply(edit);
  var value=edit(Shown());value.Validate();return PutGroup(b,group,value);
 }
 public bool ApplySkyLight(Func<CompositionSettings,CompositionSettings> edit)=>ApplyGroup("SkyLight",edit);
 // Per-class weapon offset controls keep their event wiring while the selected weapon class changes.
 public void Rebind(KeyToggle toggle,string id)
 {
  var row=rows.Single(r=>ReferenceEquals(r.Toggle,toggle));row.Channel=SceneKeyCatalog.Get(id);toggle.Name="Key_"+id.Replace('.','_').Replace('-','_');Refresh();
 }
 public event Action<string>? Failed;
 void Guard(Action a){try{a();}catch(Exception error){Failed?.Invoke(error.Message);}}
 // The drag in progress: its token and the Scene/Look values from before it, so a cancelled drag can put them back exactly.
 object? gestureToken;CompositionSettings? gestureBaseline;
 // A drag made its first edit (the studio notes whether the project was already unsaved) / a drag was cancelled.
 public event Action? GestureStarted,GestureCancelled;
 // Applies an edit made to the shown values. Returns false when nothing changed. gesture: a drag token, so one drag is one undo step.
 public bool Apply(Func<CompositionSettings,CompositionSettings> edit,object? gesture=null)
 {
  if(gesture is null){gestureToken=null;gestureBaseline=null;}else if(!Equals(gesture,gestureToken)){gestureToken=gesture;gestureBaseline=get();GestureStarted?.Invoke();}
  var baseline=get();var shown=Shown();var after=edit(shown);after.Validate();if(SceneGateChange.SameValues(after,shown))return false;
  var result=after;var keyed=new List<(string,double[])>();
  if(binding is { } b)foreach(var t in b.Editor.Tracks){var c=SceneKeyCatalog.Get(t.Property);var v=c.Read(after);if(!c.Same(v,c.Read(shown)))keyed.Add((c.Id,v));result=c.Write(result,c.Read(baseline));}
  if(binding is { } bound)
  {
   var values=!SceneGateChange.SameValues(result,baseline)?new SceneGateChange(baseline,result,get,set){ValuesChanged=true}:null;
   return bound.Editor.Put(keyed,bound.Time,keyed.Count==0?"Property values updated.":null,gesture,values);
  }
  if(!SceneGateChange.SameValues(result,baseline)){result.Validate();set(result);}return true;
 }
 // Resets (Reset sun, Reset fog, Reset look) act on the Scene/Look values themselves and never add keys: an animated property keeps
 // its keys (Remove all clears them), and keys behind a switch the reset turns off wait, dimmed, until it is on again.
 public bool ApplyToValues(Func<CompositionSettings,CompositionSettings> edit)
 {gestureToken=null;gestureBaseline=null;var baseline=get();var after=edit(baseline);after.Validate();if(SceneGateChange.SameValues(after,baseline))return false;if(binding is { } b)return b.Editor.Put([],b.Time,"Property values updated.",null,new(baseline,after,get,set){ValuesChanged=true});set(after);return true;}
 // Right-click or Esc during a drag: the Scene/Look values and the scene keys go back to how they were before the drag, with no undo
 // step (a cancelled drag never enters history or the save queue). False when this drag changed nothing.
 public bool CancelGesture(object token)
 {
  if(gestureBaseline is not { } before||!Equals(token,gestureToken))return false;gestureToken=null;gestureBaseline=null;
  var keys=binding?.Editor.CancelGesture(token)??false;var values=!SceneGateChange.SameValues(get(),before);if(values){before.Validate();set(before);}
  if(keys||values)Edited?.Invoke();GestureCancelled?.Invoke();return true;
 }
 static string Clock(long t)=>TimelineInk.Clock(t);
 // Opens a switch for a first key; the key's undo step closes it again (SceneGateChange). Null when nothing had to open.
 SceneGateChange? Open(CompositionSettings baseline,CompositionSettings opened){if(opened==baseline)return null;opened.Validate();set(opened);return new(baseline,opened,get,set);}
 void Toggle(RowRef row)
 {
  if(binding is not { } b)return;var e=b.Editor;var t=b.Time;var c=row.Channel;var track=e.Track(c.Id);
  if(track is not null&&track.Keys.Any(k=>k.TimeMs==t)){e.DeleteKey(c.Id,t);Edited?.Invoke();return;}
  var baseline=get();var opened=SceneKeyCatalog.OpenGate(baseline,c);var gate=Open(baseline,opened);
  if(!e.Put([(c.Id,c.Read(e.Animation.Sample(opened,t)))],t,track is null?$"{c.Label} animated: first key at {Clock(t)}. Key it again at another moment to animate it.":null,null,gate)&&gate is not null)set(baseline);Edited?.Invoke();
 }
 // Keys every animated property at the playhead with its shown value.
 public bool KeyAll()
 {
  if(binding is not { } b||b.Editor.Tracks.Count==0)return false;var shown=Shown();var ok=b.Editor.Put([..b.Editor.Tracks.Select(tr=>{var c=SceneKeyCatalog.Get(tr.Property);return (c.Id,c.Read(shown));})],b.Time,$"Every animated property keyed at {Clock(b.Time)}.");Edited?.Invoke();return ok;
 }
 // A time-of-day look keyed at the playhead. Ordinary keys afterwards.
 public bool KeyLook(string name)
 {
  if(binding is not { } b)return false;var baseline=get();var opened=baseline;var sun=SceneKeyCatalog.RecordedSun();
  foreach(var id in new[]{"sun.elevation","fog.density"})opened=SceneKeyCatalog.OpenGate(opened,SceneKeyCatalog.Get(id));var gate=Open(baseline,opened);
  var ok=b.Editor.Put(SceneKeyCatalog.Look(name,sun.Elevation),b.Time,$"{name} look keyed at {Clock(b.Time)} (sun, sky, fog, exposure, saturation).",null,gate);if(!ok&&gate is not null)set(baseline);Edited?.Invoke();return ok;
 }
 void Menu(RowRef row)
 {
  if(binding is not { } b)return;var e=b.Editor;var t=b.Time;var c=row.Channel;var track=e.Track(c.Id);var at=track?.Keys.FirstOrDefault(k=>k.TimeMs==t);
  var menu=new ContextMenu{PlacementTarget=row.Toggle};void Item(string header,Action action,bool enabled=true,ItemsControl? parent=null){var m=new MenuItem{Header=header,IsEnabled=enabled};m.Click+=(s,a)=>Guard(()=>{action();Edited?.Invoke();});(parent??menu).Items.Add(m);}
  if(at is not null)Item($"Delete key at {Clock(t)}",()=>e.DeleteKey(c.Id,t));else Item($"Key at {Clock(t)}",()=>Toggle(row));
  var keys=track?.Keys??[];var prev=keys.LastOrDefault(k=>k.TimeMs<t);var next=keys.FirstOrDefault(k=>k.TimeMs>t);
  Item(prev is null?"Previous key":$"Previous key ({Clock(prev.TimeMs)})",()=>b.Seek(prev!.TimeMs),prev is not null);Item(next is null?"Next key":$"Next key ({Clock(next.TimeMs)})",()=>b.Seek(next!.TimeMs),next is not null);
  menu.Items.Add(new Separator());
  var ease=new MenuItem{Header=at is not null?"Ease of this key":"Ease of every key",IsEnabled=track is not null};
  foreach(var name in SceneKeyEase.All){var n=name;var current=at?.Ease??(keys.Count>0&&keys.All(k=>k.Ease==keys[0].Ease)?keys[0].Ease:null);var m=new MenuItem{Header=SceneKeyEase.Label(n),IsCheckable=true,IsChecked=current==n};m.Click+=(s,a)=>Guard(()=>{e.SetEase(c.Id,at?.TimeMs,n);Edited?.Invoke();});ease.Items.Add(m);}
  if(!c.Stepped)menu.Items.Add(ease);
  if(c.Kind==SceneKeyKind.Angle)
  {
   var turn=new MenuItem{Header="Turn toward the next key",IsEnabled=at is not null&&next is not null};
   foreach(var (label,value) in new (string,string?)[]{("Shortest way",null),("Increasing angle",SceneKeyEase.Increasing),("Decreasing angle",SceneKeyEase.Decreasing)}){var v=value;var m=new MenuItem{Header=label,IsCheckable=true,IsChecked=at?.Turn==v};m.Click+=(s,a)=>Guard(()=>{e.SetTurn(c.Id,t,v);Edited?.Invoke();});turn.Items.Add(m);}
   menu.Items.Add(turn);
  }
  menu.Items.Add(new Separator());
  Item("Use this value when animation is removed",()=>{var shown=Shown();ApplyToValues(s=>c.Write(s,c.Read(shown)));},track is not null);
  Item(track is null?"Stop animating":$"Stop animating (remove {keys.Count} key{(keys.Count==1?"":"s")})",()=>e.RemoveTrack(c.Id),track is not null);
  menu.IsOpen=true;
 }
 public void Refresh()
 {
  var b=binding;var shown=Shown();
  foreach(var group in groups.Values)
  {
   var mark=KeyMark.None;
   if(b is not null)
   {
    if(group.Channels.All(c=>b.Editor.KeyAt(c.Id,b.Time) is not null))mark=KeyMark.OnKey;
    else if(group.Channels.Any(c=>b.Editor.Animation.Span(c.Id) is { } span&&span.First<=b.Time&&b.Time<=span.Last))mark=KeyMark.Between;
    else if(group.Channels.Any(c=>b.Editor.IsAnimated(c.Id)))mark=KeyMark.Outside;
   }
   group.Toggle.Mark=mark;group.Toggle.IsEnabled=b is not null;
   group.Toggle.ToolTip=mark==KeyMark.OnKey?$"{group.Label} keyed here. Click to remove these keys, or right-click to change their easing."
    :$"Key {group.Label.ToLowerInvariant()} here, move the playhead, then adjust the controls to add the next key.";
  }
  foreach(var r in rows)
  {
   var c=r.Channel;var track=b?.Editor.Track(c.Id);var mark=KeyMark.None;string tip;
   if(track is null||b is null)tip=$"Animate {c.Label}: click here, move the playhead, then adjust the value to create the next key. {(c.Stepped?"The value holds until the next key.":"Changes ease smoothly by default; right-click a key for its easing.")}";
   else
   {
    var t=b.Time;var keys=track.Keys;var n=keys.Count;var at=keys.FindIndex(k=>k.TimeMs==t);
    if(at>=0){mark=KeyMark.OnKey;tip=$"{c.Label}: key {at+1} of {n} at {Clock(t)} ({(c.Stepped?"Hold":SceneKeyEase.Label(keys[at].Ease))}). Click deletes it; right-click for more.";}
    else if(n==1){mark=KeyMark.Outside;tip=$"{c.Label}: 1 key at {Clock(keys[0].TimeMs)}. Its value holds before and after this key. Click keys it here.";}
    else if(t>keys[0].TimeMs&&t<keys[^1].TimeMs){mark=KeyMark.Between;tip=$"{c.Label}: animated, {n} keys. Click keys the value shown here.";}
    else{mark=KeyMark.Outside;tip=$"{c.Label}: {n} keys ({Clock(keys[0].TimeMs)} – {Clock(keys[^1].TimeMs)}). The first value holds before the keys and the last value holds after them. Click keys it here.";}
    if(!SceneKeyCatalog.GateOpen(shown,c))tip+=" "+SceneKeyCatalog.GateNote(shown,c)+": the keys have no effect.";
   }
   r.Toggle.Mark=mark;r.Toggle.Gated=track is not null&&!SceneKeyCatalog.GateOpen(shown,c);if(!Equals(r.Toggle.ToolTip,tip))r.Toggle.ToolTip=tip;r.Toggle.IsEnabled=r.Field.IsEnabled||track is not null||c.Gate is SceneKeyGate.AutoExposure or SceneKeyGate.Flare or SceneKeyGate.Lens or SceneKeyGate.Focus;
   r.Tint(mark==KeyMark.Outside?KeyMark.Between:mark);
  }
 }
 // "3 animated · 8 keys"
 public string Summary()=>binding is not { } b||b.Editor.Tracks.Count==0?"Nothing animated":$"{b.Editor.Tracks.Count} animated · {b.Editor.KeyCount} key{(b.Editor.KeyCount==1?"":"s")}";
 internal bool IsAnimated(string id)=>binding is { } b&&b.Editor.Animation.Has(id);
 internal static string Format(SceneKeyChannel c,double[] v)
 {
  var inv=CultureInfo.InvariantCulture;if(c.Kind==SceneKeyKind.Switch)return v[0]>=.5?"On":"Off";
  return c.Id switch
  {
   "fog.colour" or "blood.colour"=>$"#{(int)Math.Round(v[0]*255):X2}{(int)Math.Round(v[1]*255):X2}{(int)Math.Round(v[2]*255):X2}",
   "blood.amount" or "blood.pool" or "blood.splatter" or "blood.droplets"=>v[0].ToString("0.##",inv)+"×",
   "blood.hold" or "wave.hold"=>v[0].ToString("0.#",inv)+" s",
   "wave.speed"=>v[0].ToString("0.#",inv)+" m/s",
   "wave.reach" or "wave.softness"=>v[0].ToString("0.#",inv)+" m",
   "sun.azimuth" or "sun.elevation" or "sun.softness" or "sky.moon-size"=>v[0].ToString("0.#",inv)+"°",
   FocusTracking.Channel=>FocusTracking.Name((int)v[0]),
   "fog.start" or "fog.height" or "lens.focus"=>(v[0]/100).ToString("0.##",inv)+" m",
   "shafts.range" or "dust.range"=>v[0].ToString("0.#",inv)+" m",
   "clouds.base"=>v[0].ToString("0",inv)+" m",
   "clouds.wind" or "rain.wind"=>v[0].ToString("0.#",inv)+" m/s",
   "clouds.direction" or "rain.direction"=>v[0].ToString("0.#",inv)+"°",
   "dust.size"=>v[0].ToString("0.#",inv)+" mm",
   "look.exposure" or "look.auto-compensation"=>(v[0]>=0?"+":"")+v[0].ToString("0.00",inv)+" EV",
   "look.auto-speed"=>v[0].ToString("0.#",inv)+" EV/s",
   "look.grain-size"=>v[0].ToString("0.##",inv)+" px",
   "lens.blur-strength"=>v[0].ToString("0.#",inv)+"×",
   "rain.lightning-interval"=>v[0].ToString("0.#",inv)+" s",
   "lens.aperture"=>"f/"+v[0].ToString("0.#",inv),
   _=>v[0].ToString("0.###",inv)
  };
 }
}
