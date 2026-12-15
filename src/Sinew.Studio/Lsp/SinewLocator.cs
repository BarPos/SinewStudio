namespace Sinew.Studio.Lsp;

/// <summary>
/// Finds the sinew program that Studio runs for the language server: the one named by
/// SINEW_STUDIO_SINEW, else the one bundled next to Studio, else the first on the PATH.
/// </summary>
internal static class SinewLocator
{
    public const string Variable = "SINEW_STUDIO_SINEW";

    public static string ExecutableName => OperatingSystem.IsWindows() ? "sinew.exe" : "sinew";

    public static string? Find()
        => Find(Environment.GetEnvironmentVariable(Variable), AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));

    public static string? Find(string? configured, string baseDirectory, string? path)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        }

        string bundled = Path.Combine(baseDirectory, ExecutableName);
        if (File.Exists(bundled))
        {
            return bundled;
        }

        foreach (string folder in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(folder, ExecutableName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
