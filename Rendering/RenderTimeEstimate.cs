namespace ValorantMvm;

// Calibration from a completed export or preview frame (never the banded Rendered viewport), rather than a hardware-independent guess.
// Per frame: preparation without the one-time scene build, dynamic geometry, resolve, and the measured cost per pixel sample times the
// samples the adaptive sampler is expected to spend: pixels that converged in the calibration frame keep their measured mean, the rest
// run to the budget. Low-noise samples cost LowNoiseSampleCost times a plain sample. Checked against the measured Haven shot in
// --verify-render-speed. MVM_RENDER_ESTIMATE_OFF=1 = previous estimate (cold preparation every frame, whole budget, any trace).
sealed record RenderTimeEstimate(int Width,int Height,int Samples,long PixelSamples,bool Adaptive,double SamplingSeconds,double PrepareSeconds,double DynamicSeconds,double ResolveSeconds)
{
 // Haven shot, 1920x1080, RTX 5060: 31.9 (256) and 32.3 (384) ns per Low-noise pixel sample against 28.4 ns plain (512).
 public const double LowNoiseSampleCost=1.13;
 public bool LowNoise{get;init;}public long ConvergedPixels{get;init;}public double OneTimeSeconds{get;init;}
 static bool Legacy=>Environment.GetEnvironmentVariable("MVM_RENDER_ESTIMATE_OFF")=="1";
 public double MeasuredSeconds=>PrepareSeconds+DynamicSeconds+SamplingSeconds+ResolveSeconds;
 public double MeanSamplesPerPixel=>PixelSamples/((double)Width*Height);
 public static RenderTimeEstimate? FromMetrics(object? metrics)
 {
  if(metrics is not GpuWorldRenderer.TracePerformance p||p.Width<=0||p.Height<=0||p.Samples<=0||p.Adaptive is not {} adaptive)return null;
  static bool Valid(double value)=>double.IsFinite(value)&&value>=0;
  if(!Valid(p.PrepareMs)||!Valid(p.DynamicMs)||!Valid(p.SamplingMs)||p.SamplingMs<=0||!Valid(p.GpuSamplingMs)||!Valid(p.SynchronizationMs)||!Valid(p.ResolveMs))return null;
  var legacy=Legacy;if(p.Interactive&&!legacy)return null;
  var pixels=(long)p.Width*p.Height;var maximum=(double)pixels*p.Samples;
  var samples=adaptive.Enabled?adaptive.PixelSamples:maximum;
  if(samples<=0||samples>maximum||samples>long.MaxValue)return null;
  var oneTime=legacy||!Valid(p.OneTimeMs)?0:Math.Min(p.OneTimeMs,p.PrepareMs);
  // SynchronizationMs is included in SamplingMs; adding it again would count GPU waits twice.
  return new(p.Width,p.Height,p.Samples,(long)samples,adaptive.Enabled,Math.Max(p.SamplingMs,p.GpuSamplingMs)/1000,(p.PrepareMs-oneTime)/1000,p.DynamicMs/1000,p.ResolveMs/1000)
   {LowNoise=p.LowNoise,ConvergedPixels=adaptive.Enabled?Math.Clamp(adaptive.ConvergedPixels,0,pixels):0,OneTimeSeconds=oneTime/1000};
 }
 // Mean samples per pixel for a budget. Converged pixels stopped early at a mean the frame measured; the others ran to its budget.
 public double ExpectedMeanSamples(int budget,bool adaptive)
 {
  if(!adaptive||!Adaptive||ConvergedPixels<=0)return budget;
  double pixels=(double)Width*Height,c=ConvergedPixels/pixels;var converged=Math.Clamp((PixelSamples-(pixels-ConvergedPixels)*(double)Samples)/ConvergedPixels,0,Samples);
  return c*Math.Min(converged,budget)+(1-c)*budget;
 }
 public double SecondsFor(int width,int height,int sampleBudget)=>SecondsFor(width,height,sampleBudget,LowNoise,Adaptive);
 public double SecondsFor(int width,int height,int sampleBudget,bool lowNoise,bool adaptive)
 {
  if(width<=0||height<=0||sampleBudget<=0)return double.NaN;
  var scale=(double)width*height/((double)Width*Height);
  if(Legacy)return PrepareSeconds+DynamicSeconds+ResolveSeconds*scale+SamplingSeconds*((double)width*height*sampleBudget/PixelSamples);
  var perSample=SamplingSeconds/PixelSamples*(lowNoise==LowNoise?1:lowNoise?LowNoiseSampleCost:1/LowNoiseSampleCost);
  return PrepareSeconds+DynamicSeconds+ResolveSeconds*scale+perSample*width*height*ExpectedMeanSamples(sampleBudget,adaptive);
 }
}
