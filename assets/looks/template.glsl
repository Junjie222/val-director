// The template, and the reference for everything a look shader can use.
//
// A look is one .glsl file in Documents\VALORANT Movie Maker\Shaders. Pick it in Look > Shader. Saving the file redraws the viewport, and
// renders use the same look. A typo shows its error (with this file's line number) in the Look panel and the last good look stays up.
//
// Define one or both of these entry points. Each returns the display colour (0..1) for the pixel at uv (0,0 = bottom left):
//   vec3 world(vec2 uv)   the map and its effects, before the gun is drawn (the gun stays untouched)
//   vec3 final(vec2 uv)   the whole frame, after the Look tab's grade and screen effects
//
// Sliders and colours: one comment line each. They appear in the Look panel and are saved with the project.
//   // @param  name "Label" default min max   ->  uniform float name;
//   // @color  name "Label" r g b             ->  uniform vec3  name;   (0..1 per channel)
//
// What you can read:
//   scene(uv)       the frame so far, display colour 0..1
//   depth(uv)       distance from the camera along the view, in cm (1 m = 100); the sky reads 1e9
//   isSky(uv)       true where there is no map geometry
//   worldPos(uv)    the map position under the pixel, in cm (Z is up)
//   normal(uv)      the map surface normal there (rebuilt from depth), facing the camera
//   viewDir(uv)     unit direction from the camera through the pixel
//   gun(uv)         final() only: 1 on the first-person gun and arms, else 0
//   uSunDir         unit direction towards the sun
//   uEye, uForward, uRight, uUp   the camera position and axes
//   uTime           replay time in seconds (renders are repeatable)
//   uResolution     the frame size in pixels;  px = one output pixel in uv units (larger when a render supersamples)
//   luma(c), saturate(x), toLinear(c), toSrgb(c), hash(p), noise(p), PI
//   STAGE_WORLD / STAGE_FINAL are #defined in the matching stage if shared code needs to tell them apart.
//
// @param amount "Amount" 1 0 1
// @param contrast "Contrast" 1 0.5 2
// @color tint "Tint" 1 0.96 0.9

vec3 final(vec2 uv)
{
 vec3 c = scene(uv);
 vec3 graded = (c - 0.5) * contrast + 0.5;
 graded *= tint;
 return mix(c, graded, amount);
}
