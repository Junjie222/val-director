using System.Diagnostics;
using System.IO;

namespace ValorantMvm;

public static class LinkPathsVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  var root=LinkPaths.Real(Directory.CreateTempSubdirectory("valorant-director-links-").FullName);var junction=Path.Combine(root,"moved");
  try
  {
   var real=Directory.CreateDirectory(Path.Combine(root,"real","app")).FullName;var file=Path.Combine(real,"scene.json");File.WriteAllText(file,"{}");
   using(var p=Process.Start(new ProcessStartInfo("cmd.exe",["/c","mklink","/J",junction,Path.Combine(root,"real")]){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})!){p.StandardOutput.ReadToEnd();p.WaitForExit();}
   Check(Directory.Exists(junction),"A junction can be made for the check");
   var through=Path.Combine(junction,"app","scene.json");
   Check(LinkPaths.IsLink(junction)&&!LinkPaths.IsLink(root)&&!LinkPaths.IsLink(file)&&!LinkPaths.IsLink(Path.Combine(root,"missing")),"Only the junction itself is a link");
   Check(LinkPaths.HasLink(through)&&!LinkPaths.HasLink(file),"A file behind a junction is found behind it");
   Check(LinkPaths.HasLink(through,root)&&!LinkPaths.HasLink(through,junction),"A link above the given root does not count");
   Check(LinkPaths.Real(through).Equals(file,StringComparison.OrdinalIgnoreCase),"A path behind a junction leads to the real file");
   Check(LinkPaths.Real(Path.Combine(junction,"new","take.json")).Equals(Path.Combine(root,"real","new","take.json"),StringComparison.OrdinalIgnoreCase),"So does the path of a file that does not exist yet");
   Check(LinkPaths.Real(file).Equals(file,StringComparison.OrdinalIgnoreCase)&&LinkPaths.Real("")=="","A path without links stays the same");
   Check(!LinkPaths.HasLink(LinkPaths.Local)&&!LinkPaths.HasLink(LinkPaths.Documents),"The user's folders are reached without links");
   var refused=false;try{ReplayPreparationPaths.NoReparse(through);}catch(IOException){refused=true;}Check(refused,"Preparation still refuses a file behind a junction");
   ReplayPreparationPaths.NoReparse(LinkPaths.Real(through));passed.Add("and takes the real one");
  }
  finally{if(Directory.Exists(junction))Directory.Delete(junction,false);Directory.Delete(root,true);}
  return passed;
 }
}
