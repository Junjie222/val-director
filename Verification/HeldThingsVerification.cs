using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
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
  Falls(Require);NewGuns(Require);
  return lines;
 }
 // A match with kills but no recorded fall is not a match without deaths.
 static void Falls(Action<bool,string> require)
 {
  MatchGap Row((int,int)[] kills)
  {
   using var sample=new ReplayRosterVerification.Sample("AAB",kills);var pack=sample.Read(m=>m["absent_layers"]=new JsonObject{["deaths"]="No kill with a recorded death animation was found in this replay."});
   return MatchGaps.For(pack,null,sample.Load(),0,0,false,PlayerBlinds.LoadFor(pack),MatchMapObjects.LoadFor(pack,[]),MapObjectAssets.None).Single(r=>r.Kind==MatchGaps.Deaths);
  }
  require(Row([(0,2)])is{Mark:GapMark.BestGuess,Text:"death animations"}&&Row([])is{Mark:GapMark.Exact,Text:"none in this match"},"Falls that were not recorded are a best guess, not a match without deaths");
 }
 // Every player of the made-up match holds a rifle the app does not know; another match had a new pistol.
 static void NewGuns(Action<bool,string> require)
 {
  using var sample=new ReplayRosterVerification.Sample("AAB",[]);var match=sample.Load();GeneralPovWeapon.RegisterGun("OtherMatchPistol","/Game/Equippables/Guns/Sidearms/OtherMatchPistol/OtherMatchPistol");
  require(match.EquipmentNames.SetEquals(["NewRifle"])&&MatchGaps.ForNewGuns(match.EquipmentNames,GeneralPovWeapon.StandInGuns).ToArray()is[{Kind:MatchGaps.Skins,Mark:GapMark.Missing,Text:"1 new gun",Note:"NewRifle: shown as the Vandal."}],"A gun this app does not know is named with the gun shown for it, only in its own match");
  require(!MatchGaps.ForNewGuns(["Vandal","Knife"],GeneralPovWeapon.StandInGuns).Any(),"Known guns need no row");
 }
 // Four abilities: a thing that could not be made, a thing with its model, a thing whose files cannot be read, and a cast with bare hands.
 static void Hands(string folder,Action<bool,string> require)
 {
  var at=Path.Combine(folder,"ability-pov");Directory.CreateDirectory(at);var clips=new byte[16+80];"MVMPOV01"u8.CopyTo(clips);File.WriteAllBytes(Path.Combine(at,"ability-pov.bin"),clips);
  object Ability(string name,string? rig,bool lost=false)=>lost?new{equipment_class=name,agent="Testagent",library=name,slots=new{arms_reference="pose"},montages=Array.Empty<object>(),rig,mesh_missing=true}:new{equipment_class=name,agent="Testagent",library=name,slots=new{arms_reference="pose"},montages=Array.Empty<object>(),rig};
  File.WriteAllBytes(Path.Combine(at,"ability-pov.json"),JsonSerializer.SerializeToUtf8Bytes(new{schema="mvm-ability-pov-2",animation_binary=new{file="ability-pov.bin",sha256=Convert.ToHexStringLower(SHA256.HashData(clips))},abilities=new[]{Ability("Lost",null,true),Ability("Whole","Whole"),Ability("Broken","Broken"),Ability("Bare",null)},
   clips=new[]{new{name="pose",target="arms",weapon="Lost",byte_offset=16,frames=2,bones=new[]{"Root"}}},rigs=new[]{"Whole","Broken"}.Select(code=>new{code,attachments=Array.Empty<object>()}).ToArray(),recorded_effects=Array.Empty<object>()}));
  var library=new PovLibrary(new HashSet<string>(["Testagent"],StringComparer.OrdinalIgnoreCase));library.Add(folder);var data=AbilityViewmodels.Read(library);using var document=data.Document;
  require(data.Abilities["Lost"].ThingMissing&&!data.Abilities["Whole"].ThingMissing&&!data.Abilities["Bare"].ThingMissing,"An ability whose thing could not be made is read as that");
  require(AbilityViewmodels.Itemless(data.Abilities.Values,code=>code=="Whole",["Broken","Spike"]).SetEquals(["Lost","Broken","Spike"]),"Hands around a thing that is not there are not shown; bare hands of a cast stay");
  // What the panel says: Hunter holds one that is drawn and one that is not, Wushu the same missing one and a class without hands in the game.
  (string,string)[] held=[("Hunter","Whole"),("Hunter","Lost"),("Hunter","Lost"),("Wushu","Lost"),("Wushu","NoHandsInTheGame")];bool? Shown(string name)=>name switch{"Whole"=>true,"Lost" or "Broken"=>false,_=>null};
  MatchGap[] Rows((string,string)[] all,string? problem=null)=>[..MatchGaps.ForHands(all,Shown,problem)];
  require(Rows(held)is[{Mark:GapMark.BestGuess},{Mark:GapMark.Missing,Text:"hands of 1 ability",Note:"Jett, Sova: not shown in first person while the ability is held."}]&&Rows([..held,("Hunter","Broken")])[1].Text=="hands of 2 abilities","Abilities without their hands are counted once and their agents named");
  require(Rows([("Wushu","NoHandsInTheGame")]).Length==0&&Rows([],"made up")is[{Mark:GapMark.Missing,Note:"Their files cannot be read. made up"}],"A class without hands in the game is not missing, a file that cannot be read is told");
 }
}
