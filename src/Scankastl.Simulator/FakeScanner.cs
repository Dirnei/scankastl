using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace Scankastl.Simulator;

public enum Paper
{
    Empty,
    Loaded,
    Jam
}

/// <summary>
/// Imitates the DS-940DW's eSCL service, including its quirks. It reads the socket itself instead of using Kestrel,
/// because the way a request is split into writes matters to the real scanner.
/// </summary>
public sealed partial class FakeScanner : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly Lock _lock = new();
    private readonly int _port;
    private readonly Func<int, bool, byte[]> _page;
    private TcpListener? _listener;
    private Task _accepting = Task.CompletedTask;
    private Job? _job;
    private int _jobNumber;
    private int _sheetNumber;
    private int _inFlight;

    /// <param name="page">Creates the JPEG for a sheet number and side (true for the front).</param>
    /// <param name="port">0 picks a free port.</param>
    public FakeScanner(Func<int, bool, byte[]> page, int port = 0)
    {
        _page = page;
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Listen(listener);
    }

    public Uri Address => new($"https://127.0.0.1:{_port}");

    public Paper Paper { get; set; } = Paper.Empty;
    /// <summary>Answer with chunked transfer encoding and keep the connection open, as newer firmware does.</summary>
    public bool ChunkedAnswers { get; set; }
    /// <summary>Drop requests whose body arrives after the headers, as the real scanner does.</summary>
    public bool DropSplitRequests { get; set; } = true;
    /// <summary>Jam after this many sides of the next sheet.</summary>
    public int? JamAfterSides { get; set; }
    /// <summary>End the next sheet normally, but after this many sides.</summary>
    public int SidesPerSheet { get; set; } = 2;
    /// <summary>Time until a side is ready. The scanner answers 503 until then.</summary>
    public TimeSpan TimePerSide { get; set; } = TimeSpan.Zero;
    /// <summary>Delay before each answer.</summary>
    public TimeSpan AnswerDelay { get; set; } = TimeSpan.Zero;
    /// <summary>Send this instead of the status document.</summary>
    public string? StatusOverride { get; set; }

    public int JobsStarted => _jobNumber;
    public string? LastScanSettings { get; private set; }
    public int DroppedRequests { get; private set; }
    public int DeletedJobs { get; private set; }
    public int MaxParallelRequests { get; private set; }
    public int StatusRequests { get; private set; }
    public int Connections { get; private set; }

    public void Disconnect()
    {
        lock (_lock)
        {
            _listener?.Stop();
            _listener = null;
            _job = null;
        }
    }

    public void Reconnect()
    {
        lock (_lock)
        {
            if (_listener is not null) return;
            var listener = new TcpListener(IPAddress.Loopback, _port);
            listener.Start();
            Listen(listener);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        Disconnect();
        await _accepting;
        _certificate.Dispose();
    }

    private void Listen(TcpListener listener)
    {
        _listener = listener;
        _accepting = Task.Run(async () =>
        {
            try
            {
                while (true) _ = ServeAsync(await listener.AcceptTcpClientAsync(_stop.Token), listener);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The listener was stopped by Disconnect or DisposeAsync.
            }
        });
    }

    private async Task ServeAsync(TcpClient client, TcpListener listener)
    {
        using var _ = client;
        lock (_lock) Connections++;
        try
        {
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
            do
            {
                if (await ReadRequestAsync(tls) is not { } request) return;
                var answer = await AnswerAsync(request);
                if (!ReferenceEquals(_listener, listener)) return; // Disconnected in the meantime.
                await tls.WriteAsync(answer, _stop.Token);
            } while (ChunkedAnswers);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            // The client went away or the simulator stopped.
        }
    }

    private async Task<Request?> ReadRequestAsync(SslStream tls)
    {
        var buffer = new byte[64 * 1024];
        var length = 0;
        while (true)
        {
            var read = await tls.ReadAsync(buffer.AsMemory(length), _stop.Token);
            if (read == 0) return null;
            length += read;
            var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end < 0) continue;

            var head = Encoding.ASCII.GetString(buffer, 0, end);
            var match = ContentLength().Match(head);
            var missing = end + 4 + (match.Success ? int.Parse(match.Groups[1].Value) : 0) - length;
            if (missing > 0)
            {
                if (DropSplitRequests)
                {
                    DroppedRequests++;
                    return null;
                }
                await tls.ReadExactlyAsync(buffer.AsMemory(length, missing), _stop.Token);
                length += missing;
            }
            var parts = head.Split(' ', 3);
            return new Request(parts[0], parts[1], Encoding.UTF8.GetString(buffer, end + 4, length - end - 4));
        }
    }

    private async Task<byte[]> AnswerAsync(Request request)
    {
        lock (_lock) MaxParallelRequests = Math.Max(MaxParallelRequests, ++_inFlight);
        try
        {
            if (AnswerDelay > TimeSpan.Zero) await Task.Delay(AnswerDelay, _stop.Token);
            lock (_lock) return Handle(request);
        }
        finally
        {
            lock (_lock) _inFlight--;
        }
    }

    private byte[] Handle(Request request)
    {
        switch (request.Method, request.Path)
        {
            case ("GET", "/eSCL/ScannerStatus"):
                StatusRequests++;
                return Answer(200, "text/xml", Encoding.UTF8.GetBytes(StatusOverride ?? Status()));
            case ("GET", "/eSCL/ScannerCapabilities"):
                return Answer(200, "text/xml", Encoding.UTF8.GetBytes(Capabilities));
            case ("POST", "/eSCL/ScanJobs") when _job is not null:
                return Answer(503);
            case ("POST", "/eSCL/ScanJobs") when Paper != Paper.Loaded:
                return Answer(409);
            case ("POST", "/eSCL/ScanJobs"):
                LastScanSettings = request.Body;
                _job = new Job(++_jobNumber, ++_sheetNumber, DateTime.UtcNow);
                return Answer(201, location: $"/eSCL/ScanJobs/{_job.Number}");
        }

        if (_job is null || !request.Path.StartsWith($"/eSCL/ScanJobs/{_job.Number}", StringComparison.Ordinal))
            return Answer(404);
        if (request.Method == "DELETE")
        {
            DeletedJobs++;
            _job = null;
            return Answer(200);
        }
        return NextDocument(_job);
    }

    private byte[] NextDocument(Job job)
    {
        if (JamAfterSides is { } sides && job.SidesSent >= sides)
        {
            JamAfterSides = null;
            Paper = Paper.Jam;
            return Answer(500);
        }
        if (job.SidesSent >= SidesPerSheet)
        {
            _job = null;
            Paper = Paper.Empty;
            return Answer(404);
        }
        if (DateTime.UtcNow < job.Started + TimePerSide * (job.SidesSent + 1)) return Answer(503);
        return Answer(200, "image/jpeg", _page(job.Sheet, job.SidesSent++ == 0));
    }

    private byte[] Answer(int code, string? type = null, byte[]? body = null, string? location = null)
    {
        body ??= [];
        var head = new StringBuilder($"HTTP/1.1 {code} {(HttpStatusCode)code}\r\nServer: Mongoose/6.5\r\n");
        if (type is not null) head.Append($"Content-Type: {type}\r\n");
        if (location is not null) head.Append($"Location: {location}\r\n");
        head.Append(ChunkedAnswers ? "Transfer-Encoding: chunked\r\n\r\n" : $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");

        using var answer = new MemoryStream();
        answer.Write(Encoding.ASCII.GetBytes(head.ToString()));
        if (ChunkedAnswers && body.Length > 0) answer.Write(Encoding.ASCII.GetBytes($"{body.Length:X}\r\n"));
        answer.Write(body);
        if (ChunkedAnswers) answer.Write(body.Length > 0 ? "\r\n0\r\n\r\n"u8 : "0\r\n\r\n"u8);
        return answer.ToArray();
    }

    private string Status() => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <scan:ScannerStatus xmlns:scan="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:pwg="http://www.pwg.org/schemas/2010/12/sm">
          <pwg:Version>2.63</pwg:Version>
          <pwg:State>{(_job is null ? "Idle" : "Processing")}</pwg:State>
          <scan:AdfState>ScannerAdf{Paper}</scan:AdfState>
        </scan:ScannerStatus>
        """;

    private static string Capabilities => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <scan:ScannerCapabilities xmlns:scan="http://schemas.hp.com/imaging/escl/2011/05/03" xmlns:pwg="http://www.pwg.org/schemas/2010/12/sm">
          <pwg:Version>2.63</pwg:Version>
          <pwg:MakeAndModel>Simulator</pwg:MakeAndModel>
          <scan:Adf>
            <scan:AdfSimplexInputCaps><scan:MaxWidth>2550</scan:MaxWidth><scan:MaxHeight>36600</scan:MaxHeight></scan:AdfSimplexInputCaps>
            <scan:AdfDuplexInputCaps>
              <scan:MaxWidth>2550</scan:MaxWidth>
              <scan:MaxHeight>4200</scan:MaxHeight>
              <scan:SettingProfiles><scan:SettingProfile>
                <scan:ColorModes>
                  <scan:ColorMode>Grayscale8</scan:ColorMode>
                  <scan:ColorMode>RGB24</scan:ColorMode>
                  <scan:ColorMode>BlackAndWhite1</scan:ColorMode>
                </scan:ColorModes>
                <scan:SupportedResolutions><scan:DiscreteResolutions>
                  {string.Concat(new[] { 100, 150, 200, 300, 400, 600 }.Select(r =>
                      $"<scan:DiscreteResolution><scan:XResolution>{r}</scan:XResolution><scan:YResolution>{r}</scan:YResolution></scan:DiscreteResolution>"))}
                </scan:DiscreteResolutions></scan:SupportedResolutions>
              </scan:SettingProfile></scan:SettingProfiles>
            </scan:AdfDuplexInputCaps>
            <scan:FeederCapacity>1</scan:FeederCapacity>
          </scan:Adf>
        </scan:ScannerCapabilities>
        """;

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=scanner-simulator", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        // Windows cannot use a certificate with an ephemeral key for TLS, so it is loaded again from its exported form.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    [GeneratedRegex(@"(?im)^content-length:\s*(\d+)")]
    private static partial Regex ContentLength();

    private sealed record Request(string Method, string Path, string Body);

    private sealed class Job(int number, int sheet, DateTime started)
    {
        public int Number => number;
        public int Sheet => sheet;
        public DateTime Started => started;
        public int SidesSent { get; set; }
    }
}
