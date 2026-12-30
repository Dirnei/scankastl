using ImageMagick;
using Scankastl.Storage;

namespace Scankastl.Processing;

public interface IPageProcessor
{
    /// <summary>Creates the cleaned image, the preview and the searchable one-page PDF. Safe to repeat.</summary>
    Task ProcessAsync(Page page, CancellationToken ct);

    /// <summary>Creates preview and PDF from the unchanged scan, for a page that cannot be processed.</summary>
    Task UseOriginalAsync(Page page, CancellationToken ct);

    /// <summary>Joins the one-page PDFs in the given order.</summary>
    Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct);
}

public sealed class PageProcessor(FileStore files, string languages) : IPageProcessor
{
    private const uint PreviewWidth = 1000;
    private static readonly TimeSpan RecognitionLimit = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan JoinLimit = TimeSpan.FromMinutes(1);

    public async Task ProcessAsync(Page page, CancellationToken ct)
    {
        using var image = new MagickImage(files.PagePath(page, PageFile.Original));
        PageImage.Clean(image);
        image.Quality = 85;
        var cleaned = files.PagePath(page, PageFile.Processed);
        await files.WriteAsync(cleaned, image.ToByteArray(MagickFormat.Jpeg), ct);
        await WritePreviewAsync(page, image, ct);

        var pdf = files.PagePath(page, PageFile.Pdf);
        var output = files.EnsureFolder(pdf) + FileStore.TemporaryExtension;
        var dpi = Math.Round(image.Density.X).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await CommandLineTool.RunAsync("tesseract", [cleaned, output, "-l", languages, "--dpi", dpi, "pdf"], RecognitionLimit, ct);
        File.Move(output + ".pdf", pdf, overwrite: true); // Tesseract adds the extension itself.
    }

    public async Task UseOriginalAsync(Page page, CancellationToken ct)
    {
        using var image = new MagickImage(files.PagePath(page, PageFile.Original));
        image.Quality = 85;
        await files.WriteAsync(files.PagePath(page, PageFile.Pdf), image.ToByteArray(MagickFormat.Pdf), ct);
        await WritePreviewAsync(page, image, ct);
    }

    public async Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct)
    {
        var pdf = files.PdfPath(documentId);
        // Ubuntu's AppArmor profile only lets qpdf write files that end in .pdf.
        var output = pdf + FileStore.TemporaryExtension + ".pdf";
        string[] arguments = ["--empty", "--pages", .. pages.Select(p => files.PagePath(p, PageFile.Pdf)), "--", output];
        await CommandLineTool.RunAsync("qpdf", arguments, JoinLimit, ct, otherGoodExitCodes: 3); // 3: worked, with warnings.
        File.Move(output, pdf, overwrite: true);
    }

    private async Task WritePreviewAsync(Page page, IMagickImage<byte> image, CancellationToken ct)
    {
        using var preview = image.Clone();
        if (preview.Width > PreviewWidth) preview.Resize(PreviewWidth, 0);
        preview.Strip();
        preview.Quality = 75;
        await files.WriteAsync(files.PagePath(page, PageFile.Preview), preview.ToByteArray(MagickFormat.Jpeg), ct);
    }
}
