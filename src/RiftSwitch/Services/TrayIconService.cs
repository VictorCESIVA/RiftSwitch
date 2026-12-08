using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using RiftSwitch.Converters;
using RiftSwitch.Localization;
using RiftSwitch.ViewModels;

namespace RiftSwitch.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW + native WPF Hextech Dark ContextMenu implementation.
/// Eliminates the entire System.Windows.Forms / System.Drawing dependency, avoids GDI menu handle leaks,
/// supports PerMonitorV2 DPI scaling, and automatically recovers when Windows Explorer restarts.
/// </summary>
public sealed class TrayIconService : ITrayIconService
{
    private const uint WmTrayCallback = 0x8000 + 42; // WM_APP + 42
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;

    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint LrDefaultColor = 0x00000000;

    private static readonly IntPtr IdiApplication = new(32512);

    private static readonly Brush GoldBrush = FrozenBrushPalette.Freeze("#C8AA6E");
    private static readonly Brush LiveBrightBrush = FrozenBrushPalette.Freeze("#4ADE80");
    private static readonly Brush LiveHaloBrush = FrozenBrushPalette.Freeze("#3A4ADE80");
    private static readonly Brush LiveRowBgBrush = FrozenBrushPalette.Freeze("#10241A");
    private static readonly Brush LiveRowBorderBrush = FrozenBrushPalette.Freeze("#2A5C3E");
    private static readonly Brush ActiveRowBgBrush = FrozenBrushPalette.Freeze("#1D1911");
    private static readonly Brush ActiveRowBorderBrush = FrozenBrushPalette.Freeze("#4A3E25");
    private static readonly Brush SecondaryDotBrush = FrozenBrushPalette.Freeze("#A09B8C");

    private readonly LocalizationService _localization;
    private readonly HwndSource _messageSink;
    private readonly uint _taskbarCreatedMsg;
    private readonly IntPtr _hIcon;
    private readonly bool _ownsIcon;
    private readonly ContextMenu _contextMenu;

    private IReadOnlyList<AccountItemViewModel> _latestAccounts = [];
    private string _currentTooltip = "RiftSwitch";
    private bool _iconAdded;
    private bool _disposed;

    public event EventHandler? OpenRequested;
    public event EventHandler? QuickSwitchRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler<Guid>? SwitchAccountRequested;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(
        IntPtr presbits,
        uint dwResSize,
        bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconService(LocalizationService localization)
    {
        _localization = localization;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var sinkParams = new HwndSourceParameters("RiftSwitchTrayMessageSink")
        {
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExToolWindow | WsExNoActivate
        };
        _messageSink = new HwndSource(sinkParams);
        _messageSink.AddHook(WndProc);

        (_hIcon, _ownsIcon) = LoadNativeAppIcon();

        _contextMenu = new ContextMenu();
        if (Application.Current?.TryFindResource("DarkContextMenuStyle") is Style menuStyle)
        {
            _contextMenu.Style = menuStyle;
        }

        AddOrUpdateNotifyIcon(isAdd: true);
        _localization.LanguageChanged += OnLanguageChanged;
        RebuildMenu([]);
    }

    public void UpdateAccounts(IReadOnlyList<AccountItemViewModel> accounts)
    {
        if (_disposed)
        {
            return;
        }

        _latestAccounts = accounts;
        RebuildMenu(accounts);
    }

    public void ShowMinimizedBalloon()
    {
        if (_disposed || !_iconAdded)
        {
            return;
        }

        var data = CreateBaseIconData();
        data.uFlags = NifInfo;
        data.szInfoTitle = Truncate(_localization.GetString("TrayMinimizedTitle"), 63);
        data.szInfo = Truncate(_localization.GetString("TrayMinimizedBody"), 255);
        data.dwInfoFlags = NiifInfo;
        data.uTimeoutOrVersion = 3000;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            RebuildMenu(_latestAccounts);
        }
    }

