using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scankastl.Scanning;
using Scankastl.Settings;
using Scankastl.Simulator;

namespace Scankastl.Tests;

public sealed class EsclClientTests : IAsyncDisposable
{
    private static readonly byte[] Front = [0xFF, 0xD8, 1, 0xFF, 0xD9];
    private static readonly byte[] Back = [0xFF, 0xD8, 2, 0xFF, 0xD9];
    private static readonly ScanSettings Settings = new(300, ScanColorMode.Color);

    private readonly FakeScanner _scanner = new((_, front) => front ? Front : Back);
    private readonly ServiceProvider _services;
    private readonly IScannerClient _client;

    public EsclClientTests()
    {
        _services = new ServiceCollection()
            .AddSingleton(Options.Create(new StationOptions { Scanner = { Address = _scanner.Address.ToString() } }))
            .AddScannerClient()
            .BuildServiceProvider();
        _client = _services.GetRequiredService<IScannerClient>();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _scanner.DisposeAsync();
    }

    [Fact]
    public async Task Uses_one_connection_for_everything_if_the_scanner_keeps_it_open()
    {
        _scanner.ChunkedAnswers = true;
        for (var i = 0; i < 20; i++) await _client.GetStatusAsync(Ct);
        _scanner.Paper = Paper.Loaded;
        var job = await _client.CreateJobAsync(Settings, Ct);
        while (await _client.GetNextDocumentAsync(job, Ct) is not null)
        {
        }
        await _client.GetStatusAsync(Ct);

        Assert.Equal(1, _scanner.Connections);
    }

    [Fact]
    public async Task Connection_that_the_scanner_dropped_is_replaced_without_an_error()
    {
        _scanner.ChunkedAnswers = true;
        await _client.GetStatusAsync(Ct);
        _scanner.Disconnect(); // For example switched off and on again between two requests.
        _scanner.Reconnect();

        await _client.GetStatusAsync(Ct);

        Assert.Equal(2, _scanner.Connections);
    }

    [Theory]
    [InlineData(Paper.Empty, FeederState.Empty)]
    [InlineData(Paper.Loaded, FeederState.Loaded)]
    [InlineData(Paper.Jam, FeederState.Jam)]
    public async Task Reads_feeder_state(Paper paper, FeederState expected)
    {
        _scanner.Paper = paper;
        Assert.Equal(new ScannerStatus(expected, Idle: true), await _client.GetStatusAsync(Ct));
    }

    [Fact]
    public async Task Unknown_feeder_state_is_reported_as_such()
    {
        _scanner.StatusOverride = """<s:ScannerStatus xmlns:s="http://schemas.hp.com/imaging/escl/2011/05/03"><s:AdfState>ScannerAdfHatchOpen</s:AdfState></s:ScannerStatus>""";
        Assert.Equal(FeederState.Unknown, (await _client.GetStatusAsync(Ct)).Feeder);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("<html/>")]
    [InlineData("")]
    public async Task Unreadable_status_is_an_error(string answer)
    {
        _scanner.StatusOverride = answer;
        await Assert.ThrowsAsync<EsclException>(() => _client.GetStatusAsync(Ct));
    }

