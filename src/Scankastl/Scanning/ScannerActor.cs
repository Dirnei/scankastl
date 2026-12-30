using Akka.Actor;
using Akka.Streams;
using Akka.Streams.Dsl;
using Scankastl.Documents;
using Scankastl.Storage;

namespace Scankastl.Scanning;

public enum ScannerMode
{
    Disconnected,
    /// <summary>Ready. The next sheet is scanned.</summary>
    Empty,
    Settling,
    Scanning,
    /// <summary>A sheet failed or is stuck. Nothing is scanned until the feeder was empty.</summary>
    Attention,
    /// <summary>A sheet is loaded that must not be scanned by itself, for example since before the station started.</summary>
    WaitingForEmpty
}

public enum ScanProblem
{
    None,
    Jam,
    UnknownState,
    /// <summary>The last sheet was not saved and must be inserted again.</summary>
    SheetFailed,
    StorageLow,
    UnsupportedSetting
}

/// <summary>Published on the event stream whenever it changes.</summary>
public sealed record StationStatus(ScannerMode Mode, bool Paused, ScanProblem Problem, string? Detail);

public sealed record SetPaused(bool Paused);

public sealed record ButtonPressed
{
    public static readonly ButtonPressed Instance = new();
}

public sealed record GetStationStatus
{
    public static readonly GetStationStatus Instance = new();
}

/// <summary>Asks for no further scans. Answered with Done once a running scan has ended.</summary>
public sealed record StopScanning
{
    public static readonly StopScanning Instance = new();
}

public sealed record ScannerActorSettings(
    ScanSettings Scan, TimeSpan SettleTime, long MinimumFreeBytes, PollingTimes Polling);

/// <summary>The only component that uses the scanner. Decides when a sheet is scanned.</summary>
public sealed class ScannerActor : ReceiveActor, IWithTimers
{
    private const string PausedSetting = "paused";

    // The status is up to a second old, so a press can arrive before the station knows about the sheet.
    private static readonly TimeSpan PressIsRememberedFor = TimeSpan.FromSeconds(3);

    private readonly IScannerClient _client;
    private readonly StationDatabase _database;
    private readonly Func<long> _freeBytes;
    private readonly ScannerActorSettings _settings;
    private readonly IActorRef _intake;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();

    private ScannerMode _mode = ScannerMode.Disconnected;
    private ScannerStatus? _lastSeen;
    private ScanProblem _problem;
    private string? _detail;
    private bool _paused;
    private DateTimeOffset _pressedAt = DateTimeOffset.MinValue;
    private ScannerCapabilities? _capabilities;
    private UniqueKillSwitch? _polling;
    private int _pollingRound;
    private StationStatus? _published;
    private object? _toldIntake;
    private IActorRef? _stopRequester;