    private void RebuildMenu(IReadOnlyList<AccountItemViewModel> accounts)
    {
        _contextMenu.Items.Clear();

        var itemStyle = Application.Current?.TryFindResource("DarkContextMenuItemStyle") as Style;
        var sepStyle = Application.Current?.TryFindResource("DarkContextMenuSeparatorStyle") as Style;

        var headerItem = new MenuItem
        {
            Header = "RiftSwitch",
            IsEnabled = false,
            FontWeight = FontWeights.Bold,
            Foreground = GoldBrush,
            Style = itemStyle
        };
        _contextMenu.Items.Add(headerItem);
        _contextMenu.Items.Add(new Separator { Style = sepStyle });

        AccountItemViewModel? highlighted = null;
        var activeLabel = ResolveLocalized("BadgeActive", "ACTIVE");
        var liveLabel = ResolveLocalized("BadgeLive", "LIVE");

        if (accounts.Count == 0)
        {
            _contextMenu.Items.Add(new MenuItem
            {
                Header = _localization.GetString("TrayNoAccounts"),
                IsEnabled = false,
                Style = itemStyle
            });
        }
        else
        {
            foreach (var acc in accounts)
            {
                var isLive = acc.IsLiveConnected;
                var isActive = acc.IsActive;
                var isLastUsed = !isLive && !isActive && acc.IsLastUsed;

                if (isLive)
                {
                    highlighted = acc;
                }
                else if (highlighted is null && isActive)
                {
                    highlighted = acc;
                }

                var statusSuffix = isLive
                    ? $"  [{liveLabel}]"
                    : isActive
                        ? $"  [{activeLabel}]"
                        : string.Empty;

                var rankSuffix = acc.HasSoloRank ? $" — {acc.SoloRankText}" : string.Empty;
                var label = $"{acc.Alias} [{acc.RegionCode}]{rankSuffix}{statusSuffix}";
                var id = acc.Id;

                var menuItem = new MenuItem
                {
                    Header = label,
                    Icon = BuildStatusDotIcon(isLive, isActive, isLastUsed),
                    Style = itemStyle
                };

                if (isLive)
                {
                    menuItem.Background = LiveRowBgBrush;
                    menuItem.BorderBrush = LiveRowBorderBrush;
                    menuItem.Foreground = LiveBrightBrush;
                }
                else if (isActive)
                {
                    menuItem.Background = ActiveRowBgBrush;
                    menuItem.BorderBrush = ActiveRowBorderBrush;
                    menuItem.Foreground = GoldBrush;
                }

                menuItem.Click += (_, _) => SwitchAccountRequested?.Invoke(this, id);
                _contextMenu.Items.Add(menuItem);
            }
        }

        UpdateNotifyIconTooltip(highlighted, liveLabel, activeLabel);

        _contextMenu.Items.Add(new Separator { Style = sepStyle });

        var openItem = new MenuItem
        {
            Header = _localization.GetString("TrayOpen"),
            Style = itemStyle
        };
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(openItem);

        var refreshItem = new MenuItem
        {
            Header = _localization.GetString("TrayRefresh"),
            Style = itemStyle
        };
        refreshItem.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(refreshItem);

        _contextMenu.Items.Add(new Separator { Style = sepStyle });

        var quitItem = new MenuItem
        {
            Header = _localization.GetString("TrayQuit"),
            Style = itemStyle
        };
        quitItem.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        _contextMenu.Items.Add(quitItem);
    }

    private static FrameworkElement? BuildStatusDotIcon(bool isLive, bool isActive, bool isLastUsed)
    {
        if (isLive)
        {
            var grid = new Grid { Width = 12, Height = 12 };
            grid.Children.Add(new Ellipse { Width = 11, Height = 11, Fill = LiveHaloBrush });
            grid.Children.Add(new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = LiveBrightBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            return grid;
        }

        if (isActive)
        {
            return new Ellipse { Width = 7.5, Height = 7.5, Fill = GoldBrush };
        }

        if (isLastUsed)
        {
            return new Ellipse
            {
                Width = 7,
                Height = 7,
                Stroke = SecondaryDotBrush,
                StrokeThickness = 1.4
            };
        }

        return null;
    }

    private string ResolveLocalized(string key, string fallback)
    {
        var value = _localization.GetString(key);
        return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
            ? fallback
            : value;
    }

    private void UpdateNotifyIconTooltip(AccountItemViewModel? activeAccount, string liveLabel, string activeLabel)
    {
        string tooltip;
        if (activeAccount is null)
        {
            tooltip = "RiftSwitch";
        }
        else
        {
            var badge = activeAccount.IsLiveConnected ? liveLabel : activeLabel;
            tooltip = $"RiftSwitch — {activeAccount.Alias} [{activeAccount.RegionCode}] ({badge})";
        }

        // NOTIFYICONDATAW supports up to 127 characters (+ null terminator).
        tooltip = Truncate(tooltip, 127);
        if (string.Equals(_currentTooltip, tooltip, StringComparison.Ordinal))
        {
            return;
        }

        _currentTooltip = tooltip;
        if (_iconAdded)
        {
            AddOrUpdateNotifyIcon(isAdd: false);
        }
    }

    private void AddOrUpdateNotifyIcon(bool isAdd)
    {
        var data = CreateBaseIconData();
        data.uFlags = NifMessage | NifIcon | NifTip;
        data.uCallbackMessage = WmTrayCallback;
        data.hIcon = _hIcon;
        data.szTip = _currentTooltip;

        if (isAdd)
        {
            _iconAdded = Shell_NotifyIconW(NimAdd, ref data);
        }
        else if (_iconAdded)
        {
            _ = Shell_NotifyIconW(NimModify, ref data);
        }
    }

    private NOTIFYICONDATAW CreateBaseIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _messageSink.Handle,
        uID = 1,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            // Windows Explorer restarted; re-register the tray icon automatically.
            AddOrUpdateNotifyIcon(isAdd: true);
            handled = true;
            return IntPtr.Zero;
        }

