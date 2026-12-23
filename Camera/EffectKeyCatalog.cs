namespace ValorantMvm;

static class EffectKeyCatalog
{
 internal static string Id(int index,bool strength)=>"effects."+EffectSwitches.Names[index].ToLowerInvariant()+(strength?".strength":".on");
 internal const string BlindsPrefix="effects.blinds.";// shown on the Player camera page, not under Overlays
 internal static bool IsEffect(string id)=>id.StartsWith("effects.",StringComparison.Ordinal);
 internal static readonly SceneKeyChannel[] All=Enumerable.Range(0,EffectSwitches.Names.Length)
  .SelectMany(i=>new[]{Channel(i,false),Channel(i,true)}).ToArray();

 static SceneKeyChannel Channel(int index,bool strength)
 {
  EffectSwitches Values(CompositionSettings settings)=>settings.EffectKeys??EffectSwitches.Current;
  return new(Id(index,strength),EffectSwitches.Labels[index]+(strength?" strength":" on"),"Effects",
   strength?SceneKeyKind.Float:SceneKeyKind.Switch,0,strength?EffectSwitch.MaxStrength:1,SceneKeyGate.None,"",
   s=>[strength?Values(s)[index].Strength:Values(s)[index].Enabled?1:0],
   (s,v)=>
   {
    if(s.EffectKeys is not { } values)return s;
    var before=values[index];
    var next=strength?before with{Strength=v[0]}:before with{Enabled=v[0]>=.5};
    return s with{EffectKeys=values.With(index,next)};
   });
 }
}
