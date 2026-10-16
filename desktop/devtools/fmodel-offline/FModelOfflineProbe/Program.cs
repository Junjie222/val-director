using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
if(args.Length!=2||File.Exists(args[1]))return 2;
var bundle=Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving+=(context,name)=>{var file=Path.Combine(bundle,name.Name+".dll");return File.Exists(file)?context.LoadFromAssemblyPath(file):null;};
var records=new List<object>();
foreach(var file in new[]{"OodleSharp.dll","Oodle.NET.dll","CUE4Parse.dll","CUE4Parse-Conversion.dll"})
{
 var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(bundle,file));Type[] types;
 try{types=assembly.GetTypes();}catch(ReflectionTypeLoadException error){types=error.Types.OfType<Type>().ToArray();}
 var selected=types.Where(t=>file.StartsWith("Oodle")||t.FullName is not null&&(t.FullName.Contains("Oodle")||t.Name=="Compression"||t.Name=="CUE4ParseNatives"||t.Name=="DefaultFileProvider"||t.Name=="VersionContainer"||t.Name=="EGame"||file=="CUE4Parse-Conversion.dll"&&t.IsPublic));
 records.Add(new{File=file,assembly.FullName,InformationalVersion=assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,Resources=assembly.GetManifestResourceNames().Where(n=>n.Contains("usmap",StringComparison.OrdinalIgnoreCase)||n.Contains("oodle",StringComparison.OrdinalIgnoreCase)).ToArray(),Types=selected.Select(t=>new{t.FullName,Constructors=t.GetConstructors().Select(c=>c.ToString()).ToArray(),Methods=t.GetMethods(BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly).Select(m=>m.ToString()).ToArray(),Properties=t.GetProperties(BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly).Select(p=>p.ToString()).ToArray(),Fields=t.GetFields(BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly).Select(f=>f.ToString()).ToArray(),EnumValues=t.IsEnum?Enum.GetNames(t):null}).ToArray()});
}
File.WriteAllText(args[1],JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine("Inspected approved bundled library APIs; no GUI entry point or downloader invoked");return 0;
