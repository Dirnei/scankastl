using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Scankastl;
using Scankastl.Settings;
using Scankastl.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddStation();
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<StationOptions>>((forwarded, station) =>
{
    forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto;
    foreach (var network in station.Value.Web.TrustedProxies) forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseSameOriginCheck();
app.UsePage();
app.MapStationApi();
app.Run();