    public ScannerActor(IScannerClient client, StationDatabase database, Func<long> freeBytes, ScannerActorSettings settings,
        IActorRef intake, ILogger logger)
    {
        (_client, _database, _freeBytes, _settings, _intake, _logger) = (client, database, freeBytes, settings, intake, logger);
        _paused = database.GetSetting(PausedSetting) == bool.TrueString;

        Receive<Polled>(polled =>
        {
            if (polled.Round != _pollingRound || _mode == ScannerMode.Scanning) return; // From before the last scan.
            OnSignal(polled.Signal);
        });
        Receive<Settled>(_ => TryScan());
        Receive<ScanSucceeded>(done =>
        {
            _intake.Tell(new SheetScanned(done.Front, done.Back));
            // That sheet is gone, so a loaded feeder from here on means a new one.
            _mode = ScannerMode.Empty;
            StartPolling();
            ConfirmStop();
        });
        Receive<ScanFailed>(failed =>
        {
            _logger.LogWarning(failed.Reason, "Scanning a sheet failed");
            SetProblem(failed.Reason is UnsupportedSettingException ? ScanProblem.UnsupportedSetting : ScanProblem.SheetFailed,
                failed.Reason.Message);
            _mode = ScannerMode.Attention;
            StartPolling();
            ConfirmStop();
        });
        Receive<SheetNotStored>(failed => SetProblem(ScanProblem.SheetFailed, failed.Reason));
        Receive<ButtonPressed>(_ =>
        {
            _pressedAt = Context.System.Scheduler.Now;
            if (_mode is ScannerMode.Settling or ScannerMode.WaitingForEmpty && _lastSeen is { Feeder: FeederState.Loaded, Idle: true })
                TryScan();
        });
        Receive<SetPaused>(command =>
        {
            _database.SetSetting(PausedSetting, command.Paused.ToString());
            _paused = command.Paused;
            if (_paused && _mode == ScannerMode.Settling)
            {
                Timers.Cancel(Settled.Instance);
                _mode = ScannerMode.WaitingForEmpty;
            }
            Sender.Tell(Akka.Done.Instance);
        });
        Receive<StopScanning>(_ =>
        {
            _stopRequester = Sender;
            if (_mode != ScannerMode.Scanning) ConfirmStop();
        });
        Receive<GetStationStatus>(_ => Sender.Tell(CurrentStatus()));
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart()
    {
        Context.System.EventStream.Subscribe(Self, typeof(SheetNotStored));
        StartPolling();
        Publish();
    }

    protected override void PostStop()
    {
        _polling?.Shutdown();
        _stopping.Cancel();
    }

    protected override bool AroundReceive(Receive receive, object message)
    {
        var handled = base.AroundReceive(receive, message);
        if (message is not GetStationStatus) Publish();
        return handled;
    }

    private void OnSignal(ScannerSignal signal)
    {
        if (signal is ScannerSignal.Seen { Status: var status })
        {
            _lastSeen = status;
            switch (status.Feeder)
            {
                case FeederState.Empty:
                    Timers.Cancel(Settled.Instance);
                    // A failed sheet must be inserted again, so that stays visible. Everything else is resolved.
                    if (_problem == ScanProblem.Jam) SetProblem(ScanProblem.SheetFailed, null);
                    else if (_problem != ScanProblem.SheetFailed) SetProblem(ScanProblem.None);
                    _mode = ScannerMode.Empty;
                    break;
                case FeederState.Loaded:
                    OnLoaded(status);
                    break;
                default:
                    Timers.Cancel(Settled.Instance);
                    SetProblem(status.Feeder == FeederState.Jam ? ScanProblem.Jam : ScanProblem.UnknownState);
                    _mode = ScannerMode.Attention;
                    break;
            }
            return;
        }

        Timers.Cancel(Settled.Instance);
        _logger.LogInformation("Lost the scanner: {Reason}", ((ScannerSignal.Lost)signal).Reason);
        _lastSeen = null;
        _capabilities = null;
        _mode = ScannerMode.Disconnected;
    }

    private void OnLoaded(ScannerStatus status)
    {
        if (_mode == ScannerMode.Attention) return;
        if (_mode == ScannerMode.Settling && status.Idle) return;

        var pressed = Context.System.Scheduler.Now - _pressedAt <= PressIsRememberedFor;
        if (_mode == ScannerMode.Empty && status.Idle && (!_paused || pressed))
        {
            _mode = ScannerMode.Settling;
            Timers.StartSingleTimer(Settled.Instance, Settled.Instance, _settings.SettleTime);
        }
        else
        {
            // Loaded since before the station was watching, while paused, or in use by another program.
            Timers.Cancel(Settled.Instance);
            _mode = ScannerMode.WaitingForEmpty;
        }
    }

    private void TryScan()
    {
        Timers.Cancel(Settled.Instance);
        if (_stopRequester is not null) return;
        _pressedAt = DateTimeOffset.MinValue;
        if (_freeBytes() < _settings.MinimumFreeBytes)
        {
            SetProblem(ScanProblem.StorageLow);
            _mode = ScannerMode.WaitingForEmpty;
            return;
        }

        SetProblem(ScanProblem.None);
        _mode = ScannerMode.Scanning;
        _polling?.Shutdown();
        ScanSheetAsync().PipeTo(Self, failure: reason => new ScanFailed(reason));
    }

    private async Task<object> ScanSheetAsync()
    {
        var ct = _stopping.Token;
        _capabilities ??= await _client.GetCapabilitiesAsync(ct);
        if (!_capabilities.Resolutions.Contains(_settings.Scan.Resolution))
            throw new UnsupportedSettingException($"Scanner:Resolution {_settings.Scan.Resolution}");
        if (!_capabilities.ColorModes.Contains(_settings.Scan.EsclColorMode))
            throw new UnsupportedSettingException($"Scanner:ColorMode {_settings.Scan.ColorMode}");

        var job = await _client.CreateJobAsync(_settings.Scan, ct);
        try
        {
            var front = await _client.GetNextDocumentAsync(job, ct) ?? throw new EsclException("The scanner sent no image.");
            var back = await _client.GetNextDocumentAsync(job, ct) ?? throw new EsclException("The scanner sent only one side.");
            // The job ends only when it is asked for a third side.
            if (await _client.GetNextDocumentAsync(job, ct) is not null)
                throw new EsclException("The scanner sent more than two sides.");
            return new ScanSucceeded(front, back);
        }
        catch
        {
            try
            {
                await _client.DeleteJobAsync(job, CancellationToken.None);
            }
            catch (EsclException e)
            {
                _logger.LogInformation(e, "Could not remove the failed scan job");
            }
            throw;
        }
    }

    private void StartPolling()
    {
        var self = Self;
        var round = ++_pollingRound;
        _polling = StatusStream.Create(_client, _settings.Polling)
            .ViaMaterialized(KillSwitches.Single<ScannerSignal>(), Keep.Right)
            .To(Sink.ForEach<ScannerSignal>(signal => self.Tell(new Polled(round, signal))))
            .Run(Context.Materializer());
    }

    private void ConfirmStop() => _stopRequester?.Tell(Akka.Done.Instance);

    private void SetProblem(ScanProblem problem, string? detail = null) => (_problem, _detail) = (problem, detail);

    private StationStatus CurrentStatus() => new(_mode, _paused, _problem, _detail);

    private void Publish()
    {
        object grouping = _mode switch
        {
            ScannerMode.Settling or ScannerMode.Scanning => SheetExpected.Instance,
            ScannerMode.Attention => SheetStuck.Instance,
            // While disconnected, a stuck sheet is still stuck.
            ScannerMode.Disconnected when _toldIntake is SheetStuck => SheetStuck.Instance,
            _ => FeederClear.Instance
        };
        if (!grouping.Equals(_toldIntake)) _intake.Tell(_toldIntake = grouping);

        var status = CurrentStatus();
        if (status == _published) return;
        _published = status;
        Context.System.EventStream.Publish(status);
    }

    private sealed record Polled(int Round, ScannerSignal Signal);

    private sealed record Settled
    {
        public static readonly Settled Instance = new();
    }

    private sealed record ScanSucceeded(byte[] Front, byte[] Back);

    private sealed record ScanFailed(Exception Reason);

    private sealed class UnsupportedSettingException(string setting)
        : Exception($"The scanner does not support this setting: {setting}");
}
