namespace ValorantMvm;

internal interface ITraceProgramApi
{
 int CreateShader();
 string? Compile(int shader,string source);
 int CreateProgram();
 string? Link(int program,int shader);
 void DeleteShader(int shader);
 void DeleteProgram(int program);
}

internal static class TraceProgramCompiler
{
 internal static int Build(ITraceProgramApi api,string source)
 {
  var shader=api.CreateShader();var program=0;
  try
  {
   if(shader==0)throw new InvalidOperationException("Path tracer could not create a compute shader.");
   var compile=api.Compile(shader,source);
   if(compile is not null)throw new InvalidOperationException("Path tracer shader rejected: "+compile);
   program=api.CreateProgram();
   if(program==0)throw new InvalidOperationException("Path tracer could not create a compute program.");
   var link=api.Link(program,shader);
   if(link is not null)throw new InvalidOperationException("Path tracer program rejected: "+link);
   var linked=program;program=0;return linked;
  }
  finally
  {
   try{if(program!=0)api.DeleteProgram(program);}
   finally{if(shader!=0)api.DeleteShader(shader);}
  }
 }
}
