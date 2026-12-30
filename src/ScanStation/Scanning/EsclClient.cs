using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using ScanStation.Settings;

namespace ScanStation.Scanning;

public interface IScannerClient
{
    Task<ScannerStatus> GetStatusAsync(CancellationToken ct);
    Task<ScannerCapabilities> GetCapabilitiesAsync(CancellationToken ct);

    /// <summary>Starts a double-sided scan of the loaded sheet and returns the job's address.</summary>
    Task<Uri> CreateJobAsync(ScanSettings settings, CancellationToken ct);

    /// <summary>Returns the next side as JPEG, or null when the job has no more sides.</summary>
    Task<byte[]?> GetNextDocumentAsync(Uri job, CancellationToken ct);

    /// <summary>Removes a job that did not finish. A job that is already gone counts as removed.</summary>
    Task DeleteJobAsync(Uri job, CancellationToken ct);
}

public sealed class EsclClient(HttpClient http) : IScannerClient
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(8);

    // Covers the whole wait for one side: feeding, scanning and the transfer over Wi-Fi.
    private static readonly TimeSpan DocumentTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(700);

    // The scanner gets one request at a time, even when a scan starts while a status request is still running.
    private readonly SemaphoreSlim _turn = new(1);

    public Task<ScannerStatus> GetStatusAsync(CancellationToken ct) =>
        GetXmlAsync("/eSCL/ScannerStatus", EsclXml.ParseStatus, ct);

    public Task<ScannerCapabilities> GetCapabilitiesAsync(CancellationToken ct) =>
        GetXmlAsync("/eSCL/ScannerCapabilities", EsclXml.ParseCapabilities, ct);

    public Task<Uri> CreateJobAsync(ScanSettings settings, CancellationToken ct) =>
        CallAsync("start a scan", ShortTimeout, ct, async token =>
        {
            using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(EsclXml.WriteScanSettings(settings)));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/xml");
            using var response = await http.PostAsync("/eSCL/ScanJobs", content, token);
            if (response.StatusCode != HttpStatusCode.Created || response.Headers.Location is not { } location)
                throw new EsclException($"The scanner refused the scan ({(int)response.StatusCode}).");

            // Only the path is used, so that a scanner answering with its own host name still works.
            var path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
            return new Uri(http.BaseAddress!, path.TrimEnd('/'));
        });

    public Task<byte[]?> GetNextDocumentAsync(Uri job, CancellationToken ct) =>
        CallAsync("fetch a scanned side", DocumentTimeout, ct, async token =>
        {
            while (true)
            {
                using var response = await http.GetAsync(job.AbsolutePath + "/NextDocument", token);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                        var image = await response.Content.ReadAsByteArrayAsync(token);
                        return IsCompleteJpeg(image)
                            ? image
                            : throw new EsclException("The scanner sent an incomplete image.");
                    case HttpStatusCode.NotFound or HttpStatusCode.Gone:
                        return null;
                    case HttpStatusCode.ServiceUnavailable:
                        await Task.Delay(BusyDelay, token);
                        break;
                    default:
                        throw new EsclException($"The scanner stopped the scan ({(int)response.StatusCode}).");
                }
            }
        });

    public Task DeleteJobAsync(Uri job, CancellationToken ct) =>
        CallAsync("cancel a scan", ShortTimeout, ct, async token =>
        {
            using var response = await http.DeleteAsync(job.AbsolutePath, token);
            if (!response.IsSuccessStatusCode && response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
                throw new EsclException($"The scanner did not cancel the scan ({(int)response.StatusCode}).");
            return true;
        });

    private Task<T> GetXmlAsync<T>(string path, Func<string, T> parse, CancellationToken ct) =>
        CallAsync("read its state", ShortTimeout, ct, async token =>
        {
            using var response = await http.GetAsync(path, token);
            return response.IsSuccessStatusCode
                ? parse(await response.Content.ReadAsStringAsync(token))
                : throw new EsclException($"The scanner answered with an error ({(int)response.StatusCode}).");
        });

    /// <summary>Applies the time limit and turns every connection problem into an <see cref="EsclException"/>.</summary>
    private async Task<T> CallAsync<T>(string purpose, TimeSpan limit, CancellationToken ct,
        Func<CancellationToken, Task<T>> call)
    {
        await _turn.WaitAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        try
        {
            return await call(timeout.Token);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new EsclException($"The scanner did not answer in time (trying to {purpose}).", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            throw new EsclException($"The scanner cannot be reached (trying to {purpose}).", e);
        }
        finally
        {
            _turn.Release();
        }
    }

    private static bool IsCompleteJpeg(ReadOnlySpan<byte> image) =>
        image.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) && image.TrimEnd((byte)0).EndsWith((ReadOnlySpan<byte>)[0xFF, 0xD9]);
}

public static class EsclClientExtensions
{
    public static IServiceCollection AddScannerClient(this IServiceCollection services)
    {
        services.AddHttpClient<IScannerClient, EsclClient>((provider, http) =>
            {
                http.BaseAddress = new Uri(provider.GetRequiredService<IOptions<StationOptions>>().Value.Scanner.Address);
                http.Timeout = Timeout.InfiniteTimeSpan; // EsclClient sets a limit per call.
                http.DefaultRequestHeaders.ExpectContinue = false;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                // The scanner uses a self-signed certificate. This applies to connections to the scanner only.
                SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
                // The scanner drops requests whose headers and body arrive separately.
                PlaintextStreamFilter = (context, _) => ValueTask.FromResult<Stream>(new SingleWriteStream(context.PlaintextStream)),
                // It also closes connections after an answer, so reusing one risks a failed request.
                PooledConnectionLifetime = TimeSpan.Zero
            });
        return services;
    }
}
