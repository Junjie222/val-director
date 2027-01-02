using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// Whether a match still has parts to prepare. A project can be started once it has none.
enum MatchReady { Unknown, Needed, Allowed, Complete }

// Looked up in the background, one match after another, and kept while the app runs. A match that was complete once stays so, also after the next
// game update: that is written down, by its SHA-256 only. Allowed: something is missing that this PC cannot make now, which never holds a match back.
sealed class MatchReadiness(string? file,Func<string,(MatchReady State,string Text)> look)
{
 readonly object gate=new();readonly HashSet<string> kept=Load(file);readonly string? optionalFile=OptionalPath(file);readonly HashSet<string> partial=LoadSubset(OptionalPath(file),file);readonly Dictionary<string,(MatchReady State,string Text)> answers=new(StringComparer.OrdinalIgnoreCase);
 readonly Queue<string> waiting=new();readonly HashSet<string> queued=new(StringComparer.OrdinalIgnoreCase);bool working;
 // An answer is new or different. Raised on a background thread.
 internal event Action? Changed;
 internal static MatchReadiness Live {get;}=new(NativePlacement.Offscreen?null:Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","prepared-matches.json"),Look);
 internal static MatchReadiness? ForChecks {get;set;}

 internal DemoInfo Mark(DemoInfo demo)
 {
  if(!demo.Supported||demo.Sha256 is not {Length:>0} sha)return demo;
  lock(gate)
  {
   if(kept.Contains(sha))return demo;
   if(answers.TryGetValue(sha,out var answer))return answer.State==MatchReady.Needed?demo with{Prepared=false,ToPrepare=answer.Text}:demo;
   Queue(sha);return demo with{Prepared=null};
  }
 }
 internal bool IsKept(string? sha){if(sha is not {Length:>0})return false;lock(gate)return kept.Contains(sha);}
 // True when the match was unlocked via fast-start while optional parts (skins, abilities, sounds) were skipped.
 internal bool HasOptionalParts(string? sha){if(sha is not {Length:>0})return false;lock(gate)return partial.Contains(sha);}
 // After something was prepared: every match that lacked a part is looked at again. Until then its last answer holds.
 internal void LookAgain(){lock(gate)foreach(var sha in answers.Where(a=>a.Value.State!=MatchReady.Complete).Select(a=>a.Key).Concat(partial).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())Queue(sha);}
 // A preparation that finished its selected parts unlocks this match. optionalSkipped = true remembers that optional parts can still be prepared later.
 internal void Remember(string sha,bool optionalSkipped=false)
 {
  bool changed;
  lock(gate)
  {
   var keptAdded=kept.Add(sha);var partialChanged=optionalSkipped?partial.Add(sha):partial.Remove(sha);
   if(keptAdded)Save(file,kept);if(partialChanged)Save(optionalFile,partial);
   changed=keptAdded||partialChanged;
  }
  if(changed)Changed?.Invoke();
 }
 void Queue(string sha)
 {
  if(!queued.Add(sha))return;waiting.Enqueue(sha);if(working)return;working=true;_=Task.Run(Work);
 }
 void Work()
 {
  while(true)
  {
   string sha;lock(gate){if(waiting.Count==0){working=false;return;}sha=waiting.Dequeue();queued.Remove(sha);}
   (MatchReady State,string Text) found;
   try{found=look(sha);}catch(Exception error)when(error is not OutOfMemoryException){found=(MatchReady.Allowed,"");}// a match that cannot be checked is not held back
   bool changed;
   lock(gate)
   {
    var known=answers.TryGetValue(sha,out var old);
    // Not listed as read just now, as happens while the packs are checked again: asked once more with the next list.
    if(found.State==MatchReady.Unknown){answers.Remove(sha);changed=false;}
    else
    {
     answers[sha]=found;changed=!known||old!=found;
     if(found.State==MatchReady.Complete)
     {
      if(kept.Add(sha))Save(file,kept);
      if(partial.Remove(sha)){Save(optionalFile,partial);changed=true;}
     }
    }
   }
   if(changed)Changed?.Invoke();
  }
 }
 static string? OptionalPath(string? file)=>file is null?null:Path.Combine(Path.GetDirectoryName(file)!,Path.GetFileNameWithoutExtension(file)+"-optional"+Path.GetExtension(file));
 static HashSet<string> LoadSubset(string? optionalFile,string? keptFile){var set=Load(optionalFile);if(set.Count>0)set.IntersectWith(Load(keptFile));return set;}
 static HashSet<string> Load(string? file)
 {
  try{if(file is null||!File.Exists(file)||new FileInfo(file).Length>1024*1024)return new(StringComparer.OrdinalIgnoreCase);return new((JsonSerializer.Deserialize<string?[]>(File.ReadAllText(file))??[]).OfType<string>().Where(ReplayPreparationPaths.IsSha),StringComparer.OrdinalIgnoreCase);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){return new(StringComparer.OrdinalIgnoreCase);}
 }
 static void Save(string? target,HashSet<string> set)
 {
  if(target is null)return;var temporary=target+"."+Guid.NewGuid().ToString("N")+".partial";
  try{Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.WriteAllText(temporary,JsonSerializer.Serialize(set.Order(StringComparer.Ordinal)));File.Move(temporary,target,true);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
  finally{try{File.Delete(temporary);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
 }

 internal static (MatchReady State,string Text) Of(IReadOnlyList<MatchStep> steps)=>
  steps.Any(s=>s.State is MatchStepState.Needed or MatchStepState.Paused)?(MatchReady.Needed,MapPreparationMatch.Summary(steps)):steps.All(s=>s.State is MatchStepState.Ready or MatchStepState.Done)?(MatchReady.Complete,""):(MatchReady.Allowed,"");
 static (MatchReady,string) Look(string sha)
 {
  if(ReplayPacks.ForSha(sha) is not { } pack)return(MatchReady.Unknown,"");if(pack.BuiltIn)return(MatchReady.Complete,"");
  // A match that came with its own files, map and agents opens as it always did. A newer game version could only add to it.
  if(OpensAsItIs(pack.Root is { } root&&AutomaticReplayImport.IsCached(root),ReplayPacks.MapFor(pack),pack.StandIns?.Agents is {Count:>0}))return(MatchReady.Allowed,"");
  // Without VALORANT nothing can be made, so the match opens with what is here.
  if(GameInstallFinder.Find() is not { } game)return(MatchReady.Allowed,"");
  return Of(MapPreparationMatch.Steps(MatchNeeds.Of(pack,null,false,game.Folder,BuildOf(game.Executable),true)));
 }
 internal static bool OpensAsItIs(bool madeHere,MapPack? map,bool standIns)=>!madeHere&&!standIns&&map is {Placeholder:false,Flat:false};
 // The version is searched for in the whole program file, so it is asked once for each file.
 static readonly object buildGate=new();static (string Path,long Length,DateTime Written,string? Build)? lastBuild;
 internal static string? BuildOf(string executable)
 {
  var info=new FileInfo(executable);
  lock(buildGate)
  {
   if(lastBuild is { } known&&known.Path==info.FullName&&known.Length==info.Length&&known.Written==info.LastWriteTimeUtc)return known.Build;
   var build=GameInstallFinder.ReadBuild(executable);lastBuild=(info.FullName,info.Length,info.LastWriteTimeUtc,build);return build;
  }
 }
}
