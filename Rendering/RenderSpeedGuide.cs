namespace ValorantMvm;

// The speed/quality curve shown beside Samples. Time is linear in samples. Grain is an estimate, never a measurement of the frame being
// rendered: PSNR against a 4096-sample render of the Haven Jett frame (2004478 ms, player 8, 1280x720), fixed sampling: 32 = 29.1 dB,
// 64 = 32.3, 128 = 36.5, 256 = 40.6; Low-noise 30.7 / 34.6 / 38.7 / 41.7. Other counts interpolate on log2(samples) and extrapolate
// with the end slopes. The grade names follow what that frame looks like: 128 fixed samples still show dark speckle in the shadowed floor.
// Depth of field, night, rain and a raised Noise limit add grain the estimate does not see.
static class RenderSpeedGuide
{
 internal static readonly (int Samples,double Db,double LowNoiseDb)[] Curve=[(32,29.1,30.7),(64,32.3,34.6),(128,36.5,38.7),(256,40.6,41.7)];
 // Haven Jett frame at 1280x720: 14.4-16.5 ms per sample at full clocks (--verify-trace-speed-gpu, the 128-sample adaptive still), 20-24 ms
 // in the interleaved 64-sample runs and about 40 ms when the driver holds the memory clock low. The estimate takes the slower state
 // (23 M pixel samples/s); a previewed frame replaces it.
 internal const double PixelSamplesPerSecond=23e6;
 internal const double FrameOverheadSeconds=.5;// dynamic geometry, BVH and resolve per traced frame
 internal static double EstimatedDb(int samples,bool lowNoise)
 {
  double Db(int i)=>lowNoise?Curve[i].LowNoiseDb:Curve[i].Db;var x=Math.Log2(Math.Max(1,samples));
  var i=0;while(i<Curve.Length-2&&x>Math.Log2(Curve[i+1].Samples))i++;
  double x0=Math.Log2(Curve[i].Samples),x1=Math.Log2(Curve[i+1].Samples);return Db(i)+(Db(i+1)-Db(i))*(x-x0)/(x1-x0);
 }
 internal static string Grain(int samples,bool lowNoise)
 {
  var db=EstimatedDb(samples,lowNoise);
  return db<31?"Heavy grain":db<35?"Visible grain":db<40?"Light grain":db<43?"Clean":"Very clean";
 }
 internal static double Seconds(int width,int height,int samples)=>width*(double)height*samples/PixelSamplesPerSecond+FrameOverheadSeconds;
 internal static string Expected(int width,int height,int samples,bool lowNoise,RenderTimeEstimate? measured,bool adaptive=true)
 {
  if(samples<=0)return "Live renderer · no grain";
  var seconds=measured?.SecondsFor(width,height,samples,lowNoise,adaptive) is double s&&double.IsFinite(s)?s:Seconds(width,height,samples);
  return $"{Grain(samples,lowNoise)} (estimate) · about {RenderSettings.Duration(seconds)} per frame{(measured is null?"":" (measured)")}";
 }
}
