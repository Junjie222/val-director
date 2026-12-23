using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// "Render clips": tick kills or moments, choose how they are seen, and each becomes its own file.
sealed class ClipsDialog:Window
{
 internal sealed record Request(ClipPlan[] Clips,PlayerView View,bool Crosshair,int? SlowRecipe,bool Join,DeliveryPreset? Preset);
 internal sealed record Source(IReadOnlyList<ClipPick> Kills,IReadOnlyList<ClipPick> Moments,IReadOnlyList<(int Player,string Name)> Players,int SelectedPlayer,PlayerView View,bool Crosshair,long FirstMs,long LastMs,Func<int,long,(long Start,long End)?>? Life);
 static double lead=2,tail=1.2;static int slow,kind;static bool join;// kept while the app runs
 readonly Source source;readonly HashSet<ClipPick> picked=[];readonly StackPanel rows=new(){Name="ClipRows"};readonly TextBlock summary=new(){Name="ClipSummary",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 readonly Segmented kinds=new("ClipKind"),views=new("ClipView");readonly ComboBox players=new(){Name="ClipPlayer",Focusable=false},slowness=new(){Name="ClipSlow",Focusable=false},preset=new(){Name="ClipPreset",Focusable=false};readonly CheckBox all=new(){Name="ClipAll",Content="All",Focusable=false,VerticalAlignment=VerticalAlignment.Center};
 readonly ValueField before=new("ClipBefore",0,ClipPlanner.MaxLeadS,.1,1," s"),after=new("ClipAfter",0,ClipPlanner.MaxTailS,.1,1," s");readonly CheckBox crosshair=new(){Name="ClipCrosshair",Content="Crosshair",Focusable=false},joined=new(){Name="ClipJoin",Content="Also one movie of all clips",Focusable=false};
 readonly Button go;readonly IReadOnlyList<DeliveryPreset> deliveries;readonly bool ready;bool syncing;
 internal Request? Result {get;private set;}
 IReadOnlyList<ClipPick> Listed=>kinds.Selected==1?source.Moments:source.Kills;
 IEnumerable<ClipPick> Shown=>players.SelectedIndex<=0?Listed:Listed.Where(p=>p.Player==source.Players[players.SelectedIndex-1].Player);
 internal ClipsDialog(Window owner,Source source,ClipPick? only=null)
 {
  this.source=source;Owner=owner;Title="Render clips";Width=760;Height=620;MinWidth=640;MinHeight=420;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;Background=(Brush)Application.Current.FindResource("Panel");StudioWindow.DarkTitle(this);
  var root=new DockPanel();Content=root;var gaps=new MatchGapsLine(this,false);DockPanel.SetDock(gaps,Dock.Top);root.Children.Add(gaps);var footer=new DockPanel{Margin=new(16,10,16,14)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
  var actions=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);actions.Children.Add(new Button{Content="Cancel",MinWidth=90,IsCancel=true});
  go=new Button{Name="ClipsConfirm",Content="Render",MinWidth=110,IsDefault=true,Margin=new(6,0,0,0),Style=Application.Current.TryFindResource("Primary") as Style};go.Click+=(s,e)=>Accept();actions.Children.Add(go);summary.Foreground=Props.Muted;footer.Children.Add(summary);
  var grid=new Grid{Margin=new(10,8,10,0)};grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=new GridLength(12)});grid.ColumnDefinitions.Add(new(){Width=new GridLength(320)});root.Children.Add(grid);
  var left=new DockPanel();grid.Children.Add(left);var bar=new DockPanel{Margin=new(6,0,6,6),LastChildFill=false};DockPanel.SetDock(bar,Dock.Top);left.Children.Add(bar);
  kinds.Add("Kills","Every kill in the replay","ClipKindKills");kinds.Add("Moments","Multi-kills, clutches and other highlights","ClipKindMoments");bar.Children.Add(kinds);players.Width=150;players.Margin=new(8,0,0,0);bar.Children.Add(players);DockPanel.SetDock(all,Dock.Right);bar.Children.Add(all);
  left.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  var right=new StackPanel();var settings=new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetColumn(settings,2);grid.Children.Add(settings);
  var clip=Props.Section(right,"Clip",true,"ClipSection");Props.DialogRow(clip,"Before",before,"Seconds before the first kill");Props.DialogRow(clip,"After",after,"Seconds after the last kill. A first person clip ends when the player dies.");
  views.Add("First person","The player's own view","ClipViewFirstPerson");views.Add("Follow","From behind the player","ClipViewFollow");views.Add("Wide","From outside, following the player","ClipViewWide");Props.DialogRow(clip,"View",views);
  slowness.ItemsSource=new[]{"Project speed"}.Concat(TimeCurve.Recipes.Select(r=>"Slow motion: "+r)).ToArray();Props.DialogRow(clip,"Speed",slowness,"Slows down around every kill. Project speed keeps the ramps on the timeline.");crosshair.Margin=new(Props.LabelWidth,3,0,3);clip.Children.Add(crosshair);
  var output=Props.Section(right,"Output",true,"ClipOutputSection");IReadOnlyList<DeliveryPreset> saved=[];try{saved=DeliveryPreset.Saved();}catch(InvalidDataException){}deliveries=[..DeliveryPreset.Included,..saved];
  preset.ItemsSource=new[]{"As in Render"}.Concat(deliveries.Select(d=>d.Name)).ToArray();Props.DialogRow(output,"Format",preset,"Size, frame rate and file format. Quality, motion blur and folder come from the Render window.");joined.Margin=new(Props.LabelWidth,3,0,3);output.Children.Add(joined);
  syncing=true;kinds.Selected=only is null?kind:source.Kills.Contains(only)?0:1;FillPlayers();if(only is not null)players.SelectedIndex=0;
  before.SetValue(lead);after.SetValue(tail);views.Selected=(int)source.View;crosshair.IsChecked=source.Crosshair;slowness.SelectedIndex=Math.Clamp(slow,0,TimeCurve.Recipes.Length);joined.IsChecked=join;preset.SelectedIndex=0;syncing=false;
  foreach(var p in only is null?Shown:[only])picked.Add(p);
  kinds.SelectionChanged+=i=>{picked.Clear();foreach(var p in Shown)picked.Add(p);Fill();};players.SelectionChanged+=(s,e)=>{if(syncing)return;picked.Clear();foreach(var p in Shown)picked.Add(p);Fill();};
  all.Click+=(s,e)=>{var on=all.IsChecked==true;foreach(var p in Shown)if(on)picked.Add(p);else picked.Remove(p);Fill();};
  before.ValueChanged+=v=>Update();after.ValueChanged+=v=>Update();views.SelectionChanged+=i=>Update();slowness.SelectionChanged+=(s,e)=>Update();preset.SelectionChanged+=(s,e)=>Update();joined.Click+=(s,e)=>Update();
  ready=true;Fill();
 }
 void FillPlayers()
 {
  players.ItemsSource=new[]{"Everyone"}.Concat(source.Players.Select(p=>p.Name)).ToArray();var own=source.Players.ToList().FindIndex(p=>p.Player==source.SelectedPlayer);players.SelectedIndex=own>=0&&Listed.Any(p=>p.Player==source.SelectedPlayer)?own+1:0;
 }
 void Fill()
 {
  rows.Children.Clear();var shown=Shown.ToArray();
  if(shown.Length==0)rows.Children.Add(new TextBlock{Text=kinds.Selected==1?"No moments here.":"No kills here.",Foreground=Props.Muted,Margin=new(10,8,10,8)});
  foreach(var p in shown)
  {
   var pick=p;var line=new Grid{Height=24};foreach(var width in new[]{26d,62,34,120,0})line.ColumnDefinitions.Add(new(){Width=width==0?new GridLength(1,GridUnitType.Star):new GridLength(width)});
   var box=new CheckBox{IsChecked=picked.Contains(p),Focusable=false,VerticalAlignment=VerticalAlignment.Center,Margin=new(6,0,0,0)};line.Children.Add(box);
   void Cell(int column,string text,bool muted){var t=new TextBlock{Text=text,FontSize=11.5,Foreground=muted?Props.Muted:Props.Text,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(4,0,4,0)};Grid.SetColumn(t,column);line.Children.Add(t);}
   Cell(1,TimelineInk.Clock(p.StartMs,false),true);Cell(2,p.Round>0?"R"+p.Round:"",true);Cell(3,p.PlayerName,false);Cell(4,p.What,false);
   void Set(bool on){if(on)picked.Add(pick);else picked.Remove(pick);box.IsChecked=on;Update();}
   var row=new Border{Child=line,Background=Brushes.Transparent,CornerRadius=new(2),Cursor=Cursors.Hand,Tag=p};box.Click+=(s,e)=>Set(box.IsChecked==true);row.MouseLeftButtonDown+=(s,e)=>{Set(!picked.Contains(pick));e.Handled=true;};
   row.MouseEnter+=(s,e)=>row.Background=TimelineInk.B(0x1EFFFFFF);row.MouseLeave+=(s,e)=>row.Background=Brushes.Transparent;rows.Children.Add(row);
  }
  Update();
 }
 ClipPlan[] Plan()=>ClipPlanner.Build(picked,before.Value,after.Value,source.FirstMs,source.LastMs,views.Selected==0?source.Life:null);
 void Update()
 {
  if(!ready)return;var shown=Shown.ToArray();all.IsChecked=shown.Length>0&&shown.All(picked.Contains)?true:shown.Any(picked.Contains)?null:false;all.IsEnabled=shown.Length>0;crosshair.IsEnabled=views.Selected==0;
  var chosen=preset.SelectedIndex>0?deliveries[preset.SelectedIndex-1]:null;var format=chosen is null?RenderSettings.Format:ExportFormats.Parse(chosen.Format)??ExportFormat.H264;joined.IsEnabled=ExportFormats.Of(format).Movie;
  ClipPlan[] plan;try{plan=Plan();}catch(InvalidDataException error){summary.Text=error.Message;go.IsEnabled=false;return;}
  var seconds=plan.Sum(c=>Seconds(c,chosen));var size=chosen is null?RenderSettings.SizeLabel:$"{chosen.Width} × {chosen.Height}";var fps=chosen?.FrameRate??RenderSettings.FrameRate.ToString();
  summary.Text=plan.Length==0?"Pick at least one.":$"{(plan.Length==1?"1 clip":plan.Length+" clips")} · {TimelineInk.Clock((long)(seconds*1000),false)} · {size} · {fps} fps · {ExportFormats.Of(format).Label}";go.IsEnabled=plan.Length>0;
 }
 double Seconds(ClipPlan clip,DeliveryPreset? chosen)
 {
  if(slowness.SelectedIndex<=0)return TimeCurve.Active(RenderSettings.TimeCurve)?TimeCurve.MovieSeconds(RenderSettings.TimeCurve!,VideoFrameRate.Parse("30"),clip.StartMs,clip.EndMs):clip.Seconds/RenderSettings.Speed;
  return clip.KillsMs.Length==0?clip.Seconds:TimeCurve.MovieSeconds(ClipPlanner.SlowKills(clip.KillsMs,slowness.SelectedIndex-1),VideoFrameRate.Parse("30"),clip.StartMs,clip.EndMs);
 }
 void Accept()
 {
  if(!before.CommitPending()||!after.CommitPending())return;var plan=Plan();if(plan.Length==0)return;lead=before.Value;tail=after.Value;slow=slowness.SelectedIndex;kind=kinds.Selected;join=joined.IsChecked==true;
  Result=new(plan,(PlayerView)views.Selected,crosshair.IsChecked==true&&views.Selected==0,slowness.SelectedIndex>0?slowness.SelectedIndex-1:null,joined.IsEnabled&&joined.IsChecked==true,preset.SelectedIndex>0?deliveries[preset.SelectedIndex-1]:null);DialogResult=true;
 }
}
