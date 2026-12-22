// Noir: hard black and white, one colour allowed through, distance haze on the map, grain and a vignette.
//
// @param contrast "Contrast" 1.5 0.5 3
// @param exposure "Exposure" 0 -1 1
// @param keep "Keep colour" 0 0 1
// @color keepColour "Kept colour" 0.75 0.1 0.12
// @param haze "Distance haze" 0.35 0 1
// @param grain "Grain" 0.07 0 0.3
// @param vignette "Vignette" 0.5 0 1.5

vec3 final(vec2 uv)
{
 vec3 c = scene(uv) * exp2(exposure);
 float l = luma(c);

 // Haze lifts the far map toward white (not the gun, not the sky).
 if (!isSky(uv)) l = mix(l, 0.9, (1.0 - exp(-depth(uv) / 5000.0)) * haze * 0.6 * (1.0 - gun(uv)));

 // S-curve.
 l = saturate((l - 0.5) * contrast + 0.5);
 l = mix(l, l * l * (3.0 - 2.0 * l), 0.6);

 // One colour survives: pixels whose hue is close to the kept colour.
 float chroma = max(c.r, max(c.g, c.b)) - min(c.r, min(c.g, c.b));
 float near = 1.0 - smoothstep(0.12, 0.4, distance(normalize(c + 1e-4), normalize(keepColour + 1e-4)));
 float through = near * smoothstep(0.06, 0.2, chroma) * keep;
 vec3 col = mix(vec3(l), c / max(luma(c), 1e-3) * l, through);

 // Grain the size of an output pixel, new every frame.
 col += (hash(floor(uv * uResolution / max(uPixelScale, 1.0)) + fract(uTime * 24.0) * 91.7) - 0.5) * grain;

 vec2 v = uv - 0.5;
 col *= 1.0 - vignette * dot(v, v) * 1.6;
 return col;
}
