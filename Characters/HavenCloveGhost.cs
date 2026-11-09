using System.Numerics;
using System.Text.Json;
namespace ValorantMvm;

// Native 3P swap policy. The existing Omen metadata-r2 export pins the
// Comp_FXC_SwapCharacterMeshes CDO: SwapOnEffectStart=true, ThirdPerson, High.
// Clove's component inherits those defaults. Its native graph copies the attached
// parent mesh pose (bCopyCurves=false); the cosmetic 349-bone slot is additional.
// No first-person V2 activation is inferred: that component explicitly sets false.
static class HavenCloveGhost
{
 internal const string Fxc="/Game/Characters/Smonk/S0/Ability_X/ReactiveRes/FXC_Smonk_X_CosmeticResMeshSwap";
 internal const string Mesh="/Game/Characters/Smonk/S0/Ability_X/3P/Models/AB_Smonk_S0_X_Resurrection_Skelmesh";
 internal const string Graph="/Game/Characters/Smonk/S0/Ability_X/3P/Models/AB_Smonk_S0_Resurrection_AnimGraph";
 internal const string AllyMaterial="/Game/Characters/Smonk/S0/VFX/X/Materials/3P_SMO_X_Dismiss-Formless-ALLY_MI";
 internal const string EnemyMaterial="/Game/Characters/Smonk/S0/VFX/X/Materials/3P_SMO_X_Dismiss-Formless-FOE_MI";
 internal sealed record Window(int CharacterGuid,long StartMs,long EndMs)
 {internal bool Active(long timeMs)=>timeMs>=StartMs&&timeMs<EndMs;}
 static readonly ReplayCache<IReadOnlyList<Window>> windows=new();
 internal static IReadOnlyList<Window> Build(IReadOnlyList<RecordedAbilityEffects.Effect> effects)
  =>effects.Where(e=>e.Path==Fxc&&e.Kind=="play"&&e.CharacterGuid>0&&e.OwnerActiveAt(e.TimeMs)&&e.StopMs is not null)
   .Select(e=>new Window(e.CharacterGuid,e.TimeMs,e.LimitOwnerEnd(e.StopMs!.Value))).Where(w=>w.EndMs>w.StartMs).OrderBy(e=>e.StartMs).ToArray();
 internal static Window? At(int characterGuid,long timeMs)
 {
  if(ReplayPacks.Active.ReplaySha256!=HavenCloveNotifyClock.ReplaySha256||!RecordedAbilityEffects.Available)return null;
  return windows.Get(_=>Build(RecordedAbilityEffects.LoadBundled().Effects)).LastOrDefault(w=>w.CharacterGuid==characterGuid&&w.Active(timeMs));
 }
 // Native CopyPoseFromMesh copies component-space transforms by bone name.
 // Unmatched virtual controls retain native local bind transforms under the
 // copied parent. That limited fallback is a pose reconstruction, not a new clip.
 internal static Matrix4x4[] CopyGlobals(string[] names,int[] parents,Matrix4x4[] bind,Func<string,Matrix4x4?> sourceBone)
 {
  if(names.Length!=parents.Length||names.Length!=bind.Length)throw new InvalidDataException("Clove ghost rig arrays differ.");
  var result=new Matrix4x4[names.Length];var state=new byte[names.Length];
  Matrix4x4 AtBone(int i)
  {
   if(state[i]==2)return result[i];if(state[i]==1)throw new InvalidDataException("Clove ghost rig hierarchy cycles.");state[i]=1;
   var parent=parents[i];if(parent< -1||parent>=names.Length||parent==i)throw new InvalidDataException("Clove ghost rig parent is invalid.");
   var source=sourceBone(names[i]);result[i]=source??(bind[i]*(parent>=0?AtBone(parent):Matrix4x4.Identity));state[i]=2;return result[i];
  }
  for(var i=0;i<names.Length;i++)AtBone(i);return result;
 }
 internal static Matrix4x4[] CopyGlobals(ThirdPersonAbilityAttachments.Rig rig,Func<string,Matrix4x4?> sourceBone)
  =>CopyGlobals(rig.Names,rig.Parents,rig.Bind.Select(t=>t.Matrix).ToArray(),sourceBone);
 // The renderer must use the source role override, not the mesh's ordinary body
 // material. Missing role parameters are a held feature, never a material fallback.
 internal static bool HasNativeRoleMaterial(JsonElement rig,bool ally)
 {
  if(!rig.TryGetProperty("materials",out var materials)||materials.ValueKind!=JsonValueKind.Array||materials.GetArrayLength()==0)return false;
  var expected=ally?AllyMaterial:EnemyMaterial;
  return materials.EnumerateArray().All(m=>m.TryGetProperty("source_material",out var source)&&source.GetString()==expected&&m.TryGetProperty("native_parameters",out var native)&&native.ValueKind==JsonValueKind.Object&&native.EnumerateObject().Any());
 }
}
