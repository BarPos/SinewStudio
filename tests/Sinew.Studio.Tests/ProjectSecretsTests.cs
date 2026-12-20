using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class ProjectSecretsTests
{
    [Fact]
    public void Reads_the_json_of_sinew_secrets_check()
    {
        const string json = """
            {
              "root": "/work/reports",
              "environment": null,
              "keychain": "macOS Keychain",
              "secrets": [
                { "name": "DB_PASSWORD", "set": true, "source": "keychain", "usedIn": [ "src/main.snw" ] },
                { "name": "API_KEY", "set": false, "source": null, "usedIn": [ "src/a.snw", "src/b.snw" ] },
                { "name": "TOKEN", "set": true, "source": ".env", "usedIn": [] }
              ]
            }
            """;
        var report = ProjectSecrets.Parse(json);

        Assert.NotNull(report);
        Assert.Equal("macOS Keychain", report.Keychain);
        Assert.Equal(["DB_PASSWORD", "API_KEY", "TOKEN"], report.Secrets.Select(s => s.Name));
        Assert.True(report.Secrets[0].InKeychain);
        Assert.False(report.Secrets[1].IsSet);
        Assert.Equal(["src/a.snw", "src/b.snw"], report.Secrets[1].UsedIn);
        Assert.Equal("In the keychain", ProjectSecrets.Describe(report.Secrets[0]));
        Assert.Equal("Missing", ProjectSecrets.Describe(report.Secrets[1]));
        Assert.Equal("In .env", ProjectSecrets.Describe(report.Secrets[2]));
    }

    [Fact]
    public void No_keychain_and_text_that_is_not_json()
    {
        var report = ProjectSecrets.Parse("{ \"keychain\": null, \"secrets\": [] }");
        Assert.NotNull(report);
        Assert.Null(report.Keychain);
        Assert.Empty(report.Secrets);

        Assert.Null(ProjectSecrets.Parse("Usage: sinew secrets check"));
        Assert.Null(ProjectSecrets.Parse("{ not json"));
    }

    [Theory]
    [InlineData("DB_PASSWORD", true)]
    [InlineData("api.key-2", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("zł", false)]
    public void Names_follow_sinews_rule(string name, bool valid)
        => Assert.Equal(valid, ProjectSecrets.IsName(name));
}
