using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace ValorantMvm;

// Overlays page: the kill feed, a caption and fades. They are part of the picture, so unlike the viewport overlays they are in every render.
sealed class TitlesPanel:StackPanel
{
 readonly CheckBox feed;readonly Segmented whose=new("KillFeedWhose");readonly ComboBox place;readonly TextBox caption=new(){Name="CaptionText",MaxLength=CineTitles.MaxCaption,FontSize=11.5,MinHeight=22,Padding=new(3,1,3,1)};
 readonly ValueField feedSize=new("KillFeedSize",CineTitles.MinSize*100,CineTitles.MaxSize*100,5,0,"%"),captionSize=new("CaptionSize",CineTitles.MinSize*100,CineTitles.MaxSize*100,5,0,"%"),fadeIn=new("FadeIn",0,CineTitles.MaxFade,.1,1,"s"){DragUnitsPerPixel=.02},fadeOut=new("FadeOut",0,CineTitles.MaxFade,.1,1,"s"){DragUnitsPerPixel=.02};
 readonly Func<CineTitles> get;readonly Action<CineTitles,string,object?> change;bool syncing;internal Action? LeaveText;
 internal TitlesPanel(Func<CineTitles> get,Action<CineTitles,string,object?> change,Action<object> cancel)
 {
  this.get=get;this.change=change;Name="TitlesPanel";
  var kills=Props.Section(this,"Kill feed",false,"KillFeedSection",()=>!get().KillFeed?"Off":get().SelectedPlayerOnly?"Selected player":"Everyone",()=>Set(t=>t with{KillFeed=false,SelectedPlayerOnly=false,KillFeedSize=1},"Kill feed reset."),()=>get() is var t&&(t.KillFeed||t.SelectedPlayerOnly||t.KillFeedSize!=1));
  feed=Props.Toggle(kills,"Show in the picture","KillFeedToggle",on=>Set(t=>t with{KillFeed=on},on?"Kill feed on.":"Kill feed off."),"The recorded kills in the top right corner, in the viewport and in every render");
  whose.Add("Everyone","Every kill");whose.Add("Selected","Only the selected player's kills");whose.SelectionChanged+=i=>Set(t=>t with{SelectedPlayerOnly=i==1},i==1?"Kill feed: only the selected player's kills.":"Kill feed: every kill.");Props.Row(kills,"Kills",whose);Slider(kills,"Size",feedSize,(t,v)=>t with{KillFeedSize=v/100},"Kill feed size changed.");
  var words=Props.Section(this,"Caption",false,"CaptionSection",()=>get().Caption is {Length:>0} c?c:"None",()=>Set(t=>t with{Caption="",CaptionPlace=0,CaptionSize=1},"Caption removed."),()=>get() is var t&&(t.Caption.Length>0||t.CaptionPlace!=0||t.CaptionSize!=1));
  Props.Row(words,"Text",caption,"One line over the picture, in the viewport and in every render");caption.LostKeyboardFocus+=(s,e)=>Commit();caption.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter){Commit();LeaveText?.Invoke();e.Handled=true;}else if(e.Key==Key.Escape){caption.Text=get().Caption;LeaveText?.Invoke();e.Handled=true;}};
  place=Props.Choice("CaptionPlace",CineTitles.Places,i=>Set(t=>t with{CaptionPlace=i},"Caption: "+CineTitles.Places[i].ToLowerInvariant()+"."));Props.Row(words,"Place",place);Slider(words,"Size",captionSize,(t,v)=>t with{CaptionSize=v/100},"Caption size changed.");
  var fades=Props.Section(this,"Fades",false,"FadesSection",()=>get() is var t&&t.FadeIn+t.FadeOut<=0?"None":$"{Props.Number(t.FadeIn,1)} s in · {Props.Number(t.FadeOut,1)} s out",()=>Set(t=>t with{FadeIn=0,FadeOut=0},"Fades removed."),()=>get() is var t&&t.FadeIn+t.FadeOut>0);
  Slider(fades,"Fade in",fadeIn,(t,v)=>t with{FadeIn=v},"Fade in changed.","From black at the start of a rendered clip; its sound fades with it");Slider(fades,"Fade out",fadeOut,(t,v)=>t with{FadeOut=v},"Fade out changed.","To black at the end of a rendered clip; its sound fades with it");
  void Slider(Panel parent,string label,ValueField field,Func<CineTitles,double,CineTitles> with,string note,string? tip=null){field.ValueChanged+=v=>Set(t=>with(t,Math.Round(v,4)),note,field.DragGesture);field.DragCancelled+=t=>cancel(t);Props.Row(parent,label,field,tip);}
  Sync();
 }
 void Set(Func<CineTitles,CineTitles> edit,string note,object? gesture=null){if(!syncing&&get() is var before&&edit(before) is var after&&after!=before)change(after,note,gesture);}
 void Commit(){var text=CineTitles.CleanCaption(caption.Text);Set(t=>t with{Caption=text},text.Length==0?"Caption removed.":"Caption: "+text);caption.Text=get().Caption;}
 internal void TypeForChecks(string text){caption.Text=text;Commit();}
 internal void Sync()
 {
  syncing=true;try{var t=get();feed.IsChecked=t.KillFeed;whose.Selected=t.SelectedPlayerOnly?1:0;whose.IsEnabled=feedSize.IsEnabled=t.KillFeed;feedSize.SetValue(t.KillFeedSize*100);if(!caption.IsKeyboardFocused)caption.Text=t.Caption;place.SelectedIndex=t.CaptionPlace;captionSize.SetValue(t.CaptionSize*100);place.IsEnabled=captionSize.IsEnabled=t.Caption.Length>0;fadeIn.SetValue(t.FadeIn);fadeOut.SetValue(t.FadeOut);}finally{syncing=false;}Props.RefreshHeaders(this);
 }
}

