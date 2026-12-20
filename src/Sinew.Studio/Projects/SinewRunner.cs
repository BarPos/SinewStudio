using System.Diagnostics;
using System.Text;
using Sinew.Studio.Lsp;

namespace Sinew.Studio.Projects;

/// <summary>
/// Runs the sinew program in a project folder (<c>sinew task</c>, <c>sinew test</c>, <c>sinew run</c>) and hands its
/// output over line by line, as a terminal would show it.
/// </summary>
internal static class SinewRunner
{
    /// <summary>
    /// Runs <c>sinew</c> with <paramref name="arguments"/> in <paramref name="folder"/>, calling <paramref name="line"/>
    /// for every line it prints (on a worker thread), and returns its exit code. Cancelling kills it and its children.
    /// <paramref name="input"/>, when given, is written to its standard input (a secret's value, never an argument).
    /// </summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, string folder, Action<string> line, CancellationToken cancel, string? input = null)
    {
        string sinew = SinewLocator.Find()
            ?? throw new FileNotFoundException("sinew was not found next to Studio or on the PATH");
        var start = new ProcessStartInfo(sinew)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["NO_COLOR"] = "1";
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                line(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                line(e.Data);
            }
        };
        process.Start();
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input);
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It ended by itself.
            }

            throw;
        }

        // WaitForExitAsync returns once the output is read to the end.
        return process.ExitCode;
    }
}
