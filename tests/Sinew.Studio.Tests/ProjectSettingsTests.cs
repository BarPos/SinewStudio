using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class ProjectSettingsTests
{
    private const string Project = "[project]\nname = \"reports\"   # shown in Studio\nentry = \"src/main.snw\"\n\n[dependencies]\ncommon = { path = \"../common\" }\n\n[tasks]\nci = \"check && test\"\n";

    private static SettingField Field(string table, string key) => SettingField.All.Single(f => f.Table == table && f.Key == key);

    [Fact]
    public void Writing_unchanged_values_gives_back_the_same_text()
        => Assert.Equal(Project, ProjectSettings.Read(Project).Write());

    [Fact]
    public void Writes_changed_fields_tasks_and_packages()
    {
        var settings = ProjectSettings.Read(Project);
        Assert.False(settings.IsSolution);
        Assert.Equal("reports", settings.Values[Field("project", "name")]);
        Assert.Equal("{ path = \"../common\" }", settings.Tables[ProjectSettings.Dependencies].Single().Value);

        settings.Values[Field("project", "entry")] = "";
        settings.Values[Field("settings", "locale")] = "pl-PL";
        settings.Values[Field("rules", "strict")] = "false";
        settings.Tables[ProjectSettings.Tasks].Add(new ProjectSettings.KeyValue("monthly", "run src/monthly.snw"));
        settings.Tables[ProjectSettings.Dependencies].Add(new ProjectSettings.KeyValue("charts-extra", "^2.1"));

        Assert.Null(settings.Problem());
        Assert.Equal(
            "[project]\nname = \"reports\"   # shown in Studio\n\n[dependencies]\ncommon = { path = \"../common\" }\ncharts-extra = \"^2.1\"\n\n[tasks]\nci = \"check && test\"\nmonthly = \"run src/monthly.snw\"\n\n[settings]\nlocale = \"pl-PL\"\n\n[rules]\nstrict = false\n",
            settings.Write());
    }

    [Fact]
    public void Renaming_and_removing_tasks()
    {
        var settings = ProjectSettings.Read(Project);
        settings.Tables[ProjectSettings.Tasks][0].Key = "verify";
        settings.Tables[ProjectSettings.Dependencies].Clear();

        Assert.EndsWith("[dependencies]\n\n[tasks]\nverify = \"check && test\"\n", settings.Write());
    }

    [Fact]
    public void Reports_what_cannot_be_saved()
    {
        var settings = ProjectSettings.Read(Project);
        settings.Tables[ProjectSettings.Tasks].Add(new ProjectSettings.KeyValue("ci", "test"));
        Assert.Equal("There are two tasks named ci.", settings.Problem());

        settings = ProjectSettings.Read(Project);
        settings.Values[Field("project", "name")] = " ";
        Assert.Equal("Name cannot be empty.", settings.Problem());
    }

    [Fact]
    public void A_solution_edits_its_name_and_members()
    {
        var settings = ProjectSettings.Read("[solution]\nname = \"shop\"\nmembers = [\n  \"sales\",\n]\n");
        Assert.True(settings.IsSolution);
        Assert.DoesNotContain(settings.Fields, f => f.Table == "project");
        Assert.DoesNotContain(ProjectSettings.Dependencies, settings.TableNames);

        settings.Members.Add("stock");
        settings.Values[Field("solution", "name")] = "shop2";

        Assert.Equal("[solution]\nname = \"shop2\"\nmembers = [\"sales\", \"stock\"]\n", settings.Write());
    }
}
