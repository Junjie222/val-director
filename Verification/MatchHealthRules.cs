using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The rules of the whole-match health check (MatchHealthAudit.cs), kept free of the app's own state: they read plain samples of what is
// drawn and of what the replay recorded, and turn them into faults. A rule that got nothing to look at says "not checked", never "passed".
// Severities: "blocks" (the match cannot be shown), "wrong" (something false is shown), "missing" (something recorded is not shown),
// "fallback" (a stand-in is shown), "needs eyes" (only a person can decide; the time is given).
// Place = where to look when it is not simply the player.
sealed record HealthFault(string Rule,string Severity,string Certainty,long StartMs,long EndMs,int Player,string Agent,string Subject,double? Value,double? Limit,int Samples,long WorstMs,string Evidence,string? Picture=null,Point3D? Place=null);
sealed record HealthRuleResult(string Name,string Title,string Status,long Checked,long Skipped,IReadOnlyDictionary<string,long> SkippedWhy,int Faults);
// One line of the comparison between what the app shows and what the replay recorded.
sealed record HealthParity(string What,long Checked,long Equal,double? LargestDifference,string Unit,string Basis,string Note="",long LargestMs=-1);

// Every number a rule compares with, and why it has that value. "calibrated" = from the 99th percentile measured on matches that look right.
static class HealthLimits
{
 internal sealed record Limit(string Name,double Value,string Unit,string Why);
 static readonly List<Limit> all=[];
 internal static IReadOnlyList<Limit> All=>all;
 static double L(string name,double value,string unit,string why){all.Add(new(name,value,unit,why));return value;}
 internal static readonly double MergeGapMs=L("merge_gap",1500,"ms","samples of one problem less than this apart are one row"),
  RowsPerRule=L("rows_per_rule",200,"rows","the list stays readable; the total is always given"),
  FloorGapCm=L("floor_gap",18,"cm","feet further than this from the floor under them for 3 samples in a row; stairs give up to 16 cm, a missed crouch 20 cm"),
  FloorRunSamples=L("floor_run",3,"samples","one sample at the top of a step or jump is not a floating body"),
  FloorVerticalCmPerS=L("floor_vertical_speed",30,"cm/s","a body moving up or down faster than this is not standing"),
  FloorRangeCm=L("floor_range",900,"cm","no floor within this distance under the body"),
  FloorCellCm=L("floor_cell",200,"cm","two lives with the same floor problem in one cell are a map problem, not two body problems"),
  MapFitMedianCm=L("map_fit_median",5,"cm","half of all standing samples further than this from the floor: the map does not sit where the match was played"),
  MapFitShare=L("map_fit_share",.95,"share","standing samples within the floor gap"),
  MapHoleCellCm=L("map_hole_cell",100,"cm","grid in which walked places without any floor are counted"),
  MisplacedCm=L("misplaced",90,"cm","hips this far sideways from the recorded place; a dash leans up to 75 cm"),
  CorpseFloorCm=L("corpse_floor",45,"cm","a body lying 3 s after its death comes this close to a floor with some part, and with its hips"),
  CorpseHidden=L("corpse_hidden",3,"joints","hands, feet or head behind a map surface as seen from the hips; one hand may reach into a wall"),
  BindTurnDeg=L("bind_turn",5,"degrees","every arm and leg joint within this of the model's built-in pose"),
  FrozenTurnDeg=L("frozen_turn",.5,"degrees","largest joint turn within 280 ms while running"),
  FrozenSpeed=L("frozen_speed",100,"cm/s","slower than this a body may hold still"),
  ScaleLeast=L("joint_scale_least",.5,"factor","a joint shrunk below this tears the mesh"),ScaleMost=L("joint_scale_most",1.5,"factor","a joint grown above this tears the mesh"),
  HitCm=L("hit",45,"cm","one recorded bullet hit this far from the drawn bone the game named"),
  HitBackMs=L("hit_back",160,"ms","the game judges a hit where the shooter saw the runner, a moment before it arrives; the body is looked at up to this much earlier"),
  HitMedianCm=L("hit_median",30,"cm","median over 5 or more hits of one agent and state"),
  HitCount=L("hit_count",5,"hits","fewer hits than this say nothing about an agent"),
  HitOffsetCm=L("hit_offset",20,"cm","length of the median offset when all hits lie to the same side"),
  RightHandCm=L("right_hand",12,"cm","wrist of the holding hand to the gun's box"),SupportHandCm=L("support_hand",5,"cm","support hand from the place the gun's own hold gives it"),
  BarrelDeg=L("barrel",25,"degrees","third-person barrel from the recorded aim while standing still or firing"),
  MuzzleCm=L("muzzle",95,"cm","third-person muzzle beside the recorded line of fire, however long the gun is; machine guns are held at the hip, 81 cm below the eye"),
  PovAxisDeg=L("pov_axis",70,"degrees","first-person gun this far off the view centre is not on screen"),PovHandCm=L("pov_hand",12,"cm","first-person holding wrist to the gun's box"),
  AdsFull=L("ads_full",.95,"share","fully aimed"),AdsRunMs=L("ads_run",250,"ms","aiming this long without a sight is seen"),SightOff=L("sight_off",.01,"of the picture's width","the point the eye looks through beside the crosshair, aiming and standing still"),AdsBody=L("ads_body",.9,"share","third-person raised hold while the replay says fully aimed"),
  ActorFarCm=L("actor_far",100,"cm","a drawn ability object this far from its recorded place"),ActorFloatingCm=L("actor_floating",40,"cm","a placed ability object above the floor"),ActorBuriedCm=L("actor_buried",10,"cm","surfaces on all six sides within this"),PathThroughCm=L("path_through",50,"cm","a projectile path that crosses a wall this long before its end"),
  PictureHoleShare=L("picture_hole",.005,"share of picture","one connected patch without map below the horizon"),PictureHorizonDeg=L("picture_horizon",-3,"degrees","pixels above this may be sky"),
  PictureBlackShare=L("picture_black",.02,"share of picture","one connected black patch on a surface with a valid direction"),PictureSquares=L("picture_squares",4,"squares","separate dark squares; particles without their picture look like this"),PictureSquarePixels=L("picture_square_size",60,"pixels","smaller dark squares are not counted"),PictureSquareLevel=L("picture_square_level",50,"of 255","all three colours at or below this"),PictureBlackLevel=L("picture_black_level",4,"of 255","all three colours at or below this"),
  PictureNormalShare=L("picture_normals",.01,"share of picture","surface pixels without a valid direction"),PictureBodyShare=L("picture_body",.005,"share of picture","players when one stands in clear view"),
  ActorStandingCm=L("actor_standing",10,"cm","an ability object this close to the floor stands on it; one far above it is only marked when most of its kind stand"),PlayedBetweenM=L("played_between",16,"m","the ground between two walked places closer than this belongs to the played area"),
  PictureHandsShare=L("picture_hands",.01,"share of picture","own hands or gun in first person"),PictureLensShare=L("picture_lens",.6,"share of picture","own hands or gun filling the view");
}

