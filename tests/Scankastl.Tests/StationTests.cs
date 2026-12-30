using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Akka.Actor;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Scankastl.Processing;
using Scankastl.Settings;
using Scankastl.Simulator;
using Scankastl.Storage;
using Scankastl.Web;

namespace Scankastl.Tests;

/// <summary>The complete station with the simulated scanner. Only the image processing is replaced.</summary>
public sealed class StationTests : IAsyncLifetime
{
    private static readonly byte[] Side = [0xFF, 0xD8, 0xFF, 0xD9];

    private readonly TemporaryFolder _folder = new();
    private readonly FakeScanner _scanner = new((_, _) => Side);
    private readonly FakeProcessor _processor = new();
    private Dictionary<string, string> _settings = new() { ["Grouping:Time"] = "00:00:01", ["Scanner:SettleTime"] = "00:00:00.1" };
    private WebApplicationFactory<StationOptions> _station = null!;
    private HttpClient _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _station.DisposeAsync();
        await _scanner.DisposeAsync();
        _folder.Dispose();
    }

    private void Start()
    {
        _station = new WebApplicationFactory<StationOptions>().WithWebHostBuilder(host =>
        {
            host.UseSetting("Scankastl:Scanner:Address", _scanner.Address.ToString());
            host.UseSetting("Scankastl:Storage:Path", _folder.Path);
            foreach (var (key, value) in _settings) host.UseSetting("Scankastl:" + key, value);
            host.ConfigureServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IPageProcessor>(sp => _processor.With(sp.GetRequiredService<FileStore>())));
                services.AddSingleton<IStartupFilter, ProxyAddress>();
            });
        });
        _http = _station.CreateClient();
    }

    private async Task RestartAsync(Action? whileStopped = null)
    {
        await _station.DisposeAsync();
        whileStopped?.Invoke();
        Start();
    }

    private async Task<StateView> StateAsync() => (await _http.GetFromJsonAsync<StateView>("/api/state", Ct))!;

    private async Task<StateView> WaitForAsync(Func<StateView, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var state = await StateAsync();
            if (condition(state)) return state;
            if (DateTime.UtcNow > deadline) Assert.Fail($"Not reached. Last state: {JsonSerializer.Serialize(state)}");
            await Task.Delay(30, Ct);
        }
    }

    private async Task<DocumentView> ScanDocumentAsync()
    {
        await WaitForAsync(s => s.Station.Mode == "Empty");
        var before = (await StateAsync()).Documents.Count;
        _scanner.Paper = Paper.Loaded;
        return (await WaitForAsync(s => s.Documents.Count > before && s.Documents[0].State == "Ready")).Documents[0];
    }

    private StationDatabase Database() => new(_folder["station.db"]);

    [Fact]
    public async Task Inserted_paper_becomes_a_downloadable_document()
    {
        Assert.Empty((await StateAsync()).Documents);
        var document = await ScanDocumentAsync();

        Assert.Equal(1, document.Sheets);
        Assert.Equal(2, document.Pages.Count);
        var preview = await _http.GetAsync($"/api/documents/{document.Id}/pages/{document.Pages[0]}", Ct);
        Assert.Equal("image/jpeg", preview.Content.Headers.ContentType!.MediaType);
        var pdf = await _http.GetAsync($"/api/documents/{document.Id}/pdf", Ct);
        Assert.Equal("PDF"u8.ToArray(), await pdf.Content.ReadAsByteArrayAsync(Ct));
    }

    [Theory]
    [InlineData("Rechnung März", "Rechnung März.pdf")]
    [InlineData("Vertrag 1/2", "Vertrag 1-2.pdf")]
    [InlineData("  Was? \"Neu\": <A>  ", "Was- -Neu-- -A-.pdf")]
    [InlineData("...", "Scan.pdf")]
    public async Task Renamed_document_keeps_its_link(string name, string fileName)
    {
        var id = (await ScanDocumentAsync()).Id;

        var renamed = await _http.PutAsJsonAsync($"/api/documents/{id}/name", new { name }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        Assert.Equal(name.Trim(), (await StateAsync()).Documents[0].Name);
        var pdf = await _http.GetAsync($"/api/documents/{id}/pdf", Ct);
        Assert.Equal(fileName, pdf.Content.Headers.ContentDisposition!.FileNameStar);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    public async Task Invalid_name_is_refused_with_a_reason(string name)
    {
        var document = await ScanDocumentAsync();
        var answer = await _http.PutAsJsonAsync($"/api/documents/{document.Id}/name", new { name }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.NotEmpty((await answer.Content.ReadFromJsonAsync<ErrorView>(Ct))!.Error);
        Assert.Equal(document.Name, (await StateAsync()).Documents[0].Name);
    }

    [Fact]
    public async Task Deleted_and_unknown_documents_are_not_found()
    {
        var document = await ScanDocumentAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/documents/{document.Id}", Ct)).StatusCode);

        Assert.Empty((await StateAsync()).Documents);
        Assert.False(Directory.Exists(Path.Combine(_folder["documents"], document.Id.ToString("D"))));
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/documents/{document.Id}/pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/documents/{document.Id}/pages/{document.Pages[0]}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/documents/{Guid.NewGuid()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PutAsJsonAsync($"/api/documents/{document.Id}/name", new { name = "Neu" }, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("http://evil.example", null, null, 403)]
    [InlineData("null", null, null, 403)]
    [InlineData("http://localhost:8080", null, null, 403)]
    [InlineData("http://localhost", null, null, 204)]
    [InlineData("https://localhost", null, null, 204)] // A proxy added HTTPS and kept the host.
    [InlineData(null, null, null, 204)]
    [InlineData(null, "cross-site", null, 403)]
    [InlineData("https://scan.home", null, "scan.home", 204)]
    [InlineData("https://evil.example", null, "scan.home", 403)]
    public async Task Changes_are_accepted_from_the_own_page_only(string? origin, string? fetchSite, string? forwardedHost, int expected)
    {
        if (forwardedHost is not null)
        {
            _settings["Web:TrustedProxies:0"] = "10.42.0.0/16";
            await RestartAsync();
        }
        var document = await ScanDocumentAsync();
        var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/documents/{document.Id}");
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        if (forwardedHost is not null) request.Headers.Add("X-Forwarded-Host", forwardedHost);

        Assert.Equal(expected, (int)(await _http.SendAsync(request, Ct)).StatusCode);
        Assert.Equal(expected == 204 ? 0 : 1, (await StateAsync()).Documents.Count);
    }

    [Fact]
    public async Task Forwarded_host_is_ignored_without_a_trusted_proxy()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/finish");
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add("X-Forwarded-Host", "evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task Every_open_page_sees_changes()
    {
        await WaitForAsync(s => s.Station.Mode == "Empty");
        using var first = await OpenEventsAsync();
        using var second = await OpenEventsAsync();

        await _http.PutAsJsonAsync("/api/paused", new { paused = true }, Ct);

        foreach (var events in new[] { first, second })
        {
            var data = await NextAsync(events, "station");
            Assert.True(data.GetProperty("paused").GetBoolean());
        }
    }

    [Fact]
    public async Task Too_slow_browser_is_disconnected_without_delaying_others()
    {
        var system = _station.Services.GetRequiredService<ActorSystem>();
        var events = StationEventsHolder.Create(system);
        await using var slow = events.WatchAsync(Ct).GetAsyncEnumerator(Ct);
        await using var fast = events.WatchAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await slow.MoveNextAsync()); // "ready"
        Assert.True(await fast.MoveNextAsync());
        await Task.Delay(200, Ct);

        const int count = 2000;
        for (var i = 0; i < count; i++)
        {
            system.EventStream.Publish(new Documents.DocumentRemoved(Guid.NewGuid()));
            do Assert.True(await fast.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct));
            while (fast.Current.EventType != "removed");
        }

        var received = 0;
        while (await slow.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct)) received++;
        Assert.True(received < count);
    }

    [Fact]
    public async Task Restart_during_processing_finishes_every_page_once()
    {
        _processor.Block = true;
        await WaitForAsync(s => s.Station.Mode == "Empty");
        for (var i = 1; i <= 3; i++)
        {
            _scanner.Paper = Paper.Loaded;
            await WaitForAsync(s => s.Documents.Sum(d => d.Sheets) == i); // Scanning goes on while processing is stuck.
        }
        await _http.PostAsync("/api/finish", null, Ct);
        await WaitForAsync(s => s.Documents.All(d => d.State == "Processing"));

        await RestartAsync(() => _processor.Block = false);

        var state = await WaitForAsync(s => s.Documents.All(d => d.State == "Ready"));
        Assert.Equal(6, state.Documents.Sum(d => d.Pages.Count));
    }

    [Theory]
    [InlineData(-86400)] // Expired while the station was off.
    [InlineData(65)] // Expires soon after the start. Everything within a minute counts as expired.
    public async Task Expired_document_is_removed_after_a_restart_even_if_its_reminder_is_missing(int secondsFromNow)
    {
        var document = await ScanDocumentAsync();

        await RestartAsync(() =>
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(_folder["reminders.db"]);
            SetRemovalDate(document.Id, DateTimeOffset.UtcNow.AddSeconds(secondsFromNow));
        });

        if (secondsFromNow < 0) await WaitForAsync(s => s.Documents.Count == 0);
        else await AssertReminderExistsAsync(document.Id);
    }

    private void SetRemovalDate(Guid id, DateTimeOffset date)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder["station.db"]};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE documents SET remove_at = $date WHERE id = $id COLLATE NOCASE";
        command.Parameters.AddWithValue("$date", date.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private async Task AssertReminderExistsAsync(Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_folder["reminders.db"]}");
            await connection.OpenAsync(Ct);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name = 'reminders'";
            if ((long)(await command.ExecuteScalarAsync(Ct))! == 1)
            {
                command.CommandText = "SELECT COUNT(*) FROM reminders WHERE entity_id = $id";
                command.Parameters.AddWithValue("$id", id.ToString("D"));
                if ((long)(await command.ExecuteScalarAsync(Ct))! == 1) return;
            }
            Assert.True(DateTime.UtcNow < deadline, "The reminder was not scheduled again.");
            await Task.Delay(200, Ct);
        }
    }

    [Fact]
    public async Task Stopping_during_a_scan_saves_the_sheet()
    {
        _scanner.TimePerSide = TimeSpan.FromSeconds(1);
        await WaitForAsync(s => s.Station.Mode == "Empty");
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(s => s.Station.Mode == "Scanning");

        await RestartAsync(() => Assert.Equal(2, Assert.Single(Database().GetDocuments()).Pages.Count));

        Assert.Equal(1, _scanner.JobsStarted);
    }

    [Fact]
    public async Task Station_stays_healthy_without_the_scanner()
    {
        _scanner.Disconnect();
        await WaitForAsync(s => s.Station.Mode == "Disconnected");
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/health", Ct)).StatusCode);
    }

    private async Task<StreamReader> OpenEventsAsync()
    {
        var reader = new StreamReader(await _http.GetStreamAsync("/api/events", Ct));
        await NextAsync(reader, "ready");
        return reader;
    }

    private static async Task<JsonElement> NextAsync(StreamReader events, string type)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        while (true)
            if (await events.ReadLineAsync(limit.Token) == "event: " + type)
                return JsonDocument.Parse((await events.ReadLineAsync(limit.Token))!["data: ".Length..]).RootElement;
    }

    /// <summary>The test server has no real connections, so requests get the address of a proxy in the cluster.</summary>
    private sealed class ProxyAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, rest) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("10.42.0.7");
                return rest(context);
            });
            next(app);
        };
    }

    private sealed class FakeProcessor : IPageProcessor
    {
        private FileStore _files = null!;

        public volatile bool Block;

        public FakeProcessor With(FileStore files)
        {
            _files = files;
            return this;
        }

        public async Task ProcessAsync(Page page, CancellationToken ct)
        {
            if (Block) await Task.Delay(Timeout.Infinite, ct);
            await _files.WriteAsync(_files.PagePath(page, PageFile.Preview), Side, ct);
        }

        public Task UseOriginalAsync(Page page, CancellationToken ct) => throw new NotSupportedException();

        public Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct) =>
            _files.WriteAsync(_files.PdfPath(documentId), "PDF"u8.ToArray(), ct);
    }
}
