using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace RiftSwitch.Services;

/// <summary>
/// Win32 P/Invoke helpers for layout-independent Unicode typing, window discovery/activation,
/// Chromium accessibility wake-up, mouse clicks, and dark title bars.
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
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const uint WmGetObject = 0x003D;
    private static readonly IntPtr ObjIdClient = new(-4);
    private const uint SmtoAbortIfHung = 0x0002;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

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
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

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
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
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

        EnumWindows((hwnd, lParam) =>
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

        EnumChildWindows(parentHwnd, (child, lParam) =>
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
