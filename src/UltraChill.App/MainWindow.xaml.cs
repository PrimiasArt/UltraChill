using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using UltraChill.Core.Networking;
using UltraChill.Core.Security;
using UltraChill.Core.Updates;

namespace UltraChill.App;

public partial class MainWindow : Window
{
    private readonly DeviceIdentity _identity;
    private readonly ConfigStore _configStore;
    private readonly RemoteHostServer _hostServer;
    private bool _serviceRunning;

    public MainWindow()
    {
        InitializeComponent();

        _identity = DeviceIdentity.LoadOrCreate(ConfigStore.DefaultIdentityPath);
        _configStore = new ConfigStore();
        _hostServer = new RemoteHostServer(_identity, _configStore);
        _hostServer.ClientConnected += (_, e) => Dispatcher.BeginInvoke(() => AppendLog($"[+] Kết nối từ {e.Peer.DeviceName} ({e.Peer.DeviceId})"));
        _hostServer.ClientDisconnected += (_, e) => Dispatcher.BeginInvoke(() => AppendLog($"[-] Ngắt kết nối: {e.Peer.DeviceName}"));

        AuditLogger.EntryLogged += (_, line) => Dispatcher.BeginInvoke(() => AppendRawLogLine(line));
        foreach (string line in AuditLogger.ReadRecentEntries(40))
            AppendRawLogLine(line);

        LoadUiState();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        string priv = App.IsRunningAsAdministrator() ? "Admin" : "User - Hạn chế điều khiển";
        TitleVersionText.Text = $"UltraChill v{GitHubUpdater.GetCurrentVersion().ToString(3)} [{priv}]";

        if (string.IsNullOrEmpty(_configStore.Config.MasterPinHash))
        {
            var dlg = new PinDialog(
                "Thiết lập Master PIN bảo vệ",
                "Đặt Master PIN để bảo vệ chống tắt app trái phép và xác thực kết nối mới.")
            { Owner = this };

            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.EnteredPin))
            {
                _configStore.Config.MasterPinHash = PinProtector.HashPin(dlg.EnteredPin);
                _configStore.Save();
                AppendLog("Đã thiết lập Master PIN bảo vệ.");
            }
        }

        // If Windows Service is NOT running, start local host server automatically
        if (!_serviceRunning)
        {
            TryStartHostServer();
        }

        // Background check for GitHub updates
        await CheckForUpdatesAsync(silent: true);
    }

    private void LoadUiState()
    {
        DeviceIdBox.Text = string.IsNullOrWhiteSpace(_configStore.Config.CustomFixedId)
            ? _identity.DeviceId
            : $"{_configStore.Config.CustomFixedId} ({_identity.DeviceId})";
        FingerprintText.Text = $"Fingerprint: {_identity.Fingerprint}";

        IpListBox.ItemsSource = NetworkHelper.GetLocalAddresses()
            .Select(a => a.IsVpn ? $"[VPN] {a.IpAddress} ({a.InterfaceName})" : $"[LAN] {a.IpAddress} ({a.InterfaceName})")
            .ToList();

        AutoBlockCheck.IsChecked = _configStore.Config.AutoBlockInputOnConnect;
        AutoBlankCheck.IsChecked = _configStore.Config.AutoBlankScreenOnConnect;
        SavedPeersList.ItemsSource = _configStore.Config.SavedPeers.ToList();

        CheckServiceStatus();
    }

    private void CheckServiceStatus()
    {
        _serviceRunning = HostAgentMutex.IsAgentActive();
        if (_serviceRunning)
        {
            ServiceStatusText.Text = "Watchdog Service: Đang bảo vệ (Session-1 SYSTEM)";
            ServiceBadge.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(6, 78, 59));
            ToggleHostBtn.IsEnabled = false;
            ToggleHostBtn.Content = "Đang chạy qua Service";
            InstallServiceBtn.IsEnabled = true;
            InstallServiceBtn.Content = "Tắt Watchdog Service";
            InstallServiceBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 28, 28));
            AppendLog("Phát hiện UltraChill Host Agent (--host-agent) đang lắng nghe qua Windows Service.");
        }
        else
        {
            ServiceBadge.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
            ServiceStatusText.Text = App.IsRunningAsAdministrator()
                ? "Watchdog Service: Chưa bật (Chế độ Admin)"
                : "Watchdog Service: Chưa bật (Chế độ User - nên bật Admin/Service)";
            ToggleHostBtn.IsEnabled = true;
            InstallServiceBtn.IsEnabled = true;
            InstallServiceBtn.Content = "Bật Watchdog Service (SYSTEM)";
            InstallServiceBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(5, 150, 105));
        }
    }

    private void TryStartHostServer()
    {
        try
        {
            _hostServer.Start();
            ToggleHostBtn.Content = "Dừng Host";
            ToggleHostBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
        }
        catch (Exception ex)
        {
            AppendLog($"Không thể mở cổng {_configStore.Config.ListenPort}: {ex.Message}");
        }
    }

    private bool VerifyMasterPinIfConfigured(string actionDescription)
    {
        if (string.IsNullOrEmpty(_configStore.Config.MasterPinHash))
            return true;

        var dlg = new PinDialog("Yêu cầu Master PIN", actionDescription) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.EnteredPin is null)
            return false;

        if (!PinProtector.VerifyPin(dlg.EnteredPin, _configStore.Config.MasterPinHash))
        {
            MessageBox.Show("Master PIN không chính xác!", "Từ chối truy cập", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        return true;
    }

    private async void ToggleHost_Click(object sender, RoutedEventArgs e)
    {
        if (_hostServer.IsRunning)
        {
            if (!VerifyMasterPinIfConfigured("Nhập Master PIN để dừng Host nhận kết nối."))
                return;

            await _hostServer.StopAsync();
            ToggleHostBtn.Content = "Khởi động Host";
            ToggleHostBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
        }
        else
        {
            TryStartHostServer();
        }
    }

    private void SetPin_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyMasterPinIfConfigured("Nhập Master PIN hiện tại để đổi PIN mới."))
            return;

        var dlg = new PinDialog("Đặt Master PIN mới", "Nhập Master PIN mới (khuyến nghị >= 6 ký tự).") { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.EnteredPin))
        {
            _configStore.Config.MasterPinHash = PinProtector.HashPin(dlg.EnteredPin);
            _configStore.Save();
            AppendLog("Đã cập nhật Master PIN mới.");
        }
    }

    private void Whitelist_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyMasterPinIfConfigured("Nhập Master PIN để quản lý danh sách thiết bị tin cậy."))
            return;

        var win = new TrustedDevicesWindow(_configStore) { Owner = this };
        win.ShowDialog();
    }

    private void FixedCreds_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyMasterPinIfConfigured("Nhập Master PIN để gán ID & Mật khẩu cố định."))
            return;

        var dlg = new FixedCredentialsDialog(_configStore.Config.CustomFixedId) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _configStore.Config.CustomFixedId = string.IsNullOrWhiteSpace(dlg.FixedId) ? null : dlg.FixedId;
            if (!string.IsNullOrEmpty(dlg.FixedPassword))
            {
                _configStore.Config.FixedAccessPasswordHash = PinProtector.HashPin(dlg.FixedPassword);
            }
            _configStore.Save();
            LoadUiState();
            AuditLogger.Log("SYS", $"Updated Fixed ID='{_configStore.Config.CustomFixedId ?? "(default)"}' and Fixed Password.");
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", AuditLogger.LogDirectory) { UseShellExecute = true });
    }

    private async void InstallService_Click(object sender, RoutedEventArgs e)
    {
        if (!App.IsRunningAsAdministrator())
        {
            MessageBox.Show("Cần chạy UltraChill với quyền Administrator để quản lý Windows Service.", "Thiếu quyền Admin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_serviceRunning)
        {
            if (!VerifyMasterPinIfConfigured("Nhập Master PIN để dừng & gỡ Watchdog Service."))
                return;

            InstallServiceBtn.IsEnabled = false;
            InstallServiceBtn.Content = "Đang tắt Service...";
            string stopPs = @"
Stop-Service -Name 'UltraChillService' -Force -ErrorAction SilentlyContinue
sc.exe delete 'UltraChillService' | Out-Null
Get-CimInstance Win32_Process -Filter ""Name='UltraChill.Service.exe'"" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Get-CimInstance Win32_Process -Filter ""Name='UltraChill.App.exe'"" | Where-Object { $_.CommandLine -like '*--host-agent*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
";
            string stopPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ultrachill_stop_svc.ps1");
            System.IO.File.WriteAllText(stopPath, stopPs);
            using (var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{stopPath}\"") { CreateNoWindow = true, UseShellExecute = false }))
            {
                if (p is not null) await p.WaitForExitAsync();
            }
            await Task.Delay(1000);
            CheckServiceStatus();
            TryStartHostServer();
            return;
        }

        string serviceExe = System.IO.Path.Combine(AppContext.BaseDirectory, "UltraChill.Service.exe");
        if (!System.IO.File.Exists(serviceExe))
        {
            MessageBox.Show($"Không tìm thấy UltraChill.Service.exe tại:\n{serviceExe}", "Thiếu file Service", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            // Ensure current identity is saved in LocalMachine DPAPI scope before SYSTEM service reads it
            _identity.Save(ConfigStore.DefaultIdentityPath);

            InstallServiceBtn.IsEnabled = false;
            InstallServiceBtn.Content = "Đang cài Service...";

            await _hostServer.StopAsync();

            int port = _configStore.Config.ListenPort;
            string psScriptPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ultrachill_install_svc.ps1");
            string psContent = $@"
$ErrorActionPreference = 'Continue'
if (Get-Service -Name 'UltraChillService' -ErrorAction SilentlyContinue) {{
    Stop-Service -Name 'UltraChillService' -Force -ErrorAction SilentlyContinue
    sc.exe delete 'UltraChillService' | Out-Null
    Start-Sleep -Seconds 2
}}
$bin = '""' + '{serviceExe}' + '""'
sc.exe create UltraChillService binPath= $bin start= auto DisplayName= ""UltraChill Remote Desktop Watchdog"" | Out-Null
sc.exe failure UltraChillService reset= 0 actions= restart/1000/restart/1000/restart/1000 | Out-Null
New-NetFirewallRule -DisplayName 'UltraChill Remote Desktop ({port})' -Direction Inbound -Protocol TCP -LocalPort {port} -Action Allow -ErrorAction SilentlyContinue | Out-Null
Start-Service -Name 'UltraChillService'
";
            System.IO.File.WriteAllText(psScriptPath, psContent);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{psScriptPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc is not null)
                await proc.WaitForExitAsync();

            // Wait up to 5 seconds for --host-agent to acquire global mutex and bind port
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(500);
                if (HostAgentMutex.IsAgentActive())
                    break;
            }

            CheckServiceStatus();
            if (_serviceRunning)
            {
                MessageBox.Show("Đã cài đặt & khởi động UltraChillService (SYSTEM) thành công! Cổng kết nối đang mở dưới quyền SYSTEM.", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                TryStartHostServer();
                MessageBox.Show("Service chưa thể khởi chạy Agent nền — đã tự động bật lại Host trực tiếp trên App để đảm bảo không gián đoạn kết nối.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi cài đặt Service: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            CheckServiceStatus();
            TryStartHostServer();
        }
    }

    private void SecurityOption_Click(object sender, RoutedEventArgs e)
    {
        if (!VerifyMasterPinIfConfigured("Nhập Master PIN để thay đổi thiết lập bảo mật."))
        {
            AutoBlockCheck.IsChecked = _configStore.Config.AutoBlockInputOnConnect;
            AutoBlankCheck.IsChecked = _configStore.Config.AutoBlankScreenOnConnect;
            return;
        }

        _configStore.Config.AutoBlockInputOnConnect = AutoBlockCheck.IsChecked == true;
        _configStore.Config.AutoBlankScreenOnConnect = AutoBlankCheck.IsChecked == true;
        _configStore.Save();
    }

    private void CopyPublicKey_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_identity.PublicKeyBase64);
        AppendLog("Đã copy Public Key vào Clipboard.");
    }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(silent: false);
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        UpdateBtn.IsEnabled = false;
        if (!silent)
            UpdateBtn.Content = "Đang kiểm tra...";

        try
        {
            var result = await GitHubUpdater.CheckForUpdateAsync();
            if (result.IsUpdateAvailable && result.LatestVersion is not null)
            {
                UpdateBtn.Content = $"Có bản mới v{result.LatestVersion.ToString(3)}!";
                UpdateBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                AppendLog($"Phát hiện phiên bản mới trên GitHub: v{result.LatestVersion.ToString(3)} (hiện tại: v{result.CurrentVersion.ToString(3)}).");

                if (!silent)
                {
                    var answer = MessageBox.Show(
                        $"Đã có phiên bản mới: v{result.LatestVersion.ToString(3)} (hiện tại: v{result.CurrentVersion.ToString(3)})\n\n" +
                        $"{result.ReleaseNotes}\n\nBạn có muốn tải và tự động cập nhật ngay không?",
                        "Cập nhật UltraChill",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (answer == MessageBoxResult.Yes)
                    {
                        if (!string.IsNullOrEmpty(result.DownloadUrl))
                        {
                            var progress = new Progress<double>(p =>
                                Dispatcher.BeginInvoke(() => UpdateBtn.Content = $"Đang tải {(int)(p * 100)}%..."));
                            await GitHubUpdater.DownloadAndApplyUpdateAsync(result, progress);
                            await _hostServer.DisposeAsync();
                            Application.Current.Shutdown();
                            return;
                        }
                        else if (!string.IsNullOrEmpty(result.HtmlUrl))
                        {
                            Process.Start(new ProcessStartInfo(result.HtmlUrl) { UseShellExecute = true });
                        }
                    }
                }
            }
            else
            {
                UpdateBtn.Content = "Kiểm tra Update";
                if (!silent)
                {
                    MessageBox.Show(
                        $"Bạn đang sử dụng phiên bản mới nhất (v{result.CurrentVersion.ToString(3)}).",
                        "Không có bản cập nhật mới",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
        }
        catch (Exception ex)
        {
            UpdateBtn.Content = "Kiểm tra Update";
            if (!silent)
                MessageBox.Show($"Không thể kiểm tra cập nhật từ GitHub: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            UpdateBtn.IsEnabled = true;
        }
    }

    private void SavedPeersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SavedPeersList.SelectedItem is SavedPeer peer)
        {
            TargetHostBox.Text = peer.Host;
            TargetPortBox.Text = peer.Port.ToString();
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        string host = TargetHostBox.Text.Trim();
        if (!int.TryParse(TargetPortBox.Text.Trim(), out int port) || port <= 0 || port > 65535)
        {
            MessageBox.Show("Port không hợp lệ.", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConnectBtn.IsEnabled = false;
        ConnectBtn.Content = "Đang bắt tay E2EE...";

        var session = new RemoteClientSession(_identity);
        try
        {
            var saved = _configStore.Config.SavedPeers
                .FirstOrDefault(p => string.Equals(p.Host, host, StringComparison.OrdinalIgnoreCase) && p.Port == port);

            await session.ConnectAsync(
                host,
                port,
                saved?.ExpectedPublicKeyBase64,
                () => Dispatcher.InvokeAsync(() =>
                {
                    var dlg = new PinDialog("Xác thực máy từ xa", $"Máy {host} yêu cầu nhập Master PIN để điều khiển.") { Owner = this };
                    return dlg.ShowDialog() == true ? dlg.EnteredPin : null;
                }).Task);

            if (session.RemotePeer is not null)
            {
                _configStore.Config.SavedPeers.RemoveAll(p => p.Host == host && p.Port == port);
                _configStore.Config.SavedPeers.Insert(0, new SavedPeer
                {
                    Name = session.RemotePeer.DeviceName,
                    Host = host,
                    Port = port,
                    ExpectedDeviceId = session.RemotePeer.DeviceId,
                    ExpectedPublicKeyBase64 = session.RemotePeer.PublicKeyBase64,
                    LastConnectedUtc = DateTime.UtcNow
                });
                _configStore.Save();
                SavedPeersList.ItemsSource = _configStore.Config.SavedPeers.ToList();
            }

            var viewer = new ViewerWindow(session);
            viewer.Show();
        }
        catch (Exception ex)
        {
            await session.DisposeAsync();
            MessageBox.Show($"Kết nối thất bại: {ex.Message}", "Lỗi kết nối", MessageBoxButton.OK, MessageBoxImage.Error);
            AppendLog($"Kết nối tới {host}:{port} thất bại: {ex.Message}");
        }
        finally
        {
            ConnectBtn.IsEnabled = true;
            ConnectBtn.Content = "Kết nối điều khiển (E2EE)";
        }
    }

    private void AppendLog(string msg)
    {
        AppendRawLogLine($"[{DateTime.Now:HH:mm:ss}] {msg}");
    }

    private void AppendRawLogLine(string line)
    {
        LogList.Items.Add(line);
        if (LogList.Items.Count > 200)
            LogList.Items.RemoveAt(0);
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_hostServer.IsRunning && !string.IsNullOrEmpty(_configStore.Config.MasterPinHash))
        {
            if (!VerifyMasterPinIfConfigured("Nhập Master PIN để thoát UltraChill (chống tắt trái phép)."))
            {
                e.Cancel = true;
                return;
            }
        }

        await _hostServer.DisposeAsync();
        _identity.Dispose();
        base.OnClosing(e);
        Application.Current.Shutdown();
    }
}