// Collects what every rule looked at and what it found. Rows of the same problem next to each other in time become one row.
sealed class HealthLog
{
 sealed class Tally{internal long Checked,Skipped;internal readonly SortedDictionary<string,long> Why=new(StringComparer.Ordinal);internal int Total;}
 readonly Dictionary<string,Tally> rules=new(StringComparer.Ordinal);readonly Dictionary<(string,int,string),int> last=[];readonly List<HealthFault> rows=[];readonly Dictionary<(string,string),int> once=[];
 Tally Of(string rule){if(!HealthRules.Titles.ContainsKey(rule))throw new ArgumentException("Unknown health rule: "+rule);if(!rules.TryGetValue(rule,out var t))rules[rule]=t=new();return t;}
 internal void Checked(string rule,long count=1)=>Of(rule).Checked+=count;
 // Every number a rule compared, for the calibration part of the report.
 readonly SortedDictionary<string,List<double>> measured=new(StringComparer.Ordinal);internal IReadOnlyDictionary<string,List<double>> Measured=>measured;
 internal void Look(string rule,double value){Checked(rule);if(!double.IsFinite(value))return;if(!measured.TryGetValue(rule,out var list))measured[rule]=list=[];list.Add(value);}
 internal void Skip(string rule,string why,long count=1){var t=Of(rule);t.Skipped+=count;t.Why[why]=t.Why.GetValueOrDefault(why)+count;}
 static bool Worse(HealthFault a,HealthFault b)=>a.Value is { } x&&b.Value is { } y&&(a.Limit is { } limit&&x<limit&&y<limit?x<y:Math.Abs(x)>Math.Abs(y));
 internal void Add(HealthFault f)
 {
  var t=Of(f.Rule);var key=(f.Rule,f.Player,f.Subject);
  if(last.TryGetValue(key,out var i)&&f.StartMs-rows[i].EndMs<HealthLimits.MergeGapMs&&f.EndMs>=rows[i].StartMs)
  {var old=rows[i];var worst=Worse(f,old)?f:old;rows[i]=worst with{StartMs=Math.Min(old.StartMs,f.StartMs),EndMs=Math.Max(old.EndMs,f.EndMs),Samples=old.Samples+f.Samples};return;}
  last[key]=rows.Count;rows.Add(f);t.Total++;
 }
 // A missing or stand-in asset is one row for the whole match; later uses only raise its count.
 internal void Once(HealthFault f)
 {
  var t=Of(f.Rule);if(once.TryGetValue((f.Rule,f.Subject),out var i)){var old=rows[i];rows[i]=old with{Samples=old.Samples+f.Samples,StartMs=Math.Min(old.StartMs,f.StartMs),EndMs=Math.Max(old.EndMs,f.EndMs)};return;}
  once[(f.Rule,f.Subject)]=rows.Count;rows.Add(f);t.Total++;
 }
 internal void Replace(string rule,Func<HealthFault,HealthFault?> change)
 {
  for(var i=0;i<rows.Count;i++)if(rows[i].Rule==rule&&change(rows[i]) is { } next)rows[i]=next;
 }
 internal int Count(string rule)=>rules.TryGetValue(rule,out var t)?t.Total:0;
 internal static int Rank(string severity)=>severity switch{"blocks"=>0,"wrong"=>1,"missing"=>2,"fallback"=>3,"needs eyes"=>4,_=>5};
 internal static double Excess(HealthFault f)=>f.Value is { } v&&f.Limit is { } l&&l!=0?v<l&&l>0&&v>=0?l/Math.Max(v,l/100):Math.Abs(v)/Math.Abs(l):1;
 // Worst first, at most RowsPerRule of one rule; the rule's own total says how many there were.
 internal HealthFault[] Rows()=>[..rows.GroupBy(r=>r.Rule).SelectMany(g=>g.OrderBy(r=>Rank(r.Severity)).ThenByDescending(Excess).ThenBy(r=>r.StartMs).Take((int)HealthLimits.RowsPerRule)).OrderBy(r=>Rank(r.Severity)).ThenByDescending(r=>r.Rule.StartsWith("map-",StringComparison.Ordinal)).ThenByDescending(Excess).ThenBy(r=>r.StartMs).ThenBy(r=>r.Rule,StringComparer.Ordinal).ThenBy(r=>r.Player)];
 internal HealthRuleResult[] Results()=>[..HealthRules.Titles.Select(rule=>
 {
  var t=rules.GetValueOrDefault(rule.Key)??new();var why=t.Checked==0&&t.Skipped==0?new SortedDictionary<string,long>(StringComparer.Ordinal){["nothing of this kind was looked at"]=1}:t.Why;
  return new HealthRuleResult(rule.Key,rule.Value,t.Total>0?"faults":t.Checked>0?"no fault found":"not checked",t.Checked,t.Skipped,why,t.Total);
 })];
}

