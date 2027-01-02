using System.Numerics;
using System.Text.Json;
namespace ValorantMvm;

// Cosmetic presentation only. Recorded aim and attack vectors are never inputs to an invented
// recoil pattern. Native component values are retained; missing runtime equations are diagnosed.
internal sealed class PovRecoil
{
 internal readonly record struct State(Matrix4x4 Weapon,double PitchDeg,int Impulses,string Evidence);
 sealed record Key(double Time,double Value,string Mode,double Arrive,double Leave);
 sealed record Profile(double Punch,double AdsPunch,double Height,double Rotation,double Recovery,double MinPop,Key[] Pop,string PopSource);
 readonly MatchData match;readonly Dictionary<string,Profile> profiles=new(StringComparer.Ordinal);
 internal const string Evidence="Native punch/pop parameters and recovered curve keys; source-informed cosmetic reconstruction: external/inline curve selection, centimetre/degree mapping, unit-mass aim-spring punch response and pop time reparameterization inferred; no gameplay aim recoil, spread, random yaw or ambient shake added";
 internal PovRecoil(string directory,MatchData source)
 {
  match=source;var path=Path.Combine(directory,"pov-recoil-profiles.json");
  if(File.Exists(path))
  {
   using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"pov-manifest.json")));var descriptor=manifest.RootElement.GetProperty("recoil_profiles");
   if(descriptor.GetProperty("file").GetString()!="pov-recoil-profiles.json")throw new InvalidDataException("Unexpected POV recoil profile path.");
   using var json=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(path,descriptor.GetProperty("sha256").GetString()!,2<<20));
   if(json.RootElement.GetProperty("schema").GetString()!="mvm-pov-recoil-profiles-1")throw new InvalidDataException("Unsupported POV recoil profile schema.");
   static double Number(JsonElement row,string name,double fallback=0)=>row.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.Number?value.GetDouble():fallback;
   static Key[] Keys(JsonElement curve)=>curve.EnumerateArray().Select(k=>new Key(Number(k,"time"),Number(k,"value"),k.TryGetProperty("interp",out var mode)?mode.GetString()??"":"",Number(k,"arrive_tangent"),Number(k,"leave_tangent"))).OrderBy(k=>k.Time).ToArray();
   var externalCurves=new Dictionary<string,Key[]>(StringComparer.Ordinal);
   if(manifest.RootElement.TryGetProperty("native_recoil_curves",out var externalDescriptor))
   {
    var relative=externalDescriptor.GetProperty("file").GetString()!;var full=Path.GetFullPath(Path.Combine(directory,relative));if(Path.IsPathRooted(relative)||!full.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Native recoil curve path escapes the pack.");
    using var external=JsonDocument.Parse(ActorFixtureCatalog.ReadVerified(full,externalDescriptor.GetProperty("sha256").GetString()!,4<<20));if(external.RootElement.GetProperty("schema").GetString()!="mvm-native-recoil-curves-1")throw new InvalidDataException("Unsupported native recoil curve schema.");
    foreach(var curve in external.RootElement.GetProperty("curves").EnumerateArray())externalCurves.Add(curve.GetProperty("path").GetString()!,Keys(curve.GetProperty("keys")));
   }
   foreach(var row in json.RootElement.GetProperty("profiles").EnumerateArray())
   {
    var keys=row.TryGetProperty("pitch_pop_curve",out var curve)?Keys(curve):[];var popSource="inline native curve keys";
    if(row.TryGetProperty("pitch_pop_external_curve",out var reference)&&reference.ValueKind==JsonValueKind.Object&&reference.TryGetProperty("ObjectPath",out var objectPath))
    {var nativePath=objectPath.GetString()!;if(externalCurves.TryGetValue(nativePath,out var resolved)){keys=resolved;popSource="source-linked external curve "+nativePath+"; application selection remains reconstructed";}else popSource="unresolved external curve "+nativePath+"; inline fallback";}
    var recovery=Number(row,"recovery_seconds",.35);profiles.Add(row.GetProperty("weapon").GetString()!,new(Number(row,"punch"),Number(row,"ads_punch",Number(row,"punch")),Number(row,"height"),Number(row,"rotation"),Math.Clamp(recovery,.12,1),Number(row,"pitch_min_pop"),keys,popSource));
   }
  }
  AddFallbackProfiles();
 }
 // Machine-built POV packs (prepare_characters) do not carry pov-recoil-profiles.json yet; provide native-calibrated
 // fallback kick/pop profiles (negative rotation pitches muzzle UP because Sample() applies -profile.Rotation).
 void AddFallbackProfiles()
 {
  const string fallback="built-in fallback recoil profile";
  Key[] standardPop=[new(0,0,"RCIM_Linear",0,0),new(0.01,0.25,"RCIM_Cubic",-0.059356,-0.059356),new(1.0,0,"RCIM_Cubic",-0.520864,-0.520874)];
  Key[] lmgPop=[new(0,0,"RCIM_Cubic",7.689672,7.689682),new(0.05,0.125,"RCIM_Cubic",-0.037077,-0.037076),new(1.0,0,"RCIM_Cubic",-0.172203,-0.172203)];
  void Add(string code,double punch,double adsPunch,double height,double rotation,double recovery,double minPop,Key[]? pop=null)=>
   profiles.TryAdd(code,new(punch,adsPunch,height,rotation,recovery,minPop,pop??standardPop,fallback));
  Add("Revolver",-5.0,-5.0,-0.25,-2.0,.50,8.0);
  Add("BasePistol",-3.0,-3.0,-0.75,-4.0,.30,5.0);
  Add("Luger",-1.5,-1.5,-1.0,-4.0,.30,8.0);
  Add("Compact",-1.5,-1.5,-1.0,-4.0,.40,5.75);
  Add("AutoPistol",-2.0,-2.0,-0.75,-3.0,.30,4.5);
  Add("Slim",-4.0,-4.0,-0.5,-3.5,.40,6.0);
  Add("MP5",-2.75,-2.75,-0.25,-1.5,.45,4.0);
  Add("Vector",-2.5,-2.5,-0.25,-1.5,.35,4.0);
  Add("AK",-5.0,-5.0,0.0,-1.15,.375,5.0);
  Add("Carbine",-2.5,-2.5,0.0,-1.25,.35,5.0);
  Add("Burst",-5.0,-5.0,0.0,0.0,.35,5.0);
  Add("BattleRifle",-5.0,-1.25,0.0,-1.15,.40,4.0);
  Add("DMR",-7.5,-7.5,-0.1,-1.15,.295,8.0);
  Add("PumpShotgun",-4.5,-4.5,-0.5,-2.5,.48,6.0);
  Add("AutoShotgun",-3.5,-3.5,-0.5,-2.0,.36,5.0);
  Add("LMG",-3.0,-1.25,-0.5,-1.0,.65,6.0,lmgPop);
  Add("HMG",-3.5,-1.5,-0.5,-1.15,.65,6.0,lmgPop);
  Add("Boltsniper",0.0,0.0,0.0,0.0,.50,3.0);
  Add("Leversniper",0.0,0.0,0.0,0.0,.45,3.0);
  Add("DoubleSniper",0.0,0.0,0.0,0.0,.48,3.0);
 }
 static double Smooth(double x){x=Math.Clamp(x,0,1);return x*x*(3-2*x);}
 static double Curve(Key[] keys,double time)
 {
  if(keys.Length==0)return 0;if(time<=keys[0].Time)return keys[0].Value;
  for(var i=1;i<keys.Length;i++)if(time<=keys[i].Time)
  {
   var a=keys[i-1];var b=keys[i];var duration=b.Time-a.Time;if(duration<=0)return b.Value;var p=(time-a.Time)/duration;
   if(a.Mode.Contains("Constant",StringComparison.Ordinal))return a.Value;
   if(a.Mode.Contains("Cubic",StringComparison.Ordinal)){var p2=p*p;var p3=p2*p;return (2*p3-3*p2+1)*a.Value+(p3-2*p2+p)*duration*a.Leave+(-2*p3+3*p2)*b.Value+(p3-p2)*duration*b.Arrive;}
   return a.Value+(b.Value-a.Value)*p;
  }
  return keys[^1].Value;
 }
 static double Pop(Profile profile,double age)
 {
  if(age<=0||age>=profile.Recovery)return 0;
  if(profile.Pop.Length<2)return Smooth(age/.012)*Math.Pow(1-age/profile.Recovery,2);
  var peak=profile.Pop.MaxBy(k=>k.Value)!;var end=profile.Pop[^1].Time;var peakSeconds=Math.Clamp(peak.Time,.008,.04);
  var time=age<peakSeconds?peak.Time*age/peakSeconds:peak.Time+(end-peak.Time)*(age-peakSeconds)/(profile.Recovery-peakSeconds);
  return Math.Max(0,Curve(profile.Pop,time));
 }
 static double Punch(double age,double recovery,string weapon)
 {
  if(age<=0||age>=recovery)return 0;
  // Gun primary aim spring is 300/.75; native Gun_Zoomable overrides stiffness to 600.
  // Its actual runtime integration/order is absent, so the unit-mass impulse is explicit reconstruction.
  var stiffness=weapon is "AK" or "BattleRifle" or "Burst" or "Carbine" or "LMG" or "HMG" or "MP5" or "Vector" or "DMR" or "Boltsniper" or "Leversniper" or "DoubleSniper"?600d:300d;const double damping=.75;
  var omega=Math.Sqrt(stiffness);var wd=omega*Math.Sqrt(1-damping*damping);var peakTime=Math.Atan(wd/(damping*omega))/wd;var peak=Math.Exp(-damping*omega*peakTime)*Math.Sin(wd*peakTime);return Math.Exp(-damping*omega*age)*Math.Sin(wd*age)/peak*(1-Smooth((age-Math.Max(.05,recovery-.08))/.08));
 }
 // weaponScale scales the reconstructed weapon punch (POV feel Viewmodel kick); 1 leaves the native transform bit-identical.
 internal State Sample(int player,long time,string weapon,long segmentStart,long equipmentStart,double ads=0,double weaponScale=1)
 {
  if(!profiles.TryGetValue(weapon,out var profile)||match.Sample(player,time) is not{Alive:true})return new(Matrix4x4.Identity,0,0,Evidence);
  var sum=0d;var pop=0d;var count=0;
  foreach(var shot in ShotEvents.LoadBundled().ForPlayer(player))
  {
   if(shot.TimeMs>time)break;if(shot.TimeMs<Math.Max(segmentStart,equipmentStart)||time-shot.TimeMs>=profile.Recovery*1000||GeneralPovWeapon.EquipmentCode(shot.Weapon)!=weapon)continue;
   var age=(time-shot.TimeMs)/1000d;sum+=Punch(age,profile.Recovery,weapon);pop+=Pop(profile,age)*profile.MinPop;count++;
  }
  // Smooth bounded sums retain preceding impulses instead of restarting a whole-pose clip.
  var strength=2.5*Math.Tanh(sum/2.5);if(weaponScale!=1)strength*=weaponScale;var pitch=4.5*Math.Tanh(pop/4.5);
  var punch=profile.Punch+(profile.AdsPunch-profile.Punch)*Math.Clamp(ads,0,1);var transform=Matrix4x4.CreateRotationZ((float)(-profile.Rotation*strength*Math.PI/180))*Matrix4x4.CreateTranslation((float)(punch*strength*.01),(float)(profile.Height*strength*.01),0);
  return new(transform,pitch,count,Evidence+"; "+profile.PopSource);
 }
 internal State SampleShots(IReadOnlyList<long> shots,long time,string weapon,double ads=0,double weaponScale=1)
 {
  if(shots.Count==0||!profiles.TryGetValue(weapon,out var profile))return new(Matrix4x4.Identity,0,0,Evidence);
  var sum=0d;var pop=0d;var count=0;var sustain=0d;var burstIndex=0;long prevBurstShot=-1;
  var sustainWindow=Math.Max(profile.Recovery*1.45,.42);
  for(var i=0;i<shots.Count;i++)
  {
   var t=shots[i];if(t>time)break;
   var age=(time-t)/1000d;
   if(prevBurstShot>=0&&(t-prevBurstShot)/1000d<=sustainWindow)burstIndex=Math.Min(12,burstIndex+1);
   else burstIndex=0;
   prevBurstShot=t;
   if(age<sustainWindow)
   {
    var holdDecay=1-Smooth((age-.12)/Math.Max(.08,sustainWindow-.12));
    sustain=Math.Max(sustain,Math.Min(1,burstIndex/6d)*holdDecay);
   }
   if(age>=profile.Recovery)continue;
   sum+=Punch(age,profile.Recovery,weapon);pop+=Pop(profile,age)*profile.MinPop;count++;
  }
  if(count==0&&sustain<=1e-4)return new(Matrix4x4.Identity,0,0,Evidence);
  // Match native Sample() punch/rotation magnitudes so Director viewmodel kick stays grounded alongside
  // the native fire animation and captured ActorTrack camera recoil; weaponScale lets POV Feel dial it 0-200%.
  var strength=2.5*Math.Tanh(sum/2.5)+sustain*.25;if(weaponScale!=1)strength*=weaponScale;var pitch=4.5*Math.Tanh(pop/4.5);
  var punch=profile.Punch+(profile.AdsPunch-profile.Punch)*Math.Clamp(ads,0,1);
  var swayPhase=burstIndex>=4?Math.Sin((burstIndex-3)*.65)*sustain*weaponScale:0;
  var upDegrees=-profile.Rotation*strength+sustain*.55*weaponScale;
  var rotPitch=(float)(upDegrees*Math.PI/180);
  var rotYaw=(float)(swayPhase*.55*Math.PI/180);
  var rotRoll=(float)(-swayPhase*.75*Math.PI/180);
  var kickBack=punch*strength*.01;
  var liftY=(profile.Height*strength+sustain*.25*weaponScale)*.01;
  var transform=Matrix4x4.CreateRotationX(rotRoll)*Matrix4x4.CreateRotationY(rotYaw)*Matrix4x4.CreateRotationZ(rotPitch)
   *Matrix4x4.CreateTranslation((float)kickBack,(float)liftY,(float)(-swayPhase*.003));
  return new(transform,pitch,count,Evidence+"; "+profile.PopSource);
 }
}
