using System.Globalization;
using System.Text.RegularExpressions;

namespace ValorantMvm;

// Shader preflight only. Texture APIs and resource limits are still checked by their GL callers.
// Keep API and GLSL versions separate: the compiled sources declare #version 460.
internal static class TraceCapabilities
{
 internal sealed record Snapshot(int Major,int Minor,string? ShadingLanguageVersion,IReadOnlySet<string>? Extensions);
 internal static void Require(Func<Snapshot> read)
 {
  Snapshot caps;
  try{caps=read();}
  catch(Exception error){throw new InvalidOperationException("Path tracer capability query failed. No trace frame was started.",error);}
  if(caps.Major<1||caps.Minor<0||caps.Extensions is null)
   throw new InvalidOperationException("Path tracer capability query returned invalid context or extension data. No trace frame was started.");
  // Khronos specifies a two-digit GLSL minor, optional numeric release, then optional space/vendor text.
  var match=Regex.Match(caps.ShadingLanguageVersion??"",@"\A([0-9]+)\.([0-9]{2})(?:\.[0-9]+)?(?: .*)?\z",RegexOptions.CultureInvariant);
  if(!match.Success||!int.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var languageMajor)
   ||!int.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var languageMinor))
   throw new InvalidOperationException("Path tracer capability query returned an invalid GLSL version. No trace frame was started.");
  var context=$"context {caps.Major}.{caps.Minor}, advertises GLSL {caps.ShadingLanguageVersion}";
  if(caps.Major<4||(caps.Major==4&&caps.Minor<3))
   throw new NotSupportedException($"Path tracing needs OpenGL 4.3 compute ({context}). No trace frame was started.");
  if(languageMajor<4||(languageMajor==4&&languageMinor<60))
   throw new NotSupportedException($"Path tracer shaders require GLSL 4.60 (#version 460; {context}). No trace frame was started.");
  if(!caps.Extensions.Contains("GL_ARB_bindless_texture"))
   throw new NotSupportedException($"Path tracing needs ARB_bindless_texture ({context}). No trace frame was started.");
 }
}
