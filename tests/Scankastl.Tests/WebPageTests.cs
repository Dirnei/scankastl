using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;
using Scankastl.Processing;
using Scankastl.Settings;
using Scankastl.Simulator;
using Scankastl.Storage;
using static Microsoft.Playwright.Assertions;

namespace Scankastl.Tests;

/// <summary>
/// The web page in a real browser with the simulated scanner. Uses the installed Chrome or Edge. Skipped without one,
/// unless REQUIRE_BROWSER is set. SCREENSHOTS can name a folder that receives pictures of the main views.
/// </summary>
public sealed class WebPageTests : IAsyncLifetime
{
    private readonly TemporaryFolder _folder = new();
    private readonly FakeScanner _scanner = new(SamplePage.Letter);
    private readonly PreviewProcessor _processor = new();
    private WebApplicationFactory<StationOptions> _station = null!;
    private IPlaywright _playwright = null!;
    private IBrowser? _browser;

    public async ValueTask InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        foreach (var channel in new[] { "chrome", "msedge" })
        {
            try
            {
                _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = channel });
                break;
            }
            catch (PlaywrightException)
            {
                // Not installed.
            }
        }
        Assert.SkipUnless(_browser is not null || Environment.GetEnvironmentVariable("REQUIRE_BROWSER") is not null, "Needs Chrome or Edge.");
        Assert.NotNull(_browser);

        StartStation(port: 0);
    }

    private void StartStation(int port)
    {
        _station = new WebApplicationFactory<StationOptions>().WithWebHostBuilder(host =>
        {
            host.UseSetting("Scankastl:Scanner:Address", _scanner.Address.ToString());
            host.UseSetting("Scankastl:Scanner:SettleTime", "00:00:00.5");
            host.UseSetting("Scankastl:Storage:Path", _folder.Path);
            host.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<IPageProcessor>(sp =>
                _processor.With(sp.GetRequiredService<FileStore>()))));
        });
        _station.UseKestrel(kestrel => kestrel.Listen(System.Net.IPAddress.Loopback, port));
        _station.StartServer();
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright.Dispose();
        if (_station is not null) await _station.DisposeAsync();
        await _scanner.DisposeAsync();
        _folder.Dispose();
    }

    private async Task<IPage> OpenAsync(int width = 1200, string locale = "en-GB")
    {
        var context = await _browser!.NewContextAsync(new()
        {
            ViewportSize = new() { Width = width, Height = 800 }, Locale = locale, ReducedMotion = ReducedMotion.Reduce
        });
        var page = await context.NewPageAsync();
        // Also catches everything that the content security policy blocks.
        page.Console += (_, message) => { if (message.Type == "error") _errors.Add(message.Text); };
        page.PageError += (_, error) => _errors.Add(error);
        await page.GotoAsync(_station.ClientOptions.BaseAddress.ToString());
        return page;
    }

    private readonly System.Collections.Concurrent.ConcurrentBag<string> _errors = [];

    private static ILocator Button(IPage page, string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private static Task ExpectTitleAsync(IPage page, string title) => Expect(page.Locator("#title")).ToHaveTextAsync(title, new() { Timeout = 10_000 });

    private static async Task CheckAsync(IPage page, string picture)
    {
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), $"{picture}: scrolls sideways");
        if (Environment.GetEnvironmentVariable("SCREENSHOTS") is { Length: > 0 } folder)
            await page.ScreenshotAsync(new() { Path = Path.Combine(folder, $"{picture}-{page.ViewportSize!.Width}.png") });
    }

    [Theory]
    [InlineData(360)]
    [InlineData(1200)]
    public async Task Sheet_becomes_a_document_that_can_be_viewed_renamed_downloaded_and_deleted(int width)
    {
        var page = await OpenAsync(width, "de-AT");
        await ExpectTitleAsync(page, "Papier zum Scannen einlegen");
        await Expect(page.GetByText("Noch keine Dokumente")).ToBeVisibleAsync();
        await CheckAsync(page, "empty");

        _scanner.TimePerSide = TimeSpan.FromMilliseconds(700);
        _scanner.Paper = Paper.Loaded;
        await ExpectTitleAsync(page, "Blatt 1 wird gescannt");
        await CheckAsync(page, "scanning");
        await ExpectTitleAsync(page, "Nächstes Blatt einlegen");
        await Expect(page.Locator("#sheets")).ToHaveTextAsync("Aktuelles Dokument: 1 Blatt");
        await Expect(page.Locator("#count")).ToHaveTextAsync(new Regex(@"^Wird in \d+ Sekunden von selbst abgeschlossen$"));
        await Expect(page.Locator("#pile img")).ToHaveCountAsync(2);
        await CheckAsync(page, "open");

        await Button(page, "Dokument abschließen").ClickAsync();
        var download = page.GetByRole(AriaRole.Link, new() { Name = "Herunterladen", Exact = true });
        await Expect(download).ToBeVisibleAsync();
        await Expect(page.Locator("#list h2")).ToHaveTextAsync("Heute");
        await Expect(page.Locator(".meta")).ToContainTextAsync("2 Seiten");
        await Expect(page.Locator(".meta")).ToContainTextAsync("Wird in 30 Tagen gelöscht");
        await CheckAsync(page, "list");

        await page.Locator(".name").ClickAsync();
        await Expect(page.Locator("#pages img")).ToHaveCountAsync(2);
        Assert.True(await page.Locator("#pages img").First.EvaluateAsync<bool>("async i => { await i.decode(); return i.naturalWidth > 0 && i.clientWidth >= 300 }"));
        await CheckAsync(page, "document");

        await page.GetByLabel("Name").FillAsync("");
        await page.GetByLabel("Name").PressAsync("Enter");
        await Expect(page.Locator("#said-dialog")).ToContainTextAsync("braucht einen Namen");
        await Expect(page.GetByLabel("Name")).ToHaveValueAsync(new Regex("^Scan "));

        await page.GetByLabel("Name").FillAsync("Rechnung März <b>1/2</b>");
        await page.GetByLabel("Name").PressAsync("Enter");
        await Expect(page.Locator(".name")).ToHaveTextAsync("Rechnung März <b>1/2</b>");

        var file = await page.RunAndWaitForDownloadAsync(() => page.Locator("#download").ClickAsync());
        Assert.Equal("Rechnung März -b-1-2--b-.pdf", file.SuggestedFilename);

        await Button(page, "Löschen").ClickAsync();
        await Expect(page.Locator("#sure")).ToContainTextAsync("Rechnung März");
        Assert.InRange((await page.Locator("#sure").BoundingBoxAsync())!.Height, 100, 300);
        await CheckAsync(page, "delete");
        await Button(page, "Abbrechen").ClickAsync();
        await Expect(page.Locator("#sure")).ToBeHiddenAsync();
        await Button(page, "Löschen").ClickAsync();
        await Button(page, "Ja, löschen").ClickAsync();
        await Expect(page.Locator("#dialog")).ToBeHiddenAsync();
        await Expect(page.GetByText("Noch keine Dokumente")).ToBeVisibleAsync();
        Assert.True(_errors.IsEmpty, string.Join("\n", _errors));
    }

    [Fact]
    public async Task Pausing_shows_on_every_open_page()
    {
        var phone = await OpenAsync(360);
        var pc = await OpenAsync(locale: "de-DE");
        await ExpectTitleAsync(phone, "Insert paper to scan");

        await Button(phone, "Pause scanning").ClickAsync();
        await ExpectTitleAsync(pc, "Scannen ist pausiert");
        await CheckAsync(phone, "paused");

        await Button(pc, "Scannen fortsetzen").ClickAsync();
        await ExpectTitleAsync(phone, "Insert paper to scan");
    }

    [Fact]
    public async Task Language_follows_the_browser_until_it_is_chosen()
    {
        var page = await OpenAsync(locale: "fr-FR");
        await ExpectTitleAsync(page, "Insert paper to scan");

        await Button(page, "Deutsch").ClickAsync();
        await ExpectTitleAsync(page, "Papier zum Scannen einlegen");
        await page.ReloadAsync();
        await ExpectTitleAsync(page, "Papier zum Scannen einlegen");
        Assert.Equal("de", await page.EvaluateAsync<string>("document.documentElement.lang"));
        await Expect(page).ToHaveTitleAsync("Scankastl");
    }

    [Fact]
    public async Task Both_languages_have_the_same_texts()
    {
        var page = await OpenAsync();
        var kinds = await page.EvaluateAsync<string[]>("""
            async () => {
              const { texts } = await import('./texts.js');
              return Object.values(texts).map(t => Object.entries(t).map(([k, v]) => k + ':' + typeof v + (v.length && typeof v === 'function' ? v.length : '')).join());
            }
            """);
        Assert.Equal(2, kinds.Length);
        Assert.Equal(kinds[0], kinds[1]);
    }

    [Fact]
    public async Task Lost_connection_is_shown_and_repaired()
    {
        var page = await OpenAsync(360);
        await ExpectTitleAsync(page, "Insert paper to scan");
        var address = _station.ClientOptions.BaseAddress;

        await _station.DisposeAsync();
        await ExpectTitleAsync(page, "No connection to Scankastl");
        await Expect(page.Locator("#pause")).ToBeHiddenAsync();
        await CheckAsync(page, "stale");

        _scanner.Paper = Paper.Jam;
        StartStation(address.Port);
        await ExpectTitleAsync(page, "Paper is stuck");
    }

    [Fact]
    public async Task Problems_say_what_to_do()
    {
        var page = await OpenAsync(360);
        await ExpectTitleAsync(page, "Insert paper to scan");
        _scanner.Paper = Paper.Jam;
        await ExpectTitleAsync(page, "Paper is stuck");
        await CheckAsync(page, "jam");
        _scanner.Paper = Paper.Empty;
        await ExpectTitleAsync(page, "The last sheet was not saved");
        _scanner.Disconnect();
        await ExpectTitleAsync(page, "Scanner is not reachable");
        await CheckAsync(page, "off");
    }

    [Fact]
    public async Task Failed_document_can_be_retried()
    {
        _processor.PdfFails = true;
        var page = await OpenAsync(360);
        await ExpectTitleAsync(page, "Insert paper to scan");
        _scanner.Paper = Paper.Loaded;
        await Button(page, "Finish document").ClickAsync(new() { Timeout = 15_000 });
        await Expect(page.GetByText("The PDF could not be created")).ToBeVisibleAsync();
        await CheckAsync(page, "failed");

        _processor.PdfFails = false;
        await Button(page, "Try again").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Download", Exact = true })).ToBeVisibleAsync();
    }

    private sealed class PreviewProcessor : IPageProcessor
    {
        private FileStore _files = null!;

        public volatile bool PdfFails;

        public PreviewProcessor With(FileStore files)
        {
            _files = files;
            return this;
        }

        public async Task ProcessAsync(Page page, CancellationToken ct)
        {
            var image = await File.ReadAllBytesAsync(_files.PagePath(page, PageFile.Original), ct);
            await _files.WriteAsync(_files.PagePath(page, PageFile.Preview), image, ct);
        }

        public Task UseOriginalAsync(Page page, CancellationToken ct) => throw new NotSupportedException();

        public Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct) => PdfFails
            ? Task.FromException(new ToolException("qpdf failed"))
            : _files.WriteAsync(_files.PdfPath(documentId), "PDF"u8.ToArray(), ct);
    }
}