static class HealthRules
{
 // What each rule looks for, in plain words. The order is the order of the report.
 internal static readonly IReadOnlyDictionary<string,string> Titles=new Dictionary<string,string>(StringComparer.Ordinal)
 {
  ["layer"]="Recorded data this match comes without",["map"]="The map itself",["body-asset"]="Agent bodies that are stand-ins",["arms-asset"]="First-person arms that are stand-ins",["gun-asset"]="Guns without a model of their own",["gun-hold"]="Guns held with another gun's pose",
  ["skin"]="Guns shown without their recorded skin",["clip"]="Missing animations",["sight-asset"]="Guns without a sight in first person",["ability-class"]="Ability objects that are not drawn",["ability-part"]="Ability objects drawn in part",["ability-held"]="Abilities without hands or a hold",["effect-class"]="Recorded effects that draw nothing",
  ["material"]="Surfaces without their picture",["sound"]="Missing sounds",
  ["bind-pose"]="Bodies in their built-in default pose",["arms-bind"]="First-person arms in their built-in default pose",["frozen"]="Bodies that slide without moving their legs",["joint-scale"]="Torn bodies",["hit-bone"]="Recorded hits that miss the drawn body",["hit-offset"]="Bodies whose recorded hits all lie to one side",
  ["map-fit"]="Map and match do not fit together",["map-floor"]="Places where the map has no right floor",["floating"]="Floating bodies",["underground"]="Bodies in the ground",["no-floor"]="Bodies with nothing below them",["misplaced"]="Bodies away from their recorded place",["corpse"]="Dead bodies in the air or stuck",["corpse-gone"]="Dead bodies that are not shown",
  ["gun-place"]="Guns not placed in the hand",["right-hand"]="Holding hand off the gun",["support-hand"]="Support hand off the gun",["barrel"]="Gun not pointing where the player aims",["muzzle"]="Muzzle away from the recorded firing point",["tp-aim"]="Aiming players who keep the gun low",
  ["pov-aim"]="Aiming that first person does not show",["pov-gun"]="First-person gun not on screen",["pov-hand"]="First-person hand off the gun",["pov-missing"]="First person without hands or gun",["sight"]="Aiming without a sight or scope",["sight-line"]="Sights beside the crosshair",["sight-cover"]="Aiming with the view covered",
  ["shot"]="Shots without a firing movement",["kill"]="Kills whose victim does not fall",["equip"]="Gun changes that are not shown",["reload"]="Reloads that are not shown",["kill-gun"]="Kills with another gun than the one held",
  ["actor-far"]="Ability objects away from their recorded place",["actor-floating"]="Placed ability objects in the air",["actor-buried"]="Ability objects inside walls",["ability-path"]="Projectiles that fly through walls",
  ["picture-hole"]="Holes in the map",["picture-black"]="Black patches",["picture-normals"]="Surfaces with broken shading",["picture-body"]="Players missing from the picture",["picture-hands"]="Hands or gun missing from the picture",["picture-lens"]="View blocked by the own gun",
  ["error"]="Moments the app could not compute"
 };
 internal static string Clock(long ms)=>$"{ms/60000}:{ms/1000%60:00}.{ms%1000:000}";
 internal static double Median(IEnumerable<double> values){var v=values.Order().ToArray();return v.Length==0?double.NaN:v.Length%2==1?v[v.Length/2]:(v[v.Length/2-1]+v[v.Length/2])/2;}
 internal static double Percentile(IEnumerable<double> values,double share){var v=values.Order().ToArray();return v.Length==0?double.NaN:v[Math.Clamp((int)Math.Ceiling(share*v.Length)-1,0,v.Length-1)];}
 // Why the effect code left something out, in plain words; a reason without a line here is shown as it is.
 internal static string WhyNot(string reason)=>reason switch
 {
  "not_bundled"=>"not in the installed ability effects","not_cleared_for_version"=>"the installed ability effects are from another game version","no_components"=>"the installed ability effects do not say what it looks like",
  "no_flight_path"=>"the replay names no landing place, so its flight is unknown","mesh_missing"=>"model missing","surface_missing"=>"surface missing","bind_pose_mesh"=>"stands still, its movements are not installed",
  "native FXC components are not staged"=>"not in the installed effects",
  _ when reason.StartsWith("no natively active, supported third-person particle components",StringComparison.Ordinal)=>"only a screen effect or a kind of beam the app does not draw",
  _ when reason.StartsWith("recorded continuous stop absent",StringComparison.Ordinal)=>"the replay does not say when it ended, so it is not shown",
  _ when reason.Contains("not invented",StringComparison.Ordinal)=>"its end is not known, so it is not shown",_=>reason.Replace('_',' ')
 };
 // How far a muzzle lies along the recorded line of fire (which starts at the eye) and beside it.
 internal static (double Along,double Beside) FromLine(Point3D p,Point3D start,Vector3D along){along.Normalize();var d=p-start;var a=Vector3D.DotProduct(d,along);return(a,(d-along*a).Length);}
 // Whether a drawn part belongs to a class: its name stands there whole, not as the start of a longer name.
 internal static bool Names(string source,string name)
 {
  static bool Letter(string s,int i)=>i>=0&&i<s.Length&&(char.IsLetterOrDigit(s[i])||s[i]=='_');
  for(var at=source.IndexOf(name,StringComparison.Ordinal);at>=0;at=source.IndexOf(name,at+1,StringComparison.Ordinal))if(!Letter(source,at-1)&&!Letter(source,at+name.Length))return true;return false;
 }
 // How far the nearest part of a box is from the middle of the view (x is forward); 180 when all of it is behind the eye.
 internal static double FromMiddle(Rect3D box)
 {
  var best=180d;for(var i=0;i<=8;i++)for(var j=0;j<=8;j++)for(var k=0;k<=8;k++){double x=box.X+box.SizeX*i/8,y=box.Y+box.SizeY*j/8,z=box.Z+box.SizeZ*k/8;if(x>1)best=Math.Min(best,Math.Atan2(Math.Sqrt(y*y+z*z),x)*180/Math.PI);}return best;
 }
 // Thrown things that pass walls in the game too.
 internal static bool PassesWalls(string ability)=>ability.Contains("Nearsight",StringComparison.Ordinal)||NativeVfxScene.PassesWalls(ability);
 // Which of these placed objects of one kind hang in the air although most of the kind stand on the floor. A kind that hangs by nature, or of
 // which too few were placed, says nothing. Heights above the floor; null = nothing below.
 internal static int[] Hanging(IReadOnlyList<double?> heights)
 {
  if(heights.Count<3||heights.Count(h=>h is { } v&&Math.Abs(v)<=HealthLimits.ActorStandingCm)*2<=heights.Count)return[];
  return[..Enumerable.Range(0,heights.Count).Where(i=>heights[i] is not { } v||v>HealthLimits.ActorFloatingCm)];
 }
 // How a dead body lies: the hips above the floor, the closest any joint comes to a floor (null = nothing below any of them), and how many
 // joints are behind a map surface as seen from the hips, which come first.
 internal static (double? Hips,double? Closest,int Hidden) Lying(IReadOnlyList<Point3D> joints,Func<Point3D,double?> above,Func<Point3D,Vector3D,double,double?> first)
 {
  if(joints.Count==0)return(null,null,0);var heights=joints.Select(above).ToArray();var hidden=0;var hips=joints[0]+new Vector3D(0,0,10);
  foreach(var joint in joints.Skip(1)){var d=joint-hips;var length=d.Length;if(length<=30)continue;d/=length;if(first(hips,d,length-15) is not null)hidden++;}
  return(heights[0],heights.Min(),hidden);
 }
 // A player who is suddenly somewhere else (a teleport) is hit where the shooter still saw him, also when he stands still afterwards.
 internal static bool Jumped(Point3D now,Point3D before)=>(now-before).Length>300;
 // A flight that goes through a surface well before it ends: the distance left at the first crossing, and which share of the time it is there.
 // The first stretch leaves the hand and is not judged.
 internal static (double Left,double Share)? FlightThroughWall(Func<double,Point3D> at,Func<Point3D,Vector3D,double,double?> first,double clear=100,int steps=24)
 {
  var p=Enumerable.Range(0,steps+1).Select(i=>at(i/(double)steps)).ToArray();var left=new double[steps+1];for(var i=steps-1;i>=0;i--)left[i]=left[i+1]+(p[i+1]-p[i]).Length;
  for(var i=0;i<steps;i++){var d=p[i+1]-p[i];var length=d.Length;if(length<1e-6||left[0]-left[i+1]<=clear)continue;d.Normalize();if(first(p[i],d,length) is { } hit&&left[0]-left[i]+hit>clear)return(left[i]-hit,(i+hit/length)/steps);}
  return null;
 }
 internal static double Angle(Vector3D a,Vector3D b)=>a.LengthSquared<1e-12||b.LengthSquared<1e-12?double.NaN:Vector3D.AngleBetween(a,b);
 // The distance from a point to a limb: the line from one joint to the next.
 internal static double ToSegment(Point3D p,Point3D a,Point3D b){var d=b-a;var t=d.LengthSquared<1e-9?0:Math.Clamp(Vector3D.DotProduct(p-a,d)/d.LengthSquared,0,1);return(p-(a+d*t)).Length;}
 internal static double ToBox(Point3D p,Rect3D box)
 {if(box.IsEmpty)return double.NaN;var x=Math.Max(Math.Max(box.X-p.X,0),p.X-(box.X+box.SizeX));var y=Math.Max(Math.Max(box.Y-p.Y,0),p.Y-(box.Y+box.SizeY));var z=Math.Max(Math.Max(box.Z-p.Z,0),p.Z-(box.Z+box.SizeZ));return Math.Sqrt(x*x+y*y+z*z);}
}

