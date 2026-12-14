using System.Diagnostics;
using UltraChill.Core.Networking;
using UltraChill.Core.Security;

namespace UltraChill.Service;

public sealed class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private int? _agentPid;
    private uint? _agentSessionId;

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
        string serviceExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UltraChill.Service.exe");

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    uint activeSession = SessionLauncher.GetActiveConsoleSessionId();
                    if (_agentSessionId.HasValue && activeSession != 0xFFFFFFFF && _agentSessionId.Value != activeSession)
                    {
                        AuditLogger.Log("SVC", $"Console session changed ({_agentSessionId.Value} -> {activeSession}); respawning session-agent.");
                        KillTrackedAgent();
                    }

                    if (!IsAgentRunning() && activeSession != 0xFFFFFFFF)
                    {
                        if (File.Exists(serviceExe))
                        {
                            _agentPid = SessionLauncher.LaunchInActiveSession(serviceExe, "--session-agent");
                            if (_agentPid.HasValue)
                            {
                                _agentSessionId = activeSession;
                                _logger.LogInformation("Launched SYSTEM session-agent (PID {Pid}) in console session {SessionId}.", _agentPid.Value, activeSession);
                                AuditLogger.Log("SVC", $"Launched SYSTEM --session-agent (PID {_agentPid.Value}) in session {activeSession}.");
                            }
                        }
                        else
                        {
                            _logger.LogWarning("Service executable not found at {Path}", serviceExe);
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
        finally
        {
            KillTrackedAgent();
        }
    }

    private void KillTrackedAgent()
    {
        if (_agentPid.HasValue)
        {
            try
            {
                var p = Process.GetProcessById(_agentPid.Value);
                if (!p.HasExited)
                    p.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            _agentPid = null;
            _agentSessionId = null;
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
