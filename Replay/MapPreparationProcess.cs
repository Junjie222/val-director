using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ValorantMvm;

static class MapPreparationProcess
{
 internal static async Task RunAsync(MapPreparationStep step, IReadOnlyDictionary<string, string> environment, string attempt, string label, Action gate, CancellationToken token, Action<string>? said = null)
 {
  var temp = MapPreparationFiles.Inside(attempt, "tmp");
  var start = new ProcessStartInfo(step.Executable) { WorkingDirectory = attempt, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
  foreach (var argument in step.Arguments) start.ArgumentList.Add(argument);
  Sanitize(start);
  foreach (var pair in environment) start.Environment[pair.Key] = pair.Value;
  start.Environment["MVM_TASK5"] = attempt; start.Environment["TEMP"] = temp; start.Environment["TMP"] = temp;
  start.Environment["DOTNET_PROCESSOR_COUNT"] = Math.Clamp(System.Environment.ProcessorCount / 2, 2, 8).ToString(CultureInfo.InvariantCulture);
  // The run starts with room to spare (ResourceGate). The guard's own limit then only has to keep the disk from filling up.
  start.Environment["MVM_FREE_DISK_FLOOR"] = (3L * 1024 * 1024 * 1024).ToString(CultureInfo.InvariantCulture);
  using var process = new Process { StartInfo = start };
  using var job = MapPreparationJob.Create();
  gate(); token.ThrowIfCancellationRequested();
  if (!process.Start()) throw new IOException("Could not start the pinned map preparation tool.");
  Task<string>? output = null, errors = null; var code = 0; var last = ""; var busy = "";
  using var drainStop = new CancellationTokenSource();
  try
  {
   job.Assign(process);
   process.PriorityClass = ProcessPriorityClass.BelowNormal;
   output = DrainAsync(process.StandardOutput, drainStop.Token, said); errors = DrainAsync(process.StandardError, drainStop.Token);
   var exit = process.WaitForExitAsync(token);
   while (!exit.IsCompleted)
   {
    await Task.WhenAny(exit, Task.Delay(500, token)).ConfigureAwait(false);
    token.ThrowIfCancellationRequested(); gate();
   }
   await exit.ConfigureAwait(false);
   code = process.ExitCode;
  }
  finally
  {
   // Job termination covers children which outlive their parent. Kill tree is also attempted
   // if attaching to the Windows job failed; never continue without containment.
   job.Terminate();
   try { if (!process.HasExited) process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
   catch (Exception error) when (error is InvalidOperationException or Win32Exception or TimeoutException or NotSupportedException) { }
   drainStop.CancelAfter(TimeSpan.FromSeconds(2));
   if (output is not null && errors is not null)
   {
    var stdout = await output.ConfigureAwait(false); var stderr = await errors.ConfigureAwait(false);
    await File.WriteAllTextAsync(MapPreparationFiles.Inside(attempt, $"{label}-stdout.log"), stdout, CancellationToken.None).ConfigureAwait(false);
    await File.WriteAllTextAsync(MapPreparationFiles.Inside(attempt, $"{label}-stderr.log"), stderr, CancellationToken.None).ConfigureAwait(false);
    last = LastLine(stderr) is { Length: > 0 } line ? line : LastLine(stdout); busy = stdout.Split('\n').FirstOrDefault(l => l.StartsWith("GUARD: ", StringComparison.Ordinal)) ?? "";
   }
  }
  // The scripts say so when only something outside them was in the way; the run can go on later. The guard says it in its own words.
  if (code == 75) throw new MapPreparationStopped(last);
  if (code is 97 or 98 && Guard.FirstOrDefault(g => busy.Contains(g.Word, StringComparison.Ordinal)).Reason is { } reason) throw new MapPreparationStopped(reason);
  if (code != 0) throw new InvalidDataException((last.Length > 0 ? last : "The tool stopped without a message.") + $" (exit {code}). Nothing was added; the logs are kept.");
 }
 static readonly (string Word, string Reason)[] Guard =
 [("VALORANT game", "VALORANT is running. Close the game first."), ("physical RAM", "The PC has too little free memory."),
  ("offline/GPU mutex", "Another map tool or a render is still working on this PC."), ("free disk space", "The drive has too little free space.")];
 internal static string LastLine(string text)
 {
  var line = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
  return line.Length > 400 ? line[..400] : line;
 }
 internal static void Sanitize(ProcessStartInfo start)
 {
  foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("MVM_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase) ||
   k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(name);
  var system = System.Environment.GetFolderPath(System.Environment.SpecialFolder.System);
  start.Environment["PATH"] = system + ";" + Path.Combine(system, "WindowsPowerShell", "v1.0");
 }
 // A line that starts with this word is for the person waiting.
 const string Progress = "PROGRESS ";
 static async Task<string> DrainAsync(StreamReader reader, CancellationToken token, Action<string>? said = null)
 {
  var text = new StringBuilder(); var buffer = new char[4096]; var open = "";
  void Lines(string part)
  {
   var lines = (open + part).Split('\n'); open = lines[^1].Length > 1024 ? "" : lines[^1];
   if (lines.SkipLast(1).LastOrDefault(l => l.StartsWith(Progress, StringComparison.Ordinal)) is { } line) said!(line[Progress.Length..].Trim() is var told && told.Length > 200 ? told[..200] : told);
  }
  try { while (true) { var count = await reader.ReadAsync(buffer, token).ConfigureAwait(false); if (count == 0) break; text.Append(buffer, 0, count); if (said is not null) Lines(new(buffer, 0, count)); if (text.Length > 64 * 1024) text.Remove(0, text.Length - 64 * 1024); } }
  catch (OperationCanceledException) { } catch (IOException) { }
  return text.ToString();
 }
}

// Kill-on-close, aggregate process-tree memory and active process count are hard limits,
// not a best-effort Task.Kill timeout on one parent process.
sealed class MapPreparationJob : IDisposable
{
 readonly SafeFileHandle handle;
 MapPreparationJob(SafeFileHandle handle) => this.handle = handle;
 internal static MapPreparationJob Create()
 {
  if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Map preparation requires Windows process-tree containment.");
  var handle = CreateJobObjectW(IntPtr.Zero, null);
  if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create map preparation job.");
  var job = new MapPreparationJob(handle);
  try
  {
   var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 | 0x200 | 0x8, ActiveProcessLimit = 32 }, JobMemoryLimit = unchecked((nuint)(5L * 1024 * 1024 * 1024)) };
   if (!SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot set map preparation memory/termination limits.");
   return job;
  }
  catch { job.Dispose(); throw; }
 }
 internal void Assign(Process process)
 {
  if (!AssignProcessToJobObject(handle, process.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot contain map preparation process tree; refusing to run.");
 }
 internal void Terminate() { if (!handle.IsInvalid && !handle.IsClosed) TerminateJobObject(handle, 125); }
 public void Dispose() => handle.Dispose();
 [StructLayout(LayoutKind.Sequential)] struct BasicLimits { public long PerProcessUserTime, PerJobUserTime; public uint Flags; public nuint MinimumWorkingSet, MaximumWorkingSet; public uint ActiveProcessLimit; public nuint Affinity; public uint PriorityClass, SchedulingClass; }
 [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
 [StructLayout(LayoutKind.Sequential)] struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory; }
 [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
 [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetInformationJobObject(SafeFileHandle job, int information, ref ExtendedLimits limits, uint length);
 [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
 [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}
