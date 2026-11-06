namespace ValorantMvm;

// Calibration from a completed traced frame, rather than a hardware-independent samples/second guess.
// The requested sample budget is an upper cost estimate when adaptive sampling is enabled.
sealed record RenderTimeEstimate(int Width,int Height,int Samples,long PixelSamples,bool Adaptive,double SamplingSeconds,double PrepareSeconds,double DynamicSeconds,double ResolveSeconds)
{
 public double MeasuredSeconds=>PrepareSeconds+DynamicSeconds+SamplingSeconds+ResolveSeconds;
 public double MeanSamplesPerPixel=>PixelSamples/((double)Width*Height);
 public static RenderTimeEstimate? FromMetrics(object? metrics)
 {
  if(metrics is not GpuWorldRenderer.TracePerformance p||p.Width<=0||p.Height<=0||p.Samples<=0||p.Adaptive is not {} adaptive)return null;
  static bool Valid(double value)=>double.IsFinite(value)&&value>=0;
  if(!Valid(p.PrepareMs)||!Valid(p.DynamicMs)||!Valid(p.SamplingMs)||p.SamplingMs<=0||!Valid(p.GpuSamplingMs)||!Valid(p.SynchronizationMs)||!Valid(p.ResolveMs))return null;
  var pixels=(long)p.Width*p.Height;var maximum=(double)pixels*p.Samples;
  var samples=adaptive.Enabled?adaptive.PixelSamples:maximum;
  if(samples<=0||samples>maximum||samples>long.MaxValue)return null;
  // SynchronizationMs is included in SamplingMs; adding it again would count GPU waits twice.
  return new(p.Width,p.Height,p.Samples,(long)samples,adaptive.Enabled,Math.Max(p.SamplingMs,p.GpuSamplingMs)/1000,p.PrepareMs/1000,p.DynamicMs/1000,p.ResolveMs/1000);
 }
 public double SecondsFor(int width,int height,int sampleBudget)
 {
  if(width<=0||height<=0||sampleBudget<=0)return double.NaN;
  var scale=(double)width*height/((double)Width*Height);
  var sampling=SamplingSeconds*((double)width*height*sampleBudget/PixelSamples);
  // BeginTrace measures PrepareMs afresh for every frame: it mixes optional
  // cold initialization/allocation with required texture clears. Retain it until
  // profiling separates those costs; subtracting it all would hide real work.
  return PrepareSeconds+DynamicSeconds+ResolveSeconds*scale+sampling;
 }
}
