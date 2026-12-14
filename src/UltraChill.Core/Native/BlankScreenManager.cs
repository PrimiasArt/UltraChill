using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UltraChill.Core.Native;

/// <summary>
/// Displays a topmost full-screen privacy curtain over all monitors on the remote machine
/// so local bystanders cannot view the active remote session.
/// </summary>
public sealed class BlankScreenManager : IDisposable
{
    private Thread? _uiThread;
    private Form? _curtainForm;
    private volatile bool _isBlanked;
    private readonly ManualResetEventSlim _ready = new(false);

    public bool IsBlanked => _isBlanked;

    public void SetBlankScreen(bool enable)
    {
        if (enable == _isBlanked)
            return;

        if (enable)
            ShowCurtain();
        else
            HideCurtain();
    }

    private void ShowCurtain()
    {
        if (_isBlanked) return;
        _ready.Reset();

        _uiThread = new Thread(() =>
        {
            var bounds = SystemInformation.VirtualScreen;
            _curtainForm = new CurtainForm
            {
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Black,
                TopMost = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Location = bounds.Location,
                Size = bounds.Size,
                Opacity = 1.0
            };

            var label = new Label
            {
                Text = "UltraChill — Protected Remote Session Active",
                ForeColor = Color.FromArgb(60, 60, 60),
                Font = new Font("Segoe UI", 14f, FontStyle.Regular),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            _curtainForm.Controls.Add(label);
            _curtainForm.Load += (_, _) =>
            {
                // Make the layered window opaque on physical display while click-through and excluded from capture
                SetLayeredWindowAttributes(_curtainForm.Handle, 0, 255, LWA_ALPHA);
                SetWindowDisplayAffinity(_curtainForm.Handle, WDA_EXCLUDEFROMCAPTURE);
                label.Location = new Point(
                    (_curtainForm.Width - label.Width) / 2,
                    (_curtainForm.Height - label.Height) / 2);
                _ready.Set();
            };

            Application.Run(_curtainForm);
        });

        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.IsBackground = true;
        _uiThread.Name = "UltraChill-BlankScreen";
        _uiThread.Start();

        _ready.Wait(TimeSpan.FromSeconds(3));
        _isBlanked = true;
    }

    private void HideCurtain()
    {
        if (!_isBlanked) return;
        _isBlanked = false;

        try
        {
            if (_curtainForm is { IsDisposed: false })
            {
                _curtainForm.Invoke(() => _curtainForm.Close());
            }
        }
        catch
        {
            // Form already closed
        }

        _uiThread?.Join(TimeSpan.FromSeconds(2));
        _curtainForm = null;
        _uiThread = null;
    }

    public void Dispose()
    {
        HideCurtain();
        _ready.Dispose();
    }

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const uint LWA_ALPHA = 0x00000002;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private sealed class CurtainForm : Form
    {
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
}
