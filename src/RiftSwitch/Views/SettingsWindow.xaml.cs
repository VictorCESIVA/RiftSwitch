using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RiftSwitch.Converters;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;
using WpfBrush = System.Windows.Media.Brush;
using WpfBorder = System.Windows.Controls.Border;
using WpfEllipse = System.Windows.Shapes.Ellipse;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace RiftSwitch.Views;

public partial class SettingsWindow : Window
{
    private static readonly WpfBrush ValidBgBrush = FrozenBrushPalette.Freeze("#122B1E");
    private static readonly WpfBrush ValidBorderBrush = FrozenBrushPalette.Freeze("#2EA043");
    private static readonly WpfBrush ValidDotBrush = FrozenBrushPalette.Freeze("#3FB950");
    private static readonly WpfBrush ValidTextBrush = FrozenBrushPalette.Freeze("#6EE787");

    private static readonly WpfBrush InvalidBgBrush = FrozenBrushPalette.Freeze("#36161B");
    private static readonly WpfBrush InvalidBorderBrush = FrozenBrushPalette.Freeze("#991B1B");
    private static readonly WpfBrush InvalidDotBrush = FrozenBrushPalette.Freeze("#F87171");
    private static readonly WpfBrush InvalidTextBrush = FrozenBrushPalette.Freeze("#FCA5A5");

    private readonly SettingsViewModel _viewModel;
    private bool _initializing;
    private bool _syncingApiKey;
    private bool _showApiKey;

    public AppSettings? ResultSettings { get; private set; }

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _initializing = true;
        ApiKeyBox.Password = viewModel.RiotApiKey;
        _initializing = false;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.ExportDiagnosticsRequested += OnExportDiagnosticsRequested;
        UpdatePathStatusIndicators();

