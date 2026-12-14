using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using UltraChill.Core.Networking;
using UltraChill.Core.Protocol;
using MouseAction = UltraChill.Core.Protocol.MouseAction;

namespace UltraChill.App;

public partial class ViewerWindow : Window
{
    private readonly RemoteClientSession _session;
    private readonly DispatcherTimer _pingTimer;
    private bool _isClosing;
    private long _lastMouseMoveTicks;

    public ViewerWindow(RemoteClientSession session)
    {
        InitializeComponent();
        _session = session;

        var peer = _session.RemotePeer;
        Title = $"UltraChill Viewer — {peer?.DeviceName ?? "Remote"} ({peer?.DeviceId ?? ""})";
        StatusText.Text = $"AES-256-GCM E2EE · {peer?.DeviceName} ({peer?.DeviceId})";

        _session.FrameReceived += OnFrameReceived;
        _session.LatencyMeasured += OnLatencyMeasured;
        _session.Disconnected += OnDisconnected;

        _pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _pingTimer.Tick += async (_, _) => await _session.SendPingAsync();
        _pingTimer.Start();

        Closed += async (_, _) =>
        {
            _isClosing = true;
            _pingTimer.Stop();
            await _session.DisposeAsync();
        };
    }

    private void OnFrameReceived(object? sender, (int Width, int Height, byte[] JpegBytes) frame)
    {
        try
        {
            using var ms = new MemoryStream(frame.JpegBytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosing)
                    RemoteScreenImage.Source = bmp;
            });
        }
        catch
        {
        }
    }

    private void OnLatencyMeasured(object? sender, long rttMs)
    {
        Dispatcher.BeginInvoke(() => LatencyText.Text = $"RTT: {rttMs} ms");
    }

    private void OnDisconnected(object? sender, string reason)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing) return;
            MessageBox.Show($"Phiên điều khiển đã kết thúc: {reason}", "Ngắt kết nối", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        });
    }

    private (double NormX, double NormY)? GetNormalizedPosition(MouseEventArgs e)
    {
        if (RemoteScreenImage.Source is not BitmapSource src)
            return null;

        double actualW = RemoteScreenImage.ActualWidth;
        double actualH = RemoteScreenImage.ActualHeight;
        if (actualW <= 0 || actualH <= 0)
            return null;

        Point p = e.GetPosition(RemoteScreenImage);
        double nx = Math.Clamp(p.X / actualW, 0.0, 1.0);
        double ny = Math.Clamp(p.Y / actualH, 0.0, 1.0);
        return (nx, ny);
    }

    private async void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        long now = DateTime.UtcNow.Ticks;
        if (now - _lastMouseMoveTicks < TimeSpan.TicksPerMillisecond * 16)
            return;
        _lastMouseMoveTicks = now;

        var pos = GetNormalizedPosition(e);
        if (pos is null) return;
        await _session.SendMouseAsync(new MouseInputPayload(MouseAction.Move, pos.Value.NormX, pos.Value.NormY, 0));
    }

    private async void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ViewportGrid.Focus();
        var pos = GetNormalizedPosition(e);
        if (pos is null) return;

        MouseAction action = e.ChangedButton switch
        {
            MouseButton.Left => MouseAction.LeftDown,
            MouseButton.Right => MouseAction.RightDown,
            MouseButton.Middle => MouseAction.MiddleDown,
            _ => MouseAction.Move
        };

        if (action != MouseAction.Move)
            await _session.SendMouseAsync(new MouseInputPayload(action, pos.Value.NormX, pos.Value.NormY, 0));
    }

    private async void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var pos = GetNormalizedPosition(e);
        if (pos is null) return;

        MouseAction action = e.ChangedButton switch
        {
            MouseButton.Left => MouseAction.LeftUp,
            MouseButton.Right => MouseAction.RightUp,
            MouseButton.Middle => MouseAction.MiddleUp,
            _ => MouseAction.Move
        };

        if (action != MouseAction.Move)
            await _session.SendMouseAsync(new MouseInputPayload(action, pos.Value.NormX, pos.Value.NormY, 0));
    }

    private async void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pos = GetNormalizedPosition(e);
        if (pos is null) return;
        await _session.SendMouseAsync(new MouseInputPayload(MouseAction.Wheel, pos.Value.NormX, pos.Value.NormY, e.Delta));
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat) return;
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ushort vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        bool ext = IsExtendedKey(key);
        await _session.SendKeyAsync(new KeyInputPayload(vk, 0, false, ext));
    }

    private async void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ushort vk = (ushort)KeyInterop.VirtualKeyFromKey(key);
        bool ext = IsExtendedKey(key);
        await _session.SendKeyAsync(new KeyInputPayload(vk, 0, true, ext));
    }

    private static bool IsExtendedKey(Key key) => key is
        Key.Left or Key.Right or Key.Up or Key.Down or
        Key.Insert or Key.Delete or Key.Home or Key.End or
        Key.PageUp or Key.PageDown or Key.RightCtrl or Key.RightAlt or
        Key.LWin or Key.RWin or Key.Apps or Key.Divide;

    private async void BlockInputBtn_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = BlockInputBtn.IsChecked == true;
        BlockInputBtn.Background = enabled
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
        await _session.SetRemoteBlockInputAsync(enabled);
    }

    private async void BlankScreenBtn_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = BlankScreenBtn.IsChecked == true;
        BlankScreenBtn.Background = enabled
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(124, 58, 237))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
        await _session.SetRemoteBlankScreenAsync(enabled);
    }

    private async void CtrlAltDel_Click(object sender, RoutedEventArgs e)
    {
        await _session.SendSpecialKeyAsync(SpecialKeyType.CtrlAltDel);
    }

    private async void Clipboard_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            await _session.SendClipboardAsync(Clipboard.GetText());
            MessageBox.Show("Đã gửi nội dung Clipboard sang máy từ xa.", "Clipboard", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void SendFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Chọn file để gửi sang máy từ xa" };
        if (dlg.ShowDialog() == true)
        {
            bool ok = await _session.SendFileAsync(dlg.FileName);
            MessageBox.Show(
                ok ? "Đã gửi file thành công (lưu tại Downloads\\UltraChill)." : "Máy từ xa từ chối nhận file.",
                "Gửi File",
                MessageBoxButton.OK,
                ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private async void QualityBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_session is null || !_session.IsConnected) return;
        if (QualityBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int q))
        {
            await _session.SetQualityAsync(q);
        }
    }

    private void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
