using Avalonia.Input;
using Sinew.Studio.Editor;
using Sinew.Studio.Keymaps;
using Sinew.Studio.Palette;

namespace Sinew.Studio.Tests;

public sealed class KeymapTests
{
    [Theory]
    [InlineData("Ctrl+Shift+Enter", "Ctrl+Shift+Enter")]
    [InlineData("cmd+shift+p", "Ctrl+Shift+P")]
    [InlineData("Shift+Alt+F", "Shift+Alt+F")]
    [InlineData("Option+F5", "Alt+F5")]
    [InlineData("Ctrl+`", "Ctrl+`")]
    [InlineData("Ctrl+/", "Ctrl+/")]
    [InlineData("Ctrl+.", "Ctrl+.")]
    [InlineData("Ctrl+1", "Ctrl+1")]
    [InlineData("Esc", "Esc")]
    [InlineData("Ctrl+\\", "Ctrl+\\")]
    public void Reads_and_writes_shortcuts(string text, string written)
        => Assert.Equal(written, Shortcut.Parse(text)!.Text);

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Hyper+K")]
    [InlineData("Ctrl+Nothing")]
    public void Turns_down_what_is_not_a_shortcut(string text) => Assert.Null(Shortcut.Parse(text));

    private static readonly StudioCommand[] Commands =
    [
        new("Run", "Run file", new Shortcut(Key.Enter, Command: true, Shift: true), () => Task.CompletedTask),
        new("Edit", "Format the file", new Shortcut(Key.F, Shift: true, Alt: true), () => Task.CompletedTask),
        new("Console", "Clear the console", null, () => Task.CompletedTask),
        new("Go", "Go to file…", new Shortcut(Key.P, Command: true), () => Task.CompletedTask),
    ];

    [Fact]
    public void A_preset_changes_keys_and_own_keys_win()
    {
        var rstudio = Keymap.Apply(Commands, Keymap.RStudio, new Dictionary<string, string>());
        Assert.Equal("Ctrl+Shift+A", rstudio[1].Shortcut!.Text);
        Assert.Equal("Ctrl+L", rstudio[2].Shortcut!.Text);
        Assert.Equal("Ctrl+.", rstudio[3].Shortcut!.Text);

        var own = Keymap.Apply(Commands, Keymap.RStudio, new Dictionary<string, string> { ["Console: Clear the console"] = "Ctrl+Shift+A", ["Go: Go to file…"] = "" });
        Assert.Equal("Ctrl+Shift+A", own[2].Shortcut!.Text);
        Assert.Null(own[1].Shortcut);
        Assert.Null(own[3].Shortcut);
        Assert.Empty(Keymap.Clashes(own));
    }

    [Fact]
    public void Studio_keeps_its_own_keys()
        => Assert.Equal(Commands.Select(c => c.Shortcut), Keymap.Apply(Commands, Keymap.Studio, new Dictionary<string, string>()).Select(c => c.Shortcut));

    [Fact]
    public void Presets_never_give_one_key_to_two_commands()
    {
        foreach (var (preset, changes) in Keymap.Changes)
        {
            var keys = changes.Values.Where(v => v is not null).ToList();
            Assert.True(keys.Count == keys.Distinct().Count(), preset);
            Assert.All(keys, k => Assert.NotNull(Shortcut.Parse(k)));
        }
    }

    [Fact]
    public void Comments_lines_out_and_back_in()
    {
        string[] code = ["  a = 1", "", "    b = a * 2"];
        var commented = Comments.Toggle(code).ToList();
        Assert.Equal(["  # a = 1", "", "  #   b = a * 2"], commented);
        Assert.Equal(code, Comments.Toggle(commented));
        Assert.Equal(["x = 1  # note"], Comments.Toggle(["# x = 1  # note"]));
    }
}
