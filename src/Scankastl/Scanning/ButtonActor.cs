using System.Net;
using System.Net.Sockets;
using Akka.Actor;

namespace Scankastl.Scanning;

/// <param name="Station">Address at which the scanner reaches this station.</param>
/// <param name="ScannerHost">Name or address of the scanner. Messages from anywhere else are ignored.</param>
public sealed record ButtonSettings(IPAddress Station, int Port, string ScannerHost, int SnmpPort = 161);

/// <summary>
/// Optional: reports presses of the scanner's START/STOP button. Any failure here is only logged, because automatic
/// scanning must never depend on it.
/// </summary>
public sealed class ButtonActor : ReceiveActor, IWithTimers
{
    private static readonly TimeSpan RenewEvery = TimeSpan.FromMinutes(2);

    // The scanner sends each message again about two seconds later, without a number to tell presses apart.
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(5);

    private readonly ButtonSettings _settings;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private UdpClient? _socket;
    private DateTimeOffset _lastPress = DateTimeOffset.MinValue;
    private byte _requestId;

    public ButtonActor(ButtonSettings settings, IActorRef scanner, ILogger logger)
    {
        (_settings, _logger) = (settings, logger);

        ReceiveAsync<Register>(async _ =>
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(settings.ScannerHost, AddressFamily.InterNetwork, _stopping.Token);
                var request = ScanKeyRegistration.CreateRequest(settings.Station, settings.Port, _requestId++);
                await _socket!.SendAsync(request, new IPEndPoint(addresses[0], settings.SnmpPort), _stopping.Token);
            }
            catch (Exception e) when (e is SocketException or IndexOutOfRangeException)
            {
                logger.LogWarning("The scanner's button could not be registered: {Reason}", e.Message);
            }
        });
        ReceiveAsync<Received>(async received =>
        {
            if (!ScanKeyRegistration.IsButtonMessage(received.Result.Buffer) || !await IsScannerAsync(received.Result.RemoteEndPoint)) return;
            var now = Context.System.Scheduler.Now;
            var repeated = now - _lastPress < RepeatWindow;
            _lastPress = now;
            if (!repeated) scanner.Tell(ButtonPressed.Instance);
        });
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart()
    {
        try
        {
            _socket = new UdpClient(new IPEndPoint(IPAddress.Any, _settings.Port));
        }
        catch (SocketException e)
        {
            _logger.LogWarning("The scanner's button is off, because UDP port {Port} is not available: {Reason}", _settings.Port, e.Message);
            Context.Stop(Self);
            return;
        }
        _ = ReceiveAsync(_socket, Self, _stopping.Token);
        Timers.StartPeriodicTimer(Register.Instance, Register.Instance, TimeSpan.Zero, RenewEvery);
    }

    protected override void PostStop()
    {
        _stopping.Cancel();
        _socket?.Dispose();
    }

    private async Task<bool> IsScannerAsync(IPEndPoint sender)
    {
        try
        {
            return (await Dns.GetHostAddressesAsync(_settings.ScannerHost, _stopping.Token)).Contains(sender.Address);
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static async Task ReceiveAsync(UdpClient socket, IActorRef self, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                self.Tell(new Received(await socket.ReceiveAsync(ct)));
            }
            catch (SocketException)
            {
                // Windows reports an unanswered earlier send here. The socket still works.
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private sealed record Register
    {
        public static readonly Register Instance = new();
    }

    private sealed record Received(UdpReceiveResult Result);
}