        if ((uint)msg == WmTrayCallback)
        {
            var mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            switch (mouseMsg)
            {
                case WmLButtonUp:
                    _contextMenu.IsOpen = false;
                    if (QuickSwitchRequested is not null)
                    {
                        QuickSwitchRequested.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        OpenRequested?.Invoke(this, EventArgs.Empty);
                    }
                    handled = true;
                    break;

                case WmLButtonDblClk:
                    _contextMenu.IsOpen = false;
                    OpenRequested?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;

                case WmRButtonUp:
                case WmContextMenu:
                    ShowContextMenu();
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        // Per Win32 Shell_NotifyIcon contract, activate the owner HWND before opening the menu
        // so clicking outside dismisses it cleanly.
        _ = SetForegroundWindow(_messageSink.Handle);
        _contextMenu.Placement = PlacementMode.MousePoint;
        _contextMenu.IsOpen = true;
    }

    private static (IntPtr Handle, bool OwnsHandle) LoadNativeAppIcon()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(
                new Uri("pack://application:,,,/RiftSwitch;component/Assets/app.ico", UriKind.Absolute));
            if (streamInfo is not null)
            {
                using var ms = new MemoryStream();
                streamInfo.Stream.CopyTo(ms);
                streamInfo.Stream.Dispose();

                var icoBytes = ms.ToArray();
                var hIcon = CreateHIconFromIcoBytes(icoBytes, desiredPixels: 32);
                if (hIcon != IntPtr.Zero)
                {
                    return (hIcon, true);
                }
            }
        }
        catch
        {
            // Fall back to default application icon.
        }

        return (LoadIconW(IntPtr.Zero, IdiApplication), false);
    }

    /// <summary>
    /// Creates a native Win32 HICON directly from raw .ico file bytes without System.Drawing.
    /// </summary>
    private static IntPtr CreateHIconFromIcoBytes(byte[] icoBytes, int desiredPixels)
    {
        // Standard ICO header: [0..1]=0, [2..3]=1 (icon), [4..5]=count, followed by count * 16-byte ICONDIRENTRY records.
        if (icoBytes.Length < 22 || icoBytes[0] != 0 || icoBytes[1] != 0 || icoBytes[2] != 1 || icoBytes[3] != 0)
        {
            return IntPtr.Zero;
        }

        int count = BitConverter.ToUInt16(icoBytes, 4);
        if (count <= 0 || icoBytes.Length < 6 + count * 16)
        {
            return IntPtr.Zero;
        }

        // Synthesize a RT_GROUP_ICON directory (14-byte GRPICONDIRENTRY instead of 16-byte file ICONDIRENTRY)
        // or pick the closest frame directly.
        var bestOffset = 0;
        var bestSize = 0;
        var bestScore = int.MaxValue;

        for (var i = 0; i < count; i++)
        {
            var entryPos = 6 + i * 16;
            var w = icoBytes[entryPos] == 0 ? 256 : icoBytes[entryPos];
            var h = icoBytes[entryPos + 1] == 0 ? 256 : icoBytes[entryPos + 1];
            var bytesInRes = BitConverter.ToInt32(icoBytes, entryPos + 8);
            var imageOffset = BitConverter.ToInt32(icoBytes, entryPos + 12);

            if (bytesInRes <= 0 || imageOffset < 0 || imageOffset + bytesInRes > icoBytes.Length)
            {
                continue;
            }

            var diff = Math.Abs(w - desiredPixels) + Math.Abs(h - desiredPixels);
            // Prefer frames >= desiredPixels over upscaling tiny frames.
            var penalty = w < desiredPixels ? 500 : 0;
            var score = diff + penalty;
            if (score < bestScore)
            {
                bestScore = score;
                bestOffset = imageOffset;
                bestSize = bytesInRes;
            }
        }

        if (bestSize <= 0)
        {
            return IntPtr.Zero;
        }

        var pinned = GCHandle.Alloc(icoBytes, GCHandleType.Pinned);
        try
        {
            var framePtr = IntPtr.Add(pinned.AddrOfPinnedObject(), bestOffset);
            return CreateIconFromResourceEx(
                framePtr,
                (uint)bestSize,
                fIcon: true,
                dwVer: 0x00030000,
                cxDesired: desiredPixels,
                cyDesired: desiredPixels,
                flags: LrDefaultColor);
        }
        finally
        {
            pinned.Free();
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
        {
            return value ?? string.Empty;
        }

        return maxLength > 3 ? value[..(maxLength - 3)] + "..." : value[..maxLength];
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _localization.LanguageChanged -= OnLanguageChanged;
        _contextMenu.IsOpen = false;

        if (_iconAdded)
        {
            var data = CreateBaseIconData();
            _ = Shell_NotifyIconW(NimDelete, ref data);
            _iconAdded = false;
        }

        _messageSink.RemoveHook(WndProc);
        _messageSink.Dispose();

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(_hIcon);
        }
    }
}
