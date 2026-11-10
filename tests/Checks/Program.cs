using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

// Runs one CPU-only verification class of the app: a static class in namespace ValorantMvm with
// "public static IReadOnlyList<string> Run()" that throws on the first failed check.
static class Program
{
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length!=3){Console.Error.WriteLine("Usage: Checks <app-dll> <VerificationClass> <new-result-json>");return 2;}
  var dll=Path.GetFullPath(args[0]);var output=Path.GetFullPath(args[2]);
  if(File.Exists(output))throw new IOException("Result file must be new.");
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  AssemblyLoadContext.Default.Resolving+=(_,name)=>{var p=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(p)?AssemblyLoadContext.Default.LoadFromAssemblyPath(p):null;};
  try
  {
   var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
   var method=assembly.GetType("ValorantMvm."+args[1],true)!.GetMethod("Run",BindingFlags.Static|BindingFlags.Public,Type.EmptyTypes)??throw new MissingMethodException(args[1],"Run");
   var checks=(IReadOnlyList<string>)method.Invoke(null,null)!;
   foreach(var check in checks)Console.WriteLine("PASS "+check);
   File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Class=args[1],Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
  }
  catch(Exception error)
  {
   var reason=error is TargetInvocationException {InnerException:not null} invocation?invocation.InnerException!:error;
   Console.Error.WriteLine(reason);File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=false,Class=args[1],Error=reason.ToString()},new JsonSerializerOptions{WriteIndented=true}));return 1;
  }
 }
}
