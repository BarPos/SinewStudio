using System.Text;

namespace Sinew.Studio.Previews;

/// <summary>Makes a small PDF with one line of text on each page, for the smoke test and the unit tests.</summary>
internal static class SamplePdf
{
    public static byte[] Make(params string[] pages)
    {
        // 1 the catalogue, 2 the page list, 3 the font, then a page and its content for each line of text.
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + (2 * i)} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (int i = 0; i < pages.Length; i++)
        {
            string content = $"BT /F1 48 Tf 40 300 Td ({pages[i]}) Tj ET 0 0 1 rg 40 200 200 60 re f";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 432] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + (2 * i)} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        var pdf = new StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            places.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        int table = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int place in places)
        {
            pdf.Append($"{place:D10} 00000 n \n");
        }

        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
