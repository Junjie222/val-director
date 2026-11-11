var root=Path.Combine(Path.GetTempPath(),"mapkit-safety-"+Guid.NewGuid().ToString("N"));
var paks=Path.Combine(root,"game","ShooterGame","Content","Paks");var bundle=Path.Combine(root,"bundle");
Directory.CreateDirectory(paks);Directory.CreateDirectory(bundle);
int count=0;void Check(bool v){if(!v)throw new Exception("Check "+count+" failed");count++;}
try {
 Check(NativeSafety.IsGame("VALORANT"));Check(NativeSafety.IsGame("valorant-win64-shipping"));Check(!NativeSafety.IsGame("Valorant-Director"));Check(!NativeSafety.IsGame("VALORANT-MVM-Dolly-Trial"));
 Check(NativeSafety.OutputAllowed(Path.Combine(root,"out"),paks,bundle));
 foreach(var target in new[]{paks,Path.Combine(paks,"out"),Path.Combine(root,"game"),Path.Combine(root,"game","out"),bundle,Path.Combine(bundle,"out"),root}) Check(!NativeSafety.OutputAllowed(target,paks,bundle));
 Check(NativeSafety.OutputAllowed(Path.Combine(root,"game-other"),paks,bundle));
 Console.WriteLine($"{count} native safety checks passed");
} finally {Directory.Delete(root,true);}
