using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-player-visibility-toggle <new.json>: CPU only. The hidden-players model, its project persistence (absent = everyone visible,
// older files unchanged), the frame rule (a POV frame keeps its own player), the filtered gunfire, owner attribution of ability actors
// and native effects, dropped-weapon owners, and the player strip's context menu and dimming.
static class PlayerToggleVerification
{
 public static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Output must be new.");
  var passed=new List<string>();var stats=new Dictionary<string,object>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Check failed: "+name);passed.Add(name);}
  bool Throws(Action a){try{a();return false;}catch(InvalidDataException){return true;}}
  // model
  Check(PlayerVisibility.Hide(null,3) is [3]&&PlayerVisibility.Hide([1,5],3) is [1,3,5]&&PlayerVisibility.Hide([3],3) is [3],"Hide adds one player, sorted, once");
  Check(PlayerVisibility.Show([1,3],3) is [1]&&PlayerVisibility.Show([3],3) is null&&PlayerVisibility.Show(null,3) is null,"Show removes one player; nobody hidden is null");
  Check(PlayerVisibility.ShowOnly(2,5) is [0,1,3,4]&&PlayerVisibility.ShowOnly(0,1) is null,"Show only hides every other player");
  Check(PlayerVisibility.Apply([0,1],PlayerVisibility.Command.ShowAll,0,10) is null&&PlayerVisibility.Apply(null,PlayerVisibility.Command.Hide,4,10) is [4]&&PlayerVisibility.Apply([0,1,2],PlayerVisibility.Command.Show,1,10) is [0,2],"menu commands map to the model");
  Check(PlayerVisibility.Normalize([5,2,5])is [2,5]&&PlayerVisibility.Normalize([]) is null&&PlayerVisibility.Same(null,[])&&!PlayerVisibility.Same([1],[2]),"normalize and compare");
  Check(Throws(()=>PlayerVisibility.Validate([]))&&Throws(()=>PlayerVisibility.Validate([4,1]))&&Throws(()=>PlayerVisibility.Validate([1,1]))&&Throws(()=>PlayerVisibility.Validate([64]))&&Throws(()=>PlayerVisibility.Validate([-1])),"invalid hidden lists are refused");
  PlayerVisibility.Validate(null);PlayerVisibility.Validate([0,9,63]);
  // persistence
  var project=CineProject.CreateNew("Visibility",new string('a',64),"C:\\demo.vrf",new DateTimeOffset(2026,11,6,0,0,0,TimeSpan.Zero));var plain=CineProjectStore.Serialize(project);
  Check(!Encoding.UTF8.GetString(plain).Contains("HiddenPlayers"),"a project with everyone visible writes no HiddenPlayers field");
  Check(CineProjectStore.Parse(plain).HiddenPlayers is null&&CineProjectStore.Serialize(CineProjectStore.Parse(plain)).SequenceEqual(plain),"an older project opens with everyone visible and round-trips byte-identical");
  project.HiddenPlayers=[1,4,7];var saved=CineProjectStore.Serialize(project);var reopened=CineProjectStore.Parse(saved);
  Check(reopened.HiddenPlayers is [1,4,7]&&CineProjectStore.Serialize(reopened).SequenceEqual(saved),"hidden players save and reopen exactly");
  string With(string list)=>Encoding.UTF8.GetString(plain).Replace("\"Notes\"","\"HiddenPlayers\": "+list+",\n  \"Notes\"");
  Check(Throws(()=>CineProjectStore.Parse(Encoding.UTF8.GetBytes(With("[4,1]"))))&&Throws(()=>CineProjectStore.Parse(Encoding.UTF8.GetBytes(With("[]"))))&&Throws(()=>CineProjectStore.Parse(Encoding.UTF8.GetBytes(With("[99]")))),"a project with an invalid hidden list is refused on open");
  Check(CineProjectStore.Parse(Encoding.UTF8.GetBytes(With("[2]"))).HiddenPlayers is [2],"a hand-written valid list opens");
  // frames
  var match=MatchData.LoadBundled();Check(match.Players.Count>=4,"bundled match has players");var a=match.Players[0];var b=match.Players[1];
  var hidden=PlayerVisibility.For([a.Index,b.Index],match)!;var pose=new CameraPose(0,0,0,0,0,0,90);
  var world=new ReplayFrame(match.DurationMs/2,pose,-1,-1,false,false,"check",Pov:PovKind.None){Hidden=hidden};var povA=new ReplayFrame(world.TimeMs,pose,-1,-1,false,false,"check",Pov:PovKind.CameraAndWeapon,Player:a.Index,PovCharacterGuid:a.CharacterGuid){Hidden=hidden};
  Check(world.HidesPlayer(a.Index)&&world.HidesPlayer(b.Index)&&!world.HidesPlayer(2)&&world.HidesGuid(a.CharacterGuid)&&!world.HidesGuid(match.Players[2].CharacterGuid),"a shot-camera frame hides exactly the hidden players");
  Check(!povA.HidesPlayer(a.Index)&&!povA.HidesGuid(a.CharacterGuid)&&povA.HidesPlayer(b.Index),"a POV frame keeps the player it looks through and hides the others");
  Check(!(world with{Hidden=null}).HidesPlayer(a.Index)&&!world.HidesPlayer(-1),"no hidden set hides nobody; unattributed (-1) is never hidden");
  Check(world!=(world with{Hidden=PlayerVisibility.For([a.Index,b.Index],match)})&&world==(world with{}),"a changed visibility object is a different frame");
  // gunfire
  var shots=ShotEvents.LoadBundled();var fromA=shots.ForPlayer(a.Index).Count;var fromB=shots.ForPlayer(b.Index).Count;var worldShots=world.Shots(shots);var povShots=povA.Shots(shots);
  Check(ReferenceEquals((world with{Hidden=null}).Shots(shots),shots),"no hidden players keeps the recorded gunfire object");
  Check(worldShots.All.Count==shots.All.Count-fromA-fromB&&worldShots.All.All(s=>s.Shooter!=a.Index&&s.Shooter!=b.Index),"hidden shooters' shots are removed");
  Check(povShots.All.Count==shots.All.Count-fromB&&povShots.ForPlayer(a.Index).Count==fromA,"the POV player's own shots stay in their view");
  Check(ReferenceEquals(world.Shots(shots),worldShots),"filtered gunfire is cached per visibility state");
  var victimShots=shots.All.Where(s=>s.Impacts.Any(i=>i.VictimPlayer==a.Index)&&s.Shooter!=a.Index&&s.Shooter!=b.Index).ToArray();
  Check(victimShots.Length==0||victimShots.All(s=>worldShots.All.Contains(s)),"a visible shooter's shot at a hidden player keeps its recorded tracer endpoint");
  stats["ShotsTotal"]=shots.All.Count;stats["ShotsHiddenA"]=fromA;stats["ShotsHiddenB"]=fromB;
  // ability actors and their native effects
  if(AbilityData.Available)
  {
   var data=AbilityData.LoadBundled();var attributed=0;var unattributed=0;
   foreach(var o in data.WorldObjects.Concat(data.PresentationWorldObjects).DistinctBy(o=>o.ActorGuid))if(PlayerVisibility.OwnerOf(o)>=0)attributed++;else unattributed++;
   stats["AbilityActorsAttributed"]=attributed;stats["AbilityActorsUnattributed"]=unattributed;
   // world actors (not held equipment) that no player owns would stay visible whatever is hidden
   stats["UnattributedWorldActorClasses"]=data.WorldObjects.Concat(data.PresentationWorldObjects).DistinctBy(o=>o.ActorGuid).Where(o=>o.Kind!="equipment"&&PlayerVisibility.OwnerOf(o)<0).GroupBy(o=>o.Kind+" "+o.ClassPath.Split('/')[^1]).ToDictionary(g=>g.Key,g=>g.Count());
   Check(((Dictionary<string,int>)stats["UnattributedWorldActorClasses"]).Count==0,"every recorded world ability actor has an owning player");
   var orbs=data.PresentationWorldObjects.Where(AgentKitStates.IsSoulOrb).ToArray();stats["SoulOrbs"]=orbs.Length;stats["SoulOrbOwners"]=orbs.Select(PlayerVisibility.OwnerOf).Distinct().Select(i=>i>=0?match.Players[i].Label:"none").ToArray();
   Check(orbs.All(o=>PlayerVisibility.OwnerOf(o) is var p&&p>=0&&match.Players[p].AgentCodename==AgentKitStates.Reyna&&match.Kills.Any(k=>k.Killer==p&&Math.Abs(k.TimeMs-o.StartMs)<=1500)),"each Reyna soul orb belongs to the Reyna whose kill dropped it (inferred)");Check(attributed>0,"recorded ability actors resolve to owning players");
   if(NativeVfxScene.Enabled)
   {
    var probes=0;
    foreach(var o in data.PresentationWorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!o.PresentationAnchorOnly&&PlayerVisibility.OwnerOf(o)>=0).DistinctBy(o=>o.ClassPath))
    {
     var t=o.StartMs+Math.Min(400,(o.EndMsExclusive-o.StartMs)/2);var owner=PlayerVisibility.OwnerOf(o);
     var same=data.PresentationWorldObjects.Where(x=>x.ClassPath==o.ClassPath&&t>=x.StartMs&&t<x.EndMsExclusive+2000).Select(PlayerVisibility.OwnerOf).Distinct().ToArray();if(same.Length!=1)continue;
     var watcher=match.Players.First(p=>p.Index!=owner).Index;var cam=new CameraPose(o.LocationCm.X-600,o.LocationCm.Y,o.LocationCm.Z+150,0,-10,0,90);
     var visible=new ReplayFrame(t,cam,-1,-1,false,false,"check",Pov:PovKind.None);var before=NativeVfxScene.World(visible).Count(p=>p.Source.Contains(o.ClassPath,StringComparison.Ordinal));if(before==0)continue;
     var gone=visible with{Hidden=PlayerVisibility.For([owner],match)};var after=NativeVfxScene.World(gone).Count(p=>p.Source.Contains(o.ClassPath,StringComparison.Ordinal));
     var other=visible with{Hidden=PlayerVisibility.For([watcher],match)};var kept=NativeVfxScene.World(other).Count(p=>p.Source.Contains(o.ClassPath,StringComparison.Ordinal));
     Check(after==0&&kept==before,$"{o.ClassPath.Split('/')[^1]} effects leave with their hidden owner and stay for another hidden player");
     if(++probes>=6)break;
    }
    stats["NativeVfxClassesProbed"]=probes;Check(probes>0,"at least one ability class with native effects was probed");
   }
   if(AbilityPresentation.Available)
   {
    var presentation=AbilityPresentation.LoadBundled();var instanceProbes=0;
    foreach(var o in data.WorldObjects.Where(o=>PlayerVisibility.OwnerOf(o)>=0).DistinctBy(o=>o.Kind).Take(8))
    {
     var t=o.StartMs+Math.Max(1,(o.EndMsExclusive-o.StartMs)/2);var cam=new CameraPose(o.LocationCm.X,o.LocationCm.Y,o.LocationCm.Z+100,0,0,0,90);var frame=new ReplayFrame(t,cam,-1,-1,false,false,"check",Pov:PovKind.None);
     var all=presentation.Sample(frame);var mine=all.Where(x=>presentation.OwnerOf(x)==PlayerVisibility.OwnerOf(o)).ToArray();if(mine.Length==0)continue;
     var filtered=presentation.Sample(frame with{Hidden=PlayerVisibility.For([PlayerVisibility.OwnerOf(o)],match)});
     Check(filtered.Count==all.Count-mine.Length&&filtered.All(x=>presentation.OwnerOf(x)!=PlayerVisibility.OwnerOf(o)),$"{o.Kind} ability objects leave with their hidden owner");instanceProbes++;
    }
    var cover=data.WorldObjects.FirstOrDefault(o=>o.Kind=="iso_cover");
    if(cover is not null)
    {
     var coverInstance=new RecordedPlayers.Instance(cover.ActorGuid,-1,cover.LocationCm,0,[],0,0,cover.ClassPath,"iso_cover_check");var arenaOwner=presentation.OwnerOf(coverInstance);stats["IsoCoverOwner"]=arenaOwner>=0?match.Players[arenaOwner].Label:"none";
     Check(arenaOwner>=0&&match.Players[arenaOwner].AgentCodename=="Sequoia","Iso's arena covers belong to the Iso who cast the arena");
    }
    stats["AbilityObjectKindsProbed"]=instanceProbes;
   }
  }
  // dropped weapons
  if(DroppedWeaponData.Available)
  {
   var drops=DroppedWeaponData.LoadBundled();var guids=match.Players.Select(p=>p.CharacterGuid).ToHashSet();var owned=0;var known=0;
   foreach(var actor in drops.All){if(actor.Spawn is null)continue;var t=Math.Min(actor.CoverageEndMs,actor.SpawnMs+500);if(!actor.AliveAt(t))continue;known++;if(drops.DroppedByAt(actor,t) is int g&&guids.Contains(g))owned++;}
   stats["DroppedActorsSampled"]=known;stats["DroppedActorsWithRecordedOwner"]=owned;Check(owned>0,"dropped weapons resolve to the player who dropped them");
  }
  // players list: menu and dimming
  var players=TimelineFeed.Players(match);var strip=new PlayersList();strip.SetPlayers(players,0);const int width=228;strip.Measure(new Size(width,2000));var tall=(int)Math.Ceiling(strip.DesiredSize.Height);strip.Arrange(new Rect(0,0,width,tall));strip.UpdateLayout();
  var requests=new List<(int,PlayerVisibility.Command)>();strip.VisibilityRequested+=(i,c)=>requests.Add((i,c));
  string[] Headers(ContextMenu m)=>[..m.Items.OfType<MenuItem>().Select(i=>(string)i.Header)];
  var menu=strip.OpenMenuForChecks(2)!;var items=menu.Items.OfType<MenuItem>().ToArray();
  Check(Headers(menu) is ["Show only this player","Hide this player","Show all players"]&&menu.Items.OfType<Separator>().Count()==1,"right-click menu offers Show only / Hide / Show all");
  Check(items[0].IsEnabled&&items[1].IsEnabled&&!items[2].IsEnabled,"Show all players is disabled while everyone is visible");
  items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Check(requests.SequenceEqual([(2,PlayerVisibility.Command.Hide),(2,PlayerVisibility.Command.ShowOnly)]),"menu items raise the chosen command for that card");
  byte[] Pixels(){strip.InvalidateVisual();strip.UpdateLayout();var bmp=new RenderTargetBitmap(width,tall,96,96,PixelFormats.Pbgra32);bmp.Render(strip);var px=new byte[width*tall*4];bmp.CopyPixels(px,width*4,0);return px;}
  double Mean(byte[] px,Rect r){double sum=0;var n=0;for(var y=(int)r.Top+2;y<(int)r.Bottom-2;y++)for(var x=(int)r.Left+6;x<(int)r.Right-PlayersList.EyeWidth;x++){var i=(y*width+x)*4;sum+=px[i]+px[i+1]+px[i+2];n++;}return sum/Math.Max(1,n);}
  var shown=Pixels();strip.SetHidden([2]);var dimmed=Pixels();var chip2=strip.RowRectForChecks(2)!.Value;var chip3=strip.RowRectForChecks(3)!.Value;
  stats["ChipBrightnessVisible"]=Mean(shown,chip2);stats["ChipBrightnessHidden"]=Mean(dimmed,chip2);
  Check(Mean(dimmed,chip2)<Mean(shown,chip2)*.85&&Math.Abs(Mean(dimmed,chip3)-Mean(shown,chip3))<.01,"a hidden player's card is dimmed and the others are unchanged");
  menu=strip.OpenMenuForChecks(2)!;Check(Headers(menu) is ["Show only this player","Show this player","Show all players"]&&menu.Items.OfType<MenuItem>().Last().IsEnabled,"a hidden card offers Show this player and Show all players");
  strip.SetHidden(null);Check(Pixels().SequenceEqual(shown),"showing everyone restores the list pixels");
  File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=passed,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
 }
}
