using System.Text.Json;
namespace ValorantMvm;
static class Verification
{
 public static async Task RunAsync(string fixtures,string reportPath,string? ownedReplay=null)
 {
  var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"verification-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  var checks=new List<string>();void Check(bool value,string name){if(!value)throw new Exception("Failed: "+name);checks.Add(name);}
  Check(new ProjectDocument().SchemaVersion==2,"New projects use camera-aware schema 2");
  var session=ProjectSession.Create(Path.Combine(root,"Public fixture project.mvmproject"));
  session.Save();var metadataReader=new InventoryService();
  foreach(var source in Directory.GetFiles(fixtures,"*.vrf").Order())
  {
   var before=ProjectSession.Hash(source);var metadata=await metadataReader.ReadAsync(source);
   var entry=await session.ImportAsync(source,metadata);
   Check(ProjectSession.Hash(source)==before,"Original preserved: "+Path.GetFileName(source));
   Check(ProjectSession.Hash(session.ResolveMedia(entry.RelativePath))==before,"Imported hash: "+Path.GetFileName(source));
  }
  Check(session.Document.Demos.Count==7,"Seven original inventory-backed imports");
  await session.ImportAsync(Path.Combine(fixtures,"harbor.vrf"),await metadataReader.ReadAsync(Path.Combine(fixtures,"harbor.vrf")));
  Check(session.Document.Demos.Count==7,"Duplicate content deduplicated");
  session.Select(session.Document.Demos.Last().Id);session.Save();var reopened=ProjectSession.Open(session.ManifestPath);
  Check(reopened.Document.Demos.Count==7&&reopened.Document.SelectedDemoId==session.Document.SelectedDemoId&&reopened.Document.ProjectId==session.Document.ProjectId,"Project round-trip preserves identity, entries and selection");
  bool rejected=false;try{reopened.ResolveMedia("../outside.vrf");}catch(InvalidDataException){rejected=true;}Check(rejected,"Path traversal refused");
  rejected=false;try{ProjectSession.Create(session.ManifestPath);}catch(IOException){rejected=true;}Check(rejected,"Unrelated existing project not overwritten");
  File.AppendAllText(session.ManifestPath," ");rejected=false;try{reopened.Save();}catch(IOException){rejected=true;}Check(rejected,"External edits protected by optimistic concurrency");
  var bad=Path.Combine(root,"unknown.mvmproject");File.WriteAllText(bad,"{\"SchemaVersion\":999}");rejected=false;try{ProjectSession.Open(bad);}catch(InvalidDataException){rejected=true;}Check(rejected,"Unknown project schema refused");
  File.WriteAllText(bad,"{}");rejected=false;try{ProjectSession.Open(bad);}catch(InvalidDataException){rejected=true;}Check(rejected,"Missing project fields refused rather than synthesizing identity");
  var malformed=JsonSerializer.Deserialize<ProjectDocument>(JsonSerializer.Serialize(session.Document))!;
  malformed.SelectedDemoId="absent";File.WriteAllText(bad,JsonSerializer.Serialize(malformed));rejected=false;try{ProjectSession.Open(bad);}catch(InvalidDataException){rejected=true;}Check(rejected,"Invalid saved selection refused");
  malformed.SelectedDemoId=null;malformed.Demos[0].RelativePath="media/other.vrf";File.WriteAllText(bad,JsonSerializer.Serialize(malformed));rejected=false;try{ProjectSession.Open(bad);}catch(InvalidDataException){rejected=true;}Check(rejected,"Media identity/path mismatch refused");
  Check(Capabilities.NativeReplay.Status==IntegrationStatus.NotImplemented&&Capabilities.Camera.Status==IntegrationStatus.NotImplemented,"Native handoff and camera capability cannot report fake readiness");
  var missing=ProjectSession.Open(session.ManifestPath);var first=missing.Document.Demos[0];
  File.Move(missing.ResolveMedia(first.RelativePath),missing.ResolveMedia(first.RelativePath)+".verification-backup");
  Check(!missing.MediaPresent(first),"Missing media detected without destructive repair");
  var original=Path.Combine(fixtures,first.Metadata.FileName);
  await missing.ImportAsync(original,await metadataReader.ReadAsync(original));
  Check(missing.MediaPresent(first)&&missing.Document.Demos.Count==7,"Reimport restores missing project copy without duplicating its record");
  var tamperSession=ProjectSession.Create(Path.Combine(root,"tamper-project","Tamper test.mvmproject"));
  var tampered=Path.Combine(root,"synthetic-tampered-copy.vrf");File.Copy(original,tampered);File.AppendAllText(tampered,"synthetic verification mutation");
  rejected=false;try{await tamperSession.ImportAsync(tampered,first.Metadata);}catch(InvalidDataException){rejected=true;}
  Check(rejected&&tamperSession.Document.Demos.Count==0&&!Directory.GetFiles(Path.Combine(tamperSession.Root,"media"),"*.tmp").Any(),"Changed source rejected with no entry or temporary files");
  if(ownedReplay is not null)
  {
   var ownedBefore=ProjectSession.Hash(ownedReplay);var ownedMetadata=await metadataReader.ReadAsync(ownedReplay);
   var ownedSession=ProjectSession.Create(Path.Combine(root,"owned-project","Owned replay.mvmproject"));
   var ownedEntry=await ownedSession.ImportAsync(ownedReplay,ownedMetadata);ownedSession.Save();
   Check(ownedMetadata.Branch=="++Ares-Core+release-13.08"&&ownedMetadata.DurationMs==1016006&&!ownedMetadata.ParserKnown,"Owned 13.08 metadata remains readable and parser support unavailable");
   Check(ProjectSession.Hash(ownedReplay)==ownedBefore&&ProjectSession.Hash(ownedSession.ResolveMedia(ownedEntry.RelativePath))==ownedBefore,"Owned replay import preserves original and verifies project copy");
  }
  var preview=ProjectSession.Create(Path.Combine(root,"Preview.mvmproject"));
  preview.Document.Demos=session.Document.Demos;preview.Document.SelectedDemoId=session.Document.Demos.First(d=>d.Metadata.FileName=="harbor.vrf").Id;preview.Save();
  CameraVerification.Run(preview,root,Check);preview.Save();
  ReadinessVerification.Run(preview,root,Check);
  NativeStageVerification.Run(preview.Document.Camera.Shots[0],Check);
  MeshReuseVerification.Run(Check);
  await SceneImportVerification.RunAsync(preview,root,Check);
  await FilmmakerVerification.RunAsync(preview,root,Check);
  await ReliabilityVerification.RunAsync(preview,root,Check);
  await ActorPlaybackVerification.RunAsync(root,Check);
  await HandoffVerification.RunAsync(preview,root,Check);
  await QualityVerification.RunAsync(preview,root,Check);
  File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=true,Checks=checks,PreviewProject=preview.ManifestPath,ForegroundWindowShown=false},new JsonSerializerOptions{WriteIndented=true}));
 }
}



