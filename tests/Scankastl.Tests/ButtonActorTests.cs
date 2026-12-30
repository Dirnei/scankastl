using System.Net;
using System.Net.Sockets;
using System.Text;
using Akka.Actor;
using Akka.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Scankastl.Scanning;

namespace Scankastl.Tests;

public sealed class ButtonActorTests : Akka.Hosting.TestKit.TestKit
{
    // As received from the DS-940DW.
    private static readonly byte[] Press =
        [2, (byte)'T', 0, .. Encoding.ASCII.GetBytes("0TYPE=BR;BUTTON=SCAN;USER=\"Scankastl\";FUNC=FILE;HOST=192.0.2.1:54925;APPNUM=1;")];

    private readonly UdpClient _scanner = new(new IPEndPoint(IPAddress.Loopback, 0));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    protected override async Task AfterAllAsync()
    {
        await base.AfterAllAsync();
        _scanner.Dispose();
    }

    private async Task<(byte[] Registration, IPEndPoint Station)> StartAsync(string scannerHost = "127.0.0.1")
    {
        int port;
        using (var free = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) port = ((IPEndPoint)free.Client.LocalEndPoint!).Port;
        var settings = new ButtonSettings(IPAddress.Loopback, port, scannerHost, ((IPEndPoint)_scanner.Client.LocalEndPoint!).Port);
        IActorRef target = TestActor;
        Sys.ActorOf(Props.Create(() => new ButtonActor(settings, target, NullLogger.Instance)));
        if (scannerHost != "127.0.0.1")
        {
            await Task.Delay(300, Ct);
            return ([], new IPEndPoint(IPAddress.Loopback, port));
        }
        var received = await _scanner.ReceiveAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        return (received.Buffer, received.RemoteEndPoint);
    }

    [Fact]
    public async Task Registers_the_station_with_the_scanner()
    {
        var (registration, station) = await StartAsync();
        var text = Encoding.ASCII.GetString(registration);

        Assert.Contains("internal", text);
        Assert.Contains($"USER=\"Scankastl\";FUNC=FILE;HOST=127.0.0.1:{station.Port};APPNUM=5;DURATION=360;", text);
        // The outer length covers the whole message, or the scanner would ignore it.
        Assert.Equal([0x30, 0x82], registration[..2]);
        Assert.Equal(registration.Length - 4, registration[2] << 8 | registration[3]);
    }

    [Fact]
    public async Task Repeated_message_is_one_press()
    {
        var (_, station) = await StartAsync();
        await _scanner.SendAsync(Press, station, Ct);
        await _scanner.SendAsync(Press, station, Ct);

        await ExpectMsgAsync<ButtonPressed>(cancellationToken: Ct);
        await ExpectNoMsgAsync(TimeSpan.FromMilliseconds(300), Ct);
    }

    [Fact]
    public async Task Other_messages_are_ignored()
    {
        var (_, station) = await StartAsync();
        await _scanner.SendAsync("IP=192.0.2.7;NODENAME=\"SCANNER\";"u8.ToArray(), station, Ct); // Sent when it is switched on.
        await ExpectNoMsgAsync(TimeSpan.FromMilliseconds(300), Ct);
    }

    [Fact]
    public async Task Messages_from_other_devices_are_ignored()
    {
        var (_, station) = await StartAsync(scannerHost: "192.0.2.7");
        await _scanner.SendAsync(Press, station, Ct);
        await ExpectNoMsgAsync(TimeSpan.FromMilliseconds(300), Ct);
    }
}
