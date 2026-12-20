using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Sinew.Studio.Projects;

/// <summary>A changed file as <c>git status</c> reports it.</summary>
/// <param name="Path">The path from the repository's top folder, with / between folders.</param>
/// <param name="Index">The staged change: M, A, D, R, C, or ' ' for none; '?' for an untracked file.</param>
/// <param name="WorkTree">The change not staged yet: M, D, or ' ' for none; '?' for an untracked file.</param>
/// <param name="OldPath">The path before a rename, or null.</param>
internal sealed record GitChange(string Path, char Index, char WorkTree, string? OldPath = null)
{
    public bool Untracked => Index == '?';

    /// <summary>Whether part of the change is staged.</summary>
    public bool Staged => !Untracked && Index != ' ';

    /// <summary>Whether part of the change is not staged yet (untracked files included).</summary>
    public bool Unstaged => Untracked || WorkTree != ' ';

    /// <summary>Whether git could not merge the file (both sides changed it).</summary>
    public bool Conflicted => Index == 'U' || WorkTree == 'U' || (Index == 'A' && WorkTree == 'A') || (Index == 'D' && WorkTree == 'D');

    /// <summary>A word for the change, for the list: modified, added, deleted, renamed, new, conflict.</summary>
    public string Kind(bool staged)
    {
        if (Conflicted)
        {
            return "conflict";
        }

        char code = Untracked ? '?' : staged ? Index : WorkTree;
        return code switch
        {
            'M' or 'T' => "modified",
            'A' => "added",
            'D' => "deleted",
            'R' => "renamed",
            'C' => "copied",
            '?' => "new",
            _ => "changed",
        };
    }
}

/// <summary>What <c>git status</c> says about a repository.</summary>
/// <param name="Root">The repository's top folder.</param>
/// <param name="Branch">The branch checked out, or null when HEAD is detached.</param>
/// <param name="Upstream">The branch it tracks, such as origin/main, or null.</param>
internal sealed record GitStatus(string Root, string? Branch, string? Upstream, int Ahead, int Behind, IReadOnlyList<GitChange> Changes, bool NoCommits)
{
    public IEnumerable<GitChange> Staged => Changes.Where(c => c.Staged);

    public IEnumerable<GitChange> Unstaged => Changes.Where(c => c.Unstaged);
}

/// <summary>What a git command printed and how it ended.</summary>
internal sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;

    /// <summary>The error, or the output when git wrote its message there (as commit does).</summary>
    public string Message => (Error.Trim().Length > 0 ? Error : Output).Trim();
}

/// <summary>
/// The Git pane's view of a repository, through the git program installed on the computer, so the person's own
/// settings apply: their name and email, hooks, and commit signing (commit.gpgsign with GPG, SSH or 1Password).
/// </summary>
internal static class GitRepo
{
    /// <summary>What the pane says when git is not installed.</summary>
    public const string NotInstalled = "Git was not found. Install it from git-scm.com (on macOS: xcode-select --install) and open the pane again.";

    /// <summary>The program to run; tests and the smoke test may point it elsewhere.</summary>
    public static string Program { get; set; } = Environment.GetEnvironmentVariable("SINEW_STUDIO_GIT") is { Length: > 0 } git ? git : "git";

    /// <summary>The top folder of the repository <paramref name="folder"/> is in, or null when it is in none.</summary>
    public static async Task<string?> FindRootAsync(string folder, CancellationToken cancel = default)
    {
        var result = await RunAsync(folder, ["rev-parse", "--show-toplevel"], cancel);
        if (!result.Success || result.Output.Trim() is not { Length: > 0 } root)
        {
            return null;
        }

        // Git gives the real path (/private/var/… for /var/… on macOS, resolved links elsewhere).
        // Keep the spelling of the folder that was opened when one of its parents is that top folder.
        for (var dir = new DirectoryInfo(Path.GetFullPath(folder)); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }
        }

