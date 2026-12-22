using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
namespace ValorantMvm;

// One Director per signed-in user: starting it again (or "Open with") hands the file to the running window instead of loading a second map.
// A running copy that does not answer in time never blocks a new start.
sealed class SingleInstance:IDisposable
{
 const int MaxPath=4096;readonly Mutex mutex;readonly string name;readonly CancellationTokenSource stop=new();Task? listening;
 SingleInstance(Mutex mutex,string name){this.mutex=mutex;this.name=name;}
 static string DefaultName(){using var me=WindowsIdentity.GetCurrent();return "ValorantDirector-"+CineProjectStore.Hash(Encoding.UTF8.GetBytes((me.User?.Value??Environment.UserName)+"|"+System.Diagnostics.Process.GetCurrentProcess().SessionId))[..24];}
 // The first copy gets an instance to listen on. A later one gets null when the first took the file over, or an instance that shares nothing.
 internal static SingleInstance? Claim(string? path,string? name=null,int waitMs=3000)
 {
  name??=DefaultName();var mutex=new Mutex(false,@"Local\"+name,out var first);
  if(first||!HandOver(name,path,waitMs))return new(mutex,name);
  mutex.Dispose();return null;
 }
 static bool HandOver(string name,string? path,int waitMs)
 {
  try
  {
   using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.CurrentUserOnly);pipe.Connect(waitMs);
   AllowSetForegroundWindow(-1);// this process was just started by the user, so it may pass the foreground on
   var bytes=Encoding.UTF8.GetBytes(path??"");if(bytes.Length>MaxPath)return false;pipe.Write(BitConverter.GetBytes(bytes.Length));pipe.Write(bytes);pipe.Flush();
   var answer=Task.Run(pipe.ReadByte);return answer.Wait(waitMs)&&answer.Result==1;
  }
  catch(Exception e)when(e is IOException or TimeoutException or UnauthorizedAccessException or AggregateException){return false;}
 }
 // open runs on a pool thread with the handed-over path, or null when the app was only started again.
 internal void Listen(Action<string?> open)=>listening??=Task.Run(async()=>
 {
  while(!stop.IsCancellationRequested)
  {
   try
   {
    await using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
    await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);using var slow=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);slow.CancelAfter(2000);
    var head=new byte[4];await pipe.ReadExactlyAsync(head,slow.Token).ConfigureAwait(false);var length=BitConverter.ToInt32(head);if(length is <0 or >MaxPath)continue;
    var body=new byte[length];await pipe.ReadExactlyAsync(body,slow.Token).ConfigureAwait(false);var path=Encoding.UTF8.GetString(body);
    // Only a full path to a file this app opens is passed on; anything else just brings the window forward.
    open(OpenableFiles.Kind(path)!=OpenableKind.None&&Path.IsPathFullyQualified(path)?path:null);
    pipe.WriteByte(1);await pipe.FlushAsync(slow.Token).ConfigureAwait(false);pipe.WaitForPipeDrain();
   }
   catch(OperationCanceledException){if(stop.IsCancellationRequested)return;}
   catch(Exception e)when(e is IOException or UnauthorizedAccessException or ObjectDisposedException){try{await Task.Delay(200,stop.Token).ConfigureAwait(false);}catch(OperationCanceledException){return;}}
  }
 });
 public void Dispose(){stop.Cancel();mutex.Dispose();}
 [DllImport("user32.dll")]static extern bool AllowSetForegroundWindow(int process);
}
