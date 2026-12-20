using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class TomlEditTests
{
    private const string Project = "# reports\n[project]\nname    = \"reports\"\nentry   = \"src/main.snw\"   # what sinew run runs\n\n[dependencies]\ncharts-extra = \"^2.1\"\ncommon       = { path = \"../common\" }\n\n[tasks]\nci = \"check && test\"\n";

    [Fact]
    public void Reads_keys_strings_and_inline_tables()
    {
        Assert.Equal("reports", TomlEdit.GetString(Project, "project", "name"));
        Assert.Equal("src/main.snw", TomlEdit.GetString(Project, "project", "entry"));
        Assert.Equal(
            [new TomlEdit.Entry("charts-extra", "\"^2.1\""), new TomlEdit.Entry("common", "{ path = \"../common\" }")],
            TomlEdit.Entries(Project, "dependencies"));
        Assert.Null(TomlEdit.Get(Project, "project", "version"));
    }

    [Fact]
    public void Changing_a_value_keeps_its_comment_and_the_rest_of_the_file()
    {
        string text = TomlEdit.Set(Project, "project", "entry", TomlEdit.Quote("src/run.snw"));

        Assert.Equal(Project.Replace("entry   = \"src/main.snw\"   # what", "entry   = \"src/run.snw\"  # what"), text);
    }

    [Fact]
    public void A_new_key_goes_after_the_last_key_of_its_table()
    {
        string text = TomlEdit.Set(Project, "tasks", "monthly", TomlEdit.Quote("run src/monthly.snw"));

        Assert.EndsWith("[tasks]\nci = \"check && test\"\nmonthly = \"run src/monthly.snw\"\n", text);
        Assert.Contains("version = \"1.0.0\"\n\n[dependencies]", TomlEdit.Set(Project, "project", "version", "\"1.0.0\""));
    }

    [Fact]
    public void A_new_table_goes_at_the_end()
    {
        string text = TomlEdit.Set(Project, "settings", "locale", TomlEdit.Quote("pl-PL"));

        Assert.EndsWith("ci = \"check && test\"\n\n[settings]\nlocale = \"pl-PL\"\n", text);
    }

    [Fact]
    public void Removing_a_key_takes_its_whole_value_over_several_lines()
    {
        const string text = "[solution]\nname = \"shop\"\nmembers = [\n  \"sales\", # first\n  \"stock\",\n]\n\n[rules]\nstrict = true\n";

        Assert.Equal("[solution]\nname = \"shop\"\n\n[rules]\nstrict = true\n", TomlEdit.Set(text, "solution", "members", null));
        Assert.True(TomlEdit.GetBool(text, "rules", "strict"));
        Assert.Equal(text, TomlEdit.Set(text, "numbers", "round", null));
    }

    [Fact]
    public void Quotes_keys_and_values_that_need_it()
    {
        string text = TomlEdit.Set("", "tasks", "build all", TomlEdit.Quote("run \"a b.snw\"\n"));

        Assert.Equal("[tasks]\n\"build all\" = \"run \\\"a b.snw\\\"\\n\"\n", text);
        Assert.Equal("run \"a b.snw\"\n", TomlEdit.GetString(text, "tasks", "build all"));
    }

    [Fact]
    public void Keeps_windows_line_endings()
        => Assert.Equal("[project]\r\nname = \"b\"\r\n", TomlEdit.Set("[project]\r\nname = \"a\"\r\n", "project", "name", "\"b\""));
}
