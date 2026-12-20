using System.Text;
using System.Text.Json;

namespace Sinew.Studio.Projects;

/// <summary>One secret the project's code uses: where its value comes from, if anywhere.</summary>
/// <param name="Name">The name given to secret().</param>
/// <param name="Source">environment, keychain or the .env file it is in; null when it is missing.</param>
/// <param name="UsedIn">The files that use it, relative to the folder.</param>
internal sealed record SecretEntry(string Name, string? Source, IReadOnlyList<string> UsedIn)
{
    public bool IsSet => Source is not null;

    public bool InKeychain => Source == ProjectSecrets.KeychainSource;
}

/// <summary>What <c>sinew secrets check --json</c> reported.</summary>
/// <param name="Keychain">The name of the OS keychain, or null when there is none.</param>
internal sealed record SecretsReport(string? Keychain, IReadOnlyList<SecretEntry> Secrets);

/// <summary>
/// The secrets of a project or solution, through the bundled sinew: <c>sinew secrets check --json</c>,
/// <c>sinew secrets set</c> (the value goes in on standard input, never as an argument) and <c>sinew secrets remove</c>.
/// Studio never reads or keeps a secret's value itself.
/// </summary>
internal static class ProjectSecrets
{
    public const string KeychainSource = "keychain";

    /// <summary>The message shown when the bundled sinew is older than the keychain commands.</summary>
    public const string TooOld = "This version of sinew cannot list secrets yet. Update Sinew Studio to manage them here.";

    /// <summary>Lists the secrets the code in <paramref name="folder"/> uses, for <paramref name="environment"/>.</summary>
    /// <exception cref="InvalidOperationException">sinew did not answer with a list (too old, or it failed).</exception>
    public static async Task<SecretsReport> CheckAsync(string folder, string? environment, CancellationToken cancel = default)
    {
        var output = new StringBuilder();
        var arguments = new List<string> { "secrets", "check", "--json" };
        AddEnvironment(arguments, environment);
        await SinewRunner.RunAsync(arguments, folder, line => { lock (output) { output.AppendLine(line); } }, cancel);
        string text;
        lock (output)
        {
            text = output.ToString();
        }

        return Parse(text) ?? throw new InvalidOperationException(text.Contains("Usage", StringComparison.OrdinalIgnoreCase) || text.Contains("sinew secrets", StringComparison.Ordinal) ? TooOld : FirstLine(text));
    }

    /// <summary>Stores <paramref name="value"/> as <paramref name="name"/> in the OS keychain; returns sinew's message and whether it worked.</summary>
    public static Task<(bool Ok, string Message)> SetAsync(string folder, string name, string? environment, string value, CancellationToken cancel = default)
    {
        var arguments = new List<string> { "secrets", "set", name };
        AddEnvironment(arguments, environment);
        return RunAsync(arguments, folder, value, cancel);
    }

    /// <summary>Removes <paramref name="name"/> from the OS keychain; returns sinew's message and whether it worked.</summary>
    public static Task<(bool Ok, string Message)> RemoveAsync(string folder, string name, string? environment, CancellationToken cancel = default)
    {
        var arguments = new List<string> { "secrets", "remove", name };
        AddEnvironment(arguments, environment);
        return RunAsync(arguments, folder, null, cancel);
    }

    /// <summary>Whether <paramref name="name"/> can name a secret (the same rule as sinew's).</summary>
    public static bool IsName(string name) => name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    /// <summary>Reads the JSON of <c>sinew secrets check --json</c>; null when the text is not that.</summary>
    internal static SecretsReport? Parse(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..]);
            var root = document.RootElement;
            if (!root.TryGetProperty("secrets", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? keychain = root.TryGetProperty("keychain", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            var secrets = new List<SecretEntry>();
            foreach (var item in list.EnumerateArray())
            {
                string name = item.GetProperty("name").GetString() ?? "";
                string? source = item.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                var usedIn = new List<string>();
                if (item.TryGetProperty("usedIn", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    usedIn.AddRange(files.EnumerateArray().Select(f => f.GetString() ?? "").Where(f => f.Length > 0));
                }

                secrets.Add(new SecretEntry(name, source, usedIn));
            }

            return new SecretsReport(keychain, secrets);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Says where a secret's value comes from, for people.</summary>
    public static string Describe(SecretEntry secret) => secret.Source switch
    {
        null => "Missing",
        "environment" => "From an environment variable",
        KeychainSource => "In the keychain",
        var file => "In " + file,
    };

    private static async Task<(bool Ok, string Message)> RunAsync(List<string> arguments, string folder, string? input, CancellationToken cancel)
    {
        var output = new StringBuilder();
        int code = await SinewRunner.RunAsync(arguments, folder, line => { lock (output) { output.AppendLine(line); } }, cancel, input);
        string text;
        lock (output)
        {
            text = output.ToString().Trim();
        }

        return (code == 0, text);
    }

    private static void AddEnvironment(List<string> arguments, string? environment)
    {
        if (!string.IsNullOrWhiteSpace(environment))
        {
            arguments.Add("--env");
            arguments.Add(environment.Trim());
        }
    }

    private static string FirstLine(string text)
    {
        string line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 0 ? line : "sinew could not list the secrets.";
    }
}
