using BoltWebControl;

var builder = WebApplication.CreateBuilder(args);

// Platform-specifieke instellingen laden (appsettings.Linux.json / appsettings.Windows.json / appsettings.OSX.json)
// Overschrijven de waarden uit appsettings.json, zodat bijv. SerialPort platform-correct is.
var platform = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
    System.Runtime.InteropServices.OSPlatform.Linux)   ? "Linux"   :
    System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
    System.Runtime.InteropServices.OSPlatform.OSX)     ? "OSX"     : "Windows";

builder.Configuration
    .AddJsonFile($"appsettings.{platform}.json", optional: true, reloadOnChange: false);

ProgramBootstrap.ConfigureServices(builder);

var app = builder.Build();
ProgramBootstrap.ConfigurePipeline(app);

app.Run();
