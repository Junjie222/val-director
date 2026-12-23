using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace ValorantMvm;

// Skin browser: search and weapon filter over the catalog, one row per skin, variants of the skin in focus below. Rows do not take keyboard
// focus, so Space and the other studio shortcuts keep working after a click.
sealed class CinematicSkinPanel : StackPanel
{
 readonly Func<int> player;readonly Func<string> playerLabel;readonly Func<IReadOnlyList<CineSkinOverride>?> get;readonly Action<string,string?> set;readonly Action reset;
 readonly TextBox search=new(){Name="CinematicSkinSearch",FontSize=11.5,MinHeight=22,Padding=new(2,1,2,1),VerticalContentAlignment=VerticalAlignment.Center};
 readonly ComboBox weapon=new(){Name="CinematicSkinWeapon",Focusable=false,DisplayMemberPath="Label"};
 readonly StackPanel list=new(){Name="CinematicSkinChoice"};
 readonly ScrollViewer scroll=new(){Name="CinematicSkinList",MaxHeight=264,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};
 readonly ComboBox variant=new(){Name="CinematicSkinVariant",Focusable=false,DisplayMemberPath="Variant"};
 readonly TextBlock note;bool updating;string? shownLabel;int shownPlayer=-1;string? shownFilter,shownFocus,shownQuery;IReadOnlyList<CineSkinOverride>? shownSelections;string focus="Melee";
 // Where keyboard focus goes after searching (the viewport); otherwise the search box would keep swallowing shortcuts.
 internal Action? LeaveSearch;
 internal sealed record WeaponChoice(string Code,string Label);
 internal sealed record SkinRow(string Weapon,string Name,string? Key,int Variants,bool Applied,bool ThirdPerson);
 internal const string Recorded="Recorded skin",Missing="Saved skin (unavailable)",PovOnly="POV only",NoMatches="No matching skins";
 const string AllWeapons="";
 static readonly ControlTemplate RowTemplate=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ToggleButton">
  <Border x:Name="B" Background="Transparent" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Center"/></Border>
  <ControlTemplate.Triggers>
   <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#2A2A2A"/></Trigger>
   <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="{Binding BorderBrush,RelativeSource={RelativeSource TemplatedParent}}"/></Trigger>
  </ControlTemplate.Triggers>
 </ControlTemplate>
 """);
 internal CinematicSkinPanel(Func<int> player,Func<string> playerLabel,Func<IReadOnlyList<CineSkinOverride>?> get,Action<string,string?> set,Action reset)
 {
  this.player=player;this.playerLabel=playerLabel;this.get=get;this.set=set;this.reset=reset;Name="CinematicSkinPanel";
  var body=Props.Section(this,"Weapon skins",true,"CinematicSkinsSection",Summary);
  Props.Buttons(body,"Show",Props.Command("Knives","CinematicSkinKnives",()=>{
   search.Clear();
   weapon.SelectedItem=weapon.Items.Cast<WeaponChoice>().FirstOrDefault(w=>w.Code=="Melee");
   scroll.ScrollToTop();
   Leave();
  },"Show all available knives."));
  Props.Row(body,"Search",search,"Filter by skin, weapon or variant name. Enter returns to the viewport; Esc clears.");Props.Row(body,"Weapon",weapon,"Show one weapon or knife, or all of them.");
  body.Children.Add(new Border{Child=scroll,BorderBrush=TimelineInk.B(0xFF2E2E2E),BorderThickness=new(1),Background=TimelineInk.B(0xFF161616),CornerRadius=new(4),Margin=new(0,4,6,6)});scroll.Content=list;
  Props.Row(body,"Variant",variant,"Available recovered upgrade levels and color variants of the selected skin.");
  note=Props.Note("");note.Name="CinematicSkinStatus";body.Children.Add(note);
  Props.Buttons(body,Props.Command("Use recorded","CinematicSkinRecorded",()=>{Leave();set(focus,null);},"Restore this player's recorded appearance for the weapon shown above."),Props.Command("Reset player","CinematicSkinResetPlayer",()=>{Leave();reset();},"Restore recorded appearances for all this player's weapons."));
  var hint=Props.Note("Applies in POV and to this player's held weapon in world views. A skin without a third-person model keeps the recorded look in world views. Dropped weapons, sounds and effects stay recorded.");hint.Name="CinematicSkinHint";hint.Visibility=Visibility.Collapsed;scroll.ToolTip=hint.Text;body.Children.Add(hint);
  var catalog=CinematicSkinCatalog.All;
  weapon.ItemsSource=new[]{new WeaponChoice(AllWeapons,$"All weapons ({catalog.Count})")}.Concat(catalog.GroupBy(s=>s.Weapon).Select(g=>new WeaponChoice(g.Key,$"{CinematicSkins.WeaponName(g.Key)} ({g.Count()})")).OrderBy(w=>w.Label,StringComparer.OrdinalIgnoreCase)).ToArray();
  weapon.SelectedIndex=0;
  weapon.SelectionChanged+=(s,e)=>{if(!updating)Sync();};
  search.TextChanged+=(s,e)=>{if(!updating)Sync();};
  search.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){Leave();e.Handled=true;}else if(e.Key==Key.Escape){search.Clear();Leave();e.Handled=true;}};
  variant.SelectionChanged+=(s,e)=>{if(!updating&&variant.SelectedItem is CinematicSkin choice)set(focus,choice.Key);};
  variant.DropDownClosed+=(s,e)=>Leave();
  // Past either end of the list the wheel keeps scrolling the Properties page.
  scroll.PreviewMouseWheel+=(s,e)=>{if(e.Delta>0?scroll.VerticalOffset>0:scroll.VerticalOffset<scroll.ScrollableHeight)return;e.Handled=true;((UIElement)scroll.Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta){RoutedEvent=MouseWheelEvent,Source=scroll});};
  Sync();
 }
 string Filter=>(weapon.SelectedItem as WeaponChoice)?.Code??AllWeapons;
 string Summary(){var own=get()?.Count(s=>s.Player==player())??0;return playerLabel()+(own>0?$" · {own} changed":"");}
 void Leave(){if(LeaveSearch is { } leave)leave();else if(IsKeyboardFocusWithin)Keyboard.ClearFocus();}
 internal void Sync()
 {
  var selections=get();var selectedPlayer=player();var filter=Filter;var query=search.Text.Trim();if(filter!=AllWeapons)focus=filter;
  if(shownLabel==playerLabel()&&shownPlayer==selectedPlayer&&shownFilter==filter&&shownFocus==focus&&shownQuery==query&&ReferenceEquals(shownSelections,selections))return;
  updating=true;try
  {
   shownLabel=playerLabel();shownPlayer=selectedPlayer;shownFilter=filter;shownFocus=focus;shownQuery=query;shownSelections=selections;
   Rebuild(selections,selectedPlayer,filter,query);
   var options=CinematicSkinCatalog.All.Where(c=>c.Weapon==focus).ToArray();var selected=selections?.FirstOrDefault(s=>s.Player==selectedPlayer&&s.Weapon==focus);var selectedKey=focus=="Melee"?CinematicSkinCatalog.CanonicalKey(selected?.CosmeticKey):selected?.CosmeticKey;var current=options.FirstOrDefault(c=>c.Key==selectedKey);
   variant.ItemsSource=current is null?Array.Empty<CinematicSkin>():options.Where(c=>c.Name==current.Name).ToArray();variant.SelectedItem=current;variant.IsEnabled=current is not null&&variant.Items.Count>1;
   note.Text=CinematicSkins.WeaponName(focus)+": "+(current is not null?current.Name+" · "+current.Variant+(current.ThirdPerson?"":"\nNo third-person model for this skin: world views show the recorded look."):selected is not null?"saved skin unavailable; showing the recorded skin.":"the skin from the match.");
   if(CinematicSkinCatalog.LoadFailure is { } failure)note.Text+="\n"+failure;
   Props.RefreshHeaders(this);
  }
  finally{updating=false;}
 }
 void Rebuild(IReadOnlyList<CineSkinOverride>? selections,int selectedPlayer,string filter,string query)
 {
  list.Children.Clear();var terms=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);bool Match(string text)=>terms.All(t=>text.Contains(t,StringComparison.OrdinalIgnoreCase));var any=false;
  // The catalog is already ordered by weapon name, then skin name.
  foreach(var group in CinematicSkinCatalog.All.GroupBy(c=>c.Weapon))
  {
   if(filter!=AllWeapons&&group.Key!=filter)continue;
   var label=CinematicSkins.WeaponName(group.Key);var saved=selections?.FirstOrDefault(s=>s.Player==selectedPlayer&&s.Weapon==group.Key);var selectedKey=group.Key=="Melee"?CinematicSkinCatalog.CanonicalKey(saved?.CosmeticKey):saved?.CosmeticKey;var applied=group.FirstOrDefault(c=>c.Key==selectedKey);var rows=new List<SkinRow>();
   if(Match(Recorded+" "+label))rows.Add(new(group.Key,Recorded,null,0,saved is null,true));
   if(saved is not null&&applied is null)rows.Add(new(group.Key,Missing,saved.CosmeticKey,0,true,false));
   foreach(var skin in group.GroupBy(c=>c.Name))if(Match(skin.Key+" "+label+" "+string.Join(" ",skin.Select(c=>c.Variant))))rows.Add(new(group.Key,skin.Key,(applied?.Name==skin.Key?applied:skin.First()).Key,skin.Count(),applied?.Name==skin.Key,skin.Any(c=>c.ThirdPerson)));
   if(rows.Count==0)continue;any=true;
   if(filter==AllWeapons)list.Children.Add(GroupHeader(label,saved is null?null:applied?.Name??Missing));
   foreach(var row in rows)list.Children.Add(RowButton(row));
  }
  if(!any){var empty=Props.Label(NoMatches,true);empty.Margin=new(8,6,8,6);list.Children.Add(empty);}
 }
 static Grid GroupHeader(string label,string? changed)
 {
  var grid=new Grid{Margin=new(6,5,6,1)};grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});grid.ColumnDefinitions.Add(new());
  var title=Props.Label(label,true,11);title.FontWeight=FontWeights.SemiBold;grid.Children.Add(title);
  if(changed is not null){var name=Props.Label(changed,true,10.5);name.TextAlignment=TextAlignment.Right;name.Margin=new(10,0,0,0);Grid.SetColumn(name,1);grid.Children.Add(name);}
  return grid;
 }
 ToggleButton RowButton(SkinRow row)
 {
  var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(16)});grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  if(row.Applied){var mark=Props.Label("",false,10);mark.FontFamily=new("Segoe MDL2 Assets");grid.Children.Add(mark);}
  var name=Props.Label(row.Name);if(row.Applied)name.FontWeight=FontWeights.SemiBold;name.ToolTip=row.Name;Grid.SetColumn(name,1);grid.Children.Add(name);
  if(RowDetail(row) is {Length:>0} detail){var text=Props.Label(detail,true,10.5);text.Margin=new(8,0,0,0);Grid.SetColumn(text,2);grid.Children.Add(text);}
  var b=new ToggleButton{Content=grid,Template=RowTemplate,BorderBrush=TimelineInk.B(row.Name==Recorded?0xFF242424:0xFF1C4A82),Tag=row,IsChecked=row.Applied,Focusable=false,Padding=new(6,2,6,2),MinHeight=20,HorizontalContentAlignment=HorizontalAlignment.Stretch,Foreground=Props.Text};
  AutomationProperties.SetName(b,row.Name);b.Click+=(s,e)=>Choose(b,row);return b;
 }
 internal static string RowDetail(SkinRow row)=>row.Variants==0?"":(row.ThirdPerson?"":PovOnly+" · ")+(row.Variants==1?"1 variant":row.Variants+" variants");
 void Choose(ToggleButton button,SkinRow row)
 {
  // The mark follows the project, not the click: a refused edit (during a render) leaves the row as it was.
  button.IsChecked=row.Applied;focus=row.Weapon;Leave();if(!row.Applied&&row.Name!=Missing)set(row.Weapon,row.Key);Sync();
 }
}
