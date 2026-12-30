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
   var known=AutomaticReplayImport.CheckingCard(Path.Combine(folder,"replay.vrf"),Sha('a'),null);Require(known is {IsChecking:true,PreparationState:ReplayPreparationState.Queued}&&DemoInfo.Count([known,known with{PreparationState=ReplayPreparationState.Preparing}])=="0 ready  ·  2 checking","A match that was read before is being checked at a start, not queued");
   Require(!(known with{PreparationState=ReplayPreparationState.Failed}).IsChecking&&!Card('a',false).IsChecking&&DemoInfo.Count([Card('a',false) with{PreparationState=ReplayPreparationState.Queued}])=="0 ready  ·  1 preparing","A new match is still said to be prepared");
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
   next.Remember(Sha('c'));Require(next.Mark(Card('c')).CanStart&&new MatchReadiness(file,_=>(MatchReady.Needed,"")).Mark(Card('c')).CanStart,"A preparation that tried every part is not asked for again");
   File.WriteAllText(file,"{broken");Require(new MatchReadiness(file,_=>(MatchReady.Allowed,"")).Mark(Card('a')).Prepared is null,"A damaged list of matches is started over");
   return checks;
  }
  finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
 }
}
