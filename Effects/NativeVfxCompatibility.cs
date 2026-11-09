using System.IO;
using System.Text.Json;

namespace ValorantMvm;

internal sealed partial class NativeVfx
{
 static readonly object compatibilityGate=new();
 static string? compatibilityDirectory;
 static string[]? compatibleBuilds;

 // The shared bundle stays fixed while a replay is active. Cache its claim, then check the active patch on every use.
 internal static bool AbilityPatchCompatible=>IsAbilityPatchCompatible(DataDirectory);
 internal static bool IsAbilityPatchCompatible(string directory)
 {
  var build=ReplayPacks.Active.Build;
  lock(compatibilityGate)
  {
   if(!string.Equals(compatibilityDirectory,directory,StringComparison.OrdinalIgnoreCase))
   {
    compatibleBuilds=ReadCompatibleBuilds(directory);
    compatibilityDirectory=directory;
   }
   return compatibleBuilds is null?build==ReplayPacks.Pearl.Build:compatibleBuilds.Contains(build,StringComparer.Ordinal);
  }
 }

 // Legacy manifests cover the bundled replay's build. An unreadable or invalid manifest allows no builds.
 static string[]? ReadCompatibleBuilds(string directory)
 {
  var path=Path.Combine(directory,"manifest.json");
  if(!File.Exists(path))return [];
  try
  {
   using var stream=File.OpenRead(path);
   using var manifest=JsonDocument.Parse(stream);
   return AutomaticReplayInventory.OptionalReplayBuilds(manifest.RootElement,"Native ability bundle");
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
  {
   global::System.Diagnostics.Trace.TraceWarning("Native ability presentation disabled: {0}",error.Message);
   return [];
  }
 }
}
