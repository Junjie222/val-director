using System.Text.Json;
namespace ValorantMvm;

public sealed record ReconstructionSelection(string Equipment,string Rule,string Confidence,long StartMs,long EndMs,string Asset,
 string CosmeticNote,bool ApproximatePhase);

static class ReconstructionRules
{
 static readonly ReconstructionSelection[] selections=[
  new("MeleeOni2V3","oni2_equip_rescaled","low",54709,55310,"FP_Core_Melee_Oni2_Equip / Oni2 v3 sword mesh and diffuse","Recovered Oni2 sword geometry and v3 albedo; eye/VFX shading approximate; montage phase inferred",true),
  new("MeleeOni2V3","oni2_idle_hold","low",55311,57271,"FP_Core_Melee_Oni2_Equip final pose held / Oni2 v3 sword","Recovered Oni2 sword geometry and v3 albedo; idle phase and eye/VFX shading approximate",true),
  new("CompactRogue","compact_reequip_fallback","very_low",57272,58025,"Compact idle base pose; inferred pull-up transform","Base Compact mesh; Rogue skin and effect-260 start/class unavailable",true),
  new("CompactRogue","compact_recovery_fallback","very_low",58026,58237,"Compact idle base pose","Base Compact mesh; Rogue skin and re-equip montage unavailable",true),
  new("CompactRogue","rogue_reload_rescaled","low",58238,59745,"FP_Core_Compact_S0_Reload linked by Rogue Lv3 montage / Rogue Lv3 mesh","Recovered Rogue Lv3 geometry and Standard albedo; gun-bone motion/glass shading and runtime play rate approximate",true),
 ];
 public static ReconstructionSelection? At(long time)=>selections.FirstOrDefault(s=>time>=s.StartMs&&time<=s.EndMs);
 public static ReconstructionSelection? ForRule(string rule)=>selections.FirstOrDefault(s=>s.Rule==rule);
 public static void VerifyManifest(JsonElement root)
 {
  var rows=root.GetProperty("ReconstructionRules").EnumerateArray().ToArray();
  if(rows.Length!=selections.Length)throw new InvalidDataException("Reconstruction rule manifest changed.");
  for(var i=0;i<rows.Length;i++)
  {
   var row=rows[i];var expected=selections[i];
   if(row.GetProperty("StartMs").GetInt64()!=expected.StartMs||row.GetProperty("EndMs").GetInt64()!=expected.EndMs||
      row.GetProperty("Equipment").GetString()!=expected.Equipment||row.GetProperty("Rule").GetString()!=expected.Rule||
      row.GetProperty("Confidence").GetString()!=expected.Confidence)throw new InvalidDataException("Reconstruction rule evidence changed.");
  }
 }
}
