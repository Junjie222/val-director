using System.IO;

namespace ValorantMvm;

// A copy of Director without the bundled match, on a PC where agents and guns were prepared: starting it binds nothing and does not fail. Uses made-up files.
public static class PreparedCopyVerification
{
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidDataException(name);lines.Add(name);}
  if(File.Exists(Path.Combine(AppContext.BaseDirectory,"source-match","match-data.json")))throw new InvalidOperationException("Run this check in a copy without the bundled match.");
  var root=Path.Combine(Path.GetTempPath(),"mvm-prepared-"+Guid.NewGuid().ToString("N"));var before=Environment.GetEnvironmentVariable("MVM_DATA_ROOTS");
  try
  {
   var set=Path.Combine(root,"characters","generated-1");Directory.CreateDirectory(Path.Combine(set,"guns"));File.WriteAllText(Path.Combine(set,PreparedCharacters.Manifest),"{}");File.WriteAllText(Path.Combine(set,"guns","pov-manifest.json"),"{}");
   Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",root);PreparedCharacters.Rediscover();
   Require(PovRigAnimation.Available,"The prepared guns are found");
   PresentationBindings.Reset();PresentationBindings.Configure();Require(GeneralPovWeapon.CosmeticKeySelector is null&&GeneralPovWeapon.WeaponStateSelector is null,"Without a match nothing is bound and nothing fails");
  }
  finally{Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",before);PreparedCharacters.Rediscover();if(Directory.Exists(root))Directory.Delete(root,true);}
  return lines;
 }
}
