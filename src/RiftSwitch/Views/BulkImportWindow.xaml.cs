using System.IO;
using System.Windows;
using Microsoft.Win32;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;

namespace RiftSwitch.Views;

public partial class BulkImportWindow : Window
{
    public BulkImportViewModel ViewModel { get; }

    public BulkImportWindow(BulkImportViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;

        SourceInitialized += (_, _) =>
        {
            Win32InputHelper.EnableDarkTitleBar(this);
            MaxHeight = Math.Max(440, Win32InputHelper.GetMonitorWorkAreaHeightInDips(this) - 32);
        };
        Loaded += (_, _) => BulkTextBox.Focus();
    }

    private void LoadFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Text / CSV (*.txt;*.csv)|*.txt;*.csv|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ViewModel.LoadedFilePath = dlg.FileName;
            ViewModel.RawText = File.ReadAllText(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanImport)
        {
            return;
        }

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
