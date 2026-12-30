using ImageMagick;
using ImageMagick.Drawing;

namespace ScanStation.Simulator;

/// <summary>Generated pages. Real scans must never be used, because they contain personal data.</summary>
public static class SamplePage
{
    private static readonly string Font = new[] { "Arial", "DejaVu-Sans", "DejaVu Sans", "Liberation-Sans", "Liberation Sans" }
        .FirstOrDefault(name => MagickNET.FontNames.Contains(name) || MagickNET.FontFamilies.Contains(name))
        ?? throw new InvalidOperationException("Install Arial, DejaVu Sans or Liberation Sans to generate sample pages.");

    /// <summary>An A4 page at 300 dpi with the given lines of text.</summary>
    public static byte[] Create(params string[] lines)
    {
        using var image = new MagickImage(new MagickColor("#FCFCFA"), 2480, 3508);
        image.Density = new Density(300, DensityUnit.PixelsPerInch);
        if (lines.Length > 0)
        {
            var drawing = new Drawables().Font(Font).FontPointSize(12).FillColor(MagickColors.Black);
            for (var i = 0; i < lines.Length; i++) drawing.Text(250, 400 + i * 90, lines[i]);
            drawing.Draw(image);
        }
        image.Quality = 85;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>A letter with an empty back, the most common sheet.</summary>
    public static byte[] Letter(int sheet, bool front) => front
        ? Create($"Musterbrief Nummer {sheet}", "", "Sehr geehrte Damen und Herren,",
            "hiermit bestätigen wir den Eingang Ihrer Bestellung.", "Mit freundlichen Grüßen", "Erika Mustermann")
        : Create();
}
