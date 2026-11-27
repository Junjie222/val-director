using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;
// Clip hunter view of the Moments panel (HunterIndex.cs): every kill in a compact table. Click a column header to sort (again to reverse),
// toggle chips to filter, click a row to jump 2 s before that kill with the killer selected. Session preference, not saved in projects.
sealed partial class MomentsPanel
{
 readonly StackPanel hunter=new(){Name="HunterList",Margin=new(0,2,0,6)};bool hunterMode;string sortKey="Time";bool sortDescending;
 static readonly HashSet<string> chips=[];
 public event Action<HunterRow>? KillActivated;
 internal bool HunterMode=>hunterMode;internal IReadOnlyList<HunterRow> HunterShown {get;private set;}=[];
 internal void SetHunterForChecks(bool on,string? sort=null,bool descending=false,IEnumerable<string>? filters=null){hunterMode=on;if(sort is not null){sortKey=sort;sortDescending=descending;}if(filters is not null){chips.Clear();foreach(var f in filters)chips.Add(f);}ShowMode();}
 internal void ActivateHunterRowForChecks(int index){if(index<HunterShown.Count)KillActivated?.Invoke(HunterShown[index]);}
 static readonly (string Key,string Label,double Width,string Tip)[] Columns=
 [("Time","Time",50,"Replay time of the kill"),("Kill","Killer",0,"Recorded killer (the victim is in the row tooltip)"),("Weapon","Weapon",58,"Recorded weapon"),("Dist","m",34,"Killer to victim distance at the kill, recorded positions"),
  ("Flick","°/s",40,"Derived: peak view-turn rate in the 250 ms before the kill (recorded view angles; a guide, not a measurement)"),("Ammo","Ammo",42,"Rounds left after the killer's last recorded shot (none for abilities and knives)"),("Flags","",38,"H headshot · W wallbang · L last bullet · 2+ multi-kill in the round")];
 static readonly (string Key,string Label,Func<HunterRow,bool> Keep)[] Chips=[("Head","Head",r=>r.Headshot),("Wall","Wallbang",r=>r.Wallbang),("Last","Last bullet",r=>r.LastBullet),("Multi","Multi",r=>r.StreakInRound>=2),("Flick","Fast flick",r=>r.FlickDegPerS>=600)];
 void ToggleHunter(){hunterMode=!hunterMode;ShowMode();}
 void ShowMode()
 {
  scroller.Content=hunterMode?hunter:rows;hunterButton.Foreground=hunterMode?Props.Ink("Accent",0xFF0E70E0):Props.Text;
  if(hunterMode)RebuildHunter();else count.Text=Shown.Count==all.Count?Shown.Count.ToString(TimelineInk.Inv):$"{Shown.Count} / {all.Count}";
 }
 static ShotEvents? TryShots(){try{return ShotEvents.LoadBundled();}catch(Exception e) when(e is InvalidDataException or IOException or UnauthorizedAccessException){return null;}}
 static double? SortValue(HunterRow r,string key)=>key switch{"Dist"=>r.DistanceM,"Flick"=>r.FlickDegPerS,"Ammo"=>r.AmmoLeft,"Flags"=>(r.Headshot?4:0)+(r.Wallbang?2:0)+(r.LastBullet?1:0)+r.StreakInRound*.1,_=>r.TimeMs};
 string HunterPlayerName(MatchData mt,int player)=>sandbox is { } sb?sb.Name(player):MatchMoments.Name(mt,player);
 void RebuildHunter()
 {
  hunter.Children.Clear();if(match is null)return;var mt=match;var all=sandbox is { } sb?sb.HunterRows:HunterIndex.For(mt,TryShots());
  IEnumerable<HunterRow> shown=all;foreach(var c in Chips)if(chips.Contains(c.Key))shown=shown.Where(c.Keep);
  shown=sortKey is "Kill" or "Weapon"?(sortDescending?shown.OrderByDescending(r=>sortKey=="Kill"?HunterPlayerName(mt,r.Killer):r.Weapon):shown.OrderBy(r=>sortKey=="Kill"?HunterPlayerName(mt,r.Killer):r.Weapon)).ThenBy(r=>r.TimeMs)
   // Dashes (missing values) always sort last.
   :(sortDescending?shown.OrderBy(r=>SortValue(r,sortKey) is null).ThenByDescending(r=>SortValue(r,sortKey)):shown.OrderBy(r=>SortValue(r,sortKey) is null).ThenBy(r=>SortValue(r,sortKey))).ThenBy(r=>r.TimeMs);
  HunterShown=[..shown];count.Text=HunterShown.Count==all.Count?$"{all.Count} kills":$"{HunterShown.Count} / {all.Count} kills";
  var chipRow=new WrapPanel{Margin=new(8,4,8,4)};
  foreach(var c in Chips)
  {
   var on=chips.Contains(c.Key);var chip=new Border{Name="HunterChip"+c.Key,CornerRadius=new(9),Padding=new(8,1,8,2),Margin=new(0,0,4,4),Cursor=Cursors.Hand,Focusable=false,
    Background=on?Props.Ink("Accent",0xFF0E70E0):TimelineInk.B(0x14FFFFFF),BorderBrush=on?Props.Ink("Accent",0xFF0E70E0):TimelineInk.B(0x33FFFFFF),BorderThickness=new(1),
    Child=new TextBlock{Text=c.Label,FontSize=10.5,Foreground=on?Brushes.White:Props.Text}};
   chip.MouseLeftButtonDown+=(s,e)=>{if(chips.Contains(c.Key))chips.Remove(c.Key);else chips.Add(c.Key);RebuildHunter();e.Handled=true;};chipRow.Children.Add(chip);
  }
  hunter.Children.Add(chipRow);hunter.Children.Add(Line(null,mt));
  if(HunterShown.Count==0){hunter.Children.Add(new TextBlock{Text=all.Count==0?"No kills in this clip.":"No kills match the filter.",Foreground=Props.Muted,FontSize=11,Margin=new(10,8,10,8)});return;}
  foreach(var r in HunterShown)hunter.Children.Add(Line(r,mt));
 }
 Grid Cells(){var g=new Grid{Height=22};foreach(var c in Columns)g.ColumnDefinitions.Add(new(){Width=c.Width==0?new GridLength(1,GridUnitType.Star):new GridLength(c.Width)});return g;}
 // r null = the header row.
 Border Line(HunterRow? r,MatchData mt)
 {
  var g=Cells();
  for(var i=0;i<Columns.Length;i++)
  {
   var c=Columns[i];var text=r is null?c.Label+(sortKey==c.Key?(sortDescending?" ▼":" ▲"):""):c.Key switch
   {
    "Time"=>TimelineInk.Clock(r.TimeMs,false),"Kill"=>HunterPlayerName(mt,r.Killer),"Weapon"=>Short(r.Weapon),"Dist"=>Num(r.DistanceM,"0"),"Flick"=>Num(r.FlickDegPerS,"0"),
    "Ammo"=>r.AmmoLeft?.ToString(TimelineInk.Inv)??"–",_=>string.Concat(r.Headshot?"H":"",r.Wallbang?"W":"",r.LastBullet?"L":"",r.StreakInRound>=2?r.StreakInRound.ToString(TimelineInk.Inv):"")
   };
   var t=new TextBlock{Text=text,FontSize=r is null?10:11,FontWeight=r is null?FontWeights.SemiBold:FontWeights.Normal,Foreground=r is null||c.Key is "Time" or "Dist" or "Flick" or "Ammo"?Props.Muted:Props.Text,VerticalAlignment=VerticalAlignment.Center,
    TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(i==0?10:4,0,4,0),HorizontalAlignment=c.Key is "Dist" or "Flick" or "Ammo"?HorizontalAlignment.Right:HorizontalAlignment.Left,ToolTip=r is null?c.Tip:null};
   if(r is null){var key=c.Key;t.Cursor=Cursors.Hand;t.MouseLeftButtonDown+=(s,e)=>{if(sortKey==key)sortDescending=!sortDescending;else{sortKey=key;sortDescending=key is "Dist" or "Flick" or "Flags";}RebuildHunter();e.Handled=true;};}
   Grid.SetColumn(t,i);g.Children.Add(t);
  }
  var row=new Border{Child=g,Margin=new(4,0,4,0),CornerRadius=new(2),Background=Brushes.Transparent,Focusable=false,Tag=r};
  if(r is not null)
  {
   row.Cursor=Cursors.Hand;row.ToolTip=$"{HunterPlayerName(mt,r.Killer)} killed {HunterPlayerName(mt,r.Victim)}\n{(sandbox is not null?"Clip":$"Round {r.Round}")} · {r.Weapon}{(r.Headshot?" · headshot":"")}{(r.Wallbang?" · wallbang":"")}{(r.SinceLastKillMs is { } gap?$" · {gap/1000d:0.0} s after their previous kill":"")}\nClick: go 2 s before with the killer selected";
   row.MouseEnter+=(s,e)=>row.Background=TimelineInk.B(0x1EFFFFFF);row.MouseLeave+=(s,e)=>row.Background=Brushes.Transparent;
   row.MouseLeftButtonDown+=(s,e)=>{KillActivated?.Invoke(r);e.Handled=true;};
  }
  return row;
 }
 static string Num(double? v,string format)=>v is { } x?x.ToString(format,TimelineInk.Inv):"–";
 static string Short(string weapon){if(weapon.StartsWith("Ability_",StringComparison.Ordinal))return "Ability";var w=weapon.Split('/','.','_').LastOrDefault(s=>s.Length>0)??weapon;return w.Length>10?w[..10]:w;}
}
