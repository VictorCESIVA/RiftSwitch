using System.Windows;
using RiftSwitch.Converters;
using RiftSwitch.Services;

namespace RiftSwitch.Views;

/// <summary>
/// Hextech dark confirmation dialog replacing the light native Win32 MessageBox.
/// </summary>
public partial class ConfirmDialogWindow : Window
{
    public ConfirmDialogWindow(
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        bool isDanger = false)
    {
        InitializeComponent();

        Title = title;
        TitleTextBlock.Text = title;
        MessageTextBlock.Text = message;

        if (!string.IsNullOrWhiteSpace(confirmText))
        {
            ConfirmButton.Content = confirmText;
        }
        else
        {
            ConfirmButton.SetResourceReference(ContentProperty, "BtnYes");
        }

        if (!string.IsNullOrWhiteSpace(cancelText))
        {
            CancelButton.Content = cancelText;
        }
        else
        {
            CancelButton.SetResourceReference(ContentProperty, "BtnNo");
        }

        if (isDanger)
        {
            ApplyDangerVisuals();
        }

        SourceInitialized += (_, _) => Win32InputHelper.EnableDarkTitleBar(this);
        Loaded += (_, _) =>
        {
            if (isDanger)
            {
                CancelButton.Focus();
            }
            else
            {
                ConfirmButton.Focus();
            }
        };
    }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        bool isDanger = false)
    {
        var dialog = new ConfirmDialogWindow(title, message, confirmText, cancelText, isDanger);
        if (owner is not null)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }

    private void ApplyDangerVisuals()
    {
        IconBadge.Background = FrozenBrushPalette.Freeze("#32151A");
        IconBadge.BorderBrush = FrozenBrushPalette.Freeze("#7F1D1D");
        AlertIconPath.Fill = FrozenBrushPalette.Freeze("#F87171");

        if (TryFindResource("DangerButtonStyle") is Style dangerStyle)
        {
            ConfirmButton.Style = dangerStyle;
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
