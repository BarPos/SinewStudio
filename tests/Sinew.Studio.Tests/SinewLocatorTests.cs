using Sinew.Studio.Lsp;

namespace Sinew.Studio.Tests;

public sealed class SinewLocatorTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"sinew-locator-{Guid.NewGuid():N}");

    public SinewLocatorTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "app"));
        Directory.CreateDirectory(Path.Combine(_folder, "bin"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Prefers_the_bundled_sinew_to_the_path()
    {
        string bundled = Touch("app");
        Touch("bin");

        Assert.Equal(bundled, SinewLocator.Find(null, Path.Combine(_folder, "app"), Path.Combine(_folder, "bin")));
    }

    [Fact]
    public void Falls_back_to_the_path()
    {
        string onPath = Touch("bin");

        Assert.Equal(onPath, SinewLocator.Find(null, Path.Combine(_folder, "app"), "/nowhere" + Path.PathSeparator + Path.Combine(_folder, "bin")));
    }

    [Fact]
    public void Uses_only_the_configured_sinew_when_one_is_set()
    {
        Touch("app");

        Assert.Null(SinewLocator.Find(Path.Combine(_folder, "missing"), Path.Combine(_folder, "app"), null));
        string configured = Touch("bin");
        Assert.Equal(configured, SinewLocator.Find(configured, Path.Combine(_folder, "app"), null));
    }

    private string Touch(string folder)
    {
        string path = Path.Combine(_folder, folder, SinewLocator.ExecutableName);
        File.WriteAllText(path, "");
        return path;
    }
}
