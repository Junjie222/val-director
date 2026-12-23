using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The picture of a scope a player looks through, from the player's own installed game: a flat card with the housing seen from behind, open where
// the lens is and around the housing. Its size in the view is a best guess (AimView.RingRadius), the same as the plain ring it replaces.
internal sealed class ScopePicture
{
 internal const int Side=1024;// the card is shown about this large in a 1080p picture
 readonly Material material;internal double Clear{get;}// radius of the open middle, as a part of the card's half side
 ScopePicture(Material material,double clear){this.material=material;Clear=clear;}
 // "scope_picture":{"picture":{file,sha256},"mask":{file,sha256},"clip":n} on a gun's row; null where the row has none or it cannot be used.
 internal static ScopePicture? Read(string code,JsonElement gun,string directory)
 {
  if(!gun.TryGetProperty("scope_picture",out var e)||e.ValueKind!=JsonValueKind.Object)return null;
  try
  {
   var clip=e.TryGetProperty("clip",out var c)&&c.ValueKind==JsonValueKind.Number&&c.GetDouble() is >0 and <1 and var share?(float)share:1/3f;
   var (picture,width,height)=NativeCosmeticMaterials.Pixels(NativeCosmeticMaterials.PinDescriptor(e.GetProperty("picture"),directory)??throw new InvalidDataException("no picture"));
   var (mask,w,h)=NativeCosmeticMaterials.Pixels(NativeCosmeticMaterials.PinDescriptor(e.GetProperty("mask"),directory)??throw new InvalidDataException("no mask"));
   return Of(code,picture,width,height,mask,w,h,clip);
  }
  catch(Exception error)when(error is InvalidDataException or IOException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or NotSupportedException or FormatException or OverflowException){return null;}
 }
 // The blue of the mask says where the card is solid. A card that is not open in the middle is not used.
 internal static ScopePicture? Of(string code,byte[] picture,int width,int height,byte[] mask,int maskWidth,int maskHeight,float clip)
 {
  if(width!=height||maskWidth!=maskHeight)return null;
  while(width>Side)(picture,width,height)=NativeCosmeticMaterials.Halved(picture,width,height);while(maskWidth>width)(mask,maskWidth,maskHeight)=NativeCosmeticMaterials.Halved(mask,maskWidth,maskHeight);
  if(maskWidth!=width)return null;double nearest=double.MaxValue;var middle=(width-1)/2d;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++){var i=(y*width+x)*4;var solid=picture[i+3]=mask[i];if(solid/255f>=clip)nearest=Math.Min(nearest,(x-middle)*(x-middle)+(y-middle)*(y-middle));}
  var clear=Math.Sqrt(nearest)/(width/2d);return clear is >.2 and <.95?new(NativeCosmeticMaterials.Cutout(code+" scope picture",picture,width,height,clip),clear):null;
 }
 // The card in front of the eye for a lens of this many horizontal degrees. The middle has no surface at all, so nothing can be in the way there.
 internal Model3DGroup Model(double fov)
 {
  var half=AimView.OpenRadius(fov)/Clear;var mesh=new MeshGeometry3D();const int parts=128;var inner=Clear*.98;
  for(var i=0;i<=parts;i++)
  {
   var (s,c)=Math.SinCos(i*Math.PI*2/parts);var edge=1/Math.Max(Math.Abs(s),Math.Abs(c));
   foreach(var r in new[]{inner,edge}){var right=c*r;var up=s*r;mesh.Positions.Add(new(AimView.RingDistance,-right*half,up*half));mesh.Normals.Add(new(-1,0,0));mesh.TextureCoordinates.Add(new(.5+right/2,.5-up/2));}
  }
  for(var i=0;i<parts;i++)foreach(var n in new[]{0,2,1,1,2,3})mesh.TriangleIndices.Add(i*2+n);
  mesh.Freeze();var card=new GeometryModel3D(mesh,material){BackMaterial=material};card.Freeze();var model=new Model3DGroup();model.Children.Add(card);model.Freeze();return model;
 }
}
