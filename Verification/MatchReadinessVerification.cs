using System.IO;
namespace ValorantMvm;

// A project can be started only once its match has nothing left to prepare. Made-up matches; run by tests/Checks.
public static class MatchReadinessVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string label){if(!ok)throw new InvalidDataException(label);checks.Add(label);}
  void Settle(Func<bool> done,string label){var end=DateTime.UtcNow.AddSeconds(10);while(!done()&&DateTime.UtcNow<end)Thread.Sleep(5);Require(done(),label);}
  static string Sha(char c)=>new(c,64);
  static DemoInfo Card(char c,bool supported=true)=>new(c+".vrf",c+"","",[],supported,supported?null:"made-up"){Sha256=Sha(c)};
  static MatchStep Step(MatchStepState state)=>new("map","Map",state,"",350);
  var folder=Path.Combine(Path.GetTempPath(),"mvm-ready-"+Guid.NewGuid().ToString("N"));var file=Path.Combine(folder,"prepared-matches.json");
  try
  {
   Require(MatchReadiness.Of([Step(MatchStepState.Ready),Step(MatchStepState.Needed)]) is {State:MatchReady.Needed,Text:"1 part to prepare, about 350 MB."}&&MatchReadiness.Of([Step(MatchStepState.Paused)]).State==MatchReady.Needed,"A part that can still be made holds the match back and says how much it is");
   Require(MatchReadiness.Of([Step(MatchStepState.Ready),Step(MatchStepState.Done)]).State==MatchReady.Complete,"A match with every part is complete");
   Require(MatchReadiness.Of([Step(MatchStepState.Ready),Step(MatchStepState.Unavailable),Step(MatchStepState.Failed)]).State==MatchReady.Allowed,"A part this PC cannot make does not lock the match");
   var real=ReplayPacks.Pitt;Require(MatchReadiness.OpensAsItIs(false,real,false)&&!MatchReadiness.OpensAsItIs(true,real,false)&&!MatchReadiness.OpensAsItIs(false,null,false)&&!MatchReadiness.OpensAsItIs(false,real,true),"A match that came with its own files, map and agents is never locked");
   // At a start every match that was read before is looked at once more. That is no queue, and a failure still says so.
   var known=AutomaticReplayImport.CheckingCard(Path.Combine(folder,"replay.vrf"),Sha('a'),null);Require(known is {IsChecking:true,PreparationState:ReplayPreparationState.Queued}&&DemoInfo.Count([known,known with{PreparationState=ReplayPreparationState.Preparing}])=="0 ready  ·  1 checking  ·  1 preparing","A saved match waits as checking, then says preparing once the work starts");
   var working=AutomaticReplayImport.CheckingCard(Path.Combine(folder,"replay.vrf"),Sha('a'),new(Path.Combine(folder,"replay.vrf"),Sha('a'),ReplayPreparationState.Preparing,"validate_match","Checking player movement"));Require(working is {IsChecking:false,UnsupportedReason:"Checking player movement"},"A saved match being prepared again shows its real step and is not called checking");
   var clock=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);var bar=new ReplayPreparationProgress(20L<<20,clock);bar.Report("metadata","Reading the replay header",clock);clock=clock.AddSeconds(1);bar.Report("decode","Reading the match: 100%",clock);clock=clock.AddSeconds(1);bar.Report("build_match","Building player movement",clock);var leftAtStart=bar.RemainingSeconds(clock);clock=clock.AddSeconds(20);var leftLater=bar.RemainingSeconds(clock);Require(double.IsFinite(leftAtStart)&&leftAtStart>leftLater&&leftLater>=0,"The time left falls as the reading goes on");
   Require(!(known with{PreparationState=ReplayPreparationState.Failed}).IsChecking&&!Card('a',false).IsChecking&&DemoInfo.Count([Card('a',false) with{PreparationState=ReplayPreparationState.Queued}])=="0 ready  ·  1 preparing","A new match is still said to be prepared");
   Require(DemoInfo.Count([Card('a',false) with{NeedsRead=true}])=="0 ready  ·  1 not read","An unread replay is counted as not read instead of not supported");
   Require(DemoInfo.Count([Card('a',false) with{PreparationState=ReplayPreparationState.Ready}])=="0 ready  ·  1 preparing","A finalizing replay pack is never counted as not supported");
   var states=new System.Collections.Concurrent.ConcurrentDictionary<string,MatchReady>();states[Sha('a')]=MatchReady.Needed;states[Sha('b')]=MatchReady.Complete;states[Sha('c')]=MatchReady.Allowed;states[Sha('d')]=MatchReady.Unknown;
   var looks=0;var told=0;using var open=new ManualResetEventSlim();
   var ready=new MatchReadiness(file,sha=>{open.Wait();Interlocked.Increment(ref looks);return sha==Sha('e')?throw new IOException("made-up"):(states[sha],"2 parts");});ready.Changed+=()=>Interlocked.Increment(ref told);
   var first=ready.Mark(Card('a'));Require(first is {Prepared:null,CanStart:false}&&DemoInfo.Count([first])=="0 ready  ·  1 checking","A match cannot be started while it is being looked at");
   Require(ready.Mark(Card('f',false)) is {Prepared:true,CanStart:false}&&ready.Mark(new("x.vrf","x","",[],true,null)) is {CanStart:true},"Only a match that opens is looked at");
   ready.Mark(Card('a'));foreach(var c in "bcde")ready.Mark(Card(c));open.Set();
   Settle(()=>ready.Mark(Card('a')).Prepared==false,"A match with parts to prepare is held back");var held=ready.Mark(Card('a'));
   Require(held is {CanStart:false,ToPrepare:"2 parts"}&&DemoInfo.Count([held,Card('b')])=="1 ready  ·  1 to prepare","The list counts it as one to prepare");
   Require(DemoDiscovery.Select([held,Card('b')],held)?.Sha256==Sha('b'),"A new project never starts with it");
   Settle(()=>ready.Mark(Card('b')).CanStart&&ready.Mark(Card('c')).CanStart,"A complete match, and one with a part this PC cannot make, can be started");
   Settle(()=>ready.Mark(Card('e')).CanStart,"A match that cannot be checked is not held back");
   Require(ready.Mark(Card('d')).Prepared is null,"A match that is not read right now stays open");Settle(()=>{lock(states)return Volatile.Read(ref looks)>=5;},"Every match is looked at");
   states[Sha('d')]=MatchReady.Complete;Settle(()=>ready.Mark(Card('d')).CanStart,"It is asked again with the next list");
   var before=Volatile.Read(ref told);states[Sha('a')]=MatchReady.Complete;Require(ready.Mark(Card('a')).Prepared==false,"The last answer holds until it is looked at again");
   ready.LookAgain();Settle(()=>ready.Mark(Card('a')).CanStart,"After it was prepared it can be started");Require(Volatile.Read(ref told)>before,"The list hears about it");
   var next=new MatchReadiness(file,_=>(MatchReady.Needed,"new game version"));Require(next.Mark(Card('a')).CanStart&&next.Mark(Card('b')).CanStart,"The next start knows the complete ones at once, also after a game update");
   Settle(()=>next.Mark(Card('c')).Prepared==false,"One that was only let through is looked at again");
   next.Remember(Sha('c'));Require(next.Mark(Card('c')).CanStart&&!next.HasOptionalParts(Sha('c'))&&new MatchReadiness(file,_=>(MatchReady.Needed,"")).Mark(Card('c')).CanStart,"A preparation that tried every part is not asked for again");
   // Fast-start unlock: skipping optional parts unlocks the match immediately while keeping optional parts discoverable across restarts.
   var fastState=MatchReady.Needed;var fastChanges=0;
   var fast=new MatchReadiness(file,_=>(fastState,"3 optional parts"));fast.Changed+=()=>Interlocked.Increment(ref fastChanges);
   fast.Remember(Sha('0'),optionalSkipped:true);
   Require(fast.Mark(Card('0')).CanStart&&fast.IsKept(Sha('0'))&&fast.HasOptionalParts(Sha('0'))&&!fast.HasOptionalParts(Sha('c')),"Fast-start unlocks immediately and marks optional parts pending");
   var reloaded=new MatchReadiness(file,_=>(fastState,"3 optional parts"));
   Require(reloaded.Mark(Card('0')).CanStart&&reloaded.HasOptionalParts(Sha('0'))&&!reloaded.HasOptionalParts(Sha('c')),"Fast-start optional-parts mark persists across restart");
   var beforeFastClear=Volatile.Read(ref fastChanges);fastState=MatchReady.Complete;fast.LookAgain();
   Settle(()=>!fast.HasOptionalParts(Sha('0'))&&Volatile.Read(ref fastChanges)>beforeFastClear,"Completing optional parts clears the pending mark on LookAgain");
   Require(!new MatchReadiness(file,_=>(MatchReady.Needed,"")).HasOptionalParts(Sha('0'))&&new MatchReadiness(file,_=>(MatchReady.Needed,"")).Mark(Card('0')).CanStart,"Cleared optional-parts mark persists while match stays unlocked");
   fast.Remember(Sha('1'),optionalSkipped:true);Require(fast.HasOptionalParts(Sha('1')),"Another fast-start match tracks optional parts");
   fast.Remember(Sha('1'));Require(!fast.HasOptionalParts(Sha('1'))&&!new MatchReadiness(file,_=>(MatchReady.Needed,"")).HasOptionalParts(Sha('1')),"Remembering a full preparation clears optional-parts pending immediately");
   File.WriteAllText(file,"{broken");var broken=new MatchReadiness(file,_=>(MatchReady.Allowed,""));Require(broken.Mark(Card('a')).Prepared is null&&!broken.HasOptionalParts(Sha('0')),"A damaged list of matches is started over");
   var usual=FirstStart.Folder;
   try
   {
    FirstStart.Folder=Path.Combine(folder,"new-pc");Require(FirstStart.Take()&&!FirstStart.Take(),"Setup opens by itself on the first start and only then");
    foreach(var known2 in new[]{"recent-projects.json","setup-checks.json"}){FirstStart.Folder=Path.Combine(folder,known2+"-pc");Directory.CreateDirectory(FirstStart.Folder);File.WriteAllText(Path.Combine(FirstStart.Folder,known2),"{}");Require(!FirstStart.Take(),"A PC that was used before does not get it: "+known2);}
    FirstStart.Folder=file;Require(!FirstStart.Take(),"A folder that cannot be written keeps the normal start");FirstStart.Folder=null;Require(!FirstStart.Take(),"Checks without a folder keep the normal start");
   }
   finally{FirstStart.Folder=usual;}
   // A picture run names a match by the start of its replay's hash.
   var packs=Path.Combine(folder,"space","packs");foreach(var name in new[]{"abcdef"+new string('1',58),"abcd99"+new string('1',58),"ffff00"+new string('1',58)})Directory.CreateDirectory(Path.Combine(packs,name));
   foreach(var name in Directory.GetDirectories(packs).Where(d=>!d.Contains("ffff00")))File.WriteAllText(Path.Combine(name,"replay-manifest.json"),"{}");string? Named(string start)=>PreparedMatch.Prepared(start,[Path.Combine(folder,"space"),Path.Combine(folder,"nowhere")]);
   Require(Named("ABCDEF")=="abcdef"+new string('1',58)&&Named("abcd99")=="abcd99"+new string('1',58),"The start of a hash finds its prepared match");
   Require(Named("abcd")is null&&Named("ffff00")is null&&Named("../../")is null&&Named("123456")is null,"One that is too short, unfinished, no hash or not there finds none");
   // Auto-updater version ordering and GitHub Releases parsing (supports pre-releases, release tags, and sha256 digest).
   Require(AutoUpdater.CompareSemVer("0.1.0-alpha.2","0.1.0-alpha.1")>0&&AutoUpdater.CompareSemVer("0.1.0-alpha.10","0.1.0-alpha.2")>0&&AutoUpdater.CompareSemVer("0.1.0","0.1.0-alpha.9")>0&&AutoUpdater.CompareSemVer("0.1.0-alpha.1","0.1.0-alpha.1")==0&&AutoUpdater.CompareSemVer("0.1.0-alpha.1","0.1.0-alpha.2")<0,"AutoUpdater semver comparison orders alpha, numeric prereleases, and full releases");
   using(var releaseDoc=System.Text.Json.JsonDocument.Parse("""
   [
    {"draft":true,"tag_name":"v9.9.9","assets":[{"name":"Valorant-Director-9.9.9-win-x64.zip","browser_download_url":"https://example.invalid/draft.zip","size":100}]},
    {"draft":false,"prerelease":true,"tag_name":"v0.1.0-alpha.2","name":"Valorant Director 0.1.0-alpha.2","html_url":"https://github.com/Junjie222/val-director/releases/tag/v0.1.0-alpha.2","assets":[
      {"name":"Valorant-Director-0.1.0-alpha.2-win-x64.zip","browser_download_url":"https://example.invalid/a2.zip","size":123456789,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","updated_at":"2027-01-02T01:00:00Z"},
      {"name":"Valorant-Director-0.1.0-alpha.2-win-x64.zip.sha256","browser_download_url":"https://example.invalid/a2.zip.sha256","size":100}
    ]}
   ]
   """))
   {
    var parsed=AutoUpdater.ParseLatestRelease(releaseDoc.RootElement);
    Require(parsed is {Tag:"v0.1.0-alpha.2",Version:"0.1.0-alpha.2",SizeBytes:123456789,ShaUrl:"https://example.invalid/a2.zip.sha256",AssetDigest:"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"},"AutoUpdater skips drafts and parses prerelease zip, sha256 URL, and digest");
   }
   // HiddenDemos hides demos from the Demos menu without touching files, persists to disk, and restores cleanly.
   var prevHidden=HiddenDemos.OverrideFile;
   try
   {
    HiddenDemos.OverrideFile=Path.Combine(folder,"hidden-demos.json");
    var sampleDemo=Path.Combine(folder,"match1.vrf");
    Require(!HiddenDemos.IsHidden(sampleDemo,Sha('h')),"Unseen demo is visible by default");
    HiddenDemos.Hide(sampleDemo,Sha('h'));
    Require(HiddenDemos.IsHidden(sampleDemo,null)&&HiddenDemos.IsHidden(Path.Combine(folder,"other.vrf"),Sha('h')),"Hidden demo is matched by path and SHA-256");
    HiddenDemos.Unhide(sampleDemo,Sha('h'));
    Require(!HiddenDemos.IsHidden(sampleDemo,Sha('h')),"Unhiding a demo restores visibility");
    HiddenDemos.Hide(sampleDemo,Sha('h'));
    HiddenDemos.UnhideAll();
    Require(!HiddenDemos.IsHidden(sampleDemo,Sha('h')),"UnhideAll clears all hidden demos");
   }
   finally{HiddenDemos.OverrideFile=prevHidden;}
   return checks;
  }
  finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
 }
}
