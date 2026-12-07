using System.Globalization;
using System.Windows;
using RiftSwitch.Services;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;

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

        ConfirmButton.Content = !string.IsNullOrWhiteSpace(confirmText)
            ? confirmText
            : ResolveLocalizedYes();

        CancelButton.Content = !string.IsNullOrWhiteSpace(cancelText)
            ? cancelText
            : ResolveLocalizedNo();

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
        IconBadge.Background = FreezeBrush("#32151A");
        IconBadge.BorderBrush = FreezeBrush("#7F1D1D");
        AlertIconPath.Fill = FreezeBrush("#F87171");

        if (TryFindResource("DangerButtonStyle") is Style dangerStyle)
        {
            ConfirmButton.Style = dangerStyle;
        }
    }

    private static WpfBrush FreezeBrush(string hex)
    {
        var brush = new System.Windows.Media.SolidColorBrush((WpfColor)WpfColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static string ResolveLocalizedYes()
    {
        var res = WpfApplication.Current?.TryFindResource("BtnYes") as string
            ?? WpfApplication.Current?.TryFindResource("ConfirmYes") as string;
        if (!string.IsNullOrWhiteSpace(res))
        {
            return res;
        }

        return IsFrenchActive() ? "Oui" : "Yes";
    }

    private static string ResolveLocalizedNo()
    {
        var res = WpfApplication.Current?.TryFindResource("BtnNo") as string
            ?? WpfApplication.Current?.TryFindResource("ConfirmNo") as string;
        if (!string.IsNullOrWhiteSpace(res))
        {
            return res;
        }

        return IsFrenchActive() ? "Non" : "No";
    }

    private static bool IsFrenchActive()
    {
        if (WpfApplication.Current?.TryFindResource("BtnCancel") is string cancel &&
            string.Equals(cancel, "Annuler", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("fr", StringComparison.OrdinalIgnoreCase);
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
