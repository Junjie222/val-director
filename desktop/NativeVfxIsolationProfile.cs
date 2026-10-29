using System.Text.Json;
namespace ValorantMvm;
// Explicit integration compatibility boundary: g6 predates the smoke/Reyna/equipment streams. The final union separately runs their
// full native suites. Unrelated sources, removed sources and shared material translations still use the exact historical oracle.
static class NativeVfxIsolationProfile
{
 internal const string Name="studio2-r2a-smoke-reyna-equipment";
 internal const string BaselineSha="2a2d6d1f80e2b8202e14d88e53549cf9996552ebd44e8aced9b402a62250d05d";
 internal const string CurrentSha="058368dc8f040b88bd298ec8b4b6ca2afa4ed5ed91c554cf4999a5aecb078bd5";
 internal static bool Matches(string baseline)=>ProjectSession.Hash(Path.Combine(baseline,"native-vfx.json"))==BaselineSha&&ProjectSession.Hash(Path.Combine(NativeVfx.DataDirectory,"native-vfx.json"))==CurrentSha;
 internal static readonly string[] AddedRoots=[
  "/Game/Characters/Iris/S0/Ability_E/GameObject_Iris_E_Smoke",
  "/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke",
  "/Game/Characters/Smonk/S0/Ability_E/MapTargetSmoke/GameObject_Smonk_NewSmoke_PDS",
  "/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active_InvulnOnly",
  "/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escaped_PoolConsume",
  "/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_X_Escape_Deactivate",
  "/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_X_Escape_DeactivateUlt",
  "/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_Heal_OrbConsumed",
  "/Game/Characters/Vampire/S0/Ability_Q/FXC_Vampire_Q_BloodPoolInUse",
  "/Game/Characters/Vampire/S0/Ability_X/FXC_Vampire_X_Frenzy_Cast",
  "/Game/Characters/Vampire/S0/Ability_X/FXC_Vampire_X_Frenzy_WorldPostProcess",
  "/Game/Characters/Wushu/S0/Ability_4/GameObject_Wushu_4_SmokeZone",
];
 internal static bool Added(string source)=>AddedRoots.Contains(source.Split(" / ",StringSplitOptions.None)[0],StringComparer.Ordinal);
 const string Socket="/Game/Characters/Vampire/S0/Ability_E/FXC_Vampire_E_Escape_Active / Comp_FXC_HUD_Particle3_GEN_VARIABLE / /Game/Characters/Vampire/S0/VFX/Ability_E/Vampire_E_Corpse_Orb / ";
 internal static bool SocketSource(string source)=>new[]{"Embers","ParticleSpriteEmitter_3","ParticleSpriteEmitter_13","ParticleSpriteEmitter_20"}.Any(e=>source==Socket+e);
 // EqP7 adds the native Dismiss arms: only geometry/depth may move; emission, opacity, additive/lit/kind/source/vertex flags remain exact at these four emitter/socket bindings.
 internal static bool SocketOnly(string source,JsonElement before,JsonElement after)=>SocketSource(source)&&new[]{"Count","ShadeInvariant","Surface","Keys"}.All(k=>before.GetProperty(k).GetRawText()==after.GetProperty(k).GetRawText());
}