// Feet against the floor under them. Rows are held back until the end: many bodies wrong in one place are a map problem, all bodies wrong
// by the same amount are a map that sits in the wrong place, and only what is left is a body problem.
sealed class FloorWatch(HealthLog log)
{
 // Doing = what the player is busy with when the recorded body is lower then ("planting the spike"); it belongs to the player, not to the map.
 internal sealed record Sample(long TimeMs,int Player,string Agent,long LifeStartMs,Point3D Feet,bool Standing,double? GapCm,string Doing="");
 sealed record Flag(Sample At,string Rule);
 readonly Dictionary<int,(List<Sample> Run,string Rule)> runs=[];readonly List<Flag> flags=[];readonly List<double> gaps=[];readonly HashSet<(int,int)> walked=[],empty=[];
 long looked;internal IReadOnlyList<double> Gaps=>gaps;internal int WalkedCells=>walked.Count;internal int EmptyCells=>empty.Count;
 static (int,int) Cell(Point3D p,double size)=>((int)Math.Floor(p.X/size),(int)Math.Floor(p.Y/size));
 internal void Add(Sample s)
 {
  if(!s.Standing){runs.Remove(s.Player);return;}
  looked++;
  walked.Add(Cell(s.Feet,HealthLimits.MapHoleCellCm));if(s.GapCm is { } gap){if(s.Doing.Length==0||Math.Abs(gap)<=HealthLimits.FloorGapCm)gaps.Add(gap);}else empty.Add(Cell(s.Feet,HealthLimits.MapHoleCellCm));
  var bad=s.GapCm is not { } g?"no-floor":g>HealthLimits.FloorGapCm?"floating":g<-HealthLimits.FloorGapCm?"underground":"";
  if(bad.Length==0){runs.Remove(s.Player);return;}
  if(!runs.TryGetValue(s.Player,out var run)||run.Rule!=bad||s.TimeMs-run.Run[^1].TimeMs>HealthLimits.MergeGapMs||run.Run[^1].LifeStartMs!=s.LifeStartMs)runs[s.Player]=run=([],bad);
  run.Run.Add(s);var need=(int)HealthLimits.FloorRunSamples;
  if(run.Run.Count==need)flags.AddRange(run.Run.Select(x=>new Flag(x,bad)));else if(run.Run.Count>need)flags.Add(new(s,bad));
 }
 static string Place(Point3D p)=>$"x {p.X:0} y {p.Y:0} z {p.Z:0}";
 static HealthFault Row(Flag f,string severity,string evidence)=>new(f.Rule,severity,"exact",f.At.TimeMs,f.At.TimeMs,f.At.Player,f.At.Agent,f.Rule=="no-floor"?"no floor below":f.Rule=="floating"?"feet above the floor":"feet below the floor",f.At.GapCm,f.Rule=="no-floor"?HealthLimits.FloorRangeCm:f.Rule=="floating"?HealthLimits.FloorGapCm:-HealthLimits.FloorGapCm,1,f.At.TimeMs,evidence+" at "+Place(f.At.Feet));
 // Flags of one kind in touching cells are one place, so a hole on a cell border is not two holes.
 IEnumerable<Flag[]> Places()
 {
  foreach(var kind in flags.Where(f=>f.At.Doing.Length==0||f.Rule!="underground").GroupBy(f=>f.Rule))
  {
   var cells=kind.GroupBy(f=>Cell(f.At.Feet,HealthLimits.FloorCellCm)).ToDictionary(g=>g.Key,g=>g.ToArray());var open=new HashSet<(int X,int Y)>(cells.Keys);
   foreach(var start in cells.Keys)
   {
    if(!open.Remove(start))continue;var place=new List<Flag>();var next=new Queue<(int X,int Y)>([start]);
    while(next.TryDequeue(out var c)){place.AddRange(cells[c]);for(var x=-1;x<=1;x++)for(var y=-1;y<=1;y++)if(open.Remove((c.X+x,c.Y+y)))next.Enqueue((c.X+x,c.Y+y));}
    yield return[..place];
   }
  }
 }
 // flat = the app shows a plain ground instead of the real map, so its floor proves nothing.
 internal void Finish(bool flat)
 {
  if(flat){foreach(var rule in new[]{"map-fit","map-floor","floating","underground","no-floor"})log.Skip(rule,"the flat stand-in map is shown");return;}
  var follows="";
  if(gaps.Count>=50)
  {
   log.Checked("map-fit",gaps.Count);var median=HealthRules.Median(gaps);var within=gaps.Count(g=>Math.Abs(g)<=HealthLimits.FloorGapCm)/(double)gaps.Count;
   if(Math.Abs(median)>HealthLimits.MapFitMedianCm||within<HealthLimits.MapFitShare)
   {
    follows="; follows from the map not fitting";
    log.Add(new("map-fit","wrong","exact",0,0,-1,"","floor of the map against all standing players",Math.Abs(median)>HealthLimits.MapFitMedianCm?median:within,Math.Abs(median)>HealthLimits.MapFitMedianCm?HealthLimits.MapFitMedianCm:HealthLimits.MapFitShare,gaps.Count,0,$"median gap {median:0.0} cm; {within:P1} of standing samples within {HealthLimits.FloorGapCm:0} cm"));
   }
  }
  else log.Skip("map-fit","fewer than 50 standing samples with a floor",Math.Max(1,gaps.Count));
  foreach(var rule in new[]{"floating","underground","no-floor"})log.Checked(rule,looked);
  var used=new HashSet<Flag>(ReferenceEqualityComparer.Instance);
  {
   log.Checked("map-floor",walked.Count);
   foreach(var f in flags.Where(f=>f.At.Doing.Length>0&&f.Rule=="underground"))
   {used.Add(f);var row=Row(f,"wrong","the recorded body is lower here, the drawn one stays upright; measured down from the recorded place");log.Once(row with{Subject="feet below the floor while "+f.At.Doing});}
   foreach(var g in Places())
   {
    if(g.Select(f=>(f.At.Player,f.At.LifeStartMs)).Distinct().Count()<2)continue;
    foreach(var f in g)used.Add(f);var worst=g.OrderByDescending(f=>Math.Abs(f.At.GapCm??HealthLimits.FloorRangeCm)).First();
    log.Add(new("map-floor","wrong",follows.Length>0?"follows from map-fit":"exact",g.Min(f=>f.At.TimeMs),g.Max(f=>f.At.TimeMs),-1,"",$"{(g[0].Rule=="no-floor"?"no floor":g[0].Rule=="floating"?"floor too low":"floor too high")} near {Place(worst.At.Feet)}",worst.At.GapCm,HealthLimits.FloorGapCm,g.Count(),worst.At.TimeMs,$"{g.Select(f=>(f.At.Player,f.At.LifeStartMs)).Distinct().Count()} separate lives have the same problem here{follows}",null,worst.At.Feet));
   }
  }
  foreach(var f in flags)if(!used.Contains(f))log.Add(Row(f,follows.Length>0?"needs eyes":"wrong","measured down from the recorded place"+follows));
 }
}

