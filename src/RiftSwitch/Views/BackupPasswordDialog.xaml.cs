using System.Windows;
using System.Windows.Media;
using RiftSwitch.Security;
using RiftSwitch.Services;

namespace RiftSwitch.Views;

public enum BackupDialogMode
{
    Export,
    Import
}

public partial class BackupPasswordDialog : Window
{
    private readonly BackupDialogMode _mode;
    private bool _showPassword;

    public string MasterPassword { get; private set; } = string.Empty;
    public bool IncludeOrRestoreSettings => IncludeSettingsCheckBox.IsChecked == true;
    public BackupImportMode ImportMode => ReplaceRadio.IsChecked == true
        ? BackupImportMode.Replace
        : BackupImportMode.Merge;

    public BackupPasswordDialog(BackupDialogMode mode)
    {
        InitializeComponent();
        _mode = mode;

        if (mode == BackupDialogMode.Export)
        {
            SetResourceReference(TitleProperty, "BackupExportTitle");
            DialogTitleText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "BackupExportTitle");
            DialogSubtitleText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "BackupExportSubtitle");
            ConfirmButton.SetResourceReference(ContentProperty, "BtnExportAction");
            ConfirmPasswordPanel.Visibility = Visibility.Visible;
            ImportModePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SetResourceReference(TitleProperty, "BackupImportTitle");
            DialogTitleText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "BackupImportTitle");
            DialogSubtitleText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "BackupImportSubtitle");
            ConfirmButton.SetResourceReference(ContentProperty, "BtnImportAction");
            ConfirmPasswordPanel.Visibility = Visibility.Collapsed;
            ImportModePanel.Visibility = Visibility.Visible;
        }

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
        Loaded += (_, _) => PasswordBox.Focus();
    }

    private string CurrentPassword => _showPassword ? PasswordPlainBox.Text : PasswordBox.Password;

    private void TogglePassword_Click(object sender, RoutedEventArgs e)
    {
        _showPassword = !_showPassword;
        if (_showPassword)
        {
            PasswordPlainBox.Text = PasswordBox.Password;
            PasswordBox.Visibility = Visibility.Collapsed;
            PasswordPlainBox.Visibility = Visibility.Visible;
            if (TryFindResource("IconEyeOff") is Geometry eyeOff)
            {
                ToggleEyeIcon.Data = eyeOff;
            }
            PasswordPlainBox.Focus();
            PasswordPlainBox.CaretIndex = PasswordPlainBox.Text.Length;
        }
        else
        {
            PasswordBox.Password = PasswordPlainBox.Text;
            PasswordPlainBox.Visibility = Visibility.Collapsed;
            PasswordBox.Visibility = Visibility.Visible;
            if (TryFindResource("IconEye") is Geometry eye)
            {
                ToggleEyeIcon.Data = eye;
            }
            PasswordBox.Focus();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var password = CurrentPassword;
        if (_mode == BackupDialogMode.Export)
        {
            if (string.IsNullOrEmpty(password) || password.Length < EncryptedBackupService.MinimumPasswordLength)
            {
                ShowError("ErrBackupPasswordShort");
                return;
            }

            if (!string.Equals(password, ConfirmPasswordBox.Password, StringComparison.Ordinal))
            {
                ShowError("ErrBackupPasswordMismatch");
                return;
            }
        }
        else if (string.IsNullOrEmpty(password))
        {
            ShowError("ErrPasswordRequired");
            return;
        }

        MasterPassword = password;
        DialogResult = true;
        Close();
    }

    private void ShowError(string resourceKey)
    {
        ErrorText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, resourceKey);
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
