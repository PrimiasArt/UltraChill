using System.Windows;
using UltraChill.Core.Networking;
using UltraChill.Core.Security;

namespace UltraChill.App;

public partial class App : System.Windows.Application
{
    private RemoteHostServer? _headlessServer;
    private DeviceIdentity? _headlessIdentity;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--host-agent", StringComparer.OrdinalIgnoreCase))
        {
            StartHeadlessHostAgent();
            return;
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
