namespace ValorantMvm;

// The end marker is exclusive, matching video editors: [start, end) at the chosen output frame rate.
sealed record ReplayWorkArea(long StartMs,long EndMs)
{
 public long DurationMs=>EndMs-StartMs;
 public static ReplayWorkArea Full(long min,long max){Bounds(min,max);return new(min,max);}
 static void Bounds(long min,long max){if(min<0||max<=min)throw new InvalidDataException("The replay range must have an end after its start.");}
 public void Validate(long min,long max)
 {
  Bounds(min,max);if(StartMs<min||EndMs>max||EndMs<=StartMs)throw new InvalidDataException("The work area must lie inside the replay with its end after its start.");
 }
 public ReplayWorkArea ClampTo(long min,long max)
 {
  Bounds(min,max);var start=Math.Clamp(StartMs,min,max-1);var end=Math.Clamp(EndMs,start+1,max);return new(start,end);
 }
 public ReplayWorkArea WithStart(long timeMs,long min,long max){var safe=ClampTo(min,max);return safe with{StartMs=Math.Clamp(timeMs,min,safe.EndMs-1)};}
 public ReplayWorkArea WithEnd(long timeMs,long min,long max){var safe=ClampTo(min,max);return safe with{EndMs=Math.Clamp(timeMs,safe.StartMs+1,max)};}
 public bool Contains(long timeMs)=>timeMs>=StartMs&&timeMs<EndMs;
}
