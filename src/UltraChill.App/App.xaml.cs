using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using UltraChill.Core.Networking;
using UltraChill.Core.Security;

namespace UltraChill.App;

public partial class App : System.Windows.Application
{
    private RemoteHostServer? _headlessServer;
    private DeviceIdentity? _headlessIdentity;

    public static bool IsRunningAsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--host-agent", StringComparer.OrdinalIgnoreCase))
        {
            StartHeadlessHostAgent();
            return;
        }

        // Single-file .NET executables can ignore embedded manifest elevation;
        // ensure Admin elevation programmatically so SendInput is never blocked by UIPI.
        if (!IsRunningAsAdministrator() && !e.Args.Contains("--no-elevate", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = string.Join(" ", e.Args.Select(a => $"\"{a}\"")),
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    Shutdown();
                    return;
                }
            }
            catch
            {
                // User declined UAC prompt; continue in standard mode with warning
            }
        }

        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }

    private void StartHeadlessHostAgent()
    {
        _headlessIdentity = DeviceIdentity.LoadOrCreate(ConfigStore.DefaultIdentityPath);
        var configStore = new ConfigStore();
        _headlessServer = new RemoteHostServer(_headlessIdentity, configStore);
        _headlessServer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _headlessServer?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _headlessIdentity?.Dispose();
        base.OnExit(e);
    }
}
