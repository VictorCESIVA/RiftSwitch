using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace RiftSwitch.Services;

/// <summary>
/// Registers a system-wide Windows global hotkey using RegisterHotKey and a hidden HwndSource message sink.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x5253; // "RS"
    private const int WmHotKey = 0x0312;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private HwndSource? _messageSink;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;

    public bool IsRegistered { get; private set; }
    public string CurrentHotkey { get; private set; } = string.Empty;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool TryRegister(string? hotkeyText, out string? errorReason)
    {
        errorReason = null;
        if (_disposed)
        {
            errorReason = "Service disposed.";
            return false;
        }

        UnregisterCurrent();

        if (string.IsNullOrWhiteSpace(hotkeyText))
        {
            CurrentHotkey = string.Empty;
            return true;
        }

        if (!TryParseHotkey(hotkeyText, out var modifiers, out var virtualKey, out var normalized))
        {
            CurrentHotkey = string.Empty;
            errorReason = "Invalid hotkey format.";
            return false;
        }

        EnsureMessageSink();
        if (_messageSink is null || _messageSink.Handle == IntPtr.Zero)
        {
            errorReason = "Failed to initialize hotkey window.";
            return false;
        }

        if (!RegisterHotKey(_messageSink.Handle, HotkeyId, modifiers | ModNoRepeat, virtualKey))
        {
            CurrentHotkey = normalized;
            errorReason = $"Shortcut {normalized} is already in use by another application.";
            return false;
        }

        IsRegistered = true;
        CurrentHotkey = normalized;
        return true;
    }

    public static bool TryParseHotkey(
        string? text,
        out uint modifiers,
        out uint virtualKey,
        out string normalized)
    {
        modifiers = 0;
        virtualKey = 0;
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        var hasCtrl = false;
        var hasAlt = false;
        var hasShift = false;
        var hasWin = false;
        Key? targetKey = null;

        foreach (var part in parts)
        {
            var upper = part.Trim().ToUpperInvariant();
            switch (upper)
            {
                case "CTRL":
                case "CONTROL":
                    hasCtrl = true;
                    modifiers |= ModControl;
                    break;
                case "ALT":
                    hasAlt = true;
                    modifiers |= ModAlt;
                    break;
                case "SHIFT":
                case "MAJ":
                    hasShift = true;
                    modifiers |= ModShift;
                    break;
                case "WIN":
                case "WINDOWS":
                    hasWin = true;
                    modifiers |= ModWin;
                    break;
                default:
                    if (targetKey.HasValue || !TryParseKeyToken(part, out var parsed) || IsModifierKey(parsed))
                    {
                        return false;
                    }
                    targetKey = parsed;
                    break;
            }
        }

        if (modifiers == 0 || !targetKey.HasValue)
        {
            return false;
        }

        var vk = KeyInterop.VirtualKeyFromKey(targetKey.Value);
        if (vk <= 0)
        {
            return false;
        }

        virtualKey = (uint)vk;
        normalized = BuildFormattedHotkey(hasCtrl, hasAlt, hasShift, hasWin, targetKey.Value);
        return true;
    }

    public static string FormatHotkey(ModifierKeys modifiers, Key key)
    {
        if (modifiers == ModifierKeys.None || IsModifierKey(key) || key == Key.None)
        {
            return string.Empty;
        }

        return BuildFormattedHotkey(
            modifiers.HasFlag(ModifierKeys.Control),
            modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Shift),
            modifiers.HasFlag(ModifierKeys.Windows),
            key);
    }

    private static string BuildFormattedHotkey(bool ctrl, bool alt, bool shift, bool win, Key key)
    {
        var tokens = new List<string>(5);
        if (ctrl) tokens.Add("Ctrl");
        if (alt) tokens.Add("Alt");
        if (shift) tokens.Add("Shift");
        if (win) tokens.Add("Win");
        tokens.Add(FormatKeyName(key));
        return string.Join('+', tokens);
    }

    private static string FormatKeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"NumPad{key - Key.NumPad0}",
        Key.Return => "Enter",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        _ => key.ToString()
    };

    private static bool TryParseKeyToken(string token, out Key key)
    {
        var trimmed = token.Trim();
        if (trimmed.Length == 1)
        {
            var ch = char.ToUpperInvariant(trimmed[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                key = Key.A + (ch - 'A');
                return true;
            }

            if (ch is >= '0' and <= '9')
            {
                key = Key.D0 + (ch - '0');
                return true;
            }
        }

        switch (trimmed.ToUpperInvariant())
        {
            case "ESPACE":
            case "SPACEBAR":
                key = Key.Space;
                return true;
            case "ENTER":
            case "RETURN":
                key = Key.Return;
                return true;
            case "ESC":
            case "ESCAPE":
                key = Key.Escape;
                return true;
            case ",":
                key = Key.OemComma;
                return true;
            case ".":
                key = Key.OemPeriod;
                return true;
            case "-":
                key = Key.OemMinus;
                return true;
            case "=":
                key = Key.OemPlus;
                return true;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out key);
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    private void EnsureMessageSink()
    {
        if (_messageSink is not null)
        {
            return;
        }

        var sinkParams = new HwndSourceParameters("RiftSwitchHotkeySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExToolWindow | WsExNoActivate
        };

        _messageSink = new HwndSource(sinkParams);
        _messageSink.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    private void UnregisterCurrent()
    {
        if (IsRegistered && _messageSink is { Handle: var handle } && handle != IntPtr.Zero)
        {
            _ = UnregisterHotKey(handle, HotkeyId);
        }

        IsRegistered = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterCurrent();
        if (_messageSink is not null)
        {
            _messageSink.RemoveHook(WndProc);
            _messageSink.Dispose();
            _messageSink = null;
        }
    }
}
