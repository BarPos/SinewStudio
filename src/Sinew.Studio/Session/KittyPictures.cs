using System.Text;

namespace Sinew.Studio.Session;

/// <summary>
/// Takes pictures in the kitty graphics protocol out of text: each is a run of
/// <c>ESC _G keys;base64 ESC \</c> chunks, the last with <c>m=0</c>, holding a PNG.
/// </summary>
internal static class KittyPictures
{
    private const string Start = "\u001b_G";
    private const string End = "\u001b\\";

    /// <summary>The text without its pictures; each picture becomes <see cref="SessionHost.ChartLine"/>.</summary>
    public static string Extract(string text, List<byte[]>? pictures) => Extract(text, pictures, out _);

    /// <summary>
    /// The text without its pictures, each replaced by <see cref="SessionHost.ChartLine"/> and added to
    /// <paramref name="pictures"/>. <paramref name="held"/> counts the characters at the end that may begin a
    /// picture not finished yet: they are left out of the result, for the caller to keep for the next piece.
    /// </summary>
    public static string Extract(string text, List<byte[]>? pictures, out int held)
    {
        held = 0;
        if (!text.Contains('\u001b'))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var data = new StringBuilder();
        int at = 0;
        while (at < text.Length)
        {
            int start = text.IndexOf(Start, at, StringComparison.Ordinal);
            if (start < 0)
            {
                // An escape at the very end may be the start of a picture still to come.
                int tail = TailThatMayStart(text, at);
                result.Append(text, at, text.Length - at - tail);
                held = tail;
                return result.ToString();
            }

            result.Append(text, at, start - at);
            int pictureStart = start;
            data.Clear();
            bool done = false;
            int next = start;
            while (!done)
            {
                if (!text.AsSpan(next).StartsWith(Start))
                {
                    break;
                }

                int end = text.IndexOf(End, next, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                string chunk = text.Substring(next + Start.Length, end - next - Start.Length);
                int semicolon = chunk.IndexOf(';');
                string keys = semicolon < 0 ? chunk : chunk[..semicolon];
                data.Append(semicolon < 0 ? "" : chunk[(semicolon + 1)..]);
                next = end + End.Length;
                done = !keys.Split(',').Contains("m=1");
            }

            if (!done)
            {
                // The picture is not finished in this text: hold it all back.
                held = text.Length - pictureStart;
                return result.ToString();
            }

            try
            {
                pictures?.Add(Convert.FromBase64String(data.ToString()));
                result.Append(SessionHost.ChartLine);
            }
            catch (FormatException)
            {
                // Not a picture Studio can read: leave nothing behind but the line.
                result.Append(SessionHost.ChartLine);
            }

            at = next;
        }

        return result.ToString();
    }

    private static int TailThatMayStart(string text, int from)
    {
        for (int length = Math.Min(Start.Length - 1, text.Length - from); length > 0; length--)
        {
            if (Start.StartsWith(text[^length..], StringComparison.Ordinal))
            {
                return length;
            }
        }

        return 0;
    }
}
