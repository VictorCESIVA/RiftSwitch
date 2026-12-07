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
    private IReadOnlyList<AccountItemViewModel> _latestAccounts = [];

    public event EventHandler? OpenRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? QuitRequested;
    public event EventHandler<Guid>? SwitchAccountRequested;

    public TrayIconService(LocalizationService localization)
    {
        _localization = localization;
        _menu = new WinForms.ContextMenuStrip
        {
            BackColor = Drawing.Color.FromArgb(19, 24, 34),
            ForeColor = Drawing.Color.FromArgb(240, 230, 210),
            ShowCheckMargin = true,
            ShowImageMargin = false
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
                OpenRequested?.Invoke(this, EventArgs.Empty);
            }
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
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

        var header = new WinForms.ToolStripMenuItem("RiftSwitch") { Enabled = false };
        _menu.Items.Add(header);
        _menu.Items.Add(new WinForms.ToolStripSeparator());

        if (accounts.Count == 0)
        {
            _menu.Items.Add(new WinForms.ToolStripMenuItem(_localization.GetString("TrayNoAccounts")) { Enabled = false });
        }
        else
        {
            foreach (var acc in accounts)
            {
                var rankSuffix = acc.HasSoloRank ? $" — {acc.SoloRankText}" : string.Empty;
                var label = $"{acc.Alias} [{acc.RegionCode}]{rankSuffix}";
                var id = acc.Id;
                var item = new WinForms.ToolStripMenuItem(label)
                {
                    Checked = acc.IsActive || acc.IsLastUsed
                };
                item.Click += (_, _) => SwitchAccountRequested?.Invoke(this, id);
                _menu.Items.Add(item);
            }
        }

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
    }
}
