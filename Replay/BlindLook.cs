using System.Windows.Media;
namespace ValorantMvm;

// What a recorded blind looks like at one moment. FlashCover: share of the picture the flash hides. Nearsight: everything past
// NearInnerCm fades to Near and is gone at NearOuterCm, NearAmount being the strength while it comes and goes.
readonly record struct BlindView(Color Flash,float FlashCover,Color Near,float NearAmount,float NearInnerCm,float NearOuterCm)
{internal bool HasFlash=>FlashCover>0;internal bool HasNear=>NearAmount>0;}
// The replay records who is blinded, from when to when and by what. The numbers here are the ones the game's own screen effects use
// (13.11); the way they are put together, one blend over the finished picture, is this app's and a best guess.
static class BlindLook
{
 // Nearsight (FXC_Global_NearsightDebuff): the dark shell starts at the fade radius and is closed at the occluder radius. It comes in from
 // ten times that size, and leaves the same way after the recorded end.
 internal const double NearInnerCm=500,NearOuterCm=700,NearInMs=100,NearOutMs=750,NearOpenScale=10;
 // The occluder's base colour and the way out of the effects that set their own. Every other nearsight gets a plain
 // dark one, which is a guess.
 static readonly (string Folder,Color Colour,double OutMs)[] nearLooks=[("/Wraith/",Linear(.020302,.008203,.078125),NearOutMs),("/Vampire/",Linear(.03125,.006185,.021676),300)];
 static readonly (string Folder,Color Colour,double OutMs) nearPlain=("",Linear(.02,.02,.025),NearOutMs);
 // Flash (FXC_Blinded_Shared): white from the first moment. In the last second (EffectTailTime) its size and its colour follow two curves
 // of the time that is left (FloatCurveBlindSizeFadeOut, FloatCurveBlindColorFadeOut), so most of the picture is back only at the very
 // end. Plain white is a guess: the game's background carries no colour of its own. The game also draws a star in the agent's colour where
 // the flash went off; that is not drawn here.
 internal const double FlashTailMs=1000;
 static double Cubic(double t,double t0,double v0,double leave,double t1,double v1){var h=t1-t0;var u=(t-t0)/h;return v0*(1+2*u)*(1-u)*(1-u)+leave*h*u*(1-u)*(1-u)+v1*u*u*(3-2*u);}
 internal static double FlashColour01(double left)=>left>=.2?1:Math.Min(1,Cubic(left,0,.3,10.532038,.2,1));
 internal static double FlashSize01(double left)=>left>=1?1:left<=.05?left*10:Math.Min(1,Cubic(left,.05,.5,1.6229777,1,1));
 internal static readonly Color FlashColour=Color.FromRgb(255,255,255);
 static Color Linear(double r,double g,double b){static byte C(double v)=>(byte)Math.Round(255*(v<=.0031308?v*12.92:1.055*Math.Pow(v,1/2.4)-.055));return Color.FromRgb(C(r),C(g),C(b));}
 internal static (string Folder,Color Colour,double OutMs) Near(PlayerBlind b)=>nearLooks.FirstOrDefault(l=>b.Cause.Contains(l.Folder,StringComparison.OrdinalIgnoreCase)) is {Folder:not null} own?own:nearPlain;
 // How long a blind is still seen after its recorded end.
 internal static double TailMs(PlayerBlind b)=>b.Kind==BlindKind.Flash?0:Near(b).OutMs;
 internal static double FlashCover(PlayerBlind b,double timeMs)
 {
  if(timeMs<b.StartMs||timeMs>=b.EndMs)return 0;var left=Math.Min(1,(b.EndMs-timeMs)/FlashTailMs);return FlashColour01(left)*FlashSize01(left);
 }
 internal static double NearAmount(PlayerBlind b,double timeMs)
 {
  var gone=Near(b).OutMs;if(timeMs<b.StartMs||timeMs>=b.EndMs+gone)return 0;
  return Math.Clamp(Math.Min((timeMs-b.StartMs+1)/NearInMs,1-(timeMs-b.EndMs)/gone),0,1);
 }
 // The strongest active blind of each kind (the game keeps the longest one on screen, it does not add them up).
 internal static BlindView View(IEnumerable<PlayerBlind> active,double timeMs,double strength)
 {
  double flash=0,near=0;var colour=nearPlain.Colour;
  foreach(var b in active)if(b.Kind==BlindKind.Flash)flash=Math.Max(flash,FlashCover(b,timeMs));else if(NearAmount(b,timeMs) is var amount&&amount>near){near=amount;colour=Near(b).Colour;}
  var open=NearOpenScale+(1-NearOpenScale)*near;return new(FlashColour,(float)Math.Clamp(flash*strength,0,1),colour,(float)Math.Clamp(near*strength,0,1),(float)(NearInnerCm*open),(float)(NearOuterCm*open));
 }
}