// The game names the bone every bullet hit and gives the world point. The drawn bone has to be there: the truth test for poses.
sealed class HitWatch(HealthLog log)
{
 internal sealed record Hit(long TimeMs,int Player,string Agent,string State,string Bone,double DistanceCm,Vector3D BodyOffset);
 readonly List<Hit> hits=[];internal IReadOnlyList<Hit> Hits=>hits;
 internal void Add(Hit h)
 {
  hits.Add(h);log.Look("hit-bone",h.DistanceCm);
  if(h.DistanceCm>HealthLimits.HitCm)log.Add(new("hit-bone","wrong","exact",h.TimeMs,h.TimeMs,h.Player,h.Agent,h.State+" / "+h.Bone,h.DistanceCm,HealthLimits.HitCm,1,h.TimeMs,$"the replay's hit point on {h.Bone} is {h.DistanceCm:0} cm from the drawn bone ({Side(h.BodyOffset)})"));
 }
 internal static string Side(Vector3D v)
 {
  var parts=new List<string>();if(Math.Abs(v.X)>=5)parts.Add($"{Math.Abs(v.X):0} cm {(v.X>0?"in front":"behind")}");if(Math.Abs(v.Y)>=5)parts.Add($"{Math.Abs(v.Y):0} cm {(v.Y>0?"left":"right")}");if(Math.Abs(v.Z)>=5)parts.Add($"{Math.Abs(v.Z):0} cm {(v.Z>0?"above":"below")}");
  return parts.Count==0?"no clear direction":string.Join(", ",parts);
 }
 // One wrong angle or a shifted root moves every hit of an agent the same way: one row with the direction instead of one row per hit.
 internal void Finish()
 {
  var groups=hits.GroupBy(h=>(h.Agent,h.State)).ToArray();
  foreach(var g in groups.Length<3?groups:groups.Concat(hits.GroupBy(_=>(Agent:"",State:"all agents"))))
  {
   var all=g.ToArray();if(all.Length<HealthLimits.HitCount){log.Skip("hit-offset","fewer than 5 hits of this agent and state",all.Length);continue;}
   log.Checked("hit-offset",all.Length);var median=HealthRules.Median(all.Select(h=>h.DistanceCm));
   var side=new Vector3D(HealthRules.Median(all.Select(h=>h.BodyOffset.X)),HealthRules.Median(all.Select(h=>h.BodyOffset.Y)),HealthRules.Median(all.Select(h=>h.BodyOffset.Z)));
   var worst=all.MaxBy(h=>h.DistanceCm)!;
   if(median>HealthLimits.HitMedianCm||side.Length>HealthLimits.HitOffsetCm)
    log.Add(new("hit-offset","wrong","exact",all.Min(h=>h.TimeMs),all.Max(h=>h.TimeMs),-1,g.Key.Agent,g.Key.State,median>HealthLimits.HitMedianCm?median:side.Length,median>HealthLimits.HitMedianCm?HealthLimits.HitMedianCm:HealthLimits.HitOffsetCm,all.Length,worst.TimeMs,$"median {median:0} cm; the hits lie {Side(side)} of the drawn bones"));
  }
 }
}

// A body's joints over time: the built-in default pose, a pose that does not change while running, and torn joints.
sealed class PoseWatch(HealthLog log)
{
 internal sealed record Sample(long TimeMs,int Player,string Agent,double LimbTurnDeg,double[] LimbAngles,double SpeedCmPerS,bool Air,double LeastScale,double MostScale,string Clip);
 readonly Dictionary<int,(long Time,int Run)> bind=[];
 internal void Add(Sample s,string rule="bind-pose")
 {
  log.Look(rule,s.LimbTurnDeg);
  if(s.LimbTurnDeg<HealthLimits.BindTurnDeg)
  {
   var run=bind.TryGetValue(s.Player,out var old)&&s.TimeMs-old.Time<=HealthLimits.MergeGapMs?old.Run+1:1;bind[s.Player]=(s.TimeMs,run);
   if(run>=2)log.Add(new(rule,"wrong","exact",s.TimeMs,s.TimeMs,s.Player,s.Agent,s.Clip.Length>0?s.Clip:"no animation",s.LimbTurnDeg,HealthLimits.BindTurnDeg,1,s.TimeMs,$"no arm or leg joint is turned more than {s.LimbTurnDeg:0.0} degrees from the model's built-in pose"));
  }
  else bind.Remove(s.Player);
  if(rule!="bind-pose")return;
  log.Checked("joint-scale");if(s.LeastScale<HealthLimits.ScaleLeast||s.MostScale>HealthLimits.ScaleMost){var low=s.LeastScale<HealthLimits.ScaleLeast;log.Add(new("joint-scale","wrong","exact",s.TimeMs,s.TimeMs,s.Player,s.Agent,"joint size",low?s.LeastScale:s.MostScale,low?HealthLimits.ScaleLeast:HealthLimits.ScaleMost,1,s.TimeMs,"a joint of the drawn body is scaled far away from 1"));}
 }
 // Two moments of one stride. Looked at half a second apart, a runner is back in the same step, so the second moment has to come much sooner.
 internal const int StrideMs=140;
 // An ability movement can hold its last frame for a moment, so the legs have to stay still for a second such time as well.
 internal void Stride(Sample first,Sample then,Func<Sample?> later)
 {
  if(first.Air||then.Air||first.SpeedCmPerS<=HealthLimits.FrozenSpeed||then.SpeedCmPerS<=HealthLimits.FrozenSpeed||first.LimbAngles.Length==0||first.LimbAngles.Length!=then.LimbAngles.Length)return;
  var moved=first.LimbAngles.Zip(then.LimbAngles,(a,b)=>Math.Abs(a-b)).Max();log.Look("frozen",moved);
  if(moved>=HealthLimits.FrozenTurnDeg||later() is not { } last||last.Air||last.SpeedCmPerS<=HealthLimits.FrozenSpeed||last.LimbAngles.Length!=first.LimbAngles.Length)return;moved=Math.Max(moved,first.LimbAngles.Zip(last.LimbAngles,(a,b)=>Math.Abs(a-b)).Max());then=last;
  if(moved<HealthLimits.FrozenTurnDeg)log.Add(new("frozen","wrong","exact",first.TimeMs,then.TimeMs,first.Player,first.Agent,"running without leg movement",moved,HealthLimits.FrozenTurnDeg,1,first.TimeMs,$"moving at {first.SpeedCmPerS:0} cm/s, no joint turned more than {moved:0.00} degrees in {then.TimeMs-first.TimeMs} ms"));
 }
}