        SourceInitialized += (_, _) =>
        {
            Win32InputHelper.EnableDarkTitleBar(this);
            ClampMaxHeightToMonitor();
        };
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ExportDiagnosticsRequested -= OnExportDiagnosticsRequested;
        };
    }

    private void ClampMaxHeightToMonitor()
    {
        var availableDipHeight = Win32InputHelper.GetMonitorWorkAreaHeightInDips(this);
        MaxHeight = Math.Max(420, availableDipHeight - 32);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.RiotClientPath) or nameof(SettingsViewModel.LeagueInstallPath))
        {
            UpdatePathStatusIndicators();
        }
    }

    private void OnExportDiagnosticsRequested(object? sender, string reportText)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Text report (*.txt)|*.txt",
            FileName = $"RiftSwitch-diagnostic-{DateTime.Now:yyyyMMdd-HHmm}.txt"
        };

        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dlg.FileName, reportText);
            _viewModel.FeedbackMessage = string.Format(
                FindResource("StatusDiagnosticsExported") as string ?? "Saved to {0}",
                Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            return;
        }

        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            _viewModel.QuickSwitchHotkey = string.Empty;
            return;
        }

        var formatted = GlobalHotkeyService.FormatHotkey(Keyboard.Modifiers, key);
        if (!string.IsNullOrEmpty(formatted))
        {
            _viewModel.QuickSwitchHotkey = formatted;
        }
    }

    private void UpdatePathStatusIndicators()
    {
        var riotPath = _viewModel.RiotClientPath?.Trim() ?? string.Empty;
        var riotExists = !string.IsNullOrWhiteSpace(riotPath) && File.Exists(riotPath);

        var leaguePath = _viewModel.LeagueInstallPath?.Trim() ?? string.Empty;
        var leagueExists = !string.IsNullOrWhiteSpace(leaguePath) && Directory.Exists(leaguePath);

        ApplyPathIndicator(
            RiotPathStatusBadge,
            RiotPathStatusDot,
            RiotPathStatusText,
            riotExists,
            riotExists ? "TooltipRiotPathFound" : "TooltipRiotPathNotFound");

        ApplyPathIndicator(
            LeaguePathStatusBadge,
            LeaguePathStatusDot,
            LeaguePathStatusText,
            leagueExists,
            leagueExists ? "TooltipLeaguePathFound" : "TooltipLeaguePathNotFound");
    }

    private static void ApplyPathIndicator(
        WpfBorder badge,
        WpfEllipse dot,
        WpfTextBlock label,
        bool isValid,
        string tooltipResourceKey)
    {
        badge.Background = isValid ? ValidBgBrush : InvalidBgBrush;
        badge.BorderBrush = isValid ? ValidBorderBrush : InvalidBorderBrush;
        dot.Fill = isValid ? ValidDotBrush : InvalidDotBrush;
        label.Foreground = isValid ? ValidTextBrush : InvalidTextBrush;
        label.SetResourceReference(WpfTextBlock.TextProperty, isValid ? "BadgePathFound" : "BadgePathNotFound");
        badge.SetResourceReference(ToolTipProperty, tooltipResourceKey);
    }

    private void ApiKeyBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing || _syncingApiKey)
        {
            return;
        }

        _viewModel.RiotApiKey = ApiKeyBox.Password;
    }

    private void ToggleApiKeyVisibility_Click(object sender, RoutedEventArgs e)
    {
        _showApiKey = !_showApiKey;
        var tooltipKey = _showApiKey ? "BtnHidePassword" : "BtnShowPassword";

        if (_showApiKey)
        {
            ApiKeyBox.Visibility = Visibility.Collapsed;
            ApiKeyPlainBox.Visibility = Visibility.Visible;
            if (TryFindResource("IconEyeOff") is Geometry eyeOff)
            {
                ToggleApiKeyIcon.Data = eyeOff;
            }
            ToggleApiKeyButton.SetResourceReference(ToolTipProperty, tooltipKey);
            ToggleApiKeyButton.SetResourceReference(AutomationProperties.NameProperty, tooltipKey);
            ApiKeyPlainBox.Focus();
            ApiKeyPlainBox.CaretIndex = ApiKeyPlainBox.Text.Length;
        }
        else
        {
            _syncingApiKey = true;
            ApiKeyBox.Password = _viewModel.RiotApiKey;
            _syncingApiKey = false;

            ApiKeyPlainBox.Visibility = Visibility.Collapsed;
            ApiKeyBox.Visibility = Visibility.Visible;
            if (TryFindResource("IconEye") is Geometry eye)
            {
                ToggleApiKeyIcon.Data = eye;
            }
            ToggleApiKeyButton.SetResourceReference(ToolTipProperty, tooltipKey);
            ToggleApiKeyButton.SetResourceReference(AutomationProperties.NameProperty, tooltipKey);
            ApiKeyBox.Focus();
        }
    }

    private void BrowseRiotClient_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "RiotClientServices.exe|RiotClientServices.exe|Executable (*.exe)|*.exe",
            FileName = "RiotClientServices.exe"
        };

        if (dlg.ShowDialog(this) == true)
        {
            _viewModel.RiotClientPath = dlg.FileName;
        }
    }

    private void BrowseLeagueDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(_viewModel.LeagueInstallPath) &&
            Directory.Exists(_viewModel.LeagueInstallPath))
        {
            dlg.InitialDirectory = _viewModel.LeagueInstallPath;
        }

        if (dlg.ShowDialog(this) == true)
        {
            _viewModel.LeagueInstallPath = dlg.FolderName;
        }
    }

    internal async Task<BackupImportResult> RunBackupImportAsync(Func<Task<BackupImportResult>> import)
    {
        static void PreventClose(object? sender, CancelEventArgs e) => e.Cancel = true;

        IsEnabled = false;
        Closing += PreventClose;
        BackupImportResult result;
        try
        {
            result = await import();
        }
        finally
        {
            Closing -= PreventClose;
            IsEnabled = true;
        }

        // The imported preferences are already saved. Discard the editor's pre-import snapshot.
        if (result.SettingsRestored)
        {
            Close();
        }
        return result;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEnabled) return;

        ResultSettings = _viewModel.BuildUpdatedSettings();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
