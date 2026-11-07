using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Render > Output > Thumbnail: one frame into one new folder as the plate (plate.png, the ordinary 8-bit still of the frame; traced, the
// pass trace's Everything beauty), a 16-bit players-only matte (players_matte.png, the Players layer's Matte pass) and a cut-out (cutout.png: plate
// RGB, straight alpha = that matte at 8 bits). Hidden players (PlayerVisibility.cs) leave the frame, so with exactly one player visible
// the matte and cut-out isolate that player, who is named as the subject. The matte follows the Players pass: players are held out
// by the map only, so effects or the first-person gun in front of a player show in the cut-out's colour. Nothing is saved in projects.
static class ThumbnailStill
{
 internal static readonly RenderPassSettings Passes=new(){Streams=[RenderPassNames.Key(RenderLayer.Players,RenderPass.Matte)],DepthExr=false};
 internal const string PlateFile="plate.png",MatteFile="players_matte.png",CutoutFile="cutout.png",ManifestFile="thumbnail.json",LogFile="render.json";
 // The one player Player visibility leaves visible, else null.
 internal static int? Subject(IReadOnlyList<int>? hidden,int players)
 {
  var set=hidden?.ToHashSet()??[];if(set.Any(i=>i<0||i>=players))return null;var visible=Enumerable.Range(0,players).Where(i=>!set.Contains(i)).ToArray();return visible.Length==1?visible[0]:null;
 }
 internal static ushort[] Matte16(PassLayerImage players,int pixels)
 {
  if(players.Matte16 is { } fine&&fine.Length==pixels)return fine;
  var matte=players.Matte??throw new InvalidDataException("The renderer returned no Players matte.");if(matte.Length!=pixels)throw new InvalidDataException("The Players matte has the wrong size.");
  var r=new ushort[pixels];for(var i=0;i<pixels;i++)r[i]=(ushort)(matte[i]*257);return r;
 }
 internal static byte[] Gray16(ushort[] values,int width,int height)
 {
  if(values.Length!=width*height)throw new ArgumentException("Matte size.");var rows=new byte[values.Length*2];for(var i=0;i<values.Length;i++){rows[i*2]=(byte)(values[i]>>8);rows[i*2+1]=(byte)values[i];}
  return PassEncoders.Png(width,height,0,16,rows);
 }
 // BGRA: the plate's colour, alpha = matte (straight).
 internal static byte[] Cutout(byte[] plate,byte[] matte)
 {
  if(plate.Length!=matte.Length*4)throw new ArgumentException("The matte and the plate differ in size.");var r=(byte[])plate.Clone();for(var i=0;i<matte.Length;i++)r[i*4+3]=matte[i];return r;
 }
 internal static void CreateFolder(string folder){if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("The thumbnail folder already exists: "+folder);Directory.CreateDirectory(folder);}
 internal sealed record Result(string Folder,string Plate,string Matte,string Cutout,int CoveredPixels,int SolidPixels);
 internal static Result Write(string folder,PassFrame frame,Func<byte[],int,int,byte[]> encodePng,int? subject,string? subjectLabel,object job)
 {
  int w=frame.Width,h=frame.Height;var plate=frame.Layers.GetValueOrDefault(RenderLayer.Everything)?.Beauty??throw new InvalidDataException("The renderer returned no plate.");
  var players=frame.Layers.GetValueOrDefault(RenderLayer.Players)??throw new InvalidDataException("The renderer returned no Players matte.");
  var fine=Matte16(players,w*h);var matte=players.Matte??throw new InvalidDataException("The renderer returned no Players matte.");
  if(plate.Length!=w*h*4)throw new InvalidDataException("The plate has the wrong size.");
  var images=new (string File,byte[] Bytes,string Encoding)[]{
   (PlateFile,encodePng(plate,w,h),"8-bit RGBA: the ordinary still of this frame (the same image Render > Current frame writes as PNG)"),
   (MatteFile,Gray16(fine,w,h),"16-bit grey: the Players layer's coverage, 0 = no player, 65535 = solid player (players held out by the map)"),
   (CutoutFile,encodePng(Cutout(plate,matte),w,h),"8-bit RGBA, straight alpha: the plate's colour with the Players matte as alpha")};
  foreach(var (file,bytes,_) in images)NativeStage.WriteAtomicFile(Path.Combine(folder,file),o=>o.Write(bytes));
  var covered=matte.Count(v=>v>0);var solid=matte.Count(v=>v==255);
  var manifest=new
  {
   Format="mvm-thumbnail-1",Width=w,Height=h,Subject=subject is int s?new{Player=s,Label=subjectLabel}:null,CoveredPixels=covered,SolidPixels=solid,Job=job,
   Files=images.Select(i=>new{i.File,i.Encoding,Sha256=Convert.ToHexString(SHA256.HashData(i.Bytes)).ToLowerInvariant()}).ToArray(),
   Conventions=new{Matte="The Players render pass (bodies and carried guns of the visible players). Map surfaces in front hold players out; effects and the first-person gun do not. Path traced, it shares the plate's samples (depth of field included); raster, it is the 2x2 supersampled coverage without the raster depth of field blur.",
    Isolation=subject is null?"Every visible player is in the matte; hide players from the player strip (Show only this player) to isolate one.":"Only this player is visible (Player visibility), so the matte and cut-out hold this player alone.",Crosshair="never drawn on thumbnails"}
  };
  NativeStage.WriteAtomicFile(Path.Combine(folder,ManifestFile),o=>JsonSerializer.Serialize(o,manifest,new JsonSerializerOptions{WriteIndented=true}));
  return new(folder,Path.Combine(folder,PlateFile),Path.Combine(folder,MatteFile),Path.Combine(folder,CutoutFile),covered,solid);
 }
}
