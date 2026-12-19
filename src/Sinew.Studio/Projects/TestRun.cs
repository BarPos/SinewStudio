namespace Sinew.Studio.Projects;

/// <summary>How a test came out the last time it ran.</summary>
internal enum TestOutcome
{
    NotRun,
    Running,
    Passed,
    Failed,
}

/// <summary>One test file and what happened to it: <paramref name="Details"/> is why it failed.</summary>
internal sealed record TestResult(string File, TestOutcome Outcome, string Details);

/// <summary>Reads what <c>sinew test</c> prints: "ok    file", or "FAIL  file" followed by indented lines.</summary>
internal static class TestRun
{
    /// <summary>
    /// The tests in <paramref name="output"/>, with paths made full against <paramref name="folder"/> (where sinew
    /// test ran). Lines that are not about a test, such as the summary, are left out.
    /// </summary>
    public static List<TestResult> Parse(IEnumerable<string> output, string folder)
    {
        var results = new List<TestResult>();
        string? failing = null;
        var details = new List<string>();

        void Finish()
        {
            if (failing is not null)
            {
                results.Add(new TestResult(failing, TestOutcome.Failed, string.Join("\n", details)));
                failing = null;
                details.Clear();
            }
        }

        foreach (string line in output)
        {
            if (line.StartsWith("ok    ", StringComparison.Ordinal))
            {
                Finish();
                results.Add(new TestResult(FullPath(line[6..], folder), TestOutcome.Passed, ""));
            }
            else if (line.StartsWith("FAIL  ", StringComparison.Ordinal))
            {
                Finish();
                failing = FullPath(line[6..], folder);
            }
            else if (failing is not null && line.StartsWith("      ", StringComparison.Ordinal))
            {
                details.Add(line[6..]);
            }
            else
            {
                Finish();
            }
        }

        Finish();
        return results;
    }

    /// <summary>The .snw and .snwnb files under <paramref name="testsFolder"/>, as sinew test finds them.</summary>
    public static List<string> Find(string testsFolder)
    {
        if (!Directory.Exists(testsFolder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(testsFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".snw", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".snwnb", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string FullPath(string file, string folder) => Path.GetFullPath(Path.Combine(folder, file.Trim()));
}
