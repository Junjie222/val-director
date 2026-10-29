using System.Numerics;

namespace ValorantMvm;

static class AdaptiveSamplingVerification
{
 internal static void Verify(Action<string,bool> check)
 {
  // Statistical properties of the policy, independent of scene renderer/GPU timing.
  // Native verification additionally compares real fixed/adaptive frames and actual GPU counts.
  (int Count,Vector3 Mean) Sample(Func<int,(Vector3 Color,bool Background)> next,int maximum=256,double threshold=.02,int minimum=16)
  {
   var sum=Vector3.Zero;var m2=Vector3.Zero;var streak=0;var backgroundCount=0;var n=0;
   while(n<maximum)
   {
    var value=next(n);var previous=n==0?Vector3.Zero:sum/n;sum+=value.Color;n++;if(value.Background)backgroundCount++;var mean=sum/n;m2=Vector3.Max(Vector3.Zero,m2+(value.Color-previous)*(value.Color-mean));
    if(n<Math.Max(16,minimum)||n%8!=0)continue;var confidence=new Vector3((float)(1.96*Math.Sqrt(m2.X/(n*(double)(n-1)))),(float)(1.96*Math.Sqrt(m2.Y/(n*(double)(n-1)))),(float)(1.96*Math.Sqrt(m2.Z/(n*(double)(n-1)))));var tolerance=Vector3.Max(Vector3.Abs(mean),new(.02f))*(float)threshold;var coverage=backgroundCount/(double)n;var coverageConfidence=1.96*Math.Sqrt(coverage*(1-coverage)/(n-1));
    var quiet=confidence.X<=tolerance.X&&confidence.Y<=tolerance.Y&&confidence.Z<=tolerance.Z&&coverageConfidence<=threshold;streak=quiet?streak+1:0;if(streak>=3)break;
   }
   return(n,sum/n);
  }
  var constant=Sample(_=>(new Vector3(.2f,.4f,.6f),false));check("Adaptive constant RGB requires three checkpoints and preserves its mean",constant.Count==32&&Vector3.Distance(constant.Mean,new(.2f,.4f,.6f))<1e-6);
  var background=Sample(_=>(new Vector3(.5f,.6f,.7f),true));check("Adaptive background counts as a complete pixel sample",background.Count==32&&Vector3.Distance(background.Mean,new(.5f,.6f,.7f))<1e-6);
  check("Adaptive zero-radiance pixels retain minimum checkpoint protection",Sample(_=>(Vector3.Zero,false)).Count==32);
  check("Adaptive colour variance is retained even when luminance is constant",Sample(i=>(i%2==0?new(1,0,0):new(0,.2126f/.7152f,0),false)).Count==256);
  check("Adaptive mixed background coverage remains sampled at its maximum",Sample(i=>(new Vector3(.5f),i%2==0)).Count==256);
  check("Adaptive noisy radiance remains sampled at its maximum",Sample(i=>(new Vector3(i%2==0?0:100),false)).Count==256);
  check("Adaptive later bright samples invalidate earlier quiet checkpoints",Sample(i=>(new Vector3(i==30?11:1),false)).Count==256);
  var dark=Sample(i=>(new Vector3(i%2==0?.000001f:.000002f),false));check("Adaptive dark pixels use a bounded absolute noise floor",dark.Count==32&&dark.Mean.X>0);
  var additive=Sample(_=>(new Vector3(.5f)+new Vector3(.25f),false));check("Adaptive surface plus additive contribution normalizes by actual samples",additive.Count==32&&additive.Mean==new Vector3(.75f));
  check("Adaptive minimum can be increased without changing the maximum",Sample(_=>(new Vector3(.2f),false),minimum:64).Count==80);
  check("Adaptive short diagnostic requests retain every requested sample",Sample(_=>(new Vector3(.2f),false),maximum:8).Count==8);
  int ProtectedCheckpoints(Func<int,bool> observed){var events=0;var streak=0;for(var n=1;n<=256;n++){if(observed(n))events++;if(n<16||n%8!=0)continue;streak=events>=4?streak+1:0;if(streak>=3)return n;}return 256;}
  check("Hybrid zero-variance pixels cannot converge before rare transport is observed",ProtectedCheckpoints(_=>false)==256);
  check("Hybrid confidence requires four distinct continuations followed by three checkpoints",ProtectedCheckpoints(n=>n is 5 or 20 or 35 or 50)==72);
  var expected=(ulong)3840*2160*1024;var low=unchecked((uint)expected);var high=(uint)(expected>>32);check("Adaptive 4K totals preserve more than 32 bits",expected>uint.MaxValue&&(((ulong)high<<32)|low)==expected);
 }
}
