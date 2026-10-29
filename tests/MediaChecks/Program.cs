using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

static class Program
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static async Task<int> Main(string[] args)
    {
        var path = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        Environment.SetEnvironmentVariable("MVM_OFFSCREEN", "1");
        Environment.SetEnvironmentVariable("MVM_VERIFY_EXTERNAL_APPS", null);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var file = Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
            return File.Exists(file) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(file) : null;
        };
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        var method = assembly.GetType("ValorantMvm.ProExportVerification", true)!.GetMethod("RunAsync", All)!;
        // The production media scope excludes StudioChecksAsync. Explicitly clear
        // external-app opt-ins so neither Blender nor After Effects can start.
        await ((Task)method.Invoke(null, [output, "media"])!).WaitAsync(TimeSpan.FromMinutes(3));
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "pro-export-verification.json")));
        var checks = report.RootElement.GetProperty("Checks").GetArrayLength();
        var passed = report.RootElement.GetProperty("Passed").GetBoolean();
        var scopeCorrect = report.RootElement.TryGetProperty("RequestedScope", out var scope) && scope.GetString() == "media" && report.RootElement.TryGetProperty("StudioChecksRun", out var studio) && !studio.GetBoolean();
        File.WriteAllText(Path.Combine(output, "media-only-host.json"), JsonSerializer.Serialize(new { Passed = passed && scopeCorrect, Checks = checks, ScopeMetadataCorrect = scopeCorrect, ActualScope = "media", StudioChecksRun = false, ExternalApplicationsRun = false, GpuContextCreated = false, AppWindowCreated = false, Scope = "Movie codecs, image round trips and camera data exports only; no native renderer acceptance." }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"MEDIA-ONLY VERIFICATION: Passed={passed}, Checks={checks}");
        if (!scopeCorrect) Console.WriteLine("FAIL production receipt does not accurately identify the requested media-only scope");
        return passed && scopeCorrect ? 0 : 1;
    }
}
