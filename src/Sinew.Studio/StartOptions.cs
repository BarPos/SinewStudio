namespace Sinew.Studio;

/// <summary>The command line of sinew-studio.</summary>
internal sealed record StartOptions
{
    public const string Usage =
        """
        Usage: sinew-studio [file.snw | folder] [options]

          file.snw        opens the file in the editor
          folder          opens the folder as the project
          --smoke-test    opens the window, runs a few checks, prints the result and exits (for CI)
          --version, -v   prints the version
          --help, -h      prints this help
        """;

    public string? File { get; init; }

    public bool SmokeTest { get; init; }

    public bool ShowVersion { get; init; }

    public bool ShowHelp { get; init; }

    public static StartOptions Parse(IReadOnlyList<string> args)
    {
        var options = new StartOptions();
        foreach (string arg in args)
        {
            options = arg switch
            {
                "--smoke-test" => options with { SmokeTest = true },
                "--version" or "-v" => options with { ShowVersion = true },
                "--help" or "-h" => options with { ShowHelp = true },
                _ when arg.StartsWith('-') => throw new ArgumentException($"unknown option {arg}"),
                _ when options.File is not null => throw new ArgumentException("only one file can be opened"),
                _ => options with { File = arg },
            };
        }

        return options;
    }
}
