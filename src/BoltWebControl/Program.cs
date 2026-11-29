using BoltWebControl;

var builder = WebApplication.CreateBuilder(args);

ProgramBootstrap.ConfigureServices(builder);

var app = builder.Build();
ProgramBootstrap.ConfigurePipeline(app);

app.Run();
