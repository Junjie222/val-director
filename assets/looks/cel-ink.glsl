// Cel + ink: banded light and inked outlines on the map. The gun keeps its own shading.
//
// @param bands "Bands" 3 1 8
// @param soft "Band softness" 0.25 0 1
// @param lightBlur "Light smoothing" 10 0 30
// @param detail "Texture" 0.7 0 1
// @color shadowTint "Shadow tint" 0.68 0.74 0.95
// @param sat "Saturation" 1.25 0 2
// @param ink "Ink" 1 0 1
// @param width "Line width" 1.5 0.5 4
// @param depthLines "Silhouette lines" 1 0 3
// @param creaseLines "Crease lines" 1 0 3
// @param inkFade "Ink fade (m)" 60 5 200
// @color inkColour "Ink colour" 0.05 0.04 0.07

vec3 fromEye(vec2 uv) { return viewRay(uv) * min(depth(uv), 1e6); }

// Outlines at one pixel, from the depth there and w whole pixels to each side.
// Silhouettes: where 1/depth stops being linear (it is linear across any flat surface). Creases: the surface facing another way on the two sides.
float edge(vec2 uv, float w)
{
 vec2 x = vec2(w / uResolution.x, 0.0), y = vec2(0.0, w / uResolution.y);
 vec3 c = fromEye(uv), l = fromEye(uv - x), r = fromEye(uv + x), d = fromEye(uv - y), u = fromEye(uv + y);
 float ic = 1.0 / depth(uv);
 float h = abs(1.0 / depth(uv - x) + 1.0 / depth(uv + x) - 2.0 * ic);
 float v = abs(1.0 / depth(uv - y) + 1.0 / depth(uv + y) - 2.0 * ic);
 float s = smoothstep(0.02, 0.08, max(h, v) / max(ic, 1e-9) * depthLines);
 vec3 a = normalize(cross(r - c, u - c)), b = normalize(cross(l - c, d - c));
 vec3 e = normalize(cross(u - c, l - c)), f = normalize(cross(d - c, r - c));
 float k = smoothstep(0.1, 0.3, max(1.0 - dot(a, b), 1.0 - dot(e, f)) * creaseLines);
 return max(s, k);
}

// The line at a pixel, smoothed over its neighbours so that it has no stairs.
float inkAt(vec2 uv)
{
 float w = max(width * uPixelScale, 1.0), lo = floor(w);
 vec2 t = 1.0 / uResolution;
 float sum = 0.0;
 for (int i = 0; i < 5; i++)
 {
  vec2 q = uv + vec2(i == 1 ? t.x : i == 2 ? -t.x : 0.0, i == 3 ? t.y : i == 4 ? -t.y : 0.0);
  sum += mix(edge(q, lo), edge(q, lo + 1.0), w - lo) * (i == 0 ? 0.4 : 0.15);
 }
 return sum;
}

// The light on a surface, without its texture: brightness averaged over a disc, only across the same surface (similar depth).
float lightAt(vec2 uv)
{
 float d = depth(uv);
 float sum = luma(scene(uv)), weight = 1.0;
 for (int i = 0; i < 16; i++)
 {
  float a = float(i) * 2.39996;
  vec2 q = uv + vec2(cos(a), sin(a)) * sqrt((float(i) + 0.5) / 16.0) * lightBlur * px;
  float w = exp(-abs(depth(q) - d) / (0.03 * d));
  sum += luma(scene(q)) * w;
  weight += w;
 }
 return sum / weight;
}

vec3 world(vec2 uv)
{
 vec3 c = scene(uv);
 if (isSky(uv)) return c;

 // Bands: quantise the light, keep the texture under it.
 float light = max(lightAt(uv), 1e-3);
 float q = light * bands;
 float banded = (floor(q) + smoothstep(0.5 - soft * 0.5, 0.5 + soft * 0.5 + 1e-3, fract(q))) / bands;
 banded = max(banded, 0.5 / bands);
 vec3 albedo = c / light;
 vec3 plain = albedo / max(luma(albedo), 1e-3) * 0.75;
 vec3 cel = mix(plain, albedo, detail) * banded;
 cel = mix(cel * shadowTint, cel, smoothstep(0.5 / bands, 1.5 / bands, banded));
 cel = mix(vec3(luma(cel)), cel, sat);

 // Ink.
 float line = inkAt(uv) * ink * (1.0 - smoothstep(inkFade * 50.0, inkFade * 100.0, depth(uv)));
 return mix(cel, inkColour, line);
}
