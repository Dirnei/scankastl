using Scankastl.Simulator;

// Imitates the scanner on https://127.0.0.1:8443. Paper is inserted, jammed or removed with the requests below, for example
// curl -X POST http://localhost:5080/paper/loaded
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://localhost:5080");
await using var scanner = new FakeScanner(SamplePage.Letter, builder.Configuration.GetValue("ScannerPort", 8443))
{
    TimePerSide = TimeSpan.FromSeconds(3)
};

var app = builder.Build();
app.MapGet("/", () => new { scanner.Address, Paper = scanner.Paper.ToString(), scanner.JobsStarted });
app.MapPost("/paper/{state}", (string state) =>
{
    if (!Enum.TryParse<Paper>(state, ignoreCase: true, out var paper)) return Results.BadRequest("Use empty, loaded or jam.");
    scanner.Paper = paper;
    return Results.Ok();
});
app.MapPost("/jam-next", () => { scanner.JamAfterSides = 1; });
app.MapPost("/disconnect", scanner.Disconnect);
app.MapPost("/reconnect", scanner.Reconnect);
app.Run();
