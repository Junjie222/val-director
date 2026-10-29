using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --dump-ability-pov <new.json> <player> <ms>[,<ms>...]: CPU-only diagnosis of the first-person ability viewmodel (selection, montage
// layers and per-part camera-space bounds; X forward, Y right, Z up, centimetres). No GPU, no window.
static class AbilityPovDump
{
 internal static async Task RunAsync(string output,int player,string times)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Dump output must be new.");
  PresentationBindings.Configure();var clip=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);var match=MatchData.LoadBundled();var rigs=PovRigAnimation.LoadBundled();var rows=new List<object>();
  foreach(var t in times.Split(',').Select(x=>long.Parse(x,System.Globalization.CultureInfo.InvariantCulture)))
  {
   var frame=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,player,t,103));var request=GeneralPovWeapon.AbilitySelector?.Invoke(frame);var pose=rigs.Sample(frame);
   object? Bounds(IEnumerable<Model3D> parts){var p=parts.OfType<GeometryModel3D>().SelectMany(g=>((MeshGeometry3D)g.Geometry).Positions).ToArray();if(p.Length==0)return null;var tangent=Math.Tan(GeneralPovWeapon.ViewmodelFov(frame)*Math.PI/360);
    return new{Vertices=p.Length,MinX=p.Min(v=>v.X),MaxX=p.Max(v=>v.X),MinY=p.Min(v=>v.Y),MaxY=p.Max(v=>v.Y),MinZ=p.Min(v=>v.Z),MaxZ=p.Max(v=>v.Z),Centroid=new[]{p.Average(v=>v.X),p.Average(v=>v.Y),p.Average(v=>v.Z)},InFrustum=p.Count(v=>v.X>1&&Math.Abs(v.Y/v.X)<tangent&&Math.Abs(v.Z/v.X)<tangent*9/16)};}
   var parts=pose?.Model.Children.ToArray()??[];var arms=pose?.Info.ArmParts??0;
   // 1P particle parts riding the viewmodel's sockets, grouped by source emitter (camera space, cm)
   var hands=NativeVfxScene.Hands(frame,pose?.Model).GroupBy(h=>h.Source).Select(g=>{var v=g.SelectMany(h=>Enumerable.Range(0,h.Vertices.Length/12).Select(i=>(X:h.Vertices[i*12],Y:h.Vertices[i*12+1],Z:h.Vertices[i*12+2]))).ToArray();var f=g.First();
    return new{Source=g.Key,Parts=g.Count(),f.Kind,f.Surface.Material,f.Surface.Blend,Texture=f.Surface.Width+"x"+f.Surface.Height,f.Surface.TextureParameter,Emission=new[]{f.Emission.X,f.Emission.Y,f.Emission.Z},f.Alpha,MinX=v.Min(q=>q.X),MaxX=v.Max(q=>q.X),Size=new[]{v.Max(q=>q.X)-v.Min(q=>q.X),v.Max(q=>q.Y)-v.Min(q=>q.Y),v.Max(q=>q.Z)-v.Min(q=>q.Z)},Center=new[]{v.Average(q=>q.X),v.Average(q=>q.Y),v.Average(q=>q.Z)}};}).ToArray();
   rows.Add(new{TimeMs=t,frame.Pov,frame.Equipment,frame.FirstPersonWeapon,Ability=request?.LibraryWeapon,request?.State,Layers=request?.Layered?.Layers.Select(l=>new{l.Target,l.Clip,l.Seconds,l.Weight,l.BoneFilter}).ToArray(),request?.Layered?.GunBase,request?.Layered?.GunBaseSeconds,Hidden=request?.Layered?.HiddenComponents,
    Info=pose is null?null:new{pose.Value.Info.Agent,pose.Value.Info.Weapon,pose.Value.Info.State,pose.Value.Info.ArmClip,pose.Value.Info.GunClip,pose.Value.Info.ArmParts,pose.Value.Info.GunParts,pose.Value.Info.ParkedAttachmentSockets},
    Arms=Bounds(parts.Take(arms)),Gun=Bounds(parts.Skip(arms)),Parts=parts.Skip(arms).Select((m,i)=>new{Index=i,Material=((GeometryModel3D)m).Material?.GetType().Name,Bounds=Bounds([m])}).ToArray(),ViewmodelFov=GeneralPovWeapon.ViewmodelFov(frame),Hands=hands,request?.Evidence});
  }
  File.WriteAllText(output,JsonSerializer.Serialize(new{Player=player,Agent=match.Players[player].AgentCodename,Rows=rows},new JsonSerializerOptions{WriteIndented=true}));
 }
}
