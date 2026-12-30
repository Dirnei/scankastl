using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scankastl.Settings;

namespace Scankastl.Tests;

public class StationOptionsTests
{
    private static StationOptions Load(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?> { ["Scankastl:Scanner:Address"] = "https://192.168.1.50" };
        foreach (var (key, value) in settings) values["Scankastl:" + key] = value;
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return services.AddStationOptions().BuildServiceProvider().GetRequiredService<IOptions<StationOptions>>().Value;
    }

    [Fact]
    public void Defaults_match_the_specs()
    {
        var options = Load();

        Assert.Equal(300, options.Scanner.Resolution);
        Assert.Equal(ScanColorMode.Color, options.Scanner.ColorMode);
        Assert.Equal(TimeSpan.FromSeconds(20), options.Grouping.Time);
        Assert.Equal("deu+eng", options.Processing.Languages);
        Assert.True(options.Retention.Enabled);
        Assert.Equal(30, options.Retention.Days);
        Assert.Null(options.Button.StationAddress);
    }

    [Theory]
    [InlineData("Scanner:Address", "")]
    [InlineData("Scanner:Address", "192.168.1.50")]
    [InlineData("Scanner:Address", "http://192.168.1.50")]
    [InlineData("Scanner:Address", "https://192.168.1.50/eSCL")]
    [InlineData("Scanner:Resolution", "0")]
    [InlineData("Scanner:SettleTime", "00:00:04")]
    [InlineData("Scanner:SettleTime", "-00:00:01")]
    [InlineData("Grouping:Time", "00:00:00")]
    [InlineData("Storage:Path", " ")]
    [InlineData("Storage:MinimumFreeMegabytes", "-1")]
    [InlineData("Processing:Languages", "")]
    [InlineData("Processing:Languages", "deu --psm 1")]
    [InlineData("Processing:Parallelism", "0")]
    [InlineData("Retention:Days", "0")]
    [InlineData("Retention:Days", "-7")]
    [InlineData("Button:StationAddress", "station.local")]
    [InlineData("Button:StationAddress", "::1")]
    [InlineData("Button:Port", "70000")]
    [InlineData("Web:TrustedProxies:0", "ingress")]
    public void Invalid_value_names_the_setting(string key, string value)
    {
        var error = Assert.Throws<OptionsValidationException>(() => Load((key, value)));

        Assert.StartsWith("Scankastl:" + key.Replace(":0", ""), Assert.Single(error.Failures));
    }

    [Fact]
    public async Task Invalid_value_stops_startup()
    {
        await using var factory = new WebApplicationFactory<StationOptions>().WithWebHostBuilder(host => host
            .UseSetting("Scankastl:Scanner:Address", "https://192.168.1.50")
            .UseSetting("Scankastl:Retention:Days", "0"));

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("Retention:Days", error.Message);
    }
}
