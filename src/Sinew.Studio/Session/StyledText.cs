using System.Globalization;
using System.Text;

namespace Sinew.Studio.Session;

/// <summary>How a piece of printed text looks: colours are 0xRRGGBB, or null for the pane's own.</summary>
internal readonly record struct TextLook(bool Bold = false, bool Faint = false, uint? Foreground = null, uint? Background = null)
{
    public bool IsPlain => this == default;
}

/// <summary>A piece of printed text with one look.</summary>
internal readonly record struct TextPiece(string Text, TextLook Look);

/// <summary>
/// Reads the colour codes programs write for terminals (ANSI escapes, such as <c>ESC [1m</c>), which styled tables use
/// for bold headings, colours and bars. One reader follows a stream: a look goes on until a code ends it, and a code
/// cut in two between pieces is kept for the next one.
/// </summary>
internal sealed class StyledText
{
    private const char Escape = '\u001b';

    // The first 16 terminal colours, softened so they read on light and dark panes.
    private static readonly uint[] Basic =
    [
        0x4D4D4D, 0xD64545, 0x2E9E4F, 0xB58900, 0x3B78D8, 0xA347BA, 0x1C95A8, 0xBFBFBF,
        0x808080, 0xF06C6C, 0x4FC173, 0xD9A92B, 0x6A9FF0, 0xC678DD, 0x45B8CB, 0xFFFFFF,
    ];

    private TextLook _look;
    private string _held = "";

    /// <summary>The pieces of <paramref name="text"/>, which follows what was read before.</summary>
    public IReadOnlyList<TextPiece> Read(string text)
    {
        if (_held.Length > 0)
        {
            text = _held + text;
            _held = "";
        }

        var pieces = new List<TextPiece>();
        int at = 0;
        while (at < text.Length)
        {
            int start = text.IndexOf(Escape, at);
            if (start < 0)
            {
                Add(pieces, text[at..]);
                break;
            }

            Add(pieces, text[at..start]);
            if (start + 1 >= text.Length)
            {
                _held = text[start..];
                break;
            }

            if (text[start + 1] != '[')
            {
                // Not a code Studio knows: the escape itself is never shown.
                at = start + 1;
                continue;
            }

            int end = start + 2;
            while (end < text.Length && text[end] is >= ' ' and <= '?')
            {
                end++;
            }

            if (end >= text.Length)
            {
                _held = text[start..];
                break;
            }

            if (text[end] == 'm')
            {
                Apply(text[(start + 2)..end]);
            }

            at = end + 1;
        }

        return pieces;
    }

    /// <summary>The pieces of a whole text.</summary>
    public static IReadOnlyList<TextPiece> Parse(string text) => new StyledText().Read(text);

    /// <summary>The text without its colour codes.</summary>
    public static string Plain(string text)
    {
        if (!text.Contains(Escape))
        {
            return text;
        }

        var plain = new StringBuilder(text.Length);
        foreach (var piece in Parse(text))
        {
            plain.Append(piece.Text);
        }

        return plain.ToString();
    }

    private void Add(List<TextPiece> pieces, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (pieces.Count > 0 && pieces[^1].Look == _look)
        {
            pieces[^1] = new TextPiece(pieces[^1].Text + text, _look);
        }
        else
        {
            pieces.Add(new TextPiece(text, _look));
        }
    }

    private void Apply(string codes)
    {
        int[] numbers = [.. codes.Split(';', ':').Select(c => int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0)];
        for (int i = 0; i < numbers.Length; i++)
        {
            switch (numbers[i])
            {
                case 0:
                    _look = default;
                    break;
                case 1:
                    _look = _look with { Bold = true };
                    break;
                case 2:
                    _look = _look with { Faint = true };
                    break;
                case 22:
                    _look = _look with { Bold = false, Faint = false };
                    break;
                case >= 30 and <= 37:
                    _look = _look with { Foreground = Basic[numbers[i] - 30] };
                    break;
                case >= 90 and <= 97:
                    _look = _look with { Foreground = Basic[numbers[i] - 90 + 8] };
                    break;
                case 38:
                    _look = _look with { Foreground = Colour(numbers, ref i) ?? _look.Foreground };
                    break;
                case 39:
                    _look = _look with { Foreground = null };
                    break;
                case >= 40 and <= 47:
                    _look = _look with { Background = Basic[numbers[i] - 40] };
                    break;
                case >= 100 and <= 107:
                    _look = _look with { Background = Basic[numbers[i] - 100 + 8] };
                    break;
                case 48:
                    _look = _look with { Background = Colour(numbers, ref i) ?? _look.Background };
                    break;
                case 49:
                    _look = _look with { Background = null };
                    break;
            }
        }
    }

    // 2;r;g;b or 5;n after a 38 or 48.
    private static uint? Colour(int[] numbers, ref int i)
    {
        if (i + 4 < numbers.Length && numbers[i + 1] == 2)
        {
            uint colour = ((uint)Math.Min(numbers[i + 2], 255) << 16) | ((uint)Math.Min(numbers[i + 3], 255) << 8) | (uint)Math.Min(numbers[i + 4], 255);
            i += 4;
            return colour;
        }

        if (i + 2 < numbers.Length && numbers[i + 1] == 5)
        {
            int n = Math.Min(numbers[i + 2], 255);
            i += 2;
            if (n < 16)
            {
                return Basic[n];
            }

            if (n >= 232)
            {
                uint grey = (uint)(8 + ((n - 232) * 10));
                return (grey << 16) | (grey << 8) | grey;
            }

            static uint Level(int step) => step == 0 ? 0u : (uint)(55 + (step * 40));
            n -= 16;
            return (Level(n / 36) << 16) | (Level(n / 6 % 6) << 8) | Level(n % 6);
        }

        return null;
    }
}
