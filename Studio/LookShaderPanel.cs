using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ValorantMvm;

// The Look page's Shader section: picks a shader file, opens it in an editor, starts a new one, and shows the sliders and colours the
// file declares (// @param, // @color). The project owns the choice and the values; every change goes through `change` as an undo step.
sealed class LookShaderPanel:StackPanel
{
 const string None="None";readonly Func<CineLookShader?> get;readonly Action<CineLookShader?,object?> change;readonly Action<object> cancel;
 readonly ComboBox picker=new(){Name="LookShaderPicker",Focusable=false};readonly TextBlock error=new(){Name="LookShaderError",Foreground=TimelineInk.B(0xFFF05262),FontSize=10.5,TextWrapping=TextWrapping.Wrap,Margin=new(Props.LabelWidth,0,Props.KeyColumn,6),Visibility=Visibility.Collapsed,FontFamily=new FontFamily("Consolas")};
 readonly StackPanel fields=new(){Name="LookShaderFields"};readonly List<Action> refreshFields=[];string signature="";bool syncing;
 internal LookShaderPanel(Func<CineLookShader?> get,Action<CineLookShader?,object?> change,Action<object> cancel)
 {
  this.get=get;this.change=change;this.cancel=cancel;Name="LookShaderPanel";
  var section=Props.Section(this,"Shader",false,"LookShaderSection",()=>LookShaders.Active is not { } a?"None":LookShaders.Error is null?a:a+" · error",()=>{if(get() is { } look)change(look with{Values=null},null);},()=>get()?.Values is not null);
  picker.SelectionChanged+=(s,e)=>{if(!syncing&&picker.SelectedItem is string chosen)Choose(chosen==None?null:chosen);};picker.DropDownOpened+=(s,e)=>Sync();
  Props.Row(section,"Shader",picker,"A .glsl file from your Shaders folder. Saving it in an editor updates the viewport; renders use it too.");
  Props.Buttons(section,Props.Command("Edit","LookShaderEdit",()=>Try(()=>{if(LookShaders.Active is { } name)OpenInEditor(LookShaders.PathOf(name));else New();}),"Open the shader in your editor"),Props.Command("New","LookShaderNew",()=>Try(New),"Start a new file from this shader, or from the template"),Props.Command("Folder","LookShaderFolder",()=>Try(OpenFolder),"Open the Shaders folder"));
  section.Children.Add(error);section.Children.Add(fields);Sync();
 }
 internal void Choose(string? name){if(name==get()?.Name)return;change(name is null?null:new(name),null);}
 internal void Sync()
 {
  var before=syncing;syncing=true;
  try
  {
   var items=new List<string>{None};items.AddRange(LookShaders.List());if(LookShaders.Active is { } a&&!items.Contains(a,StringComparer.OrdinalIgnoreCase))items.Add(a);
   if(!picker.Items.Cast<string>().SequenceEqual(items))picker.ItemsSource=items;picker.SelectedItem=items.FirstOrDefault(i=>string.Equals(i,LookShaders.Active??None,StringComparison.OrdinalIgnoreCase));
   error.Text=LookShaders.Error??"";error.Visibility=LookShaders.Error is null?Visibility.Collapsed:Visibility.Visible;
   var look=LookShaders.Current;var now=look is null?"":string.Join("|",look.Params.Select(p=>$"{p.Name},{p.Label},{p.Colour},{p.Min},{p.Max},{string.Join(",",p.Default)}"));if(now!=signature){signature=now;Build(look);}
   foreach(var refresh in refreshFields)refresh();
  }
  finally{syncing=before;}
  Props.RefreshHeaders(this);
 }
 void Build(LookShaderFile? look)
 {
  fields.Children.Clear();refreshFields.Clear();if(look is null)return;
  foreach(var p in look.Params)
  {
   var param=p;void Set(double[] value,object? gesture){if(!syncing&&get() is { } current)change(current.With(param.Name,value.SequenceEqual(param.Default)?null:value),gesture);}
   if(p.Colour)
   {
    var field=new ColorField("LookShader_"+p.Name,[]);field.ColorChanged+=c=>Set([Math.Round(c.R/255d,4),Math.Round(c.G/255d,4),Math.Round(c.B/255d,4)],field.Gesture);field.DragCancelled+=t=>cancel(t);
    refreshFields.Add(()=>{var v=LookShaders.ValueOf(param);field.SetValue(Color.FromRgb(Channel(v[0]),Channel(v[1]),Channel(v[2])));});Props.Row(fields,p.Label,field);continue;
   }
   var span=p.Max-p.Min;static bool Whole(double v)=>Math.Abs(v-Math.Round(v))<1e-9;var whole=span>=4&&Whole(p.Min)&&Whole(p.Max)&&Whole(p.Default[0]);
   var value=new ValueField("LookShader_"+p.Name,p.Min,p.Max,whole?1:span/100,whole?0:span>=20?1:2);value.ValueChanged+=v=>Set([v],value.DragGesture);value.DragCancelled+=t=>cancel(t);
   refreshFields.Add(()=>value.SetValue(LookShaders.ValueOf(param)[0]));Props.Row(fields,p.Label,value,$"{Props.Number(p.Min,2)} to {Props.Number(p.Max,2)}, normally {Props.Number(p.Default[0],2)}");
  }
  static byte Channel(double v)=>(byte)Math.Round(Math.Clamp(v,0,1)*255);
 }
 void Try(Action action){try{action();}catch(Exception e)when(e is IOException or UnauthorizedAccessException or Win32Exception){error.Text=e.Message;error.Visibility=Visibility.Visible;}}
 void New(){var name=LookShaders.Duplicate(LookShaders.Active);Choose(name);OpenInEditor(LookShaders.PathOf(name));}
 static void OpenInEditor(string path)
 {
  if(NativePlacement.Offscreen)return;try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();}catch(Win32Exception){using var notepad=Process.Start(new ProcessStartInfo("notepad.exe"){ArgumentList={path},UseShellExecute=false});}
 }
 static void OpenFolder(){Directory.CreateDirectory(LookShaders.Folder);if(!NativePlacement.Offscreen)Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={LookShaders.Folder},UseShellExecute=false})?.Dispose();}
}
sealed partial class StudioWindow
{
 LookShaderPanel? lookShaderPanel;
 internal LookShaderPanel? LookShaderPanelForChecks=>lookShaderPanel;
 void BuildLookShader()
 {
  LookShaders.Seed();lookShaderPanel=new(()=>project.LookShader,(v,g)=>Act(()=>SetLookShader(v,g)),t=>{sceneKeys.CancelGesture(t);lookShaderPanel?.Sync();Refresh();});composition.Children.Insert(Math.Min(2,composition.Children.Count),lookShaderPanel);
  LookShaders.Changed+=OnLookShaders;Closed+=(s,e)=>{LookShaders.Changed-=OnLookShaders;LookShaders.Held=false;LookShaders.Use(null);};
 }
 internal void SetLookShader(CineLookShader? value,object? gesture=null)
 {
  if(rendering||CineLookShader.Same(project.LookShader,value))return;value?.Validate();
  sceneKeys.ChangeValue(project.LookShader,value,StoreLookShader,value is null?"Shader off.":value.Name==project.LookShader?.Name?"Shader changed.":$"Shader: {value.Name}.",gesture);
 }
 void StoreLookShader(CineLookShader? value){project.LookShader=value;dirty=true;ShowLookShader();Refresh();}
 void ShowLookShader(){LookShaders.Use(project.LookShader);lookShaderPanel?.Sync();}
 // A file was saved, or the renderer compiled one.
 void OnLookShaders(){lookShaderPanel?.Sync();if(!rendering)gpu.Invalidate();}
 // A shader that doesn't work would silently be missing from the picture.
 string? LookShaderProblem=>project.LookShader is { } look&&LookShaders.Error is { } problem?$"The shader \"{look.Name}\" doesn't work, so nothing was rendered. Fix it or pick another under Look, Shader. {problem.Split('\n')[0]}":null;
}
