// Dream: pastel haze over the far map, a soft glow around bright light, lifted shadows.
//
// @param haze "Haze" 0.7 0 1
// @param hazeStart "Haze start (m)" 3 0 60
// @param hazeEnd "Haze full (m)" 35 5 250
// @color hazeColour "Haze colour" 0.96 0.84 0.88
// @param glow "Glow" 0.75 0 2
// @param glowSize "Glow size" 36 4 90
// @param lift "Lift" 0.2 0 0.4
// @color liftColour "Lift colour" 0.55 0.45 0.78
// @param sat "Saturation" 0.8 0 2

vec3 world(vec2 uv)
{
 vec3 c = scene(uv);
 float t = isSky(uv) ? 0.7 : smoothstep(hazeStart * 100.0, hazeEnd * 100.0, depth(uv));
 return mix(c, hazeColour, t * haze);
}

vec3 final(vec2 uv)
{
 vec3 c = scene(uv);

 // Glow: the bright parts of a disc around the pixel (golden-angle spiral), screened over the frame.
 vec3 g = vec3(0.0);
 for (int i = 0; i < 24; i++)
 {
  float a = float(i) * 2.39996;
  float r = sqrt((float(i) + 0.5) / 24.0);
  vec3 s = scene(uv + vec2(cos(a), sin(a)) * r * glowSize * px);
  g += s * smoothstep(0.45, 0.95, luma(s));
 }
 g /= 24.0;
 c = 1.0 - (1.0 - c) * (1.0 - saturate(g * glow));

 c = c * (1.0 - lift) + liftColour * lift;
 return mix(vec3(luma(c)), c, sat);
}
