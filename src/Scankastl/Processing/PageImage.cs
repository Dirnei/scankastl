using ImageMagick;

namespace Scankastl.Processing;

/// <summary>
/// Straightening and cropping. The thresholds are based on scans from the DS-940DW, where paper is
/// pure white (255) and the scanner background around it is light grey (about 120 to 230).
/// </summary>
public static class PageImage
{
    private const double MaxTilt = 5.5;

    /// <summary>Straightens and crops the page. Does nothing where tilt or edges are unclear.</summary>
    public static void Clean(IMagickImage<byte> page)
    {
        var map = GrayMap.From(page, 100);
        var tilt = MeasureTilt(map);
        if (Math.Abs(tilt) >= 0.1)
        {
            // Filling the new corners with the scanner's grey lets the crop below remove them with the background.
            var fill = (byte)(ScannerBackground(map) ?? 255);
            page.BackgroundColor = MagickColor.FromRgb(fill, fill, fill);
            page.Rotate(-tilt);
            page.ResetPage();
            map = GrayMap.From(page, 100);
        }
        if (FindPaper(map) is { } paper)
        {
            double scaleX = page.Width / (double)map.Width, scaleY = page.Height / (double)map.Height;
            page.Crop(new MagickGeometry((int)(paper.X * scaleX), (int)(paper.Y * scaleY),
                (uint)Math.Round(paper.Width * scaleX), (uint)Math.Round(paper.Height * scaleY)));
            page.ResetPage();
        }
    }

    /// <summary>
    /// Angle of the text lines in degrees, clockwise positive, or 0 when there is no clear result.
    /// At the right angle the upper edges of letters fall into few rows, so neighbouring rows differ the most.
    /// </summary>
    internal static double MeasureTilt(GrayMap map)
    {
        const int minContrast = 60;
        var edges = new List<(int X, int Y)>();
        for (var y = 1; y < map.Height; y++)
        for (var x = 0; x < map.Width; x++)
            if (map[x, y - 1] - map[x, y] >= minContrast) edges.Add((x, y));
        if (edges.Count < 400) return 0;

        var offset = (int)(map.Width * Math.Tan(MaxTilt * Math.PI / 180)) + 2;
        double Score(double degrees)
        {
            var slope = Math.Tan(degrees * Math.PI / 180);
            var rows = new int[map.Height + 2 * offset];
            foreach (var (x, y) in edges) rows[(int)Math.Round(y - x * slope) + offset]++;
            var score = 0.0;
            for (var i = 1; i < rows.Length; i++) score += Math.Pow(rows[i] - rows[i - 1], 2);
            return score;
        }

        const double coarse = 0.25;
        var scores = new List<(double Angle, double Score)>();
        for (var angle = -MaxTilt; angle <= MaxTilt; angle += coarse) scores.Add((angle, Score(angle)));
        var best = scores.MaxBy(s => s.Score);
        var typical = scores.Select(s => s.Score).Order().ElementAt(scores.Count / 2);
        var atLimit = Math.Abs(best.Angle) > MaxTilt - coarse;
        if (atLimit || best.Score < 6 * typical) return 0; // Text reaches about 20, sketches 3.

        for (var angle = best.Angle - coarse; angle <= best.Angle + coarse; angle += 0.05)
            if (Score(angle) is var score && score > best.Score) best = (angle, score);
        return best.Angle;
    }

    /// <summary>The area without scanner background, or null when there is none or the result makes no sense.</summary>
    internal static (int X, int Y, int Width, int Height)? FindPaper(GrayMap map)
    {
        var white = map.Percentile(0.99);
        var left = CountBackground(map.Width, map.Column, white);
        var right = CountBackground(map.Width, i => map.Column(map.Width - 1 - i), white);
        var top = CountBackground(map.Height, map.Row, white);
        var bottom = CountBackground(map.Height, i => map.Row(map.Height - 1 - i), white);
        if (left + right + top + bottom == 0) return null;

        const int minSize = 80; // Two centimetres. Anything smaller is not a sheet.
        int width = map.Width - left - right, height = map.Height - top - bottom;
        return width < minSize || height < minSize ? null : (left, top, width, height);
    }

    /// <summary>
    /// Number of lines from one side that show only scanner background. That is one even grey which ends abruptly at the
    /// sheet. A grey area that changes gradually belongs to a picture on the sheet, so nothing is cut off there.
    /// </summary>
    private static int CountBackground(int length, Func<int, IEnumerable<byte>> line, int white)
    {
        if (EvenGray(line(0), white) is not { } level) return 0;
        var count = 1;
        while (count < length && EvenGray(line(count), white) is { } next && Math.Abs(next - level) <= 15) count++;

        // At the sheet's edge, up to two lines are a mix of background and paper.
        var mixed = 0;
        while (mixed < 3 && count + mixed < length && EvenGray(line(count + mixed), white) is not null) mixed++;
        return mixed == 3 ? 0 : Math.Min(length, count + mixed + 1);
    }

    /// <summary>The brightness of a line that is evenly grey, otherwise null.</summary>
    private static int? EvenGray(IEnumerable<byte> line, int white)
    {
        var pixels = line.ToArray();
        var typical = GrayMap.Percentile(pixels, 0.5);
        var even = IsBackgroundLevel(typical, white) && pixels.Count(p => Math.Abs(p - typical) <= 25) >= 0.9 * pixels.Length;
        return even ? typical : null;
    }

    private static int? ScannerBackground(GrayMap map)
    {
        var white = map.Percentile(0.99);
        var border = map.Row(0).Concat(map.Row(map.Height - 1)).Concat(map.Column(0)).Concat(map.Column(map.Width - 1)).ToArray();
        var gray = border.Where(p => IsBackgroundLevel(p, white)).ToArray();
        return gray.Length >= border.Length / 10 ? GrayMap.Percentile(gray, 0.5) : null;
    }

    private static bool IsBackgroundLevel(int level, int white) => level >= 100 && level <= white - 12;
}
