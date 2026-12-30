using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Scankastl.Settings;

public enum ScanColorMode
{
    Color,
    Grayscale
}

public sealed class StationOptions
{
    public const string Section = "Scankastl";

    public ScannerOptions Scanner { get; set; } = new();
    public GroupingOptions Grouping { get; set; } = new();
    public StorageOptions Storage { get; set; } = new();
    public ProcessingOptions Processing { get; set; } = new();
    public RetentionOptions Retention { get; set; } = new();
    public ButtonOptions Button { get; set; } = new();
    public WebOptions Web { get; set; } = new();
}

public sealed class ScannerOptions
{
    /// <summary>For example <c>https://192.168.1.50</c>. Plain HTTP is only accepted for loopback, see the validator.</summary>
    public string Address { get; set; } = "";
    public int Resolution { get; set; } = 300;
    public ScanColorMode ColorMode { get; set; } = ScanColorMode.Color;
    public TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(1);
}

public sealed class GroupingOptions
{
    public TimeSpan Time { get; set; } = TimeSpan.FromSeconds(20);
}

public sealed class StorageOptions
{
    public string Path { get; set; } = "/data";
    public int MinimumFreeMegabytes { get; set; } = 500;
}

public sealed class ProcessingOptions
{
    /// <summary>Tesseract language codes joined with "+".</summary>
    public string Languages { get; set; } = "deu+eng";
    public int Parallelism { get; set; } = 1;
}

public sealed class RetentionOptions
{
    public bool Enabled { get; set; } = true;
    public int Days { get; set; } = 30;
}

public sealed class ButtonOptions
{
    /// <summary>IPv4 address at which the scanner reaches this station. Empty turns the button off.</summary>
    public string? StationAddress { get; set; }
    public int Port { get; set; } = 54925;
}

public sealed class WebOptions
{
    /// <summary>
    /// Networks of reverse proxies, for example 10.42.0.0/16. Only needed for a proxy that replaces the Host header and
    /// passes the original in X-Forwarded-Host.
    /// </summary>
    public string[] TrustedProxies { get; set; } = [];
}

public sealed partial class StationOptionsValidator : IValidateOptions<StationOptions>
{
    // The scan must start within 5 seconds of insertion, which includes polling and the scanner's own start-up.
    private static readonly TimeSpan MaxSettleTime = TimeSpan.FromSeconds(3);

    public ValidateOptionsResult Validate(string? name, StationOptions o)
    {
        var errors = new List<string>();
        void Check(bool ok, string setting, string problem)
        {
            if (!ok) errors.Add($"{StationOptions.Section}:{setting} {problem}");
        }

        // Over plain HTTP the DS-940DW reports a fixed, wrong feeder state, so a scan would never start.
        var validAddress = Uri.TryCreate(o.Scanner.Address, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            && uri.PathAndQuery == "/";
        Check(validAddress, "Scanner:Address", "must be the scanner's address, for example https://192.168.1.50.");
        Check(o.Scanner.Resolution > 0, "Scanner:Resolution", "must be greater than zero.");
        Check(Enum.IsDefined(o.Scanner.ColorMode), "Scanner:ColorMode", "must be Color or Grayscale.");
        Check(o.Scanner.SettleTime >= TimeSpan.Zero && o.Scanner.SettleTime <= MaxSettleTime,
            "Scanner:SettleTime", "must be between 0 and 3 seconds.");
        Check(o.Grouping.Time > TimeSpan.Zero && o.Grouping.Time <= TimeSpan.FromHours(1),
            "Grouping:Time", "must be greater than zero and at most one hour.");
        Check(!string.IsNullOrWhiteSpace(o.Storage.Path), "Storage:Path", "must not be empty.");
        Check(o.Storage.MinimumFreeMegabytes >= 0, "Storage:MinimumFreeMegabytes", "must not be negative.");
        Check(LanguageList().IsMatch(o.Processing.Languages ?? ""), "Processing:Languages",
            "must be Tesseract language codes joined with \"+\", for example deu+eng.");
        Check(o.Processing.Parallelism is >= 1 and <= 16, "Processing:Parallelism", "must be between 1 and 16.");
        Check(o.Retention.Days is >= 1 and <= 36500, "Retention:Days",
            "must be between 1 and 36500. Set Retention:Enabled to false to turn automatic removal off.");
        Check(string.IsNullOrEmpty(o.Button.StationAddress)
                || (IPAddress.TryParse(o.Button.StationAddress, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork),
            "Button:StationAddress", "must be an IPv4 address, or empty to turn the button off.");
        Check(o.Button.Port is >= 1 and <= 65535, "Button:Port", "must be between 1 and 65535.");

        Check(o.Web.TrustedProxies.All(p => IPNetwork.TryParse(p, out _)), "Web:TrustedProxies",
            "must be networks, for example 10.42.0.0/16.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    [GeneratedRegex(@"^[A-Za-z_]+(\+[A-Za-z_]+)*\z")]
    private static partial Regex LanguageList();
}

public static class StationOptionsExtensions
{
    public static IServiceCollection AddStationOptions(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<StationOptions>, StationOptionsValidator>();
        services.AddOptions<StationOptions>().BindConfiguration(StationOptions.Section).ValidateOnStart();
        return services;
    }
}
