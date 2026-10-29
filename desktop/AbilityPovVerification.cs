using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
// --verify-ability-pov <new-dir>: first-person ability viewmodels (AbilityViewmodels) for every recorded ability class, checked against
// the recorded data and then off-screen with the real GPU renderer. CPU: every recorded ability class is staged or explicitly excluded;
// the bundle's recorded owner FXC edges agree with Sova's recorded equipment intervals and projectile launches; every recorded interval
// selects its own viewmodel while equipped and releases it after. GPU: one frame per staged class (its montage or 1P particle phase)
// differs from the same frame with MVM_ABILITY_POV_OFF=1, 1P particles add pixels over MVM_ABILITY_POV_FX_OFF=1, Sova's bow follows
// equip/idle/draw/hold/release, and weapon frames are byte-identical. Writes before/after PNGs and a labelled review sheet.
static class AbilityPovVerification
{
 const int Width=960,Height=540;
 static readonly CompositionSettings Neutral=new(){PreviewEnabled=false,TracedPreview=false};
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static BitmapSource Bitmap(byte[] bgra,int w,int h){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();return b;}
 static void Save(BitmapSource b,string file){var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static string Leaf(string path)=>path[(path.LastIndexOf('/')+1)..];
 sealed record Tile(string Title,string Detail,BitmapSource Off,BitmapSource On){internal string? Agent{get;init;}}
 // Review sheet: per class, the frame without the ability viewmodel (left) and with it (right), labelled.
 static void Sheet(IReadOnlyList<Tile> tiles,string file)
 {
  const int tw=480,th=270,label=34,pad=8;var columns=2;var rows=(tiles.Count+columns-1)/columns;var width=columns*(2*tw+3*pad);var height=rows*(th+label+pad)+pad;
  var visual=new DrawingVisual();var face=new Typeface("Segoe UI");
  using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,27)),null,new Rect(0,0,width,height));
   for(var i=0;i<tiles.Count;i++)
   {
    var x=i%columns*(2*tw+3*pad)+pad;var y=i/columns*(th+label+pad)+pad;var t=tiles[i];
    dc.DrawText(new FormattedText(t.Title,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,13,Brushes.White,1),new Point(x,y));
    dc.DrawText(new FormattedText(t.Detail,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,10.5,new SolidColorBrush(Color.FromRgb(170,170,180)),1),new Point(x,y+17));
    dc.DrawImage(t.Off,new Rect(x,y+label,tw,th));dc.DrawImage(t.On,new Rect(x+tw+pad,y+label,tw,th));
   }
  }
  var target=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);target.Render(visual);target.Freeze();Save(target,file);
 }
 public static async Task RunAsync(string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Ability POV verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();var samples=new List<object>();var tiles=new List<Tile>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var passed=false;string? failure=null;StudioWindow? w=null;
  try
  {
   // ---- CPU: bundle identity, coverage of every recorded ability class and the recorded timeline it binds to
   Require(AbilityViewmodels.Available&&AbilityViewmodels.Load() is not null,"The bundle carries hash-pinned ability viewmodel data (source-vfx/ability-pov)"+(AbilityViewmodels.LoadFailure is { } why?": "+why:""));var data=AbilityViewmodels.Load()!;
   var match=MatchData.LoadBundled();var abilities=AbilityData.LoadBundled();var recorded=abilities.EquipmentIntervals.Select(e=>e.ClassName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
   var accounted=new HashSet<string>(data.Abilities.Keys,StringComparer.Ordinal);foreach(var name in new[]{"excluded","skipped"})foreach(var p in data.Root.GetProperty(name).EnumerateObject())accounted.Add(p.Name);
   foreach(var u in data.Root.GetProperty("unstaged").EnumerateArray())if(!u.TryGetProperty("particle",out _))accounted.Add(u.GetProperty("class").GetString()!);
   Require(recorded.All(accounted.Contains),"Every recorded equipment class is staged, or excluded/skipped with a recorded reason ("+data.Abilities.Count+" staged of "+recorded.Length+")");
   Require(data.Abilities.Count>=24,"At least 24 recorded ability classes carry native 1P viewmodels");
   stats["Classes"]=recorded.Select(c=>new{Class=c,Staged=data.Abilities.TryGetValue(c,out var a),Montages=a?.Montages.Length??0,Particles=a?.Particles.Length??0,Rig=a?.Rig}).ToArray();
   var sova=match.Players.Single(p=>p.AgentCodename=="Hunter").Index;var sovaGuid=match.Players[sova].CharacterGuid;
   var bolts=abilities.EquipmentIntervals.Where(e=>e.ClassName=="Ability_Hunter_Q_RevealBolt_Signature").ToArray();var effects=data.Effects.Where(e=>e.CharacterGuid==sovaGuid).ToArray();
   bool Is(AbilityViewmodels.Effect e,string leaf)=>e.Fxc.EndsWith("/"+leaf,StringComparison.Ordinal);
   Require(bolts.Length==15&&bolts.All(b=>effects.Count(e=>Is(e,"FXC_Hunter_Q_Equip")&&Math.Abs(e.PlayMs-b.StartMs)<=50&&e.StopMs is{} s&&Math.Abs(s-b.EndMsExclusive)<=50)==1),"Each of the 15 recorded recon-bolt equip intervals has exactly one recorded FXC_Hunter_Q_Equip whose play/stop match its start/end");
   var fires=effects.Where(e=>Is(e,"FXC_Hunter_Q_SonarBoltFire")).ToArray();var launches=abilities.WorldObjects.Where(o=>o.ClassPath.EndsWith("/Projectile_Hunter_Q_RevealBolt",StringComparison.Ordinal)).ToArray();
   Require(fires.Length==11&&fires.All(f=>bolts.Any(b=>b.Active(f.PlayMs))&&launches.Any(o=>Math.Abs(o.StartMs-f.PlayMs)<=150)&&effects.Any(c=>Is(c,"FXC_Hunter_Q_BoltCharge")&&c.PlayMs<=f.PlayMs&&c.StopMs==f.PlayMs)),"Every recorded release (FXC_Hunter_Q_SonarBoltFire) lies in an equip interval, ends a recorded draw (FXC_Hunter_Q_BoltCharge stop) and matches a recorded projectile launch within 150 ms");
   stats["Timeline"]=new{Intervals=bolts.Length,Releases=fires.Length,Draws=effects.Count(e=>Is(e,"FXC_Hunter_Q_BoltCharge")),Launches=launches.Length};
   // ---- the real studio window, Player camera
   w=await FidelityFrameVerification.Open(root);w.SelectTab(1);w.SetLens(103);
   ReplayFrame At(int player,long time)=>GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,player,time,103));
   var selected=0;var visible=0;var released=0;var releaseChecks=0;
   foreach(var e in abilities.EquipmentIntervals.Where(e=>data.Abilities.ContainsKey(e.ClassName)))
   {
    var t=e.StartMs+Math.Min(400,(e.EndMsExclusive-e.StartMs)/2);if(match.PovKindAt(e.Player,t)==PovKind.None||!match.IsAlive(e.Player,t))continue;visible++;
    var request=PresentationBindings.SelectAbility(At(e.Player,t));if(request is{Layered:not null}&&request.LibraryWeapon==e.ClassName)selected++;
    var after=e.EndMsExclusive+60;if(abilities.EquipmentIntervals.Any(x=>x.Player==e.Player&&x.Active(after))||match.PovKindAt(e.Player,after)==PovKind.None)continue;releaseChecks++;
    if(PresentationBindings.SelectAbility(At(e.Player,after))?.LibraryWeapon!=e.ClassName)released++;
   }
   stats["Coverage"]=new{visible,selected,releaseChecks,released};
   Require(visible>60&&selected==visible,"Every recorded interval of a staged class selects its native viewmodel while the owner is watched alive ("+selected+"/"+visible+")");
   Require(releaseChecks>30&&released==releaseChecks,"The viewmodel is released after every recorded unequip ("+released+"/"+releaseChecks+")");
   // Recorded Sova charge: equipment socket particles must survive the presentation wrapper, like the mesh and arm bones.
   var handFrame=At(0,44322);var handModel=GeneralPovWeapon.Sample(handFrame)!;var nativeHands=NativeVfxScene.Hands(handFrame,handModel);
   Require(nativeHands.Count>0,"The recorded Sova charge fixture contains native equipment hand particles");
   foreach(var (name,transform) in new[]{("left",VmTransform.Mirror),("offset",VmTransform.Translate(new System.Windows.Media.Media3D.Vector3D(3,4,2)))})
   {
    var felt=handFrame with{Feel=new(transform,null,1,WeaponClass.Ability,new())};var shown=PovFeelModels.For(felt,handModel)!;
    var attached=NativeVfxScene.Hands(felt,shown);stats["HandWrapper-"+name]=new{Native=nativeHands.Count,Wrapped=attached.Count};
    Require(attached.Count==nativeHands.Count,"Equipment hand particle sockets survive the "+name+" POV model wrapper");
    static System.Windows.Media.Media3D.Point3D Center(IReadOnlyList<NativeVfxScene.Part> parts){double x=0,y=0,z=0;var n=0;foreach(var part in parts)for(var i=0;i<part.Vertices.Length;i+=12){x+=part.Vertices[i];y+=part.Vertices[i+1];z+=part.Vertices[i+2];n++;}return new(x/n,y/n,z/n);}
    Require((Center(attached)-transform.Apply(Center(nativeHands))).Length<.01,"Equipment hand sockets follow the "+name+" transform in centimetres with the UE/viewmodel handedness preserved");
    var on=await w.Gpu.CaptureExportFrameAsync(felt,Width,Height,CancellationToken.None,true,composition:Neutral);byte[] off;
    Environment.SetEnvironmentVariable("MVM_ABILITY_POV_FX_OFF","1");try{off=await w.Gpu.CaptureExportFrameAsync(felt,Width,Height,CancellationToken.None,true,composition:Neutral);}finally{Environment.SetEnvironmentVariable("MVM_ABILITY_POV_FX_OFF",null);}
    var delta=Changed(on,off);stats["HandWrapperPixels-"+name]=delta;Save(Bitmap(on,Width,Height),Path.Combine(root,"hand-wrapper-"+name+".png"));
    Require(delta>1000,"The "+name+" POV export visibly retains its attached equipment hand effects ("+delta+" pixels)");
   }
   if(Environment.GetEnvironmentVariable("MVM_ABILITY_WRAPPER_ONLY")=="1"){passed=true;return;}
   var handOmitted=0;
   async Task<(byte[] Pixels,ReplayFrame Frame,PovRigAnimation.PoseInfo? Pose,int Hands)> Capture(int player,long time,string? off)
   {
    if(off is not null)Environment.SetEnvironmentVariable(off,"1");
    try
    {
     w!.SeekTo(time);var frame=GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,player,time,103));var pose=PovRigAnimation.LoadBundled().Sample(frame)?.Info;
     var pixels=await w.Gpu.CaptureExportFrameAsync(frame,Width,Height,CancellationToken.None,frame.FirstPersonWeapon,composition:Neutral).WaitAsync(TimeSpan.FromMinutes(2));handOmitted=NativeVfxScene.LastHandOmitted;return(pixels,frame,pose,w.Gpu.LastHandNativeVfxParts);
    }
    finally{if(off is not null)Environment.SetEnvironmentVariable(off,null);}
   }
   // weapons unchanged: a rifle/knife frame before Sova's recorded equip is byte-identical with and without the ability viewmodels
   var chosen=bolts.Select(b=>(B:b,Draw:effects.FirstOrDefault(e=>Is(e,"FXC_Hunter_Q_BoltCharge")&&b.Active(e.PlayMs)),Fire:fires.FirstOrDefault(f=>b.Active(f.PlayMs))))
    .Where(x=>x.Draw is not null&&x.Fire is not null&&x.Draw.PlayMs-x.B.StartMs>=2600&&Enumerable.Range(0,21).All(i=>{var t=x.B.StartMs-1500+i*(x.B.EndMsExclusive-x.B.StartMs+1500)/20;return match.PovKindAt(sova,t)!=PovKind.None&&match.IsAlive(sova,t);}))
    .OrderByDescending(x=>x.Fire!.PlayMs-x.Draw!.PlayMs).First();
   var b0=chosen.B;var draw=chosen.Draw!.PlayMs;var fire=chosen.Fire!.PlayMs;w.SelectPlayer(sova);
   var probes=new List<(string Name,long Time,bool Expect)>{("weapon-before",b0.StartMs-1200,false),("equip",b0.StartMs+350,true),("idle",b0.StartMs+2400,true),("draw",draw+Math.Min(450,(fire-draw)/2),true)};
   if(fire-draw>1150)probes.Add(("hold",fire-120,true));probes.Add(("release",fire+150,true));
   stats["SovaInterval"]=new{b0.StartMs,b0.EndMsExclusive,DrawMs=draw,FireMs=fire,Player=sova};
   foreach(var probe in probes)
   {
    var off=await Capture(sova,probe.Time,"MVM_ABILITY_POV_OFF");var on=await Capture(sova,probe.Time,null);var request=GeneralPovWeapon.AbilitySelector?.Invoke(on.Frame);var changed=Changed(on.Pixels,off.Pixels);
    var after=Bitmap(on.Pixels,Width,Height);var before=Bitmap(off.Pixels,Width,Height);Save(after,Path.Combine(root,"sova-"+probe.Name+"-after.png"));Save(before,Path.Combine(root,"sova-"+probe.Name+"-before.png"));
    samples.Add(new{Class="Ability_Hunter_Q_RevealBolt_Signature",probe.Name,probe.Time,Ability=request?.LibraryWeapon,Phase=request?.State,Layers=request?.Layered?.Layers.Select(l=>new{l.Target,l.Clip,l.Seconds,l.Weight}).ToArray(),GunBase=request?.Layered?.GunBase,Hidden=request?.Layered?.HiddenComponents,
     Pose=on.Pose is null?null:new{on.Pose.State,on.Pose.ArmClip,on.Pose.GunClip,on.Pose.ArmParts,on.Pose.GunParts,on.Pose.ParkedAttachmentSockets},on.Frame.Equipment,ChangedPixels=changed,on.Hands});
    if(!probe.Expect){Require(request?.Layered is null&&changed==0,"Before the recorded equip ("+probe.Time+" ms) Sova's weapon POV is byte-identical with and without ability viewmodels");continue;}
    Require(request is{LibraryWeapon:"Ability_Hunter_Q_RevealBolt_Signature",Layered:not null}&&on.Pose is{Agent:"Hunter",ArmParts:>0,GunParts:>0},"Sova "+probe.Name+" ("+probe.Time+" ms) selects the native bow viewmodel with Sova's arms");
    Require(changed>Width*Height/200,"Sova "+probe.Name+" changes the POV against the same frame without the ability viewmodel ("+changed+" px)");
    var L=request!.Layered!.Layers;
    if(probe.Name=="equip")Require(L.Any(l=>l.Target=="arms"&&l.Clip.EndsWith("FP_Hunter_S0_Q_Bow_EquipV2",StringComparison.Ordinal)&&l.Weight>.99)&&L.Any(l=>l.Target=="gun"&&l.Clip.EndsWith("AB_Hunter_S0_Q_Bow_EquipV2",StringComparison.Ordinal)),"Equip plays the native FP/AB EquipV2 montages from the recorded equip edge");
    if(probe.Name=="idle")Require(!L.Any(l=>l.Clip.Contains("EquipV2",StringComparison.Ordinal))&&request.Layered.ArmsIdle?.EndsWith("FP_Hunter_S0_Q_Bow_IdleAdd",StringComparison.Ordinal)==true,"After the equip montage the bow idles on the native CDO idle slots");
    if(probe.Name=="draw")Require(L.Any(l=>l.Target=="arms"&&l.Clip.EndsWith("FP_Hunter_S0_Q_Bow_DrawV2",StringComparison.Ordinal))&&L.Any(l=>l.Target=="gun"&&l.Clip.EndsWith("AB_Hunter_S0_Q_Bow_DrawV2",StringComparison.Ordinal))&&request.Layered.HiddenComponents.Length==0,"Draw plays the native DrawV2 montages from the recorded charge edge with the arrow nocked");
    if(probe.Name=="hold")Require(L.Any(l=>l.Target=="arms"&&l.Clip.EndsWith("FP_Hunter_S0_Q_Bow_DrawHoldV2",StringComparison.Ordinal)),"A draw held past the DrawV2 section loops the native DrawHoldV2 section");
    if(probe.Name=="release")Require(L.Any(l=>l.Target=="arms"&&l.Clip.EndsWith("FP_Hunter_S0_Q_Bow_Fire",StringComparison.Ordinal))&&request.Layered.HiddenComponents.Contains("ArrowMeshComponent")&&on.Pose!.ParkedAttachmentSockets.Contains("ArrowMeshComponent"),"Release plays the native Fire montages at the recorded fire edge and the nocked arrow is gone (inferred hide)");
    if(probe.Name is "equip" or "draw" or "release")tiles.Add(new("Sova recon bolt: "+probe.Name,FormattableString.Invariant($"{probe.Time} ms | {request.State} | {changed} px changed | 1P particle parts {on.Hands}"),before,after));
   }
   // ---- two frames per staged class on an alive, watched owner: a recorded montage/particle phase, then the held pose after the equip montage
   var gallery=new List<object>();var withParticles=0;var particleChanges=0;var chosenShots=new Dictionary<string,(int Player,long Time)>(StringComparer.Ordinal);
   foreach(var ability in data.Abilities.Values.OrderBy(a=>a.Agent,StringComparer.Ordinal).ThenBy(a=>a.EquipmentClass,StringComparer.Ordinal))
   {
    bool Watched(int player,long time)=>match.PovKindAt(player,time)!=PovKind.None&&match.IsAlive(player,time);
    var phases=new List<(int Player,long Time,string Why,int Rank)>();var held=new List<(int Player,long Time,string Why)>();
    foreach(var e in abilities.EquipmentIntervals.Where(e=>e.ClassName==ability.EquipmentClass))
    {
     var edges=data.Effects.Where(x=>x.CharacterGuid==e.CharacterGuid&&x.PlayMs>=e.StartMs&&x.PlayMs<e.EndMsExclusive&&(ability.Montages.Any(m=>m.Fxc==x.Fxc)||ability.Particles.Any(p=>p.Fxc==x.Fxc))).ToArray();
     // a montage edge is shown halfway into its montage (at most 450 ms); rank: montage with recorded 1P particles live > particles > montage
     bool ParticlesLive(long t)=>edges.Any(x=>ability.Particles.Any(p=>p.Fxc==x.Fxc)&&x.PlayMs<=t&&(x.StopMs is null||x.StopMs>t));
     foreach(var x in edges)
     {
      var montage=ability.Montages.Where(m=>m.Fxc==x.Fxc&&m.Target=="arms").Select(m=>m.Length/Math.Max(.01,m.RateScale*m.PlayRate)).DefaultIfEmpty(0).Max();
      var t=Math.Min(montage>0?x.PlayMs+(long)Math.Min(450,montage*500):x.PlayMs+450,e.EndMsExclusive-1);phases.Add((e.Player,t,Leaf(x.Fxc),montage>0&&ParticlesLive(t)?0:ParticlesLive(t)?1:montage>0?2:3));
     }
     var first=edges.Where(x=>ability.Montages.Any(m=>m.Fxc==x.Fxc&&m.Target=="arms")).Select(x=>(long?)x.PlayMs).FirstOrDefault()??e.StartMs;var equipLength=ability.Montages.Where(m=>m.Target=="arms"&&edges.Any(x=>x.Fxc==m.Fxc&&x.PlayMs==first)).Select(m=>m.Length/Math.Max(.01,m.RateScale*m.PlayRate)).DefaultIfEmpty(.6).Max();
     var settled=first+(long)(equipLength*1000)+350;if(settled<e.EndMsExclusive-50&&!edges.Any(x=>x.PlayMs>first&&x.PlayMs<=settled+50&&ability.Montages.Any(m=>m.Fxc==x.Fxc)))held.Add((e.Player,settled,"held after the equip montage"));
    }
    // candidates in rank order; a recorded phase can momentarily put the hands out of view, so up to five are tried per shot
    var phaseCandidates=phases.Where(c=>Watched(c.Player,c.Time)).OrderBy(c=>c.Rank).ThenBy(c=>c.Time).Select(c=>(c.Player,c.Time,c.Why)).ToList();
    phaseCandidates.AddRange(abilities.EquipmentIntervals.Where(e=>e.ClassName==ability.EquipmentClass).Select(e=>(e.Player,e.StartMs+Math.Min(600,(e.EndMsExclusive-e.StartMs)/2),"equipped")).Where(c=>Watched(c.Player,c.Item2)));
    if(phaseCandidates.Count==0){gallery.Add(new{ability.EquipmentClass,Watched=false});continue;}
    var shots=new List<(List<(int Player,long Time,string Why)> Candidates,bool Phase)>{(phaseCandidates,true)};var heldCandidates=held.Where(c=>Watched(c.Player,c.Time)).OrderBy(c=>c.Time).ToList();if(heldCandidates.Count>0)shots.Add((heldCandidates,false));
    foreach(var (candidates,phase) in shots)
    {
     (int Player,long Time,string Why) shot=default;(byte[] Pixels,ReplayFrame Frame,PovRigAnimation.PoseInfo? Pose,int Hands) on=default;byte[] offPixels=[];var changed=0;
     foreach(var candidate in candidates.Take(5))
     {
      shot=candidate;w.SelectPlayer(shot.Player);offPixels=(await Capture(shot.Player,shot.Time,"MVM_ABILITY_POV_OFF")).Pixels;on=await Capture(shot.Player,shot.Time,null);changed=Changed(on.Pixels,offPixels);
      if(changed>Width*Height/400)break;
     }
     var request=GeneralPovWeapon.AbilitySelector?.Invoke(on.Frame!);
     var fxChanged=0;if(phase&&on.Hands>0){var fxOff=await Capture(shot.Player,shot.Time,"MVM_ABILITY_POV_FX_OFF");fxChanged=Changed(on.Pixels!,fxOff.Pixels);withParticles++;if(fxChanged>0)particleChanges++;}
     var name=ability.EquipmentClass;var suffix=phase?"phase":"held";var after=Bitmap(on.Pixels!,Width,Height);var before=Bitmap(offPixels,Width,Height);Save(after,Path.Combine(root,name+"-"+suffix+"-after.png"));Save(before,Path.Combine(root,name+"-"+suffix+"-before.png"));
     Require(request is{Layered:not null}&&request.LibraryWeapon==name&&on.Pose is{ArmParts:>0},name+" "+suffix+" ("+ability.Agent+", player "+shot.Player+", "+shot.Time+" ms, "+shot.Why+") samples its native 1P viewmodel");
     Require(changed>Width*Height/400,name+" "+suffix+" changes the POV against the same frame without the ability viewmodel ("+changed+" px)");
     chosenShots[name+"-"+suffix]=(shot.Player,shot.Time);
     gallery.Add(new{name,Shot=suffix,ability.Agent,shot.Player,shot.Time,shot.Why,Phase=request!.State,Layers=request.Layered!.Layers.Select(l=>new{l.Target,l.Clip,l.Seconds,l.Weight}).ToArray(),request.Layered.GunBase,Effects=request.Layered.Effects.Select(x=>Leaf(x.Spec.System)+"@"+(x.Spec.Bone??"camera")).ToArray(),HandParts=on.Hands,OmittedHandParts=phase?handOmitted:0,ChangedPixels=changed,ParticlePixels=fxChanged,on.Pose!.GunParts,on.Pose.ParkedAttachmentSockets});
     tiles.Add(new(name.Replace("Ability_","",StringComparison.Ordinal)+" ("+ability.Agent+") "+suffix,FormattableString.Invariant($"player {shot.Player} | {shot.Time} ms | {shot.Why} | {request.State} | {changed} px | 1P particle parts {on.Hands}{(phase&&on.Hands>0?$" ({fxChanged} px)":"")}"),before,after){Agent=ability.Agent});
    }
   }
   stats["Gallery"]=gallery;
   // ---- traced output: the ability viewmodel and its 1P particles reach the path tracer (32 samples, same frame with each layer switched off)
   var tracedRows=new List<object>();var tracedProbes=new List<(string Name,int Player,long Time)>{("sova-draw",sova,draw+Math.Min(450,(fire-draw)/2))};
   if(chosenShots.TryGetValue("Ability_Vampire_4_NearsightAoE-held",out var leer))tracedProbes.Add(("reyna-leer-held",leer.Player,leer.Time));
   foreach(var probe in tracedProbes)
   {
    async Task<byte[]> Trace(string? off)
    {
     if(off is not null)Environment.SetEnvironmentVariable(off,"1");
     try{w.SelectPlayer(probe.Player);w.SeekTo(probe.Time);var frame=GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,probe.Player,probe.Time,103));return await w.Gpu.CapturePathTracedFrameAsync(frame,Width,Height,32,null,frame.FirstPersonWeapon,Neutral).WaitAsync(TimeSpan.FromMinutes(5));}
     finally{if(off is not null)Environment.SetEnvironmentVariable(off,null);}
    }
    var tracedOn=await Trace(null);var tracedOff=await Trace("MVM_ABILITY_POV_OFF");var tracedFx=await Trace("MVM_ABILITY_POV_FX_OFF");
    Save(Bitmap(tracedOn,Width,Height),Path.Combine(root,probe.Name+"-traced-after.png"));Save(Bitmap(tracedOff,Width,Height),Path.Combine(root,probe.Name+"-traced-before.png"));
    var viewmodelPixels=Changed(tracedOn,tracedOff);var particlePixels=Changed(tracedOn,tracedFx);tracedRows.Add(new{probe.Name,probe.Player,probe.Time,ViewmodelPixels=viewmodelPixels,ParticlePixels=particlePixels});
    Require(viewmodelPixels>Width*Height/200,"Traced "+probe.Name+" ("+probe.Time+" ms) draws the ability viewmodel ("+viewmodelPixels+" px against MVM_ABILITY_POV_OFF=1)");
    Require(particlePixels>0,"Traced "+probe.Name+" draws its 1P particles ("+particlePixels+" px against MVM_ABILITY_POV_FX_OFF=1)");
   }
   stats["Traced"]=tracedRows;
   // A recorded particle phase can be momentarily invisible (zero alpha, behind a hand): nearly every class must still show its particles.
   Require(withParticles>=10&&particleChanges>=withParticles-2,"Native 1P particle components draw on their sockets where recorded ("+particleChanges+"/"+withParticles+" classes change pixels over MVM_ABILITY_POV_FX_OFF=1)");
   var reyna=gallery.Count(g=>JsonSerializer.Serialize(g).Contains("\"Agent\":\"Vampire\"",StringComparison.Ordinal));Require(reyna>=4,"Reyna's ability classes play native 1P montages ("+reyna+" frames)");
   var rigFailures=PovRigAnimation.LoadBundled().AbilityRigFailures;stats["RigFailures"]=rigFailures;stats["SampleFailures"]=AbilityViewmodels.Failures;
   Require(rigFailures.Count==0,"Every staged equippable 1P mesh loads (rig failures: "+string.Join("; ",rigFailures.Select(f=>f.Key+": "+f.Value))+")");
   Require(AbilityViewmodels.Failures.Length==0,"No ability viewmodel frame failed to pose ("+string.Join("; ",AbilityViewmodels.Failures)+")");
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_ABILITY_POV_OFF",null);Environment.SetEnvironmentVariable("MVM_ABILITY_POV_FX_OFF",null);
   File.WriteAllText(Path.Combine(root,"ability-pov-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(AbilityPovVerification).Assembly.Location),Checks=checks,Stats=stats,Samples=samples,
    Scope="Native 1P montages/sequences, equippable 1P meshes with SCS attachments, generic VFX/native material parameters and native Cascade 1P particle components from the bundle; montage and particle phase from recorded owner FXC play/stop edges. Inferred: default attach socket, bow hold state, slot bone filters, arrow hide on release, UV transform order, particle attach targets, camera-space particle history; look aim offsets, hand IK, anim-graph state machines and the string-to-hand ModifyBone are not evaluated."},new JsonSerializerOptions{WriteIndented=true}));
   try{foreach(var group in tiles.GroupBy(t=>t.Agent??"Hunter"))Sheet(group.ToArray(),Path.Combine(root,"ability-pov-review-"+group.Key+".png"));}catch(Exception error)when(passed is false){File.WriteAllText(Path.Combine(root,"sheet-error.txt"),error.ToString());}
   if(w is not null){w.StopPlayback();w.AbortOpen();}
  }
 }
}
