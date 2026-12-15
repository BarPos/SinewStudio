using System.Reflection;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace Sinew.Studio.Editor;

/// <summary>
/// Gives TextMate the Sinew grammar (the same file the VS Code extension uses) and the colour themes
/// that ship with TextMateSharp.
/// </summary>
internal sealed class SinewRegistryOptions : IRegistryOptions
{
    public const string ScopeName = "source.sinew";

    private static readonly Lazy<IRawGrammar> SinewGrammar = new(LoadGrammar);

    private readonly RegistryOptions _themes;

    public SinewRegistryOptions(ThemeName theme)
    {
        _themes = new RegistryOptions(theme);
    }

    public IRawGrammar? GetGrammar(string scopeName)
        => scopeName == ScopeName ? SinewGrammar.Value : null;

    public ICollection<string>? GetInjections(string scopeName) => null;

    public IRawTheme GetTheme(string scopeName) => _themes.GetTheme(scopeName);

    public IRawTheme GetDefaultTheme() => _themes.GetDefaultTheme();

    private static IRawGrammar LoadGrammar()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("sinew.tmLanguage.json")
            ?? throw new InvalidOperationException("the Sinew grammar is missing from the program");
        using var reader = new StreamReader(stream);
        return GrammarReader.ReadGrammarSync(reader);
    }
}
