using System.Diagnostics;

namespace Sinew.Studio;

/// <summary>
/// Fixes what an installed Studio inherits when it is started from Finder, the Dock or the Start menu instead of a
/// terminal: the working folder (/ on macOS, the install folder on Windows) and, on macOS, a PATH without the
/// folders the person's shell adds, where Node's npx (for the Claude agent) usually lives.
/// </summary>
internal static class StartupEnvironment
{
    private const string Start = "__SINEW_STUDIO_PATH__";
    private const string End = "__SINEW_STUDIO_END__";

    /// <summary>Moves to the home folder when started in an unhelpful one, and on macOS fetches the login shell's PATH in the background.</summary>
    public static void Prepare()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && Directory.Exists(home) && IsUnhelpfulFolder(Environment.CurrentDirectory, AppContext.BaseDirectory, OperatingSystem.IsWindows() ? Environment.SystemDirectory : null))
        {
            Directory.SetCurrentDirectory(home);
        }

        if (OperatingSystem.IsMacOS())
        {
            ShellPath = Task.Run(AddLoginShellPath);
        }
    }

    /// <summary>The background fetch of the login shell's PATH on macOS; completed elsewhere.</summary>
    public static Task ShellPath { get; private set; } = Task.CompletedTask;

    /// <summary>Whether a working folder is one a person never means: the root, the program's own folder, or Windows' system folder.</summary>
    internal static bool IsUnhelpfulFolder(string current, string programFolder, string? systemFolder)
    {
        string Trim(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string folder = Trim(current);
        return Path.GetPathRoot(folder) is { } root && string.Equals(Trim(root), folder, comparison)
            || string.Equals(folder, Trim(programFolder), comparison)
            || systemFolder is not null && string.Equals(folder, Trim(systemFolder), comparison);
    }

    /// <summary>The PATH a shell printed between the markers, or null when the output has none.</summary>
    internal static string? ParseShellOutput(string output)
    {
        int start = output.IndexOf(Start, StringComparison.Ordinal);
        int end = start < 0 ? -1 : output.IndexOf(End, start + Start.Length, StringComparison.Ordinal);
        return end < 0 ? null : output[(start + Start.Length)..end];
    }

    /// <summary>The shell's folders first, then the ones the process already had, each once.</summary>
    internal static string Merge(string shellPath, string? current)
    {
        var folders = new List<string>();
        foreach (string folder in shellPath.Split(Path.PathSeparator).Concat((current ?? "").Split(Path.PathSeparator)))
        {
            if (folder.Length > 0 && !folders.Contains(folder, StringComparer.Ordinal))
            {
                folders.Add(folder);
            }
        }

        return string.Join(Path.PathSeparator, folders);
    }

    private static void AddLoginShellPath()
    {
        string? shellPath = null;
        try
        {
            string shell = Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s && File.Exists(s) ? s : "/bin/zsh";
            var start = new ProcessStartInfo(shell)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            // A login, interactive shell reads the same files a terminal does (.zprofile, .zshrc), where Homebrew and nvm add their folders.
            foreach (string arg in new[] { "-l", "-i", "-c", $"printf '{Start}%s{End}' \"$PATH\"" })
            {
                start.ArgumentList.Add(arg);
            }

            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                shellPath = ParseShellOutput(output.GetAwaiter().GetResult());
            }
            else
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            // No usable shell: the well-known folders below still help.
        }

        // Homebrew on Apple silicon and on Intel Macs, where Node usually is.
        string known = string.Join(Path.PathSeparator, new[] { "/opt/homebrew/bin", "/usr/local/bin" }.Where(Directory.Exists));
        string merged = Merge(shellPath is { Length: > 0 } ? shellPath + Path.PathSeparator + known : known, Environment.GetEnvironmentVariable("PATH"));
        Environment.SetEnvironmentVariable("PATH", merged);
    }
}
