using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 AbilityPresentation? abilityPresentation;
 internal bool AbilitiesEnabled=>abilityPresentation is not null&&Environment.GetEnvironmentVariable("MVM_ABILITIES_OFF")!="1";
 internal AbilityPresentation? AbilitySource=>abilityPresentation;
 internal int LastAbilityOrbsDrawn {get;private set;}
 internal int LastAbilityShieldsDrawn {get;private set;}
 internal int LastAbilityCoversDrawn {get;private set;}
 internal bool LastAbilityRealmDrawn {get;private set;}
 internal void InitializeAbilities(){if(AbilityPresentation.Available)abilityPresentation=AbilityPresentation.LoadBundled();}
 // The light of Iso's arena replaces the map's only where the arena itself is drawn.
 bool RealmLit(ReplayFrame frame)=>AbilitiesEnabled&&EffectSwitches.AbilitiesOn&&abilityPresentation!.ArenaShown(frame) is not null;
 IReadOnlyList<RecordedPlayers.Instance> AbilitiesAt(ReplayFrame frame)
 {
  if(!AbilitiesEnabled)return [];bool abilities=EffectSwitches.AbilitiesOn,states=EffectSwitches.AgentStatesOn;if(!abilities&&!states)return [];var all=abilityPresentation!.Sample(frame);if(abilities&&states)return all;
  // Reconstructed Reyna orb/eye actors belong to Agent states; every other ability instance to Abilities.
  return all.Where(x=>x.Pose.EndsWith("_reconstructed",StringComparison.Ordinal)?states:abilities).ToArray();
 }
 void AbilityCounters(IReadOnlyList<RecordedPlayers.Instance> instances)
 {LastAbilityOrbsDrawn=instances.Count(x=>x.Pose.StartsWith("iso_orb_",StringComparison.Ordinal));LastAbilityShieldsDrawn=instances.Count(x=>x.Pose.StartsWith("iso_shield_",StringComparison.Ordinal));LastAbilityCoversDrawn=instances.Count(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal));LastAbilityRealmDrawn=instances.Any(x=>x.Pose.StartsWith("iso_arena_",StringComparison.Ordinal));}
 // Reuses the same bounded source mesh/material path as animated players. Actual ability
 // actor GUIDs are disjoint from pawn GUIDs, so source mesh allocation keys remain distinct.
 void DrawAbilities(ReplayFrame frame,List<TranslucentDraw> translucent)
 {
  var instances=AbilitiesAt(frame);AbilityCounters(instances);if(instances.Count==0)return;GL.UseProgram(program);ResetDrawState();
  try{foreach(var instance in instances){UsePlayer(instance);for(var i=0;i<instance.Parts.Count;i++){var mesh=PlayerMesh(instance,i);if(mesh.Material.Blend)translucent.Add(new(mesh,PlayerWorldBounds(instance,i),instance,LayerEffects));else DrawMesh(mesh);}}}
  finally{ClearPlayer();GL.DepthMask(true);ResetDrawState();}
 }
 internal void DrawAbilityPrepass(ReplayFrame frame,bool alphaOn)
 {
  foreach(var instance in AbilitiesAt(frame))
  {var (c,s)=PlayerAngle(instance);GL.Uniform1(pActorEnabledLoc,1);GL.Uniform3(pActorOriginLoc,(float)instance.Root.X,(float)instance.Root.Y,(float)instance.Root.Z);GL.Uniform1(pActorCosLoc,c);GL.Uniform1(pActorSinLoc,s);for(var i=0;i<instance.Parts.Count;i++){var mesh=PlayerMesh(instance,i);if(PrepassEligible(mesh,alphaOn))PrepassMesh(mesh,alphaOn);}}
  GL.Uniform1(pActorEnabledLoc,0);
 }
 List<(float[],int[],GpuMaterial,bool)> AbilityTraceParts(ReplayFrame frame)
 {
  var parts=new List<(float[],int[],GpuMaterial,bool)>();var instances=AbilitiesAt(frame);AbilityCounters(instances);
  foreach(var instance in instances)
  {var (c,s)=PlayerAngle(instance);foreach(var part in instance.Parts){var v=part.Vertices;var w=new float[v.Length];for(var k=0;k<v.Length;k+=12){var x=v[k];var y=v[k+1];var nx=v[k+3];var ny=v[k+4];w[k]=c*x-s*y+(float)instance.Root.X;w[k+1]=s*x+c*y+(float)instance.Root.Y;w[k+2]=v[k+2]+(float)instance.Root.Z;w[k+3]=v[k+6];w[k+4]=c*nx-s*ny;w[k+5]=s*nx+c*ny;w[k+6]=v[k+5];w[k+7]=v[k+7];w[k+11]=-1;}parts.Add((w,part.Indices,PlayerMaterial(part),part.DoubleSided));}}
  return parts;
 }
 internal void DisposeAbilities(){abilityPresentation=null;LastAbilityOrbsDrawn=LastAbilityShieldsDrawn=LastAbilityCoversDrawn=0;LastAbilityRealmDrawn=false;}
}
