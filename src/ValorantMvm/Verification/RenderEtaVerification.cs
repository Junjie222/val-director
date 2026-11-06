namespace ValorantMvm;

static class RenderEtaVerification
{
 public static void Verify(Action<string,bool> check)
 {
  static TimeSpan S(double seconds)=>TimeSpan.FromSeconds(seconds);
  static bool Near(double? actual,double expected)=>actual is {} value&&Math.Abs(value-expected)<1e-6;
  var eta=new RenderEta();
  eta.Observe(0,393,S(0));eta.Observe(1,393,S(60));
  check("First frame calibrates without extrapolating startup",eta.SecondsPerUnit is null&&eta.Remaining(S(60)) is null);
  eta.Observe(2,393,S(70));
  check("60s startup then 10s frame measures 10s steady speed",Near(eta.SecondsPerUnit,10)&&Near(eta.Remaining(S(70))?.TotalSeconds,3910));
  eta.Observe(3,393,S(80));
  check("Constant frame time remains stable",Near(eta.SecondsPerUnit,10)&&Near(eta.Remaining(S(80))?.TotalSeconds,3900));
  check("Clock cannot count an unfinished frame down to zero",Near(eta.Remaining(S(90))?.TotalSeconds,3900));
  check("Stalled frame increases remaining instead of becoming optimistic",Near(eta.Remaining(S(180))?.TotalSeconds,3990));
  eta.Observe(4,393,S(180));
  check("Real slow frames are retained in rolling cost",Near(eta.SecondsPerUnit,40));
  for(var i=5;i<=12;i++)eta.Observe(i,393,S(180+(i-4)*10));
  check("Rolling window eventually replaces old scene timing",Near(eta.SecondsPerUnit,10));
  eta.Reset();eta.Observe(1,1,S(60));
  check("Single frame completion needs no calibration",eta.Remaining(S(60))==TimeSpan.Zero);
  eta.Reset();eta.Observe(1,20,S(10));eta.Observe(2,20,S(20));eta.Observe(2,20,S(40));
  check("Duplicate counts do not become speed observations",Near(eta.SecondsPerUnit,10)&&Near(eta.Remaining(S(40))?.TotalSeconds,190));
  eta.Reset();
  check("New job clears previous speed and remaining",eta.SecondsPerUnit is null&&eta.Remaining(S(0)) is null);
  eta.Observe(1,0,S(0));eta.Observe(2,0,S(0));
  check("Unknown total and zero durations produce no infinity or zero-speed estimate",eta.SecondsPerUnit is null&&eta.Remaining(S(0)) is null);
  eta.Reset();eta.Observe(-1,10,S(-5));eta.Observe(1,10,S(0));eta.Observe(2,10,S(0));
  check("Invalid counts and zero interval never produce NaN",eta.SecondsPerUnit is null&&eta.Remaining(S(0)) is null);
  eta.Reset();eta.Observe(1,10,S(60));eta.Observe(2,10,S(70));eta.Observe(1,10,S(2));
  check("Rewound stream discards previous job timing",eta.SecondsPerUnit is null&&eta.Remaining(S(2)) is null);
 }
}
