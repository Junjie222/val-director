using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The long walls of abilities (fire, toxic screen, water): the line and the times are recorded (RecordedWalls), the height, the speeds and the
// material are the class's own, drawn with the game's shader, which also lets the wall rise along its line and go again where it knows how. The
// game's code builds the wall's mesh, so how its picture lies on it is a best guess. A wall whose material the tools could not read is not drawn.
internal static partial class NativeVfxScene
{
 // A wall is cut into pieces for the order in which see-through things are drawn.
 const double WallStepCm=100,WallPieceCm=1000,WallRiseSeconds=.25,WallAirCm=150,WallDropCm=5000,WallRisen=1e6;
 // From when to when a wall stands, in ms, and how long it takes to go.
 internal static IEnumerable<(double From,double To,double GoneMs)> WallStands(NativeVfx.Actor actor,RecordedWall wall)
 {
  double S(string name)=>actor.Scalars.TryGetValue(name,out var v)&&double.IsFinite(v)&&v>0?v*1000:0;double Gone(double to)=>S("DissolveTime") is >0 and var own?own:Math.Clamp(wall.EndMs-to,250,3000);
  if(!wall.OnFloor)
  {
   // Laid by what was thrown: it stands from the end of the flight for the class's time.
   double from=wall.Points[^1].TimeMs,to=S("WallDuration") is >0 and var lasts?Math.Min(from+lasts,wall.EndMs):wall.EndMs;if(to>from)yield return(from,to,Gone(to));yield break;
  }
  double? up=null;
  foreach(var (time,on) in wall.Switches)
  {
   if(on){up??=time+S("WallDelay");continue;}
   if(up is { } since){var to=Math.Min(time+S("WallDeactivationDelay"),wall.EndMs);if(to>since)yield return(since,to,Gone(to));}up=null;
  }
  if(up is { } last&&wall.EndMs>last)yield return(last,wall.EndMs,Gone(wall.EndMs));
 }
 static bool IsFoe(string material)=>material[(material.LastIndexOf('/')+1)..] is var n&&(n.Contains("Foe",StringComparison.OrdinalIgnoreCase)||n.Contains("Enemy",StringComparison.OrdinalIgnoreCase));
 // The soft edges have a material of their own; the solid middle says what it is.
 static bool IsEdge(string material)=>material[(material.LastIndexOf('/')+1)..] is var n&&!n.Contains("Opaque",StringComparison.OrdinalIgnoreCase)&&(n.Contains("Border",StringComparison.OrdinalIgnoreCase)||n.Contains("Edge",StringComparison.OrdinalIgnoreCase)||n.Contains("Mask",StringComparison.OrdinalIgnoreCase));
 static bool IsMiddle(string material)=>material[(material.LastIndexOf('/')+1)..].Contains("Opaque",StringComparison.OrdinalIgnoreCase);
 // The material of the middle and the one of the soft edges. The class names the first per side, or only its script names them: then their own
 // names tell what they are for.
 internal static (EffectLooks.Look Middle,EffectLooks.Look Edge)? WallLooks(NativeVfx vfx,NativeVfx.Actor actor,bool? ally)
 {
  if(!EffectLooks.On||actor.Wall is not { } wall)return null;var foe=ally==false;EffectLooks.Look? Of(string? m)=>vfx.LookFor(m,EffectLooks.Way.Plain);
  var named=actor.Script.Where(m=>m[(m.LastIndexOf('/')+1)..] is var n&&(n.Contains("Wall",StringComparison.OrdinalIgnoreCase)||n.Contains("Screen",StringComparison.OrdinalIgnoreCase))&&!n.Contains("Decal",StringComparison.OrdinalIgnoreCase)&&!n.Contains("Ground",StringComparison.OrdinalIgnoreCase)&&Of(m) is not null).ToArray();
  var side=named.Where(m=>IsFoe(m)==foe).ToArray();if(side.Length==0)side=named;
  var solid=side.FirstOrDefault(IsMiddle);var middle=Of(foe?wall.Enemy??wall.Ally:wall.Ally??wall.Enemy)??Of(solid)??Of(side.FirstOrDefault(m=>!IsEdge(m)))??Of(side.FirstOrDefault());if(middle is null)return null;
  return(middle,Of(side.FirstOrDefault(IsEdge))??Of(solid is null?null:side.FirstOrDefault(m=>!IsMiddle(m)))??middle);
 }
 internal static bool DrawsWall(NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o)=>WallLooks(vfx,actor,true) is not null&&RecordedWalls.LoadBundled().For(o).Any(w=>WallStands(actor,w).Any());
 // The line on the floor, a point about every metre, with the way along it. Below a recorded flight the map itself says where the floor is; a
 // point without any takes the drop of the one before it.
 internal static (Point3D At,double Along)[] WallLine(RecordedWall wall,Func<Point3D,double?>? drop)
 {
  var line=new List<Point3D>{wall.Points[0].At};
  for(var i=1;i<wall.Points.Length;i++)
  {
   var a=wall.Points[i-1].At;var way=wall.Points[i].At-a;var steps=Math.Clamp((int)Math.Ceiling(Math.Sqrt(way.X*way.X+way.Y*way.Y)/WallStepCm-1e-6),1,500);for(var k=1;k<=steps;k++)line.Add(a+way*(k/(double)steps));
  }
  if(!wall.OnFloor){var down=line.Select(p=>drop?.Invoke(p)).ToArray();var last=down.FirstOrDefault(d=>d is not null)??WallAirCm;for(var i=0;i<line.Count;i++){last=down[i]??last;line[i]-=new Vector3D(0,0,last);}}
  var along=0d;var result=new (Point3D,double)[line.Count];for(var i=0;i<line.Count;i++){if(i>0){var d=line[i]-line[i-1];along+=Math.Sqrt(d.X*d.X+d.Y*d.Y);}result[i]=(line[i],along);}return result;
 }
 // A tunnel is two walls, half its width to each side of the recorded line.
 internal static RecordedWall[] WallSides(NativeVfx.Actor actor,RecordedWall wall)
 {
  if(!actor.Scalars.TryGetValue("TunnelWidth",out var width)||!double.IsFinite(width)||width<=0)return [wall];
  return tunnels.GetValue(wall,w=>
  {
   RecordedWall Beside(double off)=>w with{Points=[..w.Points.Select((p,i)=>
   {
    var way=w.Points[Math.Min(i+1,w.Points.Length-1)].At-w.Points[Math.Max(i-1,0)].At;var l=Math.Sqrt(way.X*way.X+way.Y*way.Y);
    return l<1e-6?p:(p.TimeMs,p.At+new Vector3D(-way.Y/l*off,way.X/l*off,0));
   })]};
   return [Beside(width/2),Beside(-width/2)];
  });
 }
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecordedWall,RecordedWall[]> tunnels=new();
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RecordedWall,Tuple<WorldRays?,(Point3D At,double Along)[]>> wallLines=new();
 static (Point3D At,double Along)[] WallLine(RecordedWall wall)
 {
  var rays=WorldRays.Current;if(wallLines.TryGetValue(wall,out var known)&&ReferenceEquals(known.Item1,rays))return known.Item2;
  var line=WallLine(wall,rays is null?null:p=>rays.Wall(new(p.X,-p.Y,p.Z),new(0,0,-1),WallDropCm)?.Distance);wallLines.AddOrUpdate(wall,Tuple.Create(rays,line));return line;
 }
 // The wall as it stands `seconds` after it began to open: squares of the middle, or of the edges round it (the class's distances from the top and
 // the two ends). As the game's wall shaders read them, u counts along the wall (in wall heights, a guess) and v from the top down, the second pair is
 // the way along the wall and the height above the ground in cm, the third how far the nearest end is. Places are from `middle`.
 internal static (float[] Corners,int[] Triangles)? WallCorners((Point3D At,double Along)[] line,int first,int last,NativeVfx.WallShape shape,double seconds,double speed,double down,Point3D middle,bool edge)
 {
  const int F=EffectLooks.CornerFloats;var h=shape.Height;var length=line[^1].Along;var top=Math.Clamp(1-shape.MaskedTop/h,0,1);var corners=new List<float>();var triangles=new List<int>();
  double Rise(double along)=>Math.Clamp((seconds*speed-along)/(speed*WallRiseSeconds),0,1)*down;
  // One direction for each point of the line, whichever square asks: the shader moves the corners along it, and two squares that disagree would
  // open a crack between them.
  (Vector3D Tangent,Vector3D Normal) Facing(int i)
  {
   var tangent=new Vector3D();for(var k=Math.Max(i-1,0);k<=Math.Min(i,line.Length-2);k++){var way=line[k+1].At-line[k].At;if(way.LengthSquared<1e-9)continue;way.Normalize();tangent+=way;}
   if(tangent.X*tangent.X+tangent.Y*tangent.Y<1e-6){tangent=line[Math.Min(i+1,line.Length-1)].At-line[Math.Min(i,line.Length-2)].At;if(tangent.X*tangent.X+tangent.Y*tangent.Y<1e-9)tangent=new(1,0,0);}
   tangent.Normalize();var normal=new Vector3D(-tangent.Y,tangent.X,0);normal.Normalize();return(tangent,normal);
  }
  for(var i=first;i<last;i++)
  {
   var a=line[i];var b=line[i+1];double ra=Rise(a.Along),rb=Rise(b.Along);if(ra<=0&&rb<=0)continue;if((b.At-a.At).LengthSquared<1e-9)continue;var fa=Facing(i);var fb=Facing(i+1);
   var end=a.Along<shape.MaskedSide||length-b.Along<shape.MaskedSide;
   foreach(var (from,to,soft) in new[]{(0d,top,end),(top,1d,true)})
   {
    if(to-from<1e-6||soft!=edge)continue;var at=corners.Count/F;
    foreach(var (p,rise,v,(tangent,normal)) in new[]{(a,ra,from,fa),(b,rb,from,fb),(b,rb,to,fb),(a,ra,to,fa)})
    {double[] row=[p.At.X-middle.X,p.At.Y-middle.Y,p.At.Z-middle.Z+v*h*rise,tangent.X,tangent.Y,tangent.Z,normal.X,normal.Y,normal.Z,1,p.Along/h,1-v,p.Along,v*h,1,1,1,1,Math.Min(p.Along,length-p.Along),0,0,0];foreach(var n in row)corners.Add((float)n);}
    triangles.AddRange([at,at+1,at+2,at,at+2,at+3]);
   }
  }
  return triangles.Count==0?null:([..corners],[..triangles]);
 }
 static void AddWalls(List<Part> parts,NativeVfx vfx,NativeVfx.Actor actor,AbilityData.Object o,double t,bool? ally,Point3D eye,ICollection<string>? notes)
 {
  if(actor.Wall is not { } shape)return;(EffectLooks.Look Middle,EffectLooks.Look Edge)? looks=null;
  foreach(var wall in RecordedWalls.LoadBundled().For(o))AddWallSources(parts,vfx,actor,o,wall,t,ally,eye);
  foreach(var wall in RecordedWalls.LoadBundled().For(o).SelectMany(w=>WallSides(actor,w)))foreach(var (from,to,gone) in WallStands(actor,wall))
  {
   if(WallLine(wall) is {Length:>1} foot&&foot[^1].Along>=1)AddWallFoot(parts,vfx,actor,o,wall,foot,from,to,gone,actor.Scalars.TryGetValue("WallOpenSpeed",out var opens)&&opens>0?opens:6000,t,ally,eye);
   if(t<from||t>=to+gone||(looks??=WallLooks(vfx,actor,ally)) is not { } look)continue;var line=WallLine(wall);var length=line[^1].Along;if(length<1)continue;
   var left=t<to?1:1-(t-to)/gone;var speed=actor.Scalars.TryGetValue("WallOpenSpeed",out var own)&&own>0?own:6000;
   notes?.Add($"{o.ClassPath} #{o.ActorGuid}: recorded wall, {length/100:0} m; how the picture lies on it and how it goes inferred from the class and its material");
   var low=line.Aggregate(line[0].At,(m,p)=>new(Math.Min(m.X,p.At.X),Math.Min(m.Y,p.At.Y),Math.Min(m.Z,p.At.Z)));var high=line.Aggregate(line[0].At,(m,p)=>new(Math.Max(m.X,p.At.X),Math.Max(m.Y,p.At.Y),Math.Max(m.Z,p.At.Z)));high.Z+=shape.Height;
   var middle=low+(high-low)*.5;var reach=(high-low).Length/2;var world=Matrix3D.Identity;world.Translate((Vector3D)middle);
   var n=new float[]{1,0,0,(float)middle.X,0,1,0,(float)middle.Y,0,0,1,(float)middle.Z,1,1,1,1,1,1,1,1,(float)middle.X,(float)middle.Y,(float)middle.Z,(float)reach,1,1,0,0,0,0,0,0,1,1,0,0,1,1,0,0};
   for(var first=0;first<line.Length-1;)
   {
    var last=first+1;while(last<line.Length-1&&line[last].Along-line[first].Along<WallPieceCm)last++;var centre=line[(first+last)/2].At+new Vector3D(0,0,shape.Height/2);
    foreach(var edge in new[]{false,true})
    {
     var one=edge?look.Edge:look.Middle;var solid=one.Blend==MapSurfaces.Blend.Solid;
     // The material's own numbers let it rise from its start on, and sink the same way or dissolve; what has none of them rises and goes by the
     // corners here. What hides everything behind it cannot fade, so it sinks.
     bool rises=one.Takes(0),sinks=one.Takes(3),dissolves=one.Takes(2),going=t>=to;var bare=!sinks&&!dissolves;
     if(WallCorners(line,first,last,shape,rises?WallRisen:(t-from)/1000,speed,solid&&bare?left:1,middle,edge) is not { } made)continue;
     var values=one.Open.Count==0?null:one.With([(going&&sinks?to:from)/1000,speed,sinks?1:left,going?0:1],[]);
     var part=Placed(new(one,EffectLooks.Way.Plain,null,made.Corners,made.Triangles,n,world,reach,false){Values=values},centre,WallPieceCm/2+shape.Height,eye,"wall",o.ClassPath+" / wall");parts.Add(!solid&&bare?AtStrength(part,(float)left):part);
    }
    first=last;
   }
  }
 }
}