// Aiming down sights in first person: no sight or scope part drawn for longer than a moment.
sealed class SightWatch(HealthLog log)
{
 readonly Dictionary<int,(string Gun,long Start,long Last)> open=[];readonly HashSet<string> told=new(StringComparer.Ordinal);
 // expected = this gun is known to have a sight part of its own; without it only iron sights can be there and a person has to look.
 internal void Add(long time,int player,string agent,string gun,double ads,int sightParts,bool inspecting,bool expected)
 {
  if(ads<HealthLimits.AdsFull||inspecting){open.Remove(player);return;}
  log.Checked("sight");if(sightParts>0){open.Remove(player);return;}
  (string Gun,long Start,long Last) run=open.TryGetValue(player,out var old)&&old.Gun==gun&&time-old.Last<=HealthLimits.MergeGapMs?(gun,old.Start,time):(gun,time,time);open[player]=run;
  if(time-run.Start<HealthLimits.AdsRunMs||!told.Add(gun))return;
  log.Once(new("sight",expected?"missing":"needs eyes",expected?"exact":"unknown",run.Start,time,player,agent,gun,0,1,1,time,expected?"aiming without the sight this gun has":"no separate sight part; iron sights may be all this gun has"));
 }
}

// Fully aimed and standing still: the sight sits on the crosshair and nothing solid is in the middle of the picture.
static class SightRules
{
 // off: how far the aiming point is from the middle, as a part of the picture's width; null = this gun has none. cover: what a look through the middle meets.
 internal static void Look(HealthLog log,long time,int player,string agent,string gun,double? off,AimView.Cover cover)
 {
  if(off is { } far){log.Look("sight-line",far);if(far>HealthLimits.SightOff)log.Once(new("sight-line","wrong","exact",time,time,player,agent,gun,far,HealthLimits.SightOff,1,time,"the point the eye looks through is beside the crosshair"));}
  else log.Skip("sight-line","this gun has no aiming point of its own");
  log.Checked("sight-cover");if(cover.Covered>0)log.Once(new("sight-cover","wrong","exact",time,time,player,agent,gun,cover.Covered,0,cover.Rays,time,$"{cover.Covered} of {cover.Rays} looks through the middle meet the gun, {cover.NearestCm:0.0} cm in front of the eye"));
 }
}

// Shots, kills, gun changes and reloads: every recorded one needs its visible answer. The lookups are the app's own.
static class EventRules
{
 internal sealed record Shot(long TimeMs,int Player,string Agent,string Gun,int FireLayers,bool Shown);
 internal static void Fire(HealthLog log,Shot s)
 {
  if(!s.Shown){log.Skip("shot","the shooter has no body at this moment (ability flight, controlled creature or a gap in the recording)");return;}
  log.Checked("shot");if(s.FireLayers==0)log.Add(new("shot","missing","exact",s.TimeMs,s.TimeMs,s.Player,s.Agent,s.Gun,0,1,1,s.TimeMs,"30 ms after the recorded shot the body plays no firing movement"));
 }
 internal static void Kill(HealthLog log,long time,int victim,string agent,bool dead,string clip,bool sameRoundLater,bool bodyLater)
 {
  log.Checked("kill");
  if(!dead)log.Add(new("kill","wrong","exact",time,time,victim,agent,"victim still standing",null,null,1,time+200,"200 ms after the recorded death the body is not falling"));
  else if(clip.Length==0)log.Add(new("kill","missing","exact",time,time,victim,agent,"no death animation",null,null,1,time+200,"the body has no death animation"));
  if(!sameRoundLater){log.Skip("corpse-gone","the round ended within 3 s");return;}
  log.Checked("corpse-gone");if(!bodyLater)log.Add(new("corpse-gone","missing","exact",time,time+3000,victim,agent,"dead body",null,null,1,time+3000,"3 s after the death, in the same round, no body is shown"));
 }
 internal static void Equip(HealthLog log,long time,int player,string agent,string recorded,string? expected,string drawn,bool clip)
 {
  if(expected is null){log.Skip("equip","ability or other item without a gun model");return;}
  log.Checked("equip");
  if(drawn!=expected)log.Add(new("equip","wrong","exact",time,time,player,agent,recorded,null,null,1,time+300,$"300 ms after the change the body holds {(drawn.Length==0?"nothing":drawn)} instead of {expected}"));
  else if(!clip)log.Add(new("equip","missing","exact",time,time,player,agent,recorded+" without a draw movement",null,null,1,time+150,"the gun appears in the hands without its drawing animation"));
 }
 internal static void Reload(HealthLog log,long start,long end,int player,string agent,string gun,bool action)
 {log.Checked("reload");if(!action)log.Add(new("reload","missing","exact",start,end,player,agent,gun,null,null,1,(start+end)/2,"in the middle of the recorded reload the body plays no reload"));}
 // held = the gun the app shows 50 ms before the kill, killed = the gun the replay names for it.
 internal static void KillGun(HealthLog log,long time,int player,string agent,string? held,string? killed)
 {
  if(killed is null){log.Skip("kill-gun","killed by an ability, the spike or a fall");return;}
  log.Checked("kill-gun");if(held!=killed)log.Add(new("kill-gun","wrong","exact",time,time,player,agent,killed,null,null,1,time-50,$"the replay says killed with {killed}, the app shows {held??"no gun"} in the hands"));
 }
}

