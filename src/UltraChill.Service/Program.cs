using UltraChill.Core.Networking;
using UltraChill.Core.Security;
using UltraChill.Service;

if (args.Contains("--session-agent", StringComparer.OrdinalIgnoreCase))
{
    await RunSessionAgentAsync();
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "UltraChillService";
});
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();

static async Task RunSessionAgentAsync()
{
    using var agentMutex = HostAgentMutex.Acquire();
    if (agentMutex is null)
        return;

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();

    try
    {
        using var identity = DeviceIdentity.LoadOrCreate(ConfigStore.DefaultIdentityPath);
        var configStore = new ConfigStore();
        await using var server = new RemoteHostServer(identity, configStore);
        server.Start();
        AuditLogger.Log("SVC", $"SYSTEM --session-agent listening on port {configStore.Config.ListenPort} (Device ID: {identity.DeviceId}).");

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }

        await server.StopAsync();
    }
    catch (Exception ex)
    {
        AuditLogger.Log("SVC", $"SYSTEM --session-agent fatal error: {ex.Message}");
    }
    finally
    {
        try { agentMutex.ReleaseMutex(); } catch { }
    }
}
