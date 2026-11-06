namespace ValorantMvm;

// Exact integration of dv/dt = response * (target - v). Unlike Euler damping,
// both the final velocity and distance are independent of presentation cadence.
internal static class CameraMotion
{
 public static (double Velocity,double Displacement) Integrate(double velocity,double target,double elapsedSeconds,double response=12)
 {
  if(!double.IsFinite(velocity)||!double.IsFinite(target)||!double.IsFinite(elapsedSeconds)||elapsedSeconds<0||!double.IsFinite(response)||response<=0)
   throw new ArgumentOutOfRangeException(nameof(elapsedSeconds),"Camera integration needs finite motion, nonnegative elapsed time and a positive response.");
  var decay=Math.Exp(-response*elapsedSeconds);
  // Avoid cancellation of 1-exp(-x) for very small presentation intervals.
  var x=response*elapsedSeconds;var blend=x<1e-5?x*(1-x/2+x*x/6-x*x*x/24):1-decay;
  return (target+(velocity-target)*decay,target*elapsedSeconds+(velocity-target)*blend/response);
 }
}
