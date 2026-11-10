namespace ValorantMvm;

// The settings the Studio is meant to run with. They used to come only from a launcher script, so the program started directly
// (a double-click on the exe) ran without the GPU first-person view and refused to render. An ordinary start now applies them when
// the environment does not set them; a value that is set, including "0", is left alone. Command-line check modes ("--...") are
// not touched, so every check keeps the environment it was given.
static class LaunchDefaults
{
 internal static readonly (string Name,string Value)[] Values=[("MVM_PROFILE_GPU_VIEWMODEL","1"),("MVM_PROFILE_TIMER_INTERVAL_MS","16"),("MVM_SOURCE_ACTOR_968","1")];
 internal static bool Applies(IReadOnlyList<string> arguments)=>arguments.Count==0||!arguments[0].StartsWith("--",StringComparison.Ordinal);
 internal static void Apply(IReadOnlyList<string> arguments)
 {
  if(!Applies(arguments))return;
  foreach(var (name,value) in Values)if(Environment.GetEnvironmentVariable(name) is null)Environment.SetEnvironmentVariable(name,value);
 }
}
