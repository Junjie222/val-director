using System.Diagnostics;
internal static class NativeSafety
{
 internal static bool IsGame(string name) => name.Equals("VALORANT", StringComparison.OrdinalIgnoreCase) || name.Equals("VALORANT-Win64-Shipping", StringComparison.OrdinalIgnoreCase);
 internal static bool GameRunning()
 {
  foreach(var p in Process.GetProcesses()) using(p) { try { if(IsGame(p.ProcessName)) return true; } catch(InvalidOperationException) {} }
  return false;
 }
 static bool Under(string path,string root) => (Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 static bool NoLinks(string path)
 {
  for(var p=Path.GetFullPath(path);p is not null;p=Path.GetDirectoryName(p))
   if((Directory.Exists(p)||File.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0&&(Directory.Exists(p)?(FileSystemInfo)new DirectoryInfo(p):new FileInfo(p)).LinkTarget is not null) return false;
  return true;
 }
 internal static bool OutputAllowed(string output,string paks,string bundle)
 {
  try {
   output=Path.GetFullPath(output);paks=Path.GetFullPath(paks);bundle=Path.GetFullPath(bundle);
   var install=paks;
   // Protect the entire conventional install, not just its archive directory.
   var dir=new DirectoryInfo(paks);
   if(dir.Name.Equals("Paks",StringComparison.OrdinalIgnoreCase)&&dir.Parent?.Name.Equals("Content",StringComparison.OrdinalIgnoreCase)==true&&dir.Parent.Parent?.Name.Equals("ShooterGame",StringComparison.OrdinalIgnoreCase)==true)
    install=dir.Parent.Parent.Parent?.FullName??paks;
   return NoLinks(output)&&NoLinks(paks)&&NoLinks(bundle)&&!Under(output,install)&&!Under(install,output)&&!Under(output,bundle)&&!Under(bundle,output);
  } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {return false;}
 }
}