sealed partial class StudioWindow
{
 TitlesPanel? titlesPanel;TitlesOverlay? titlesOverlay;FrameTitles? frameTitles;FeedKill[]? feedKills;object? feedKillsOf;readonly Dictionary<string,ImageSource?> gunOutlines=new(StringComparer.Ordinal);
 internal TitlesPanel? TitlesPanelForChecks=>titlesPanel;internal TitlesOverlay? TitlesOverlayForChecks=>titlesOverlay;internal CineTitles Titles=>project.Titles??CineTitles.None;
 void BuildTitlesOverlay(){frameTitles=new(GunOutline);titlesOverlay=new(frameTitles){IsHitTestVisible=false};RenderOptions.SetBitmapScalingMode(titlesOverlay,BitmapScalingMode.HighQuality);viewport.Children.Add(titlesOverlay);}
 void BuildTitles(Panel page)
 {
  titlesPanel=new(()=>Titles,(v,note,g)=>Act(()=>SetTitles(v,note,g)),t=>{sceneKeys.CancelGesture(t);titlesPanel?.Sync();Refresh();}){LeaveText=()=>properties.Focus()};page.Children.Add(titlesPanel);
 }
 internal void SetTitles(CineTitles value,string note,object? gesture=null)
 {
  if(rendering||value==Titles)return;value.Validate();var before=Titles;sceneKeys.ChangeValue(before,value,StoreTitles,note,gesture);
 }
 void StoreTitles(CineTitles value){project.Titles=value.IsDefault?null:value;dirty=true;titlesPanel?.Sync();Refresh();}
 ImageSource? GunOutline(string code){if(!gunOutlines.TryGetValue(code,out var outline))gunOutlines[code]=outline=gpu.PlayerSource?.GunOutline(code);return outline;}
 // Kills with the names and team colours the rest of the Studio uses, in time order. A death without a known killer has a row with its victim only.
 FeedKill[] FeedKills()
 {
  var of=(object?)sandboxFeed??match;if(feedKills is not null&&ReferenceEquals(feedKillsOf,of))return feedKills;feedKillsOf=of;
  FeedKill Kill(long time,int killer,int victim,string weapon,bool headshot,bool wallbang)
  {
   var known=killer>=0&&killer!=victim;var ability=weapon.StartsWith("Ability_",StringComparison.Ordinal);var code=ability?null:GeneralPovWeapon.EquipmentCode(weapon);string Name(int i)=>sandboxFeed is { } sb?sb.Name(i):TimelineInk.Agent(match.Players[i].Label);uint Colour(int i)=>sandboxFeed is { } sb?sb.TeamColor(i):TimelineInk.TeamColor(match.Players[i].Team);
   return new(time,known?killer:-1,known?Name(killer):"",known?Colour(killer):0,Name(victim),Colour(victim),code is {Length:>0} and not "Melee"?code:null,ability?weapon.Contains("Melee",StringComparison.Ordinal)?"Knife":"Ability":weapon is "" or "Unknown"?"✕":DisplayWeapon(weapon),headshot,wallbang);
  }
  return feedKills=sandboxFeed is { } feed?[..feed.Kills.Where(k=>k.Victim>=0).Select(k=>Kill(k.TimeMs,k.Killer,k.Victim,k.Weapon,k.Headshot,false)).OrderBy(k=>k.TimeMs)]:[..match.Deaths.Where(k=>k.Victim>=0&&k.Victim<match.Players.Count&&k.Killer<match.Players.Count).Select(k=>Kill(k.TimeMs,k.Killer,k.Victim,k.Weapon,k.Headshot,k.Wallbang)).OrderBy(k=>k.TimeMs)];
 }
 int TitlesPlayer=>sandboxFeed is null?player:SelectedSandboxIndex;
 FrameTitles.Row[] FeedRows(CineTitles t,double ms,int who)=>t.KillFeed?FrameTitles.RowsAt(FeedKills(),ms,t.SelectedPlayerOnly?who:-1):[];
 void ShowTitles(){if(titlesOverlay is null)return;var t=Titles;titlesOverlay.Show(t,FeedRows(t,time,TitlesPlayer),TitlesPlayer);}
 // Lays the feed and the caption over a finished frame, then fades it.
 void DrawTitles(byte[] px,int w,int h,CineTitles t,double ms,int who,double light=1){if(t.Draws&&frameTitles!.Picture(w,h,t,FeedRows(t,ms,who),who) is { } s)CrosshairRaster.Blend(px,w,h,s.Pbgra,s.X,s.Y,s.Width,s.Height);FrameTitles.Fade(px,light);}
 void DrawTitles(DeepFrame deep,CineTitles t,double ms,int who,double light=1){if(t.Draws&&frameTitles!.Picture(deep.Width,deep.Height,t,FeedRows(t,ms,who),who) is { } s)DeepOverlays.Blend(deep,s.Pbgra,s.X,s.Y,s.Width,s.Height);FrameTitles.Fade(deep,light);}
}
