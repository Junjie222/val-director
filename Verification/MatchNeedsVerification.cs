using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// What "Prepare this match" finds out about a match and this PC. Made-up agents, skins and game versions in folders of their own.
public static class MatchNeedsVerification
{
 const string Installed="++Ares-Core+release-99.01";
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  var root=Path.Combine(Path.GetTempPath(),"mvm-needs-"+Guid.NewGuid().ToString("N"));string? data=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS"),workspace=Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");
  string Put(string name,object content){var file=Path.Combine(root,name);Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,JsonSerializer.Serialize(content));return file;}
  static string Sha(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));PackLayer Layer(string file)=>new(file,Sha(file),default);
  void Guns(params object[] left)=>Put("packs/characters/generated-1/"+PreparedCharacters.Manifest,new{schema=PreparedCharacters.Schema,game_version=Installed,agents=new[]{"Alpha"},left_out=new[]{new{code="Beta",reason="too little memory"}},guns_left_out=left});
  try
  {
   Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",Path.Combine(root,"packs"));Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",Path.Combine(root,"workspace"));
   Guns();Put("packs/characters/generated-1/body/library-manifest.json",new{});var effects=Put("packs/effects/generated-1/Alpha/native-vfx.json",new{});
   Put("packs/effects/generated-1/"+EffectSets.Manifest,new{schema=EffectSets.Schema,kit=EffectSets.Kit,game_version=Installed,replay_builds=new[]{Installed},agents=new[]{"Alpha","Gamma"}.Select(code=>new{code,manifest=code+"/native-vfx.json",sha256=Sha(effects),bytes=new FileInfo(effects).Length}),left_out=new[]{new{agent="Beta",@class=(string?)null,reason="no picture"},new{agent="Gamma",@class=(string?)EffectSets.Animations,reason="too little memory"}}});Directory.CreateDirectory(Path.Combine(root,"packs/effects/generated-1/Gamma"));File.Copy(effects,Path.Combine(root,"packs/effects/generated-1/Gamma/native-vfx.json"));
   Put("packs/cosmetics/list-1.json",new{schema="mvm-cosmetics-1",game_version=Installed,kit=PreparedCosmetics.Kit,made=Array.Empty<string>(),left_out=new[]{new{part="aa1",reason="no mesh"}}});
   ReplayPacks.RediscoverInventory();
   var worn=Layer(Put("cosmetic-data.json",new{asset_tuples=new[]{new{key="aa1",skin="Gun_One_PrimaryAsset",level="L",chroma="C"},new{key="bb2",skin="Gun_Two_PrimaryAsset",level="L",chroma="C"}}}));
   PackLayer spike=Layer(Put("spike.json",new{schema=SpikeData.Schema,carried=new[]{new{player=0,start_ms=0,end_ms=1000}}})),none=Layer(Put("no-spike.json",new{schema=SpikeData.Schema}));var count=0;PackLayer? played=null,dressed=null;
   ReplayPack Match(string build,string[] lacking,PackLayer? carried,params string[] agents)=>new(){Id="synthetic",Title="synthetic",ReplaySha256=new string('c',64),ReplayBytes=1,Build=build,DurationMs=60000,MapCodename="Nowhere",MapName="Nowhere",ReplayPath="",BuiltIn=false,MatchDataSha256="",TracksSha256="",GunfireSha256="",ManifestSha256="",
    MatchDirectory=Path.GetDirectoryName(Put($"match-{++count}/match-data.json",new{players=agents.Select(a=>new{agent_codename=a})}))!,Counts=new(agents.Length,1,0,0,0,0,0,0,new Dictionary<string,int>()),StandIns=lacking.Length==0?null:new(null,lacking),Cosmetics=dressed??worn,RecordedEffects=played,Spike=carried};
   MatchFacts Needs(ReplayPack pack,string build=Installed)=>MatchNeeds.Of(pack,null,false,"",build,true);string? Why(MatchFacts facts,MapPreparationAssets part)=>facts.Obstacles.GetValueOrDefault(part.Word)?.Text;MapPreparationAssets bodies=MapPreparationAssets.Characters,abilities=MapPreparationAssets.Effects;

   var both=Match(Installed,["Beta"],null,"Alpha","Beta");var partly=Needs(both);
   Require(partly is{AgentsReady:false,EffectsReady:false}&&Why(partly,bodies)=="Without Beta. Too little memory."&&Why(partly,abilities)=="Without Beta. No picture.","A finished set that lacks an agent of this match is not ready and says why");
   Require(Needs(Match(Installed,[],null,"Alpha")) is{AgentsReady:true,EffectsReady:true,Obstacles.Count:0},"An agent of no concern to this match does not matter");
   Require(Needs(Match(Installed,[],null,"Alpha","Gamma")) is{EffectsReady:false} still&&Why(still,abilities)=="Without Gamma. Too little memory."&&still.Obstacles[abilities.Word].CanTryAgain,"An agent whose ability animations could not be made can be tried again");
   Require(Needs(both,"++Ares-Core+release-99.02") is{AgentsReady:false,EffectsReady:false,Obstacles.Count:0},"After a game update the missing agents can be made again");
   Require(Needs(Match("++Ares-Core+release-99.00",[],null,"Alpha")).EffectsReady&&Needs(Match("++Ares-Core+release-98.01",[],null,"Alpha")) is{EffectsReady:false} old&&old.Obstacles[abilities.Word] is{CanTryAgain:false,Text:"Abilities of game version 99.01 do not fit this match (98.01)."},"Abilities of the installed game count for a match of the same release line, for another one they cannot be made");
   // Abilities are made for the agents of a match. The next match asks only for those no set has, and for the shared effects only when they are missing.
   string[] Asked(MatchFacts facts){if(facts.EffectsList is not { } list)return [];using var json=JsonDocument.Parse(list);return [..json.RootElement.GetProperty("agents").EnumerateArray().Select(a=>a.GetString()!)];}
   Require(Asked(partly).SequenceEqual(["Beta",EffectSets.Common])&&partly.EffectsCount==2&&Asked(Needs(Match(Installed,[],null,"Alpha"))).Length==0,"A match asks for the abilities of its own agents that are missing");
   var small=Path.Combine(root,"packs/effects/generated-1",EffectSets.Manifest);var whole=File.ReadAllText(small);
   void Set(Action<System.Text.Json.Nodes.JsonObject> change){var set=System.Text.Json.Nodes.JsonNode.Parse(whole)!.AsObject();change(set);File.WriteAllText(small,set.ToJsonString());ReplayPacks.RediscoverInventory();}
   Set(set=>{set["asked"]=JsonSerializer.SerializeToNode(new[]{"Alpha",EffectSets.Common});set["left_out"]=new System.Text.Json.Nodes.JsonArray();set["agents"]!.AsArray().Add(JsonSerializer.SerializeToNode(new{code=EffectSets.Common,manifest="Alpha/native-vfx.json",sha256=Sha(effects),bytes=new FileInfo(effects).Length}));});
   var other=Needs(Match(Installed,[],null,"Alpha","Delta"));Require(other is{EffectsReady:false}&&Why(other,abilities) is null&&Asked(other).SequenceEqual(["Delta"])&&MapPreparationMatch.Steps(other with{Tools=new HashSet<string>{abilities.Role}})[3] is{State:MatchStepState.Needed,Text:"About 45 MB",Selection.List:{ }},"A set made for another match says nothing about its other agents");
   Set(set=>{});Require(Why(Needs(Match(Installed,[],null,"Alpha","Delta")),abilities)=="Without Delta. Not found in the installed game.","A set of every agent does");
   Require(partly.Skins is[{Key:"bb2"}]&&partly.Unmade is[{Skin.Key:"aa1",Reason:"no mesh"}],"Skins still to make are apart from those the game could not give");
   var unread=Match(Installed,[],null,"Alpha");File.WriteAllText(Path.Combine(unread.MatchDirectory,"match-data.json"),"{");Require(Needs(unread).Obstacles.Count==0,"A list of players that cannot be read stops nothing");

   // While the app checks its prepared replays again a match cannot be looked up; nothing it lacks may be forgotten meanwhile.
   ReplayPack? found=both;var reading=new MatchReading(()=>found);MatchFacts before=reading.Facts("",Installed,true);found=null;var meanwhile=reading.Facts("",Installed,true);
   Require(!meanwhile.Unread&&meanwhile.Skins is[{Key:"bb2"}]&&meanwhile is{MapReady:false,AgentsReady:false,EffectsReady:false}&&before.Skins!.Count==1,"What a match lacks stays known while its replay is checked again");
   found=Match(Installed,[],null,"Alpha");Require(reading.Facts("",Installed,true).EffectsReady&&new MatchReading(()=>null,known:both).Facts("",Installed,true).Skins is[{Key:"bb2"}],"A newer answer takes its place, and an open match needs none");
   MatchFacts Refused(string why)=>new MatchReading(()=>null,new DemoInfo("a.vrf","a","",[],false,why){PreparationState=ReplayPreparationState.NeedsAgentAssets}).Facts("",Installed,true);
   var steps=MapPreparationMatch.Steps(Refused("No agents and guns are prepared."));Require(steps[0] is{State:MatchStepState.Unavailable,Text:"The map is known once the match is read."}&&steps[2].Text=="The skins are known once the match is read.","A match nobody read says that its map is not known, not that it is ready");
   Require(MapPreparationMatch.Steps(Refused("Real agent assets are required: Beta"))[0].State==MatchStepState.Ready,"A match that was read and lacks agents only has its map");

   ReplayPack planted=Match(Installed,[],spike,"Alpha"),quiet=Match(Installed,[],none,"Alpha");
   Require(Needs(planted) is{AgentsReady:false,Obstacles.Count:0}&&Needs(quiet).AgentsReady,"A set from before the spike is made again for a match with a spike, not for one without");
   Guns(new{part="spike",reason="no mesh"});Require(Needs(planted) is{AgentsReady:false} spent&&Why(spent,bodies)=="Without the spike. No mesh."&&Needs(quiet) is{AgentsReady:true,Obstacles.Count:0},"A spike the game could not give is said with its reason");

   // Sounds: a set that was never asked for what this match recorded is made again, for that and for everything it already holds.
   const string cast="/Game/Characters/Alpha/S0/FXC_Cast",old_="/Game/Characters/Beta/FXC_Old",fire="/Game/Equippables/Guns/Made/Gun/Shiny/FXC_Fire",skin="/Game/Equippables/Guns/Made/Gun/Shiny/Shiny_PrimaryAsset",level="/Game/Equippables/Guns/Made/Gun/Shiny/Levels/ShinyLv2_PrimaryAsset";
   void Sounds(object? list){Put("packs/audio/generated-1/clips.json",new{});Put("packs/audio/generated-1/catalog.json",new{schema=GunSoundBank.Schema,weapons=new{Gun=new{first=new[]{"clips.json"}}}});Put("packs/audio/generated-1/sounds-manifest.json",new{schema="mvm-sounds-1",game_version=Installed,wanted=list});}
   played=Layer(Put("effects.json",new{effects=new[]{new{path=cast},new{path=cast},new{path="C:/not a game path"}}}));dressed=Layer(Put("worn.json",new{asset_tuples=new[]{new{key="aa1",skin,level,chroma="C"},new{key="cc3",skin="/Game/Equippables/Guns/Made/Gun/Gun_Standard_PrimaryAsset",level="/Game/L",chroma="C"},new{key="dd4",skin="/Game/Equippables/Melee/Knife/Knife_PrimaryAsset",level="/Game/L",chroma="C"}}}));
   var loud=Match(Installed,[],null,"Alpha");played=dressed=null;
   Put(Path.GetRelativePath(root,Path.Combine(loud.MatchDirectory,"gunfire.json")),new{events=new object[]{new{effect_class=fire+".FXC_Fire_C"},new{effect_class=""},new{t_ms=1}}});
   var wishes=SoundWishes.Of(loud);Require(wishes.Effects.SetEquals([cast,fire])&&wishes.Skins.SetEquals([(skin,level)]),"A match asks for the sounds of its effects, its shots and the skins of its guns");
   var first=Needs(loud);Require(first is{SoundsReady:false,SoundsList:{ } asked}&&asked==wishes.Json(),"Without any sounds the list of the match is asked for");
   Sounds(null);Require(Needs(loud) is{SoundsReady:false}&&Needs(Match(Installed,[],null,"Alpha")) is{SoundsReady:true,SoundsList:null},"Sounds from before there were lists are made again for a match with effects, not for one without");
   Sounds(new{schema=SoundWishes.Schema,effects=new[]{old_,cast},skins=Array.Empty<object>()});var more=Needs(loud);
   Require(more is{SoundsReady:false}&&more.SoundsList!.Contains(old_,StringComparison.Ordinal)&&more.SoundsList.Contains(level,StringComparison.Ordinal),"The next set keeps what the last one was asked for");
   Sounds(JsonSerializer.Deserialize<JsonElement>(more.SoundsList!));Require(Needs(loud) is{SoundsReady:true,SoundsList:null},"A set that was asked for everything is ready, whatever the game could give");
   // A set has a largest size: what the open match uses goes first, and what had no room is asked for again by the match that needs it.
   using(var ordered=JsonDocument.Parse(more.SoundsList!)){var ahead=ordered.RootElement.GetProperty("first").EnumerateArray().Select(p=>p.GetString()).ToArray();Require(ahead.Order(StringComparer.Ordinal).SequenceEqual(new[]{cast,fire,level}.Order(StringComparer.Ordinal))&&!first.SoundsList!.Contains("first",StringComparison.Ordinal),"A longer list says what the open match uses");}
   void Full(string[] first,params string[] gone){Sounds(new{schema=SoundWishes.Schema,effects=new[]{old_,cast,fire},skins=new[]{new{skin,level}},first});var file=Path.Combine(root,"packs/audio/generated-1/sounds-manifest.json");var set=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;set["full"]=JsonSerializer.SerializeToNode(gone);File.WriteAllText(file,set.ToJsonString());}
   Full([old_],cast);Require(Needs(loud) is{SoundsReady:false,SoundsList:{ } again}&&again.Contains(cast,StringComparison.Ordinal),"What had no room in the set of another match is asked for again");
   Full([old_],level);Require(Needs(loud) is{SoundsReady:false},"So is a skin");
   Full([cast,fire,level],cast,old_);Require(Needs(loud) is{SoundsReady:true},"What had no room in a set made for this match is not asked for again and again");
   // Voice lines by the name of their event, and the sounds no list names: a set from before them is made again.
   dressed=null;var talk=Match(Installed,[],null,"Alpha");Put(Path.GetRelativePath(root,Path.Combine(talk.MatchDirectory,"match-data.json")),new{players=new[]{new{agent_codename="Alpha"}},kills=new[]{new{time_ms=1}}});
   var asks=SoundWishes.Of(talk);Require(asks is{Scene:true,Lines.Count:0}&&!wishes.Scene&&!wishes.Covers(asks)&&!SoundWishes.OfSet(Path.Combine(root,"packs/audio/generated-1")).Covers(asks),"A match with kills asks for the sounds of kills and the spike");
   SoundWishes Said(params string[] names)=>new(new HashSet<string>(),new HashSet<(string Skin,string Level)>()){Lines=names.ToHashSet(),Scene=true};
   var both2=Said("Play_VO_B").With(Said("Play_VO_A"));Require(both2.Lines.SetEquals(["Play_VO_A","Play_VO_B"])&&both2.Covers(asks)&&!Said("Play_VO_B").Covers(both2)&&both2.Json(Said("Play_VO_B")).Contains("\"lines\":[\"Play_VO_A\",\"Play_VO_B\"],\"scene\":true,\"first\":[\"Play_VO_B\"]",StringComparison.Ordinal),"The voice lines of every match are kept, those of the open one first");
   Sounds(JsonSerializer.Deserialize<JsonElement>(both2.Json()));Require(SoundWishes.OfSet(Path.Combine(root,"packs/audio/generated-1")) is{Scene:true} kept&&kept.Lines.SetEquals(both2.Lines),"A finished set says which voice lines it was asked for");
   var many=new SoundWishes(Enumerable.Range(0,SoundWishes.MaxEffects).Select(i=>"/Game/A"+i).ToHashSet(),new HashSet<(string Skin,string Level)>());Require(ReferenceEquals(wishes.With(many),wishes)&&many.Covers(many),"A list never grows beyond what a set may hold");
  }
  finally{Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",data);Environment.SetEnvironmentVariable("MVM_WORKSPACE_ROOT",workspace);ReplayPacks.RediscoverInventory();if(Directory.Exists(root))Directory.Delete(root,true);}
  return lines;
 }
}
