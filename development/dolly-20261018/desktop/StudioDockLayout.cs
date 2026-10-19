using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// A tab has one owner. Moving it re-parents the same control, preserving its selection, scroll and editing state.
sealed class StudioDockState
{
 public string Format {get;set;}="mvm-studio-layout-1";
 public Dictionary<string,List<string>> Hosts {get;set;}=new(){["left"]=[],["right"]=["scene","campaths","free","view","look"],["bottom"]=["timeline"]};
 public Dictionary<string,string> Selected {get;set;}=new(){["right"]="scene",["bottom"]="timeline"};
 public static readonly string[] HostIds=["left","right","bottom"],TabIds=["scene","campaths","free","view","look","timeline"];
 public static StudioDockState Normalize(StudioDockState? input)
 {
  var output=new StudioDockState();if(input is null||input.Format!=output.Format||input.Hosts is null)return output;
  var seen=new HashSet<string>();foreach(var host in HostIds)output.Hosts[host]=input.Hosts.TryGetValue(host,out var tabs)&&tabs is not null?[..tabs.Where(id=>id is not null&&TabIds.Contains(id)&&seen.Add(id))]:[];
  foreach(var id in TabIds)if(seen.Add(id))output.Hosts[id=="timeline"?"bottom":"right"].Add(id);
  output.Selected.Clear();foreach(var host in HostIds)if(output.Hosts[host].Count>0)output.Selected[host]=input.Selected is not null&&input.Selected.TryGetValue(host,out var id)&&output.Hosts[host].Contains(id)?id:output.Hosts[host][0];return output;
 }
}
sealed class StudioDockLayout
{
 const string DragFormat="VALORANT-MVM/studio-tab";
 readonly Dictionary<string,TabControl> tabs=[];readonly Dictionary<string,Border> hosts=[];readonly Dictionary<string,TextBlock> empty=[];readonly Dictionary<string,TabItem> items=[];readonly string? path;bool restoring;
 static readonly Brush Panel=TimelineInk.B(0xFF1C1C1C),Line=TimelineInk.B(0xFF383838),DropInk=TimelineInk.B(0xFF6B9DCB),Muted=TimelineInk.B(0xFF929292);
 public event Action? Changed;public event Action<string>? SaveFailed;
 public static string DefaultPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VALORANT Movie Maker","studio-layout.json");
 public StudioDockLayout(string? path)
 {
  this.path=path;
  foreach(var id in StudioDockState.HostIds)
  {
   var control=new TabControl{Name="DockHost"+id,BorderThickness=new(0),Padding=new(0),Background=Panel,AllowDrop=true};tabs[id]=control;
   var label=new TextBlock{Text=id=="left"?"Dock left":id=="right"?"Drop tabs here\nto dock in Details":"Drop tabs here to dock below the viewport",TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Foreground=Muted,FontSize=11,Margin=new(5),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};if(id=="left"){label.TextWrapping=TextWrapping.NoWrap;label.LayoutTransform=new RotateTransform(-90);label.ToolTip="Drag a tab here to dock it on the left.";}empty[id]=label;
   var grid=new Grid();grid.Children.Add(control);grid.Children.Add(label);var border=new Border{Background=Panel,BorderBrush=Line,BorderThickness=new(0),Child=grid,AllowDrop=true};hosts[id]=border;
   border.DragOver+=(s,e)=>{if(!CanDrop(e)){e.Effects=DragDropEffects.None;return;}border.BorderBrush=DropInk;border.BorderThickness=new(1);e.Effects=DragDropEffects.Move;e.Handled=true;};
   border.DragLeave+=(s,e)=>{border.BorderBrush=Line;border.BorderThickness=new(0);};
   border.Drop+=(s,e)=>{border.BorderBrush=Line;border.BorderThickness=new(0);if(!CanDrop(e))return;var moved=(string)e.Data.GetData(DragFormat);var over=Ancestor<TabItem>(e.OriginalSource as DependencyObject);Move(moved,id,over is null?-1:control.Items.IndexOf(over));e.Handled=true;};
   control.SelectionChanged+=(s,e)=>{if(e.OriginalSource!=control||restoring)return;Persist();};
  }
 }
 static T? Ancestor<T>(DependencyObject? child)where T:DependencyObject{while(child is not null){if(child is T value)return value;child=child is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(child):LogicalTreeHelper.GetParent(child);}return null;}
 bool CanDrop(DragEventArgs e)=>e.Data.GetDataPresent(DragFormat)&&e.Data.GetData(DragFormat) is string id&&items.ContainsKey(id);
 public Border Host(string id)=>hosts[id];
 internal static ScrollViewer ScrollableTimeline(FrameworkElement content)
 {
  // The same timeline can live in a narrow side dock. Scroll the transport and players together with its tracks.
  content.MinWidth=760;return new ScrollViewer{Name="TimelineDockScroller",Content=content,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch,CanContentScroll=false};
 }
 public bool IsEmpty(string host)=>tabs[host].Items.Count==0;
 public string Location(string id)=>tabs.FirstOrDefault(p=>p.Value.Items.Contains(items[id])).Key??"";
 public void Select(string id)
 {if(!items.TryGetValue(id,out var item))return;var host=tabs.Values.FirstOrDefault(t=>t.Items.Contains(item));if(host is not null)host.SelectedItem=item;}
 public void Register(string id,string title,UIElement content)
 {
  if(!StudioDockState.TabIds.Contains(id)||items.ContainsKey(id))throw new InvalidOperationException("Unknown or duplicate dock tab.");
  var header=new TextBlock{Text=title,Padding=new(0),FontWeight=FontWeights.SemiBold,ToolTip="Drag to move this tab to the left, Details or bottom. Right-click for docking options."};
  var item=new TabItem{Name="DockTab"+id,Header=header,Content=content,Padding=new(0),HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};items[id]=item;
  Point start=default;header.PreviewMouseLeftButtonDown+=(s,e)=>start=e.GetPosition(header);header.MouseMove+=(s,e)=>{if(e.LeftButton!=MouseButtonState.Pressed)return;var now=e.GetPosition(header);if(Math.Abs(now.X-start.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(now.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance)return;DragDrop.DoDragDrop(header,new DataObject(DragFormat,id),DragDropEffects.Move);};
  var menu=new ContextMenu();foreach(var host in StudioDockState.HostIds){var target=host;var entry=new MenuItem{Header="Move to "+(host=="right"?"Details":host=="left"?"left":"bottom")};entry.Click+=(s,e)=>Move(id,target);menu.Items.Add(entry);}header.ContextMenu=menu;
 }
 public void Restore()
 {
  StudioDockState? state=null;if(path is not null&&File.Exists(path))try{var info=new FileInfo(path);if(info.Length<=64*1024)state=JsonSerializer.Deserialize<StudioDockState>(File.ReadAllBytes(path));}catch(Exception error)when(error is JsonException or IOException or UnauthorizedAccessException){}
  Apply(StudioDockState.Normalize(state));
 }
 internal void Apply(StudioDockState state)
 {
  state=StudioDockState.Normalize(state);restoring=true;try{foreach(var host in tabs.Values)host.Items.Clear();foreach(var host in StudioDockState.HostIds){foreach(var id in state.Hosts[host])if(items.TryGetValue(id,out var item))tabs[host].Items.Add(item);if(state.Selected.TryGetValue(host,out var selected)&&items.TryGetValue(selected,out var selectedItem))tabs[host].SelectedItem=selectedItem;}}finally{restoring=false;}Refresh();
 }
 public void Move(string id,string host,int index=-1)
 {
  if(!items.TryGetValue(id,out var item)||!tabs.TryGetValue(host,out var destination))return;var source=tabs.Values.FirstOrDefault(t=>t.Items.Contains(item));var old=source?.Items.IndexOf(item)??-1;
  restoring=true;try{source?.Items.Remove(item);if(source==destination&&index>old)index--;if(index<0||index>destination.Items.Count)index=destination.Items.Count;destination.Items.Insert(index,item);destination.SelectedItem=item;}finally{restoring=false;}Refresh();Persist();
 }
 public StudioDockState Snapshot()=>StudioDockState.Normalize(new(){Hosts=tabs.ToDictionary(p=>p.Key,p=>p.Value.Items.Cast<TabItem>().Select(item=>items.First(k=>ReferenceEquals(k.Value,item)).Key).ToList()),Selected=tabs.Where(p=>p.Value.SelectedItem is TabItem).ToDictionary(p=>p.Key,p=>items.First(k=>ReferenceEquals(k.Value,p.Value.SelectedItem)).Key)});
 void Refresh(){foreach(var id in StudioDockState.HostIds){empty[id].Visibility=IsEmpty(id)?Visibility.Visible:Visibility.Collapsed;tabs[id].Visibility=IsEmpty(id)?Visibility.Hidden:Visibility.Visible;}Changed?.Invoke();}
 void Persist()
 {
  if(path is null)return;var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(Snapshot(),new JsonSerializerOptions{WriteIndented=true}));File.Move(temporary,path,true);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){SaveFailed?.Invoke("Panel layout could not be saved: "+error.Message);}
  finally{try{if(File.Exists(temporary))File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }
 public void Reset(){Apply(new());Persist();}
}
