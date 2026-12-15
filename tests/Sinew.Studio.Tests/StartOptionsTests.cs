namespace Sinew.Studio.Tests;

public sealed class StartOptionsTests
{
    [Fact]
    public void Reads_a_file_and_the_smoke_test_flag()
    {
        var options = StartOptions.Parse(["report.snw", "--smoke-test"]);

        Assert.Equal("report.snw", options.File);
        Assert.True(options.SmokeTest);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    public void Version_flags(string flag) => Assert.True(StartOptions.Parse([flag]).ShowVersion);

    [Fact]
    public void Unknown_options_are_errors()
        => Assert.Throws<ArgumentException>(() => StartOptions.Parse(["--nope"]));

    [Fact]
    public void Only_one_file_opens()
        => Assert.Throws<ArgumentException>(() => StartOptions.Parse(["a.snw", "b.snw"]));
}
