using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
namespace ValorantMvm;
// The host's physical memory (GlobalMemoryStatusEx), shared by replay preparation and the Studio memory watchdog.
static class HostMemory
{
 [StructLayout(LayoutKind.Sequential)] struct MemoryStatus
 {internal uint Length,Load;internal ulong TotalPhysical,AvailablePhysical,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,AvailableExtended;}
 [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus memory);
 // Null when Windows gives no reading.
 internal static (ulong Available,ulong Total)? Read(){var m=new MemoryStatus{Length=(uint)Marshal.SizeOf<MemoryStatus>()};return GlobalMemoryStatusEx(ref m)?(m.AvailablePhysical,m.TotalPhysical):null;}
}
// Memory watchdog: the Studio reads available physical memory every PollInterval while idle (not playing, not rendering) and once as a
// render starts. Below WarnBelow it shows one notification and a status line advising to save; it stays quiet until memory has recovered
// above RearmAbove (hysteresis) and never warns twice within MinimumGap, so flapping memory cannot spam. It never opens a dialog, never
// delays, pauses or cancels a render and never touches the project. Off-screen (automation) runs leave it off unless a check supplies the
// reading, so other checks never see a warning. MVM_MEMORY_WATCHDOG_OFF=1 turns it off.
sealed class MemoryWatchdog
{
 public const ulong WarnBelow=1536UL<<20,RearmAbove=2560UL<<20;
 public static readonly TimeSpan MinimumGap=TimeSpan.FromMinutes(5),PollInterval=TimeSpan.FromSeconds(5);
 internal static bool? EnvironmentOffForChecks;internal static Func<ulong?>? ReaderForChecks;internal static Func<TimeSpan>? ClockForChecks;
 static readonly bool environmentOff=EnvironmentOff(Environment.GetEnvironmentVariable);static readonly Stopwatch uptime=Stopwatch.StartNew();
 internal static bool EnvironmentOff(Func<string,string?> env)=>env("MVM_MEMORY_WATCHDOG_OFF")=="1";
 internal static bool Off=>EnvironmentOffForChecks??environmentOff;
 internal static bool Enabled(bool offscreen,bool readerSupplied)=>!Off&&(!offscreen||readerSupplied);
 internal static TimeSpan Now()=>ClockForChecks?.Invoke()??uptime.Elapsed;
 internal static ulong? Read(){if(ReaderForChecks is { } read)return read();try{return HostMemory.Read()?.Available;}catch(Exception error) when (error is DllNotFoundException or EntryPointNotFoundException){return null;}}
 bool armed=true;TimeSpan? last;
 public bool Armed=>armed;public int Warnings{get;private set;}public int Readings{get;private set;}
 // One reading at a monotonic time; true = show the warning now. An unknown reading changes nothing.
 public bool Observe(ulong? available,TimeSpan now)
 {
  if(Off||available is not { } a)return false;Readings++;
  if(!armed){if(a>RearmAbove)armed=true;return false;}
  if(a>=WarnBelow||last is { } l&&now-l<MinimumGap)return false;
  armed=false;last=now;Warnings++;return true;
 }
 internal static string Gb(ulong bytes)=>(bytes/(double)(1UL<<30)).ToString("0.0",CultureInfo.InvariantCulture)+" GB";
 internal static string Message(ulong available,bool renderStarting,bool unsaved,string saveKey)
 {
  var key=string.IsNullOrEmpty(saveKey)?"File › Save project":saveKey;var head=renderStarting?"Memory is low as this render starts: ":"Memory is low: ";
  var advice=renderStarting?(unsaved?$"Save your project ({key} works while rendering); the render carries on.":"Your project is saved; the render carries on."):(unsaved?$"Save your project now ({key}); closing other apps frees memory.":"Your project is saved; closing other apps frees memory.");
  return $"{head}{Gb(available)} free. {advice}";
 }
}
