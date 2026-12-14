using System.Runtime.InteropServices;
using UltraChill.Core.Protocol;
using UltraChill.Core.Security;

namespace UltraChill.Core.Native;

/// <summary>
/// Injects mouse, keyboard, and special system keystrokes into the active Windows desktop.
/// </summary>
public static class InputInjector
{
    public static void InjectMouse(MouseInputPayload payload)
    {
        if (!DesktopHelper.SwitchToInputDesktop())
            return;

        int absX = (int)Math.Clamp(payload.NormalizedX * 65535.0, 0, 65535);
        int absY = (int)Math.Clamp(payload.NormalizedY * 65535.0, 0, 65535);

        uint flags = MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_MOVE;
        int mouseData = 0;

        switch (payload.Action)
        {
            case MouseAction.Move:
                break;
            case MouseAction.LeftDown:
                flags |= MOUSEEVENTF_LEFTDOWN;
                break;
            case MouseAction.LeftUp:
                flags |= MOUSEEVENTF_LEFTUP;
                break;
            case MouseAction.RightDown:
                flags |= MOUSEEVENTF_RIGHTDOWN;
                break;
            case MouseAction.RightUp:
                flags |= MOUSEEVENTF_RIGHTUP;
                break;
            case MouseAction.MiddleDown:
                flags |= MOUSEEVENTF_MIDDLEDOWN;
                break;
            case MouseAction.MiddleUp:
                flags |= MOUSEEVENTF_MIDDLEUP;
                break;
            case MouseAction.Wheel:
                flags |= MOUSEEVENTF_WHEEL;
                mouseData = payload.WheelDelta;
                break;
        }

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = absX,
                    dy = absY,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        uint sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            int err = Marshal.GetLastWin32Error();
            LogSendInputErrorOnce(err);
        }
    }

    public static void InjectKey(KeyInputPayload payload)
    {
        if (!DesktopHelper.SwitchToInputDesktop())
            return;

        uint flags = 0;
        if (payload.IsKeyUp)
            flags |= KEYEVENTF_KEYUP;
        if (payload.IsExtended)
            flags |= KEYEVENTF_EXTENDEDKEY;

        ushort scan = payload.ScanCode != 0
            ? payload.ScanCode
            : (ushort)MapVirtualKey(payload.VirtualKey, 0);

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = payload.VirtualKey,
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };

        uint sent = SendInput(1, [input], Marshal.SizeOf<INPUT>());
        if (sent == 0)
        {
            int err = Marshal.GetLastWin32Error();
            LogSendInputErrorOnce(err);
        }
    }

    private static long _lastErrorLogTicks;

    private static void LogSendInputErrorOnce(int err)
    {
        long now = DateTime.UtcNow.Ticks;
        if (now - Interlocked.Read(ref _lastErrorLogTicks) > TimeSpan.TicksPerSecond * 10)
        {
            Interlocked.Exchange(ref _lastErrorLogTicks, now);
            AuditLogger.Log("HOST", $"SendInput failed with Win32 error {err} (possible UIPI elevation block - run as Admin or Service).");
        }
    }

    public static void InjectSpecialKey(SpecialKeyType special)
    {
        switch (special)
        {
            case SpecialKeyType.CtrlAltDel:
                try
                {
                    SendSAS(false);
                }
                catch
                {
                    // SendSAS requires running as LocalSystem service or uiAccess=true
                }
                break;

            case SpecialKeyType.WinLock:
                LockWorkStation();
                break;
        }
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public int mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("sas.dll")]
    private static extern void SendSAS(bool asUser);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();
}
