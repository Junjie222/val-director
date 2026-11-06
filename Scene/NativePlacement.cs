using System.Windows;

namespace ValorantMvm;

// Where native verification/capture windows go. Default keeps the established secondary-display
// placement. MVM_OFFSCREEN=1 parks them just past the right edge of the whole virtual desktop, so
// they still render and PrintWindow can capture them without occupying any monitor.
static class NativePlacement
{
 public static bool Offscreen=>Environment.GetEnvironmentVariable("MVM_OFFSCREEN")=="1";
 public static bool Available=>Offscreen||SystemParameters.VirtualScreenLeft<0;
 public static double Left=>Offscreen?SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth+200:SystemParameters.VirtualScreenLeft+40;
 public static double Top=>Offscreen?SystemParameters.VirtualScreenTop+40:Math.Max(180,SystemParameters.VirtualScreenTop+220);
 public static double ProbeTop=>Offscreen?SystemParameters.VirtualScreenTop+40:Math.Max(0,SystemParameters.VirtualScreenTop+50);
}
