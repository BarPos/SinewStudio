using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sinew.Studio.Updates;

/// <summary>How this Studio was installed, which decides how it updates.</summary>
internal enum InstallKind
{
    /// <summary>From the MSI, in Program Files: the new MSI is run, then Studio starts again.</summary>
    WindowsInstaller,

    /// <summary>Sinew Studio.app from the disk image: the new app replaces this one, then it starts again.</summary>
    MacApp,

    /// <summary>A zip, a build from source, or Linux: the release page opens for a download by hand.</summary>
    Portable,
}

/// <summary>Where this Studio lives and how a new version replaces it.</summary>
internal sealed record Installation(InstallKind Kind, string ProgramFolder, string Arch)
{
    /// <summary>This Studio: the folder of sinew-studio and the processor it runs on.</summary>
    public static Installation Current { get; } = Detect(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), RuntimeInformation.ProcessArchitecture);

    internal static Installation Detect(string programFolder, string programFiles, Architecture architecture)
    {
        string folder = Path.TrimEndingDirectorySeparator(programFolder);
        string arch = architecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows() && programFiles.Length > 0
            && string.Equals(folder, Path.Combine(programFiles, "Sinew Studio"), StringComparison.OrdinalIgnoreCase))
        {
            return new Installation(InstallKind.WindowsInstaller, folder, arch);
        }

        if (OperatingSystem.IsMacOS() && folder.EndsWith(".app/Contents/MacOS", StringComparison.Ordinal))
        {
            return new Installation(InstallKind.MacApp, folder, arch);
        }

        return new Installation(InstallKind.Portable, folder, arch);
    }

    /// <summary>The .app folder for a Mac app (the folder that holds Contents).</summary>
    public string AppBundle => Path.GetDirectoryName(Path.GetDirectoryName(ProgramFolder)!)!;

    /// <summary>The file of <paramref name="release"/> that updates this installation; null for a portable one, or when the release lacks it.</summary>
    public ReleaseAsset? AssetIn(StudioRelease release)
    {
        string suffix = Kind switch
        {
            InstallKind.WindowsInstaller => $"-win-{Arch}.msi",
            InstallKind.MacApp => $"-osx-{Arch}.dmg",
            _ => "",
        };
        return suffix.Length == 0 ? null : release.Assets.FirstOrDefault(a => a.Name.StartsWith("sinew-studio-", StringComparison.Ordinal) && a.Name.EndsWith(suffix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Starts the helper that waits for Studio to close, installs <paramref name="file"/> and starts the new Studio.
    /// The caller then closes Studio.
    /// </summary>
    public void StartInstaller(string file)
    {
        int pid = Environment.ProcessId;
        switch (Kind)
        {
            case InstallKind.WindowsInstaller:
            {
                // Windows asks for an administrator (the MSI installs for all users); the MSI shows its progress.
                string exe = Path.Combine(ProgramFolder, "sinew-studio.exe");
                string script =
                    $"Wait-Process -Id {pid} -ErrorAction SilentlyContinue; " +
                    $"$p = Start-Process msiexec.exe -ArgumentList '/i', '{Quote(file)}', '/passive', '/norestart' -Wait -PassThru; " +
                    $"if ($p.ExitCode -in 0, 3010) {{ Start-Process '{Quote(exe)}' }}";
                var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-Command", script })
                {
                    start.ArgumentList.Add(arg);
                }

                Process.Start(start);
                break;
            }

            case InstallKind.MacApp:
            {
                // Copies the new app next to this one and swaps them; where that is not allowed, opens the disk image
                // in Finder so the app can be dragged to Applications by hand.
                string app = AppBundle;
                string script = MacScript;
                var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
                foreach (string arg in new[] { "-c", script, "sinew-studio-update", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), file, app })
                {
                    start.ArgumentList.Add(arg);
                }

                Process.Start(start);
                break;
            }

            default:
                throw new InvalidOperationException("a portable Studio is updated by hand");
        }
    }

    /// <summary>
    /// Replaces the Mac app at <paramref name="app"/> with the one in <paramref name="dmg"/> now, without starting it,
    /// and returns the helper's exit code (0 when replaced). <c>sinew-studio --apply-update</c> runs this, so CI can
    /// check the swap on a real Mac.
    /// </summary>
    public static int ApplyMacUpdate(string dmg, string app)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        foreach (string arg in new[] { "-c", MacScript, "sinew-studio-update", "none", dmg, app, "--no-open" })
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>
    /// The macOS helper: $1 Studio's process id (none: do not wait), $2 the disk image, $3 the installed .app,
    /// $4 --no-open to leave the app closed. Exits 0 when the app was replaced, 1 when the disk image was opened instead.
    /// </summary>
    internal const string MacScript =
        """
        pid=$1; dmg=$2; app=$3; mode=${4:-}
        if [ "$pid" != none ]; then
          while kill -0 "$pid" 2>/dev/null; do sleep 0.2; done
        fi
        mount=$(mktemp -d)
        if hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$mount" >/dev/null; then
          new="$(dirname "$app")/.Sinew Studio.app.new"
          old="$(dirname "$app")/.Sinew Studio.app.old"
          rm -rf "$new" "$old"
          if ditto "$mount/Sinew Studio.app" "$new" && mv "$app" "$old" && mv "$new" "$app"; then
            rm -rf "$old"
            hdiutil detach "$mount" -quiet
            [ "$mode" = --no-open ] || open "$app"
            exit 0
          fi
          rm -rf "$new"
          [ -d "$app" ] || mv "$old" "$app"
          hdiutil detach "$mount" -quiet
        fi
        [ "$mode" = --no-open ] || open "$dmg"
        exit 1
        """;

    private static string Quote(string text) => text.Replace("'", "''", StringComparison.Ordinal);
}
