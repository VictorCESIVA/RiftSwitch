using System.Windows;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;
using WinForms = System.Windows.Forms;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace RiftSwitch.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _initializing;

    public AppSettings? ResultSettings { get; private set; }

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _initializing = true;
        ApiKeyBox.Password = viewModel.RiotApiKey;
        _initializing = false;

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
    }

    private void ApiKeyBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        _viewModel.RiotApiKey = ApiKeyBox.Password;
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
