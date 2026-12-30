using ScanStation.Settings;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddStationOptions();

var app = builder.Build();
app.Run();
