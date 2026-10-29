using System.Windows.Media.Media3D;
namespace ValorantMvm;

sealed partial class GpuWorldRenderer
{
 internal static bool NativeWorldImpactsEnabled=>NativeWorldImpactPresentation.Available&&Environment.GetEnvironmentVariable("MVM_NATIVE_WORLD_IMPACTS_OFF")!="1";
 internal sealed record NativeWorldImpactDiagnostic(int EffectId,int Projectile,string Status,string Detail,bool NativeCollisionOverrideVerified=false);
 internal sealed record NativeWorldImpactGeometryResult(IReadOnlyList<ShotEffectPart> Parts,IReadOnlyList<NativeWorldImpactDiagnostic> Diagnostics);
 // Deliberately not called by an existing render path yet. Both proof resolvers
 // are required: there is no renderer-selected NoPen branch or appearance guess.
 internal NativeWorldImpactGeometryResult NativeWorldImpactGeometry(ReplayFrame frame,ShotEvents events,Func<ShotEvents.Shot,int,NativeWorldImpactPresentation.BranchEvidence?>? branchForProjectile,Func<ShotSurfaceBindings.Binding,IReadOnlyList<NativeWorldImpactPresentation.PinnedSource>?>? declarationsForMaterial)
 {
  var parts=new List<ShotEffectPart>();var diagnostics=new List<NativeWorldImpactDiagnostic>();
  if(!NativeWorldImpactsEnabled)return new(parts,diagnostics);var native=NativeWorldImpactPresentation.LoadBundled();var eye=new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z);
  var camera=NativeStage.CameraBasis(frame.Camera);var cameraRight=Vector3D.CrossProduct(camera.Forward,camera.Up);cameraRight.Normalize();var cameraBasis=new MuzzleBasis(camera.Forward,cameraRight,camera.Up);
  foreach(var shot in events.All.Where(s=>s.TimeMs<=frame.TimeMs&&frame.TimeMs-s.TimeMs<native.MaximumParticleLookbackMs))
  for(var projectile=0;projectile<shot.BulletDirections.Count;projectile++)
  {
   var branch=branchForProjectile?.Invoke(shot,projectile);
   if(branch is null){diagnostics.Add(new(shot.EffectId,projectile,"BranchUnavailable","native per-shot weapon/projectile branch unavailable; zero native wall sprites"));continue;}
   var queried=ResolveShotSurfaceContact(shot,projectile);
   if(queried.Status!=ShotSurfaceQueries.QueryStatus.Hit||queried.Contact is not { } contact){diagnostics.Add(new(shot.EffectId,projectile,queried.Status.ToString(),"no proved static-render-geometry contact; recorded damage endpoints are not replaced"));continue;}
   NativeWorldImpactPresentation.SurfaceEvidence? surface=null;var sourceReason="exact pinned material declaration chain unavailable";
   if(shotSurfaceBindings is { } bindings&&contact.Material.SourceName is { } name&&bindings.Materials.TryGetValue(name,out var binding)&&declarationsForMaterial?.Invoke(binding) is { } declarations)
    NativeWorldImpactPresentation.TryProveSurface(contact,bindings,declarations,out surface,out sourceReason);
   var sampled=native.Sample(new(shot,projectile,contact,scene.SourceSha256,shotSurfaceReplay!.GunfireSha256,surface,branch),frame.TimeMs,eye);
   diagnostics.Add(new(shot.EffectId,projectile,sampled.Status.ToString(),sourceReason+"; "+string.Join("; ",sampled.Diagnostics)));
   var basis=MuzzleAxes(sampled.Normal);
   foreach(var particle in sampled.Particles)
   {
    var sprite=particle.Sprite;var anchor=sampled.OriginCm;var center=anchor+basis.Map(sprite.OffsetCm);
    if(particle.CameraOffsetCm!=0&&eye-center is var toCamera&&toCamera.LengthSquared>1e-8){toCamera.Normalize();anchor+=toCamera*particle.CameraOffsetCm;}
    var placement="native source world impact: literal Wood/NoPen; reconstructed static render-triangle contact; "+string.Join("; ",sampled.Diagnostics);
    if(NativeSpriteQuad(sprite,shot.EffectId,"world-impact",anchor,basis,eye,placement,null,cameraBasis) is { } part)parts.Add(part with{RecordedEndpoint=false,NativeAnchor=sampled.OriginCm});
   }
  }
  return new(parts.AsReadOnly(),diagnostics.AsReadOnly());
 }
}
