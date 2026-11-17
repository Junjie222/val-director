using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ValorantMvm;

internal static class BaselineChecks
{
 internal static int Run(string root,string executable)
 {
  root=Path.GetFullPath(root);executable=Path.GetFullPath(executable);Directory.CreateDirectory(root);var checks=new List<string>();
  void Check(string label,bool condition){if(!condition)throw new InvalidDataException(label);checks.Add(label);Console.WriteLine("PASS "+label);}
  CineProjectVerification.Verify(Path.Combine(root,"cine-project"));Check("Existing synthetic project and save verification",true);
  SaveWhileRenderingVerification.RunAsync(Path.Combine(root,"save-policy"),"cpu").GetAwaiter().GetResult();Check("Existing CPU save while rendering policy",true);
  foreach(var kind in new[]{"ui","thread","task","clean","hang","unforced"})
  {
   var directory=Path.Combine(root,kind);Directory.CreateDirectory(directory);
   var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
   foreach(var a in new[]{"--crash-probe",kind,directory})info.ArgumentList.Add(a);info.Environment["MVM_OFFSCREEN"]="1";
   using var process=Process.Start(info)!;var stderr=process.StandardError.ReadToEndAsync();var stdout=process.StandardOutput.ReadToEndAsync();
   try
   {
    if(kind=="hang")
    {
     var readyFile=Path.Combine(directory,"probe-ready.json");var clock=Stopwatch.StartNew();while(!File.Exists(readyFile)&&!process.HasExited&&clock.Elapsed<TimeSpan.FromSeconds(20))Thread.Sleep(20);
     Check("Owned hang probe reached ready marker",File.Exists(readyFile));
     Check("Live crash marker remains protected",CrashReporter.ReadPrevious(Path.Combine(directory,"logs"),Environment.ProcessId) is null&&Directory.GetFiles(Path.Combine(directory,"logs"),"session-*.json").Length==1);
     process.Kill(true);
    }
    if(!process.WaitForExit(30000))throw new TimeoutException("Owned crash probe "+kind);
    File.WriteAllText(Path.Combine(directory,"stderr.txt"),stderr.GetAwaiter().GetResult());File.WriteAllText(Path.Combine(directory,"stdout.txt"),stdout.GetAwaiter().GetResult());
    using var ready=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"probe-ready.json")));var projectPath=ready.RootElement.GetProperty("ProjectPath").GetString()!;
    Check(kind+" preserves original hash",CineProjectStore.Hash(File.ReadAllBytes(projectPath))==ready.RootElement.GetProperty("OriginalSha256").GetString());
    var logs=Path.Combine(directory,"logs");var reports=Directory.Exists(logs)?Directory.GetFiles(logs,"crash-*.txt"):[];
    if(kind is "ui" or "thread")
    {
     Check(kind+" fatal exit and one report",process.ExitCode!=0&&reports.Length==1);
     var notice=CrashReporter.ReadPrevious(logs,Environment.ProcessId);Check(kind+" recovery reopens with dispatcher snapshot",notice?.RecoveryPath is { } recovery&&CineProjectStore.IsRecoveryFile(recovery)&&CineProjectStore.Read(recovery).Notes=="unsaved edit from the crash probe (UI snapshot)");
     CrashReporter.MarkSeen(notice!);Check(kind+" report is offered once",CrashReporter.ReadPrevious(logs,Environment.ProcessId) is null);
    }
    else if(kind=="task")Check("Unobserved task reports stay bounded and nonfatal",process.ExitCode==0&&reports.Length==CrashReporter.MaxUnobservedReports&&reports.All(r=>CrashReporter.Fields(File.ReadAllText(r)).GetValueOrDefault("Fatal")=="no")&&CrashReporter.ReadPrevious(logs,Environment.ProcessId) is null);
    else if(kind=="clean")Check("Clean exit removes session marker",process.ExitCode==0&&reports.Length==0&&Directory.GetFiles(logs,"session-*.json").Length==0);
    else if(kind=="unforced")Check("Offscreen crash handler stays disabled unless forced",!ready.RootElement.GetProperty("Installed").GetBoolean()&&reports.Length==0);
    else Check("Killed owned probe becomes next-start crash notice",CrashReporter.ReadPrevious(logs,Environment.ProcessId) is {Recorded:false});
   }
   finally{if(!process.HasExited){process.Kill(true);process.WaitForExit(5000);}}
  }
  File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
}
