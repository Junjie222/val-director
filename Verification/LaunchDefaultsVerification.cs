namespace ValorantMvm;

// CPU-only checks of the start-up defaults. Environment values are restored afterwards.
static class LaunchDefaultsVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();
  void Require(bool okay,string name){if(!okay)throw new InvalidOperationException(name);checks.Add(name);}
  var saved=LaunchDefaults.Values.ToDictionary(v=>v.Name,v=>Environment.GetEnvironmentVariable(v.Name));
  void Clear(){foreach(var v in LaunchDefaults.Values)Environment.SetEnvironmentVariable(v.Name,null);}
  bool AllUnset()=>LaunchDefaults.Values.All(v=>Environment.GetEnvironmentVariable(v.Name) is null);
  try
  {
   Clear();LaunchDefaults.Apply([]);
   Require(LaunchDefaults.Values.All(v=>Environment.GetEnvironmentVariable(v.Name)==v.Value)&&Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL")=="1","A plain start turns on the GPU first-person view and the other launcher settings");
   Clear();LaunchDefaults.Apply(["replay.vrf"]);
   Require(LaunchDefaults.Values.All(v=>Environment.GetEnvironmentVariable(v.Name)==v.Value),"Opening a file is a plain start");
   Clear();Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","0");LaunchDefaults.Apply([]);
   Require(Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL")=="0"&&Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1","A value that is already set is kept");
   Clear();LaunchDefaults.Apply(["--verify-anything","out"]);
   Require(AllUnset(),"A command-line check mode keeps the environment it was given");
  }
  finally{foreach(var (name,value) in saved)Environment.SetEnvironmentVariable(name,value);}
  return checks;
 }
}
