using System.Net.Mime;
using Akka.Actor;
using Akka.Hosting;
using Microsoft.Extensions.Options;
using Scankastl.Documents;
using Scankastl.Scanning;
using Scankastl.Settings;
using Scankastl.Storage;

namespace Scankastl.Web;

public static class StationApi
{
    private const int MaxNameLength = 150;
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(10);
    private static readonly System.Buffers.SearchValues<char> InvalidInFileNames = System.Buffers.SearchValues.Create("\\/:*?\"<>|");

    public static void MapStationApi(this WebApplication app)
    {
        // The scanner's state is left out on purpose: a scanner that is switched off must not restart the station.
        app.MapGet("/health", () => Results.Ok());

        var api = app.MapGroup("/api");
        api.MapGet("/state", async (IRequiredActor<ScannerActor> scanner, IRequiredActor<IntakeActor> intake, StationDatabase database,
            IOptions<StationOptions> options, CancellationToken ct) =>
        {
            var station = await scanner.ActorRef.Ask<StationStatus>(GetStationStatus.Instance, AnswerLimit, ct);
            var open = await intake.ActorRef.Ask<OpenDocument>(GetOpenDocument.Instance, AnswerLimit, ct);
            var documents = database.GetDocuments().Where(d => d.State != DocumentState.Deleting).Select(DocumentView.From).ToList();
            return new StateView(StationView.From(station), open, documents, DateTimeOffset.UtcNow,
                options.Value.Grouping.Time.TotalSeconds);
        });
        api.MapGet("/events", (ActorSystem system, IHostApplicationLifetime lifetime, HttpContext context) =>
        {
            context.Response.Headers["X-Accel-Buffering"] = "no"; // Tells nginx to pass events on immediately.
            // Without this, open pages would delay stopping the station.
            var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
            context.Response.RegisterForDispose(stop);
            return TypedResults.ServerSentEvents(StationEventsHolder.Create(system).WatchAsync(stop.Token));
        });

        api.MapPut("/paused", async (PauseRequest request, IRequiredActor<ScannerActor> scanner, CancellationToken ct) =>
        {
            await scanner.ActorRef.Ask<Akka.Done>(new SetPaused(request.Paused), AnswerLimit, ct);
            return Results.NoContent();
        });
        api.MapPost("/finish", (IRequiredActor<IntakeActor> intake) =>
        {
            intake.ActorRef.Tell(FinishDocument.Instance);
            return Results.Accepted();
        });

        api.MapPut("/documents/{id:guid}/name", (Guid id, RenameRequest request, IRequiredActor<DocumentsActor> documents, CancellationToken ct) =>
        {
            var name = request.Name?.Trim() ?? "";
            if (name.Length == 0) return Task.FromResult(Results.BadRequest(new ErrorView("A document needs a name.")));
            if (name.Length > MaxNameLength || name.Any(char.IsControl))
                return Task.FromResult(Results.BadRequest(new ErrorView($"A name can have up to {MaxNameLength} characters on one line.")));
            return ChangeAsync(documents, new RenameDocument(id, name), ct);
        });
        api.MapPost("/documents/{id:guid}/retry", (Guid id, IRequiredActor<DocumentsActor> documents, CancellationToken ct) =>
            ChangeAsync(documents, new RetryDocument(id), ct));
        api.MapDelete("/documents/{id:guid}", (Guid id, IRequiredActor<DocumentsActor> documents, CancellationToken ct) =>
            ChangeAsync(documents, new DeleteDocument(id), ct));

        api.MapGet("/documents/{id:guid}/pdf", (Guid id, StationDatabase database, FileStore files) =>
            database.GetDocument(id) is { State: DocumentState.Ready } document && File.Exists(files.PdfPath(id))
                ? Results.File(files.PdfPath(id), MediaTypeNames.Application.Pdf, FileName(document.Name))
                : NotFound());
        api.MapGet("/documents/{id:guid}/pages/{pageId:guid}", (Guid id, Guid pageId, StationDatabase database, FileStore files, HttpContext context) =>
        {
            var path = files.PagePath(id, pageId, PageFile.Preview);
            if (database.GetDocument(id) is not { State: not DocumentState.Deleting } || !File.Exists(path)) return NotFound();
            context.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.File(path, MediaTypeNames.Image.Jpeg);
        });
    }

    /// <summary>Turns a document's name into a file name that works on every system.</summary>
    internal static string FileName(string name)
    {
        var valid = string.Create(name.Length, name, (result, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                result[i] = InvalidInFileNames.Contains(source[i]) || char.IsControl(source[i]) ? '-' : source[i];
        }).Trim(' ', '.');
        return (valid.Length == 0 ? "Scan" : valid) + ".pdf";
    }

    private static async Task<IResult> ChangeAsync(IRequiredActor<DocumentsActor> documents, IDocumentMessage message, CancellationToken ct) =>
        await documents.ActorRef.Ask<DocumentAnswer>(message, AnswerLimit, ct) switch
        {
            DocumentAnswer.Done => Results.NoContent(),
            DocumentAnswer.NotFound => NotFound(),
            _ => Results.Conflict(new ErrorView("This is not possible in the document's current state."))
        };

    private static IResult NotFound() => Results.NotFound(new ErrorView("This document does not exist any more."));
}
