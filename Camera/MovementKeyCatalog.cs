namespace ValorantMvm;

// Transient editing/sampling context only. Baselines stay in CineProject.SmoothView/PovFeel and tracks in SceneKeys.
internal sealed record MovementKeyState(SmoothViewSettings Smooth,PovFeelSettings Feel)
{
 internal void Validate(){SmoothViewSettings.Validate(Smooth.Tightness,Smooth.Stabilization,Smooth.StrafeTiltDeg);PovFeelSettings.Validate(Feel.ToStored());}
}

// One immutable settings result, not a replay/pose cache. Other composition fields cannot influence movement channels.
// Invalidate on replay time, the immutable animation snapshot, Smooth values, or immutable POV baseline identity.
internal sealed class MovementKeyCache
{
 sealed record Entry(SceneKeyAnimation Animation,SmoothViewSettings Smooth,PovFeelSettings Feel,long Time,MovementKeyState State);
 Entry? entry;
 internal MovementKeyState Sample(SceneKeyAnimation animation,CompositionSettings composition,SmoothViewSettings smooth,PovFeelSettings feel,long timeMs)
 {
  var cached=System.Threading.Volatile.Read(ref entry);
  if(cached is not null&&cached.Time==timeMs&&ReferenceEquals(cached.Animation,animation)&&cached.Smooth==smooth&&ReferenceEquals(cached.Feel,feel))return cached.State;
  var sampled=MovementKeyCatalog.Sample(animation,MovementKeyCatalog.Attach(composition,smooth,feel),timeMs);
  System.Threading.Volatile.Write(ref entry,new(animation,smooth,feel,timeMs,sampled));return sampled;
 }
}

internal static class MovementKeyCatalog
{
 internal static readonly int[] PhaseParameters=[PovFeelSettings.HFrequency,PovFeelSettings.WCadence,PovFeelSettings.WSync];
 internal static bool Keyable(int index)=>!PhaseParameters.Contains(index);
 internal static string PovId(int index)=>"pov."+PovFeelSettings.Parameters[index].Name;
 internal static bool IsMovement(string id)=>id.StartsWith("pov.",StringComparison.Ordinal)||id.StartsWith("smooth.",StringComparison.Ordinal);
 internal static int? PovIndex(string id)
 {if(!id.StartsWith("pov.",StringComparison.Ordinal))return null;for(var i=0;i<PovFeelSettings.Parameters.Length;i++)if(PovId(i)==id&&Keyable(i))return i;return null;}
 internal static readonly SceneKeyChannel[] All=Build();
 static SceneKeyChannel[] Build()
 {
  var channels=new List<SceneKeyChannel>();
  for(var i=0;i<PovFeelSettings.Parameters.Length;i++)
  {
   if(!Keyable(i))continue;var index=i;var p=PovFeelSettings.Parameters[index];
   channels.Add(new(PovId(index),"POV · "+p.Name.Replace('.', ' '),"Player camera",p.Stepped?(p.Max==1?SceneKeyKind.Switch:SceneKeyKind.Choice):SceneKeyKind.Float,p.Min,p.Max,SceneKeyGate.None,"",
    s=>[s.MovementKeys?.Feel[index]??PovFeelSettings.Default[index]],
    (s,v)=>s.MovementKeys is not { } m?s:s with{MovementKeys=m with{Feel=m.Feel.With(index,v[0])}}));
  }
  SceneKeyChannel Smooth(string id,string label,double min,double max,Func<SmoothViewSettings,double> read,Func<SmoothViewSettings,double,SmoothViewSettings> write,SceneKeyKind kind=SceneKeyKind.Float)
   =>new(id,label,"Smooth View",kind,min,max,SceneKeyGate.None,"",s=>[read(s.MovementKeys?.Smooth??SmoothViewSettings.Default)],
    (s,v)=>s.MovementKeys is not { } m?s:s with{MovementKeys=m with{Smooth=write(m.Smooth,v[0])}});
  channels.Add(Smooth("smooth.tightness","Smooth · Aim tightness",0,1,s=>s.Tightness,(s,v)=>s with{Tightness=v}));
  channels.Add(Smooth("smooth.stabilization","Smooth · Stabilization",0,1,s=>s.Stabilization,(s,v)=>s with{Stabilization=v}));
  channels.Add(Smooth("smooth.strafeTilt","Smooth · Strafe tilt",-SmoothView.MaxTiltDeg,SmoothView.MaxTiltDeg,s=>s.StrafeTiltDeg,(s,v)=>s with{StrafeTiltDeg=v}));
  channels.Add(Smooth("smooth.enabled","Smooth · On",0,1,s=>s.Enabled?1:0,(s,v)=>s with{Enabled=v>=.5},SceneKeyKind.Switch));
  channels.Add(Smooth("smooth.trueAim","Smooth · Crosshair on true aim",0,1,s=>s.TrueAimCrosshair?1:0,(s,v)=>s with{TrueAimCrosshair=v>=.5},SceneKeyKind.Switch));
  return channels.ToArray();
 }
 internal static bool GateOpen(CompositionSettings s,SceneKeyChannel c)=>!IsMovement(c.Id)||c.Id is "smooth.enabled" or "pov.Enabled"||(c.Id.StartsWith("pov.",StringComparison.Ordinal)?s.MovementKeys?.Feel.Enabled==true:s.MovementKeys?.Smooth.Enabled==true);
 internal static string? GateNote(CompositionSettings s,SceneKeyChannel c)=>!IsMovement(c.Id)?null:c.Id.StartsWith("pov.",StringComparison.Ordinal)?"POV feel is bypassed; its animation is preserved":"Smooth View is off; its animation is preserved";
 // Global bypass is an explicit user choice. Keying a scalar never silently enables it.
 internal static CompositionSettings OpenGate(CompositionSettings s,SceneKeyChannel c)=>s;
 internal static CompositionSettings CopyGates(CompositionSettings to,CompositionSettings from)=>to;
 internal static CompositionSettings Attach(CompositionSettings s,SmoothViewSettings smooth,PovFeelSettings feel)=>s with{MovementKeys=new(smooth,feel)};
 internal static MovementKeyState Sample(SceneKeyAnimation animation,CompositionSettings baseline,long timeMs)
  =>animation.Sample(baseline,timeMs).MovementKeys??throw new InvalidOperationException("Movement sampling needs its project baseline.");
 internal static string? PhaseNote(int index)=>PhaseParameters.Contains(index)?"Not animated: changing this phase rate needs integrated motion to keep playback and seeking continuous.":null;
}
