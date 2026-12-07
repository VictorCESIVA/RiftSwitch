using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfBorder = System.Windows.Controls.Border;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfEllipse = System.Windows.Shapes.Ellipse;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace RiftSwitch.Views;

public partial class SettingsWindow : Window
{
    private static readonly WpfBrush ValidBgBrush = FreezeBrush("#122B1E");
    private static readonly WpfBrush ValidBorderBrush = FreezeBrush("#2EA043");
    private static readonly WpfBrush ValidDotBrush = FreezeBrush("#3FB950");
    private static readonly WpfBrush ValidTextBrush = FreezeBrush("#6EE787");

    private static readonly WpfBrush InvalidBgBrush = FreezeBrush("#36161B");
    private static readonly WpfBrush InvalidBorderBrush = FreezeBrush("#991B1B");
    private static readonly WpfBrush InvalidDotBrush = FreezeBrush("#F87171");
    private static readonly WpfBrush InvalidTextBrush = FreezeBrush("#FCA5A5");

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
        UpdatePathStatusIndicators();

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
        Closed += (_, _) => _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.RiotClientPath) or nameof(SettingsViewModel.LeagueInstallPath))
        {
            UpdatePathStatusIndicators();
        }
    }

    private void UpdatePathStatusIndicators()
    {
        var riotPath = _viewModel.RiotClientPath?.Trim() ?? string.Empty;
        var riotExists = !string.IsNullOrWhiteSpace(riotPath) && File.Exists(riotPath);

        var leaguePath = _viewModel.LeagueInstallPath?.Trim() ?? string.Empty;
        var leagueExists = !string.IsNullOrWhiteSpace(leaguePath) && Directory.Exists(leaguePath);

        var isFrench = IsFrenchActive();
        ApplyPathIndicator(
            RiotPathStatusBadge,
            RiotPathStatusDot,
            RiotPathStatusText,
            riotExists,
            isFrench ? "Trouvé" : "Found",
            isFrench ? "Introuvable" : "Not found",
            isFrench
                ? (riotExists ? "RiotClientServices.exe trouvé à cet emplacement" : "RiotClientServices.exe introuvable à cet emplacement")
                : (riotExists ? "RiotClientServices.exe found at this path" : "RiotClientServices.exe not found at this path"));

        ApplyPathIndicator(
            LeaguePathStatusBadge,
            LeaguePathStatusDot,
            LeaguePathStatusText,
            leagueExists,
            isFrench ? "Trouvé" : "Found",
            isFrench ? "Introuvable" : "Not found",
            isFrench
                ? (leagueExists ? "Dossier League of Legends existant" : "Dossier League of Legends introuvable")
                : (leagueExists ? "League of Legends directory exists" : "League of Legends directory not found"));
    }

    private static void ApplyPathIndicator(
        WpfBorder badge,
        WpfEllipse dot,
        WpfTextBlock label,
        bool isValid,
        string validText,
        string invalidText,
        string tooltip)
    {
        badge.Background = isValid ? ValidBgBrush : InvalidBgBrush;
        badge.BorderBrush = isValid ? ValidBorderBrush : InvalidBorderBrush;
        dot.Fill = isValid ? ValidDotBrush : InvalidDotBrush;
        label.Foreground = isValid ? ValidTextBrush : InvalidTextBrush;
        label.Text = isValid ? validText : invalidText;
        badge.ToolTip = tooltip;
    }

    private static bool IsFrenchActive()
    {
        if (WpfApplication.Current?.TryFindResource("BtnCancel") is string cancel)
        {
            return string.Equals(cancel, "Annuler", StringComparison.OrdinalIgnoreCase);
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("fr", StringComparison.OrdinalIgnoreCase);
    }

    private static WpfBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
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
        if (_showApiKey)
        {
            ApiKeyBox.Visibility = Visibility.Collapsed;
            ApiKeyPlainBox.Visibility = Visibility.Visible;
            if (TryFindResource("IconEyeOff") is Geometry eyeOff)
            {
                ToggleApiKeyIcon.Data = eyeOff;
            }
            ToggleApiKeyButton.SetResourceReference(ToolTipProperty, "BtnHidePassword");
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
            ToggleApiKeyButton.SetResourceReference(ToolTipProperty, "BtnShowPassword");
            ApiKeyBox.Focus();
        }
    }

    private void BrowseRiotClient_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new WpfOpenFileDialog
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
        using var dlg = new WinForms.FolderBrowserDialog
        {
            ShowNewFolderButton = false,
            SelectedPath = _viewModel.LeagueInstallPath
        };

        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            _viewModel.LeagueInstallPath = dlg.SelectedPath;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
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
