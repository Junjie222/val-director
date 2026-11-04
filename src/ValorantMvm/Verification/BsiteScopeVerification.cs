using System.Text.Json;
namespace ValorantMvm;
static class BsiteScopeVerification
{
 public static void Run(string scenePath,string report)
 {
  if(File.Exists(report))throw new IOException("Report already exists");
  var scene=GltfScene.Load(scenePath,100);var property=typeof(GltfScene).GetProperty("ScopeNote");
  if(property is null)throw new Exception("Failed: hash-bound static snapshot scope disclosure is missing from the native scene");
  var note=property.GetValue(scene) as string;
  if(note is null||!note.Contains("50.834")||!note.Contains("camera",StringComparison.OrdinalIgnoreCase)||!note.Contains("VFX"))throw new Exception("Failed: frozen sample and reconstruction limits are missing");
  if(note.Contains("Compact"))
  {
   if(typeof(GltfScene).GetProperty("CameraRelativeModel") is null)throw new Exception("Failed: camera-relative recovered arms/weapon are not separated from the static world");
  }
  File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=true,SceneScopeNote=note,scene.TriangleCount,scene.TexturedMaterials}));
 }
}
