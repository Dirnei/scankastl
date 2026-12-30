using ImageMagick;
using ImageMagick.Drawing;

namespace Scankastl.Simulator;

/// <summary>Generated pages. Real scans must never be used, because they contain personal data.</summary>
public static class SamplePage
{
    private static readonly string Font = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
        }
        .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("Install fonts-dejavu-core to generate sample pages.");

    /// <summary>An A4 page at 300 dpi with the given lines of text.</summary>
    public static byte[] Create(params string[] lines)
    {
        using var image = new MagickImage(new MagickColor("#FCFCFA"), 2480, 3508);
        image.Density = new Density(300, DensityUnit.PixelsPerInch);
        if (lines.Length > 0)
        {
            var drawing = new Drawables().Font(Font).FontPointSize(12 * 300 / 72.0).FillColor(MagickColors.Black);
            for (var i = 0; i < lines.Length; i++)
                if (lines[i].Length > 0) drawing.Text(250, 400 + i * 90, lines[i]); // Magick refuses empty text.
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
