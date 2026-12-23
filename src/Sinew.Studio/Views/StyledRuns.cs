using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Sinew.Studio.Session;

namespace Sinew.Studio.Views;

/// <summary>Shows printed text with its colours in a text block.</summary>
internal static class StyledRuns
{
    /// <summary>Adds <paramref name="pieces"/> at the end of <paramref name="block"/>; plain text joins the plain text before it.</summary>
    public static void Append(TextBlock block, IEnumerable<TextPiece> pieces)
    {
        var inlines = block.Inlines ??= [];
        foreach (var (text, look) in pieces)
        {
            if (look.IsPlain && inlines.Count > 0 && inlines[^1] is PlainRun last)
            {
                last.Text += text;
                continue;
            }

            var run = look.IsPlain ? new PlainRun() : new Run();
            run.Text = text;
            if (!look.IsPlain)
            {
                if (look.Bold)
                {
                    run.FontWeight = FontWeight.Bold;
                }

                // Text on a coloured cell is black or white, whichever reads better, not the pane's own colour.
                uint? foreground = look.Foreground ?? (look.Background is { } on ? (Luminance(on) > 0.4 ? 0x1F1F1Fu : 0xFFFFFFu) : null);
                if (foreground is { } colour)
                {
                    run.Foreground = Brush(colour, look.Faint ? (byte)160 : (byte)255);
                }
                else if (look.Faint)
                {
                    run.Bind(TextElement.ForegroundProperty, block.GetResourceObservable("StudioMutedBrush"));
                }

                if (look.Background is { } background)
                {
                    run.Background = Brush(background, 255);
                }
            }

            inlines.Add(run);
        }
    }

    /// <summary>How light a colour is, from 0 to 1.</summary>
    internal static double Luminance(uint colour)
        => ((0.299 * ((colour >> 16) & 0xFF)) + (0.587 * ((colour >> 8) & 0xFF)) + (0.114 * (colour & 0xFF))) / 255;

    /// <summary>Text in the pane's own look, which more plain text can join.</summary>
    private sealed class PlainRun : Run;

    private static SolidColorBrush Brush(uint colour, byte alpha)
        => new(Color.FromArgb(alpha, (byte)(colour >> 16), (byte)(colour >> 8), (byte)colour));
}
