using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;

// The choices that are changed most often between renders, in the Render menu and under the arrow beside the Render button. They are the same
// settings as in the Render window: a choice here shows there, is kept in the project and is used by "Render current frame (last settings)".
sealed partial class StudioWindow
{
 MenuItem renderMenu=null!;Separator renderMenuLine=null!;
 internal MenuItem RenderMenuForChecks=>renderMenu;
 Button RenderOptionsButton()
 {
  var b=new Button{Name="RenderOptions",Content="▾",ToolTip="Render options",Focusable=false,Height=28,Padding=new(7,0,7,0),Margin=new(1,0,0,0),Style=TryFindResource("Primary") as Style};
  System.Windows.Automation.AutomationProperties.SetName(b,"Render options");b.Click+=(s,e)=>Act(()=>{var m=new ContextMenu();foreach(var i in RenderOptionItems())m.Items.Add(i);ShowMenu(m,b);});return b;
 }
 void FillRenderMenu()
 {
  while(renderMenu.Items.Count>0&&!ReferenceEquals(renderMenu.Items[^1],renderMenuLine))renderMenu.Items.RemoveAt(renderMenu.Items.Count-1);
  foreach(var i in RenderOptionItems())renderMenu.Items.Add(i);
 }
 internal MenuItem[] RenderOptionItems()
 {
  MenuItem Choice(string name,string header,string now,IEnumerable<(string Label,bool Chosen,string? Problem,Action Choose)> choices)
  {
   var m=new MenuItem{Name=name,Header=header,InputGestureText=now};
   foreach(var (label,chosen,problem,choose) in choices)
   {
    var c=new MenuItem{Header=label,IsChecked=chosen,IsEnabled=problem is null,ToolTip=problem};ToolTipService.SetShowOnDisabled(c,true);
    c.Click+=(s,e)=>Act(()=>{if(chosen)return;choose();status.Text=$"{header}: {label}";});m.Items.Add(c);
   }
   return m;
  }
  void Changed(){dirty=true;UpdateReadouts();}
  var quality=RenderSettings.Quality;var traceless=RenderSettings.TracingProblem;var (width,height)=(RenderSettings.ExportWidth,RenderSettings.ExportHeight);var rate=RenderSettings.FrameRate;
  var sizes=RenderSettings.Sizes.Select(s=>(s.Label,s.Width==width&&s.Height==height,(string?)null,(Action)(()=>SetOutputSize((s.Width,s.Height))))).ToList();if(!sizes.Any(s=>s.Item2))sizes.Insert(0,(RenderSettings.SizeLabel,true,null,()=>{}));
  var rates=RenderFrameRatePresets.All.Select(p=>(p.Label,p.Rate==rate,(string?)null,(Action)(()=>{RenderSettings.CustomFrameRate=p.Clock;Changed();}))).ToList();var rateText=RenderFrameRatePresets.Display(rate)+" FPS";if(!rates.Any(r=>r.Item2))rates.Insert(0,(rateText,true,null,()=>{}));
  return
  [
   Choice("RenderMenuQuality","Quality",RenderSettings.Qualities[quality].Label,RenderSettings.QualityDisplayOrder.Select(i=>(RenderSettings.Qualities[i].Label,i==quality,i==0?null:traceless,(Action)(()=>{RenderSettings.Quality=i;RenderSettings.CustomSampleBudget=null;Changed();UpdateViewportTrace(true);})))),
   Choice("RenderMenuSize","Size",RenderSettings.SizeLabel,sizes),
   Choice("RenderMenuRate","Frame rate",rateText,rates),
   Choice("RenderMenuFormat","Clip format",ExportFormats.Of(RenderSettings.Format).Label,ExportFormats.All.Select(f=>(f.Label,f.Format==RenderSettings.Format,f.Movie&&VideoExport.EncoderFor(f.Format) is null?"Needs ffmpeg. Locate it in the Render window, under File.":null,(Action)(()=>{RenderSettings.Format=f.Format;Changed();})))),
   Choice("RenderMenuStill","Image format",ExportFormats.Of(RenderSettings.StillFormat).Label.Replace(" sequence",""),ExportFormats.Stills.Select(f=>(ExportFormats.Of(f).Label.Replace(" sequence",""),f==RenderSettings.StillFormat,(string?)null,(Action)(()=>{RenderSettings.StillFormat=f;Changed();})))),
  ];
 }
}
