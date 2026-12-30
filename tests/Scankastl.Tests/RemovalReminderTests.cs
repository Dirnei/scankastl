using System.Threading.Channels;
using Akka.Actor;
using Akka.Hosting;
using Akka.Reminders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Scankastl.Documents;

namespace Scankastl.Tests;

/// <summary>The real reminder library with its SQLite file, across restarts.</summary>
public sealed class RemovalReminderTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly Channel<ReminderEnvelope> _received = Channel.CreateUnbounded<ReminderEnvelope>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private async Task<(IHost Host, ReminderRemovalSchedule Schedule)> StartAsync()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddAkka("reminder-test", akka => akka
            .WithActors((system, registry) => registry.Register<DocumentsActor>(system.ActorOf(Props.Create(() => new Receiver(_received.Writer)))))
            .WithRemovalReminders(_folder["reminders.db"]));
        var host = builder.Build();
        await host.StartAsync(Ct);
        return (host, new ReminderRemovalSchedule(host.Services.GetRequiredService<ActorSystem>()));
    }

    private static async Task StopAsync(IHost host)
    {
        await host.StopAsync(Ct);
        host.Dispose();
    }

    private Task<ReminderEnvelope> NextAsync() => _received.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Ct);

    [Fact]
    public async Task Reminder_from_before_a_restart_is_delivered_once_after_it()
    {
        Guid due = Guid.NewGuid(), cancelled = Guid.NewGuid();
        var (host, schedule) = await StartAsync();
        await schedule.ScheduleAsync(due, DateTimeOffset.UtcNow.AddDays(30));
        await schedule.ScheduleAsync(due, DateTimeOffset.UtcNow.AddSeconds(2)); // Replaces the first one.
        await schedule.ScheduleAsync(cancelled, DateTimeOffset.UtcNow.AddSeconds(2));
        await schedule.CancelAsync(cancelled);
        await StopAsync(host);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct); // The date passes while the station is off.

        (host, schedule) = await StartAsync();
        var reminder = await NextAsync();
        Assert.Equal(new RemoveExpired(due), reminder.Message);
        await schedule.ConfirmAsync(reminder);
        await StopAsync(host);

        (host, _) = await StartAsync();
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.False(_received.Reader.TryRead(out _));
        await StopAsync(host);
    }

    [Fact]
    public async Task Date_in_the_past_is_delivered_right_away()
    {
        var (host, schedule) = await StartAsync();
        var id = Guid.NewGuid();
        await schedule.ScheduleAsync(id, DateTimeOffset.UtcNow.AddDays(-3));
        Assert.Equal(new RemoveExpired(id), (await NextAsync()).Message);
        await StopAsync(host);
    }

    private sealed class Receiver : ReceiveActor
    {
        public Receiver(ChannelWriter<ReminderEnvelope> received) => Receive<ReminderEnvelope>(r => received.TryWrite(r));
    }
}
