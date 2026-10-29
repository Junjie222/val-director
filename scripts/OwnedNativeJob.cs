using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
namespace BindMetadataGuard {
 public sealed class Snapshot { public long Working, Private; public int[] Pids; }
 public sealed class Child : IDisposable {
  [StructLayout(LayoutKind.Sequential)] struct IOCOUNTERS { public ulong a,b,c,d,e,f; }
  [StructLayout(LayoutKind.Sequential)] struct BASIC { public long PerProcess,PerJob; public uint Flags; public UIntPtr MinWorking,MaxWorking; public uint Active; public UIntPtr Affinity; public uint Priority,Scheduling; }
  [StructLayout(LayoutKind.Sequential)] struct EXTENDED { public BASIC Basic; public IOCOUNTERS Io; public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory; }
  [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct STARTUP { public uint Size; public string Reserved,Desktop,Title; public uint X,Y,XS,YS,XC,YC,Fill,Flags; public ushort Show,Reserved2; public IntPtr ReservedPtr,Input,Output,Error; }
  [StructLayout(LayoutKind.Sequential)] struct PROC { public IntPtr Process,Thread; public uint Pid,Tid; }
  [StructLayout(LayoutKind.Sequential)] struct MEMORY { public uint Size,Faults; public UIntPtr PeakWorking,Working,PeakPaged,Paged,PeakNonPaged,NonPaged,Pagefile,PeakPagefile,Private; }
  [StructLayout(LayoutKind.Sequential)] struct HOST { public uint Size,Load; public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended; }
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr sa,string name);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr job,int cls,ref EXTENDED data,uint length);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool QueryInformationJobObject(IntPtr job,int cls,IntPtr data,uint length,out uint returned);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool IsProcessInJob(IntPtr process,IntPtr job,out bool result);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string app,StringBuilder command,IntPtr psa,IntPtr tsa,bool inherit,uint flags,IntPtr env,string cwd,ref STARTUP startup,out PROC process);
  [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(IntPtr job,uint code);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(IntPtr process,uint code);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
  [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
  [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr process,out uint code);
  [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
  [DllImport("psapi.dll",SetLastError=true)] static extern bool GetProcessMemoryInfo(IntPtr process,ref MEMORY data,uint length);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref HOST host);
  IntPtr job=IntPtr.Zero,process=IntPtr.Zero;
  AnonymousPipeServerStream outPipe,errPipe; FileStream outLog,errLog; Task outTask,errTask;
  readonly object gate=new object(); long logBytes,logCap; volatile bool exceeded,logFailed; bool disposed;
  public int ProcessId { get; private set; }
  public long LogBytes { get { lock(gate) return logBytes; } }
  public bool LogExceeded { get { return exceeded; } }
  public bool LogFailed { get { return logFailed; } }
  public bool HasExited { get { return process!=IntPtr.Zero && WaitForSingleObject(process,0)==0; } }
  public int ExitCode { get { uint c; if(!GetExitCodeProcess(process,out c)) throw new InvalidOperationException("Exit status unavailable."); return unchecked((int)c); } }
  static void Need(bool ok) { if(!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
  public static long Available() { HOST h=new HOST();h.Size=(uint)Marshal.SizeOf(typeof(HOST));Need(GlobalMemoryStatusEx(ref h));return checked((long)h.Available); }
  static string Quote(string s) {
   if(s.IndexOf('\0')>=0) throw new ArgumentException("NUL argument refused.");
   StringBuilder b=new StringBuilder("\"");int slash=0;
   foreach(char c in s){if(c=='\\'){slash++;continue;}if(c=='\"'){b.Append('\\',slash*2+1);b.Append(c);slash=0;continue;}b.Append('\\',slash);slash=0;b.Append(c);}b.Append('\\',slash*2);b.Append('"');return b.ToString();
  }
  public static Child Start(string exe,string[] args,string cwd,string stdout,string stderr,long privateCap,long totalLogCap) {
   Child c=new Child();c.logCap=totalLogCap;PROC p=new PROC();
   try {
    c.job=CreateJobObject(IntPtr.Zero,null);Need(c.job!=IntPtr.Zero);
    EXTENDED x=new EXTENDED();x.Basic.Flags=0x2000|0x200|0x100;x.ProcessMemory=(UIntPtr)(ulong)privateCap;x.JobMemory=(UIntPtr)(ulong)privateCap;
    Need(SetInformationJobObject(c.job,9,ref x,(uint)Marshal.SizeOf(typeof(EXTENDED))));
    c.outPipe=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
    c.errPipe=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
    c.outLog=new FileStream(stdout,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
    c.errLog=new FileStream(stderr,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
    STARTUP si=new STARTUP();si.Size=(uint)Marshal.SizeOf(typeof(STARTUP));si.Flags=0x100;si.Output=c.outPipe.ClientSafePipeHandle.DangerousGetHandle();si.Error=c.errPipe.ClientSafePipeHandle.DangerousGetHandle();
    StringBuilder command=new StringBuilder(Quote(exe));foreach(string arg in args)command.Append(" ").Append(Quote(arg));
    // Suspended + BelowNormal + no window: no child code can run before job containment succeeds.
    Need(CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,true,0x4|0x4000|0x08000000,IntPtr.Zero,cwd,ref si,out p));
    c.process=p.Process;c.ProcessId=(int)p.Pid;
    if(!AssignProcessToJobObject(c.job,p.Process)){TerminateProcess(p.Process,98);Need(false);}
    c.outPipe.DisposeLocalCopyOfClientHandle();c.errPipe.DisposeLocalCopyOfClientHandle();
    c.outTask=Task.Factory.StartNew(delegate{c.Pump(c.outPipe,c.outLog);},TaskCreationOptions.LongRunning);
    c.errTask=Task.Factory.StartNew(delegate{c.Pump(c.errPipe,c.errLog);},TaskCreationOptions.LongRunning);
    Need(ResumeThread(p.Thread)!=0xffffffff);CloseHandle(p.Thread);p.Thread=IntPtr.Zero;
    return c;
   } catch { if(p.Thread!=IntPtr.Zero)CloseHandle(p.Thread);c.Dispose();throw; }
  }
  void Pump(Stream input,Stream output) {
   try { byte[] b=new byte[4096];int n;while((n=input.Read(b,0,b.Length))!=0){lock(gate){int write=(int)Math.Min((long)n,Math.Max(0,logCap-logBytes));if(write>0){output.Write(b,0,write);output.Flush();logBytes+=write;}if(write<n)exceeded=true;}} }
   catch {logFailed=true;}
  }
  int[] Pids() {
   IntPtr buffer=Marshal.AllocHGlobal(65536);try {
    uint returned;Need(QueryInformationJobObject(job,3,buffer,65536,out returned));int count=Marshal.ReadInt32(buffer,4);if(count<0||count>1024)throw new InvalidOperationException("Owned-process list overflow.");
    int[] ids=new int[count];for(int i=0;i<count;i++){long id=IntPtr.Size==8?Marshal.ReadInt64(buffer,8+i*8):Marshal.ReadInt32(buffer,8+i*4);ids[i]=checked((int)id);}return ids;
   } finally {Marshal.FreeHGlobal(buffer);}
  }
  public Snapshot Read() {
   int[] ids=Pids();long ws=0,priv=0;
   foreach(int id in ids) {
    bool close=id!=ProcessId;IntPtr h=close?OpenProcess(0x100410,false,(uint)id):process;
    if(h==IntPtr.Zero){if(Array.IndexOf(Pids(),id)>=0)Need(false);continue;}
    try {bool inside;Need(IsProcessInJob(h,job,out inside));if(!inside)continue;MEMORY m=new MEMORY();m.Size=(uint)Marshal.SizeOf(typeof(MEMORY));if(GetProcessMemoryInfo(h,ref m,m.Size)){ws+=checked((long)m.Working.ToUInt64());priv+=checked((long)m.Private.ToUInt64());}else if(WaitForSingleObject(h,0)!=0){Need(false);}}
    finally{if(close)CloseHandle(h);}
   }
   return new Snapshot{Working=ws,Private=priv,Pids=ids};
  }
  public void Stop() { if(job!=IntPtr.Zero)TerminateJobObject(job,97); }
  public bool FinishLogs() { bool a=outTask==null||outTask.Wait(1500);bool b=errTask==null||errTask.Wait(1500);return a&&b; }
  public void Dispose() { if(disposed)return;disposed=true;Stop();if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}if(process!=IntPtr.Zero){WaitForSingleObject(process,2000);CloseHandle(process);process=IntPtr.Zero;}try{FinishLogs();}catch{}if(outPipe!=null)outPipe.Dispose();if(errPipe!=null)errPipe.Dispose();if(outLog!=null)outLog.Dispose();if(errLog!=null)errLog.Dispose(); }
 }
}
