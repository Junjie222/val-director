using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Abilities that run along a line through the map: a crack in the ground (Breach, Deadlock's sensor, the start of Iso's contract), a row of zones
// that go off one after the other (Breach's and Fade's ultimates) and Waylay's beam. The start, the direction and the time are recorded; the
// length, the steps, the delays and the effects are the class's own. Its script places the effects, so the exact spot of each one, the wall they
// climb and the way a wall effect is turned are a best guess, found with the loaded map.
internal static partial class NativeVfxScene
{
 internal enum LineKind{Crack,Zones,Beam}
 // Places count from the actor along its direction, in cm. Drop: how far above and below the actor its area reaches.
 internal sealed record LineLayout(LineKind Kind,double From,double To,double Step,double Up,double Down);
 internal readonly record struct LineSpot(double Along,double From,double Until,string Template,bool Wall);
 const double CrackLiftCm=60,LineFloorLiftCm=2;
 static bool HasTemplate(NativeVfx.Actor a,string name)=>a.Templates.ContainsKey(name);
 // The jets of a row of zones: which class default holds them.
 static string? JetTemplate(NativeVfx.Actor a)=>a.Templates.Keys.Where(k=>k.EndsWith("JetEmitter",StringComparison.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault();
 internal static LineLayout? LineOf(NativeVfx.Actor actor)
 {
  static string Plain(string name)=>name.Replace("_GEN_VARIABLE","",StringComparison.Ordinal);
  if(HasTemplate(actor,"FloorEmitterErupt"))
  {
   var step=PatchScalar(actor,"FloorDecalStep",300);
   if(actor.Components.FirstOrDefault(c=>Plain(c.Name)=="LineCollision") is { } line&&line.Scale.X>0)return new(LineKind.Crack,Math.Max(0,line.Location.X-line.Scale.X*50),line.Location.X+line.Scale.X*50,step,line.Scale.Z*50,line.Scale.Z*50);
   return actor.Other.FirstOrDefault(c=>c.Box is not null&&Plain(c.Name)=="CollisionArea")?.Box is { } box&&box.Half.X>0?new(LineKind.Crack,Math.Max(0,box.Middle.X-box.Half.X),box.Middle.X+box.Half.X,step,box.Half.Z,box.Half.Z):null;
  }
  if(JetTemplate(actor) is not null)
  {
   var zones=actor.Components.Where(c=>Plain(c.Name) is var n&&n.StartsWith("Zone",StringComparison.Ordinal)&&int.TryParse(n.AsSpan(4),out _)).OrderBy(c=>c.Location.X).ToArray();
   return zones.Length>1?new(LineKind.Zones,zones[0].Location.X,zones[^1].Location.X,(zones[^1].Location.X-zones[0].Location.X)/(zones.Length-1),zones[0].Scale.Z*50,zones[0].Scale.Z*50):null;
  }
  return HasTemplate(actor,"FloatingParticleAlly")&&HasTemplate(actor,"DustParticleAlly")?new(LineKind.Beam,0,0,1,1250,1250):null;
 }
 // Every effect along the line with the time it starts and stops, in seconds after the actor.
 internal static IEnumerable<LineSpot> LineSpots(NativeVfx.Actor actor,LineLayout line,double life)
 {
  var delay=Math.Max(0,actor.Scalars.GetValueOrDefault("InitialDelay"));
  if(line.Kind==LineKind.Beam){var on=PatchScalar(actor,"ActivationDelay",1);yield return new(0,0,life,"FloatingParticle",false);yield return new(0,on,life,"DustParticle",false);yield break;}
  if(line.Kind==LineKind.Zones)
  {
   var wait=PatchScalar(actor,"DelayBetweenZones",.3);var jet=JetTemplate(actor)!;var n=(int)Math.Round((line.To-line.From)/line.Step)+1;
   for(var i=0;i<n;i++)
   {
    var at=delay+(i+1)*wait;if(HasTemplate(actor,"UltTelegraph"))yield return new(line.From+i*line.Step,at-wait,at,"UltTelegraph",false);yield return new(line.From+i*line.Step,at,life,jet,false);
   }
   yield break;
  }
  var speed=PatchScalar(actor,"FissureMoveSpeed",0);var steps=Math.Clamp((int)Math.Floor((line.To-line.From)/line.Step+1e-6),1,200);
  for(var i=0;i<steps;i++)
  {
   var along=line.From+(i+.5)*line.Step;var late=speed>0?(along-line.From)/speed:0;
   foreach(var wall in new[]{false,true}){var what=wall?"WallEmitter":"FloorEmitter";yield return new(along,late,delay+late,what+"Telegraph",wall);yield return new(along,delay+late,life,what+"Erupt",wall);}
  }
 }
 static NativeVfx.ParticleSystemData? LineSystem(NativeVfx vfx,NativeVfx.Actor actor,string template,bool? ally)
 {
  string[] names=template is "FloatingParticle" or "DustParticle"?ally==false?[template+"Enemy",template+"Ally"]:[template+"Ally"]:ally==false?[template+"Foe",template]:[template];
  foreach(var name in names)if(actor.Templates.TryGetValue(name,out var path)&&vfx.System(path) is { } system)return system;return null;
 }
 internal static bool DrawsLine(NativeVfx vfx,NativeVfx.Actor actor)=>LineOf(actor) is { } line&&LineSpots(actor,line,10).Any(s=>!s.Template.EndsWith("Telegraph",StringComparison.Ordinal)&&LineSystem(vfx,actor,s.Template,true) is not null);
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AbilityData.Object,Tuple<WorldRays?,Dictionary<(double,bool),Matrix3D?>>> linePlaces=new();
 // The floor below a point of the line, or the wall that stands in the way of the next step. A floor effect lies flat along the line, a wall
 // effect looks out of its wall. Null: there is nothing there to put it on.
 internal static Matrix3D? LinePlace(WorldRays? rays,Point3D start,double yaw,LineLayout line,double along,bool wall)
 {
  double c=Math.Cos(yaw*Math.PI/180),s=Math.Sin(yaw*Math.PI/180);var over=start+new Vector3D(c*along,s*along,CrackLiftCm);
  if(!wall)
  {
   if(rays is null)return Trs((Vector3D)(over-new Vector3D(0,0,CrackLiftCm)),new(0,yaw,0),new(1,1,1));
   if(rays.Wall(new(over.X,-over.Y,over.Z),new(0,0,-1),line.Down+CrackLiftCm) is not { } floor)return null;return Trs(new(over.X,over.Y,over.Z-floor.Distance+LineFloorLiftCm),new(0,yaw,0),new(1,1,1));
  }
  var from=over-new Vector3D(c*line.Step/2,s*line.Step/2,0);
  if(rays?.Wall(new(from.X,-from.Y,from.Z),new(c,-s,0),line.Step) is not { } hit||Math.Abs(hit.Normal.Z)>.5)return null;var normal=new Vector3D(hit.Normal.X,-hit.Normal.Y,hit.Normal.Z);
  return Trs((Vector3D)from+new Vector3D(c,s,0)*hit.Distance+normal*LineFloorLiftCm,Rotator(normal),new(1,1,1));
 }
 static void AddLine(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,LineLayout line,AbilityData.Object o,double age,double stop,bool? ally,Point3D eye,ICollection<string>? notes)
 {
  var rays=WorldRays.Current;var start=Ue(o.LocationCm);var known=linePlaces.TryGetValue(o,out var held)&&ReferenceEquals(held.Item1,rays)?held.Item2:null;
  if(known is null){known=[];linePlaces.AddOrUpdate(o,Tuple.Create(rays,known));}
  notes?.Add($"{o.ClassPath} #{o.ActorGuid}: recorded start and direction; the spots along the line inferred from the class and the map");var number=0;
  foreach(var spot in LineSpots(actor,line,stop))
  {
   number++;if(age<spot.From||age>=spot.Until+TailMs/1000d||LineSystem(vfx,actor,spot.Template,ally) is not { } system)continue;
   Matrix3D? place;lock(known)if(!known.TryGetValue((spot.Along,spot.Wall),out place))known[(spot.Along,spot.Wall)]=place=LinePlace(rays,start,o.YawDeg,line,spot.Along,spot.Wall);
   if(place is not { } at)continue;AddSystem(parts,vfx,system,new(_=>at,age-spot.From,Math.Max(0,spot.Until-spot.From),unchecked(o.ActorGuid*7919+number),o.ClassPath+" / "+spot.Template,fixedTransform:true),eye,false,ally);
  }
 }
}
