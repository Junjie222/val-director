using System.Text.Json;
namespace ValorantMvm;

// Resolves only a proven exported scalar chain. Callers hash-pin every raw export before passing it here.
// The flattened MI parameters win; otherwise child overrides win over parent overrides and base defaults.
static class NativeNormalIntensity
{
 const string Scalar="NMINT A";
 static InvalidDataException Bad()=>new("Native normal intensity inheritance is absent or malformed.");
 static double Number(JsonElement value)=>value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out var n)&&double.IsFinite(n)?n:throw Bad();
 static string Package(string value)
 {
  if(value.StartsWith("ShooterGame/Content/",StringComparison.Ordinal))value="/Game/"+value[20..];
  var dot=value.IndexOf('.');if(dot>=0)value=value[..dot];return value;
 }
 internal static double Resolve(JsonElement material,IReadOnlyList<JsonElement> chain)
 {
  try{return ResolveChecked(material,chain);}catch(Exception e)when(e is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException){throw Bad();}
 }
 static double ResolveChecked(JsonElement material,IReadOnlyList<JsonElement> chain)
 {
  if(chain.Count is <2 or >16)throw Bad();var packages=new HashSet<string>(StringComparer.Ordinal);
  // Check the complete parent chain even when a child overrides the value.
  for(var i=0;i<chain.Count;i++)
  {
   var raw=chain[i];var package=Package(raw.GetProperty("Package").GetString()??throw Bad());if(!packages.Add(package))throw Bad();
   var type=raw.GetProperty("Type").GetString();var props=raw.GetProperty("Properties");
   if(i<chain.Count-1)
   {
    if(type!="MaterialInstanceConstant"||Package(props.GetProperty("Parent").GetProperty("ObjectPath").GetString()??throw Bad())!=Package(chain[i+1].GetProperty("Package").GetString()??throw Bad()))throw Bad();
   }
   else if(type!="Material"||props.TryGetProperty("Parent",out _))throw Bad();
  }
  var scalars=material.GetProperty("Parameters").GetProperty("Scalars");
  if(scalars.TryGetProperty(Scalar,out var direct))return Number(direct);
  for(var i=0;i<chain.Count-1;i++)
  {
   var props=chain[i].GetProperty("Properties");if(!props.TryGetProperty("ScalarParameterValues",out var values))continue;
   var found=false;double result=0;
   foreach(var entry in values.EnumerateArray())if(IsScalar(entry.GetProperty("ParameterInfo")))
   {if(found)throw Bad();found=true;result=Number(entry.GetProperty("ParameterValue"));}
   if(found)return result;
  }
  var cache=chain[^1].GetProperty("CachedExpressionData");var infos=cache.GetProperty("RuntimeEntries").GetProperty("ParameterInfoSet").EnumerateArray().ToArray();var defaults=cache.GetProperty("ScalarValues").EnumerateArray().ToArray();
  if(infos.Length!=defaults.Length)throw Bad();var index=-1;
  for(var i=0;i<infos.Length;i++)if(IsScalar(infos[i])){if(index>=0)throw Bad();index=i;}
  if(index<0)throw Bad();return Number(defaults[index]);
 }
 static bool IsScalar(JsonElement info)
 {
  if(info.GetProperty("Name").GetString()!=Scalar)return false;
  if(info.GetProperty("Association").GetString()!="EMaterialParameterAssociation::GlobalParameter"||info.GetProperty("Index").GetInt32()!=-1)throw Bad();return true;
 }
}
