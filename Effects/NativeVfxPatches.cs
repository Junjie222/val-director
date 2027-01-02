using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Abilities that cover the ground (fire, slow, net, wire): where they lie and when is recorded (GroundPatches); the ground's own material and the
// small effect on every tile are the class's, drawn with the game's shaders. How far a tile's picture reaches over its edge, how fast the patch
// grows and which tiles carry the small effect follow the class's settings and are a best guess.
internal static partial class NativeVfxScene
{
 // Above the recorded floor, so the ground drawn there does not cover it.
 const double PatchLiftCm=3,PatchDepthCm=40;
 // The size of a mark on the ground is counted from its middle to its side: Brimstone's strike reaches 9 m and its mark says 9.9, Viper's wall has a
 // mark of 150 every 300.
 internal const double MarkSides=2;
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NativeVfx.Emitter,NativeVfx.ParticleSystemData> patchEmitters=new();
 internal static bool PatchEmitter(NativeVfx.Emitter e)=>NativeVfx.Text(e.TypeData,"type")=="ParticleModuleTypeDataPatch";
 // The class's effect for one side; an unknown side takes the friendly one, as everywhere else.
 static NativeVfx.ParticleSystemData? PatchSystem(NativeVfx vfx,NativeVfx.Actor actor,string what,bool? ally)=>
  actor.Templates.TryGetValue((ally==false?"Enemy":"Friendly")+what,out var path)&&vfx.System(path) is { } own?own:actor.Templates.TryGetValue("Friendly"+what,out path)?vfx.System(path):null;
 internal static bool DrawsGround(NativeVfx vfx,NativeVfx.Actor actor)=>EffectLooks.On&&PatchSystem(vfx,actor,"DecalEffectTemplate",true)?.Emitters.Any(e=>PatchEmitter(e)&&vfx.LookFor(e.Material,EffectLooks.Way.Mesh) is {Open.Count:>0})==true;
 // A class whose script starts one whole effect on every cell of its grid (Sage's slow) instead of filling in tiles; one name for each side.
 // Viper's pit names several (its edge as it comes, stands and goes), which do not belong on every cell.
 internal static NativeVfx.ParticleSystemData? CellSystem(NativeVfx vfx,NativeVfx.Actor actor,bool? ally)=>actor.Templates.Count>0||!actor.Scalars.ContainsKey("CellSize")||actor.ScriptParticles.Count(p=>!IsFoe(p))!=1?null:
  vfx.System(actor.ScriptParticles.FirstOrDefault(p=>IsFoe(p)==(ally==false))??actor.ScriptParticles[0]);
 static double PatchScalar(NativeVfx.Actor actor,string name,double other)=>actor.Scalars.TryGetValue(name,out var v)&&double.IsFinite(v)&&v>0?v:other;
 // When the patch reaches a tile: the class's delay, then its speed over the way the tile is away from the middle.
 internal static double PatchReaches(NativeVfx.Actor actor,GroundPatch patch,GroundTile tile)=>
  Math.Max((tile.TimeMs-patch.StartMs)/1000d,actor.Scalars.GetValueOrDefault("SpreadDelay")+Math.Max(0,tile.Steps-1)*patch.TileCm/PatchScalar(actor,"SpreadSpeed",600));
 static void AddGroundPatch(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,GroundPatch patch,AbilityData.Object o,double t,bool? ally,Point3D eye,ICollection<string>? notes)
 {
  var age=(t-patch.StartMs)/1000d;var stop=(patch.EndMs-patch.StartMs)/1000d;if(age<0||patch.Tiles.Length==0)return;
  var there=patch.Tiles.Where(x=>PatchReaches(actor,patch,x)<=age).ToArray();if(there.Length==0)return;
  notes?.Add($"{o.ClassPath} #{o.ActorGuid}: {there.Length} of {patch.Tiles.Length} recorded ground tiles; growth and tile edges inferred from the class");
  if(EffectLooks.On&&age<stop&&PatchSystem(vfx,actor,"DecalEffectTemplate",ally) is { } ground)
  {
   var radius=PatchScalar(actor,"ClampedRadius",450)*PatchScalar(actor,"DecalRadiusMultiplier",1);
   foreach(var e in ground.Emitters)
   {
    if(!PatchEmitter(e)||(vfx.LookFor(e.Material,EffectLooks.Way.Mesh) is { } plain?ally is { } side&&plain.Variants.Count>0&&NativeVfx.TeamModule(e) is { } team&&(side?team.Ally:team.Enemy) is var c?plain.Tinted(team.Parameter,c.X,c.Y,c.Z):plain:null) is not {Open.Count:>0} look)continue;
    // The game's code places this particle's mesh; its numbers over time are the emitter's own.
    var one=patchEmitters.GetValue(e,x=>new(ground.Path,[x with{Kind="sprite"}],0));
    foreach(var p in vfx.Evaluate(one,age,o.ActorGuid,stop,ally:ally).Take(4))
    {
     // A class that gives it no size (Vyse) shows no picture there, only what stands on the tiles.
     var size=Math.Max(p.Size.Y,p.Size.Z)*MarkSides;if(size<=1)continue;var m=patch.Middle;var reach=radius+size;var values=look.With([m.X,m.Y,m.Z,radius],p.Dynamic??[]);
     if(look.Ground)
     {
      var box=PatchBox(there,(p.Size.X>1?p.Size.X:PatchDepthCm)*MarkSides,size);var owner=new Matrix3D(1,0,0,0,0,1,0,0,0,0,1,0,m.X,m.Y,m.Z,1);
      foreach(var place in box)parts.Add(Placed(new(look,EffectLooks.Way.Mesh,MarkBox,null,null,ParticleNumbers(p,place,Matrix3D.Identity,m,radius,size,size),owner,reach,true){Values=values},m,reach,eye,"ground",o.ClassPath+" / "+ground.Path+" / "+e.Name) with{Order=e.Index-1000});
      continue;
     }
     var (corners,triangles)=PatchCorners(there,size);
     parts.Add(Placed(new(look,EffectLooks.Way.Mesh,null,corners,triangles,ParticleNumbers(p,Matrix3D.Identity,Matrix3D.Identity,m,radius,size,size),new(1,0,0,0,0,1,0,0,0,0,1,0,m.X,m.Y,m.Z,1),reach,false){Values=values},m,reach,eye,"ground",o.ClassPath+" / "+ground.Path+" / "+e.Name) with{Order=e.Index-1000});
    }
   }
  }
  if(patch.Cells)
  {
   if(IsSlowIceField(actor.Path)&&age<stop)AddSlowIceOverlay(parts,actor,patch,o,there,age,stop,eye);
   if(CellSystem(vfx,actor,ally) is not { } whole)return;var ends=patch.FadeMs is { } fades?(fades-patch.StartMs)/1000d:stop;
   foreach(var tile in there){var from=PatchReaches(actor,patch,tile);if(from>=ends)continue;var at=CellPlace(tile);AddSystem(parts,vfx,whole,new(_=>at,age-from,ends-from,unchecked(o.ActorGuid*397+Array.IndexOf(patch.Tiles,tile)),o.ClassPath,fixedTransform:true),eye,false,ally);}
   return;
  }
  if(PatchSystem(vfx,actor,"PatchEffectTemplate",ally) is not { } small)return;
  var fade=(patch.FadeMs is { } f?(f-patch.StartMs)/1000d:actor.Scalars.TryGetValue("FireActiveDuration",out var burns)&&burns>0?Math.Min(stop,burns):stop);var share=Math.Clamp(PatchScalar(actor,"PatchVFXDensityMultiple",1)*PatchScalar(actor,"Percent Particle Locations to Spawn Particle",.5),0,1);
  double near=actor.Scalars.GetValueOrDefault("Random Particle Position Offset Distance Min"),far=Math.Max(near,actor.Scalars.GetValueOrDefault("Random Particle Position Offset Distance Max"));
  for(var i=0;i<patch.Tiles.Length;i++)
  {
   var tile=patch.Tiles[i];var from=PatchReaches(actor,patch,tile);if(from>age||from>=fade)continue;var seed=unchecked(o.ActorGuid*397+i);var chance=new Random(seed);if(chance.NextDouble()>=share)continue;
   var way=chance.NextDouble()*2*Math.PI;var off=near+(far-near)*chance.NextDouble();double x=tile.Middle.X+Math.Cos(way)*off,y=tile.Middle.Y+Math.Sin(way)*off;var at=new Matrix3D(1,0,0,0,0,1,0,0,0,0,1,0,x,y,tile.HeightAt(x,y),1);
   AddSystem(parts,vfx,small,new(_=>at,age-from,fade-from,seed,o.ClassPath,fixedTransform:true),eye,false,ally);
  }
 }
 // On the middle of the cell, leaning with its floor.
 internal static Matrix3D CellPlace(GroundTile tile)
 {
  var x=new Vector3D(1,0,tile.SlopeX);x.Normalize();var up=new Vector3D(-tile.SlopeX,-tile.SlopeY,1);up.Normalize();var y=Vector3D.CrossProduct(up,x);
  return new(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,up.X,up.Y,up.Z,0,tile.Middle.X,tile.Middle.Y,tile.Middle.Z,1);
 }
 // The unit box of a mark on the ground, its sides turned as the game's own box.
 internal static readonly NativeVfx.MeshSection MarkBox=new([..Enumerable.Range(0,8).Select(i=>new Point3D((i&1)-.5,(i>>1&1)-.5,(i>>2&1)-.5))],[..Enumerable.Range(0,8).Select(_=>new Vector3D(0,0,1))],[..Enumerable.Range(0,8).Select(i=>new System.Windows.Point(i&1,i>>1&1))],
  [0,2,6,0,6,4,1,5,7,1,7,3,0,4,5,0,5,1,2,3,7,2,7,6,0,1,3,0,3,2,4,6,7,4,7,5],0){Tangents=[..Enumerable.Repeat(new System.Numerics.Vector4(1,0,0,1),8)]};
 // One box per tile, its X axis into the ground, its picture over Z and Y as wide as the emitter's particle.
 internal static Matrix3D[] PatchBox(IReadOnlyList<GroundTile> tiles,double deep,double size)=>[..tiles.Select(tile=>
 {
  var z=new Vector3D(1,0,tile.SlopeX);z.Normalize();var up=new Vector3D(-tile.SlopeX,-tile.SlopeY,1);up.Normalize();var x=-up*deep;var y=Vector3D.CrossProduct(up,z)*size;z*=size;
  return new Matrix3D(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,tile.Middle.X,tile.Middle.Y,tile.Middle.Z,1);
 })];
 // One square per tile, lying on it, with the picture once over each square: its soft round edge joins the squares. Turned as a sprite is.
 internal static (float[] Corners,int[] Triangles) PatchCorners(IReadOnlyList<GroundTile> tiles,double size)
 {
  const int F=EffectLooks.CornerFloats;var corners=new float[tiles.Count*4*F];var triangles=new int[tiles.Count*6];
  for(var i=0;i<tiles.Count;i++)
  {
   var tile=tiles[i];var tangent=new Vector3D(1,0,tile.SlopeX);tangent.Normalize();var normal=new Vector3D(-tile.SlopeX,-tile.SlopeY,1);normal.Normalize();
   for(var k=0;k<4;k++)
   {
    double u=k is 1 or 2?1:0,v=k>=2?1:0,x=tile.Middle.X+(u-.5)*size,y=tile.Middle.Y+(v-.5)*size;var at=(i*4+k)*F;
    double[] row=[x,y,tile.HeightAt(x,y)+PatchLiftCm,tangent.X,tangent.Y,tangent.Z,normal.X,normal.Y,normal.Z,1,u,v,u,v,1,1,1,1,u,v,u,v];for(var j=0;j<F;j++)corners[at+j]=(float)row[j];
   }
   int a=i*4;int[] two=[a,a+1,a+2,a,a+2,a+3];two.CopyTo(triangles,i*6);
  }
  return(corners,triangles);
 }
 static bool IsSlowIceField(string classPath)=>classPath.Contains("/Thorne/",StringComparison.OrdinalIgnoreCase);
 // Procedural faceted crystalline frost surface for Sage's slow field cells (BGRA, 64x64, unlit translucent with vertex color/alpha).
 static readonly Lazy<NativeVfx.Surface> slowIceSurface=new(()=>
 {
  const int N=64;var bgra=new byte[N*N*4];
  for(var y=0;y<N;y++)
  for(var x=0;x<N;x++)
  {
   var u=(x+.5)/N*2-1;var v=(y+.5)/N*2-1;var r=Math.Sqrt(u*u+v*v);var a=Math.Atan2(v,u);
   // Octagonal crystal perimeter + crisp internal facets and frost rim.
   var sector=((a+Math.PI)%(Math.PI/4))/(Math.PI/4);
   var edgeDist=Math.Cos((sector-.5)*(Math.PI/4));
   var hexR=r*edgeDist;
   var spoke=Math.Pow(1-Math.Min(1,Math.Abs(sector-.5)*2),6);
   var innerFacet=Math.Exp(-Math.Pow((hexR-.46)/.07,2))*.55;
   var rim=Math.Exp(-Math.Pow((hexR-.84)/.09,2));
   var shimmer=.5+.5*Math.Sin(u*11.3+v*7.1)*Math.Cos(u*6.7-v*13.1);
   var highlight=Math.Clamp(spoke*.35+innerFacet+rim*.85+shimmer*.14,0,1);
   var cover=hexR>=.96?0:hexR<=.78?.68+highlight*.24:Math.Clamp((.96-hexR)/.18,0,1)*(.72+highlight*.28);
   var k=(y*N+x)*4;
   bgra[k]=(byte)Math.Clamp((int)Math.Round(250+highlight*5),0,255);     // B
   bgra[k+1]=(byte)Math.Clamp((int)Math.Round(226+highlight*27),0,255);  // G
   bgra[k+2]=(byte)Math.Clamp((int)Math.Round(168+highlight*78),0,255);  // R
   bgra[k+3]=(byte)Math.Clamp((int)Math.Round(cover*225),0,255);         // A
  }
  return new("sage_slow_ice_overlay","/Game/Characters/Thorne/S0/Ability_4/SlowIceOverlay","BLEND_Translucent","MSM_Unlit",N,N,bgra,1,1,new(1,1,1),false,"",VertexColor:true,VertexAlpha:true);
 });
 // Crisp translucent faceted ice polygons over each reached cell of Sage's slow field, leaning with the recorded floor slope.
 static void AddSlowIceOverlay(List<Part> parts,NativeVfx.Actor actor,GroundPatch patch,AbilityData.Object o,GroundTile[] reached,double age,double stop,Point3D eye)
 {
  const int Sides=8,VertsPerCell=Sides+1,TrisPerCell=Sides;
  var ends=patch.FadeMs is { } fades?(fades-patch.StartMs)/1000d:stop;
  var dissipate=Math.Max(.25,stop-ends);
  var fadeOut=age<=ends?1:Math.Clamp((stop-age)/dissipate,0,1);
  if(fadeOut<=.002)return;
  var vertices=new List<float>(reached.Length*VertsPerCell*12);
  var indices=new List<int>(reached.Length*TrisPerCell*3);
  foreach(var tile in reached)
  {
   var from=PatchReaches(actor,patch,tile);
   var grow=Math.Clamp((age-from)/.25,0,1);grow=1-(1-grow)*(1-grow);
   var cellAlpha=grow*fadeOut;if(cellAlpha<=.005)continue;
   var idx=Array.IndexOf(patch.Tiles,tile);
   var rng=new Random(unchecked(o.ActorGuid*397+idx*31+17));
   var baseAngle=rng.NextDouble()*Math.PI*2;
   var radius=patch.TileCm*.64*(.35+.65*grow);
   var normal=new Vector3D(-tile.SlopeX,-tile.SlopeY,1);normal.Normalize();
   var baseVert=vertices.Count/12;
   void Push(double x,double y,double lift,double u,double v,float cr,float cg,float cb,float ca)
   {
    vertices.Add((float)x);vertices.Add((float)y);vertices.Add((float)(tile.HeightAt(x,y)+lift));
    vertices.Add((float)normal.X);vertices.Add((float)normal.Y);vertices.Add((float)normal.Z);
    vertices.Add((float)u);vertices.Add((float)v);
    vertices.Add(cr);vertices.Add(cg);vertices.Add(cb);vertices.Add(-1-ca);
   }
   Push(tile.Middle.X,tile.Middle.Y,PatchLiftCm+1.2,.5,.5,.72f,.92f,1f,(float)(.68*cellAlpha));
   for(var s=0;s<Sides;s++)
   {
    var a=baseAngle+s*(Math.PI*2/Sides);
    var localR=radius*(.92+.18*rng.NextDouble());
    var x=tile.Middle.X+Math.Cos(a)*localR;var y=tile.Middle.Y+Math.Sin(a)*localR;
    var u=.5+.48*Math.Cos(s*(Math.PI*2/Sides));var v=.5+.48*Math.Sin(s*(Math.PI*2/Sides));
    var bright=(s&1)==0;
    Push(x,y,PatchLiftCm,u,v,bright?.94f:.82f,bright?.99f:.94f,1f,(float)((bright?.92:.78)*cellAlpha));
   }
   for(var s=0;s<Sides;s++){indices.Add(baseVert);indices.Add(baseVert+1+s);indices.Add(baseVert+1+(s+1)%Sides);}
  }
  if(indices.Count==0)return;
  parts.Add(new(Native([..vertices]),[..indices],slowIceSurface.Value,new(.66f,.90f,1f),.62f,false,false,"ground",o.ClassPath+" / slow-ice-overlay",(patch.Middle-eye).Length,VertexColor:true){Order=-1000});
 }
}
