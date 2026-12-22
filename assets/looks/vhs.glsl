// VHS: colour bleed, tracking wobble, scanlines, tape noise and faded blacks.
//
// @param bleed "Colour bleed" 2.5 0 8
// @param wobble "Tracking wobble" 0.5 0 2
// @param scan "Scanlines" 0.3 0 1
// @param lines "Line count" 240 120 720
// @param tapeNoise "Noise" 0.08 0 0.4
// @param fade "Faded blacks" 0.12 0 0.5
// @param warm "Warmth" 0.35 0 1

vec3 final(vec2 uv)
{
 float t = uTime;
 float band = floor(uv.y * lines);
 float jitter = (noise(vec2(band * 0.05, t * 6.0)) - 0.5) * wobble * 0.004;
 float tear = smoothstep(0.9, 1.0, noise(vec2(t * 0.7, 3.1))) * (1.0 - smoothstep(0.0, 0.08, uv.y));
 vec2 u = uv + vec2(jitter + tear * 0.02, 0.0);

 float s = bleed * px.x;
 vec3 c = vec3(scene(u + vec2(s, 0.0)).r, scene(u).g, scene(u - vec2(s, 0.0)).b);

 c *= 1.0 - scan * 0.5 * (0.5 + 0.5 * cos(uv.y * lines * 2.0 * PI));
 c += (hash(floor(uv * uResolution / max(uPixelScale, 1.0)) + fract(t * 30.0) * 97.0) - 0.5) * tapeNoise;
 c = c * (1.0 - fade) + fade * vec3(0.13, 0.1, 0.15);
 c *= vec3(1.0 + 0.08 * warm, 1.0, 1.0 - 0.12 * warm);
 return c;
}
