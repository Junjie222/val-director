using System.Windows;
using System.Windows.Controls;
namespace ValorantMvm;
// What stays usable while a render runs. Every edit stays locked, so the visible state is exactly the one being rendered and saving it
// writes a consistent document; Save reads that state and changes nothing the render uses.
static class RenderLock
{
 public static bool AllowedWhileRendering(KeyAction a)=>a==KeyAction.Save;
 // The menu parts to disable while rendering: every top-level menu that holds none of the kept items, and in a menu that does, every
 // item but the kept ones. The menu bar itself stays enabled (disabling it would disable the kept items); separators are left alone.
 public static FrameworkElement[] MenuLocks(Menu menu,params MenuItem[] kept)
 {
  var locks=new List<FrameworkElement>();
  foreach(var top in menu.Items.OfType<MenuItem>())
  {var items=top.Items.OfType<MenuItem>().ToArray();if(!items.Any(kept.Contains)){locks.Add(top);continue;}locks.AddRange(items.Where(i=>!kept.Contains(i)));}
  return [..locks];
 }
}
