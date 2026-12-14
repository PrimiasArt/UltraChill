using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UltraChill.Core.Native;

/// <summary>
/// Captures the active Windows desktop (including UAC and Winlogon Lock Screen when running as SYSTEM)
/// using direct Win32 GDI BitBlt on a windowless thread so SetThreadDesktop always succeeds.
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
        bool hasDesktopAccess = DesktopHelper.SwitchToInputDesktop();
        if (!hasDesktopAccess)
        {
            // Running as Admin/User (not SYSTEM Service) while remote machine is on Winlogon (Lock Screen / UAC)
            return RenderLockedPlaceholderFrame(quality, forceFull);
        }

        int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            width = GetSystemMetrics(SM_CXSCREEN);
            height = GetSystemMetrics(SM_CYSCREEN);
            left = 0;
            top = 0;
        }

        if (width <= 0 || height <= 0)
            return null;

        IntPtr hdcScreen = GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero)
            return null;

        IntPtr hdcMem = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr hOld = IntPtr.Zero;

        try
        {
            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero)
                return null;

            hBitmap = CreateCompatibleBitmap(hdcScreen, width, height);
            if (hBitmap == IntPtr.Zero)
                return null;

            hOld = SelectObject(hdcMem, hBitmap);
            if (!BitBlt(hdcMem, 0, 0, width, height, hdcScreen, left, top, SRCCOPY | CAPTUREBLT))
                return null;

            DrawCursorOnDc(hdcMem, left, top);

            SelectObject(hdcMem, hOld);
            hOld = IntPtr.Zero;

            using Bitmap bmp = Image.FromHbitmap(hBitmap);
            return EncodeAndDeduplicate(bmp, width, height, quality, forceFull);
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private (int Width, int Height, byte[] JpegBytes)? RenderLockedPlaceholderFrame(int quality, bool forceFull)
    {
        const int w = 1280;
        const int h = 720;
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(11, 17, 32));
            using var titleFont = new Font("Segoe UI", 22f, FontStyle.Bold);
            using var subFont = new Font("Segoe UI", 14f, FontStyle.Regular);
            using var cyanBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            using var textBrush = new SolidBrush(Color.FromArgb(226, 232, 240));
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            g.DrawString("Máy từ xa đang ở Màn hình khóa (Lock Screen) hoặc UAC", titleFont, cyanBrush, new RectangleF(60, 250, w - 120, 60), sf);
            g.DrawString(
                "Hiện tại máy từ xa đang chạy chế độ App [Admin] nên Windows chặn quyền truy cập Winlogon.\n" +
                "Để xem và nhập mật khẩu mở khóa từ xa ngoài Lock Screen, hãy bấm nút:\n" +
                "\"Bật Watchdog Service (SYSTEM)\" trên máy bị điều khiển.",
                subFont, textBrush, new RectangleF(80, 320, w - 160, 140), sf);
        }

        return EncodeAndDeduplicate(bmp, w, h, quality, forceFull);
    }

    private (int Width, int Height, byte[] JpegBytes)? EncodeAndDeduplicate(Bitmap bmp, int width, int height, int quality, bool forceFull)
    {
        using var ms = new MemoryStream();
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, Math.Clamp(quality, 15, 95));
        bmp.Save(ms, _jpegCodec, encoderParams);

        byte[] jpeg = ms.ToArray();
        byte[] hash = SHA256.HashData(jpeg);

        if (!forceFull && _lastFrameHash is not null && hash.AsSpan().SequenceEqual(_lastFrameHash))
            return null;

        _lastFrameHash = hash;
        return (width, height, jpeg);
    }

    public void ResetCache() => _lastFrameHash = null;

    private static void DrawCursorOnDc(IntPtr hdcTarget, int offsetX, int offsetY)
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
                DrawIconEx(hdcTarget, x, y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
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

    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;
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
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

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
    private const uint DESKTOP_ALL_ACCESS =
        0x0001 | // DESKTOP_READOBJECTS
        0x0002 | // DESKTOP_CREATEWINDOW
        0x0004 | // DESKTOP_CREATEMENU
        0x0008 | // DESKTOP_HOOKCONTROL
        0x0010 | // DESKTOP_JOURNALRECORD
        0x0020 | // DESKTOP_JOURNALPLAYBACK (required for SendInput)
        0x0040 | // DESKTOP_ENUMERATE
        0x0080 | // DESKTOP_WRITEOBJECTS
        0x0100;  // DESKTOP_SWITCHDESKTOP

    private const int UOI_NAME = 2;

    [ThreadStatic]
    private static IntPtr _assignedDesktop;

    /// <summary>
    /// Attaches the calling (windowless) thread to the current active input desktop (Default or Winlogon).
    /// Returns false if OpenInputDesktop is denied (e.g. non-SYSTEM process while Winlogon is active).
    /// </summary>
    public static bool SwitchToInputDesktop()
    {
        IntPtr hInput = OpenInputDesktop(0, false, DESKTOP_ALL_ACCESS);
        if (hInput == IntPtr.Zero)
            return false;

        IntPtr hCurrent = GetThreadDesktop(GetCurrentThreadId());
        string inputName = GetDesktopName(hInput);
        string currentName = GetDesktopName(hCurrent);

        if (!string.IsNullOrEmpty(inputName) &&
            !string.Equals(inputName, currentName, StringComparison.OrdinalIgnoreCase))
        {
            if (SetThreadDesktop(hInput))
            {
                if (_assignedDesktop != IntPtr.Zero)
                {
                    CloseDesktop(_assignedDesktop);
                }
                _assignedDesktop = hInput;
                return true;
            }
            else
            {
                CloseDesktop(hInput);
                return false;
            }
        }

        CloseDesktop(hInput);
        return true;
    }

    public static void CleanupThreadDesktop()
    {
        if (_assignedDesktop != IntPtr.Zero)
        {
            CloseDesktop(_assignedDesktop);
            _assignedDesktop = IntPtr.Zero;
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
