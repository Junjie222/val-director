using System.IO;
using System.Text.Json;

namespace ValorantMvm;

public static class PcChecksVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  // Graphics cards: only a clearly bigger card that is not the one in use counts.
  const long gb=1L<<30;var intel=new DisplayCard("Intel(R) Iris(R) Xe Graphics",0x8086,128L<<20);var amd=new DisplayCard("AMD Radeon(TM) Graphics",0x1002,512L<<20);
  var nvidia=new DisplayCard("NVIDIA GeForce RTX 4060 Laptop GPU",0x10DE,8*gb);var older=new DisplayCard("NVIDIA GeForce RTX 4060",0x10DE,8*gb);var remote=new DisplayCard("Remote Display Adapter",0x1414,4*gb);
  Check(PcChecks.FasterCard("Intel(R) Iris(R) Xe Graphics",[intel,nvidia])==nvidia&&PcChecks.FasterCard("AMD Radeon(TM) Graphics",[amd,nvidia])==nvidia,"The built-in card of a laptop with a second card is reported");
  Check(PcChecks.FasterCard("NVIDIA GeForce RTX 4060 Laptop GPU/PCIe/SSE2",[intel,older,nvidia]) is null,"The fast card in use is recognised with the driver's additions to its name");
  Check(PcChecks.FasterCard("Intel(R) Iris(R) Xe Graphics",[intel]) is null&&PcChecks.FasterCard("Intel(R) Iris(R) Xe Graphics",[intel,remote]) is null,"One card, or a remote display card, is no reason to speak up");
  Check(PcChecks.FasterCard("NVIDIA GeForce RTX 4060/PCIe/SSE2",[older,new("NVIDIA GeForce RTX 3080",0x10DE,10*gb)]) is null,"Two cards of similar size are left alone");
  Check(PcChecks.FasterCard(null,[intel,nvidia]) is null&&PcChecks.FasterCard("Unknown",[intel,nvidia]) is null,"A card that is not on the list is not judged");
  var issue=PcChecks.SlowCardIssue(intel.Name,[intel,nvidia]);Check(issue is {Id:"card",Blocking:false}&&issue.Text.Contains(nvidia.Name,StringComparison.Ordinal),"The message names the faster card");
  _=PcChecks.Cards();passed.Add("The cards of this PC can be listed");
  // Folders and drives.
  Check(PcChecks.FolderIssue(@"\\server\share\Valorant Director",true,[]) is {Id:"folder"}&&PcChecks.FolderIssue(@"C:\Valorant Director",false,[null,"",@"C:\Users\Public\OneDrive"]) is null,"A network folder is reported, an ordinary one is not");
  Check(PcChecks.FolderIssue(@"C:\Users\Public\OneDrive\Desktop\Valorant Director",false,[@"C:\Users\Public\OneDrive"]) is {Id:"folder"}&&PcChecks.FolderIssue(@"C:\Users\Public\OneDrive2\App",false,[@"C:\Users\Public\OneDrive"]) is null,"A OneDrive folder is reported, a folder with a similar name is not");
  Check(PcChecks.DriveIssue(@"E:\Renders","FAT32") is {Id:"drive"}&&PcChecks.DriveIssue(@"E:\Renders","exFAT") is null&&PcChecks.DriveIssue(@"E:\Renders","NTFS") is null,"Only a drive with the 4 GB limit is reported");
  Check(Path.IsPathFullyQualified(LinkPaths.Documents)&&Path.IsPathFullyQualified(LinkPaths.Local),"The user's folders are always full paths");
  // Files of a release.
  var root=Directory.CreateTempSubdirectory("valorant-director-files-").FullName;
  try
  {
   Check(PcChecks.FilesIssue(root) is null,"A build without a file list is not checked");
   File.WriteAllText(Path.Combine(root,"a.txt"),"12345");File.WriteAllText(Path.Combine(root,"b.txt"),"1");
   File.WriteAllText(Path.Combine(root,PcChecks.ReleaseList),JsonSerializer.Serialize(new{schema=PcChecks.ReleaseSchema,files=new[]{new{path="a.txt",bytes=5},new{path="b.txt",bytes=1}}}));
   Check(PcChecks.FilesIssue(root) is null,"A complete copy passes");
   File.WriteAllText(Path.Combine(root,"b.txt"),"");Check(PcChecks.FilesIssue(root)?.Text.StartsWith("b.txt is missing or changed.",StringComparison.Ordinal)==true,"A file that was cut short is named");
   File.Delete(Path.Combine(root,"a.txt"));Check(PcChecks.FilesIssue(root)?.Text.StartsWith("2 of 2 files",StringComparison.Ordinal)==true,"Several missing files are counted");
   File.WriteAllText(Path.Combine(root,PcChecks.ReleaseList),"{");Check(PcChecks.FilesIssue(root) is {Id:"files"},"A damaged list is reported");
  }
  finally{Directory.Delete(root,true);}
  return passed;
 }
}