        return Path.GetFullPath(root);
    }

    /// <summary>The status of the repository with top folder <paramref name="root"/>.</summary>
    public static async Task<GitStatus> StatusAsync(string root, CancellationToken cancel = default)
    {
        var result = await RunAsync(root, ["status", "--porcelain=v1", "--branch", "-z", "--untracked-files=all"], cancel);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return ParseStatus(root, result.Output);
    }

    /// <summary>Reads <c>git status --porcelain=v1 --branch -z</c>.</summary>
    internal static GitStatus ParseStatus(string root, string text)
    {
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0;
        bool noCommits = false;
        var changes = new List<GitChange>();
        string[] parts = text.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 0)
            {
                continue;
            }

            if (part.StartsWith("## ", StringComparison.Ordinal))
            {
                (branch, upstream, ahead, behind, noCommits) = ParseBranch(part[3..]);
                continue;
            }

            if (part.Length < 4)
            {
                continue;
            }

            char x = part[0], y = part[1];
            string path = part[3..];
            string? old = null;
            if ((x is 'R' or 'C') && i + 1 < parts.Length)
            {
                old = parts[++i];
            }

            changes.Add(new GitChange(path, x, y, old));
        }

        changes.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new GitStatus(root, branch, upstream, ahead, behind, changes, noCommits);
    }

    // "main...origin/main [ahead 1, behind 2]", "No commits yet on main", "HEAD (no branch)".
    private static (string? Branch, string? Upstream, int Ahead, int Behind, bool NoCommits) ParseBranch(string line)
    {
        bool noCommits = false;
        foreach (string prefix in new[] { "No commits yet on ", "Initial commit on " })
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                noCommits = true;
                line = line[prefix.Length..];
            }
        }

        if (line.StartsWith("HEAD (no branch)", StringComparison.Ordinal))
        {
            return (null, null, 0, 0, noCommits);
        }

        int ahead = 0, behind = 0;
        int bracket = line.IndexOf(" [", StringComparison.Ordinal);
        if (bracket >= 0)
        {
            foreach (string item in line[(bracket + 2)..].TrimEnd(']').Split(", "))
            {
                string[] words = item.Split(' ');
                if (words.Length == 2 && int.TryParse(words[1], out int n))
                {
                    if (words[0] == "ahead")
                    {
                        ahead = n;
                    }
                    else if (words[0] == "behind")
                    {
                        behind = n;
                    }
                }
            }

            line = line[..bracket];
        }

        int dots = line.IndexOf("...", StringComparison.Ordinal);
        return dots >= 0 ? (line[..dots], line[(dots + 3)..], ahead, behind, noCommits) : (line, null, ahead, behind, noCommits);
    }

    /// <summary>
    /// The diff of one file: the staged part when <paramref name="staged"/>, else the part not staged yet. An untracked
    /// file shows as added in full.
    /// </summary>
    public static async Task<string> DiffAsync(string root, GitChange change, bool staged, CancellationToken cancel = default)
    {
        GitResult result;
        if (change.Untracked)
        {
            // --no-index exits with 1 when the files differ, which they always do here.
            result = await RunAsync(root, ["diff", "--no-color", "--no-index", "--", NullDevice, change.Path], cancel);
            return result.Output.Length > 0 ? result.Output : result.Error;
        }

        List<string> arguments = ["diff", "--no-color", "--no-ext-diff"];
        if (staged)
        {
            arguments.Add("--cached");
        }

        arguments.Add("--");
        if (change.OldPath is { } old && staged)
        {
            arguments.Add(old);
        }

        arguments.Add(change.Path);
        result = await RunAsync(root, arguments, cancel);
        return result.Success ? result.Output : result.Message;
    }

    // Git for Windows understands /dev/null here too.
    private const string NullDevice = "/dev/null";

    /// <summary>Stages the files (git add), deletions included.</summary>
    public static Task<GitResult> StageAsync(string root, IEnumerable<string> paths, CancellationToken cancel = default)
        => RunAsync(root, ["add", "--all", "--", .. paths], cancel);

    /// <summary>Takes the files out of the next commit, keeping the changes in the folder.</summary>
    public static async Task<GitResult> UnstageAsync(string root, IEnumerable<string> paths, bool noCommits, CancellationToken cancel = default)
    {
        string[] list = [.. paths];
        // Before the first commit there is no HEAD to go back to: take the files out of the index instead.
        return noCommits
            ? await RunAsync(root, ["rm", "--cached", "-r", "-q", "--", .. list], cancel)
            : await RunAsync(root, ["reset", "-q", "HEAD", "--", .. list], cancel);
    }

    /// <summary>
    /// Commits what is staged with <paramref name="message"/>, through git, so the person's settings decide whether it
    /// is signed. The message goes in on standard input, never as an argument.
    /// </summary>
    public static Task<GitResult> CommitAsync(string root, string message, CancellationToken cancel = default)
        => RunAsync(root, ["commit", "--file", "-"], cancel, input: message.ReplaceLineEndings("\n").TrimEnd() + "\n");

    /// <summary>Whether git will sign commits in <paramref name="root"/> (commit.gpgsign), and with what (gpg.format).</summary>
    public static async Task<string?> SigningAsync(string root, CancellationToken cancel = default)
    {
        var sign = await RunAsync(root, ["config", "--get", "--type=bool", "commit.gpgsign"], cancel);
        if (!sign.Success || sign.Output.Trim() != "true")
        {
            return null;
        }

        var format = await RunAsync(root, ["config", "--get", "gpg.format"], cancel);
        return format.Success && format.Output.Trim() is { Length: > 0 } kind ? kind : "openpgp";
    }

    /// <summary>The last commit's short id and subject, or null before the first commit.</summary>
    public static async Task<string?> LastCommitAsync(string root, CancellationToken cancel = default)
    {
        var result = await RunAsync(root, ["log", "-1", "--format=%h %s"], cancel);
        return result.Success && result.Output.Trim() is { Length: > 0 } line ? line : null;
    }

    /// <summary>Makes <paramref name="folder"/> a repository (git init).</summary>
    public static Task<GitResult> InitAsync(string folder, CancellationToken cancel = default) => RunAsync(folder, ["init"], cancel);

    /// <summary>Runs git in <paramref name="folder"/>; throws <see cref="FileNotFoundException"/> when git is not installed.</summary>
    public static async Task<GitResult> RunAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancel = default, string? input = null)
    {
        var start = new ProcessStartInfo(Program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        // Paths as they are (no octal escapes), and never wait for a pager or an editor.
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.quotepath=false");
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_PAGER"] = "cat";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new FileNotFoundException(NotInstalled);
        }
        catch (Win32Exception)
        {
            throw new FileNotFoundException(NotInstalled);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync(cancel);
            var error = process.StandardError.ReadToEndAsync(cancel);
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input);
            }

            process.StandardInput.Close();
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
                }

                throw;
            }

            return new GitResult(process.ExitCode, await output, await error);
        }
    }
}