// Rules on one small picture. Depth in cm along the view (0 or negative = nothing there), Direction = surface direction of unit length,
// Group = what covers the pixel (0 nothing, 1 map, 2 players, 3 own hands and gun, 4 effects). Rows run top-down.
sealed record HealthPicture(int Width,int Height,double VerticalFov,double PitchDeg,byte[] Bgra,float[] Depth,float[] Normals,byte[] Group);
static class PictureRules
{
 internal sealed record Patch(int Pixels,int X,int Y,int Left,int Top,int Right,int Bottom);
 // The largest connected area for which the test holds.
 internal static Patch? Largest(int w,int h,Func<int,bool> test)
 {
  Patch? best=null;foreach(var patch in Patches(w,h,test))if(best is null||patch.Pixels>best.Pixels)best=patch;return best;
 }
 internal static IEnumerable<Patch> Patches(int w,int h,Func<int,bool> test)
 {
  var seen=new bool[w*h];var stack=new Stack<int>();
  for(var i=0;i<seen.Length;i++)
  {
   if(seen[i]||!test(i))continue;seen[i]=true;stack.Push(i);int n=0,left=w,top=h,right=0,bottom=0;long sx=0,sy=0;
   while(stack.TryPop(out var p))
   {
    int x=p%w,y=p/w;n++;sx+=x;sy+=y;left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
    void Go(int q){if(!seen[q]&&test(q)){seen[q]=true;stack.Push(q);}}
    if(x>0)Go(p-1);if(x<w-1)Go(p+1);if(y>0)Go(p-w);if(y<h-1)Go(p+w);
   }
   yield return new(n,(int)(sx/n),(int)(sy/n),left,top,right,bottom);
  }
 }
 // How far a picture row looks up (positive) or down, at the picture's centre column.
 internal static double RowPitch(HealthPicture p,int y){var f=Math.Tan(p.VerticalFov*Math.PI/360);return p.PitchDeg+Math.Atan(f*(1-2*(y+.5)/p.Height))*180/Math.PI;}
 // inside(x,y) = the pixel's view ray meets foot level inside the played area, so there has to be ground.
 internal static Patch? Hole(HealthPicture p,Func<int,int,bool> inside)
 {
  var below=Enumerable.Range(0,p.Height).Select(y=>RowPitch(p,y)<HealthLimits.PictureHorizonDeg).ToArray();
  var best=Largest(p.Width,p.Height,i=>below[i/p.Width]&&p.Group[i]==0&&!(p.Depth[i]>0)&&inside(i%p.Width,i/p.Width));
  return best is not null&&best.Pixels>HealthLimits.PictureHoleShare*p.Width*p.Height?best:null;
 }
 static bool Valid(HealthPicture p,int i){double x=p.Normals[i*3],y=p.Normals[i*3+1],z=p.Normals[i*3+2];var l=x*x+y*y+z*z;return double.IsFinite(l)&&l is >.25 and <2.25;}
 internal static Patch? Black(HealthPicture p)
 {
  var level=HealthLimits.PictureBlackLevel;
  var best=Largest(p.Width,p.Height,i=>p.Group[i]==1&&p.Depth[i]>0&&p.Bgra[i*4]<=level&&p.Bgra[i*4+1]<=level&&p.Bgra[i*4+2]<=level&&Valid(p,i));
  return best is not null&&best.Pixels>HealthLimits.PictureBlackShare*p.Width*p.Height?best:null;
 }
 // Dark squares that stand apart: particles drawn without their picture or shape. The players and the gun can be dark in truth.
 internal static Patch[] BlackSquares(HealthPicture p)
 {
  var level=HealthLimits.PictureSquareLevel;var found=Patches(p.Width,p.Height,i=>p.Group[i]is not(2 or 3)&&p.Bgra[i*4]<=level&&p.Bgra[i*4+1]<=level&&p.Bgra[i*4+2]<=level).Where(q=>{double x=q.Right-q.Left+1,y=q.Bottom-q.Top+1;return q.Pixels>=HealthLimits.PictureSquarePixels&&q.Pixels>=.7*x*y&&x/y is >.6 and <1.7;}).ToArray();
  return found.Length>=HealthLimits.PictureSquares?found:[];
 }
 internal static double BadNormals(HealthPicture p){var surface=0;var bad=0;for(var i=0;i<p.Group.Length;i++)if(p.Group[i]==1&&p.Depth[i]>0){surface++;if(!Valid(p,i))bad++;}return surface==0?0:bad/(double)p.Group.Length;}
 internal static double Share(HealthPicture p,int group)=>p.Group.Count(g=>g==group)/(double)p.Group.Length;
 internal sealed record Expect(string Name,long TimeMs,int Player,string Agent,bool ClearPlayer,bool OwnHands,Func<int,int,bool> Ground,bool FlatMap,string? File,bool Scope=false);
 internal static void Check(HealthLog log,HealthPicture p,Expect e)
 {
  void Bad(string rule,string severity,string subject,double value,double limit,string evidence)=>log.Add(new(rule,severity,"exact",e.TimeMs,e.TimeMs,e.Player,e.Agent,subject+" ("+e.Name+")",value,limit,1,e.TimeMs,evidence,e.File));
  double all=p.Width*p.Height;string Where(Patch q)=>$"around {q.X*100/p.Width}% from the left, {q.Y*100/p.Height}% from the top";
  if(e.FlatMap)foreach(var rule in new[]{"picture-hole","picture-normals"})log.Skip(rule,"the flat stand-in map is shown");
  else
  {
   log.Checked("picture-hole");if(Hole(p,e.Ground) is { } hole)Bad("picture-hole","needs eyes","hole in the map or a real drop",hole.Pixels/all,HealthLimits.PictureHoleShare,"nothing is drawn below the horizon inside the played area, "+Where(hole));
   log.Checked("picture-normals");var broken=BadNormals(p);if(broken>HealthLimits.PictureNormalShare)Bad("picture-normals","wrong","broken shading",broken,HealthLimits.PictureNormalShare,"map surfaces without a valid direction");
  }
  log.Checked("picture-black");if(Black(p) is { } black)Bad("picture-black","needs eyes","black patch",black.Pixels/all,HealthLimits.PictureBlackShare,"completely black surface "+Where(black));
  if(BlackSquares(p) is {Length:>0} squares)Bad("picture-black","needs eyes","dark squares",squares.Length,HealthLimits.PictureSquares,$"{squares.Length} separate dark squares, perhaps particles without their picture; the first "+Where(squares[0]));
  if(e.ClearPlayer){log.Checked("picture-body");var share=Share(p,2);if(share<HealthLimits.PictureBodyShare)Bad("picture-body","missing","player not in the picture",share,HealthLimits.PictureBodyShare,"a living player stands in clear view of this camera");}
  if(e.OwnHands)
  {
   log.Checked("picture-hands");var share=Share(p,3);if(share<HealthLimits.PictureHandsShare)Bad("picture-hands","missing","no hands or gun",share,HealthLimits.PictureHandsShare,"first person while a gun is held");
   if(e.Scope){log.Skip("picture-lens","the picture of a scope");return;}log.Checked("picture-lens");if(share>HealthLimits.PictureLensShare)Bad("picture-lens","wrong","gun fills the view",share,HealthLimits.PictureLensShare,"own hands or gun cover the picture");
  }
 }
}

// Where the match was played, in cells of one metre: where somebody walked, and the ground between two walked places near each other.
sealed class PlayedArea(IReadOnlySet<(int X,int Y)> walked)
{
 readonly Dictionary<(int,int),bool> known=[];
 internal bool Has(double x,double y)
 {
  var c=(X:(int)Math.Floor(x/100),Y:(int)Math.Floor(y/100));if(known.TryGetValue(c,out var v))return v;var most=(int)HealthLimits.PlayedBetweenM;
  int Reach(int dx,int dy){for(var i=1;i<most;i++)if(walked.Contains((c.X+dx*i,c.Y+dy*i)))return i;return most;}
  return known[c]=walked.Contains(c)||new[]{(1,0),(0,1),(1,1),(1,-1)}.Any(d=>Reach(d.Item1,d.Item2)+Reach(-d.Item1,-d.Item2)<=most);
 }
}

// Walks a match at even steps. A walk that would take longer than allowed looks at every second moment instead (never at fewer recorded
// events), and says so. A moment that cannot be computed is a fault of its own and does not stop the walk.
static class HealthWalk
{
 internal sealed record Result(int Moments,int StepMs,double Seconds);
 internal static bool Try(HealthLog log,string what,long time,Action look)
 {
  log.Checked("error");
  try{look();return true;}
  catch(Exception e)when(e is not OutOfMemoryException)
  {
   log.Once(new("error","missing","exact",time,time,-1,"",$"{what}: {e.GetType().Name}",null,null,1,time,Plain(e.Message)+(e.StackTrace?.Split('\n').FirstOrDefault(l=>l.Contains("ValorantMvm",StringComparison.Ordinal))?.Trim() is { } line?" ["+Plain(line)+"]":"")));return false;
  }
 }
 // Folders and long numbers (which could be ids) stay out of the report.
 internal static string Plain(string text)
 {
  var kept=System.Text.RegularExpressions.Regex.Replace(text,@"[A-Za-z]:\\(?:[^\\\r\n:'""]+\\)*","");kept=System.Text.RegularExpressions.Regex.Replace(kept,@"[0-9a-fA-F]{12,}","#");
  return kept.Length>240?kept[..240]+"...":kept;
 }
 internal static Result Run(string what,long first,long last,int stepMs,int largestStepMs,double budgetSeconds,Func<double> seconds,Action<long> visit,HealthLog log,ICollection<string> cut)
 {
  var began=seconds();var done=0;var step=stepMs;var mark=began;var slow=0;
  for(var t=first;t<=last;t+=step)
  {
   Try(log,what,t,()=>visit(t));done++;if(done%20!=0||step*2>largestStepMs)continue;
   // The first moments also load what the match needs, and one hiccup is no pace: only two slow stretches after the first one count.
   var now=seconds();var pace=(now-mark)/20;mark=now;slow=done>20&&now-began+pace*((last-t)/step)>budgetSeconds?slow+1:0;if(slow<2)continue;
   step*=2;slow=0;t=first+(t-first)/step*step;cut.Add($"{what}: every {step} ms instead of {step/2} ms from {HealthRules.Clock(t)} on, to stay within {budgetSeconds:0} s");
  }
  return new(done,step,seconds()-began);
 }
}

