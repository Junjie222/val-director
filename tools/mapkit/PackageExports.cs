// Reads a package export by export. Level and light packages take gigabytes when every export is read and kept, so a tool asks for
// the class name first (it comes from the export table), reads what it needs and lets go of what it has written.
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;

static class PackageExports
{
 /// <summary>The class name as UObject.ExportType gives it, without reading the export; null when only reading can tell.</summary>
 public static string? ClassName(IPackage package,int index)=>Class(package,index)?.Name.Text;
 public static string ClassPath(IPackage package,int index)=>Class(package,index)?.GetPathName()??"";
 static ResolvedObject? Class(IPackage package,int index)=>package is IoPackage io?io.ResolveObjectIndex(io.ExportMap[index].ClassIndex):null;
 /// <summary>True for a class of the game's code. Blueprint classes are packages of their own and can derive from anything.</summary>
 public static bool Native(IPackage package,int index)=>package is IoPackage io&&io.ExportMap[index].ClassIndex.IsScriptImport;
 /// <summary>The class of the game's code a blueprint class derives from; null when it cannot be told.</summary>
 public static string? NativeBase(IPackage package,int index)
 {
  try{var current=Class(package,index)?.Object?.Value as UStruct;for(var depth=0;current is not null and not UScriptClass&&depth<64;depth++)current=current.SuperStruct?.Load<UStruct>();return(current as UScriptClass)?.Name;}
  catch{return null;}
 }
 public static UObject Read(IPackage package,int index)=>package.ExportsLazy[index].Value;
 public static void Release(IPackage package,int index)=>package.ExportsLazy[index]=new Lazy<UObject>(()=>throw new InvalidOperationException("Export "+index+" was already released"));
 // The collector would let the process grow far over what it needs before it looks at the large arrays again.
 public static void Trim(){if(GC.GetTotalMemory(false)>256L<<20)GC.Collect();}
}
