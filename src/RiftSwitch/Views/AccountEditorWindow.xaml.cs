using System.Windows;
using RiftSwitch.Models;
using RiftSwitch.Services;
using RiftSwitch.ViewModels;

namespace RiftSwitch.Views;

public partial class AccountEditorWindow : Window
{
    private readonly AccountEditorViewModel _viewModel;
    private readonly Func<AccountRecord, Window, bool>? _confirmBeforeSave;
    private bool _syncingPassword;

    public AccountRecord? ResultRecord { get; private set; }

    public AccountEditorWindow(
        AccountEditorViewModel viewModel,
        Func<AccountRecord, Window, bool>? confirmBeforeSave = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _confirmBeforeSave = confirmBeforeSave;
        DataContext = viewModel;

        SourceInitialized += (_, _) =>
        {
            Win32InputHelper.EnableDarkTitleBar(this);
            MaxHeight = Math.Max(420, Win32InputHelper.GetMonitorWorkAreaHeightInDips(this) - 32);
        };
        Loaded += (_, _) => AliasBox.Focus();
    }

    private void PasswordBoxControl_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        _viewModel.Password = PasswordBoxControl.Password;
    }

    private void ToggleUsernameVisibility_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ShowUsername = !_viewModel.ShowUsername;
        if (_viewModel.ShowUsername)
        {
            UsernameBox.Focus();
            UsernameBox.CaretIndex = UsernameBox.Text.Length;
        }
    }

    private void TogglePasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ShowPassword = !_viewModel.ShowPassword;
        if (_viewModel.ShowPassword)
        {
            PasswordPlainBox.Focus();
            PasswordPlainBox.CaretIndex = PasswordPlainBox.Text.Length;
        }
        else
        {
            _syncingPassword = true;
            PasswordBoxControl.Password = _viewModel.Password;
            _syncingPassword = false;
            PasswordBoxControl.Focus();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var built = _viewModel.TryBuildRecord();
        if (built is null)
        {
            return;
        }

        if (_confirmBeforeSave is not null && !_confirmBeforeSave(built, this))
        {
            return;
        }

        ResultRecord = built;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
