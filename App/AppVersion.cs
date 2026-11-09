namespace ValorantMvm;
// The release label shown on the start screen. It is set once, as InformationalVersion in ValorantDirector.csproj.
static class AppVersion
{
 internal static readonly string Text=typeof(AppVersion).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion??"development build";
}
