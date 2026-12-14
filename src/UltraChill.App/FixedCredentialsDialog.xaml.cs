using System.Windows;

namespace UltraChill.App;

public partial class FixedCredentialsDialog : Window
{
    public string? FixedId { get; private set; }
    public string? FixedPassword { get; private set; }

    public FixedCredentialsDialog(string? currentFixedId)
    {
        InitializeComponent();
        FixedIdBox.Text = currentFixedId ?? string.Empty;
        Loaded += (_, _) => FixedIdBox.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        FixedId = FixedIdBox.Text.Trim();
        FixedPassword = FixedPassBox.Password;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
