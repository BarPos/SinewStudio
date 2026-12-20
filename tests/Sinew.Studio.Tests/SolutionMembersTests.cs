using Sinew.Studio.Projects;

namespace Sinew.Studio.Tests;

public sealed class SolutionMembersTests
{
    private const string Solution = "[solution]\nname    = \"shop\"\nmembers = []\n\n[settings]\nlocale   = \"en-US\"\n";

    [Fact]
    public void Adds_a_member_and_keeps_the_rest_of_the_file()
    {
        string text = SolutionMembers.Add(Solution, "sales");
        text = SolutionMembers.Add(text, "./stock/");

        Assert.Equal("[solution]\nname    = \"shop\"\nmembers = [\"sales\", \"stock\"]\n\n[settings]\nlocale   = \"en-US\"\n", text);
        Assert.Equal(["sales", "stock"], SolutionMembers.Read(text));
    }

    [Fact]
    public void Adding_a_member_twice_changes_nothing()
        => Assert.Equal(SolutionMembers.Add(Solution, "sales"), SolutionMembers.Add(SolutionMembers.Add(Solution, "sales"), "sales"));

    [Fact]
    public void Removes_a_member_from_a_list_over_several_lines()
    {
        const string text = "# shop\n[solution]\nname = \"shop\"\nmembers = [\n  \"sales\",\n  \"stock\", # the warehouse\n]\n\n[numbers]\nround = \"nearest\"\n";

        string removed = SolutionMembers.Remove(text, "sales");

        Assert.Equal("# shop\n[solution]\nname = \"shop\"\nmembers = [\"stock\"]\n\n[numbers]\nround = \"nearest\"\n", removed);
    }

    [Fact]
    public void Adds_the_members_key_when_there_is_none()
    {
        string text = SolutionMembers.Add("[solution]\nname = \"shop\"\n\n[settings]\nlocale = \"en-US\"\n", "sales");

        Assert.Equal("[solution]\nname = \"shop\"\nmembers = [\"sales\"]\n\n[settings]\nlocale = \"en-US\"\n", text);
    }

    [Fact]
    public void Removing_a_member_that_is_not_listed_changes_nothing()
        => Assert.Equal(Solution, SolutionMembers.Remove(Solution, "sales"));
}