    [Fact]
    public async Task Reads_capabilities()
    {
        var capabilities = await _client.GetCapabilitiesAsync(Ct);

        Assert.Equal([100, 150, 200, 300, 400, 600], capabilities.Resolutions.Order());
        Assert.Contains("RGB24", capabilities.ColorModes);
        Assert.Equal(4200, capabilities.MaxHeight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scans_both_sides(bool chunked)
    {
        _scanner.ChunkedAnswers = chunked;
        _scanner.Paper = Paper.Loaded;

        var job = await _client.CreateJobAsync(Settings, Ct);

        Assert.Equal(Front, await _client.GetNextDocumentAsync(job, Ct));
        Assert.Equal(Back, await _client.GetNextDocumentAsync(job, Ct));
        Assert.Null(await _client.GetNextDocumentAsync(job, Ct));
        Assert.Equal(0, _scanner.DroppedRequests);
        Assert.Contains("<scan:ColorMode>RGB24</scan:ColorMode>", _scanner.LastScanSettings);
        Assert.Contains("<scan:Duplex>true</scan:Duplex>", _scanner.LastScanSettings);
    }

    [Fact]
    public async Task Waits_while_the_scanner_is_busy()
    {
        _scanner.TimePerSide = TimeSpan.FromMilliseconds(300);
        _scanner.Paper = Paper.Loaded;

        var job = await _client.CreateJobAsync(Settings, Ct);

        Assert.Equal(Front, await _client.GetNextDocumentAsync(job, Ct));
    }

    [Fact]
    public async Task Refused_scan_is_an_error()
    {
        var error = await Assert.ThrowsAsync<EsclException>(() => _client.CreateJobAsync(Settings, Ct));
        Assert.Contains("409", error.Message);
    }

    [Fact]
    public async Task Jam_during_a_scan_is_an_error()
    {
        _scanner.Paper = Paper.Loaded;
        _scanner.JamAfterSides = 1;
        var job = await _client.CreateJobAsync(Settings, Ct);
        await _client.GetNextDocumentAsync(job, Ct);

        await Assert.ThrowsAsync<EsclException>(() => _client.GetNextDocumentAsync(job, Ct));
        Assert.Equal(FeederState.Jam, (await _client.GetStatusAsync(Ct)).Feeder);
    }

    [Fact]
    public async Task Incomplete_image_is_an_error()
    {
        await using var scanner = new FakeScanner((_, _) => [0xFF, 0xD8, 1]) { Paper = Paper.Loaded };
        await using var services = new ServiceCollection()
            .AddSingleton(Options.Create(new StationOptions { Scanner = { Address = scanner.Address.ToString() } }))
            .AddScannerClient().BuildServiceProvider();
        var client = services.GetRequiredService<IScannerClient>();
        var job = await client.CreateJobAsync(Settings, Ct);

        await Assert.ThrowsAsync<EsclException>(() => client.GetNextDocumentAsync(job, Ct));
    }

    [Fact]
    public async Task Sends_one_request_at_a_time()
    {
        _scanner.AnswerDelay = TimeSpan.FromMilliseconds(50);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _client.GetStatusAsync(Ct)));

        Assert.Equal(5, _scanner.StatusRequests);
        Assert.Equal(1, _scanner.MaxParallelRequests);
    }

    [Fact]
    public async Task Deleting_a_job_twice_is_fine()
    {
        _scanner.Paper = Paper.Loaded;
        var job = await _client.CreateJobAsync(Settings, Ct);

        await _client.DeleteJobAsync(job, Ct);
        await _client.DeleteJobAsync(job, Ct);

        Assert.Equal(1, _scanner.DeletedJobs);
    }

    [Fact]
    public async Task Disconnected_scanner_is_an_error_until_it_returns()
    {
        _scanner.Disconnect();
        await Assert.ThrowsAsync<EsclException>(() => _client.GetStatusAsync(Ct));

        _scanner.Reconnect();
        Assert.Equal(FeederState.Empty, (await _client.GetStatusAsync(Ct)).Feeder);
    }

    [Fact]
    public async Task Silent_scanner_times_out()
    {
        _scanner.AnswerDelay = TimeSpan.FromMinutes(1);
        var watch = Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<EsclException>(() => _client.GetStatusAsync(Ct));

        Assert.Contains("in time", error.Message);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task Cancelling_is_not_reported_as_a_scanner_problem()
    {
        _scanner.AnswerDelay = TimeSpan.FromMinutes(1);
        // Hits every phase, from connecting to waiting for the answer. Each round needs a new connection.
        for (var milliseconds = 0.0; milliseconds < 30; milliseconds += 0.25)
        {
            using var cancel = new CancellationTokenSource();
            var status = _client.GetStatusAsync(cancel.Token);
            await Task.WhenAny(status, Task.Run(() => SpinWait.SpinUntil(() => false, TimeSpan.FromMilliseconds(milliseconds)), Ct));
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => status);
        }
    }

    /// <summary>Proves that the simulator notices what the real scanner would reject.</summary>
    [Fact]
    public async Task Simulator_drops_split_requests()
    {
        _scanner.Paper = Paper.Loaded;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", _scanner.Address.Port, Ct);
        await using var tls = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync("scanner");

        await tls.WriteAsync(Encoding.ASCII.GetBytes("POST /eSCL/ScanJobs HTTP/1.1\r\nHost: x\r\nContent-Length: 4\r\n\r\n"), Ct);

        Assert.Equal(0, await tls.ReadAsync(new byte[100], Ct));
        Assert.Equal(1, _scanner.DroppedRequests);
        Assert.Equal(0, _scanner.JobsStarted);
    }
}
