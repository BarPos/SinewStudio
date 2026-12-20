using System.Reflection;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace Sinew.Studio.Editor;

/// <summary>
/// Gives TextMate the Sinew grammar (the same file the VS Code extension uses), and the grammars and colour themes
/// that ship with TextMateSharp for other files.
/// </summary>
internal sealed class SinewRegistryOptions : IRegistryOptions
{
    public const string ScopeName = "source.sinew";

    /// <summary>Plain text: a grammar with no rules, for files no other grammar fits (TextMate needs one).</summary>
    public const string PlainScopeName = "text.plain";

    private static readonly Lazy<IRawGrammar> SinewGrammar = new(LoadGrammar);

    private static readonly Lazy<IRawGrammar> PlainGrammar = new(() =>
    {
        using var reader = new StreamReader(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"scopeName\":\"text.plain\",\"name\":\"Plain text\",\"patterns\":[]}")));
        return GrammarReader.ReadGrammarSync(reader);
    });

    private readonly RegistryOptions _themes;

    public SinewRegistryOptions(ThemeName theme)
    {
        _themes = new RegistryOptions(theme);
    }

    public IRawGrammar? GetGrammar(string scopeName)
        => scopeName switch
        {
            ScopeName => SinewGrammar.Value,
            PlainScopeName => PlainGrammar.Value,
            _ => _themes.GetGrammar(scopeName),
        };

    public ICollection<string>? GetInjections(string scopeName) => scopeName is ScopeName or PlainScopeName ? null : _themes.GetInjections(scopeName);

    /// <summary>
    /// The grammar for a file: Sinew's own for scripts, else one of the grammars that ship with TextMateSharp (Markdown,
    /// JSON, TOML, YAML, XML, SQL and many more) by the file's extension; null when none fits.
    /// </summary>
    public string? ScopeFor(string? path)
    {
        string extension = Path.GetExtension(path ?? ".snw").ToLowerInvariant();
        if (extension is ".snw" or "")
        {
            return ScopeName;
        }

        try
        {
            return _themes.GetScopeByExtension(extension);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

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
