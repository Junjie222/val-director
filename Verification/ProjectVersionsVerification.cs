using System.IO;
using System.Windows.Threading;
namespace ValorantMvm;

public static class ProjectVersionsVerification
{
 public static IReadOnlyList<string> Run()
 {
  var passed=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);passed.Add(name);}
  var root=LinkPaths.Real(Directory.CreateTempSubdirectory("valorant-director-versions-").FullName);
  try
  {
   var versions=new ProjectVersions(Path.Combine(root,"versions"));var store=new CineProjectStore(Path.Combine(root,"Projects"),Path.Combine(root,"recent.json")){Versions=versions};
   var session=store.Create(store.ProjectsFolder,"Ace",new string('a',64),Path.Combine(root,"match.vrf"),60000);session.Save();Check(versions.List(session.PathName).Count==0,"The first save has nothing to keep");
   for(var i=1;i<=3;i++){Thread.Sleep(5);session.Project.Notes="Take "+i;session.Save();}
   var list=versions.List(session.PathName);Check(list.Count==3&&list[0].SavedUtc>list[1].SavedUtc&&CineProjectStore.Read(list[0].File).Notes=="Take 2"&&CineProjectStore.Read(session.PathName).Notes=="Take 3","Every save keeps the file it replaces, newest first");
   Check(Directory.GetFiles(store.ProjectsFolder).Length==1,"The project folder still holds one file");
   var opened=ProjectVersions.Restore(list[1],session.PathName);var copy=CineProjectStore.Read(opened);
   Check(copy.Notes=="Take 1"&&copy.Name==Path.GetFileNameWithoutExtension(opened)&&Path.GetDirectoryName(opened)==store.ProjectsFolder&&CineProjectStore.Read(session.PathName).Notes=="Take 3","An earlier version opens as its own project; the current one stays");
   Check(ProjectVersions.Restore(list[1],session.PathName)==opened,"Opening it again finds the same project");
   Check(store.Open(opened).Project.Notes=="Take 1","The opened version is a normal project");
   var now=new DateTime(2026,12,22,12,0,0,DateTimeKind.Utc);var times=new List<DateTime>();for(var d=0;d<30;d++)for(var h=0;h<4;h++)times.Add(now.AddDays(-d).AddMinutes(-h));
   var kept=ProjectVersions.Kept(times);Check(times.Take(10).All(kept.Contains)&&kept.Count==10+11&&kept.Min()>=now.AddDays(-14),"Ten recent saves and the last one of each of fourteen days stay");
   Check(ProjectVersions.Kept([now.AddDays(-400),now.AddDays(-401)]).Count==2,"A project that rested keeps its versions");
   var blocked=new CineProjectStore(store.ProjectsFolder,Path.Combine(root,"recent.json")){Versions=new(session.PathName)};var other=blocked.Open(session.PathName);other.Project.Notes="Take 4";other.Save();Check(CineProjectStore.Read(session.PathName).Notes=="Take 4","A version that can't be kept never stops a save");
   // Recovery copies follow the changes: written once an edit has settled, and at least every ten seconds while edits go on.
   long changes=0;var clock=TimeSpan.Zero;var pace=new CheckpointPace(()=>changes,()=>clock);bool Step(double seconds){clock+=TimeSpan.FromSeconds(seconds);return pace.Due();}
   Check(!Step(1)&&!Step(60),"Without a change nothing is written");changes++;Check(!Step(1),"An edit waits until it has settled");Check(Step(1),"Then its copy is due");pace.Written();Check(!Step(1)&&!Step(30),"One copy per change");
   var due=0;for(var i=0;i<24;i++){changes++;if(Step(1)){due++;pace.Written();}}Check(due==2,"Edits without a pause are copied every ten seconds");
   changes++;Step(1);Step(1);Check(Step(1),"A copy that could not be written stays due");
  }
  finally{Directory.Delete(root,true);}
  return passed;
 }
}
