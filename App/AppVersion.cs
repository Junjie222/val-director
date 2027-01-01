namespace ValorantMvm;
// The release label shown on the start screen. It is set once, as InformationalVersion in ValorantDirector.csproj.
static class AppVersion
{
 // Opened in the browser when someone asks for updates; the app itself never connects.
 internal const string ReleasesPage="https://github.com/Junjie222/val-director/releases";
 internal const string BuildingPage="https://github.com/Junjie222/val-director#building";
 internal static readonly string Text=typeof(AppVersion).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion??"development build";
}
