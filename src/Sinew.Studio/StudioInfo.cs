using System.Reflection;
using BarPos.Sinew.Runtime;

namespace Sinew.Studio;

internal static class StudioInfo
{
    public static string Version { get; } =
        typeof(StudioInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0.0.dev";

    public static string EngineVersion => SinewEngine.Version;
}
