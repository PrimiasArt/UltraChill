using UltraChill.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "UltraChillService";
});
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
