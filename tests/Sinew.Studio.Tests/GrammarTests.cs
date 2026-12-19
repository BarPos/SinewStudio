using Sinew.Studio.Editor;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace Sinew.Studio.Tests;

public sealed class GrammarTests
{
    [Fact]
    public void The_Sinew_grammar_loads_from_the_program()
    {
        var registry = new Registry(new SinewRegistryOptions(ThemeName.LightPlus));

        var grammar = registry.LoadGrammar(SinewRegistryOptions.ScopeName);

        Assert.NotNull(grammar);
        Assert.Equal(SinewRegistryOptions.ScopeName, grammar.GetScopeName());
    }

    [Fact]
    public void Comments_strings_and_numbers_get_their_own_scopes()
    {
        var grammar = new Registry(new SinewRegistryOptions(ThemeName.LightPlus)).LoadGrammar(SinewRegistryOptions.ScopeName);
        const string line = "total = 12.5 + len(\"abc\")  # note";

        var result = grammar.TokenizeLine(line, null, TimeSpan.FromSeconds(5));
        var scopes = result.Tokens.Select(t => (Text: line[t.StartIndex..Math.Min(t.EndIndex, line.Length)], Scopes: string.Join(" ", t.Scopes))).ToList();

        Assert.Contains(scopes, s => s.Text.Contains("12.5", StringComparison.Ordinal) && s.Scopes.Contains("constant.numeric", StringComparison.Ordinal));
        Assert.Contains(scopes, s => s.Scopes.Contains("string", StringComparison.Ordinal));
        Assert.Contains(scopes, s => s.Text.Contains("note", StringComparison.Ordinal) && s.Scopes.Contains("comment", StringComparison.Ordinal));
    }

    [Fact]
    public void Other_languages_come_from_the_bundled_grammars()
    {
        var options = new SinewRegistryOptions(ThemeName.LightPlus);
        Assert.NotNull(options.GetGrammar("source.python"));
        Assert.Equal("text.html.markdown", options.ScopeFor("notes.md"));
        Assert.Equal("source.sinew", options.ScopeFor("report.snw"));
        Assert.Null(options.ScopeFor("data.csv"));
        Assert.NotNull(options.GetGrammar(SinewRegistryOptions.PlainScopeName));
    }
}
