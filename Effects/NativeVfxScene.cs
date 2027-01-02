using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Places the native VFX bundle on recorded ability actors. Recorded: each actor's class, spawn/destroy times, spawn location and
// rotation, and which equipment interval is active. Native: the class's blueprint components (meshes, particle systems, relative
// transforms, visibility), particle modules and material parameters. Inferred and labelled: projectile flight between its recorded
// launch and the recorded impact actor (ballistic arc fitted to launch rotation, impact point and impact time), blueprint-script
// driven transforms (sonar radius), the base S0 asset for meshes a cosmetic binds at runtime, and particle random state.
// Everything is built in UE space (X forward, Y right, Z up, cm) and converted to the app's native space (Y flipped) at the end.
internal static partial class NativeVfxScene
{
 // VertexColor: vertex slots 8..10 hold the mesh vertex colour and slot 11 holds -1-alpha (never > -1, so never read as a lightmap row).
 // Smoke: a native smoke-family surface (NativeSmoke.cs) with its per-part look parameters; masked/opaque smoke shells (Shell) draw with
 // the opaque parts, depth-writing.
 internal sealed record Part(float[] Vertices,int[] Indices,NativeVfx.Surface Surface,System.Numerics.Vector3 Emission,float Alpha,bool Additive,bool Lit,string Kind,string Source,double Depth,bool VertexColor=false,NativeVfx.SmokeInstance? Smoke=null)
 {
  internal bool Shell=>Smoke?.Look.Shell==true;
  // The particle's own colour (Color / ColorOverLife modules), for material translations that apply it themselves (Reyna's trails and swirls).
  internal System.Numerics.Vector3 ParticleColor {get;init;}=System.Numerics.Vector3.One;
  internal string? RecordedAssetPin {get;init;}
  // Drawn with the game's own shader instead (NativeVfxGame.cs); Vertices then only hold the two corners of the space it fills.
  internal GamePart? Game {get;init;}
  // Translucency order: a particle system is one primitive, sorted against others by the distance of its bounds' centre (GroupDepth,
  // as UE sorts translucent primitives; Group keeps one system's parts together on ties); inside it the emitters draw in their Cascade
  // list order (Order), so a later emitter (e.g. the soul orb's energy core) draws over an earlier one (its tar). NaN = a part of its
  // own (component meshes), sorted by its centroid.
  internal double GroupDepth {get;init;}=double.NaN;internal int Group {get;init;}=-1;internal int Order {get;init;}
  // ReverseDepthTest materials show only where they are behind scene geometry (seen through walls). Inferred from the native
  // material/parent name: the graph's scene-depth comparison is not exported.
  internal bool ReverseDepth=>Surface.Material.Contains("ReverseDepthTest",StringComparison.Ordinal);
 }
 // The viewing camera in UE space: eye, view direction and the screen's right and up (sprite and camera-facing mesh alignment).
 internal readonly record struct View(Point3D Eye,Vector3D Forward,Vector3D Right,Vector3D Up)
 {
  internal static View Of(CameraPose pose)
  {var basis=NativeStage.CameraBasis(pose);var f=Ue(basis.Forward);var u=Ue(basis.Up);f.Normalize();u.Normalize();var r=Vector3D.CrossProduct(u,f);r.Normalize();return new(Ue(new Point3D(pose.X,pose.Y,pose.Z)),f,r,u);}
  // the POV pass's camera space before the native flip: x forward, y right, z up
  internal static readonly View Pov=new(new Point3D(0,0,0),new(1,0,0),new(0,1,0),new(0,0,1));
 }
 internal static bool Enabled=>AbilityData.Available&&NativeVfx.Available;
 // A replay build the bundle covers only through scoped claims: its shared world pass draws the claimed classes and nothing else.
 internal static bool ScopedEnabled=>AbilityData.Available&&NativeVfx.ScopedClaimActive;
 // Verification only (--verify-native-vfx): extra parts (synthetic, no assets) appended to the world parts of every frame.
 internal static Func<ReplayFrame,IEnumerable<Part>>? CheckParts;
 // Health check only: told which recorded world actor, or which part of it, is left out and why (actor, class, reason, asset). Null in the app.
 [ThreadStatic] internal static Action<int,string,string,string?>? DropSink;
 const long TailMs=3000;
 internal static bool DrawsOwnerCameraEffects(string container)=>OwnerEffectContainers.Contains(container)||container is IsoSuppressed||container.StartsWith(IsoX+"FXC_Sequoia_X_Teleport",StringComparison.Ordinal);
 static Point3D Ue(Point3D native)=>new(native.X,-native.Y,native.Z);
 static Vector3D Ue(Vector3D native)=>new(native.X,-native.Y,native.Z);
 static Matrix3D Trs(Vector3D location,Vector3D pitchYawRoll,Vector3D scale)
 {
  var x=NativeVfx.RotateUe(new(1,0,0),pitchYawRoll)*scale.X;var y=NativeVfx.RotateUe(new(0,1,0),pitchYawRoll)*scale.Y;var z=NativeVfx.RotateUe(new(0,0,1),pitchYawRoll)*scale.Z;
  return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,location.X,location.Y,location.Z,1);
 }
 static double ScaleOf(Matrix3D m)=>Math.Cbrt(Math.Abs(m.Determinant));
 static Vector3D Rotator(Vector3D direction){if(direction.LengthSquared<1e-12)return default;direction.Normalize();return new(Math.Asin(Math.Clamp(direction.Z,-1,1))*180/Math.PI,Math.Atan2(direction.Y,direction.X)*180/Math.PI,0);}
 static string Agent(string classPath){var i=classPath.IndexOf("/Characters/",StringComparison.Ordinal);if(i<0)return "";var rest=classPath[(i+12)..];var j=rest.IndexOf('/');return j<0?rest:rest[..j];}
 // Impact actor for a projectile (recorded): see AssignImpacts (one-to-one, launch heading, channel close, chained projectiles).
 internal static AbilityData.Object? ImpactFor(AbilityData data,AbilityData.Object projectile)=>AssignedImpact(data,projectile);
 // Inferred flight: a ballistic arc through the recorded launch point along the recorded launch yaw/pitch that reaches the recorded
 // impact point at the recorded impact time. When the impact does not lie on the launch heading (a ricochet), a straight segment.
 internal static (Point3D Position,Vector3D Rotation,string Basis) Flight(AbilityData.Object projectile,AbilityData.Object impact,double seconds)
 {
  var a=Ue(projectile.LocationCm);var b=Ue(impact.LocationCm);var T=Math.Max(.001,(impact.StartMs-projectile.StartMs)/1000d);var t=Math.Clamp(seconds,0,T);var d=b-a;var horizontal=new Vector3D(d.X,d.Y,0);var dh=horizontal.Length;
  var heading=Math.Atan2(d.Y,d.X)*180/Math.PI;var yawError=Math.Abs(((heading-projectile.YawDeg)%360+540)%360-180);var pitch=projectile.PitchDeg>180?projectile.PitchDeg-360:projectile.PitchDeg;
  if(dh>1&&yawError<4&&Math.Abs(pitch)<85)
  {
   var cp=Math.Cos(pitch*Math.PI/180);var v=dh/(cp*T);var vz=v*Math.Sin(pitch*Math.PI/180);var g=2*(vz*T-d.Z)/(T*T);horizontal.Normalize();
   var position=a+horizontal*(v*cp*t)+new Vector3D(0,0,vz*t-.5*g*t*t);var velocity=horizontal*(v*cp)+new Vector3D(0,0,vz-g*t);return(position,Rotator(velocity),$"inferred ballistic arc (recorded launch rotation, impact point/time; fitted gravity {g:0} cm/s²)");
  }
  return(a+d*(t/T),Rotator(d),"inferred straight segment (impact off the launch heading: ricochet not recorded)");
 }
 // Target: the world point (UE space) a Beam2 emitter's user-set target follows (the owning blueprint sets it); beams without one are
 // not drawn.
 sealed class Owner(Func<double,Matrix3D> at,double age,double stopAge,int seed,string source,Func<double,Point3D>? target=null,bool fixedTransform=false)
 {internal Func<double,Matrix3D> At=>at;internal double Age=>age;internal double StopAge=>stopAge;internal int Seed=>seed;internal string Source=>source;internal Func<double,Point3D>? Target=>target;internal bool FixedTransform=>fixedTransform;}
 internal static IReadOnlyList<Part> World(ReplayFrame frame,ICollection<string>? notes=null)
 {
  var parts=new List<Part>();
  if(Enabled)AddVersionedWorld(parts,frame,ReplayPacks.Active,notes,null);else AddUnsharedWorld(parts,frame,ReplayPacks.Active,notes);
  AddSpikeEffects(parts,frame,notes);
  return Sorted(parts);
 }
 // World actors when the shared bundle does not cover the replay's build as a whole: first the classes the pinned per-build pack
 // carries (its own assets), then the classes a scoped claim admits from the shared bundle that the pack did not draw.
 static void AddUnsharedWorld(List<Part> parts,ReplayFrame frame,ReplayPack pack,ICollection<string>? notes=null)
 {
  var pinned=AddPinnedWorldActors(parts,frame,pack,notes);
  if(ScopedEnabled)AddSharedWorld(parts,frame,notes,null,true,null,pinned is null?null:path=>pinned.ActorFor(path) is not null);
  AddSmokesByName(parts,frame,notes,null,pinned);
 }
 // The match's effect sets as a whole. When any of them was made from another game version, the classes the pinned pack of the match's own
 // version carries are drawn from that pack and only the others from the sets.
 static void AddVersionedWorld(List<Part> parts,ReplayFrame frame,ReplayPack pack,ICollection<string>? notes,HashSet<RecordedComponent>? claimed)
 {
  var pinned=EffectSets.Current.NearBuild is null?null:AddPinnedWorldActors(parts,frame,pack,notes);
  AddSharedWorld(parts,frame,notes,claimed,false,null,pinned is null?null:path=>pinned.ActorFor(path) is not null);
  AddSmokesByName(parts,frame,notes,NativeVfx.LoadBundled(),pinned);
 }
 // The bundle the world pass is drawing from on this thread (the shared one unless a pinned pack is being drawn).
 [ThreadStatic] static NativeVfx? activeBundle;
 // scoped: only world actors (owner, kit and agent-specific passes stay off) of classes the active build's scoped claims name, or,
 // with bundle given, of the classes that bundle carries. skipClass leaves out classes another pass already drew.
 static void AddSharedWorld(List<Part> parts,ReplayFrame frame,ICollection<string>? notes,HashSet<RecordedComponent>? claimed,bool scoped=false,NativeVfx? bundle=null,Func<string,bool>? skipClass=null)
 {
  var first=parts.Count;var vfx=bundle??NativeVfx.LoadBundled();activeBundle=vfx;var data=AbilityData.LoadBundled();var t=frame.TimeMs;using var auditOff=NativeVfx.CacheAuditOff();using var particleScope=BeginParticleSamples(frame,vfx);
  var view=View.Of(frame.Camera);activeVfxView=view;var eye=view.Eye;
  int? viewedDrone=null;
  if(HavenSovaMotion.IsDronePov(frame))
  {
   var match=MatchData.LoadBundled();var player=PresentationBindings.Player(frame);
   if(player>=0&&player<match.Players.Count)viewedDrone=match.PossessedPawnAt(player,t);
  }
  foreach(var o in data.PresentationWorldObjects)
  {
   if(o.PresentationAnchorOnly||HavenSovaMotion.HideOwnDrone(frame,o,viewedDrone))continue;
   // Only world actors: equipment objects are held abilities (their 1P/3P weapon meshes follow the owner, not a world point); the
   // Iso arena/orbs/shields/covers keep their dedicated native presentation.
   if(o.Kind is not("world_object" or "projectile" or "ability_pawn")||t<o.StartMs||t>=o.EndMsExclusive+TailMs)continue;
   if(SmokesByNameOn&&NeedsBall(vfx,o))continue;// AddSmokesByName draws it
   if(skipClass?.Invoke(o.ClassPath)==true)continue;if(scoped&&bundle is null&&!NativeVfx.IsClassPatchCompatible(o.ClassPath)){DropSink?.Invoke(o.ActorGuid,o.ClassPath,"not_cleared_for_version",null);continue;}
   if(frame.Hidden is not null&&frame.HidesPlayer(PlayerVisibility.OwnerOf(o)))continue;// Player visibility: ability actors leave with their owner
   if(vfx.ActorFor(o.ClassPath) is not { } actor){DropSink?.Invoke(o.ActorGuid,o.ClassPath,"not_bundled",null);continue;}var ground=GroundPatches.LoadBundled().For(o);if(actor.Components.Length==0&&ground is null&&actor.Wall is null&&!HasWorldFx(vfx,o,actor)){DropSink?.Invoke(o.ActorGuid,o.ClassPath,"no_components",null);continue;}var active=t<o.EndMsExclusive;
   actor=WithoutStiffBodies(vfx,o,actor);
   Func<double,Matrix3D> at;string basis;var age=(t-o.StartMs)/1000d;var stop=(o.EndMsExclusive-o.StartMs)/1000d;
   if(RecordedPath(vfx,o) is { } path)
   {
    // What it turned into takes over where it lands; without that it stays where it came to rest until the recorded end.
    at=path;basis="recorded movement of the actor";
    if(o.Kind=="projectile"&&ImpactFor(data,o) is { } landed)
    {
     if(t>=landed.StartMs+TailMs)continue;if(t>=landed.StartMs)active=false;stop=Math.Min(stop,(landed.StartMs-o.StartMs)/1000d);
     // Fast redirect projectiles (e.g. Hush E/Q) may stop replicating movement 50-100 ms before impact; bridge smoothly to the impact point.
     if(HavenSovaMotion.Flight(o) is {Count:>0} fl&&fl[^1].TimeMs<landed.StartMs&&landed.StartMs-fl[^1].TimeMs<=250)
     {
      var baseAt=at;var lastSec=(fl[^1].TimeMs-o.StartMs)/1000d;var landSec=(landed.StartMs-o.StartMs)/1000d;var targetPos=Ue(landed.LocationCm);
      at=s=>
      {
       var m=baseAt(s);if(s<=lastSec||landSec<=lastSec)return m;
       var w=Math.Clamp((s-lastSec)/(landSec-lastSec),0,1);
       m.OffsetX+=(targetPos.X-m.OffsetX)*w;m.OffsetY+=(targetPos.Y-m.OffsetY)*w;m.OffsetZ+=(targetPos.Z-m.OffsetZ)*w;return m;
      };
     }
    }
    // Underhand redirect projectiles hover in front of Hush during [start..redirect] without replicated movement ticks.
    var ownerGuid=o.ContextCharacterGuid>0?o.ContextCharacterGuid:o.InstigatorPawnGuid;
    if(o.Kind=="projectile"&&o.ClassPath.Contains("Paprika_",StringComparison.OrdinalIgnoreCase)&&o.ClassPath.Contains("Underhand",StringComparison.OrdinalIgnoreCase)&&ownerGuid>0)
    {
     var redirectEvt=ThingEffects.LoadBundled().For(o).FirstOrDefault(e=>e.Path.Contains("RedirectActivated",StringComparison.OrdinalIgnoreCase));
     var fl2=HavenSovaMotion.Flight(o);
     var hoverEndMs=redirectEvt?.StartMs??(fl2 is {Count:>1}&&fl2[1].TimeMs-fl2[0].TimeMs>HavenSovaMotion.MaximumInterpolationGapMs?fl2[1].TimeMs:o.StartMs);
     if(hoverEndMs>o.StartMs)
     {
      var baseAt=at;var matchData=MatchData.LoadBundled();var ownerIndex=matchData.IndexOfGuid(ownerGuid);
      var hoverEndSec=(hoverEndMs-o.StartMs)/1000d;
      var firstMoveSec=fl2 is {Count:>1}?Math.Max(hoverEndSec,(fl2[1].TimeMs-o.StartMs)/1000d):hoverEndSec;
      if(ownerIndex>=0)
      {
       at=s=>
       {
        if(s>=firstMoveSec)return baseAt(s);
        var sampleMs=o.StartMs+(long)Math.Round(Math.Clamp(s,0,hoverEndSec)*1000);
        if(matchData.Sample(ownerIndex,sampleMs) is {Alive:true} owner)
        {
         var cam=new CameraPose(owner.NativeRootCm.X,owner.NativeRootCm.Y,owner.NativeRootCm.Z+132,owner.ViewYawDeg,owner.ViewPitchDeg,0,103);
         var b=NativeStage.CameraBasis(cam);var right=Vector3D.CrossProduct(b.Forward,b.Up);if(right.LengthSquared>1e-6)right.Normalize();
         var pos=new Point3D(cam.X,cam.Y,cam.Z)+b.Forward*88+right*20-b.Up*10;
         var m=baseAt(0);
         if(s>hoverEndSec&&firstMoveSec>hoverEndSec)
         {
          var nextM=baseAt(firstMoveSec);var w=Math.Clamp((s-hoverEndSec)/(firstMoveSec-hoverEndSec),0,1);
          nextM.OffsetX=pos.X+(nextM.OffsetX-pos.X)*w;nextM.OffsetY=pos.Y+(nextM.OffsetY-pos.Y)*w;nextM.OffsetZ=pos.Z+(nextM.OffsetZ-pos.Z)*w;return nextM;
         }
         m.OffsetX=pos.X;m.OffsetY=pos.Y;m.OffsetZ=pos.Z;return m;
        }
        return baseAt(s);
       };
      }
     }
    }
   }
   else if(o.Kind=="projectile")
   {
    if(ImpactFor(data,o) is not { } impact){if(StraightFlight(vfx,o) is not { } straight){DropSink?.Invoke(o.ActorGuid,o.ClassPath,"no_flight_path",null);continue;}at=straight;basis="inferred straight flight (native ProjectileSpeed, gravity 0) from the recorded launch for the recorded life";}
    else
    {
     if(t>=impact.StartMs+TailMs)continue;if(t>=impact.StartMs)active=false;stop=Math.Min(stop,(impact.StartMs-o.StartMs)/1000d);
     at=s=>{var f=Flight(o,impact,s);return Trs((Vector3D)f.Position,f.Rotation,new(1,1,1));};basis=Flight(o,impact,age).Basis;
    }
   }
   else if(Parked(o)){DropSink?.Invoke(o.ActorGuid,o.ClassPath,"parked_under_the_map",null);continue;}
   else{var m=Trs((Vector3D)Ue(o.LocationCm),new(o.PitchDeg,o.YawDeg,o.RollDeg),new(1,1,1));at=_=>m;basis=o.OrientationEvidence=="recorded rotation"?"recorded spawn transform":"recorded spawn location/lifecycle; "+o.OrientationEvidence;}
   var ally=Ally(o,frame);
   if(TryAddOmenSmokeZone(parts,vfx,actor,o,age,eye,ally,notes))continue;
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: {basis}; viewer {(ally is null?"relation unknown (CDO materials)":ally.Value?"ally":"enemy")}");
   var zone=IsSmokeZone(actor);var audited=InAuditScope(o.ClassPath);relation=audited?ally:null;killOnDeactivate=audited&&o.Kind=="projectile";using var auditScope=NativeVfx.EnterAudit(audited);
   AddActor(parts,vfx,actor,new(at,age,stop,o.ActorGuid,o.ClassPath),active,view,false,ally);
   if(ground is not null)AddGroundPatch(parts,vfx,actor,ground,o,t,ally,eye,notes);
   if(actor.Wall is not null)AddWalls(parts,vfx,actor,o,t,ally,eye,notes);
   if(LineOf(actor) is { } line)AddLine(parts,vfx,actor,line,o,age,stop,ally,eye,notes);
   if(audited&&!zone)AddWorldFx(parts,vfx,actor,o,at,age,stop,ally,eye,notes);
   if(NativeVfx.SmokesOn&&(SmokeOnly==0||SmokeOnly==o.ActorGuid)){if(o.Kind=="projectile")AddProjectileEffects(parts,vfx,actor,at,age,stop,o.ActorGuid,o.ClassPath,eye,ally);else if(zone)AddSmokeZone(parts,vfx,actor,o,age,eye,ally,notes);}
   relation=null;killOnDeactivate=false;
  }
  // Owner effect containers on recorded ability windows (Reyna's kit: NativeVfxReyna.cs), as seen in the world.
  if(!scoped)
  {
   AddOwnerEffects(parts,vfx,frame,eye,notes);
   if(IsoUltEnabled)IsoUltWorld(parts,vfx,data,MatchData.LoadBundled(),frame,eye,notes);
   AddIsoWorld(parts,vfx,data,MatchData.LoadBundled(),frame,eye,notes);
   if(claimed is null)AddRecordedKitEffects(parts,vfx,frame,eye,notes);
   else AddUnclaimedRecordedKitEffects(parts,vfx,frame,eye,notes,claimed);
   AddJettKnifeTrails(parts,vfx,frame,eye,notes);
   AddMapObjects(parts,vfx,t,view);
  }
  if(CheckParts is { } extra)parts.AddRange(extra(frame));
  if(SourceFilter is { } keep)
  {
   var kept=first;
   for(var i=first;i<parts.Count;i++)if(keep(parts[i].Source))parts[kept++]=parts[i];
   parts.RemoveRange(kept,parts.Count-kept);
  }
 }
 // Camera-attached owner effects in the POV pass's camera space (x forward, y left, z up, cm).
 // Verification-only source isolation, applied after native generation. Null returns the original list without copying or mutation.
 internal static Func<string,bool>? PovSourceFilter;
 internal static IReadOnlyList<Part> FilterPovForChecks(IReadOnlyList<Part> parts)=>PovSourceFilter is { } keep?parts.Where(p=>keep(p.Source)).ToArray():parts;
 internal static IReadOnlyList<Part> Pov(ReplayFrame frame,ICollection<string>? notes=null)
 {
  var parts=new List<Part>();if(!Enabled||frame.PovCharacterGuid<=0||frame.Pov==PovKind.None)return parts;var vfx=NativeVfx.LoadBundled();var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();
  var player=match.IndexOfGuid(frame.PovCharacterGuid);if(player<0)return parts;activeVfxView=View.Pov;using var auditOff=NativeVfx.CacheAuditOff();
  AddPovOwnerEffects(parts,vfx,frame,player,notes);
  if(IsoUltEnabled)IsoUltPov(parts,vfx,data,match,frame,player);
  return FilterPovForChecks(Sorted(parts));
 }
 // Back to front: primitives (systems, component meshes) by distance, a system's emitters in list order, particles by distance.
 // MVM_VFX_DEPTH_SORT=1 restores the old per-part distance order.
 static List<Part> Sorted(List<Part> parts)=>Environment.GetEnvironmentVariable("MVM_VFX_DEPTH_SORT")=="1"?parts.OrderByDescending(p=>p.Depth).ToList()
  :parts.OrderByDescending(p=>double.IsNaN(p.GroupDepth)?p.Depth:p.GroupDepth).ThenBy(p=>p.Group).ThenBy(p=>p.Order).ThenByDescending(p=>p.Depth).ToList();
 // 1P particle components of an ability viewmodel (AbilityViewmodels) in the viewmodel's camera space (x forward, y left, z up, cm): each
 // system rides its socket's current transform from its recorded container play edge to its recorded stop (continuous) or its natural end.
 // INFERRED: emitter history is held at the current socket (world-space trails behind a moving hand are not reproduced).
 [ThreadStatic] internal static int LastHandOmitted;
 internal static IReadOnlyList<Part> Hands(ReplayFrame frame,Model3D? viewmodel)
 {
  var parts=new List<Part>();if(!Enabled||viewmodel is null||!AbilityViewmodels.FxEnabled)return parts;var sockets=AbilityViewmodels.HandsOf(viewmodel);if(sockets.Count==0)return parts;var vfx=NativeVfx.LoadBundled();
  foreach(var s in sockets)
  {
   var e=s.Effect;if(AbilityViewmodels.OmittedSystems.ContainsKey(e.Spec.System[(e.Spec.System.LastIndexOf('/')+1)..])||vfx.System(e.Spec.System) is not { } system)continue;var m=Ue(s.Camera);if(PovFeelModels.TryUnwrap(viewmodel,out _,out var feel))m=PovFeelModels.MapUe(m,feel);var age=(frame.TimeMs-e.PlayMs)/1000d;var stop=e.StopMs is { } st?(st-e.PlayMs)/1000d:double.PositiveInfinity;
   var first=parts.Count;AddSystem(parts,vfx,system,new(_=>m,age,stop,(int)(e.PlayMs%1000003)*31+e.Spec.Component.Length,e.Spec.Fxc+" / "+e.Spec.Component),new Point3D(),true);
   if(e.Spec.Target=="camera"){var flat=parts.Skip(first).Where(p=>!FlatScreenCard(vfx,e.Spec.Fxc,p)).ToArray();parts.RemoveRange(first,parts.Count-first);parts.AddRange(flat);}
  }
  // A 1P part whose material texture did not resolve (1x1 placeholder, not the procedural glow) would draw as a flat card a hand's width
  // from the lens; such parts and the reviewed omissions are left out of the viewmodel effects (LastHandOmitted counts them for the checks).
  var kept=parts.Where(p=>(p.Lit||p.Surface.Width*p.Surface.Height>1)&&!AbilityViewmodels.OmittedMaterials.ContainsKey(p.Surface.Material[(p.Surface.Material.LastIndexOf('/')+1)..])).ToList();LastHandOmitted=parts.Count-kept.Count;
  return kept.OrderByDescending(p=>p.Depth).ToList();
 }
 // glTF metres (x forward, y up, z right) -> UE centimetres (x forward, y right, z up), row-vector matrices.
 static Matrix3D Ue(System.Numerics.Matrix4x4 m)=>new(m.M11,m.M13,m.M12,0,m.M31,m.M33,m.M32,0,m.M21,m.M23,m.M22,0,m.M41*100,m.M43*100,m.M42*100,1);
 // Viewer relation to an actor's owner: the owner is the actor's effect-context character, else the only player of that agent;
 // the viewer is the POV player, else the recording player. The ally look when either is unknown (ViewerSide).
 // Audited actors resolve their owner through AuditOwner (recorded equipment intervals and actor chains when two players play the agent).
 internal static int OwnerOf(AbilityData.Object o)
 {
  if(InAuditScope(o.ClassPath))return AuditOwner(AbilityData.LoadBundled(),o).Owner;
  var match=MatchData.LoadBundled();var owner=o.ContextCharacterGuid>0?match.IndexOfGuid(o.ContextCharacterGuid):-1;
  if(owner<0){var agent=Agent(o.ClassPath);var candidates=match.Players.Where(p=>p.AgentCodename==agent).ToArray();if(candidates.Length==1)owner=candidates[0].Index;}
  return owner;
 }
 // Verification only: when set, every recorded actor is drawn for that viewer relation (true ally, false enemy) whoever is viewing.
 internal static bool? ViewerAllyOverride;
 static bool? Ally(AbilityData.Object o,ReplayFrame frame)=>ViewerAllyOverride??ViewerSide.Ally(MatchData.LoadBundled(),frame,OwnerOf(o));
 // Team material variants a blueprint swaps in by viewer relation (the CDO holds the enemy one): *_Enemy_NoHit_* -> *_Ally_* for allies.
 static string? TeamVariant(NativeVfx vfx,string? material,bool? ally)
 {
  if(material is null||ally!=true||!material.Contains("_Enemy_NoHit_",StringComparison.Ordinal))return material;var variant=material.Replace("_Enemy_NoHit_","_Ally_",StringComparison.Ordinal);
  return vfx.MaterialData(variant) is null?material:variant;
 }
 // The body of a creature or machine a player steers (Skye's tiger, Cypher's camera): its class hides it and the game shows it when it is
 // sent out. Best guess: shown for its recorded life, and only with its own animations, never in its bind pose.
 internal static bool HiddenBody(NativeVfx.Actor actor,NativeVfx.Component c,Func<string,bool> animated)=>!c.Visible&&c is{Name:"CharacterMesh0",Type:"SkeletalMeshComponent",Mesh:{ } mesh}&&actor.Path[(actor.Path.LastIndexOf('/')+1)..].StartsWith("Pawn_",StringComparison.Ordinal)&&animated(mesh);
 static void AddActor(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,Owner owner,bool active,Point3D eye,bool pov,bool? ally=null)=>AddActor(parts,vfx,actor,owner,active,pov?View.Pov:activeVfxView with{Eye=eye},pov,ally);
 static void AddActor(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,Owner owner,bool active,View view,bool pov,bool? ally=null)
 {
  var byName=actor.Components.ToDictionary(c=>c.Name,StringComparer.Ordinal);
  Matrix3D Local(NativeVfx.Component c,int depth=0)
  {var m=Trs(c.Location,c.RotationDeg,c.Scale);if(depth<8&&c.Parent is { } p&&byName.TryGetValue(p,out var parent))m.Append(Local(parent,depth+1));return m;}
  foreach(var c in actor.Components.Where(c=>(c.Visible||!pov&&HiddenBody(actor,c,AbilityCreatures.Has))&&(pov||!FirstPersonOnly(actor,c))&&!OwnerIndicator(c)&&AgentKitStates.LeerComponentVisible(actor.Path,c.Name,ally)&&(pov||!NativeVfx.OtherSide(actor.Components,c,ally))))
  {
   var local=Local(c);
   // A particle component that does not auto-activate is started by blueprint script. The replay records only the actor's spawn,
   // so it is taken to start then (inferred); the TEMPASSETS engine placeholder primitives are editor/debug shapes, not drawn.
   if(c.Mesh?.StartsWith("/Game/TEMPASSETS/",StringComparison.Ordinal)==true)continue;
   if(c.Type=="ParticleSystemComponent"&&vfx.System(TeamTemplate(vfx,actor,c,ally)??c.Particle) is { } system)
   {AddSystem(parts,vfx,system,new(s=>{var m=local;m.Append(owner.At(s));return m;},owner.Age,owner.StopAge,owner.Seed*7919+c.Name.Length,owner.Source+" / "+c.Name),view,pov,ally);continue;}
   if(!active||c.Mesh is null)continue;if(vfx.Mesh(c.Mesh) is not { } mesh){DropSink?.Invoke(owner.Seed,owner.Source,"mesh_missing",c.Mesh);continue;}if(DropSink is not null&&c.Type=="SkeletalMeshComponent"&&!AbilityCreatures.Has(c.Mesh))DropSink(owner.Seed,owner.Source,"bind_pose_mesh",c.Mesh);if(c.Type=="SkeletalMeshComponent")mesh=AbilityCreatures.Pose(mesh,owner.At,owner.Age,owner.StopAge,owner.Seed,owner.Source);
   // Sage's wall: the beams that break out of a piece that is nearly gone. The replay layer does not hold a piece's health, so it stands whole.
   if(c.Mesh.EndsWith("/AB_Thorne_S0_E_beams",StringComparison.Ordinal))continue;
   var world=local;
   if(SonarScale(actor,c,mesh,owner.Age) is { } radiusScale){var s=new Matrix3D();s.Scale(radiusScale);s.Append(world);world=s;}
   world.Append(owner.At(owner.Age));
   foreach(var section in mesh.Sections)
   {
    var own=section.Slot<mesh.Slots.Length?mesh.Slots[section.Slot]:null;var material=section.Slot<c.Materials.Length&&c.Materials[section.Slot] is { } over&&!(own is not null&&OverlayOverride(over))?over:own;
    // A posed body gets new corners for every moment, so only a mesh that keeps its shape is drawn with the game's shader.
    if(EffectLooks.On&&c.Type!="SkeletalMeshComponent"&&GamePlain(vfx,TeamVariant(vfx,material,ally),section,world,MeshRadius(mesh),view.Eye,owner.Source+" / "+c.Name) is { } plain){parts.Add(plain);continue;}
    if(vfx.SurfaceFor(TeamVariant(vfx,material,ally)) is not { } surface){DropSink?.Invoke(owner.Seed,owner.Source,"surface_missing",material);continue;}
    AddMesh(parts,section,world,surface,1,1,1,1,owner.Source+" / "+c.Name,view.Eye,pov,"component");
   }
  }
 }
 // Sonar ping (native defaults MaxSonarRadius, SonarSpreadTime, VerticalScaler and its timeline curve): the grid mesh is scaled
 // so its horizontal radius follows radius(t) and its height VerticalScaler times that. The blueprint graph that does this
 // (SetMeshTransformFromRadius) is not executed: the mapping is inferred.
 static Vector3D? SonarScale(NativeVfx.Actor actor,NativeVfx.Component c,NativeVfx.MeshData mesh,double age)
 {
  if(!actor.Scalars.TryGetValue("MaxSonarRadius",out var max)||!actor.Scalars.TryGetValue("SonarSpreadTime",out var spread)||c.Type!="StaticMeshComponent")return null;
  var vertical=actor.Scalars.TryGetValue("VerticalScaler",out var v)?v:1;var x=Math.Clamp(age/Math.Max(.01,spread),0,1);
  var curve=CurveKeys(actor);var f=curve.Length==0?x:Interpolate(curve,x);var radius=max*f;var meshRadius=Math.Max(1,Math.Max(mesh.Bounds.SizeX,mesh.Bounds.SizeY)/2);var s=Math.Max(1e-3,radius/meshRadius);
  return new(s,s,s*vertical);
 }
 static (double T,double V)[] CurveKeys(NativeVfx.Actor actor)
 {
  if(actor.Curves.ValueKind!=System.Text.Json.JsonValueKind.Object)return [];
  foreach(var curve in actor.Curves.EnumerateObject())
  {
   var keys=NativeVfx.Field(NativeVfx.Field(curve.Value,"FloatCurve"),"Keys");if(keys.ValueKind!=System.Text.Json.JsonValueKind.Array)continue;
   return keys.EnumerateArray().Select(k=>(NativeVfx.Num(k,"Time"),NativeVfx.Num(k,"Value"))).OrderBy(k=>k.Item1).ToArray();
  }
  return [];
 }
 static double Interpolate((double T,double V)[] keys,double x)
 {if(x<=keys[0].T)return keys[0].V;for(var i=1;i<keys.Length;i++)if(x<=keys[i].T){var a=keys[i-1];var b=keys[i];return a.V+(b.V-a.V)*(x-a.T)/Math.Max(1e-9,b.T-a.T);}return keys[^1].V;}
 // ally: the viewer's relation to the effect's owner (TeamColor modules), null when unknown. Sprite and mesh emitters draw at most
 // their required module's MaxDrawCount particles (bUseMaxDrawCount, UE defaults true/500), the longest-lived first: Cascade draws
 // the first entries of its active-particle array, whose order spawn order stands in for (inferred).
 [ThreadStatic] static View activeVfxView;
 static void AddSystem(List<Part> parts,NativeVfx vfx,NativeVfx.ParticleSystemData system,Owner owner,Point3D eye,bool pov,bool? ally=null,bool smoke=false,Func<string?,NativeVfx.MeshData?>? resolveMesh=null)=>AddSystem(parts,vfx,system,owner,pov?View.Pov:activeVfxView with{Eye=eye},pov,ally,smoke,resolveMesh:resolveMesh);
 static void AddSystem(List<Part> parts,NativeVfx vfx,NativeVfx.ParticleSystemData system,Owner owner,View view,bool pov,bool? ally=null,bool smoke=false,Action<string>? omitMaterial=null,Func<string?,NativeVfx.MeshData?>? resolveMesh=null)
 {
  if(Translatable(system) is not { } drawn)return;system=drawn;
  var now=owner.At(owner.Age);var ribbons=new Dictionary<NativeVfx.Emitter,List<(NativeVfx.Particle P,Point3D C,double Scale,Matrix3D Frame)>>();var eye=view.Eye;var beams=new List<(NativeVfx.Particle P,Point3D C,double Scale,Matrix3D Frame)>();var start=parts.Count;void Tag(int from,int order){for(var k=from;k<parts.Count;k++)parts[k]=parts[k] with{Order=order};}
  var live=CameraParticles(vfx,system,owner,ally,now);
  var hidden=Undrawn(live);
  foreach(var raw in live)
  {
   var p=NativeVfx.InAuditContext?AuditFlipbook(vfx,raw):raw;var particleSurface=p.Surface;
   if(particleSurface is null&&omitMaterial is null&&p.Emitter.Kind!="mesh"&&GameLook(vfx,p.Emitter,p.Emitter.Material,ally) is null||hidden.Contains(raw)||killOnDeactivate&&owner.Age>owner.StopAge&&NativeVfx.KillOnDeactivate(p.Emitter))continue;
   var e=p.Emitter;var m=e.LocalSpace?now:owner.At(owner.Age-p.Age);var scale=ScaleOf(m);
   var center=m.Transform(p.Position);if(e.LocalSpace)center+=m.Transform(p.Drift);else center+=p.Drift;
   var game=omitMaterial is null&&e.Kind!="mesh"?GameLook(vfx,e,e.Material,ally):null;
   if(e.Kind!="mesh"&&e.Material=="/Engine/EngineMaterials/DefaultParticle")continue;// the engine's stand-in: this emitter only leads others and has no look of its own
   if(e.Kind=="ribbon"){if(game is null&&NativeVfx.InAuditContext&&vfx.AuditRibbonGradient(e.Material) is not null)continue;if(!ribbons.TryGetValue(e,out var list))ribbons[e]=list=[];list.Add((p,center,scale,m));continue;}
   if(e.Kind=="beam"){if(owner.Target is not null)beams.Add((p,center,scale,m));continue;}
   if(game is not null){if(SpriteFrame(p,m,center,view,scale) is { } frame)parts.Add(GameSprite(game,p,m,frame,now,eye,owner.Source+" / "+system.Path+" / "+e.Name));continue;}
   if(p.A<=.001&&!(e.Kind=="mesh"&&EffectLooks.On)||NativeVfx.InAuditContext&&particleSurface is not null&&(e.Kind!="mesh"&&(UnlaidFlipbook(p)||vfx.AuditGradientOnly(particleSurface.Material) is not null)||vfx.GraphFlipbook(e,particleSurface)||vfx.GraphColour(e)))continue;
   if(e.Kind=="mesh")
   {
    if((resolveMesh is null?vfx.Mesh(e.Mesh):resolveMesh(e.Mesh)) is not { } mesh)continue;
    var td=NativeVfx.Field(e.TypeData,"properties");var overrideMaterial=td.ValueKind==System.Text.Json.JsonValueKind.Object&&td.TryGetProperty("bOverrideMaterial",out var o)&&o.ValueKind==System.Text.Json.JsonValueKind.True;
    // CameraOffset moves mesh particles along the direction to the camera too (UE's mesh transform adds the camera payload offset)
    if(p.CameraOffset!=0&&eye-center is var toCamera&&toCamera.LengthSquared>1e-6){toCamera.Normalize();center+=toCamera*p.CameraOffset;}
    var world=new Matrix3D();world.Scale(new Vector3D(p.Size.X*scale,p.Size.Y*scale,p.Size.Z*scale));world.Append(MeshOrientation(p,m,center,view));world.Translate((Vector3D)center);var meshFrom=parts.Count;
    for(var sectionIndex=0;sectionIndex<mesh.Sections.Length;sectionIndex++)
    {
     var section=mesh.Sections[sectionIndex];
     // material precedence for mesh section i: the emitter's named material override i (NamedMaterialSlots), then the required
     // module material when the mesh type data overrides materials, then the mesh's own slot material
     var named=e.NamedMaterials is { } nm&&section.Slot<nm.Length?nm[section.Slot]:null;
     var slot=section.Slot<mesh.Slots.Length?mesh.Slots[section.Slot]:null;
     if(omitMaterial is null&&GameLook(vfx,e,NativeVfx.MeshMaterialOverride(e,sectionIndex)??named??(overrideMaterial?e.Material:slot??e.Material),ally) is { } own&&(e.Decal||DrawnByGame(vfx,own)))
     {
      if(e.Decal){if(sectionIndex==0)parts.Add(GameMesh(own,MarkBox,p,MarkWorld(world),center,Math.Max(p.Size.X,Math.Max(p.Size.Y,p.Size.Z))*scale*Math.Sqrt(3),now,true,m,eye,owner.Source+" / "+system.Path+" / "+e.Name));continue;}
      parts.Add(GameMesh(own,section,p,world,center,p.Size.X*scale*MeshRadius(mesh),now,false,m,eye,owner.Source+" / "+system.Path+" / "+e.Name));continue;
     }
     if(e.Decal||p.A<=.001||particleSurface is null&&omitMaterial is null)continue;
     NativeVfx.Surface surface;
     if(omitMaterial is not null)
     {
      var choice=RecordedMeshMaterial(e,mesh,sectionIndex,section.Slot);
      if(vfx.SurfaceFor(choice) is not {PinnedTexture:true} pinned)
      {omitMaterial($"{system.Path} / {e.Name} / mesh section {sectionIndex}");continue;}
      surface=pinned;
     }
     else surface=vfx.SurfaceFor(NativeVfx.MeshMaterialOverride(e,Array.IndexOf(mesh.Sections,section)))??
      (named is not null?vfx.SurfaceFor(named)??particleSurface!:overrideMaterial?particleSurface!:vfx.SurfaceFor(slot)??particleSurface!);if(surface is null)continue;
     var mf=TeamFactor(e,surface);if(NativeVfx.InAuditContext){if(vfx.AuditGradientOnly(surface.Material) is not null)continue;surface=AuditPlane(vfx,AuditFresnel(vfx,surface,p),mesh);}
     if(smoke&&DeferredDecal(surface))continue;
     if(smoke&&vfx.SmokeLookFor(named??(overrideMaterial?e.Material:slot??e.Material)) is { } look){AddSmokeMesh(parts,section,world,look,p,surface,center,p.Size.X*scale*MeshRadius(mesh),eye,owner.Source+" / "+system.Path+" / "+e.Name);continue;}
     if(smoke&&vfx.SmokeLayerLeftOut(named??(overrideMaterial?e.Material:slot??e.Material)))continue;
     AddMesh(parts,section,world,surface,p.R*mf.X,p.G*mf.Y,p.B*mf.Z,p.A,owner.Source+" / "+system.Path+" / "+e.Name,eye,pov,"mesh-particle",vfx.Trail(surface.Material) is not null&&p.NamedDynamic is {Length:>0} dynamic?dynamic[0].Value:null);
    }
    Tag(meshFrom,e.Index);continue;
   }
   if(omitMaterial is not null&&(particleSurface is not {PinnedTexture:true}||particleSurface.Material!=RecordedSpriteMaterial(e)))
   {omitMaterial($"{system.Path} / {e.Name}");continue;}
   if(particleSurface is null)continue;
   var tf=TeamFactor(e,particleSurface);if(vfx.GooColour(e) is {LengthSquared:>0} goo)p=p with{R=Math.Max(p.R,goo.X),G=Math.Max(p.G,goo.Y),B=Math.Max(p.B,goo.Z)};
   var emission=new System.Numerics.Vector3((float)(p.R*particleSurface.Emissive*particleSurface.Tint.X*tf.X),(float)(p.G*particleSurface.Emissive*particleSurface.Tint.Y*tf.Y),(float)(p.B*particleSurface.Emissive*particleSurface.Tint.Z*tf.Z));var alpha=(float)Math.Clamp(p.A*particleSurface.Opacity,0,1);
   var quad=Sprite(p,m,center,view,scale);if(quad is null)continue;if(particleSurface.NearFade>0){alpha*=(float)NearFactor(particleSurface,center,eye,p.CameraOffset);if(alpha<=.001)continue;}var spriteSurface=particleSurface.Blend.EndsWith("BLEND_Masked",StringComparison.Ordinal)&&p.Param("Erode") is { } erode?vfx.ErodedSurface(particleSurface,erode):NativeVfx.InAuditContext&&!pov&&omitMaterial is null&&p.Columns*p.Rows==1?vfx.SoftCard(particleSurface):particleSurface;
   parts.Add(new(Native(quad.Value.Vertices),[0,1,2,0,2,3],spriteSurface,emission,alpha,spriteSurface.Additive,false,"sprite",owner.Source+" / "+system.Path+" / "+e.Name,(center-eye).Length){Order=e.Index});
  }
  var head=now.Transform(new Point3D());var active=owner.Age<owner.StopAge;
  foreach(var (e,points) in ribbons){var from=parts.Count;AddRibbon(parts,e,points,active?head:null,eye,omitMaterial is null?GameLook(vfx,e,e.Material,ally):null,now,owner.Source+" / "+system.Path+" / "+e.Name);Tag(from,e.Index);}
  if(owner.Target is { } target)foreach(var (p,c,scale,birth) in beams){var from=parts.Count;AddBeam(parts,p,birth,c,target(owner.Age),scale,eye,omitMaterial is null?GameLook(vfx,p.Emitter,p.Emitter.Material,ally):null,now,owner.Source+" / "+system.Path+" / "+p.Emitter.Name);Tag(from,p.Emitter.Index);}
  if(parts.Count==start)return;double x0=double.MaxValue,y0=x0,z0=x0,x1=double.MinValue,y1=x1,z1=x1;
  for(var k=start;k<parts.Count;k++){var v=parts[k].Vertices;for(var i=0;i+2<v.Length;i+=12){x0=Math.Min(x0,v[i]);x1=Math.Max(x1,v[i]);y0=Math.Min(y0,v[i+1]);y1=Math.Max(y1,v[i+1]);z0=Math.Min(z0,v[i+2]);z1=Math.Max(z1,v[i+2]);}}
  // vertices are in native space (Y flipped), the eye in UE space
  var groupDepth=(new Point3D((x0+x1)/2,-(y0+y1)/2,(z0+z1)/2)-eye).Length;for(var k=start;k<parts.Count;k++)parts[k]=parts[k] with{GroupDepth=groupDepth,Group=start};
 }
 // Beam2 (noise-free, constant taper 1): a camera-facing strip from the emitter's source (the particle position) to the user-set
 // target, tessellated into InterpolationPoints segments; U = distance / TextureTileDistance, V across; width = particle size X.
 static void AddBeam(List<Part> parts,NativeVfx.Particle p,Matrix3D emitter,Point3D source,Point3D target,double scale,Point3D eye,EffectLooks.Look? game,Matrix3D owner,string source2)
 {
  if(game is null&&(p.Surface is null||p.A<=.001))return;var td=NativeVfx.Field(p.Emitter.TypeData,"properties");var n=Math.Clamp((int)NativeVfx.Num(td,"InterpolationPoints",1),1,64);var tile=NativeVfx.Num(td,"TextureTileDistance",0);
  var d=target-source;var length=d.Length;if(length<1e-3)return;var tangent=d/length;var width=p.Size.X*scale;
  if(game is not null)
  {
   var line=new (Point3D C,double W,double R,double G,double B,double A)[n+1];var along=new double[n+1];for(var i=0;i<=n;i++){line[i]=(source+d*(i/(double)n),width,p.R,p.G,p.B,p.A);along[i]=tile>0?length*i/n/tile:i/(double)n;}
   parts.Add(GameTrail(game,p,emitter,line,along,owner,eye,"beam",source2));return;
  }
  var surface=p.Surface!;var alpha=(float)Math.Clamp(p.A*surface.Opacity,0,1);
  var emission=new System.Numerics.Vector3((float)(p.R*surface.Emissive*surface.Tint.X),(float)(p.G*surface.Emissive*surface.Tint.Y),(float)(p.B*surface.Emissive*surface.Tint.Z));
  for(var i=0;i<n;i++)
  {
   var a=source+d*(i/(double)n);var b=source+d*((i+1)/(double)n);var mid=a+(b-a)*.5;var side=Vector3D.CrossProduct(tangent,eye-mid);if(side.LengthSquared<1e-12)continue;side.Normalize();side*=width*.5;
   double U(Point3D q)=>tile>0?(q-source).Length/tile:(q-source).Length/length;var normal=eye-mid;normal.Normalize();var v=new float[48];
   var corners=new[]{(a-side,U(a),0d),(a+side,U(a),1d),(b+side,U(b),1d),(b-side,U(b),0d)};
   for(var k=0;k<4;k++){var (q,uu,vv)=corners[k];var o=k*12;v[o]=(float)q.X;v[o+1]=(float)q.Y;v[o+2]=(float)q.Z;v[o+3]=(float)normal.X;v[o+4]=(float)normal.Y;v[o+5]=(float)normal.Z;v[o+6]=(float)uu;v[o+7]=(float)vv;v[o+8]=(float)uu;v[o+9]=(float)vv;v[o+10]=0;v[o+11]=-1;}
   parts.Add(new(Native(v),[0,1,2,0,2,3],surface,emission,alpha,surface.Additive,false,"beam",source2,(mid-eye).Length));
  }
 }
 // The live particles of sprite and mesh emitters beyond their MaxDrawCount (see AddSystem).
 internal static HashSet<NativeVfx.Particle> Undrawn(IEnumerable<NativeVfx.Particle> live)
 {
  var hidden=new HashSet<NativeVfx.Particle>(ReferenceEqualityComparer.Instance);
  foreach(var g in live.GroupBy(p=>p.Emitter))if(g.Key.Kind!="ribbon"&&NativeVfx.MaxDrawCount(g.Key) is var limit&&g.Count()>limit)foreach(var p in g.OrderByDescending(p=>p.Age).ThenBy(p=>p.Id).Skip(limit))hidden.Add(p);
  return hidden;
 }
 // A mesh particle's rotation (no scale or translation). Not camera facing: the MeshRotation payload (degrees, pitch/yaw/roll) in the
 // emitter frame (the frame at birth for world-space emitters). Camera facing (TypeDataMesh bCameraFacing), by the exported
 // CameraFacingOption: XAxisFacing_* turn the mesh X axis toward the camera with the named local axis (Z, -Z, Y, -Y) as close to
 // world up as it gets (NoUp: the shortest turn of X); LockedAxis_* keep X on the AxisLockOption axis (EPAL_NONE taken as X; emitter
 // axes for local space) and VelocityAligned_* keep X along the particle velocity, each turning the named axis toward the camera
 // (the negative options away from it). "Toward the camera" is toward its position, or against its view direction with
 // bFaceCameraDirectionRatherThanPosition. bApplyParticleRotationAsSpin rolls the mesh about X by the sprite rotation; the MeshRotation
 // roll is kept as a roll about X (as before; whether UE applies it to camera-facing meshes is not established).
 internal static Matrix3D MeshOrientation(NativeVfx.Particle p,Matrix3D emitter,Point3D center,View view)
 {
  var e=p.Emitter;var td=NativeVfx.Field(e.TypeData,"properties");var basis=emitter;basis.OffsetX=basis.OffsetY=basis.OffsetZ=0;
  bool Flag(string name)=>td.ValueKind==System.Text.Json.JsonValueKind.Object&&td.TryGetProperty(name,out var v)&&v.ValueKind==System.Text.Json.JsonValueKind.True;
  if(!Flag("bCameraFacing"))
  {
   // AddSystem already applies ScaleOf(emitter) to particle size. Retain the emitter rotation/relative shape only, as before the coverage merge.
   var scale=ScaleOf(basis);if(scale>1e-9)basis.Scale(new Vector3D(1/scale,1/scale,1/scale));
   var orient=Trs(default,p.MeshRotationDeg,new(1,1,1));orient.Append(basis);return orient;
  }
  var toCamera=Flag("bFaceCameraDirectionRatherThanPosition")?-view.Forward:view.Eye-center;if(toCamera.LengthSquared<1e-12)toCamera=new(1,0,0);toCamera.Normalize();
  var option=NativeVfx.Text(td,"CameraFacingOption")??"XAxisFacing_NoUp";var roll=p.MeshRotationDeg.Z+(Flag("bApplyParticleRotationAsSpin")?p.Rotation*180/Math.PI:0);
  static Vector3D Unit(Vector3D v){v.Normalize();return v;}
  // the component of `toward` perpendicular to x (any perpendicular when they are parallel)
  static Vector3D Across(Vector3D x,Vector3D toward){var c=toward-x*Vector3D.DotProduct(toward,x);if(c.LengthSquared<1e-12)c=Vector3D.CrossProduct(x,Math.Abs(x.Z)<.9?new(0,0,1):new(1,0,0));return Unit(c);}
  Vector3D xAxis;Vector3D aim;
  if(option.Contains("LockedAxis_",StringComparison.Ordinal))
  {
   var lockOption=NativeVfx.Text(td,"AxisLockOption")??"";var sign=lockOption.Contains("NEGATIVE",StringComparison.Ordinal)?-1:1;
   var axis=lockOption.EndsWith("_Y",StringComparison.Ordinal)?new Vector3D(0,1,0):lockOption.EndsWith("_Z",StringComparison.Ordinal)?new Vector3D(0,0,1):new Vector3D(1,0,0);
   xAxis=Unit((e.LocalSpace?basis.Transform(axis):axis)*sign);aim=toCamera;
  }
  else if(option.Contains("VelocityAligned_",StringComparison.Ordinal)){var v=basis.Transform(p.Velocity);xAxis=v.LengthSquared>1e-12?Unit(v):Unit(basis.Transform(new Vector3D(1,0,0)));aim=toCamera;}
  else{xAxis=toCamera;aim=new(0,0,1);}
  Matrix3D facing;
  if(option.EndsWith("XAxisFacing_NoUp",StringComparison.Ordinal))
  {
   // the shortest rotation taking (1,0,0) to the camera direction
   var axis=Vector3D.CrossProduct(new(1,0,0),xAxis);facing=Matrix3D.Identity;
   if(axis.LengthSquared>1e-12)facing.Rotate(new Quaternion(axis,Math.Acos(Math.Clamp(xAxis.X,-1,1))*180/Math.PI));else if(xAxis.X<0)facing.Rotate(new Quaternion(new(0,0,1),180));
  }
  else
  {
   var named=Across(xAxis,aim)*(option.Contains("Negative",StringComparison.Ordinal)?-1:1);var yNamed=option.EndsWith("YUp",StringComparison.Ordinal)||option.EndsWith("YAxisFacing",StringComparison.Ordinal);
   var z=yNamed?Vector3D.CrossProduct(xAxis,named):named;var y=yNamed?named:Vector3D.CrossProduct(z,xAxis);
   facing=new(xAxis.X,xAxis.Y,xAxis.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,0,0,0,1);
  }
  var result=Trs(default,new(0,0,roll),new(1,1,1));result.Append(facing);return result;
 }
 // Ribbon (ParticleModuleTypeDataRibbon): the live trail particles in birth order, joined to the emitter's current position while
 // it is active, as a camera-facing strip. Catmull-Rom tessellation between particles stands in for the native tangent spline;
 // U runs along the trail (TilingDistance), V across it. Colour and opacity interpolate per segment.
 static void AddRibbon(List<Part> parts,NativeVfx.Emitter e,List<(NativeVfx.Particle P,Point3D C,double Scale,Matrix3D Frame)> points,Point3D? head,Point3D eye,EffectLooks.Look? game,Matrix3D owner,string source)
 {
  var ordered=points.OrderByDescending(x=>x.P.Age).ToList();if(head is { } h&&ordered.Count>0)ordered.Add((ordered[^1].P,h,ordered[^1].Scale,ordered[^1].Frame));if(ordered.Count<2)return;
  var tiling=NativeVfx.Num(NativeVfx.Field(e.TypeData,"properties"),"TilingDistance",0);
  var samples=new List<(Point3D C,double W,double R,double G,double B,double A)>();
  Point3D At(int i)=>ordered[Math.Clamp(i,0,ordered.Count-1)].C;
  for(var i=0;i+1<ordered.Count;i++)
  {
   var a=ordered[i];var b=ordered[i+1];var n=(int)Math.Clamp((b.C-a.C).Length/40,1,24);
   for(var k=0;k<n||(i+2==ordered.Count&&k==n);k++)
   {
    var t=k/(double)n;var p0=At(i-1);var p1=a.C;var p2=b.C;var p3=At(i+2);var t2=t*t;var t3=t2*t;
    var c=(Point3D)(((Vector3D)p1*2+((Vector3D)p2-(Vector3D)p0)*t+((Vector3D)p0*2-(Vector3D)p1*5+(Vector3D)p2*4-(Vector3D)p3)*t2+(-(Vector3D)p0+(Vector3D)p1*3-(Vector3D)p2*3+(Vector3D)p3)*t3)*.5);
    double L(double x,double y)=>x+(y-x)*t;
    samples.Add((c,L(a.P.Size.X*a.Scale,b.P.Size.X*b.Scale),L(a.P.R,b.P.R),L(a.P.G,b.P.G),L(a.P.B,b.P.B),L(a.P.A,b.P.A)));
   }
  }
  var distance=0.0;var previous=samples[0].C;var u=new double[samples.Count];for(var i=0;i<samples.Count;i++){distance+=(samples[i].C-previous).Length;previous=samples[i].C;u[i]=tiling>0?distance/tiling:i/(double)Math.Max(1,samples.Count-1);}
  if(game is not null){parts.Add(GameTrail(game,ordered[^1].P,ordered[^1].Frame,[..samples],u,owner,eye,"ribbon",source));return;}
  if(ordered[0].P.Surface is not { } surface)return;var tf=TeamFactor(e,surface);
  Vector3D Side(int i){var tangent=samples[Math.Min(i+1,samples.Count-1)].C-samples[Math.Max(i-1,0)].C;var side=Vector3D.CrossProduct(tangent,eye-samples[i].C);if(side.LengthSquared<1e-12)return default;side.Normalize();return side*(samples[i].W*.5);}
  for(var i=0;i+1<samples.Count;i++)
  {
   var a=samples[i];var b=samples[i+1];var sa=Side(i);var sb=Side(i+1);var alpha=(float)Math.Clamp((a.A+b.A)*.5*surface.Opacity,0,1);if(alpha<=.001)continue;
   var corners=new[]{(a.C-sa,u[i],0d),(a.C+sa,u[i],1d),(b.C+sb,u[i+1],1d),(b.C-sb,u[i+1],0d)};var normal=eye-a.C;if(normal.LengthSquared>1e-12)normal.Normalize();var v=new float[48];
   for(var k=0;k<4;k++){var (q,uu,vv)=corners[k];var o=k*12;v[o]=(float)q.X;v[o+1]=(float)q.Y;v[o+2]=(float)q.Z;v[o+3]=(float)normal.X;v[o+4]=(float)normal.Y;v[o+5]=(float)normal.Z;v[o+6]=(float)uu;v[o+7]=(float)vv;v[o+8]=(float)uu;v[o+9]=(float)vv;v[o+10]=0;v[o+11]=-1;}
   var emission=new System.Numerics.Vector3((float)((a.R+b.R)*.5*surface.Emissive*surface.Tint.X*tf.X),(float)((a.G+b.G)*.5*surface.Emissive*surface.Tint.Y*tf.Y),(float)((a.B+b.B)*.5*surface.Emissive*surface.Tint.Z*tf.Z));
   parts.Add(new(Native(v),[0,1,2,0,2,3],surface,emission,alpha,surface.Additive,false,"ribbon",source,(a.C-eye).Length));
  }
 }
 // A sprite quad spanned from the exported screen-alignment setting. Tangents by alignment:
 // PSA_Square/PSA_Rectangle use the camera's own right and up (view-plane facing); PSA_FacingCameraPosition turns toward the camera
 // position with world Z up; PSA_Velocity spans (direction to camera x velocity, velocity) with the velocity unprojected (`emitter` is the frame of the particle's birth for world-space emitters, which its velocity is kept in); axis locks
 // replace the camera axes with fixed emitter axes (EPAL_X: Y right, Z up; EPAL_Y: X, Z; EPAL_Z: X, Y; the negative locks negate
 // both) or, EPAL_ROTATE_*, take the axis as right and turn about it. The sprite rotation turns right toward screen-down (UE's sign).
 // Corners are pivot-relative (Particle.PivotU/V, the UV point at the particle), CameraOffset moves the particle along the direction to
 // the camera, PSA_Square/PSA_FacingCameraPosition use SizeX for both sides.
 internal readonly record struct SpritePlace(Point3D Center,Vector3D U,Vector3D V,double Width,double Height);
 static SpritePlace? SpriteFrame(NativeVfx.Particle p,Matrix3D emitter,Point3D center,View view,double scale)
 {
  var toCamera=view.Eye-center;if(toCamera.LengthSquared<1e-6)return null;toCamera.Normalize();if(p.CameraOffset!=0)center+=toCamera*p.CameraOffset;
  Vector3D right,up;var axisLock=p.AxisLock;
  Vector3D Axis(Vector3D a){if(!p.Emitter.LocalSpace)return a;var v=emitter.Transform(a);v.Normalize();return v;}
  bool Lock(string axis)=>axisLock.EndsWith("EPAL_"+axis,StringComparison.Ordinal);
  if(Lock("X")){right=Axis(new(0,1,0));up=Axis(new(0,0,1));}
  else if(Lock("Y")){right=Axis(new(1,0,0));up=Axis(new(0,0,1));}
  else if(Lock("Z")){right=Axis(new(1,0,0));up=Axis(new(0,1,0));}
  else if(Lock("NEGATIVE_X")){right=Axis(new(0,-1,0));up=Axis(new(0,0,-1));}
  else if(Lock("NEGATIVE_Y")){right=Axis(new(-1,0,0));up=Axis(new(0,0,-1));}
  else if(Lock("NEGATIVE_Z")){right=Axis(new(-1,0,0));up=Axis(new(0,-1,0));}
  else if(axisLock.Contains("ROTATE_",StringComparison.Ordinal))
  {right=axisLock.EndsWith("_X",StringComparison.Ordinal)?Axis(new(1,0,0)):axisLock.EndsWith("_Y",StringComparison.Ordinal)?Axis(new(0,1,0)):Axis(new(0,0,1));up=Vector3D.CrossProduct(right,toCamera);if(up.LengthSquared<1e-9)return null;up.Normalize();}
  else if(p.Alignment.EndsWith("PSA_Velocity",StringComparison.Ordinal))
  {var velocity=emitter.Transform(p.Velocity);if(velocity.LengthSquared<1e-9)return null;velocity.Normalize();right=Vector3D.CrossProduct(toCamera,velocity);if(right.LengthSquared<1e-9)return null;right.Normalize();up=velocity;}
  else if(p.Alignment.EndsWith("PSA_FacingCameraPosition",StringComparison.Ordinal))
  {right=Vector3D.CrossProduct(toCamera,new(0,0,1));if(right.LengthSquared<1e-9)right=view.Right;right.Normalize();up=Vector3D.CrossProduct(right,toCamera);up.Normalize();}
  else{right=view.Right;up=view.Up;}
  var c=Math.Cos(p.Rotation);var s=Math.Sin(p.Rotation);var u=right*c-up*s;var v=up*c+right*s;
  var width=p.Size.X*scale;var height=(p.Alignment.EndsWith("PSA_Square",StringComparison.Ordinal)||p.Alignment.EndsWith("PSA_FacingCameraPosition",StringComparison.Ordinal)?p.Size.X:p.Size.Y)*scale;return new(center,u,v,width,height);
 }
 internal static (float[] Vertices,int Unused)? Sprite(NativeVfx.Particle p,Matrix3D emitter,Point3D center,View view,double scale)
 {
  if(SpriteFrame(p,emitter,center,view,scale) is not { } place)return null;(center,var u,var v,var width,var height)=place;var normal=Vector3D.CrossProduct(v,u);if(normal.LengthSquared>1e-12)normal.Normalize();
  var vertices=new float[48];var corners=new[]{(0d,0d),(1d,0d),(1d,1d),(0d,1d)};
  // UV flips mirror the texture coordinates within the sub-image; the quad corners stay put (as UE's sprite vertex factory)
  (double U,double V) Uv(double x,double y,int image)=>(((p.FlipU?1-x:x)+image%p.Columns)/p.Columns,((p.FlipV?1-y:y)+image/p.Columns)/p.Rows);
  for(var i=0;i<4;i++)
  {
   var (x,y)=corners[i];var q=center+u*((x-p.PivotU)*width)+v*((p.PivotV-y)*height);var uv=Uv(x,y,p.Frame);var uv2=Uv(x,y,p.Next);var k=i*12;
   vertices[k]=(float)q.X;vertices[k+1]=(float)q.Y;vertices[k+2]=(float)q.Z;vertices[k+3]=(float)normal.X;vertices[k+4]=(float)normal.Y;vertices[k+5]=(float)normal.Z;vertices[k+6]=(float)uv.U;vertices[k+7]=(float)uv.V;vertices[k+8]=(float)uv2.U;vertices[k+9]=(float)uv2.V;vertices[k+10]=(float)p.FrameBlend;vertices[k+11]=-1;
  }
  return(vertices,0);
 }
 // Mesh vertex colour (unlit native parts whose material switches it on, and only when the mesh has a colour stream): colour into
 // slots 8..10, opacity as -1-alpha into slot 11. Mesh parts never use the sub-UV slots. The particle colour still multiplies the
 // emission of mesh particles (inferred: whether the switch replaces or multiplies ParticleColor is not exported; every affected
 // emitter in the bundle has constant colour 1). Lit parts keep (u,v,0,-1): no bundled lit material sets the switches.
 // scroll: a stamp-scroll material's AlphaScrollV/U (dynamic parameter 0), carried in vertex slot 10 (unused by mesh parts otherwise).
 internal static void AddMesh(List<Part> parts,NativeVfx.MeshSection section,Matrix3D world,NativeVfx.Surface surface,double r,double g,double b,double a,string source,Point3D eye,bool pov,string kind,double? scroll=null)
 {
  var n=section.Positions.Length;var lit=surface.Opaque&&!surface.Unlit;var vc=!lit&&(surface.VertexColor||surface.VertexAlpha)?section.Colors:null;
  // audit rim opacity (Surface.RimPower/RimMultiply): per-vertex alpha from the view angle, through the vertex-colour slots
  var rim=!lit&&surface.RimMultiply>0;
  var meshKey=new CameraMeshKey(section,world,surface,scroll);float[] v;Vector3D centroid;
  if(!rim&&TryCameraMesh(meshKey,out var cached)){v=cached.Vertices;centroid=cached.Centroid;}
  else
  {
   v=new float[n*12];centroid=new();var normalMatrix=world;normalMatrix.OffsetX=normalMatrix.OffsetY=normalMatrix.OffsetZ=0;if(normalMatrix.HasInverse){normalMatrix.Invert();normalMatrix=Transpose(normalMatrix);}
   for(var i=0;i<n;i++)
   {
    var p=world.Transform(section.Positions[i]);var nn=normalMatrix.Transform(section.Normals[i]);if(nn.LengthSquared>1e-12)nn.Normalize();var k=i*12;centroid+=(Vector3D)p;
    v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)nn.X;v[k+4]=(float)nn.Y;v[k+5]=(float)nn.Z;v[k+6]=(float)section.Uvs[i].X;v[k+7]=(float)section.Uvs[i].Y;
    if(rim){var view=eye-p;if(view.LengthSquared>1e-12)view.Normalize();var ra=Math.Clamp(surface.RimMultiply*Math.Pow(1-Math.Min(1,Math.Abs(Vector3D.DotProduct(nn,view))),surface.RimPower),0,1);v[k+8]=vc is not null&&surface.VertexColor?vc[i].X:1;v[k+9]=vc is not null&&surface.VertexColor?vc[i].Y:1;v[k+10]=vc is not null&&surface.VertexColor?vc[i].Z:1;v[k+11]=(float)(-1-ra*(vc is not null&&surface.VertexAlpha?vc[i].W:1));}
    else if(vc is not null){v[k+8]=surface.VertexColor?vc[i].X:1;v[k+9]=surface.VertexColor?vc[i].Y:1;v[k+10]=surface.VertexColor?vc[i].Z:1;v[k+11]=-1-(surface.VertexAlpha?vc[i].W:1);}
    else{v[k+8]=(float)section.Uvs[i].X;v[k+9]=(float)section.Uvs[i].Y;v[k+10]=(float)(scroll??0);v[k+11]=-1;}
   }
   if(n>0)centroid/=n;
   Native(v);if(!rim)KeepCameraMesh(meshKey,v,centroid);
  }
  var emission=new System.Numerics.Vector3((float)(r*surface.Emissive*surface.Tint.X),(float)(g*surface.Emissive*surface.Tint.Y),(float)(b*surface.Emissive*surface.Tint.Z));
  parts.Add(new(v,section.Indices,surface,emission,(float)Math.Clamp(a*surface.Opacity,0,1),surface.Additive,lit,kind,source,lit?-1:((Point3D)centroid-eye).Length,vc is not null||rim){ParticleColor=new((float)r,(float)g,(float)b)});
 }
 static Matrix3D Transpose(Matrix3D m)=>new(m.M11,m.M21,m.M31,0,m.M12,m.M22,m.M32,0,m.M13,m.M23,m.M33,0,0,0,0,1);
 // UE (x,y,z) -> app native (x,-y,z) for positions and normals; winding is preserved by the caller's facing-independent draw.
 static float[] Native(float[] v){for(var k=0;k<v.Length;k+=12){v[k+1]=-v[k+1];v[k+4]=-v[k+4];}return v;}
}
