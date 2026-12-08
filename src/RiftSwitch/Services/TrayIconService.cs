using System.Drawing.Drawing2D;
using RiftSwitch.Localization;
using RiftSwitch.ViewModels;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace RiftSwitch.Services;

/// <summary>
/// Manages the Windows system tray icon and dynamic right-click quick-switch menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly LocalizationService _localization;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Drawing.Font _menuFont;
    private readonly Drawing.Font _headerFont;
    private IReadOnlyList<AccountItemViewModel> _latestAccounts = [];

    public event EventHandler? OpenRequested;
    public event EventHandler? QuickSwitchRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler<Guid>? SwitchAccountRequested;

    public TrayIconService(LocalizationService localization)
    {
        _localization = localization;
        _menuFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Regular);
        _headerFont = new Drawing.Font("Segoe UI", 9.5f, Drawing.FontStyle.Bold);

        _menu = new WinForms.ContextMenuStrip
        {
            BackColor = HextechPalette.BgPopup,
            ForeColor = HextechPalette.TextPrimary,
            Font = _menuFont,
            Renderer = new HextechMenuRenderer(),
            ShowCheckMargin = true,
            ShowImageMargin = false,
            Padding = new WinForms.Padding(2, 4, 2, 4)
        };

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "RiftSwitch",
            Visible = true,
            ContextMenuStrip = _menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                if (QuickSwitchRequested is not null)
                {
                    QuickSwitchRequested.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    OpenRequested?.Invoke(this, EventArgs.Empty);
                }
            }
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        _localization.LanguageChanged += (_, _) => RebuildMenu(_latestAccounts);

        RebuildMenu([]);
    }

    public void UpdateAccounts(IReadOnlyList<AccountItemViewModel> accounts)
    {
        _latestAccounts = accounts;
        RebuildMenu(accounts);
    }

    public void ShowMinimizedBalloon()
    {
        _notifyIcon.ShowBalloonTip(
            3000,
            _localization.GetString("TrayMinimizedTitle"),
            _localization.GetString("TrayMinimizedBody"),
            WinForms.ToolTipIcon.Info);
    }

    private void RebuildMenu(IReadOnlyList<AccountItemViewModel> accounts)
    {
        _menu.Items.Clear();

        var header = new WinForms.ToolStripMenuItem("RiftSwitch")
        {
            Enabled = false,
            Font = _headerFont,
            Tag = TrayItemTag.Header
        };
        _menu.Items.Add(header);
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        AccountItemViewModel? highlighted = null;

        var activeLabel = ResolveLocalized("BadgeActive", "ACTIVE");
        var liveLabel = ResolveLocalized("BadgeLive", "LIVE");

        if (accounts.Count == 0)
        {
            _menu.Items.Add(new WinForms.ToolStripMenuItem(_localization.GetString("TrayNoAccounts"))
            {
                Enabled = false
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
                var item = new WinForms.ToolStripMenuItem(label)
                {
                    Checked = isLive || isActive || isLastUsed,
                    Tag = new TrayAccountTag(isLive, isActive, isLastUsed)
                };
                item.Click += (_, _) => SwitchAccountRequested?.Invoke(this, id);
                _menu.Items.Add(item);
            }
        }

        UpdateNotifyIconTooltip(highlighted, liveLabel, activeLabel);

        _menu.Items.Add(new WinForms.ToolStripSeparator());

        var openItem = new WinForms.ToolStripMenuItem(_localization.GetString("TrayOpen"));
        openItem.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        _menu.Items.Add(openItem);

        var refreshItem = new WinForms.ToolStripMenuItem(_localization.GetString("TrayRefresh"));
        refreshItem.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        _menu.Items.Add(refreshItem);

        _menu.Items.Add(new WinForms.ToolStripSeparator());

        var quitItem = new WinForms.ToolStripMenuItem(_localization.GetString("TrayQuit"));
        quitItem.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        _menu.Items.Add(quitItem);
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

        // WinForms NotifyIcon.Text enforces a hard 63-character limit.
        if (tooltip.Length > 63)
        {
            tooltip = tooltip[..60] + "...";
        }

        _notifyIcon.Text = tooltip;
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var streamInfo = WpfApplication.GetResourceStream(
                new Uri("pack://application:,,,/RiftSwitch;component/Assets/app.ico", UriKind.Absolute));
            if (streamInfo is not null)
            {
                using var s = streamInfo.Stream;
                return new Drawing.Icon(s);
            }
        }
        catch
        {
            // Fall back to default system icon if resource lookup fails.
        }

        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _menuFont.Dispose();
        _headerFont.Dispose();
    }

    private enum TrayItemTag
    {
        Header
    }

    private sealed record TrayAccountTag(bool IsLive, bool IsActive, bool IsLastUsed);

    private static class HextechPalette
    {
        public static readonly Drawing.Color BgPopup = Drawing.Color.FromArgb(17, 23, 34);
        public static readonly Drawing.Color BgHover = Drawing.Color.FromArgb(31, 41, 59);
        public static readonly Drawing.Color BgActiveRow = Drawing.Color.FromArgb(29, 25, 17);
        public static readonly Drawing.Color BgLiveRow = Drawing.Color.FromArgb(16, 36, 26);
        public static readonly Drawing.Color BorderMenu = Drawing.Color.FromArgb(51, 65, 90);
        public static readonly Drawing.Color BorderGold = Drawing.Color.FromArgb(145, 118, 66);
        public static readonly Drawing.Color Separator = Drawing.Color.FromArgb(35, 44, 61);
        public static readonly Drawing.Color Gold = Drawing.Color.FromArgb(200, 170, 110);
        public static readonly Drawing.Color GoldHover = Drawing.Color.FromArgb(219, 192, 134);
        public static readonly Drawing.Color LiveGreen = Drawing.Color.FromArgb(46, 160, 67);
        public static readonly Drawing.Color LiveBright = Drawing.Color.FromArgb(74, 222, 128);
        public static readonly Drawing.Color TextPrimary = Drawing.Color.FromArgb(240, 230, 210);
        public static readonly Drawing.Color TextSecondary = Drawing.Color.FromArgb(160, 155, 140);
        public static readonly Drawing.Color TextMuted = Drawing.Color.FromArgb(105, 115, 134);
    }

    private sealed class HextechColorTable : WinForms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => HextechPalette.BgPopup;
        public override Drawing.Color MenuBorder => HextechPalette.BorderMenu;
        public override Drawing.Color MenuItemBorder => HextechPalette.BorderGold;
        public override Drawing.Color MenuItemSelected => HextechPalette.BgHover;
        public override Drawing.Color MenuItemSelectedGradientBegin => HextechPalette.BgHover;
        public override Drawing.Color MenuItemSelectedGradientEnd => HextechPalette.BgHover;
        public override Drawing.Color MenuStripGradientBegin => HextechPalette.BgPopup;
        public override Drawing.Color MenuStripGradientEnd => HextechPalette.BgPopup;
        public override Drawing.Color ImageMarginGradientBegin => HextechPalette.BgPopup;
        public override Drawing.Color ImageMarginGradientMiddle => HextechPalette.BgPopup;
        public override Drawing.Color ImageMarginGradientEnd => HextechPalette.BgPopup;
        public override Drawing.Color SeparatorDark => HextechPalette.Separator;
        public override Drawing.Color SeparatorLight => HextechPalette.Separator;
        public override Drawing.Color CheckBackground => HextechPalette.BgActiveRow;
        public override Drawing.Color CheckSelectedBackground => HextechPalette.BgActiveRow;
        public override Drawing.Color CheckPressedBackground => HextechPalette.BgActiveRow;
    }

    private sealed class HextechMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public HextechMenuRenderer()
            : base(new HextechColorTable())
        {
            RoundedEdges = true;
        }

        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using var brush = new Drawing.SolidBrush(HextechPalette.BgPopup);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using var pen = new Drawing.Pen(HextechPalette.BorderMenu, 1f);
            e.Graphics.DrawRectangle(pen, rect);
        }

        protected override void OnRenderImageMargin(WinForms.ToolStripRenderEventArgs e)
        {
            using var brush = new Drawing.SolidBrush(HextechPalette.BgPopup);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var pen = new Drawing.Pen(HextechPalette.Separator, 1f);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(4, 1, Math.Max(1, e.Item.Width - 8), Math.Max(1, e.Item.Height - 2));

            if (e.Item.Enabled && e.Item.Selected)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var fill = new Drawing.SolidBrush(HextechPalette.BgHover);
                using var border = new Drawing.Pen(HextechPalette.BorderGold, 1f);
                FillRoundedRect(e.Graphics, fill, border, rect, 4);
                return;
            }

            if (e.Item.Tag is TrayAccountTag { IsLive: true })
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var fill = new Drawing.SolidBrush(HextechPalette.BgLiveRow);
                using var border = new Drawing.Pen(Drawing.Color.FromArgb(42, 92, 62), 1f);
                FillRoundedRect(e.Graphics, fill, border, rect, 4);
                return;
            }

            if (e.Item.Tag is TrayAccountTag { IsActive: true })
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var fill = new Drawing.SolidBrush(HextechPalette.BgActiveRow);
                using var border = new Drawing.Pen(Drawing.Color.FromArgb(74, 62, 37), 1f);
                FillRoundedRect(e.Graphics, fill, border, rect, 4);
                return;
            }

            using var bg = new Drawing.SolidBrush(HextechPalette.BgPopup);
            e.Graphics.FillRectangle(bg, e.Item.Bounds with { X = 0, Y = 0 });
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var cx = e.ImageRectangle.Left + e.ImageRectangle.Width / 2f;
            var cy = e.ImageRectangle.Top + e.ImageRectangle.Height / 2f;

            if (e.Item.Tag is TrayAccountTag { IsLive: true })
            {
                using var halo = new Drawing.SolidBrush(Drawing.Color.FromArgb(65, HextechPalette.LiveBright));
                using var dot = new Drawing.SolidBrush(HextechPalette.LiveBright);
                e.Graphics.FillEllipse(halo, cx - 6f, cy - 6f, 12f, 12f);
                e.Graphics.FillEllipse(dot, cx - 3.5f, cy - 3.5f, 7f, 7f);
                return;
            }

            if (e.Item.Tag is TrayAccountTag { IsActive: true })
            {
                using var dot = new Drawing.SolidBrush(HextechPalette.Gold);
                e.Graphics.FillEllipse(dot, cx - 4f, cy - 4f, 8f, 8f);
                return;
            }

            using var lastDot = new Drawing.Pen(HextechPalette.TextSecondary, 1.5f);
            e.Graphics.DrawEllipse(lastDot, cx - 3.5f, cy - 3.5f, 7f, 7f);
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item.Tag is TrayItemTag.Header)
            {
                e.TextColor = HextechPalette.Gold;
            }
            else if (!e.Item.Enabled)
            {
                e.TextColor = HextechPalette.TextMuted;
            }
            else if (e.Item.Selected)
            {
                e.TextColor = HextechPalette.GoldHover;
            }
            else if (e.Item.Tag is TrayAccountTag { IsLive: true })
            {
                e.TextColor = HextechPalette.LiveBright;
            }
            else if (e.Item.Tag is TrayAccountTag { IsActive: true })
            {
                e.TextColor = HextechPalette.GoldHover;
            }
            else
            {
                e.TextColor = HextechPalette.TextPrimary;
            }

            base.OnRenderItemText(e);
        }

        private static void FillRoundedRect(
            Drawing.Graphics g,
            Drawing.Brush fill,
            Drawing.Pen border,
            Drawing.Rectangle rect,
            int radius)
        {
            using var path = new GraphicsPath();
            var d = radius * 2;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }
}
