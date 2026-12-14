using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RiftSwitch.Services;

/// <summary>
/// Win32 P/Invoke helpers for layout-independent Unicode typing, foreground focus verification,
/// multi-monitor DPI-aware positioning, Chromium accessibility wake-up, mouse clicks, and dark title bars.
/// </summary>
public static class Win32InputHelper
{
    public const ushort VkBack = 0x08;
    public const ushort VkTab = 0x09;
    public const ushort VkReturn = 0x0D;
    public const ushort VkControl = 0x11;
    public const ushort VkA = 0x41;

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const int SwRestore = 9;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const uint WmGetObject = 0x003D;
    private static readonly IntPtr ObjIdClient = new(-4);
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint GaRoot = 2;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int CbSize;
        public RECT RcMonitor;
        public RECT RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void EnableDarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var dark = 1;
        var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        if (hr != 0)
        {
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
        }
    }

    /// <summary>
    /// Verifies that the target window (or one of its child HWND render surfaces) currently owns foreground focus.
    /// Used immediately prior to SendInput so credentials are never typed into another application.
    /// </summary>
    public static bool IsWindowOrChildForeground(IntPtr targetRootHwnd)
    {
        if (targetRootHwnd == IntPtr.Zero)
        {
            return false;
        }

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        if (foreground == targetRootHwnd || IsChild(targetRootHwnd, foreground))
        {
            return true;
        }

        var foregroundRoot = GetAncestor(foreground, GaRoot);
        var targetRoot = GetAncestor(targetRootHwnd, GaRoot);
        return foregroundRoot != IntPtr.Zero &&
               (foregroundRoot == targetRootHwnd || (targetRoot != IntPtr.Zero && foregroundRoot == targetRoot));
    }

    /// <summary>
    /// Validates that a local loopback TLS certificate belongs to Riot Games / Riot Client / LCU.
    /// </summary>
    public static bool IsTrustedRiotLoopbackCertificate(Uri? requestUri, X509Certificate2? certificate)
    {
        if (requestUri is not { IsLoopback: true } || certificate is null)
        {
            return false;
        }

        var subject = certificate.Subject ?? string.Empty;
        var issuer = certificate.Issuer ?? string.Empty;
        return subject.Contains("riotgames", StringComparison.OrdinalIgnoreCase) ||
               subject.Contains("riot games", StringComparison.OrdinalIgnoreCase) ||
               subject.Contains("rclient", StringComparison.OrdinalIgnoreCase) ||
               issuer.Contains("riotgames", StringComparison.OrdinalIgnoreCase) ||
               issuer.Contains("riot games", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAnyProcessRunning(params string[] names)
    {
        foreach (var name in names)
        {
            var procs = Process.GetProcessesByName(name);
            var any = procs.Length > 0;
            foreach (var p in procs)
            {
                p.Dispose();
            }

            if (any)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Positions a popup/tray window near the cursor corner of the monitor where the user clicked,
    /// handling multi-monitor layouts and mixed PerMonitorV2 DPI scaling cleanly in physical screen coordinates.
    /// </summary>
    public static void PositionPopoverNearTrayMonitor(Window window, int marginPx = 6)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero &&
            GetCursorPos(out var cursor) &&
            GetWindowRect(hwnd, out var winRect) &&
            winRect.Width > 0 &&
            winRect.Height > 0)
        {
            var hMon = MonitorFromPoint(cursor, MonitorDefaultToNearest);
            var mi = new MONITORINFO { CbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
            {
                var work = mi.RcWork;
                var full = mi.RcMonitor;

                // Place on the corner closest to the taskbar / cursor on that monitor.
                var anchorLeft = work.Left > full.Left || cursor.X < work.Left + work.Width / 3;
                var anchorTop = work.Top > full.Top && cursor.Y < work.Top + work.Height / 3;

                var targetX = anchorLeft
                    ? work.Left + marginPx
                    : work.Right - winRect.Width - marginPx;

                var targetY = anchorTop
                    ? work.Top + marginPx
                    : work.Bottom - winRect.Height - marginPx;

                targetX = Math.Clamp(targetX, work.Left + marginPx, Math.Max(work.Left + marginPx, work.Right - winRect.Width - marginPx));
                targetY = Math.Clamp(targetY, work.Top + marginPx, Math.Max(work.Top + marginPx, work.Bottom - winRect.Height - marginPx));

                _ = SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                return;
            }
        }

        // Fallback to primary work area in DIPs.
        var workArea = SystemParameters.WorkArea;
        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        window.Left = Math.Max(workArea.Left + 4, workArea.Right - width - 4);
        window.Top = Math.Max(workArea.Top + 4, workArea.Bottom - height - 4);
    }

    /// <summary>
    /// Centers a window in physical screen coordinates on the active monitor (foreground window monitor,
    /// falling back to the cursor monitor) for Spotlight-style global hotkey invocation.
    /// </summary>
    public static void PositionWindowCenteredOnActiveMonitor(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero &&
            GetWindowRect(hwnd, out var winRect) &&
            winRect.Width > 0 &&
            winRect.Height > 0)
        {
            var fg = GetForegroundWindow();
            var hMon = fg != IntPtr.Zero && fg != hwnd
                ? MonitorFromWindow(fg, MonitorDefaultToNearest)
                : (GetCursorPos(out var cursor) ? MonitorFromPoint(cursor, MonitorDefaultToNearest) : MonitorFromWindow(hwnd, MonitorDefaultToNearest));

            var mi = new MONITORINFO { CbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
            {
                var work = mi.RcWork;
                var targetX = work.Left + Math.Max(0, (work.Width - winRect.Width) / 2);
                var targetY = work.Top + Math.Max(0, (work.Height - winRect.Height) / 2);
                targetX = Math.Clamp(targetX, work.Left, Math.Max(work.Left, work.Right - winRect.Width));
                targetY = Math.Clamp(targetY, work.Top, Math.Max(work.Top, work.Bottom - winRect.Height));

                _ = SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                return;
            }
        }

        var workArea = SystemParameters.WorkArea;
        var width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
        var height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
        window.Left = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
        window.Top = workArea.Top + Math.Max(0, (workArea.Height - height) / 2);
    }

    /// <summary>
    /// Returns the usable monitor work-area height in WPF DIPs for clamping modal dialogs on high-DPI / small screens.
    /// </summary>
    public static double GetMonitorWorkAreaHeightInDips(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero && window.Owner is not null)
        {
            hwnd = new WindowInteropHelper(window.Owner).Handle;
        }

        if (hwnd != IntPtr.Zero)
        {
            var hMon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var mi = new MONITORINFO { CbSize = Marshal.SizeOf<MONITORINFO>() };
            if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi) && mi.RcWork.Height > 0)
            {
                var dpiScaleY = VisualTreeHelper.GetDpi(window).DpiScaleY;
                if (dpiScaleY <= 0)
                {
                    dpiScaleY = 1.0;
                }

                return mi.RcWork.Height / dpiScaleY;
            }
        }

        return SystemParameters.WorkArea.Height > 0 ? SystemParameters.WorkArea.Height : 768;
    }

    public static IntPtr FindVisibleWindowForProcesses(
        IReadOnlyCollection<string> processNames,
        string? fallbackTitleContains = null)
    {
        var targetPids = new HashSet<int>();
        foreach (var name in processNames)
        {
            var procs = Process.GetProcessesByName(name);
            foreach (var proc in procs)
            {
                try
                {
                    targetPids.Add(proc.Id);
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }

        var currentPid = Environment.ProcessId;
        var bestPidMatch = IntPtr.Zero;
        var bestPidScore = -1L;

        var bestFallback = IntPtr.Zero;
        var bestFallbackScore = -1L;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out var rect) || rect.Width < 200 || rect.Height < 200)
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || (int)pid == currentPid)
            {
                return true;
            }

            var title = GetWindowTitle(hwnd);
            var cls = GetWindowClass(hwnd);
            var area = (long)rect.Width * rect.Height;

            if (targetPids.Contains((int)pid))
            {
                long score = area;
                if (cls.Equals("Chrome_WidgetWin_1", StringComparison.OrdinalIgnoreCase))
                {
                    score += 100_000_000L;
                }
                if (title.Contains("Riot", StringComparison.OrdinalIgnoreCase))
                {
                    score += 50_000_000L;
                }

                if (score > bestPidScore)
                {
                    bestPidScore = score;
                    bestPidMatch = hwnd;
                }
            }
            else if (!string.IsNullOrWhiteSpace(fallbackTitleContains) &&
                     cls.Equals("Chrome_WidgetWin_1", StringComparison.OrdinalIgnoreCase) &&
                     title.Contains(fallbackTitleContains, StringComparison.OrdinalIgnoreCase))
            {
                if (area > bestFallbackScore)
                {
                    bestFallbackScore = area;
                    bestFallback = hwnd;
                }
            }

            return true;
        }, IntPtr.Zero);

        return bestPidMatch != IntPtr.Zero ? bestPidMatch : bestFallback;
    }

    public static IReadOnlyList<IntPtr> GetChildWindows(IntPtr parentHwnd)
    {
        var children = new List<IntPtr>();
        if (parentHwnd == IntPtr.Zero)
        {
            return children;
        }

        EnumChildWindows(parentHwnd, (child, _) =>
        {
            children.Add(child);
            return true;
        }, IntPtr.Zero);

        return children;
    }

    /// <summary>
    /// Prompts Chromium / Electron windows and render widgets to initialize their UI Automation tree.
    /// </summary>
    public static void WakeChromiumAccessibility(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _ = SendMessageTimeout(hwnd, WmGetObject, IntPtr.Zero, ObjIdClient, SmtoAbortIfHung, 350, out _);
        foreach (var child in GetChildWindows(hwnd))
        {
            _ = SendMessageTimeout(child, WmGetObject, IntPtr.Zero, ObjIdClient, SmtoAbortIfHung, 250, out _);
        }
    }

    public static bool TryGetWindowRect(IntPtr hwnd, out RECT rect)
    {
        if (hwnd == IntPtr.Zero)
        {
            rect = default;
            return false;
        }

        return GetWindowRect(hwnd, out rect);
    }

    public static string GetWindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(256);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(256);
        _ = GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static void ClickScreenPoint(int x, int y)
    {
        _ = SetCursorPos(x, y);
        var inputs = new[]
        {
            new INPUT
            {
                Type = InputMouse,
                Union = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = MouseEventFLeftDown } }
            },
            new INPUT
            {
                Type = InputMouse,
                Union = new InputUnion { Mouse = new MOUSEINPUT { DwFlags = MouseEventFLeftUp } }
            }
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void BringWindowToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        var foreground = GetForegroundWindow();
        if (foreground == hwnd)
        {
            return;
        }

        var currentThread = GetCurrentThreadId();
        var foregroundThread = foreground != IntPtr.Zero
            ? GetWindowThreadProcessId(foreground, out _)
            : 0;

        var attached = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            }

            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    /// <summary>
    /// Types arbitrary UTF-16 text regardless of AZERTY/QWERTY keyboard layout.
    /// </summary>
    public static void SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (var ch in text)
        {
            inputs.Add(new INPUT
            {
                Type = InputKeyboard,
                Union = new InputUnion
                {
                    Keyboard = new KEYBDINPUT
                    {
                        WVk = 0,
                        WScan = ch,
                        DwFlags = KeyEventFUnicode
                    }
                }
            });

            inputs.Add(new INPUT
            {
                Type = InputKeyboard,
                Union = new InputUnion
                {
                    Keyboard = new KEYBDINPUT
                    {
                        WVk = 0,
                        WScan = ch,
                        DwFlags = KeyEventFUnicode | KeyEventFKeyUp
                    }
                }
            });
        }

        var array = inputs.ToArray();
        _ = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
    }

    public static void SendKeyComboCtrlA()
    {
        var inputs = new[]
        {
            KeyDown(VkControl),
            KeyDown(VkA),
            KeyUp(VkA),
            KeyUp(VkControl)
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static void SendVirtualKey(ushort vk)
    {
        var inputs = new[] { KeyDown(vk), KeyUp(vk) };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyDown(ushort vk) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion { Keyboard = new KEYBDINPUT { WVk = vk, DwFlags = 0 } }
    };

    private static INPUT KeyUp(ushort vk) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion { Keyboard = new KEYBDINPUT { WVk = vk, DwFlags = KeyEventFKeyUp } }
    };
}
