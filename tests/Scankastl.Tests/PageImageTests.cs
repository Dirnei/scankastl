using ImageMagick;
using ImageMagick.Drawing;
using Scankastl.Processing;
using Scankastl.Simulator;

namespace Scankastl.Tests;

public class PageImageTests
{
    // What the scanner shows next to a sheet.
    private static readonly MagickColor Background = new("#B4B4B4");

    private static readonly string[] Text = Enumerable.Repeat("Sehr geehrte Damen und Herren, vielen Dank für Ihr Schreiben.", 20).ToArray();

    /// <summary>Puts a sheet on the scan area the way the scanner would see it.</summary>
    private static MagickImage Scan(byte[] sheet, double tilt = 0, int x = 0, int y = 0, uint? width = null, uint? height = null)
    {
        using var paper = new MagickImage(sheet);
        if (width is not null) paper.Crop(new MagickGeometry(0, 0, width.Value, height!.Value));
        paper.ResetPage();
        paper.BackgroundColor = Background;
        if (tilt != 0) paper.Rotate(tilt);
        paper.ResetPage();
        var scan = new MagickImage(Background, 2480, 3508) { Density = new Density(300, DensityUnit.PixelsPerInch) };
        scan.Composite(paper, x, y, CompositeOperator.Over);
        return scan;
    }

    private static MagickImage Draw(byte[] sheet, Action<IDrawables<byte>> draw)
    {
        var image = new MagickImage(sheet);
        var drawing = new Drawables();
        draw(drawing);
        drawing.Draw(image);
        return image;
    }

    [Theory]
    [InlineData(5)]
    [InlineData(2.3)]
    [InlineData(-0.7)]
    [InlineData(-5)]
    public void Straightens_tilted_text(double tilt)
    {
        using var scan = Scan(SamplePage.Create(Text), tilt, x: tilt == 0 ? 0 : -60, y: -60);
        Assert.Equal(tilt, PageImage.MeasureTilt(GrayMap.From(scan, 100)), 0.3);

        PageImage.Clean(scan);

        Assert.Equal(0, PageImage.MeasureTilt(GrayMap.From(scan, 100)), 0.5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Crops_a_receipt_to_its_size(double tilt)
    {
        using var scan = Scan(SamplePage.Create(Text), tilt, x: 700, y: 100, width: 945, height: 1800);

        PageImage.Clean(scan);

        Assert.InRange(scan.Width, 945u - 20, 945u + 60);
        Assert.InRange(scan.Height, 1800u - 20, 1800u + 60);
    }

    [Fact]
    public void Removes_thin_scanner_edges_only()
    {
        using var scan = Scan(SamplePage.Create(Text), x: 8);

        PageImage.Clean(scan);

        Assert.InRange(scan.Width, 2440u, 2475u);
        Assert.Equal(3508u, scan.Height);
    }

    [Fact]
    public void Full_page_without_edges_stays_as_it_is()
    {
        using var scan = new MagickImage(SamplePage.Create(Text));
        PageImage.Clean(scan);
        Assert.Equal((2480u, 3508u), (scan.Width, scan.Height));
    }

    [Fact]
    public void Dark_picture_up_to_the_edge_is_not_cut_off()
    {
        using var scan = new MagickImage(SamplePage.Create(Text));
        using var picture = new MagickImage("gradient:#202020-#E0E0E0", 2480, 1200);
        scan.Composite(picture, 0, 2308, CompositeOperator.Over);

        PageImage.Clean(scan);

        Assert.Equal(3508u, scan.Height);
    }

    [Fact]
    public void Unclear_tilt_is_left_alone()
    {
        // A few strokes at different angles, as in a sketch.
        using var scan = Draw(SamplePage.Create(), d => d.StrokeColor(MagickColors.Black).StrokeWidth(6)
            .Line(400, 500, 1800, 900).Line(500, 2500, 2000, 1400).Line(1200, 300, 1300, 3000).Line(300, 3000, 2200, 3300));

        PageImage.Clean(scan);

        Assert.Equal((2480u, 3508u), (scan.Width, scan.Height));
    }
}