// The floor under a point, from the shown map's own triangles (vertical lines only). Cells are filled when something first stands there.
sealed class FloorMap(IEnumerable<System.Windows.Media.Media3D.MeshGeometry3D> meshes)
{
 const double Cell=100;internal const double CapsuleCm=25,BodyCm=42,StepCm=60,HeadCm=170;const int Block=8;
 readonly (Rect3D Bounds,MeshGeometry3D Mesh)[] leaves=[..meshes.Where(m=>m.TriangleIndices.Count>=3).Select(m=>(m.Bounds,m))];
 readonly record struct Tri(float Ax,float Ay,float Az,float Bx,float By,float Bz,float Cx,float Cy,float Cz);
 readonly Dictionary<(int,int),Tri[]?> cells=[];readonly HashSet<(int,int)> blocks=[];readonly Dictionary<MeshGeometry3D,(Point3D[] P,int[] I)> open=new(ReferenceEqualityComparer.Instance);
 internal int Triangles {get;private set;}
 static int Index(double v)=>(int)Math.Floor(v/Cell);
 void Fill(int bx,int by)
 {
  if(!blocks.Add((bx,by)))return;double x0=bx*Block*Cell,y0=by*Block*Cell,x1=x0+Block*Cell,y1=y0+Block*Cell;var bins=new List<Tri>?[Block*Block];if(open.Count>400)open.Clear();
  foreach(var (b,mesh) in leaves)
  {
   if(b.X>x1||b.X+b.SizeX<x0||b.Y>y1||b.Y+b.SizeY<y0)continue;
   if(!open.TryGetValue(mesh,out var data)){var p=new Point3D[mesh.Positions.Count];mesh.Positions.CopyTo(p,0);var n=new int[mesh.TriangleIndices.Count];mesh.TriangleIndices.CopyTo(n,0);open[mesh]=data=(p,n);}
   for(var k=0;k+2<data.I.Length;k+=3)
   {
    var a=data.P[data.I[k]];var c=data.P[data.I[k+1]];var d=data.P[data.I[k+2]];
    double lx=Math.Min(a.X,Math.Min(c.X,d.X)),hx=Math.Max(a.X,Math.Max(c.X,d.X)),ly=Math.Min(a.Y,Math.Min(c.Y,d.Y)),hy=Math.Max(a.Y,Math.Max(c.Y,d.Y));if(lx>x1||hx<x0||ly>y1||hy<y0)continue;
    // Walls have no floor area and never carry a body.
    if(Math.Abs((c.X-a.X)*(d.Y-a.Y)-(d.X-a.X)*(c.Y-a.Y))<1e-3)continue;
    var tri=new Tri((float)a.X,(float)a.Y,(float)a.Z,(float)c.X,(float)c.Y,(float)c.Z,(float)d.X,(float)d.Y,(float)d.Z);
    for(var x=Math.Max(0,Index(lx)-bx*Block);x<=Math.Min(Block-1,Index(hx)-bx*Block);x++)for(var y=Math.Max(0,Index(ly)-by*Block);y<=Math.Min(Block-1,Index(hy)-by*Block);y++)(bins[y*Block+x]??=[]).Add(tri);
   }
  }
  for(var i=0;i<bins.Length;i++)if(bins[i] is { } list){cells[(bx*Block+i%Block,by*Block+i/Block)]=[..list];Triangles+=list.Count;}
 }
 // The highest surface on the vertical line through (x,y) between two heights, or null.
 internal double? Highest(double x,double y,double top,double bottom)
 {
  int cx=Index(x),cy=Index(y);Fill((int)Math.Floor(cx/(double)Block),(int)Math.Floor(cy/(double)Block));if(!cells.TryGetValue((cx,cy),out var list)||list is null)return null;double? best=null;
  foreach(var t in list)
  {
   double v0x=t.Bx-t.Ax,v0y=t.By-t.Ay,v1x=t.Cx-t.Ax,v1y=t.Cy-t.Ay,px=x-t.Ax,py=y-t.Ay,det=v0x*v1y-v1x*v0y;var u=(px*v1y-v1x*py)/det;var v=(v0x*py-px*v0y)/det;if(u<-1e-6||v<-1e-6||u+v>1+1e-6)continue;
   var z=t.Az+u*((double)t.Bz-t.Az)+v*((double)t.Cz-t.Az);if(z<=top&&z>=bottom&&(best is null||z>best))best=z;
  }
  return best;
 }
 static readonly (double X,double Y)[] rim=[..Enumerable.Range(0,16).Select(i=>(BodyCm*Math.Cos(i*Math.PI/8),BodyCm*Math.Sin(i*Math.PI/8)))];
 // How far the feet are above the floor (negative: below it), taking the best of five lines through the body's width; null = no floor at all.
 // Somebody at an edge stands on whatever the rim of the body still touches, so the rim is tried before the feet are called wrong.
 internal double? Gap(Point3D feet)
 {
  double? best=null;var around=new[]{(0d,0d),(CapsuleCm,0),(-CapsuleCm,0),(0,CapsuleCm),(0,-CapsuleCm)};
  foreach(var (x,y) in around)if(Highest(feet.X+x,feet.Y+y,feet.Z+StepCm,feet.Z-HealthLimits.FloorRangeCm) is { } z&&(best is null||Math.Abs(feet.Z-z)<Math.Abs(best.Value)))best=feet.Z-z;
  if(best is { } good&&Math.Abs(good)<=HealthLimits.FloorGapCm)return best;
  foreach(var (x,y) in rim)if(Highest(feet.X+x,feet.Y+y,feet.Z+StepCm,feet.Z-HealthLimits.FloorGapCm) is { } z&&Math.Abs(feet.Z-z)<=HealthLimits.FloorGapCm)return feet.Z-z;
  // Deeper in the ground than a step: a surface between the knees and the head, on all lines, is the floor the body is under.
  double? above=null;var found=0;foreach(var (x,y) in around)if(Highest(feet.X+x,feet.Y+y,feet.Z+HeadCm,feet.Z+StepCm) is { } z){found++;if(above is null||z<above)above=z;}
  return found==around.Length&&(best is null||best>HealthLimits.FloorGapCm)?feet.Z-above:best;
 }
}
