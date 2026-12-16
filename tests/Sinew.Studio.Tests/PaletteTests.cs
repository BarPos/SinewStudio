using Sinew.Studio.Palette;

namespace Sinew.Studio.Tests;

public sealed class PaletteTests
{
    [Fact]
    public void Fuzzy_matches_characters_in_order_and_ranks_word_starts_first()
    {
        Assert.Null(Fuzzy.Score("xyz", "Run file"));
        Assert.NotNull(Fuzzy.Score("rf", "Run file"));
        Assert.True(Fuzzy.Score("rf", "Run file") > Fuzzy.Score("rf", "Prefer"));

        var ranked = Fuzzy.Filter(["reports/summary.snw", "sales.snw", "scripts/sales_by_region.snw"], "sales", x => x);
        Assert.Equal("sales.snw", ranked[0]);
        Assert.Equal(2, ranked.Count);
        Assert.Equal(3, Fuzzy.Filter(["a", "b", "c"], "", x => x).Count);
    }

    [Fact]
    public void Project_files_skip_build_folders_and_put_Sinew_files_first()
    {
        string root = Path.Combine(Path.GetTempPath(), $"sinew-studio-files-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "data"));
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            File.WriteAllText(Path.Combine(root, "data", "a.csv"), "");
            File.WriteAllText(Path.Combine(root, "z.snw"), "");
            File.WriteAllText(Path.Combine(root, "bin", "skip.snw"), "");
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "");

            Assert.Equal(["z.snw", "data/a.csv"], ProjectFiles.List(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Shortcuts_match_Ctrl_or_Cmd()
    {
        var run = new Shortcut(Avalonia.Input.Key.Enter, Command: true);
        Assert.True(run.Matches(new Avalonia.Input.KeyEventArgs { Key = Avalonia.Input.Key.Enter, KeyModifiers = Avalonia.Input.KeyModifiers.Control }));
        Assert.True(run.Matches(new Avalonia.Input.KeyEventArgs { Key = Avalonia.Input.Key.Enter, KeyModifiers = Avalonia.Input.KeyModifiers.Meta }));
        Assert.False(run.Matches(new Avalonia.Input.KeyEventArgs { Key = Avalonia.Input.Key.Enter, KeyModifiers = Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Shift }));
    }

    [Fact]
    public void Every_theme_made_in_code_sets_every_colour()
    {
        foreach (var theme in StudioThemes.All.Where(t => t.Colors is not null))
        {
            Assert.Equal(17, theme.Colors!.Count);
        }

        Assert.Equal(7, StudioThemes.All.Count);
        Assert.Equal(StudioThemes.All.Count, StudioThemes.All.Select(t => t.Id).Distinct().Count());
    }
}
