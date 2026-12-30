using ImageMagick;

namespace Scankastl.Processing;

/// <summary>A small brightness copy of a page (0 is black, 255 is white), on which all measurements are made.</summary>
internal sealed class GrayMap
{
    private readonly byte[] _pixels;

    private GrayMap(byte[] pixels, int width, int height) => (_pixels, Width, Height) = (pixels, width, height);

    public int Width { get; }
    public int Height { get; }

    public byte this[int x, int y] => _pixels[y * Width + x];

    public static GrayMap From(IMagickImage<byte> page, int dpi)
    {
        var scale = Math.Max(1, page.Density.X / dpi);
        using var copy = page.Clone();
        copy.ColorSpace = ColorSpace.Gray;
        var width = Math.Max(1, (uint)Math.Round(page.Width / scale));
        var height = Math.Max(1, (uint)Math.Round(page.Height / scale));
        copy.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true }, FilterType.Box);
        using var pixels = copy.GetPixelsUnsafe();
        return new GrayMap(pixels.ToByteArray(0, 0, width, height, "R")!, (int)width, (int)height);
    }

    public IEnumerable<byte> Row(int y) => new ArraySegment<byte>(_pixels, y * Width, Width);

    public IEnumerable<byte> Column(int x)
    {
        for (var y = 0; y < Height; y++) yield return this[x, y];
    }

    /// <summary>The brightness that the given share of all pixels does not exceed.</summary>
    public int Percentile(double share) => Percentile(_pixels, share);

    public static int Percentile(IEnumerable<byte> values, double share)
    {
        var counts = new int[256];
        var total = 0;
        foreach (var value in values)
        {
            counts[value]++;
            total++;
        }
        var seen = 0;
        for (var level = 0; level < 256; level++)
        {
            seen += counts[level];
            if (seen > share * (total - 1)) return level;
        }
        return 255;
    }
}
