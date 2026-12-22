using System.IO;
using System.Windows;
namespace ValorantMvm;

enum OpenableKind{None,Project,Take,Replay}
// The files a person can open from Home, the File menu, the command line or by dropping them on a window.
static class OpenableFiles
{
 internal const string ProjectFilter="Projects and recordings (*.mvmcine;*.take.json)|*.mvmcine;*.take.json",ReplayFilter="VALORANT replay (*.vrf)|*.vrf";
 internal static OpenableKind Kind(string? path)=>path is null?OpenableKind.None:path.EndsWith(CineProjectStore.Extension,StringComparison.OrdinalIgnoreCase)?OpenableKind.Project:
  SourceTakeFile.IsTake(path)?OpenableKind.Take:path.EndsWith(".vrf",StringComparison.OrdinalIgnoreCase)?OpenableKind.Replay:OpenableKind.None;
 // The first usable file of a drop; folders and other files are ignored.
 internal static string? Dropped(IDataObject data)
 {
  try{return data.GetDataPresent(DataFormats.FileDrop)&&data.GetData(DataFormats.FileDrop) is string[] files?files.FirstOrDefault(f=>Kind(f)!=OpenableKind.None):null;}
  catch(System.Runtime.InteropServices.COMException){return null;}
 }
 // Accepts files anywhere on the window; Allowed is asked while the pointer moves, so a busy window shows the "no" cursor.
 internal static void AcceptDrops(Window window,Func<bool> allowed,Action<string> open)
 {
  window.AllowDrop=true;
  DragEventHandler over=(_,e)=>{if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;e.Effects=allowed()&&Dropped(e.Data) is not null?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
  window.PreviewDragEnter+=over;window.PreviewDragOver+=over;
  window.PreviewDrop+=(_,e)=>
  {
   if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;e.Handled=true;
   // The drag source waits for this handler, so opening starts after it returns.
   if(allowed()&&Dropped(e.Data) is { } path)window.Dispatcher.BeginInvoke(()=>open(path));
  };
 }
}
