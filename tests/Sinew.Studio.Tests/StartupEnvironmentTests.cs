namespace Sinew.Studio.Tests;

public sealed class StartupEnvironmentTests
{
    [Fact]
    public void The_root_the_program_folder_and_the_system_folder_are_unhelpful()
    {
        string root = Path.GetPathRoot(Path.GetTempPath())!;
        string program = Path.Combine(Path.GetTempPath(), "studio-program");
        string system = Path.Combine(Path.GetTempPath(), "system32");

        Assert.True(StartupEnvironment.IsUnhelpfulFolder(root, program, null));
        Assert.True(StartupEnvironment.IsUnhelpfulFolder(program + Path.DirectorySeparatorChar, program, null));
        Assert.True(StartupEnvironment.IsUnhelpfulFolder(system, program, system));
        Assert.False(StartupEnvironment.IsUnhelpfulFolder(Path.Combine(Path.GetTempPath(), "project"), program, system));
    }

    [Fact]
    public void Reads_the_path_between_the_markers()
    {
        Assert.Equal("/opt/homebrew/bin:/usr/bin", StartupEnvironment.ParseShellOutput("Last login: today\n__SINEW_STUDIO_PATH__/opt/homebrew/bin:/usr/bin__SINEW_STUDIO_END__"));
        Assert.Null(StartupEnvironment.ParseShellOutput("zsh: no such option"));
    }

    [Fact]
    public void Merges_the_shell_folders_first_without_repeats()
    {
        char s = Path.PathSeparator;
        Assert.Equal($"/opt/homebrew/bin{s}/usr/bin{s}/bin", StartupEnvironment.Merge($"/opt/homebrew/bin{s}/usr/bin", $"/usr/bin{s}/bin{s}"));
    }
}
