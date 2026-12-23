using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What players hold and send out, and what "What this match shows" says about it: hands around a thing that is not there, creatures
// without movements, guns newer than the app, falls, aiming and effect times. Made-up agents, guns and files.
public static class HeldThingsVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  var folder=Path.Combine(Path.GetTempPath(),"mvm-held-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try{Hands(folder,Require);}
  finally{Directory.Delete(folder,true);}
  Falls(Require);NewGuns(Require);Creatures(Require);EffectTimes(Require);Aiming(Require);
  return lines;
 }
 // A match with kills but no recorded fall is not a match without deaths.
 static void Falls(Action<bool,string> require)
 {
  MatchGap Row((int,int)[] kills,int alone=-1)
  {
   using var sample=new ReplayRosterVerification.Sample("AAB",kills);if(alone>=0)sample.Fall(alone,8000);var pack=sample.Read(m=>m["absent_layers"]=new JsonObject{["deaths"]="No kill with a recorded death animation was found in this replay."});
   return MatchGaps.For(pack,null,sample.Load(),0,0,false,PlayerBlinds.LoadFor(pack),MatchMapObjects.LoadFor(pack,[]),MapObjectAssets.None).Single(r=>r.Kind==MatchGaps.Deaths);
  }
  require(Row([(0,2)])is{Mark:GapMark.BestGuess,Text:"death animations"}&&Row([],1)is{Mark:GapMark.BestGuess,Text:"death animations"}&&Row([])is{Mark:GapMark.Exact,Text:"none in this match"},"Falls that were not recorded are a best guess, not a match without deaths");
 }
 // Every player of the made-up match holds a rifle the app does not know; another match had a new pistol.
 static void NewGuns(Action<bool,string> require)
 {
  using var sample=new ReplayRosterVerification.Sample("AAB",[]);var match=sample.Load();GeneralPovWeapon.RegisterGun("OtherMatchPistol","/Game/Equippables/Guns/Sidearms/OtherMatchPistol/OtherMatchPistol");
  require(match.EquipmentNames.SetEquals(["NewRifle"])&&MatchGaps.ForNewGuns(match.EquipmentNames,GeneralPovWeapon.StandInGuns).ToArray()is[{Kind:MatchGaps.Skins,Mark:GapMark.Missing,Text:"1 new gun",Note:"NewRifle: shown as the Vandal."}],"A gun this app does not know is named with the gun shown for it, only in its own match");
  require(!MatchGaps.ForNewGuns(["Vandal","Knife"],GeneralPovWeapon.StandInGuns).Any(),"Known guns need no row");
 }
 // A made-up creature with a body, a second body that has its movements and a light on the first one.
 static void Creatures(Action<bool,string> require)
 {
  const string at="/Game/Characters/Hunter/S0/Ability_Q/",body="AB_Hunter_Q_Pet_Skelmesh",other="AB_Hunter_Q_Rider_Skelmesh";
  static NativeVfx.Component Part(string name,string type,string? mesh,string? parent=null)=>new(name,type,parent,null,default,default,new(1,1,1),true,mesh is null?at+"PS_Light":null,mesh is null?null:at+mesh,[]);
  var actor=new NativeVfx.Actor(at+"Pawn_Hunter_Q_Pet",[Part("Body","SkeletalMeshComponent",body),Part("Rider","SkeletalMeshComponent",other),Part("Light","ParticleSystemComponent",null,"Body"),Part("Box","StaticMeshComponent",body)],new Dictionary<string,double>(),default,[],new Dictionary<string,string>());
  AbilityData.Object Recorded(string kind="ability_pawn")=>new(1,actor.Path,"Default__X",kind,1000,11000,true,default,0,0);EffectSets.LeftOut[] left=[new("Hunter",body,"no clip"),new("Hunter",other,"attack: no clip")];
  string[] Stiff(Func<double,Matrix3D>? path,AbilityData.Object? o=null,IReadOnlyList<EffectSets.LeftOut>? listed=null)=>NativeVfxScene.StiffBodies(o??Recorded(),actor,path,mesh=>mesh==at+other,listed??left);
  static Matrix3D Place(double x,double z=0)=>new(1,0,0,0,0,1,0,0,0,0,1,0,x,0,z,1);
  Matrix3D Walks(double s)=>Place(200*s);
  require(Stiff(Walks)is["Body"]&&Stiff(Walks,listed:[new("Hunter","AB_Other_Skelmesh","no clip")]).Length==0,"Only the body without movements that the set names is left out of a creature that travels");
  require(Stiff(_=>Place(500)).Length==0&&Stiff(s=>Place(Math.Min(s,1)*800,-Math.Min(s,1)*300)).Length==0&&Stiff(s=>Place(0,-100*s)).Length==0&&Stiff(null).Length==0&&Stiff(Walks,Recorded("world_object")).Length==0,"A trap, a turret that was thrown and lies still, and a thing without a recorded way stay as they are");
  var drawn=NativeVfxScene.Hide(actor,["Body"]);require(drawn.Components.Select(c=>c.Visible).SequenceEqual([false,true,true,true])&&actor.Components[0].Visible&&drawn.Components[2].Parent=="Body","Its effects keep their place");
  require(MatchGaps.ForCreatures([actor.Path,actor.Path])is var rows&&rows.ToArray()is[{Mark:GapMark.Missing,Text:"1 creature",Note:"Sova (Pet): not shown, because the movements could not be prepared."}]&&!MatchGaps.ForCreatures([]).Any(),"The match names the creature it does not show");
 }
 static void EffectTimes(Action<bool,string> require)
 {
  static MatchGap[] Rows(string counts){using var d=JsonDocument.Parse(counts);return[..MatchGaps.ForEffectTimes(new("world-effects.json","",d.RootElement.Clone()))];}
  require(Rows("""{"one_shots":0,"continuous":2,"projectile_stops":0}""")is[{Kind:MatchGaps.Abilities,Mark:GapMark.BestGuess,Text:"effect times"}]&&Rows("""{"one_shots":0,"continuous":0,"projectile_stops":0}""").Length==0&&!MatchGaps.ForEffectTimes(null).Any(),"Recorded effect times that are not used yet are told, an empty list is not");
 }
 // A replay prepared without the recorded lens: the usual zoom of a gun, and the guns nobody knows it for.
 static void Aiming(Action<bool,string> require)
 {
  const string usual="Aiming zooms in by each gun's usual zoom: this replay was prepared without the recorded one.";static RecordedAim.Lens[] None(string code)=>[];
  require(RecordedAim.Note(["AK","AK"],None)==usual&&RecordedAim.Note(["LMG","Luger","Luger"],None)==usual+" The Ghost does not zoom, because its zoom is not known."&&RecordedAim.Note(["Revolver","Luger"],None)==usual+" The Ghost and Sheriff do not zoom, because their zoom is not known.","A gun whose zoom is not known is named beside the usual zoom");
  require(RecordedAim.Note(["Luger"],_=>[new(90,60)])==usual,"A gun with its own zoom steps zooms");
  MatchGap sights=new(MatchGaps.Sights,"reloads and zoom",GapMark.Exact);require(MatchGaps.WithAim([sights,new(MatchGaps.Teams,"teams",GapMark.Exact)],"made up").ToArray()is[{Mark:GapMark.BestGuess,Text:"reloads and zoom"} zoom,{Mark:GapMark.Exact}]&&zoom.Note.StartsWith("made up ",StringComparison.Ordinal),"Zoom without the recorded lens is a best guess");
  require(MatchGaps.WithAim([sights],null).ToArray()is[{Mark:GapMark.Exact,Text:"reloads and zoom"},{Mark:GapMark.BestGuess,Text:"sights and scopes"}]&&!MatchGaps.WithAim([sights with{Mark=GapMark.Missing}],null).Skip(1).Any(),"With the recorded lens the look of sights and scopes stays a best guess");
  require(MatchGaps.WithAim([sights],null).Last().Note.Contains("plain dark ring",StringComparison.Ordinal)&&MatchGaps.WithAim([sights],null,true).Last()is{Mark:GapMark.BestGuess} own&&own.Note.Contains("own scope picture",StringComparison.Ordinal),"The note says whether a scope shows the game's own picture");
  MatchGap[] Chamber(params string[] shown)=>[..MatchGaps.ForChamber([HavenChamber.TourDeForce,HavenChamber.Headhunter,HavenChamber.Headhunter],shown.Contains)];
  require(Chamber()is[{Mark:GapMark.Missing,Text:"Chamber's Headhunter and Tour de Force"}]&&Chamber(HavenChamber.Headhunter)is[{Text:"Chamber's Tour de Force"}]&&Chamber(HavenChamber.Headhunter,HavenChamber.TourDeForce).Length==0,"Chamber's own guns are named where they are not prepared");
 }
 // Four abilities: a thing that could not be made, a thing with its model, a thing whose files cannot be read, and a cast with bare hands.
 static void Hands(string folder,Action<bool,string> require)
 {
  var at=Path.Combine(folder,"ability-pov");Directory.CreateDirectory(at);var clips=new byte[16+80];"MVMPOV01"u8.CopyTo(clips);File.WriteAllBytes(Path.Combine(at,"ability-pov.bin"),clips);
  object Ability(string name,string? rig,bool lost=false)=>lost?new{equipment_class=name,agent="Testagent",library=name,slots=new{arms_reference="pose"},montages=Array.Empty<object>(),rig,mesh_missing=true}:new{equipment_class=name,agent="Testagent",library=name,slots=new{arms_reference="pose"},montages=Array.Empty<object>(),rig};
  var list=JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-ability-pov-2",animation_binary=new{file="ability-pov.bin",sha256=Convert.ToHexStringLower(SHA256.HashData(clips))},abilities=new[]{Ability("Lost",null,true),Ability("Whole","Whole"),Ability("Broken","Broken"),Ability("Bare",null)},
   clips=new[]{new{name="pose",target="arms",weapon="Lost",byte_offset=16,frames=2,bones=new[]{"Root"}}},rigs=new[]{"Whole","Broken"}.Select(code=>new{code,attachments=Array.Empty<object>()}).ToArray(),recorded_effects=Array.Empty<object>()});
  File.WriteAllBytes(Path.Combine(at,"ability-pov.json"),list);File.WriteAllText(Path.Combine(folder,"manifest.json"),JsonSerializer.Serialize(new{files=new[]{("ability-pov.json",list),("ability-pov.bin",clips)}.Select(f=>new{file="ability-pov/"+f.Item1,sha256=Convert.ToHexStringLower(SHA256.HashData(f.Item2))})}));
  var library=new PovLibrary(new HashSet<string>(["Testagent"],StringComparer.OrdinalIgnoreCase));library.Add(folder);var data=AbilityViewmodels.Read(library);using var document=data.Document;
  require(data.Abilities["Lost"].ThingMissing&&!data.Abilities["Whole"].ThingMissing&&!data.Abilities["Bare"].ThingMissing,"An ability whose thing could not be made is read as that");
  require(AbilityViewmodels.Itemless(data.Abilities.Values,code=>code=="Whole",["Broken","Spike"]).SetEquals(["Lost","Broken","Spike"]),"Hands around a thing that is not there are not shown; bare hands of a cast stay");
  // What the panel says: Hunter holds one that is drawn and one that is not, Wushu the same missing one and a class without hands in the game.
  (string,string)[] held=[("Hunter","Whole"),("Hunter","Lost"),("Hunter","Lost"),("Wushu","Lost"),("Wushu","NoHandsInTheGame")];bool? Shown(string name)=>name switch{"Whole"=>true,"Lost" or "Broken"=>false,_=>null};
  MatchGap[] Rows((string,string)[] all,string? problem=null)=>[..MatchGaps.ForHands(all,Shown,problem)];
  require(Rows(held)is[{Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"hands of 1 ability",Note:"Jett, Sova: not shown in first person while the ability is held."}]&&Rows([..held,("Hunter","Broken")])[1].Text=="hands of 2 abilities","Abilities without their hands are counted once and their agents named");
  require(Rows([("Wushu","NoHandsInTheGame")]).Length==0&&Rows([],"made up")is[{Mark:GapMark.Missing,Note:"Their files cannot be read. made up"}],"A class without hands in the game is not missing, a file that cannot be read is told");
  // Hunter's animations failed in one set and Wushu's too, but another set has Wushu's.
  EffectSets.LeftOut[] left=[new("Hunter","animations","made up"),new("Hunter","Lost","made up"),new("Wushu","animations","made up"),new("Thorne","PS_Dust","made up")];var still=MatchGaps.WithoutMovements(["Hunter","Hunter","Wushu","Thorne"],left,["Wushu"]);
  require(still is["Hunter"]&&MatchGaps.ForMovements(still).Single()is{Mark:GapMark.Missing,Text:"ability movements of 1 agent",Note:"Sova: could not be prepared, so ability hands, casts and creatures are missing."}&&!MatchGaps.ForMovements([]).Any(),"An agent whose ability animations failed is named once");
 }
}
