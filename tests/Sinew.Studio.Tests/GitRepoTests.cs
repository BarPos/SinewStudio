using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class GitRepoTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("studio-git-").FullName;

    public void Dispose()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Reads_porcelain_status()
    {
        var status = GitRepo.ParseStatus("/r", "## main...origin/main [ahead 2, behind 1]\0M  src/a.snw\0 M b.snw\0?? new file.csv\0R  c2.snw\0c.snw\0UU d.snw\0");
        Assert.Equal("main", status.Branch);
        Assert.Equal("origin/main", status.Upstream);
        Assert.Equal((2, 1), (status.Ahead, status.Behind));
        Assert.False(status.NoCommits);
        Assert.Equal(["b.snw", "c2.snw", "d.snw", "new file.csv", "src/a.snw"], status.Changes.Select(c => c.Path));
        var renamed = status.Changes.Single(c => c.Path == "c2.snw");
        Assert.Equal("c.snw", renamed.OldPath);
        Assert.Equal("renamed", renamed.Kind(staged: true));
        Assert.True(status.Changes.Single(c => c.Path == "new file.csv") is { Untracked: true, Unstaged: true, Staged: false });
        Assert.True(status.Changes.Single(c => c.Path == "d.snw").Conflicted);
        Assert.Equal(["c2.snw", "d.snw", "src/a.snw"], status.Staged.Select(c => c.Path));

        var fresh = GitRepo.ParseStatus("/r", "## No commits yet on main\0A  x.snw\0");
        Assert.True(fresh.NoCommits);
        Assert.Equal("main", fresh.Branch);
        Assert.Null(fresh.Upstream);
        Assert.Null(GitRepo.ParseStatus("/r", "## HEAD (no branch)\0").Branch);
    }

    [Fact]
    public async Task Stages_diffs_unstages_and_commits()
    {
        if (!await GitAsync("--version"))
        {
            return; // git is not installed here
        }

        Assert.True(await GitAsync("init", "-q", "-b", "main"));
        Assert.True(await GitAsync("config", "user.name", "Studio Test"));
        Assert.True(await GitAsync("config", "user.email", "studio@example.invalid"));
        Assert.True(await GitAsync("config", "commit.gpgsign", "false"));
        string sub = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        File.WriteAllText(Path.Combine(sub, "main.snw"), "print(1)\n");

        string? root = await GitRepo.FindRootAsync(sub, cancel: TestContext.Current.CancellationToken);
        Assert.Equal(Path.GetFullPath(_dir).TrimEnd(Path.DirectorySeparatorChar), root?.TrimEnd(Path.DirectorySeparatorChar), ignoreCase: OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
        root = _dir;
        Assert.Null(await GitRepo.SigningAsync(root, cancel: TestContext.Current.CancellationToken));

        var status = await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken);
        Assert.True(status.NoCommits);
        var file = Assert.Single(status.Changes);
        Assert.Equal("src/main.snw", file.Path);
        Assert.True(file.Untracked);
        Assert.Contains("+print(1)", await GitRepo.DiffAsync(root, file, staged: false, cancel: TestContext.Current.CancellationToken));

        Assert.True((await GitRepo.StageAsync(root, [file.Path], cancel: TestContext.Current.CancellationToken)).Success);
        status = await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken);
        Assert.True(Assert.Single(status.Changes).Staged);
        Assert.True((await GitRepo.UnstageAsync(root, [file.Path], status.NoCommits, cancel: TestContext.Current.CancellationToken)).Success);
        Assert.True(Assert.Single((await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken)).Changes).Untracked);

        Assert.True((await GitRepo.StageAsync(root, ["."], cancel: TestContext.Current.CancellationToken)).Success);
        var commit = await GitRepo.CommitAsync(root, "First \"report\"\r\n\r\nWith a body line", cancel: TestContext.Current.CancellationToken);
        Assert.True(commit.Success, commit.Message);
        status = await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken);
        Assert.False(status.NoCommits);
        Assert.Empty(status.Changes);
        Assert.EndsWith("First \"report\"", await GitRepo.LastCommitAsync(root, cancel: TestContext.Current.CancellationToken));

        File.WriteAllText(Path.Combine(sub, "main.snw"), "print(2)\n");
        status = await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken);
        file = Assert.Single(status.Changes);
        Assert.Equal("modified", file.Kind(staged: false));
        string diff = await GitRepo.DiffAsync(root, file, staged: false, cancel: TestContext.Current.CancellationToken);
        Assert.Contains("-print(1)", diff);
        Assert.Contains("+print(2)", diff);
        Assert.True((await GitRepo.StageAsync(root, [file.Path], cancel: TestContext.Current.CancellationToken)).Success);
        Assert.Contains("+print(2)", await GitRepo.DiffAsync(root, file, staged: true, cancel: TestContext.Current.CancellationToken));
        Assert.True((await GitRepo.UnstageAsync(root, [file.Path], noCommits: false, cancel: TestContext.Current.CancellationToken)).Success);
        Assert.False(Assert.Single((await GitRepo.StatusAsync(root, cancel: TestContext.Current.CancellationToken)).Changes).Staged);

        var nothing = await GitRepo.CommitAsync(root, "Nothing staged", cancel: TestContext.Current.CancellationToken);
        Assert.False(nothing.Success);
    }

    [Fact]
    public async Task A_folder_outside_a_repository_has_no_root()
    {
        if (!await GitAsync("--version"))
        {
            return;
        }

        // GIT_CEILING_DIRECTORIES is not set, so make sure the temp folder is not inside a repository itself.
        if (await GitRepo.FindRootAsync(Path.GetTempPath(), cancel: TestContext.Current.CancellationToken) is not null)
        {
            return;
        }

        Assert.Null(await GitRepo.FindRootAsync(_dir, cancel: TestContext.Current.CancellationToken));
    }

    private async Task<bool> GitAsync(params string[] arguments)
    {
        try
        {
            return (await GitRepo.RunAsync(_dir, arguments, cancel: TestContext.Current.CancellationToken)).Success;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }
}
