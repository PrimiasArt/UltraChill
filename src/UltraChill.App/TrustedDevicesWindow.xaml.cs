using System.Windows;
using UltraChill.Core.Security;

namespace UltraChill.App;

public partial class TrustedDevicesWindow : Window
{
    private readonly ConfigStore _configStore;

    public TrustedDevicesWindow(ConfigStore configStore)
    {
        InitializeComponent();
        _configStore = configStore;
        RefreshList();
    }

    private void RefreshList()
    {
        _configStore.Reload();
        DevicesList.ItemsSource = null;
        DevicesList.ItemsSource = _configStore.Config.TrustedDevices;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        string b64 = PubKeyBox.Text.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(b64))
        {
            MessageBox.Show("Vui lòng nhập tên và Public Key Base64.", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            byte[] spki = Convert.FromBase64String(b64);
            _ = DeviceIdentity.DeriveDeviceId(spki);
            _configStore.AddOrUpdateTrustedDevice(name, spki);
            PubKeyBox.Clear();
            RefreshList();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Public Key không hợp lệ: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (DevicesList.SelectedItem is TrustedDevice selected)
        {
            _configStore.RemoveTrustedDevice(selected.DeviceId);
            RefreshList();
        }
    }
}
