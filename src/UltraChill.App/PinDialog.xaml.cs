using System.Windows;
using System.Windows.Input;

namespace UltraChill.App;

public partial class PinDialog : Window
{
    public string? EnteredPin { get; private set; }

    public PinDialog(string header, string subtitle)
    {
        InitializeComponent();
        HeaderText.Text = header;
        SubtitleText.Text = subtitle;
        Loaded += (_, _) => PinBox.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        EnteredPin = PinBox.Password;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void PinBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_Click(sender, e);
        }
    }
}
