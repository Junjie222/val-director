namespace ValorantMvm;

// Recovered SkyLight cubemap PittHDR_new (UTextureCube, 64x64 faces, PF_FloatRGBA, raw mip 0 dumped offline).
// Hash-pinned. Face order +X,-X,+Y,-Y,+Z,-Z in UE world axes with D3D major-axis mapping is assumed (vertical axis
// checked: +Z is the brightest face, -Z the darkest). Diffuse uses SH9 irradiance; the ambient level is normalised so
// the mean irradiance luminance over all normals equals the prior flat sky ambient. Both choices are inferred.
static class SourceIbl
{
 public const string CubemapSha256="2086b48b89cd3df1ef38d36f78f5f5d3cd618604eed9e68ad2b545471640923f";
 public const int Face=64;
 public sealed record Ibl(float[] Rgb,float[] Sh9,double MeanIrradianceLuminance){public int FaceSize {get;init;}=Face;}
 static (double X,double Y,double Z) Direction(int f,double u,double v)
 {
  double sc=2*u-1,tc=2*v-1;
  return f switch{0=>(1,-tc,-sc),1=>(-1,-tc,sc),2=>(sc,1,tc),3=>(sc,-1,-tc),4=>(sc,-tc,1),_=>(-sc,-tc,-1)};
 }
 static double[] Basis(double x,double y,double z)=>[.282095,.488603*y,.488603*z,.488603*x,1.092548*x*y,1.092548*y*z,.315392*(3*z*z-1),1.092548*x*z,.546274*(x*x-y*y)];
 public static Ibl Load()=>Load(ReplayPacks.Pitt);
 // The map pack's "ibl" layer: raw PF_FloatRGBA mip 0 of the SkyLight cubemap, "face" texels per side (built-in Pitt: 64).
 public static Ibl Load(MapPack map)
 {
  var layer=map.Layer("ibl")??throw new InvalidDataException("This map has no recovered sky cubemap.");var path=layer.Path;var Face=layer.Int("face",layer.Count(SourceIbl.Face));
  if(Face is <4 or >512)throw new InvalidDataException("Sky cubemap face size is out of range.");
  if(ProjectSession.Hash(path)!=layer.Sha256)throw new InvalidDataException("Recovered sky cubemap changed.");
  var raw=File.ReadAllBytes(path);if(raw.Length!=Face*Face*6*8)throw new InvalidDataException("Sky cubemap size changed.");
  var rgb=new float[Face*Face*6*3];
  for(var i=0;i<Face*Face*6;i++)for(var c=0;c<3;c++){var h=(Half)BitConverter.ToHalf(raw,i*8+c*2);var v=(float)h;if(!float.IsFinite(v)||v<0)throw new InvalidDataException("Sky cubemap holds a non-finite or negative texel.");rgb[i*3+c]=v;}
  var sh=new double[27];
  for(var f=0;f<6;f++)for(var y=0;y<Face;y++)for(var x=0;x<Face;x++)
  {
   double u=(x+.5)/Face,v=(y+.5)/Face;var d=Direction(f,u,v);var l=Math.Sqrt(d.X*d.X+d.Y*d.Y+d.Z*d.Z);
   double a=2*u-1,b=2*v-1,w=4/Math.Pow(1+a*a+b*b,1.5)/(Face*Face);var basis=Basis(d.X/l,d.Y/l,d.Z/l);var k=((f*Face+y)*Face+x)*3;
   for(var n=0;n<9;n++)for(var c=0;c<3;c++)sh[n*3+c]+=basis[n]*rgb[k+c]*w;
  }
  double[] band=[Math.PI,2*Math.PI/3,2*Math.PI/3,2*Math.PI/3,Math.PI/4,Math.PI/4,Math.PI/4,Math.PI/4,Math.PI/4];
  for(var n=0;n<9;n++)for(var c=0;c<3;c++)sh[n*3+c]*=band[n];
  double total=0;const int samples=2000;
  for(var i=0;i<samples;i++)
  {
   var z=1-2*(i+.5)/samples;var r=Math.Sqrt(1-z*z);var ph=i*Math.PI*(3-Math.Sqrt(5));var basis=Basis(r*Math.Cos(ph),r*Math.Sin(ph),z);
   double e0=0,e1=0,e2=0;for(var n=0;n<9;n++){e0+=sh[n*3]*basis[n];e1+=sh[n*3+1]*basis[n];e2+=sh[n*3+2]*basis[n];}
   total+=.2126*Math.Max(0,e0)+.7152*Math.Max(0,e1)+.0722*Math.Max(0,e2);
  }
  var mean=total/samples;if(!(mean>0))throw new InvalidDataException("Sky cubemap irradiance is zero.");
  return new(rgb,sh.Select(x=>(float)x).ToArray(),mean){FaceSize=Face};
 }
}
