using System.Net;
using System.Threading.Channels;
using Akka.Actor;
using Akka.Hosting;
using Akka.Reminders;
using Akka.Reminders.Sharding;
using Akka.Reminders.Sqlite;
using Akka.Reminders.Sqlite.Configuration;
using Akka.Streams;
using Akka.Streams.Dsl;
using Microsoft.Extensions.Options;
using Scankastl.Documents;
using Scankastl.Processing;
using Scankastl.Scanning;
using Scankastl.Settings;
using Scankastl.Storage;
using Scankastl.Web;

namespace Scankastl;

public static class StationHosting
{
    public static IServiceCollection AddStation(this IServiceCollection services)
    {
        services.AddStationOptions();
        services.AddScannerClient();
        services.AddSingleton(sp => new StationDatabase(Path.Combine(Options(sp).Storage.Path, "station.db")));
        services.AddSingleton(sp => new FileStore(Path.Combine(Options(sp).Storage.Path, "documents")));
        services.AddSingleton<IPageProcessor>(sp =>
            new PageProcessor(sp.GetRequiredService<FileStore>(), Options(sp).Processing.Languages));
        services.AddAkka("station", (akka, sp) => akka
            .ConfigureLoggers(logging =>
            {
                logging.ClearLoggers();
                logging.AddLoggerFactory();
            })
            .WithDocuments(sp)
            .WithRemovalReminders(Path.Combine(Options(sp).Storage.Path, "reminders.db"))
            .WithScanner(sp)
            .WithStationEvents()
            // Runs after all actors above were started, including the reminders.
            .AddStartup((_, registry) => registry.Get<DocumentsActor>().Tell(ResumeDocuments.Instance))
            // A sheet that is being scanned may need this long.
            .AddHocon("akka.coordinated-shutdown.phases.before-service-unbind.timeout = 50s", HoconAddMode.Prepend));
        services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(55));
        return services;
    }

    /// <summary>Document actors and the page stream that works for them.</summary>
    private static AkkaConfigurationBuilder WithDocuments(this AkkaConfigurationBuilder akka, IServiceProvider sp) =>
        akka.WithActors((system, registry) =>
        {
            var options = Options(sp);
            var database = sp.GetRequiredService<StationDatabase>();
            var files = sp.GetRequiredService<FileStore>();
            files.RemoveLeftovers(database.GetDocuments());

            var pages = Channel.CreateUnbounded<Page>();
            var services = new DocumentServices(database, files, sp.GetRequiredService<IPageProcessor>(), pages.Writer,
                new ReminderRemovalSchedule(system),
                options.Retention.Enabled ? TimeSpan.FromDays(options.Retention.Days) : null,
                Logger<DocumentActor>(sp));
            var documents = system.ActorOf(Props.Create(() => new DocumentsActor(services)), "documents");
            registry.Register<DocumentsActor>(documents);

            PageStream.Create(pages.Reader, services.Processor, options.Processing.Parallelism, Logger<PageProcessor>(sp),
                    sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping)
                .RunForeach(result => documents.Tell(result), system.Materializer());
        });

    public static AkkaConfigurationBuilder WithRemovalReminders(this AkkaConfigurationBuilder akka, string file) =>
        akka.WithLocalReminders(reminders => reminders
            .WithStorage(system => new SqliteReminderStorage(
                SqliteReminderStorageSettings.Create($"Data Source={file}", "reminders", true), system))
            .WithResolver(system => new TestShardRegionResolver(new Dictionary<string, IActorRef>
            {
                [ReminderRemovalSchedule.Region] = ActorRegistry.For(system).Get<DocumentsActor>()
            })));

    private static AkkaConfigurationBuilder WithScanner(this AkkaConfigurationBuilder akka, IServiceProvider sp) =>
        akka.WithActors((system, registry) =>
        {
            var options = Options(sp);
            var database = sp.GetRequiredService<StationDatabase>();
            var files = sp.GetRequiredService<FileStore>();
            var documents = registry.Get<DocumentsActor>();
            var intake = system.ActorOf(Props.Create(() => new IntakeActor(database, documents, options.Grouping.Time)), "intake");
            registry.Register<IntakeActor>(intake);

            var client = sp.GetRequiredService<IScannerClient>();
            var settings = new ScannerActorSettings(new ScanSettings(options.Scanner.Resolution, options.Scanner.ColorMode),
                options.Scanner.SettleTime, options.Storage.MinimumFreeMegabytes * 1024L * 1024, PollingTimes.Default);
            Func<long> freeBytes = files.FreeBytes;
            var scannerLogger = Logger<ScannerActor>(sp);
            var scanner = system.ActorOf(Props.Create(() =>
                new ScannerActor(client, database, freeBytes, settings, intake, scannerLogger)), "scanner");
            registry.Register<ScannerActor>(scanner);
            CoordinatedShutdown.Get(system).AddTask(CoordinatedShutdown.PhaseBeforeServiceUnbind, "finish-running-scan", async () =>
            {
                await scanner.Ask<Akka.Done>(StopScanning.Instance);
                return await intake.Ask<Akka.Done>(WaitUntilStored.Instance);
            });

            if (string.IsNullOrEmpty(options.Button.StationAddress)) return;
            var button = new ButtonSettings(IPAddress.Parse(options.Button.StationAddress), options.Button.Port,
                new Uri(options.Scanner.Address).Host);
            var buttonLogger = Logger<ButtonActor>(sp);
            system.ActorOf(Props.Create(() => new ButtonActor(button, scanner, buttonLogger)), "button");
        });

    private static StationOptions Options(IServiceProvider sp) => sp.GetRequiredService<IOptions<StationOptions>>().Value;

    private static ILogger Logger<T>(IServiceProvider sp) => sp.GetRequiredService<ILoggerFactory>().CreateLogger<T>();
}
