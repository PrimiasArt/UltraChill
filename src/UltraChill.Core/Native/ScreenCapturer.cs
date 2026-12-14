using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UltraChill.Core.Native;

/// <summary>
/// Captures the active Windows desktop (including UAC/Winlogon when running with appropriate privileges)
/// and encodes frames as JPEG with idle-frame deduplication.
/// </summary>
public sealed class ScreenCapturer : IDisposable
{
    private readonly ImageCodecInfo _jpegCodec;
    private byte[]? _lastFrameHash;

    public ScreenCapturer()
    {
        _jpegCodec = ImageCodecInfo.GetImageEncoders()
            .First(c => c.FormatID == ImageFormat.Jpeg.Guid);
    }

    public (int Width, int Height, byte[] JpegBytes)? CaptureFrame(int quality = 70, bool forceFull = false)
    {
        DesktopHelper.SwitchToInputDesktop();

        Rectangle bounds = SystemInformation.VirtualScreen;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            DrawCursor(g, bounds.Left, bounds.Top);
        }

        using var ms = new MemoryStream();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, Math.Clamp(quality, 15, 95));
        bmp.Save(ms, _jpegCodec, encoderParams);

        byte[] jpeg = ms.ToArray();
        byte[] hash = SHA256.HashData(jpeg);

        if (!forceFull && _lastFrameHash is not null && hash.AsSpan().SequenceEqual(_lastFrameHash))
        {
            return null; // Screen unchanged
        }

        _lastFrameHash = hash;
        return (bounds.Width, bounds.Height, jpeg);
    }

    public void ResetCache() => _lastFrameHash = null;

    private static void DrawCursor(Graphics g, int offsetX, int offsetY)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return;

        if (GetIconInfo(ci.hCursor, out ICONINFO ii))
        {
            try
            {
                int x = ci.ptScreenPos.X - offsetX - ii.xHotspot;
                int y = ci.ptScreenPos.Y - offsetY - ii.yHotspot;
                IntPtr hdc = g.GetHdc();
                try
                {
                    DrawIconEx(hdc, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            finally
            {
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            }
        }
    }

    public void Dispose()
    {
        _lastFrameHash = null;
    }

    private const int CURSOR_SHOWING = 0x00000001;
    private const int DI_NORMAL = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyHeight, int istepIfAniCur, IntPtr hbrFlickerFreeDraw, int diFlags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}

internal static class DesktopHelper
{
    // Full desktop access mask including DESKTOP_JOURNALPLAYBACK (0x0020),
    // which is strictly required by win32k for SendInput() to succeed.
    private const uint DESKTOP_ALL_ACCESS =
        0x0001 | // DESKTOP_READOBJECTS
        0x0002 | // DESKTOP_CREATEWINDOW
        0x0004 | // DESKTOP_CREATEMENU
        0x0008 | // DESKTOP_HOOKCONTROL
        0x0010 | // DESKTOP_JOURNALRECORD
        0x0020 | // DESKTOP_JOURNALPLAYBACK
        0x0040 | // DESKTOP_ENUMERATE
        0x0080 | // DESKTOP_WRITEOBJECTS
        0x0100;  // DESKTOP_SWITCHDESKTOP

    private const int UOI_NAME = 2;

    public static void SwitchToInputDesktop()
    {
        IntPtr hInput = OpenInputDesktop(0, false, DESKTOP_ALL_ACCESS);
        if (hInput == IntPtr.Zero)
            return;

        try
        {
            IntPtr hCurrent = GetThreadDesktop(GetCurrentThreadId());
            string inputName = GetDesktopName(hInput);
            string currentName = GetDesktopName(hCurrent);

            // Only switch thread desktop when the active desktop actually changed (e.g. Default <-> Winlogon)
            if (!string.IsNullOrEmpty(inputName) &&
                !string.Equals(inputName, currentName, StringComparison.OrdinalIgnoreCase))
            {
                SetThreadDesktop(hInput);
            }
        }
        finally
        {
            CloseDesktop(hInput);
        }
    }

    private static string GetDesktopName(IntPtr hDesktop)
    {
        if (hDesktop == IntPtr.Zero)
            return string.Empty;

        IntPtr buf = Marshal.AllocHGlobal(256);
        try
        {
            if (GetUserObjectInformationW(hDesktop, UOI_NAME, buf, 256, out _))
            {
                return Marshal.PtrToStringUni(buf) ?? string.Empty;
            }
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetUserObjectInformationW(
        IntPtr hObj,
        int nIndex,
        IntPtr pvInfo,
        uint nLength,
        out uint lpnLengthNeeded);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);
}
