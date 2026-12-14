using System.Diagnostics;
using UltraChill.Core.Networking;
using UltraChill.Core.Security;

namespace UltraChill.Service;

public sealed class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private int? _agentPid;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Environment.UserInteractive)
        {
            await RunInteractiveHostAsync(stoppingToken);
            return;
        }

        _logger.LogInformation("UltraChill Service Watchdog started in Session 0.");
        AuditLogger.Log("SVC", "UltraChillService Watchdog started in Session 0.");
        string agentExe = ResolveAgentExePath();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!IsAgentRunning())
                {
                    if (File.Exists(agentExe))
                    {
                        _agentPid = SessionLauncher.LaunchInActiveSession(agentExe, "--host-agent");
                        if (_agentPid.HasValue)
                        {
                            _logger.LogInformation("Launched UltraChill host agent (PID {Pid}) in active console session.", _agentPid.Value);
                            AuditLogger.Log("SVC", $"Launched UltraChill --host-agent (PID {_agentPid.Value}) in active session.");
                        }
                    }
                    else
                    {
                        _logger.LogWarning("Host agent executable not found at {Path}", agentExe);
                        AuditLogger.Log("SVC", $"Host agent executable not found at {agentExe}");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Watchdog loop error");
            }

            await Task.Delay(1500, stoppingToken);
        }
    }

    private bool IsAgentRunning()
    {
        if (_agentPid.HasValue)
        {
            try
            {
                var p = Process.GetProcessById(_agentPid.Value);
                if (!p.HasExited)
                    return true;
            }
            catch
            {
                _agentPid = null;
            }
        }

        return HostAgentMutex.IsAgentActive();
    }

    private static string ResolveAgentExePath()
    {
        string baseDir = AppContext.BaseDirectory;
        string sameDir = Path.Combine(baseDir, "UltraChill.App.exe");
        if (File.Exists(sameDir))
            return sameDir;

        // Fallback for dev layout
        string devPath = Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\UltraChill.App\bin\Debug\net8.0-windows\UltraChill.App.exe"));
        return devPath;
    }

    private async Task RunInteractiveHostAsync(CancellationToken ct)
    {
        using var identity = DeviceIdentity.LoadOrCreate(ConfigStore.DefaultIdentityPath);
        var configStore = new ConfigStore();
        await using var server = new RemoteHostServer(identity, configStore);
        server.LogMessage += (_, msg) => _logger.LogInformation("[Host] {Message}", msg);
        server.Start();

        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
        }

        await server.StopAsync();
    }
}
