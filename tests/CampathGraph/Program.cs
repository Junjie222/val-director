using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

static class Program
{
 [STAThread]
 static int Main(string[] args)
 {
  if(args.Length is not (2 or 3)){Console.Error.WriteLine("Usage: CampathGraph <app-dll> <new-result-json> [new-picture.png]");return 2;}
  var dll=Path.GetFullPath(args[0]);var output=Path.GetFullPath(args[1]);
  if(File.Exists(output))throw new IOException("Result file must be new.");
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  AssemblyLoadContext.Default.Resolving+=(_,name)=>{var p=Path.Combine(Path.GetDirectoryName(dll)!,name.Name+".dll");return File.Exists(p)?AssemblyLoadContext.Default.LoadFromAssemblyPath(p):null;};
  try
  {
   var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);
   var method=assembly.GetType("ValorantMvm.CampathGraphVerification",true)!.GetMethod("Run",BindingFlags.Static|BindingFlags.Public)!;
   var checks=(IReadOnlyList<string>)method.Invoke(null,[args.Length==3?Path.GetFullPath(args[2]):null])!;
   foreach(var check in checks)Console.WriteLine("PASS "+check);
   File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
  }
  catch(Exception error)
  {
   var reason=error is TargetInvocationException {InnerException:not null} invocation?invocation.InnerException!:error;
   Console.Error.WriteLine(reason);File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=false,Error=reason.ToString()},new JsonSerializerOptions{WriteIndented=true}));return 1;
  }
 }
}
